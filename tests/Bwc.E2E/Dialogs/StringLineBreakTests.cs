using System.Runtime.InteropServices;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Dialogs;

/// <summary>
/// Edit String on values whose text has line breaks (docs/failure-modes/classic-dialog.md, section 5.6). OK with no edit
/// must leave the stored bytes as they were, and an edit at one place must not change the other line ends. The stored
/// bytes are read raw with RegGetValue. The run artifact holds the bytes of each value.
/// </summary>
[TestClass]
public sealed class StringLineBreakTests
{
    private const string PrimaryId = "DialogPrimary";
    private const string ValueInput = "ValueEditorInput";
    private const uint RegSz = 1;
    private const uint RegExpandSz = 2;

    // RRF_RT_ANY (any type) with RRF_NOEXPAND, so REG_EXPAND_SZ comes back unexpanded and unchanged.
    private const uint RrfAnyNoExpand = 0x1000FFFF;

    private static readonly nint HkeyCurrentUser = unchecked((int)0x80000001);

    /// <summary>Texts that a one-line box cuts or changes, with the kind they are stored as.</summary>
    private static readonly (string Name, string Text, bool Expand)[] Cases =
    [
        ("BreakCrLf", "one\r\ntwo\r\nthree", false),
        ("BreakLf", "one\ntwo", false),
        ("BreakCr", "one\rtwo", false),
        ("BreakFirst", "\r\nsecond", false),
        ("BreakLast", "first\r\n", false),
        ("BreakMixed", "a\r\nb\nc\rd", false),
        ("BreakSeparators", "a\u2028b\u2029c\u0085d\ve", false),
        ("BreakExpand", "%TEMP%\r\n%PATH%", true),
    ];

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Mutating")]
    public void StringLineBreak_ModifyWithoutEditKeepsTheBytes()
    {
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor("string-line-break", Seed, (session, driver, _, sandbox) =>
        {
            foreach ((string name, string text, bool expand) in Cases)
            {
                string checkId = "linebreak.keep." + name;
                if (!Open(session, driver, sandbox, name, checkId))
                {
                    continue;
                }

                bool invoked = driver.Invoke(PrimaryId);
                bool closed = driver.WaitForNoDialog();
                Thread.Sleep(700);
                RecordStored(sandbox, name, expand ? RegExpandSz : RegSz, text, checkId, $"OK invoked={invoked}, dialog closed={closed}");
            }
        });
        ClassicDialogHostTestSupport.Finish(start, "OK without an edit");
    }

    [TestMethod]
    [TestCategory("Dialogs")]
    [TestCategory("Mutating")]
    public void StringLineBreak_EditKeepsTheOtherLineEnds()
    {
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor("string-line-break-edit", Seed, (session, driver, automation, sandbox) =>
        {
            // The caret goes to the end of the text and one letter is added. Every line end before it stays as stored.
            EditAtEnd(session, driver, automation, sandbox, "BreakCrLf", ["X"], "one\r\ntwo\r\nthreeX", screenshot: true);
            EditAtEnd(session, driver, automation, sandbox, "BreakMixed", ["X"], "a\r\nb\nc\rdX");

            // A line break that is typed gets the first line end of the stored text.
            EditAtEnd(session, driver, automation, sandbox, "BreakLf", ["ENTER", "X"], "one\ntwo\nX");
        });
        ClassicDialogHostTestSupport.Finish(start, "an edit at the end");
    }

    private static void EditAtEnd(
        AppSession session,
        EditingDriver driver,
        UIA3Automation automation,
        SandboxRegistry sandbox,
        string name,
        string[] keys,
        string expected,
        bool screenshot = false)
    {
        string checkId = "linebreak.edit." + name;
        if (!Open(session, driver, sandbox, name, checkId))
        {
            return;
        }

        bool focused = ClassicDialogTests.FocusAutomationId(automation, ValueInput);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        foreach (string key in keys)
        {
            if (key == "ENTER")
            {
                Keyboard.Type(VirtualKeyShort.RETURN);
            }
            else
            {
                Keyboard.Type(key);
            }

            Thread.Sleep(200);
        }

        if (screenshot && driver.WaitForElement("DialogRoot") is { } dialog)
        {
            string artifacts = Path.Combine(GuiGate.Config.RepoRoot, "artifacts", "e2e", "visual", "dialogs");
            Directory.CreateDirectory(artifacts);
            string shot = ClassicDialogTests.SaveScreenshot(dialog, Path.Combine(artifacts, "edit-string-lines.png"));
            E2EResults.Record(checkId + ".shot", File.Exists(shot), $"picture={shot}.");
        }

        bool stillOpen = driver.WaitForElement(ValueInput, TimeSpan.FromSeconds(1)) is not null;
        bool invoked = stillOpen && driver.Invoke(PrimaryId);
        bool closed = driver.WaitForNoDialog();
        Thread.Sleep(700);
        RecordStored(sandbox, name, RegSz, expected, checkId, $"box focused={focused}, open after the keys={stillOpen}, OK invoked={invoked}, dialog closed={closed}");
    }

    private static bool Open(AppSession session, EditingDriver driver, SandboxRegistry sandbox, string name, string checkId)
    {
        AutomationElement? row = ClassicDialogTests.OpenValueRow(session, sandbox, name, checkId);
        return row is not null && ClassicDialogTests.OpenEditor(session, driver, row, checkId + ".open");
    }

    private static void Seed(SandboxRegistry sandbox)
    {
        foreach ((string name, string text, bool expand) in Cases)
        {
            sandbox.SetValueOfKind(string.Empty, name, text, expand ? RegistryValueKind.ExpandString : RegistryValueKind.String);
        }
    }

    private static void RecordStored(SandboxRegistry sandbox, string name, uint type, string expected, string checkId, string detail)
    {
        byte[] want = Encoding.Unicode.GetBytes(expected + "\0");
        (uint actualType, byte[]? actual) = ReadRaw(sandbox.RunRootPath, name);
        E2EResults.Record(
            checkId + ".bytes",
            actualType == type && actual is not null && actual.AsSpan().SequenceEqual(want),
            $"{detail}; type={actualType} (expected {type}), stored={Convert.ToHexString(actual ?? [])}, expected={Convert.ToHexString(want)}.");
    }

    /// <summary>The stored type and bytes of one value, or a zero type and null when it cannot be read.</summary>
    private static (uint Type, byte[]? Data) ReadRaw(string subKey, string name)
    {
        var buffer = new byte[4096];
        uint length = (uint)buffer.Length;
        return RegGetValue(HkeyCurrentUser, subKey, name, RrfAnyNoExpand, out uint type, buffer, ref length) == 0
            ? (type, buffer.AsSpan(0, (int)length).ToArray())
            : (0, null);
    }

#pragma warning disable SYSLIB1054 // A single advapi32 call; LibraryImport plumbing is not needed.
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
    private static extern int RegGetValue(nint key, string subKey, string value, uint flags, out uint type, byte[] data, ref uint dataLength);
#pragma warning restore SYSLIB1054
}
