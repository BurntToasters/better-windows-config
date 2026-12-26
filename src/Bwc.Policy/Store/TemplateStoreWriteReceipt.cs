namespace Bwc.Policy.Store;

/// <summary>One language file of a template in the store.</summary>
/// <param name="Culture">The language folder name.</param>
/// <param name="Bytes">The ADML bytes.</param>
internal sealed record TemplateLanguageFile(string Culture, byte[] Bytes);

/// <summary>A file of the store and what it held before a write, or null when it did not exist.</summary>
internal sealed record TemplateStoreFileState(string Path, byte[]? Previous);

/// <summary>The pre-write state needed to undo one completed template write.</summary>
/// <param name="Admx">The ADMX.</param>
/// <param name="Admls">The language files, in the order they were given. The first is the one the import loaded.</param>
internal sealed record TemplateStoreWriteReceipt(TemplateStoreFileState Admx, IReadOnlyList<TemplateStoreFileState> Admls);
