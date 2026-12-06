using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.AuditPolicies;

/// <summary>
/// Typed local Machine-side MS-GPAC store. Its only setting file is the fixed advanced-audit audit.csv path; it edits
/// captured system subcategories and the two protocol global SACL values while retaining all other rows as opaque data.
/// </summary>
public sealed class AdvancedAuditPolicyStore
{
    private static readonly byte[] RevisionDomain = Encoding.UTF8.GetBytes("Bwc.Gpo.AdvancedAuditPolicyStore.v1\0");
    private readonly IGpoStorePolicy _policy;
    private readonly GpoStoreOptions _options;
    private readonly GpoFilePairTransaction _filePair;
    private readonly object _sessionGate = new();
    private bool _refreshPending;

    /// <summary>Creates a store bound to the explicit local Machine GPO policy supplied by the caller.</summary>
    /// <param name="policy">The fixed GPO root, write policy, lock, backup and refresher.</param>
    /// <param name="options">Shared GPO writer options; null selects defaults.</param>
    public AdvancedAuditPolicyStore(IGpoStorePolicy policy, GpoStoreOptions? options = null)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
#if BWC_E2E
        if (policy is not SandboxGpoStorePolicy)
        {
            throw new ArgumentException("The E2E advanced-audit store accepts only an explicit sandbox GPO policy.", nameof(policy));
        }
#endif
        _options = options ?? new GpoStoreOptions();
        _filePair = new GpoFilePairTransaction(policy, _options, ReadFileForComparison);
    }

    /// <summary>Reads the fixed audit.csv and gpt.ini files and exposes the closed typed catalog.</summary>
    /// <param name="cancellationToken">Checked before each fixed file is opened.</param>
    /// <returns>An immutable snapshot over file presence and bytes.</returns>
    public AdvancedAuditPolicySnapshot Read(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadState(cancellationToken).Snapshot;
    }

    /// <summary>Applies explicit typed edits against an exact snapshot revision.</summary>
    /// <param name="changes">A non-implicit, scoped change set.</param>
    /// <param name="cancellationToken">Checked before locking and before the first replacement.</param>
    /// <returns>The transaction result and an independent post-operation read when available.</returns>
    public AdvancedAuditApplyResult Apply(AdvancedAuditChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var validation = Validate(changes);
        if (validation.Length > 0)
        {
            return Result(AdvancedAuditApplyStatus.ValidationRefused, false, [], null, false, null, null, validation);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Result(AdvancedAuditApplyStatus.Cancelled, false, [], null, false, null, null, []);
        }

        lock (_sessionGate)
        {
            return ApplySession(changes, cancellationToken);
        }
    }

    private AdvancedAuditApplyResult ApplySession(AdvancedAuditChangeSet changes, CancellationToken cancellationToken)
    {
        var auditPath = GpoFileNames.AdvancedAuditPolicyPath(_policy.GpoRoot);
        var gptPath = GpoFileNames.GptIniPath(_policy.GpoRoot);
        string? backupFolder = null;
        var writtenPaths = new List<string>();
        var didWrite = false;
        AdvancedAuditPolicySnapshot? before = null;
        try
        {
            if (_options.Access is { IsReadOnly: true } access)
            {
                return Result(
                    AdvancedAuditApplyStatus.AccessDenied,
                    false,
                    [],
                    null,
                    false,
                    SafeReadSnapshot(),
                    new InvalidOperationException($"The local GPO editor is read-only ({string.Join(", ", access.Reasons)})."),
                    []);
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte[] desiredAudit;
            byte[] desiredGpt;
            GpoFileImage originalAudit;
            GpoFileImage originalGpt;
            bool shouldRefresh;

            using (WriteLock.Acquire(_policy, _options.LockTimeout))
            {
                var state = ReadState(cancellationToken);
                before = state.Snapshot;
                if (state.AuditError is not null || state.GptIniError is not null || state.Document is null || state.GptIni is null)
                {
                    var error = state.AuditError ?? state.GptIniError ?? new InvalidDataException("The fixed advanced-audit policy is not editable.");
                    return Result(
                        error is AdvancedAuditPolicyFormatException ? AdvancedAuditApplyStatus.ValidationRefused : Classify(error),
                        false,
                        [],
                        null,
                        false,
                        state.Snapshot,
                        error,
                        [new AdvancedAuditValidationError(string.Empty, "UnreadableStore", error.Message)]);
                }

                if (!string.Equals(changes.ExpectedRevision, state.Snapshot.Revision, StringComparison.Ordinal))
                {
                    return Result(AdvancedAuditApplyStatus.Stale, false, [], null, false, state.Snapshot, null, []);
                }

                originalAudit = state.AuditFile;
                originalGpt = state.GptFile;
                var document = state.Document;
                foreach (var change in changes.Changes)
                {
                    var existing = state.Snapshot.Get(change.Key);
                    if (existing.ReadStatus is AdvancedAuditReadStatus.Ambiguous or AdvancedAuditReadStatus.Failed or AdvancedAuditReadStatus.Unsupported)
                    {
                        var finding = new AdvancedAuditValidationError(change.Key.EntryId, "AmbiguousOrUnreadable", "This row is duplicated or malformed and cannot be edited safely.");
                        return Result(AdvancedAuditApplyStatus.ValidationRefused, false, [], null, false, state.Snapshot, existing.Error, [finding]);
                    }

                    switch (change)
                    {
                        case AdvancedAuditSetSystemChange set when existing.Value is AdvancedAuditSystemValue current && current.Setting == set.SystemValue.Setting:
                            break;
                        case AdvancedAuditSetSystemChange set:
                            document.SetSystem(set.Key, set.SystemValue);
                            break;
                        case AdvancedAuditSetSaclChange set when existing.Value is AdvancedAuditSddlValue current && string.Equals(current.Sddl, set.SaclValue.Sddl, StringComparison.Ordinal):
                            break;
                        case AdvancedAuditSetSaclChange set:
                            document.SetSddl(set.Key, set.SaclValue);
                            break;
                        case AdvancedAuditRemoveChange:
                            document.Remove(change.Key);
                            break;
                    }
                }

                if (!document.HasChanges)
                {
                    shouldRefresh = _refreshPending;
                    if (!shouldRefresh)
                    {
                        return Result(AdvancedAuditApplyStatus.NoOp, false, [], null, false, state.Snapshot, null, []);
                    }

                    desiredAudit = originalAudit.Bytes ?? [];
                    desiredGpt = originalGpt.Bytes ?? [];
                }
                else
                {
                    var gptIni = state.GptIni;
                    try
                    {
                        gptIni.EnsureAdvancedAuditExtensionPair();
                        gptIni.BumpVersion(GpoSide.Machine);
                    }
                    catch (GptIniFormatException error)
                    {
                        return Result(AdvancedAuditApplyStatus.ValidationRefused, false, [], null, false, state.Snapshot, error, []);
                    }

                    desiredAudit = document.ToBytes();
                    desiredGpt = gptIni.ToBytes();
                    shouldRefresh = true;
                    var pairResult = _filePair.WritePair(originalAudit, desiredAudit, originalGpt, desiredGpt, _options.LockTimeout, cancellationToken);
                    backupFolder = pairResult.BackupFolder;
                    didWrite = pairResult.DidWrite;
                    writtenPaths.AddRange(pairResult.WrittenPaths);
                    if (pairResult.Status == GpoFilePairWriteStatus.CancelledBeforeWrite)
                    {
                        return Result(AdvancedAuditApplyStatus.Cancelled, false, [], backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.StaleBeforeWrite)
                    {
                        return Result(AdvancedAuditApplyStatus.Stale, false, [], backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.FailedBeforeWrite)
                    {
                        return Result(Classify(pairResult.Error ?? new IOException("The audit file pair was not written.")), false, [], backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.PartialFailure)
                    {
                        return Result(AdvancedAuditApplyStatus.PartialFailure, true, writtenPaths.ToImmutableArray(), backupFolder, false, SafeReadSnapshot(), pairResult.Error, []);
                    }

                    if (pairResult.Status == GpoFilePairWriteStatus.RolledBack)
                    {
                        _refreshPending = true;
                        var refreshedRollback = TryRefresh(out var refreshError);
                        var rollbackSnapshot = SafeReadSnapshot();
                        if (!refreshedRollback)
                        {
                            return Result(
                                AdvancedAuditApplyStatus.PartialFailure,
                                true,
                                writtenPaths.ToImmutableArray(),
                                backupFolder,
                                false,
                                rollbackSnapshot,
                                new AggregateException("The write failed; files were restored but policy refresh failed.", pairResult.Error!, refreshError!),
                                []);
                        }

                        return Result(AdvancedAuditApplyStatus.RolledBack, true, writtenPaths.ToImmutableArray(), backupFolder, true, rollbackSnapshot, pairResult.Error, []);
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
                    refreshFailure is null ? AdvancedAuditApplyStatus.NoOp : AdvancedAuditApplyStatus.PartialFailure,
                    false,
                    [],
                    null,
                    shouldRefresh && refreshFailure is null,
                    SafeReadSnapshot(),
                    refreshFailure,
                    []);
            }

            var after = SafeReadState();
            if (after is null || !MatchesExpectedFiles(after, desiredAudit, desiredGpt))
            {
                var error = after is null
                    ? new IOException("The advanced-audit files could not be independently reread.")
                    : new IOException("The saved audit.csv and gpt.ini bytes differ from the requested file pair on independent reread.");
                return Result(
                    AdvancedAuditApplyStatus.PartialFailure,
                    didWrite,
                    writtenPaths.ToImmutableArray(),
                    backupFolder,
                    shouldRefresh && refreshFailure is null,
                    after?.Snapshot,
                    refreshFailure is null ? error : new AggregateException("The save and independent reread or refresh failed.", refreshFailure, error),
                    []);
            }

            if (refreshFailure is not null)
            {
                return Result(AdvancedAuditApplyStatus.PartialFailure, didWrite, writtenPaths.ToImmutableArray(), backupFolder, false, after.Snapshot, refreshFailure, []);
            }

            return Result(AdvancedAuditApplyStatus.Applied, true, writtenPaths.ToImmutableArray(), backupFolder, shouldRefresh, after.Snapshot, null, []);
        }
        catch (OperationCanceledException error)
        {
            return Result(AdvancedAuditApplyStatus.Cancelled, didWrite, writtenPaths.ToImmutableArray(), backupFolder, false, before, error, []);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Result(Classify(error), didWrite, writtenPaths.ToImmutableArray(), backupFolder, false, SafeReadSnapshot(), error, []);
        }
    }

    private ImmutableArray<AdvancedAuditValidationError> Validate(AdvancedAuditChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<AdvancedAuditValidationError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validator = AdvancedAuditPolicyDocument.CreateEmpty();
        foreach (var change in changes.Changes)
        {
            if (change?.Key is not { } key)
            {
                errors.Add(new AdvancedAuditValidationError(string.Empty, "UnknownSetting", "A change must name one fixed audit setting."));
                continue;
            }

            AdvancedAuditSettingKey captured;
            try
            {
                captured = AdvancedAuditSettingKey.Resolve(key.EntryId);
            }
            catch (ArgumentException)
            {
                errors.Add(new AdvancedAuditValidationError(key.EntryId, "UnknownSetting", "The setting is outside the captured advanced-audit catalog."));
                continue;
            }

            if (captured.Kind != key.Kind || !string.Equals(captured.SubcategoryGuid, key.SubcategoryGuid, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new AdvancedAuditValidationError(key.EntryId, "UnknownSetting", "The setting key does not match the closed catalog."));
                continue;
            }

            if (!seen.Add(captured.EntryId))
            {
                errors.Add(new AdvancedAuditValidationError(captured.EntryId, "DuplicateEdit", "A setting may appear only once in a change set."));
                continue;
            }

            try
            {
                switch (change)
                {
                    case AdvancedAuditSetSystemChange set when captured.Kind == AdvancedAuditSettingKind.SystemSubcategory && set.SystemValue is not null:
                        validator.SetSystem(captured, set.SystemValue);
                        break;
                    case AdvancedAuditSetSaclChange set when captured.Kind == AdvancedAuditSettingKind.GlobalSacl && set.SaclValue is not null:
                        validator.SetSddl(captured, set.SaclValue);
                        break;
                    case AdvancedAuditRemoveChange:
                        validator.Remove(captured);
                        break;
                    default:
                        errors.Add(new AdvancedAuditValidationError(captured.EntryId, "UnsupportedOperation", "The operation and value type do not match the selected setting."));
                        break;
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or AdvancedAuditPolicyFormatException or ArgumentOutOfRangeException)
            {
                errors.Add(new AdvancedAuditValidationError(captured.EntryId, "InvalidValue", error.Message));
            }
        }

        return errors.ToImmutable();
    }

    private LoadedState ReadState(CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(_policy.GpoRoot);
        var auditPath = GpoFileNames.AdvancedAuditPolicyPath(root);
        var gptPath = GpoFileNames.GptIniPath(root);
        cancellationToken.ThrowIfCancellationRequested();
        var auditFile = ReadFile(auditPath, AdvancedAuditPolicyDocument.MaxBytes, root);
        cancellationToken.ThrowIfCancellationRequested();
        var gptFile = ReadFile(gptPath, GptIni.MaxBytes, root);

        AdvancedAuditPolicyDocument? document = null;
        Exception? auditError = auditFile.Error;
        if (auditError is null)
        {
            try
            {
                document = auditFile.Bytes is null ? AdvancedAuditPolicyDocument.CreateEmpty() : AdvancedAuditPolicyDocument.Parse(auditFile.Bytes);
            }
            catch (Exception error) when (error is AdvancedAuditPolicyFormatException or ArgumentException or IOException)
            {
                auditError = error;
            }
        }

        GptIni? gptIni = null;
        Exception? gptError = gptFile.Error;
        if (gptError is null)
        {
            try
            {
                gptIni = gptFile.Bytes is null ? GptIni.CreateNew() : GptIni.Parse(gptFile.Bytes);
            }
            catch (Exception error) when (error is GptIniFormatException or ArgumentException or IOException)
            {
                gptError = error;
            }
        }

        var entries = document?.ReadEntries(auditError) ?? AdvancedAuditSettingKey.All
            .Select(key => new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, false, null, auditError))
            .ToImmutableArray();
        var rawRows = auditError is null && document is not null ? document.RawRows : ImmutableArray<string>.Empty;
        var revision = Revision(auditFile, gptFile);
        var snapshot = new AdvancedAuditPolicySnapshot(revision, auditFile.Exists, gptFile.Exists, entries, rawRows, auditError, gptError);
        return new LoadedState(auditFile, gptFile, document, gptIni, auditError, gptError, snapshot);
    }

    private GpoFileImage ReadFile(string path, int maxBytes, string root)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var fullPath = Path.GetFullPath(path);
        if (!GpoPathChecks.IsUnder(fullRoot, fullPath))
        {
            return new GpoFileImage(fullPath, false, null, GpoPathChecks.Denied("Read", fullPath, "the fixed advanced-audit file is outside the local GPO root"));
        }

        if (GpoPathChecks.HasReparsePoint(fullRoot, fullPath, includePath: true, includeBoundary: true))
        {
            return new GpoFileImage(fullPath, false, null, GpoPathChecks.Denied("Read", fullPath, "the fixed advanced-audit path passes through a reparse point"));
        }

        if (Directory.Exists(fullPath))
        {
            return new GpoFileImage(fullPath, true, null, GpoPathChecks.Denied("Read", fullPath, "a directory exists where audit.csv is expected"));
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

    private GpoFileImage ReadFileForComparison(string path) => ReadFile(
        path,
        path.EndsWith(GpoFileNames.GptIniFile, StringComparison.OrdinalIgnoreCase) ? GptIni.MaxBytes : AdvancedAuditPolicyDocument.MaxBytes,
        Path.GetFullPath(_policy.GpoRoot));

    private static bool MatchesExpectedFiles(LoadedState state, byte[] audit, byte[] gpt) =>
        state.AuditError is null && state.GptIniError is null &&
        state.AuditFile.Exists && state.AuditFile.Bytes is not null && state.GptFile.Exists && state.GptFile.Bytes is not null &&
        state.AuditFile.Bytes.AsSpan().SequenceEqual(audit) && state.GptFile.Bytes.AsSpan().SequenceEqual(gpt);

    private static string Revision(GpoFileImage audit, GpoFileImage gpt)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(RevisionDomain);
        AppendFile(hash, GpoFileNames.AdvancedAuditPolicyRelativePath, audit);
        AppendFile(hash, GpoFileNames.GptIniFile, gpt);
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

    private AdvancedAuditPolicySnapshot? SafeReadSnapshot()
    {
        try { return ReadState(CancellationToken.None).Snapshot; }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    private LoadedState? SafeReadState()
    {
        try { return ReadState(CancellationToken.None); }
        catch (Exception error) when (error is not OutOfMemoryException) { return null; }
    }

    private static AdvancedAuditApplyStatus Classify(Exception error)
    {
        if (error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005) || error is GpoStoreException { Win32Error: 5 })
        {
            return AdvancedAuditApplyStatus.AccessDenied;
        }

        return AdvancedAuditApplyStatus.Failed;
    }

    private static AdvancedAuditApplyResult Result(
        AdvancedAuditApplyStatus status,
        bool wrote,
        ImmutableArray<string> writtenPaths,
        string? backupFolder,
        bool refreshed,
        AdvancedAuditPolicySnapshot? snapshot,
        Exception? error,
        ImmutableArray<AdvancedAuditValidationError> validationErrors) =>
        new(status, wrote, writtenPaths, backupFolder, refreshed, snapshot, error, validationErrors);

    private sealed record LoadedState(
        GpoFileImage AuditFile,
        GpoFileImage GptFile,
        AdvancedAuditPolicyDocument? Document,
        GptIni? GptIni,
        Exception? AuditError,
        Exception? GptIniError,
        AdvancedAuditPolicySnapshot Snapshot);
}
