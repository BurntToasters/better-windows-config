using System.Security.AccessControl;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Editing;

/// <summary>
/// Names that the registry and .NET judge differently, names that cannot be read, and names with a line break
/// (docs/failure-modes/editing.md, "Duplicate names" and "New Key: a free name"). All keys are under the run root.
/// </summary>
[TestClass]
public sealed class NameRuleTests
{
    private const int MenuEdit = 513;
    private const int MenuEditNew = 516;
    private const int MenuEditNewKey = 663;
    private const string ListRenameBox = "ListRenameBox";
    private const string TreeRenameBox = "TreeRenameBox";

    // .NET folds both letters to U+03A3. The registry keeps them apart.
    private const string FinalSigma = "\u03C2";
    private const string CapitalSigma = "\u03A3";

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Editing")]
    [TestCategory("Mutating")]
    public void Editing_RenameRefusesANameThatOnlyDotNetFolds()
    {
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor(
            "name-rules",
            sandbox =>
            {
                sandbox.SetString(string.Empty, FinalSigma, "one");
                sandbox.SetString(string.Empty, CapitalSigma, "two");
            },
            (session, driver, automation, sandbox) =>
            {
                bool selected = SelectExact(session, ControlTestSupport.ListControl, ControlType.DataItem, FinalSigma);
                E2EGuards.RequireSandboxSelection(session, sandbox, "names.sigma.sandbox");
                bool box = selected && driver.TypeKeys("F2") && WaitForBox(session, ListRenameBox);
                bool typed = box && driver.SetText(ListRenameBox, CapitalSigma) && driver.TypeKeys("Enter");
                bool refused = typed && ControlTestSupport.WaitUntil(
                    () => driver.TextOf("DialogErrorText").Contains("already exists", StringComparison.Ordinal),
                    TimeSpan.FromSeconds(8));
                if (refused)
                {
                    _ = driver.DismissErrorBox();
                }

                string? first = sandbox.ReadString(string.Empty, FinalSigma);
                string? second = sandbox.ReadString(string.Empty, CapitalSigma);
                E2EResults.Record(
                    "names.sigma.kept",
                    refused && first == "one" && second == "two",
                    $"row selected={selected}, box={box}, typed={typed}, message shown={refused}, U+03C2='{first}', U+03A3='{second}'.");
            });
        ClassicDialogHostTestSupport.Finish(start, "a rename to a name that .NET takes for the same");
    }

    [TestMethod]
    [TestCategory("Editing")]
    [TestCategory("Mutating")]
    public void Editing_NewKeyPassesOverANameItCannotRead()
    {
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor(
            "new-key-denied",
            sandbox => sandbox.CreateKey("New Key #1"),
            (session, driver, automation, sandbox) =>
            {
                // A deny on the query right fails KEY_READ and leaves the rights that the restore needs.
                RegistrySecurity original = sandbox.DenyCurrentUser("New Key #1", RegistryRights.QueryValues);
                try
                {
                    E2EGuards.RequireSandboxSelection(session, sandbox, "names.newkey.sandbox");
                    driver.OpenMenu(MenuEdit, MenuEditNew, MenuEditNewKey);
                    bool box = WaitForBox(session, TreeRenameBox);
                    string text = box ? driver.TextOf(TreeRenameBox) : string.Empty;
                    bool closed = box && driver.TypeKeys("Escape");
                    bool created = sandbox.Exists("New Key #2");
                    string error = driver.TextOf("DialogErrorText");
                    E2EResults.Record(
                        "names.newkey.created",
                        text == "New Key #2" && closed && created && error.Length == 0,
                        $"rename box='{text}', New Key #2 exists={created}, message='{error}'.");
                }
                finally
                {
                    sandbox.RestoreSecurity("New Key #1", original);
                }
            });
        ClassicDialogHostTestSupport.Finish(start, "New Key next to a key that denies the read");
    }

