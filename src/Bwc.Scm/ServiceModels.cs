namespace Bwc.Scm;

[Flags]
public enum ServiceAcceptedControls
{
    None = 0,
    Stop = 1 << 0,
    PauseContinue = 1 << 1,
    Shutdown = 1 << 2,
    ParameterChange = 1 << 3,
    NetBindChange = 1 << 4,
    HardwareProfileChange = 1 << 5,
    PowerEvent = 1 << 6,
    SessionChange = 1 << 7,
    PreShutdown = 1 << 8,
    TimeChange = 1 << 9,
    TriggerEvent = 1 << 10,
    UserModeReboot = 1 << 11,
}

public enum ServiceState
{
    Unknown,
    Stopped,
    StartPending,
    StopPending,
    Running,
    ContinuePending,
    PausePending,
    Paused,
}

public enum ServiceStartMode
{
    Unknown,
    Boot,
    System,
    Automatic,
    Manual,
    Disabled,
}

public enum ServiceControl
{
    Stop,
    Pause,
    Continue,
}

public enum ServiceRecoveryActionKind
{
    None,
    RestartService,
    RebootComputer,
    RunCommand,
    OwnRestart = 4,
}

public sealed record ServiceRecord(
    string ServiceName,
    string DisplayName,
    ServiceState State);

public sealed record ServiceStatusRecord(
    string ServiceName,
    ServiceState State,
    ServiceAcceptedControls AcceptedControls,
    uint CheckPoint,
    TimeSpan WaitHint,
    int Win32ExitCode,
    int ServiceSpecificExitCode);

public sealed record ServiceConfigurationRecord(
    string ServiceName,
    string DisplayName,
    string BinaryPath,
    string Account,
    IReadOnlyList<string> Dependencies,
    string Description,
    ServiceStartMode StartMode,
    bool DelayedStart,
    IReadOnlyList<ServiceTriggerInformation> Triggers,
    bool InteractWithDesktop = false)
{
    public void Deconstruct(
        out string ServiceName,
        out string DisplayName,
        out string BinaryPath,
        out string Account,
        out IReadOnlyList<string> Dependencies,
        out string Description,
        out ServiceStartMode StartMode,
        out bool DelayedStart,
        out IReadOnlyList<ServiceTriggerInformation> Triggers)
    {
        ServiceName = this.ServiceName;
        DisplayName = this.DisplayName;
        BinaryPath = this.BinaryPath;
        Account = this.Account;
        Dependencies = this.Dependencies;
        Description = this.Description;
        StartMode = this.StartMode;
        DelayedStart = this.DelayedStart;
        Triggers = this.Triggers;
    }
}

public sealed record ServiceTriggerInformation(
    uint Type,
    uint Action,
    IReadOnlyList<ServiceTriggerData> Data);

public sealed record ServiceTriggerData(
    uint DataType,
    ReadOnlyMemory<byte> Data);

public sealed record ServiceRecoveryAction(
    ServiceRecoveryActionKind Kind,
    TimeSpan Delay);

public sealed record ServiceRecoveryConfiguration(
    IReadOnlyList<ServiceRecoveryAction> Actions,
    TimeSpan ResetPeriod,
    string? Command,
    string? RebootMessage,
    bool RunActionsOnNonCrashFailures);

public sealed record ServiceConfigurationChange(
    ServiceStartMode? StartMode = null,
    bool? DelayedStart = null,
    ServiceAccountChange? Account = null);

public sealed record ServiceAccountChange(
    string AccountName,
    ReadOnlyMemory<char> Password,
    bool? InteractWithDesktop = null)
{
    /// <summary>False preserves the existing password; true treats even an empty value as explicit.</summary>
    public bool PasswordIsSpecified { get; init; } = true;

    public static ServiceAccountChange WithoutPasswordChange(
        string accountName,
        bool? interactWithDesktop = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountName);
        return new ServiceAccountChange(accountName, ReadOnlyMemory<char>.Empty, interactWithDesktop)
        {
            PasswordIsSpecified = false,
        };
    }

    public override string ToString() => $"{nameof(ServiceAccountChange)} {{ AccountName = {AccountName}, Password = [redacted] }}";

    public void Deconstruct(out string AccountName, out ReadOnlyMemory<char> Password)
    {
        AccountName = this.AccountName;
        Password = this.Password;
    }
}

public enum ScmWriteOperation
{
    StartService,
    ControlService,
    ChangeConfiguration,
    ChangeRecoveryConfiguration,
    GrantLogonRight,
}

public sealed record ScmWriteRequest(
    string? ComputerName,
    string ServiceName,
    ScmWriteOperation Operation);
