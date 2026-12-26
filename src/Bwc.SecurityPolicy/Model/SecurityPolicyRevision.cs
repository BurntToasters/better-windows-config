using System.Security.Cryptography;
using System.Text;

namespace Bwc.SecurityPolicy;

/// <summary>
/// The revision of a snapshot with local and effective values: "&lt;local hash&gt;.&lt;effective hash&gt;". It changes when
/// either source changes, but only the local part decides whether an edit is stale. A save writes the local policy
/// alone, so a policy refresh that changes the effective values must not refuse the next edit.
/// </summary>
internal static class SecurityPolicyRevision
{
    // Both parts are hexadecimal, so this character cannot be inside a part.
    private const char Separator = '.';

    public static string Combine(string local, string effective) => Hash(local) + Separator + Hash(effective);

    /// <summary>False when the local policy is another one, and also when the expected revision has no local part.</summary>
    public static bool HasSameLocalPart(string expected, string current)
    {
        ReadOnlySpan<char> expectedPart = LocalPart(expected);
        return !expectedPart.IsEmpty && expectedPart.SequenceEqual(LocalPart(current));
    }

    private static ReadOnlySpan<char> LocalPart(string revision)
    {
        int separator = revision.IndexOf(Separator, StringComparison.Ordinal);
        return separator < 0 ? [] : revision.AsSpan(0, separator);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
