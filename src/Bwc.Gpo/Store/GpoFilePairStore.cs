using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Bwc.Gpo.Store;

/// <summary>An editable model of one setting file.</summary>
internal interface IGpoSettingDocument
{
    /// <summary>True when the text differs from the text that was read.</summary>
    bool HasChanges { get; }

    /// <summary>The bytes to write.</summary>
    byte[] ToBytes();
}

/// <summary>What one read of the file pair found.</summary>
/// <param name="Revision">A hash over the presence and the bytes of both files.</param>
/// <param name="SettingFile">The setting file as read.</param>
/// <param name="GptFile">The version file as read.</param>
/// <param name="Document">The model; empty for a missing file, null when the file could not be read.</param>
/// <param name="GptIni">The version model; new for a missing file, null when the file could not be read.</param>
/// <param name="SettingError">Why there is no model.</param>
/// <param name="GptIniError">Why there is no version model.</param>
internal sealed record GpoFilePairContent<TDocument>(
    string Revision,
    GpoFileImage SettingFile,
    GpoFileImage GptFile,
    TDocument? Document,
    GptIni? GptIni,
    Exception? SettingError,
    Exception? GptIniError);

/// <summary>What a store says about its setting file.</summary>
/// <param name="Name">The name of the setting for error texts.</param>
/// <param name="RevisionDomain">Keeps the revisions of two stores apart.</param>
/// <param name="RelativePath">The path of the setting file below the GPO root.</param>
/// <param name="MaxBytes">The read limit of the setting file.</param>
/// <param name="CreateEmpty">Makes the model of a missing file.</param>
/// <param name="Parse">Makes the model of an existing file.</param>
/// <param name="IsFormatError">True for the exception <paramref name="Parse"/> throws for a damaged file.</param>
/// <param name="Describe">Makes the snapshot that callers see.</param>
/// <param name="EnsureExtensionPair">Lists the extension of the setting file in the version file.</param>
internal sealed record GpoFilePairFormat<TDocument, TSnapshot>(
    string Name,
    string RevisionDomain,
    string RelativePath,
    int MaxBytes,
    Func<TDocument> CreateEmpty,
    Func<byte[], TDocument> Parse,
    Func<Exception, bool> IsFormatError,
    Func<GpoFilePairContent<TDocument>, TSnapshot> Describe,
    Action<GptIni> EnsureExtensionPair);

/// <summary>How a save of the file pair ended.</summary>
internal enum GpoFilePairSaveStatus
{
    Applied,
    NoOp,

    /// <summary>The edit refused the content, or the extension line of the version file is damaged.</summary>
    Refused,

    /// <summary>One of the files could not be read, so nothing was edited.</summary>
    Unreadable,
    Stale,
    Cancelled,
    AccessDenied,
    RolledBack,
    PartialFailure,
    Failed,
}

/// <summary>The result of one save.</summary>
/// <param name="Status">How the save ended.</param>
/// <param name="Wrote">Whether a file was replaced, also when it was restored after that.</param>
/// <param name="WrittenPaths">The paths written or restored, in order.</param>
/// <param name="BackupFolder">The backup folder that this save made.</param>
/// <param name="Refreshed">Whether the policy refresh ran without an error.</param>
/// <param name="Snapshot">The files after the save, when they could be read.</param>
/// <param name="Error">What went wrong.</param>
internal sealed record GpoFilePairSave<TSnapshot>(
    GpoFilePairSaveStatus Status,
    bool Wrote,
    ImmutableArray<string> WrittenPaths,
    string? BackupFolder,
    bool Refreshed,
    TSnapshot? Snapshot,
    Exception? Error)
    where TSnapshot : class;

internal static class GpoFilePairErrors
{
    /// <summary>The status of an error that stopped a read or a save.</summary>
    internal static GpoFilePairSaveStatus Classify(Exception error) =>
        error is UnauthorizedAccessException || error.HResult == unchecked((int)0x80070005) || error is GpoStoreException { Win32Error: 5 }
            ? GpoFilePairSaveStatus.AccessDenied
            : GpoFilePairSaveStatus.Failed;
}

