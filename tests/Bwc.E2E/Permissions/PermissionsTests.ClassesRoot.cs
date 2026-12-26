using System.Security.AccessControl;
using System.Security.Principal;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.UIA3;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Permissions;

/// <summary>
/// The permission window of a key under HKEY_CLASSES_ROOT (docs/failure-modes/permissions.md section 49). It opens on a
/// real key of the computer. Only Cancel is pressed, and the app has no sandbox root, so its write policy refuses
/// every write.
/// </summary>
public sealed partial class PermissionsTests
{
    private const string ClassesKey = @"Software\Classes";
    private const string ViewSourcePrefix = @"CLASSES_ROOT\";
    private const string MachineSourcePrefix = @"LOCAL_MACHINE\Software\Classes";

    /// <summary>
    /// Opens a key that only the computer has, below a key that both hives have. The view gives the key of the user for the
    /// parent, but the entries come from the parent of the computer, and "Inherited from" has to name that one.
    /// </summary>
    [TestMethod]
    [TestCategory("Permissions")]
    public void Permissions_ClassesRootKeyShowsTheHiveItInheritsFrom()
    {
        _checkStart = E2EResults.CheckCount;
        const string Prefix = "permissions.classes-root";
        E2EConfig config = GuiGate.Config;
        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record(Prefix + ".publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        if (FindMachineKeyBelowSharedKey() is not { } key)
        {
            Assert.Inconclusive("No key of this computer is in both hives and has a subkey that only the computer has.");
            return;
        }

        string? dataRoot = null;
        try
        {
            dataRoot = CreateFreshDataRoot(config, "permissions-classes-root");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
            };
            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            string selected = $@"HKEY_CLASSES_ROOT\{key.Parent}\{key.Child}";
            bool navigated = PermissionsRemoteSupport.NavigateAddress(session, @"Computer\" + selected, key.Child);
            E2EResults.Record(Prefix + ".navigate", navigated, $"{selected} selected={navigated}.");
            nint sheet = navigated ? OpenPermissionsSheet(session, driver, Prefix) : 0;
            nint advanced = sheet == 0 ? 0 : OpenAdvanced(session, sheet, Prefix);
            if (advanced != 0)
            {
                string[] texts = [];
                bool named = ControlTestSupport.WaitUntil(
                    () =>
                    {
                        texts = TextsOf(advanced);
                        return texts.Any(text => text.StartsWith(MachineSourcePrefix, StringComparison.OrdinalIgnoreCase));
                    },
                    TimeSpan.FromSeconds(10));
                string[] ofTheView = texts.Where(text => text.StartsWith(ViewSourcePrefix, StringComparison.OrdinalIgnoreCase)).ToArray();
                E2EResults.Record(
                    Prefix + ".source",
                    named && ofTheView.Length == 0,
                    $"a source under {MachineSourcePrefix}={named}, sources of the view: {string.Join(", ", ofTheView.Distinct())}; " +
                    $"window: {DescribeVisibleText(advanced)}.");
                E2EResults.Record(
                    Prefix + ".name",
                    texts.Any(text => text.Contains(selected, StringComparison.OrdinalIgnoreCase)),
                    $"the window names {selected}, as the user selected it.");

                _ = TryCancel(session, advanced, out _);
                _ = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(advanced), TimeSpan.FromSeconds(8));
            }

            if (sheet != 0)
            {
                _ = TryCancel(session, sheet, out _);
                _ = ControlTestSupport.WaitUntil(() => !PermissionsNative.IsWindow(sheet), TimeSpan.FromSeconds(8));
            }

            FailIfNeeded();
        }
        finally
        {
            DeleteDataRoot(dataRoot);
        }
    }

    /// <summary>The first key of the computer that inherits entries and whose parent the user has as well.</summary>
    private static (string Parent, string Child)? FindMachineKeyBelowSharedKey()
    {
        using RegistryKey hkcu = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? user = hkcu.OpenSubKey(ClassesKey);
        using RegistryKey? machine = hklm.OpenSubKey(ClassesKey);
        if (user is null || machine is null)
        {
            return null;
        }

        // The name is typed into the address bar, so only plain names count.
        foreach (string parent in user.GetSubKeyNames().Where(name => name.All(letter => char.IsAsciiLetterOrDigit(letter) || letter == '.')))
        {
            using RegistryKey? own = user.OpenSubKey(parent);
            using RegistryKey? other = machine.OpenSubKey(parent);
            if (own is null || other is null)
            {
                continue;
            }

            foreach (string child in other.GetSubKeyNames().Except(own.GetSubKeyNames(), StringComparer.OrdinalIgnoreCase))
            {
                if (child.All(char.IsAsciiLetterOrDigit) && InheritsEntries(other, child))
                {
                    return (parent, child);
                }
            }
        }

        return null;
    }

    private static bool InheritsEntries(RegistryKey parent, string child)
    {
        try
        {
            using RegistryKey? key = parent.OpenSubKey(child, RegistryRights.ReadPermissions);
            return key is not null && key.GetAccessControl(AccessControlSections.Access)
                .GetAccessRules(includeExplicit: false, includeInherited: true, typeof(SecurityIdentifier)).Count > 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The names and values in a window. aclui puts a direction mark in front of a path, which is left out.</summary>
    private static string[] TextsOf(nint window)
    {
        try
        {
            using var automation = new UIA3Automation();
            return automation.FromHandle(window).FindAllDescendants()
                .SelectMany(element => new[] { SafeName(element), SafeValue(element) })
                .Select(text => text.Trim('\u202A', '\u202C'))
                .Where(text => text.Length > 0)
                .ToArray();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TimeoutException)
        {
            // The window builds its list after it appears.
            return [];
        }
    }
}
