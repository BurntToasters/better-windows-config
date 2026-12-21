using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Navigation;

/// <summary>
/// The dialog gate reopens after a cancelled prompt and after a completed write (docs/failure-modes/navigation.md,
/// "Dialog gate after an exception or a refused dialog"). The refused-dialog branch cannot be reached on demand
/// from the harness, so this is a guard: Edit > Find opens and closes after a cancelled Delete Key prompt, and
/// again after a Delete Key that was confirmed and completed.
/// </summary>
[TestClass]
public sealed class DialogGateTests
{
    private const int MenuEdit = 513;
    private const int MenuEditFind = 662;
    private const int MenuEditDelete = 913;
    private const string CancelledKey = "GateCancelled";
    private const string DeletedKey = "GateDeleted";

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Navigation")]
    [TestCategory("Mutating")]
    public void Navigation_DialogGateReopensAfterCancelAndWrite()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        config.EnsureExecutablesExist();

        var sandbox = new SandboxRegistry(config);
        string dataRoot = config.DataRootFor("navigation-dialog-gate");
        if (Directory.Exists(dataRoot))
        {
            Directory.Delete(dataRoot, recursive: true);
        }

        Directory.CreateDirectory(dataRoot);
        try
        {
            sandbox.Cleanup();
            sandbox.CreateKey(CancelledKey);
            sandbox.CreateKey(DeletedKey);

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config, CancelledKey);
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "gate.sandbox.navigate");

            // A Delete Key prompt cancelled through its own Cancel button (DialogSecondary). The confirm prompt is a
            // separate top-level window, so keys sent to the main window would miss it. The gate must close with it.
            E2EGuards.RequireSandboxSelection(session, sandbox, "gate.sandbox.cancel");
            driver.OpenMenu(MenuEdit, MenuEditDelete);
            bool prompt = driver.WaitForDialog();
            bool cancelled = prompt && driver.Invoke("DialogSecondary") && driver.WaitForNoDialog();
            bool kept = sandbox.Exists(CancelledKey);
            E2EResults.Record(
                "gate.cancel",
                prompt && cancelled && kept,
                $"prompt={prompt}, closed on Cancel={cancelled}, cancelled key kept={kept}.");

            bool findAfterCancel = CheckFindOpensAndCloses(session, driver);
            E2EResults.Record(
                "gate.find-after-cancel",
                findAfterCancel,
                $"Edit > Find opened and closed after the cancelled prompt={findAfterCancel}.");

            // A Delete Key prompt that is confirmed. The write runs, and the gate is restored when it ends.
            bool deletedNavigation = ControlTestSupport.NavigateToSandboxKey(session, config, DeletedKey);
            E2EGuards.RequireSandboxNavigation(session, sandbox, deletedNavigation, "gate.sandbox.delete.navigate");
            E2EGuards.RequireSandboxSelection(session, sandbox, "gate.sandbox.delete");
            driver.OpenMenu(MenuEdit, MenuEditDelete);
            bool confirm = driver.WaitForDialog();
            bool confirmed = confirm && driver.Invoke("DialogPrimary") && driver.WaitForNoDialog();
            bool deleted = confirmed && !sandbox.Exists(DeletedKey);
            E2EResults.Record(
                "gate.delete-yes",
                confirm && confirmed && deleted,
                $"confirm prompt={confirm}, closed={confirmed}, key removed={deleted}.");

            bool findAfterWrite = CheckFindOpensAndCloses(session, driver);
            E2EResults.Record(
                "gate.find-after-write",
                findAfterWrite,
                $"Edit > Find opened and closed after the completed delete={findAfterWrite}.");

            var failures = E2EResults.FailedChecksSince(checkStart);
            Assert.AreEqual(
                0,
                failures.Count,
                $"Dialog gate checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    private static bool CheckFindOpensAndCloses(AppSession session, EditingDriver driver)
    {
        _ = ControlTestSupport.CloseOpenMenus(session);
        driver.OpenMenu(MenuEdit, MenuEditFind);
        bool opened = driver.WaitForDialog();
        if (!opened)
        {
            return false;
        }

        Keyboard.Type(VirtualKeyShort.ESCAPE);
        return driver.WaitForNoDialog();
    }
}
