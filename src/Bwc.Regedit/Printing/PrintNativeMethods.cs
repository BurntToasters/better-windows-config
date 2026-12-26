using System.Runtime.InteropServices;

namespace Bwc.Regedit.Printing;

// commdlg.h PRINTDLGEXW, in header order. It has no template handle: only hInstance and lpPrintTemplateName.
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PRINTDLGEXW
{
    public uint lStructSize;
    public nint hwndOwner;
    public nint hDevMode;
    public nint hDevNames;
    public nint hDC;
    public uint Flags;
    public uint Flags2;
    public uint ExclusionFlags;
    public uint nPageRanges;
    public uint nMaxPageRanges;
    public nint lpPageRanges;
    public uint nMinPage;
    public uint nMaxPage;
    public uint nCopies;
    public nint hInstance;
    public nint lpPrintTemplateName;
    public nint lpCallback;
    public uint nPropertyPages;
    public nint lphPropertyPages;
    public uint nStartPage;
    public uint dwResultAction;
}

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct DOCINFOW
{
    public int structSize;

    [MarshalAs(UnmanagedType.LPWStr)]
    public string documentName;

    public nint output;
    public nint dataType;
    public uint type;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SIZE
{
    public int cx;
    public int cy;
}

/// <summary>The spooler's abort proc (wingdi.h AbortProc). Returns nonzero to continue and zero to abort the job.</summary>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int AbortProcDelegate(nint deviceContext, int code);

#pragma warning disable SYSLIB1054 // The small, fixed print surface does not justify LibraryImport marshalling plumbing.
internal static class PrintNativeMethods
{
    internal const nint HgdiError = -1;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateDCW", ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateDCW(string driver, string device, string? port, nint devMode);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int SetAbortProc(nint deviceContext, AbortProcDelegate abortProc);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint GlobalLock(nint memory);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalUnlock(nint memory);

    // Returns an HRESULT: S_OK, S_FALSE for cancel, or a failure code.
    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrintDlgExW", ExactSpelling = true)]
    internal static extern int PrintDlgExW(ref PRINTDLGEXW dialog);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFontW", ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateFontW(
        int height,
        int width,
        int escapement,
        int orientation,
        int weight,
        uint italic,
        uint underline,
        uint strikeOut,
        uint charSet,
        uint outPrecision,
        uint clipPrecision,
        uint quality,
        uint pitchAndFamily,
        string faceName);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint SelectObject(nint deviceContext, nint gdiObject);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteObject(nint gdiObject);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeleteDC(nint deviceContext);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int GetDeviceCaps(nint deviceContext, int index);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextExtentPoint32W", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetTextExtentPoint32W(
        nint deviceContext,
        string text,
        int length,
        out SIZE size);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextExtentExPointW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetTextExtentExPointW(
        nint deviceContext,
        string text,
        int length,
        int maximumExtent,
        out int fitting,
        nint partialExtents,
        out SIZE size);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "StartDocW", ExactSpelling = true, SetLastError = true)]
    internal static extern int StartDocW(nint deviceContext, ref DOCINFOW document);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int StartPage(nint deviceContext);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int EndPage(nint deviceContext);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int EndDoc(nint deviceContext);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern int AbortDoc(nint deviceContext);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "TextOutW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TextOutW(
        nint deviceContext,
        int x,
        int y,
        string text,
        int length);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint GlobalFree(nint memory);
}
#pragma warning restore SYSLIB1054
