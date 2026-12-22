using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace Bwc.E2E.Harness;

/// <summary>
/// Turns the display on and keeps it on for the test host. WinUI does not draw while the display is off, so a window
/// opened then stays black. Section 61 of docs/failure-modes/e2e-harness.md.
/// </summary>
internal static class DisplayWake
{
    private const string NoteId = "harness.display";
    private const uint InputMouse = 0;
    private const uint MouseEventMove = 0x0001;
    private const uint ReasonSimpleString = 0x1;
    private const int PowerRequestDisplayRequired = 0;
    private static readonly TimeSpan WakeWait = TimeSpan.FromSeconds(2);

    /// <summary>Records one note. It never throws: a display that stays off is caught by the capture tests.</summary>
    internal static void Begin()
    {
        string keep = KeepOn();
        string wake = Move(1) ?? Move(-1) ?? "ok";
        Thread.Sleep(WakeWait);
        E2EResults.Note(NoteId, $"mouse move to turn the display on: {wake}; display request: {keep}.");
    }

    /// <summary>The request is never closed. Windows drops it when the test host ends.</summary>
    private static string KeepOn()
    {
        var reason = new ReasonContext { Flags = ReasonSimpleString, Reason = "BWC GUI E2E run" };
        IntPtr request = PowerCreateRequest(ref reason);
        if (request == IntPtr.Zero || request == new IntPtr(-1))
        {
            return Failure("PowerCreateRequest");
        }

        return PowerSetRequest(request, PowerRequestDisplayRequired) ? "ok" : Failure("PowerSetRequest");
    }

    /// <summary>One relative mouse move. Setting the cursor position is not input and does not wake the display.</summary>
    private static string? Move(int dx)
    {
        var input = new Input { Type = InputMouse, Mouse = new MouseInput { Dx = dx, Flags = MouseEventMove } };
        return SendInput(1, ref input, Marshal.SizeOf<Input>()) == 1 ? null : Failure("SendInput");
    }

    private static string Failure(string call)
    {
        int error = Marshal.GetLastPInvokeError();
        return $"{call} failed with Win32 {error} ({new Win32Exception(error).Message})";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Reason;
    }

    // The mouse member is the largest of the native union, so this struct has the native size.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PowerSetRequest(IntPtr request, int requestType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, ref Input input, int size);
}
