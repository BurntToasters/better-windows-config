namespace Bwc.Registry;

/// <summary>
/// Builds a <see cref="RegFileDocument"/> from a live registry tree, or streams the same key sections
/// to a writer as they are read. Keys and values are read in registry enumeration order, never in the
/// UI's sorted order. The document overloads collect every key in memory; the caller owns writing it.
/// <see cref="RegistryExportService.WriteRegFile"/> uses the streaming path, so its memory use does not
/// grow with the size of the export.
/// </summary>
public static class RegFileExporter
{
    private const int ErrorInvalidName = 123;
    private const string ExportValueNameOperation = "ExportValueName";
    private const string ExportKeyNameOperation = "ExportKeyName";
    private const string ComputerPrefix = "Computer\\";

    /// <summary>
    /// Exports <paramref name="startKey"/> and every readable descendant. An unreadable
    /// descendant is skipped with its subtree; an unreadable start key throws
    /// <see cref="RegistryOperationException"/>. A value or key name that cannot be written to a
    /// .reg file also throws, and no document is returned. The exception is a subkey name with an
    /// unpaired surrogate, which is skipped with its subtree instead.
    /// </summary>
    public static RegFileDocument Export(
        RegistryReader reader,
        RegistryPath startKey,
        RegFileFormat format,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return Export(
            new RegistryReaderExportSource(reader),
            startKey,
            format,
            cancellationToken,
            progress);
    }

    public static RegFileDocument Export(
        IRegistryExportSource source,
        RegistryPath startKey,
        RegFileFormat format,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(startKey);
        RegFileStreamWriter.ValidateFormat(format);

        var keys = new List<RegFileKey>();
        ExportSubtree(source, startKey, cancellationToken, progress, keys.Add);
        return new RegFileDocument(format, keys);
    }

    /// <summary>
    /// Exports every root classic regedit shows under Computer in one document, in tree order. An
    /// inaccessible root or subkey is skipped with its subtree; the remaining roots are written.
    /// </summary>
    public static RegFileDocument ExportWholeRegistry(
        RegistryReader reader,
        RegFileFormat format,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return ExportWholeRegistry(
            new RegistryReaderExportSource(reader),
            format,
            cancellationToken,
            progress);
    }

    public static RegFileDocument ExportWholeRegistry(
        IRegistryExportSource source,
        RegFileFormat format,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        RegFileStreamWriter.ValidateFormat(format);

        var keys = new List<RegFileKey>();
        ExportWholeRegistryKeys(source, cancellationToken, progress, keys.Add);
        return new RegFileDocument(format, keys);
    }

    /// <summary>Exports the key named by a display path such as <c>Computer\HKEY_CURRENT_USER</c>.</summary>
    public static RegFileDocument Export(
        RegistryReader reader,
        string displayPath,
        RegFileFormat format,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrEmpty(displayPath);

        return Export(reader, RegistryPath.Parse(displayPath), format, cancellationToken, progress);
    }

    /// <summary>
    /// Passes each key section of a subtree export to <paramref name="emit"/> in document order. A
    /// section is passed only after all of its values are read, so an exception from the walk never
    /// leaves a half-read section behind.
    /// </summary>
    internal static RegistryExportSummary ExportSubtree(
        IRegistryExportSource source,
        RegistryPath startKey,
        CancellationToken cancellationToken,
        IProgress<ExportProgress>? progress,
        Action<RegFileKey> emit)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The start key is never skipped, so a start path that cannot be written is refused before any read.
        if (RegFileWriter.HasUnpairedSurrogate(startKey.ToDisplayString()))
        {
            throw new RegistryOperationException(
                ExportKeyNameOperation,
                startKey,
                ErrorInvalidName,
                "A key path contains an unpaired surrogate and cannot be written to a .reg file.");
        }

