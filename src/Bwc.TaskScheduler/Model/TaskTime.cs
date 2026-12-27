using System.Globalization;
using System.Text.RegularExpressions;

namespace Bwc.TaskScheduler;

/// <summary>
/// A start or end time. Without an offset it is the clock time of the computer. With an offset it is one moment for
/// all time zones ("synchronize across time zones"). Text keeps what was read, and Local is null for a text that
/// Windows would refuse.
/// </summary>
public readonly partial record struct TaskTime
{
    private const string ClockFormat = "yyyy-MM-dd'T'HH:mm:ss";

    private TaskTime(string text, DateTime? local, bool isSynchronized)
    {
        Text = text;
        Local = local;
        IsSynchronized = isSynchronized;
    }

    public string Text { get; }

    /// <summary>The clock time on this computer.</summary>
    public DateTime? Local { get; }

    public bool IsSynchronized { get; }

    public static TaskTime FromLocal(DateTime local) => new(Clock(local), Seconds(local), false);

    /// <summary>One moment for all time zones, with the offset that this computer has at that date.</summary>
    public static TaskTime FromLocalSynchronized(DateTime local)
    {
        DateTime clock = Seconds(local);
        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(clock);
        string sign = offset < TimeSpan.Zero ? "-" : "+";
        return new TaskTime(Clock(clock) + sign + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture), clock, true);
    }

    public static TaskTime Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Match match = Notation().Match(text);
        string seconds = match.Groups["seconds"].Success ? match.Groups["seconds"].Value : ":00";
        if (!match.Success
            || !DateTime.TryParseExact(match.Groups["clock"].Value + seconds, ClockFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime clock))
        {
            return new TaskTime(text, null, false);
        }

        string zone = match.Groups["zone"].Value;
        if (zone.Length == 0)
        {
            return new TaskTime(text, clock, false);
        }

        TimeSpan offset = TimeSpan.Zero;
        if (zone != "Z" && !TimeSpan.TryParseExact(zone[1..], @"hh\:mm", CultureInfo.InvariantCulture, zone[0] == '-' ? TimeSpanStyles.AssumeNegative : TimeSpanStyles.None, out offset))
        {
            return new TaskTime(text, null, false);
        }

        try
        {
            DateTime local = new DateTimeOffset(clock, offset).LocalDateTime;
            return new TaskTime(text, DateTime.SpecifyKind(local, DateTimeKind.Unspecified), true);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new TaskTime(text, null, false);
        }
    }

    /// <summary>Another clock time in the same form.</summary>
    public TaskTime WithLocal(DateTime local) => IsSynchronized ? FromLocalSynchronized(local) : FromLocal(local);

    /// <summary>Equal when both mean the same time in the same form.</summary>
    public bool Equals(TaskTime other) => Local is not null && other.Local is not null
        ? Local == other.Local && IsSynchronized == other.IsSynchronized
        : string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override int GetHashCode() => Local?.GetHashCode() ?? Text?.GetHashCode(StringComparison.Ordinal) ?? 0;

    public override string ToString() => Text;

    private static string Clock(DateTime value) => value.ToString(ClockFormat, CultureInfo.InvariantCulture);

    private static DateTime Seconds(DateTime value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, DateTimeKind.Unspecified);

    [GeneratedRegex(@"\A(?<clock>[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2})(?<seconds>:[0-9]{2})?(?:\.[0-9]+)?(?<zone>Z|[+-][0-9]{2}:[0-9]{2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Notation();
}
