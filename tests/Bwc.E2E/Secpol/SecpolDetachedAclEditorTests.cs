using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.E2E.Hub;
using Bwc.E2E.Permissions;
using Bwc.Gpo.SecurityTemplates;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Drives the permission editor and the auditing editor of Windows (aclui.dll) over the sandbox policy, without a picker
/// fixture: what they list, what they submit, and what the policy holds after Apply. Pictures of the pages are saved
/// under artifacts/e2e/visual/secpol. Failure modes: docs/failure-modes/secpol-security-options.md, F130 to F134.
/// </summary>
[TestClass]
public sealed class SecpolDetachedAclEditorTests
{
    private const string AccessKey = @"MACHINE\Software\Policies\Microsoft\Windows NT\DCOM\MachineAccessRestriction";
    private const string AccessCaption = "DCOM: Machine Access Restrictions in Security Descriptor Definition Language (SDDL) syntax";
    private const string AccessSeed = "O:BAG:BAD:(A;;CCDCLC;;;WD)(A;;CCDCLC;;;AC)";
    private const string AccessWithoutEveryone = "O:BAG:BAD:(A;;CCDCLC;;;AC)";
    private const string AccessRight = "Local Access, Remote Access";
    private const string AdvancedTitle = "Advanced Security Settings";
    private const uint BmClick = 0x00F5;
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolDetachedAclEditors_StoreWhatTheWindowsEditorSubmits()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        CheckPermissionEditor();
        CheckAuditingEditor();
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"The native access control editors failed.{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static void CheckPermissionEditor()
    {
        E2EConfig config = GuiGate.Config;
        SecpolSecurityOptionsFixture fixture = SecpolSecurityOptionsFixture.Create(
            config.RepoRoot,
            config.DataRootFor("secpol-detached-dacl"));
        fixture.SetExternalOverride(AccessKey, SecurityTemplateRegistryValue.String(AccessSeed));
        string templateBefore = fixture.TemplateSha256();
        var environment = new Dictionary<string, string>(fixture.Environment, StringComparer.Ordinal)
        {
            [SecpolSecurityOptionsFixture.DaclPickerResultEnvironmentVariable] = string.Empty,
        };

        using SecpolRun run = SecpolRun.Open(additionalEnvironment: environment);
        using var automation = new UIA3Automation();
        bool sheet = run.OpenSecurityOptions()
            && run.SelectPolicyRow(AccessCaption)
            && run.ClickProperties()
            && run.WaitForDialog("SecpolPropertyDaclPreview", DialogTimeout);
        string preview = sheet ? run.DialogValue("SecpolPropertyDaclPreview") : string.Empty;
        nint basic = sheet && ClickInSheet(run, automation, "SecpolPropertyEditDacl") ? WaitForNative(run, "Permissions for", 0) : 0;
        E2EResults.Record(
            "secpol.acl-editor.dacl-opened",
            basic != 0 && preview == AccessSeed,
            $"sheet={sheet}, preview='{preview}', native title='{PermissionsNative.TitleOf(basic)}'.");
        if (basic == 0)
        {
            return;
        }

        bool accepted = false;
        string windows = string.Empty;
        try
        {
            string[] boxes = NamesOf(automation, basic, element => element.Patterns.Toggle.IsSupported);
            Save(basic, "dacl-basic.png");
            E2EResults.Record(
                "secpol.acl-editor.dacl-rights-listed",
                boxes.Contains("Allow " + AccessRight) && IsOn(automation, basic, "Allow " + AccessRight),
                $"The first page must list '{AccessRight}', allowed for Everyone. Boxes=[{string.Join(" | ", boxes)}].");

            nint advanced = Press(basic, "Advanced") ? WaitForNative(run, AdvancedTitle, basic) : 0;
            string[] owner = advanced == 0
                ? []
                : NamesOf(automation, advanced, element => element.Properties.AutomationId.ValueOrDefault is "LUAChangeButton" or "EditOwner");
            bool entriesShown = advanced != 0 && NamesOf(automation, advanced, _ => true).Contains(AccessRight);
            Save(advanced, "dacl-advanced.png");
            E2EResults.Record(
                "secpol.acl-editor.dacl-no-owner-change",
                entriesShown && owner.Length == 0,
                $"Advanced opened={advanced != 0}, the entries name the right={entriesShown}, owner controls=[{string.Join(" | ", owner)}].");
            _ = advanced == 0 || (Press(advanced, "Cancel") && WaitUntilClosed(advanced));

            // Everyone is the first entry, and the first entry is selected when the editor opens.
            bool removed = Press(basic, "Remove") &&
                ControlTestSupport.WaitUntil(() => !NamesOf(automation, basic, _ => true).Contains("Everyone"), DialogTimeout);
            bool okPressed = removed && Press(basic, "OK");
            accepted = okPressed && WaitUntilClosed(basic);
            windows = string.Join(" | ", Natives(run).Select(PermissionsNative.TitleOf));
            E2EResults.Record(
                "secpol.acl-editor.dacl-ok-closes",
                accepted && windows.Length == 0,
                $"Everyone removed={removed}, OK pressed={okPressed}, editor closed={accepted}, native windows left=[{windows}].");
        }
        finally
        {
            CloseNatives(run);
        }

        string edited = Natives(run).Count == 0 ? run.DialogValue("SecpolPropertyDaclPreview") : string.Empty;
        bool unwritten = fixture.TemplateSha256() == templateBefore;
        E2EResults.Record(
            "secpol.acl-editor.dacl-accepted",
            accepted && edited == AccessWithoutEveryone && unwritten,
            $"preview='{edited}', expected='{AccessWithoutEveryone}', template unchanged before Apply={unwritten}.");

        bool applied = accepted && run.ClickDialogButton("SecpolPropertiesApply") && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
        string stored = (fixture.ReadConfigured(SecurityTemplateSettingKey.RegistryValue(AccessKey)).Value as SecurityTemplateRegistryValue)?.Text ?? string.Empty;
        E2EResults.Record(
            "secpol.acl-editor.dacl-stored",
            applied && stored == AccessWithoutEveryone,
            $"applied={applied}, stored='{stored}', expected='{AccessWithoutEveryone}', status='{run.DialogStatus}'.");
        _ = run.ClickDialogButton("SecpolPropertiesCancel");
    }

