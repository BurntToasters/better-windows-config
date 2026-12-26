using System.Collections.Immutable;

namespace Bwc.Gpo.AuditPolicies;

/// <summary>The kind of a fixed advanced-audit setting key.</summary>
public enum AdvancedAuditSettingKind
{
    SystemSubcategory,
    GlobalSacl,
}

/// <summary>The fixed resource manager of one global object-access SACL.</summary>
public enum AdvancedAuditGlobalSaclKind
{
    File,
    Registry,
}

/// <summary>
/// The setting numbers of a system subcategory row in audit.csv, with the meaning that Windows and the classic editor
/// give them (docs/failure-modes/secpol-advanced-audit-store.md, F3). The native audit API uses other numbers: there 0
/// is unchanged and 4 is none.
/// </summary>
public enum AdvancedAuditSystemSetting
{
    /// <summary>File value 0, "No Auditing": Windows turns auditing off for the subcategory.</summary>
    None = 0,

    /// <summary>File value 1; audit successful operations.</summary>
    Success = 1,

    /// <summary>File value 2; audit failed operations.</summary>
    Failure = 2,

    /// <summary>File value 3; audit successful and failed operations.</summary>
    SuccessAndFailure = 3,

    /// <summary>
    /// File value 4, which the classic editor shows as "Not Configured". It is only read. A setting that is not configured
    /// has no row, so a change that sets this value is refused; use <see cref="AdvancedAuditRemoveChange"/>.
    /// </summary>
    Unchanged = 4,
}

/// <summary>One closed catalog key. System IDs are subcategory GUIDs; SACL keys are fixed protocol names.</summary>
public sealed record AdvancedAuditSettingKey
{
    private static readonly ImmutableArray<AdvancedAuditSettingKey> Catalog = BuildCatalog();

    private AdvancedAuditSettingKey(AdvancedAuditSettingKind kind, string entryId, string? subcategoryGuid, string displayName, string category)
    {
        Kind = kind;
        EntryId = entryId;
        SubcategoryGuid = subcategoryGuid;
        DisplayName = displayName;
        Category = category;
    }

    /// <summary>The setting kind.</summary>
    public AdvancedAuditSettingKind Kind { get; }

    /// <summary>A stable case-insensitive entry identifier.</summary>
    public string EntryId { get; }

    /// <summary>The canonical GUID for system subcategories; null for a global SACL.</summary>
    public string? SubcategoryGuid { get; }

    /// <summary>The protocol subcategory or fixed global SACL name.</summary>
    public string DisplayName { get; }

    /// <summary>The classic audit category, or Global Object Access Auditing.</summary>
    public string Category { get; }

    /// <summary>The complete allowlisted system advanced audit subcategory catalog captured from auditpol.</summary>
    public static ImmutableArray<AdvancedAuditSettingKey> SupportedSystemSettings => Catalog;

