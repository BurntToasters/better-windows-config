using System.Runtime.InteropServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Editing;

/// <summary>
/// OK in a value editor without an edit writes nothing (docs/failure-modes/editing.md, "OK without an edit"). For the
/// editors that show the whole value, the test changes the value while the editor is open: the new data must stay. The
/// stored bytes are read raw with RegGetValue, and the run artifact holds them.
/// </summary>
[TestClass]
public sealed class UnchangedValueTests
{
    private const string PrimaryId = "DialogPrimary";

    // RRF_RT_ANY (any type) with RRF_NOEXPAND.
    private const uint RrfAnyNoExpand = 0x1000FFFF;

    private static readonly nint HkeyCurrentUser = unchecked((int)0x80000001);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Editing")]
    [TestCategory("Mutating")]
    public void Editing_OkWithoutAnEditWritesNothing()
    {
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor(
            "unchanged-values",
            sandbox =>
            {
                Set(sandbox, "MultiCrLf", RegistryValueKind.MultiString, new[] { "one\r\ntwo", "three" });
                Set(sandbox, "MultiLf", RegistryValueKind.MultiString, new[] { "one\ntwo" });
                Set(sandbox, "MultiPlain", RegistryValueKind.MultiString, new[] { "one", "two" });
                Set(sandbox, "Number32", RegistryValueKind.DWord, 5);
                Set(sandbox, "Number64", RegistryValueKind.QWord, 5L);
                Set(sandbox, "Bytes", RegistryValueKind.Binary, new byte[] { 1, 2, 3 });
            },
            (session, driver, _, sandbox) =>
            {
                CheckOk(session, driver, sandbox, "MultiCrLf", changeMeanwhile: null);
                CheckOk(session, driver, sandbox, "MultiLf", changeMeanwhile: null);
                CheckOk(session, driver, sandbox, "MultiPlain", () => Set(sandbox, "MultiPlain", RegistryValueKind.MultiString, new[] { "other" }));
                CheckOk(session, driver, sandbox, "Number32", () => Set(sandbox, "Number32", RegistryValueKind.DWord, 7));
                CheckOk(session, driver, sandbox, "Number64", () => Set(sandbox, "Number64", RegistryValueKind.QWord, 7L));
                CheckOk(session, driver, sandbox, "Bytes", () => Set(sandbox, "Bytes", RegistryValueKind.Binary, new byte[] { 9 }));
            });
        ClassicDialogHostTestSupport.Finish(start, "OK without an edit");
    }

    /// <summary>Opens the editor, lets the test change the value, presses OK, and compares the stored bytes.</summary>
    private static void CheckOk(
        AppSession session,
        EditingDriver driver,
        SandboxRegistry sandbox,
        string name,
        Action? changeMeanwhile)
    {
        string checkId = "unchanged." + name;
        AutomationElement? row = ClassicDialogTests.OpenValueRow(session, sandbox, name, checkId);
        if (row is null || !ClassicDialogTests.OpenEditor(session, driver, row, checkId + ".open"))
        {
            return;
        }

        changeMeanwhile?.Invoke();
        string expected = ReadRaw(sandbox, name);
        bool invoked = driver.Invoke(PrimaryId);
        bool closed = driver.WaitForNoDialog();

        // A wrong write runs after the dialog closed.
        Thread.Sleep(700);
        string actual = ReadRaw(sandbox, name);
        E2EResults.Record(
            checkId + ".bytes",
            invoked && closed && expected.Length > 0 && string.Equals(expected, actual, StringComparison.Ordinal),
            $"OK invoked={invoked}, dialog closed={closed}, stored={actual}, expected={expected}, " +
            $"changed while open={changeMeanwhile is not null}.");
    }

    private static void Set(SandboxRegistry sandbox, string name, RegistryValueKind kind, object data) =>
        sandbox.SetValueOfKind(string.Empty, name, data, kind);

    /// <summary>The stored type and bytes of a value as text, or an empty text when it cannot be read.</summary>
    private static string ReadRaw(SandboxRegistry sandbox, string name)
    {
        var buffer = new byte[4096];
        uint length = (uint)buffer.Length;
        return RegGetValue(HkeyCurrentUser, sandbox.RunRootPath, name, RrfAnyNoExpand, out uint type, buffer, ref length) == 0
            ? $"type {type}: {Convert.ToHexString(buffer, 0, (int)length)}"
            : string.Empty;
    }

#pragma warning disable SYSLIB1054 // A single advapi32 call; LibraryImport plumbing is not needed.
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
    private static extern int RegGetValue(nint key, string subKey, string value, uint flags, out uint type, byte[] data, ref uint dataLength);
#pragma warning restore SYSLIB1054
}
