using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Bwc.Scm.Native;

internal sealed partial class NativeScmBackend
{
    internal ScmSafeHandle OpenWriteManager(string operation, CancellationToken cancellationToken) =>
        OpenManager(ScManagerConnect, operation, cancellationToken);

    internal ScmSafeHandle OpenWriteService(
        ScmSafeHandle manager,
        string serviceName,
        uint desiredAccess,
        string operation,
        CancellationToken cancellationToken) =>
        OpenService(manager, serviceName, desiredAccess, operation, cancellationToken);

    internal (NativeServiceConfiguration Configuration, bool DelayedStart) ReadCurrentStartConfiguration(
        string serviceName,
        CancellationToken cancellationToken)
    {
        using ScmSafeHandle manager = OpenManager(ScManagerConnect, "QueryServiceConfig", cancellationToken);
        using ScmSafeHandle service = OpenService(manager, serviceName, ServiceQueryConfig, "QueryServiceConfig", cancellationToken);
        NativeServiceConfiguration configuration = ReadBaseConfiguration(service, cancellationToken);
        bool delayedStart = ReadDelayedAutoStart(service, cancellationToken);
        return (configuration, delayedStart);
    }

    void IScmBackend.Start(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        IReadOnlyList<string>? startParameters,
        CancellationToken cancellationToken) =>
        ScmWriter.Start(this, ticket, serviceName, startParameters, cancellationToken);

    void IScmBackend.Control(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken) =>
        ScmWriter.Control(this, ticket, serviceName, control, cancellationToken);

    void IScmBackend.ChangeConfiguration(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceConfigurationChange change,
        CancellationToken cancellationToken) =>
        ScmWriter.ChangeConfiguration(this, ticket, serviceName, change, cancellationToken);

    void IScmBackend.ChangeRecoveryConfiguration(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceRecoveryConfiguration change,
        CancellationToken cancellationToken) =>
        ScmWriter.ChangeRecoveryConfiguration(this, ticket, serviceName, change, cancellationToken);

    void IScmBackend.GrantLogonRight(
        ServiceManager.WriteTicket ticket,
        string serviceName,
        string accountName,
        CancellationToken cancellationToken) =>
        ScmWriter.GrantLogonRight(this, ticket, serviceName, accountName, cancellationToken);
}

internal static class ScmWriter
{
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceChangeConfig = 0x0002;
    private const uint ServiceStart = 0x0010;
    private const uint ServiceStop = 0x0020;
    private const uint ServicePauseContinue = 0x0040;
    private const uint ServiceNoChange = uint.MaxValue;
    private const uint ServiceConfigDelayedAutoStartInfo = 3;
    private const uint ServiceConfigFailureActions = 2;
    private const uint ServiceConfigFailureActionsFlag = 4;
    private const uint LsaPolicyLookupNames = 0x00000800;
    private const uint LsaPolicyCreateAccount = 0x00000010;
    private const uint ErrorInvalidData = 13;
    private const uint ErrorOperationAborted = 995;
    private const int ErrorInsufficientBuffer = 122;
    private const int MaximumNativeBufferBytes = 64 * 1024 * 1024;
    private const int MaximumServiceParameters = 1024;
    private const int MaximumRecoveryActions = 1024;
    private const int MaximumNativeStringCharacters = 32_767;
    private const uint ServiceInteractiveProcess = 0x00000100;
    private const string ServiceLogonRight = "SeServiceLogonRight";

