using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// "New Action" and "Edit Action". Windows does not take new actions that send an e-mail or show a message any more, so the
/// list has only one kind.
/// </summary>
internal sealed class ActionDialog : EditorDialog
{
    private const int SettingsX = 12;
    private const int SettingsY = 88;
    private readonly ExecAction? _original;
    private readonly ProgramFields _program;
    private bool _isConfirming;

    internal ActionDialog(ExecAction? action)
        : base(Frame(Text(action is null ? "NewAction" : "EditAction")))
    {
        _original = action;
        ComboBox kind = RequireControl<ComboBox>("ActionKind");
        kind.ItemsSource = new[] { TaskschdStrings.Text("ActionProgram") };
        kind.SelectedIndex = 0;
        _program = new ProgramFields(this);
        _program.Load(action);
    }

    /// <summary>The action after OK, or null after Cancel.</summary>
    internal TaskAction? Action { get; private set; }

    protected override void OnDialogLoaded()
    {
        base.OnDialogLoaded();
        _ = _program.FocusTarget.Focus(FocusState.Programmatic);
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_isConfirming)
        {
            return;
        }

        switch (id)
        {
            case 1:
                ConfirmAsync().Forget("Task Scheduler action");
                break;
            case ScheduleTemplates.BrowseCommand:
                _ = DispatcherQueue.TryEnqueue(() => _program.Browse(DialogWindowHandle));
                break;
            default:
                base.OnCommand(id, automationId);
                break;
        }
    }

    private static ClassicDialogDefinition Frame(string title)
    {
        var layout = new EditorLayout("Action");
        return Form(
            title,
            "WinForms ActionSwitchDialog",
            452,
            468,
            [
                Label("ActionText", EditorLayout.Text("ActionText"), 9, 12, 428),
                layout.Caption("Action", 9, 44, 50),
                layout.Choice("Kind", "ActionName", 66, 41, 371),
                layout.Frame("GroupSettings", 9, 70, 432, 345),
                .. ScheduleTemplates.Program(layout).Select(control => control with { X = control.X + X(SettingsX), Y = control.Y + Y(SettingsY) }),
                layout.Push(1, "Ok", 266, 428, 84) with { IsDefault = true },
                layout.Push(2, "Cancel", 356, 428, 84),
            ]);
    }

    private async Task ConfirmAsync()
    {
        _isConfirming = true;
        try
        {
            if (!await _program.SeparateArgumentsAsync(ChooseAsync))
            {
                return;
            }

            var action = _original?.Clone() as ExecAction;
            if (_program.TryApply(ref action) is { } problem)
            {
                await ShowProblemAsync(problem);
                return;
            }

            Action = action;
            Accept();
        }
        finally
        {
            _isConfirming = false;
        }
    }
}
