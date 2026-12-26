using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// The rule sheet of Software Restriction Policies: the security level of every kind of rule, edits next to another
/// administrator, and Remove after a create (docs/failure-modes/secpol-software-restriction.md, F43 to F48).
/// </summary>
[TestClass]
public sealed class SecpolSoftwareRestrictionRuleSheetTests
{
    private const string LevelBox = "SecpolSoftwareRestrictionLevel";
    private const string PathEditor = "SecpolSoftwareRestrictionPathDescription";
    private const string HashEditor = "SecpolSoftwareRestrictionHashDescription";
    private const string ZoneEditor = "SecpolSoftwareRestrictionZoneDescription";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_LevelIsShownAndCanBeChangedForEveryKind()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolSoftwareRestrictionFixture.FixturePaths fixture, int checkStart) = Start("levels");
        using (SecpolRun run = Open(fixture))
        {
            bool page = run.OpenSoftwareRestriction() && run.WaitForRowsContaining("Hash rule sample", WaitTimeout);
            bool hashOpened = page && run.OpenSoftwareRestrictionRule("Hash rule sample", HashEditor);
            string hashLevel = run.DialogSelectedItem(LevelBox);
            bool hashMoved = hashOpened && run.SetDialogEnum(LevelBox, "Unrestricted") && run.ApplySoftwareRestrictionRule();
            _ = run.CloseSoftwareRestrictionRule();
            PolDocument saved = Read(fixture);
            string newHashKey = AtLevel(SecpolSoftwareRestrictionFixture.HashRuleKey, 262144);
            E2EResults.Record(
                "secpol.srp.level.hash-rule",
                hashLevel == "Disallowed" && hashMoved && !HasKey(saved, SecpolSoftwareRestrictionFixture.HashRuleKey) &&
                    SecpolSoftwareRestrictionFixture.Text(saved, newHashKey, "FriendlyName") == "sample.bin" &&
                    saved.GetValue(newHashKey, "ItemData") is { } data && data.Data.Span.SequenceEqual(Enumerable.Range(0, 16).Select(value => (byte)value).ToArray()),
                $"Opened={hashOpened}; level shown='{hashLevel}'; moved={hashMoved}; old key present={HasKey(saved, SecpolSoftwareRestrictionFixture.HashRuleKey)}; new key present={HasKey(saved, newHashKey)}.");
            E2EResults.Record(
                "secpol.srp.level.list-shows-it",
                hashMoved && run.ListCellValue("Hash rule sample", 1).Contains("(Unrestricted)", StringComparison.Ordinal),
                $"Configured column='{run.ListCellValue("Hash rule sample", 1)}'.");

            bool zoneMoved = page && run.OpenSoftwareRestrictionRule("Internet zone rule", ZoneEditor) &&
                run.SetDialogEnum(LevelBox, "Basic User") && run.ApplySoftwareRestrictionRule();
            _ = run.CloseSoftwareRestrictionRule();
            saved = Read(fixture);
            E2EResults.Record(
                "secpol.srp.level.zone-rule",
                zoneMoved && !HasKey(saved, SecpolSoftwareRestrictionFixture.ZoneRuleKey) &&
                    HasKey(saved, AtLevel(SecpolSoftwareRestrictionFixture.ZoneRuleKey, 131072)),
                $"Moved={zoneMoved}.");

            // The sample path rule holds data that the app does not know, so a move would lose it.
            bool vendorOpened = page && run.OpenSoftwareRestrictionRule(SecpolSoftwareRestrictionFixture.RuleDescription, PathEditor);
            E2EResults.Record(
                "secpol.srp.level.rule-with-unknown-data-stays",
                vendorOpened && run.DialogControlDisabled(LevelBox) && run.DialogSelectedItem(LevelBox) == "Disallowed",
                $"Opened={vendorOpened}; level disabled={run.DialogControlDisabled(LevelBox)}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.CloseSoftwareRestrictionRule();

            bool newHash = page && run.ClickSoftwareRestrictionCommand("SecpolSoftwareRestrictionNewHashRule") &&
                run.WaitForDialog(HashEditor, WaitTimeout) && run.SetDialogValue(HashEditor, "New allowed hash") &&
                run.SetDialogValue("SecpolSoftwareRestrictionHashValue", new string('A', 32)) &&
                run.SetDialogValue("SecpolSoftwareRestrictionHashFriendlyName", "new.exe") &&
                run.SetDialogEnum(LevelBox, "Unrestricted") && run.ApplySoftwareRestrictionRule();
            _ = run.CloseSoftwareRestrictionRule();
            string[] created = KeysOf(Read(fixture), "New allowed hash");
            E2EResults.Record(
                "secpol.srp.level.new-hash-rule-uses-the-chosen-level",
                newHash && created is [var key] && key.Contains(@"\262144\Hashes\", StringComparison.OrdinalIgnoreCase),
                $"Created={newHash}; keys=[{string.Join(" | ", created)}].");
        }

        AssertNoFailuresSince(checkStart, "The level of a Software Restriction rule was not shown or could not be changed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_OtherLevelIsShownByNameAndKept()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        const string untrustedGuid = "3a5a9bb1-3c1f-4c43-9a55-6a0a0a6f7d01";
        const string unknownGuid = "3a5a9bb1-3c1f-4c43-9a55-6a0a0a6f7d02";
        (SecpolSoftwareRestrictionFixture.FixturePaths fixture, int checkStart) = Start("other-levels");
        SecpolSoftwareRestrictionFixture.Edit(fixture.RegistryPolPath, document =>
        {
            SecpolSoftwareRestrictionFixture.AddPathRule(document, 0x1000, untrustedGuid, "Untrusted sample", @"C:\Untrusted");
            SecpolSoftwareRestrictionFixture.AddPathRule(document, 0x3039, unknownGuid, "Unknown sample", @"C:\Unknown");
        });
        using (SecpolRun run = Open(fixture))
        {
            bool page = run.OpenSoftwareRestriction() && run.WaitForRowsContaining("Untrusted sample", WaitTimeout);
            bool opened = page && run.OpenSoftwareRestrictionRule("Untrusted sample", PathEditor);
            string level = run.DialogSelectedItem(LevelBox);
            bool edited = opened && run.SetDialogValue(PathEditor, "Untrusted edited") && run.ApplySoftwareRestrictionRule();
            _ = run.CloseSoftwareRestrictionRule();
            string[] keys = KeysOf(Read(fixture), "Untrusted edited");
            E2EResults.Record(
                "secpol.srp.level.untrusted-is-named-and-kept",
                level == "Untrusted" && edited && keys is [var key] && key.Contains(@"\4096\Paths\", StringComparison.OrdinalIgnoreCase),
                $"Opened={opened}; level='{level}'; edited={edited}; keys=[{string.Join(" | ", keys)}].");

            bool unknownOpened = page && run.OpenSoftwareRestrictionRule("Unknown sample", PathEditor);
            string unknownLevel = run.DialogSelectedItem(LevelBox);
            _ = run.CloseSoftwareRestrictionRule();
            E2EResults.Record(
                "secpol.srp.level.unknown-is-shown-with-its-number",
                unknownOpened && unknownLevel.Contains("0x3039", StringComparison.Ordinal),
                $"Opened={unknownOpened}; level='{unknownLevel}'.");

            bool offered = page && run.ClickSoftwareRestrictionNewPathRule() && run.WaitForDialog(PathEditor, WaitTimeout);
            IReadOnlyList<string> choices = run.DialogComboNames(LevelBox);
            _ = run.SetDialogEnum(LevelBox, "Disallowed");
            _ = run.CloseSoftwareRestrictionRule();
            E2EResults.Record(
                "secpol.srp.level.new-rule-offers-the-three-common-levels",
                offered && choices.SequenceEqual(["Disallowed", "Basic User", "Unrestricted"], StringComparer.Ordinal),
                $"Choices=[{string.Join(" | ", choices)}].");
        }

        AssertNoFailuresSince(checkStart, "A Software Restriction rule with another level was shown as Disallowed or was moved.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_CreatedRuleCanBeRemovedInTheSameSheet()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolSoftwareRestrictionFixture.FixturePaths fixture, int checkStart) = Start("create-remove");
        using (SecpolRun run = Open(fixture))
        {
            bool created = run.OpenSoftwareRestriction() && run.WaitForRowsContaining("Hash rule sample", WaitTimeout) &&
                run.ClickSoftwareRestrictionNewPathRule() && run.WaitForDialog(PathEditor, WaitTimeout) &&
                run.SetDialogValue(PathEditor, "Short lived") && run.SetDialogValue("SecpolSoftwareRestrictionPathValue", @"C:\Short") &&
                run.ApplySoftwareRestrictionRule();
            int whileThere = KeysOf(Read(fixture), "Short lived").Length;
            bool removable = created && run.WaitForDialogControlVisibleAndEnabled("SecpolSoftwareRestrictionRemoveRule", WaitTimeout);
            bool removed = removable && run.ClickDialogButton("SecpolSoftwareRestrictionRemoveRule") &&
                run.WaitForDialogControlVisibleAndEnabled("SecpolSoftwareRestrictionConfirmRemove", WaitTimeout) &&
                run.ClickDialogButton("SecpolSoftwareRestrictionConfirmRemove") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.srp.created-rule-can-be-removed-at-once",
                removed && whileThere == 1 && KeysOf(Read(fixture), "Short lived").Length == 0,
                $"Created={created}; rules then={whileThere}; Remove enabled={removable}; removed={removed}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.CloseSoftwareRestrictionRule();
        }

        AssertNoFailuresSince(checkStart, "A Software Restriction rule could not be removed in the sheet that made it.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_RefusedSaveKeepsTheChangeOfTheOtherAdministrator()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        (SecpolSoftwareRestrictionFixture.FixturePaths fixture, int checkStart) = Start("concurrent-edit");
        string movedKey = AtLevel(SecpolSoftwareRestrictionFixture.HashRuleKey, 262144);
        using (SecpolRun run = Open(fixture))
        {
            byte[] untouched = File.ReadAllBytes(fixture.RegistryPolPath);
            bool opened = run.OpenSoftwareRestriction() && run.WaitForRowsContaining("Hash rule sample", WaitTimeout) &&
                run.OpenSoftwareRestrictionRule("Hash rule sample", HashEditor);
            bool nothingToSave = opened && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("no changes", WaitTimeout);
            E2EResults.Record(
                "secpol.srp.edit.apply-without-an-edit-writes-nothing",
                nothingToSave && File.ReadAllBytes(fixture.RegistryPolPath).AsSpan().SequenceEqual(untouched),
                $"Opened={opened}; status='{run.SoftwareRestrictionDialogStatus}'.");

            bool edited = opened && run.SetDialogValue(HashEditor, "Description of this user");
            SecpolSoftwareRestrictionFixture.Edit(fixture.RegistryPolPath, document =>
                SecpolSoftwareRestrictionFixture.MoveRule(document, SecpolSoftwareRestrictionFixture.HashRuleKey, movedKey, "other.exe"));
            byte[] otherAdministrator = File.ReadAllBytes(fixture.RegistryPolPath);
            bool refused = edited && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("changed", WaitTimeout) &&
                File.ReadAllBytes(fixture.RegistryPolPath).AsSpan().SequenceEqual(otherAdministrator);
            string shownLevel = run.DialogSelectedItem(LevelBox);
            string shownName = run.DialogValue("SecpolSoftwareRestrictionHashFriendlyName");
            string shownDescription = run.DialogValue(HashEditor);
            bool applied = refused && run.ApplySoftwareRestrictionRule();
            PolDocument saved = Read(fixture);
            E2EResults.Record(
                "secpol.srp.edit.refused-save-shows-the-latest-values-and-keeps-the-edit",
                refused && shownLevel == "Unrestricted" && shownName == "other.exe" && shownDescription == "Description of this user",
                $"Refused={refused}; level='{shownLevel}'; file='{shownName}'; description='{shownDescription}'.");
            E2EResults.Record(
                "secpol.srp.edit.second-apply-writes-only-the-edit",
                applied && !HasKey(saved, SecpolSoftwareRestrictionFixture.HashRuleKey) &&
                    SecpolSoftwareRestrictionFixture.Text(saved, movedKey, "Description") == "Description of this user" &&
                    SecpolSoftwareRestrictionFixture.Text(saved, movedKey, "FriendlyName") == "other.exe",
                $"Applied={applied}; keys=[{string.Join(" | ", KeysOf(saved, "Description of this user"))}]; file='{SecpolSoftwareRestrictionFixture.Text(saved, movedKey, "FriendlyName")}'.");
            _ = run.CloseSoftwareRestrictionRule();
        }

        AssertNoFailuresSince(checkStart, "A Software Restriction save wrote values that the user did not change.");
    }

    private static (SecpolSoftwareRestrictionFixture.FixturePaths Fixture, int CheckStart) Start(string name)
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        return (SecpolSoftwareRestrictionFixture.Create(GuiGate.Config.DataRootFor("secpol-srp-sheet-" + name)), E2EResults.CheckCount);
    }

    private static SecpolRun Open(SecpolSoftwareRestrictionFixture.FixturePaths fixture) => SecpolRun.Open(additionalEnvironment:
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = fixture.DataRoot,
            [SecpolSoftwareRestrictionFixture.SandboxEnvironmentVariable] = fixture.GpoRoot,
            [SecpolSoftwareRestrictionFixture.EffectiveEnvironmentVariable] = fixture.EffectivePath,
        });

    private static PolDocument Read(SecpolSoftwareRestrictionFixture.FixturePaths fixture) => PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));

    /// <summary>The key of a sample rule, which is under level 0, at another level.</summary>
    private static string AtLevel(string key, uint level) => key.Replace(@"\0\", $@"\{level}\", StringComparison.Ordinal);

    private static bool HasKey(PolDocument document, string key) =>
        document.EnumerateRecords().Any(record => record.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    private static string[] KeysOf(PolDocument document, string description) =>
        [.. document.GetKeys().Where(key => SecpolSoftwareRestrictionFixture.Text(document, key, "Description") == description)];

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
