using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.Hex;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.List;

/// <summary>
/// Renames a value with F2, types a new name, then clicks another row. Classic regedit commits the
/// rename on focus loss, so the typed name must be written to the registry. A rename committed by focus
/// loss leaves focus where the user sent it, and Enter and Escape on a rename return it to the list.
/// </summary>
[TestClass]
public sealed class ListRenameFocusTests
{
    private const string RenameSource = "FocusRenameA";
    private const string RenameOther = "FocusRenameB";
    private const string RenameTarget = "FocusRenamed";
    private const string FocusLostName = "FocusLost";
    private const string EnterName = "FocusEnter";
    private const string EscapeTyped = "Nope";
    private const string ListRenameBox = "ListRenameBox";

    private static int _checkStart;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("ListRename")]
    [TestCategory("Mutating")]
    [TestCategory("E2EOnly")]
    public void ListRenameFocus_ClickingAnotherRowCommitsTheRename()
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
            E2EResults.Record("listrename.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;

        try
        {
            sandbox.Cleanup();
            using (var root = sandbox.CreateSubKey(string.Empty))
            {
                root.SetValue(RenameSource, "a", RegistryValueKind.String);
                root.SetValue(RenameOther, "b", RegistryValueKind.String);
            }

            dataRoot = HexEditingTests.CreateFreshDataRoot(config, "listrename");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            bool seeded = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.ListRowNames(session).Contains(RenameOther, StringComparer.Ordinal),
                TimeSpan.FromSeconds(15));
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated && seeded, "listrename.sandbox.navigate");

            AutomationElement? source = ControlTestSupport.FindRowByName(
                session,
                ControlTestSupport.ListControl,
                ControlType.DataItem,
                RenameSource);
            ControlTestSupport.Select(source);
            bool selected = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.IsSelected(ControlTestSupport.FindRowByName(
                    session,
                    ControlTestSupport.ListControl,
                    ControlType.DataItem,
                    RenameSource)),
                TimeSpan.FromSeconds(5));
            E2EGuards.RequireSandboxSelection(session, sandbox, "listrename.sandbox.select");

            bool f2 = selected && driver.TypeKeys("F2");
            bool renameOpen = f2 && ControlTestSupport.WaitUntil(
                () => session.Find(ListRenameBox) is not null,
                TimeSpan.FromSeconds(5));
            bool typed = renameOpen && driver.TypeKeys(RenameTarget);

            AutomationElement? other = ControlTestSupport.FindRowByName(
                session,
                ControlTestSupport.ListControl,
                ControlType.DataItem,
                RenameOther);
            bool clicked = false;
            if (typed && other is not null)
            {
                other.Click();
                clicked = true;
            }

            bool committed = clicked && ControlTestSupport.WaitUntil(
                () => sandbox.ReadString(string.Empty, RenameTarget) == "a" &&
                    sandbox.ReadString(string.Empty, RenameSource) is null,
                TimeSpan.FromSeconds(10));
            string? stored = sandbox.ReadString(string.Empty, RenameTarget);

            E2EResults.Record(
                "listrename.focusloss.commit",
                selected && renameOpen && typed && clicked && committed,
                $"selected={selected}, renameOpen={renameOpen}, typed={typed}, clicked={clicked}, " +
                $"committed={committed}, stored='{stored ?? "(missing)"}', expected='{RenameTarget}'.");

            CheckFocusAfterRename(session, driver, sandbox);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            HexEditingTests.DeleteDataRoot(dataRoot);
        }

        var failures = E2EResults.FailedChecksSince(_checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"List rename focus checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    /// <summary>
    /// The address bar takes focus while a rename is open, so the focus loss commits the rename and the list must
    /// not take focus back. Enter and Escape on the next renames must each return focus to the list.
    /// </summary>
    private static void CheckFocusAfterRename(AppSession session, EditingDriver driver, SandboxRegistry sandbox)
    {
        bool open = OpenRenameOn(session, driver, RenameOther);
        bool typed = open && driver.TypeKeys(FocusLostName);
        bool addressFocused = typed && ControlTestSupport.FocusAddressBar(session);
        bool committed = addressFocused && ControlTestSupport.WaitUntil(
            () => sandbox.ReadString(string.Empty, FocusLostName) == "b" &&
                sandbox.ReadString(string.Empty, RenameOther) is null,
            TimeSpan.FromSeconds(10));
        bool listFocused = committed && driver.HasKeyboardFocus(ControlTestSupport.ListControl);
        E2EResults.Record(
            "listrename.focusloss.focus",
            committed && !listFocused,
            $"open={open}, typed={typed}, addressFocused={addressFocused}, committed={committed}, " +
            $"listFocused={listFocused}.");

        bool enterOpen = OpenRenameOn(session, driver, FocusLostName);
        bool enterTyped = enterOpen && driver.TypeKeys(EnterName);
        bool enterCommitted = enterTyped && driver.TypeKeys("Enter") && ControlTestSupport.WaitUntil(
            () => sandbox.ReadString(string.Empty, EnterName) == "b" &&
                sandbox.ReadString(string.Empty, FocusLostName) is null,
            TimeSpan.FromSeconds(10));
        bool enterFocus = enterCommitted && ControlTestSupport.WaitUntil(
            () => driver.HasKeyboardFocus(ControlTestSupport.ListControl),
            TimeSpan.FromSeconds(5));
        E2EResults.Record(
            "listrename.enter.focus",
            enterFocus,
            $"open={enterOpen}, typed={enterTyped}, committed={enterCommitted}, listFocused={enterFocus}.");

        bool escapeOpen = enterFocus && OpenRenameOn(session, driver, EnterName);
        bool escapeTyped = escapeOpen && driver.TypeKeys(EscapeTyped);
        bool escapeCancelled = escapeTyped && driver.TypeKeys("Escape") && ControlTestSupport.WaitUntil(
            () => sandbox.ReadString(string.Empty, EnterName) == "b" &&
                sandbox.ReadString(string.Empty, EscapeTyped) is null,
            TimeSpan.FromSeconds(5));
        bool escapeFocus = escapeCancelled && ControlTestSupport.WaitUntil(
            () => driver.HasKeyboardFocus(ControlTestSupport.ListControl),
            TimeSpan.FromSeconds(5));
        E2EResults.Record(
            "listrename.escape.focus",
            escapeFocus,
            $"open={escapeOpen}, typed={escapeTyped}, cancelled={escapeCancelled}, listFocused={escapeFocus}.");
    }

    /// <summary>Selects the row, moves focus to it, and presses F2. True when the rename box opens.</summary>
    private static bool OpenRenameOn(AppSession session, EditingDriver driver, string rowName)
    {
        AutomationElement? row = ControlTestSupport.FindRowByName(
            session,
            ControlTestSupport.ListControl,
            ControlType.DataItem,
            rowName);
        try
        {
            row?.Focus();
        }
        catch (Exception)
        {
            // The selection wait below reports whether the row was reached.
        }

        ControlTestSupport.Select(row);
        bool selected = ControlTestSupport.WaitUntil(
            () => ControlTestSupport.IsSelected(ControlTestSupport.FindRowByName(
                session,
                ControlTestSupport.ListControl,
                ControlType.DataItem,
                rowName)),
            TimeSpan.FromSeconds(5));
        return selected && driver.TypeKeys("F2") && ControlTestSupport.WaitUntil(
            () => session.Find(ListRenameBox) is not null,
            TimeSpan.FromSeconds(5));
    }
}
