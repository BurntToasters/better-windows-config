using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Scm.Tests;

internal static class SshEnumeration
{
    private static readonly Lazy<bool> Denied = new(CheckAccess);

    internal static void RequireSnapshot()
    {
        if (Denied.Value)
        {
            Assert.Inconclusive("SSH release: Windows and Bwc both denied local service enumeration (OpenSCManager, error 5).");
        }
    }

    private static bool CheckAccess()
    {
        string? result = Environment.GetEnvironmentVariable("BWC_SSH_SCM_RESULT");
        if (string.IsNullOrWhiteSpace(result) ||
            (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SSH_CONNECTION")) &&
             string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SSH_CLIENT"))))
        {
            return false;
        }

        // Probe independently of the product's chosen target, access mask and error mapping.
        const uint connectAndEnumerate = 0x0001 | 0x0004;
        nint handle = OpenSCManagerW(null, null, connectAndEnumerate);
        int error = handle == 0 ? Marshal.GetLastPInvokeError() : 0;
        if ((handle == 0 && error == 0) || (handle != 0 && !CloseServiceHandle(handle)))
        {
            throw new InvalidOperationException("Could not verify the Windows SCM access result.");
        }

        bool denied = VerifyDenial(error, () => ServiceManager.OpenLocalReadOnly().EnumerateServices());
        using var output = new StreamWriter(new FileStream(result, FileMode.CreateNew, FileAccess.Write));
        output.Write(denied ? "denied-5" : "granted");
        return denied;
    }

    internal static bool VerifyDenial(int windowsError, Action enumerate)
    {
        if (windowsError is not (0 or 5))
        {
            throw new InvalidOperationException($"Windows SCM access probe failed with error {windowsError}.");
        }

        try
        {
            enumerate();
        }
        catch (ScmException error) when (windowsError == 5 && error.Operation == "OpenSCManager" && error.NativeErrorCode == 5)
        {
            return true;
        }

        if (windowsError == 5)
        {
            throw new InvalidOperationException("Bwc enumerated services despite a Windows SCM access denial.");
        }
        return false;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenSCManagerW(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint handle);
}
