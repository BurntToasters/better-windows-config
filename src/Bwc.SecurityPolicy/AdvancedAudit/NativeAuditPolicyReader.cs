using System.ComponentModel;
using System.Runtime.InteropServices;
using Bwc.Gpo.AuditPolicies;

namespace Bwc.SecurityPolicy.AdvancedAudit;

internal interface IAuditPolicyNativeReader
{
    NativeAuditPolicyInformation[] QuerySystemPolicy(Guid[] subcategoryGuids);

    byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind);
}

internal readonly record struct NativeAuditPolicyInformation(Guid SubcategoryGuid, uint AuditingInformation);

/// <summary>Owns the documented Advapi32 audit-query buffers and returns managed copies only.</summary>
internal sealed class WindowsAuditPolicyNativeReader : IAuditPolicyNativeReader
{
    private const int MinimumAclSize = 8;

    public NativeAuditPolicyInformation[] QuerySystemPolicy(Guid[] subcategoryGuids)
    {
        ArgumentNullException.ThrowIfNull(subcategoryGuids);
        if (subcategoryGuids.Length is <= 0 or > 256)
        {
            throw new ArgumentOutOfRangeException(nameof(subcategoryGuids), "The audit-policy query scope must contain 1 through 256 subcategories.");
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (AuditQuerySystemPolicy(subcategoryGuids, checked((uint)subcategoryGuids.Length), out buffer) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AuditQuerySystemPolicy failed.");
            }

            if (buffer == IntPtr.Zero)
            {
                throw new InvalidDataException("AuditQuerySystemPolicy succeeded without returning its policy buffer.");
            }

            var size = Marshal.SizeOf<AuditPolicyInformationNative>();
            var result = new NativeAuditPolicyInformation[subcategoryGuids.Length];
            for (var index = 0; index < result.Length; index++)
            {
                var address = IntPtr.Add(buffer, checked(index * size));
                var info = Marshal.PtrToStructure<AuditPolicyInformationNative>(address);
                result[index] = new NativeAuditPolicyInformation(info.AuditSubCategoryGuid, info.AuditingInformation);
            }

            return result;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                AuditFree(buffer);
            }
        }
    }

    public byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind)
    {
        var objectType = kind switch
        {
            AdvancedAuditGlobalSaclKind.File => "File",
            AdvancedAuditGlobalSaclKind.Registry => "Key",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        IntPtr acl = IntPtr.Zero;
        try
        {
            if (AuditQueryGlobalSaclW(objectType, out acl) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "AuditQueryGlobalSaclW failed.");
            }

            if (acl == IntPtr.Zero)
            {
                return null;
            }

            var size = unchecked((ushort)Marshal.ReadInt16(acl, 2));
            if (size < MinimumAclSize)
            {
                throw new InvalidDataException("AuditQueryGlobalSaclW returned an ACL smaller than its fixed header.");
            }

            var bytes = new byte[size];
            Marshal.Copy(acl, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            if (acl != IntPtr.Zero)
            {
                _ = LocalFree(acl);
            }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern byte AuditQuerySystemPolicy(
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] Guid[] subcategoryGuids,
        uint policyCount,
        out IntPtr auditPolicy);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "AuditQueryGlobalSaclW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern byte AuditQueryGlobalSaclW(string objectTypeName, out IntPtr acl);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void AuditFree(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    [StructLayout(LayoutKind.Sequential)]
    private struct AuditPolicyInformationNative
    {
        public Guid AuditSubCategoryGuid;
        public uint AuditingInformation;
        public Guid AuditCategoryGuid;
    }
}

#if BWC_E2E
/// <summary>A read-only native audit test seam compiled only into the E2E flavor.</summary>
public interface IAdvancedAuditNativeReaderForE2E
{
    /// <summary>Returns the requested system audit rows as managed values.</summary>
    AdvancedAuditNativePolicyEntry[] QuerySystemPolicy(Guid[] subcategoryGuids);

    /// <summary>Returns the ACL bytes for a fixed global resource type, or null when that ACL is absent.</summary>
    byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind);
}

internal sealed class DelegateAuditPolicyNativeReader(
    WindowsAuditPolicyNativeReader fallback,
    IAdvancedAuditNativeReaderForE2E? testReader) : IAuditPolicyNativeReader
{
    public NativeAuditPolicyInformation[] QuerySystemPolicy(Guid[] subcategoryGuids)
    {
        if (testReader is null)
        {
            return fallback.QuerySystemPolicy(subcategoryGuids);
        }

        AdvancedAuditNativePolicyEntry[]? result = testReader.QuerySystemPolicy(subcategoryGuids);
        if (result is null)
        {
            throw new InvalidDataException("The E2E audit-policy reader returned a null result array.");
        }

        return result.Select(item => new NativeAuditPolicyInformation(item.SubcategoryGuid, item.AuditingInformation)).ToArray();
    }

    public byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind) => testReader is null
        ? fallback.QueryGlobalSacl(kind)
        : testReader.QueryGlobalSacl(kind);
}
#endif
