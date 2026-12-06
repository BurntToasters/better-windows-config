using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Management;
using Bwc.Gpo.SecurityTemplates;
using Microsoft.Win32;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;

namespace Bwc.SecurityPolicy.SecurityOptions;

/// <summary>Reads effective state from the native source captured for each Security Options row.</summary>
internal sealed class SecurityOptionsNativeReader
{
    private const int ErrorMoreData = 234;
    private const int RpcEChangedMode = unchecked((int)0x80010106);
    private const uint ComSdLaunchRestrictions = 2;
    private const uint ComSdAccessRestrictions = 3;
    private const uint SddlRevision1 = 1;
    private const uint OwnerGroupDaclSaclInformation = 0x0000000F;
    private const int FilterNormalAccount = 0x0002;
    private const uint UserAccountDisabled = 0x0002;
    private const uint TimeQForever = uint.MaxValue;
    private const string SmbNamespace = "root/Microsoft/Windows/SMB";
    private const string LegalNoticeTextRegistryKey = "MACHINE/Software/Microsoft/Windows/CurrentVersion/Policies/System/LegalNoticeText";

    public SecurityOptionsEffectiveObservation Read(SecurityOptionsSetting setting, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            return Failed(setting, "WindowsRequired", "Security Options effective values require Windows.");
        }

        try
        {
            return setting.EffectiveSource switch
            {
                "RegistryValue" => ReadRegistry(setting),
                "BuiltinAccountRid500" => ReadBuiltinAccount(setting, 500, cancellationToken),
                "BuiltinAccountRid501" => ReadBuiltinAccount(setting, 501, cancellationToken),
                "SamForceLogoff" => ReadSamForceLogoff(setting),
                "SmbServerConfiguration" => ReadSmbServerConfiguration(setting, cancellationToken),
                "DcomMachineAccessRestriction" => ReadDcomSystemPermissions(setting, ComSdAccessRestrictions, cancellationToken),
                "DcomMachineLaunchRestriction" => ReadDcomSystemPermissions(setting, ComSdLaunchRestrictions, cancellationToken),
                // LSAAnonymousNameLookup is present in the captured System Access list, but its effective
                // source is not established by the native reference. Preserve that uncertainty explicitly.
                "LsaPolicy" => Failed(setting, "EffectiveSourceUnresolved", "The effective LSA source for this setting has not been established."),
                _ => Failed(setting, "UnsupportedEffectiveSource", $"No native reader is defined for '{setting.EffectiveSource}'."),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return Failed(setting, error);
        }
    }

    private static SecurityOptionsEffectiveObservation ReadRegistry(SecurityOptionsSetting setting)
    {
        string path = setting.Key.Replace('\\', '/');
        if (!path.StartsWith("MACHINE/", StringComparison.OrdinalIgnoreCase))
        {
            return Failed(setting, "InvalidRegistryPath", "The captured registry path is outside HKEY_LOCAL_MACHINE.");
        }

        string[] parts = path["MACHINE/".Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return Failed(setting, "InvalidRegistryPath", "The captured registry path has no value name.");
        }

        string subKeyPath = string.Join('\\', parts, 0, parts.Length - 1);
        string valueName = parts[^1];
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default);
        using RegistryKey? key = baseKey.OpenSubKey(subKeyPath, writable: false);
        if (key is null)
        {
            return Unavailable();
        }

        string?[] valueNames = key.GetValueNames().Cast<string?>().ToArray();
        if (!valueNames.Any(name => string.Equals(name, valueName, StringComparison.OrdinalIgnoreCase)))
        {
            return Unavailable();
        }

        RegistryValueKind kind = key.GetValueKind(valueName);
        object? raw = key.GetValue(valueName, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is null)
        {
            return Failed(setting, "RegistryValueUnavailable", "The native registry value returned no data.");
        }

