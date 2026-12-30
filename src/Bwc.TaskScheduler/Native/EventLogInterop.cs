using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Bwc.TaskScheduler.Native;

/// <summary>A handle of the event log interface: session, query, event or publisher.</summary>
internal sealed partial class EventLogHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public EventLogHandle()
        : base(ownsHandle: true)
    {
    }

    internal EventLogHandle(nint value)
        : base(ownsHandle: true) => SetHandle(value);

    /// <summary>No session means this computer. No publisher means that its texts are not available.</summary>
    internal static EventLogHandle None { get; } = new();

    protected override bool ReleaseHandle() => EventLogInterop.EvtClose(handle);
}

/// <summary>The read calls of wevtapi.dll (winevt.h). The calls that change a log are only in TaskWriter.</summary>
internal static partial class EventLogInterop
{
    internal const int QueryChannel = 0x1;
    internal const int QueryNewestFirst = 0x200;
    internal const int RenderXml = 1;
    internal const int ConfigEnabled = 0;
    internal const int LoginRpc = 1;
    internal const uint Infinite = uint.MaxValue;

    internal enum MessagePart
    {
        Event = 1,
        Level = 2,
        Task = 3,
        Opcode = 4,
        Keyword = 5,
    }

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial EventLogHandle EvtOpenSession(int loginClass, in RpcLogin login, uint timeout, int flags);

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial EventLogHandle EvtQuery(EventLogHandle session, string? path, string query, int flags);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial EventLogHandle EvtOpenChannelEnum(EventLogHandle session, int flags);

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtNextChannelPath(EventLogHandle channels, int bufferLength, [Out] char[] buffer, out int bufferUsed);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtNext(EventLogHandle resultSet, int size, [Out] nint[] events, uint timeout, int flags, out int returned);

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtRender(nint context, EventLogHandle fragment, int flags, int bufferSize, [Out] char[] buffer, out int bufferUsed, out int propertyCount);

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial EventLogHandle EvtOpenPublisherMetadata(EventLogHandle session, string publisher, string? logFilePath, int locale, int flags);

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtFormatMessage(EventLogHandle publisher, EventLogHandle eventHandle, int messageId, int valueCount, nint values, MessagePart part, int bufferSize, [Out] char[] buffer, out int bufferUsed);

    [LibraryImport("wevtapi.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static partial EventLogHandle EvtOpenChannelConfig(EventLogHandle session, string channel, int flags);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtGetChannelConfigProperty(EventLogHandle config, int property, int flags, int bufferSize, out EventVariant value, out int bufferUsed);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtGetChannelConfigProperty(EventLogHandle config, int property, int flags, int bufferSize, nint buffer, out int bufferUsed);

    [LibraryImport("wevtapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtCancel(EventLogHandle handle);

    [LibraryImport("wevtapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool EvtClose(nint handle);

    /// <summary>The code of the last call in the form that all errors of the engine have.</summary>
    internal static int LastResult() => Marshal.GetHRForLastWin32Error();

    /// <summary>EVT_RPC_LOGIN for the user who is logged on.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RpcLogin
    {
        internal nint Server;
        internal nint User;
        internal nint Domain;
        internal nint Password;
        internal int Flags;
    }

    /// <summary>EVT_VARIANT for a yes or no value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct EventVariant
    {
        internal long Value;
        internal int Count;
        internal int Type;

        internal readonly bool Boolean => (int)Value != 0;
    }
}
