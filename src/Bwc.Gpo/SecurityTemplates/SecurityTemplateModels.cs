using System.Collections.Immutable;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace Bwc.Gpo.SecurityTemplates;

/// <summary>The only GptTmpl sections exposed for scoped edits.</summary>
public enum SecurityTemplateSection
{
    SystemAccess,
    EventAudit,
    PrivilegeRights,
    RegistryValues,
}

/// <summary>A key selected from the captured, closed security-template catalog.</summary>
public sealed class SecurityTemplateSettingKey
{
    private static readonly ImmutableArray<string> SystemAccessKeys =
    [
        "MinimumPasswordAge", "MaximumPasswordAge", "MinimumPasswordLength", "PasswordComplexity",
        "PasswordHistorySize", "LockoutBadCount", "ResetLockoutCount", "LockoutDuration",
        "AllowAdministratorLockout", "RequireLogonToChangePassword", "ForceLogoffWhenHourExpire",
        "NewAdministratorName", "NewGuestName", "ClearTextPassword", "LSAAnonymousNameLookup",
        "EnableAdminAccount", "EnableGuestAccount",
    ];

    private static readonly ImmutableArray<string> EventAuditKeys =
    [
        "AuditSystemEvents", "AuditLogonEvents", "AuditObjectAccess", "AuditPrivilegeUse",
        "AuditPolicyChange", "AuditAccountManage", "AuditProcessTracking", "AuditDSAccess",
        "AuditAccountLogon",
    ];

    private static readonly ImmutableArray<string> PrivilegeRightKeys =
    [
        "SeTrustedCredManAccessPrivilege", "SeTcbPrivilege", "SeMachineAccountPrivilege", "SeIncreaseQuotaPrivilege",
        "SeBackupPrivilege", "SeChangeNotifyPrivilege", "SeSystemtimePrivilege", "SeTimeZonePrivilege",
        "SeCreatePagefilePrivilege", "SeCreateTokenPrivilege", "SeCreateGlobalPrivilege", "SeCreatePermanentPrivilege",
        "SeCreateSymbolicLinkPrivilege", "SeDebugPrivilege", "SeEnableDelegationPrivilege", "SeRemoteShutdownPrivilege",
        "SeAuditPrivilege", "SeImpersonatePrivilege", "SeIncreaseWorkingSetPrivilege", "SeIncreaseBasePriorityPrivilege",
        "SeLoadDriverPrivilege", "SeLockMemoryPrivilege", "SeSecurityPrivilege", "SeRelabelPrivilege",
        "SeSystemEnvironmentPrivilege", "SeDelegateSessionUserImpersonatePrivilege", "SeManageVolumePrivilege",
        "SeProfileSingleProcessPrivilege", "SeSystemProfilePrivilege", "SeUndockPrivilege", "SeAssignPrimaryTokenPrivilege",
        "SeRestorePrivilege", "SeShutdownPrivilege", "SeSyncAgentPrivilege", "SeTakeOwnershipPrivilege",
        "SeNetworkLogonRight", "SeInteractiveLogonRight", "SeRemoteInteractiveLogonRight", "SeDenyNetworkLogonRight",
        "SeDenyBatchLogonRight", "SeDenyServiceLogonRight", "SeDenyInteractiveLogonRight", "SeDenyRemoteInteractiveLogonRight",
        "SeBatchLogonRight", "SeServiceLogonRight",
    ];

    private static readonly ImmutableDictionary<string, SecurityTemplateRegistryValueKind> RegistryValueKeys =
        CreateRegistryValueKeys();

    private static readonly ImmutableArray<SecurityTemplateSettingKey> Catalog = CreateCatalog();
    private static readonly ImmutableDictionary<string, SecurityTemplateSettingKey> ById =
        Catalog.ToImmutableDictionary(key => key.EntryId, StringComparer.OrdinalIgnoreCase);

    private SecurityTemplateSettingKey(SecurityTemplateSection section, string nativeName, SecurityTemplateRegistryValueKind? registryKind = null)
    {
        Section = section;
        NativeName = nativeName;
        RegistryKind = registryKind;
        EntryId = section switch
        {
            SecurityTemplateSection.SystemAccess => $"system-access:{nativeName}",
            SecurityTemplateSection.EventAudit => $"event-audit:{nativeName}",
            SecurityTemplateSection.PrivilegeRights => $"privilege-rights:{nativeName}",
            SecurityTemplateSection.RegistryValues => $"registry-values:{nativeName}",
            _ => throw new ArgumentOutOfRangeException(nameof(section)),
        };
    }

