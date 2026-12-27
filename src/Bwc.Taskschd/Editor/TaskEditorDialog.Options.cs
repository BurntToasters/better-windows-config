using System.Globalization;
using Bwc.TaskScheduler;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// The Conditions and the Settings page. A value whose box is off or that is not changed is not written (A2, E1).
/// </summary>
internal sealed partial class TaskEditorDialog
{
    private const int MaxRestarts = 999;
    private static readonly TimeSpan LongestRestart = TimeSpan.FromDays(31);
    private static readonly TaskInstancesPolicy[] OfferedPolicies =
        [TaskInstancesPolicy.IgnoreNew, TaskInstancesPolicy.Parallel, TaskInstancesPolicy.Queue, TaskInstancesPolicy.StopExisting];

    private DurationField _idleDuration = null!;
    private DurationField _idleWait = null!;
    private DurationField _restartInterval = null!;
    private DurationField _timeLimit = null!;
    private DurationField _deleteExpired = null!;
    private KnownNetwork[] _networks = [];

    private void CreateConditions()
    {
        _idleDuration = new DurationField(RequireControl<ComboBox>("EditorIdleDuration"), EditorPresets.IdleTimes);
        _idleWait = new DurationField(RequireControl<ComboBox>("EditorIdleWaitTime"), EditorPresets.IdleWaits, (Text("DoNotWait"), EditorPresets.Of(TimeSpan.Zero)));
        Follow(SyncConditions, "EditorIdleFor", "EditorIdleStop", "EditorMainsPower", "EditorNetwork");
    }

    private void CreateSettings()
    {
        _restartInterval = new DurationField(RequireControl<ComboBox>("EditorRestartInterval"), EditorPresets.Restarts);
        _timeLimit = new DurationField(RequireControl<ComboBox>("EditorTimeLimitTime"), EditorPresets.TaskLimits);
        _deleteExpired = new DurationField(RequireControl<ComboBox>("EditorDeleteExpiredTime"), EditorPresets.Deletions, (Text("Immediately"), EditorPresets.Of(TimeSpan.Zero)));
        RequireControl<ComboBox>("EditorPolicyChoice").ItemsSource = OfferedPolicies.Select(TaskText.Policy).ToArray();
        Follow(SyncSettings, "EditorRestart", "EditorTimeLimit", "EditorDeleteExpired");
    }

    private void Follow(Action sync, params string[] boxes)
    {
        foreach (string id in boxes)
        {
            CheckBox box = RequireControl<CheckBox>(id);
            box.Checked += (_, _) => sync();
            box.Unchecked += (_, _) => sync();
        }
    }

    private void LoadConditions()
    {
        TaskSettings settings = _document.Settings;
        SetOn("EditorIdleFor", settings.OnlyIfIdle);
        _idleDuration.Load(settings.IdleDuration, EditorPresets.Of(EditorPresets.Minutes(10)));
        _idleWait.Load(settings.IdleWaitTimeout, EditorPresets.Of(EditorPresets.Hours(1)));
        SetOn("EditorIdleStop", settings.StopOnIdleEnd);
        SetOn("EditorIdleRestart", settings.RestartOnIdle);
        SetOn("EditorMainsPower", settings.OnlyOnMainsPower);
        SetOn("EditorStopOnBattery", settings.StopOnBattery);
        SetOn("EditorWake", settings.WakeToRun);
        SetOn("EditorNetwork", settings.OnlyIfNetworkAvailable);

        // A network that this computer does not know keeps its stored name (failure mode E3).
        var any = new KnownNetwork(Text("AnyNetwork"), string.Empty);
        IReadOnlyList<KnownNetwork> known = NetworkCatalog.Read();
        KnownNetwork? stored = settings.NetworkId.Length == 0 ? null
            : known.FirstOrDefault(network => IsSameNetwork(network.Id, settings.NetworkId)) ?? new KnownNetwork(settings.NetworkName.Length > 0 ? settings.NetworkName : settings.NetworkId, settings.NetworkId);
        _networks = [any, .. stored is null || known.Contains(stored) ? known : [stored, .. known]];
        ComboBox choice = RequireControl<ComboBox>("EditorNetworkChoice");
        choice.ItemsSource = _networks.Select(network => network.Name).ToArray();
        choice.SelectedIndex = stored is null ? 0 : Array.IndexOf(_networks, stored);
        SyncConditions();
    }

