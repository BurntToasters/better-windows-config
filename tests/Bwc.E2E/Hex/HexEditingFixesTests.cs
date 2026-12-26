using System.Runtime.InteropServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Hex;

/// <summary>
/// Drives the double-click hex editor with real keys: typing into an empty value, typing past the last
/// byte, Backspace before the caret, and overwrite-mode paste. It also covers the delete of the last byte,
/// Backspace on a half-typed byte, an odd digit paste, Insert with a modifier, an insert-mode paste, and the
/// keys and the click that put the caret behind the last byte, typing and pasting over a selection, and the selection
/// by a mouse drag. Each value is accepted and read back.
/// Failure modes and the classic measurement: docs/failure-modes/hex-editor.md.
/// </summary>
[TestClass]
public sealed class HexEditingFixesTests
{
    private const string EmptyName = "FixEmptyBinary";
    private const string AppendName = "FixAppendBinary";
    private const string BackspaceName = "FixBackspaceBinary";
    private const string PasteName = "FixPasteBinary";
    private const string DeleteName = "FixDeleteBinary";
    private const string HalfByteName = "FixHalfByteBinary";
    private const string OddPasteName = "FixOddPasteBinary";
    private const string InsertKeyName = "FixInsertKeyBinary";
    private const string InsertPasteName = "FixInsertPasteBinary";
    private const string PasteSource = "11 22 33 44";
    private const string OddPasteSource = "ABC";
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private static readonly TimeSpan OddPasteSettle = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan CaretSettle = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan DragScrollSettle = TimeSpan.FromSeconds(3);

    private static int _checkStart;

    private sealed record EditCase(
        string RowName,
        string CheckId,
        byte[] Initial,
        byte[] Expected,
        Func<bool> Keys,
        string Behavior)
    {
        /// <summary>A case that also needs the open editor, for a click or a picture. It runs in place of Keys.</summary>
        public Func<AutomationElement, bool>? WithEditor { get; init; }
    }

