using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>End-to-end checks for the shell, five-column list, fake reads, and placement persistence.</summary>
[TestClass]
public sealed class ServicesScaffoldTests
{
    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesScaffold_ShowsSeededNamesAndPersistsPlacement()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("scaffold");

        using (ServicesRun run = ServicesRun.Open("scaffold", sandbox))
        {
            E2EResults.Record(
                "services.scaffold.local-root",
                run.HasLocalRoot(),
                $"The tree contains the '{ServicesRun.LocalRootName}' root.");
            E2EResults.Record(
                "services.scaffold.aumid",
                run.HasProcessAppUserModelId(TimeSpan.FromSeconds(10)),
                $"The app process reads back '{ServicesRun.AppUserModelId}' after assigning it.");
            E2EResults.Record(
                "services.scaffold.frame-menus",
                run.HasFrameMenus(),
                "File, Action, View, and Help are present in the shared console shell.");
            E2EResults.Record(
                "services.scaffold.action-commands",
                run.HasActionCommands(),
                "Action exposes implemented service control commands.");

            string[] expectedHeaders = ["Name", "Description", "Status", "Startup Type", "Log On As"];
            string[] actualHeaders = run.HeaderNames().ToArray();
            E2EResults.Record(
                "services.scaffold.five-columns",
                actualHeaders.SequenceEqual(expectedHeaders),
                $"The list headers are [{string.Join(", ", actualHeaders)}].");
            E2EResults.Record(
                "services.scaffold.view-tabs",
                run.IsTabSelected("Extended") && run.Session.Find("ConsoleExtendedTab_Standard") is not null,
                "The Extended tab is selected and Standard is available.");
            E2EResults.Record(
                "services.scaffold.refresh-toolbar",
                run.ToolbarEnabled("Refresh"),
                "Refresh is enabled without a selected service.");

            int enumerationsBeforeRefresh = sandbox.JournalOperations().Count(operation => operation == "EnumerateServices");
            bool refreshInvoked = run.InvokeToolbar("Refresh");
            bool refreshed = refreshInvoked && ControlTestSupport.WaitUntil(
                () => sandbox.JournalOperations().Count(operation => operation == "EnumerateServices") > enumerationsBeforeRefresh,
                TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.scaffold.refresh-rereads-scm",
                refreshed,
                $"Refresh performs a new enumeration; before={enumerationsBeforeRefresh}, after={sandbox.JournalOperations().Count(operation => operation == "EnumerateServices")}.");

            IReadOnlyList<string> actualNames = run.ServiceNames();
            bool namesMatch = actualNames.Order(StringComparer.Ordinal).SequenceEqual(
                sandbox.DisplayNames.Order(StringComparer.Ordinal),
                StringComparer.Ordinal);
            E2EResults.Record(
                "services.scaffold.seeded-names",
                namesMatch,
                $"The list shows {actualNames.Count} seeded service display name(s).");
        }

        IReadOnlyList<string> operations = sandbox.JournalOperations();
        string[] readOperations = ["EnumerateServices", "QueryServiceConfig", "QueryServiceStatus"];
        bool readOnly = operations.Count > 0 && operations.All(operation => readOperations.Contains(operation, StringComparer.Ordinal));
        E2EResults.Record(
            "services.scaffold.read-only-enumeration",
            readOnly,
            $"The fake SCM journal contains {operations.Count} call(s), all enumeration or per-service reads.");

        bool saved = TryReadSavedPlacement(sandbox.SettingsPath, out int width, out int height);
        E2EResults.Record(
            "services.scaffold.saved-placement",
            saved,
            saved ? $"Saved a window placement of {width} by {height} pixels." : "Window placement was not saved.");

        string evidence = sandbox.PublishEvidence("scaffold");
        E2EResults.Record("services.scaffold.evidence", Directory.Exists(evidence), $"Seed, journal, and settings evidence: {evidence}.");

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services scaffold failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static bool TryReadSavedPlacement(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement settings = document.RootElement;
            bool hasWidth = settings.TryGetProperty("WindowWidth", out JsonElement widthValue) && widthValue.TryGetInt32(out width);
            bool hasHeight = settings.TryGetProperty("WindowHeight", out JsonElement heightValue) && heightValue.TryGetInt32(out height);
            bool hasPosition = settings.TryGetProperty("WindowX", out JsonElement xValue) && xValue.TryGetInt32(out _) &&
                settings.TryGetProperty("WindowY", out JsonElement yValue) && yValue.TryGetInt32(out _);
            return hasWidth && hasHeight && hasPosition && width > 0 && height > 0;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
