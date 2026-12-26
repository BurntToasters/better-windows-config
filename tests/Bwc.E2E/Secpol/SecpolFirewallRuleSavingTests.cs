using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// What the wizard, the properties and the rule commands do with an answer that is not a plain "saved", and which values
/// they take and send. F117 to F135 of docs/failure-modes/secpol-firewall.md list the ways to fail.
/// </summary>
[TestClass]
public sealed class SecpolFirewallRuleSavingTests
{
    private const string InboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
    private const string InboundName = "E2E inbound sample";
    private const string ResultVariable = "BWC_E2E_SECPOL_FIXTURE_FIREWALL_RESULT";
    private const string NextRefreshText = "next policy refresh";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardPartialCreateCannotRunAgain()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (string Name, string Variable, string Value, bool SnapshotReturned)[] cases =
        [
            ("verify-mismatch", ResultVariable, "verify-mismatch", true),
            ("write-not-reported", ResultVariable, "write-not-reported", true),
            ("readback-failed", "BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE", "1", false),
        ];
        int checkStart = Start();
        foreach ((string name, string variable, string value, bool snapshotReturned) in cases)
        {
            const string ruleName = "E2E written rule";
            string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-partial-create-" + name);
            string fixturePath = CreateFixture(dataRoot);
            using SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, Environment(variable, value));
            bool namePage = OpenRules(run) && FillProgramWizard(run, ruleName);
            bool finishClicked = namePage && run.ClickDialogButton("SecpolFirewallWizardFinish");
            bool written = finishClicked && ControlTestSupport.WaitUntil(
                () => SecpolPolicyFixture.OperationCount(fixturePath) == 1, WaitTimeout);
            bool closeOffered = written && run.WaitForDialogControlVisibleAndEnabled("SecpolFirewallWizardClose", WaitTimeout);
            string status = run.FirewallDialogStatus;
            bool finishLocked = closeOffered && run.DialogControlDisabled("SecpolFirewallWizardFinish");
            bool nameLocked = closeOffered && run.DialogControlDisabled("SecpolFirewallWizardName");
            bool listUpdated = !snapshotReturned || run.WaitForRowsContaining(ruleName, WaitTimeout);
            _ = run.ClickDialogButton("SecpolFirewallWizardFinish");
            Keyboard.Type(VirtualKeyShort.RETURN);
            bool closed = run.WaitForDialogGone("SecpolFirewallWizardFinish", WaitTimeout);
            int stored = CountRulesNamed(fixturePath, ruleName);
            E2EResults.Record(
                "secpol.firewall.wizard-partial-create-runs-once." + name,
                namePage && written && finishLocked && nameLocked && closed && stored == 1 &&
                    SecpolPolicyFixture.OperationCount(fixturePath) == 1,
                $"Name page={namePage}; written={written}; Finish locked={finishLocked}; name locked={nameLocked}; closed by Enter={closed}; rules stored={stored}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}; status='{status}'.");
            E2EResults.Record(
                "secpol.firewall.wizard-partial-create-shown-in-list." + name,
                listUpdated && IsSentence(status),
                $"Row shown behind the wizard={listUpdated} (expected={snapshotReturned}); status='{status}'.");
            if (!closed)
            {
                CloseWizard(run);
            }
        }

        AssertNoFailuresSince(checkStart, "A firewall rule that was already written could be created again.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_SavedButNotRefreshedIsNoFailure()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        const string ruleName = "E2E rule for the next refresh";
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-refresh-failed");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, Environment(ResultVariable, "refresh-failed")))
        {
            bool created = OpenRules(run) && FillProgramWizard(run, ruleName) &&
                run.ClickDialogButton("SecpolFirewallWizardFinish") &&
                run.WaitForFirewallDialogStatus(NextRefreshText, WaitTimeout);
            string wizardStatus = run.FirewallDialogStatus;
            bool finishLocked = created && run.DialogControlDisabled("SecpolFirewallWizardFinish");
            CloseWizard(run);
            bool wizardClosed = run.WaitForDialogGone("SecpolFirewallWizardFinish", WaitTimeout);
            bool listed = wizardClosed && run.WaitForRowsContaining(ruleName, WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.wizard-saved-without-refresh",
                created && finishLocked && listed && CountRulesNamed(fixturePath, ruleName) == 1,
                $"Status='{wizardStatus}'; Finish locked={finishLocked}; closed={wizardClosed}; listed={listed}.");

            bool edited = listed && OpenProperties(run) &&
                run.SetDialogEnum("SecpolFirewallRuleAction", "Block") &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus(NextRefreshText, WaitTimeout);
            string sheetStatus = run.FirewallDialogStatus;
            bool nothingOpen = edited && run.DialogControlDisabled("SecpolFirewallRulePropertiesApply");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
            bool sheetClosed = run.WaitForDialogGone("SecpolFirewallRulePropertiesCancel", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.properties-saved-without-refresh",
                edited && nothingOpen && Stored(fixturePath, "action") == "block",
                $"Status='{sheetStatus}'; Apply disabled={nothingOpen}; stored action={Stored(fixturePath, "action")}.");

            bool disabled = sheetClosed && run.SelectRuleRowContaining(InboundName) && run.ClickFirewallDisableRule() &&
                WaitForMessage(run, NextRefreshText);
            E2EResults.Record(
                "secpol.firewall.command-saved-without-refresh",
                disabled && !IsEnabled(fixturePath),
                $"Message='{Messages(run)}'; stored enabled={IsEnabled(fixturePath)}.");
        }

        AssertNoFailuresSince(checkStart, "A saved firewall change was shown as a failure, because only the refresh failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_RefusedSaveDoesNotRevertAnotherChange()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-refused-other-change");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool staged = OpenRules(run) && OpenProperties(run) && run.SetDialogEnum("SecpolFirewallRuleAction", "Block");
            SecpolPolicyFixture.AdvanceFirewallRuleList(fixturePath, InboundId, "remote-addresses", ["203.0.113.9"]);
            SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "description", "Changed by another administrator");
            bool refused = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("changed since it was read", WaitTimeout);
            string shownAddress = run.DialogValue("SecpolFirewallRuleRemoteAddresses");
            string shownDescription = run.DialogValue("SecpolFirewallRuleDescription");
            string draftAction = run.DialogSelectedItem("SecpolFirewallRuleAction");
            E2EResults.Record(
                "secpol.firewall.refused-save-shows-the-other-change",
                refused && shownAddress == "203.0.113.9" && shownDescription == "Changed by another administrator" &&
                    draftAction == "Block",
                $"Refused={refused}; address box='{shownAddress}'; description box='{shownDescription}'; action draft='{draftAction}'.");

            bool applied = refused && run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("Applied and verified", WaitTimeout);
            string[] sent = SecpolPolicyFixture.OperationCount(fixturePath) == 1
                ? SecpolPolicyFixture.OperationEntryIds(fixturePath, 0)
                : [];
            string[] addresses = SecpolPolicyFixture.StringListValue(fixturePath, Entry("remote-addresses"), "configured");
            E2EResults.Record(
                "secpol.firewall.second-apply-sends-only-the-edit",
                applied && Stored(fixturePath, "action") == "block" &&
                    addresses.SequenceEqual(["203.0.113.9"], StringComparer.Ordinal) &&
                    StoredText(fixturePath, "description") == "Changed by another administrator" &&
                    sent.SequenceEqual([Entry("action")], StringComparer.Ordinal),
                $"Applied={applied}; addresses=[{string.Join(" | ", addresses)}]; description='{StoredText(fixturePath, "description")}'; fields sent={sent.Length}; status='{run.FirewallDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Apply after a refused save wrote old values over the change of another administrator.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_FirstValueAfterARefusedSaveIsAnEdit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        const string firstDescription = "E2E fixture rule";
        const string otherDescription = "Changed by another administrator";
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-first-value-refused");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool staged = OpenRules(run) && OpenProperties(run) &&
                run.SetDialogEnum("SecpolFirewallRuleAction", "Block") &&
                run.SetDialogValue("SecpolFirewallRuleDescription", "Text of this user") &&
                run.SetDialogValue("SecpolFirewallRuleRemoteAddresses", "198.51.100.5");
            SecpolPolicyFixture.AdvanceFirewallRuleRevision(fixturePath, InboundId, "allow-bypass");
            SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "description", otherDescription);
            SecpolPolicyFixture.AdvanceFirewallRuleList(fixturePath, InboundId, "remote-addresses", ["198.51.100.5"]);
            bool refused = staged && run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("changed since it was read", WaitTimeout);
            string draftAction = run.DialogSelectedItem("SecpolFirewallRuleAction");
            string draftDescription = run.DialogValue("SecpolFirewallRuleDescription");
            E2EResults.Record(
                "secpol.firewall.refused-save-keeps-the-draft",
                refused && draftAction == "Block" && draftDescription == "Text of this user" &&
                    run.DialogButtonEnabled("SecpolFirewallRulePropertiesApply"),
                $"Staged={staged}; refused={refused}; action draft='{draftAction}'; description draft='{draftDescription}'.");

            // The policy holds other values by now, so the first ones have to be saved.
            bool firstValues = refused && run.SetDialogEnum("SecpolFirewallRuleAction", "Allow") &&
                run.SetDialogValue("SecpolFirewallRuleDescription", firstDescription);
            bool isEdit = firstValues && run.DialogButtonEnabled("SecpolFirewallRulePropertiesApply");
            bool closed = firstValues && run.ClickDialogButton("SecpolFirewallRulePropertiesOk") &&
                run.WaitForDialogGone("SecpolFirewallRulePropertiesOk", WaitTimeout);
            string[] sent = SecpolPolicyFixture.OperationCount(fixturePath) == 1
                ? SecpolPolicyFixture.OperationEntryIds(fixturePath, 0)
                : [];
            E2EResults.Record(
                "secpol.firewall.first-value-after-refused-save-is-saved",
                isEdit && closed && Stored(fixturePath, "action") == "allow" && StoredText(fixturePath, "description") == firstDescription &&
                    sent.Order(StringComparer.Ordinal).SequenceEqual(new[] { Entry("action"), Entry("description") }.Order(StringComparer.Ordinal), StringComparer.Ordinal),
                $"First values shown={firstValues}; Apply enabled={isEdit}; closed by OK={closed}; stored action={Stored(fixturePath, "action")}; stored description='{StoredText(fixturePath, "description")}'; fields sent={string.Join(",", sent.Select(id => id[(id.LastIndexOf('.') + 1)..]))}.");
            if (!closed)
            {
                _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
            }
        }

        AssertNoFailuresSince(checkStart, "OK closed the rule sheet with another value in a box than in the policy.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_FirstValueAfterAPartialSaveIsAnEdit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-first-value-partial");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, Environment(ResultVariable, "verify-mismatch")))
        {
            bool saved = OpenRules(run) && OpenProperties(run) &&
                run.SetDialogToggle("SecpolFirewallRuleEnabled", false) &&
                run.SetDialogValue("SecpolFirewallRuleRemotePorts", "8080") &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                ControlTestSupport.WaitUntil(
                    () => SecpolPolicyFixture.OperationCount(fixturePath) == 1 && run.DialogButtonEnabled("SecpolFirewallRulePropertiesCancel"),
                    WaitTimeout);
            bool nothingLeft = saved && !IsEnabled(fixturePath) && run.DialogControlDisabled("SecpolFirewallRulePropertiesApply");
            E2EResults.Record(
                "secpol.firewall.saved-part-is-no-edit",
                nothingLeft,
                $"Saved={saved}; stored enabled={IsEnabled(fixturePath)}; Apply disabled={run.DialogControlDisabled("SecpolFirewallRulePropertiesApply")}; status='{run.FirewallDialogStatus}'.");

            bool firstValues = saved && run.SetDialogToggle("SecpolFirewallRuleEnabled", true) &&
                run.SetDialogValue("SecpolFirewallRuleRemotePorts", "Any");
            bool isEdit = firstValues && run.DialogButtonEnabled("SecpolFirewallRulePropertiesApply");
            bool written = isEdit && run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                ControlTestSupport.WaitUntil(() => SecpolPolicyFixture.OperationCount(fixturePath) == 2, WaitTimeout);
            string ports = List(fixturePath, InboundId, "remote-ports");
            E2EResults.Record(
                "secpol.firewall.first-value-after-partial-save-is-saved",
                written && IsEnabled(fixturePath) && ports == "Any",
                $"First values shown={firstValues}; Apply enabled={isEdit}; written={written}; stored enabled={IsEnabled(fixturePath)}; stored ports='{ports}'.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A rule stayed disabled although its sheet showed it as enabled.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_FirstValueAfterAnUnreadSaveIsAnEdit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-first-value-unread");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(
            fixturePath, dataRoot, Environment("BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE", "1")))
        {
            bool saved = OpenRules(run) && OpenProperties(run) &&
                run.SetDialogToggle("SecpolFirewallRuleEnabled", false) &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                ControlTestSupport.WaitUntil(
                    () => SecpolPolicyFixture.OperationCount(fixturePath) == 1 && run.DialogButtonEnabled("SecpolFirewallRulePropertiesCancel"),
                    WaitTimeout);
            bool firstValue = saved && !IsEnabled(fixturePath) && run.SetDialogToggle("SecpolFirewallRuleEnabled", true);
            bool isEdit = firstValue && run.DialogButtonEnabled("SecpolFirewallRulePropertiesApply");

            // The sheet still has the revision from before the save, so the first try brings the policy and the second one saves.
            bool refused = isEdit && run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("changed since it was read", WaitTimeout);
            bool draftKept = refused && run.DialogToggleValue("SecpolFirewallRuleEnabled") &&
                run.DialogButtonEnabled("SecpolFirewallRulePropertiesApply");
            bool written = draftKept && run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                ControlTestSupport.WaitUntil(() => SecpolPolicyFixture.OperationCount(fixturePath) == 2, WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.first-value-after-unread-save-is-saved",
                written && IsEnabled(fixturePath),
                $"Saved={saved}; first value shown={firstValue}; Apply enabled={isEdit}; refused with the new policy={refused}; draft kept={draftKept}; written={written}; stored enabled={IsEnabled(fixturePath)}; status='{run.FirewallDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A rule stayed disabled although its sheet showed it as enabled.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_SameValueInAnotherFormIsNoEdit()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        const string description = "First line\r\nSecond line";
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-same-value");
        string fixturePath = CreateFixture(dataRoot);
        SecpolPolicyFixture.AdvanceFirewallRuleText(fixturePath, InboundId, "description", description);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRules(run) && OpenProperties(run);
            string shown = run.DialogValue("SecpolFirewallRuleDescription");
            bool cleanAtStart = opened && run.DialogControlDisabled("SecpolFirewallRulePropertiesApply");
            bool retyped = opened &&
                run.SetDialogValue("SecpolFirewallRuleLocalPorts", "8443, 443") &&
                run.SetDialogValue("SecpolFirewallRuleLocalAddresses", "10.20.0.0/16") &&
                run.SetDialogValue("SecpolFirewallRuleProtocol", "tcp") &&
                run.SetDialogValue("SecpolFirewallRuleProfiles", "private, DOMAIN");
            bool stillClean = retyped && run.DialogControlDisabled("SecpolFirewallRulePropertiesApply");
            E2EResults.Record(
                "secpol.firewall.same-value-in-another-form-is-no-edit",
                cleanAtStart && stillClean && shown.Contains("Second line", StringComparison.Ordinal),
                $"Opened={opened}; Apply disabled at start={cleanAtStart}; after the same values in other forms={stillClean}; description box='{Escape(shown)}'.");

            bool applied = opened && run.SetDialogEnum("SecpolFirewallRuleAction", "Block") &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("Applied and verified", WaitTimeout);
            string[] sent = SecpolPolicyFixture.OperationCount(fixturePath) == 1
                ? SecpolPolicyFixture.OperationEntryIds(fixturePath, 0)
                : [];
            E2EResults.Record(
                "secpol.firewall.description-with-line-breaks-is-not-sent",
                applied && StoredText(fixturePath, "description") == description &&
                    sent.SequenceEqual([Entry("action")], StringComparer.Ordinal),
                $"Applied={applied}; fields sent={sent.Length}; stored description='{Escape(StoredText(fixturePath, "description"))}'; status='{run.FirewallDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "The rule properties sent a field that nobody edited.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardTakesTheFormsOfWindows()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-wizard-forms");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        using (var automation = new UIA3Automation())
        {
            const string ruleName = "E2E forms of Windows";
            const string program = @"%ProgramFiles%\Bwc E2E\inert.exe";
            bool details = OpenRules(run) && OpenCustomDetails(run) && SetValues(run,
                ("Protocol", "tcp"),
                ("LocalPorts", "rpc, 5000-5010"),
                ("LocalAddresses", "10.1.2.3/8"),
                ("RemoteAddresses", "localsubnet, 192.0.2.10-192.0.2.20, 2001:DB8:0:0::1"),
                ("Program", program));
            bool created = details && FinishFromDetails(run, "domain, PRIVATE", ruleName);
            string status = run.FirewallDialogStatus;
            string id = created ? SecpolPolicyFixture.FindFirewallRuleNativeId(fixturePath, ruleName) : string.Empty;
            string ports = List(fixturePath, id, "local-ports");
            string local = List(fixturePath, id, "local-addresses");
            string remote = List(fixturePath, id, "remote-addresses");
            string storedProgram = Text(fixturePath, id, "program");
            E2EResults.Record(
                "secpol.firewall.wizard-takes-words-ranges-and-variables",
                created && Text(fixturePath, id, "protocol") == "TCP" && ports == "RPC, 5000-5010" &&
                    local == "10.0.0.0/255.0.0.0" && remote == "LocalSubnet, 192.0.2.10-192.0.2.20, 2001:db8::1" &&
                    storedProgram == program && List(fixturePath, id, "profiles") == "domain, private",
                $"Details={details}; created={created}; status='{status}'; ports='{ports}'; local='{local}'; remote='{remote}'; program='{storedProgram}'.");
            _ = run.WaitForDialogGone("SecpolFirewallWizardCancel", WaitTimeout);

            const string numberName = "E2E protocol number";
            bool numberDetails = OpenCustomDetails(run) && SetValues(run, ("Protocol", "47"), ("Program", "system"));
            bool numberCreated = numberDetails && FinishFromDetails(run, "Any", numberName);
            string numberId = numberCreated ? SecpolPolicyFixture.FindFirewallRuleNativeId(fixturePath, numberName) : string.Empty;
            E2EResults.Record(
                "secpol.firewall.wizard-takes-protocol-number-and-system",
                numberCreated && Text(fixturePath, numberId, "protocol") == "47" && Text(fixturePath, numberId, "program") == "System",
                $"Details={numberDetails}; created={numberCreated}; status='{run.FirewallDialogStatus}'; protocol='{Text(fixturePath, numberId, "protocol")}'; program='{Text(fixturePath, numberId, "program")}'.");
            _ = run.WaitForDialogGone("SecpolFirewallWizardCancel", WaitTimeout);

            const string linesName = "E2E two lines";
            bool namePage = FillProgramWizard(run, linesName) &&
                ClassicDialogTests.FocusAutomationId(automation, "SecpolFirewallWizardDescription");
            if (namePage)
            {
                Keyboard.Type("First");
                Keyboard.Type(VirtualKeyShort.RETURN);
                Keyboard.Type("Second");
            }

            bool typed = namePage && ControlTestSupport.WaitUntil(
                () => run.DialogValue("SecpolFirewallWizardDescription").EndsWith("Second", StringComparison.Ordinal), WaitTimeout);
            bool stillOpen = typed && run.DialogControlEnabled("SecpolFirewallWizardFinish") && CountRulesNamed(fixturePath, linesName) == 0;
            bool linesCreated = stillOpen && run.ClickDialogButton("SecpolFirewallWizardFinish") &&
                run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);
            string linesStatus = run.FirewallDialogStatus;
            string linesId = linesCreated ? SecpolPolicyFixture.FindFirewallRuleNativeId(fixturePath, linesName) : string.Empty;
            string description = Text(fixturePath, linesId, "description");
            E2EResults.Record(
                "secpol.firewall.wizard-description-keeps-its-lines",
                linesCreated && description == "First\r\nSecond",
                $"Typed={typed}; still open after Enter={stillOpen}; created={linesCreated}; status='{linesStatus}'; stored='{Escape(description)}'.");
            if (!linesCreated)
            {
                CloseWizard(run);
            }

            _ = run.WaitForDialogGone("SecpolFirewallWizardFinish", WaitTimeout);
        }

        AssertNoFailuresSince(checkStart, "The firewall wizard refused a value that Windows takes.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_WizardNamesTheRefusedValue()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        (string Field, string Value, string Label, string Item)[] refused =
        [
            ("Protocol", "300", "Protocol", "300"),
            ("LocalPorts", "443, 70000", "Local ports", "70000"),
            ("RemotePorts", "RPC", "Remote ports", "RPC"),
            ("LocalAddresses", "LocalSubnet", "Local addresses", "LocalSubnet"),
            ("RemoteAddresses", "192.0.2.1, 10.0.0.0/abc", "Remote addresses", "10.0.0.0/abc"),
            ("RemoteAddresses", "10", "Remote addresses", "10"),
            ("Program", "inert.exe", "Program", "inert.exe"),
            ("Program", "", "Program", "Program"),
            ("Service", "a/b", "Service", "a/b"),
        ];
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-wizard-refused");
        string fixturePath = CreateFixture(dataRoot);
        string before = SecpolPolicyFixture.Hash(fixturePath);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool details = OpenRules(run) && OpenCustomDetails(run);
            foreach ((string field, string value, string label, string item) in refused)
            {
                string control = "SecpolFirewallWizard" + field;
                string valid = run.DialogValue(control);
                bool stayed = details && run.SetDialogValue(control, value) &&
                    run.ClickDialogButton("SecpolFirewallWizardNext") &&
                    run.WaitForFirewallDialogStatus(item, WaitTimeout) && run.DialogControlVisible("SecpolFirewallWizardProtocol");
                string status = run.FirewallDialogStatus;
                E2EResults.Record(
                    $"secpol.firewall.wizard-names-refused-value.{field}.{(value.Length == 0 ? "empty" : item.Replace('/', '-'))}",
                    stayed && status.Contains(label, StringComparison.Ordinal) && IsSentence(status),
                    $"Value='{value}'; page kept={stayed}; status='{status}'.");
                _ = run.SetDialogValue(control, valid);
            }

            bool conflict = details && SetValues(run, ("Protocol", "ICMPv4"), ("LocalPorts", "80")) &&
                run.ClickDialogButton("SecpolFirewallWizardNext") && run.WaitForFirewallDialogStatus("80", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.wizard-ports-need-tcp-or-udp",
                conflict && run.FirewallDialogStatus.Contains("TCP or UDP", StringComparison.Ordinal) &&
                    run.DialogControlVisible("SecpolFirewallWizardProtocol"),
                $"Status='{run.FirewallDialogStatus}'.");
            bool profiles = details && SetValues(run, ("Protocol", "TCP"), ("LocalPorts", "80")) &&
                run.ClickDialogButton("SecpolFirewallWizardNext") && run.ClickDialogButton("SecpolFirewallWizardNext") &&
                run.SetDialogValue("SecpolFirewallWizardProfiles", "Domain, Home") &&
                run.ClickDialogButton("SecpolFirewallWizardNext") && run.WaitForFirewallDialogStatus("Home", WaitTimeout);
            string profileStatus = run.FirewallDialogStatus;
            bool name = profiles && run.SetDialogValue("SecpolFirewallWizardProfiles", "Domain") &&
                run.ClickDialogButton("SecpolFirewallWizardNext") &&
                run.SetDialogValue("SecpolFirewallWizardName", "a|b") &&
                run.ClickDialogButton("SecpolFirewallWizardFinish") && run.WaitForFirewallDialogStatus("a|b", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.wizard-names-refused-profile-and-name",
                profiles && name && SecpolPolicyFixture.Hash(fixturePath) == before,
                $"Profile status='{profileStatus}'; name status='{run.FirewallDialogStatus}'; fixture unchanged={SecpolPolicyFixture.Hash(fixturePath) == before}.");
            _ = run.ClickDialogButton("SecpolFirewallWizardCancel");
        }

        AssertNoFailuresSince(checkStart, "The firewall wizard did not say which value it refuses.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_SheetNamesTheRefusedValue()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-sheet-refused");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRules(run) && OpenProperties(run);
            bool refused = opened && run.SetDialogValue("SecpolFirewallRuleRemoteAddresses", "192.0.2.7, 10.0.0.0/abc") &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("10.0.0.0/abc", WaitTimeout);
            string status = run.FirewallDialogStatus;
            E2EResults.Record(
                "secpol.firewall.sheet-names-refused-address",
                refused && status.Contains("Remote addresses", StringComparison.Ordinal) && IsSentence(status) &&
                    run.DialogValue("SecpolFirewallRuleRemoteAddresses") == "192.0.2.7, 10.0.0.0/abc" &&
                    run.DialogControlEnabled("SecpolFirewallRulePropertiesApply") &&
                    SecpolPolicyFixture.OperationCount(fixturePath) == 0,
                $"Opened={opened}; status='{status}'; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");

            bool types = opened && run.SetDialogValue("SecpolFirewallRuleRemoteAddresses", "192.0.2.7") &&
                run.SetDialogValue("SecpolFirewallRuleInterfaceTypes", "wired, REMOTE ACCESS") &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.sheet-interface-types-ignore-case",
                types && SecpolPolicyFixture.Integer(fixturePath, Entry("interface-types"), "configured", "integer") == 5,
                $"Applied={types}; status='{run.FirewallDialogStatus}'; mask={SecpolPolicyFixture.Integer(fixturePath, Entry("interface-types"), "configured", "integer")}.");
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "The rule properties did not say which value they refuse.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_FailedCommandShowsASentence()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-denied-sentence");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(
            fixturePath, dataRoot, Environment("BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED", "1")))
        {
            bool command = OpenRules(run) && run.SelectRuleRowContaining(InboundName) && run.ClickFirewallDisableRule() &&
                WaitForMessage(run, "Access was denied");
            E2EResults.Record(
                "secpol.firewall.denied-command-shows-a-sentence",
                command && IsSentence(Messages(run)) && IsEnabled(fixturePath),
                $"Message='{Messages(run)}'.");

            bool sheet = OpenProperties(run) && run.SetDialogEnum("SecpolFirewallRuleAction", "Block") &&
                run.ClickDialogButton("SecpolFirewallRulePropertiesApply") &&
                run.WaitForFirewallDialogStatus("Access was denied", WaitTimeout);
            string sheetStatus = run.FirewallDialogStatus;
            bool draftKept = run.DialogSelectedItem("SecpolFirewallRuleAction") == "Block";
            _ = run.ClickDialogButton("SecpolFirewallRulePropertiesCancel");
            _ = run.WaitForDialogGone("SecpolFirewallRulePropertiesCancel", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.denied-apply-shows-a-sentence",
                sheet && draftKept && IsSentence(sheetStatus),
                $"Status='{sheetStatus}'; draft kept={draftKept}.");

            bool wizard = FillProgramWizard(run, "E2E denied rule") && run.ClickDialogButton("SecpolFirewallWizardFinish") &&
                run.WaitForFirewallDialogStatus("Access was denied", WaitTimeout);
            string wizardStatus = run.FirewallDialogStatus;
            bool retry = wizard && run.WaitForDialogControlVisibleAndEnabled("SecpolFirewallWizardFinish", WaitTimeout);
            _ = run.ClickDialogButton("SecpolFirewallWizardCancel");
            E2EResults.Record(
                "secpol.firewall.denied-create-shows-a-sentence-and-can-be-repeated",
                wizard && retry && IsSentence(wizardStatus) && SecpolPolicyFixture.OperationCount(fixturePath) == 0,
                $"Status='{wizardStatus}'; Finish enabled again={retry}.");
        }

        AssertNoFailuresSince(checkStart, "A refused firewall change showed an internal name.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_EscapeInDeleteQuestionKeepsTheRule()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-delete-escape");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        using (var automation = new UIA3Automation())
        {
            bool asked = OpenRules(run) && run.SelectRuleRowContaining(InboundName) && run.ClickFirewallDeleteRule() &&
                run.WaitForDialog("DialogMessage", WaitTimeout);
            string buttons = run.DialogValue("DialogPrimary") + " / " + run.DialogValue("DialogSecondary");
            _ = asked && ClassicDialogTests.FocusAutomationId(automation, "DialogSecondary");
            if (asked)
            {
                Keyboard.Type(VirtualKeyShort.ESCAPE);
            }

            bool closed = asked && run.WaitForDialogGone("DialogMessage", WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.delete-question-escape-is-cancel",
                closed && buttons == "OK / Cancel" && SecpolPolicyFixture.HasEntry(fixturePath, Entry("identity")) &&
                    SecpolPolicyFixture.OperationCount(fixturePath) == 0,
                $"Asked={asked}; buttons='{buttons}'; closed by Escape={closed}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
            if (!closed)
            {
                _ = run.ClickDialogButton("DialogSecondary");
            }

            bool usable = closed && run.SelectRuleRowContaining(InboundName) && run.ClickFirewallDisableRule() &&
                ControlTestSupport.WaitUntil(() => !IsEnabled(fixturePath), WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.command-works-after-cancelled-delete",
                usable,
                $"Disable after the cancelled question={usable}.");
        }

        AssertNoFailuresSince(checkStart, "Escape did not cancel the question before a firewall rule is deleted.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_RuleListShowsStateAndOffersOneCommand()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-rule-state");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool opened = OpenRules(run);
            IReadOnlyList<string> headers = run.RuleHeaders();
            string row = RowNamed(run, InboundName);
            string enabledCell = run.ListCellValue(row, 2);
            string actionCell = run.ListCellValue(row, 3);
            bool selected = opened && run.SelectRuleRowContaining(InboundName);
            (bool Enable, bool Disable) whileEnabled = Commands(run);
            E2EResults.Record(
                "secpol.firewall.rule-list-shows-enabled-and-action",
                opened && headers.SequenceEqual(["Name", "Identity", "Enabled", "Action", "Effective", "Status"], StringComparer.Ordinal) &&
                    enabledCell == "Yes" && actionCell == "Allow",
                $"Headers=[{string.Join(" | ", headers)}]; enabled='{enabledCell}'; action='{actionCell}'.");

            bool disabled = selected && run.ClickFirewallDisableRule() && ControlTestSupport.WaitUntil(
                () => run.ListCellValue(RowNamed(run, InboundName), 2) == "No", WaitTimeout);
            _ = run.SelectRuleRowContaining(InboundName);
            (bool Enable, bool Disable) whileDisabled = Commands(run);
            E2EResults.Record(
                "secpol.firewall.rule-list-offers-the-command-that-applies",
                disabled && whileEnabled == (false, true) && whileDisabled == (true, false),
                $"Enabled rule: Enable/Disable={whileEnabled}; disabled rule: Enable/Disable={whileDisabled}; cell changed={disabled}.");
        }

        AssertNoFailuresSince(checkStart, "The rule list did not show the state of a rule.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFirewall_CloseDuringARuleCommandWaitsForTheWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = Start();
        string dataRoot = GuiGate.Config.DataRootFor("secpol-firewall-close-during-write");
        string fixturePath = CreateFixture(dataRoot);
        using (SecpolRun run = SecpolRun.Open(
            fixturePath, dataRoot, Environment("BWC_E2E_SECPOL_FIXTURE_APPLY_DELAY_MS", "3000")))
        {
            bool started = OpenRules(run) && run.SelectRuleRowContaining(InboundName) && run.ClickFirewallDisableRule();
            bool pendingAtClose = started && IsEnabled(fixturePath);
            run.Session.Close();
            bool exited = ControlTestSupport.WaitUntil(() => run.Session.ExitCodeIfExited is not null, WaitTimeout);
            E2EResults.Record(
                "secpol.firewall.close-waits-for-the-write",
                started && pendingAtClose && exited && run.Session.ExitCodeIfExited == 0 && !IsEnabled(fixturePath) &&
                    SecpolPolicyFixture.OperationCount(fixturePath) == 1,
                $"Command started={started}; not written at close={pendingAtClose}; exited={exited} code={run.Session.ExitCodeIfExited}; stored enabled={IsEnabled(fixturePath)}; operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
        }

        AssertNoFailuresSince(checkStart, "Closing the window ended the app in the middle of a firewall write.");
    }

    private static int Start()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        return E2EResults.CheckCount;
    }

    private static string CreateFixture(string dataRoot) =>
        SecpolPolicyFixture.CreateFirewall(dataRoot, includeDirectionalRules: true, includeEditableRuleDetails: true);

    private static Dictionary<string, string> Environment(string name, string value) =>
        new(StringComparer.Ordinal) { [name] = value };

    private static bool OpenRules(SecpolRun run) =>
        run.OpenFirewallOverview() && run.ActivateListRow("Inbound Rules") && run.WaitForRowsContaining(InboundName, WaitTimeout);

    private static bool OpenProperties(SecpolRun run) =>
        run.SelectRuleRowContaining(InboundName) && run.ClickProperties() &&
        run.WaitForDialog("SecpolFirewallRulePropertiesStatus", WaitTimeout);

    /// <summary>Opens the wizard and fills it for a program rule up to its last page.</summary>
    private static bool FillProgramWizard(SecpolRun run, string ruleName) =>
        run.ClickFirewallNewRule() && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout) &&
        run.SetDialogEnum("SecpolFirewallRuleWizardType", "Program") && run.ClickDialogButton("SecpolFirewallWizardNext") &&
        run.WaitForDialog("SecpolFirewallWizardProgram", WaitTimeout) &&
        run.SetDialogValue("SecpolFirewallWizardProgram", @"C:\E2E\Rule.exe") &&
        run.ClickDialogButton("SecpolFirewallWizardNext") && run.ClickDialogButton("SecpolFirewallWizardNext") &&
        run.SetDialogValue("SecpolFirewallWizardProfiles", "Domain") && run.ClickDialogButton("SecpolFirewallWizardNext") &&
        run.SetDialogValue("SecpolFirewallWizardName", ruleName);

    private static bool OpenCustomDetails(SecpolRun run) =>
        run.ClickFirewallNewRule() && run.WaitForDialog("SecpolFirewallRuleWizardType", WaitTimeout) &&
        run.SetDialogEnum("SecpolFirewallRuleWizardType", "Custom") && run.ClickDialogButton("SecpolFirewallWizardNext") &&
        run.WaitForDialogControlVisibleAndEnabled("SecpolFirewallWizardProtocol", WaitTimeout);

    private static bool SetValues(SecpolRun run, params (string Field, string Value)[] values) =>
        values.All(item => run.SetDialogValue("SecpolFirewallWizard" + item.Field, item.Value));

    private static bool FinishFromDetails(SecpolRun run, string profiles, string ruleName) =>
        run.ClickDialogButton("SecpolFirewallWizardNext") && run.DialogControlVisible("SecpolFirewallWizardAction") &&
        run.ClickDialogButton("SecpolFirewallWizardNext") &&
        run.SetDialogValue("SecpolFirewallWizardProfiles", profiles) && run.ClickDialogButton("SecpolFirewallWizardNext") &&
        run.SetDialogValue("SecpolFirewallWizardName", ruleName) && run.ClickDialogButton("SecpolFirewallWizardFinish") &&
        run.WaitForFirewallDialogStatus("Created and verified", WaitTimeout);

    /// <summary>Close is shown after a rule was written, and Cancel before that.</summary>
    private static void CloseWizard(SecpolRun run)
    {
        _ = run.ClickDialogButton("SecpolFirewallWizardClose") || run.ClickDialogButton("SecpolFirewallWizardCancel");
        _ = run.WaitForDialogGone("SecpolFirewallWizardFinish", WaitTimeout);
    }

    private static (bool Enable, bool Disable) Commands(SecpolRun run) =>
        (run.FirewallCommandEnabled("SecpolFirewallEnableRule"), run.FirewallCommandEnabled("SecpolFirewallDisableRule"));

    private static string RowNamed(SecpolRun run, string name) =>
        run.ListRows().FirstOrDefault(row => row.Contains(name, StringComparison.Ordinal)) ?? string.Empty;

    /// <summary>The two places where the page itself speaks: the text above the list and the status bar.</summary>
    private static string Messages(SecpolRun run) =>
        run.PageStatus + " " + (run.Session.Find("StatusBar.Pane0")?.Name ?? string.Empty);

    private static bool WaitForMessage(SecpolRun run, string text) =>
        ControlTestSupport.WaitUntil(() => Messages(run).Contains(text, StringComparison.OrdinalIgnoreCase), WaitTimeout);

    /// <summary>A text for a user has no name of a status, an operation or an error of the program in it.</summary>
    private static bool IsSentence(string text) =>
        text.TrimEnd().EndsWith('.') &&
        !new[]
        {
            "PartialFailure", "ValidationRefused", "AccessDenied", "StaleRevision", "ReadbackMismatch", "RpcCallFailed",
            "FixtureReadbackFailed", "VerifyLocalFirewallRuleEdit", "ApplyLocalFirewallRule", "RefreshLocalPolicy",
        }.Any(name => text.Contains(name, StringComparison.Ordinal));

    private static string Entry(string field) => SecpolPolicyFixture.FirewallRuleEntryId(InboundId, field);

    private static string Stored(string path, string field) => SecpolPolicyFixture.EnumValue(path, Entry(field), "configured");

    private static string StoredText(string path, string field) => SecpolPolicyFixture.StringValue(path, Entry(field), "configured");

    private static bool IsEnabled(string path) => SecpolPolicyFixture.Boolean(path, Entry("enabled"), "configured", "boolean");

    private static string Text(string path, string nativeId, string field) => nativeId.Length == 0
        ? string.Empty
        : SecpolPolicyFixture.StringValue(path, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, field), "configured");

    private static string List(string path, string nativeId, string field) => nativeId.Length == 0
        ? string.Empty
        : string.Join(", ", SecpolPolicyFixture.StringListValue(path, SecpolPolicyFixture.FirewallRuleEntryId(nativeId, field), "configured"));

    private static string Escape(string text) =>
        text.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    private static int CountRulesNamed(string path, string displayName)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("entries").EnumerateArray().Count(entry =>
            (entry.GetProperty("id").GetString() ?? string.Empty).EndsWith(".display-name", StringComparison.Ordinal) &&
            entry.GetProperty("configured").TryGetProperty("text", out JsonElement text) &&
            string.Equals(text.GetString(), displayName, StringComparison.Ordinal));
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{System.Environment.NewLine}{string.Join(System.Environment.NewLine, failures)}");
    }
}
