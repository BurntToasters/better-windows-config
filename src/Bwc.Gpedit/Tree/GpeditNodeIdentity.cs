namespace Bwc.Gpedit.Tree;

/// <summary>
/// The stable identity of one Gpedit tree node. Captions are deliberately absent: template categories use their qualified
/// namespace and name, while placeholders use the resource key that creates their visible label.
/// </summary>
internal readonly record struct GpeditNodeIdentity(
    GpeditNodeKind Kind,
    Bwc.Gpo.Store.GpoSide? Side,
    string? PlaceholderResourceKey = null,
    string? CategoryNamespace = null,
    string? CategoryName = null);
