using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

[TestClass]
public sealed class SecpolFirewallRealSaveTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewallRealSave_SandboxRehearsalRestoresExactBytesAndRefusesDivergence()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        SandboxFirewallRecoveryRehearsal.Result rehearsal =
            SandboxFirewallRecoveryRehearsal.Run(GuiGate.Config);

        E2EResults.Record(
            "secpol.firewall.real-save.rehearsal-journal-before-edit",
            rehearsal.JournalPersistedBeforeEdit && rehearsal.JournalContainsOriginalBytes,
            $"The recovery journal was flushed before edit and contains the original bytes; baseline={rehearsal.BaselineDigest}.");
        E2EResults.Record(
            "secpol.firewall.real-save.rehearsal-only-description-changed",
            rehearsal.OnlyDescriptionChanged,
            $"The synthetic local record changed from {rehearsal.BaselineDigest} to {rehearsal.EditedDigest}; sibling digest={rehearsal.SiblingDigestBefore}/{rehearsal.SiblingDigestAfter}.");
        E2EResults.Record(
            "secpol.firewall.real-save.rehearsal-exact-restore",
            rehearsal.RestoredOriginalState,
            $"Restored={rehearsal.RestoredDigest}; baseline={rehearsal.BaselineDigest}; differences=[{string.Join("; ", rehearsal.RestoreDifferences)}].");
        E2EResults.Record(
            "secpol.firewall.real-save.rehearsal-divergence-refused",
            rehearsal.DivergentRestoreRefused && rehearsal.DivergentStatePreserved,
            $"Refused={rehearsal.DivergentRestoreRefused}; divergent state before/after refusal={rehearsal.DivergentDigestBefore}/{rehearsal.DivergentDigestAfter}; differences=[{string.Join("; ", rehearsal.DivergentRestoreDifferences)}].");
        E2EResults.Note(
            "secpol.firewall.real-save.rehearsal-scope",
            $"Disposable sandbox only; durable report='{rehearsal.EvidenceArtifact}', journal proof='{rehearsal.JournalEvidenceArtifact}'. No native firewall API, real GPO path, shipping UI, marker, or elevation request was used.");

        Assert.IsTrue(
            rehearsal.JournalPersistedBeforeEdit && rehearsal.JournalContainsOriginalBytes &&
            rehearsal.OnlyDescriptionChanged && rehearsal.RestoredOriginalState &&
            rehearsal.DivergentRestoreRefused && rehearsal.DivergentStatePreserved,
            "The disposable recovery rehearsal did not prove exact restoration and fail-closed divergence handling.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewallRealSave_ReadOnlyPreflightCapturesEvidenceAndKeepsWritesBlocked()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        FirewallRealSaveReadOnlyPreflight.Result preflight =
            FirewallRealSaveReadOnlyPreflight.Capture(GuiGate.Config);
        string filterCounts = preflight.FilterCounts is null
            ? "unavailable"
            : string.Join(", ", preflight.FilterCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));
        string filterCountsAfter = preflight.FilterCountsAfter is null
            ? "unavailable"
            : string.Join(", ", preflight.FilterCountsAfter
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));

        E2EResults.Record(
            "secpol.firewall.real-save.preflight-elevated-runner-guard",
            preflight.Elevated && preflight.RunnerGuardHeld,
            $"Elevated={preflight.Elevated}; serialized runner guard={preflight.RunnerGuardHeld}.");
        E2EResults.Record(
            "secpol.firewall.real-save.preflight-shipping-build",
            preflight.ShippingExecutablePresent && preflight.ShipFlavorProblem.Length == 0,
            $"Executable present={preflight.ShippingExecutablePresent}; relative path='{preflight.ShippingExecutableRelativePath}'; flavor issue='{preflight.ShipFlavorProblem}'.");
        E2EResults.Record(
            "secpol.firewall.real-save.preflight-no-fixture-contamination",
            preflight.FixtureEnvironmentVariables.Count == 0,
            $"Fixture selector names=[{string.Join(", ", preflight.FixtureEnvironmentVariables)}].");

        E2EResults.Record(
            "secpol.firewall.real-save.preflight-gpo-captured",
            preflight.GpoBaselineComplete && preflight.GpoAfterComplete && preflight.GpoUnchanged,
            $"Before={preflight.GpoBeforeDigest}; after={preflight.GpoAfterDigest}; differences=[{string.Join("; ", preflight.GpoDifferences)}]; errors='{preflight.GpoError}'.");
        E2EResults.Record(
            "secpol.firewall.real-save.preflight-native-local-captured",
            preflight.NativeBaselineComplete && preflight.NativeAfterComplete && preflight.NativeUnchanged,
            $"localhost rules before/after={preflight.RuleCount?.ToString() ?? "unavailable"}/{preflight.RuleCountAfter?.ToString() ?? "unavailable"}; linked filter counts before=[{filterCounts}], after=[{filterCountsAfter}]; digest before={preflight.NativeBeforeDigest}; after={preflight.NativeAfterDigest}; error='{preflight.NativeError}'. ActiveStore was not queried.");
        E2EResults.Record(
            "secpol.firewall.real-save.preflight-candidate-identity-absent",
            preflight.CandidateIdentityAbsent,
            $"The generated candidate identity is absent from the complete localhost rule baseline={preflight.NativeBaselineComplete}; identity value is omitted from the report.");
        E2EResults.Record(
            "secpol.firewall.real-save.preflight-no-policy-write",
            preflight.LiveWriteBlocked && preflight.PolicyWriteAttempts == 0 && preflight.ShippingAppLaunches == 0,
            $"Live write is blocked: {preflight.LiveWriteBlockReason}; policy writes={preflight.PolicyWriteAttempts}; shipping app launches={preflight.ShippingAppLaunches}.");
        E2EResults.Note(
            "secpol.firewall.real-save.preflight-gates",
            $"Marker exists={preflight.MarkerExists}; marker absence is informational for this read-only case. Ship directory='{preflight.ShippingDirectoryRelativePath}'; candidate absent={preflight.CandidateIdentityAbsent}; durable report='{preflight.EvidenceArtifact}'.");

        Assert.IsTrue(
            preflight.Elevated && preflight.RunnerGuardHeld &&
            preflight.ShippingExecutablePresent && preflight.ShipFlavorProblem.Length == 0 &&
            preflight.FixtureEnvironmentVariables.Count == 0 &&
            preflight.GpoBaselineComplete && preflight.GpoAfterComplete && preflight.GpoUnchanged &&
            preflight.NativeBaselineComplete && preflight.NativeAfterComplete && preflight.NativeUnchanged &&
            preflight.CandidateIdentityAbsent &&
            preflight.LiveWriteBlocked && preflight.PolicyWriteAttempts == 0 && preflight.ShippingAppLaunches == 0,
            "The read-only preflight failed an attributable guard, shipping, contamination, native/GPO baseline, or no-write check.");
    }
}
