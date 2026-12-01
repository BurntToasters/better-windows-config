using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using Bwc.E2E.ImportExport;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Accessibility;

/// <summary>
/// UI Automation names of the two computer list boxes. Import Registry File's list (dialog 115) is named "Select
/// Computer:" and Disconnect Network Registry's list (dialog 107) is named "Computer name:", the label above each.
/// Both dialogs open only while a remote computer is connected, so the loopback connect needs the RemoteRegistry
/// service running. When the service is stopped the connect is refused and the test is inconclusive, as the remote
/// tests are. The connect uses the BWC_E2E_CONNECT_TARGET seam, which only the e2e flavor reads, so both tests are
/// E2EOnly. Both dialogs are cancelled, so nothing is imported or disconnected. Failure modes:
/// docs/failure-modes/accessibility.md section 7 (7.3 and 7.4).
/// </summary>
[TestClass]
public sealed class ComputerListAccessibilityTests
{
    private const int MenuFile = 512;
    private const int MenuFileConnect = 657;
    private const int MenuFileImport = 658;
    private const int MenuFileDisconnect = 768;
    private const string ConnectTargetVariable = "BWC_E2E_CONNECT_TARGET";
    private const string LoopbackComputer = "127.0.0.1";
    private const string LoopbackNode = @"\\127.0.0.1";
    private const string ImportListId = "ImportComputerList";
    private const string ImportLabelId = "ImportComputerLabel";
    private const string RemoteListId = "RemoteComputerList";
    private const string RemoteLabelId = "RemoteComputerLabel";
    private const string DialogErrorTextId = "DialogErrorText";
    private const string DialogSecondaryId = "DialogSecondary";
    private const string ImportRegContent = "Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\BWC-E2E-A11y]\r\n";
    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(10);

    private static int _checkStart;

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("Accessibility")]
    [TestCategory("Remote")]
    [TestCategory("E2EOnly")]
    public void ImportComputerList_IsNamedByItsLabel()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();

        string file = Path.Combine(Path.GetTempPath(), "bwc-e2e-a11y-import-" + Guid.NewGuid().ToString("N") + ".reg");
        try
        {
            File.WriteAllText(file, ImportRegContent, Encoding.Unicode);
            using AppSession session = StartApp(config, "a11y-import-computer");
            using var driver = new EditingDriver(session);
            RequireLoopback(session, driver, "a11y.import-computer");
            CheckImportComputerList(session, driver, file);
        }
        finally
        {
            File.Delete(file);
        }

        var failures = E2EResults.FailedChecksSince(_checkStart);
        Assert.AreEqual(0, failures.Count, $"Import computer list checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Accessibility")]
    [TestCategory("Remote")]
    [TestCategory("E2EOnly")]
    public void RemoteComputerList_IsNamedByItsLabel()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        _checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        config.EnsureExecutablesExist();

        using AppSession session = StartApp(config, "a11y-disconnect-computer");
        using var driver = new EditingDriver(session);
        RequireLoopback(session, driver, "a11y.disconnect-computer");
        CheckDisconnectComputerList(driver);

        var failures = E2EResults.FailedChecksSince(_checkStart);
        Assert.AreEqual(0, failures.Count, $"Disconnect computer list checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    /// <summary>File > Import, choose the file, then the computer dialog. Its list must be named by the label.</summary>
    private static void CheckImportComputerList(AppSession session, EditingDriver driver, string file)
    {
        using var dialogs = new SystemFileDialogDriver(session);
        bool invoked = ImportExportTests.InvokeFileCommand(driver, dialogs, MenuFileImport, "a11y.import-computer");
        IntPtr fileDialog = invoked ? dialogs.WaitForDialog(TimeSpan.FromSeconds(8)) : IntPtr.Zero;
        bool named = fileDialog != IntPtr.Zero && dialogs.TrySetFileName(fileDialog, file, out _);
        bool accepted = named && dialogs.TryAccept(fileDialog, "Open", out _);
        bool chosen = accepted && dialogs.WaitGone(fileDialog, TimeSpan.FromSeconds(10));
        if (fileDialog != IntPtr.Zero && !chosen)
        {
            _ = dialogs.TryCancel(fileDialog);
        }

        bool shown = chosen && driver.WaitForDialog(DialogTimeout);
        AutomationElement? list = shown ? driver.WaitForElement(ImportListId, TimeSpan.FromSeconds(5)) : null;
        string label = shown ? driver.TextOf(ImportLabelId) : string.Empty;
        string name = ControlTestSupport.SafeName(list);
        E2EResults.Record(
            "a11y.import-computer.list",
            list is not null && label.Length > 0 && string.Equals(name, label, StringComparison.Ordinal),
            $"dialog shown={shown}, list Name='{name}', label='{label}'.");

        if (shown)
        {
            _ = driver.Invoke(DialogSecondaryId) && driver.WaitForNoDialog();
        }
    }

    /// <summary>
    /// File > Disconnect Network Registry opens the list of connected computers. Its list must be named by the label.
    /// </summary>
    private static void CheckDisconnectComputerList(EditingDriver driver)
    {
        driver.OpenMenu(MenuFile, MenuFileDisconnect);
        bool shown = driver.WaitForDialog(DialogTimeout);
        AutomationElement? list = shown ? driver.WaitForElement(RemoteListId, TimeSpan.FromSeconds(5)) : null;
        string label = shown ? driver.TextOf(RemoteLabelId) : string.Empty;
        string name = ControlTestSupport.SafeName(list);
        E2EResults.Record(
            "a11y.disconnect-computer.list",
            list is not null && label.Length > 0 && string.Equals(name, label, StringComparison.Ordinal),
            $"dialog shown={shown}, list Name='{name}', label='{label}'.");

        if (shown)
        {
            _ = driver.Invoke(DialogSecondaryId) && driver.WaitForNoDialog();
        }
    }

    /// <summary>
    /// File > Connect to the loopback name. The connected node is the list the two dialogs read. A refused connect
    /// goes through the RemoteRegistry state check, which makes the test inconclusive while the service is stopped.
    /// </summary>
    private static void RequireLoopback(AppSession session, EditingDriver driver, string checkId)
    {
        driver.OpenMenu(MenuFile, MenuFileConnect);
        string error = string.Empty;
        DateTime deadline = DateTime.UtcNow + ConnectTimeout;
        while (DateTime.UtcNow < deadline)
        {
            if (ControlTestSupport.FindRowByName(session, ControlTestSupport.TreeControl, ControlType.TreeItem, LoopbackNode) is not null)
            {
                E2EResults.Record(checkId + ".connect", true, $"connected to '{LoopbackComputer}', node '{LoopbackNode}' present.");
                return;
            }

            error = driver.TextOf(DialogErrorTextId);
            if (error.Length > 0)
            {
                break;
            }

            Thread.Sleep(200);
        }

        if (error.Length > 0)
        {
            _ = driver.DismissErrorBox();
            RemoteRegistryService.RefusedConnect(checkId + ".connect", checkId + ".connect.not-run", error);
        }

        E2EResults.Record(checkId + ".connect", false, $"Neither '{LoopbackNode}' nor an error appeared within 30 s.");
        Assert.Fail($"Neither '{LoopbackNode}' nor an error appeared within 30 s.");
    }

    private static AppSession StartApp(E2EConfig config, string scope)
    {
        var environment = new Dictionary<string, string>(config.DataRootEnvironment(scope), StringComparer.Ordinal)
        {
            [ConnectTargetVariable] = LoopbackComputer,
        };
        return new AppSession(config, config.RegeditExePath, SessionTimeout, environment);
    }
}
