using System.Globalization;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>A wrong input: the text for the user and the control that gets the focus.</summary>
internal sealed record EditProblem(string Text, Control? Control = null, int Page = -1)
{
    internal static EditProblem From(string key, Control? control = null) => new(TaskschdStrings.Editor(key), control);

    internal static EditProblem From(string key, Control? control, params object[] values) =>
        new(string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Editor(key), values), control);

    /// <summary>The problem of a text that is no duration, or null when it can be read.</summary>
    internal static EditProblem? ForDuration(DurationField field) =>
        field.TryRead(out _) ? null : From("ProblemDuration", field.FocusTarget, field.Text);
}
