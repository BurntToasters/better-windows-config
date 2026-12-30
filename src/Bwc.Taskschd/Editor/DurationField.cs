using System.Globalization;
using Bwc.TaskScheduler;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// A duration that is chosen or typed, for example "10 minutes" or "1 hour 30 minutes". A value that the texts cannot say
/// is shown as it was read and is kept until the user changes it (failure mode A3).
/// </summary>
internal sealed class DurationField
{
    private const int MaxNumber = 999_999;
    private readonly (string Text, TaskDuration? Value)[] _special;
    private readonly ComboText _text;
    private TaskDuration? _loaded;
    private string _loadedText = string.Empty;

    /// <summary>Fills the list with the special texts and then the durations.</summary>
    internal DurationField(ComboBox box, IReadOnlyList<TimeSpan> choices, params (string Text, TaskDuration? Value)[] special)
    {
        _special = special;
        Box = box;
        box.ItemsSource = special.Select(item => item.Text).Concat(choices.Select(choice => TaskText.Duration(TaskDuration.From(choice)))).ToArray();
        _text = new ComboText(box);
    }

    internal ComboBox Box { get; }

    internal Control FocusTarget => _text.FocusTarget;

    internal string Text => _text.Text;

    /// <summary>False while the box shows the text that it got from the task, or from the default of a missing value.</summary>
    internal bool IsChanged => !string.Equals(_text.Text.Trim(), _loadedText, StringComparison.CurrentCulture);

    internal void Load(TaskDuration? value, TaskDuration? fallback = null)
    {
        _loaded = value;
        _loadedText = Describe(value ?? fallback);
        _text.Text = _loadedText;
    }

    /// <summary>
    /// The duration of the text. False when the text is none. The value that was read comes back for its own text, but not
    /// when that text only stands for a value that was missing.
    /// </summary>
    internal bool TryRead(out TaskDuration? value)
    {
        string text = _text.Text.Trim();
        if (_loaded is not null && !IsChanged)
        {
            value = _loaded;
            return true;
        }

        foreach ((string special, TaskDuration? meaning) in _special)
        {
            if (string.Equals(text, special, StringComparison.CurrentCultureIgnoreCase))
            {
                value = meaning;
                return true;
            }
        }

        value = Parse(text);
        return value is not null;
    }

    /// <summary>
    /// Reads numbers with units. A unit can be shortened, for example "5 min". A number without a unit is refused, because
    /// it could mean anything.
    /// </summary>
    internal static TaskDuration? Parse(string text)
    {
        (string[] Names, TimeSpan Length)[] units =
        [
            (UnitNames("Day"), TimeSpan.FromDays(1)),
            (UnitNames("Hour"), TimeSpan.FromHours(1)),
            (UnitNames("Minute"), TimeSpan.FromMinutes(1)),
            (UnitNames("Second"), TimeSpan.FromSeconds(1)),
        ];
        TimeSpan total = TimeSpan.Zero;
        int position = 0;
        int parts = 0;
        for (SkipGap(text, ref position); position < text.Length; SkipGap(text, ref position))
        {
            string digits = Skip(text, ref position, char.IsAsciiDigit);
            _ = Skip(text, ref position, char.IsWhiteSpace);
            string unit = Skip(text, ref position, char.IsLetter);
            TimeSpan length = units.FirstOrDefault(item => item.Names.Any(name => unit.Length > 0 && name.StartsWith(unit, StringComparison.CurrentCultureIgnoreCase))).Length;
            if (length == TimeSpan.Zero || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number > MaxNumber)
            {
                return null;
            }

            total += length * number;
            parts++;
        }

        return parts == 0 ? null : TaskDuration.From(total);
    }

    private static string[] UnitNames(string key) =>
        [.. new[] { key, key + "s" }.Select(name => TaskschdStrings.Text(name).Replace("{0}", string.Empty, StringComparison.Ordinal).Trim())];

    private static void SkipGap(string text, ref int position) => _ = Skip(text, ref position, character => char.IsWhiteSpace(character) || character == ',');

    private static string Skip(string text, ref int position, Func<char, bool> isPart)
    {
        int start = position;
        while (position < text.Length && isPart(text[position]))
        {
            position++;
        }

        return text[start..position];
    }

    private string Describe(TaskDuration? value)
    {
        foreach ((string text, TaskDuration? meaning) in _special)
        {
            if (Nullable.Equals(meaning, value))
            {
                return text;
            }
        }

        return value is { } known ? TaskText.Duration(known) : string.Empty;
    }
}
