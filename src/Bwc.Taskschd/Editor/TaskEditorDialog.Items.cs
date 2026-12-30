using Bwc.TaskScheduler;
using Bwc.UI.Console.List;
using Bwc.UI.Dialogs;

namespace Bwc.Taskschd.Editor;

/// <summary>The Triggers and the Actions page.</summary>
internal sealed partial class TaskEditorDialog
{
    private const int MaxTriggers = 48;
    private const int MaxActions = 32;
    private ConsoleList _triggers = null!;
    private ConsoleList _actions = null!;

    private void CreateItems()
    {
        _triggers = RequireControl<ClassicDetailList>("EditorTriggers").List;
        _triggers.HasIcons = false;
        _triggers.MultiSelect = false;
        _triggers.SetColumns(
        [
            new ConsoleListColumn("trigger", Text("ColumnTrigger"), 150),
            new ConsoleListColumn("details", Text("ColumnDetails"), 320),
            new ConsoleListColumn("status", Text("ColumnStatus"), 80),
        ]);
        _triggers.SelectionChanged += (_, _) => SyncItems();
        _triggers.ItemActivated += (_, _) => OnCommand(TaskEditorTemplate.EditTriggerCommand, string.Empty);

        _actions = RequireControl<ClassicDetailList>("EditorActions").List;
        _actions.HasIcons = false;
        _actions.MultiSelect = false;
        _actions.SetColumns(
        [
            new ConsoleListColumn("action", Text("ColumnAction"), 150),
            new ConsoleListColumn("details", Text("ColumnDetails"), 360),
        ]);
        _actions.SelectionChanged += (_, _) => SyncItems();
        _actions.ItemActivated += (_, _) => OnCommand(TaskEditorTemplate.EditActionCommand, string.Empty);
    }

    private void LoadTriggers(int selected = -1)
    {
        _triggers.SetRows(_document.Triggers.Select(trigger => new ConsoleListRow(
            TaskText.TriggerKind(trigger),
            TaskText.TriggerDetails(trigger),
            TaskschdStrings.Text(trigger.IsEnabled ? "TriggerEnabled" : "StateDisabled")) { Tag = trigger }));
        Select(_triggers, selected);
    }

    private void LoadActions(int selected = -1)
    {
        _actions.SetRows(_document.Actions.Select(action => new ConsoleListRow(TaskText.ActionKind(action), TaskText.ActionDetails(action)) { Tag = action }));
        Select(_actions, selected);
    }

    private void Select(ConsoleList list, int index)
    {
        if (index >= 0 && list.Rows.Count > 0)
        {
            list.SelectIndex(Math.Min(index, list.Rows.Count - 1), focus: false);
        }

        SyncItems();
    }

    private static T? Selected<T>(ConsoleList list)
        where T : TaskItem => list.SelectedRows is [{ Tag: T item }, ..] ? item : null;

    private static int IndexOf<T>(IReadOnlyList<T> items, T item)
        where T : TaskItem => items.TakeWhile(other => !other.IsSame(item)).Count();

    private void SyncItems()
    {
        if (IsReadOnly)
        {
            return;
        }

        bool hasTrigger = Selected<TaskTrigger>(_triggers) is not null;
        SetControlEnabled("EditorEditTrigger", hasTrigger);
        SetControlEnabled("EditorDeleteTrigger", hasTrigger);

        TaskAction? action = Selected<TaskAction>(_actions);
        IReadOnlyList<TaskAction> all = _document.Actions;
        int index = action is null ? -1 : IndexOf(all, action);
        SetControlEnabled("EditorEditAction", action is not null);
        SetControlEnabled("EditorDeleteAction", action is not null);
        SetControlEnabled("EditorMoveUp", index > 0);
        SetControlEnabled("EditorMoveDown", index >= 0 && index < all.Count - 1);
    }

    private async Task NewTriggerAsync()
    {
        if (_document.Triggers.Count >= MaxTriggers)
        {
            await ShowMessageAsync(Text("ProblemTooManyTriggers"));
            return;
        }

        var dialog = new TriggerDialog(null, _currentUser);
        if (await dialog.ShowAsync(DialogWindowHandle) && dialog.Trigger is { } trigger)
        {
            _document.AddTrigger(trigger);
            LoadTriggers(_document.Triggers.Count - 1);
        }
    }

    private async Task EditTriggerAsync()
    {
        if (Selected<TaskTrigger>(_triggers) is not { } trigger)
        {
            return;
        }

        if (trigger is not KnownTrigger known)
        {
            await ShowMessageAsync(Text("ProblemEditTrigger"), ClassicMessageIcon.Information);
            return;
        }

        var dialog = new TriggerDialog(known, _currentUser);
        if (await dialog.ShowAsync(DialogWindowHandle) && dialog.Trigger is { } replacement)
        {
            int index = IndexOf(_document.Triggers, trigger);
            _document.ReplaceTrigger(trigger, replacement);
            LoadTriggers(index);
        }
    }

    private void DeleteTrigger()
    {
        if (Selected<TaskTrigger>(_triggers) is { } trigger)
        {
            int index = IndexOf(_document.Triggers, trigger);
            _document.RemoveTrigger(trigger);
            LoadTriggers(index);
        }
    }

    private async Task NewActionAsync()
    {
        if (_document.Actions.Count >= MaxActions)
        {
            await ShowMessageAsync(Text("ProblemTooManyActions"));
            return;
        }

        var dialog = new ActionDialog(null);
        if (await dialog.ShowAsync(DialogWindowHandle) && dialog.Action is { } action)
        {
            _document.AddAction(action);
            LoadActions(_document.Actions.Count - 1);
        }
    }

    private async Task EditActionAsync()
    {
        if (Selected<TaskAction>(_actions) is not { } action)
        {
            return;
        }

        if (action is not ExecAction program)
        {
            await ShowMessageAsync(Text("ProblemEditAction"), ClassicMessageIcon.Information);
            return;
        }

        var dialog = new ActionDialog(program);
        if (await dialog.ShowAsync(DialogWindowHandle) && dialog.Action is { } replacement)
        {
            int index = IndexOf(_document.Actions, action);
            _document.ReplaceAction(action, replacement);
            LoadActions(index);
        }
    }

    private void DeleteAction()
    {
        if (Selected<TaskAction>(_actions) is { } action)
        {
            int index = IndexOf(_document.Actions, action);
            _document.RemoveAction(action);
            LoadActions(index);
        }
    }

    private void MoveAction(int offset)
    {
        if (Selected<TaskAction>(_actions) is { } action)
        {
            int index = IndexOf(_document.Actions, action) + offset;
            if (index >= 0 && index < _document.Actions.Count)
            {
                _document.MoveAction(action, offset);
                LoadActions(index);
            }
        }
    }

    private EditProblem? CheckItems(TaskDocument document) =>
        document.Actions.Count == 0 ? EditProblem.From("ProblemNoAction") with { Page = TaskEditorTemplate.ActionsPage }
        : document.Actions.Any(IsDeprecated) ? EditProblem.From("ProblemDeprecated") with { Page = TaskEditorTemplate.ActionsPage }
        : null;
}
