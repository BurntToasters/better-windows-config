using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.SecurityTemplates;

/// <summary>
/// Typed, local Machine-side authoring for the captured part of GptTmpl.inf. The only writable targets are the fixed
/// security template and gpt.ini paths under the injected GPO policy. All mutations use the shared Bwc.Gpo lock,
/// backup, path policy, atomic writer and policy refresher.
/// </summary>
public sealed class SecurityTemplateStore
{
    private static readonly byte[] RevisionDomain = Encoding.UTF8.GetBytes("Bwc.Gpo.SecurityTemplateStore.v1\0");
    private readonly IGpoStorePolicy _policy;
    private readonly GpoStoreOptions _options;
    private readonly GpoFilePairTransaction _filePair;
    private readonly object _sessionGate = new();
    private bool _refreshPending;

    /// <summary>Creates a store scoped to the local Machine GPO defined by <paramref name="policy"/>.</summary>
    /// <param name="policy">The explicit GPO root, lock, backup, path policy and refresher.</param>
    /// <param name="options">Shared GPO writer options; null selects the defaults.</param>
    public SecurityTemplateStore(IGpoStorePolicy policy, GpoStoreOptions? options = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
#if BWC_E2E
        if (policy is not SandboxGpoStorePolicy)
        {
            throw new ArgumentException("The E2E security-template store accepts only an explicit sandbox GPO policy.", nameof(policy));
        }
#endif
        _options = options ?? new GpoStoreOptions();
        _filePair = new GpoFilePairTransaction(policy, _options, ReadFileForComparison);
    }

    /// <summary>Reads every catalog setting, preserving absent overrides separately from explicit values.</summary>
    /// <param name="cancellationToken">Checked before opening each fixed file.</param>
    /// <returns>An immutable snapshot with a revision over both files' presence and exact bytes.</returns>
    public SecurityTemplateSnapshot Read(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadState(cancellationToken).Snapshot;
    }

    /// <summary>
    /// Validates and applies one explicit set of local Machine template changes. The expected revision is checked again
    /// under Bwc.Gpo's process lock. A started multi-file save completes its recovery boundary regardless of cancellation.
    /// </summary>
    /// <param name="changes">The edits and exact source snapshot revision.</param>
    /// <param name="cancellationToken">Checked before the lock and immediately before the first file write.</param>
    /// <returns>The save disposition and, when readable, an independent post-operation snapshot.</returns>
    public SecurityTemplateApplyResult Apply(SecurityTemplateChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var validation = Validate(changes);
        if (validation.Length > 0)
        {
            return Result(SecurityTemplateApplyStatus.ValidationRefused, false, [], null, false, null, null, validation);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Result(SecurityTemplateApplyStatus.Cancelled, false, [], null, false, null, null, []);
        }

        lock (_sessionGate)
        {
            return ApplySession(changes, cancellationToken);
        }
    }

