using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.TaskScheduler.History;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// The query of an event trigger: a log with a source and a number, or the text of the query. A query that the basic form
/// cannot show is only in the custom form (failure mode C10).
/// </summary>
internal sealed class EventFields
{
    private const int MaxEventId = 65535;
    private static readonly string[] BasicControls = ["EventLogLabel", "EventLogName", "EventSourceLabel", "EventSourceName", "EventEventIdLabel", "EventNumber"];
    private static readonly string[] CustomControls = ["EventQueryLabel", "EventQueryText"];
    private static Task<IReadOnlyList<string>>? _logs;

    private readonly IClassicPageHost _host;
    private readonly ComboBox _logBox;
    private readonly ComboBox _sourceBox;
    private readonly ComboText _log;
    private readonly ComboText _source;
    private readonly TextBox _number;
    private readonly RadioButton? _basic;
    private readonly RadioButton? _custom;
    private readonly TextBox? _query;
    private readonly Func<string, Task<bool>>? _ask;
    private string _stored = string.Empty;

    /// <summary>The text that the box gave back for the stored query. A text box changes the line ends.</summary>
    private string _shown = string.Empty;
    private string _sourcesFor = string.Empty;
    private bool _isLoading;

    /// <summary>With a question, the window has both forms, and the question comes before a query is replaced.</summary>
    internal EventFields(IClassicPageHost host, Func<string, Task<bool>>? ask)
    {
        _host = host;
        _ask = ask;
        _logBox = host.PageControl<ComboBox>("EventLogName");
        _sourceBox = host.PageControl<ComboBox>("EventSourceName");
        _log = new ComboText(_logBox);
        _source = new ComboText(_sourceBox);
        _number = host.PageControl<TextBox>("EventNumber");
        _sourceBox.DropDownOpened += (_, _) => FillSources();
        _sourceBox.GettingFocus += (_, _) => FillSources();
        if (ask is not null)
        {
            _basic = host.PageControl<RadioButton>("EventBasic");
            _custom = host.PageControl<RadioButton>("EventCustom");
            _query = host.PageControl<TextBox>("EventQueryText");
            _basic.Checked += (_, _) => ShowBasicAsync().Forget("Task Scheduler event form");
            _custom.Checked += (_, _) => ShowCustom();
        }
    }

    private bool IsCustom => _custom?.IsChecked == true;

    internal void Load(string subscription)
    {
        _isLoading = true;
        _stored = subscription;
        BasicEventFilter? filter = subscription.Length == 0 ? null : BasicEventFilter.TryParse(subscription);
        LoadBasic(filter);
        if (_basic is not null && _custom is not null && _query is not null)
        {
            _query.Text = Readable(subscription);
            _shown = _query.Text;
            _basic.IsChecked = subscription.Length == 0 || filter is not null;
            _custom.IsChecked = _basic.IsChecked != true;
            SyncForm();
        }

        _isLoading = false;
    }

    /// <summary>Fills the list of the logs. It is read once, in the background (failure mode C12).</summary>
    internal async Task FillLogsAsync()
    {
        if (_logBox.ItemsSource is not null)
        {
            return;
        }

        try
        {
            IReadOnlyList<string> logs = await (_logs ??= Task.Run(() => EventLogCatalog.GetLogs()));
            string text = _log.Text;
            _logBox.ItemsSource = logs.ToArray();
            _log.Text = text;
        }
        catch (TaskSchedulerException error)
        {
            _logs = null;
            Log.Warn("The list of event logs could not be read: " + TaskErrorText.Describe(error));
        }
    }

    /// <summary>Reads the query, and lets Windows check it. The query that was read comes back when nothing changed.</summary>
    internal EditProblem? TryRead(out string subscription)
    {
        subscription = _stored;
        if (IsCustom)
        {
            if (_stored.Length > 0 && _query!.Text == _shown)
            {
                return null;
            }

            subscription = _query!.Text.Trim().ReplaceLineEndings(Environment.NewLine);
            return Check(subscription, _query);
        }

        string log = _log.Text.Trim();
        string number = _number.Text.Trim();
        int id = 0;
        if (log.Length == 0)
        {
            return EditProblem.From("TriggerProblemLog", _log.FocusTarget);
        }

        if (number.Length > 0 && (!int.TryParse(number, NumberStyles.None, CultureInfo.CurrentCulture, out id) || id > MaxEventId))
        {
            return EditProblem.From("TriggerProblemEventId", _number);
        }

        var filter = new BasicEventFilter(log, _source.Text.Trim(), number.Length > 0 ? id : null);
        if (_stored.Length > 0 && filter == BasicEventFilter.TryParse(_stored))
        {
            return null;
        }

        try
        {
            subscription = filter.ToSubscription();
        }
        catch (ArgumentException)
        {
            return EditProblem.From("TriggerProblemSource", _source.FocusTarget);
        }

        return Check(subscription, _log.FocusTarget);
    }

    private static EditProblem? Check(string query, Control control)
    {
        try
        {
            EventLogCatalog.CheckQuery(query);
            return null;
        }
        catch (TaskSchedulerException error)
        {
            return EditProblem.From("TriggerProblemQuery", control, TaskErrorText.Describe(error));
        }
    }

    /// <summary>The query with line ends and indents, or as it is when it is no XML.</summary>
    private static string Readable(string query)
    {
        try
        {
            return System.Xml.Linq.XElement.Parse(query).ToString();
        }
        catch (System.Xml.XmlException)
        {
            return query;
        }
    }

    private void LoadBasic(BasicEventFilter? filter)
    {
        _log.Text = filter?.Log ?? string.Empty;
        _source.Text = filter?.Source ?? string.Empty;
        _number.Text = filter?.EventId?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
    }

    private void ShowCustom()
    {
        if (_isLoading)
        {
            return;
        }

        if (_log.Text.Trim().Length > 0 && TryReadBasic() is { } query)
        {
            _query!.Text = Readable(query);
        }

        SyncForm();
    }

    private string? TryReadBasic()
    {
        try
        {
            int? id = int.TryParse(_number.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out int number) ? number : null;
            return new BasicEventFilter(_log.Text.Trim(), _source.Text.Trim(), id).ToSubscription();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private async Task ShowBasicAsync()
    {
        if (_isLoading)
        {
            return;
        }

        string query = _query!.Text.Trim();
        BasicEventFilter? filter = query.Length == 0 ? null : BasicEventFilter.TryParse(query);
        if (query.Length > 0 && filter is null && !await _ask!(TaskschdStrings.Editor("TriggerReplaceQuery")))
        {
            _isLoading = true;
            _custom!.IsChecked = true;
            _isLoading = false;
            return;
        }

        LoadBasic(filter);
        SyncForm();
    }

    private void SyncForm()
    {
        foreach ((string[] ids, bool isShown) in new[] { (BasicControls, !IsCustom), (CustomControls, IsCustom) })
        {
            foreach (string id in ids)
            {
                _host.PageControl<FrameworkElement>(id).Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void FillSources()
    {
        string log = _log.Text.Trim();
        if (log != _sourcesFor)
        {
            _sourcesFor = log;
            string text = _source.Text;
            _sourceBox.ItemsSource = log.Length == 0 ? Array.Empty<string>() : EventLogCatalog.GetSources(log).ToArray();
            _source.Text = text;
        }
    }
}