    private static bool IsSameNetwork(string first, string second) =>
        Guid.TryParse(first, out Guid left) && Guid.TryParse(second, out Guid right) && left == right;

    private void SyncConditions()
    {
        bool isIdle = IsOn("EditorIdleFor");
        _idleDuration.Box.IsEnabled = isIdle;
        _idleWait.Box.IsEnabled = isIdle;
        SetControlEnabled("EditorIdleStop", isIdle);
        SetControlEnabled("EditorIdleRestart", isIdle && IsOn("EditorIdleStop"));
        SetControlEnabled("EditorStopOnBattery", IsOn("EditorMainsPower"));
        RequireControl<ComboBox>("EditorNetworkChoice").IsEnabled = IsOn("EditorNetwork");
    }

    private EditProblem? ApplyConditions(TaskDocument document)
    {
        TaskSettings settings = document.Settings;
        bool wasIdle = settings.OnlyIfIdle;
        settings.OnlyIfIdle = IsOn("EditorIdleFor");

        // A box can show the default of a missing time, or a stored time that is too short. Both stay (failure mode A3a).
        if (settings.OnlyIfIdle && (!wasIdle || _idleDuration.IsChanged || _idleWait.IsChanged))
        {
            if (!_idleDuration.TryRead(out TaskDuration? duration))
            {
                return EditProblem.ForDuration(_idleDuration);
            }

            if (!_idleWait.TryRead(out TaskDuration? wait))
            {
                return EditProblem.ForDuration(_idleWait);
            }

            bool isNewDuration = !wasIdle || _idleDuration.IsChanged;
            if (isNewDuration && duration is { Value: { } time } && time < TimeSpan.FromMinutes(1))
            {
                return EditProblem.From("ProblemDurationShort", _idleDuration.FocusTarget, TaskText.Duration(EditorPresets.Of(TimeSpan.FromMinutes(1))));
            }

            settings.IdleDuration = isNewDuration ? duration : settings.IdleDuration;
            settings.IdleWaitTimeout = !wasIdle || _idleWait.IsChanged ? wait : settings.IdleWaitTimeout;
        }

        settings.StopOnIdleEnd = IsOn("EditorIdleStop");
        settings.RestartOnIdle = IsOn("EditorIdleRestart");
        settings.OnlyOnMainsPower = IsOn("EditorMainsPower");
        settings.StopOnBattery = IsOn("EditorStopOnBattery");
        settings.WakeToRun = IsOn("EditorWake");
        settings.OnlyIfNetworkAvailable = IsOn("EditorNetwork");
        int index = RequireControl<ComboBox>("EditorNetworkChoice").SelectedIndex;
        if (settings.OnlyIfNetworkAvailable && index >= 0 && !IsSameNetwork(_networks[index].Id, settings.NetworkId) && _networks[index].Id != settings.NetworkId)
        {
            settings.SetNetwork(index == 0 ? string.Empty : _networks[index].Name, _networks[index].Id);
        }

        return null;
    }

    private void LoadSettings()
    {
        TaskSettings settings = _document.Settings;
        SetOn("EditorDemandStart", settings.AllowDemandStart);
        SetOn("EditorStartWhenAvailable", settings.StartWhenAvailable);
        SetOn("EditorRestart", settings.RestartInterval is not null);
        _restartInterval.Load(settings.RestartInterval, EditorPresets.Of(EditorPresets.Minutes(1)));
        RequireControl<TextBox>("EditorRestartNumber").Text = (settings.RestartInterval is null ? 3 : settings.RestartCount).ToString(CultureInfo.CurrentCulture);

        // Zero means no limit.
        bool isLimited = settings.TimeLimit.Value != TimeSpan.Zero;
        SetOn("EditorTimeLimit", isLimited);
        _timeLimit.Load(isLimited ? settings.TimeLimit : null, EditorPresets.Of(EditorPresets.Days(3)));
        SetOn("EditorHardTerminate", settings.AllowHardTerminate);
        SetOn("EditorDeleteExpired", settings.DeleteExpiredAfter is not null);
        _deleteExpired.Load(settings.DeleteExpiredAfter, EditorPresets.Of(EditorPresets.Days(30)));
        RequireControl<ComboBox>("EditorPolicyChoice").SelectedIndex = Array.IndexOf(OfferedPolicies, settings.MultipleInstances);
        SyncSettings();
    }

