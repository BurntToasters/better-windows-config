using System.Text;

namespace Bwc.Registry;

/// <summary>Which part of the registry an export covers.</summary>
public enum RegistryExportScope
{
    /// <summary>The selected key and its descendants.</summary>
    Selection,

    /// <summary>Every root classic regedit shows under Computer.</summary>
    WholeRegistry,
}

/// <summary>
/// UI-facing export facade over one exporter source. A hive file is written with
/// <see cref="RegistryStore.SaveKey"/>. Every method uses <see cref="RegFileFormat.V5"/> unless the caller
/// asks for another format.
/// </summary>
public sealed class RegistryExportService
{
    private readonly IRegistryExportSource _source;

    public RegistryExportService(IRegistryExportSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public RegistryExportService(RegistryReader reader)
        : this(new RegistryReaderExportSource(reader))
    {
    }

    public RegFileDocument ExportRegFile(
        RegistryPath? startKey,
        RegFileFormat format = RegFileFormat.V5,
        RegistryExportScope scope = RegistryExportScope.Selection,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        if (scope == RegistryExportScope.WholeRegistry)
        {
            return RegFileExporter.ExportWholeRegistry(_source, format, cancellationToken, progress);
        }

        return RegFileExporter.Export(
            _source,
            RequireStartKey(startKey),
            format,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Writes a .reg file, key section by key section. A subkey that cannot be read is skipped with its subtree and
    /// counted in the result, so the caller can say that the file is not complete.
    /// </summary>
    public RegistryExportSummary WriteRegFile(
        RegistryPath? startKey,
        Stream stream,
        RegFileFormat format = RegFileFormat.V5,
        RegistryExportScope scope = RegistryExportScope.Selection,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        // Each key section goes to the stream as soon as it is read, so the document is never held in
        // memory. The header is written with the first section; a start key that cannot be read
        // leaves the stream empty.
        RegistryPath? start = scope == RegistryExportScope.WholeRegistry ? null : RequireStartKey(startKey);
        var writer = new RegFileStreamWriter(stream, format);

        RegistryExportSummary summary = start is null
            ? RegFileExporter.ExportWholeRegistryKeys(_source, cancellationToken, progress, writer.WriteKey)
            : RegFileExporter.ExportSubtree(_source, start, cancellationToken, progress, writer.WriteKey);

        writer.Finish();
        return summary;
    }

    /// <summary>
    /// Writes the given roots, in order, as one .reg document, key section by key section, with the whole-registry
    /// skip rules: a root or subkey that cannot be read is skipped with its subtree. A connected computer's
    /// HKEY_LOCAL_MACHINE and HKEY_USERS use it, so the remote export streams like the local one.
    /// </summary>
    public RegistryExportSummary WriteRegFileRoots(
        IReadOnlyList<RegistryPath> roots,
        Stream stream,
        RegFileFormat format = RegFileFormat.V5,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(roots);
        ArgumentNullException.ThrowIfNull(stream);

        var writer = new RegFileStreamWriter(stream, format);
        RegistryExportSummary summary = RegFileExporter.ExportRootKeys(_source, roots, cancellationToken, progress, writer.WriteKey);
        writer.Finish();
        return summary;
    }

    /// <summary>
    /// Writes the text layout. <paramref name="keyDisplay"/> names each key in its Key Name line; null is the local form.
    /// The whole-registry scope always uses the local form.
    /// </summary>
    public RegistryExportSummary ExportTextFile(
        RegistryPath? startKey,
        TextWriter writer,
        RegistryExportScope scope = RegistryExportScope.Selection,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null,
        Func<RegistryPath, string>? keyDisplay = null)
    {
        ArgumentNullException.ThrowIfNull(writer);

        if (scope == RegistryExportScope.WholeRegistry)
        {
            return RegistryTextExporter.ExportWholeRegistry(_source, writer, cancellationToken, progress);
        }

        return RegistryTextExporter.Export(
            _source,
            RequireStartKey(startKey),
            writer,
            cancellationToken,
            progress,
            keyDisplay);
    }

    /// <summary>
    /// Writes text as UTF-16LE with a BOM and CRLF line endings, the stable encoding documented in
    /// <c>docs/failure-modes/export.md</c>. The stream stays open.
    /// </summary>
    public RegistryExportSummary ExportTextFile(
        RegistryPath? startKey,
        Stream stream,
        RegistryExportScope scope = RegistryExportScope.Selection,
        CancellationToken cancellationToken = default,
        IProgress<ExportProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new StreamWriter(
            stream,
            new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
            bufferSize: 4096,
            leaveOpen: true);
        return ExportTextFile(startKey, writer, scope, cancellationToken, progress);
    }

    private static RegistryPath RequireStartKey(RegistryPath? startKey)
    {
        if (startKey is null)
        {
            throw new ArgumentNullException(
                nameof(startKey),
                "A start key is required unless the scope is WholeRegistry.");
        }

        return startKey;
    }
}
