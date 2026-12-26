namespace Bwc.Scm;

/// <summary>
/// The delayed flag after a configuration change. Windows keeps the flag of a service that does not start
/// automatically and ignores it, so only a real change of the start mode, or an explicit value, touches it.
/// The native writer and the E2E fake use this one rule.
/// </summary>
internal readonly record struct ServiceStartPlan(bool DelayedStart, bool WritesDelayedStart)
{
    public static ServiceStartPlan For(
        ServiceConfigurationChange change,
        ServiceStartMode currentMode,
        bool currentDelayedStart)
    {
        ServiceStartMode targetMode = change.StartMode ?? currentMode;
        if (change.DelayedStart is { } requested)
        {
            return requested && targetMode != ServiceStartMode.Automatic
                ? throw new ArgumentException("Delayed auto-start requires the Automatic start mode.", nameof(change))
                : new ServiceStartPlan(requested, WritesDelayedStart: true);
        }

        bool delayedStart = currentDelayedStart
            && (targetMode == currentMode || targetMode == ServiceStartMode.Automatic);
        return new ServiceStartPlan(delayedStart, delayedStart != currentDelayedStart);
    }
}
