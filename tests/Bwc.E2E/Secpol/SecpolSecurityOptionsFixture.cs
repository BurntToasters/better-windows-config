using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bwc.E2E.Harness;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;

namespace Bwc.E2E.Secpol;

/// <summary>Portable Security Options fixture rooted entirely under the current E2E run data directory.</summary>
internal sealed class SecpolSecurityOptionsFixture
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_SANDBOX_ROOT";
    internal const string EffectiveFixtureEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_EFFECTIVE_FIXTURE_PATH";
    internal const string DaclPickerResultEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_DACL_RESULT";
    internal const string PrincipalPickerResultEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_PRINCIPAL_RESULT";

    private const string ComputerAccountReuseAllowList =
        @"MACHINE\System\CurrentControlSet\Control\SAM\ComputerAccountReuseAllowList";
    private const string VulnerableChannelAllowList =
        @"MACHINE\System\CurrentControlSet\Services\Netlogon\Parameters\VulnerableChannelAllowList";
    private const string NoConnectedUser =
        @"MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\NoConnectedUser";
    private const string NtlmMinimumClient =
        @"MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\NTLMMinClientSec";
    private const string NtlmMinimumServer =
        @"MACHINE\System\CurrentControlSet\Control\Lsa\MSV1_0\NTLMMinServerSec";
    private const string FullPrivilegeAuditing =
        @"MACHINE\System\CurrentControlSet\Control\Lsa\FullPrivilegeAuditing";
    private const string CachedLogonsCount =
        @"MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\CachedLogonsCount";
    private const string AllocateDasd =
        @"MACHINE\Software\Microsoft\Windows NT\CurrentVersion\Winlogon\AllocateDASD";
    private const string LegalNoticeCaption =
        @"MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeCaption";
    private const string LegalNoticeText =
        @"MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeText";
    private const string NullSessionPipes =
        @"MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\NullSessionPipes";
    private const string NullSessionShares =
        @"MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\NullSessionShares";
    private const string SmbForcedLogoff =
        @"MACHINE\System\CurrentControlSet\Services\LanManServer\Parameters\EnableForcedLogOff";
    private const string RemoteAdminAllowList =
        @"MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\RemoteAdminAllowList";
    private const string RemoteAdminAllowListPrincipal = @"BWC-E2E\UnresolvedGroup";
    private const string RestrictRemoteSam = @"MACHINE\System\CurrentControlSet\Control\Lsa\RestrictRemoteSAM";
    private const string ForceLogoffWhenHourExpire = "ForceLogoffWhenHourExpire";

    private readonly string _repositoryRoot;
    private readonly string _runRoot;
    private readonly string _gpoRoot;
    private readonly string _effectiveFixturePath;
    private readonly SandboxGpoStorePolicy _policy;

    private SecpolSecurityOptionsFixture(string repositoryRoot, string runRoot)
    {
        _repositoryRoot = Path.GetFullPath(repositoryRoot);
        _runRoot = Path.GetFullPath(runRoot);
        _gpoRoot = Path.Combine(_runRoot, "gpo");
        _effectiveFixturePath = Path.Combine(_runRoot, "effective-values.json");
        string backupRoot = Path.Combine(_runRoot, "gpo-backup");
        _policy = new SandboxGpoStorePolicy(_gpoRoot, _runRoot, backupRoot);
    }

    internal string RunRoot => _runRoot;

    internal string GpoRoot => _gpoRoot;

    internal string TemplatePath => GpoFileNames.SecurityTemplatePath(_gpoRoot);

    internal string GptIniPath => GpoFileNames.GptIniPath(_gpoRoot);

    internal static string NoConnectedUserNativeKey => NoConnectedUser;

    internal static SecurityTemplateSettingKey NoConnectedUserKey => Registry(NoConnectedUser);

    internal static SecurityTemplateSettingKey NtlmMinimumClientKey => Registry(NtlmMinimumClient);

    internal static SecurityTemplateSettingKey NtlmMinimumServerKey => Registry(NtlmMinimumServer);

    internal static SecurityTemplateSettingKey FullPrivilegeAuditingKey => Registry(FullPrivilegeAuditing);

    internal static SecurityTemplateSettingKey CachedLogonsCountKey => Registry(CachedLogonsCount);

    internal static SecurityTemplateSettingKey AllocateDasdKey => Registry(AllocateDasd);

    internal static SecurityTemplateSettingKey LegalNoticeCaptionKey => Registry(LegalNoticeCaption);

    internal static SecurityTemplateSettingKey LegalNoticeTextKey => Registry(LegalNoticeText);

    internal static SecurityTemplateSettingKey AbsentMultiStringKey => Registry(NullSessionShares);

    internal static SecurityTemplateSettingKey RemoteAdminAllowListKey => Registry(RemoteAdminAllowList);

    internal static SecurityTemplateSettingKey NullSessionPipesKey => Registry(NullSessionPipes);

    internal static SecurityTemplateSettingKey ComputerAccountReuseAllowListKey => Registry(ComputerAccountReuseAllowList);

    internal static SecurityTemplateSettingKey RestrictRemoteSamKey => Registry(RestrictRemoteSam);

    internal static SecurityTemplateSettingKey VulnerableChannelAllowListKey => Registry(VulnerableChannelAllowList);

    internal IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [E2EConfig.DataRootEnvironmentVariable] = _runRoot,
        [SandboxEnvironmentVariable] = _gpoRoot,
        [EffectiveFixtureEnvironmentVariable] = _effectiveFixturePath,
        [DaclPickerResultEnvironmentVariable] = "O:SYG:SYD:(A;;GA;;;SY)(A;;GR;;;BU)",
        [PrincipalPickerResultEnvironmentVariable] = "S-1-5-21-111-222-333-1002",
    };

    internal static SecpolSecurityOptionsFixture Create(string repositoryRoot, string runRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(runRoot);
        Directory.CreateDirectory(runRoot);
        var fixture = new SecpolSecurityOptionsFixture(repositoryRoot, runRoot);
        fixture.SeedTemplate();
        fixture.WriteEffectiveSourceFixture();
        return fixture;
    }

    internal static (string[] Captions, string[] Sections) ReadExpectedRows(string repositoryRoot)
    {
        string path = Path.Combine(repositoryRoot, "docs", "parity", "oracle", "secpol", "security-options.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement rows = document.RootElement.GetProperty("rows");
        return (
            rows.EnumerateArray().Select(row => row.GetProperty("caption").GetString()!.TrimEnd('\r', '\n')).ToArray(),
            rows.EnumerateArray().Select(row => row.GetProperty("section").GetString()!).ToArray());
    }

    internal void SetExternalOverride(string nativeKey, SecurityTemplateValue value, bool systemAccess = false)
    {
        SecurityTemplateSettingKey key = systemAccess
            ? SecurityTemplateSettingKey.SystemAccess(nativeKey)
            : SecurityTemplateSettingKey.RegistryValue(nativeKey);
        Apply([new SecurityTemplateSetValueChange(key, value)]);
    }

    /// <summary>Changes the number that Windows uses for one row. The local policy stays as it is.</summary>
    internal void SetEffectiveDword(SecurityTemplateSettingKey key, uint value)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(_effectiveFixturePath))!.AsObject();
        document["values"]![key.EntryId] = new JsonObject
        {
            ["kind"] = "Dword",
            ["value"] = value.ToString(CultureInfo.InvariantCulture),
        };
        File.WriteAllText(_effectiveFixturePath, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    internal string TemplateSha256() => HashFile(TemplatePath);

    internal string GptIniSha256() => HashFile(GptIniPath);

    internal SecurityTemplateEntry ReadConfigured(SecurityTemplateSettingKey key) => new SecurityTemplateStore(_policy).Read().Get(key);

    private void SeedTemplate()
    {
        SecurityTemplateChange[] changes =
        [
            Set(Registry(NoConnectedUser), SecurityTemplateRegistryValue.Dword(1)),
            Set(Registry(NtlmMinimumClient), SecurityTemplateRegistryValue.Dword(0x20080001)),
            Set(Registry(FullPrivilegeAuditing), SecurityTemplateRegistryValue.Binary([0x01])),
            Set(Registry(CachedLogonsCount), SecurityTemplateRegistryValue.String("25")),
            Set(Registry(AllocateDasd), SecurityTemplateRegistryValue.String("1")),
            Set(Registry(LegalNoticeCaption), SecurityTemplateRegistryValue.String(string.Empty)),
            Set(Registry(LegalNoticeText), SecurityTemplateRegistryValue.MultiString(["First line", "Second line"])),
            Set(Registry(NullSessionPipes), SecurityTemplateRegistryValue.MultiString(["pipe-z", "pipe-a"])),
            Set(Registry(RemoteAdminAllowList), SecurityTemplateRegistryValue.MultiString([RemoteAdminAllowListPrincipal])),
            Set(Registry(ComputerAccountReuseAllowList), SecurityTemplateRegistryValue.String("O:SYG:SYD:(A;;GA;;;SY)")),
            Set(Registry(VulnerableChannelAllowList), SecurityTemplateRegistryValue.String("O:SYG:SYD:(A;;GR;;;SY)(A;;GR;;;BU)")),
            Set(SecurityTemplateSettingKey.SystemAccess("NewAdministratorName"), new SecurityTemplateStringValue("E2E Administrator")),
            Set(SecurityTemplateSettingKey.SystemAccess("ForceLogoffWhenHourExpire"), new SecurityTemplateIntegerValue(1)),
        ];
        Apply(changes);
    }

    private void WriteEffectiveSourceFixture()
    {
        (string[] captions, string[] sections) = ReadExpectedRows(_repositoryRoot);
        if (captions.Length != 106 || sections.Count(section => section == "Registry Values") != 100 ||
            sections.Count(section => section == "System Access") != 6)
        {
            throw new InvalidDataException("The protected Security Options fixture no longer contains the captured 100+6 row inventory.");
        }

        string noConnectedUserId = Registry(NoConnectedUser).EntryId;
        string adminStatusId = SecurityTemplateSettingKey.SystemAccess("EnableAdminAccount").EntryId;
        string guestStatusId = SecurityTemplateSettingKey.SystemAccess("EnableGuestAccount").EntryId;
        string forceLogoffId = SecurityTemplateSettingKey.SystemAccess(ForceLogoffWhenHourExpire).EntryId;
        string anonymousLookupId = SecurityTemplateSettingKey.SystemAccess("LSAAnonymousNameLookup").EntryId;
        string smbForcedLogoffId = Registry(SmbForcedLogoff).EntryId;
        string path = _effectiveFixturePath;
        var fixture = new
        {
            schemaVersion = 1,
            values = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [noConnectedUserId] = new { kind = "Dword", value = "3" },
                [adminStatusId] = new { kind = "Integer", value = "1" },
                [guestStatusId] = new { kind = "Integer", value = "0" },
                [forceLogoffId] = new { kind = "SamForever", value = "4294967295" },
                [smbForcedLogoffId] = new { kind = "SmbBoolean", value = "true" },
            },
            errors = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [anonymousLookupId] = new { operation = "LsaQueryInformationPolicy", nativeErrorKind = "Win32", nativeErrorCode = "5", availability = "Denied" },
            },
            unavailable = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [Registry(NullSessionShares).EntryId] = new { reason = "Native registry value is absent" },
            },
            sources = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [SecurityTemplateSettingKey.SystemAccess("EnableAdminAccount").EntryId] = new { name = "local SAM", invariantRid = "500" },
                [forceLogoffId] = new { name = "NetUserModalsGet(level 0)", seconds = "4294967295" },
                [smbForcedLogoffId] = new { name = "Get-SmbServerConfiguration", enableForcedLogoff = true },
                [Registry(NoConnectedUser).EntryId] = new { name = "configured-independent-registry", raw = "3" },
            },
        };
        File.WriteAllText(path, JsonSerializer.Serialize(fixture, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void Apply(IEnumerable<SecurityTemplateChange> changes)
    {
        var store = new SecurityTemplateStore(_policy);
        SecurityTemplateSnapshot snapshot = store.Read();
        SecurityTemplateApplyResult result = store.Apply(new SecurityTemplateChangeSet(snapshot.Revision, changes));
        if (result.Status is not (SecurityTemplateApplyStatus.Applied or SecurityTemplateApplyStatus.NoOp))
        {
            throw new InvalidOperationException($"The isolated Security Options fixture could not be seeded ({result.Status}).", result.Error);
        }
    }

    private static SecurityTemplateSettingKey Registry(string nativeKey) =>
        SecurityTemplateSettingKey.RegistryValue(nativeKey);

    private static SecurityTemplateSetValueChange Set(SecurityTemplateSettingKey key, SecurityTemplateValue value) =>
        new(key, value);

    private static string HashFile(string path) => File.Exists(path)
        ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
        : "missing";
}
