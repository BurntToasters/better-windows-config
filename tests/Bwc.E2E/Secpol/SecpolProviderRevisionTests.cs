#if BWC_E2E
using System.Collections.Immutable;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;
using Bwc.SecurityPolicy.AdvancedAudit;
using Bwc.SecurityPolicy.BasicAudit;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.SecurityPolicy.UserRights;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// An edit is stale only when the local policy changed. A policy refresh changes the effective values and must not
/// throw the next edit away (docs/failure-modes/secpol-account-policies.md, AC21). A save that was undone says so
/// (docs/failure-modes/secpol.md, C13).
/// </summary>
[TestClass]
public sealed class SecpolProviderRevisionTests
{
    private const string AuditSubcategory = "{0CCE9217-69AE-11D9-BED3-505054503030}";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_EffectiveChangeKeepsNextLocalEdit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        foreach (FamilyCase item in Cases("effective"))
        {
            SecurityPolicyFamilySnapshot before = await SecpolProviderSandbox.ReadAsync(item.Provider);
            item.ChangeEffective?.Invoke();
            SecurityPolicyFamilySnapshot after = await SecpolProviderSandbox.ReadAsync(item.Provider);

            // The account and basic audit providers read this computer, so their effective part is changed in the text.
            string expected = item.ChangeEffective is null ? WithOtherEffectivePart(before.Revision) : before.Revision;
            SecurityPolicyApplyResult applied = await SecpolProviderSandbox.ApplyAsync(item.Provider, expected, item.Edit);
            E2EResults.Record(
                $"secpol.provider.{item.Name}.effective-change-keeps-next-edit",
                applied is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true },
                SecpolProviderSandbox.Describe(applied));
            E2EResults.Record(
                $"secpol.provider.{item.Name}.effective-change-changes-revision",
                item.ChangeEffective is null || after.Revision != before.Revision,
                $"Revision changed={after.Revision != before.Revision}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A change of effective values alone refused a local edit.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_LocalChangeRefusesStaleEdit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        foreach (FamilyCase item in Cases("local"))
        {
            SecurityPolicyFamilySnapshot before = await SecpolProviderSandbox.ReadAsync(item.Provider);
            SecurityPolicyApplyResult first = await SecpolProviderSandbox.ApplyAsync(item.Provider, before.Revision, item.Edit);
            byte[] saved = File.ReadAllBytes(item.LocalFile);

            SecurityPolicyApplyResult stale = await SecpolProviderSandbox.ApplyAsync(item.Provider, before.Revision, item.OtherEdit);
            string localPart = before.Revision.Split('.')[0];
            string effectivePart = before.Revision[localPart.Length..];
            SecurityPolicyApplyResult noLocalPart = await SecpolProviderSandbox.ApplyAsync(item.Provider, effectivePart.Length == 0 ? "." : effectivePart, item.OtherEdit);
            bool unchanged = saved.AsSpan().SequenceEqual(File.ReadAllBytes(item.LocalFile));
            E2EResults.Record(
                $"secpol.provider.{item.Name}.local-change-is-stale",
                first.Status == SecurityPolicyApplyStatus.Complete && !stale.Wrote && !noLocalPart.Wrote && unchanged &&
                    stale.Status == SecurityPolicyApplyStatus.StaleRevision &&
                    noLocalPart.Status == SecurityPolicyApplyStatus.StaleRevision,
                $"first edit: {SecpolProviderSandbox.Describe(first)}; old revision: {SecpolProviderSandbox.Describe(stale)}; no local part: {SecpolProviderSandbox.Describe(noLocalPart)}; file unchanged={unchanged}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A stale edit was written over a newer local policy.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_RestoredFilesAreReported()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        // Software Restriction Policies are saved by a store that does not restore its files.
        foreach (FamilyCase item in Cases("restored").Where(item => item.Name != "software-restriction"))
        {
            SecurityPolicyFamilySnapshot before = await SecpolProviderSandbox.ReadAsync(item.Provider);
            SecurityPolicyApplyResult first = await SecpolProviderSandbox.ApplyAsync(item.Provider, before.Revision, item.Edit);
            byte[] saved = File.ReadAllBytes(item.LocalFile);
            string revision = (await SecpolProviderSandbox.ReadAsync(item.Provider)).Revision;

            SecurityPolicyApplyResult failed;
            using (File.Open(GpoFileNames.GptIniPath(item.GpoRoot), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                failed = await SecpolProviderSandbox.ApplyAsync(item.Provider, revision, item.OtherEdit);
            }

            bool unchanged = saved.AsSpan().SequenceEqual(File.ReadAllBytes(item.LocalFile));
            SecurityPolicyApplyResult again = await SecpolProviderSandbox.ApplyAsync(item.Provider, revision, item.OtherEdit);
            E2EResults.Record(
                $"secpol.provider.{item.Name}.restored-files-are-reported",
                first is { Status: SecurityPolicyApplyStatus.Complete, RolledBack: false } && unchanged &&
                    failed is { Status: SecurityPolicyApplyStatus.PartialFailure, RolledBack: true, Error: not null } &&
                    again is { Status: SecurityPolicyApplyStatus.Complete, RolledBack: false },
                $"first edit: {SecpolProviderSandbox.Describe(first)}; locked gpt.ini: {SecpolProviderSandbox.Describe(failed)}, restored={failed.RolledBack}; file unchanged={unchanged}; again: {SecpolProviderSandbox.Describe(again)}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A save that was undone does not say that the old files are back.");
    }

    private static string WithOtherEffectivePart(string revision)
    {
        int separator = revision.IndexOf('.', StringComparison.Ordinal);
        return separator < 0 ? new string('0', revision.Length) : revision[..(separator + 1)] + new string('0', revision.Length - separator - 1);
    }

    private static IEnumerable<FamilyCase> Cases(string test)
    {
        SandboxGpoStorePolicy password = SecpolProviderSandbox.Create($"provider-revision-{test}-password");
        SecpolProviderSandbox.SeedTemplate(password, "[System Access]", "MinimumPasswordAge = 1", "MaximumPasswordAge = 42", "PasswordHistorySize = 5");
        yield return new FamilyCase(
            "account-password",
            new AccountPolicyProvider(SecurityPolicyFamily.AccountPassword, password),
            password.GpoRoot,
            GpoFileNames.SecurityTemplatePath(password.GpoRoot),
            null,
            Set("password.enforce-history", new SecurityPolicyIntegerValue(6)),
            Set("password.enforce-history", new SecurityPolicyIntegerValue(7)));

        SandboxGpoStorePolicy lockout = SecpolProviderSandbox.Create($"provider-revision-{test}-lockout");
        SecpolProviderSandbox.SeedTemplate(lockout, "[System Access]", "LockoutBadCount = 5", "ResetLockoutCount = 10", "LockoutDuration = 10");
        yield return new FamilyCase(
            "account-lockout",
            new AccountPolicyProvider(SecurityPolicyFamily.AccountLockout, lockout),
            lockout.GpoRoot,
            GpoFileNames.SecurityTemplatePath(lockout.GpoRoot),
            null,
            Set("lockout.threshold", new SecurityPolicyIntegerValue(6)),
            Set("lockout.threshold", new SecurityPolicyIntegerValue(7)));

        SandboxGpoStorePolicy basicAudit = SecpolProviderSandbox.Create($"provider-revision-{test}-basic-audit");
        SecpolProviderSandbox.SeedTemplate(basicAudit, "[Event Audit]", "AuditLogonEvents = 1");
        yield return new FamilyCase(
            "basic-audit",
            new BasicAuditPolicyProvider(basicAudit),
            basicAudit.GpoRoot,
            GpoFileNames.SecurityTemplatePath(basicAudit.GpoRoot),
            null,
            Set("basic-audit.logon-events", new SecurityPolicyEnumValue("failure")),
            Set("basic-audit.logon-events", new SecurityPolicyEnumValue("none")));

        SandboxGpoStorePolicy rights = SecpolProviderSandbox.Create($"provider-revision-{test}-user-rights");
        SecpolProviderSandbox.SeedTemplate(rights, "[Privilege Rights]", "SeDebugPrivilege = *S-1-5-32-544");
        var rightsReader = new RightsReader();
        yield return new FamilyCase(
            "user-rights",
            new UserRightsPolicyProvider(rights, null, rightsReader),
            rights.GpoRoot,
            GpoFileNames.SecurityTemplatePath(rights.GpoRoot),
            () => rightsReader.Sid = "S-1-5-32-545",
            Set(UserRightsPolicyProvider.GetEntryId("SeDebugPrivilege"), Principals("S-1-5-32-551")),
            Set(UserRightsPolicyProvider.GetEntryId("SeDebugPrivilege"), Principals("S-1-5-32-544")));

        SandboxGpoStorePolicy advancedAudit = SecpolProviderSandbox.Create($"provider-revision-{test}-advanced-audit");
        var auditReader = new AuditReader();
        string auditEntryId = AdvancedAuditPolicyProvider.GetEntryId(AuditSubcategory);
        yield return new FamilyCase(
            "advanced-audit",
            new AdvancedAuditPolicyProvider(advancedAudit, null, auditReader),
            advancedAudit.GpoRoot,
            GpoFileNames.AdvancedAuditPolicyPath(advancedAudit.GpoRoot),
            () => auditReader.Flags = 2,
            Set(auditEntryId, new SecurityPolicyEnumValue("success")),
            Set(auditEntryId, new SecurityPolicyEnumValue("failure")));

        SandboxGpoStorePolicy globalAudit = SecpolProviderSandbox.Create($"provider-revision-{test}-global-audit");
        var saclReader = new AuditReader();
        yield return new FamilyCase(
            "global-object-access",
            new GlobalObjectAccessAuditPolicyProvider(globalAudit, null, saclReader),
            globalAudit.GpoRoot,
            GpoFileNames.AdvancedAuditPolicyPath(globalAudit.GpoRoot),
            () => saclReader.EmptyAcl = true,
            Set("global-object-access-audit.file", new SecurityPolicyStringValue("S:(AU;SA;FA;;;WD)")),
            Set("global-object-access-audit.file", new SecurityPolicyStringValue("S:(AU;FA;FA;;;WD)")));

        SandboxGpoStorePolicy restriction = SecpolProviderSandbox.Create($"provider-revision-{test}-software-restriction");
        SecpolProviderSandbox.SeedPol(restriction, PolDocument.Create());
        var saferReader = new SaferReader();
        yield return new FamilyCase(
            "software-restriction",
            new SoftwareRestrictionPolicyProvider(restriction, null, saferReader),
            restriction.GpoRoot,
            GpoFileNames.PolPath(restriction.GpoRoot, GpoSide.Machine),
            () => saferReader.DefaultLevel = 0,
            Set(SoftwareRestrictionPolicyProvider.DefaultLevelEntryId, new SecurityPolicyEnumValue("disallowed")),
            Set(SoftwareRestrictionPolicyProvider.DefaultLevelEntryId, new SecurityPolicyEnumValue("unrestricted")));
    }

    private static SecurityPolicySetValueChange Set(string entryId, SecurityPolicyValue value) => new(entryId, value);

    private static SecurityPolicyPrincipalListValue Principals(params string[] sids) =>
        new([.. sids.Select(sid => new SecurityPolicyPrincipal(sid))]);

    private sealed record FamilyCase(
        string Name,
        ISecurityPolicyProvider Provider,
        string GpoRoot,
        string LocalFile,
        Action? ChangeEffective,
        SecurityPolicyEntryChange Edit,
        SecurityPolicyEntryChange OtherEdit);

    private sealed class RightsReader : IUserRightsNativeReaderForE2E
    {
        public string Sid { get; set; } = "S-1-5-32-544";

        public UserRightsNativeEnumerationResult EnumerateAccountsWithUserRight(string rightName) =>
            new(0, 0, [new UserRightsNativeAccount(Sid, null)]);
    }

    private sealed class AuditReader : IAdvancedAuditNativeReaderForE2E
    {
        public uint Flags { get; set; } = 1;

        public bool EmptyAcl { get; set; }

        public AdvancedAuditNativePolicyEntry[] QuerySystemPolicy(Guid[] subcategoryGuids) =>
            [.. subcategoryGuids.Select(guid => new AdvancedAuditNativePolicyEntry(guid, Flags))];

        public byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind) => EmptyAcl ? [2, 0, 8, 0, 0, 0, 0, 0] : null;
    }

    private sealed class SaferReader : ISoftwareRestrictionEffectiveReaderForE2E
    {
        public uint DefaultLevel { get; set; } = 0x40000;

        public SoftwareRestrictionPolicyNativeSnapshot Read(CancellationToken cancellationToken) => new(
            [0, 0x40000],
            false,
            DefaultLevel,
            true,
            0,
            0,
            false,
            ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure>.Empty);
    }
}
#endif