    [TestMethod]
    [TestCategory("Editing")]
    [TestCategory("Mutating")]
    public void Editing_RenameBoxLeftWithoutAnEditKeepsANameWithALineBreak()
    {
        const string name = "first\r\nsecond";
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor(
            "name-line-break",
            sandbox =>
            {
                sandbox.SetString(string.Empty, name, "value");
                sandbox.CreateKey(name);
            },
            (session, driver, automation, sandbox) =>
            {
                bool selected = SelectExact(session, ControlTestSupport.ListControl, ControlType.DataItem, name);
                E2EGuards.RequireSandboxSelection(session, sandbox, "names.break.sandbox");
                bool box = selected && driver.TypeKeys("F2") && WaitForBox(session, ListRenameBox);
                bool left = box && driver.TypeKeys("Enter");
                Thread.Sleep(700);
                E2EResults.Record(
                    "names.break.value",
                    left && sandbox.ReadString(string.Empty, name) == "value",
                    $"row selected={selected}, box={box}, Enter sent={left}, value kept={sandbox.ReadString(string.Empty, name) is not null}, " +
                    $"message='{driver.TextOf("DialogErrorText")}'.");

                AutomationElement? parent = ControlTestSupport.FindRowByName(
                    session, ControlTestSupport.TreeControl, ControlType.TreeItem, GuiGate.Config.RunId);
                _ = ControlTestSupport.Expand(parent);
                bool keySelected = SelectExact(session, ControlTestSupport.TreeControl, ControlType.TreeItem, name);
                E2EGuards.RequireSandboxSelection(session, sandbox, "names.break.key.sandbox");
                bool keyBox = keySelected && driver.TypeKeys("F2") && WaitForBox(session, TreeRenameBox);
                bool keyLeft = keyBox && driver.TypeKeys("Enter");
                Thread.Sleep(700);
                E2EResults.Record(
                    "names.break.key",
                    keyLeft && sandbox.Exists(name),
                    $"key selected={keySelected}, box={keyBox}, Enter sent={keyLeft}, key kept={sandbox.Exists(name)}, " +
                    $"message='{driver.TextOf("DialogErrorText")}'.");
            });
        ClassicDialogHostTestSupport.Finish(start, "a rename box that is left without an edit");
    }

    [TestMethod]
    [TestCategory("Editing")]
    [TestCategory("Mutating")]
    public void Editing_ComputerAndRootKeysGetNoRenameBox()
    {
        int start = E2EResults.CheckCount;
        ClassicInputTests.RunInRegistryEditor(
            "root-rename",
            sandbox => sandbox.SetString(string.Empty, "Seed", "value"),
            (session, driver, automation, sandbox) =>
            {
                foreach (string row in new[] { "Computer", "HKEY_CURRENT_USER" })
                {
                    bool selected = SelectExact(session, ControlTestSupport.TreeControl, ControlType.TreeItem, row);
                    bool sent = selected && driver.TypeKeys("F2");
                    bool box = sent && ControlTestSupport.WaitUntil(
                        () => session.Find(TreeRenameBox) is not null,
                        TimeSpan.FromSeconds(2));
                    if (box)
                    {
                        _ = driver.TypeKeys("Escape");
                    }

                    E2EResults.Record(
                        "names.root." + row,
                        sent && !box,
                        $"'{row}' selected={selected}, F2 sent={sent}, rename box shown={box}.");
                }
            });
        ClassicDialogHostTestSupport.Finish(start, "F2 on Computer and on a root key");
    }

    private static bool WaitForBox(AppSession session, string automationId) =>
        ControlTestSupport.WaitUntil(() => session.Find(automationId) is not null, TimeSpan.FromSeconds(10));

    /// <summary>Selects the row whose name is exactly this one. The shared helper ignores the case, as .NET sees it.</summary>
    private static bool SelectExact(AppSession session, string rootId, ControlType type, string name) =>
        ControlTestSupport.WaitUntil(
            () =>
            {
                AutomationElement? row = Array.Find(
                    ControlTestSupport.Rows(session, rootId, type),
                    item => string.Equals(ControlTestSupport.SafeName(item), name, StringComparison.Ordinal));
                ControlTestSupport.Select(row);
                return row is not null && ControlTestSupport.IsSelected(row);
            },
            TimeSpan.FromSeconds(15));
}
