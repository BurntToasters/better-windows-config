using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler;

/// <summary>
/// A length of time in the notation of the definition. Value is null for a text that Windows would refuse, and Text always
/// keeps what was read. Two notations of the same length are equal.
/// </summary>
public readonly partial record struct TaskDuration
{
    private TaskDuration(string text, TimeSpan? value)
    {
        Text = text;
        Value = value;
    }

    public string Text { get; }

    public TimeSpan? Value { get; }

    /// <summary>The notation that Windows stores: days, hours, minutes and seconds, without parts that are zero.</summary>
    public static TaskDuration From(TimeSpan value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
        value = TimeSpan.FromSeconds((long)value.TotalSeconds);
        if (value == TimeSpan.Zero)
        {
            return new TaskDuration("PT0S", value);
        }

        var text = new StringBuilder("P");
        Add(value.Days, 'D');
        if (value.Hours + value.Minutes + value.Seconds > 0)
        {
            _ = text.Append('T');
            Add(value.Hours, 'H');
            Add(value.Minutes, 'M');
            Add(value.Seconds, 'S');
        }

        return new TaskDuration(text.ToString(), value);

        void Add(int number, char unit)
        {
            if (number > 0)
            {
                _ = text.Append(number.ToString(CultureInfo.InvariantCulture)).Append(unit);
            }
        }
    }

    public static TaskDuration Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Match match = Notation().Match(text);
        if (!match.Success)
        {
            return new TaskDuration(text, null);
        }

        try
        {
            TimeSpan value = TimeSpan.FromDays(checked((Number("weeks") * 7) + Number("days")))
                + TimeSpan.FromHours(Number("hours"))
                + TimeSpan.FromMinutes(Number("minutes"))
                + TimeSpan.FromSeconds(Number("seconds"));
            return new TaskDuration(text, value);
        }
        catch (Exception error) when (error is OverflowException or ArgumentOutOfRangeException)
        {
            return new TaskDuration(text, null);
        }

        int Number(string group) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture) : 0;
    }

    public bool Equals(TaskDuration other) =>
        Value is not null && other.Value is not null ? Value == other.Value : string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override int GetHashCode() => Value?.GetHashCode() ?? Text?.GetHashCode(StringComparison.Ordinal) ?? 0;

    public override string ToString() => Text;

    // At least one number is needed, and one after the T.
    [GeneratedRegex(@"\AP(?=[0-9T])(?:(?<weeks>[0-9]+)W|(?:(?<days>[0-9]+)D)?(?:T(?=[0-9])(?:(?<hours>[0-9]+)H)?(?:(?<minutes>[0-9]+)M)?(?:(?<seconds>[0-9]+)S)?)?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Notation();
}
