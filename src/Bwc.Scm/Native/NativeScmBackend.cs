using System.Runtime.InteropServices;

namespace Bwc.Scm.Native;

internal sealed partial class NativeScmBackend : IScmBackend
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ScManagerEnumerateService = 0x0004;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceEnumerateDependents = 0x0008;
    private const uint ServiceTypeWin32 = 0x00000030;
    private const uint ServiceStateAll = 0x00000003;
    private const int ScEnumProcessInfo = 0;
    private const int ScStatusProcessInfo = 0;
    private const uint ServiceConfigDescription = 1;
    private const uint ServiceConfigDelayedAutoStartInfo = 3;
    private const uint ServiceConfigFailureActions = 2;
    private const uint ServiceConfigFailureActionsFlag = 4;
    private const uint ServiceConfigTriggerInfo = 8;
    private const int ErrorMoreData = 234;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorInvalidData = 13;
    private const int ErrorNotEnoughMemory = 8;
    private const int ErrorFileNotFound = 2;
    private const int ErrorMuiFileNotFound = 15100;
    private const int InitialPageBufferBytes = 64 * 1024;
    private const int InitialQueryBufferBytes = 512;
    private const int MaximumNativeBufferBytes = 64 * 1024 * 1024;
    private const int MaximumQueryAttempts = 16;
    private const int MaximumEnumerationPages = 1024;
    private const int MaximumRecords = 100_000;

    private readonly string? _computerName;

    internal NativeScmBackend(string? computerName)
    {
        _computerName = computerName;
    }

    internal string? ComputerName => _computerName;

    public IReadOnlyList<ServiceRecord> EnumerateServices(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ScmSafeHandle manager = OpenManager(
            ScManagerConnect | ScManagerEnumerateService,
            "EnumServicesStatusEx",
            cancellationToken);

        var services = new List<ServiceRecord>();
        uint resumeHandle = 0;
        int pageBufferBytes = InitialPageBufferBytes;
        int pageCount = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++pageCount > MaximumEnumerationPages)
            {
                throw InvalidData("EnumServicesStatusEx");
            }

            using var buffer = new NativeBuffer(pageBufferBytes, "EnumServicesStatusEx");
            uint previousResume = resumeHandle;
            bool succeeded = ScmNativeMethods.EnumServicesStatusExW(
                manager,
                ScEnumProcessInfo,
                ServiceTypeWin32,
                ServiceStateAll,
                buffer.Handle,
                (uint)buffer.Length,
                out uint bytesNeeded,
                out uint servicesReturned,
                ref resumeHandle,
                IntPtr.Zero);
            int error = succeeded ? 0 : Marshal.GetLastWin32Error();
            cancellationToken.ThrowIfCancellationRequested();

            if (!succeeded && error != ErrorMoreData)
            {
                throw new ScmException("EnumServicesStatusEx", error);
            }

            if (servicesReturned > MaximumRecords || services.Count + servicesReturned > MaximumRecords)
            {
                throw InvalidData("EnumServicesStatusEx");
            }

            if (!succeeded && resumeHandle == previousResume)
            {
                pageBufferBytes = GrowBuffer(pageBufferBytes, bytesNeeded, "EnumServicesStatusEx");
                continue;
            }

            IReadOnlyList<ServiceRecord> page = ReadServiceStatusProcessArray(
                buffer,
                servicesReturned,
                "EnumServicesStatusEx",
                cancellationToken);
            services.AddRange(page);

            if (succeeded)
            {
                return services
                    .OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(service => service.ServiceName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            pageBufferBytes = Math.Max(pageBufferBytes, InitialPageBufferBytes);
        }
    }

    public ServiceStatusRecord GetStatus(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ScmSafeHandle manager = OpenManager(ScManagerConnect, "QueryServiceStatus", cancellationToken);
        using ScmSafeHandle service = OpenService(manager, serviceName, ServiceQueryStatus, "QueryServiceStatus", cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        uint statusSize = (uint)Marshal.SizeOf<ServiceStatusProcessNative>();
        if (!ScmNativeMethods.QueryServiceStatusEx(
                service,
                ScStatusProcessInfo,
                out ServiceStatusProcessNative status,
                statusSize,
                out _))
        {
            int error = Marshal.GetLastWin32Error();
            throw new ScmException("QueryServiceStatus", error);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return ProjectStatus(serviceName, status);
    }

    public ServiceConfigurationRecord GetConfiguration(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ScmSafeHandle manager = OpenManager(ScManagerConnect, "QueryServiceConfig", cancellationToken);
        using ScmSafeHandle service = OpenService(manager, serviceName, ServiceQueryConfig, "QueryServiceConfig", cancellationToken);
        NativeServiceConfiguration baseConfiguration = ReadBaseConfiguration(service, cancellationToken);
        string description = ReadDescription(service, cancellationToken);
        bool delayedStart = ReadDelayedAutoStart(service, cancellationToken);
        IReadOnlyList<ServiceTriggerInformation> triggers = ReadTriggers(service, cancellationToken);

        return new ServiceConfigurationRecord(
            serviceName,
            baseConfiguration.DisplayName,
            baseConfiguration.BinaryPath,
            baseConfiguration.Account,
            baseConfiguration.Dependencies,
            description,
            ProjectStartMode(baseConfiguration.StartType),
            delayedStart,
            triggers,
            (baseConfiguration.ServiceType & ServiceInteractiveProcess) != 0);
    }

    public ServiceRecoveryConfiguration GetRecoveryConfiguration(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ScmSafeHandle manager = OpenManager(ScManagerConnect, "QueryServiceFailureActions", cancellationToken);
        using ScmSafeHandle service = OpenService(manager, serviceName, ServiceQueryConfig, "QueryServiceFailureActions", cancellationToken);
        using NativeBuffer actionsBuffer = QueryConfig2Buffer(
            service,
            ServiceConfigFailureActions,
            "QueryServiceFailureActions",
            cancellationToken);

        ServiceFailureActionsNative nativeActions = actionsBuffer.ReadStruct<ServiceFailureActionsNative>(actionsBuffer.Handle, "QueryServiceFailureActions");
        IReadOnlyList<ServiceRecoveryAction> actions = ReadRecoveryActions(actionsBuffer, nativeActions, "QueryServiceFailureActions", cancellationToken);
        string? rebootMessage = actionsBuffer.ReadNullableString(nativeActions.RebootMessage, "QueryServiceFailureActions", cancellationToken);
        string? command = actionsBuffer.ReadNullableString(nativeActions.Command, "QueryServiceFailureActions", cancellationToken);
        bool runActionsOnNonCrashFailures = ReadFailureActionsFlag(service, cancellationToken);

        return new ServiceRecoveryConfiguration(
            actions,
            TimeSpan.FromSeconds(nativeActions.ResetPeriod),
            command,
            rebootMessage,
            runActionsOnNonCrashFailures);
    }

    public IReadOnlyList<ServiceRecord> GetDependents(string serviceName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using ScmSafeHandle manager = OpenManager(ScManagerConnect, "EnumDependentServices", cancellationToken);
        using ScmSafeHandle service = OpenService(
            manager,
            serviceName,
            ServiceEnumerateDependents,
            "EnumDependentServices",
            cancellationToken);

        int bufferBytes = InitialPageBufferBytes;
        for (int attempt = 0; attempt < MaximumQueryAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var buffer = new NativeBuffer(bufferBytes, "EnumDependentServices");
            bool succeeded = ScmNativeMethods.EnumDependentServicesW(
                service,
                ServiceStateAll,
                buffer.Handle,
                (uint)buffer.Length,
                out uint bytesNeeded,
                out uint servicesReturned);
            int error = succeeded ? 0 : Marshal.GetLastWin32Error();
            cancellationToken.ThrowIfCancellationRequested();

            if (succeeded)
            {
                IReadOnlyList<ServiceRecord> dependents = ReadServiceStatusArray(
                    buffer,
                    servicesReturned,
                    "EnumDependentServices",
                    cancellationToken);
                return dependents
                    .OrderBy(dependent => dependent.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(dependent => dependent.ServiceName, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            if (error != ErrorMoreData)
            {
                throw new ScmException("EnumDependentServices", error);
            }

            bufferBytes = GrowBuffer(bufferBytes, bytesNeeded, "EnumDependentServices");
        }

        throw new ScmException("EnumDependentServices", ErrorNotEnoughMemory);
    }

    private const uint ServiceInteractiveProcess = 0x00000100;

    private ScmSafeHandle OpenManager(uint desiredAccess, string operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ScmSafeHandle manager = ScmNativeMethods.OpenSCManagerW(
            NormalizeComputerName(_computerName),
            null,
            desiredAccess);
        if (manager.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            manager.Dispose();
            throw new ScmException("OpenSCManager", error);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            manager.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return manager;
    }

    private static ScmSafeHandle OpenService(
        ScmSafeHandle manager,
        string serviceName,
        uint desiredAccess,
        string operation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ScmSafeHandle service = ScmNativeMethods.OpenServiceW(manager, serviceName, desiredAccess);
        if (service.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            service.Dispose();
            throw new ScmException(operation, error);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            service.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return service;
    }

    private static string? NormalizeComputerName(string? computerName)
    {
        if (string.IsNullOrEmpty(computerName))
        {
            return null;
        }

        bool hasPrefix = computerName.StartsWith("\\\\", StringComparison.Ordinal);
        string hostName = hasPrefix ? computerName[2..] : computerName;
        if (hostName.Equals(".", StringComparison.Ordinal)
            || hostName.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || hostName.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
            || hostName.Equals("::1", StringComparison.OrdinalIgnoreCase)
            || hostName.Equals("[::1]", StringComparison.OrdinalIgnoreCase)
            || hostName.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return hasPrefix ? computerName : "\\\\" + computerName;
    }

    private static IReadOnlyList<ServiceRecord> ReadServiceStatusProcessArray(
        NativeBuffer buffer,
        uint count,
        string operation,
        CancellationToken cancellationToken)
    {
        int itemSize = Marshal.SizeOf<EnumServiceStatusProcessNative>();
        buffer.ValidateArray(buffer.Handle, count, itemSize, operation);
        var records = new ServiceRecord[checked((int)count)];
        for (int index = 0; index < records.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr itemPointer = IntPtr.Add(buffer.Handle, checked(index * itemSize));
            EnumServiceStatusProcessNative item = buffer.ReadStruct<EnumServiceStatusProcessNative>(itemPointer, operation);
            string serviceName = buffer.ReadRequiredString(item.ServiceName, operation, cancellationToken);
            string displayName = buffer.ReadRequiredString(item.DisplayName, operation, cancellationToken);
            records[index] = new ServiceRecord(serviceName, displayName, ProjectState(item.Status.CurrentState));
        }

        return records;
    }

    private static IReadOnlyList<ServiceRecord> ReadServiceStatusArray(
        NativeBuffer buffer,
        uint count,
        string operation,
        CancellationToken cancellationToken)
    {
        int itemSize = Marshal.SizeOf<EnumServiceStatusNative>();
        buffer.ValidateArray(buffer.Handle, count, itemSize, operation);
        var records = new ServiceRecord[checked((int)count)];
        for (int index = 0; index < records.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr itemPointer = IntPtr.Add(buffer.Handle, checked(index * itemSize));
            EnumServiceStatusNative item = buffer.ReadStruct<EnumServiceStatusNative>(itemPointer, operation);
            string serviceName = buffer.ReadRequiredString(item.ServiceName, operation, cancellationToken);
            string displayName = buffer.ReadRequiredString(item.DisplayName, operation, cancellationToken);
            records[index] = new ServiceRecord(serviceName, displayName, ProjectState(item.Status.CurrentState));
        }

        return records;
    }

    private static ServiceStatusRecord ProjectStatus(string serviceName, ServiceStatusProcessNative status) => new(
        serviceName,
        ProjectState(status.CurrentState),
        ProjectAcceptedControls(status.ControlsAccepted),
        status.CheckPoint,
        TimeSpan.FromMilliseconds(status.WaitHint),
        unchecked((int)status.Win32ExitCode),
        unchecked((int)status.ServiceSpecificExitCode));

    private static ServiceState ProjectState(uint state) => state switch
    {
        1 => ServiceState.Stopped,
        2 => ServiceState.StartPending,
        3 => ServiceState.StopPending,
        4 => ServiceState.Running,
        5 => ServiceState.ContinuePending,
        6 => ServiceState.PausePending,
        7 => ServiceState.Paused,
        _ => ServiceState.Unknown,
    };

    private static ServiceAcceptedControls ProjectAcceptedControls(uint controls)
    {
        ServiceAcceptedControls projected = ServiceAcceptedControls.None;
        if ((controls & 0x00000001) != 0)
        {
            projected |= ServiceAcceptedControls.Stop;
        }
        if ((controls & 0x00000002) != 0)
        {
            projected |= ServiceAcceptedControls.PauseContinue;
        }
        if ((controls & 0x00000004) != 0)
        {
            projected |= ServiceAcceptedControls.Shutdown;
        }
        if ((controls & 0x00000008) != 0)
        {
            projected |= ServiceAcceptedControls.ParameterChange;
        }
        if ((controls & 0x00000010) != 0)
        {
            projected |= ServiceAcceptedControls.NetBindChange;
        }
        if ((controls & 0x00000020) != 0)
        {
            projected |= ServiceAcceptedControls.HardwareProfileChange;
        }
        if ((controls & 0x00000040) != 0)
        {
            projected |= ServiceAcceptedControls.PowerEvent;
        }
        if ((controls & 0x00000080) != 0)
        {
            projected |= ServiceAcceptedControls.SessionChange;
        }
        if ((controls & 0x00000100) != 0)
        {
            projected |= ServiceAcceptedControls.PreShutdown;
        }
        if ((controls & 0x00000200) != 0)
        {
            projected |= ServiceAcceptedControls.TimeChange;
        }
        if ((controls & 0x00000400) != 0)
        {
            projected |= ServiceAcceptedControls.TriggerEvent;
        }
        if ((controls & 0x00000800) != 0)
        {
            projected |= ServiceAcceptedControls.UserModeReboot;
        }

        return projected;
    }

    private static ServiceStartMode ProjectStartMode(uint startType) => startType switch
    {
        0 => ServiceStartMode.Boot,
        1 => ServiceStartMode.System,
        2 => ServiceStartMode.Automatic,
        3 => ServiceStartMode.Manual,
        4 => ServiceStartMode.Disabled,
        _ => ServiceStartMode.Unknown,
    };

    private static NativeServiceConfiguration ReadBaseConfiguration(ScmSafeHandle service, CancellationToken cancellationToken)
    {
        using NativeBuffer buffer = QueryServiceConfigBuffer(service, "QueryServiceConfig", cancellationToken);
        QueryServiceConfigNative config = buffer.ReadStruct<QueryServiceConfigNative>(buffer.Handle, "QueryServiceConfig");
        string binaryPath = buffer.ReadNullableString(config.BinaryPathName, "QueryServiceConfig", cancellationToken) ?? string.Empty;
        string displayName = buffer.ReadNullableString(config.DisplayName, "QueryServiceConfig", cancellationToken) ?? string.Empty;
        string account = buffer.ReadNullableString(config.ServiceStartName, "QueryServiceConfig", cancellationToken) ?? string.Empty;
        IReadOnlyList<string> dependencies = buffer.ReadMultiString(config.Dependencies, "QueryServiceConfig", cancellationToken);
        return new NativeServiceConfiguration(
            config.ServiceType,
            config.StartType,
            binaryPath,
            displayName,
            account,
            dependencies);
    }

    private static string ReadDescription(ScmSafeHandle service, CancellationToken cancellationToken)
    {
        try
        {
            using NativeBuffer buffer = QueryConfig2Buffer(
                service,
                ServiceConfigDescription,
                "QueryServiceConfigDescription",
                cancellationToken);
            ServiceDescriptionNative description = buffer.ReadStruct<ServiceDescriptionNative>(buffer.Handle, "QueryServiceConfigDescription");
            return buffer.ReadNullableString(description.Description, "QueryServiceConfigDescription", cancellationToken) ?? string.Empty;
        }
        catch (ScmException error) when (error.NativeErrorCode is ErrorFileNotFound or ErrorMuiFileNotFound)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return string.Empty;
        }
    }

    private static bool ReadDelayedAutoStart(ScmSafeHandle service, CancellationToken cancellationToken)
    {
        using NativeBuffer buffer = QueryConfig2Buffer(
            service,
            ServiceConfigDelayedAutoStartInfo,
            "QueryServiceConfigDelayedAutoStartInfo",
            cancellationToken);
        ServiceDelayedAutoStartInfoNative delayed = buffer.ReadStruct<ServiceDelayedAutoStartInfoNative>(
            buffer.Handle,
            "QueryServiceConfigDelayedAutoStartInfo");
        return delayed.DelayedAutoStart;
    }

    private static IReadOnlyList<ServiceTriggerInformation> ReadTriggers(ScmSafeHandle service, CancellationToken cancellationToken)
    {
        using NativeBuffer buffer = QueryConfig2Buffer(
            service,
            ServiceConfigTriggerInfo,
            "QueryServiceConfigTriggerInfo",
            cancellationToken);
        ServiceTriggerInfoNative triggerInfo = buffer.ReadStruct<ServiceTriggerInfoNative>(buffer.Handle, "QueryServiceConfigTriggerInfo");
        if (triggerInfo.TriggerCount > MaximumRecords)
        {
            throw InvalidData("QueryServiceConfigTriggerInfo");
        }

        if (triggerInfo.TriggerCount == 0)
        {
            return Array.Empty<ServiceTriggerInformation>();
        }

        if (triggerInfo.Triggers == IntPtr.Zero)
        {
            throw InvalidData("QueryServiceConfigTriggerInfo");
        }

        int triggerSize = Marshal.SizeOf<ServiceTriggerNative>();
        buffer.ValidateArray(triggerInfo.Triggers, triggerInfo.TriggerCount, triggerSize, "QueryServiceConfigTriggerInfo");
        var triggers = new ServiceTriggerInformation[checked((int)triggerInfo.TriggerCount)];
        for (int triggerIndex = 0; triggerIndex < triggers.Length; triggerIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr triggerPointer = IntPtr.Add(triggerInfo.Triggers, checked(triggerIndex * triggerSize));
            ServiceTriggerNative trigger = buffer.ReadStruct<ServiceTriggerNative>(triggerPointer, "QueryServiceConfigTriggerInfo");
            if (trigger.DataItemCount > MaximumRecords)
            {
                throw InvalidData("QueryServiceConfigTriggerInfo");
            }

            var dataItems = new ServiceTriggerData[checked((int)trigger.DataItemCount)];
            if (trigger.DataItemCount > 0)
            {
                if (trigger.DataItems == IntPtr.Zero)
                {
                    throw InvalidData("QueryServiceConfigTriggerInfo");
                }

                int dataItemSize = Marshal.SizeOf<ServiceTriggerDataItemNative>();
                buffer.ValidateArray(trigger.DataItems, trigger.DataItemCount, dataItemSize, "QueryServiceConfigTriggerInfo");
                for (int dataIndex = 0; dataIndex < dataItems.Length; dataIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IntPtr dataItemPointer = IntPtr.Add(trigger.DataItems, checked(dataIndex * dataItemSize));
                    ServiceTriggerDataItemNative dataItem = buffer.ReadStruct<ServiceTriggerDataItemNative>(
                        dataItemPointer,
                        "QueryServiceConfigTriggerInfo");
                    if (dataItem.DataSize > MaximumNativeBufferBytes)
                    {
                        throw InvalidData("QueryServiceConfigTriggerInfo");
                    }

                    byte[] data = buffer.ReadBytes(dataItem.Data, checked((int)dataItem.DataSize), "QueryServiceConfigTriggerInfo", cancellationToken);
                    dataItems[dataIndex] = new ServiceTriggerData(dataItem.DataType, data);
                }
            }

            triggers[triggerIndex] = new ServiceTriggerInformation(trigger.TriggerType, trigger.TriggerAction, dataItems);
        }

        return triggers;
    }

    private static IReadOnlyList<ServiceRecoveryAction> ReadRecoveryActions(
        NativeBuffer buffer,
        ServiceFailureActionsNative nativeActions,
        string operation,
        CancellationToken cancellationToken)
    {
        if (nativeActions.ActionCount > MaximumRecords)
        {
            throw InvalidData(operation);
        }

        if (nativeActions.ActionCount == 0)
        {
            return Array.Empty<ServiceRecoveryAction>();
        }

        if (nativeActions.Actions == IntPtr.Zero)
        {
            throw InvalidData(operation);
        }

        int actionSize = Marshal.SizeOf<ScActionNative>();
        buffer.ValidateArray(nativeActions.Actions, nativeActions.ActionCount, actionSize, operation);
        var actions = new ServiceRecoveryAction[checked((int)nativeActions.ActionCount)];
        for (int index = 0; index < actions.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr actionPointer = IntPtr.Add(nativeActions.Actions, checked(index * actionSize));
            ScActionNative action = buffer.ReadStruct<ScActionNative>(actionPointer, operation);
            ServiceRecoveryActionKind kind = action.Type switch
            {
                0 => ServiceRecoveryActionKind.None,
                1 => ServiceRecoveryActionKind.RestartService,
                2 => ServiceRecoveryActionKind.RebootComputer,
                3 => ServiceRecoveryActionKind.RunCommand,
                4 => ServiceRecoveryActionKind.OwnRestart,
                _ => throw InvalidData(operation),
            };
            actions[index] = new ServiceRecoveryAction(kind, TimeSpan.FromMilliseconds(action.Delay));
        }

        return actions;
    }

    private static bool ReadFailureActionsFlag(ScmSafeHandle service, CancellationToken cancellationToken)
    {
        using NativeBuffer buffer = QueryConfig2Buffer(
            service,
            ServiceConfigFailureActionsFlag,
            "QueryServiceFailureActionsFlag",
            cancellationToken);
        ServiceFailureActionsFlagNative flag = buffer.ReadStruct<ServiceFailureActionsFlagNative>(
            buffer.Handle,
            "QueryServiceFailureActionsFlag");
        return flag.FailureActionsOnNonCrashFailures;
    }

    private static NativeBuffer QueryServiceConfigBuffer(
        ScmSafeHandle service,
        string operation,
        CancellationToken cancellationToken) => QueryVariableBuffer(
            (IntPtr buffer, uint size, out uint needed) => ScmNativeMethods.QueryServiceConfigW(service, buffer, size, out needed),
            operation,
            cancellationToken);

    private static NativeBuffer QueryConfig2Buffer(
        ScmSafeHandle service,
        uint infoLevel,
        string operation,
        CancellationToken cancellationToken) => QueryVariableBuffer(
            (IntPtr buffer, uint size, out uint needed) => ScmNativeMethods.QueryServiceConfig2W(service, infoLevel, buffer, size, out needed),
            operation,
            cancellationToken);

    private static NativeBuffer QueryVariableBuffer(
        BufferQuery query,
        string operation,
        CancellationToken cancellationToken)
    {
        int capacity = 0;
        for (int attempt = 0; attempt < MaximumQueryAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (capacity == 0)
            {
                bool probeSucceeded = query(IntPtr.Zero, 0, out uint probeBytesNeeded);
                int probeError = probeSucceeded ? 0 : Marshal.GetLastWin32Error();
                cancellationToken.ThrowIfCancellationRequested();
                if (probeSucceeded || probeError == ErrorInsufficientBuffer)
                {
                    capacity = GrowBuffer(0, probeBytesNeeded, operation, InitialQueryBufferBytes);
                    continue;
                }

                throw new ScmException(operation, probeError);
            }

            var buffer = new NativeBuffer(capacity, operation);
            uint bytesNeeded;
            bool succeeded;
            int error;
            try
            {
                succeeded = query(buffer.Handle, (uint)buffer.Length, out bytesNeeded);
                error = succeeded ? 0 : Marshal.GetLastWin32Error();
                cancellationToken.ThrowIfCancellationRequested();
                if (succeeded)
                {
                    if (bytesNeeded > buffer.Length)
                    {
                        throw InvalidData(operation);
                    }

                    return buffer;
                }
            }
            catch
            {
                buffer.Dispose();
                throw;
            }

            buffer.Dispose();
            if (error != ErrorInsufficientBuffer && error != ErrorMoreData)
            {
                throw new ScmException(operation, error);
            }

            capacity = GrowBuffer(capacity, bytesNeeded, operation, InitialQueryBufferBytes);
        }

        throw new ScmException(operation, ErrorNotEnoughMemory);
    }

    private static int GrowBuffer(int currentBytes, uint bytesNeeded, string operation, int minimumBytes = InitialPageBufferBytes)
    {
        long doubled = currentBytes == 0 ? minimumBytes : (long)currentBytes * 2;
        long requested = Math.Max(doubled, bytesNeeded);
        if (requested <= currentBytes)
        {
            requested = doubled;
        }
        if (requested <= 0 || requested > MaximumNativeBufferBytes)
        {
            throw new ScmException(operation, ErrorNotEnoughMemory);
        }

        return checked((int)requested);
    }

    private static ScmException InvalidData(string operation) => new(operation, ErrorInvalidData);

    internal readonly record struct NativeServiceConfiguration(
        uint ServiceType,
        uint StartType,
        string BinaryPath,
        string DisplayName,
        string Account,
        IReadOnlyList<string> Dependencies);

    private delegate bool BufferQuery(IntPtr buffer, uint size, out uint bytesNeeded);

    private sealed class NativeBuffer : IDisposable
    {
        public NativeBuffer(int length, string operation)
        {
            if (length <= 0 || length > MaximumNativeBufferBytes)
            {
                throw new ScmException(operation, ErrorNotEnoughMemory);
            }

            Length = length;
            Handle = Marshal.AllocHGlobal(length);
            if (Handle == IntPtr.Zero)
            {
                throw new ScmException(operation, ErrorNotEnoughMemory);
            }
        }

        public IntPtr Handle { get; private set; }

        public int Length { get; }

        public T ReadStruct<T>(IntPtr address, string operation)
            where T : struct
        {
            ValidateRange(address, Marshal.SizeOf<T>(), operation);
            try
            {
                return Marshal.PtrToStructure<T>(address);
            }
            catch (Exception error) when (error is ArgumentException or AccessViolationException or SEHException)
            {
                throw new ScmException(operation, ErrorInvalidData, error);
            }
        }

        public string ReadRequiredString(IntPtr address, string operation, CancellationToken cancellationToken = default) =>
            ReadNullableString(address, operation, cancellationToken) ?? throw InvalidData(operation);

        public string? ReadNullableString(IntPtr address, string operation, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (address == IntPtr.Zero)
            {
                return null;
            }

            int start = GetOffset(address, operation);
            if ((start & 1) != 0)
            {
                throw InvalidData(operation);
            }

            int end = -1;
            for (int offset = start; offset <= Length - sizeof(char); offset += sizeof(char))
            {
                if (((offset - start) & 0x1FFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (Marshal.ReadInt16(Handle, offset) == 0)
                {
                    end = offset;
                    break;
                }
            }

            if (end < 0)
            {
                throw InvalidData(operation);
            }

            try
            {
                return Marshal.PtrToStringUni(address, (end - start) / sizeof(char));
            }
            catch (Exception error) when (error is ArgumentException or AccessViolationException or SEHException)
            {
                throw new ScmException(operation, ErrorInvalidData, error);
            }
        }

        public IReadOnlyList<string> ReadMultiString(IntPtr address, string operation, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (address == IntPtr.Zero)
            {
                return Array.Empty<string>();
            }

            int cursor = GetOffset(address, operation);
            if ((cursor & 1) != 0 || cursor > Length - sizeof(char))
            {
                throw InvalidData(operation);
            }

            if (Marshal.ReadInt16(Handle, cursor) == 0)
            {
                if (cursor > Length - 2 * sizeof(char)
                    || Marshal.ReadInt16(Handle, cursor + sizeof(char)) != 0)
                {
                    throw InvalidData(operation);
                }

                return Array.Empty<string>();
            }

            var values = new List<string>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int start = cursor;
                int end = -1;
                for (; cursor <= Length - sizeof(char); cursor += sizeof(char))
                {
                    if (((cursor - start) & 0x1FFF) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    if (Marshal.ReadInt16(Handle, cursor) == 0)
                    {
                        end = cursor;
                        break;
                    }
                }

                if (end < 0)
                {
                    throw InvalidData(operation);
                }

                try
                {
                    values.Add(Marshal.PtrToStringUni(IntPtr.Add(Handle, start), (end - start) / sizeof(char)) ?? string.Empty);
                }
                catch (Exception error) when (error is ArgumentException or AccessViolationException or SEHException)
                {
                    throw new ScmException(operation, ErrorInvalidData, error);
                }

                if (values.Count > MaximumRecords)
                {
                    throw InvalidData(operation);
                }

                cursor = end + sizeof(char);
                if (cursor > Length - sizeof(char))
                {
                    throw InvalidData(operation);
                }

                if (Marshal.ReadInt16(Handle, cursor) == 0)
                {
                    return values;
                }
            }
        }

        public byte[] ReadBytes(IntPtr address, int byteCount, string operation, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (byteCount < 0 || byteCount > MaximumNativeBufferBytes)
            {
                throw InvalidData(operation);
            }
            if (byteCount == 0)
            {
                return Array.Empty<byte>();
            }

            ValidateRange(address, byteCount, operation);
            var bytes = new byte[byteCount];
            try
            {
                Marshal.Copy(address, bytes, 0, byteCount);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (Exception error) when (error is ArgumentException or AccessViolationException or SEHException)
            {
                throw new ScmException(operation, ErrorInvalidData, error);
            }

            return bytes;
        }

        public void ValidateArray(IntPtr address, uint count, int itemSize, string operation)
        {
            if (count > MaximumRecords || itemSize <= 0)
            {
                throw InvalidData(operation);
            }

            long byteCount = checked((long)count * itemSize);
            if (byteCount > int.MaxValue)
            {
                throw InvalidData(operation);
            }
            ValidateRange(address, (int)byteCount, operation);
        }

        private void ValidateRange(IntPtr address, int byteCount, string operation)
        {
            int offset = GetOffset(address, operation);
            if (byteCount < 0 || offset > Length - byteCount)
            {
                throw InvalidData(operation);
            }
        }

        private int GetOffset(IntPtr address, string operation)
        {
            long baseAddress = Handle.ToInt64();
            long targetAddress = address.ToInt64();
            if (targetAddress < baseAddress || targetAddress - baseAddress > Length)
            {
                throw InvalidData(operation);
            }

            return checked((int)(targetAddress - baseAddress));
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(Handle);
            }
            Handle = IntPtr.Zero;
        }
    }
}