    public static void Start(
        NativeScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        IReadOnlyList<string>? startParameters,
        CancellationToken cancellationToken)
    {
        DemandTicket(ticket);
        ServiceManager.ValidateServiceName(serviceName);
        string[] arguments = ValidateStartParameters(startParameters);
        cancellationToken.ThrowIfCancellationRequested();

        using ScmSafeHandle manager = backend.OpenWriteManager("StartService", cancellationToken);
        using ScmSafeHandle service = backend.OpenWriteService(manager, serviceName, ServiceStart, "StartService", cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        bool succeeded = ScmNativeMethods.StartServiceW(
            service,
            checked((uint)arguments.Length),
            arguments.Length == 0 ? null : arguments);
        if (!succeeded)
        {
            int error = Marshal.GetLastWin32Error();
            throw new ScmException("StartService", error);
        }
    }

    public static void Control(
        NativeScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceControl control,
        CancellationToken cancellationToken)
    {
        DemandTicket(ticket);
        ServiceManager.ValidateServiceName(serviceName);
        uint nativeControl = control switch
        {
            ServiceControl.Stop => 1,
            ServiceControl.Pause => 2,
            ServiceControl.Continue => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(control)),
        };
        uint desiredAccess = control switch
        {
            ServiceControl.Stop => ServiceStop,
            ServiceControl.Pause or ServiceControl.Continue => ServicePauseContinue,
            _ => throw new ArgumentOutOfRangeException(nameof(control)),
        };
        cancellationToken.ThrowIfCancellationRequested();

        using ScmSafeHandle manager = backend.OpenWriteManager("ControlService", cancellationToken);
        using ScmSafeHandle service = backend.OpenWriteService(manager, serviceName, desiredAccess, "ControlService", cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ScmNativeMethods.ControlService(service, nativeControl, out _))
        {
            int error = Marshal.GetLastWin32Error();
            throw new ScmException("ControlService", error);
        }
    }

    public static void ChangeConfiguration(
        NativeScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceConfigurationChange change,
        CancellationToken cancellationToken)
    {
        DemandTicket(ticket);
        ServiceManager.ValidateServiceName(serviceName);
        ArgumentNullException.ThrowIfNull(change);
        ValidateConfigurationChange(change);
        cancellationToken.ThrowIfCancellationRequested();

        bool needsStartConfiguration = change.StartMode.HasValue || change.DelayedStart.HasValue;
        bool needsCurrentServiceType = change.Account?.InteractWithDesktop is not null;
        (NativeScmBackend.NativeServiceConfiguration Configuration, bool DelayedStart) current = default;
        if (needsStartConfiguration || change.Account is not null)
        {
            current = backend.ReadCurrentStartConfiguration(serviceName, cancellationToken);
        }

        uint targetStartType = change.StartMode.HasValue
            ? ProjectStartType(change.StartMode.Value)
            : current.Configuration.StartType;
        bool targetDelayedStart = change.DelayedStart
            ?? (targetStartType == 2 ? current.DelayedStart : false);
        if (targetDelayedStart && targetStartType != 2)
        {
            throw new ArgumentException("Delayed auto-start requires the Automatic start mode.", nameof(change));
        }

        bool changeDelayedStart = change.DelayedStart.HasValue
            || (change.StartMode.HasValue
                && targetStartType != current.Configuration.StartType
                && current.DelayedStart != targetDelayedStart);
        uint targetServiceType = ServiceNoChange;
        if (needsCurrentServiceType)
        {
            targetServiceType = change.Account!.InteractWithDesktop == true
                ? current.Configuration.ServiceType | ServiceInteractiveProcess
                : current.Configuration.ServiceType & ~ServiceInteractiveProcess;
        }

        bool changeBaseConfiguration = change.StartMode.HasValue
            || change.Account is not null
            || needsCurrentServiceType;
        if (!changeBaseConfiguration && !changeDelayedStart)
        {
            return;
        }

        using var accountName = change.Account is null ? null : new NativeUtf16Buffer(change.Account.AccountName, "ChangeServiceConfig");
        using var password = change.Account is null ? null : CreatePasswordBuffer(change.Account);
        using var delayedInfo = changeDelayedStart ? new NativeStructBuffer<ServiceDelayedAutoStartInfoNative>(
            new ServiceDelayedAutoStartInfoNative { DelayedAutoStart = targetDelayedStart },
            "ChangeServiceConfig2DelayedAutoStart") : null;

        var applied = new List<string>(capacity: 2);
        try
        {
            using ScmSafeHandle manager = backend.OpenWriteManager("ChangeServiceConfig", cancellationToken);
            using ScmSafeHandle service = backend.OpenWriteService(
                manager,
                serviceName,
                ServiceChangeConfig | ServiceQueryConfig,
                "ChangeServiceConfig",
                cancellationToken);

            if (changeBaseConfiguration)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint startType = change.StartMode.HasValue ? ProjectStartType(change.StartMode.Value) : ServiceNoChange;
                if (!ScmNativeMethods.ChangeServiceConfigW(
                        service,
                        targetServiceType,
                        startType,
                        ServiceNoChange,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        accountName?.Handle ?? IntPtr.Zero,
                        password?.Handle ?? IntPtr.Zero,
                        IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new ScmException("ChangeServiceConfig", error);
                }

                applied.Add("ChangeServiceConfig");
            }

            if (changeDelayedStart)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ScmNativeMethods.ChangeServiceConfig2W(service, ServiceConfigDelayedAutoStartInfo, delayedInfo!.Handle))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new ScmException("ChangeServiceConfig2DelayedAutoStart", error);
                }

