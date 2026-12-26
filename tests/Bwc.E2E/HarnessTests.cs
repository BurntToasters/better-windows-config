using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E;

[TestClass]
public sealed class HarnessTests
{
    [TestMethod]
    [TestCategory("Harness")]
    public void SandboxRoundTripAndCleanup()
    {
        Run("harness.sandbox", () =>
        {
            var sandbox = new SandboxRegistry(GuiGate.Config);
            try
            {
                using (sandbox.CreateSubKey("roundtrip"))
                {
                    // The key must exist before values are written.
                }

                sandbox.SetString("roundtrip", "text", "hello");
                sandbox.SetDword("roundtrip", "number", 42);
                sandbox.SetBinary("roundtrip", "bytes", [1, 2, 3]);

                var bytes = sandbox.ReadBinary("roundtrip", "bytes");
                Assert.AreEqual("hello", sandbox.ReadString("roundtrip", "text"));
                Assert.AreEqual(42, sandbox.ReadDword("roundtrip", "number"));
                Assert.IsNotNull(bytes);
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, bytes);

                sandbox.Cleanup();
                Assert.IsFalse(sandbox.Exists(string.Empty), "The run subtree still exists after Cleanup.");
            }
            finally
            {
                sandbox.Cleanup();
            }
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void SweepStaleRemovesOnlyOldKeysWithARunIdName()
    {
        Run("harness.sweep.names", () =>
        {
            const string StaleRun = "20200101T000000Z-0a1b2c3d";
            string[] keep =
            [
                "keep-me",
                "20200101T000000Z-0a1b2c3d-copy",
                "x20200101T000000Z-0a1b2c3d",
                "20200101T000000Z-0a1b2c3",
            ];

            // The swept parent is a key of this run. The real parent holds the sandboxes of runs that may be alive.
            var sandbox = new SandboxRegistry(GuiGate.Config);
            string parent = $@"{sandbox.RunRootPath}\sweep";
            try
            {
                foreach (string name in keep.Append(StaleRun).Append(GuiGate.Config.RunId))
                {
                    sandbox.SetString($@"sweep\{name}\child", "value", "data");
                }

                SandboxSweep young = SandboxRegistry.SweepStale(parent, GuiGate.Config.RunId, TimeSpan.FromHours(24));
                Assert.AreEqual(0, young.Removed, "SweepStale removed a key that is younger than the age.");
                Assert.IsTrue(sandbox.Exists($@"sweep\{StaleRun}"), "SweepStale removed a young run key.");

                SandboxSweep old = SandboxRegistry.SweepStale(parent, GuiGate.Config.RunId, TimeSpan.FromMinutes(-1));
                Assert.AreEqual(1, old.Removed, "SweepStale did not remove exactly the one stale run key.");
                Assert.AreEqual(0, old.Skipped.Count, $"SweepStale left matching keys: {string.Join("; ", old.Skipped)}.");
                Assert.IsFalse(sandbox.Exists($@"sweep\{StaleRun}"), "SweepStale left the stale run key.");
                Assert.IsTrue(sandbox.Exists($@"sweep\{GuiGate.Config.RunId}"), "SweepStale removed the key of the current run.");
                foreach (string name in keep)
                {
                    Assert.IsTrue(sandbox.Exists($@"sweep\{name}\child"), $"SweepStale removed '{name}', which is not a run id.");
                }
            }
            finally
            {
                sandbox.DeleteSubKeyTree("sweep");
            }
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void FlavorGuardRefusesAFolderWithOneShippingFile()
    {
        Run("harness.flavor.mix", () =>
        {
            string folder = Path.Combine(GuiGate.Config.DataRootFor("harness-flavor-mix"), "publish");
            string[] apps = E2EConfig.AppExeNames.Select(name => Path.GetFileNameWithoutExtension(name)).ToArray();
            try
            {
                FlavorFolder.Write(folder, apps, "E2E");
                Assert.IsNull(FlavorMetadata.E2EProblem(folder), "A folder of the e2e flavor was refused.");
                Assert.IsNotNull(FlavorMetadata.FirstE2EFile(folder), "The ship guard did not see an e2e folder.");

                foreach (string app in apps)
                {
                    FlavorFolder.WriteAssembly(folder, app, "ship");
                    AssertRefused(folder, app + ".dll", "a shipping app assembly");

                    File.Delete(Path.Combine(folder, app + ".dll"));
                    AssertRefused(folder, app + ".dll", "a missing app assembly");

                    FlavorFolder.WriteAssembly(folder, app, flavor: null);
                    AssertRefused(folder, app + ".dll", "an app assembly without a flavor");
                    FlavorFolder.WriteAssembly(folder, app, "E2E");

                    File.Delete(Path.Combine(folder, app + ".exe"));
                    AssertRefused(folder, app + ".exe", "a missing app executable");
                    File.WriteAllText(Path.Combine(folder, app + ".exe"), string.Empty);
                }

                FlavorFolder.WriteAssembly(folder, "Bwc.SecurityPolicy", "ship");
                AssertRefused(folder, "Bwc.SecurityPolicy.dll", "a shipping library");
                FlavorFolder.WriteAssembly(folder, "Bwc.SecurityPolicy", "E2E");

                FlavorFolder.WriteAssembly(folder, "BwcSixth", "ship");
                AssertRefused(folder, "BwcSixth.dll", "a shipping app that the harness does not know");
                File.Delete(Path.Combine(folder, "BwcSixth.dll"));

                FlavorFolder.WriteUpdateExe(folder, "ship");
                AssertRefused(folder, "BwcUpdate.exe", "a shipping update helper");
                Assert.IsNotNull(FlavorMetadata.FirstE2EFile(folder), "The ship guard did not see a mixed folder.");

                FlavorFolder.Write(folder, apps, "ship");
                Assert.IsNull(FlavorMetadata.FirstE2EFile(folder), "The ship guard refused a ship folder.");
                FlavorFolder.WriteUpdateExe(folder, "E2E");
                Assert.AreEqual("BwcUpdate.exe", FlavorMetadata.FirstE2EFile(folder), "The ship guard did not see an e2e update helper.");
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void AppListMatchesThePublishFolder()
    {
        Run("harness.flavor.apps", () =>
        {
            string publish = GuiGate.Config.PublishDir;
            string[] published = Directory.EnumerateFiles(publish, "*.exe")
                .Where(exe => File.Exists(Path.ChangeExtension(exe, ".dll")))
                .Select(exe => Path.GetFileName(exe))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            CollectionAssert.AreEqual(
                E2EConfig.AppExeNames.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                published,
                $"The apps in '{publish}' are not the apps of the harness: {string.Join(", ", published)}.");
        });
    }

    private static void AssertRefused(string folder, string file, string what)
    {
        string? problem = FlavorMetadata.E2EProblem(folder);
        Assert.IsNotNull(problem, $"The guard accepted {what} ({file}) in an e2e folder.");
        StringAssert.Contains(problem, file, $"The guard refused {what}, but did not name it.");
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void SessionExitJudgesTheExitCodeByTable()
    {
        Run("harness.exit.judge", () =>
        {
            // Exit code, exited before the first close, expected end, and the verdict.
            var cases = new (uint Code, bool Early, bool Expected, SessionExit.Verdict Verdict)[]
            {
                (0x00000000, false, false, SessionExit.Verdict.Silent),
                (0x00000000, true, false, SessionExit.Verdict.Note),
                (0x00000001, false, false, SessionExit.Verdict.Note),
                (0x00000001, true, false, SessionExit.Verdict.Fail),
                (0xBFFFFFFF, false, false, SessionExit.Verdict.Note),
                (0xC0000000, false, false, SessionExit.Verdict.Fail),
                (0xC0000005, false, false, SessionExit.Verdict.Fail),
                (0xC0000005, true, false, SessionExit.Verdict.Fail),
                (0xFFFFFFFF, false, false, SessionExit.Verdict.Fail),
                (0x00000000, true, true, SessionExit.Verdict.Silent),
                (0x00000001, true, true, SessionExit.Verdict.Silent),
                (0xC0000005, false, true, SessionExit.Verdict.Silent),
                (0xFFFFFFFF, true, true, SessionExit.Verdict.Silent),
            };

            foreach (var c in cases)
            {
                Assert.AreEqual(
                    c.Verdict,
                    SessionExit.Judge(c.Code, c.Early, c.Expected),
                    $"exit 0x{c.Code:X8}, exited before close={c.Early}, expected={c.Expected}.");
            }

            Assert.AreEqual("session.exit.BetterWindowsConfig", SessionExit.CheckId("BetterWindowsConfig.exe"));
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void AppKilledAtCloseIsAFailedCheck()
    {
        Run("harness.close.kill", () =>
        {
            CloseResult stays = CloseStubborn("-Refuse", TimeSpan.FromSeconds(3));
            AssertKill(stays, "The close message was sent");
            StringAssert.Contains(stays.Checks[0].Text, "BWC harness window", "The check does not list the open window.");

            CloseResult blocked = CloseStubborn("-ModalSeconds 60", TimeSpan.FromSeconds(3), modal: true);
            AssertKill(blocked, "main window was disabled");
            StringAssert.Contains(blocked.Checks[0].Text, "BWC harness modal window", "The check does not list the open dialog.");

            CloseResult wanted = CloseStubborn("-Refuse", TimeSpan.FromSeconds(3), expectKill: "the window refuses to close");
            Assert.AreEqual(0, wanted.Checks.Count, $"An expected kill was recorded as a check: {Describe(wanted)}");
            Assert.IsTrue(wanted.KilledInEvidence, "The evidence file does not say that the app was killed.");

            // The dialog closes while the harness asks. An app that closes a little late is healthy.
            CloseResult late = CloseStubborn("-ModalSeconds 2", TimeSpan.FromSeconds(15), modal: true);
            Assert.AreEqual(0, late.Checks.Count, $"An app that closed late was recorded: {Describe(late)}");
            Assert.IsFalse(late.KilledInEvidence, "An app whose dialog closed in time was killed.");

            CloseResult healthy = CloseStubborn(string.Empty, TimeSpan.FromSeconds(15));
            Assert.AreEqual(0, healthy.Checks.Count, $"A normal close was recorded: {Describe(healthy)}");
            Assert.IsFalse(healthy.KilledInEvidence, "A normal close is a kill in the evidence file.");
        });
    }

    private sealed record CloseResult(List<(string Id, bool Pass, string Text)> Checks, bool KilledInEvidence);

    private static string Describe(CloseResult result) =>
        string.Join("; ", result.Checks.Select(check => $"{check.Id}={check.Pass}: {check.Text}"));

    private static void AssertKill(CloseResult result, string cause)
    {
        Assert.AreEqual(1, result.Checks.Count, $"A kill at close must give one check, got: {Describe(result)}");
        Assert.AreEqual("session.close.powershell", result.Checks[0].Id);
        Assert.IsFalse(result.Checks[0].Pass, "A kill at close was recorded as a pass.");
        StringAssert.Contains(result.Checks[0].Text, cause, "The check does not say why the app stayed.");
        StringAssert.Contains(result.Checks[0].Text, ".png", "The check names no picture.");
        Assert.IsTrue(result.KilledInEvidence, "The evidence file does not say that the app was killed.");
    }

    // Starts the test window, closes the session, and returns what the harness would have recorded.
    private static CloseResult CloseStubborn(string arguments, TimeSpan timeout, bool modal = false, string? expectKill = null)
    {
        E2EConfig config = GuiGate.Config;
        string script = Path.Combine(config.RepoRoot, "tests", "Bwc.E2E", "Harness", "stubborn-window.ps1");
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var checks = new List<(string, bool, string)>();
        int processId;
        using (var session = new AppSession(
            config,
            powershell,
            arguments: $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -STA -File \"{script}\" {arguments}",
            noConsoleWindow: true)
        {
            CloseTimeout = timeout,
            EndRecorder = (id, pass, text) =>
            {
                checks.Add((id, pass, text));
                return pass;
            },
        })
        {
            processId = session.ProcessId;
            if (modal)
            {
                Assert.IsTrue(
                    ControlTestSupport.WaitUntil(() => !session.IsEnabled, TimeSpan.FromSeconds(10)),
                    "The modal window did not open.");
            }

            if (expectKill is not null)
            {
                session.ExpectKill(expectKill);
            }

            session.Close();
        }

        string evidence = Directory
            .GetFiles(Path.Combine(config.ArtifactsDir, "exits", config.RunId), $"powershell-{processId}-*.json")
            .Single();
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(evidence));
        bool killed = json.RootElement.TryGetProperty("killed", out JsonElement value) && value.ValueKind == JsonValueKind.Object;
        return new CloseResult(checks, killed);
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void LabelComparisonSeesLostAndNewText()
    {
        Run("harness.labels.compare", () =>
        {
            foreach (int scale in new[] { 1, 2 })
            {
                using Bitmap text = DrawLabel(scale, "Value Type: REG_BINARY");
                using Bitmap textWithLine = DrawLabel(scale, "Value Type: REG_BINARY", accessKeyLine: true);
                using Bitmap shorter = DrawLabel(scale, "Value Type:");
                using Bitmap other = DrawLabel(scale, "Unknown state of it");
                using Bitmap empty = DrawLabel(scale, string.Empty);
                using Bitmap mark = DrawLabel(scale, ":");
                AltKeyLabelCheck.Label[] named = [new("Label", "Value Type: REG_BINARY", new Rectangle(Point.Empty, text.Size))];
                AltKeyLabelCheck.Label[] unnamed = [new("Label", string.Empty, new Rectangle(Point.Empty, text.Size))];
                AltKeyLabelCheck.Label[] colon = [new("Label", ":", new Rectangle(Point.Empty, text.Size))];

                Assert.AreEqual(0, AltKeyLabelCheck.NotDrawn(text, named).Count, $"scale {scale}: a drawn label is reported as empty.");
                Assert.AreEqual(1, AltKeyLabelCheck.NotDrawn(empty, named).Count, $"scale {scale}: an empty label with a name passes.");
                Assert.AreEqual(0, AltKeyLabelCheck.NotDrawn(empty, unnamed).Count, $"scale {scale}: a label without a name must have a text.");
                Assert.AreEqual(0, AltKeyLabelCheck.NotDrawn(mark, colon).Count, $"scale {scale}: a label of one mark is reported as empty.");

                AssertChanged(scale, false, text, text, named, "the same text");
                AssertChanged(scale, false, text, textWithLine, named, "a new access key line");
                AssertChanged(scale, false, textWithLine, text, named, "a lost access key line");
                AssertChanged(scale, true, text, empty, named, "a lost text");
                AssertChanged(scale, true, text, shorter, named, "a text that lost its end");
                AssertChanged(scale, true, text, other, named, "another text");
                AssertChanged(scale, true, mark, empty, colon, "a lost mark");
                AssertChanged(scale, true, empty, text, unnamed, "a new text in a label without a name");
                AssertChanged(scale, false, empty, empty, unnamed, "a label that stays empty");
            }
        });
    }

    private static void AssertChanged(
        int scale,
        bool expected,
        Bitmap before,
        Bitmap after,
        AltKeyLabelCheck.Label[] labels,
        string what)
    {
        IReadOnlyList<string> changed = AltKeyLabelCheck.Changed(before, after, labels, scale);
        Assert.AreEqual(expected ? 1 : 0, changed.Count, $"scale {scale}, {what}: {string.Join("; ", changed)}");
    }

    private static Bitmap DrawLabel(int scale, string text, bool accessKeyLine = false)
    {
        var picture = new Bitmap(200 * scale, 16 * scale);
        using Graphics graphics = Graphics.FromImage(picture);
        using var font = new Font("Segoe UI", 12 * scale, GraphicsUnit.Pixel);
        graphics.Clear(SystemColors.Control);
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(text, font, Brushes.Black, 0, 0);
        if (accessKeyLine)
        {
            graphics.FillRectangle(Brushes.Black, 3 * scale, 13 * scale, 8 * scale, scale);
        }

        return picture;
    }

    [TestMethod]
    [TestCategory("Harness")]
    [TestCategory("E2EOnly")]
    public void AltKeyLabelCheckPassesOnADialogThatKeepsItsLabels()
    {
        Run("harness.labels.dialog", () =>
        {
            ControlTestSupport.PrepareDpi();
            using ClassicDialogHostTestSupport host = ClassicDialogHostTestSupport.Start("literal");
            AutomationElement dialog = host.Dialog!;
            string folder = Path.Combine(GuiGate.Config.ArtifactsDir, "visual", "harness");
            bool kept = AltKeyLabelCheck.Run("harness.labels.literal", ClassicDialogTests.WindowOf(dialog), ClassicDialogTests.DialogHandle(dialog), folder);
            Assert.IsTrue(kept, "The check failed on a dialog whose labels never change.");
            Assert.IsTrue(File.Exists(Path.Combine(folder, "harness.labels.literal-before-alt.png")), "The first picture is missing.");
            Assert.IsTrue(File.Exists(Path.Combine(folder, "harness.labels.literal-after-alt.png")), "The second picture is missing.");
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            Assert.IsTrue(host.Driver.WaitForNoDialog(), "Escape did not close the dialog.");
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void ShipRunRefusesAnE2EPublishFolder()
    {
        Run("harness.flavor.ship", () =>
        {
            // An e2e run never reads the folder for this check.
            Assert.IsNull(GuiGate.ShipFolderProblem("e2e", () => throw new InvalidOperationException("read"), "folder"));
            Assert.IsNull(GuiGate.ShipFolderProblem("ship", () => null, "folder"));

            string? problem = GuiGate.ShipFolderProblem("ship", () => "BwcGpedit.dll", @"C:\publish\win-x64-e2e");
            Assert.IsNotNull(problem, "A ship run with an e2e publish folder was not refused.");
            StringAssert.Contains(problem, @"C:\publish\win-x64-e2e");
            StringAssert.Contains(problem, "BwcGpedit.dll");
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void SweepNoteNamesEachKeyItLeft()
    {
        Run("harness.sweep.note", () =>
        {
            string none = SandboxRegistry.DescribeSweep(new SandboxSweep(3, []));
            StringAssert.Contains(none, "Removed 3");
            StringAssert.Contains(none, "Skipped none");

            string left = SandboxRegistry.DescribeSweep(new SandboxSweep(
                0,
                ["20261201T000000Z-0a1b2c3d (in use: UnauthorizedAccessException)"]));
            StringAssert.Contains(left, "Skipped 1");
            StringAssert.Contains(left, "20261201T000000Z-0a1b2c3d (in use: UnauthorizedAccessException)");
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void ConfigDefaultsAndValidation()
    {
        Run("harness.config", () =>
        {
            var names = new[] { "BWC_PUBLISH_DIR", "BWC_RID", "BWC_FLAVOR", "BWC_RUN_ID" };
            var saved = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);

            try
            {
                foreach (var name in names)
                {
                    Environment.SetEnvironmentVariable(name, null);
                }

                var config = E2EConfig.Create();
                Assert.IsTrue(E2EConfig.IsValidRunId(config.RunId), "Generated run id is not safe.");
                Assert.AreEqual("e2e", config.Flavor);
                Assert.AreEqual(Path.Combine(config.RepoRoot, "artifacts", "e2e"), config.ArtifactsDir);
                Assert.AreEqual($@"HKCU\Software\BWC-E2E\{config.RunId}", config.SandboxRootPath);
                Assert.IsTrue(config.PublishDir.EndsWith("-e2e", StringComparison.Ordinal));
                Assert.IsTrue(File.Exists(Path.Combine(config.RepoRoot, "BetterWindowsConfig.slnx")));

                Environment.SetEnvironmentVariable("BWC_RUN_ID", "bad/run");
                Assert.Throws<InvalidOperationException>(() => E2EConfig.Create());

                Environment.SetEnvironmentVariable("BWC_RUN_ID", null);
                Environment.SetEnvironmentVariable("BWC_RID", "linux-x64");
                Assert.Throws<InvalidOperationException>(() => E2EConfig.Create());

                Environment.SetEnvironmentVariable("BWC_RID", null);
                Environment.SetEnvironmentVariable("BWC_FLAVOR", "debug");
                Assert.Throws<InvalidOperationException>(() => E2EConfig.Create());
            }
            finally
            {
                foreach (var pair in saved)
                {
                    Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                }
            }
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void ScreenshotWithoutSessionIsRefusedWithoutWritingPng()
    {
        Run("harness.screenshot.no-session", () =>
        {
            var config = GuiGate.Config;
            string id = $"harness.no-session.{Guid.NewGuid():N}";
            bool screenshotsDirectoryExisted = Directory.Exists(config.ScreenshotsDir);
            string[] filesBefore = screenshotsDirectoryExisted
                ? Directory.GetFiles(config.ScreenshotsDir, $"{id}-*.png")
                : [];
            Assert.AreEqual(0, filesBefore.Length, "The unique screenshot id unexpectedly already exists.");

            AppSession? previousSession = E2EResults.CurrentSession;
            try
            {
                E2EResults.CurrentSession = null;
                var error = Assert.Throws<InvalidOperationException>(
                    () => E2EResults.CaptureScreenshot(id, null!));
                StringAssert.Contains(error.Message, "No current AppSession is available.");

                Assert.AreEqual(
                    screenshotsDirectoryExisted,
                    Directory.Exists(config.ScreenshotsDir),
                    "Refusing a screenshot without an owned window changed the screenshot directory.");
                string[] filesAfter = Directory.Exists(config.ScreenshotsDir)
                    ? Directory.GetFiles(config.ScreenshotsDir, $"{id}-*.png")
                    : [];
                CollectionAssert.AreEqual(filesBefore, filesAfter, "A screenshot was written without an owned window.");
            }
            finally
            {
                E2EResults.CurrentSession = previousSession;
            }
        });
    }

    [TestMethod]
    [TestCategory("Harness")]
    public void ScreenshotHelperWritesAPng()
    {
        Run("harness.screenshot", () =>
        {
            ControlTestSupport.PrepareDpi();
            var config = GuiGate.Config;
            using var session = new AppSession(config, config.HubExePath);
            bool toolRowsReady = ControlTestSupport.WaitUntil(
                () => IsVisibleAndUsableToolRow(session, "ToolRow_regedit") &&
                    IsVisibleAndUsableToolRow(session, "ToolRow_gpedit") &&
                    IsVisibleAndUsableToolRow(session, "ToolRow_services") &&
                    IsVisibleAndUsableToolRow(session, "ToolRow_secpol"),
                TimeSpan.FromSeconds(15));
            Assert.IsTrue(
                toolRowsReady,
                "The tool rows did not become visible with usable UIA bounds before capture.");

            Assert.IsTrue(Win32.GetWindowRect(session.MainHwnd, out Win32.NativeRect win32Rect), "GetWindowRect failed.");
            var physicalWindow = Rectangle.FromLTRB(win32Rect.Left, win32Rect.Top, win32Rect.Right, win32Rect.Bottom);
            Rectangle uiaWindow = session.Window.BoundingRectangle;
            Rectangle uiaOverlap = Rectangle.Intersect(physicalWindow, uiaWindow);
            double uiaWindowArea = Math.Max(1L, (long)uiaWindow.Width * uiaWindow.Height);
            double physicalOverlap = (double)((long)uiaOverlap.Width * uiaOverlap.Height) / uiaWindowArea;
            Assert.IsTrue(
                physicalOverlap >= 0.95,
                $"UIA window bounds {uiaWindow} do not align with the physical Win32 rectangle {physicalWindow} " +
                $"({physicalOverlap:P0} overlap).");

            var servicesRow = session.Find("ToolRow_services");
            Assert.IsNotNull(servicesRow, "The Services row could not be read from UI Automation.");
            Rectangle servicesBounds = servicesRow.BoundingRectangle;
            Assert.AreEqual(
                servicesBounds,
                Rectangle.Intersect(physicalWindow, servicesBounds),
                $"Services UIA bounds {servicesBounds} fall outside physical Win32 rectangle {physicalWindow}.");

            uint dpi = ControlTestSupport.WindowDpi(session);
            Assert.IsTrue(dpi > 0, "GetDpiForWindow did not return a usable window DPI.");
            E2EResults.Note("harness.screenshot.dpi", $"Hub window DPI is {dpi}.");

            _ = HubUi.Foreground(session.MainHwnd, TimeSpan.FromSeconds(3));
            HubUi.ParkPointerForCapture(session.MainHwnd);
            Thread.Sleep(750);

            IntPtr previousContext = SetThreadDpiAwarenessContext(DpiUnaware);
            Assert.AreNotEqual(IntPtr.Zero, previousContext, "Could not put the capture thread in the unaware context.");
            string path = string.Empty;
            try
            {
                path = E2EResults.CaptureScreenshot("harness.screenshot", session);
                Assert.IsTrue(
                    AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), PerMonitorV2),
                    "WindowCapture did not establish a verified PerMonitorV2 context on the capture thread.");
                Assert.IsTrue(File.Exists(path), $"Screenshot '{path}' was not written.");
                Assert.IsTrue(new FileInfo(path).Length > 0, $"Screenshot '{path}' is empty.");

                using var image = Image.FromFile(path);
                Assert.AreEqual(physicalWindow.Width, image.Width, "PNG width does not match physical GetWindowRect width.");
                Assert.AreEqual(physicalWindow.Height, image.Height, "PNG height does not match physical GetWindowRect height.");
                var imageBounds = new Rectangle(0, 0, image.Width, image.Height);
                var servicesInImage = new Rectangle(
                    servicesBounds.Left - physicalWindow.Left,
                    servicesBounds.Top - physicalWindow.Top,
                    servicesBounds.Width,
                    servicesBounds.Height);
                Assert.AreEqual(
                    servicesInImage,
                    Rectangle.Intersect(imageBounds, servicesInImage),
                    $"Services UIA bounds map outside the saved physical-pixel image: {servicesInImage} in {imageBounds}.");
            }
            finally
            {
                _ = SetThreadDpiAwarenessContext(previousContext);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        });
    }

    private static bool IsVisibleAndUsableToolRow(AppSession session, string automationId)
    {
        var row = session.Find(automationId);
        if (row is null || row.Properties.IsOffscreen.ValueOrDefault)
        {
            return false;
        }

        var bounds = row.BoundingRectangle;
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private static readonly IntPtr PerMonitorV2 = new(-4);
    private static readonly IntPtr DpiUnaware = new(-1);

#pragma warning disable SYSLIB1054 // Two user32 DPI-context calls; LibraryImport plumbing is not needed.
    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDpiAwarenessContext();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AreDpiAwarenessContextsEqual(IntPtr dpiContextA, IntPtr dpiContextB);
#pragma warning restore SYSLIB1054

    private static void Run(string id, Action action)
    {
        try
        {
            action();
            E2EResults.Note(id, "ok");
        }
        catch (WindowCapture.NotJudgedException ex)
        {
            // Covered by another process: nothing was judged, so this is a note and an inconclusive test, not a failure.
            E2EResults.Note(id, $"not judged: {ex.Message}");
            throw;
        }
        catch (Exception ex)
        {
            E2EResults.Record(id, false, ex.Message);
            throw;
        }
    }
}
