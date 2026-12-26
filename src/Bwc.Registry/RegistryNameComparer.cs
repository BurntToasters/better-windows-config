using System.Runtime.InteropServices;

namespace Bwc.Registry;

/// <summary>
/// Compares key and value names as the registry does: unit by unit, after the upcase table of Windows.
/// <see cref="StringComparer.OrdinalIgnoreCase"/> uses the table of .NET, which folds letters that the registry keeps
/// apart. It is not the display order; the lists sort with the comparison of the user's language.
/// </summary>
public sealed partial class RegistryNameComparer : StringComparer
{
    // Before Instance, so that the table exists when the first caller has the comparer.
    private static readonly char[] Upcase = CreateUpcaseTable();

    private RegistryNameComparer()
    {
    }

    public static RegistryNameComparer Instance { get; } = new();

    public override int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null || y is null)
        {
            return x is null ? -1 : 1;
        }

        int length = Math.Min(x.Length, y.Length);
        for (int index = 0; index < length; index++)
        {
            int difference = Upcase[x[index]] - Upcase[y[index]];
            if (difference != 0)
            {
                return difference;
            }
        }

        return x.Length - y.Length;
    }

    public override bool Equals(string? x, string? y) => x?.Length == y?.Length && Compare(x, y) == 0;

    public override int GetHashCode(string obj)
    {
        ArgumentNullException.ThrowIfNull(obj);

        int hash = 0;
        foreach (char unit in obj)
        {
            hash = unchecked((hash * 31) + Upcase[unit]);
        }

        return hash;
    }

    private static char[] CreateUpcaseTable()
    {
        var table = new char[char.MaxValue + 1];
        for (int unit = 0; unit < table.Length; unit++)
        {
            table[unit] = (char)RtlUpcaseUnicodeChar((ushort)unit);
        }

        return table;
    }

    [LibraryImport("ntdll.dll")]
    private static partial ushort RtlUpcaseUnicodeChar(ushort sourceCharacter);
}
