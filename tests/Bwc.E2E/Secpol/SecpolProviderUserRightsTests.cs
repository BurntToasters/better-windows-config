#if BWC_E2E
using System.Collections.Immutable;
using System.Security.Principal;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.UserRights;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// User right answers that the sheet starts from
/// (docs/failure-modes/secpol-user-rights-provider.md, F33 to F35).
/// </summary>
[TestClass]
public sealed class SecpolProviderUserRightsTests
{
    private const string AdministratorsSid = "S-1-5-32-544";
    private const string UnknownSid = "S-1-5-21-1111111111-2222222222-3333333333-4444";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_ConfiguredUserRightsHaveAccountNames()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-user-right-names");
        SecpolProviderSandbox.SeedTemplate(policy, "[Privilege Rights]", $"SeDebugPrivilege = *{AdministratorsSid},*{UnknownSid}");
        var provider = new UserRightsPolicyProvider(policy, null, new RightsReader());
        string entryId = UserRightsPolicyProvider.GetEntryId("SeDebugPrivilege");
        string expectedName = new SecurityIdentifier(AdministratorsSid).Translate(typeof(NTAccount)).Value;

        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SecurityPolicyEntryReadOutcome outcome = SecpolProviderSandbox.Find(snapshot, entryId);
        ImmutableArray<SecurityPolicyPrincipal> principals = Configured(outcome);
        E2EResults.Record(
            "secpol.provider.user-rights.configured-names",
            principals is [{ Sid: AdministratorsSid, UnresolvedName: null }, { Sid: UnknownSid, DisplayName: null, UnresolvedName: null }] &&
                principals[0].DisplayName == expectedName && outcome.Status == SecurityPolicyEntryReadStatus.Read,
            $"row={outcome.Status}; names={string.Join(" | ", principals.Select(principal => $"{principal.Sid}={principal.DisplayName ?? "none"}"))}.");

        SecurityPolicyApplyResult applied = await SecpolProviderSandbox.ApplyAsync(
            provider,
            snapshot.Revision,
            new SecurityPolicySetValueChange(entryId, new SecurityPolicyPrincipalListValue([principals[0]])));
        string line = SecpolProviderSandbox.TemplateText(policy).Split("\r\n").Single(text => text.StartsWith("SeDebugPrivilege", StringComparison.Ordinal));
        E2EResults.Record(
            "secpol.provider.user-rights.save-writes-sid",
            applied.Status == SecurityPolicyApplyStatus.Complete && line.Replace(" ", string.Empty, StringComparison.Ordinal) == $"SeDebugPrivilege=*{AdministratorsSid}",
            $"{SecpolProviderSandbox.Describe(applied)}; line={line}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "Configured accounts were not shown by name.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_UserRightTellsDefinedEmptyFromNotDefined()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-user-right-definition");
        SecpolProviderSandbox.SeedTemplate(
            policy,
            "[Privilege Rights]",
            "SeTcbPrivilege = ",
            $"SeDebugPrivilege = *{AdministratorsSid}",
            $"SeShutdownPrivilege = *{AdministratorsSid}",
            "SeShutdownPrivilege = *S-1-5-32-545");
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(new UserRightsPolicyProvider(policy, null, new RightsReader()));

        foreach ((string right, string expected) in new[]
        {
            ("SeInteractiveLogonRight", "NotDefined; holders=S-1-5-32-544,S-1-5-32-545; start=S-1-5-32-544,S-1-5-32-545"),
            ("SeCreateTokenPrivilege", "NotDefined; holders=; start="),
            ("SeBackupPrivilege", "NotDefined; holders=not known; start=not known"),
            ("SeTcbPrivilege", "Defined; holders=; start="),
            ("SeDebugPrivilege", "Defined; holders=; start=S-1-5-32-544"),
            ("SeShutdownPrivilege", "Unknown; holders=; start=not known"),
        })
        {
            SecurityPolicyEntryReadOutcome outcome = SecpolProviderSandbox.Find(snapshot, UserRightsPolicyProvider.GetEntryId(right));
            UserRightAssignment assignment = UserRightsPolicyProvider.GetAssignment(outcome.Entry!);
            string actual = $"{assignment.Definition}; holders={Sids(assignment.CurrentHolders)}; start={Sids(assignment.StartingAccounts)}";
            E2EResults.Record($"secpol.provider.user-rights.assignment.{right}", actual == expected, $"expected {expected}; got {actual}; {outcome.Status}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The sheet cannot tell which accounts a right starts from.");
    }

    private static string Sids(ImmutableArray<SecurityPolicyPrincipal>? accounts) =>
        accounts is { } known ? string.Join(",", known.Select(account => account.Sid)) : "not known";

    private static ImmutableArray<SecurityPolicyPrincipal> Configured(SecurityPolicyEntryReadOutcome outcome) =>
        (outcome.Entry?.Configured.Value as SecurityPolicyPrincipalListValue)?.Principals ?? [];

    /// <summary>
    /// Two accounts hold "Allow log on locally", nobody holds "Create a token object", and one right cannot be read.
    /// </summary>
    private sealed class RightsReader : IUserRightsNativeReaderForE2E
    {
        public UserRightsNativeEnumerationResult EnumerateAccountsWithUserRight(string rightName) => rightName switch
        {
            "SeInteractiveLogonRight" => new(0, 0, [new(AdministratorsSid, "Administrators"), new("S-1-5-32-545", "Users")]),
            "SeBackupPrivilege" => new(0xC0000022, 5, []),
            _ => new(0x8000001A, 259, []),
        };
    }
}
#endif
