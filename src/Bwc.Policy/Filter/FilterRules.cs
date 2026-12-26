using System.Text;

namespace Bwc.Policy.Filter;

/// <summary>
/// The parts of the filter rules that stand on their own. docs/failure-modes/policy-filter.md has the reasoning for each
/// rule and the capture of group F that settles it, or says that there is none.
/// </summary>
public static class FilterRules
{
    /// <summary>The longest keyword text that <see cref="FilterOptions.Validate"/> accepts. A limit of ours.</summary>
    public const int MaxKeywordLength = 4096;

    /// <summary>
    /// A policy is managed when its key is one of these or below one. A key is compared ignoring case, on a key boundary.
    /// F/Filter_Options operations 22 and 26 show the first root; no capture has a policy below the second.
    /// </summary>
    public static readonly IReadOnlyList<string> ManagedKeyRoots =
    [
        @"Software\Policies",
        @"Software\Microsoft\Windows\CurrentVersion\Policies",
    ];

    /// <summary>The words of a keyword text, split on white space (F/Filter_Options operation 50).</summary>
    internal static IReadOnlyList<string> SplitWords(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The text with each run of white space replaced by one space and the ends trimmed.</summary>
    internal static string CollapseWhiteSpace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>True when the policy key is under a managed root.</summary>
    internal static bool IsManagedKey(string? key)
    {
        var trimmed = key?.Trim('\\');
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        foreach (var root in ManagedKeyRoots)
        {
            if (trimmed.Equals(root, StringComparison.OrdinalIgnoreCase)
                || (trimmed.Length > root.Length
                    && trimmed.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                    && trimmed[root.Length] == '\\'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the policy has a comment: any text, spaces too. This is the rule of the Comment column of the list, so a row
    /// that says Yes is never hidden by Commented: Yes.
    /// </summary>
    internal static bool HasComment(string? comment) => !string.IsNullOrEmpty(comment);
}
