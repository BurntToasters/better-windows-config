using System.Runtime.InteropServices;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Dialogs;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Bwc.E2E.Editing;

/// <summary>
/// Modify on a String and an Expandable String whose data holds an embedded NUL. The editor shows the text up to the NUL,
/// so OK with no edit must leave the stored bytes as they were. The bytes are read raw with RegGetValue, because the
/// managed string read stops at the NUL and would hide a truncated write.
/// </summary>
[TestClass]
public sealed class ValueNulTests
{
    private const string StringName = "NulString";
    private const string ExpandName = "NulExpand";
    private const string StringText = "Keep\0Hidden";
    private const string ExpandText = "Path\0Tail";
    private const string PrimaryId = "DialogPrimary";
    private const uint RegSz = 1;
    private const uint RegExpandSz = 2;

    // RRF_RT_ANY (any type) with RRF_NOEXPAND, so REG_EXPAND_SZ comes back unexpanded and unchanged.
    private const uint RrfAnyNoExpand = 0x1000FFFF;
    private const int ErrorSuccess = 0;

    // HKEY_CURRENT_USER as a predefined key handle.
    private static readonly nint HkeyCurrentUser = unchecked((int)0x80000001);

    [ClassInitialize]
    public static void ClassInitialize(TestContext testContext)
    {
        _ = testContext;
        ControlTestSupport.PrepareDpi();
    }

#pragma warning disable SYSLIB1054 // A single advapi32 call; LibraryImport plumbing is not needed.
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegGetValueW")]
    private static extern int RegGetValue(
        nint key,
        string subKey,
        string value,
        uint flags,
        out uint type,
        byte[] data,
        ref uint dataLength);
#pragma warning restore SYSLIB1054

    [TestMethod]
    [TestCategory("Editing")]
    [TestCategory("Mutating")]
    public void Editing_ModifyWithoutChangeKeepsEmbeddedNulBytes()
    {
        int checkStart = E2EResults.CheckCount;
        var config = GuiGate.Config;
        E2EGuards.RequireMutatingFlavor(config);
        try
        {
            config.EnsureExecutablesExist();
        }
        catch (Exception ex)
        {
            E2EResults.Record("valuenul.publish", false, ex.Message);
            Assert.Fail(ex.Message);
            return;
        }

        var sandbox = new SandboxRegistry(config);
        try
        {
            sandbox.Cleanup();
            sandbox.SetString(string.Empty, StringName, StringText);
            sandbox.SetValueOfKind(string.Empty, ExpandName, ExpandText, RegistryValueKind.ExpandString);

            byte[] stringBytes = Terminated(StringText);
            byte[] expandBytes = Terminated(ExpandText);
            bool seeded = HoldsExactly(sandbox, StringName, RegSz, stringBytes) &&
                HoldsExactly(sandbox, ExpandName, RegExpandSz, expandBytes);
            E2EResults.Record(
                "valuenul.seeded",
                seeded,
                $"the seeded REG_SZ and REG_EXPAND_SZ hold the expected bytes={seeded}.");

            string dataRoot = ClassicDialogTests.FreshDataRoot(config, "valuenul");
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
                ["BWC_E2E_SANDBOX_ROOT"] = sandbox.RunRootDisplayPath,
            };

            using var session = new AppSession(config, config.RegeditExePath, environment: environment);
            using var driver = new EditingDriver(session);

            bool navigated = ControlTestSupport.NavigateToSandboxKey(session, config);
            E2EResults.Record(
                "valuenul.navigate",
                navigated,
                $"navigated to '{sandbox.RunRootDisplayPath}'={navigated}.");
            E2EGuards.RequireSandboxNavigation(session, sandbox, navigated, "valuenul.sandbox.navigate");

            bool rows = ControlTestSupport.WaitUntil(
                () => ClassicDialogTests.RowExists(session, StringName) && ClassicDialogTests.RowExists(session, ExpandName),
                TimeSpan.FromSeconds(15));
            E2EResults.Record(
                "valuenul.rows",
                rows,
                $"list rows=[{string.Join(",", ControlTestSupport.ListRowNames(session))}].");

            CheckModifyKeepsBytes(session, driver, sandbox, StringName, RegSz, stringBytes, "valuenul.string");
            CheckModifyKeepsBytes(session, driver, sandbox, ExpandName, RegExpandSz, expandBytes, "valuenul.expand");

            FailIfNeeded(checkStart);
        }
        finally
        {
            ControlTestSupport.CleanupRegistry(config);
        }
    }

    /// <summary>
    /// Opens Modify on one value, presses OK with the text unchanged, and compares the stored type and bytes with the
    /// seeded ones. A write made after the dialog closed is read after a short settle.
    /// </summary>
    private static void CheckModifyKeepsBytes(
        AppSession session,
        EditingDriver driver,
        SandboxRegistry sandbox,
        string name,
        uint type,
        byte[] expected,
        string checkId)
    {
        AutomationElement? row = ClassicDialogTests.OpenValueRow(session, sandbox, name, checkId);
        bool opened = row is not null && ClassicDialogTests.OpenEditor(session, driver, row, checkId + ".open");
        if (!opened)
        {
            E2EResults.Record(checkId + ".ok", false, "Modify did not open the editor, so OK was not pressed.");
            return;
        }

        bool invoked = driver.Invoke(PrimaryId);
        bool closed = driver.WaitForNoDialog();
        Thread.Sleep(1000);

        (uint actualType, byte[]? actual) = ReadRaw(sandbox.RunRootPath, name);
        bool same = actualType == type && actual is not null && actual.AsSpan().SequenceEqual(expected);
        E2EResults.Record(
            checkId + ".bytes",
            invoked && closed && same,
            $"OK invoked={invoked}, dialog closed={closed}, type={actualType} (expected {type}), " +
            $"stored={Convert.ToHexString(actual ?? Array.Empty<byte>())}, " +
            $"expected={Convert.ToHexString(expected)}.");
    }

    /// <summary>UTF-16LE of the text with one terminating NUL, the form REG_SZ and REG_EXPAND_SZ are stored in.</summary>
    private static byte[] Terminated(string text)
    {
        byte[] body = Encoding.Unicode.GetBytes(text);
        byte[] result = new byte[body.Length + 2];
        body.CopyTo(result, 0);
        return result;
    }

    private static bool HoldsExactly(SandboxRegistry sandbox, string name, uint type, byte[] expected)
    {
        (uint actualType, byte[]? actual) = ReadRaw(sandbox.RunRootPath, name);
        return actualType == type && actual is not null && actual.AsSpan().SequenceEqual(expected);
    }

    /// <summary>The stored type and bytes of one value, or a zero type and null when it cannot be read.</summary>
    private static (uint Type, byte[]? Data) ReadRaw(string subKey, string name)
    {
        var buffer = new byte[4096];
        uint length = (uint)buffer.Length;
        int status = RegGetValue(HkeyCurrentUser, subKey, name, RrfAnyNoExpand, out uint type, buffer, ref length);
        if (status != ErrorSuccess)
        {
            return (0, null);
        }

        return (type, buffer.AsSpan(0, (int)length).ToArray());
    }

    private static void FailIfNeeded(int checkStart)
    {
        var failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(
            0,
            failures.Count,
            $"Embedded NUL checks failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