    private static readonly EditCase[] Cases =
    {
        new(
            EmptyName,
            "hexfix.empty",
            Array.Empty<byte>(),
            new byte[] { 0xAB },
            TypeIntoEmpty,
            "Typing AB into a zero length value appends one byte 0xAB."),
        new(
            AppendName,
            "hexfix.append",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x01, 0x02, 0xFF, 0xEE },
            TypeAfterLastByte,
            "Ctrl+End, Left, then FFEE overwrites the last byte with FF and appends EE."),
        new(
            BackspaceName,
            "hexfix.backspace",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x01, 0x03 },
            BackspaceBeforeCaret,
            "Ctrl+End, Left, then Backspace removes the byte before the caret, 0x02, not the byte under it."),
        new(
            PasteName,
            "hexfix.paste",
            new byte[] { 0x11, 0x22, 0x33, 0x44 },
            new byte[] { 0x11, 0x11, 0x22, 0x33, 0x44 },
            CopyAllThenPasteAtOffsetOne,
            "Overwrite mode paste of 4 bytes at offset 1 overwrites in place, giving 5 bytes."),
        new(
            DeleteName,
            "hexfix.delete",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x01, 0x02, 0xAB },
            DeleteLastThenTypeAtEnd,
            "Ctrl+End, Left, then Delete removes the last byte, 0x03; AB then appends, it does not overwrite 0x02."),
        new(
            HalfByteName,
            "hexfix.halfbyte",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x01, 0x02, 0xBC },
            BackspaceOnHalfTypedByte,
            "Ctrl+End, Left, A, Backspace drops the typed digit and restores 0x03; BC then fills that byte only."),
        new(
            OddPasteName,
            "hexfix.oddpaste",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x01, 0x02, 0x03 },
            PasteOddDigitsIsRefused,
            "Pasting the odd digit count ABC is refused, so the value stays 01 02 03."),
        new(
            InsertKeyName,
            "hexfix.insertkey",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0xAB, 0x02, 0x03 },
            InsertKeyWithModifiersKeepsOverwrite,
            "Ctrl+Insert, Shift+Insert and Alt+Insert do not toggle the mode, so AB at offset 0 overwrites."),
        new(
            InsertPasteName,
            "hexfix.insertpaste",
            new byte[] { 0x11, 0x22, 0x33, 0x44 },
            new byte[] { 0x11, 0x11, 0x22, 0x33, 0x44, 0x33, 0x44 },
            InsertModeCopyAllThenPasteAtOffsetOne,
            "Insert mode paste of 11 22 33 44 over the selected 0x22 at offset 1 inserts the block in one step."),
        new(
            "FixCtrlEndBinary",
            "hexfix.ctrlend",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x01, 0x02, 0x03, 0xFF, 0xEE },
            () => Press("^End") && TypeText("FFEE"),
            "Ctrl+End goes behind the last byte, so FFEE adds two bytes."),
        new(
            "FixEndKeyBinary",
            "hexfix.endkeys",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11, 0x33, 0x44 },
            () => Press("End", "Right") && TypeText("44"),
            "End on the last row goes behind the last byte, Right stays there, so 44 is added."),
        new(
            "FixRightKeyBinary",
            "hexfix.rightkey",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11, 0x33, 0x44 },
            () => Press("Right", "Right", "Right", "Right") && TypeText("44"),
            "The first Right goes to the first byte. Right from the last byte goes behind it, and one more stays there."),
        new(
            "FixDownKeyBinary",
            "hexfix.downkey",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A },
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x44 },
            () => Press("Right", "Right", "Right", "Right", "Right", "Down", "Down") && TypeText("44"),
            "Down onto a row that is too short goes behind the last byte, and another Down stays there."),
        new(
            "FixFullRowBinary",
            "hexfix.fullrow",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08 },
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x44 },
            () => Press("Down") && TypeText("44"),
            "Down from a full last row goes behind the last byte."),
        new(
            "FixHomeEndBinary",
            "hexfix.homefromend",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A },
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x44, 0x0A },
            () => Press("^End", "Home") && TypeText("44"),
            "Home from behind the last byte goes to the first byte of the last row."),
        new(
            "FixShiftLeftBinary",
            "hexfix.shiftleft",
            new byte[] { 0x11, 0x33, 0x55 },
            new byte[] { 0x11, 0x33, 0x44 },
            () => Press("^End", "+Left") && TypeText("44"),
            "Shift+Left from behind the last byte selects the last byte, so 44 replaces it."),
        new(
            "FixShiftEndBinary",
            "hexfix.shiftend",
            new byte[] { 0x11, 0x33, 0x55 },
            new byte[] { 0x11 },
            () => Press("Right", "Right", "+^End", "Delete"),
            "Shift+Ctrl+End from the second byte selects to the last byte and not past it, so Delete leaves 11."),
        new(
            "FixAppendDelete",
            "hexfix.appenddelete",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11 },
            () => Press("^End", "Delete", "Back"),
            "Delete behind the last byte does nothing, and Backspace there removes the last byte."),
        new(
            "FixHalfAppend",
            "hexfix.halfappend",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11, 0x33 },
            () => Press("Right", "Right") && TypeText("334") && Press("Back"),
            "33 over the last byte puts the caret behind it. Backspace after one more digit removes the byte that the digit added."),
        new(
            "FixHalfAppend2",
            "hexfix.halfappend2",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11 },
            () => Press("Right", "Right") && TypeText("334") && Press("Back", "Back"),
            "The second Backspace then removes 0x33, and no 00 byte stays."),
        new(
            "FixHalfEmpty",
            "hexfix.halfempty",
            Array.Empty<byte>(),
            Array.Empty<byte>(),
            () => TypeText("5") && Press("Back"),
            "Backspace after one digit in an empty value leaves the value empty."),
        new(
            "FixHalfInsert",
            "hexfix.halfinsert",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11, 0x33 },
            () => Press("Insert") && TypeText("4") && Press("Back"),
            "Backspace after one digit in insert mode removes the inserted byte."),
        new(
            "FixClickByte",
            "hexfix.clickbyte",
            new byte[] { 0x11, 0x33, 0x55 },
            new byte[] { 0x11, 0x44, 0x55 },
            NoKeys,
            "A click on the second byte puts the caret there, so 44 overwrites it.")
        {
            WithEditor = editor => Click(BytePlace(editor, 1)) && TypeText("44"),
        },
        new(
            "FixClickCharacter",
            "hexfix.clickcharacter",
            new byte[] { 0x41, 0x42, 0x43 },
            new byte[] { 0x41, 0x7A, 0x43 },
            NoKeys,
            "A click on the second character edits text there, so z overwrites B.")
        {
            WithEditor = editor => Click(BytePlace(editor, 1, character: true)) && TypeText("z"),
        },
        new(
            "FixClickBehindText",
            "hexfix.clickbehindtext",
            new byte[] { 0x41, 0x42 },
            new byte[] { 0x41, 0x42, 0x7A },
            NoKeys,
            "A click behind the last character puts the caret behind the value, so z is added.")
        {
            WithEditor = editor => Click(BytePlace(editor, 5, character: true)) && TypeText("z"),
        },
        new(
            "FixClickBehind",
            "hexfix.clickbehind",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11, 0x33, 0x44 },
            NoKeys,
            "A click to the right of the last byte puts the caret behind it, so 44 is added.")
        {
            WithEditor = editor => Click(BytePlace(editor, 2)) && TypeText("44"),
        },
        new(
            "FixReplace",
            "hexfix.replace",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 },
            new byte[] { 0x01, 0x44, 0x05 },
            () => SelectThreeBytes() && TypeText("44"),
            "44 over three selected bytes puts one byte in their place."),
        new(
            "FixReplaceInsert",
            "hexfix.replaceinsert",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 },
            new byte[] { 0x01, 0x44, 0x05 },
            () => Press("Insert") && SelectThreeBytes() && TypeText("44"),
            "Insert mode replaces three selected bytes in the same way."),
        new(
            "FixReplaceAll",
            "hexfix.replaceall",
            new byte[] { 0x01, 0x02, 0x03 },
            new byte[] { 0x44, 0x55 },
            () => Press("^Home", "+^End") && TypeText("4455"),
            "4455 over the whole value leaves only these two bytes."),
        new(
            "FixReplaceHalf",
            "hexfix.replacehalf",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 },
            new byte[] { 0x01, 0x05 },
            () => SelectThreeBytes() && TypeText("4") && Press("Back"),
            "Backspace after the first digit over a selection removes the half-typed byte. The replaced bytes stay away."),
        new(
            "FixReplacePaste",
            "hexfix.replacepaste",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 },
            new byte[] { 0x01, 0xAA, 0xBB, 0x77 },
            () => PasteOverThreeBytes("AA BB") && TypeText("77"),
            "AA BB pasted over three selected bytes takes their place. The caret is behind it, so 77 overwrites the next byte."),
        new(
            "FixReplaceText",
            "hexfix.replacetext",
            new byte[] { 0x41, 0x42, 0x43, 0x44, 0x45 },
            new byte[] { 0x41, 0x7A, 0x45 },
            NoKeys,
            "A character over three selected characters takes their place.")
        {
            WithEditor = editor => Click(BytePlace(editor, 1, character: true)) && Press("+Right", "+Right") && TypeText("z"),
        },
        new(
            "FixDrag",
            "hexfix.drag",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 },
            new byte[] { 0x01, 0x05, 0x06 },
            NoKeys,
            "A drag from the second to the fourth byte selects three bytes, so Delete removes them.")
        {
            WithEditor = editor => Drag(BytePlace(editor, 1), BytePlace(editor, 3)) && Press("Delete"),
        },
        new(
            "FixDragBack",
            "hexfix.dragback",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 },
            new byte[] { 0x01, 0x05, 0x06 },
            NoKeys,
            "A drag from the fourth back to the second byte selects the same three bytes.")
        {
            WithEditor = editor => Drag(BytePlace(editor, 3), BytePlace(editor, 1)) && Press("Delete"),
        },
        new(
            "FixDragRows",
            "hexfix.dragrows",
            new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C },
            new byte[] { 0x01, 0x0C },
            NoKeys,
            "A drag from the first row into the second one selects the bytes between, also across the row end.")
        {
            WithEditor = editor => Drag(BytePlace(editor, 1), BytePlace(editor, 10)) && Press("Delete"),
        },
        new(
            "FixDragText",
            "hexfix.dragtext",
            new byte[] { 0x41, 0x42, 0x43, 0x44, 0x45, 0x46 },
            new byte[] { 0x41, 0x7A, 0x45, 0x46 },
            NoKeys,
            "A drag over the characters selects them and keeps text input, so z takes their place.")
        {
            WithEditor = editor => Drag(BytePlace(editor, 1, character: true), BytePlace(editor, 3, character: true)) && TypeText("z"),
        },
        new(
            "FixDragScroll",
            "hexfix.dragscroll",
            Enumerable.Range(0, 200).Select(value => (byte)value).ToArray(),
            Array.Empty<byte>(),
            NoKeys,
            "A drag held below the editor goes on to the end of the value, so Delete removes all 200 bytes.")
        {
            WithEditor = editor => Drag(BytePlace(editor, 0), PlaceBelow(editor, 7), hold: DragScrollSettle) && Press("Delete"),
        },
        new(
            "FixCaretLine",
            "hexfix.caretline",
            new byte[] { 0x11, 0x33 },
            new byte[] { 0x11, 0x33 },
            NoKeys,
            "A line is drawn behind the last byte while the caret is there, and only then.")
        {
            WithEditor = CaretLineIsDrawnBehindLastByte,
        },
    };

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
    public void HexEditingFixes_TypeBackspaceAndPasteUseRealKeys()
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
            E2EResults.Record("hexfix.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;

        try
        {
            sandbox.Cleanup();
            Seed(sandbox);
            dataRoot = HexEditingTests.CreateFreshDataRoot(config, "hexfix");

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            bool seededRows = ControlTestSupport.WaitUntil(
                () => Cases.All(c => ControlTestSupport.ListRowNames(session).Contains(c.RowName, StringComparer.Ordinal)),
                TimeSpan.FromSeconds(15));
            E2EResults.Record(
                "hexfix.navigate",
                navigated && seededRows,
                $"navigated={navigated}, seededRows={seededRows}, rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated && seededRows, "hexfix.sandbox.navigate");

            foreach (EditCase editCase in Cases)
            {
                RunCase(session, driver, sandbox, editCase);
            }

            var failures = E2EResults.FailedChecksSince(_checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Hex editing fix checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            HexEditingTests.DeleteDataRoot(dataRoot);
        }
    }

    private static void RunCase(AppSession session, EditingDriver driver, SandboxRegistry sandbox, EditCase editCase)
    {
        _ = HexEditingTests.SelectRow(session, editCase.RowName);
        E2EGuards.RequireSandboxSelection(session, sandbox, editCase.CheckId + ".sandbox.open");

        bool opened = HexEditingTests.OpenEditor(session, driver, editCase.RowName);
        AutomationElement? editor = driver.WaitForElement("HexEditor");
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

        bool keysSent = focused && (editCase.WithEditor is { } withEditor ? editor is not null && withEditor(editor) : editCase.Keys());
        bool lengthOk = keysSent && ControlTestSupport.WaitUntil(
            () => HexEditingTests.HelpTextOf(editor).Contains(
                $"Length={editCase.Expected.Length};",
                StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        string help = HexEditingTests.HelpTextOf(editor);

        bool invoked = driver.Invoke("DialogPrimary");
        bool closed = driver.WaitForNoDialog();
        bool saved = ControlTestSupport.WaitUntil(
            () => sandbox.ReadBinary(string.Empty, editCase.RowName) is { } bytes &&
                bytes.SequenceEqual(editCase.Expected),
            TimeSpan.FromSeconds(10));
        byte[]? actual = sandbox.ReadBinary(string.Empty, editCase.RowName);

        E2EResults.Record(
            editCase.CheckId,
            opened && focused && keysSent && lengthOk && invoked && closed && saved,
            $"{editCase.Behavior} opened={opened}, focused={focused}, keysSent={keysSent}, lengthOk={lengthOk}, " +
            $"invoked={invoked}, closed={closed}, saved={saved}, expected=[{Hex(editCase.Expected)}], " +
            $"actual=[{(actual is null ? "missing" : Hex(actual))}], help='{help}'.");
    }

    private static bool TypeIntoEmpty()
    {
        Keyboard.Type("AB");
        return true;
    }

    private static bool TypeAfterLastByte()
    {
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type(VirtualKeyShort.LEFT);
        Keyboard.Type("FFEE");
        return true;
    }

    private static bool BackspaceBeforeCaret()
    {
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type(VirtualKeyShort.LEFT);
        Keyboard.Type(VirtualKeyShort.BACK);
        return true;
    }

    /// <summary>
    /// Copies the 4 byte value with Ctrl+A and Ctrl+C, then pastes at offset 1 in overwrite mode.
    /// The clipboard must hold the copied text first, so a missed copy fails the check.
    /// </summary>
    private static bool CopyAllThenPasteAtOffsetOne()
    {
        _ = ClipboardProbe.Clear();
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_A);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_C);
        ClipboardProbe.Reading copied = ClipboardProbe.WaitForText(PasteSource, TimeSpan.FromSeconds(3));
        if (ClipboardProbe.Normalize(copied.Text) != PasteSource)
        {
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
        Keyboard.Type(VirtualKeyShort.RIGHT);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);
        return true;
    }

    /// <summary>Deletes the last byte with Delete, then types AB. The append position must take the AB.</summary>
    private static bool DeleteLastThenTypeAtEnd()
    {
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type(VirtualKeyShort.LEFT);
        Keyboard.Type(VirtualKeyShort.DELETE);
        Keyboard.Type("AB");
        return true;
    }

    /// <summary>Types the high digit of the last byte, presses Backspace, then types BC over the same byte.</summary>
    private static bool BackspaceOnHalfTypedByte()
    {
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.END);
        Keyboard.Type(VirtualKeyShort.LEFT);
        Keyboard.Type("A");
        Keyboard.Type(VirtualKeyShort.BACK);
        Keyboard.Type("BC");
        return true;
    }

    /// <summary>Puts the odd digit count ABC on the clipboard and pastes it. The paste must change nothing.</summary>
    private static bool PasteOddDigitsIsRefused()
    {
        if (!SetClipboardText(OddPasteSource))
        {
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);

        // The paste reads the clipboard asynchronously, and a refused paste leaves no other change to wait for.
        Thread.Sleep(OddPasteSettle);
        return true;
    }

    /// <summary>Insert with Ctrl, Shift, or Alt must not toggle the mode, so AB at offset 0 overwrites.</summary>
    private static bool InsertKeyWithModifiersKeepsOverwrite()
    {
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.INSERT);
        Keyboard.TypeSimultaneously(VirtualKeyShort.SHIFT, VirtualKeyShort.INSERT);
        Keyboard.TypeSimultaneously(VirtualKeyShort.ALT, VirtualKeyShort.INSERT);
        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.HOME);
        Keyboard.Type("AB");
        return true;
    }

    /// <summary>Turns Insert mode on, then runs the copy and the paste at offset 1 of the 4 byte value.</summary>
    private static bool InsertModeCopyAllThenPasteAtOffsetOne()
    {
        Keyboard.Type(VirtualKeyShort.INSERT);
        return CopyAllThenPasteAtOffsetOne();
    }

    private static bool NoKeys() => true;

    /// <summary>Selects the second, third and fourth byte with the keyboard.</summary>
    private static bool SelectThreeBytes() => Press("^Home", "Right", "+Right", "+Right");

    private static bool PasteOverThreeBytes(string text)
    {
        // A program that watches the clipboard can empty it again, so the text must be there right before the paste.
        if (!SetClipboardText(text) || !SelectThreeBytes() ||
            ClipboardProbe.WaitForText(text, TimeSpan.FromSeconds(1)).Text != text)
        {
            return false;
        }

        Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_V);

        // The paste reads the clipboard asynchronously, and a digit typed before it arrives would replace the selection.
        Thread.Sleep(OddPasteSettle);
        return true;
    }

    private static bool TypeText(string text)
    {
        Keyboard.Type(text);
        return true;
    }

    /// <summary>Presses named keys in order. "^" in front of a name holds Ctrl and "+" holds Shift.</summary>
    private static bool Press(params string[] keys)
    {
        foreach (string key in keys)
        {
            string name = key.TrimStart('^', '+');
            VirtualKeyShort code = name switch
            {
                "End" => VirtualKeyShort.END,
                "Home" => VirtualKeyShort.HOME,
                "Left" => VirtualKeyShort.LEFT,
                "Right" => VirtualKeyShort.RIGHT,
                "Down" => VirtualKeyShort.DOWN,
                "Delete" => VirtualKeyShort.DELETE,
                "Back" => VirtualKeyShort.BACK,
                "Insert" => VirtualKeyShort.INSERT,
                _ => throw new ArgumentOutOfRangeException(nameof(keys), key, "Unknown key name."),
            };
            var chord = new List<VirtualKeyShort>();
            if (key.Contains('^', StringComparison.Ordinal))
            {
                chord.Add(VirtualKeyShort.CONTROL);
            }

            if (key.Contains('+', StringComparison.Ordinal))
            {
                chord.Add(VirtualKeyShort.SHIFT);
            }

            chord.Add(code);
            if (chord.Count == 1)
            {
                Keyboard.Type(code);
            }
            else
            {
                Keyboard.TypeSimultaneously(chord.ToArray());
            }
        }

        return true;
    }

    private static bool Click(System.Drawing.Rectangle? place)
    {
        if (place is not { } area)
        {
            return false;
        }

        // XAML reads the mouse and the keyboard from two queues, so a key sent right after the click can be handled first.
        Mouse.Click(new System.Drawing.Point(area.Left + (area.Width / 2), area.Top + (area.Height / 2)));
        Thread.Sleep(CaretSettle);
        return true;
    }

    /// <summary>Presses the left button on one place, moves to the other, waits, and releases it there.</summary>
    private static bool Drag(System.Drawing.Rectangle? from, System.Drawing.Rectangle? to, TimeSpan hold = default)
    {
        if (from is not { } start || to is not { } end)
        {
            return false;
        }

        RealMouse.Drag(
            new System.Drawing.Point(start.Left + (start.Width / 2), start.Top + (start.Height / 2)),
            new System.Drawing.Point(end.Left + (end.Width / 2), end.Top + (end.Height / 2)),
            hold);
        Thread.Sleep(CaretSettle);
        return true;
    }

    /// <summary>A place under the editor, in the column of one byte of a row.</summary>
    private static System.Drawing.Rectangle? PlaceBelow(AutomationElement editor, int column) =>
        BytePlace(editor, column) is { } place
            ? new System.Drawing.Rectangle(place.Left, editor.BoundingRectangle.Bottom + place.Height, place.Width, place.Height)
            : null;

    /// <summary>
    /// Compares the pixels around the end of the last byte: with the caret at the first byte, behind the last byte, and at
    /// the first byte again. Only the second picture may differ, and only in a narrow line where the next byte goes, so a
    /// selected last byte does not pass. The pictures are saved as the artifact.
    /// </summary>
    private static bool CaretLineIsDrawnBehindLastByte(AutomationElement editor)
    {
        if (BytePlace(editor, 2) is not { } place)
        {
            return false;
        }

        var area = new System.Drawing.Rectangle(place.Left - place.Width, place.Top, 2 * place.Width, place.Height);
        Mouse.Position = new System.Drawing.Point(place.Left, place.Top + (6 * place.Height));
        int[] first = PixelsAfter("^Home", area, "hex-caret-first.png");
        int[] behind = PixelsAfter("^End", area, "hex-caret-behind.png");
        int[] again = PixelsAfter("^Home", area, "hex-caret-first-again.png");
        int[] drawn = Enumerable.Range(0, first.Length).Where(index => behind[index] != first[index]).ToArray();
        int left = Enumerable.Range(0, first.Length).Count(index => again[index] != first[index]);
        int[] columns = drawn.Select(index => (index % area.Width) - place.Width).Distinct().Order().ToArray();
        E2EResults.Note(
            "hexfix.caretline.pixels",
            $"pixels drawn={drawn.Length}, columns from the place of the next byte=[{string.Join(",", columns)}], left after Ctrl+Home={left}, area={area}.");
        return drawn.Length >= place.Height / 2 && columns.All(column => Math.Abs(column) <= 3) && left == 0;
    }

    private static int[] PixelsAfter(string key, System.Drawing.Rectangle area, string fileName)
    {
        _ = Press(key);
        Thread.Sleep(CaretSettle);
        using var picture = new System.Drawing.Bitmap(area.Width, area.Height);
        using (System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(picture))
        {
            graphics.CopyFromScreen(area.Left, area.Top, 0, 0, area.Size);
        }

        string folder = Path.Combine(GuiGate.Config.RepoRoot, "artifacts", "e2e", "visual", "dialogs");
        Directory.CreateDirectory(folder);
        picture.Save(Path.Combine(folder, fileName), System.Drawing.Imaging.ImageFormat.Png);
        var pixels = new int[area.Width * area.Height];
        for (int index = 0; index < pixels.Length; index++)
        {
            pixels[index] = picture.GetPixel(index % area.Width, index / area.Width).ToArgb();
        }

        return pixels;
    }

    /// <summary>
    /// The place of one byte, in the hex or the character column. A byte cell has no rectangle in UI
    /// Automation, so the place comes from the row. With C as the width of a character, the row has four offset digits,
    /// a gap of 8, eight bytes of 2C + 2, a gap of 8, eight characters, and 2 at the end.
    /// </summary>
    private static System.Drawing.Rectangle? BytePlace(AutomationElement editor, int index, bool character = false)
    {
        try
        {
            AutomationElement? row = editor.FindFirstDescendant(condition => condition.ByAutomationId("HexRow_0"));
            if (row is null || row.BoundingRectangle is not { Width: > 0, Height: > 0 } bounds)
            {
                return null;
            }

            double scale = GetDpiForSystem() / 96.0;
            double width = ((bounds.Width / scale) - 34) / 28;
            double hexLeft = (4 * width) + 8;
            double step = (2 * width) + 2;
            int column = index % 8;
            double left = character ? hexLeft + (8 * step) + 8 + (column * width) : hexLeft + (column * step);
            double size = character ? width : step;
            return width <= 0
                ? null
                : new System.Drawing.Rectangle(
                    bounds.Left + (int)Math.Round(left * scale),
                    bounds.Top + (index / 8 * bounds.Height),
                    (int)Math.Round(size * scale),
                    bounds.Height);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Seed(SandboxRegistry sandbox)
    {
        using var root = sandbox.CreateSubKey(string.Empty);
        foreach (EditCase editCase in Cases)
        {
            root.SetValue(editCase.RowName, editCase.Initial, RegistryValueKind.Binary);
        }
    }

    private static string Hex(byte[] bytes) =>
        string.Join(" ", bytes.Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>Writes Unicode text to the clipboard, which owns the memory after SetClipboardData succeeds.</summary>
    private static bool SetClipboardText(string text)
    {
        byte[] bytes = System.Text.Encoding.Unicode.GetBytes(text + '\0');
        IntPtr memory = GlobalAlloc(GmemMoveable, new UIntPtr((uint)bytes.Length));
        if (memory == IntPtr.Zero)
        {
            return false;
        }

        IntPtr pointer = GlobalLock(memory);
        if (pointer == IntPtr.Zero)
        {
            _ = GlobalFree(memory);
            return false;
        }

        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        _ = GlobalUnlock(memory);

        if (!OpenClipboard(IntPtr.Zero))
        {
            _ = GlobalFree(memory);
            return false;
        }

        try
        {
            if (EmptyClipboard() && SetClipboardData(CfUnicodeText, memory) != IntPtr.Zero)
            {
                return true;
            }

            _ = GlobalFree(memory);
            return false;
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
