using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Permissions;

/// <summary>
/// A permission change that visits many subkeys, or a subkey that refuses it (docs/failure-modes/permissions.md
/// section 48). All keys are under the run root.
/// </summary>
public sealed partial class PermissionsTests
{
    private const string RefusingName = "Refusing";
    private const string FollowingName = "Following";
    private const string RefusedTextFragment = "These keys do not give you access to change security information.";
    private const string RefusedListFragment = "These subkeys were not changed:";
    private const string ProgressLabel = "Applying the permissions to:";
    private const string StoppedFragment = "The change was stopped.";
    private const string KeyDelayVariable = "BWC_E2E_SECURITY_KEY_DELAY_MS";
    private const int LongTreeCount = 40;

    /// <summary>
    /// Removes an inheritable entry from the run root while one subkey refuses the change. The other subkey follows, and
    /// one message, over the permission window, names the subkey that refused. No other message comes, neither from the
    /// system window nor after it closed.
    /// </summary>
    [TestMethod]
    [TestCategory("Permissions")]
    [TestCategory("Mutating")]
    public void Permissions_RefusedSubkeyIsNamed()
    {
        if (IsElevated())
        {
            Assert.Inconclusive("Elevated: the owner's override gives WRITE_DAC back, so no subkey refuses.");
        }

        RunOnSandboxSheet(
            "refused",
            sandbox =>
            {
                sandbox.CreateKey(FollowingName);
                sandbox.CreateKey(RefusingName);
                _ = AddEveryoneReadEntry(sandbox);
                RefuseWriteDac(sandbox, RefusingName);
            },
            environment: null,
            (session, sandbox, sheet) =>
            {
                string refusedBefore = SddlOf(sandbox, RefusingName);
                bool applied = ToggleEveryoneReadAndApply(sheet, "permissions.refused.apply");
                nint message = applied ? WaitForOwnedDialogOf(session.ProcessId, sheet, TimeSpan.FromSeconds(15)) : 0;
                string text = message == 0 ? string.Empty : DescribeVisibleText(message);
                E2EResults.Record(
                    "permissions.refused.message",
                    text.Contains(RefusedTextFragment, StringComparison.Ordinal) &&
                        text.Contains(RefusedListFragment, StringComparison.Ordinal) &&
                        text.Contains(@"\" + RefusingName, StringComparison.Ordinal) &&
                        !text.Contains(@"\" + FollowingName, StringComparison.Ordinal),
                    $"message=0x{message:X}, text: {text}.");

                bool followed = !GivesEveryoneRead(sandbox, FollowingName);
                bool kept = string.Equals(refusedBefore, SddlOf(sandbox, RefusingName), StringComparison.Ordinal);
                E2EResults.Record(
                    "permissions.refused.keys",
                    followed && kept && !HasEveryoneReadAllow(sandbox),
                    $"selected key changed={!HasEveryoneReadAllow(sandbox)}, the other subkey followed={followed}, " +
                    $"the refusing subkey is as before={kept}.");

                bool answered = message != 0 && ClickButtonNamed(message, "OK");
                CheckNoFurtherMessage(session, sheet, message, answered, "permissions.refused.single");
            });
    }

    /// <summary>
    /// Applies a change to a branch whose keys are slowed down. The progress window opens over the permission window,
    /// counts, and stops the change with its button, and a second time with Escape. The keys changed before that stay
    /// changed, the message says so, and the permission window stays open.
    /// </summary>
    [TestMethod]
    [TestCategory("Permissions")]
    [TestCategory("Mutating")]
    public void Permissions_LongChangeShowsProgressAndCanBeCancelled()
    {
        string[] keys = Enumerable.Range(0, LongTreeCount).Select(index => $"Long{index:D2}").ToArray();
        RunOnSandboxSheet(
            "progress",
            sandbox =>
            {
                foreach (string key in keys)
                {
                    sandbox.CreateKey(key);
                }

                _ = AddEveryoneReadEntry(sandbox);
            },
            new Dictionary<string, string>(StringComparer.Ordinal) { [KeyDelayVariable] = "250" },
            (session, sandbox, sheet) =>
            {
                bool applied = ToggleEveryoneReadAndApply(sheet, "permissions.progress.apply");
                CheckStop(session, sandbox, sheet, keys, applied, useKeyboard: false, "permissions.progress.button");
                bool again = ClickButtonNamed(sheet, "Apply");
                CheckStop(session, sandbox, sheet, keys, again, useKeyboard: true, "permissions.progress.escape");
            });
    }

    /// <summary>
    /// Takes over a branch with both boxes of the Advanced window. One subkey refuses the new permissions until the owner
    /// is written, so it changes only when the owner comes first (permissions.md section 47).
    /// </summary>
    [TestMethod]
    [TestCategory("Permissions")]
    [TestCategory("Mutating")]
    public void Permissions_OwnerAndReplaceReachASubkeyThatRefusedThePermissions()
    {
        if (IsElevated())
        {
            Assert.Inconclusive("Elevated: the owner's override gives WRITE_DAC back, so no subkey refuses.");
        }

        RunOnSandboxSheet(
            "takeover",
            sandbox =>
            {
                sandbox.CreateKey(FollowingName);
                sandbox.CreateKey(RefusingName);
                RefuseWriteDac(sandbox, RefusingName);
            },
            environment: null,
            (session, sandbox, sheet) =>
            {
                nint advanced = OpenAdvanced(session, sheet, "permissions.takeover");
                if (advanced == 0)
                {
                    return;
                }

                bool owner = ChooseCurrentUser(session, advanced, "Change");
                bool recurse = SetCheckBox(advanced, OwnerRecurseFragment, true, out string recurseReason);
                bool replace = SetCheckBox(advanced, ReplaceCheckBoxFragment, true, out string replaceReason);
                bool ok = owner && recurse && replace && ClickButtonNamed(advanced, "OK");
                E2EResults.Record(
                    "permissions.takeover.boxes",
                    ok,
                    $"owner chosen={owner}, owner box: {recurseReason}, replace box: {replaceReason}, OK clicked={ok}.");

                nint aclConfirm = ok ? WaitForOwnedDialogOf(session.ProcessId, advanced, TimeSpan.FromSeconds(10)) : 0;
                bool first = aclConfirm != 0 && ClickButtonNamed(aclConfirm, "Yes");
                nint confirm = first
                    ? WaitForOwnedDialogExcept(session.ProcessId, advanced, aclConfirm, TimeSpan.FromSeconds(10))
                    : 0;
                bool second = confirm != 0 && ClickButtonNamed(confirm, "Yes");
                bool advancedGone = second && ControlTestSupport.WaitUntil(
                    () => !PermissionsNative.IsWindow(advanced),
                    TimeSpan.FromSeconds(15));
                nint message = advancedGone ? 0 : FindOwnedDialog(session.ProcessId, advanced);
                E2EResults.Record(
                    "permissions.takeover.applied",
                    advancedGone,
                    $"questions answered={first}/{second}, Advanced closed={advancedGone}, " +
                    $"message: {(message == 0 ? "none" : DescribeVisibleText(message))}.");
                if (message != 0)
                {
                    _ = TryCancel(session, message, out _);
                }

                string sddl = SddlOf(sandbox, RefusingName);
                bool taken = !sddl.Contains("(D;", StringComparison.Ordinal) && !sddl.Contains(";;;OW)", StringComparison.Ordinal);
                bool owned = OwnerOf(sandbox, RefusingName) is { } holder && holder.Equals(CurrentUserSid());
                E2EResults.Record(
                    "permissions.takeover.subkey",
                    taken && owned,
                    $"the subkey holds only inherited entries={taken}: {sddl}; owned by the user={owned}.");
                E2EResults.Note("permissions.takeover.calls", PermissionsLogLines(DataRootOf("takeover")));
            });
    }

    private static string DataRootOf(string scope) => GuiGate.Config.DataRootFor("permissions-" + scope);

    private static void CheckStop(
        AppSession session,
        SandboxRegistry sandbox,
        nint sheet,
        string[] keys,
        bool started,
        bool useKeyboard,
        string prefix)
    {
        nint progress = started ? WaitForOwnedDialogOf(session.ProcessId, sheet, TimeSpan.FromSeconds(10)) : 0;
        string first = progress == 0 ? string.Empty : DescribeVisibleText(progress);
        bool moved = progress != 0 && ControlTestSupport.WaitUntil(
            () => !string.Equals(first, DescribeVisibleText(progress), StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        bool sheetDisabled = !PermissionsNative.IsWindowEnabled(sheet);
        E2EResults.Record(
            prefix + ".window",
            first.Contains(ProgressLabel, StringComparison.Ordinal) && moved && sheetDisabled,
            $"window=0x{progress:X}, text: {first}; text changes={moved}, permission window disabled={sheetDisabled}.");
        if (progress == 0)
        {
            return;
        }

        bool stopped;
        if (useKeyboard)
        {
            stopped = ForegroundGuard.Ensure(progress, "dialog.permissions.foreground", TimeSpan.FromSeconds(2));
            if (stopped)
            {
                Keyboard.Type(VirtualKeyShort.ESCAPE);
            }
        }
        else
        {
            stopped = ClickButtonNamed(progress, "Cancel");
        }

        bool gone = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(progress), TimeSpan.FromSeconds(5));
        nint message = gone ? WaitForOwnedDialogOf(session.ProcessId, sheet, TimeSpan.FromSeconds(5)) : 0;
        string text = message == 0 ? string.Empty : DescribeVisibleText(message);
        int changed = keys.Count(key => !GivesEveryoneRead(sandbox, key));
        E2EResults.Record(
            prefix + ".stopped",
            stopped && text.Contains(StoppedFragment, StringComparison.Ordinal) && changed > 0 && changed < keys.Length,
            $"cancel sent={stopped}, progress window gone={gone}, message: {text}; subkeys changed={changed} of {keys.Length}.");

        bool answered = message != 0 && ClickButtonNamed(message, "OK");
        bool closed = answered && ControlTestSupport.WaitUntil(
            () => !PermissionsNative.IsWindow(message),
            TimeSpan.FromSeconds(5));
        bool usable = ControlTestSupport.WaitUntil(
            () => PermissionsNative.IsWindow(sheet) && PermissionsNative.IsWindowEnabled(sheet),
            TimeSpan.FromSeconds(5));
        nint extra = closed ? WaitForOwnedDialogOf(session.ProcessId, sheet, TimeSpan.FromSeconds(2)) : 0;
        E2EResults.Record(
            prefix + ".sheet-open",
            closed && usable && extra == 0,
            $"message closed={closed}, permission window open and enabled={usable}, further message=0x{extra:X}.");
        if (extra != 0)
        {
            _ = TryCancel(session, extra, out _);
        }
    }

    /// <summary>After the message is answered, no other one may come over the sheet or over the main window.</summary>
    private static void CheckNoFurtherMessage(AppSession session, nint sheet, nint message, bool answered, string checkId)
    {
        bool closed = answered && ControlTestSupport.WaitUntil(
            () => !PermissionsNative.IsWindow(message),
            TimeSpan.FromSeconds(5));
        nint second = WaitForOwnedDialogOf(session.ProcessId, sheet, TimeSpan.FromSeconds(2));
        string secondText = second == 0 ? string.Empty : DescribeVisibleText(second);
        if (second != 0)
        {
            _ = TryCancel(session, second, out _);
        }

        bool sheetOpen = PermissionsNative.IsWindow(sheet);
        _ = TryCancel(session, sheet, out _);
        bool sheetGone = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(sheet), TimeSpan.FromSeconds(8));
        using var driver = new EditingDriver(session);
        bool lateBox = driver.WaitForDialog(TimeSpan.FromSeconds(2));
        E2EResults.Record(
            checkId,
            closed && second == 0 && sheetOpen && sheetGone && !lateBox,
            $"message closed={closed}, further message='{secondText}', permission window stayed open={sheetOpen}, " +
            $"closed with Cancel={sheetGone}, message after that={lateBox}.");
    }

    /// <summary>Clears Allow Read of the Everyone entry and presses Apply.</summary>
    private static bool ToggleEveryoneReadAndApply(nint sheet, string checkId)
    {
        bool selected = SelectOnlyNamedRow(sheet, "Everyone");
        bool toggled = selected && ClickAnyNamed(sheet, "Allow Read");
        bool applied = toggled && ClickAnyNamed(sheet, "Apply");
        E2EResults.Record(checkId, applied, $"Everyone selected={selected}, Allow Read clicked={toggled}, Apply clicked={applied}.");
        return applied;
    }

    /// <summary>Starts Registry Editor on the seeded run root, opens its permission window, and cleans up.</summary>
    private static void RunOnSandboxSheet(
        string scope,
        Action<SandboxRegistry> seed,
        IReadOnlyDictionary<string, string>? environment,
        Action<AppSession, SandboxRegistry, nint> check)
    {
        _checkStart = E2EResults.CheckCount;
        string prefix = "permissions." + scope;
        E2EConfig config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record(prefix + ".publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        string? dataRoot = null;
        try
        {
            sandbox.Cleanup();
            sandbox.SetString(string.Empty, SeedValueName, "permissions");
            seed(sandbox);
            dataRoot = CreateFreshDataRoot(config, "permissions-" + scope);
            var all = new Dictionary<string, string>(environment ?? new Dictionary<string, string>(), StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: all);
            using var driver = new EditingDriver(session);
            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            bool seededRows = ControlTestSupport.WaitUntil(
                () => ControlTestSupport.ListRowNames(session).Contains(SeedValueName, StringComparer.OrdinalIgnoreCase),
                TimeSpan.FromSeconds(15));
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated && seededRows, prefix + ".sandbox.navigate");
            E2EGuards.RequireSandboxSelection(session, sandbox, prefix + ".sandbox.menu");

            nint sheet = OpenPermissionsSheet(session, driver, prefix);
            if (sheet != 0)
            {
                check(session, sandbox, sheet);
                if (PermissionsNative.IsWindow(sheet))
                {
                    _ = TryCancel(session, sheet, out _);
                    _ = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(sheet), TimeSpan.FromSeconds(8));
                }
            }

            FailIfNeeded();
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
            DeleteDataRoot(dataRoot);
        }
    }

    /// <summary>
    /// Takes the right to change the permissions from the user, also as the owner of the key: the OWNER RIGHTS entry
    /// replaces what an owner has without an entry. Everything else stays, so the cleanup can delete the key.
    /// </summary>
    private static void RefuseWriteDac(SandboxRegistry sandbox, string relativePath)
    {
        string user = CurrentUserSid().Value;
        var security = new RegistrySecurity();
        security.SetSecurityDescriptorSddlForm(
            $"D:(D;;WD;;;{user})(A;;KR;;;OW)(A;CI;KA;;;{user})",
            AccessControlSections.Access);
        sandbox.CreateKey(relativePath);
        sandbox.RestoreSecurity(relativePath, security);
    }

    /// <summary>True when Everyone has an Allow entry with Read on the subkey, its own or an inherited one.</summary>
    private static bool GivesEveryoneRead(SandboxRegistry sandbox, string relativePath)
    {
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        using RegistryKey? key = OpenForReadingSecurity(sandbox, relativePath);
        return key is not null && key.GetAccessControl(AccessControlSections.Access)
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<RegistryAccessRule>()
            .Any(rule => rule.AccessControlType == AccessControlType.Allow &&
                rule.IdentityReference.Equals(everyone) &&
                (rule.RegistryRights & RegistryRights.ReadKey) == RegistryRights.ReadKey);
    }

    private static string SddlOf(SandboxRegistry sandbox, string relativePath)
    {
        using RegistryKey? key = OpenForReadingSecurity(sandbox, relativePath);
        return key is null
            ? "<none>"
            : key.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access);
    }

    private static RegistryKey? OpenForReadingSecurity(SandboxRegistry sandbox, string relativePath)
    {
        using RegistryKey hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        return hkcu.OpenSubKey(sandbox.RunRootPath + @"\" + relativePath, RegistryRights.ReadPermissions);
    }
}
