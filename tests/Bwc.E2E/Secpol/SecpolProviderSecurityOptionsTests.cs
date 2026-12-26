#if BWC_E2E
using System.Globalization;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SecurityOptions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Documented ranges and defaults of Security Options
/// (docs/failure-modes/secpol-security-options.md, F100 and F101).
/// </summary>
[TestClass]
public sealed class SecpolProviderSecurityOptionsTests
{
    private const string Prefix = @"registry-values:MACHINE\";
    private const string CachedLogons = Prefix + @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon\CachedLogonsCount";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_SecurityOptionRangesAreDocumentedOnes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-security-option-ranges");
        SecpolProviderSandbox.SeedTemplate(policy, "[Registry Values]");
        var provider = new SecurityOptionsPolicyProvider(policy, effectiveReader: new EffectiveReader());

        // From the Microsoft pages of these settings.
        foreach ((string entryId, long minimum, long maximum) in new[]
        {
            (CachedLogons, 0L, 50L),
            (Prefix + @"System\CurrentControlSet\Services\Netlogon\Parameters\MaximumPasswordAge", 1L, 999L),
            (Prefix + @"Software\Microsoft\Windows\CurrentVersion\Policies\System\InactivityTimeoutSecs", 0L, 599940L),
            (Prefix + @"Software\Microsoft\Windows\CurrentVersion\Policies\System\MaxDevicePasswordFailedAttempts", 0L, 999L),
            (Prefix + @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon\PasswordExpiryWarning", 0L, 999L),
            (Prefix + @"System\CurrentControlSet\Services\LanManServer\Parameters\AutoDisconnect", 0L, 99999L),
        })
        {
            string name = entryId[(entryId.LastIndexOf('\\') + 1)..];
            SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
            SecurityPolicyValueConstraint? constraint = SecpolProviderSandbox.Find(snapshot, entryId).Entry?.Definition.Constraint;
            E2EResults.Record(
                $"secpol.provider.security-options.range.{name}",
                constraint == new SecurityPolicyIntegerConstraint(minimum, maximum),
                $"constraint={constraint}.");

            string before = SecpolProviderSandbox.TemplateText(policy);
            SecurityPolicyApplyResult above = await Apply(provider, entryId, maximum + 1);
            SecurityPolicyApplyResult below = await Apply(provider, entryId, minimum - 1);
            bool unchanged = SecpolProviderSandbox.TemplateText(policy) == before;
            SecurityPolicyApplyResult first = await Apply(provider, entryId, minimum);
            SecurityPolicyApplyResult last = await Apply(provider, entryId, maximum);
            E2EResults.Record(
                $"secpol.provider.security-options.range-is-checked.{name}",
                above is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false } &&
                    below is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false } && unchanged &&
                    first.Status == SecurityPolicyApplyStatus.Complete && last.Status == SecurityPolicyApplyStatus.Complete,
                $"{(maximum + 1).ToString(CultureInfo.InvariantCulture)}: {above.Status}; {(minimum - 1).ToString(CultureInfo.InvariantCulture)}: {below.Status}; no write={unchanged}; ends of the range: {first.Status}/{last.Status}.");
        }

        SandboxGpoStorePolicy odd = SecpolProviderSandbox.Create("provider-security-option-odd-value");
        SecpolProviderSandbox.SeedTemplate(odd, "[Registry Values]", CachedLogons["registry-values:".Length..] + "=1,\"5000\"");
        var oddProvider = new SecurityOptionsPolicyProvider(odd, effectiveReader: new EffectiveReader());
        SecurityPolicyFamilySnapshot oddSnapshot = await SecpolProviderSandbox.ReadAsync(oddProvider);
        SecurityPolicyEntryReadOutcome oddRow = SecpolProviderSandbox.Find(oddSnapshot, CachedLogons);
        SecurityPolicyApplyResult removed = await SecpolProviderSandbox.ApplyAsync(oddProvider, oddSnapshot.Revision, new SecurityPolicyRemoveValueChange(CachedLogons));
        E2EResults.Record(
            "secpol.provider.security-options.odd-value-stays-visible",
            oddRow.Entry?.Configured.Value == new SecurityPolicyIntegerValue(5000) && removed.Status == SecurityPolicyApplyStatus.Complete,
            $"{SecpolProviderSandbox.Describe(oddRow)}; remove: {SecpolProviderSandbox.Describe(removed)}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A Security Option accepts a number outside its documented range.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_SecurityOptionDefaultDescriptorIsDocumented()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-security-option-default-descriptor");
        SecpolProviderSandbox.SeedTemplate(policy, "[Registry Values]");
        var provider = new SecurityOptionsPolicyProvider(policy, effectiveReader: new EffectiveReader());

        // The default of Windows 10 1607 and later, from the Microsoft page of this setting.
        const string RemoteSam = Prefix + @"System\CurrentControlSet\Control\Lsa\RestrictRemoteSAM";
        const string Documented = "O:SYG:SYD:(A;;RC;;;BA)";
        string[] defaults = SecurityOptionsPolicyProvider.SupportedSettings
            .Where(setting => setting.DefaultSecurityDescriptor is not null)
            .Select(setting => setting.EntryId + "=" + setting.DefaultSecurityDescriptor)
            .ToArray();
        E2EResults.Record(
            "secpol.provider.security-options.default-descriptors",
            defaults.SequenceEqual([RemoteSam + "=" + Documented]),
            string.Join("; ", defaults));

        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SecurityPolicyEntryReadOutcome row = SecpolProviderSandbox.Find(snapshot, RemoteSam);
        E2EResults.Record(
            "secpol.provider.security-options.default-descriptor-is-not-a-value",
            row.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured && row.Entry.Effective.Value is null,
            SecpolProviderSandbox.Describe(row));

        SecurityPolicyApplyResult saved = await SecpolProviderSandbox.ApplyAsync(
            provider, snapshot.Revision, new SecurityPolicySetValueChange(RemoteSam, new SecurityPolicyStringValue(Documented)));
        E2EResults.Record(
            "secpol.provider.security-options.default-descriptor-can-be-saved",
            saved.Status == SecurityPolicyApplyStatus.Complete &&
                SecpolProviderSandbox.TemplateText(policy).Contains("RestrictRemoteSAM = 1,\"" + Documented + "\"", StringComparison.OrdinalIgnoreCase),
            SecpolProviderSandbox.Describe(saved));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The default security descriptor of a Security Option is not the documented one.");
    }

    private static async Task<SecurityPolicyApplyResult> Apply(SecurityOptionsPolicyProvider provider, string entryId, long value) =>
        await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(entryId, new SecurityPolicyIntegerValue(value)));

    private sealed class EffectiveReader : ISecurityOptionsEffectiveReaderForE2E
    {
        public SecurityOptionsEffectiveObservation Read(SecurityOptionsSetting setting, CancellationToken cancellationToken) =>
            new(SecurityPolicyEffectiveValue.Unknown);
    }
}
#endif
