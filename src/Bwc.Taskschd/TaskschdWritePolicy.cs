using Bwc.TaskScheduler;

namespace Bwc.Taskschd;

/// <summary>Creates the write policy for the task manager of the window.</summary>
public static class TaskschdWritePolicy
{
#if BWC_E2E
    private const string RunIdEnvironmentVariable = "BWC_E2E_TASKSCHD_RUN_ID";
#endif

    /// <summary>
    /// The E2E build may change only the folder of the test run that started it. Without a run it changes nothing.
    /// </summary>
    public static ITaskWritePolicy Create()
    {
#if BWC_E2E
        try
        {
            return Environment.GetEnvironmentVariable(RunIdEnvironmentVariable) is { Length: > 0 } runId
                ? new SandboxTaskWritePolicy(runId)
                : new DenyAllTaskWritePolicy();
        }
        catch (ArgumentException)
        {
            // A malformed run id cannot widen the policy.
            return new DenyAllTaskWritePolicy();
        }
#else
        return new ShippingTaskWritePolicy();
#endif
    }
}
