using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Bwc.E2E.Secpol;

/// <summary>Independent read-only SAM query used to check the password flag cells.</summary>
internal static class SecpolSamPasswordFlagOracle
{
    private const uint NetAccessDenied = 5;
    private const uint StatusAccessDenied = 0xC0000022;
    private const uint StatusPrivilegeNotHeld = 0xC0000061;
    private const int DsRolePrimaryDomainInfoBasic = 1;
    private const int BackupDomainController = 4;
    private const int PrimaryDomainController = 5;

    internal static SecpolSamPasswordFlagRead Read()
    {
        IntPtr roleBuffer = IntPtr.Zero;
        IntPtr baselineBuffer = IntPtr.Zero;
        IntPtr modalsBuffer = IntPtr.Zero;
        IntPtr serverHandle = IntPtr.Zero;
        IntPtr domainHandle = IntPtr.Zero;
        IntPtr passwordBuffer = IntPtr.Zero;
        bool? complexity = null;
        bool? allowAdministratorLockout = null;
        bool? reversibleEncryption = null;
        SecpolSamLockoutFlagSupport lockoutFlagSupport = SecpolSamLockoutFlagSupport.Unknown;
        int? windowsBuild = null;
        int? windowsUbr = null;
        string operation = "Initialize";
        uint? status = null;
        int? machineRole = null;
        bool unsupported = false;
        bool accessDenied = false;
        string? failure = null;

        try
        {
            operation = "DsRoleGetPrimaryDomainInformation(local,basic)";
            status = DsRoleGetPrimaryDomainInformation(null, DsRolePrimaryDomainInfoBasic, out roleBuffer);
            if (status != 0 || roleBuffer == IntPtr.Zero)
            {
                unsupported = true;
                failure = status == 0 ? "MachineRoleUndetermined" : "MachineRoleQueryFailed";
            }
            else
            {
                machineRole = Marshal.ReadInt32(roleBuffer);
                unsupported = machineRole is BackupDomainController or PrimaryDomainController || machineRole is < 0 or > 3;
                if (unsupported)
                {
                    failure = machineRole is BackupDomainController or PrimaryDomainController
                        ? "DomainControllerUnsupported"
                        : "MachineRoleUndetermined";
                }
            }

            lockoutFlagSupport = ReadAdministratorLockoutFlagSupport(out windowsBuild, out windowsUbr);

            if (!unsupported &&
                (Marshal.SizeOf<DomainPasswordInformation>() != 24 ||
                Marshal.OffsetOf<DomainPasswordInformation>(nameof(DomainPasswordInformation.PasswordProperties)).ToInt32() != 4)
                )
            {
                failure = "UnexpectedDomainPasswordInformationLayout";
            }
            else if (!unsupported)
            {
                operation = "NetUserModalsGet(level 0)";
                status = NetUserModalsGet(null, 0, out baselineBuffer);
                if (status != 0)
                {
                    accessDenied = status == NetAccessDenied;
                    failure = "NativeStatus";
                }
                else if (baselineBuffer == IntPtr.Zero)
                {
                    failure = "UnexpectedNullBuffer";
                }
                else
                {
                    UserModalsInfo0 baseline = Marshal.PtrToStructure<UserModalsInfo0>(baselineBuffer);
                    operation = "NetUserModalsGet(level 2)";
                    status = NetUserModalsGet(null, 2, out modalsBuffer);
                    if (status != 0)
                    {
                        accessDenied = status == NetAccessDenied;
                        failure = "NativeStatus";
                    }
                    else if (modalsBuffer == IntPtr.Zero)
                    {
                        failure = "UnexpectedNullBuffer";
                    }
                    else
                    {
                        UserModalsInfo2 modals = Marshal.PtrToStructure<UserModalsInfo2>(modalsBuffer);
                        if (modals.DomainSid == IntPtr.Zero)
                        {
                            failure = "MissingLocalAccountDomainSid";
                        }
                        else
                        {
                            operation = "SamConnect(local)";
                            status = SamConnect(IntPtr.Zero, out serverHandle, 0x21, IntPtr.Zero);
                            if (status != 0)
                            {
                                accessDenied = IsAccessDenied(status.Value);
                                failure = "NativeStatus";
                            }
                            else if (serverHandle == IntPtr.Zero)
                            {
                                failure = "UnexpectedNullServerHandle";
                            }
                            else
                            {
                                operation = "SamOpenDomain(local account)";
                                status = SamOpenDomain(serverHandle, 0x1, modals.DomainSid, out domainHandle);
                                if (status != 0)
                                {
                                    accessDenied = IsAccessDenied(status.Value);
                                    failure = "NativeStatus";
                                }
                                else if (domainHandle == IntPtr.Zero)
                                {
                                    failure = "UnexpectedNullDomainHandle";
                                }
                                else
                                {
                                    operation = "SamQueryInformationDomain(DomainPasswordInformation)";
                                    status = SamQueryInformationDomain(domainHandle, 1, out passwordBuffer);
                                    if (status != 0)
                                    {
                                        accessDenied = IsAccessDenied(status.Value);
                                        failure = "NativeStatus";
                                    }
                                    else if (passwordBuffer == IntPtr.Zero)
                                    {
                                        failure = "UnexpectedNullPolicyBuffer";
                                    }
                                    else
                                    {
                                        DomainPasswordInformation password =
                                            Marshal.PtrToStructure<DomainPasswordInformation>(passwordBuffer);
                                        if (password.MinimumPasswordLength != baseline.MinimumPasswordLength ||
                                            password.PasswordHistoryLength != baseline.PasswordHistoryLength)
                                        {
                                            failure = "NetUserModalsCrossCheckMismatch";
                                        }
                                        else
                                        {
                                            complexity = (password.PasswordProperties & 0x1) != 0;
                                            if (lockoutFlagSupport == SecpolSamLockoutFlagSupport.Supported)
                                            {
                                                allowAdministratorLockout = (password.PasswordProperties & 0x8) != 0;
                                            }
                                            reversibleEncryption = (password.PasswordProperties & 0x10) != 0;
                                            failure = null;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException or ArgumentException)
        {
            if (operation == "DsRoleGetPrimaryDomainInformation(local,basic)")
            {
                unsupported = true;
            }
            failure = error.GetType().Name;
        }
        finally
        {
            string? cleanupFailure = null;
            if (roleBuffer != IntPtr.Zero)
            {
                DsRoleFreeMemory(roleBuffer);
            }

            if (passwordBuffer != IntPtr.Zero && SamFreeMemory(passwordBuffer) != 0)
            {
                cleanupFailure = "SamFreeMemory";
            }

            if (domainHandle != IntPtr.Zero && SamCloseHandle(domainHandle) != 0)
            {
                cleanupFailure ??= "SamCloseHandle(domain)";
            }

            if (serverHandle != IntPtr.Zero && SamCloseHandle(serverHandle) != 0)
            {
                cleanupFailure ??= "SamCloseHandle(server)";
            }

            if (modalsBuffer != IntPtr.Zero && NetApiBufferFree(modalsBuffer) != 0)
            {
                cleanupFailure ??= "NetApiBufferFree(level 2)";
            }

            if (baselineBuffer != IntPtr.Zero && NetApiBufferFree(baselineBuffer) != 0)
            {
                cleanupFailure ??= "NetApiBufferFree(level 0)";
            }

            if (cleanupFailure is not null)
            {
                failure = cleanupFailure;
                complexity = null;
                reversibleEncryption = null;
                operation = cleanupFailure;
            }
        }

        return new SecpolSamPasswordFlagRead(
            complexity.HasValue && reversibleEncryption.HasValue && failure is null,
            accessDenied,
            unsupported,
            machineRole,
            lockoutFlagSupport,
            windowsBuild,
            windowsUbr,
            complexity,
            allowAdministratorLockout,
            reversibleEncryption,
            operation,
            status,
            failure);
    }

    private static bool IsAccessDenied(uint status) =>
        status == NetAccessDenied || status == StatusAccessDenied || status == StatusPrivilegeNotHeld;

    private static SecpolSamLockoutFlagSupport ReadAdministratorLockoutFlagSupport(out int? build, out int? ubr)
    {
        build = null;
        ubr = null;
        try
        {
            using RegistryKey? currentVersion = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                writable: false);
            if (currentVersion is null ||
                !TryReadNonnegativeInt(currentVersion.GetValue("CurrentBuildNumber"), out int parsedBuild) ||
                !TryReadNonnegativeInt(currentVersion.GetValue("UBR"), out int parsedUbr))
            {
                return SecpolSamLockoutFlagSupport.Unknown;
            }

            build = parsedBuild;
            ubr = parsedUbr;

            if (parsedBuild == 22000)
            {
                return parsedUbr >= 1098 ? SecpolSamLockoutFlagSupport.Supported : SecpolSamLockoutFlagSupport.Unsupported;
            }

            if (parsedBuild == 22621)
            {
                return parsedUbr >= 674 ? SecpolSamLockoutFlagSupport.Supported : SecpolSamLockoutFlagSupport.Unsupported;
            }

            if (parsedBuild >= 22631)
            {
                return SecpolSamLockoutFlagSupport.Supported;
            }

            if (parsedBuild is >= 19042 and <= 19045)
            {
                return parsedUbr >= 2130 ? SecpolSamLockoutFlagSupport.Supported : SecpolSamLockoutFlagSupport.Unsupported;
            }

            if (parsedBuild == 20348)
            {
                return parsedUbr >= 1129 ? SecpolSamLockoutFlagSupport.Supported : SecpolSamLockoutFlagSupport.Unsupported;
            }

            return SecpolSamLockoutFlagSupport.Unknown;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return SecpolSamLockoutFlagSupport.Unknown;
        }
    }

    private static bool TryReadNonnegativeInt(object? value, out int number)
    {
        if (value is int integer)
        {
            number = integer;
            return integer >= 0;
        }

        if (value is uint unsigned && unsigned <= int.MaxValue)
        {
            number = (int)unsigned;
            return true;
        }

        if (value is long longInteger && longInteger is >= 0 and <= int.MaxValue)
        {
            number = (int)longInteger;
            return true;
        }

        bool parsed = int.TryParse(
            value?.ToString(),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out number);
        return parsed && number >= 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserModalsInfo0
    {
        public uint MinimumPasswordLength;
        public uint MaximumPasswordAge;
        public uint MinimumPasswordAge;
        public uint ForceLogoff;
        public uint PasswordHistoryLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserModalsInfo2
    {
        public IntPtr DomainName;
        public IntPtr DomainSid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DomainPasswordInformation
    {
        public ushort MinimumPasswordLength;
        public ushort PasswordHistoryLength;
        public uint PasswordProperties;
        public long MaximumPasswordAge;
        public long MinimumPasswordAge;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint DsRoleGetPrimaryDomainInformation(string? serverName, int informationLevel, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern void DsRoleFreeMemory(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint NetUserModalsGet(string? serverName, uint level, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern uint NetApiBufferFree(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamConnect(IntPtr serverName, out IntPtr serverHandle, uint desiredAccess, IntPtr objectAttributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamOpenDomain(IntPtr serverHandle, uint desiredAccess, IntPtr domainId, out IntPtr domainHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamQueryInformationDomain(IntPtr domainHandle, int informationClass, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamCloseHandle(IntPtr handle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamFreeMemory(IntPtr buffer);
}

internal sealed record SecpolSamPasswordFlagRead(
    bool Available,
    bool AccessDenied,
    bool Unsupported,
    int? MachineRole,
    SecpolSamLockoutFlagSupport AllowAdministratorLockoutSupport,
    int? WindowsBuild,
    int? WindowsUbr,
    bool? PasswordComplexity,
    bool? AllowAdministratorLockout,
    bool? ReversibleEncryption,
    string Operation,
    uint? NativeStatus,
    string? Failure);

internal enum SecpolSamLockoutFlagSupport
{
    Supported,
    Unsupported,
    Unknown,
}
