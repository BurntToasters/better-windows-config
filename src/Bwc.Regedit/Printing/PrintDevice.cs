using Bwc.Core;
using Bwc.Registry;

namespace Bwc.Regedit.Printing;

/// <summary>The outcome of one print request.</summary>
public enum PrintStatus
{
    Printed,
    Cancelled,
    Failed,
}

/// <summary>
/// A print request result. Cancellation is not an error, so its code is zero and its message is
/// empty. A failure always carries the Win32 or common dialog code and a readable message.
/// </summary>
public readonly record struct PrintResult(PrintStatus Status, int ErrorCode, string Message)
{
    /// <summary>True when the registry could not be read. Any other failure is one of the printer.</summary>
    public bool RegistryReadFailed { get; private init; }

    /// <summary>The keys that could not be read. They and their subkeys are not in the report.</summary>
    public int KeysSkipped { get; private init; }

    public static PrintResult Printed(int keysSkipped) =>
        new(PrintStatus.Printed, 0, string.Empty) { KeysSkipped = keysSkipped };

    public static PrintResult Cancelled() => new(PrintStatus.Cancelled, 0, string.Empty);

    public static PrintResult Failed(int errorCode, string message) =>
        new(PrintStatus.Failed, errorCode, message);

    public static PrintResult Failed(RegistryOperationException error) =>
        new(PrintStatus.Failed, error.Win32Error, error.Message) { RegistryReadFailed = true };
}

/// <summary>
/// Owns one device context and the DEVMODE and DEVNAMES blocks allocated by PrintDlg. The context
/// may be printed through on a worker thread, but Dispose must run exactly once after the job.
/// </summary>
public sealed class PrintDevice : IDisposable
{
    private bool _disposed;

    internal PrintDevice(nint deviceContext, nint devMode, nint devNames, string deviceName)
    {
        DeviceContext = deviceContext;
        DevMode = devMode;
        DevNames = devNames;
        DeviceName = deviceName;
    }

    internal nint DeviceContext { get; }

    private nint DevMode { get; }

    private nint DevNames { get; }

    /// <summary>The printer name from the dialog or the CreateDC call. Empty when it is not known.</summary>
    public string DeviceName { get; }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (DeviceContext != 0 && !PrintNativeMethods.DeleteDC(DeviceContext))
        {
            Log.Warn("Registry Editor could not delete the print device context.");
        }

        FreeGlobal(DevMode, "DEVMODE");
        FreeGlobal(DevNames, "DEVNAMES");
    }

    private static void FreeGlobal(nint handle, string name)
    {
        if (handle == 0)
        {
            return;
        }

        if (PrintNativeMethods.GlobalFree(handle) != 0)
        {
            Log.Warn($"Registry Editor could not free the print dialog {name} block.");
        }
    }
}