    private SecurityTemplateApplyResult ApplySession(SecurityTemplateChangeSet changes, CancellationToken cancellationToken)
    {
        var templatePath = GpoFileNames.SecurityTemplatePath(_policy.GpoRoot);
        var gptPath = GpoFileNames.GptIniPath(_policy.GpoRoot);
        string? backupFolder = null;
        var writtenPaths = new List<string>();
        var didWrite = false;
        SecurityTemplateSnapshot? before = null;
        try
        {
            if (_options.Access is { IsReadOnly: true } access)
            {
                return Result(
                    SecurityTemplateApplyStatus.AccessDenied,
                    false,
                    [],
                    null,
                    false,
                    SafeReadSnapshot(),
                    new InvalidOperationException($"The local GPO editor is read-only ({string.Join(", ", access.Reasons)})."),
                    []);
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte[] desiredTemplate;
            byte[] desiredGpt;
            GpoFileImage originalTemplate;
            GpoFileImage originalGpt;
            bool shouldRefresh;

            using (WriteLock.Acquire(_policy, _options.LockTimeout))
            {
                var state = ReadState(cancellationToken);
                before = state.Snapshot;
                if (state.TemplateError is not null || state.GptIniError is not null || state.TemplateDocument is null || state.GptIni is null)
                {
                    var error = state.TemplateError ?? state.GptIniError ?? new InvalidDataException("The local security template is not editable.");
                    return Result(Classify(error), false, [], null, false, state.Snapshot, error, []);
                }

                if (!string.Equals(changes.ExpectedRevision, state.Snapshot.Revision, StringComparison.Ordinal))
                {
                    return Result(SecurityTemplateApplyStatus.Stale, false, [], null, false, state.Snapshot, null, []);
                }

                originalTemplate = state.TemplateFile;
                originalGpt = state.GptFile;
                var templateDocument = state.TemplateDocument;
                foreach (var change in changes.Changes)
                {
                    if (change is SecurityTemplateSetValueChange set)
                    {
                        templateDocument.Set(set.Key, set.Value);
                    }
                    else if (change is SecurityTemplateRemoveValueChange remove)
                    {
                        templateDocument.Remove(remove.Key);
                    }
                }

                if (!templateDocument.HasChanges)
                {
                    shouldRefresh = _refreshPending;
                    if (!shouldRefresh)
                    {
                        return Result(SecurityTemplateApplyStatus.NoOp, false, [], null, false, state.Snapshot, null, []);
                    }

                    desiredTemplate = originalTemplate.Bytes ?? [];
                    desiredGpt = originalGpt.Bytes ?? [];
                }
                else
                {
                    var gptIni = state.GptIni;
                    try
                    {
                        gptIni.EnsureSecurityTemplateExtensionPair();
                        gptIni.BumpVersion(GpoSide.Machine);
                    }
                    catch (GptIniFormatException error)
                    {
                        return Result(SecurityTemplateApplyStatus.ValidationRefused, false, [], null, false, state.Snapshot, error, []);
                    }

                    desiredTemplate = templateDocument.ToBytes();
                    desiredGpt = gptIni.ToBytes();
                    shouldRefresh = true;

                    // Refuse before the first replacement if either fixed target is read-only or outside policy.
                    var pairResult = _filePair.WritePair(
                        originalTemplate,
                        desiredTemplate,
                        originalGpt,
                        desiredGpt,
                        _options.LockTimeout,
                        cancellationToken);
                    backupFolder = pairResult.BackupFolder ?? backupFolder;
                    didWrite = pairResult.DidWrite;
                    writtenPaths.AddRange(pairResult.WrittenPaths);
                    if (pairResult.Status == GpoFilePairWriteStatus.CancelledBeforeWrite)
                    {
                        return Result(SecurityTemplateApplyStatus.Cancelled, false, [], backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.StaleBeforeWrite)
                    {
                        return Result(SecurityTemplateApplyStatus.Stale, false, [], backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.FailedBeforeWrite)
                    {
                        return Result(Classify(pairResult.Error ?? new IOException("The GPO file pair was not written.")), false, [], backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.PartialFailure)
                    {
                        return Result(SecurityTemplateApplyStatus.PartialFailure, true, writtenPaths.ToImmutableArray(), backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.RolledBack)
                    {
                        _refreshPending = true;
                        var refreshedRollback = TryRefresh(out var refreshError);
                        var rollbackSnapshot = SafeReadSnapshot();
                        if (!refreshedRollback)
                        {
                            return Result(
                                SecurityTemplateApplyStatus.PartialFailure,
                                true,
                                writtenPaths.ToImmutableArray(),
                                backupFolder,
                                false,
                                rollbackSnapshot,
                                new AggregateException("The write failed; files were restored but the policy refresh failed.", pairResult.Error!, refreshError!),
                                []);
                        }

                        return Result(SecurityTemplateApplyStatus.RolledBack, true, writtenPaths.ToImmutableArray(), backupFolder, true, rollbackSnapshot, pairResult.Error, []);
                    }
                }
            }

            Exception? refreshFailure = null;
            if (didWrite)
            {
                _refreshPending = true;
            }
            if (shouldRefresh && !TryRefresh(out refreshFailure))
            {
                _refreshPending = true;
            }

            if (!didWrite)
            {
                return Result(
                    refreshFailure is null ? SecurityTemplateApplyStatus.NoOp : SecurityTemplateApplyStatus.PartialFailure,
                    false,
                    [],
                    null,
                    shouldRefresh && refreshFailure is null,
                    SafeReadSnapshot(),
                    refreshFailure,
                    []);
            }

            var after = SafeReadState();
            if (after is null || !MatchesExpectedFiles(after, desiredTemplate, desiredGpt))
            {
                var error = after is null
                    ? new IOException("The saved security-template files could not be independently reread.")
                    : new IOException("The saved security-template bytes differ from the requested file pair on independent reread.");
                return Result(
                    SecurityTemplateApplyStatus.PartialFailure,
                    didWrite,
                    writtenPaths.ToImmutableArray(),
                    backupFolder,
                    shouldRefresh && refreshFailure is null,
                    after?.Snapshot,
                    refreshFailure is null ? error : new AggregateException("The write and independent reread or refresh failed.", refreshFailure, error),
                    []);
            }

            if (refreshFailure is not null)
            {
                return Result(
                    SecurityTemplateApplyStatus.PartialFailure,
                    didWrite,
                    writtenPaths.ToImmutableArray(),
                    backupFolder,
                    false,
                    after.Snapshot,
                    refreshFailure,
                    []);
            }

            return Result(
                didWrite ? SecurityTemplateApplyStatus.Applied : SecurityTemplateApplyStatus.NoOp,
                didWrite,
                writtenPaths.ToImmutableArray(),
                backupFolder,
                shouldRefresh,
                after.Snapshot,
                null,
                []);
        }
        catch (OperationCanceledException error)
        {
            return Result(SecurityTemplateApplyStatus.Cancelled, didWrite, writtenPaths.ToImmutableArray(), backupFolder, false, before, error, []);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Result(Classify(error), didWrite, writtenPaths.ToImmutableArray(), backupFolder, false, SafeReadSnapshot(), error, []);
        }
    }

    private ImmutableArray<SecurityTemplateValidationError> Validate(SecurityTemplateChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityTemplateValidationError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validator = SecurityTemplateDocument.CreateEmpty();
        foreach (var change in changes.Changes)
        {
            if (change?.Key is not { } key || !SecurityTemplateSettingKey.TryResolveEntryId(key.EntryId, out var captured) ||
                captured.Section != key.Section || !string.Equals(captured.NativeName, key.NativeName, StringComparison.OrdinalIgnoreCase) ||
                captured.RegistryKind != key.RegistryKind)
            {
                errors.Add(new SecurityTemplateValidationError(
                    change?.Key?.EntryId ?? string.Empty,
                    "UnknownSetting",
                    "The setting is outside the captured security-template catalog."));
                continue;
            }

            if (!seen.Add(key.EntryId))
            {
                errors.Add(new SecurityTemplateValidationError(key.EntryId, "DuplicateEdit", "A setting may appear only once in a change set."));
                continue;
            }

            try
            {
                switch (change)
                {
                    case SecurityTemplateSetValueChange set:
                        validator.Set(key, set.Value);
                        break;
                    case SecurityTemplateRemoveValueChange:
                        validator.Remove(key);
                        break;
                    default:
                        errors.Add(new SecurityTemplateValidationError(key.EntryId, "UnsupportedOperation", "The edit operation is not supported."));
                        break;
                }
            }
            catch (Exception error) when (error is ArgumentException or SecurityTemplateFormatException or FormatException or OverflowException)
            {
                errors.Add(new SecurityTemplateValidationError(key.EntryId, "InvalidValue", error.Message));
            }
        }

        return errors.ToImmutable();
    }

    private LoadedState ReadState(CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(_policy.GpoRoot);
        var templatePath = GpoFileNames.SecurityTemplatePath(root);
        var gptPath = GpoFileNames.GptIniPath(root);
        cancellationToken.ThrowIfCancellationRequested();
        var templateFile = ReadFile(templatePath, SecurityTemplateDocument.MaxBytes, root);
        cancellationToken.ThrowIfCancellationRequested();
        var gptFile = ReadFile(gptPath, GptIni.MaxBytes, root);

        SecurityTemplateDocument? templateDocument = null;
        Exception? templateError = templateFile.Error;
        if (templateError is null)
        {
            try
            {
                templateDocument = templateFile.Bytes is null
                    ? SecurityTemplateDocument.CreateEmpty()
                    : SecurityTemplateDocument.Parse(templateFile.Bytes);
            }
            catch (Exception error) when (error is SecurityTemplateFormatException or ArgumentException or IOException)
            {
                templateError = error;
            }
        }

        GptIni? gptIni = null;
        Exception? gptIniError = gptFile.Error;
        if (gptIniError is null)
        {
            try
            {
                gptIni = gptFile.Bytes is null ? GptIni.CreateNew() : GptIni.Parse(gptFile.Bytes);
            }
            catch (Exception error) when (error is GptIniFormatException or ArgumentException or IOException)
            {
                gptIniError = error;
            }
        }

        var entries = ImmutableArray.CreateBuilder<SecurityTemplateEntry>(SecurityTemplateSettingKey.All.Length);
        foreach (var key in SecurityTemplateSettingKey.All)
        {
            if (templateDocument is null)
            {
                entries.Add(new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Failed, false, null, templateError));
                continue;
            }

            try
            {
                entries.Add(templateDocument.ReadEntry(key));
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                entries.Add(new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Failed, false, null, error));
            }
        }

        var revision = Revision(templateFile, gptFile);
        var snapshot = new SecurityTemplateSnapshot(revision, templateFile.Exists, entries.ToImmutable(), templateError, gptIniError);
        return new LoadedState(templateFile, gptFile, templateDocument, gptIni, templateError, gptIniError, snapshot);
    }

    private GpoFileImage ReadFile(string path, int maxBytes, string root)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        if (!GpoPathChecks.IsUnder(fullRoot, fullPath))
        {
            return new GpoFileImage(fullPath, false, null, GpoPathChecks.Denied("Read", fullPath, "the fixed template file is outside the local GPO root"));
        }

        if (GpoPathChecks.HasReparsePoint(fullRoot, fullPath, includePath: true, includeBoundary: true))
        {
            return new GpoFileImage(fullPath, false, null, GpoPathChecks.Denied("Read", fullPath, "the fixed template path passes through a reparse point"));
        }

        if (Directory.Exists(fullPath))
        {
            return new GpoFileImage(fullPath, true, null, GpoPathChecks.Denied("Read", fullPath, "a directory exists where a template file is expected"));
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > maxBytes)
            {
                return new GpoFileImage(fullPath, true, null, new InvalidDataException($"'{fullPath}' is larger than the {maxBytes} byte read limit."));
            }

            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return new GpoFileImage(fullPath, true, bytes, null);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new GpoFileImage(fullPath, false, null, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new GpoFileImage(fullPath, true, null, GpoStoreException.FromIo("Read", fullPath, error));
        }
    }

    private bool MatchesExpectedFiles(LoadedState state, byte[] template, byte[] gpt) =>
        state.TemplateError is null && state.GptIniError is null &&
        state.TemplateFile.Bytes is not null && state.GptFile.Bytes is not null &&
        state.TemplateFile.Bytes.AsSpan().SequenceEqual(template) && state.GptFile.Bytes.AsSpan().SequenceEqual(gpt);

    private GpoFileImage ReadFileForComparison(string path) => ReadFile(path, path.EndsWith("gpt.ini", StringComparison.OrdinalIgnoreCase) ? GptIni.MaxBytes : SecurityTemplateDocument.MaxBytes, Path.GetFullPath(_policy.GpoRoot));

    private static string Revision(GpoFileImage template, GpoFileImage gpt)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(RevisionDomain);
        AppendFile(hash, "Machine\\Microsoft\\Windows NT\\SecEdit\\GptTmpl.inf", template);
        AppendFile(hash, "gpt.ini", gpt);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendFile(IncrementalHash hash, string name, GpoFileImage file)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(name));
        hash.AppendData([0]);
        if (file.Error is not null)
        {
            hash.AppendData(Encoding.UTF8.GetBytes("error:" + file.Error.GetType().FullName + ":" + file.Error.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)));
            hash.AppendData([0]);
            return;
        }

