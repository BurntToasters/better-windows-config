using System.Text.Json;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>End-to-end checks for startup, local tree, fake service enumeration, and placement persistence.</summary>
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
                "services.scaffold.no-placeholder-menus",
                run.HasOnlyExitMenu(),
                "The shell has no Action, View, or Help menu placeholder.");

            IReadOnlyList<string> actualNames = run.ServiceNames();
            bool namesMatch = actualNames.Order(StringComparer.Ordinal).SequenceEqual(
                sandbox.ServiceNames.Order(StringComparer.Ordinal),
                StringComparer.Ordinal);
            E2EResults.Record(
                "services.scaffold.seeded-names",
                namesMatch,
                $"The read-only list contains {actualNames.Count} seeded service name(s).");
        }

        IReadOnlyList<string> operations = sandbox.JournalOperations();
        bool readOnly = operations.Count > 0 && operations.All(operation => operation == "EnumerateServices");
        E2EResults.Record(
            "services.scaffold.read-only-enumeration",
            readOnly,
            $"The fake SCM journal contains {operations.Count} call(s), all read-only enumeration.");

        bool saved = TryReadSavedPlacement(sandbox.SettingsPath, out int width, out int height);
        E2EResults.Record(
            "services.scaffold.saved-placement",
            saved,
            saved ? $"Saved a window placement of {width} by {height} pixels." : "Window placement was not saved.");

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