    /// <summary>The native section.</summary>
    public SecurityTemplateSection Section { get; }

    /// <summary>The native key or fully-qualified Registry Values name.</summary>
    public string NativeName { get; }

    /// <summary>The stable, machine-facing identifier.</summary>
    public string EntryId { get; }

    /// <summary>The captured registry value kind for a Registry Values key.</summary>
    public SecurityTemplateRegistryValueKind? RegistryKind { get; }

    /// <summary>The closed set of captured setting keys, including registered keys with no template override.</summary>
    public static ImmutableArray<SecurityTemplateSettingKey> SupportedSettings => Catalog;

    /// <summary>Creates a key for one of the captured System Access names.</summary>
    public static SecurityTemplateSettingKey SystemAccess(string key) => Resolve(SecurityTemplateSection.SystemAccess, key);

    /// <summary>Creates a key for one of the captured Event Audit names.</summary>
    public static SecurityTemplateSettingKey EventAudit(string key) => Resolve(SecurityTemplateSection.EventAudit, key);

    /// <summary>Creates a key for one of the supported Privilege Rights names.</summary>
    public static SecurityTemplateSettingKey PrivilegeRight(string key) => Resolve(SecurityTemplateSection.PrivilegeRights, key);

    /// <summary>Creates a key for one of the captured Registry Values names.</summary>
    public static SecurityTemplateSettingKey RegistryValue(string nativeName) => Resolve(SecurityTemplateSection.RegistryValues, nativeName);

    internal static ImmutableArray<SecurityTemplateSettingKey> All => Catalog;

    internal static bool TryResolve(SecurityTemplateSection section, string nativeName, out SecurityTemplateSettingKey key)
    {
        var match = Catalog.FirstOrDefault(candidate =>
            candidate.Section == section && string.Equals(candidate.NativeName, nativeName, StringComparison.OrdinalIgnoreCase));
        key = match!;
        return match is not null;
    }

    internal static bool TryResolveEntryId(string entryId, out SecurityTemplateSettingKey key) => ById.TryGetValue(entryId, out key!);

    private static SecurityTemplateSettingKey Resolve(SecurityTemplateSection section, string nativeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeName);
        if (TryResolve(section, nativeName, out var key))
        {
            return key;
        }

