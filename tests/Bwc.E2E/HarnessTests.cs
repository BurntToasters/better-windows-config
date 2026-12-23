using System.Drawing;
using System.Runtime.InteropServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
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
    public void SweepStaleLeavesNonMatchingKeysAlone()
    {
        Run("harness.sweep.nonmatching", () =>
        {
            var sandbox = new SandboxRegistry(GuiGate.Config);
            try
            {
                using (sandbox.CreateSubKey("not-a-run-key"))
                {
                }

                sandbox.SetString("not-a-run-key", "value", "keep");
                sandbox.SweepStale(TimeSpan.FromHours(24));

                Assert.IsTrue(sandbox.Exists("not-a-run-key"), "SweepStale removed a non matching key.");
            }
            finally
            {
                sandbox.DeleteSubKeyTree("not-a-run-key");
            }
        });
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
    public void ShipRunRefusesAnE2EPublishFolder()
    {
        Run("harness.flavor.ship", () =>
        {
            // An e2e run never reads the folder for this check.
            Assert.IsNull(GuiGate.ShipFolderProblem("e2e", () => throw new InvalidOperationException("read"), "folder"));
            Assert.IsNull(GuiGate.ShipFolderProblem("ship", () => "'folder\\BwcGpedit.dll' is missing", "folder"));

            string? problem = GuiGate.ShipFolderProblem("ship", () => null, @"C:\publish\win-x64-e2e");
            Assert.IsNotNull(problem, "A ship run with an e2e publish folder was not refused.");
            StringAssert.Contains(problem, @"C:\publish\win-x64-e2e");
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
                    IsVisibleAndUsableToolRow(session, "ToolRow_services"),
                TimeSpan.FromSeconds(15));
            Assert.IsTrue(
                toolRowsReady,
                "All three tool rows did not become visible with usable UIA bounds before capture.");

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
