using System.Runtime.InteropServices;

namespace Bwc.TaskScheduler.Native;

// The parts of the Task Scheduler interface that the engine calls (taskschd.h). The members are in the order of the
// interface, because COM finds them by position. The members that change something may be called only by TaskWriter.

[ComImport]
[Guid("2FABA4C7-4DA9-4013-9697-20CC3FD40F85")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface ITaskService
{
    ITaskFolder GetFolder([MarshalAs(UnmanagedType.BStr)] string path);

    IRunningTaskCollection GetRunningTasks(int flags);

    [return: MarshalAs(UnmanagedType.IDispatch)]
    object NewTask(uint flags);

    void Connect(
        [MarshalAs(UnmanagedType.Struct)] object? serverName,
        [MarshalAs(UnmanagedType.Struct)] object? user,
        [MarshalAs(UnmanagedType.Struct)] object? domain,
        [MarshalAs(UnmanagedType.Struct)] object? password);
}

[ComImport]
[Guid("8CFAC062-A080-4C15-9A88-AA7C2AF80DFC")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface ITaskFolder
{
    string Name { [return: MarshalAs(UnmanagedType.BStr)] get; }

    string Path { [return: MarshalAs(UnmanagedType.BStr)] get; }

    ITaskFolder GetFolder([MarshalAs(UnmanagedType.BStr)] string path);

    ITaskFolderCollection GetFolders(int flags);

    ITaskFolder CreateFolder([MarshalAs(UnmanagedType.BStr)] string subFolderName, [MarshalAs(UnmanagedType.Struct)] object? sddl);

    void DeleteFolder([MarshalAs(UnmanagedType.BStr)] string subFolderName, int flags);

    IRegisteredTask GetTask([MarshalAs(UnmanagedType.BStr)] string path);

    IRegisteredTaskCollection GetTasks(int flags);

    void DeleteTask([MarshalAs(UnmanagedType.BStr)] string name, int flags);

    // The code is returned as it is, because some codes of success are warnings.
    [PreserveSig]
    int RegisterTask(
        [MarshalAs(UnmanagedType.BStr)] string path,
        [MarshalAs(UnmanagedType.BStr)] string xml,
        int flags,
        [MarshalAs(UnmanagedType.Struct)] object? userId,
        PasswordVariant password,
        int logonType,
        [MarshalAs(UnmanagedType.Struct)] object? sddl,
        out IRegisteredTask? registered);
}

/// <summary>
/// A VARIANT that is empty or holds a BSTR. The runtime cannot clear the copy that it makes of a string, so the writer
/// makes and clears its own.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PasswordVariant
{
    internal const ushort StringType = 8;

    internal ushort Type;
    internal ushort Reserved1;
    internal ushort Reserved2;
    internal ushort Reserved3;
    internal nint Text;
    internal nint Unused;
}

[ComImport]
[Guid("79184A66-8664-423F-97F1-637356A5D812")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface ITaskFolderCollection
{
    int Count { get; }

    ITaskFolder GetItem([MarshalAs(UnmanagedType.Struct)] object index);
}

[ComImport]
[Guid("86627EB4-42A7-41E4-A4D9-AC33A72F2D52")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IRegisteredTaskCollection
{
    int Count { get; }

    IRegisteredTask GetItem([MarshalAs(UnmanagedType.Struct)] object index);
}

[ComImport]
[Guid("9C86F320-DEE3-4DD1-B972-A303F26B061E")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IRegisteredTask
{
    string Name { [return: MarshalAs(UnmanagedType.BStr)] get; }

    string Path { [return: MarshalAs(UnmanagedType.BStr)] get; }

    int State { get; }

    bool Enabled { [return: MarshalAs(UnmanagedType.VariantBool)] get; [param: MarshalAs(UnmanagedType.VariantBool)] set; }

    IRunningTask? Run([MarshalAs(UnmanagedType.Struct)] object? parameters);

    IRunningTask? RunEx(
        [MarshalAs(UnmanagedType.Struct)] object? parameters,
        int flags,
        int sessionId,
        [MarshalAs(UnmanagedType.BStr)] string? user);

    IRunningTaskCollection GetInstances(int flags);

    double LastRunTime { get; }

    int LastTaskResult { get; }

    int NumberOfMissedRuns { get; }

    double NextRunTime { get; }

    object Definition { [return: MarshalAs(UnmanagedType.IDispatch)] get; }

    string Xml { [return: MarshalAs(UnmanagedType.BStr)] get; }

    [return: MarshalAs(UnmanagedType.BStr)]
    string GetSecurityDescriptor(int information);

    void SetSecurityDescriptor([MarshalAs(UnmanagedType.BStr)] string sddl, int flags);

    void Stop(int flags);
}

[ComImport]
[Guid("6A67614B-6828-4FEC-AA54-6D52E8F1F2DB")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IRunningTaskCollection
{
    int Count { get; }

    IRunningTask GetItem([MarshalAs(UnmanagedType.Struct)] object index);
}

[ComImport]
[Guid("653758FB-7B9A-4F1E-A471-BEEB8E9B834E")]
[InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IRunningTask
{
    string Name { [return: MarshalAs(UnmanagedType.BStr)] get; }

    string InstanceGuid { [return: MarshalAs(UnmanagedType.BStr)] get; }

    string Path { [return: MarshalAs(UnmanagedType.BStr)] get; }

    int State { get; }

    string? CurrentAction { [return: MarshalAs(UnmanagedType.BStr)] get; }

    void Stop();
}
