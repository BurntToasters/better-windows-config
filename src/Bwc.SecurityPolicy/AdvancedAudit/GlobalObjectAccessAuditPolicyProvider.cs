using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy.AdvancedAudit;

namespace Bwc.SecurityPolicy;

/// <summary>Reads and authors the File and Registry global object-access SACL overrides.</summary>
public sealed class GlobalObjectAccessAuditPolicyProvider : ISecurityPolicyProvider
{
    private readonly AdvancedAuditFamilyProviderCore _core;

#if BWC_E2E
    /// <summary>Creates an observer with no configured-store writer for the E2E flavor.</summary>
    public GlobalObjectAccessAuditPolicyProvider()
        : this(null, new WindowsAuditPolicyNativeReader())
    {
    }

    /// <summary>Creates a provider bound only to the supplied sandbox policy in the E2E flavor.</summary>
    public GlobalObjectAccessAuditPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? storeOptions = null,
        IAdvancedAuditNativeReaderForE2E? testReader = null)
        : this(
            new AdvancedAuditPolicyStore(sandboxPolicy ?? throw new ArgumentNullException(nameof(sandboxPolicy)), storeOptions),
            new DelegateAuditPolicyNativeReader(new WindowsAuditPolicyNativeReader(), testReader))
    {
    }
#else
    /// <summary>Creates a provider for the local Machine Group Policy authoring store.</summary>
    public GlobalObjectAccessAuditPolicyProvider()
        : this(new AdvancedAuditPolicyStore(new SystemGpoStorePolicy()), new WindowsAuditPolicyNativeReader())
    {
    }
#endif

    private GlobalObjectAccessAuditPolicyProvider(AdvancedAuditPolicyStore? store, IAuditPolicyNativeReader nativeReader)
    {
        _core = new AdvancedAuditFamilyProviderCore(SecurityPolicyFamily.GlobalObjectAccessAudit, store, nativeReader);
    }

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.GlobalObjectAccessAudit;

    /// <summary>Gets the stable File or Registry global object-access entry ID.</summary>
    public static string GetEntryId(AdvancedAuditGlobalSaclKind kind) => kind switch
    {
        AdvancedAuditGlobalSaclKind.File => "global-object-access-audit.file",
        AdvancedAuditGlobalSaclKind.Registry => "global-object-access-audit.registry",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Gets the fixed classic caption for a global object-access setting.</summary>
    public static string GetDisplayName(string entryId) => entryId switch
    {
        "global-object-access-audit.file" => "File System",
        "global-object-access-audit.registry" => "Registry",
        _ => throw new KeyNotFoundException($"No global object-access caption is mapped for entry '{entryId}'."),
    };

    /// <summary>Gets the stable group caption for a global object-access setting.</summary>
    public static string GetGroupName(string entryId)
    {
        _ = GetDisplayName(entryId);
        return "Global Object Access Auditing";
    }

    /// <summary>Returns whether an entry ID is one of the two captured global SACL settings.</summary>
    public static bool IsPolicyEntry(string entryId) => entryId is "global-object-access-audit.file" or "global-object-access-audit.registry";

    /// <inheritdoc />
    public Task<SecurityPolicyFamilySnapshot> ReadAsync(SecurityPolicyReadRequest request, CancellationToken cancellationToken) =>
        _core.ReadAsync(request, cancellationToken);

    /// <inheritdoc />
    public Task<SecurityPolicyApplyResult> ApplyAsync(SecurityPolicyChangeSet changes, CancellationToken cancellationToken) =>
        _core.ApplyAsync(changes, cancellationToken);
}
