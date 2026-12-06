#if BWC_E2E
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Read-only UI coverage for the captured Public Key auto-enrollment Properties page.</summary>
[TestClass]
public sealed class SecpolPublicKeyAutoEnrollmentTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly string[] RootRows =
    [
        "Encrypting File System",
        "Data Protection",
        "BitLocker Drive Encryption",
        "Certificate Services Client - Certificate Enrollment Policy",
        "Certificate Path Validation Settings",
        "Certificate Services Client - Auto-Enrollment",
    ];

    private static readonly string[] FieldCaptions =
    [
        "Configuration Model",
        "Renew expired certificates, update pending certificates, and remove revoked certificates",
        "Update certificates that use certificate templates",
        "Log expiry events and show expiry notifications when the percentage of remaining certificate lifetime is",
        "Additional stores. Use \",\" to separate multiple stores. For example: \"Store1, Store2, Store3\"",
        "Display user notifications for expiring certificates in user and machine MY store",
    ];

    private static readonly string[] FieldSuffixes =
    [
        "policy-state",
        "my-store-management",
        "template-check",
        "expiry-percentage",
        "store-names",
        "balloon-notifications",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void PublicKey_AutoEnrollmentPropertiesShowsSixReadOnlyConfiguredAndEffectiveFields()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-public-key-auto-enrollment-properties");
        SecpolPublicKeyFixture.Paths fixture = SecpolPublicKeyFixture.Create(dataRoot);
        string before = SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath);
        const string selectedRow = "Certificate Services Client - Auto-Enrollment";
        const string listId = "SecpolPublicKeyAutoEnrollmentValues";

        using (SecpolRun run = SecpolRun.Open(
            fixturePath: fixture.RegistryPolPath,
            fixtureDataRoot: dataRoot,
            additionalEnvironment: fixture.Environment()))
        {
            bool pageOpened = run.OpenPublicKeyPolicies() && run.WaitForRows(RootRows, WaitTimeout);
            bool rowSelected = pageOpened && run.SelectPolicyRow(selectedRow);
            bool propertiesOpened = rowSelected && run.ClickProperties() && run.WaitForDialog(listId, WaitTimeout);
            IReadOnlyList<string> fields = run.DialogListItems(listId);
            bool exactFields = propertiesOpened && fields.Count == FieldCaptions.Length &&
                FieldCaptions.Zip(fields).All(pair => pair.Second.StartsWith(pair.First, StringComparison.Ordinal));
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-properties-six-fields-in-native-order",
                exactFields,
                $"Page={pageOpened}; selected={rowSelected}; Properties={propertiesOpened}; fields={fields.Count}; names=[{string.Join(" | ", fields)}].");

            bool configuredAndEffectiveSeparate = exactFields && fields.All(field =>
                field.Contains("Configured: ", StringComparison.Ordinal) &&
                field.Contains("Effective: ", StringComparison.Ordinal)) &&
                fields[0].Contains("Configured: Not configured", StringComparison.Ordinal) &&
                fields[0].Contains("Effective: Not configured", StringComparison.Ordinal) &&
                fields.Skip(1).All(field => field.Contains("Configured: Not configured", StringComparison.Ordinal) &&
                    field.Contains("Effective: Not applicable", StringComparison.Ordinal));
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-configured-and-effective-remain-distinct",
                configuredAndEffectiveSeparate,
                $"Configured/effective are separate={configuredAndEffectiveSeparate}; values=[{string.Join(" | ", fields)}].");

            bool namedControls = propertiesOpened && run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentConfiguredHeader") == "Configured" &&
                run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentEffectiveHeader") == "Effective" &&
                FieldSuffixes.All(suffix =>
                    run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentCaption_" + suffix).Length > 0 &&
                    run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentConfigured_" + suffix).Length > 0 &&
                    run.DialogAccessibleName("SecpolPublicKeyAutoEnrollmentEffective_" + suffix).Length > 0);
            bool keyboardReachedLastField = propertiesOpened && run.NavigatePublicKeyAutoEnrollmentToLastField();
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-accessible-names-and-keyboard-scroll",
                namedControls && keyboardReachedLastField,
                $"Named headers/captions/configured/effective controls={namedControls}; keyboard reached last field={keyboardReachedLastField}; last field='{fields.LastOrDefault()}'.");

            string geometryDetails = "The auto-enrollment sheet did not open.";
            bool alignedColumns = propertiesOpened && run.PublicKeyAutoEnrollmentColumnsAlign(out geometryDetails);
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-six-row-columns-align-with-headers-without-clipping",
                alignedColumns,
                geometryDetails);

            bool applyAbsent = propertiesOpened && !run.DialogControlVisible("SecpolPublicKeyAutoEnrollmentApply");
            bool cancelClicked = propertiesOpened && run.ClickDialogButton("SecpolPublicKeyAutoEnrollmentCancel");
            bool cancelRestored = cancelClicked && run.WaitForDialogGone(listId, WaitTimeout) && run.Session.IsEnabled &&
                run.IsPolicyRowSelected(selectedRow) && SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-cancel-is-read-only-and-restores-selection",
                applyAbsent && cancelRestored,
                $"Apply absent={applyAbsent}; Cancel clicked={cancelClicked}; owner enabled={run.Session.IsEnabled}; row selected={run.IsPolicyRowSelected(selectedRow)}; Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");

            bool escapeSheetOpened = cancelRestored && run.ClickProperties() && run.WaitForDialog(listId, WaitTimeout);
            string escapeDetails = "The auto-enrollment sheet did not open.";
            bool escapeSent = escapeSheetOpened && run.SendEscapeToOwnedPublicKeyAutoEnrollmentDialog(out escapeDetails);
            bool escapeRestored = escapeSent && run.WaitForDialogGone(listId, WaitTimeout) && run.Session.IsEnabled &&
                run.IsPolicyRowSelected(selectedRow) && SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before;
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-escape-is-guarded-and-read-only",
                escapeRestored,
                $"Sheet reopened={escapeSheetOpened}; Escape sent={escapeSent}; restored={escapeRestored}; {escapeDetails}; Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");

            bool efsSelected = escapeRestored && run.SelectPolicyRow("Encrypting File System") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPublicKeyRecoveryStatus", WaitTimeout);
            bool unrelatedSheetPreserved = efsSelected && !run.DialogControlVisible(listId) &&
                run.DialogControlVisible("SecpolPublicKeyRecoveryAgents");
            bool efsCanceled = efsSelected && run.ClickDialogButton("SecpolPublicKeyCancel") &&
                run.WaitForDialogGone("SecpolPublicKeyRecoveryStatus", WaitTimeout);
            E2EResults.Record(
                "secpol.public-key.auto-enrollment-does-not-change-efs-properties-route",
                unrelatedSheetPreserved && efsCanceled && SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before,
                $"EFS sheet opened={efsSelected}; existing recovery list visible={unrelatedSheetPreserved}; canceled={efsCanceled}; Registry.pol unchanged={SecpolPublicKeyFixture.Hash(fixture.RegistryPolPath) == before}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.IsTrue(failures.Count == 0,
            "Auto-enrollment Properties failed: " + string.Join("; ", failures));
    }
}
#endif