        throw new ArgumentOutOfRangeException(nameof(nativeName), "The setting is outside the captured security-template catalog.");
    }

    private static ImmutableArray<SecurityTemplateSettingKey> CreateCatalog()
    {
        var keys = ImmutableArray.CreateBuilder<SecurityTemplateSettingKey>();
        keys.AddRange(SystemAccessKeys.Select(key => new SecurityTemplateSettingKey(SecurityTemplateSection.SystemAccess, key)));
        keys.AddRange(EventAuditKeys.Select(key => new SecurityTemplateSettingKey(SecurityTemplateSection.EventAudit, key)));
        keys.AddRange(PrivilegeRightKeys.Select(key => new SecurityTemplateSettingKey(SecurityTemplateSection.PrivilegeRights, key)));
        keys.AddRange(RegistryValueKeys
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new SecurityTemplateSettingKey(SecurityTemplateSection.RegistryValues, pair.Key, pair.Value)));
        return keys.ToImmutable();
    }

    private static ImmutableDictionary<string, SecurityTemplateRegistryValueKind> CreateRegistryValueKeys()
    {
        const string captured = """
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Setup\RecoveryConsole\SecurityLevel|Dword
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Setup\RecoveryConsole\SetCommand|Dword
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\AllocateCDRoms|String
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\AllocateDASD|String
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\AllocateFloppies|String
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\CachedLogonsCount|String
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\ForceUnlockLogon|Dword
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\PasswordExpiryWarning|Dword
MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\ScRemoveOption|String
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\ConsentPromptBehaviorAdmin|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\ConsentPromptBehaviorEnhancedAdmin|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\ConsentPromptBehaviorUser|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\DisableCAD|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\DontDisplayLastUserName|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\DontDisplayLockedUserId|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\DontDisplayUserName|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableFullTokenForRemoteAuth|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableInstallerDetection|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableLUA|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableSecureUIAPaths|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableUIADesktopToggle|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\EnableVirtualization|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\FilterAdministratorToken|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\InactivityTimeoutSecs|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\Kerberos\Parameters\SupportedEncryptionTypes|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeCaption|String
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeText|MultiString
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\MaxDevicePasswordFailedAttempts|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\NoConnectedUser|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\PromptOnSecureDesktop|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\RemoteAdminAllowList|MultiString
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\ScForceOption|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\ShutdownWithoutLogon|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\TypeOfAdminApprovalMode|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\UndockWithoutLogon|Dword
MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\ValidateAdminCodeSignatures|Dword
MACHINE\Software\Policies\Microsoft\Cryptography\ForceKeyProtection|Dword
MACHINE\Software\Policies\Microsoft\Windows NT\DCOM\MachineAccessRestriction|String
MACHINE\Software\Policies\Microsoft\Windows NT\DCOM\MachineLaunchRestriction|String
MACHINE\Software\Policies\Microsoft\Windows\Safer\CodeIdentifiers\AuthenticodeEnabled|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\AuditBaseObjects|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\CrashOnAuditFail|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\DisableDomainCreds|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\EveryoneIncludesAnonymous|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\FIPSAlgorithmPolicy\Enabled|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\ForceGuest|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\FullPrivilegeAuditing|Binary
MACHINE\System\CurrentControlSet\Control\Lsa\LimitBlankPasswordUse|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\LmCompatibilityLevel|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\allownullsessionfallback|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\AuditReceivingNTLMTraffic|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\ClientAllowedNTLMServers|MultiString
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\NTLMMinClientSec|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\NTLMMinServerSec|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\RestrictReceivingNTLMTraffic|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\RestrictSendingNTLMTraffic|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\NoLMHash|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\pku2u\AllowOnlineID|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\RestrictAnonymous|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\RestrictAnonymousSAM|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\RestrictRemoteSAM|String
MACHINE\System\CurrentControlSet\Control\Lsa\SCENoApplyLegacyAuditPolicy|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\SubmitControl|Dword
MACHINE\System\CurrentControlSet\Control\Lsa\UseMachineId|Dword
MACHINE\System\CurrentControlSet\Control\Print\Providers\LanMan Print Services\Servers\AddPrinterDrivers|Dword
MACHINE\System\CurrentControlSet\Control\SAM\ComputerAccountReuseAllowList|String
MACHINE\System\CurrentControlSet\Control\SAM\RefuseDefaultMachinePwd|Dword
MACHINE\System\CurrentControlSet\Control\SecurePipeServers\Winreg\AllowedExactPaths\Machine|MultiString
MACHINE\System\CurrentControlSet\Control\SecurePipeServers\Winreg\AllowedPaths\Machine|MultiString
MACHINE\System\CurrentControlSet\Control\Session Manager\Kernel\ObCaseInsensitive|Dword
MACHINE\System\CurrentControlSet\Control\Session Manager\Memory Management\ClearPageFileAtShutdown|Dword
MACHINE\System\CurrentControlSet\Control\Session Manager\ProtectionMode|Dword
MACHINE\System\CurrentControlSet\Control\Session Manager\SubSystems\optional|MultiString
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\AutoDisconnect|Dword
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\EnableForcedLogOff|Dword
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\EnableS4U2SelfForClaims|Dword
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\EnableSecuritySignature|Dword
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\NullSessionPipes|MultiString
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\NullSessionShares|MultiString
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\RequireSecuritySignature|Dword
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\RestrictNullSessAccess|Dword
MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\SmbServerNameHardeningLevel|Dword
MACHINE\System\CurrentControlSet\Services\LanmanWorkstation\Parameters\EnablePlainTextPassword|Dword
MACHINE\System\CurrentControlSet\Services\LanmanWorkstation\Parameters\EnableSecuritySignature|Dword
MACHINE\System\CurrentControlSet\Services\LanmanWorkstation\Parameters\RequireSecuritySignature|Dword
MACHINE\System\CurrentControlSet\Services\LDAP\LDAPClientConfidentiality|Dword
MACHINE\System\CurrentControlSet\Services\LDAP\LDAPClientIntegrity|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\AuditNTLMInDomain|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\DCAllowedNTLMServers|MultiString
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\DisablePasswordChange|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\MaximumPasswordAge|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\RefusePasswordChange|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\RequireSignOrSeal|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\RequireStrongKey|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\RestrictNTLMInDomain|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\SealSecureChannel|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\SignSecureChannel|Dword
MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\VulnerableChannelAllowList|String
MACHINE\System\CurrentControlSet\Services\NTDS\Parameters\LdapEnforceChannelBinding|Dword
MACHINE\System\CurrentControlSet\Services\NTDS\Parameters\LDAPServerEnforceIntegrity|Dword
MACHINE\System\CurrentControlSet\Services\NTDS\Parameters\LDAPServerIntegrity|Dword
MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits|Dword
MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit|Dword
""";
        var builder = ImmutableDictionary.CreateBuilder<string, SecurityTemplateRegistryValueKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in captured.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.LastIndexOf('|');
            var key = line[..separator];
            var kind = line[(separator + 1)..] switch
            {
                "String" => SecurityTemplateRegistryValueKind.String,
                "Binary" => SecurityTemplateRegistryValueKind.Binary,
                "Dword" => SecurityTemplateRegistryValueKind.Dword,
                "MultiString" => SecurityTemplateRegistryValueKind.MultiString,
                _ => throw new InvalidOperationException("The captured registry-value catalog has an unsupported type."),
            };
            builder.Add(key, kind);
        }

        return builder.ToImmutable();
    }
}