        var gate = new ExportProgressGate(progress);
        gate.Starting(startKey);
        Walk(source, startKey, isStart: true, depth: 0, cancellationToken, gate, emit);
        gate.Completed(startKey);
        return gate.Summary;
    }

    /// <summary>Passes each key section of every classic root to <paramref name="emit"/>, in tree order.</summary>
    internal static RegistryExportSummary ExportWholeRegistryKeys(
        IRegistryExportSource source,
        CancellationToken cancellationToken,
        IProgress<ExportProgress>? progress,
        Action<RegFileKey> emit) =>
        ExportRootKeys(source, RegistryExportRoots.Classic, cancellationToken, progress, emit);

    /// <summary>
    /// Passes each key section of the given roots to <paramref name="emit"/>, in the order given. A root that cannot be
    /// read is skipped with its subtree, as a subkey is, so the other roots are still written.
    /// </summary>
    internal static RegistryExportSummary ExportRootKeys(
        IRegistryExportSource source,
        IReadOnlyList<RegistryPath> roots,
        CancellationToken cancellationToken,
        IProgress<ExportProgress>? progress,
        Action<RegFileKey> emit)
    {
        ArgumentOutOfRangeException.ThrowIfZero(roots.Count);
        cancellationToken.ThrowIfCancellationRequested();

        var gate = new ExportProgressGate(progress);
        gate.Starting(roots[0]);

        foreach (RegistryPath root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Walk(source, root, isStart: false, depth: 0, cancellationToken, gate, emit);
        }

        gate.Completed(roots[^1]);
        return gate.Summary;
    }

    private static void Walk(
        IRegistryExportSource source,
        RegistryPath path,
        bool isStart,
        int depth,
        CancellationToken cancellationToken,
        ExportProgressGate gate,
        Action<RegFileKey> emit)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (depth > RegistryExportLimits.MaxSubtreeDepth)
        {
            // Deeper than the registry allows: only a link to an ancestor gets here. Skipped like an unreadable key.
            gate.KeySkipped(path);
            return;
        }

        IReadOnlyList<RegistryValueInfo> values;
        IReadOnlyList<string> subKeyNames;

        try
        {
            values = source.EnumerateValues(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            subKeyNames = source.EnumerateSubKeyNames(path, cancellationToken);
        }
        catch (RegistryOperationException ex) when (!isStart && ExportProgressGate.IsSkippableKeyError(ex.Win32Error))
        {
            // Access denied, or a key that was deleted or never existed by the time it was read.
            gate.KeySkipped(path);
            return;
        }

        var fileValues = new List<RegFileValue>(values.Count);

        foreach (RegistryValueInfo value in values)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A .reg name cannot hold a NUL, a line feed, or a carriage return. Writing one would
            // produce a name that is not the registry's, and classic regedit stops the export at
            // such a value without an error. The exporter refuses instead.
            if (value.Name.IndexOfAny(RegFileWriter.UnwritableNameCharacters) >= 0)
            {
                throw new RegistryOperationException(
                    ExportValueNameOperation,
                    path,
                    ErrorInvalidName,
                    "A value name contains a NUL, line feed, or carriage return and cannot be written to a .reg file.");
            }

            // Refused like a NUL name. A skip would need its own progress phase, which this layer does not have.
            if (RegFileWriter.HasUnpairedSurrogate(value.Name))
            {
                throw new RegistryOperationException(
                    ExportValueNameOperation,
                    path,
                    ErrorInvalidName,
                    "A value name contains an unpaired surrogate and cannot be written to a .reg file.");
            }

            fileValues.Add(new RegFileValue(value.Name, value.Type, value.Data));
            gate.ValueExported(path, value.Name);
        }

        emit(new RegFileKey(ToRegPath(path), fileValues));
        gate.KeyExported(path);

        foreach (string subKeyName in subKeyNames)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (subKeyName.IndexOfAny(RegFileWriter.UnwritableNameCharacters) >= 0)
            {
                // Refused before the child is read, so no section for it is emitted.
                throw new RegistryOperationException(
                    ExportKeyNameOperation,
                    path,
                    ErrorInvalidName,
                    "A key name contains a NUL, line feed, or carriage return and cannot be written to a .reg file.");
            }

            RegistryPath child;
            try
            {
                child = path.AppendEnumeratedName(subKeyName);
            }
            catch (ArgumentException)
            {
                // A name that no path can hold. The key counts as skipped, as in the text export.
                gate.KeySkipped(path);
                continue;
            }

            if (RegFileWriter.HasUnpairedSurrogate(subKeyName))
            {
                // Skipped with its subtree, as an unreadable key is. The child is not read, so its name is not written.
                gate.KeySkipped(child);
                continue;
            }

            Walk(source, child, isStart: false, depth + 1, cancellationToken, gate, emit);
        }
    }

    private static string ToRegPath(RegistryPath path)
    {
        string display = path.ToDisplayString();
        return display.StartsWith(ComputerPrefix, StringComparison.Ordinal)
            ? display[ComputerPrefix.Length..]
            : display;
    }
}
