using System.Runtime.InteropServices;

namespace Bwc.Scm.Native;

internal static partial class ScmNativeMethods
{
#pragma warning disable SYSLIB1054 // The SCM buffer APIs use pointer structures and this fixed P/Invoke surface stays internal.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "OpenSCManagerW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern ScmSafeHandle OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "OpenServiceW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern ScmSafeHandle OpenServiceW(ScmSafeHandle manager, string serviceName, uint desiredAccess);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "CloseServiceHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseServiceHandle(IntPtr handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "EnumServicesStatusExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumServicesStatusExW(
        ScmSafeHandle manager,
        int infoLevel,
        uint serviceType,
        uint serviceState,
        IntPtr services,
        uint bufferSize,
        out uint bytesNeeded,
        out uint servicesReturned,
        ref uint resumeHandle,
        IntPtr groupName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "EnumDependentServicesW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EnumDependentServicesW(
        ScmSafeHandle service,
        uint serviceState,
        IntPtr services,
        uint bufferSize,
        out uint bytesNeeded,
        out uint servicesReturned);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceStatusEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryServiceStatusEx(
        ScmSafeHandle service,
        int infoLevel,
        out ServiceStatusProcessNative status,
        uint bufferSize,
        out uint bytesNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryServiceConfigW(
        ScmSafeHandle service,
        IntPtr config,
        uint bufferSize,
        out uint bytesNeeded);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfig2W", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool QueryServiceConfig2W(
        ScmSafeHandle service,
        uint infoLevel,
        IntPtr buffer,
        uint bufferSize,
        out uint bytesNeeded);
#pragma warning restore SYSLIB1054
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceStatusProcessNative
{
    public uint ServiceType;
    public uint CurrentState;
    public uint ControlsAccepted;
    public uint Win32ExitCode;
    public uint ServiceSpecificExitCode;
    public uint CheckPoint;
    public uint WaitHint;
    public uint ProcessId;
    public uint ServiceFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EnumServiceStatusProcessNative
{
    public IntPtr ServiceName;
    public IntPtr DisplayName;
    public ServiceStatusProcessNative Status;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EnumServiceStatusNative
{
    public IntPtr ServiceName;
    public IntPtr DisplayName;
    public ServiceStatusNative Status;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceStatusNative
{
    public uint ServiceType;
    public uint CurrentState;
    public uint ControlsAccepted;
    public uint Win32ExitCode;
    public uint ServiceSpecificExitCode;
    public uint CheckPoint;
    public uint WaitHint;
}

[StructLayout(LayoutKind.Sequential)]
internal struct QueryServiceConfigNative
{
    public uint ServiceType;
    public uint StartType;
    public uint ErrorControl;
    public IntPtr BinaryPathName;
    public IntPtr LoadOrderGroup;
    public uint TagId;
    public IntPtr Dependencies;
    public IntPtr ServiceStartName;
    public IntPtr DisplayName;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceDescriptionNative
{
    public IntPtr Description;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceDelayedAutoStartInfoNative
{
    [MarshalAs(UnmanagedType.Bool)]
    public bool DelayedAutoStart;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceTriggerInfoNative
{
    public uint TriggerCount;
    public IntPtr Triggers;
    public IntPtr Reserved;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceTriggerNative
{
    public uint TriggerType;
    public uint TriggerAction;
    public IntPtr TriggerSubtype;
    public uint DataItemCount;
    public IntPtr DataItems;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceTriggerDataItemNative
{
    public uint DataType;
    public uint DataSize;
    public IntPtr Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceFailureActionsNative
{
    public uint ResetPeriod;
    public IntPtr RebootMessage;
    public IntPtr Command;
    public uint ActionCount;
    public IntPtr Actions;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ScActionNative
{
    public uint Type;
    public uint Delay;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ServiceFailureActionsFlagNative
{
    [MarshalAs(UnmanagedType.Bool)]
    public bool FailureActionsOnNonCrashFailures;
}
