#if BWC_E2E
using System.Collections.Immutable;
using System.Security.AccessControl;
using Bwc.E2E.Harness;
using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AdvancedAudit;
using Bwc.SecurityPolicy.SecurityOptions;
using Bwc.SecurityPolicy.UserRights;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// An editor of a row that the local policy does not define starts from the value in force. A save must not write that
/// value back when it is another one by now (docs/failure-modes/secpol-user-rights-provider.md, F36,
/// secpol-advanced-audit-provider.md, F23, and secpol-security-options.md, F104).
/// </summary>
[TestClass]
public sealed class SecpolProviderStartValueTests
{
    private const string Administrators = "S-1-5-32-544";
    private const string Users = "S-1-5-32-545";
    private const string BackupOperators = "S-1-5-32-551";
    private const string ServiceAccount = "S-1-5-21-1111111111-2222222222-3333333333-4444";
    private const string ServiceRight = "SeServiceLogonRight";
    private const string DefinedRight = "SeDebugPrivilege";
    private const string OptionPrefix = @"registry-values:MACHINE\System\CurrentControlSet\";
    private const string AnonymousShares = OptionPrefix + @"Services\LanManServer\Parameters\NullSessionShares";
    private const string ServerSessionFlags = OptionPrefix + @"Control\Lsa\MSV1_0\NTLMMinServerSec";
    private const string RemoteSamAccess = OptionPrefix + @"Control\Lsa\RestrictRemoteSAM";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_NewHolderOfUndefinedRightRefusesSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-start-value-user-right");
        SecpolProviderSandbox.SeedTemplate(policy, "[Privilege Rights]", $"{DefinedRight} = *{Administrators}");
        var reader = new RightsReader { [ServiceRight] = Known(Administrators), [DefinedRight] = Known(Administrators) };
        var provider = new UserRightsPolicyProvider(policy, null, reader);
        string entryId = UserRightsPolicyProvider.GetEntryId(ServiceRight);

        SecurityPolicyFamilySnapshot opened = await SecpolProviderSandbox.ReadAsync(provider);
        string template = SecpolProviderSandbox.TemplateText(policy);
        reader[ServiceRight] = Known(Administrators, ServiceAccount);
        SecurityPolicyApplyResult refused = await SecpolProviderSandbox.ApplyAsync(
            provider, opened.Revision, Edit(opened, entryId, Accounts(Administrators, BackupOperators)));
        SecurityPolicyFamilySnapshot? latest = refused.RefreshedSnapshots.IsDefaultOrEmpty ? null : refused.RefreshedSnapshots[^1];
        string latestHolders = latest is null ? "none" : Sids(SecpolProviderSandbox.Find(latest, entryId).Entry?.Effective.Value);
        bool unchanged = SecpolProviderSandbox.TemplateText(policy) == template;
        E2EResults.Record(
            "secpol.provider.start-value.user-right.new-holder-refuses-save",
            refused is { Status: SecurityPolicyApplyStatus.StaleRevision, Wrote: false } && unchanged &&
                latestHolders == $"{Administrators},{ServiceAccount}",
            $"{SecpolProviderSandbox.Describe(refused)}; file unchanged={unchanged}; holders in the new snapshot={latestHolders}.");

