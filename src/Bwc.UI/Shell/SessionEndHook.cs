using System.Diagnostics;
using System.Runtime.InteropServices;
using Bwc.UI.Interop;

namespace Bwc.UI.Shell;

/// <summary>
/// Runs an action when Windows signs out or restarts. The process ends after WM_ENDSESSION, and the window gets no close
/// event then. WM_QUERYENDSESSION is left alone, so this never stops a sign-out.
/// </summary>
internal sealed unsafe class SessionEndHook : IDisposable
{
    private const nuint SubclassId = 0x42575345; // 'BWSE'

    private readonly nint _hwnd;
    private readonly Action _sessionEnds;
    private GCHandle _self;
    private bool _installed;

    internal SessionEndHook(nint hwnd, Action sessionEnds)
    {
        _hwnd = hwnd;
        _sessionEnds = sessionEnds;
        _self = GCHandle.Alloc(this);
        _installed = Win32.SetWindowSubclass(hwnd, &SubclassProc, SubclassId, (nuint)GCHandle.ToIntPtr(_self)) != 0;
        if (!_installed)
        {
            _self.Free();
            UiDiagnostics.Warn?.Invoke("The window cannot follow the end of the Windows session.");
        }
    }

    public void Dispose()
    {
        if (!_installed)
        {
            return;
        }

        _installed = false;
        _ = Win32.RemoveWindowSubclass(_hwnd, &SubclassProc, SubclassId);
        _self.Free();
    }

    [UnmanagedCallersOnly]
    private static nint SubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam, nuint id, nuint refData)
    {
        try
        {
            // A zero wParam means that the sign-out was cancelled.
            if (msg == Win32.WM_ENDSESSION && wParam != 0 &&
                GCHandle.FromIntPtr((nint)refData).Target is SessionEndHook { _installed: true } self)
            {
                self._sessionEnds();
            }
        }
        catch (Exception ex)
        {
            // Exceptions must never unwind into native code.
            Trace.WriteLine("SessionEndHook: " + ex);
        }

        return Win32.DefSubclassProc(hWnd, msg, wParam, lParam);
    }
}