/// <summary>Typed setting values accepted by the security-template editor.</summary>
public abstract record SecurityTemplateValue;

/// <summary>A nonnegative decimal value in System Access or Event Audit.</summary>
public sealed record SecurityTemplateIntegerValue(ulong Value) : SecurityTemplateValue;

/// <summary>A quoted text value in a supported System Access setting.</summary>
public sealed record SecurityTemplateStringValue(string Value) : SecurityTemplateValue;

/// <summary>The "never" value (<c>-1</c>) of MaximumPasswordAge or LockoutDuration. Any other key refuses it.</summary>
public sealed record SecurityTemplateForeverValue : SecurityTemplateValue;

/// <summary>A typed user-right principal. SIDs and unresolved native names are kept distinct.</summary>
public sealed record SecurityTemplatePrincipal
{
    private static readonly Regex PrincipalName = new(
        "^[A-Za-z0-9 !#$%&'()\\-@^_`{}~]{1,20}$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private SecurityTemplatePrincipal(SecurityTemplatePrincipalKind kind, string value)
    {
        Kind = kind;
        Value = value;
    }

    /// <summary>The native representation kind.</summary>
    public SecurityTemplatePrincipalKind Kind { get; }

    /// <summary>The exact SID or unresolved account name without the SecEdit '*' SID marker.</summary>
    public string Value { get; }

    /// <summary>Creates a validated SID principal.</summary>
    public static SecurityTemplatePrincipal Sid(string sid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        try
        {
            _ = new SecurityIdentifier(sid);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException("The security identifier is not valid.", nameof(sid), error);
        }

        return new SecurityTemplatePrincipal(SecurityTemplatePrincipalKind.Sid, sid);
    }

    /// <summary>Creates an unresolved principal name using the MS-GPSB principal-name character set.</summary>
    public static SecurityTemplatePrincipal UnresolvedName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!PrincipalName.IsMatch(name))
        {
            throw new ArgumentException("The principal name is outside the supported MS-GPSB character set.", nameof(name));
        }

        return new SecurityTemplatePrincipal(SecurityTemplatePrincipalKind.Name, name);
    }
}

/// <summary>The kind of a security-template principal.</summary>
public enum SecurityTemplatePrincipalKind
{
    Sid,
    Name,
}

/// <summary>An ordered privilege assignment, including a defined empty assignment.</summary>
public sealed record SecurityTemplatePrincipalListValue : SecurityTemplateValue
{
    /// <summary>Creates the ordered principal list.</summary>
    public SecurityTemplatePrincipalListValue(IEnumerable<SecurityTemplatePrincipal> principals)
    {
        ArgumentNullException.ThrowIfNull(principals);
        Principals = principals.ToImmutableArray();
        if (Principals.IsDefault || Principals.Any(principal => principal is null))
        {
            throw new ArgumentException("A privilege assignment cannot contain null principals.", nameof(principals));
        }
    }

    /// <summary>The exact principal order.</summary>
    public ImmutableArray<SecurityTemplatePrincipal> Principals { get; }
}

/// <summary>Registry data types supported by the captured Registry Values catalog.</summary>
public enum SecurityTemplateRegistryValueKind : ushort
{
    String = 1,
    ExpandString = 2,
    Binary = 3,
    Dword = 4,
    MultiString = 7,
}

