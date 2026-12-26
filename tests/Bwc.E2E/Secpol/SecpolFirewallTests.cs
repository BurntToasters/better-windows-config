using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Provider-backed Firewall overview and Local Group Policy rule-list UIA acceptance.</summary>
[TestClass]
public sealed class SecpolFirewallTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_OverviewShowsNineProfilesResetAndKeepsChildNavigation()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-overview");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(dataRoot);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool overviewOpened = run.OpenFirewallOverview();
            string[] profileRows = run.ProfileRows().ToArray();
            E2EResults.Record(
                "secpol.firewall.overview.profile-count-and-order",
                overviewOpened && profileRows.Length == 9 &&
                    profileRows[0] == "Domain profile enabled" && profileRows[8] == "Public profile default outbound action",
                $"Overview opened={overviewOpened}; profile rows={profileRows.Length}; first='{profileRows.FirstOrDefault()}', last='{profileRows.LastOrDefault()}'.");
            E2EResults.Record(
                "secpol.firewall.overview.configured-effective-distinct",
                run.ProfileCellValue("Domain profile enabled", 1) == "False" &&
                    run.ProfileCellValue("Domain profile enabled", 2) == "True" &&
                    run.ProfileCellValue("Domain profile default inbound action", 1) == "Not configured" &&
                    run.ProfileCellValue("Domain profile default inbound action", 2) == "Block",
                $"Domain enabled configured/effective={run.ProfileCellValue("Domain profile enabled", 1)}/{run.ProfileCellValue("Domain profile enabled", 2)}; inbound={run.ProfileCellValue("Domain profile default inbound action", 1)}/{run.ProfileCellValue("Domain profile default inbound action", 2)}.");
            E2EResults.Record(
                "secpol.firewall.overview.child-list-preserved",
                run.ListRows().SequenceEqual(
                    ["Inbound Rules", "Outbound Rules", "Connection Security Rules"],
                    StringComparer.Ordinal),
                $"Child list was [{string.Join(" | ", run.ListRows())}].");

            bool propertyOpened = run.SelectProfileRow("Domain profile enabled") && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyRemoveOverride", WaitTimeout);
            bool resetStaged = propertyOpened && run.DialogValue("SecpolPropertyConfiguredValue") == "False"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "True"
                && run.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true);
            bool resetApplied = resetStaged && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", WaitTimeout)
                && run.DialogValue("SecpolPropertyConfiguredValue") == "Not configured"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "True";
            E2EResults.Record(
                "secpol.firewall.profile.reset-readback",
                resetApplied,
                $"Reset staged={resetStaged}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", WaitTimeout);

            bool childOpened = run.ActivateListRow("Inbound Rules") && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.overview-child-navigation-empty-state",
                childOpened && run.ProfileRows().Count == 0 &&
                    run.PageStatus.Contains("No firewall rules are configured", StringComparison.OrdinalIgnoreCase),
                $"Child opened={childOpened}; overview rows={run.ProfileRows().Count}; status='{run.PageStatus}'.");
        }

        bool persistedReset = SecpolPolicyFixture.ValueStatus(
            fixturePath,
            "firewall.profile.domain.enabled",
            "configured",
            "status") == "NotConfigured" &&
            SecpolPolicyFixture.Boolean(fixturePath, "firewall.profile.domain.enabled", "effective", "boolean");
        E2EResults.Record(
            "secpol.firewall.profile.reset-durable-fixture",
            persistedReset,
            $"Configured state={SecpolPolicyFixture.ValueStatus(fixturePath, "firewall.profile.domain.enabled", "configured", "status")}; effective remains true.");
        bool journaledReset = SecpolPolicyFixture.OperationCount(fixturePath) == 1 &&
            SecpolPolicyFixture.OperationStatus(fixturePath, 0) == "Completed" &&
            SecpolPolicyFixture.OperationEntryIds(fixturePath, 0)
                .SequenceEqual(["firewall.profile.domain.enabled"], StringComparer.Ordinal) &&
            !SecpolPolicyFixture.OperationJournalHasValueFields(fixturePath);
        E2EResults.Record(
            "secpol.firewall.profile.reset-operation-journal",
            journaledReset,
            $"Journal count={SecpolPolicyFixture.OperationCount(fixturePath)}; status='{SecpolPolicyFixture.OperationStatus(fixturePath, 0)}'; entry IDs=[{string.Join(" | ", SecpolPolicyFixture.OperationEntryIds(fixturePath, 0))}]; value fields present={SecpolPolicyFixture.OperationJournalHasValueFields(fixturePath)}.");
        AssertNoFailuresSince(checkStart, "Security Policy Firewall overview and reset flow failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_RuleListsFilterByDirectionAndRequireSelectionForProperties()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-directions");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(dataRoot, includeDirectionalRules: true);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool overview = run.OpenFirewallOverview();
            bool inboundOpened = overview && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout);
            string[] inboundRows = run.ListRows().ToArray();
            string inboundRow = inboundRows.FirstOrDefault() ?? string.Empty;
            E2EResults.Record(
                "secpol.firewall.inbound-filter-and-fields",
                inboundOpened && inboundRows.Length == 1 && inboundRow.Contains("E2E inbound sample", StringComparison.Ordinal)
                    && !inboundRow.Contains("E2E outbound sample", StringComparison.Ordinal)
                    && run.RuleHeaders().Contains("Identity", StringComparer.Ordinal)
                    && run.RuleHeaders().Contains("Effective", StringComparer.Ordinal)
                    && run.ListCellValue(inboundRow, 2) == "Unknown"
                    && !string.IsNullOrWhiteSpace(run.ListCellValue(inboundRow, 1))
                    && run.ListCellValue(inboundRow, 3) == "Unknown"
                    && run.ListCellValue(inboundRow, 4) == "Unknown"
                    && run.PropertiesDisabled,
                $"Inbound rows=[{string.Join(" | ", inboundRows)}], enabled='{run.ListCellValue(inboundRow, 2)}', action='{run.ListCellValue(inboundRow, 3)}', identity='{run.ListCellValue(inboundRow, 1)}', effective='{run.ListCellValue(inboundRow, 4)}', Properties enabled={run.PropertiesEnabled}.");

            bool parentSelected = run.SelectTreeItem("Windows Defender Firewall with Advanced Security - Local Group Policy Object")
                && run.WaitForRows(["Inbound Rules", "Outbound Rules", "Connection Security Rules"], WaitTimeout);
            bool outboundOpened = parentSelected && run.ActivateListRow("Outbound Rules")
                && run.WaitForRowsContaining("E2E outbound sample", WaitTimeout);
            string[] outboundRows = run.ListRows().ToArray();
            string outboundRow = outboundRows.FirstOrDefault() ?? string.Empty;
            E2EResults.Record(
                "secpol.firewall.outbound-filter-and-fields",
                outboundOpened && outboundRows.Length == 1 && outboundRow.Contains("E2E outbound sample", StringComparison.Ordinal)
                    && !outboundRow.Contains("E2E inbound sample", StringComparison.Ordinal)
                    && run.ListCellValue(outboundRow, 2) == "Unknown"
                    && run.ListCellValue(outboundRow, 3) == "Unknown"
                    && run.ListCellValue(outboundRow, 4) == "Unknown"
                    && run.PropertiesDisabled,
                $"Outbound rows=[{string.Join(" | ", outboundRows)}], enabled='{run.ListCellValue(outboundRow, 2)}', action='{run.ListCellValue(outboundRow, 3)}', effective='{run.ListCellValue(outboundRow, 4)}', Properties enabled={run.PropertiesEnabled}.");
        }

        AssertNoFailuresSince(checkStart, "Security Policy Firewall direction filtering failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_UnclassifiedRuleDirectionIsReportedButNotGuessed()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-direction-error");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(dataRoot, includeUnclassifiedRule: true);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool overview = run.OpenFirewallOverview();
            bool inboundOpened = overview && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            string inboundStatus = run.PageStatus;
            E2EResults.Record(
                "secpol.firewall.direction-error-inbound",
                inboundOpened && run.ListRows().Count == 0
                    && inboundStatus.Contains("could not determine", StringComparison.OrdinalIgnoreCase)
                    && inboundStatus.Contains("E2E direction unavailable", StringComparison.Ordinal),
                $"Inbound rows={run.ListRows().Count}; status='{inboundStatus}'.");

            bool parentSelected = run.SelectTreeItem("Windows Defender Firewall with Advanced Security - Local Group Policy Object")
                && run.WaitForRows(["Inbound Rules", "Outbound Rules", "Connection Security Rules"], WaitTimeout);
            bool outboundOpened = parentSelected && run.ActivateListRow("Outbound Rules")
                && run.WaitForPageTitle("Outbound Rules", WaitTimeout);
            string outboundStatus = run.PageStatus;
            E2EResults.Record(
                "secpol.firewall.direction-error-outbound",
                outboundOpened && run.ListRows().Count == 0
                    && outboundStatus.Contains("could not determine", StringComparison.OrdinalIgnoreCase)
                    && outboundStatus.Contains("E2E direction unavailable", StringComparison.Ordinal),
                $"Outbound rows={run.ListRows().Count}; status='{outboundStatus}'.");
        }

        AssertNoFailuresSince(checkStart, "Security Policy Firewall direction error handling failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_ConnectionSecurityRowsShowConfiguredDetailsAndUnknownEffectiveValues()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-connection-security");
        string fixturePath = SecpolPolicyFixture.CreateConnectionSecurity(dataRoot);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool rulesOpened = run.OpenFirewallChildren()
                && run.ActivateListRow("Connection Security Rules")
                && run.WaitForRowsContaining("E2E connection sample", WaitTimeout);
            string[] rows = run.ListRows().ToArray();
            string row = rows.FirstOrDefault() ?? string.Empty;
            string pageStatus = run.PageStatus;
            IReadOnlyList<string> headers = run.RuleHeaders();
            E2EResults.Record(
                "secpol.firewall.connection-security-native-fields",
                rulesOpened && rows.Length == 1 && row.Contains("E2E connection sample", StringComparison.Ordinal)
                    && headers.Contains("Inbound security", StringComparer.Ordinal)
                    && headers.Contains("Outbound security", StringComparer.Ordinal)
                    && run.ListCellValue(row, 2) == "Request"
                    && run.ListCellValue(row, 3) == "Require"
                    && run.ListCellValue(row, 4) == "Unknown"
                    && pageStatus.Contains("ActiveStore", StringComparison.OrdinalIgnoreCase)
                    && pageStatus.Contains("unknown", StringComparison.OrdinalIgnoreCase)
                    && run.PropertiesDisabled,
                $"Connection rows=[{string.Join(" | ", rows)}]; headers=[{string.Join(" | ", headers)}]; inbound='{run.ListCellValue(row, 2)}', outbound='{run.ListCellValue(row, 3)}', effective='{run.ListCellValue(row, 4)}'; page status='{pageStatus}'.");

            bool detailsOpened = rulesOpened && run.SelectRuleRowContaining("E2E connection sample")
                && run.ClickProperties() && run.WaitForDialog("SecpolConnectionSecurityRuleDetails", WaitTimeout);
            string details = run.DialogValue("SecpolConnectionSecurityRuleDetails");
            bool detailsComplete = detailsOpened &&
                details.Contains("Name: E2E connection sample", StringComparison.Ordinal) &&
                details.Contains("Inbound security: Request", StringComparison.Ordinal) &&
                details.Contains("Outbound security: Require", StringComparison.Ordinal) &&
                details.Contains("Mode: Tunnel", StringComparison.Ordinal) &&
                details.Contains("Profiles: domain, private", StringComparison.Ordinal) &&
                details.Contains("Local Tunnel Endpoints: 192.0.2.10", StringComparison.Ordinal) &&
                details.Contains("Remote Tunnel Endpoints: 198.51.100.10", StringComparison.Ordinal) &&
                details.Contains("Phase 1 authentication set: E2E Phase1 Auth", StringComparison.Ordinal) &&
                details.Contains("Effective rule values are unknown", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.firewall.connection-security-details-preserve-native-fields",
                detailsComplete,
                $"Details opened={detailsOpened}; exact configured/effective fields shown={detailsComplete}; details='{details}'.");
            string beforeClose = SecpolPolicyFixture.Hash(fixturePath);
            bool detailsClosed = run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolConnectionSecurityRuleDetails", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.connection-security-details-remain-read-only",
                detailsClosed && SecpolPolicyFixture.Hash(fixturePath) == beforeClose &&
                    SecpolPolicyFixture.OperationCount(fixturePath) == 0,
                $"Details closed={detailsClosed}; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == beforeClose}; operation count after viewing details={SecpolPolicyFixture.OperationCount(fixturePath)}.");
        }

        AssertNoFailuresSince(checkStart, "Security Policy Connection Security rule list failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_EmptyLocalConnectionSecurityReportsActiveStoreDenialSeparately()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string deniedRoot = config.DataRootFor("secpol-connection-security-empty-active-denied");
        string deniedPath = SecpolPolicyFixture.CreateEmptyConnectionSecurity(deniedRoot, activeStoreDenied: true);
        string emptyRoot = config.DataRootFor("secpol-connection-security-empty-active-zero");
        string emptyPath = SecpolPolicyFixture.CreateEmptyConnectionSecurity(emptyRoot, activeStoreDenied: false);

        using (SecpolRun denied = SecpolRun.Open(deniedPath, deniedRoot))
        {
            bool page = denied.OpenFirewallChildren() && denied.ActivateListRow("Connection Security Rules") &&
                denied.WaitForPageTitle("Connection Security Rules", WaitTimeout);
            string status = denied.PageStatus;
            bool separateDenial = page && denied.ListRows().Count == 0 &&
                status.Contains("No connection-security rules are configured in the Local Group Policy Object", StringComparison.OrdinalIgnoreCase) &&
                status.Contains("ActiveStore", StringComparison.OrdinalIgnoreCase) &&
                status.Contains("denied", StringComparison.OrdinalIgnoreCase) &&
                !status.Contains("ActiveStore returned 0", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.firewall.connection-security-empty-local-active-denied-is-not-zero",
                separateDenial,
                $"Page={page}; local rows={denied.ListRows().Count}; status='{status}'.");
        }

        using (SecpolRun empty = SecpolRun.Open(emptyPath, emptyRoot))
        {
            bool page = empty.OpenFirewallChildren() && empty.ActivateListRow("Connection Security Rules") &&
                empty.WaitForPageTitle("Connection Security Rules", WaitTimeout);
            string status = empty.PageStatus;
            bool successfulZeroIsDistinct = page && empty.ListRows().Count == 0 &&
                status.Contains("No connection-security rules are configured in the Local Group Policy Object", StringComparison.OrdinalIgnoreCase) &&
                status.Contains("ActiveStore returned 0", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.firewall.connection-security-empty-local-active-zero-is-known-empty",
                successfulZeroIsDistinct,
                $"Page={page}; local rows={empty.ListRows().Count}; status='{status}'.");
        }

        AssertNoFailuresSince(checkStart, "Local connection-security absence was conflated with the ActiveStore outcome.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_ConnectionSecurityShowsEffectiveFieldsWithoutChangingLocalConfiguredValues()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-connection-security-active-match");
        string fixturePath = SecpolPolicyFixture.CreateConnectionSecurity(dataRoot, includeActiveMatch: true);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool rulesOpened = run.OpenFirewallChildren()
                && run.ActivateListRow("Connection Security Rules")
                && run.WaitForRowsContaining("E2E connection sample", WaitTimeout);
            string[] rows = run.ListRows().ToArray();
            string row = rows.FirstOrDefault() ?? string.Empty;
            bool configuredAndEffectiveAreSeparate = rulesOpened && rows.Length == 1 &&
                run.ListCellValue(row, 2) == "Request" &&
                run.ListCellValue(row, 3) == "Require" &&
                run.ListCellValue(row, 4) == "Require / Request";
            E2EResults.Record(
                "secpol.firewall.connection-security-unique-active-rule-exposes-effective-fields",
                configuredAndEffectiveAreSeparate,
                $"Rows=[{string.Join(" | ", rows)}]; inbound configured='{run.ListCellValue(row, 2)}'; outbound configured='{run.ListCellValue(row, 3)}'; active inbound/outbound='{run.ListCellValue(row, 4)}'.");

            bool detailsOpened = rulesOpened && run.SelectRuleRowContaining("E2E connection sample") &&
                run.ClickProperties() && run.WaitForDialog("SecpolConnectionSecurityRuleDetails", WaitTimeout);
            string details = run.DialogValue("SecpolConnectionSecurityRuleDetails");
            bool detailReadback = detailsOpened &&
                details.Contains("Inbound security: Request", StringComparison.Ordinal) &&
                details.Contains("Effective: Require", StringComparison.Ordinal) &&
                details.Contains("Outbound security: Require", StringComparison.Ordinal) &&
                details.Contains("Effective: Request", StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.firewall.connection-security-details-separate-effective-values",
                detailReadback,
                $"Details opened={detailsOpened}; configured/effective fields separated={detailReadback}; details='{details}'.");
            string beforeClose = SecpolPolicyFixture.Hash(fixturePath);
            bool detailsClosed = run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolConnectionSecurityRuleDetails", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.connection-security-details-close-without-write",
                detailsClosed && SecpolPolicyFixture.Hash(fixturePath) == beforeClose &&
                    SecpolPolicyFixture.OperationCount(fixturePath) == 0,
                $"Details closed={detailsClosed}; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == beforeClose}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
        }

        AssertNoFailuresSince(checkStart, "Active connection-security values replaced or obscured Local GPO values.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_NoFixtureCannotReachWritableProvider()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-no-fixture-write-boundary");
        string probePath = Path.Combine(dataRoot, "write-probe.marker");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
            ["BWC_E2E_SECPOL_FIXTURE_PATH"] = string.Empty,
            ["BWC_E2E_SECPOL_WRITABLE_PROBE_PATH"] = probePath,
        };

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
        {
            bool pageReady = run.OpenFirewallChildren()
                && run.WaitForProfileRowsContaining("Domain profile enabled", WaitTimeout);
            bool dialogReady = pageReady && run.SelectProfileRow("Domain profile enabled")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyBooleanValue", WaitTimeout);
            bool staged = dialogReady && run.SetDialogToggle("SecpolPropertyBooleanValue", isChecked: false);
            bool applyClicked = staged && run.ClickDialogButton("SecpolPropertiesApply");
            bool refused = applyClicked && run.WaitForDialogStatus("nothing was saved", WaitTimeout);
            bool markerAbsent = !File.Exists(probePath);
            E2EResults.Record(
                "secpol.firewall.no-fixture-apply-refused-before-inner-provider",
                pageReady && dialogReady && staged && refused && markerAbsent,
                $"Page ready={pageReady}; dialog ready={dialogReady}; staged={staged}; refusal='{run.DialogStatus}'; probe marker exists={File.Exists(probePath)}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Fixture-free E2E Security Policy reached a writable provider.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_InvalidFixtureDoesNotFallThroughToWritableProvider()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-invalid-fixture-write-boundary");
        string fixturePath = Path.Combine(dataRoot, "security-policy.json");
        string probePath = Path.Combine(dataRoot, "write-probe.marker");
        File.WriteAllText(fixturePath, "{ this is not valid JSON");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
            ["BWC_E2E_SECPOL_WRITABLE_PROBE_PATH"] = probePath,
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool pageOpened = run.OpenFirewallChildren();
            bool readFailed = run.PageStatus.Contains("Unable to read this policy", StringComparison.OrdinalIgnoreCase);
            bool noRows = run.ProfileRows().Count == 0;
            bool markerAbsent = !File.Exists(probePath);
            E2EResults.Record(
                "secpol.firewall.invalid-fixture-fails-closed",
                pageOpened && readFailed && noRows && markerAbsent,
                $"Page opened={pageOpened}; status='{run.PageStatus}'; profile rows={run.ProfileRows().Count}; probe marker exists={File.Exists(probePath)}.");
        }

        AssertNoFailuresSince(checkStart, "Invalid Security Policy fixture reached a writable provider.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_ReadbackFailureReportsCommittedPartialWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-readback-failure");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(dataRoot);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = "1",
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool pageReady = run.OpenFirewallOverview();
            bool dialogReady = pageReady && run.SelectProfileRow("Domain profile enabled")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyRemoveOverride", WaitTimeout);
            bool staged = dialogReady && run.SetDialogToggle("SecpolPropertyRemoveOverride", isChecked: true);
            bool applyClicked = staged && run.ClickDialogButton("SecpolPropertiesApply");
            bool readbackFailure = applyClicked && run.WaitForDialogStatus("change was written", WaitTimeout);
            bool durablePartial = SecpolPolicyFixture.ValueStatus(
                    fixturePath,
                    "firewall.profile.domain.enabled",
                    "configured",
                    "status") == "NotConfigured" &&
                SecpolPolicyFixture.Boolean(
                    fixturePath,
                    "firewall.profile.domain.enabled",
                    "effective",
                    "boolean") &&
                SecpolPolicyFixture.OperationCount(fixturePath) == 1 &&
                SecpolPolicyFixture.OperationEntryIds(fixturePath, 0)
                    .SequenceEqual(["firewall.profile.domain.enabled"], StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.firewall.readback-failure-partial-result",
                pageReady && dialogReady && staged && readbackFailure && durablePartial,
                $"Readback message='{run.DialogStatus}'; configured='{SecpolPolicyFixture.ValueStatus(fixturePath, "firewall.profile.domain.enabled", "configured", "status")}', effective={SecpolPolicyFixture.Boolean(fixturePath, "firewall.profile.domain.enabled", "effective", "boolean")}; journal entries=[{string.Join(" | ", SecpolPolicyFixture.OperationEntryIds(fixturePath, 0))}].");
            CancelDialog(
                run,
                "SecpolPropertiesCancel",
                "secpol.firewall.readback-failure-dialog-dismissed",
                fixturePath,
                "readback failure Apply");
        }

        AssertNoFailuresSince(checkStart, "Security Policy post-write readback failure was reported incorrectly.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_RulePropertiesShowLinkedFiltersAndEditOnlyTheSelectedField()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-rule-properties");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
        const string outboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E outbound sample";

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool inboundOpened = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout);
            bool propertiesOpened = inboundOpened && run.SelectRuleRowContaining("E2E inbound sample")
                && run.PropertiesEnabled && run.ClickProperties()
                && run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            string securityFilterDetails = run.DialogValue("SecpolFirewallRuleSecurityFilters");
            bool linkedValuesRead = propertiesOpened
                && run.DialogValue("SecpolFirewallRuleIdentity").Contains("E2E inbound sample", StringComparison.Ordinal)
                && run.DialogSelectedItem("SecpolFirewallRuleAction") == "Allow"
                && run.DialogValue("SecpolFirewallRuleProtocol") == "TCP"
                && run.DialogValue("SecpolFirewallRuleLocalPorts") == "443, 8443"
                && run.DialogValue("SecpolFirewallRuleRemotePorts") == "Any"
                && run.DialogValue("SecpolFirewallRuleLocalAddresses") == "10.20.0.0/255.255.0.0"
                && run.DialogValue("SecpolFirewallRuleRemoteAddresses") == "192.0.2.7"
                && run.DialogValue("SecpolFirewallRuleProgram") == @"C:\E2E\InboundSample.exe"
                && run.DialogValue("SecpolFirewallRuleService") == "E2EInboundService"
                && run.DialogValue("SecpolFirewallRuleProfiles") == "Domain, Private"
                && run.DialogValue("SecpolFirewallRuleInterfaces") == "Ethernet"
                && run.DialogValue("SecpolFirewallRuleInterfaceTypes") == "Wired"
                && securityFilterDetails.Contains("Local users: E2E Local User", StringComparison.Ordinal)
                && securityFilterDetails.Contains("Remote machines: E2E Remote Machine", StringComparison.Ordinal)
                && run.DialogControlEnabled("SecpolFirewallRuleAuthentication")
                && run.DialogControlEnabled("SecpolFirewallRuleEncryption")
                && run.DialogControlEnabled("SecpolFirewallRuleOverrideBlockRules");
            E2EResults.Record(
                "secpol.firewall.rule-properties-read-linked-filters",
                linkedValuesRead,
                $"Inbound opened={inboundOpened}; properties opened={propertiesOpened}; action='{run.DialogSelectedItem("SecpolFirewallRuleAction")}', protocol='{run.DialogValue("SecpolFirewallRuleProtocol")}', local ports='{run.DialogValue("SecpolFirewallRuleLocalPorts")}', remote addresses='{run.DialogValue("SecpolFirewallRuleRemoteAddresses")}', security filters='{securityFilterDetails}'.");

            bool staged = propertiesOpened && run.SetDialogEnum("SecpolFirewallRuleAction", "Block");
            bool applied = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply")
                && run.WaitForFirewallDialogStatus("Applied and verified", WaitTimeout);
            string actionEntry = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "action");
            string protocolEntry = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "protocol");
            string portsEntry = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "local-ports");
            string siblingAction = SecpolPolicyFixture.FirewallRuleEntryId(outboundId, "action");
            string siblingAddresses = SecpolPolicyFixture.FirewallRuleEntryId(outboundId, "remote-addresses");
            bool exactScope = applied
                && SecpolPolicyFixture.EnumValue(fixturePath, actionEntry, "configured") == "block"
                && SecpolPolicyFixture.StringValue(fixturePath, protocolEntry, "configured") == "TCP"
                && SecpolPolicyFixture.StringListValue(fixturePath, portsEntry, "configured").SequenceEqual(["443", "8443"], StringComparer.Ordinal)
                && SecpolPolicyFixture.EnumValue(fixturePath, siblingAction, "configured") == "block"
                && SecpolPolicyFixture.StringListValue(fixturePath, siblingAddresses, "configured").SequenceEqual(["198.51.100.0/255.255.255.0"], StringComparer.Ordinal)
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
            E2EResults.Record(
                "secpol.firewall.rule-edit-updates-only-action-and-readback",
                exactScope,
                $"Applied={applied}; inbound action={SecpolPolicyFixture.EnumValue(fixturePath, actionEntry, "configured")}; protocol={SecpolPolicyFixture.StringValue(fixturePath, protocolEntry, "configured")}; local ports=[{string.Join(" | ", SecpolPolicyFixture.StringListValue(fixturePath, portsEntry, "configured"))}]; outbound action={SecpolPolicyFixture.EnumValue(fixturePath, siblingAction, "configured")}; unrelated operation count={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Firewall rule properties edited more than the selected field.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_RuleAuthenticationEditPreservesOtherSecurityFilterValues()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-authentication-edit");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string ruleId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
        string authenticationEntry = SecpolPolicyFixture.FirewallRuleEntryId(ruleId, "authentication");
        string encryptionEntry = SecpolPolicyFixture.FirewallRuleEntryId(ruleId, "encryption");
        string localUsersEntry = SecpolPolicyFixture.FirewallRuleEntryId(ruleId, "local-users");
        string remoteMachinesEntry = SecpolPolicyFixture.FirewallRuleEntryId(ruleId, "remote-machines");
        string overrideEntry = SecpolPolicyFixture.FirewallRuleEntryId(ruleId, "override-block-rules");
        string siblingActionEntry = SecpolPolicyFixture.FirewallRuleEntryId(
            "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E outbound sample",
            "action");

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool editorOpen = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout)
                && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            bool controlsAvailable = editorOpen
                && run.DialogControlEnabled("SecpolFirewallRuleAuthentication")
                && run.DialogControlEnabled("SecpolFirewallRuleEncryption")
                && run.DialogControlEnabled("SecpolFirewallRuleOverrideBlockRules");
            bool staged = controlsAvailable && run.SetDialogEnum("SecpolFirewallRuleAuthentication", "Required");
            bool applied = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply")
                && run.WaitForFirewallDialogStatus("Applied and verified", WaitTimeout);
            bool onlyAuthenticationChanged = applied
                && SecpolPolicyFixture.EnumValue(fixturePath, authenticationEntry, "configured") == "required"
                && SecpolPolicyFixture.EnumValue(fixturePath, encryptionEntry, "configured") == "required"
                && SecpolPolicyFixture.StringValue(fixturePath, localUsersEntry, "configured") == "E2E Local User"
                && SecpolPolicyFixture.StringValue(fixturePath, remoteMachinesEntry, "configured") == "E2E Remote Machine"
                && !SecpolPolicyFixture.Boolean(fixturePath, overrideEntry, "configured", "boolean")
                && SecpolPolicyFixture.EnumValue(fixturePath, siblingActionEntry, "configured") == "block"
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && SecpolPolicyFixture.OperationEntryIds(fixturePath, 0).SequenceEqual([authenticationEntry], StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.firewall.rule-authentication-edit-preserves-security-siblings",
                editorOpen && controlsAvailable && staged && onlyAuthenticationChanged,
                $"Editor={editorOpen}; controls={controlsAvailable}; staged={staged}; applied={applied}; authentication={SecpolPolicyFixture.EnumValue(fixturePath, authenticationEntry, "configured")}; encryption={SecpolPolicyFixture.EnumValue(fixturePath, encryptionEntry, "configured")}; local users={SecpolPolicyFixture.StringValue(fixturePath, localUsersEntry, "configured")}; remote machines={SecpolPolicyFixture.StringValue(fixturePath, remoteMachinesEntry, "configured")}; override={SecpolPolicyFixture.Boolean(fixturePath, overrideEntry, "configured", "boolean")}; changed entries=[{string.Join(" | ", SecpolPolicyFixture.OperationEntryIds(fixturePath, 0))}].");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Firewall authentication edit changed another linked-filter value.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_InterfaceTypeEditChangesOnlyTheSelectedFilter()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-interface-type-edit");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
        string typeEntry = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "interface-types");
        string interfacesEntry = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "interfaces");

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool propertiesOpened = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout)
                && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            bool staged = propertiesOpened && run.SetDialogValue("SecpolFirewallRuleInterfaceTypes", "Wireless");
            bool applied = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply")
                && run.WaitForFirewallDialogStatus("Applied and verified", WaitTimeout);
            bool exactScope = applied
                && SecpolPolicyFixture.Integer(fixturePath, typeEntry, "configured", "integer") == 2
                && SecpolPolicyFixture.StringListValue(fixturePath, interfacesEntry, "configured").SequenceEqual(["Ethernet"], StringComparer.Ordinal)
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && SecpolPolicyFixture.OperationEntryIds(fixturePath, 0).SequenceEqual([typeEntry], StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.firewall.interface-type-edit-preserves-alias-and-other-fields",
                propertiesOpened && staged && exactScope,
                $"Editor={propertiesOpened}; staged={staged}; applied={applied}; interface type={SecpolPolicyFixture.Integer(fixturePath, typeEntry, "configured", "integer")}; aliases=[{string.Join(" | ", SecpolPolicyFixture.StringListValue(fixturePath, interfacesEntry, "configured"))}]; changed entries=[{string.Join(" | ", SecpolPolicyFixture.OperationEntryIds(fixturePath, 0))}].");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Firewall interface-type edit changed another filter value.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_EnableDisableAndDeleteTargetOneSelectedRule()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-rule-commands");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
        const string outboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E outbound sample";
        string inboundIdentity = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "identity");
        string inboundEnabled = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "enabled");
        string outboundIdentity = SecpolPolicyFixture.FirewallRuleEntryId(outboundId, "identity");

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout);
            bool disableClicked = pageReady && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickFirewallDisableRule();
            bool disabledReadback = disableClicked && ControlTestSupport.WaitUntil(
                () => !SecpolPolicyFixture.Boolean(fixturePath, inboundEnabled, "configured", "boolean"),
                WaitTimeout);

            bool enableClicked = disabledReadback && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickFirewallEnableRule();
            bool enabledReadback = enableClicked && ControlTestSupport.WaitUntil(
                () => SecpolPolicyFixture.Boolean(fixturePath, inboundEnabled, "configured", "boolean"),
                WaitTimeout);

            bool deleteOpened = enabledReadback && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickFirewallDeleteRule() && run.WaitForDialog("DialogMessage", WaitTimeout);
            string confirmation = run.DialogValue("DialogMessage");
            bool targetConfirmed = deleteOpened && confirmation.Contains("E2E inbound sample", StringComparison.Ordinal)
                && run.ClickDialogButton("DialogPrimary");
            bool deletedReadback = targetConfirmed && ControlTestSupport.WaitUntil(
                () => !SecpolPolicyFixture.HasEntry(fixturePath, inboundIdentity) &&
                    SecpolPolicyFixture.HasEntry(fixturePath, outboundIdentity) &&
                    SecpolPolicyFixture.Integer(fixturePath, "firewall.rules.enumeration", "configured", "integer") == 1,
                WaitTimeout);

            bool exactOperations = deletedReadback &&
                SecpolPolicyFixture.OperationCount(fixturePath) == 3 &&
                SecpolPolicyFixture.OperationEntryIds(fixturePath, 0).SequenceEqual([inboundEnabled], StringComparer.Ordinal) &&
                SecpolPolicyFixture.OperationEntryIds(fixturePath, 1).SequenceEqual([inboundEnabled], StringComparer.Ordinal) &&
                SecpolPolicyFixture.OperationEntryIds(fixturePath, 2).SequenceEqual([inboundIdentity], StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.firewall.rule-enable-disable-delete-selected-identity-only",
                pageReady && disableClicked && disabledReadback && enableClicked && enabledReadback &&
                    deleteOpened && targetConfirmed && exactOperations,
                $"Page={pageReady}; disabled={disabledReadback}; enabled={enabledReadback}; delete confirmation='{confirmation}'; deleted={deletedReadback}; sibling remains={SecpolPolicyFixture.HasEntry(fixturePath, outboundIdentity)}; operation entry IDs=[{string.Join(" | ", Enumerable.Range(0, SecpolPolicyFixture.OperationCount(fixturePath)).SelectMany(index => SecpolPolicyFixture.OperationEntryIds(fixturePath, index)))}].");
        }

        AssertNoFailuresSince(checkStart, "Firewall rule commands affected an unrelated rule or skipped native readback.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_StaleRuleEditIsRefusedBeforeWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-rule-stale");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
        string actionEntry = SecpolPolicyFixture.FirewallRuleEntryId(inboundId, "action");

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout);
            bool editorOpen = pageReady && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            bool staged = editorOpen && run.SetDialogEnum("SecpolFirewallRuleAction", "Block");
            SecpolPolicyFixture.AdvanceFirewallRuleRevision(fixturePath, inboundId, "allow");
            bool refused = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply")
                && run.WaitForFirewallDialogStatus("changed since it was read", WaitTimeout);
            bool noWrite = refused
                && SecpolPolicyFixture.EnumValue(fixturePath, actionEntry, "configured") == "allow"
                && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            E2EResults.Record(
                "secpol.firewall.rule-stale-refused-before-mutation",
                pageReady && editorOpen && staged && noWrite,
                $"Page={pageReady}; editor={editorOpen}; staged={staged}; status='{run.FirewallDialogStatus}'; configured action={SecpolPolicyFixture.EnumValue(fixturePath, actionEntry, "configured")}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A stale Firewall rule revision was written.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_PortRuleWizardCreatesOnFinishAndCancelDoesNotWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-port-wizard");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        string beforeWizard = SecpolPolicyFixture.Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool inboundReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            bool wizardOpened = inboundReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool portTypeSelected = wizardOpened && run.SetDialogEnum("SecpolFirewallRuleWizardType", "Port");
            bool portStep = portTypeSelected && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.WaitForDialog("SecpolFirewallWizardProtocol", WaitTimeout)
                && run.DialogValue("SecpolFirewallWizardNext") == "Next";
            bool portValues = portStep
                && run.SetDialogValue("SecpolFirewallWizardProtocol", "TCP")
                && run.SetDialogValue("SecpolFirewallWizardLocalPorts", "70000");
            bool invalidNextClicked = portValues && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool stillOnPortStep = invalidNextClicked && run.DialogControlVisible("SecpolFirewallWizardProtocol") &&
                !run.DialogControlVisible("SecpolFirewallWizardAction");
            bool invalidRefused = stillOnPortStep
                && run.FirewallDialogStatus.Contains("port", StringComparison.OrdinalIgnoreCase)
                && SecpolPolicyFixture.Hash(fixturePath) == beforeWizard;
            E2EResults.Record(
                "secpol.firewall.port-wizard-invalid-range-refused",
                inboundReady && wizardOpened && portTypeSelected && portStep && invalidRefused,
                $"Inbound={inboundReady}; wizard={wizardOpened}; port page={portStep}; invalid Next clicked={invalidNextClicked}; still on port page={stillOnPortStep}; invalid status='{run.FirewallDialogStatus}'; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == beforeWizard}.");
            CancelDialog(
                run,
                "SecpolFirewallWizardCancel",
                "secpol.firewall.port-wizard-invalid-dialog-dismissed",
                fixturePath,
                "invalid port page");
        }

        bool noCancelWrite = SecpolPolicyFixture.Hash(fixturePath) == beforeWizard
            && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
        E2EResults.Record(
            "secpol.firewall.port-wizard-cancel-has-no-write",
            noCancelWrite,
            $"Fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == beforeWizard}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");

        string createRoot = config.DataRootFor("secpol-firewall-port-wizard-create");
        string createPath = SecpolPolicyFixture.CreateFirewall(createRoot, includeDirectionalRules: true, includeEditableRuleDetails: true);
        using (SecpolRun run = SecpolRun.Open(createPath, createRoot))
        {
            bool inboundReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            bool wizardOpened = inboundReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool typeSelected = wizardOpened && run.SetDialogEnum("SecpolFirewallRuleWizardType", "Port");
            bool portPage = typeSelected && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.WaitForDialog("SecpolFirewallWizardProtocol", WaitTimeout)
                && run.DialogValue("SecpolFirewallWizardNext") == "Next";
            bool enteredPort = portPage
                && run.SetDialogValue("SecpolFirewallWizardProtocol", "TCP")
                && run.SetDialogValue("SecpolFirewallWizardLocalPorts", "8443")
                && run.SetDialogValue("SecpolFirewallWizardRemotePorts", "Any");
            bool actionPage = enteredPort && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.SetDialogEnum("SecpolFirewallWizardAction", "Block")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool profilePage = actionPage
                && run.SetDialogValue("SecpolFirewallWizardProfiles", "Public")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool namePage = profilePage
                && run.SetDialogValue("SecpolFirewallWizardName", "E2E custom TCP 8443")
                && run.SetDialogValue("SecpolFirewallWizardDescription", "E2E isolated rule fixture")
                && run.DialogValue("SecpolFirewallWizardFinish") == "Finish";
            bool created = namePage && run.ClickDialogButton("SecpolFirewallWizardFinish")
                && run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);
            string createdRuleId = SecpolPolicyFixture.FindFirewallRuleNativeId(createPath, "E2E custom TCP 8443");
            string actionEntry = SecpolPolicyFixture.FirewallRuleEntryId(createdRuleId, "action");
            string protocolEntry = SecpolPolicyFixture.FirewallRuleEntryId(createdRuleId, "protocol");
            string portEntry = SecpolPolicyFixture.FirewallRuleEntryId(createdRuleId, "local-ports");
            string profileEntry = SecpolPolicyFixture.FirewallRuleEntryId(createdRuleId, "profiles");
            bool readback = created
                && SecpolPolicyFixture.EnumValue(createPath, actionEntry, "configured") == "block"
                && SecpolPolicyFixture.StringValue(createPath, protocolEntry, "configured") == "TCP"
                && SecpolPolicyFixture.StringListValue(createPath, portEntry, "configured").SequenceEqual(["8443"], StringComparer.Ordinal)
                && SecpolPolicyFixture.StringListValue(createPath, profileEntry, "configured").SequenceEqual(["public"], StringComparer.Ordinal)
                && SecpolPolicyFixture.OperationCount(createPath) == 1;
            E2EResults.Record(
                "secpol.firewall.port-wizard-create-linked-filter-readback",
                inboundReady && wizardOpened && typeSelected && portPage && enteredPort && actionPage && profilePage && namePage && readback,
                $"Created={created}; name='{createdRuleId}'; action={SecpolPolicyFixture.EnumValue(createPath, actionEntry, "configured")}; protocol={SecpolPolicyFixture.StringValue(createPath, protocolEntry, "configured")}; ports=[{string.Join(" | ", SecpolPolicyFixture.StringListValue(createPath, portEntry, "configured"))}]; profiles=[{string.Join(" | ", SecpolPolicyFixture.StringListValue(createPath, profileEntry, "configured"))}].");
            WaitForWizardAutoClose(
                run,
                "secpol.firewall.port-wizard-create-dialog-dismissed",
                createPath,
                "created port rule");
        }

        AssertNoFailuresSince(checkStart, "Firewall port-rule wizard did not preserve staging and creation semantics.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_ProgramAndCustomWizardsCreateTypedLinkedFilters()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;

        string programRoot = config.DataRootFor("secpol-firewall-program-wizard");
        string programPath = SecpolPolicyFixture.CreateFirewall(programRoot);
        using (SecpolRun run = SecpolRun.Open(programPath, programRoot))
        {
            bool pageReady = run.OpenFirewallOverview() && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            bool wizardOpened = pageReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool programStep = wizardOpened && run.SetDialogEnum("SecpolFirewallRuleWizardType", "Program")
                && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.WaitForDialog("SecpolFirewallWizardProgram", WaitTimeout);
            bool detailsEntered = programStep
                && run.SetDialogValue("SecpolFirewallWizardProgram", @"C:\E2E\Rule.exe")
                && run.SetDialogValue("SecpolFirewallWizardLocalAddresses", "10.20.0.0/16")
                && run.SetDialogValue("SecpolFirewallWizardRemoteAddresses", "192.0.2.0/24");
            bool actionStep = detailsEntered && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool profileStep = actionStep && run.SetDialogValue("SecpolFirewallWizardProfiles", "Domain")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool named = profileStep
                && run.SetDialogValue("SecpolFirewallWizardName", "E2E Program rule")
                && run.SetDialogValue("SecpolFirewallWizardDescription", "Program flow fixture");
            bool created = named && run.ClickDialogButton("SecpolFirewallWizardFinish")
                && run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);
            string nativeId = SecpolPolicyFixture.FindFirewallRuleNativeId(programPath, "E2E Program rule");
            bool exactProgramReadback = created
                && SecpolPolicyFixture.StringValue(programPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "program"), "configured") == @"C:\E2E\Rule.exe"
                && SecpolPolicyFixture.StringValue(programPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "protocol"), "configured") == "Any"
                && SecpolPolicyFixture.StringListValue(programPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "local-addresses"), "configured").SequenceEqual(["10.20.0.0/255.255.0.0"], StringComparer.Ordinal)
                && SecpolPolicyFixture.StringListValue(programPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "profiles"), "configured").SequenceEqual(["domain"], StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.firewall.program-wizard-linked-filter-readback",
                pageReady && wizardOpened && programStep && detailsEntered && actionStep && profileStep && named && exactProgramReadback,
                $"Program page={pageReady}; wizard={wizardOpened}; type step={programStep}; details={detailsEntered}; created={created}; native ID='{nativeId}'.");
            WaitForWizardAutoClose(
                run,
                "secpol.firewall.program-wizard-create-dialog-dismissed",
                programPath,
                "created program rule");
        }

        string customRoot = config.DataRootFor("secpol-firewall-custom-wizard");
        string customPath = SecpolPolicyFixture.CreateFirewall(customRoot);
        using (SecpolRun run = SecpolRun.Open(customPath, customRoot))
        {
            bool pageReady = run.OpenFirewallOverview() && run.ActivateListRow("Outbound Rules")
                && run.WaitForPageTitle("Outbound Rules", WaitTimeout);
            bool wizardOpened = pageReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool customStep = wizardOpened && run.SetDialogEnum("SecpolFirewallRuleWizardType", "Custom")
                && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.WaitForDialog("SecpolFirewallWizardProtocol", WaitTimeout)
                && run.DialogValue("SecpolFirewallWizardNext") == "Next";
            bool detailsEntered = customStep
                && run.SetDialogValue("SecpolFirewallWizardProtocol", "TCP")
                && run.SetDialogValue("SecpolFirewallWizardLocalPorts", "9443")
                && run.SetDialogValue("SecpolFirewallWizardRemotePorts", "Any")
                && run.SetDialogValue("SecpolFirewallWizardProgram", "Any")
                && run.SetDialogValue("SecpolFirewallWizardService", "E2EFixtureService")
                && run.SetDialogValue("SecpolFirewallWizardRemoteAddresses", "203.0.113.0/24");
            bool actionStep = detailsEntered && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.SetDialogEnum("SecpolFirewallWizardAction", "Block")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool profileStep = actionStep && run.SetDialogValue("SecpolFirewallWizardProfiles", "Public")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool named = profileStep
                && run.SetDialogValue("SecpolFirewallWizardName", "E2E Custom service rule")
                && run.SetDialogValue("SecpolFirewallWizardDescription", "Custom flow fixture");
            bool created = named && run.ClickDialogButton("SecpolFirewallWizardFinish")
                && run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);
            string nativeId = SecpolPolicyFixture.FindFirewallRuleNativeId(customPath, "E2E Custom service rule");
            bool exactCustomReadback = created
                && SecpolPolicyFixture.EnumValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "direction"), "configured") == "outbound"
                && SecpolPolicyFixture.StringValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "service"), "configured") == "E2EFixtureService"
                && SecpolPolicyFixture.StringValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "program"), "configured") == "Any"
                && SecpolPolicyFixture.StringValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "protocol"), "configured") == "TCP"
                && SecpolPolicyFixture.StringListValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "local-ports"), "configured").SequenceEqual(["9443"], StringComparer.Ordinal)
                && SecpolPolicyFixture.StringListValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "remote-addresses"), "configured").SequenceEqual(["203.0.113.0/255.255.255.0"], StringComparer.Ordinal)
                && SecpolPolicyFixture.EnumValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "action"), "configured") == "block"
                && SecpolPolicyFixture.StringListValue(customPath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "profiles"), "configured").SequenceEqual(["public"], StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.firewall.custom-wizard-linked-filter-readback",
                pageReady && wizardOpened && customStep && detailsEntered && actionStep && profileStep && named && exactCustomReadback,
                $"Outbound page={pageReady}; wizard={wizardOpened}; type/protocol step={customStep}; details={detailsEntered}; action step={actionStep}; profile step={profileStep}; name/Finish step={named}; created={created}; native ID='{nativeId}'.");
            WaitForWizardAutoClose(
                run,
                "secpol.firewall.custom-wizard-create-dialog-dismissed",
                customPath,
                "created custom rule");
        }

        AssertNoFailuresSince(checkStart, "Firewall Program/Custom wizards did not preserve their typed filters.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardCreatesRuleWithDuplicateDisplayName()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-duplicate-name");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string sharedName = "E2E inbound sample";

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool inboundReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            bool wizardOpened = inboundReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool programStep = wizardOpened && run.SetDialogEnum("SecpolFirewallRuleWizardType", "Program")
                && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.WaitForDialog("SecpolFirewallWizardProgram", WaitTimeout);
            bool detailsEntered = programStep
                && run.SetDialogValue("SecpolFirewallWizardProgram", @"C:\E2E\Rule.exe")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool actionStep = detailsEntered && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool profileStep = actionStep
                && run.SetDialogValue("SecpolFirewallWizardProfiles", "Domain")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool named = profileStep && run.SetDialogValue("SecpolFirewallWizardName", sharedName);
            bool created = named && run.ClickDialogButton("SecpolFirewallWizardFinish")
                && run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);
            int sharedNameCount = CountFirewallRulesNamed(fixturePath, sharedName);
            bool bothRulesStored = created && sharedNameCount == 2 && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
            E2EResults.Record(
                "secpol.firewall.wizard-duplicate-display-name-creates-second-rule",
                inboundReady && wizardOpened && programStep && detailsEntered && actionStep && profileStep && named && bothRulesStored,
                $"Inbound={inboundReady}; wizard={wizardOpened}; status='{run.FirewallDialogStatus}'; created={created}; rules named '{sharedName}' stored={sharedNameCount}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            WaitForWizardAutoClose(
                run,
                "secpol.firewall.duplicate-name-dialog-dismissed",
                fixturePath,
                "duplicate display name rule");
        }

        AssertNoFailuresSince(checkStart, "Firewall wizard refused a second rule with an existing display name.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardEnterOnCancelClosesWithoutWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-wizard-enter-cancel");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        string beforeWizard = SecpolPolicyFixture.Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        using (var automation = new UIA3Automation())
        {
            bool inboundReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            bool wizardOpened = inboundReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool cancelFocused = wizardOpened
                && ClassicDialogTests.FocusAutomationId(automation, "SecpolFirewallWizardCancel");
            bool closed = false;
            if (cancelFocused)
            {
                Keyboard.Type(VirtualKeyShort.RETURN);
                closed = run.WaitForDialogGone("SecpolFirewallWizardCancel", WaitTimeout);
            }

            bool unchanged = closed
                && SecpolPolicyFixture.Hash(fixturePath) == beforeWizard
                && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            E2EResults.Record(
                "secpol.firewall.wizard-enter-on-cancel-closes-without-write",
                inboundReady && wizardOpened && cancelFocused && closed && unchanged,
                $"Inbound={inboundReady}; wizard={wizardOpened}; Cancel focused={cancelFocused}; closed={closed}; fixture unchanged={unchanged}.");
        }

        AssertNoFailuresSince(checkStart, "Enter on the focused Cancel button advanced or wrote the Firewall rule wizard.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardStaleRevisionRereadsAndFinishSucceeds()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-wizard-stale");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
        const string ruleName = "E2E stale revision rule";

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool inboundReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout);
            bool wizardOpened = inboundReady && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            bool programStep = wizardOpened && run.SetDialogEnum("SecpolFirewallRuleWizardType", "Program")
                && run.ClickDialogButton("SecpolFirewallWizardNext")
                && run.WaitForDialog("SecpolFirewallWizardProgram", WaitTimeout);
            bool detailsEntered = programStep
                && run.SetDialogValue("SecpolFirewallWizardProgram", @"C:\E2E\Rule.exe")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool actionStep = detailsEntered && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool profileStep = actionStep
                && run.SetDialogValue("SecpolFirewallWizardProfiles", "Domain")
                && run.ClickDialogButton("SecpolFirewallWizardNext");
            bool named = profileStep && run.SetDialogValue("SecpolFirewallWizardName", ruleName);
            SecpolPolicyFixture.AdvanceFirewallRuleRevision(fixturePath, inboundId, "allow");
            bool stale = named && run.ClickDialogButton("SecpolFirewallWizardFinish")
                && run.WaitForFirewallDialogStatus("policy changed", WaitTimeout);
            bool notWritten = stale && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            bool retryEnabled = notWritten && run.WaitForDialogControlVisibleAndEnabled("SecpolFirewallWizardFinish", WaitTimeout);
            bool created = retryEnabled && run.ClickDialogButton("SecpolFirewallWizardFinish")
                && run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);
            string nativeId = created ? SecpolPolicyFixture.FindFirewallRuleNativeId(fixturePath, ruleName) : string.Empty;
            bool readback = created
                && SecpolPolicyFixture.StringValue(fixturePath, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, "program"), "configured") == @"C:\E2E\Rule.exe"
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
            E2EResults.Record(
                "secpol.firewall.wizard-stale-revision-retry-creates-rule",
                inboundReady && wizardOpened && programStep && detailsEntered && actionStep && profileStep && named && stale && notWritten && readback,
                $"Inbound={inboundReady}; wizard={wizardOpened}; program step={programStep}; stale refused={stale}; status='{run.FirewallDialogStatus}'; operations before retry={SecpolPolicyFixture.OperationCount(fixturePath)}; created after retry={created}; readback={readback}.");
            WaitForWizardAutoClose(
                run,
                "secpol.firewall.wizard-stale-revision-dialog-dismissed",
                fixturePath,
                "retried stale rule wizard");
        }

        AssertNoFailuresSince(checkStart, "A stale Firewall wizard revision blocked the later Finish.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardTitleFollowsRuleDirection()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-wizard-title");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool inboundOpened = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForPageTitle("Inbound Rules", WaitTimeout)
                && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            string inboundTitle = inboundOpened ? Win32.TitleOf(Win32.GetForegroundWindow()) : string.Empty;
            E2EResults.Record(
                "secpol.firewall.wizard-title-inbound",
                inboundOpened && inboundTitle == "New Inbound Rule",
                $"Inbound wizard opened={inboundOpened}; title='{inboundTitle}'.");
            CancelDialog(run, "SecpolFirewallWizardCancel", "secpol.firewall.wizard-title-inbound-dismissed", fixturePath, "inbound wizard");

            bool outboundOpened = run.SelectTreeItem("Windows Defender Firewall with Advanced Security - Local Group Policy Object")
                && run.WaitForRows(["Inbound Rules", "Outbound Rules", "Connection Security Rules"], WaitTimeout)
                && run.ActivateListRow("Outbound Rules")
                && run.WaitForPageTitle("Outbound Rules", WaitTimeout)
                && run.ClickFirewallNewRule()
                && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout);
            string outboundTitle = outboundOpened ? Win32.TitleOf(Win32.GetForegroundWindow()) : string.Empty;
            E2EResults.Record(
                "secpol.firewall.wizard-title-outbound",
                outboundOpened && outboundTitle == "New Outbound Rule",
                $"Outbound wizard opened={outboundOpened}; title='{outboundTitle}'.");
            CancelDialog(run, "SecpolFirewallWizardCancel", "secpol.firewall.wizard-title-outbound-dismissed", fixturePath, "outbound wizard");
        }

        AssertNoFailuresSince(checkStart, "The Firewall rule wizard title did not follow the rule direction.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_RefusedRuleSaveKeepsDraftSelection()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-firewall-refused-draft");
        string fixturePath = SecpolPolicyFixture.CreateFirewall(
            dataRoot,
            includeDirectionalRules: true,
            includeEditableRuleDetails: true);
        const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageReady = run.OpenFirewallOverview()
                && run.ActivateListRow("Inbound Rules")
                && run.WaitForRowsContaining("E2E inbound sample", WaitTimeout);
            bool editorOpen = pageReady && run.SelectRuleRowContaining("E2E inbound sample")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);
            bool staged = editorOpen && run.SetDialogEnum("SecpolFirewallRuleAction", "Block");
            SecpolPolicyFixture.AdvanceFirewallRuleRevision(fixturePath, inboundId, "allow");
            bool refused = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply")
                && run.WaitForFirewallDialogStatus("changed since it was read", WaitTimeout);
            bool draftKept = refused && run.DialogSelectedItem("SecpolFirewallRuleAction") == "Block";
            E2EResults.Record(
                "secpol.firewall.refused-save-keeps-draft",
                pageReady && editorOpen && staged && refused && draftKept,
                $"Page={pageReady}; editor={editorOpen}; staged={staged}; status='{run.FirewallDialogStatus}'; action draft='{run.DialogSelectedItem("SecpolFirewallRuleAction")}'.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A refused Firewall rule save discarded the staged draft.");
    }

    private static void CancelDialog(
        SecpolRun run,
        string cancelId,
        string checkId,
        string fixturePath,
        string after)
    {
        string beforeCancel = SecpolPolicyFixture.Hash(fixturePath);
        bool clicked = run.ClickDialogButton(cancelId);
        bool dismissed = run.WaitForDialogGone(cancelId, WaitTimeout);
        bool unchanged = SecpolPolicyFixture.Hash(fixturePath) == beforeCancel;
        E2EResults.Record(
            checkId,
            clicked && dismissed && unchanged,
            $"{after}: cancel clicked={clicked}, dismissed={dismissed}, fixture unchanged={unchanged}.");
    }

    private static void WaitForWizardAutoClose(
        SecpolRun run,
        string checkId,
        string fixturePath,
        string after)
    {
        string beforeClose = SecpolPolicyFixture.Hash(fixturePath);
        bool closed = run.WaitForDialogGone("SecpolFirewallWizardCancel", WaitTimeout);
        bool unchanged = SecpolPolicyFixture.Hash(fixturePath) == beforeClose;
        E2EResults.Record(
            checkId,
            closed && unchanged,
            $"{after}: wizard auto-closed={closed}, fixture unchanged={unchanged}.");
    }

    /// <summary>Counts the stored Firewall rules whose configured display name equals the given text.</summary>
    private static int CountFirewallRulesNamed(string path, string displayName)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("entries").EnumerateArray().Count(entry =>
            (entry.GetProperty("id").GetString() ?? string.Empty).StartsWith("firewall.rule.", StringComparison.Ordinal) &&
            (entry.GetProperty("id").GetString() ?? string.Empty).EndsWith(".display-name", StringComparison.Ordinal) &&
            entry.GetProperty("configured").TryGetProperty("text", out JsonElement text) &&
            string.Equals(text.GetString(), displayName, StringComparison.Ordinal));
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