        SecurityPolicyFamilySnapshot again = latest ?? opened;
        SecurityPolicyApplyResult saved = await SecpolProviderSandbox.ApplyAsync(
            provider, again.Revision, Edit(again, entryId, Accounts(Administrators, ServiceAccount, BackupOperators)));
        string line = Line(policy, ServiceRight);
        E2EResults.Record(
            "secpol.provider.start-value.user-right.next-save-keeps-new-holder",
            saved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } &&
                new[] { Administrators, ServiceAccount, BackupOperators }.All(sid => line.Contains("*" + sid, StringComparison.Ordinal)),
            $"{SecpolProviderSandbox.Describe(saved)}; line={line}.");

        // This list starts from the template, so its holders do not matter.
        string definedId = UserRightsPolicyProvider.GetEntryId(DefinedRight);
        SecurityPolicyFamilySnapshot defined = await SecpolProviderSandbox.ReadAsync(provider);
        reader[DefinedRight] = Known(Administrators, Users);
        SecurityPolicyApplyResult definedSaved = await SecpolProviderSandbox.ApplyAsync(
            provider, defined.Revision, Edit(defined, definedId, Accounts(Administrators, BackupOperators)));
        E2EResults.Record(
            "secpol.provider.start-value.user-right.defined-right-is-not-compared",
            definedSaved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true },
            SecpolProviderSandbox.Describe(definedSaved));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A save took a right from an account that got it after the page was read.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_UndefinedRightComparesHoldersByAccount()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        UserRightsNativeEnumerationResult both = Known(Administrators, Users);
        UserRightsNativeEnumerationResult renamed = new(0, 0, [new(Administrators, "Another name"), new(Users, null)]);
        UserRightsNativeEnumerationResult unknown = new(0xC0000001, 31, []);
        UserRightsNativeEnumerationResult denied = new(0xC0000022, 5, []);
        foreach ((string name, string right, UserRightsNativeEnumerationResult before, UserRightsNativeEnumerationResult after, bool refused) in new[]
        {
            ("other-order", ServiceRight, both, Known(Users, Administrators), false),
            ("other-name", ServiceRight, both, renamed, false),
            ("other-right", "SeBatchLogonRight", both, Known(Users), false),
            ("holder-gone", ServiceRight, both, Known(Users), true),
            ("nobody-any-more", ServiceRight, both, Known(), true),
            ("unknown-is-known-now", ServiceRight, unknown, both, true),
            ("known-is-unknown-now", ServiceRight, both, denied, true),
            ("unknown-is-denied-now", ServiceRight, unknown, denied, false),
        })
        {
            SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-start-value-" + name);
            SecpolProviderSandbox.SeedTemplate(policy, "[Privilege Rights]");
            var reader = new RightsReader { [ServiceRight] = both, [right] = before };
            var provider = new UserRightsPolicyProvider(policy, null, reader);
            string entryId = UserRightsPolicyProvider.GetEntryId(ServiceRight);
            SecurityPolicyFamilySnapshot opened = await SecpolProviderSandbox.ReadAsync(provider);
            reader[right] = after;
            SecurityPolicyApplyResult result = await SecpolProviderSandbox.ApplyAsync(
                provider, opened.Revision, Edit(opened, entryId, Accounts(BackupOperators)));
            E2EResults.Record(
                "secpol.provider.start-value.user-right." + name,
                result.Status == (refused ? SecurityPolicyApplyStatus.StaleRevision : SecurityPolicyApplyStatus.Complete) && result.Wrote == !refused,
                $"Expected refused={refused}; {SecpolProviderSandbox.Describe(result)}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The holders of a right were not compared by account.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_ChangedGlobalAuditListRefusesSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string entryId = "global-object-access-audit.file";
        const string wanted = "S:(AU;SA;FA;;;WD)(AU;SA;FA;;;BU)";
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-start-value-global-audit");
        var reader = new AuditReader { Sddl = "S:(AU;SA;FA;;;WD)" };
        var provider = new GlobalObjectAccessAuditPolicyProvider(policy, null, reader);

        SecurityPolicyFamilySnapshot opened = await SecpolProviderSandbox.ReadAsync(provider);
        reader.Sddl = "S:(AU;SA;FA;;;WD)(AU;FA;FA;;;BA)";
        SecurityPolicyApplyResult refused = await SecpolProviderSandbox.ApplyAsync(
            provider, opened.Revision, Edit(opened, entryId, new SecurityPolicyStringValue(wanted)));
        SecurityPolicyFamilySnapshot? latest = refused.RefreshedSnapshots.IsDefaultOrEmpty ? null : refused.RefreshedSnapshots[^1];
        SecurityPolicyValue? inForce = latest is null ? null : SecpolProviderSandbox.Find(latest, entryId).Entry?.Effective.Value;
        bool fileMade = File.Exists(GpoFileNames.AdvancedAuditPolicyPath(policy.GpoRoot));
        E2EResults.Record(
            "secpol.provider.start-value.global-audit.changed-list-refuses-save",
            refused is { Status: SecurityPolicyApplyStatus.StaleRevision, Wrote: false } && !fileMade &&
                inForce is SecurityPolicyStringValue { Value: var text } && text.Contains(";;;BA)", StringComparison.Ordinal),
            $"{SecpolProviderSandbox.Describe(refused)}; audit file made={fileMade}; list in the new snapshot={inForce}.");

        SecurityPolicyFamilySnapshot again = latest ?? opened;
        SecurityPolicyApplyResult saved = await SecpolProviderSandbox.ApplyAsync(
            provider, again.Revision, Edit(again, entryId, new SecurityPolicyStringValue(wanted)));
        SecurityPolicyFamilySnapshot defined = await SecpolProviderSandbox.ReadAsync(provider);
        reader.Sddl = "S:(AU;SA;FA;;;BU)";
        SecurityPolicyApplyResult definedSaved = await SecpolProviderSandbox.ApplyAsync(
            provider, defined.Revision, Edit(defined, entryId, new SecurityPolicyStringValue("S:(AU;SA;FA;;;WD)")));
        E2EResults.Record(
            "secpol.provider.start-value.global-audit.next-and-defined-saves",
            saved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } &&
                definedSaved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true },
            $"next save: {SecpolProviderSandbox.Describe(saved)}; defined row: {SecpolProviderSandbox.Describe(definedSaved)}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A save replaced an audit list that changed after the page was read.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_ChangedListInForceRefusesSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        foreach ((string name, string entryId, SecurityPolicyValue before, SecurityPolicyValue after, SecurityPolicyValue edited) in new (string, string, SecurityPolicyValue, SecurityPolicyValue, SecurityPolicyValue)[]
        {
            ("list", AnonymousShares, Texts("share-a"), Texts("share-a", "share-b"), Texts("share-a", "share-c")),
            ("flags", ServerSessionFlags, new SecurityPolicyIntegerValue(1), new SecurityPolicyIntegerValue(0x20000001), new SecurityPolicyIntegerValue(0x80001)),
            ("descriptor", RemoteSamAccess, new SecurityPolicyStringValue("O:BAG:BAD:(A;;RC;;;BA)"),
                new SecurityPolicyStringValue("O:BAG:BAD:(A;;RC;;;BA)(A;;RC;;;BU)"), new SecurityPolicyStringValue("O:BAG:BAD:(A;;RC;;;BA)(A;;RC;;;SY)")),
        })
        {
            SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-start-value-option-" + name);
            SecpolProviderSandbox.SeedTemplate(policy, "[Registry Values]");
            var reader = new OptionsReader(entryId) { Value = before };
            var provider = new SecurityOptionsPolicyProvider(policy, effectiveReader: reader);
            SecurityPolicyFamilySnapshot opened = await SecpolProviderSandbox.ReadAsync(provider);
            string template = SecpolProviderSandbox.TemplateText(policy);
            reader.Value = after;
            SecurityPolicyApplyResult refused = await SecpolProviderSandbox.ApplyAsync(provider, opened.Revision, Edit(opened, entryId, edited));
            bool unchanged = SecpolProviderSandbox.TemplateText(policy) == template;
            SecurityPolicyFamilySnapshot? latest = refused.RefreshedSnapshots.IsDefaultOrEmpty ? null : refused.RefreshedSnapshots[^1];
            E2EResults.Record(
                "secpol.provider.start-value.security-option.changed-value-refuses-save." + name,
                refused is { Status: SecurityPolicyApplyStatus.StaleRevision, Wrote: false } && unchanged && latest is not null,
                $"{SecpolProviderSandbox.Describe(refused)}; file unchanged={unchanged}; new snapshot={latest is not null}.");

            SecurityPolicyFamilySnapshot again = latest ?? opened;
            SecurityPolicyApplyResult saved = await SecpolProviderSandbox.ApplyAsync(provider, again.Revision, Edit(again, entryId, edited));
            SecurityPolicyFamilySnapshot defined = await SecpolProviderSandbox.ReadAsync(provider);
            reader.Value = before;
            SecurityPolicyApplyResult definedSaved = await SecpolProviderSandbox.ApplyAsync(provider, defined.Revision, Edit(defined, entryId, after));
            E2EResults.Record(
                "secpol.provider.start-value.security-option.next-and-defined-saves." + name,
                saved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } &&
                    definedSaved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true },
                $"next save: {SecpolProviderSandbox.Describe(saved)}; defined row: {SecpolProviderSandbox.Describe(definedSaved)}.");

            SandboxGpoStorePolicy samePolicy = SecpolProviderSandbox.Create("provider-start-value-option-same-" + name);
            SecpolProviderSandbox.SeedTemplate(samePolicy, "[Registry Values]");
            var sameReader = new OptionsReader(entryId) { Value = before };
            var sameProvider = new SecurityOptionsPolicyProvider(samePolicy, effectiveReader: sameReader);
            SecurityPolicyFamilySnapshot sameOpened = await SecpolProviderSandbox.ReadAsync(sameProvider);
            sameReader.Value = SameParts(before);
            SecurityPolicyApplyResult sameSaved = await SecpolProviderSandbox.ApplyAsync(sameProvider, sameOpened.Revision, Edit(sameOpened, entryId, edited));
            E2EResults.Record(
                "secpol.provider.start-value.security-option.same-value-is-saved." + name,
                sameSaved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true },
                SecpolProviderSandbox.Describe(sameSaved));
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A save replaced a value in force that changed after the page was read.");
    }

    /// <summary>The change that a sheet sends for an edit which started from the snapshot.</summary>
    private static SecurityPolicySetValueChange Edit(SecurityPolicyFamilySnapshot opened, string entryId, SecurityPolicyValue value) =>
        new(entryId, value) { StartedFrom = SecpolProviderSandbox.Find(opened, entryId).Entry!.Effective };

    private static SecurityPolicyPrincipalListValue Accounts(params string[] sids) => new([.. sids.Select(sid => new SecurityPolicyPrincipal(sid))]);

    private static SecurityPolicyStringListValue Texts(params string[] items) => new(items);

    /// <summary>A second object with the same items, because the provider makes a new one on each read.</summary>
    private static SecurityPolicyValue SameParts(SecurityPolicyValue value) =>
        value is SecurityPolicyStringListValue list ? new SecurityPolicyStringListValue([.. list.Values]) : value;

    private static UserRightsNativeEnumerationResult Known(params string[] sids) =>
        sids.Length == 0 ? new(0x8000001A, 259, []) : new(0, 0, [.. sids.Select(sid => new UserRightsNativeAccount(sid, null))]);

    private static string Sids(SecurityPolicyValue? value) =>
        value is SecurityPolicyPrincipalListValue list ? string.Join(",", list.Principals.Select(principal => principal.Sid)) : "not known";

    private static string Line(SandboxGpoStorePolicy policy, string right) =>
        SecpolProviderSandbox.TemplateText(policy).Split("\r\n").FirstOrDefault(text => text.StartsWith(right, StringComparison.Ordinal)) ?? "none";

    /// <summary>The holders of each right. A right that is not set has none.</summary>
    private sealed class RightsReader : IUserRightsNativeReaderForE2E
    {
        private readonly Dictionary<string, UserRightsNativeEnumerationResult> _results = new(StringComparer.Ordinal);

        public UserRightsNativeEnumerationResult this[string rightName]
        {
            set => _results[rightName] = value;
        }

        public UserRightsNativeEnumerationResult EnumerateAccountsWithUserRight(string rightName) =>
            _results.TryGetValue(rightName, out UserRightsNativeEnumerationResult? result) ? result : Known();
    }

    private sealed class AuditReader : IAdvancedAuditNativeReaderForE2E
    {
        public required string Sddl { get; set; }

        public AdvancedAuditNativePolicyEntry[] QuerySystemPolicy(Guid[] subcategoryGuids) =>
            [.. subcategoryGuids.Select(guid => new AdvancedAuditNativePolicyEntry(guid, 0))];

        public byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind)
        {
            RawAcl acl = new RawSecurityDescriptor(Sddl).SystemAcl!;
            var bytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(bytes, 0);
            return bytes;
        }
    }

    private sealed class OptionsReader(string entryId) : ISecurityOptionsEffectiveReaderForE2E
    {
        public required SecurityPolicyValue Value { get; set; }

        public SecurityOptionsEffectiveObservation Read(SecurityOptionsSetting setting, CancellationToken cancellationToken) =>
            new(setting.EntryId == entryId ? SecurityPolicyEffectiveValue.Available(Value) : SecurityPolicyEffectiveValue.Unknown);
    }
}
#endif