/// <summary>A typed Registry Values payload. Only the matching data property is populated.</summary>
public sealed record SecurityTemplateRegistryValue : SecurityTemplateValue
{
    private SecurityTemplateRegistryValue(
        SecurityTemplateRegistryValueKind kind,
        string? text,
        uint? dword,
        ImmutableArray<byte> binary,
        ImmutableArray<string> multiString)
    {
        Kind = kind;
        Text = text;
        DwordValue = dword;
        BinaryValue = binary;
        MultiStringValue = multiString;
    }

    /// <summary>The SecEdit registry kind.</summary>
    public SecurityTemplateRegistryValueKind Kind { get; }

    /// <summary>String or expand-string data.</summary>
    public string? Text { get; }

    /// <summary>DWORD data.</summary>
    public uint? DwordValue { get; }

    /// <summary>Binary data.</summary>
    public ImmutableArray<byte> BinaryValue { get; }

    /// <summary>Ordered multi-string data.</summary>
    public ImmutableArray<string> MultiStringValue { get; }

    /// <summary>Creates REG_SZ data.</summary>
    public static SecurityTemplateRegistryValue String(string value) => CreateText(SecurityTemplateRegistryValueKind.String, value);

    /// <summary>Creates REG_EXPAND_SZ data.</summary>
    public static SecurityTemplateRegistryValue ExpandString(string value) => CreateText(SecurityTemplateRegistryValueKind.ExpandString, value);

    /// <summary>Creates REG_DWORD data.</summary>
    public static SecurityTemplateRegistryValue Dword(uint value) =>
        new(SecurityTemplateRegistryValueKind.Dword, null, value, ImmutableArray<byte>.Empty, ImmutableArray<string>.Empty);

    /// <summary>Creates REG_BINARY data.</summary>
    public static SecurityTemplateRegistryValue Binary(IEnumerable<byte> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(SecurityTemplateRegistryValueKind.Binary, null, null, value.ToImmutableArray(), ImmutableArray<string>.Empty);
    }

    /// <summary>Creates ordered REG_MULTI_SZ data.</summary>
    public static SecurityTemplateRegistryValue MultiString(IEnumerable<string> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var items = value.ToImmutableArray();
        if (items.Any(item => item is null))
        {
            throw new ArgumentException("A multi-string cannot contain null items.", nameof(value));
        }

        return new(SecurityTemplateRegistryValueKind.MultiString, null, null, ImmutableArray<byte>.Empty, items);
    }

    private static SecurityTemplateRegistryValue CreateText(SecurityTemplateRegistryValueKind kind, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(kind, value, null, ImmutableArray<byte>.Empty, ImmutableArray<string>.Empty);
    }
}

/// <summary>An override value is present only when the native template contains its key.</summary>
public sealed class SecurityTemplateEntry
{
    internal SecurityTemplateEntry(
        SecurityTemplateSettingKey key,
        SecurityTemplateReadStatus readStatus,
        bool overridePresent,
        SecurityTemplateValue? value,
        Exception? error)
    {
        Key = key;
        ReadStatus = readStatus;
        OverridePresent = overridePresent;
        Value = value;
        Error = error;
    }

    /// <summary>The catalog key.</summary>
    public SecurityTemplateSettingKey Key { get; }

    /// <summary>The result for this one setting.</summary>
    public SecurityTemplateReadStatus ReadStatus { get; }

    /// <summary>Whether the template contains an explicit override, including an explicit zero.</summary>
    public bool OverridePresent { get; }

    /// <summary>The parsed typed override, or null when absent or unreadable.</summary>
    public SecurityTemplateValue? Value { get; }

    /// <summary>The native read/decode failure for this entry, when any.</summary>
    public Exception? Error { get; }
}

/// <summary>Per-entry read outcome.</summary>
public enum SecurityTemplateReadStatus
{
    Read,
    Unsupported,
    Failed,
}

/// <summary>One read-only snapshot of the template and its version file.</summary>
public sealed class SecurityTemplateSnapshot
{
    private readonly ImmutableDictionary<string, SecurityTemplateEntry> _byId;

