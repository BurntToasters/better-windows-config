using System.Drawing;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.ConsoleFrame;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>V1 list, descriptions, sorting, tabs, and persisted view settings.</summary>
[TestClass]
public sealed class ServicesListTests
{
    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesList_ShowsFiveColumnsAndKeepsRowsWhenOneServiceReadFails()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "list-errors",
            new ServicesFixture("Zulu Display")
            {
                Description = "Zulu description",
                State = "Stopped",
                StartMode = "Manual",
                Account = "NT AUTHORITY\\LocalService",
            },
            new ServicesFixture("Alpha Display")
            {
                Description = "Alpha description",
                State = "Running",
                StartMode = "Automatic",
                Account = "LocalSystem",
                Accepts = ["Stop", "PauseContinue"],
            },
            new ServicesFixture("Unreadable Config Display")
            {
                Description = "Unavailable description",
                State = "Running",
                StartMode = "Automatic",
                Account = "LocalSystem",
                Accepts = ["Stop"],
                ConfigurationReadError = 5,
            },
            new ServicesFixture("Unreadable Status Display")
            {
                Description = "Status remains available in config",
                State = "Paused",
                StartMode = "Manual",
                Account = "LocalSystem",
                Accepts = ["PauseContinue"],
                StatusReadError = 5,
            });

        using (ServicesRun run = ServicesRun.Open("list-errors", sandbox))
        {
            string[] headers = run.HeaderNames().ToArray();
            E2EResults.Record(
                "services.list.headers",
                headers.SequenceEqual(["Name", "Description", "Status", "Startup Type", "Log On As"]),
                $"The five headers are [{string.Join(", ", headers)}].");

            bool allRowsRemain = sandbox.DisplayNames.All(name => run.ServiceNames().Contains(name, StringComparer.Ordinal));
            E2EResults.Record(
                "services.list.per-service-failure-keeps-rows",
                allRowsRemain && run.ServiceNames().Count == 4,
                $"All four enumerated rows remain after per-service reads; names=[{string.Join(", ", run.ServiceNames())}].");

            bool populated = run.WaitForCell(sandbox.DisplayNames[0], 1, "Zulu description", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[0], 2, "Stopped", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[0], 3, "Manual", TimeSpan.FromSeconds(10))
                && run.WaitForCell(sandbox.DisplayNames[0], 4, "Local Service", TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "services.list.configuration-cells",
                populated,
                $"A readable row exposes description, status, startup, and account: [{string.Join(" | ", Enumerable.Range(0, 5).Select(i => run.CellTextFor(sandbox.DisplayNames[0], i)))}].");

            bool unavailableCellBlank = run.CellTextFor(sandbox.DisplayNames[2], 1).Length == 0
                && run.CellTextFor(sandbox.DisplayNames[2], 3).Length == 0
                && run.CellTextFor(sandbox.DisplayNames[2], 4).Length == 0;
            bool unavailableStateRetained = run.CellTextFor(sandbox.DisplayNames[2], 2) == "Running";
            E2EResults.Record(
                "services.list.configuration-read-error",
                unavailableCellBlank && unavailableStateRetained,
                $"A failed config read keeps its enumerated state and clears unavailable config cells; status='{run.CellTextFor(sandbox.DisplayNames[2], 2)}'.");

            bool selected = run.SelectService(sandbox.DisplayNames[0]);
            bool descriptionPane = run.DescriptionText("ConsoleDescriptionTitle") == "Zulu Display"
                && run.DescriptionText("ConsoleDescriptionLabel_description") == "Description"
                && run.DescriptionText("ConsoleDescriptionText_description") == "Zulu description";
            E2EResults.Record(
                "services.list.description-pane",
                selected && descriptionPane,
                $"Selection shows the service display name and description; title='{run.DescriptionText("ConsoleDescriptionTitle")}', description='{run.DescriptionText("ConsoleDescriptionText_description")}'.");

            bool failureVisible = run.SelectService(sandbox.DisplayNames[2])
                && run.DescriptionText("ConsoleDescriptionText_description").Contains("Error 5", StringComparison.Ordinal);
            E2EResults.Record(
                "services.list.read-error-described",
                failureVisible,
                $"The configuration read failure is visible with its error code; description='{run.DescriptionText("ConsoleDescriptionText_description")}'.");

            bool statusFailureRetained = run.SelectService(sandbox.DisplayNames[3])
                && run.CellTextFor(sandbox.DisplayNames[3], 2) == "Paused"
                && run.CellTextFor(sandbox.DisplayNames[3], 1) == "Status remains available in config"
                && run.DescriptionText("ConsoleDescriptionText_description").Contains("Error 5", StringComparison.Ordinal);
            E2EResults.Record(
                "services.list.status-read-error",
                statusFailureRetained,
                $"A failed status read retains enum state, readable config, and error context; state='{run.CellTextFor(sandbox.DisplayNames[3], 2)}'.");

            bool nameSorted = run.SelectHeader("name")
                && ControlTestSupport.WaitUntil(
                    () => run.ServiceNames().SequenceEqual(sandbox.DisplayNames.Order(StringComparer.Ordinal), StringComparer.Ordinal),
                    TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.list.sort-by-name",
                nameSorted,
                $"Sorting by Name orders the run-specific names: [{string.Join(", ", run.ServiceNames())}].");

            bool typeAheadReady = run.SelectService(sandbox.DisplayNames[0]) && run.FocusList();
            if (typeAheadReady)
            {
                ControlTestSupport.TypeAhead(run.Session, "Alpha");
            }

            bool typeAhead = typeAheadReady
                && ControlTestSupport.WaitUntil(() => run.SelectedServiceName() == "Alpha Display", TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.list.type-ahead-display-name",
                typeAhead,
                $"Typing the first-column prefix selects Alpha Display; selected='{run.SelectedServiceName()}'.");

            bool tabs = run.IsTabSelected("Extended")
                && run.SelectTab("Standard")
                && ControlTestSupport.WaitUntil(() => run.IsTabSelected("Standard"), TimeSpan.FromSeconds(3))
                && run.SelectTab("Extended")
                && ControlTestSupport.WaitUntil(() => run.IsTabSelected("Extended"), TimeSpan.FromSeconds(3));
            E2EResults.Record("services.list.extended-standard-tabs", tabs, "Both result tabs switch and Extended remains selected.");
        }

        string[] operations = sandbox.JournalOperations().ToArray();
        bool readsOnly = operations.Contains("EnumerateServices", StringComparer.Ordinal)
            && operations.Contains("QueryServiceConfig", StringComparer.Ordinal)
            && operations.Contains("QueryServiceStatus", StringComparer.Ordinal)
            && operations.All(operation => operation is "EnumerateServices" or "QueryServiceConfig" or "QueryServiceStatus");
        E2EResults.Record(
            "services.list.read-only-journal",
            readsOnly,
            $"The journal contains only reads: [{string.Join(", ", operations)}].");

        string evidence = sandbox.PublishEvidence("list-errors");
        E2EResults.Record("services.list.evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services list read and display checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesList_PersistsSortTabColumnAndTreeWidth()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "list-settings",
            new ServicesFixture("Zulu Display"),
            new ServicesFixture("Alpha Display"));

        using (ServicesRun run = ServicesRun.Open("list-settings-first", sandbox))
        {
            bool sorted = run.SelectHeader("name")
                && ControlTestSupport.WaitUntil(
                    () => run.ServiceNames().SequenceEqual(sandbox.DisplayNames.Order(StringComparer.Ordinal), StringComparer.Ordinal),
                    TimeSpan.FromSeconds(5));
            bool standard = run.SelectTab("Standard")
                && ControlTestSupport.WaitUntil(() => run.IsTabSelected("Standard"), TimeSpan.FromSeconds(3));

            AutomationElement? splitter = run.Session.Find("ConsoleSplitter");
            Rectangle bounds = splitter?.BoundingRectangle ?? Rectangle.Empty;
            bool resizedTree = bounds.Width > 0 && ControlTestSupport.EnsureForeground(run.Session);
            if (resizedTree)
            {
                double scale = Math.Max(1, ControlTestSupport.WindowDpi(run.Session)) / 96.0;
                ShellRun.DragStart(new Point(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2)), (int)Math.Round(72 * scale));
                ShellRun.DragEnd();
                resizedTree = ControlTestSupport.WaitUntil(
                    () => run.Session.Find("ConsoleSplitter")?.BoundingRectangle.Left > bounds.Left + 40,
                    TimeSpan.FromSeconds(3));
            }

            AutomationElement? descriptionDivider = run.Session.Find("ConsoleListDivider_description");
            Rectangle descriptionBounds = descriptionDivider?.BoundingRectangle ?? Rectangle.Empty;
            Rectangle originalDescriptionHeader = run.Session.Find("ConsoleListHeader_description")?.BoundingRectangle ?? Rectangle.Empty;
            bool resizedColumn = descriptionBounds.Width > 0 && originalDescriptionHeader.Width > 0 && ControlTestSupport.EnsureForeground(run.Session);
            if (resizedColumn)
            {
                double scale = Math.Max(1, ControlTestSupport.WindowDpi(run.Session)) / 96.0;
                Point start = new(descriptionBounds.Left + (descriptionBounds.Width / 2), descriptionBounds.Top + (descriptionBounds.Height / 2));
                ShellRun.DragStart(start, (int)Math.Round(54 * scale));
                ShellRun.DragEnd();
                resizedColumn = ControlTestSupport.WaitUntil(
                    () => run.Session.Find("ConsoleListHeader_description")?.BoundingRectangle.Width > originalDescriptionHeader.Width + (35 * scale),
                    TimeSpan.FromSeconds(3));
            }

            E2EResults.Record("services.list.settings-sort", sorted, $"Sort state has the expected run-specific order: [{string.Join(", ", run.ServiceNames())}].");
            E2EResults.Record("services.list.settings-tab", standard, $"Standard selected={run.IsTabSelected("Standard")}.");
            E2EResults.Record("services.list.settings-tree-width", resizedTree, "The user resized the console tree splitter.");
            E2EResults.Record("services.list.settings-column-width", resizedColumn, "The user resized the Description column.");
        }

        bool settingsWritten = TryReadSettings(sandbox.SettingsPath, out JsonDocument? settingsDocument);
        bool fieldsSaved = false;
        bool sortSaved = false;
        bool tabSaved = false;
        bool widthSaved = false;
        bool columnWidthSaved = false;
        if (settingsDocument is not null)
        {
            using (settingsDocument)
            {
                JsonElement settings = settingsDocument.RootElement;
                tabSaved = settings.TryGetProperty("ExtendedTab", out JsonElement tab) && tab.GetString() == "Standard";
                widthSaved = settings.TryGetProperty("TreePaneWidth", out JsonElement treeWidth) && treeWidth.GetDouble() > 156;
                fieldsSaved = settings.TryGetProperty("ColumnWidths", out JsonElement widths)
                    && widths.ValueKind == JsonValueKind.Object
                    && settings.TryGetProperty("ColumnOrder", out JsonElement order)
                    && order.ValueKind == JsonValueKind.Array;
                columnWidthSaved = settings.TryGetProperty("ColumnWidths", out JsonElement columnWidths)
                    && columnWidths.ValueKind == JsonValueKind.Object
                    && columnWidths.TryGetProperty("description", out JsonElement descriptionWidth)
                    && descriptionWidth.GetDouble() > 330;
                sortSaved = settings.TryGetProperty("Sorts", out JsonElement sorts)
                    && sorts.ValueKind == JsonValueKind.Object
                    && sorts.EnumerateObject().Any();
            }
        }

        E2EResults.Record("services.list.settings-written", settingsWritten, $"Settings file exists at '{sandbox.SettingsPath}'.");
        E2EResults.Record("services.list.settings-columns", fieldsSaved, "Column widths and order are saved in the shared settings shape.");
        E2EResults.Record("services.list.settings-column-saved", columnWidthSaved, "The user-resized Description column width is saved.");
        E2EResults.Record("services.list.settings-sort-saved", sortSaved, "The sorted column is saved through ConsoleSortStacks.");
        E2EResults.Record("services.list.settings-tab-saved", tabSaved, "Standard is saved as the selected tab.");
        E2EResults.Record("services.list.settings-tree-saved", widthSaved, "The resized tree width is saved.");

        bool restored = false;
        using (ServicesRun run = ServicesRun.Open("list-settings-second", sandbox))
        {
            restored = run.IsTabSelected("Standard")
                && ControlTestSupport.WaitUntil(
                    () => run.ServiceNames().SequenceEqual(sandbox.DisplayNames.Order(StringComparer.Ordinal), StringComparer.Ordinal),
                    TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "services.list.settings-restored",
                restored,
                $"The relaunched view restores Standard and the saved Name sort: [{string.Join(", ", run.ServiceNames())}].");
        }

        string evidence = sandbox.PublishEvidence("list-settings");
        E2EResults.Record("services.list.settings-evidence", Directory.Exists(evidence), $"Seed, journal, and settings evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services view settings checks failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesList_AccountsAndTriggersHaveTheClassicTexts()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "list-classic-texts",
            new ServicesFixture("Row A") { StartMode = "Manual", HasStartTrigger = true, Account = "LocalSystem" },
            new ServicesFixture("Row B") { StartMode = "Automatic", HasStartTrigger = true, Account = "NT AUTHORITY\\LocalService" },
            new ServicesFixture("Row C") { StartMode = "Automatic", DelayedStart = true, HasStartTrigger = true, Account = "nt authority\\networkservice" },
            new ServicesFixture("Row D") { StartMode = "Disabled", HasStartTrigger = true, Account = ".\\bwc-e2e-account" },
            new ServicesFixture("Row E") { StartMode = "Automatic", DelayedStart = true, Account = "NT SERVICE\\bwc-e2e" },
            new ServicesFixture("Row F") { StartMode = "Manual", DelayedStart = true });
        (string Startup, string Account)[] expected =
        [
            ("Manual (Trigger Start)", "Local System"),
            ("Automatic (Trigger Start)", "Local Service"),
            ("Automatic (Delayed Start, Trigger Start)", "Network Service"),
            ("Disabled", ".\\bwc-e2e-account"),
            ("Automatic (Delayed Start)", "NT SERVICE\\bwc-e2e"),
            ("Manual", "Local Service"),
        ];

        using (ServicesRun run = ServicesRun.Open("list-classic-texts", sandbox))
        {
            (string Startup, string Account)[] shown = sandbox.DisplayNames
                .Select(name => (run.CellTextFor(name, 3), run.CellTextFor(name, 4)))
                .ToArray();
            E2EResults.Record(
                "services.list.classic-startup-and-account-texts",
                shown.SequenceEqual(expected),
                $"Startup type and account of each row: [{string.Join("; ", shown.Select(row => row.Startup + " | " + row.Account))}].");
            bool described = run.SelectService("Row A") && ControlTestSupport.WaitUntil(
                () => run.DescriptionText("ConsoleDescriptionText_startup") == expected[0].Startup
                    && run.DescriptionText("ConsoleDescriptionText_account") == expected[0].Account,
                TimeSpan.FromSeconds(3));
            E2EResults.Record(
                "services.list.classic-texts-in-description",
                described,
                $"The description pane has the same texts; startup='{run.DescriptionText("ConsoleDescriptionText_startup")}', account='{run.DescriptionText("ConsoleDescriptionText_account")}'.");
        }

        string evidence = sandbox.PublishEvidence("list-classic-texts");
        E2EResults.Record("services.list.classic-texts-evidence", Directory.Exists(evidence), $"Seed and journal evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services list texts failed");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesList_BadSettingsAndEdgeTextsKeepTheListUsable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string longName = "Long " + new string('n', 251);
        string longDescription = "Starts " + string.Join(' ', Enumerable.Repeat("a very long description", 60)) + " end";
        ServicesSandbox sandbox = ServicesSandbox.Create(
            "list-bad-settings",
            new ServicesFixture("Empty description") { Description = string.Empty },
            new ServicesFixture(longName) { Description = longDescription });
        Directory.CreateDirectory(Path.GetDirectoryName(sandbox.SettingsPath)!);
        File.WriteAllText(
            sandbox.SettingsPath,
            """
            {
              "TreePaneWidth": -20,
              "ColumnWidths": { "name": -5, "status": 0, "nosuch": 100 },
              "ColumnOrder": [ "nosuch", "status" ],
              "HiddenColumns": [ "nosuch" ],
              "ViewMode": "Sideways",
              "ExtendedTab": "Nosuch",
              "Sorts": { "Services (Local)": [ "nosuch:Ascending", "status:Sideways" ], "Other": [ "name:Ascending" ] }
            }
            """);

        using (ServicesRun run = ServicesRun.Open("list-bad-settings", sandbox))
        {
            string[] headers = run.HeaderNames().ToArray();
            bool rows = run.ServiceNames().Count == 2;
            bool oneTab = run.IsTabSelected("Extended") != run.IsTabSelected("Standard");
            E2EResults.Record(
                "services.list.bad-settings-ignored",
                rows && oneTab && headers.All(header => header.Length > 0),
                $"Unknown columns, sorts, tabs and widths are ignored; rows={rows}, one tab selected={oneTab}, headers=[{string.Join(", ", headers)}].");

            bool emptySelected = run.SelectService("Empty description") && ControlTestSupport.WaitUntil(
                () => run.DescriptionText("ConsoleDescriptionTitle") == "Empty description",
                TimeSpan.FromSeconds(3));
            // The saved order is valid for Status, so Description is the third column here.
            string emptyCell = run.CellTextFor("Empty description", 2);
            bool descriptionColumn = run.CellTextFor(longName, 2) == longDescription;
            string emptyPane = run.DescriptionText("ConsoleDescriptionText_description");
            E2EResults.Record(
                "services.list.empty-description",
                emptySelected && descriptionColumn && emptyCell.Length == 0 && emptyPane.Length == 0,
                $"A missing description stays empty; description column found={descriptionColumn}, cell='{emptyCell}', pane='{emptyPane}'.");

            bool longSelected = run.SelectService(longName) && ControlTestSupport.WaitUntil(
                () => run.DescriptionText("ConsoleDescriptionTitle") == longName
                    && run.DescriptionText("ConsoleDescriptionText_description") == longDescription,
                TimeSpan.FromSeconds(3));
            FlaUI.Core.AutomationElements.AutomationElement? list = run.Session.Find(ServicesRun.ListId);
            bool commands = run.ToolbarEnabled("ServicesStart") && run.ToolbarEnabled("Properties");
            _ = E2EResults.CaptureScreenshot("services.list.long-texts", run.Session);
            E2EResults.Record(
                "services.list.long-texts",
                longSelected && list is not null && commands,
                $"A very long name and description are shown in full in the pane and the commands work; selected={longSelected}, commands={commands}.");
        }

        string evidence = sandbox.PublishEvidence("list-bad-settings");
        E2EResults.Record("services.list.bad-settings-evidence", Directory.Exists(evidence), $"Seed, journal and settings evidence: {evidence}.");
        AssertNoFailures(checkStart, "Services list with bad settings failed");
    }

    private static bool TryReadSettings(string path, out JsonDocument? document)
    {
        document = null;
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path));
            return true;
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

    private static void AssertNoFailures(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
