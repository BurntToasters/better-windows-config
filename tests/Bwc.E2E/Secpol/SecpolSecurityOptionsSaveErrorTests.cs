#if BWC_E2E
using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.E2E.Harness;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Checks the typed error text a refused Security Options save shows through the sandbox provider.</summary>
[TestClass]
public sealed class SecpolSecurityOptionsSaveErrorTests
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);
    private const string Caption = "Audit: Audit the use of Backup and Restore privilege";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_SaveAccessDeniedShowsTypedErrorAndNoWrite()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        SecpolSecurityOptionsFixture fixture = SecpolSecurityOptionsFixture.Create(
            config.RepoRoot,
            config.DataRootFor("secpol-security-options-save-access-denied"));
        string templatePath = fixture.TemplatePath;
        var directory = new DirectoryInfo(Path.GetDirectoryName(templatePath)!);
        byte[] originalTemplate = File.ReadAllBytes(templatePath);
        string originalHash = fixture.TemplateSha256();
        DirectorySecurity? original = null;
        bool deniedPlaced = false;
        bool opened = false;
        bool applyClicked = false;
        string status = string.Empty;

        try
        {
            // The template folder refuses new files for the current user, so the temporary file of the write fails with
            // access denied (Win32 5). The lock file lives in the backup folder and the template can still be read.
            original = directory.GetAccessControl(AccessControlSections.Access);
            DirectorySecurity denied = directory.GetAccessControl(AccessControlSections.Access);
            denied.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The current user has no SID."),
                FileSystemRights.CreateFiles,
                InheritanceFlags.None,
                PropagationFlags.None,
                AccessControlType.Deny));
            directory.SetAccessControl(denied);
            deniedPlaced = true;

            using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
            {
                opened = run.SelectTreeItem("Local Policies")
                    && run.WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], DialogTimeout)
                    && run.ActivateListRow("Security Options")
                    && run.WaitForPageTitle("Security Options", DialogTimeout)
                    && run.WaitForRowsContaining(Caption, DialogTimeout)
                    && run.SelectPolicyRow(Caption)
                    && run.ClickProperties()
                    && run.WaitForDialog("SecpolPropertyBooleanValue", DialogTimeout);
                bool staged = opened && run.SetDialogToggle("SecpolPropertyBooleanValue", !run.DialogToggleValue("SecpolPropertyBooleanValue"));
                applyClicked = staged && run.ClickDialogButton("SecpolPropertiesApply");
                bool statusShown = applyClicked && run.WaitForDialogStatus("Win32 5", DialogTimeout);
                status = run.DialogStatus;

                // The shown text is the store failure message, which carries the native code as "Win32 5", and the
                // typed code is appended as "(5)". The text must not name the .NET exception type.
                bool typedText = status.Contains("Win32 5", StringComparison.Ordinal) &&
                    status.Contains("(5)", StringComparison.Ordinal);
                bool noStoreName = !status.Contains("GpoStoreException", StringComparison.Ordinal);
                E2EResults.Record(
                    "secpol.security-options.save-access-denied-shows-typed-error",
                    opened && staged && statusShown && typedText && noStoreName,
                    $"Sheet opened={opened}; staged={staged}; Apply reported={applyClicked}; status='{status}'; typed code shown={typedText}; store exception name absent={noStoreName}.");

                bool bytesUnchanged = File.ReadAllBytes(templatePath).AsSpan().SequenceEqual(originalTemplate) &&
                    string.Equals(fixture.TemplateSha256(), originalHash, StringComparison.Ordinal);
                E2EResults.Record(
                    "secpol.security-options.save-access-denied-no-write",
                    applyClicked && bytesUnchanged,
                    $"Apply reported={applyClicked}; template bytes unchanged after the refused save={bytesUnchanged}.");

                if (run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromMilliseconds(150)))
                {
                    _ = run.ClickDialogButton("SecpolPropertiesCancel");
                }
            }
        }
        finally
        {
            if (deniedPlaced && original is not null)
            {
                directory.SetAccessControl(original);
            }
        }

        AssertNoFailuresSince(checkStart, "A refused Security Options save showed the wrong error or wrote the template.");
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
#endif