    internal SecurityTemplateSnapshot(
        string revision,
        bool templateExists,
        ImmutableArray<SecurityTemplateEntry> entries,
        Exception? templateError,
        Exception? gptIniError)
    {
        Revision = revision;
        TemplateExists = templateExists;
        Entries = entries;
        TemplateError = templateError;
        GptIniError = gptIniError;
        _byId = entries.ToImmutableDictionary(entry => entry.Key.EntryId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The hash of template/gpt presence and bytes used for stale detection.</summary>
    public string Revision { get; }

    /// <summary>Whether the Machine-side template exists.</summary>
    public bool TemplateExists { get; }

    /// <summary>The captured supported settings.</summary>
    public ImmutableArray<SecurityTemplateEntry> Entries { get; }

    /// <summary>Failure opening or parsing the template file.</summary>
    public Exception? TemplateError { get; }

    /// <summary>Failure opening or parsing gpt.ini, required before editing.</summary>
    public Exception? GptIniError { get; }

    /// <summary>Gets one catalog entry.</summary>
    public SecurityTemplateEntry Get(SecurityTemplateSettingKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _byId[key.EntryId];
    }

    /// <summary>Gets one entry by its stable identifier.</summary>
    public SecurityTemplateEntry Get(string entryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        return _byId[entryId];
    }
}

/// <summary>A whole, explicit set of security-template edits from one revision.</summary>
public sealed class SecurityTemplateChangeSet
{
    /// <summary>Creates a change set.</summary>
    public SecurityTemplateChangeSet(string expectedRevision, IEnumerable<SecurityTemplateChange> changes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRevision);
        ArgumentNullException.ThrowIfNull(changes);
        ExpectedRevision = expectedRevision;
        Changes = changes.ToImmutableArray();
        if (Changes.Any(change => change is null))
        {
            throw new ArgumentException("A security-template change set cannot contain null edits.", nameof(changes));
        }
    }

    /// <summary>The snapshot revision from which the user edited.</summary>
    public string ExpectedRevision { get; }

    /// <summary>The explicit setting edits.</summary>
    public ImmutableArray<SecurityTemplateChange> Changes { get; }
}

/// <summary>One explicit setting edit.</summary>
public abstract record SecurityTemplateChange(SecurityTemplateSettingKey Key);

/// <summary>Sets one typed override value.</summary>
public sealed record SecurityTemplateSetValueChange(SecurityTemplateSettingKey Key, SecurityTemplateValue Value)
    : SecurityTemplateChange(Key);

/// <summary>Removes one template override, restoring native absence.</summary>
public sealed record SecurityTemplateRemoveValueChange(SecurityTemplateSettingKey Key)
    : SecurityTemplateChange(Key);

/// <summary>The outcome of a security-template save.</summary>
public enum SecurityTemplateApplyStatus
{
    Applied,
    NoOp,
    ValidationRefused,
    Stale,
    Cancelled,
    AccessDenied,
    Failed,
    RolledBack,
    PartialFailure,
}

/// <summary>A validation error that identifies one refused edit.</summary>
public sealed record SecurityTemplateValidationError(string EntryId, string Code, string Message);

/// <summary>One save result, including independent post-save snapshot and any partial failure.</summary>
public sealed class SecurityTemplateApplyResult
{
    internal SecurityTemplateApplyResult(
        SecurityTemplateApplyStatus status,
        bool wrote,
        ImmutableArray<string> writtenPaths,
        string? backupFolder,
        bool refreshed,
        SecurityTemplateSnapshot? snapshot,
        Exception? error,
        ImmutableArray<SecurityTemplateValidationError> validationErrors)
    {
        Status = status;
        Wrote = wrote;
        WrittenPaths = writtenPaths;
        BackupFolder = backupFolder;
        Refreshed = refreshed;
        Snapshot = snapshot;
        Error = error;
        ValidationErrors = validationErrors;
    }

    /// <summary>The disposition.</summary>
    public SecurityTemplateApplyStatus Status { get; }

    /// <summary>Whether any target file reached disk during this operation, including a later rollback.</summary>
    public bool Wrote { get; }

    /// <summary>The target files that reached disk, in write order.</summary>
    public ImmutableArray<string> WrittenPaths { get; }

    /// <summary>The backup folder, if one was made.</summary>
    public string? BackupFolder { get; }

    /// <summary>Whether the local policy refresher completed.</summary>
    public bool Refreshed { get; }

    /// <summary>The latest independent snapshot, when it could be read.</summary>
    public SecurityTemplateSnapshot? Snapshot { get; }

    /// <summary>The native or recovery failure, when any.</summary>
    public Exception? Error { get; }

    /// <summary>Validation failures detected before any write.</summary>
    public ImmutableArray<SecurityTemplateValidationError> ValidationErrors { get; }
}