        hash.AppendData(file.Exists ? [1] : [0]);
        if (file.Bytes is null)
        {
            hash.AppendData([0]);
            return;
        }

        hash.AppendData([1]);
        Span<byte> length = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(length, file.Bytes.LongLength);
        hash.AppendData(length);
        hash.AppendData(file.Bytes);
    }

    private bool TryRefresh(out Exception? error)
    {
        try
        {
            _policy.Refresher.Refresh(GpoSide.Machine);
            _refreshPending = false;
            error = null;
            return true;
        }
        catch (Exception refreshError) when (refreshError is not OutOfMemoryException)
        {
            _refreshPending = true;
            error = refreshError;
            return false;
        }
    }

    private SecurityTemplateSnapshot? SafeReadSnapshot()
    {
        try
        {
            return ReadState(CancellationToken.None).Snapshot;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private LoadedState? SafeReadState()
    {
        try
        {
            return ReadState(CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static SecurityTemplateApplyStatus Classify(Exception error)
    {
        if (error is UnauthorizedAccessException ||
            error.HResult == unchecked((int)0x80070005) ||
            error is GpoStoreException { Win32Error: 5 })
        {
            return SecurityTemplateApplyStatus.AccessDenied;
        }

        return SecurityTemplateApplyStatus.Failed;
    }

    private static SecurityTemplateApplyResult Result(
        SecurityTemplateApplyStatus status,
        bool wrote,
        ImmutableArray<string> writtenPaths,
        string? backupFolder,
        bool refreshed,
        SecurityTemplateSnapshot? snapshot,
        Exception? error,
        ImmutableArray<SecurityTemplateValidationError> validationErrors) =>
        new(status, wrote, writtenPaths, backupFolder, refreshed, snapshot, error, validationErrors);

    private sealed record LoadedState(
        GpoFileImage TemplateFile,
        GpoFileImage GptFile,
        SecurityTemplateDocument? TemplateDocument,
        GptIni? GptIni,
        Exception? TemplateError,
        Exception? GptIniError,
        SecurityTemplateSnapshot Snapshot);
}
