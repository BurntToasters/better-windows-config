namespace Bwc.Registry;

/// <summary>The stage an export has reached when it reports progress.</summary>
public enum ExportPhase
{
    Starting,
    KeyExported,
    ValueExported,
    KeySkipped,
    Completed,
}

/// <summary>
/// One export progress report. <see cref="Path"/> is the key being written or skipped.
/// <see cref="ValueName"/> is set only for a value event, where null means "not a value".
/// Counts are running totals for the whole export, including every root of a whole-registry
/// export.
/// </summary>
public sealed record ExportProgress(
    ExportPhase Phase,
    RegistryPath Path,
    string? ValueName,
    int KeysExported,
    int ValuesExported,
    int KeysSkipped);

/// <summary>
/// The result of an export. A key that could not be read is skipped with its subtree and counts once in
/// <paramref name="KeysSkipped"/>, so the file is complete only when that number is 0.
/// </summary>
public sealed record RegistryExportSummary(int KeysExported, int ValuesExported, int KeysSkipped);
