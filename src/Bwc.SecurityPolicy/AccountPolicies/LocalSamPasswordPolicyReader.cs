using System.Globalization;
using System.Runtime.InteropServices;

namespace Bwc.SecurityPolicy.AccountPolicies;

/// <summary>Reads the local account domain's password-property flags without opening write access.</summary>
internal static class LocalSamPasswordPolicyReader
{
    private const uint ServerConnectAndLookupDomain = 0x00000021;
    private const uint DomainReadPasswordParameters = 0x00000001;
    private const int DomainPasswordInformationClass = 1;

    public static uint ReadPasswordProperties(CancellationToken cancellationToken)
    {
        IntPtr modalsBuffer = IntPtr.Zero;
        IntPtr serverHandle = IntPtr.Zero;
        IntPtr domainHandle = IntPtr.Zero;
        IntPtr informationBuffer = IntPtr.Zero;
        uint? passwordProperties = null;
        SecurityPolicyException? failure = null;
        var cleanupErrors = new List<SecurityPolicyException>();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateNativeLayouts();

            uint netStatus = NetUserModalsGet(null, 2, out modalsBuffer);
            if (netStatus != 0)
            {
                throw Win32Failure(
                    "NetUserModalsGet(level 2)",
                    netStatus,
                    "The local account-domain SID could not be read.");
            }

            if (modalsBuffer == IntPtr.Zero)
            {
                throw ProviderFailure(
                    "NetUserModalsGet(level 2)",
                    "UnexpectedNullBuffer",
                    "The local account-domain SID query succeeded without a result buffer.");
            }

            UserModalsInfo2 modals = Marshal.PtrToStructure<UserModalsInfo2>(modalsBuffer);
            if (modals.DomainId == IntPtr.Zero || !IsValidSid(modals.DomainId))
            {
                throw ProviderFailure(
                    "NetUserModalsGet(level 2)",
                    "InvalidLocalAccountDomainSid",
                    "The local account-domain SID is missing or invalid.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            uint samStatus = SamConnect(
                IntPtr.Zero,
                out serverHandle,
                ServerConnectAndLookupDomain,
                IntPtr.Zero);
            if (samStatus != 0)
            {
                throw SamFailure("SamConnect(local)", samStatus);
            }

            if (serverHandle == IntPtr.Zero)
            {
                throw ProviderFailure("SamConnect(local)", "UnexpectedNullHandle", "SamConnect succeeded without a server handle.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            // DomainId is owned by modalsBuffer, so keep that NetAPI allocation alive until SamOpenDomain returns.
            samStatus = SamOpenDomain(
                serverHandle,
                DomainReadPasswordParameters,
                modals.DomainId,
                out domainHandle);
            if (samStatus != 0)
            {
                throw SamFailure("SamOpenDomain(local account)", samStatus);
            }

            if (domainHandle == IntPtr.Zero)
            {
                throw ProviderFailure("SamOpenDomain(local account)", "UnexpectedNullHandle", "SamOpenDomain succeeded without a domain handle.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            samStatus = SamQueryInformationDomain(
                domainHandle,
                DomainPasswordInformationClass,
                out informationBuffer);
            if (samStatus != 0)
            {
                throw SamFailure("SamQueryInformationDomain(DomainPasswordInformation)", samStatus);
            }

            if (informationBuffer == IntPtr.Zero)
            {
                throw ProviderFailure(
                    "SamQueryInformationDomain(DomainPasswordInformation)",
                    "UnexpectedNullBuffer",
                    "The SAM password-information query succeeded without a result buffer.");
            }

            DomainPasswordInformation information = Marshal.PtrToStructure<DomainPasswordInformation>(informationBuffer);
            passwordProperties = information.PasswordProperties;
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SecurityPolicyException error)
        {
            failure = error;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            failure = ProviderFailure(
                "ReadLocalSamPasswordPolicy",
                error.GetType().Name,
                "The local SAM password-policy query failed.",
                error);
        }
        finally
        {
            if (informationBuffer != IntPtr.Zero)
            {
                RecordCleanupError(cleanupErrors, "SamFreeMemory(DomainPasswordInformation)", () => SamFreeMemory(informationBuffer), isNtStatus: true);
            }

            if (domainHandle != IntPtr.Zero)
            {
                RecordCleanupError(cleanupErrors, "SamCloseHandle(local domain)", () => SamCloseHandle(domainHandle), isNtStatus: true);
            }

            if (serverHandle != IntPtr.Zero)
            {
                RecordCleanupError(cleanupErrors, "SamCloseHandle(local server)", () => SamCloseHandle(serverHandle), isNtStatus: true);
            }

            if (modalsBuffer != IntPtr.Zero)
            {
                RecordCleanupError(cleanupErrors, "NetApiBufferFree(USER_MODALS_INFO_2)", () => NetApiBufferFree(modalsBuffer), isNtStatus: false);
            }
        }

        if (failure is not null || cleanupErrors.Count > 0)
        {
            throw CombineFailure(failure, cleanupErrors);
        }

        return passwordProperties ?? throw ProviderFailure(
            "SamQueryInformationDomain(DomainPasswordInformation)",
            "MissingPasswordProperties",
            "The local SAM query completed without password-property flags.");
    }

    private static void ValidateNativeLayouts()
    {
        bool modalsLayoutIsValid = Marshal.SizeOf<UserModalsInfo2>() == IntPtr.Size * 2 &&
            Marshal.OffsetOf<UserModalsInfo2>(nameof(UserModalsInfo2.DomainId)).ToInt32() == IntPtr.Size;
        bool passwordLayoutIsValid = Marshal.SizeOf<DomainPasswordInformation>() == 24 &&
            Marshal.OffsetOf<DomainPasswordInformation>(nameof(DomainPasswordInformation.PasswordProperties)).ToInt32() == 4 &&
            Marshal.OffsetOf<DomainPasswordInformation>(nameof(DomainPasswordInformation.MaxPasswordAge)).ToInt32() == 8 &&
            Marshal.OffsetOf<DomainPasswordInformation>(nameof(DomainPasswordInformation.MinPasswordAge)).ToInt32() == 16;

        if (!modalsLayoutIsValid || !passwordLayoutIsValid)
        {
            throw ProviderFailure(
                "ValidateLocalSamPasswordPolicyLayout",
                "UnexpectedNativeLayout",
                "The local SAM password-policy structures do not match their documented native layouts.");
        }
    }

    private static void RecordCleanupError(
        List<SecurityPolicyException> errors,
        string operation,
        Func<uint> cleanup,
        bool isNtStatus)
    {
        try
        {
            uint status = cleanup();
            if (status != 0)
            {
                errors.Add(isNtStatus
                    ? SamFailure(operation, status)
                    : Win32Failure(operation, status, "Releasing the local SAM query resources failed."));
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            errors.Add(ProviderFailure(
                operation,
                error.GetType().Name,
                "Releasing a local SAM query resource failed.",
                error));
        }
    }

    private static SecurityPolicyException CombineFailure(
        SecurityPolicyException? failure,
        List<SecurityPolicyException> cleanupErrors)
    {
        if (failure is not null && cleanupErrors.Count == 0)
        {
            return failure;
        }

        if (failure is null && cleanupErrors.Count == 1)
        {
            return cleanupErrors[0];
        }

        var errors = new List<Exception>();
        if (failure is not null)
        {
            errors.Add(failure);
        }

        errors.AddRange(cleanupErrors);
        SecurityPolicyException primary = failure ?? cleanupErrors[0];
        return new SecurityPolicyException(
            SecurityPolicyFamily.AccountPassword,
            primary.Operation,
            primary.EntryId,
            primary.NativeErrorCode,
            failure is null
                ? "One or more local SAM password-policy resources could not be released."
                : "The local SAM password-policy query failed, and one or more native resources could not be released.",
            new AggregateException(errors));
    }

    private static SecurityPolicyException SamFailure(string operation, uint status)
    {
        string code = "NTSTATUS:0x" + status.ToString("X8", CultureInfo.InvariantCulture);
        return new SecurityPolicyException(
            SecurityPolicyFamily.AccountPassword,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            $"{operation} failed with {code}.");
    }

    private static SecurityPolicyException Win32Failure(string operation, uint status, string message) =>
        new(
            SecurityPolicyFamily.AccountPassword,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, status.ToString(CultureInfo.InvariantCulture)),
            $"{message} Win32 code {status}.");

    private static SecurityPolicyException ProviderFailure(
        string operation,
        string code,
        string message,
        Exception? inner = null) =>
        new(
            SecurityPolicyFamily.AccountPassword,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            message,
            inner);

    [StructLayout(LayoutKind.Sequential)]
    private struct UserModalsInfo2
    {
        public IntPtr DomainName;
        public IntPtr DomainId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DomainPasswordInformation
    {
        public ushort MinPasswordLength;
        public ushort PasswordHistoryLength;
        public uint PasswordProperties;
        public long MaxPasswordAge;
        public long MinPasswordAge;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint NetUserModalsGet(string? serverName, uint level, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern uint NetApiBufferFree(IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsValidSid(IntPtr sid);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamConnect(IntPtr serverName, out IntPtr serverHandle, uint desiredAccess, IntPtr objectAttributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("samlib.dll", ExactSpelling = true)]
    private static extern uint SamOpenDomain(IntPtr serverHandle, uint desiredAccess, IntPtr domainSid, out IntPtr domainHandle);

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
