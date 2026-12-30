using System.Globalization;
using Bwc.TaskScheduler;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>A wrong input: the text for the user and the control that gets the focus.</summary>
internal sealed record EditProblem(string Text, Control? Control = null, int Page = -1)
{
    internal static EditProblem From(string key, Control? control = null) => new(TaskschdStrings.Editor(key), control);

    internal static EditProblem From(string key, Control? control, params object[] values) =>
        new(string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Editor(key), values), control);

    /// <summary>The problem of a duration of zero, which Windows takes as "no limit". A stored one can stay.</summary>
    internal static EditProblem? ForZero(DurationField field, TaskDuration? value) =>
        value is { Value: { } time } && time == TimeSpan.Zero && field.IsChanged ? From("ProblemDurationZero", field.FocusTarget) : null;

    /// <summary>The problem of a text with a character that a task cannot store, or null.</summary>
    internal static EditProblem? ForCharacters(string text, Control control) =>
        TaskDocument.CanStore(text) ? null : From("ProblemCharacter", control);

    /// <summary>The problem of a text that is no duration, or null when it can be read.</summary>
    internal static EditProblem? ForDuration(DurationField field) =>
        field.TryRead(out _) ? null : From("ProblemDuration", field.FocusTarget, field.Text);
}