    private void SyncSettings()
    {
        bool isRestarted = IsOn("EditorRestart");
        _restartInterval.Box.IsEnabled = isRestarted;
        SetControlEnabled("EditorRestartNumber", isRestarted);
        _timeLimit.Box.IsEnabled = IsOn("EditorTimeLimit");
        _deleteExpired.Box.IsEnabled = IsOn("EditorDeleteExpired");
    }

    private EditProblem? ApplySettings(TaskDocument document)
    {
        TaskSettings settings = document.Settings;
        settings.AllowDemandStart = IsOn("EditorDemandStart");
        settings.StartWhenAvailable = IsOn("EditorStartWhenAvailable");
        settings.AllowHardTerminate = IsOn("EditorHardTerminate");
        return ApplyRestart(settings) ?? ApplyTimeLimit(settings) ?? ApplyDeletion(document) ?? ApplyPolicy(settings);
    }

    private EditProblem? ApplyRestart(TaskSettings settings)
    {
        if (!IsOn("EditorRestart"))
        {
            settings.SetRestart(null, 0);
            return null;
        }

        if (!_restartInterval.TryRead(out TaskDuration? interval) || interval is null)
        {
            return EditProblem.ForDuration(_restartInterval);
        }

        if (interval.Value.Value is { } time && (time < TimeSpan.FromMinutes(1) || time > LongestRestart))
        {
            bool isShort = time < TimeSpan.FromMinutes(1);
            return EditProblem.From(
                isShort ? "ProblemDurationShort" : "ProblemDurationLong",
                _restartInterval.FocusTarget,
                TaskText.Duration(EditorPresets.Of(isShort ? TimeSpan.FromMinutes(1) : LongestRestart)));
        }

        TextBox number = RequireControl<TextBox>("EditorRestartNumber");
        if (!int.TryParse(number.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out int count) || count is < 1 or > MaxRestarts)
        {
            return EditProblem.From("ProblemRestartCount", number);
        }

        settings.SetRestart(interval, count);
        return null;
    }

    private EditProblem? ApplyTimeLimit(TaskSettings settings)
    {
        if (!IsOn("EditorTimeLimit"))
        {
            settings.TimeLimit = EditorPresets.Of(TimeSpan.Zero);
            return null;
        }

        if (!_timeLimit.TryRead(out TaskDuration? limit) || limit is not { } time)
        {
            return EditProblem.ForDuration(_timeLimit);
        }

        if (EditProblem.ForZero(_timeLimit, time) is { } zero)
        {
            return zero;
        }

        settings.TimeLimit = time;
        return null;
    }

    private EditProblem? ApplyDeletion(TaskDocument document)
    {
        if (!IsOn("EditorDeleteExpired"))
        {
            document.Settings.DeleteExpiredAfter = null;
            return null;
        }

        if (!_deleteExpired.TryRead(out TaskDuration? time) || time is null)
        {
            return EditProblem.ForDuration(_deleteExpired);
        }

        // Windows refuses this setting for a task that never expires (failure mode E2).
        document.Settings.DeleteExpiredAfter = time;
        return document.Triggers.Any(trigger => trigger.End is not null) ? null : EditProblem.From("ProblemDeleteExpired", RequireControl<CheckBox>("EditorDeleteExpired"));
    }

    private EditProblem? ApplyPolicy(TaskSettings settings)
    {
        int index = RequireControl<ComboBox>("EditorPolicyChoice").SelectedIndex;
        if (index >= 0)
        {
            settings.MultipleInstances = OfferedPolicies[index];
        }

        return null;
    }
}
