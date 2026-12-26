using System.Text.RegularExpressions;

namespace Bwc.Update;

/// <summary>The one written form of a SHA-256 in the manifest and in the receipt: 64 lowercase hex digits.</summary>
internal static partial class Sha256Text
{
    [GeneratedRegex("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string text) => Pattern().IsMatch(text);
}
