#if BWC_E2E
using System.Text.Json;
using System.Text.Json.Nodes;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Checks that a policy row with no caption shows the readable fallback, not its raw native ID.</summary>
[TestClass]
public sealed class SecpolCaptionFallbackTests
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private const string UnlabeledId = "password.unlabeled-setting";
    private const string UnavailableRow = "Unavailable";
    private const string FallbackCaption = "Policy setting name unavailable";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_PropertiesCaptionFallsBackWhenCaptionIsMissing()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-frame-caption-fallback");
        string fixturePath = SecpolPolicyFixture.Create(dataRoot);
        AddEntryWithoutCaption(fixturePath);
        string unlabeledTitle = UnlabeledId + " Properties";
        string fallbackTitle = FallbackCaption + " Properties";
        string unknownRow = string.Empty;
        bool opened = false;
        bool rowFound = false;
        bool titleShown = false;
        bool rawTitleAbsent = false;

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            opened = run.OpenPasswordPolicy();
            rowFound = opened && ControlTestSupport.WaitUntil(() =>
            {
                unknownRow = FirstUnavailableRow(run);
                return unknownRow.Length > 0;
            }, DialogTimeout);
            bool selected = rowFound && run.SelectPolicyRow(unknownRow);
            bool propertiesOpened = selected && run.ClickProperties();
            titleShown = propertiesOpened && ControlTestSupport.WaitUntil(
                () => run.HasProcessWindowTitle(fallbackTitle),
                DialogTimeout);
            rawTitleAbsent = propertiesOpened && !run.HasProcessWindowTitle(unlabeledTitle);
            E2EResults.Record(
                "secpol.frame.caption-fallback-not-raw-id",
                opened && rowFound && titleShown && rawTitleAbsent,
                $"Opened={opened}; unlabeled row='{unknownRow}'; Properties title '{fallbackTitle}' shown={titleShown}; raw ID title absent={rawTitleAbsent}; rows=[{string.Join(" | ", run.ListRows())}].");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A policy with no caption showed its raw native ID as the Properties caption.");
    }

    private static string FirstUnavailableRow(SecpolRun run) =>
        run.ListRows().FirstOrDefault(name => name == UnavailableRow) ?? string.Empty;

    private static void AddEntryWithoutCaption(string fixturePath)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(fixturePath))
            ?? throw new InvalidDataException("The password policy fixture is empty.");
        JsonArray entries = root["entries"]!.AsArray();
        JsonNode entry = entries[0]!.DeepClone();
        entry["id"] = UnlabeledId;
        entries.Add(entry);
        File.WriteAllText(fixturePath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
#endif
