#if BWC_E2E
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.AuditPolicies;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AdvancedAudit;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Meaning of the audit.csv numbers and saves with a failed effective read
/// (docs/failure-modes/secpol-advanced-audit-provider.md).
/// </summary>
[TestClass]
public sealed class SecpolProviderAdvancedAuditTests
{
    private const string Header = "Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting,Setting Value";
    private const string AccountLockout = "{0CCE9217-69AE-11D9-BED3-505054503030}";
    private const string Logoff = "{0CCE9216-69AE-11D9-BED3-505054503030}";
    private const string Logon = "{0CCE9215-69AE-11D9-BED3-505054503030}";
    private const string FileEntryId = "global-object-access-audit.file";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_NoAuditingIsValueZero()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-audit-value-zero");
        Seed(policy, $"PC,System,Account Lockout,{AccountLockout},No Auditing,,0", $"PC,System,Logoff,{Logoff},No Auditing,,4", $"PC,System,Logon,{Logon},Success,,1");
        var provider = new AdvancedAuditPolicyProvider(policy, null, new AuditReader());
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);

        SecurityPolicyEntryReadOutcome zero = Find(snapshot, AccountLockout);
        SecurityPolicyEntryReadOutcome four = Find(snapshot, Logoff);
        E2EResults.Record(
            "secpol.provider.advanced-audit.value-zero-is-no-auditing",
            zero is { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Value: SecurityPolicyEnumValue { ValueId: "none" } },
            SecpolProviderSandbox.Describe(zero));
        E2EResults.Record(
            "secpol.provider.advanced-audit.value-four-is-not-configured",
            four is { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Status: SecurityPolicyConfiguredValueStatus.NotConfigured },
            SecpolProviderSandbox.Describe(four));

        // The effective numbers belong to another interface: there 0 and 4 both mean that nothing is audited.
        E2EResults.Record(
            "secpol.provider.advanced-audit.effective-no-auditing",
            zero.Entry?.Effective.Value is SecurityPolicyEnumValue { ValueId: "none" } && four.Entry?.Effective.Value is SecurityPolicyEnumValue { ValueId: "none" },
            $"{SecpolProviderSandbox.Describe(zero)}; {SecpolProviderSandbox.Describe(four)}");
        E2EResults.Record(
            "secpol.provider.advanced-audit.no-unchanged-choice",
            zero.Entry?.Definition.Constraint is SecurityPolicyEnumConstraint choices &&
                choices.AllowedValueIds.Order(StringComparer.Ordinal).SequenceEqual(["failure", "none", "success", "success-and-failure"], StringComparer.Ordinal),
            $"Choices: {string.Join(",", (zero.Entry?.Definition.Constraint as SecurityPolicyEnumConstraint)?.AllowedValueIds ?? [])}.");

        SecurityPolicyApplyResult applied = await SecpolProviderSandbox.ApplyAsync(
            provider,
            snapshot.Revision,
            new SecurityPolicySetValueChange(AdvancedAuditPolicyProvider.GetEntryId(Logon), new SecurityPolicyEnumValue("none")));
        string row = File.ReadAllLines(GpoFileNames.AdvancedAuditPolicyPath(policy.GpoRoot)).Single(line => line.Contains(Logon, StringComparison.OrdinalIgnoreCase));
        SecurityPolicyEntryReadOutcome saved = Find(await SecpolProviderSandbox.ReadAsync(provider), Logon);
        E2EResults.Record(
            "secpol.provider.advanced-audit.no-auditing-writes-zero",
            applied is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } && row.EndsWith(",,0", StringComparison.Ordinal) &&
                saved.Entry?.Configured.Value is SecurityPolicyEnumValue { ValueId: "none" },
            $"{SecpolProviderSandbox.Describe(applied)}; row={row}; {SecpolProviderSandbox.Describe(saved)}");

        SecurityPolicyApplyResult unchanged = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(AdvancedAuditPolicyProvider.GetEntryId(Logon), new SecurityPolicyEnumValue("unchanged")));
        E2EResults.Record(
            "secpol.provider.advanced-audit.unchanged-is-refused",
            unchanged is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false },
            SecpolProviderSandbox.Describe(unchanged));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The numbers of audit.csv have another meaning than in Windows.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_FailedEffectiveReadDoesNotBlockSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-audit-effective-denied");
        Seed(policy, $"PC,System,Logoff,{Logoff},Success,,1", $"PC,System,Logoff,{Logoff},Failure,,2");
        var system = new AdvancedAuditPolicyProvider(policy, null, new AuditReader { Error = 1314 });
        SecurityPolicyFamilySnapshot before = await SecpolProviderSandbox.ReadAsync(system);
        SecurityPolicyApplyResult saved = await SecpolProviderSandbox.ApplyAsync(
            system,
            before.Revision,
            new SecurityPolicySetValueChange(AdvancedAuditPolicyProvider.GetEntryId(Logon), new SecurityPolicyEnumValue("success")));
        SecurityPolicyFamilySnapshot after = await SecpolProviderSandbox.ReadAsync(system);
        E2EResults.Record(
            "secpol.provider.advanced-audit.save-with-failed-effective-read",
            saved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } &&
                Find(after, Logon).Entry is { Configured.Value: SecurityPolicyEnumValue { ValueId: "success" }, Effective.Availability: SecurityPolicyEffectiveValueAvailability.Denied },
            $"{SecpolProviderSandbox.Describe(saved)}; {SecpolProviderSandbox.Describe(Find(after, Logon))}");

        byte[] file = File.ReadAllBytes(GpoFileNames.AdvancedAuditPolicyPath(policy.GpoRoot));
        SecurityPolicyApplyResult duplicate = await SecpolProviderSandbox.ApplyAsync(
            system,
            after.Revision,
            new SecurityPolicySetValueChange(AdvancedAuditPolicyProvider.GetEntryId(Logoff), new SecurityPolicyEnumValue("success")));
        E2EResults.Record(
            "secpol.provider.advanced-audit.broken-file-row-is-still-refused",
            duplicate is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false } &&
                file.AsSpan().SequenceEqual(File.ReadAllBytes(GpoFileNames.AdvancedAuditPolicyPath(policy.GpoRoot))),
            SecpolProviderSandbox.Describe(duplicate));

        var global = new GlobalObjectAccessAuditPolicyProvider(policy, null, new AuditReader { Error = 5 });
        SecurityPolicyApplyResult globalSaved = await SecpolProviderSandbox.ApplyAsync(
            global,
            (await SecpolProviderSandbox.ReadAsync(global)).Revision,
            new SecurityPolicySetValueChange(FileEntryId, new SecurityPolicyStringValue("S:(AU;SA;FA;;;WD)")));
        E2EResults.Record(
            "secpol.provider.global-object-access.save-with-failed-effective-read",
            globalSaved is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true },
            SecpolProviderSandbox.Describe(globalSaved));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A failed effective read blocked a save of the local audit policy.");
    }

    private static SecurityPolicyEntryReadOutcome Find(SecurityPolicyFamilySnapshot snapshot, string subcategory) =>
        SecpolProviderSandbox.Find(snapshot, AdvancedAuditPolicyProvider.GetEntryId(subcategory));

    private static void Seed(SandboxGpoStorePolicy policy, params string[] rows) =>
        SecpolProviderSandbox.Write(
            policy,
            GpoFileNames.AdvancedAuditPolicyPath(policy.GpoRoot),
            Encoding.UTF8.GetBytes(string.Join("\r\n", [Header, .. rows, string.Empty])));

    /// <summary>"Account Lockout" returns the native number 0 and every other subcategory 4, or every call fails.</summary>
    private sealed class AuditReader : IAdvancedAuditNativeReaderForE2E
    {
        public int Error { get; init; }

        public AdvancedAuditNativePolicyEntry[] QuerySystemPolicy(Guid[] subcategoryGuids) => Error != 0
            ? throw new AdvancedAuditNativeWin32Exception(Error)
            : [.. subcategoryGuids.Select(guid => new AdvancedAuditNativePolicyEntry(guid, guid == Guid.Parse(AccountLockout) ? 0u : 4u))];

        public byte[]? QueryGlobalSacl(AdvancedAuditGlobalSaclKind kind) => Error != 0 ? throw new AdvancedAuditNativeWin32Exception(Error) : null;
    }
}
#endif