/// <summary>
/// The read and save order of a store with one setting file plus gpt.ini: take the lock, read, compare the revision, edit,
/// back up, write both files or restore both, reread, free the lock, refresh. The cases are in
/// docs/failure-modes/secpol-security-template.md and secpol-advanced-audit-store.md.
/// </summary>
internal sealed class GpoFilePairStore<TDocument, TSnapshot>
    where TDocument : class, IGpoSettingDocument
    where TSnapshot : class
{
    private readonly IGpoStorePolicy _policy;
    private readonly GpoStoreOptions _options;
    private readonly GpoFilePairFormat<TDocument, TSnapshot> _format;
    private readonly GpoFilePairTransaction _transaction;
    private readonly object _sessionGate = new();

    /// <summary>A write reached disk and its refresh did not run yet, so the next save must refresh.</summary>
    private bool _refreshPending;

    internal GpoFilePairStore(IGpoStorePolicy policy, GpoStoreOptions? options, GpoFilePairFormat<TDocument, TSnapshot> format)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
#if BWC_E2E
        if (policy is not SandboxGpoStorePolicy)
        {
            throw new ArgumentException($"The E2E {format.Name} store accepts only an explicit sandbox GPO policy.", nameof(policy));
        }
#endif
        _options = options ?? new GpoStoreOptions();
        _format = format;
        _transaction = new GpoFilePairTransaction(policy, _options, ReadFile);
    }

    internal TSnapshot Read(CancellationToken cancellationToken) => Load(cancellationToken).Snapshot;

    /// <summary>Runs one save.</summary>
    /// <param name="expectedRevision">The revision that the edit was made for.</param>
    /// <param name="edit">Changes the model. It returns false to refuse the edit; nothing is written then.</param>
    /// <param name="cancellationToken">Checked up to the first file replacement; a started save always ends.</param>
    internal GpoFilePairSave<TSnapshot> Apply(string expectedRevision, Func<TDocument, TSnapshot, bool> edit, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return NotWritten(GpoFilePairSaveStatus.Cancelled, null, null);
        }

        lock (_sessionGate)
        {
            return ApplySession(expectedRevision, edit, cancellationToken);
        }
    }

    private GpoFilePairSave<TSnapshot> ApplySession(string expectedRevision, Func<TDocument, TSnapshot, bool> edit, CancellationToken cancellationToken)
    {
        GpoFilePairWriteResult? written = null;
        TSnapshot? before = null;
        try
        {
            if (_options.Access is { IsReadOnly: true } access)
            {
                var error = new InvalidOperationException($"The local GPO editor is read-only ({string.Join(", ", access.Reasons)}).");
                return NotWritten(GpoFilePairSaveStatus.AccessDenied, SafeLoad()?.Snapshot, error);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Loaded? after = null;
            byte[] desiredSetting = [];
            byte[] desiredGpt = [];
            using (WriteLock.Acquire(_policy, _options.LockTimeout))
            {
                var (content, snapshot) = Load(cancellationToken);
                before = snapshot;
                if (content.Document is not { } document || content.GptIni is not { } gptIni)
                {
                    return NotWritten(GpoFilePairSaveStatus.Unreadable, snapshot, content.SettingError ?? content.GptIniError);
                }

                if (!string.Equals(expectedRevision, content.Revision, StringComparison.Ordinal))
                {
                    return NotWritten(GpoFilePairSaveStatus.Stale, snapshot, null);
                }

                if (!edit(document, snapshot))
                {
                    return NotWritten(GpoFilePairSaveStatus.Refused, snapshot, null);
                }

                if (document.HasChanges)
                {
                    try
                    {
                        _format.EnsureExtensionPair(gptIni);
                        gptIni.BumpVersion(GpoSide.Machine);
                    }
                    catch (GptIniFormatException error)
                    {
                        return NotWritten(GpoFilePairSaveStatus.Refused, snapshot, error);
                    }

                    desiredSetting = document.ToBytes();
                    desiredGpt = gptIni.ToBytes();
                    written = _transaction.WritePair(content.SettingFile, desiredSetting, content.GptFile, desiredGpt, cancellationToken);
                    if (Unfinished(written) is { } unfinished)
                    {
                        return Result(unfinished, written, false, SafeLoad()?.Snapshot, written.Error);
                    }

                    // Reread while the lock is held: a save of another editor after it must not look like a failure of this one.
                    _refreshPending = true;
                    after = SafeLoad();
                }
                else if (!_refreshPending)
                {
                    return NotWritten(GpoFilePairSaveStatus.NoOp, snapshot, null);
                }
            }

            var refreshError = TryRefresh();
            var refreshed = refreshError is null;
            if (written is null)
            {
                return Result(
                    refreshed ? GpoFilePairSaveStatus.NoOp : GpoFilePairSaveStatus.PartialFailure, null, refreshed, SafeLoad()?.Snapshot, refreshError);
            }

            if (written.Status == GpoFilePairWriteStatus.RolledBack)
            {
                return Result(
                    GpoFilePairSaveStatus.RolledBack,
                    written,
                    refreshed,
                    after?.Snapshot,
                    refreshError is null
                        ? written.Error
                        : new AggregateException("The write failed and the files were restored, but the policy refresh failed.", written.Error!, refreshError));
            }

            var mismatch = after is null ? new IOException($"The saved {_format.Name} files could not be independently reread.")
                : !Holds(after.Content, desiredSetting, desiredGpt) ? new IOException($"The saved {_format.Name} bytes differ from the requested file pair on independent reread.")
                : null;
            if (mismatch is not null)
            {
                return Result(
                    GpoFilePairSaveStatus.PartialFailure,
                    written,
                    refreshed,
                    after?.Snapshot,
                    refreshError is null ? mismatch : new AggregateException("The write and independent reread or refresh failed.", refreshError, mismatch));
            }

            return Result(refreshed ? GpoFilePairSaveStatus.Applied : GpoFilePairSaveStatus.PartialFailure, written, refreshed, after!.Snapshot, refreshError);
        }
        catch (OperationCanceledException error)
        {
            return Result(GpoFilePairSaveStatus.Cancelled, written, false, before, error);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Result(GpoFilePairErrors.Classify(error), written, false, SafeLoad()?.Snapshot, error);
        }
    }

    /// <summary>The status of a write that neither completed nor restored both files; null for the other two.</summary>
    private static GpoFilePairSaveStatus? Unfinished(GpoFilePairWriteResult written) => written.Status switch
    {
        GpoFilePairWriteStatus.Completed or GpoFilePairWriteStatus.RolledBack => null,
        GpoFilePairWriteStatus.CancelledBeforeWrite => GpoFilePairSaveStatus.Cancelled,
        GpoFilePairWriteStatus.StaleBeforeWrite => GpoFilePairSaveStatus.Stale,
        GpoFilePairWriteStatus.FailedBeforeWrite => GpoFilePairErrors.Classify(written.Error!),
        _ => GpoFilePairSaveStatus.PartialFailure,
    };

    private static GpoFilePairSave<TSnapshot> NotWritten(GpoFilePairSaveStatus status, TSnapshot? snapshot, Exception? error) =>
        new(status, false, [], null, false, snapshot, error);

    private static GpoFilePairSave<TSnapshot> Result(
        GpoFilePairSaveStatus status, GpoFilePairWriteResult? written, bool refreshed, TSnapshot? snapshot, Exception? error) =>
        new(status, written?.DidWrite ?? false, written is null ? [] : [.. written.WrittenPaths], written?.BackupFolder, refreshed, snapshot, error);

    private Exception? TryRefresh()
    {
        try
        {
            _policy.Refresher.Refresh(GpoSide.Machine);
            _refreshPending = false;
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return error;
        }
    }

    private Loaded? SafeLoad()
    {
        try
        {
            return Load(CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private Loaded Load(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var settingFile = ReadFile(Path.Combine(Path.GetFullPath(_policy.GpoRoot), _format.RelativePath));
        cancellationToken.ThrowIfCancellationRequested();
        var gptFile = ReadFile(GpoFileNames.GptIniPath(Path.GetFullPath(_policy.GpoRoot)));

        var (document, settingError) = Model(settingFile, _format.CreateEmpty, _format.Parse, _format.IsFormatError);
        var (gptIni, gptIniError) = Model(gptFile, GptIni.CreateNew, bytes => GptIni.Parse(bytes), error => error is GptIniFormatException);
        var content = new GpoFilePairContent<TDocument>(Revision(settingFile, gptFile), settingFile, gptFile, document, gptIni, settingError, gptIniError);
        return new Loaded(content, _format.Describe(content));
    }

    private static (T? Model, Exception? Error) Model<T>(GpoFileImage file, Func<T> createEmpty, Func<byte[], T> parse, Func<Exception, bool> isFormatError)
        where T : class
    {
        if (file.Error is not null)
        {
            return (null, file.Error);
        }

        try
        {
            return (file.Bytes is null ? createEmpty() : parse(file.Bytes), null);
        }
        catch (Exception error) when (isFormatError(error) || error is ArgumentException or IOException)
        {
            return (null, error);
        }
    }

    private GpoFileImage ReadFile(string path)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_policy.GpoRoot));
        var fullPath = Path.GetFullPath(path);
        if (!GpoPathChecks.IsUnder(fullRoot, fullPath))
        {
            return new GpoFileImage(fullPath, false, null, GpoPathChecks.Denied("Read", fullPath, $"the fixed {_format.Name} file is outside the local GPO root"));
        }

        if (GpoPathChecks.HasReparsePoint(fullRoot, fullPath, includePath: true, includeBoundary: true))
        {
            return new GpoFileImage(fullPath, false, null, GpoPathChecks.Denied("Read", fullPath, $"the fixed {_format.Name} path passes through a reparse point"));
        }

        if (Directory.Exists(fullPath))
        {
            return new GpoFileImage(fullPath, true, null, GpoPathChecks.Denied("Read", fullPath, "a directory exists where a file is expected"));
        }

        try
        {
            var maxBytes = Path.GetFileName(fullPath).Equals(GpoFileNames.GptIniFile, StringComparison.OrdinalIgnoreCase) ? GptIni.MaxBytes : _format.MaxBytes;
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

    private static bool Holds(GpoFilePairContent<TDocument> content, byte[] setting, byte[] gpt) =>
        content.SettingError is null && content.GptIniError is null &&
        content.SettingFile.Bytes is { } settingBytes && settingBytes.AsSpan().SequenceEqual(setting) &&
        content.GptFile.Bytes is { } gptBytes && gptBytes.AsSpan().SequenceEqual(gpt);

    private string Revision(GpoFileImage setting, GpoFileImage gpt)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(_format.RevisionDomain + "\0"));
        AppendFile(hash, _format.RelativePath, setting);
        AppendFile(hash, GpoFileNames.GptIniFile, gpt);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendFile(IncrementalHash hash, string name, GpoFileImage file)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(name + "\0"));
        if (file.Error is { } error)
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"error:{error.GetType().FullName}:{error.HResult.ToString("X8", CultureInfo.InvariantCulture)}\0"));
            return;
        }

        if (file.Bytes is not { } bytes)
        {
            hash.AppendData([0, 0]);
            return;
        }

        hash.AppendData([1, 1]);
        Span<byte> length = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(length, bytes.LongLength);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private sealed record Loaded(GpoFilePairContent<TDocument> Content, TSnapshot Snapshot);
}
