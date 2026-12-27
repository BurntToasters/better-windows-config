using System.Globalization;
using Bwc.TaskScheduler;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// A date and a time of day in two boxes, with a calendar to choose the date. The texts have the format of the user, with
/// four digits for the year, so that a year far away is not taken for another century (failure mode C5).
/// </summary>
internal sealed class DateTimeField
{
    private readonly TextBox _date;
    private readonly TextBox _time;
    private readonly Button _choose;
    private TaskTime? _loaded;
    private (string Date, string Time) _loadedTexts;

    internal DateTimeField(TextBox date, Button choose, TextBox time)
    {
        _date = date;
        _choose = choose;
        _time = time;
        _choose.Click += (_, _) => ShowCalendar();
    }

    internal Control FocusTarget => TryReadDate(out _) ? _time : _date;

    internal bool IsEnabled
    {
        set
        {
            _date.IsEnabled = value;
            _choose.IsEnabled = value;
            _time.IsEnabled = value;
        }
    }

    private static string DatePattern
    {
        get
        {
            string pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern;
            return pattern.Contains("yyy", StringComparison.Ordinal) ? pattern
                : pattern.Contains("yy", StringComparison.Ordinal) ? pattern.Replace("yy", "yyyy", StringComparison.Ordinal)
                : pattern.Replace("y", "yyyy", StringComparison.Ordinal);
        }
    }

    /// <summary>Shows a stored time, or the fallback when there is none.</summary>
    internal void Load(TaskTime? time, DateTime fallback)
    {
        _loaded = time;
        DateTime shown = time?.Local ?? fallback;
        _date.Text = shown.ToString(DatePattern, CultureInfo.CurrentCulture);
        _time.Text = shown.ToString("T", CultureInfo.CurrentCulture);
        _loadedTexts = (_date.Text, _time.Text);
    }

    /// <summary>
    /// The time in the asked form, or false when a text is no date or no time. A stored time that was not changed comes back
    /// as it was read.
    /// </summary>
    internal bool TryRead(bool isSynchronized, out TaskTime time)
    {
        time = default;

        // The clock format of the user can have no seconds, so an unchanged text is not read again (failure mode A3b).
        if (_loaded is { Local: { } stored } known && _loadedTexts == (_date.Text, _time.Text))
        {
            time = known.IsSynchronized == isSynchronized ? known
                : isSynchronized ? TaskTime.FromLocalSynchronized(stored)
                : TaskTime.FromLocal(stored);
            return true;
        }

        if (!TryReadDate(out DateTime date)
            || !DateTime.TryParse(_time.Text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AllowWhiteSpaces, out DateTime clock)
            || clock.Date != DateTime.MinValue)
        {
            return false;
        }

        DateTime local = date.Date + clock.TimeOfDay;
        time = isSynchronized ? TaskTime.FromLocalSynchronized(local) : TaskTime.FromLocal(local);
        if (_loaded is { } loaded && loaded.Equals(time))
        {
            time = loaded;
        }

        return true;
    }

    private bool TryReadDate(out DateTime date) =>
        DateTime.TryParseExact(_date.Text.Trim(), DatePattern, CultureInfo.CurrentCulture, DateTimeStyles.None, out date)
        || (DateTime.TryParse(_date.Text, CultureInfo.CurrentCulture, DateTimeStyles.NoCurrentDateDefault | DateTimeStyles.AllowWhiteSpaces, out date) && date.Date != DateTime.MinValue);

    private void ShowCalendar()
    {
        // Midnight does not exist on the day of a clock change in some zones, noon does.
        var calendar = new CalendarView { SelectionMode = CalendarViewSelectionMode.Single };
        if (TryReadDate(out DateTime current) && current.Year > 1900)
        {
            var day = new DateTimeOffset(DateTime.SpecifyKind(current.Date.AddHours(12), DateTimeKind.Local));
            calendar.MinDate = day < calendar.MinDate ? day : calendar.MinDate;
            calendar.MaxDate = day > calendar.MaxDate ? day : calendar.MaxDate;
            calendar.SelectedDates.Add(day);
            calendar.SetDisplayDate(day);
        }

        var flyout = new Flyout { Content = calendar, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, ShouldConstrainToRootBounds = false };
        calendar.SelectedDatesChanged += (sender, args) =>
        {
            if (args.AddedDates.Count > 0)
            {
                _date.Text = args.AddedDates[0].LocalDateTime.ToString(DatePattern, CultureInfo.CurrentCulture);
                flyout.Hide();
                _ = _date.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            }
        };
        flyout.ShowAt(_choose);
    }
}
