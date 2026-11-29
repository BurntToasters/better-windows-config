namespace Bwc.Policy.Store;

/// <summary>The pre-write state needed to undo one completed template pair write.</summary>
internal sealed record TemplateStoreWriteReceipt(
    string AdmxPath,
    string AdmlPath,
    byte[]? PreviousAdmx,
    byte[]? PreviousAdml);
