using System.Globalization;
using Bwc.TaskScheduler;

namespace Bwc.Taskschd.Pages;

/// <summary>
/// The texts and states of one task for the preview. It is made on a worker thread, because names of accounts and texts
/// from resource files can take long.
/// </summary>
internal sealed record TaskPreviewModel(string Path)
{
    internal IReadOnlyDictionary<string, string> Texts { get; private init; } = new Dictionary<string, string>();

    /// <summary>The names of the boxes that are checked.</summary>
    internal IReadOnlySet<string> Checked { get; private init; } = new HashSet<string>();

    internal IReadOnlyList<string[]> Triggers { get; private init; } = [];

    internal IReadOnlyList<string[]> Actions { get; private init; } = [];

    internal static TaskPreviewModel Read(TaskRecord task)
    {
        if (task.ErrorCode != 0)
        {
            return OnlyError(task, TaskErrorText.Describe(task.ErrorCode));
        }

        try
        {
            return Read(task, TaskDocument.Parse(task.Xml));
        }
        catch (TaskSchedulerException error)
        {
            return OnlyError(task, TaskErrorText.Describe(error));
        }
    }

    private static TaskPreviewModel OnlyError(TaskRecord task, string error) => new(task.Path)
    {
        Texts = new Dictionary<string, string>
        {
            ["PreviewName"] = task.Name,
            ["PreviewLocation"] = TaskPaths.ParentOf(task.Path),
            ["PreviewDescription"] = error,
        },
    };

    private static TaskPreviewModel Read(TaskRecord task, TaskDocument document)
    {
        TaskPrincipal principal = document.Principal;
        TaskSettings settings = document.Settings;
        TaskLogonType logon = principal.LogonType;
        bool isLimited = settings.TimeLimit.Value != TimeSpan.Zero;
        bool onlyLoggedOn = logon is TaskLogonType.InteractiveToken or TaskLogonType.Group;
        (string Name, bool IsChecked)[] boxes =
        [
            ("PreviewLoggedOn", onlyLoggedOn),
            ("PreviewAnyLogon", !onlyLoggedOn && logon != TaskLogonType.Unknown),
            ("PreviewS4U", logon == TaskLogonType.S4U),
            ("PreviewHighest", principal.IsHighestAvailable),
            ("PreviewHidden", settings.IsHidden),
            ("PreviewIdleFor", settings.OnlyIfIdle),
            ("PreviewIdleStop", settings.StopOnIdleEnd),
            ("PreviewIdleRestart", settings.RestartOnIdle),
            ("PreviewMainsPower", settings.OnlyOnMainsPower),
            ("PreviewStopOnBattery", settings.StopOnBattery),
            ("PreviewWake", settings.WakeToRun),
            ("PreviewNetwork", settings.OnlyIfNetworkAvailable),
            ("PreviewDemandStart", settings.AllowDemandStart),
            ("PreviewStartWhenAvailable", settings.StartWhenAvailable),
            ("PreviewRestart", settings.RestartInterval is not null),
            ("PreviewTimeLimitOn", isLimited),
            ("PreviewHardTerminate", settings.AllowHardTerminate),
            ("PreviewDeleteExpiredOn", settings.DeleteExpiredAfter is not null),
        ];
        return new TaskPreviewModel(task.Path)
        {
            Texts = new Dictionary<string, string>
            {
                ["PreviewName"] = task.Name,
                ["PreviewLocation"] = TaskPaths.ParentOf(task.Path),
                ["PreviewAuthor"] = document.Registration.AuthorText,
                ["PreviewDescription"] = document.Registration.DescriptionText,
                ["PreviewAccount"] = TaskText.Account(principal.GroupId.Length > 0 ? principal.GroupId : principal.UserId),
                ["PreviewVersion"] = TaskText.Version(document.Version),
                ["PreviewIdleDuration"] = Duration(settings.IdleDuration),
                ["PreviewIdleWait"] = Duration(settings.IdleWaitTimeout),
                ["PreviewNetworkName"] = settings.NetworkName.Length > 0 ? settings.NetworkName : TaskschdStrings.Page("ConditionsAnyNetwork"),
                ["PreviewRestartInterval"] = Duration(settings.RestartInterval),
                ["PreviewRestartCount"] = settings.RestartInterval is null ? string.Empty : settings.RestartCount.ToString(CultureInfo.CurrentCulture),
                ["PreviewTimeLimit"] = isLimited ? TaskText.Duration(settings.TimeLimit) : string.Empty,
                ["PreviewDeleteExpired"] = settings.DeleteExpiredAfter is { Value.Ticks: 0 }
                    ? TaskschdStrings.Page("SettingsImmediately")
                    : Duration(settings.DeleteExpiredAfter),
                ["PreviewPolicy"] = TaskText.Policy(settings.MultipleInstances),
            },
            Checked = boxes.Where(box => box.IsChecked).Select(box => box.Name).ToHashSet(StringComparer.Ordinal),
            Triggers = [.. document.Triggers.Select(trigger => new[] { TaskText.TriggerKind(trigger), TaskText.TriggerDetails(trigger), TaskschdStrings.Text(trigger.IsEnabled ? "TriggerEnabled" : "StateDisabled") })],
            Actions = [.. document.Actions.Select(action => new[] { TaskText.ActionKind(action), TaskText.ActionDetails(action) })],
        };
    }

    private static string Duration(TaskDuration? duration) => duration is { } value ? TaskText.Duration(value) : string.Empty;
}
