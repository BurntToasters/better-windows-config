using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Bwc.Taskschd.Editor;

/// <summary>The common parts of the editor windows: access to the controls by key, messages and questions.</summary>
internal abstract class EditorDialog : ClassicDialog, IClassicPageHost
{
    internal const string ProblemTextId = "TaskschdOperationErrorText";
    internal const string QuestionTextId = "TaskschdQuestionText";

    protected EditorDialog(ClassicDialogDefinition template)
        : base(template)
    {
    }

    T IClassicPageHost.PageControl<T>(string automationId) => RequireControl<T>(automationId);

    void IClassicPageHost.SetPageText(string automationId, string text) => SetStaticText(RequireControl<FrameworkElement>(automationId), text);

    protected static string Text(string key) => TaskschdStrings.Editor(key);

    protected static string Format(string key, params object[] values) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Text(key), values);

    protected bool IsOn(string automationId) => RequireControl<ToggleButton>(automationId).IsChecked == true;

    protected void SetOn(string automationId, bool isOn) => RequireControl<ToggleButton>(automationId).IsChecked = isOn;

    protected void SetShown(bool isShown, params string[] automationIds)
    {
        foreach (string id in automationIds)
        {
            RequireControl<FrameworkElement>(id).Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Shows why an input is refused, and then puts the focus where it can be corrected.</summary>
    protected async Task ShowProblemAsync(EditProblem problem)
    {
        await ShowMessageAsync(problem.Text);
        if (problem.Page >= 0)
        {
            ActivePageIndex = problem.Page;
        }

        if (problem.Control is { } control)
        {
            _ = control.Focus(FocusState.Programmatic);
            (control as TextBox)?.SelectAll();
        }
    }

    protected async Task ShowMessageAsync(string text, ClassicMessageIcon icon = ClassicMessageIcon.Error)
    {
        var message = new ClassicMessageBox(Title, text, icon, ClassicMessageButtons.Ok, textAutomationId: ProblemTextId);
        _ = await message.ShowAsync(DialogWindowHandle);
    }

    /// <summary>Tells what Windows did other than asked with a task that it saved. Nothing to tell shows nothing.</summary>
    protected async Task ShowNotesAsync(TaskWriteResult result)
    {
        string?[] notes =
        [
            result.Task.ErrorCode == 0 ? null : Format("SavedUnread", TaskErrorText.Describe(result.Task.ErrorCode)),
            result.WarningCode switch
            {
                TaskWriteResult.SomeTriggersFailed => Text("WarningTriggers"),
                TaskWriteResult.BatchLogonProblem => Text("WarningBatchLogon"),
                _ => null,
            },
            result.Differences.Count == 0 ? null : Format("Differences", string.Join(Environment.NewLine, result.Differences)),
        ];
        string text = string.Join(Environment.NewLine + Environment.NewLine, notes.OfType<string>());
        if (text.Length > 0)
        {
            await ShowMessageAsync(text, ClassicMessageIcon.Warning);
        }
    }

    /// <summary>A question with Yes, No and Cancel.</summary>
    protected async Task<ClassicMessageResult> ChooseAsync(string text)
    {
        var question = new ClassicMessageBox(Title, text, ClassicMessageIcon.Question, ClassicMessageButtons.YesNoCancel, textAutomationId: QuestionTextId);
        _ = await question.ShowAsync(DialogWindowHandle);
        return question.Result;
    }

    protected async Task<bool> AskAsync(string text)
    {
        var question = new ClassicMessageBox(Title, text, ClassicMessageIcon.Warning, ClassicMessageButtons.YesNo, textAutomationId: QuestionTextId, isSecondaryDefault: true);
        return await question.ShowAsync(DialogWindowHandle);
    }
}