                applied.Add("ChangeServiceConfig2DelayedAutoStart");
            }
        }
        catch (Exception error) when (applied.Count > 0)
        {
            (string failedOperation, int errorCode) = DescribePartialFailure(error);
            throw PartialUpdate("ChangeConfigurationPartial", failedOperation, errorCode, applied, error);
        }

        ServiceConfigurationRecord actual;
        try
        {
            actual = backend.GetConfiguration(serviceName, CancellationToken.None);
        }
        catch (Exception error)
        {
            (string failedOperation, int errorCode) = DescribePartialFailure(error, "ReadBack");
            throw PartialUpdate("ChangeConfigurationPartial", failedOperation, errorCode, applied, error);
        }

        if ((change.StartMode.HasValue && actual.StartMode != change.StartMode.Value)
            || ((change.StartMode.HasValue || change.DelayedStart.HasValue) && actual.DelayedStart != targetDelayedStart)
            || (change.Account is not null
                && !actual.Account.Equals(change.Account.AccountName, StringComparison.OrdinalIgnoreCase))
            || (change.Account?.InteractWithDesktop is { } expectedDesktop
                && actual.InteractWithDesktop != expectedDesktop))
        {
            throw PartialUpdate(
                "ChangeConfigurationPartial",
                "ReadBackMismatch",
                (int)ErrorInvalidData,
                applied,
                new InvalidDataException("The service configuration did not match the requested values after the write."));
        }
    }

    public static void ChangeRecoveryConfiguration(
        NativeScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        ServiceRecoveryConfiguration change,
        CancellationToken cancellationToken)
    {
        DemandTicket(ticket);
        ServiceManager.ValidateServiceName(serviceName);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(change.Actions);
        ServiceRecoveryConfiguration stableChange = change with { Actions = change.Actions.ToArray() };
        (uint ResetPeriod, ScActionNative[] Actions) native = ValidateRecoveryConfiguration(stableChange);
        cancellationToken.ThrowIfCancellationRequested();

        using var rebootMessage = new NativeUtf16Buffer(stableChange.RebootMessage ?? string.Empty, "ChangeServiceFailureActions");
        using var command = new NativeUtf16Buffer(stableChange.Command ?? string.Empty, "ChangeServiceFailureActions");
        using var actions = new NativeArrayBuffer<ScActionNative>(native.Actions, "ChangeServiceFailureActions", allocateWhenEmpty: true);
        var nativeFailureActions = new ServiceFailureActionsNative
        {
            ResetPeriod = native.ResetPeriod,
            RebootMessage = rebootMessage?.Handle ?? IntPtr.Zero,
            Command = command?.Handle ?? IntPtr.Zero,
            ActionCount = checked((uint)native.Actions.Length),
            Actions = actions.Handle,
        };
        using var failureActionsInfo = new NativeStructBuffer<ServiceFailureActionsNative>(nativeFailureActions, "ChangeServiceFailureActions");
        using var failureActionsFlagInfo = new NativeStructBuffer<ServiceFailureActionsFlagNative>(
            new ServiceFailureActionsFlagNative { FailureActionsOnNonCrashFailures = stableChange.RunActionsOnNonCrashFailures },
            "ChangeServiceFailureActionsFlag");

        var applied = new List<string>(capacity: 2);
        try
        {
            using ScmSafeHandle manager = backend.OpenWriteManager("ChangeServiceFailureActions", cancellationToken);
            uint serviceAccess = ServiceChangeConfig;
            if (native.Actions.Any(action => action.Type == 1))
            {
                serviceAccess |= ServiceStart;
            }
            using ScmSafeHandle service = backend.OpenWriteService(
                manager,
                serviceName,
                serviceAccess,
                "ChangeServiceFailureActions",
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (!ScmNativeMethods.ChangeServiceConfig2W(service, ServiceConfigFailureActions, failureActionsInfo.Handle))
            {
                int error = Marshal.GetLastWin32Error();
                throw new ScmException("ChangeServiceFailureActions", error);
            }
            applied.Add("ChangeServiceFailureActions");

            cancellationToken.ThrowIfCancellationRequested();
            if (!ScmNativeMethods.ChangeServiceConfig2W(service, ServiceConfigFailureActionsFlag, failureActionsFlagInfo.Handle))
            {
                int error = Marshal.GetLastWin32Error();
                throw new ScmException("ChangeServiceFailureActionsFlag", error);
            }
            applied.Add("ChangeServiceFailureActionsFlag");
        }
        catch (Exception error) when (applied.Count > 0)
        {
            (string failedOperation, int errorCode) = DescribePartialFailure(error);
            throw PartialUpdate("ChangeRecoveryConfigurationPartial", failedOperation, errorCode, applied, error);
        }

        ServiceRecoveryConfiguration actual;
        try
        {
            actual = backend.GetRecoveryConfiguration(serviceName, CancellationToken.None);
        }
        catch (Exception error)
        {
            (string failedOperation, int errorCode) = DescribePartialFailure(error, "ReadBack");
            throw PartialUpdate("ChangeRecoveryConfigurationPartial", failedOperation, errorCode, applied, error);
        }

        if (!RecoveryConfigurationsEqual(stableChange, actual))
        {
            throw PartialUpdate(
                "ChangeRecoveryConfigurationPartial",
                "ReadBackMismatch",
                (int)ErrorInvalidData,
                applied,
                new InvalidDataException("The service recovery configuration did not match the requested values after the write."));
        }
    }

    public static void GrantLogonRight(
        NativeScmBackend backend,
        ServiceManager.WriteTicket ticket,
        string serviceName,
        string accountName,
        CancellationToken cancellationToken)
    {
        DemandTicket(ticket);
        ServiceManager.ValidateServiceName(serviceName);
        ValidateNativeString(accountName, nameof(accountName), allowEmpty: false);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsLocalComputer(backend.ComputerName))
        {
            throw new ScmException("GrantLogonRight", 50);
        }

        using ScmSafeHandle manager = backend.OpenWriteManager("GrantLogonRight", cancellationToken);
        using ScmSafeHandle service = backend.OpenWriteService(
            manager,
            serviceName,
            ServiceQueryConfig,
            "GrantLogonRight",
            cancellationToken);
        _ = service;

        cancellationToken.ThrowIfCancellationRequested();
        using NativeSidBuffer sid = ResolveAccountSid(accountName);
        cancellationToken.ThrowIfCancellationRequested();
        using SafeLsaPolicyHandle policy = OpenLocalLsaPolicy("GrantLogonRight");
        using var rightName = new NativeUtf16Buffer(ServiceLogonRight, "GrantLogonRight");
        var right = new LsaUnicodeString
        {
            Length = checked((ushort)(ServiceLogonRight.Length * sizeof(char))),
            MaximumLength = checked((ushort)((ServiceLogonRight.Length + 1) * sizeof(char))),
            Buffer = rightName.Handle,
        };

        cancellationToken.ThrowIfCancellationRequested();
        uint status = ScmNativeMethods.LsaAddAccountRights(policy, sid.Handle, ref right, 1);
        if (status != 0)
        {
            int error = checked((int)ScmNativeMethods.LsaNtStatusToWinError(status));
            throw new ScmException("GrantLogonRight", error);
        }
    }

    private static void DemandTicket(ServiceManager.WriteTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (!ticket.IsManagerIssued)
        {
            throw new InvalidOperationException("The SCM write ticket was not issued by ServiceManager.");
        }
    }

    private static string[] ValidateStartParameters(IReadOnlyList<string>? startParameters)
    {
        if (startParameters is null || startParameters.Count == 0)
        {
            return Array.Empty<string>();
        }
        if (startParameters.Count > MaximumServiceParameters)
        {
            throw new ArgumentException("Too many service start parameters were supplied.", nameof(startParameters));
        }

        var values = new string[startParameters.Count];
        long totalCharacters = 0;
        for (int index = 0; index < values.Length; index++)
        {
            string? value = startParameters[index];
            if (value is null || value.Length > MaximumNativeStringCharacters || value.Contains('\0'))
            {
                throw new ArgumentException("A service start parameter is invalid.", nameof(startParameters));
            }
            totalCharacters += value.Length;
            if (totalCharacters > MaximumNativeBufferBytes / sizeof(char))
            {
                throw new ArgumentException("The service start parameters exceed the native buffer limit.", nameof(startParameters));
            }
            values[index] = value;
        }

        return values;
    }

    private static void ValidateConfigurationChange(ServiceConfigurationChange change)
    {
        if (change.StartMode is { } mode && !Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(change));
        }

        if (change.Account is { } account)
        {
            ValidateNativeString(account.AccountName, nameof(change), allowEmpty: false);
            ValidateAccountPassword(account);
        }
    }

    private static void ValidateAccountPassword(ServiceAccountChange account)
    {
        if (!account.PasswordIsSpecified)
        {
            return;
        }

        ValidatePassword(account.Password);
        if (IsManagedOrVirtualAccount(account.AccountName) && account.Password.Length != 0)
        {
            throw new ArgumentException("This service account type does not accept a password value.", nameof(account));
        }
    }

    private static NativePasswordBuffer? CreatePasswordBuffer(ServiceAccountChange account)
    {
        if (IsManagedOrVirtualAccount(account.AccountName) || !account.PasswordIsSpecified)
        {
            return null;
        }

        return new NativePasswordBuffer(account.Password);
    }

    private static bool IsManagedOrVirtualAccount(string accountName) =>
        accountName.StartsWith("NT SERVICE\\", StringComparison.OrdinalIgnoreCase)
        || accountName.EndsWith('$');

    private static void ValidatePassword(ReadOnlyMemory<char> password)
    {
        if (password.Length > MaximumNativeStringCharacters || password.Span.Contains('\0'))
        {
            throw new ArgumentException("The service account password is invalid.", nameof(password));
        }
    }

    private static uint ProjectStartType(ServiceStartMode startMode) => startMode switch
    {
        ServiceStartMode.Boot => 0,
        ServiceStartMode.System => 1,
        ServiceStartMode.Automatic => 2,
        ServiceStartMode.Manual => 3,
        ServiceStartMode.Disabled => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(startMode)),
    };

    private static (uint ResetPeriod, ScActionNative[] Actions) ValidateRecoveryConfiguration(ServiceRecoveryConfiguration change)
    {
        uint resetPeriod = ExactDurationToUInt32(change.ResetPeriod, TimeSpan.TicksPerSecond, nameof(change.ResetPeriod));
        if (change.Actions.Count > MaximumRecoveryActions)
        {
            throw new ArgumentException("Too many recovery actions were supplied.", nameof(change));
        }
        if (change.Actions.Count == 0 && resetPeriod != 0)
        {
            throw new ArgumentException("An empty recovery action list requires a zero reset period.", nameof(change));
        }
        ValidateNativeString(change.Command, nameof(change), allowEmpty: true);
        ValidateNativeString(change.RebootMessage, nameof(change), allowEmpty: true);

        var actions = new ScActionNative[change.Actions.Count];
        for (int index = 0; index < actions.Length; index++)
        {
            ServiceRecoveryAction action = change.Actions[index]
                ?? throw new ArgumentException("A recovery action cannot be null.", nameof(change));
            uint type = action.Kind switch
            {
                ServiceRecoveryActionKind.None => 0,
                ServiceRecoveryActionKind.RestartService => 1,
                ServiceRecoveryActionKind.RebootComputer => 2,
                ServiceRecoveryActionKind.RunCommand => 3,
                ServiceRecoveryActionKind.OwnRestart => 4,
                _ => throw new ArgumentOutOfRangeException(nameof(change)),
            };
            actions[index] = new ScActionNative
            {
                Type = type,
                Delay = ExactDurationToUInt32(action.Delay, TimeSpan.TicksPerMillisecond, nameof(change)),
            };
        }

        return (resetPeriod, actions);
    }

    private static uint ExactDurationToUInt32(TimeSpan value, long unitTicks, string parameterName)
    {
        if (value < TimeSpan.Zero || value.Ticks % unitTicks != 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "The duration must be nonnegative and use a whole native time unit.");
        }

        long units = value.Ticks / unitTicks;
        if ((ulong)units > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(parameterName, "The duration exceeds the native SCM limit.");
        }

        return (uint)units;
    }

    private static bool RecoveryConfigurationsEqual(ServiceRecoveryConfiguration expected, ServiceRecoveryConfiguration actual)
    {
        if (expected.ResetPeriod != actual.ResetPeriod
            || !OptionalStringsEqual(expected.Command, actual.Command)
            || !OptionalStringsEqual(expected.RebootMessage, actual.RebootMessage)
            || expected.RunActionsOnNonCrashFailures != actual.RunActionsOnNonCrashFailures
            || expected.Actions.Count != actual.Actions.Count)
        {
            return false;
        }

        for (int index = 0; index < expected.Actions.Count; index++)
        {
            if (expected.Actions[index] != actual.Actions[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool OptionalStringsEqual(string? expected, string? actual) =>
        string.Equals(expected ?? string.Empty, actual ?? string.Empty, StringComparison.Ordinal);

    private static void ValidateNativeString(string? value, string parameterName, bool allowEmpty)
    {
        if (value is null)
        {
            return;
        }
        if ((!allowEmpty && string.IsNullOrWhiteSpace(value))
            || value.Length > MaximumNativeStringCharacters
            || value.Contains('\0'))
        {
            throw new ArgumentException("A native SCM string is invalid.", parameterName);
        }
    }

    private static ScmException PartialUpdate(
        string operation,
        string failedOperation,
        int errorCode,
        IReadOnlyList<string> appliedOperations,
        Exception cause) => new(
            operation,
            errorCode,
            new ScmPartialNativeUpdateException(failedOperation, appliedOperations, cause));

    private static (string Operation, int ErrorCode) DescribePartialFailure(Exception error, string fallbackOperation = "NativeUpdate") => error switch
    {
        ScmException scm => (scm.Operation, scm.NativeErrorCode),
        OperationCanceledException => ("Cancellation", (int)ErrorOperationAborted),
        _ => (fallbackOperation, (int)ErrorInvalidData),
    };

    private static NativeSidBuffer ResolveAccountSid(string accountName)
    {
        string lookupName = ScmAccountNames.ResolveLookupName(accountName, Environment.MachineName);
        uint sidBytes = 0;
        uint domainCharacters = 0;
        bool succeeded = ScmNativeMethods.LookupAccountNameW(
            null,
            lookupName,
            IntPtr.Zero,
            ref sidBytes,
            null,
            ref domainCharacters,
            out _);
        int error = succeeded ? 0 : Marshal.GetLastWin32Error();
        if (succeeded || error != ErrorInsufficientBuffer || sidBytes == 0
            || sidBytes > MaximumNativeBufferBytes / 2 || domainCharacters > MaximumNativeBufferBytes / sizeof(char))
        {
            throw new ScmException("LookupAccountName", error == 0 ? 13 : error);
        }

        var sid = new NativeSidBuffer(checked((int)sidBytes));
        try
        {
            uint domainCapacity = Math.Max(domainCharacters, 1);
            var domain = new StringBuilder(checked((int)domainCapacity));
            bool resolved = ScmNativeMethods.LookupAccountNameW(
                null,
                lookupName,
                sid.Handle,
                ref sidBytes,
                domain,
                ref domainCapacity,
                out _);
            if (!resolved)
            {
                int resolveError = Marshal.GetLastWin32Error();
                throw new ScmException("LookupAccountName", resolveError);
            }

            return sid;
        }
        catch
        {
            sid.Dispose();
            throw;
        }
    }

    private static SafeLsaPolicyHandle OpenLocalLsaPolicy(string operation)
    {
        var attributes = new LsaObjectAttributes { Length = checked((uint)Marshal.SizeOf<LsaObjectAttributes>()) };
        uint desiredAccess = LsaPolicyLookupNames | LsaPolicyCreateAccount;
        uint status = ScmNativeMethods.LsaOpenPolicy(IntPtr.Zero, ref attributes, desiredAccess, out SafeLsaPolicyHandle policy);
        if (status != 0 || policy is null || policy.IsInvalid)
        {
            if (policy is { IsInvalid: false })
            {
                policy.Dispose();
            }
            int error = status == 0 ? 6 : checked((int)ScmNativeMethods.LsaNtStatusToWinError(status));
            throw new ScmException(operation, error);
        }

        return policy;
    }

    private static bool IsLocalComputer(string? computerName)
    {
        if (computerName is null or "" or ".")
        {
            return true;
        }

        string host = computerName.StartsWith("\\\\", StringComparison.Ordinal)
            ? computerName[2..]
            : computerName;
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || host.Equals("::1", StringComparison.OrdinalIgnoreCase)
            || host.Equals("[::1]", StringComparison.OrdinalIgnoreCase)
            || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class NativeUtf16Buffer : IDisposable
    {
        public NativeUtf16Buffer(string value, string operation)
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Length > MaximumNativeStringCharacters || value.Contains('\0'))
            {
                throw new ArgumentException("A native SCM string is invalid.", nameof(value));
            }

            Length = checked((value.Length + 1) * sizeof(char));
            if (Length > MaximumNativeBufferBytes)
            {
                throw new ScmException(operation, (int)ErrorInvalidData);
            }

            Handle = Marshal.AllocHGlobal(Length);
            if (Handle == IntPtr.Zero)
            {
                throw new ScmException(operation, 8);
            }

            for (int index = 0; index < value.Length; index++)
            {
                Marshal.WriteInt16(Handle, index * sizeof(char), (short)value[index]);
            }
            Marshal.WriteInt16(Handle, value.Length * sizeof(char), 0);
        }

        public IntPtr Handle { get; private set; }

        public int Length { get; }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero)
            {
                return;
            }
            Marshal.FreeHGlobal(Handle);
            Handle = IntPtr.Zero;
        }
    }

    private sealed class NativePasswordBuffer : IDisposable
    {
        private readonly int _characterCount;

        public NativePasswordBuffer(ReadOnlyMemory<char> password)
        {
            _characterCount = password.Length;
            int length = checked((_characterCount + 1) * sizeof(char));
            if (length > MaximumNativeBufferBytes)
            {
                throw new ArgumentException("The service account password exceeds the native buffer limit.", nameof(password));
            }

            Handle = Marshal.AllocHGlobal(length);
            if (Handle == IntPtr.Zero)
            {
                throw new ScmException("ChangeServiceConfig", 8);
            }

            try
            {
                ReadOnlySpan<char> characters = password.Span;
                for (int index = 0; index < characters.Length; index++)
                {
                    Marshal.WriteInt16(Handle, index * sizeof(char), (short)characters[index]);
                }
                Marshal.WriteInt16(Handle, _characterCount * sizeof(char), 0);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public IntPtr Handle { get; private set; }

        public void Dispose()
        {
            if (Handle == IntPtr.Zero)
            {
                return;
            }

            for (int index = 0; index <= _characterCount; index++)
            {
                Marshal.WriteInt16(Handle, index * sizeof(char), 0);
            }
            Marshal.FreeHGlobal(Handle);
            Handle = IntPtr.Zero;
        }
    }

    private sealed class NativeStructBuffer<T> : IDisposable
        where T : struct
    {
        public NativeStructBuffer(T value, string operation)
        {
            int size = Marshal.SizeOf<T>();
            if (size <= 0 || size > MaximumNativeBufferBytes)
            {
                throw new ScmException(operation, 8);
            }

            Handle = Marshal.AllocHGlobal(size);
            if (Handle == IntPtr.Zero)
            {
                throw new ScmException(operation, 8);
            }
            Marshal.StructureToPtr(value, Handle, fDeleteOld: false);
        }

        public IntPtr Handle { get; private set; }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(Handle);
                Handle = IntPtr.Zero;
            }
        }
    }

    private sealed class NativeArrayBuffer<T> : IDisposable
        where T : struct
    {
        public NativeArrayBuffer(IReadOnlyList<T> values, string operation, bool allocateWhenEmpty = false)
        {
            if (values.Count == 0 && !allocateWhenEmpty)
            {
                return;
            }
            int itemSize = Marshal.SizeOf<T>();
            int itemCount = Math.Max(values.Count, 1);
            long size = checked((long)itemSize * itemCount);
            if (itemSize <= 0 || size > MaximumNativeBufferBytes)
            {
                throw new ScmException(operation, 8);
            }

            Handle = Marshal.AllocHGlobal(checked((int)size));
            if (Handle == IntPtr.Zero)
            {
                throw new ScmException(operation, 8);
            }
            if (values.Count == 0)
            {
                Marshal.StructureToPtr(default(T), Handle, fDeleteOld: false);
            }
            for (int index = 0; index < values.Count; index++)
            {
                Marshal.StructureToPtr(values[index], IntPtr.Add(Handle, checked(index * itemSize)), fDeleteOld: false);
            }
        }

        public IntPtr Handle { get; private set; }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(Handle);
                Handle = IntPtr.Zero;
            }
        }
    }

    private sealed class NativeSidBuffer : IDisposable
    {
        public NativeSidBuffer(int length)
        {
            if (length <= 0 || length > MaximumNativeBufferBytes)
            {
                throw new ScmException("LookupAccountName", 8);
            }
            Handle = Marshal.AllocHGlobal(length);
            if (Handle == IntPtr.Zero)
            {
                throw new ScmException("LookupAccountName", 8);
            }
        }

        public IntPtr Handle { get; private set; }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(Handle);
                Handle = IntPtr.Zero;
            }
        }
    }

    internal sealed class SafeLsaPolicyHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        private SafeLsaPolicyHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => ScmNativeMethods.LsaClose(handle) == 0;
    }

    private sealed class ScmPartialNativeUpdateException(
        string failedOperation,
        IReadOnlyList<string> appliedOperations,
        Exception cause)
        : Exception($"Native SCM update stopped during {failedOperation} after {string.Join(", ", appliedOperations)} was applied.", cause)
    {
        public string FailedOperation { get; } = failedOperation;

        public IReadOnlyList<string> AppliedOperations { get; } = appliedOperations.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LsaObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct LsaUnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }
}

