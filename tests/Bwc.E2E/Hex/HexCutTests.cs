using System.Runtime.InteropServices;
using Bwc.E2E.ContextMenus;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Hex;

/// <summary>
/// Cut in the hex editor's context menu deletes the selection only after the copy succeeds. The test process
/// holds the clipboard open, so the editor's copy fails and the bytes must survive OK unchanged. With the
/// clipboard free, the same Cut removes the bytes and copies them, which shows the refusal came from the failed
/// copy and not from a broken Cut.
/// </summary>
[TestClass]
public sealed class HexCutTests
{
    private const string BinaryName = "CutBinary";
    private const int CutCommandId = 24;
    private const string CopyText = "0A 0B 0C 0D";
    private static readonly byte[] Pattern = [0x0A, 0x0B, 0x0C, 0x0D];

    private static int _checkStart;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("HexEdit")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void HexCut_KeepsTheBytesWhenTheCopyFails()
    {
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);

        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record("hexcut.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;

        try
        {
            sandbox.Cleanup();
            sandbox.SetBinary(string.Empty, BinaryName, Pattern);
            dataRoot = HexEditingTests.CreateFreshDataRoot(config, "hexcut");

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);
            using var menus = new ContextMenuDriver(session);

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            bool seeded = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.ListRowNames(session).Contains(BinaryName, StringComparer.Ordinal),
                TimeSpan.FromSeconds(15));
            E2EResults.Record(
                "hexcut.navigate",
                navigated && seeded,
                $"navigated={navigated}, seeded={seeded}, rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated && seeded, "hexcut.sandbox.navigate");

            CheckCutWithClipboardHeld(session, driver, menus, sandbox);
            CheckCutWithClipboardFree(session, driver, menus, sandbox);

            var failures = E2EResults.FailedChecksSince(_checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Hex cut checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            HexEditingTests.DeleteDataRoot(dataRoot);
        }
    }

    /// <summary>
    /// Holds the clipboard open in this process, then runs Cut on the whole value. The copy fails, so the help text
    /// reports the clipboard issue and the length stays 4. OK then writes the buffer, which must equal the original.
    /// </summary>
    private static void CheckCutWithClipboardHeld(
        AppSession session,
        EditingDriver driver,
        ContextMenuDriver menus,
        SandboxRegistry sandbox)
    {
        bool ready = OpenWithAllSelected(session, driver, sandbox, "hexcut.blocked", out AutomationElement? editor);
        bool held = OpenClipboard(IntPtr.Zero);
        bool cutInvoked = false;
        bool refused = false;
        try
        {
            if (ready && held)
            {
                Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.F10);
                cutInvoked = menus.Invoke(CutCommandId);
                refused = ControlTestSupport.WaitUntil(
                    () => HexEditingTests.HelpTextOf(editor).Contains("Clipboard=unavailable", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(5));
            }
        }
        finally
        {
            if (held)
            {
                _ = CloseClipboard();
            }
        }

        string help = HexEditingTests.HelpTextOf(editor);
        bool lengthKept = help.StartsWith("Length=4;", StringComparison.Ordinal);
        bool invoked = driver.Invoke("DialogPrimary");
        bool closed = driver.WaitForNoDialog();
        bool saved = ControlTestSupport.WaitUntil(
            () => sandbox.ReadBinary(string.Empty, BinaryName) is { } bytes && bytes.SequenceEqual(Pattern),
            TimeSpan.FromSeconds(10));
        byte[]? actual = sandbox.ReadBinary(string.Empty, BinaryName);

        E2EResults.Record(
            "hexcut.blocked",
            ready && held && cutInvoked && refused && lengthKept && invoked && closed && saved,
            $"With the clipboard held, Cut leaves the 4 bytes unchanged. ready={ready}, held={held}, " +
            $"cutInvoked={cutInvoked}, refused={refused}, lengthKept={lengthKept}, invoked={invoked}, " +
            $"closed={closed}, saved={saved}, expected=[{Hex(Pattern)}], " +
            $"actual=[{(actual is null ? "missing" : Hex(actual))}], help='{help}'.");
    }

    /// <summary>
    /// With the clipboard free, Cut copies the 4 bytes and removes them. The clipboard must then hold the copy. The
    /// dialog is cancelled afterwards, so the registry is not written by this check.
    /// </summary>
    private static void CheckCutWithClipboardFree(
        AppSession session,
        EditingDriver driver,
        ContextMenuDriver menus,
        SandboxRegistry sandbox)
    {
        bool ready = OpenWithAllSelected(session, driver, sandbox, "hexcut.free", out AutomationElement? editor);
        _ = ClipboardProbe.Clear();
        bool cutInvoked = false;
        if (ready)
        {
            Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.F10);
            cutInvoked = menus.Invoke(CutCommandId);
        }

        ClipboardProbe.Reading copied = ClipboardProbe.WaitForText(CopyText, TimeSpan.FromSeconds(3));
        bool copiedOk = ClipboardProbe.Normalize(copied.Text) == CopyText;
        bool emptied = ControlTestSupport.WaitUntil(
            () => HexEditingTests.HelpTextOf(editor).StartsWith("Length=0;", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        string help = HexEditingTests.HelpTextOf(editor);
        bool noIssue = !help.Contains("Clipboard=", StringComparison.Ordinal);

        bool closed = false;
        if (ready)
        {
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            closed = driver.WaitForNoDialog(TimeSpan.FromSeconds(10));
        }

        E2EResults.Record(
            "hexcut.free",
            ready && cutInvoked && copiedOk && emptied && noIssue && closed,
            $"With the clipboard free, Cut copies and removes the bytes. ready={ready}, cutInvoked={cutInvoked}, " +
            $"copiedOk={copiedOk}, emptied={emptied}, noIssue={noIssue}, closed={closed}, " +
            $"clipboard length={copied.Text.Length}, help='{help}'.");
    }

    /// <summary>Opens the value in the hex editor, focuses it, and selects all four bytes with Ctrl+A.</summary>
    private static bool OpenWithAllSelected(
        AppSession session,
        EditingDriver driver,
        SandboxRegistry sandbox,
        string checkId,
        out AutomationElement? editor)
    {
        _ = HexEditingTests.SelectRow(session, BinaryName);
        E2EGuards.RequireSandboxSelection(session, sandbox, checkId + ".sandbox.open");

        bool opened = HexEditingTests.OpenEditor(session, driver, BinaryName);
        editor = driver.WaitForElement("HexEditor");
        bool focused = false;
        if (opened)
        {
            try
            {
                editor?.Focus();
            }
            catch (Exception)
            {
                // The focus check below records the result.
            }

            focused = HexEditingTests.FocusEditor(session, null, editor);
        }

        if (!focused)
        {
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        AutomationElement? selectedEditor = editor;
        return ControlTestSupport.WaitUntil(
            () => HexEditingTests.HelpTextOf(selectedEditor).Contains("SelectedLength=4;", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
    }

    private static string Hex(byte[] bytes) =>
        string.Join(" ", bytes.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();
}
