using System.Security.AccessControl;
using System.Text;
using Bwc.E2E.AppServices;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Remote;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.ImportExport;

/// <summary>
/// An import runs under the write gate, so a close request waits for the last key, and then for the message about the
/// result. The test answers Yes on a 2000-key file whose last key refuses the write, and closes the window as soon as
/// the import starts. The writes stay under the run sandbox, and the artifact folder is removed in finally.
/// </summary>
[TestClass]
public sealed class ImportWriteGateTests
{
    private const string Caption = "Registry Editor";
    private const int KeyCount = 2000;
    private const string DeniedKey = @"Gate\Denied";
    private const string PartialText = "Not all data was successfully written to the registry";
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ImportTimeout = TimeSpan.FromSeconds(60);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

    [TestMethod]
    [TestCategory("ImportExport")]
    [TestCategory("Mutating")]
    public void Import_CloseDuringImportWaitsForEveryKey()
    {
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record("gate.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        E2EGuards.RequireMutatingFlavor(config);
        var sandbox = new SandboxRegistry(config);
        string folder = Path.Combine(config.ArtifactsDir, "importgate", config.RunId);
        string file = Path.Combine(folder, "gate.reg");
        string dataRoot = AppServicesSupport.FreshDataRoot(config, "importgate");
        RegistrySecurity? original = null;

        try
        {
            sandbox.Cleanup();
            Directory.CreateDirectory(folder);
            WriteFile(file, sandbox);
            E2EGuards.RequireImportFileInsideSandbox(file, sandbox, "gate.file");
            sandbox.CreateKey(DeniedKey);
            original = sandbox.DenyCurrentUser(DeniedKey, RegistryRights.SetValue);

            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,

                // Holds the write open before its first key, so the close request always comes during the write.
                ["BWC_E2E_DELAY_REGISTRY_WRITE_MS"] = "2000",
            };

            using RegeditProcess app = RegeditProcess.Start(config, dataRoot, new[] { file }, environment: environment);
            IntPtr confirm = AppServicesSupport.WaitForOwnedWindow(app.MainHwnd, null, Caption, DialogTimeout);
            E2EResults.Record("gate.confirm.shown", confirm != IntPtr.Zero, $"confirmation found={confirm != IntPtr.Zero}.");
            if (confirm == IntPtr.Zero)
            {
                Assert.Fail("The import confirmation did not open.");
            }

            AppServicesSupport.ClickButton(app, confirm, "Yes");
            _ = AppServicesSupport.WaitUntil(() => !AppServicesSupport.IsWindow(confirm), DialogTimeout);

            // The confirmation gives the main window back, and the write disables it again. The short wait keeps the two
            // apart. The close is posted, because Process.CloseMainWindow sends nothing to a disabled window.
            Thread.Sleep(TimeSpan.FromMilliseconds(500));
            bool writing = AppServicesSupport.WaitUntil(() => !AppServicesSupport.IsEnabled(app.MainHwnd), DialogTimeout);
            bool posted = writing && RemoteWindows.Close(app.MainHwnd);
            E2EResults.Record(
                "gate.close.posted",
                posted && !sandbox.Exists(KeyRelativePath(0)),
                $"the write had started={writing}, close posted before the first key={posted}.");
            IntPtr result = IntPtr.Zero;
            string text = string.Empty;
            _ = AppServicesSupport.WaitUntil(
                () =>
                {
                    result = AppServicesSupport.WaitForOwnedWindow(app.MainHwnd, null, Caption, TimeSpan.FromMilliseconds(200));
                    text = result == IntPtr.Zero ? string.Empty : AppServicesSupport.DialogText(result);
                    return text.Contains(PartialText, StringComparison.Ordinal);
                },
                ImportTimeout);
            E2EResults.Record(
                "gate.result.shown",
                text.Contains(PartialText, StringComparison.Ordinal),
                $"the failure was shown before the window closed; text='{text}'.");
            bool dismissed = result != IntPtr.Zero && AppServicesSupport.DismissMessage(result, DialogTimeout);
            bool exited = app.WaitForExit(DialogTimeout);
            E2EResults.Record(
                "gate.closed",
                dismissed && exited,
                $"result dismissed={dismissed}, the held close ran afterwards={exited}.");

            int written = 0;
            for (int i = 0; i < KeyCount; i++)
            {
                if (sandbox.Exists(KeyRelativePath(i)))
                {
                    written++;
                }
            }

            E2EResults.Record(
                "gate.allKeys",
                written == KeyCount,
                $"keys written={written} of {KeyCount} after the process exited.");
        }
        finally
        {
            if (original is not null)
            {
                sandbox.RestoreSecurity(DeniedKey, original);
            }

            sandbox.Cleanup();
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The artifact folder is per run; a locked file is left for the next sweep.
            }
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        if (failures.Count > 0)
        {
            Assert.Fail($"Checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
        }
    }

    private static string KeyRelativePath(int index) => @"Gate\k" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Writes a UTF-16 .reg file with a BOM: one key and one value per index, all under the sandbox.</summary>
    private static void WriteFile(string file, SandboxRegistry sandbox)
    {
        var text = new StringBuilder("Windows Registry Editor Version 5.00\r\n");
        for (int i = 0; i < KeyCount; i++)
        {
            text.Append("\r\n[HKEY_CURRENT_USER\\").Append(sandbox.RunRootPath).Append('\\').Append(KeyRelativePath(i)).Append("]\r\n");
            text.Append("\"v\"=\"").Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\"\r\n");
        }

        text.Append("\r\n[HKEY_CURRENT_USER\\").Append(sandbox.RunRootPath).Append('\\').Append(DeniedKey).Append("]\r\n\"v\"=\"no\"\r\n");
        byte[] body = Encoding.Unicode.GetBytes(text.ToString());
        File.WriteAllBytes(file, Encoding.Unicode.GetPreamble().Concat(body).ToArray());
    }
}
