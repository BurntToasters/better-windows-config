#if BWC_E2E
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Account policy answers that the sheet needs to show a clear text
/// (docs/failure-modes/secpol-account-policies.md).
/// </summary>
[TestClass]
public sealed class SecpolProviderAccountPolicyTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_BrokenTemplateLineIsAFailedRow()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-account-broken-line");
        SecpolProviderSandbox.SeedTemplate(
            policy,
            "[System Access]",
            "MinimumPasswordLength = abc",
            "PasswordHistorySize = 5",
            "PasswordHistorySize = 6",
            "MaximumPasswordAge = 42",
            "PasswordComplexity = 1");
        string before = SecpolProviderSandbox.TemplateText(policy);
        var provider = new AccountPolicyProvider(SecurityPolicyFamily.AccountPassword, policy);
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);

        foreach ((string entryId, SecurityPolicyValue value) in new (string, SecurityPolicyValue)[]
        {
            ("password.minimum-length", new SecurityPolicyIntegerValue(8)),
            ("password.enforce-history", new SecurityPolicyIntegerValue(8)),
        })
        {
            SecurityPolicyEntryReadOutcome outcome = SecpolProviderSandbox.Find(snapshot, entryId);
            E2EResults.Record(
                $"secpol.provider.account.broken-line-fails.{entryId}",
                outcome.Status == SecurityPolicyEntryReadStatus.Failed && outcome.Error is not null &&
                    outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Unknown,
                SecpolProviderSandbox.Describe(outcome));

            SecurityPolicyApplyResult refused = await SecpolProviderSandbox.ApplyAsync(provider, snapshot.Revision, new SecurityPolicySetValueChange(entryId, value));
            E2EResults.Record(
                $"secpol.provider.account.broken-line-edit-refused.{entryId}",
                refused is { Wrote: false, Status: SecurityPolicyApplyStatus.ValidationRefused } && SecpolProviderSandbox.TemplateText(policy) == before,
                SecpolProviderSandbox.Describe(refused));
        }

        SecurityPolicyEntryReadOutcome sibling = SecpolProviderSandbox.Find(snapshot, "password.maximum-age");
        E2EResults.Record(
            "secpol.provider.account.broken-line-keeps-siblings",
            sibling.Status == SecurityPolicyEntryReadStatus.Read &&
                sibling.Entry?.Configured.Value == new SecurityPolicyDurationValue(TimeSpan.FromDays(42)),
            SecpolProviderSandbox.Describe(sibling));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A broken template line was not shown as a failed row.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_CrossFieldRefusalNamesBothSettings()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy password = SecpolProviderSandbox.Create("provider-account-password-rules");
        SecpolProviderSandbox.SeedTemplate(password, "[System Access]", "MinimumPasswordAge = 5", "MaximumPasswordAge = 42", "MinimumPasswordLength = 8");
        var passwordProvider = new AccountPolicyProvider(SecurityPolicyFamily.AccountPassword, password);
        SandboxGpoStorePolicy lockout = SecpolProviderSandbox.Create("provider-account-lockout-rules");
        SecpolProviderSandbox.SeedTemplate(lockout, "[System Access]", "LockoutBadCount = 5", "ResetLockoutCount = 20", "LockoutDuration = 30");
        var lockoutProvider = new AccountPolicyProvider(SecurityPolicyFamily.AccountLockout, lockout);
        SandboxGpoStorePolicy broken = SecpolProviderSandbox.Create("provider-account-broken-rules");
        SecpolProviderSandbox.SeedTemplate(broken, "[System Access]", "LockoutBadCount = x", "ResetLockoutCount = 20", "LockoutDuration = 30");
        var brokenProvider = new AccountPolicyProvider(SecurityPolicyFamily.AccountLockout, broken);

        await CheckRefusal("minimum-age-too-high", passwordProvider, "password.minimum-age", Days(42),
            new(SecurityPolicyValidationErrorCode.ConstraintViolation, "password.maximum-age")
            {
                Rule = SecurityPolicyCrossFieldRule.MinimumPasswordAgeBelowMaximum,
                RelatedEntryId = "password.minimum-age",
            });
        await CheckRefusal("maximum-age-too-low", passwordProvider, "password.maximum-age", Days(5),
            new(SecurityPolicyValidationErrorCode.ConstraintViolation, "password.maximum-age")
            {
                Rule = SecurityPolicyCrossFieldRule.MinimumPasswordAgeBelowMaximum,
                RelatedEntryId = "password.minimum-age",
            });
        await CheckRefusal("long-password", passwordProvider, "password.minimum-length", new SecurityPolicyIntegerValue(15),
            new(SecurityPolicyValidationErrorCode.ConstraintViolation, "password.minimum-length")
            {
                Rule = SecurityPolicyCrossFieldRule.LongPasswordNeedsRelaxedLimit,
                RelatedEntryId = "password.relax-minimum-length-limits",
            });
        await CheckRefusal("duration-below-reset", lockoutProvider, "lockout.duration", Minutes(10),
            new(SecurityPolicyValidationErrorCode.ConstraintViolation, "lockout.duration")
            {
                Rule = SecurityPolicyCrossFieldRule.LockoutDurationNotBelowResetTime,
                RelatedEntryId = "lockout.reset-counter-after",
            });
        await CheckRefusal("reset-above-duration", lockoutProvider, "lockout.reset-counter-after", Minutes(40),
            new(SecurityPolicyValidationErrorCode.ConstraintViolation, "lockout.duration")
            {
                Rule = SecurityPolicyCrossFieldRule.LockoutDurationNotBelowResetTime,
                RelatedEntryId = "lockout.reset-counter-after",
            });
        await CheckRefusal("threshold-unknown", brokenProvider, "lockout.duration", Minutes(40),
            new(SecurityPolicyValidationErrorCode.MissingEntry, "lockout.threshold")
            {
                Rule = SecurityPolicyCrossFieldRule.LockoutTimesNeedThreshold,
                RelatedEntryId = "lockout.duration",
            });

        // One setting alone is at fault here, so there is no rule and no other setting to name.
        await CheckRefusal("plain-range", passwordProvider, "password.enforce-history", new SecurityPolicyIntegerValue(25),
            new(SecurityPolicyValidationErrorCode.ConstraintViolation, "password.enforce-history"));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A refusal did not name the rule and both settings.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_DurationRowsNameTheirUnit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-account-units");
        SecurityPolicyFamilySnapshot[] snapshots =
        [
            await SecpolProviderSandbox.ReadAsync(new AccountPolicyProvider(SecurityPolicyFamily.AccountPassword, policy)),
            await SecpolProviderSandbox.ReadAsync(new AccountPolicyProvider(SecurityPolicyFamily.AccountLockout, policy)),
        ];
        string units = string.Join(",", snapshots.SelectMany(snapshot => snapshot.Entries)
            .Where(outcome => outcome.Entry?.Definition.ValueKind == SecurityPolicyValueKind.Duration)
            .Select(outcome => $"{outcome.EntryId}={(outcome.Entry!.Definition.Constraint as SecurityPolicyDurationConstraint)?.Unit?.ToString() ?? "none"}")
            .Order(StringComparer.Ordinal));
        E2EResults.Record(
            "secpol.provider.account.duration-units",
            units == "lockout.duration=Minutes,lockout.reset-counter-after=Minutes,password.maximum-age=Days,password.minimum-age=Days",
            units);
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A length of time has no unit.");
    }

    private static async Task CheckRefusal(
        string name,
        AccountPolicyProvider provider,
        string entryId,
        SecurityPolicyValue value,
        SecurityPolicyValidationError expected)
    {
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SecurityPolicyApplyResult refused = await SecpolProviderSandbox.ApplyAsync(provider, snapshot.Revision, new SecurityPolicySetValueChange(entryId, value));
        E2EResults.Record(
            $"secpol.provider.account.refusal-reason.{name}",
            refused is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false } &&
                refused.Validation?.Errors is [SecurityPolicyValidationError error] && error == expected,
            $"{SecpolProviderSandbox.Describe(refused)}; expected {expected}; got {string.Join(" | ", refused.Validation?.Errors ?? [])}.");
    }

    private static SecurityPolicyDurationValue Days(int days) => new(TimeSpan.FromDays(days));

    private static SecurityPolicyDurationValue Minutes(int minutes) => new(TimeSpan.FromMinutes(minutes));
}
#endif
