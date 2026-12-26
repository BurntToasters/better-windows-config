using System.Security.Principal;
using System.Xml.Linq;
using Bwc.E2E.Harness;
using Bwc.SecurityPolicy.AppLocker;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// The AppLocker rule sheet: the question before a first rule, edits next to another administrator, accounts and rules of
/// several files (docs/failure-modes/secpol-applocker.md, AL25 to AL37).
/// </summary>
[TestClass]
public sealed class SecpolAppLockerRuleSheetTests
{
    private const string PathRuleId = "07fdf663-6a54-438f-bb55-f0e61e9c83af";
    private const string HashRuleId = "1978087a-130e-4b81-bcb6-f667ff56d4c9";
    private const string QuestionText = "SecpolAppLockerFirstRuleText";
    private const string PickerVariable = "BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT";
    private const string UsersSid = "S-1-5-32-545";
    private const string AdministratorsSid = "S-1-5-32-544";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_FirstRuleOffersTheDefaultRules()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("first-rule");
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool staged = run.OpenAppLockerCollection("Script Rules") && run.ClickAppLockerNewRule() &&
                run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout) && run.FillAppLockerPathRule("Only rule", @"C:\Tools\*");
            string before = File.ReadAllText(fixture.PolicyXmlPath);
            bool asked = staged && run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForDialog(QuestionText, WaitTimeout);
            string question = run.DialogAccessibleName(QuestionText);
            bool canceled = asked && run.ClickDialogButton("DialogTertiary") && run.WaitForDialogGone(QuestionText, WaitTimeout);
            bool draftKept = canceled && run.DialogValue("SecpolAppLockerRuleName") == "Only rule" &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolAppLockerApply", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.first-rule.cancel-saves-nothing",
                draftKept && question.Contains("default rules", StringComparison.Ordinal) &&
                    question.Contains("block", StringComparison.Ordinal) && File.ReadAllText(fixture.PolicyXmlPath) == before,
                $"Staged={staged}; asked={asked}; canceled={canceled}; draft kept={draftKept}; question='{question}'.");

            bool savedAlone = draftKept && run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForDialog(QuestionText, WaitTimeout) &&
                run.ClickDialogButton("DialogSecondary") && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            string[] alone = ScriptRules(fixture);
            E2EResults.Record(
                "secpol.applocker.first-rule.no-saves-only-the-new-rule",
                savedAlone && alone.Length == 1 && alone[0].EndsWith("|Only rule", StringComparison.Ordinal),
                $"Applied={savedAlone}; rules=[{string.Join("; ", alone)}]; status='{run.AppLockerDialogStatus}'.");
            _ = run.CloseAppLockerRule();

            // Someone else removes the rule while the list still shows it, so only the refused save tells the sheet.
            bool second = savedAlone && run.ClickAppLockerNewRule() && run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout) &&
                run.FillAppLockerPathRule("Rule with defaults", @"C:\Scripts\*");
            SecpolAppLockerFixture.Edit(fixture.PolicyXmlPath, document => SecpolAppLockerFixture.Rule(document, "Only rule")?.Remove());
            bool refused = second && run.ClickDialogButton("SecpolAppLockerApply") &&
                run.WaitForAppLockerDialogStatus("changed", WaitTimeout) && ScriptRules(fixture).Length == 0;
            bool askedAgain = refused && run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForDialog(QuestionText, WaitTimeout);
            bool savedWithDefaults = askedAgain && run.ClickDialogButton("DialogPrimary") &&
                run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            string[] withDefaults = ScriptRules(fixture);
            string[] expected = [.. AppLockerPolicyProvider.GetDefaultRules(AppLockerCollectionKind.Script)
                .Select(rule => $"{rule.RuleId:D}|{rule.Name}")];
            E2EResults.Record(
                "secpol.applocker.first-rule.yes-saves-the-default-rules-too",
                savedWithDefaults && expected.Length == 3 && withDefaults.Length == 4 && withDefaults[..3].SequenceEqual(expected) &&
                    withDefaults[3].EndsWith("|Rule with defaults", StringComparison.Ordinal),
                $"Refused={refused}; asked again={askedAgain}; applied={savedWithDefaults}; rules=[{string.Join("; ", withDefaults)}]; status='{run.AppLockerDialogStatus}'.");
            _ = run.CloseAppLockerRule();
            E2EResults.Record(
                "secpol.applocker.first-rule.list-shows-the-default-rules",
                savedWithDefaults && run.WaitForRowsContaining("(Default Rule) All scripts", WaitTimeout),
                $"Rows=[{string.Join(" | ", run.ListRows())}].");
        }

        AssertNoFailuresSince(checkStart, "The first AppLocker rule of a collection was saved without the offer of the default rules.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_NoQuestionWhenTheRuleBlocksNothingNew()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("no-question");
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool applied = run.OpenAppLockerCollection("Windows Installer Rules") && run.ClickAppLockerNewRule() &&
                run.WaitForDialog("SecpolAppLockerRuleProperties", WaitTimeout) && run.FillAppLockerPathRule("Audited rule", @"C:\Tools\*") &&
                run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.first-rule.audit-only-collection-is-not-asked",
                applied && !run.WaitForDialog(QuestionText, TimeSpan.FromMilliseconds(500)),
                $"Applied without a question={applied}; status='{run.AppLockerDialogStatus}'.");
            _ = run.CloseAppLockerRule();
        }

        AssertNoFailuresSince(checkStart, "A rule in an audited AppLocker collection was not saved directly.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_RefusedSaveKeepsTheChangeOfTheOtherAdministrator()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        const string storedDescription = "First line\r\nSecond line";
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("concurrent-edit");
        SecpolAppLockerFixture.Edit(fixture.PolicyXmlPath, document =>
            SecpolAppLockerFixture.Rule(document, PathRuleId)!.SetAttributeValue("Description", storedDescription));
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            byte[] untouched = File.ReadAllBytes(fixture.PolicyXmlPath);
            bool opened = run.OpenAppLockerCollection("Executable Rules") && run.OpenAppLockerRule("Path sample");
            bool nothingToSave = opened && run.ClickDialogButton("SecpolAppLockerApply") &&
                run.WaitForAppLockerDialogStatus("no changes", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.edit.apply-without-an-edit-writes-nothing",
                nothingToSave && File.ReadAllBytes(fixture.PolicyXmlPath).AsSpan().SequenceEqual(untouched),
                $"Opened={opened}; status='{run.AppLockerDialogStatus}'.");

            bool edited = opened && run.SetDialogValue("SecpolAppLockerRuleName", "Name of this user");
            SecpolAppLockerFixture.Edit(fixture.PolicyXmlPath, document =>
            {
                XElement rule = SecpolAppLockerFixture.Rule(document, PathRuleId)!;
                rule.SetAttributeValue("Action", "Deny");
                rule.Element("Conditions")!.Element("FilePathCondition")!.SetAttributeValue("Path", @"D:\Other\*");
            });
            byte[] otherAdministrator = File.ReadAllBytes(fixture.PolicyXmlPath);
            bool refused = edited && run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForAppLockerDialogStatus("changed", WaitTimeout) &&
                File.ReadAllBytes(fixture.PolicyXmlPath).AsSpan().SequenceEqual(otherAdministrator);
            bool latestShown = refused && run.DialogSelectedItem("SecpolAppLockerRuleAction") == "Deny" &&
                run.DialogValue("SecpolAppLockerRuleConditionValue") == @"D:\Other\*" &&
                run.DialogValue("SecpolAppLockerRuleName") == "Name of this user";
            E2EResults.Record(
                "secpol.applocker.edit.refused-save-shows-the-latest-values-and-keeps-the-edit",
                latestShown,
                $"Refused={refused}; action='{run.DialogSelectedItem("SecpolAppLockerRuleAction")}'; path='{run.DialogValue("SecpolAppLockerRuleConditionValue")}'; name='{run.DialogValue("SecpolAppLockerRuleName")}'; status='{run.AppLockerDialogStatus}'.");

            bool applied = refused && run.ClickDialogButton("SecpolAppLockerApply") &&
                run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            XElement? saved = SecpolAppLockerFixture.Rule(XDocument.Load(fixture.PolicyXmlPath), PathRuleId);
            string path = (string?)saved?.Element("Conditions")?.Element("FilePathCondition")?.Attribute("Path") ?? string.Empty;
            E2EResults.Record(
                "secpol.applocker.edit.second-apply-writes-only-the-edit",
                applied && (string?)saved?.Attribute("Name") == "Name of this user" && (string?)saved?.Attribute("Action") == "Deny" &&
                    path == @"D:\Other\*" && saved?.Element("Exceptions")?.Element("FileHashCondition") is not null,
                $"Applied={applied}; saved={saved?.ToString(SaveOptions.DisableFormatting)}.");
            E2EResults.Record(
                "secpol.applocker.edit.line-ends-of-the-description-stay",
                applied && (string?)saved?.Attribute("Description") == storedDescription,
                $"Description='{((string?)saved?.Attribute("Description"))?.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)}'.");
            _ = run.CloseAppLockerRule();
        }

        AssertNoFailuresSince(checkStart, "An AppLocker save wrote values that the user did not change.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_RuleRemovedElsewhereIsNotRecreatedInSilence()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("removed-elsewhere");
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool edited = run.OpenAppLockerCollection("Executable Rules") && run.OpenAppLockerRule("Hash sample") &&
                run.SetDialogValue("SecpolAppLockerRuleName", "Edited hash rule");
            SecpolAppLockerFixture.Edit(fixture.PolicyXmlPath, document => SecpolAppLockerFixture.Rule(document, HashRuleId)?.Remove());
            bool told = edited && run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForAppLockerDialogStatus("was removed", WaitTimeout);
            bool stillGone = SecpolAppLockerFixture.Rule(XDocument.Load(fixture.PolicyXmlPath), HashRuleId) is null;
            E2EResults.Record(
                "secpol.applocker.removed-elsewhere.sheet-says-so",
                told && stillGone && run.DialogControlDisabled("SecpolAppLockerRemoveRule") &&
                    run.DialogValue("SecpolAppLockerRuleName") == "Edited hash rule",
                $"Edited={edited}; told={told}; not recreated={stillGone}; status='{run.AppLockerDialogStatus}'.");

            bool created = told && run.ClickDialogButton("SecpolAppLockerApply") &&
                run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            XElement? saved = SecpolAppLockerFixture.Rule(XDocument.Load(fixture.PolicyXmlPath), HashRuleId);
            E2EResults.Record(
                "secpol.applocker.removed-elsewhere.next-apply-creates-it-again",
                created && saved?.Name.LocalName == "FileHashRule" && (string?)saved.Attribute("Name") == "Edited hash rule" &&
                    run.WaitForDialogControlVisibleAndEnabled("SecpolAppLockerRemoveRule", WaitTimeout),
                $"Created={created}; saved={saved?.ToString(SaveOptions.DisableFormatting)}; status='{run.AppLockerDialogStatus}'.");
            _ = run.CloseAppLockerRule();
        }

        AssertNoFailuresSince(checkStart, "An AppLocker rule that was removed elsewhere came back without a word.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_SelectButtonFillsTheAccount()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("select-account");
        string users = AccountName(UsersSid);
        string administrators = AccountName(AdministratorsSid);
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: WithPicker(fixture, $"selected|{AdministratorsSid}|Administrators")))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules") && run.OpenAppLockerRule("Path sample");
            bool nameShown = opened && run.WaitForAppLockerText("SecpolAppLockerRuleAccount", users, WaitTimeout);
            bool filled = opened && run.ClickDialogButton("SecpolAppLockerSelectAccount") &&
                run.WaitForAppLockerText("SecpolAppLockerRuleSid", AdministratorsSid, WaitTimeout) &&
                run.WaitForAppLockerText("SecpolAppLockerRuleAccount", administrators, WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.account.picker-fills-sid-and-name",
                nameShown && filled,
                $"Name of the stored account shown={nameShown}; filled={filled}; SID='{run.DialogValue("SecpolAppLockerRuleSid")}'; account='{run.DialogValue("SecpolAppLockerRuleAccount")}'; expected '{users}', then '{administrators}'.");
            bool applied = filled && run.ClickDialogButton("SecpolAppLockerApply") &&
                run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            string saved = (string?)SecpolAppLockerFixture.Rule(XDocument.Load(fixture.PolicyXmlPath), PathRuleId)?.Attribute("UserOrGroupSid") ?? string.Empty;
            E2EResults.Record("secpol.applocker.account.picked-sid-is-saved", applied && saved == AdministratorsSid, $"Applied={applied}; saved SID='{saved}'.");
            _ = run.CloseAppLockerRule();
        }

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: WithPicker(fixture, $"selected|{AdministratorsSid}|A;{UsersSid}|B")))
        {
            bool told = run.OpenAppLockerCollection("Executable Rules") && run.OpenAppLockerRule("Hash sample") &&
                run.ClickDialogButton("SecpolAppLockerSelectAccount") && run.WaitForAppLockerDialogStatus("one user or group", WaitTimeout);
            E2EResults.Record(
                "secpol.applocker.account.several-accounts-change-nothing",
                told && run.DialogValue("SecpolAppLockerRuleSid") == UsersSid,
                $"Told={told}; SID='{run.DialogValue("SecpolAppLockerRuleSid")}'; status='{run.AppLockerDialogStatus}'.");
            _ = run.CloseAppLockerRule();
        }

        AssertNoFailuresSince(checkStart, "The account of an AppLocker rule could not be selected.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_RuleOfSeveralFilesKeepsAll()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("several-files");
        XElement[] files = [Hash('A', "one.exe", 11), Hash('B', "two.exe", 22), Hash('C', "three.exe", 33)];
        SecpolAppLockerFixture.Edit(fixture.PolicyXmlPath, document =>
        {
            SecpolAppLockerFixture.Rule(document, HashRuleId)!.Element("Conditions")!.Element("FileHashCondition")!.ReplaceNodes(files);
            SecpolAppLockerFixture.Rule(document, PathRuleId)!.Element("Exceptions")!.Element("FileHashCondition")!.ReplaceNodes(files[1], files[2]);
        });
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenAppLockerCollection("Executable Rules") && run.OpenAppLockerRule("Hash sample");
            string others = run.DialogValue("SecpolAppLockerRuleOtherFiles");
            E2EResults.Record(
                "secpol.applocker.several-files.all-are-shown",
                opened && run.DialogValue("SecpolAppLockerRuleHashSource") == "one.exe" &&
                    others.Contains("two.exe", StringComparison.Ordinal) && others.Contains("0x" + new string('B', 64), StringComparison.Ordinal) &&
                    others.Contains("three.exe", StringComparison.Ordinal) && others.Contains("0x" + new string('C', 64), StringComparison.Ordinal),
                $"Opened={opened}; other files='{others}'.");
            bool applied = opened && run.SetDialogValue("SecpolAppLockerRuleName", "Three files") &&
                run.SetDialogValue("SecpolAppLockerRuleHashData", "0x" + new string('D', 64)) &&
                run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            string saved = Hashes(fixture, HashRuleId, "Conditions");
            E2EResults.Record("secpol.applocker.several-files.edit-keeps-the-other-files", applied && saved == "D11 B22 C33", $"Applied={applied}; saved='{saved}'.");
            _ = run.CloseAppLockerRule();

            bool exceptionOpened = run.OpenAppLockerRule("Path sample");
            string summary = run.DialogValue("SecpolAppLockerRuleExceptionsText");
            bool exceptionKept = exceptionOpened && run.SetDialogValue("SecpolAppLockerRuleName", "Path with two files") &&
                run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            string savedException = Hashes(fixture, PathRuleId, "Exceptions");
            E2EResults.Record(
                "secpol.applocker.several-files.exception-shows-the-count-and-stays",
                exceptionKept && summary.Contains("2 files", StringComparison.Ordinal) && savedException == "B22 C33",
                $"Applied={exceptionKept}; summary='{summary}'; saved='{savedException}'.");
            _ = run.CloseAppLockerRule();
        }

        AssertNoFailuresSince(checkStart, "An AppLocker rule of several files was not shown or lost a file.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAppLocker_ChangedConditionKindIsStoredAsThatKind()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolAppLockerFixture.FixturePaths fixture, int checkStart) = Start("condition-kind");
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool applied = run.OpenAppLockerCollection("Executable Rules") && run.OpenAppLockerRule("Path sample") &&
                run.SetDialogEnum("SecpolAppLockerRuleConditionKind", "Hash") &&
                run.SetDialogEnum("SecpolAppLockerRuleHashAlgorithm", "SHA256") &&
                run.SetDialogValue("SecpolAppLockerRuleHashData", "0x" + new string('E', 64)) &&
                run.SetDialogValue("SecpolAppLockerRuleHashSource", "changed.exe") &&
                run.SetDialogValue("SecpolAppLockerRuleHashLength", "44") &&
                run.ClickDialogButton("SecpolAppLockerApply") && run.WaitForAppLockerDialogStatus("Applied and verified", WaitTimeout);
            XElement? saved = SecpolAppLockerFixture.Rule(XDocument.Load(fixture.PolicyXmlPath), PathRuleId);
            E2EResults.Record(
                "secpol.applocker.condition-kind.element-name-follows",
                applied && saved?.Name.LocalName == "FileHashRule" && saved.Element("Conditions")?.Element("FileHashCondition") is not null,
                $"Applied={applied}; saved={saved?.ToString(SaveOptions.DisableFormatting)}; status='{run.AppLockerDialogStatus}'.");
            _ = run.CloseAppLockerRule();
        }

        AssertNoFailuresSince(checkStart, "A changed kind of an AppLocker condition was stored as a broken rule.");
    }

    private static (SecpolAppLockerFixture.FixturePaths Fixture, int CheckStart) Start(string name)
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        return (SecpolAppLockerFixture.Create(GuiGate.Config.DataRootFor("secpol-applocker-sheet-" + name)), E2EResults.CheckCount);
    }

    private static Dictionary<string, string> WithPicker(SecpolAppLockerFixture.FixturePaths fixture, string result) =>
        new(fixture.Environment, StringComparer.Ordinal) { [PickerVariable] = result };

    private static string[] ScriptRules(SecpolAppLockerFixture.FixturePaths fixture) =>
        [.. XDocument.Load(fixture.PolicyXmlPath).Descendants("RuleCollection").Single(collection => (string?)collection.Attribute("Type") == "Script")
            .Elements().Select(rule => $"{(string?)rule.Attribute("Id")}|{(string?)rule.Attribute("Name")}")];

    private static XElement Hash(char digit, string file, int length) =>
        new("FileHash", new XAttribute("Type", "SHA256"), new XAttribute("Data", "0x" + new string(digit, 64)),
            new XAttribute("SourceFileName", file), new XAttribute("SourceFileLength", length));

    private static string Hashes(SecpolAppLockerFixture.FixturePaths fixture, string ruleId, string part) =>
        string.Join(' ', SecpolAppLockerFixture.Rule(XDocument.Load(fixture.PolicyXmlPath), ruleId)?.Element(part)?.Descendants("FileHash")
            .Select(hash => $"{((string?)hash.Attribute("Data"))?[2]}{(string?)hash.Attribute("SourceFileLength")}") ?? []);

    private static string AccountName(string sid) => new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