    /// <summary>Resolves one subcategory GUID through the captured allowlist.</summary>
    /// <param name="guid">A captured GUID in any standard brace/case spelling.</param>
    /// <returns>The canonical catalog key.</returns>
    /// <exception cref="ArgumentException">The GUID is malformed or is not in the captured 60-entry catalog.</exception>
    public static AdvancedAuditSettingKey System(string guid)
    {
        if (!Guid.TryParse(guid, out var parsed))
        {
            throw new ArgumentException("The subcategory identifier must be a captured GUID.", nameof(guid));
        }

        var canonical = parsed.ToString("B").ToUpperInvariant();
        return Catalog.FirstOrDefault(key => string.Equals(key.SubcategoryGuid, canonical, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("The subcategory GUID is outside the captured 60-entry system catalog.", nameof(guid));
    }

    /// <summary>Returns a fixed FileGlobalSacl or RegistryGlobalSacl key.</summary>
    /// <param name="kind">The resource manager.</param>
    /// <returns>The closed global SACL key.</returns>
    public static AdvancedAuditSettingKey GlobalSacl(AdvancedAuditGlobalSaclKind kind) => kind switch
    {
        AdvancedAuditGlobalSaclKind.File => FileGlobalSacl,
        AdvancedAuditGlobalSaclKind.Registry => RegistryGlobalSacl,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>The file-system global object-access SACL.</summary>
    public static AdvancedAuditSettingKey FileGlobalSacl { get; } = new(AdvancedAuditSettingKind.GlobalSacl, "FileGlobalSacl", null, "FileGlobalSacl", "Global Object Access Auditing");

    /// <summary>The registry global object-access SACL.</summary>
    public static AdvancedAuditSettingKey RegistryGlobalSacl { get; } = new(AdvancedAuditSettingKind.GlobalSacl, "RegistryGlobalSacl", null, "RegistryGlobalSacl", "Global Object Access Auditing");

    /// <summary>All settings editable through the typed store, including the two fixed SACLs.</summary>
    public static ImmutableArray<AdvancedAuditSettingKey> All { get; } = [.. Catalog, FileGlobalSacl, RegistryGlobalSacl];

    /// <summary>Resolves a stable entry ID without accepting caller-defined identities.</summary>
    /// <param name="entryId">A catalog GUID or fixed SACL name.</param>
    /// <returns>The matched key.</returns>
    /// <exception cref="ArgumentException">The entry is not in the catalog.</exception>
    public static AdvancedAuditSettingKey Resolve(string entryId)
    {
        ArgumentNullException.ThrowIfNull(entryId);
        if (entryId.Equals(FileGlobalSacl.EntryId, StringComparison.OrdinalIgnoreCase)) return FileGlobalSacl;
        if (entryId.Equals(RegistryGlobalSacl.EntryId, StringComparison.OrdinalIgnoreCase)) return RegistryGlobalSacl;
        return System(entryId);
    }

    private static ImmutableArray<AdvancedAuditSettingKey> BuildCatalog()
    {
        var values = new (string Guid, string Category, string Name)[]
        {
            ("{0CCE923F-69AE-11D9-BED3-505054503030}", "Account Logon", "Credential Validation"),
            ("{0CCE9242-69AE-11D9-BED3-505054503030}", "Account Logon", "Kerberos Authentication Service"),
            ("{0CCE9240-69AE-11D9-BED3-505054503030}", "Account Logon", "Kerberos Service Ticket Operations"),
            ("{0CCE9241-69AE-11D9-BED3-505054503030}", "Account Logon", "Other Account Logon Events"),
            ("{0CCE9239-69AE-11D9-BED3-505054503030}", "Account Management", "Application Group Management"),
            ("{0CCE9236-69AE-11D9-BED3-505054503030}", "Account Management", "Computer Account Management"),
            ("{0CCE9238-69AE-11D9-BED3-505054503030}", "Account Management", "Distribution Group Management"),
            ("{0CCE923A-69AE-11D9-BED3-505054503030}", "Account Management", "Other Account Management Events"),
            ("{0CCE9237-69AE-11D9-BED3-505054503030}", "Account Management", "Security Group Management"),
            ("{0CCE9235-69AE-11D9-BED3-505054503030}", "Account Management", "User Account Management"),
            ("{0CCE922D-69AE-11D9-BED3-505054503030}", "Detailed Tracking", "DPAPI Activity"),
            ("{0CCE9248-69AE-11D9-BED3-505054503030}", "Detailed Tracking", "Plug and Play Events"),
            ("{0CCE922B-69AE-11D9-BED3-505054503030}", "Detailed Tracking", "Process Creation"),
            ("{0CCE922C-69AE-11D9-BED3-505054503030}", "Detailed Tracking", "Process Termination"),
            ("{0CCE922E-69AE-11D9-BED3-505054503030}", "Detailed Tracking", "RPC Events"),
            ("{0CCE924A-69AE-11D9-BED3-505054503030}", "Detailed Tracking", "Token Right Adjusted Events"),
            ("{0CCE923E-69AE-11D9-BED3-505054503030}", "DS Access", "Detailed Directory Service Replication"),
            ("{0CCE923B-69AE-11D9-BED3-505054503030}", "DS Access", "Directory Service Access"),
            ("{0CCE923C-69AE-11D9-BED3-505054503030}", "DS Access", "Directory Service Changes"),
            ("{0CCE923D-69AE-11D9-BED3-505054503030}", "DS Access", "Directory Service Replication"),
            ("{0CCE924B-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Access Rights"),
            ("{0CCE9217-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Account Lockout"),
            ("{0CCE9247-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "User / Device Claims"),
            ("{0CCE9249-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Group Membership"),
            ("{0CCE921A-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "IPsec Extended Mode"),
            ("{0CCE9218-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "IPsec Main Mode"),
            ("{0CCE9219-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "IPsec Quick Mode"),
            ("{0CCE9216-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Logoff"),
            ("{0CCE9215-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Logon"),
            ("{0CCE9243-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Network Policy Server"),
            ("{0CCE921C-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Other Logon/Logoff Events"),
            ("{0CCE921B-69AE-11D9-BED3-505054503030}", "Logon/Logoff", "Special Logon"),
            ("{0CCE9222-69AE-11D9-BED3-505054503030}", "Object Access", "Application Generated"),
            ("{0CCE9221-69AE-11D9-BED3-505054503030}", "Object Access", "Certification Services"),
            ("{0CCE9244-69AE-11D9-BED3-505054503030}", "Object Access", "Detailed File Share"),
            ("{0CCE9224-69AE-11D9-BED3-505054503030}", "Object Access", "File Share"),
            ("{0CCE921D-69AE-11D9-BED3-505054503030}", "Object Access", "File System"),
            ("{0CCE9226-69AE-11D9-BED3-505054503030}", "Object Access", "Filtering Platform Connection"),
            ("{0CCE9225-69AE-11D9-BED3-505054503030}", "Object Access", "Filtering Platform Packet Drop"),
            ("{0CCE9223-69AE-11D9-BED3-505054503030}", "Object Access", "Handle Manipulation"),
            ("{0CCE921F-69AE-11D9-BED3-505054503030}", "Object Access", "Kernel Object"),
            ("{0CCE9227-69AE-11D9-BED3-505054503030}", "Object Access", "Other Object Access Events"),
            ("{0CCE921E-69AE-11D9-BED3-505054503030}", "Object Access", "Registry"),
            ("{0CCE9245-69AE-11D9-BED3-505054503030}", "Object Access", "Removable Storage"),
            ("{0CCE9220-69AE-11D9-BED3-505054503030}", "Object Access", "SAM"),
            ("{0CCE9246-69AE-11D9-BED3-505054503030}", "Object Access", "Central Policy Staging"),
            ("{0CCE922F-69AE-11D9-BED3-505054503030}", "Policy Change", "Audit Policy Change"),
            ("{0CCE9230-69AE-11D9-BED3-505054503030}", "Policy Change", "Authentication Policy Change"),
            ("{0CCE9231-69AE-11D9-BED3-505054503030}", "Policy Change", "Authorization Policy Change"),
            ("{0CCE9233-69AE-11D9-BED3-505054503030}", "Policy Change", "Filtering Platform Policy Change"),
            ("{0CCE9232-69AE-11D9-BED3-505054503030}", "Policy Change", "MPSSVC Rule-Level Policy Change"),
            ("{0CCE9234-69AE-11D9-BED3-505054503030}", "Policy Change", "Other Policy Change Events"),
            ("{0CCE9229-69AE-11D9-BED3-505054503030}", "Privilege Use", "Non Sensitive Privilege Use"),
            ("{0CCE922A-69AE-11D9-BED3-505054503030}", "Privilege Use", "Other Privilege Use Events"),
            ("{0CCE9228-69AE-11D9-BED3-505054503030}", "Privilege Use", "Sensitive Privilege Use"),
            ("{0CCE9213-69AE-11D9-BED3-505054503030}", "System", "IPsec Driver"),
            ("{0CCE9214-69AE-11D9-BED3-505054503030}", "System", "Other System Events"),
            ("{0CCE9210-69AE-11D9-BED3-505054503030}", "System", "Security State Change"),
            ("{0CCE9211-69AE-11D9-BED3-505054503030}", "System", "Security System Extension"),
            ("{0CCE9212-69AE-11D9-BED3-505054503030}", "System", "System Integrity"),
        };

        return values.Select(item => new AdvancedAuditSettingKey(
            AdvancedAuditSettingKind.SystemSubcategory,
            item.Guid,
            item.Guid,
            item.Name,
            item.Category)).ToImmutableArray();
    }
}

/// <summary>A typed advanced audit policy value.</summary>
public abstract record AdvancedAuditValue;

/// <summary>A typed system audit subcategory policy value.</summary>
public sealed record AdvancedAuditSystemValue(AdvancedAuditSystemSetting Setting) : AdvancedAuditValue;

/// <summary>A validated SDDL descriptor whose only content is the global audit SACL.</summary>
public sealed record AdvancedAuditSddlValue(string Sddl) : AdvancedAuditValue;

/// <summary>The per-entry parse state.</summary>
public enum AdvancedAuditReadStatus
{
    Read,
    Ambiguous,
    Unsupported,
    Failed,
}

/// <summary>One configured entry in the closed audit catalog.</summary>
public sealed class AdvancedAuditEntry
{
    internal AdvancedAuditEntry(AdvancedAuditSettingKey key, AdvancedAuditReadStatus readStatus, bool overridePresent, AdvancedAuditValue? value, Exception? error = null)
    {
        Key = key;
        ReadStatus = readStatus;
        OverridePresent = overridePresent;
        Value = value;
        Error = error;
    }

    /// <summary>The stable entry key.</summary>
    public AdvancedAuditSettingKey Key { get; }

    /// <summary>Whether parsing succeeded, the row is ambiguous, or it is unsupported/failed.</summary>
    public AdvancedAuditReadStatus ReadStatus { get; }

    /// <summary>Whether the file has a row for this setting, whatever its value.</summary>
    public bool OverridePresent { get; }

    /// <summary>The typed value when present and readable.</summary>
    public AdvancedAuditValue? Value { get; }

    /// <summary>The parsing error, if one occurred.</summary>
    public Exception? Error { get; }
}

/// <summary>An immutable read of the fixed audit CSV and gpt.ini pair.</summary>
public sealed class AdvancedAuditPolicySnapshot
{
    private readonly ImmutableDictionary<string, AdvancedAuditEntry> _entries;

    internal AdvancedAuditPolicySnapshot(
        string revision,
        bool auditCsvExists,
        bool gptIniExists,
        ImmutableArray<AdvancedAuditEntry> entries,
        ImmutableArray<string> rawRows,
        Exception? auditCsvError,
        Exception? gptIniError)
    {
        Revision = revision;
        AuditCsvExists = auditCsvExists;
        GptIniExists = gptIniExists;
        Entries = entries;
        RawRows = rawRows;
        AuditCsvError = auditCsvError;
        GptIniError = gptIniError;
        _entries = entries.ToImmutableDictionary(entry => entry.Key.EntryId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>SHA-256 revision over fixed-file presence and exact bytes.</summary>
    public string Revision { get; }

    /// <summary>Whether the fixed audit.csv is present.</summary>
    public bool AuditCsvExists { get; }

    /// <summary>Whether gpt.ini is present.</summary>
    public bool GptIniExists { get; }

    /// <summary>All 60 system and two global SACL entries.</summary>
    public ImmutableArray<AdvancedAuditEntry> Entries { get; }

    /// <summary>Original data rows and opaque comments or blank rows, excluding the header;
    /// useful for independent comparison.</summary>
    public ImmutableArray<string> RawRows { get; }

    /// <summary>The audit.csv file-level error, if any.</summary>
    public Exception? AuditCsvError { get; }

    /// <summary>The gpt.ini file-level error, if any.</summary>
    public Exception? GptIniError { get; }

    /// <summary>Gets one catalog entry.</summary>
    /// <param name="key">A key returned by the closed catalog.</param>
    /// <returns>The captured entry.</returns>
    public AdvancedAuditEntry Get(AdvancedAuditSettingKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _entries.TryGetValue(key.EntryId, out var entry) ? entry : throw new ArgumentException("The setting key is not part of this snapshot.", nameof(key));
    }
}

/// <summary>A change to one fixed advanced-audit setting.</summary>
public abstract record AdvancedAuditChange(AdvancedAuditSettingKey Key);

/// <summary>Sets a system subcategory value. <see cref="AdvancedAuditSystemSetting.Unchanged"/> is refused.</summary>
public sealed record AdvancedAuditSetSystemChange(AdvancedAuditSettingKey SystemKey, AdvancedAuditSystemValue SystemValue) : AdvancedAuditChange(SystemKey);

/// <summary>Sets a validated FileGlobalSacl or RegistryGlobalSacl descriptor.</summary>
public sealed record AdvancedAuditSetSaclChange(AdvancedAuditSettingKey SaclKey, AdvancedAuditSddlValue SaclValue) : AdvancedAuditChange(SaclKey);

/// <summary>Removes one system subcategory or global SACL override.</summary>
public sealed record AdvancedAuditRemoveChange(AdvancedAuditSettingKey SettingKey) : AdvancedAuditChange(SettingKey);

/// <summary>An immutable explicit edit set tied to one read revision.</summary>
public sealed class AdvancedAuditChangeSet(string expectedRevision, IEnumerable<AdvancedAuditChange> changes)
{
    /// <summary>The exact revision from which the caller's edit was made.</summary>
    public string ExpectedRevision { get; } = expectedRevision ?? throw new ArgumentNullException(nameof(expectedRevision));

    /// <summary>Explicit scoped changes; no implicit replacement of the whole CSV.</summary>
    public ImmutableArray<AdvancedAuditChange> Changes { get; } = changes?.ToImmutableArray() ?? throw new ArgumentNullException(nameof(changes));
}

/// <summary>The disposition of an advanced audit policy save.</summary>
public enum AdvancedAuditApplyStatus
{
    Applied,
    NoOp,
    ValidationRefused,
    Stale,
    Cancelled,
    AccessDenied,
    RolledBack,
    PartialFailure,
    Failed,
}

/// <summary>A validation finding tied to a stable audit entry ID.</summary>
public sealed record AdvancedAuditValidationError(string EntryId, string Code, string Message);

/// <summary>The result of one scoped advanced-audit save.</summary>
public sealed class AdvancedAuditApplyResult
{
    internal AdvancedAuditApplyResult(AdvancedAuditApplyStatus status, bool wrote, ImmutableArray<string> writtenPaths, string? backupFolder, bool refreshed, AdvancedAuditPolicySnapshot? snapshot, Exception? error, ImmutableArray<AdvancedAuditValidationError> validationErrors)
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

    /// <summary>The save disposition.</summary>
    public AdvancedAuditApplyStatus Status { get; }

    /// <summary>Whether a file replacement reached the GPO store.</summary>
    public bool Wrote { get; }

    /// <summary>Paths written or restored by the transaction.</summary>
    public ImmutableArray<string> WrittenPaths { get; }

    /// <summary>The GPO backup folder, when a save reached backup.</summary>
    public string? BackupFolder { get; }

    /// <summary>Whether the Machine policy refresher completed.</summary>
    public bool Refreshed { get; }

    /// <summary>The independently reread snapshot when available.</summary>
    public AdvancedAuditPolicySnapshot? Snapshot { get; }

    /// <summary>The original failure, if any.</summary>
    public Exception? Error { get; }

    /// <summary>Validation findings raised before a lock or write.</summary>
    public ImmutableArray<AdvancedAuditValidationError> ValidationErrors { get; }
}
