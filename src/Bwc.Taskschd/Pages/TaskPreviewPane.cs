using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.TaskScheduler.History;
using Bwc.UI.Console.List;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Bwc.Taskschd.Pages;

/// <summary>
/// The pages of the selected task below the list. It only reads (failure mode B8). Without one selected task it is empty.
/// The history is read when its page shows.
/// </summary>
internal sealed class TaskPreviewPane : UserControl
{
    private readonly IReadOnlyList<ClassicPropertySheetPageDefinition> _templates = TaskPreviewTemplates.Create();
    private readonly ClassicPageView _pages;
    private readonly LoadSlot _taskLoad = new();
    private readonly TaskHistoryPage _history;
    private ITaskManager? _manager;
    private TaskRecord? _task;

    internal TaskPreviewPane()
    {
        _pages = new ClassicPageView("TaskschdPreview", TaskschdStrings.Page("PreviewName"), _templates);
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        var root = new Grid { Background = (Brush)Application.Current.Resources["BwcFaceBrush"] };
        root.Children.Add(_pages);
        Content = root;
        List("PreviewTriggers").SetColumns(
        [
            new ConsoleListColumn("trigger", TaskschdStrings.Page("ColumnTrigger"), 130),
            new ConsoleListColumn("details", TaskschdStrings.Page("ColumnDetails"), 330),
            new ConsoleListColumn("status", TaskschdStrings.List("ColumnStatus"), 80),
        ]);
        List("PreviewActions").SetColumns(
        [
            new ConsoleListColumn("action", TaskschdStrings.Page("ColumnAction"), 130),
            new ConsoleListColumn("details", TaskschdStrings.Page("ColumnDetails"), 410),
        ]);
        List("PreviewTriggers").HasIcons = false;
        List("PreviewActions").HasIcons = false;
        _history = new TaskHistoryPage(_pages, "PreviewHistory", "PreviewHistoryStatus", "PreviewEvent");
        _history.StateRead += (_, isEnabled) => SetHistoryState(isEnabled);
        _pages.ActivePageChanged += OnActivePageChanged;
        Show(null, null);
    }

    /// <summary>Raised after the user chose another page.</summary>
    internal event EventHandler? ActivePageChanged;

    internal int ActivePage
    {
        get => _pages.ActivePage;
        set => _pages.ActivePage = value;
    }

    private bool IsHistoryShown => ActivePage == TaskPreviewTemplates.HistoryPage;

    internal IReadOnlyList<Control> FocusStops() => _pages.Visibility == Visibility.Visible ? _pages.FocusStops() : [];

    internal void MovePage(bool forward) => _pages.MovePage(forward);

    internal void SetHistoryState(bool? isEnabled) => _pages.SetPageTitle(
        TaskPreviewTemplates.HistoryPage,
        TaskschdStrings.Page(isEnabled == false ? "PageHistoryDisabled" : "PageHistory"));

    /// <summary>Shows a task, or nothing. The same task again is a refresh, which keeps the place in the lists.</summary>
    internal void Show(ITaskManager? manager, TaskRecord? task)
    {
        bool isRefresh = task is not null && _task?.Path == task.Path && ReferenceEquals(manager, _manager);
        if (isRefresh && task == _task && _pages.Visibility == Visibility.Visible)
        {
            return;
        }

        _manager = manager;
        _task = task;
        if (!isRefresh)
        {
            _history.Clear();
        }

        if (manager is null || task is null)
        {
            _taskLoad.Cancel();
            _pages.Visibility = Visibility.Collapsed;
            return;
        }

        ShowAsync(task, isRefresh).Forget("Task Scheduler preview");
        if (IsHistoryShown)
        {
            StartHistory();
        }
    }

    /// <summary>Reads the history again when it shows, for Refresh.</summary>
    internal void RefreshHistory()
    {
        _history.Forget();
        if (IsHistoryShown && _task is not null)
        {
            StartHistory();
        }
    }

    internal void Stop()
    {
        _taskLoad.Cancel();
        _history.Stop();
    }

    private ConsoleList List(string id) => _pages.PageControl<ClassicDetailList>(id).List;

    private async Task ShowAsync(TaskRecord task, bool isRefresh)
    {
        CancellationToken token = _taskLoad.Begin();
        try
        {
            TaskPreviewModel model = await Task.Run(() => TaskPreviewModel.Read(task), CancellationToken.None);
            if (!token.IsCancellationRequested)
            {
                Apply(model, isRefresh);
                _pages.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _taskLoad.End(token);
        }
    }

    private void Apply(TaskPreviewModel model, bool isRefresh)
    {
        foreach (ClassicControlDefinition control in _templates.SelectMany(page => page.Template.Controls))
        {
            switch (control.Kind)
            {
                case ClassicControlKind.Edit when control.AutomationId != "PreviewEvent":
                    string text = model.Texts.GetValueOrDefault(control.AutomationId, string.Empty);
                    TextBox box = _pages.PageControl<TextBox>(control.AutomationId);
                    if (box.Text != text)
                    {
                        box.Text = text;
                    }

                    break;
                case ClassicControlKind.CheckBox or ClassicControlKind.RadioButton:
                    _pages.PageControl<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>(control.AutomationId).IsChecked = model.Checked.Contains(control.AutomationId);
                    break;
            }
        }

        SetItems("PreviewTriggers", model.Triggers, isRefresh);
        SetItems("PreviewActions", model.Actions, isRefresh);
    }

    private void SetItems(string id, IReadOnlyList<string[]> items, bool isRefresh) =>
        List(id).SetRows(items.Select((cells, index) => new ConsoleListRow(cells) { Tag = index }), keepSelectionByTag: isRefresh);

    private void OnActivePageChanged(object? sender, EventArgs args)
    {
        if (IsHistoryShown && _task is not null)
        {
            StartHistory();
        }

        ActivePageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartHistory()
    {
        if (_manager is { } manager && _task is { } task)
        {
            _history.Show(manager, task.Path);
        }
    }
}