    private static void CheckAuditingEditor()
    {
        string dataRoot = GuiGate.Config.DataRootFor("secpol-detached-sacl");
        string fixturePath = SecpolPolicyFixture.CreateGlobalObjectAccessAudit(dataRoot);
        string hashBefore = SecpolPolicyFixture.Hash(fixturePath);

        using SecpolRun run = SecpolRun.Open(fixturePath, dataRoot);
        using var automation = new UIA3Automation();
        bool sheet = run.OpenGlobalObjectAccessAudit()
            && run.SelectPolicyRow("File system")
            && run.ClickProperties()
            && run.WaitForDialog("SecpolPropertyEditSacl", DialogTimeout);
        nint basic = sheet && ClickInSheet(run, automation, "SecpolPropertyEditSacl") ? WaitForNative(run, "Permissions for", 0) : 0;
        bool accepted = false;
        string steps = $"sheet={sheet}, editor opened={basic != 0}";
        try
        {
            nint advanced = basic != 0 && Press(basic, "Advanced") ? WaitForNative(run, AdvancedTitle, basic) : 0;
            bool auditing = advanced != 0 && OpenAuditingPage(automation, advanced);
            bool protectedPage = auditing && Press(advanced, "Disable inheritance") &&
                ControlTestSupport.WaitUntil(() => FindButton(advanced, "Enable inheritance") != 0, DialogTimeout);
            Save(advanced, "sacl-protected.png");
            bool advancedClosed = protectedPage && Press(advanced, "OK") && WaitUntilClosed(advanced);
            accepted = advancedClosed && Press(basic, "OK") && WaitUntilClosed(basic) && Natives(run).Count == 0;
            steps += $", advanced={advanced != 0}, auditing page={auditing}, inheritance disabled={protectedPage}, " +
                $"advanced closed={advancedClosed}, accepted={accepted}, native windows left=[{string.Join(" | ", Natives(run).Select(PermissionsNative.TitleOf))}]";
        }
        finally
        {
            CloseNatives(run);
        }

        string edited = accepted ? run.DialogValue("SecpolPropertySaclPreview") : string.Empty;
        bool unwritten = SecpolPolicyFixture.Hash(fixturePath) == hashBefore;
        E2EResults.Record(
            "secpol.acl-editor.sacl-protected",
            accepted && edited.StartsWith("S:P", StringComparison.Ordinal) && edited.EndsWith("(AU;SA;FA;;;WD)", StringComparison.Ordinal) && unwritten,
            $"{steps}, preview='{edited}', fixture unchanged before Apply={unwritten}.");
        _ = run.ClickDialogButton("SecpolPropertiesCancel");
    }

    /// <summary>
    /// Opens the editor with the mouse. An Invoke through UI Automation returns only when the editor closes, and until then the
    /// app answers no other UI Automation call, so the pages could not be read.
    /// </summary>
    private static bool ClickInSheet(SecpolRun run, UIA3Automation automation, string automationId)
    {
        nint sheet = run.CaptureDialogWindowContaining(automationId, out string detail);
        AutomationElement? button = HubUi.FindInProcess(automation, run.Session.ProcessId, automationId, DialogTimeout);
        bool foreground = sheet != 0 && ForegroundGuard.Ensure(sheet, "secpol.acl-editor.foreground", TimeSpan.FromSeconds(3));
        if (button is null || !foreground)
        {
            E2EResults.Note("secpol.acl-editor.click", $"button={button is not null}, foreground={foreground}, {detail}");
            return false;
        }

        button.Click();
        return true;
    }

