using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>Startup compatibility for a valid Services settings file with a null column-width map.</summary>
[TestClass]
public sealed class ServicesSettingsTests
{
    private const int FileMenuId = 59001;
    private const int ExitCommandId = 57665;

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesSettings_RepairsNullColumnWidthsOnNormalSave()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("settings-null-column-widths", new ServicesFixture("Settings fixture"));
        Directory.CreateDirectory(Path.GetDirectoryName(sandbox.SettingsPath)!);
        File.WriteAllText(
            sandbox.SettingsPath,
            "{\"ColumnWidths\":null,\"ExtendedTab\":\"Standard\",\"ViewMode\":\"List\"}");

        bool launched = false;
        bool rowsLoaded = false;
        bool standardTabLoaded = false;
        try
        {
            using ServicesRun run = ServicesRun.Open("settings-null-column-widths", sandbox);
            launched = true;
            rowsLoaded = run.ServiceNames().SequenceEqual(sandbox.DisplayNames, StringComparer.Ordinal);
            standardTabLoaded = run.IsTabSelected("Standard");
            E2EResults.Record("services.settings.null-column-widths-launch", launched, "The app starts from valid JSON with a null ColumnWidths value.");
            E2EResults.Record("services.settings.null-column-widths-rows", rowsLoaded, "The fake-backed service list completes its seeded read.");
            E2EResults.Record("services.settings.null-column-widths-tab", standardTabLoaded, "The saved Standard tab is retained.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            E2EResults.Record(
                "services.settings.null-column-widths-launch",
                false,
                $"Services did not start from the persisted settings shape ({exception.GetType().Name}: {exception.Message}).");
        }

        bool saved = TryReadSettings(sandbox.SettingsPath, out JsonDocument? document);
        bool repaired = false;
        bool preserved = false;
        if (document is not null)
        {
            using (document)
            {
                JsonElement settings = document.RootElement;
                repaired = settings.TryGetProperty("ColumnWidths", out JsonElement widths)
                    && widths.ValueKind == JsonValueKind.Object;
                preserved = settings.TryGetProperty("ExtendedTab", out JsonElement tab)
                        && tab.GetString() == "Standard"
                    && settings.TryGetProperty("ViewMode", out JsonElement mode)
                        && mode.GetString() == "List";
            }
        }

        E2EResults.Record(
            "services.settings.null-column-widths-normal-save",
            launched && saved && repaired,
            $"Normal close wrote ColumnWidths as an object; settings readable={saved}, repaired={repaired}.");
        E2EResults.Record(
            "services.settings.null-column-widths-preserves-neighbors",
            launched && standardTabLoaded && preserved,
            $"The Standard tab remains selected and both it and List mode survive normal save; tab loaded={standardTabLoaded}, saved fields preserved={preserved}.");

        string evidence = sandbox.PublishEvidence("settings-null-column-widths");
        E2EResults.Record("services.settings.null-column-widths-evidence", Directory.Exists(evidence), $"The seed, original settings input, repaired settings, and journal are saved at {evidence}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services settings startup failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Services")]
    [TestCategory("E2EOnly")]
    public void ServicesSettings_FileExitSavesWindowBounds()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        ServicesSandbox sandbox = ServicesSandbox.Create("settings-file-exit", new ServicesFixture("Exit Settings Fixture"));
        var moved = new System.Drawing.Rectangle(200, 220, 640, 480);

        using (ServicesRun run = ServicesRun.Open("settings-file-exit", sandbox))
        using (var driver = new EditingDriver(run.Session))
        {
            HubUi.PlaceWindow(run.Session.MainHwnd, moved);
            driver.OpenMenu(FileMenuId, ExitCommandId);
            bool exited = ControlTestSupport.WaitUntil(() => run.Session.ExitCodeIfExited is not null, TimeSpan.FromSeconds(15));
            E2EResults.Record("services.settings.file-exit-closed", exited, "File > Exit closed Services within 15 seconds.");

            // Read after the process has exited, so the save is proven to come from the close and not from cleanup.
            bool saved = TryReadSettings(sandbox.SettingsPath, out JsonDocument? document);
            bool boundsSaved = false;
            if (document is not null)
            {
                using (document)
                {
                    boundsSaved = document.RootElement.TryGetProperty("WindowX", out JsonElement x)
                        && x.GetInt32() == moved.Left
                        && document.RootElement.TryGetProperty("WindowY", out JsonElement y)
                        && y.GetInt32() == moved.Top
                        && document.RootElement.TryGetProperty("WindowWidth", out JsonElement width)
                        && width.GetInt32() == moved.Width
                        && document.RootElement.TryGetProperty("WindowHeight", out JsonElement height)
                        && height.GetInt32() == moved.Height;
                }
            }

            E2EResults.Record(
                "services.settings.file-exit-saves-bounds",
                exited && saved && boundsSaved,
                $"File > Exit must save the moved rectangle {moved.Left},{moved.Top} {moved.Width}x{moved.Height}; settings readable={saved}, saved={boundsSaved}.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Services File > Exit settings save failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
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
}
