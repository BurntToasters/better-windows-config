using System.Runtime.InteropServices;
using Bwc.Registry;
using Bwc.UI.Dialogs;

namespace Bwc.Regedit.Dialogs;

/// <summary>
/// A failed write of a key's security, from the Permissions dialog. <see cref="Win32Error"/> is the code of the
/// selected key. <see cref="OwnerChange"/> is set when the write changed the owner. <see cref="Subkeys"/> lists the
/// subkeys that did not change. When it is not empty, the selected key itself did change.
/// </summary>
internal readonly record struct SecurityWriteFailure(
    int Win32Error,
    bool OwnerChange,
    IReadOnlyList<RegistryOperationException> Subkeys);

/// <summary>Shows the standard aclui security editor for one registry key.</summary>
internal static unsafe partial class RegistryPermissionsDialog
{
    private const int LocalMemFixed = 0;

    /// <summary>
    /// Runs <c>EditSecurity</c> and returns 0, or the HRESULT of its last error when it failed. aclui owns the
    /// modal loop and disables the owner window while the dialog is open. <paramref name="serverName"/> is the
    /// remote computer of the key, or null for the local computer. The editor names the selected path. What it reads and
    /// writes is the stored key behind it, which is another path below HKEY_CLASSES_ROOT (permissions.md section 49).
    /// </summary>
    public static int Show(
        nint ownerHwnd,
        RegistryReader reader,
        RegistryStore store,
        RegistryPath path,
        string? serverName)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(path);

        if (ownerHwnd == 0)
        {
            throw new ArgumentException(
                "The permissions dialog needs the main window handle as its owner.",
                nameof(ownerHwnd));
        }

        using var information = new RegistryKeySecurityInformation(
            reader,
            store.Writer,
            reader.FindStoredPath(path),
            path.ToDisplayString(),
            serverName,
            ownerHwnd);
        bool shown = EditSecurity(ownerHwnd, information);
        int lastError = Marshal.GetLastWin32Error();
        if (shown)
        {
            return 0;
        }

        // HRESULT_FROM_WIN32. A zero last error still means failure, so it maps to E_FAIL.
        return lastError == 0 ? unchecked((int)0x80004005) : unchecked((int)(0x80070000u | (uint)(lastError & 0xFFFF)));
    }

    /// <summary>
    /// The resource key of the classic save text for a failed write (oracle 7070 to 7076). A failed subkey list wins over
    /// the root code: the root changed, so classic reports the subkeys (permissions.md section 33).
    /// </summary>
    internal static string SaveMessageKey(SecurityWriteFailure failure)
    {
        const int accessDenied = 5;
        const int keyDeleted = 1018;

        if (failure.Subkeys.Count > 0)
        {
            if (failure.OwnerChange)
            {
                return "MsgOwnerSetFailed";
            }

            if (failure.Subkeys.Any(subkey => subkey.Win32Error == accessDenied))
            {
                return "MsgSecuritySubkeysDenied";
            }

            return failure.Subkeys.Any(subkey => subkey.Win32Error == keyDeleted)
                ? "MsgSecuritySubkeysDeleted"
                : "MsgSecuritySubkeysFailed";
        }

        if (failure.Win32Error == accessDenied)
        {
            return "MsgSecuritySaveDenied";
        }

        if (failure.OwnerChange)
        {
            return "MsgOwnerSetFailed";
        }

        return failure.Win32Error == keyDeleted ? "MsgSecuritySaveDeleted" : "MsgSecuritySetFailed";
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalAlloc(uint uFlags, nuint uBytes);

    /// <summary>aclui.h: <c>BOOL EditSecurity(HWND, LPSECURITYINFO)</c>. Zero means it could not show the editor.</summary>
    [LibraryImport("aclui.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EditSecurity(nint hwndOwner, ISecurityInformation psi);

    /// <summary>A fixed <c>LocalAlloc</c> block that the caller hands to aclui, which frees it with <c>LocalFree</c>.</summary>
    internal static nint AllocateLocal(int bytes) => LocalAlloc(LocalMemFixed, (nuint)bytes);

    internal static nint AllocateDescriptorBuffer(byte[] descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        nint buffer = LocalAlloc(LocalMemFixed, (nuint)descriptor.Length);
        if (buffer == 0)
        {
            return 0;
        }

        Marshal.Copy(descriptor, 0, buffer, descriptor.Length);
        return buffer;
    }
}