        SecurityPolicyValue? value = DecodeRegistryValue(setting, kind, raw);
        return value is null
            ? Failed(setting, "UnsupportedNativeRegistryValue", $"The native registry value has unsupported kind '{kind}' or data for the captured editor.")
            : Available(value);
    }

    private static SecurityPolicyValue? DecodeRegistryValue(SecurityOptionsSetting setting, RegistryValueKind kind, object raw)
    {
        switch (setting.EditorKind)
        {
            case SecurityOptionsEditorKind.Boolean:
                if (kind == RegistryValueKind.Binary && raw is byte[] { Length: 1 } binary && binary[0] <= 1)
                {
                    return new SecurityPolicyBooleanValue(binary[0] == 1);
                }

                if (TryUnsignedInteger(kind, raw, out ulong boolean) && boolean <= 1)
                {
                    return new SecurityPolicyBooleanValue(boolean == 1);
                }

                return null;
            case SecurityOptionsEditorKind.Integer:
                return TryUnsignedInteger(kind, raw, out ulong integer) && integer <= long.MaxValue
                    ? new SecurityPolicyIntegerValue((long)integer)
                    : null;
            case SecurityOptionsEditorKind.Choice:
                return TryChoiceText(kind, raw, out string? choice)
                    ? new SecurityPolicyEnumValue(choice!)
                    : null;
            case SecurityOptionsEditorKind.Flags:
                return TryUnsignedInteger(kind, raw, out ulong flags) && flags <= uint.MaxValue
                    ? new SecurityPolicyIntegerValue((long)flags)
                    : null;
            case SecurityOptionsEditorKind.Multiline:
                return kind switch
                {
                    RegistryValueKind.MultiString when raw is string[] multilineValues => new SecurityPolicyStringListValue(multilineValues),
                    // Windows stores the effective LegalNoticeText as REG_SZ even though the
                    // local security template encodes that policy as REG_MULTI_SZ.
                    RegistryValueKind.String when raw is string multilineText => new SecurityPolicyStringValue(
                        string.Equals(setting.Key, LegalNoticeTextRegistryKey, StringComparison.OrdinalIgnoreCase)
                            ? multilineText.TrimEnd('\0')
                            : multilineText),
                    _ => null,
                };
            case SecurityOptionsEditorKind.StringList:
                return kind == RegistryValueKind.MultiString && raw is string[] listValues
                    ? new SecurityPolicyStringListValue(listValues)
                    : null;
            case SecurityOptionsEditorKind.PrincipalList:
                return kind == RegistryValueKind.MultiString && raw is string[] principals
                    ? new SecurityPolicyPrincipalListValue(principals.Select(ToPrincipal).ToImmutableArray())
                    : null;
            case SecurityOptionsEditorKind.SecurityDescriptor:
            case SecurityOptionsEditorKind.String:
                return TryText(kind, raw, out string? text)
                    ? new SecurityPolicyStringValue(text!)
                    : null;
            default:
                return null;
        }
    }

    private static SecurityOptionsEffectiveObservation ReadBuiltinAccount(
        SecurityOptionsSetting setting,
        int rid,
        CancellationToken cancellationToken)
    {
        int resume = 0;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            int status = NetUserEnum(null, 20, FilterNormalAccount, out IntPtr buffer, -1,
                out int entriesRead, out _, ref resume);
            SecurityPolicyEffectiveValue? accountValue = null;
            SecurityPolicyException? enumerationError = null;
            int freeStatus = 0;
            try
            {
                if (status is not (0 or ErrorMoreData))
                {
                    enumerationError = Win32Error("NetUserEnum", status);
                }
                else
                {
                    int itemSize = Marshal.SizeOf<UserInfo20>();
                    for (int index = 0; index < entriesRead; index++)
                    {
                        IntPtr item = IntPtr.Add(buffer, checked(index * itemSize));
                        UserInfo20 user = Marshal.PtrToStructure<UserInfo20>(item);
                        if (user.UserId == rid)
                        {
                            SecurityPolicyValue value = setting.EditorKind switch
                            {
                                SecurityOptionsEditorKind.Boolean =>
                                    new SecurityPolicyBooleanValue((user.Flags & UserAccountDisabled) == 0),
                                SecurityOptionsEditorKind.String when user.Name is not null =>
                                    new SecurityPolicyStringValue(user.Name),
                                _ => throw new InvalidOperationException("The builtin account source does not match the captured editor."),
                            };
                            accountValue = SecurityPolicyEffectiveValue.Available(value);
                            break;
                        }
                    }
                }
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    freeStatus = NetApiBufferFree(buffer);
                }
            }

            if (freeStatus != 0)
            {
                return Failed(setting, Win32Error("NetApiBufferFree", freeStatus));
            }

            if (enumerationError is not null)
            {
                return Failed(setting, enumerationError);
            }

            if (accountValue is not null)
            {
                return new SecurityOptionsEffectiveObservation(accountValue);
            }

            if (status == 0)
            {
                break;
            }
        }
        while (true);

        return Failed(setting, "BuiltinAccountNotEnumerated", $"The local SAM did not return builtin account RID {rid}.");
    }

    private static SecurityOptionsEffectiveObservation ReadSamForceLogoff(SecurityOptionsSetting setting)
    {
        int status = NetUserModalsGet(null, 0, out IntPtr buffer);
        if (status != 0)
        {
            return Failed(setting, Win32Error("NetUserModalsGet", status));
        }

        try
        {
            if (buffer == IntPtr.Zero)
            {
                return Failed(setting, "UnexpectedNullBuffer", "NetUserModalsGet succeeded without returning its level 0 data.");
            }

            UserModalsInfo0 info = Marshal.PtrToStructure<UserModalsInfo0>(buffer);
            // Preserve the native interval itself: the policy's configured editor is Boolean, but
            // SAM exposes effective logoff as seconds or TIMEQ_FOREVER.
            return info.ForceLogoff == TimeQForever
                ? Available(new SecurityPolicyIndefiniteDurationValue())
                : Available(new SecurityPolicyDurationValue(TimeSpan.FromSeconds(info.ForceLogoff)));
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                int freeStatus = NetApiBufferFree(buffer);
                if (freeStatus != 0)
                {
                    throw NativeError("NetApiBufferFree", freeStatus);
                }
            }
        }
    }

    private static SecurityOptionsEffectiveObservation ReadSmbServerConfiguration(
        SecurityOptionsSetting setting,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Failed(setting, "WindowsRequired", "The SMB server configuration is only available on Windows.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var smbClass = new ManagementClass(SmbNamespace, "MSFT_SmbServerConfiguration", null);
        using ManagementBaseObject? result = smbClass.InvokeMethod(
            "GetConfiguration",
            null,
            new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(10) });
        cancellationToken.ThrowIfCancellationRequested();
        if (result is null)
        {
            return Failed(setting, "SmbGetConfigurationFailed", "The local SMB GetConfiguration method returned no result.");
        }

        string returnCode = Convert.ToString(result["ReturnValue"], CultureInfo.InvariantCulture) ?? "Unknown";
        if (!uint.TryParse(returnCode, NumberStyles.None, CultureInfo.InvariantCulture, out uint numericReturnCode) || numericReturnCode != 0)
        {
            return Failed(setting, "SmbGetConfigurationFailed", $"The local SMB GetConfiguration method returned {returnCode}.");
        }

        if (result["Output"] is not ManagementBaseObject configuration)
        {
            return Failed(setting, "SmbPropertyUnavailable", "The local SMB GetConfiguration method returned no configuration object.");
        }

        using (configuration)
        {
            return configuration["EnableForcedLogOff"] is bool value
                ? Available(new SecurityPolicyBooleanValue(value))
                : Failed(setting, "SmbPropertyUnavailable", "The local SMB configuration object has no Boolean EnableForcedLogOff value.");
        }
    }

    private static SecurityOptionsEffectiveObservation ReadDcomSystemPermissions(
        SecurityOptionsSetting setting,
        uint permissionType,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Failed(setting, "WindowsRequired", "Machine-wide COM security limits are only available on Windows.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        int initializeResult = CoInitializeEx(0, 0);
        bool initializedByThisCall = initializeResult is 0 or 1;
        if (initializeResult < 0 && initializeResult != RpcEChangedMode)
        {
            return Failed(setting, HResultError("CoInitializeEx", setting.EntryId, initializeResult));
        }

        nint descriptor = 0;
        nint sddlBuffer = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int result = CoGetSystemSecurityPermissions(permissionType, out descriptor);
            if (result < 0)
            {
                return Failed(setting, HResultError("CoGetSystemSecurityPermissions", setting.EntryId, result));
            }

            if (descriptor == 0)
            {
                return Failed(setting, "DcomSecurityDescriptorUnavailable", "COM returned a null machine security descriptor.");
            }

            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(
                    descriptor,
                    SddlRevision1,
                    OwnerGroupDaclSaclInformation,
                    out sddlBuffer,
                    out _))
            {
                int win32Error = Marshal.GetLastWin32Error();
                return Failed(setting, Win32Error("ConvertSecurityDescriptorToStringSecurityDescriptorW", win32Error, setting.EntryId));
            }

            string? sddl = Marshal.PtrToStringUni(sddlBuffer);
            if (string.IsNullOrWhiteSpace(sddl))
            {
                return Failed(setting, "DcomSecurityDescriptorUnavailable", "COM returned an empty machine security descriptor.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Available(new SecurityPolicyStringValue(sddl));
        }
        finally
        {
            if (sddlBuffer != 0)
            {
                _ = LocalFree(sddlBuffer);
            }

            if (descriptor != 0)
            {
                _ = LocalFree(descriptor);
            }

            if (initializedByThisCall)
            {
                CoUninitialize();
            }
        }
    }

    private static SecurityPolicyPrincipal ToPrincipal(string value)
    {
        try
        {
            var sid = new SecurityIdentifier(value);
            string? displayName = null;
            try
            {
                displayName = sid.Translate(typeof(NTAccount)).Value;
            }
            catch (Exception error) when (error is IdentityNotMappedException or SystemException)
            {
                // A SID remains the identity when its account label cannot be resolved.
            }

            return new SecurityPolicyPrincipal(sid.Value) { DisplayName = displayName };
        }
        catch (ArgumentException)
        {
            return new SecurityPolicyPrincipal(string.Empty) { DisplayName = value, UnresolvedName = value };
        }
    }

    private static bool TryUnsignedInteger(RegistryValueKind kind, object value, out ulong result)
    {
        result = 0;
        if (kind == RegistryValueKind.DWord && value is int signed)
        {
            result = unchecked((uint)signed);
            return true;
        }

        if (kind == RegistryValueKind.DWord && value is uint unsigned)
        {
            result = unsigned;
            return true;
        }

        if (kind == RegistryValueKind.String && value is string text)
        {
            return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        }

        return false;
    }

    private static bool TryChoiceText(RegistryValueKind kind, object value, out string? result)
    {
        result = kind switch
        {
            RegistryValueKind.DWord when value is int signed => unchecked((uint)signed).ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.DWord when value is uint unsigned => unsigned.ToString(CultureInfo.InvariantCulture),
            RegistryValueKind.String when value is string text => text,
            _ => null,
        };
        return result is not null;
    }

    private static bool TryText(RegistryValueKind kind, object value, out string? result)
    {
        result = kind is RegistryValueKind.String or RegistryValueKind.ExpandString && value is string text
            ? text
            : null;
        return result is not null;
    }

    private static SecurityOptionsEffectiveObservation Available(SecurityPolicyValue value) =>
        new(SecurityPolicyEffectiveValue.Available(value));

    private static SecurityOptionsEffectiveObservation Unavailable() =>
        new(SecurityPolicyEffectiveValue.Unknown);

    private static SecurityOptionsEffectiveObservation Failed(SecurityOptionsSetting setting, string code, string message) =>
        Failed(setting, Error("ReadEffective", setting.EntryId, code, message));

    private static SecurityOptionsEffectiveObservation Failed(SecurityOptionsSetting setting, SecurityPolicyException error)
    {
        SecurityPolicyException wrapped = new(
            error.Family,
            error.Operation,
            setting.EntryId,
            error.NativeErrorCode,
            error.Message,
            error.InnerException);
        SecurityPolicyEffectiveValue value = IsAccessDenied(wrapped)
            ? SecurityPolicyEffectiveValue.Denied
            : SecurityPolicyEffectiveValue.Unknown;
        return new(value, wrapped);
    }

    private static bool IsAccessDenied(SecurityPolicyException error) =>
        error.NativeErrorCode?.Code is "5" or "AccessDenied" or "0x80041003" or "0x80070005";

    private static SecurityOptionsEffectiveObservation Failed(SecurityOptionsSetting setting, Exception error)
    {
        SecurityPolicyException wrapped = error switch
        {
            SecurityPolicyException policyError => policyError,
            UnauthorizedAccessException or SecurityException => Error(
                "ReadEffective", setting.EntryId, "5", "The native effective-value source denied access.", error),
            System.ComponentModel.Win32Exception win32 => Win32Error("ReadEffective", win32.NativeErrorCode, setting.EntryId, error),
            CimException cim => new SecurityPolicyException(
                SecurityPolicyFamily.SecurityOptions,
                "ReadSmbServerConfiguration",
                setting.EntryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.HResult, "0x" + cim.HResult.ToString("X8", CultureInfo.InvariantCulture)),
                "The local SMB server configuration query failed.",
                cim),
            ManagementException management => new SecurityPolicyException(
                SecurityPolicyFamily.SecurityOptions,
                "ReadSmbServerConfiguration",
                setting.EntryId,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.HResult, "0x" + unchecked((uint)management.ErrorCode).ToString("X8", CultureInfo.InvariantCulture)),
                "The local SMB server configuration query failed.",
                management),
            _ => Error("ReadEffective", setting.EntryId, error.GetType().Name, "The native effective-value source failed.", error),
        };
        return Failed(setting, wrapped);
    }

    private static SecurityPolicyException Win32Error(string operation, int code, string? entryId = null, Exception? inner = null) =>
        new(
            SecurityPolicyFamily.SecurityOptions,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, code.ToString(CultureInfo.InvariantCulture)),
            $"{operation} failed with Win32 code {code}.",
            inner);

    private static SecurityPolicyException HResultError(string operation, string entryId, int result) =>
        new(
            SecurityPolicyFamily.SecurityOptions,
            operation,
            entryId,
            new SecurityPolicyNativeErrorCode(
                SecurityPolicyNativeErrorKind.HResult,
                "0x" + unchecked((uint)result).ToString("X8", CultureInfo.InvariantCulture)),
            $"{operation} failed with HRESULT 0x{unchecked((uint)result).ToString("X8", CultureInfo.InvariantCulture)}.");

    private static SecurityPolicyException NativeError(string operation, int code) => Win32Error(operation, code);

    private static SecurityPolicyException Error(string operation, string? entryId, string code, string message, Exception? inner = null) =>
        new(
            SecurityPolicyFamily.SecurityOptions,
            operation,
            entryId,
            code == "5"
                ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, code)
                : new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            message,
            inner);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo20
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Name;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? FullName;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string? Comment;

        public uint Flags;

        public uint UserId;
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

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserEnum(
        string? serverName,
        int level,
        int filter,
        out IntPtr buffer,
        int preferredMaximumLength,
        out int entriesRead,
        out int totalEntries,
        ref int resumeHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint coInit);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoGetSystemSecurityPermissions(uint comSDType, out nint securityDescriptor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", EntryPoint = "ConvertSecurityDescriptorToStringSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(
        nint securityDescriptor,
        uint stringSDRevision,
        uint securityInformation,
        out nint stringSecurityDescriptor,
        out uint stringSecurityDescriptorLength);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint memory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("Netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserModalsGet(string? serverName, int level, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("Netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
