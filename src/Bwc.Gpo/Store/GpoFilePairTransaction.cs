namespace Bwc.Gpo.Store;

internal sealed record GpoFileImage(string Path, bool Exists, byte[]? Bytes, Exception? Error);

internal enum GpoFilePairWriteStatus
{
    Completed,
    StaleBeforeWrite,
    FailedBeforeWrite,
    CancelledBeforeWrite,
    RolledBack,
    PartialFailure,
}

internal sealed record GpoFilePairWriteResult(
    GpoFilePairWriteStatus Status,
    bool DidWrite,
    IReadOnlyList<string> WrittenPaths,
    string? BackupFolder,
    Exception? Error);

/// <summary>
/// Shared two-file GPO transaction for a fixed setting file plus gpt.ini. All replacement, backup, and recovery calls
/// remain in GpoFileWriter. The owning store supplies its fixed-path, reparse-checked reread function.
/// </summary>
internal sealed class GpoFilePairTransaction
{
    private readonly GpoFileWriter _writer;
    private readonly GpoStoreOptions _options;
    private readonly Func<string, GpoFileImage> _readCurrent;
    private List<Replacement>? _active;
    private Replacement? _pending;
    private bool _backedUp;

    internal GpoFilePairTransaction(
        IGpoStorePolicy policy,
        GpoStoreOptions options,
        Func<string, GpoFileImage> readCurrent)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _readCurrent = readCurrent ?? throw new ArgumentNullException(nameof(readCurrent));
        _writer = new GpoFileWriter(policy, ObserveWrite)
        {
            RetryCount = options.WriteRetryCount,
            RetryDelay = options.WriteRetryDelay,
        };
    }

    internal GpoFilePairWriteResult WritePair(
        GpoFileImage firstOriginal,
        byte[] firstDesired,
        GpoFileImage secondOriginal,
        byte[] secondDesired,
        TimeSpan lockTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(firstOriginal);
        ArgumentNullException.ThrowIfNull(firstDesired);
        ArgumentNullException.ThrowIfNull(secondOriginal);
        ArgumentNullException.ThrowIfNull(secondDesired);
        if (firstOriginal.Error is not null || secondOriginal.Error is not null ||
            firstOriginal.Bytes is null && firstOriginal.Exists || secondOriginal.Bytes is null && secondOriginal.Exists)
        {
            throw new InvalidOperationException("Both original GPO file states must be readable before a replacement.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        _writer.EnsureWritable(firstOriginal.Path);
        _writer.EnsureWritable(secondOriginal.Path);
        cancellationToken.ThrowIfCancellationRequested();
        string? backupFolder = null;
        if (!_backedUp)
        {
            backupFolder = _writer.BackupFiles([firstOriginal.Path, secondOriginal.Path]);
            _backedUp = true;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new GpoFilePairWriteResult(
                GpoFilePairWriteStatus.CancelledBeforeWrite,
                false,
                [],
                backupFolder,
                new OperationCanceledException(cancellationToken));
        }

        var replacements = new List<Replacement>();
        _active = replacements;
        var writtenPaths = new List<string>();
        try
        {
            Replace(firstOriginal.Path, firstDesired, firstOriginal, secondOriginal, null);
            Replace(secondOriginal.Path, secondDesired, secondOriginal, firstOriginal, firstDesired);
            writtenPaths.AddRange(replacements.Select(item => item.Path));
            return new GpoFilePairWriteResult(GpoFilePairWriteStatus.Completed, replacements.Count > 0, writtenPaths, backupFolder, null);
        }
        catch (Exception writeError) when (writeError is not OutOfMemoryException)
        {
            foreach (var replacement in replacements)
            {
                if (!writtenPaths.Contains(replacement.Path, StringComparer.OrdinalIgnoreCase))
                {
                    writtenPaths.Add(replacement.Path);
                }
            }

            var didWrite = replacements.Count > 0;
            if (!didWrite)
            {
                return new GpoFilePairWriteResult(
                    writeError is ConcurrentGpoFileChangeException ? GpoFilePairWriteStatus.StaleBeforeWrite : GpoFilePairWriteStatus.FailedBeforeWrite,
                    false,
                    writtenPaths,
                    backupFolder,
                    writeError);
            }

            var rollbackErrors = Restore(replacements, writtenPaths);
            var exactRollback = rollbackErrors.Count == 0 &&
                StateEquals(_readCurrent(firstOriginal.Path), firstOriginal) &&
                StateEquals(_readCurrent(secondOriginal.Path), secondOriginal);
            if (exactRollback)
            {
                return new GpoFilePairWriteResult(
                    GpoFilePairWriteStatus.RolledBack,
                    true,
                    writtenPaths,
                    backupFolder,
                    writeError);
            }

            Exception error = rollbackErrors.Count > 0
                ? new AggregateException("The GPO file-pair write failed; recovery preserved any divergent bytes and could not verify full restoration.", [writeError, .. rollbackErrors])
                : new AggregateException(
                    "The GPO file-pair write failed; recovery preserved divergent bytes that no longer matched this operation's output.",
                    writeError,
                    new IOException("The original file-pair state did not match after selective recovery."));
            return new GpoFilePairWriteResult(GpoFilePairWriteStatus.PartialFailure, true, writtenPaths, backupFolder, error);
        }
        finally
        {
            _active = null;
            _pending = null;
        }
    }

    private void Replace(
        string path,
        byte[] desired,
        GpoFileImage original,
        GpoFileImage otherOriginal,
        byte[]? otherDesired)
    {
        VerifyExpected(path, original, desired: null);
        VerifyExpected(otherOriginal.Path, otherOriginal, otherDesired);
        var replacement = new Replacement(Path.GetFullPath(path), original, desired);
        _pending = replacement;
        _writer.WriteAtomic(path, desired);
        _pending = null;
    }

    private void VerifyExpected(string path, GpoFileImage original, byte[]? desired)
    {
        var current = _readCurrent(path);
        var expected = desired is null
            ? original
            : new GpoFileImage(Path.GetFullPath(path), true, desired, null);
        if (!StateEquals(current, expected))
        {
            throw new ConcurrentGpoFileChangeException(Path.GetFullPath(path));
        }
    }

    private List<Exception> Restore(IReadOnlyList<Replacement> replacements, List<string> writtenPaths)
    {
        var errors = new List<Exception>();
        foreach (var replacement in replacements.Reverse())
        {
            var current = _readCurrent(replacement.Path);
            if (StateEquals(current, replacement.Original))
            {
                continue;
            }

            if (!current.Exists || current.Bytes is null || !current.Bytes.AsSpan().SequenceEqual(replacement.Desired))
            {
                errors.Add(new IOException($"Rollback preserved divergent bytes at '{replacement.Path}' because they no longer matched this operation's replacement."));
                continue;
            }

            try
            {
                if (replacement.Original.Bytes is null)
                {
                    _writer.DeleteFile(replacement.Path);
                }
                else
                {
                    _writer.WriteAtomic(replacement.Path, replacement.Original.Bytes);
                }

                writtenPaths.Add(replacement.Path);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (StateEquals(_readCurrent(replacement.Path), replacement.Original))
                {
                    // A test observer can throw after the writer has already completed its restore.
                    writtenPaths.Add(replacement.Path);
                }
                else
                {
                    errors.Add(error);
                }
            }
        }

        foreach (var replacement in replacements)
        {
            if (!StateEquals(_readCurrent(replacement.Path), replacement.Original))
            {
                errors.Add(new IOException($"Rollback verification failed for '{replacement.Path}'."));
            }
        }

        return errors;
    }

    private void ObserveWrite(GpoWriteEvent writeEvent)
    {
        if (writeEvent.Kind == GpoWriteKind.FileWritten && _pending is { } replacement &&
            _active is { } active &&
            string.Equals(Path.GetFullPath(writeEvent.Path), replacement.Path, StringComparison.OrdinalIgnoreCase))
        {
            active.Add(replacement);
        }

        _options.WriteObserver?.Invoke(writeEvent);
    }

    private static bool StateEquals(GpoFileImage left, GpoFileImage right) =>
        left.Error is null && right.Error is null && left.Exists == right.Exists &&
        (left.Bytes is null && right.Bytes is null || left.Bytes is not null && right.Bytes is not null && left.Bytes.AsSpan().SequenceEqual(right.Bytes));

    private sealed record Replacement(string Path, GpoFileImage Original, byte[] Desired);

    private sealed class ConcurrentGpoFileChangeException(string path)
        : IOException($"'{path}' changed after the snapshot was read; the newer bytes are preserved.");
}
