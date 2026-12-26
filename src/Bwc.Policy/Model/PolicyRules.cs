using System.Globalization;
using Bwc.Policy.Admx;

namespace Bwc.Policy.Model;

/// <summary>
/// The small decisions of the policy model that more than one place needs (docs/failure-modes/policy-state.md,
/// docs/contracts/policy-engine.md). A comment names the capture case that settles a member.
/// </summary>
internal static class PolicyRules
{
    /// <summary>
    /// The DWORD that Enabled writes when the template declares no enabled value, and a checked box with no true value
    /// (A/Machine_Enabled, B/Pol_Amp_LabelSingle step 2).
    /// </summary>
    public static readonly PolicyValue DefaultEnabledValue = new(PolicyValueKind.Decimal, 1, null);

    /// <summary>
    /// The number that reads as an unchecked box when the template declares no false value (D/Partial_BoolNoFalse).
    /// </summary>
    public static readonly PolicyValue DefaultFalseValue = new(PolicyValueKind.Decimal, 0, null);

    /// <summary>
    /// The data of a record as a number, whatever its type: little-endian, nothing when it is longer than the size the reader
    /// has room for (D/WrongType_FlagAsQword, D/WrongType_FlagEightBytes, D/WrongType_DecimalAsString).
    /// </summary>
    /// <param name="record">The record.</param>
    /// <param name="maxBytes">The room: 4 for a DWORD, 8 for a QWORD.</param>
    /// <returns>The number, or null when the data does not fit.</returns>
    public static ulong? LooseNumber(Bwc.Gpo.Pol.PolRecord record, int maxBytes)
    {
        var data = record.Data.Span;
        if (data.Length > maxBytes)
        {
            return null;
        }

        ulong number = 0;
        for (var i = data.Length - 1; i >= 0; i--)
        {
            number = (number << 8) | data[i];
        }

        return number;
    }

    /// <summary>
    /// The data of a record as text, whatever its type: whole UTF-16 characters up to the first NUL
    /// (D/WrongType_DecimalAsString shows the character U+0007 for a DWORD 7).
    /// </summary>
    /// <param name="record">The record.</param>
    /// <returns>The text.</returns>
    public static string LooseText(Bwc.Gpo.Pol.PolRecord record)
    {
        var data = record.Data.Span;
        var text = new System.Text.StringBuilder();
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            var c = (char)(data[i] | (data[i + 1] << 8));
            if (c == '\0')
            {
                break;
            }

            text.Append(c);
        }

        return text.ToString();
    }

    /// <summary>
    /// Tells whether a record of a list key is an entry of the list. A plain list (no explicit value, no prefix) keeps the
    /// entry as its own name, so a record with other data in its name is none of its entries: D/List_PlainValues,
    /// D/List_PlainGapNames, D/List_PlainOtherNames, D/List_AdditiveValues, D/List_SharedKey and D/Order_ParentAfterChild
    /// read Not Configured, B/Pol_List_Plain reads Enabled for names equal to the data. A prefix or explicit list takes any
    /// name (B/Pol_List_EmptyPrefix, D/List_ExplicitValues).
    /// </summary>
    /// <param name="list">The list element.</param>
    /// <param name="name">The value name of the record.</param>
    /// <param name="data">The text of the record.</param>
    /// <returns>True when the record is an entry.</returns>
    public static bool IsListEntryOf(Bwc.Policy.Admx.ListElement list, string name, string data) =>
        list.ExplicitValue || list.ValuePrefix is not null || string.Equals(name, data, StringComparison.Ordinal);

    /// <summary>
    /// Tells whether a stored record has the type that the template expects. Exact: a REG_SZ never stands for a
    /// REG_EXPAND_SZ.
    /// </summary>
    /// <param name="expected">The expected type number.</param>
    /// <param name="actual">The type number of the record.</param>
    /// <returns>True when the record has a usable type.</returns>
    public static bool StoredTypeMatches(uint expected, uint actual) => expected == actual;

    /// <summary>
    /// The lines of a multiText that are written: empty lines are dropped. Classic refuses them with a message, a declared
    /// difference (policy-state.md 3.4). An empty line in the data would end the value for a program that reads it.
    /// </summary>
    /// <param name="lines">The lines as entered.</param>
    /// <returns>The lines to store.</returns>
    public static IReadOnlyList<string> NormalizeMultiTextLines(IEnumerable<string> lines) =>
        lines.Where(l => l.Length > 0).ToArray();

    /// <summary>
    /// The length that a multiText maxLength is compared with: the longest line. Classic saves two lines of 15 characters
    /// under a limit of 20 and refuses one line of 25 (E/MultiText_Limits step 2).
    /// </summary>
    /// <param name="lines">The normalized lines.</param>
    /// <returns>The length.</returns>
    public static ulong MultiTextLength(IReadOnlyList<string> lines) =>
        lines.Count == 0 ? 0UL : (ulong)lines.Max(l => l.Length);

    /// <summary>
    /// The value name of a list entry. explicitValue: the name of the entry. A valuePrefix attribute, empty or not: the prefix
    /// and the one-based position (B/Pol_List_EmptyPrefix writes the names 1 and 2, B/Pol_List_ValuePrefix a prefix and the
    /// position). No attribute: the data itself (B/Pol_List_Plain, OQ-06).
    /// </summary>
    /// <param name="list">The list element.</param>
    /// <param name="index">The zero-based position of the entry.</param>
    /// <param name="entry">The entry.</param>
    /// <returns>The name, or an empty string when an explicitValue entry has no name.</returns>
    public static string ListEntryName(ListElement list, int index, ListEntry entry)
    {
        if (list.ExplicitValue)
        {
            return entry.Name ?? string.Empty;
        }

        if (list.ValuePrefix is not null)
        {
            return list.ValuePrefix + (index + 1).ToString(CultureInfo.InvariantCulture);
        }

        return entry.Data;
    }
}
