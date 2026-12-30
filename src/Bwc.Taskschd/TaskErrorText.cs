using System.Globalization;
using System.Runtime.InteropServices;
using Bwc.TaskScheduler;

namespace Bwc.Taskschd;

/// <summary>Errors of the engine as texts for the user. The code is always part of the text.</summary>
internal static class TaskErrorText
{
    private const int ServerUnavailable = unchecked((int)0x800706BA);
    private const int EndpointsMissing = unchecked((int)0x800706D9);
    private const int AlreadyExists = unchecked((int)0x800700B7);
    private const int TaskDisabled = unchecked((int)0x80041326); // SCHED_E_TASK_DISABLED
    private const int NotOnDemand = unchecked((int)0x80041328); // SCHED_E_START_ON_DEMAND
    private const int ServiceNotRunning = unchecked((int)0x80041315); // SCHED_E_SERVICE_NOT_RUNNING

    internal const int DirectoryNotEmpty = unchecked((int)0x80070091);
    private const int LogonFailure = unchecked((int)0x8007052E);
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int FileNotFound = unchecked((int)0x80070002);
    private const int PathNotFound = unchecked((int)0x80070003);

    internal static bool IsAccessDenied(TaskSchedulerException error) => error.ErrorCode == AccessDenied;

    internal static bool IsNotFound(TaskSchedulerException error) => error.ErrorCode is FileNotFound or PathNotFound;

    /// <summary>True when Windows did not take the name or the password of the account.</summary>
    internal static bool IsWrongPassword(TaskSchedulerException error) => error.ErrorCode == LogonFailure;

    /// <summary>True when Windows refused a change and this window has normal rights (failure mode C5).</summary>
    internal static bool NeedsAdministrator(Exception error) =>
        error is TaskSchedulerException { ErrorCode: AccessDenied } && !Environment.IsPrivilegedProcess;

    internal static string Describe(Exception error) => error switch
    {
        TaskSchedulerException { Element: { Length: > 0 } element } task => string.Format(
            CultureInfo.CurrentCulture, TaskschdStrings.Text("ErrorElement"), Describe(task.ErrorCode), element, task.Value ?? string.Empty),
        TaskSchedulerException task => Describe(task.ErrorCode),
        _ => string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Text("ErrorUnexpected"), error.GetType().Name),
    };

    internal static string Describe(int code)
    {
        string number = code.ToString("X8", CultureInfo.InvariantCulture);
        string message = code switch
        {
            ServerUnavailable or EndpointsMissing or ServiceNotRunning => TaskschdStrings.Text("ErrorService"),
            TaskDisabled => TaskschdStrings.Text("ErrorDisabled"),
            NotOnDemand => TaskschdStrings.Text("ErrorNotOnDemand"),
            AlreadyExists => TaskschdStrings.Text("ErrorNameExists"),
            _ => Marshal.GetPInvokeErrorMessage(code).Trim(),
        };
        return string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Text("ErrorCode"), message, number);
    }
}
