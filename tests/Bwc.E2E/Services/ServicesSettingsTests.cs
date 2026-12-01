using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>Startup compatibility for a valid Services settings file with a null column-width map.</summary>
[TestClass]
public sealed class ServicesSettingsTests
{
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