internal static partial class ScmNativeMethods
{
#pragma warning disable SYSLIB1054 // Password buffers and native service structures use explicit unmanaged storage.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "StartServiceW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool StartServiceW(
        ScmSafeHandle service,
        uint argumentCount,
        [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr, SizeParamIndex = 1)] string[]? arguments);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "ControlService", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ControlService(ScmSafeHandle service, uint control, out ServiceStatusNative status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfigW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ChangeServiceConfigW(
        ScmSafeHandle service,
        uint serviceType,
        uint startType,
        uint errorControl,
        IntPtr binaryPathName,
        IntPtr loadOrderGroup,
        IntPtr tagId,
        IntPtr dependencies,
        IntPtr serviceStartName,
        IntPtr password,
        IntPtr displayName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "ChangeServiceConfig2W", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ChangeServiceConfig2W(ScmSafeHandle service, uint infoLevel, IntPtr info);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "LookupAccountNameW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool LookupAccountNameW(
        string? systemName,
        string accountName,
        IntPtr sid,
        ref uint sidSize,
        StringBuilder? referencedDomainName,
        ref uint domainNameSize,
        out uint sidNameUse);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "LsaOpenPolicy", ExactSpelling = true)]
    internal static extern uint LsaOpenPolicy(
        IntPtr systemName,
        ref ScmWriter.LsaObjectAttributes attributes,
        uint desiredAccess,
        out ScmWriter.SafeLsaPolicyHandle policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "LsaAddAccountRights", ExactSpelling = true)]
    internal static extern uint LsaAddAccountRights(
        ScmWriter.SafeLsaPolicyHandle policyHandle,
        IntPtr accountSid,
        ref ScmWriter.LsaUnicodeString userRights,
        uint rightsCount);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "LsaClose", ExactSpelling = true)]
    internal static extern uint LsaClose(IntPtr policyHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "LsaNtStatusToWinError", ExactSpelling = true)]
    internal static extern uint LsaNtStatusToWinError(uint status);
#pragma warning restore SYSLIB1054
}