    private static bool OpenAuditingPage(UIA3Automation automation, nint advanced) =>
        ControlTestSupport.WaitUntil(() =>
        {
            AutomationElement root = automation.FromHandle(advanced);
            if (root.FindFirstDescendant(condition => condition.ByAutomationId("AuditEntriesTitle")) is not null)
            {
                return true;
            }

            root.FindFirstDescendant(condition => condition.ByName("Auditing"))?.Click();
            return false;
        }, DialogTimeout);

    /// <summary>The visible native dialogs of the app. Its own windows are not of the dialog class.</summary>
    private static List<nint> Natives(SecpolRun run)
    {
        var windows = new List<nint>();
        _ = PermissionsNative.EnumWindows((window, _) =>
        {
            PermissionsNative.GetWindowThreadProcessId(window, out uint processId);
            if (processId == (uint)run.Session.ProcessId && PermissionsNative.ClassOf(window) == "#32770" && PermissionsNative.IsWindowVisible(window))
            {
                windows.Add(window);
            }

            return true;
        }, 0);
        return windows;
    }

    private static nint WaitForNative(SecpolRun run, string title, nint except)
    {
        nint found = 0;
        _ = ControlTestSupport.WaitUntil(() =>
        {
            found = Natives(run).FirstOrDefault(window =>
                window != except && PermissionsNative.IsWindowEnabled(window) &&
                PermissionsNative.TitleOf(window).Contains(title, StringComparison.OrdinalIgnoreCase));
            return found != 0;
        }, DialogTimeout);
        return found;
    }

    private static bool WaitUntilClosed(nint window) =>
        ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(window) || !PermissionsNative.IsWindowVisible(window), DialogTimeout);

    /// <summary>Cancels the native dialogs from the top one down, so a failed check leaves no modal window.</summary>
    private static void CloseNatives(SecpolRun run)
    {
        for (int attempt = 0; attempt < 8 && Natives(run) is { Count: > 0 } windows; attempt++)
        {
            nint top = windows.FirstOrDefault(window => PermissionsNative.IsWindowEnabled(window));
            string title = PermissionsNative.TitleOf(top);
            bool pressed = top != 0 && (Press(top, "Cancel") || Press(top, "OK") || Press(top, "No"));
            E2EResults.Note("secpol.acl-editor.cleanup", $"'{title}' closed by the cleanup, button pressed={pressed}.");
            _ = WaitUntilClosed(top);
        }
    }

    private static nint FindButton(nint window, string text)
    {
        nint found = 0;
        _ = PermissionsNative.EnumChildWindows(window, (child, _) =>
        {
            if (PermissionsNative.ClassOf(child) == "Button" && PermissionsNative.IsWindowVisible(child) && PermissionsNative.IsWindowEnabled(child) &&
                PermissionsNative.TitleOf(child).Replace("&", string.Empty, StringComparison.Ordinal) == text)
            {
                found = child;
                return false;
            }

            return true;
        }, 0);
        return found;
    }

    /// <summary>
    /// Presses a button by its text, without the mnemonic. The message is posted, because a click can open a modal dialog.
    /// </summary>
    private static bool Press(nint window, string text)
    {
        nint button = 0;
        return ControlTestSupport.WaitUntil(() => (button = FindButton(window, text)) != 0, TimeSpan.FromSeconds(2)) &&
            PermissionsNative.PostMessage(button, BmClick, 0, 0);
    }

    private static string[] NamesOf(UIA3Automation automation, nint window, Func<AutomationElement, bool> wanted)
    {
        var names = new List<string>();
        foreach (AutomationElement element in automation.FromHandle(window).FindAllDescendants())
        {
            try
            {
                if (!element.IsOffscreen && element.Name.Length > 0 && wanted(element))
                {
                    names.Add(element.Name);
                }
            }
            catch (Exception)
            {
                // The element went away while the page was read. The others still count.
            }
        }

        return names.ToArray();
    }

    private static bool IsOn(UIA3Automation automation, nint window, string name) =>
        automation.FromHandle(window).FindFirstDescendant(condition => condition.ByName(name)) is { Patterns.Toggle.IsSupported: true } box &&
        box.IsEnabled && box.Patterns.Toggle.Pattern.ToggleState.Value == FlaUI.Core.Definitions.ToggleState.On;

    private static void Save(nint window, string fileName)
    {
        if (window != 0)
        {
            _ = WindowCapture.SaveArtifact(
                "secpol.acl-editor.artifact." + Path.GetFileNameWithoutExtension(fileName),
                window,
                Path.Combine(GuiGate.Config.RepoRoot, "artifacts", "e2e", "visual", "secpol", fileName));
        }
    }
}
