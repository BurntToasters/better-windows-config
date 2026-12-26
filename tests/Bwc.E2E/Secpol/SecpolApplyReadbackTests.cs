#if BWC_E2E
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.Refresh;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;
using Bwc.SecurityPolicy.BasicAudit;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Checks no-write reporting and post-write readback outcomes through sandbox-backed providers.</summary>
[TestClass]
public sealed class SecpolApplyReadbackTests
{
    private const string AccountSandboxRootEnvironmentVariable = "BWC_E2E_SECPOL_ACCOUNT_SANDBOX_ROOT";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_SharingViolationKeepsDraftAndRetryable()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-sharing-lock-readback");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedAccountTemplate(sandbox, templatePath);
        byte[] originalTemplate = File.ReadAllBytes(templatePath);

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
            [AccountSandboxRootEnvironmentVariable] = gpoRoot,
            ["BWC_E2E_SECPOL_FIXTURE_PATH"] = string.Empty,
        };

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
        {
            bool sheetOpened = run.OpenPasswordPolicy()
                && run.WaitForRowsContaining("Minimum password length", TimeSpan.FromSeconds(8))
                && run.SelectPolicyRow("Minimum password length")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyIntegerValue", TimeSpan.FromSeconds(8));
            bool draftStaged = sheetOpened && run.SetDialogValue("SecpolPropertyIntegerValue", "12");

            bool lockOpened = false;
            bool noWriteReported = false;
            bool draftRetained = false;
            bool bytesUnchanged = false;
            bool nativeErrorPreserved = false;
            string lockedStatus = string.Empty;
            try
            {
                using (var sharingLock = new FileStream(
                    templatePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read))
                {
                    lockOpened = true;
                    byte[] beforeApplyBytes = File.ReadAllBytes(templatePath);
                    bool applyClicked = draftStaged && run.ClickDialogButton("SecpolPropertiesApply");
                    bool statusReady = applyClicked && run.WaitForDialogStatus("Nothing was saved", TimeSpan.FromSeconds(10));
                    lockedStatus = run.DialogStatus;
                    noWriteReported = statusReady &&
                        lockedStatus.Contains("were not read again", StringComparison.OrdinalIgnoreCase);
                    nativeErrorPreserved = lockedStatus.Contains("(error 32)", StringComparison.Ordinal);
                    draftRetained = run.DialogValue("SecpolPropertyIntegerValue") == "12" &&
                        run.DialogButtonEnabled("SecpolPropertiesApply");
                    bytesUnchanged = beforeApplyBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath)) &&
                        originalTemplate.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
                }

                E2EResults.Record(
                    "secpol.account.sharing-lock-no-write-feedback-retains-draft",
                    sheetOpened && draftStaged && lockOpened && noWriteReported && nativeErrorPreserved && draftRetained && bytesUnchanged,
                    $"Sheet opened={sheetOpened}; draft staged={draftStaged}; lock opened={lockOpened}; status='{lockedStatus}'; native Win32 32 preserved={nativeErrorPreserved}; draft/Apply retained={draftRetained}; exact GptTmpl.inf bytes unchanged={bytesUnchanged}.");

                bool retryApplied = draftRetained && run.ClickDialogButton("SecpolPropertiesApply") &&
                    run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10));
                var persisted = new SecurityTemplateStore(sandbox).Read()
                    .Get(SecurityTemplateSettingKey.SystemAccess("MinimumPasswordLength"));
                bool retryReadback = retryApplied &&
                    persisted.ReadStatus == SecurityTemplateReadStatus.Read && persisted.OverridePresent &&
                    persisted.Value is SecurityTemplateIntegerValue { Value: 12 } &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "12";
                E2EResults.Record(
                    "secpol.account.sharing-lock-release-retry-persists-and-refreshes",
                    retryReadback,
                    $"Retry applied={retryApplied}; independent template read status={persisted.ReadStatus}; override={persisted.OverridePresent}; persisted={Describe(persisted.Value)}; UI configured='{run.DialogValue("SecpolPropertyConfiguredValue")}'.");
            }
            finally
            {
                if (run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromMilliseconds(150)))
                {
                    _ = run.ClickDialogButton("SecpolPropertiesCancel");
                    _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
                }
            }
        }

        AssertNoFailuresSince(checkStart, "Account Policy sharing-lock failure and retry behavior was incorrect.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_RolledBackSaveKeepsDraftAndSaysSo()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-rolled-back-save");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedAccountTemplate(sandbox, templatePath);
        var store = new SecurityTemplateStore(sandbox);

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: AccountSandboxEnvironment(dataRoot, gpoRoot)))
        {
            // The first save creates gpt.ini. It is the second file of a save, so a lock on it makes the save take the
            // template back that it has already written.
            bool firstSaved = OpenPasswordSheet(run, "Minimum password length", "SecpolPropertyIntegerValue")
                && run.SetDialogValue("SecpolPropertyIntegerValue", "9")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && HasTemplateInteger(store, "MinimumPasswordLength", 9);
            byte[] saved = File.ReadAllBytes(templatePath);
            bool said = false;
            bool draftKept = false;
            string status = string.Empty;
            using (File.Open(GpoFileNames.GptIniPath(gpoRoot), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                said = firstSaved
                    && run.SetDialogValue("SecpolPropertyIntegerValue", "12")
                    && run.ClickDialogButton("SecpolPropertiesApply")
                    && run.WaitForDialogStatus("old values were restored", TimeSpan.FromSeconds(10));
                status = run.DialogStatus;
                draftKept = said && run.DialogButtonEnabled("SecpolPropertiesApply")
                    && run.DialogControlEnabled("SecpolPropertyIntegerValue")
                    && run.DialogValue("SecpolPropertyIntegerValue") == "12"
                    && run.DialogValue("SecpolPropertyConfiguredValue") == "9";
            }

            bool restored = saved.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
            E2EResults.Record(
                "secpol.account.rolled-back-save-keeps-draft",
                said && draftKept && restored && !status.Contains("was written", StringComparison.OrdinalIgnoreCase),
                $"First save={firstSaved}; status='{status}'; draft and Apply kept={draftKept}; template bytes are the old ones={restored}.");

            bool retried = draftKept && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && HasTemplateInteger(store, "MinimumPasswordLength", 12);
            E2EResults.Record(
                "secpol.account.rolled-back-save-can-be-tried-again",
                retried,
                $"The kept draft was saved after gpt.ini was free again: {retried}; status='{run.DialogStatus}'.");
            CancelSheet(run);
        }

        AssertNoFailuresSince(checkStart, "A save that was rolled back lost the draft or did not say so.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_RefusedValueNamesTheOtherSetting()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-refused-value");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedAccountTemplate(sandbox, templatePath);
        byte[] before = File.ReadAllBytes(templatePath);

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: AccountSandboxEnvironment(dataRoot, gpoRoot)))
        {
            // The maximum password age is 42 days, and the minimum must be less than that.
            bool opened = OpenPasswordSheet(run, "Minimum password age", "SecpolPropertyDurationSeconds");
            string limits = run.DialogValue("SecpolPropertyConstraint");
            E2EResults.Record(
                "secpol.account.age-is-shown-in-days",
                opened && limits.Contains("0 days", StringComparison.Ordinal) && limits.Contains("998 days", StringComparison.Ordinal) &&
                    run.DialogValue("SecpolPropertyDurationSeconds") == "0",
                $"Opened={opened}; limits='{limits}'; edited value='{run.DialogValue("SecpolPropertyDurationSeconds")}'.");

            bool answered = opened && run.SetDialogValue("SecpolPropertyDurationSeconds", "42")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && ControlTestSupport.WaitUntil(() => run.DialogStatus.Length > 0, TimeSpan.FromSeconds(10));
            string status = run.DialogStatus;
            bool refused = answered && status.Contains("Minimum password age", StringComparison.Ordinal) &&
                status.Contains("Maximum password age", StringComparison.Ordinal) &&
                !status.Contains("ConstraintViolation", StringComparison.Ordinal) &&
                before.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
            E2EResults.Record(
                "secpol.account.refused-value-names-both-settings",
                refused,
                $"Answered={answered}; status='{status}'; template unchanged={before.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath))}.");

            bool corrected = refused && run.DialogButtonEnabled("SecpolPropertiesApply")
                && run.DialogValue("SecpolPropertyDurationSeconds") == "42"
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "1")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "1 day"
                && HasTemplateInteger(new SecurityTemplateStore(sandbox), "MinimumPasswordAge", 1);
            E2EResults.Record(
                "secpol.account.refused-value-can-be-corrected",
                corrected,
                $"The kept draft was corrected to one day and saved: {corrected}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}'.");
            CancelSheet(run);
        }

        AssertNoFailuresSince(checkStart, "A refused account policy value did not name the other setting.");
    }

    private static bool OpenPasswordSheet(SecpolRun run, string row, string editor) =>
        run.OpenPasswordPolicy()
        && run.WaitForRowsContaining(row, TimeSpan.FromSeconds(8))
        && run.SelectPolicyRow(row)
        && run.ClickProperties()
        && run.WaitForDialog(editor, TimeSpan.FromSeconds(8));

    private static void CancelSheet(SecpolRun run)
    {
        if (run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromMilliseconds(150)))
        {
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
        }
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_ZeroDurationsToggleFiniteAndBack()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-zero-durations");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedZeroDurationAccountTemplate(sandbox, templatePath);
        var store = new SecurityTemplateStore(sandbox);
        const string lockoutIndefinite = "Until an administrator unlocks the account";

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: AccountSandboxEnvironment(dataRoot, gpoRoot)))
        {
            bool passwordPage = run.OpenPasswordPolicy()
                && run.WaitForRowsContaining("Maximum password age", TimeSpan.FromSeconds(8));
            bool maximumInitial = passwordPage
                && run.ListCellValue("Maximum password age", 1) == "Forever"
                && run.SelectPolicyRow("Maximum password age")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyForever", TimeSpan.FromSeconds(8))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "Forever"
                && run.DialogToggleValue("SecpolPropertyForever")
                && run.DialogControlEnabled("SecpolPropertyForever")
                && run.DialogControlDisabled("SecpolPropertyDurationSeconds");
            bool maximumFinite = maximumInitial
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: false)
                && run.DialogControlEnabled("SecpolPropertyDurationSeconds")
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "999")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertyForever", TimeSpan.FromSeconds(3))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "999 days";
            bool maximumFinitePersisted = maximumFinite && HasTemplateInteger(store, "MaximumPasswordAge", 999);
            bool maximumZeroWritten = maximumFinite
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && ControlTestSupport.WaitUntil(
                    () => HasTemplateForever(store, "MaximumPasswordAge"),
                    TimeSpan.FromSeconds(10));
            bool maximumZero = maximumZeroWritten
                && ControlTestSupport.WaitUntil(
                    () => run.DialogValue("SecpolPropertyConfiguredValue") == "Forever",
                    TimeSpan.FromSeconds(5))
                && run.DialogStatus.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            bool maximumZeroPersisted = maximumZero && HasTemplateForever(store, "MaximumPasswordAge");
            E2EResults.Record(
                "secpol.account.zero-duration.maximum-age-toggle",
                maximumInitial && maximumFinitePersisted && maximumZeroPersisted,
                $"Initial indefinite={maximumInitial}; finite 999 days applied={maximumFinite}, persisted={maximumFinitePersisted}; never applied={maximumZero}, persisted as -1={maximumZeroPersisted}.");
            bool maximumClosed = maximumZero
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesCancel", TimeSpan.FromSeconds(3))
                && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));

            bool minimumEditor = maximumClosed
                && run.WaitForRowsContaining("Minimum password age", TimeSpan.FromSeconds(8))
                && run.ListCellValue("Minimum password age", 1) == "0 days"
                && run.SelectPolicyRow("Minimum password age")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyForever", TimeSpan.FromSeconds(8))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "0 days"
                && !run.DialogToggleValue("SecpolPropertyForever")
                && run.DialogControlDisabled("SecpolPropertyForever")
                && run.DialogControlEnabled("SecpolPropertyDurationSeconds");
            bool minimumFinite = minimumEditor
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "998")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesCancel", TimeSpan.FromSeconds(3))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "998 days";
            bool minimumPersisted = minimumFinite && HasTemplateInteger(store, "MinimumPasswordAge", 998);
            E2EResults.Record(
                "secpol.account.zero-duration.minimum-age-no-indefinite",
                minimumEditor && minimumPersisted,
                $"Zero is finite='{minimumEditor}', Forever disabled={minimumEditor}; finite 998 days persisted={minimumPersisted}.");
            bool minimumClosed = run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));

            bool lockoutPage = minimumClosed
                && run.OpenLockoutPolicy()
                && run.WaitForRowsContaining("Account lockout duration", TimeSpan.FromSeconds(8));
            bool lockoutInitial = lockoutPage
                && run.ListCellValue("Account lockout duration", 1) == lockoutIndefinite
                && run.SelectPolicyRow("Account lockout duration")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyForever", TimeSpan.FromSeconds(8))
                && run.DialogValue("SecpolPropertyConfiguredValue") == lockoutIndefinite
                && run.DialogValue("SecpolPropertyForever") == lockoutIndefinite
                && run.DialogToggleValue("SecpolPropertyForever")
                && run.DialogControlEnabled("SecpolPropertyForever")
                && run.DialogControlDisabled("SecpolPropertyDurationSeconds");
            bool lockoutFinite = lockoutInitial
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: false)
                && run.DialogControlEnabled("SecpolPropertyDurationSeconds")
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "30")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertyForever", TimeSpan.FromSeconds(3))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "30 minutes";
            bool lockoutFinitePersisted = lockoutFinite && HasTemplateInteger(store, "LockoutDuration", 30);
            bool lockoutZeroWritten = lockoutFinite
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && ControlTestSupport.WaitUntil(
                    () => HasTemplateForever(store, "LockoutDuration"),
                    TimeSpan.FromSeconds(10));
            bool lockoutZero = lockoutZeroWritten
                && ControlTestSupport.WaitUntil(
                    () => run.DialogValue("SecpolPropertyConfiguredValue") == lockoutIndefinite,
                    TimeSpan.FromSeconds(5))
                && run.DialogStatus.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            bool lockoutZeroPersisted = lockoutZero && HasTemplateForever(store, "LockoutDuration");
            E2EResults.Record(
                "secpol.account.zero-duration.lockout-toggle",
                lockoutInitial && lockoutFinitePersisted && lockoutZeroPersisted,
                $"Initial indefinite='{lockoutIndefinite}'={lockoutInitial}; finite 30 minutes persisted={lockoutFinitePersisted}; never persisted as -1={lockoutZeroPersisted}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
        }

        string templateText = ReadTemplateText(templatePath);
        bool unchangedSiblings = HasExactInfAssignment(templateText, "MaximumPasswordAge", "-1")
            && HasExactInfAssignment(templateText, "MinimumPasswordAge", "998")
            && HasExactInfAssignment(templateText, "LockoutDuration", "-1")
            && HasExactInfAssignment(templateText, "MinimumPasswordLength", "8")
            && HasExactInfAssignment(templateText, "PasswordHistorySize", "12")
            && HasExactInfAssignment(templateText, "LockoutBadCount", "5")
            && HasExactInfAssignment(templateText, "ResetLockoutCount", "10");
        E2EResults.Record(
            "secpol.account.zero-duration.persisted-native-units",
            unchangedSiblings,
            "MaximumPasswordAge and LockoutDuration are -1 for never, MinimumPasswordAge remains finite days, and sibling settings are intact.");
        AssertNoFailuresSince(checkStart, "Account duration zero/finite transitions were incorrect.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_ForeverSentinelReadsIndefiniteAndToggles()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-forever-sentinel");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedForeverSentinelAccountTemplate(sandbox, templatePath);
        var store = new SecurityTemplateStore(sandbox);
        const string lockoutIndefinite = "Until an administrator unlocks the account";

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: AccountSandboxEnvironment(dataRoot, gpoRoot)))
        {
            bool passwordPage = run.OpenPasswordPolicy()
                && run.WaitForRowsContaining("Maximum password age", TimeSpan.FromSeconds(8));
            bool maximumInitial = passwordPage
                && HasTemplateForever(store, "MaximumPasswordAge")
                && run.ListCellValue("Maximum password age", 1) == "Forever"
                && run.SelectPolicyRow("Maximum password age")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyForever", TimeSpan.FromSeconds(8))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "Forever"
                && run.DialogToggleValue("SecpolPropertyForever")
                && run.DialogControlEnabled("SecpolPropertyForever")
                && run.DialogControlDisabled("SecpolPropertyDurationSeconds");
            bool maximumFinite = maximumInitial
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: false)
                && run.DialogControlEnabled("SecpolPropertyDurationSeconds")
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "999")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertyForever", TimeSpan.FromSeconds(3))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "999 days";
            bool maximumFinitePersisted = maximumFinite && HasTemplateInteger(store, "MaximumPasswordAge", 999);
            bool maximumNeverWritten = maximumFinite
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && ControlTestSupport.WaitUntil(
                    () => HasTemplateForever(store, "MaximumPasswordAge"),
                    TimeSpan.FromSeconds(10));
            bool maximumNever = maximumNeverWritten
                && ControlTestSupport.WaitUntil(
                    () => run.DialogValue("SecpolPropertyConfiguredValue") == "Forever",
                    TimeSpan.FromSeconds(5))
                && run.DialogStatus.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.account.forever-sentinel.maximum-age-toggle",
                maximumInitial && maximumFinitePersisted && maximumNever,
                $"Seeded -1 read indefinite={maximumInitial}; finite 999 days applied={maximumFinite}, persisted={maximumFinitePersisted}; never applied={maximumNever}, persisted as -1={HasTemplateForever(store, "MaximumPasswordAge")}.");
            bool maximumClosed = maximumNever
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertiesCancel", TimeSpan.FromSeconds(3))
                && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));

            bool lockoutPage = maximumClosed
                && run.OpenLockoutPolicy()
                && run.WaitForRowsContaining("Account lockout duration", TimeSpan.FromSeconds(8));
            bool lockoutInitial = lockoutPage
                && HasTemplateForever(store, "LockoutDuration")
                && run.ListCellValue("Account lockout duration", 1) == lockoutIndefinite
                && run.SelectPolicyRow("Account lockout duration")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyForever", TimeSpan.FromSeconds(8))
                && run.DialogValue("SecpolPropertyConfiguredValue") == lockoutIndefinite
                && run.DialogToggleValue("SecpolPropertyForever")
                && run.DialogControlEnabled("SecpolPropertyForever")
                && run.DialogControlDisabled("SecpolPropertyDurationSeconds");
            bool lockoutFinite = lockoutInitial
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: false)
                && run.DialogControlEnabled("SecpolPropertyDurationSeconds")
                && run.SetDialogValue("SecpolPropertyDurationSeconds", "30")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10))
                && run.WaitForDialogControlVisibleAndEnabled("SecpolPropertyForever", TimeSpan.FromSeconds(3))
                && run.DialogValue("SecpolPropertyConfiguredValue") == "30 minutes";
            bool lockoutFinitePersisted = lockoutFinite && HasTemplateInteger(store, "LockoutDuration", 30);
            bool lockoutNeverWritten = lockoutFinite
                && run.SetDialogToggle("SecpolPropertyForever", isChecked: true)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && ControlTestSupport.WaitUntil(
                    () => HasTemplateForever(store, "LockoutDuration"),
                    TimeSpan.FromSeconds(10));
            bool lockoutNever = lockoutNeverWritten
                && ControlTestSupport.WaitUntil(
                    () => run.DialogValue("SecpolPropertyConfiguredValue") == lockoutIndefinite,
                    TimeSpan.FromSeconds(5))
                && run.DialogStatus.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.account.forever-sentinel.lockout-toggle",
                lockoutInitial && lockoutFinitePersisted && lockoutNever,
                $"Seeded -1 read as '{lockoutIndefinite}'={lockoutInitial}; finite 30 minutes persisted={lockoutFinitePersisted}; never applied={lockoutNever}, persisted as -1={HasTemplateForever(store, "LockoutDuration")}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
            _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
        }

        string templateText = ReadTemplateText(templatePath);
        bool unchangedSiblings = HasExactInfAssignment(templateText, "MaximumPasswordAge", "-1")
            && HasExactInfAssignment(templateText, "LockoutDuration", "-1")
            && HasExactInfAssignment(templateText, "MinimumPasswordAge", "0")
            && HasExactInfAssignment(templateText, "MinimumPasswordLength", "8")
            && HasExactInfAssignment(templateText, "PasswordHistorySize", "12")
            && HasExactInfAssignment(templateText, "LockoutBadCount", "5")
            && HasExactInfAssignment(templateText, "ResetLockoutCount", "10");
        E2EResults.Record(
            "secpol.account.forever-sentinel.persisted-native-units",
            unchangedSiblings,
            "MaximumPasswordAge and LockoutDuration end as -1 for never, and sibling settings are intact.");
        AssertNoFailuresSince(checkStart, "Account forever-sentinel transitions were incorrect.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolAccount_MalformedMaximumAgeDaysIsolatesEntry()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-malformed-maximum-age");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedMalformedMaximumAgeTemplate(sandbox, templatePath);

        var provider = new AccountPolicyProvider(SecurityPolicyFamily.AccountPassword, sandbox);
        SecurityPolicyFamilySnapshot snapshot = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.AccountPassword),
            CancellationToken.None);
        SecurityPolicyEntryReadOutcome malformed = snapshot.Entries.Single(entry => entry.EntryId == "password.maximum-age");
        SecurityPolicyEntryReadOutcome sibling = snapshot.Entries.Single(entry => entry.EntryId == "password.minimum-length");
        bool isolatedEntry = malformed.Status == SecurityPolicyEntryReadStatus.Failed
            && malformed.Error?.NativeErrorCode?.Code == "UnexpectedValue"
            && malformed.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Unknown
            && malformed.Entry.Configured.Value is null
            && sibling.Status == SecurityPolicyEntryReadStatus.Read
            && sibling.Entry?.Configured.Value is SecurityPolicyIntegerValue { Value: 8 };
        E2EResults.Record(
            "secpol.account.malformed-maximum-age.provider-isolation",
            isolatedEntry,
            $"Maximum age status={malformed.Status}, code='{malformed.Error?.NativeErrorCode?.Code ?? "none"}', configured={malformed.Entry?.Configured.Status}; sibling status={sibling.Status}, configured={sibling.Entry?.Configured.Value?.GetType().Name ?? "none"}; family entries={snapshot.Entries.Length}.");

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: AccountSandboxEnvironment(dataRoot, gpoRoot)))
        {
            bool pageOpened = run.OpenPasswordPolicy()
                && run.WaitForRowsContaining("Maximum password age", TimeSpan.FromSeconds(8));
            string maximumConfigured = run.ListCellValue("Maximum password age", 1);
            string maximumStatus = run.ListCellValue("Maximum password age", 3);
            string siblingConfigured = run.ListCellValue("Minimum password length", 1);
            string siblingStatus = run.ListCellValue("Minimum password length", 3);
            bool uiIsolated = pageOpened
                && maximumConfigured == "Unknown"
                && maximumStatus.Contains("UnexpectedValue", StringComparison.Ordinal)
                && maximumConfigured != "Forever"
                && siblingConfigured == "8"
                && siblingStatus == "Read";
            E2EResults.Record(
                "secpol.account.malformed-maximum-age.ui-isolation",
                uiIsolated,
                $"Page opened={pageOpened}; maximum configured='{maximumConfigured}', status='{maximumStatus}'; sibling configured='{siblingConfigured}', status='{siblingStatus}'.");
        }

        AssertNoFailuresSince(checkStart, "A malformed maximum password age days value hid valid account entries.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_FirstDefinitionBooleansRequireExplicitChoice()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SecpolSamPasswordFlagRead nativeFlags = SecpolSamPasswordFlagOracle.Read();
        bool knownBuildNativeFlagTrue = nativeFlags.WindowsBuild != 26200 ||
            nativeFlags.Unsupported ||
            nativeFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
            (nativeFlags.Available && nativeFlags.AllowAdministratorLockout == true ||
                nativeFlags.AccessDenied && nativeFlags.AllowAdministratorLockout is null);
        E2EResults.Record(
            "secpol.account.lockout.sam-bit8-true-or-typed-denial-on-26200-host",
            knownBuildNativeFlagTrue,
            $"Windows build={nativeFlags.WindowsBuild?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}, UBR={nativeFlags.WindowsUbr?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}, capability={nativeFlags.AllowAdministratorLockoutSupport}, SAM available={nativeFlags.Available}, denied={nativeFlags.AccessDenied}, independently queried bit 0x8={nativeFlags.AllowAdministratorLockout?.ToString() ?? "unavailable"}.");
        string complexityExpectedEffective = nativeFlags.Available && nativeFlags.PasswordComplexity.HasValue
            ? nativeFlags.PasswordComplexity.Value ? "True" : "False"
            : "Unknown";
        string reversibleExpectedEffective = nativeFlags.Available && nativeFlags.ReversibleEncryption.HasValue
            ? nativeFlags.ReversibleEncryption.Value ? "True" : "False"
            : "Unknown";
        string administratorLockoutExpectedEffective =
            nativeFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
            nativeFlags.Available && nativeFlags.AllowAdministratorLockout.HasValue
                ? nativeFlags.AllowAdministratorLockout.Value ? "True" : "False"
                : "Unknown";
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-first-definition-booleans");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedFirstDefinitionAccountTemplate(sandbox, templatePath);
        byte[] originalBytes = File.ReadAllBytes(templatePath);
        var environment = AccountSandboxEnvironment(dataRoot, gpoRoot);
        var store = new SecurityTemplateStore(sandbox);
        string[] missingSettingKeys =
        [
            "system-access:PasswordComplexity",
            "system-access:ClearTextPassword",
            "registry-values:MACHINE\\System\\CurrentControlSet\\Control\\SAM\\RelaxMinimumPasswordLengthLimits",
            "registry-values:MACHINE\\System\\CurrentControlSet\\Control\\SAM\\MinimumPasswordLengthAudit",
            "system-access:AllowAdministratorLockout",
        ];
        SecurityTemplateSnapshot initialTemplate = store.Read();
        bool missingRowsRead = missingSettingKeys.All(key =>
        {
            SecurityTemplateEntry entry = initialTemplate.Get(key);
            return entry.ReadStatus == SecurityTemplateReadStatus.Read && !entry.OverridePresent && entry.Value is null;
        });
        E2EResults.Record(
            "secpol.account.first-definition.supported-missing-settings-are-readable",
            missingRowsRead,
            $"All five mapped settings read successfully as absent; template exists={initialTemplate.TemplateExists}, revision='{initialTemplate.Revision}'.");

        if (nativeFlags.Unsupported)
        {
            bool unsupportedStateVisible;
            bool cancelNoWrite;
            string unsupportedConfigured = string.Empty;
            string unsupportedEffective = string.Empty;
            string unsupportedStatus = string.Empty;
            using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
            {
                bool opened = run.OpenPasswordPolicy() &&
                    run.WaitForRowsContaining("Password must meet complexity requirements", TimeSpan.FromSeconds(8)) &&
                    run.SelectPolicyRow("Password must meet complexity requirements") &&
                    run.ClickProperties() && run.WaitForDialog("SecpolPropertyEffectiveValue", TimeSpan.FromSeconds(8));
                unsupportedConfigured = run.DialogValue("SecpolPropertyConfiguredValue");
                unsupportedEffective = run.DialogValue("SecpolPropertyEffectiveValue");
                unsupportedStatus = run.DialogStatus;
                unsupportedStateVisible = opened &&
                    unsupportedConfigured == "No local GPO override" &&
                    (ContainsUnavailable(unsupportedEffective) || ContainsAccessDenial(unsupportedEffective, unsupportedStatus)) &&
                    !string.Equals(unsupportedEffective, "True", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(unsupportedEffective, "False", StringComparison.OrdinalIgnoreCase) &&
                    run.DialogControlDisabled("SecpolPropertiesApply");
                cancelNoWrite = opened && run.ClickDialogButton("SecpolPropertiesCancel") &&
                    run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                    originalBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
            }

            E2EResults.Note(
                "secpol.account.first-definition.unsupported-role-no-native-parity",
                $"The independent role guard stopped before NetUserModalsGet/SAM at '{nativeFlags.Operation}' (role={nativeFlags.MachineRole?.ToString(CultureInfo.InvariantCulture) ?? "undetermined"}, failure='{nativeFlags.Failure ?? string.Empty}'); Boolean parity and account edits were not attempted.");
            E2EResults.Record(
                "secpol.account.first-definition.unsupported-role-preserves-unavailable-state",
                unsupportedStateVisible && cancelNoWrite,
                $"Configured='{unsupportedConfigured}'; Effective='{unsupportedEffective}'; status='{unsupportedStatus}'; Properties Apply disabled={unsupportedStateVisible}; exact template bytes unchanged after Cancel={cancelNoWrite}.");
            AssertNoFailuresSince(checkStart, "Unsupported machine role was represented as an account Boolean or allowed an edit.");
            return;
        }

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
        {
            bool passwordPage = run.OpenPasswordPolicy() &&
                run.WaitForRowsContaining("Password must meet complexity requirements", TimeSpan.FromSeconds(8));
            bool reversibleDenied = false;
            SecurityTemplateEntry complexity = store.Read().Get(SecurityTemplateSettingKey.SystemAccess("PasswordComplexity"));
            bool sameValueChoiceApplied = false;
            bool sameValueIsConfigured = false;
            bool complexityFalse = false;
            bool removed = false;
            SecurityTemplateEntry removedComplexity = store.Read().Get(SecurityTemplateSettingKey.SystemAccess("PasswordComplexity"));
            string removedConfiguredText = string.Empty;
            string removedEffectiveText = string.Empty;
            bool removedIsAbsent = false;

            if (nativeFlags.Available)
            {
            string complexityChoice = nativeFlags.PasswordComplexity!.Value ? "True" : "False";
            string complexityInfValue = nativeFlags.PasswordComplexity.Value ? "1" : "0";
            bool complexityOpened = passwordPage && OpenBooleanProperties(run, "Password must meet complexity requirements");
            bool firstChoiceVisible = complexityOpened && run.DialogControlVisible("SecpolPropertyBooleanChoice");
            bool firstChoiceEnabled = complexityOpened && run.DialogControlEnabled("SecpolPropertyBooleanChoice");
            bool freshRemoveVisible = complexityOpened && run.DialogControlVisible("SecpolPropertyRemoveOverride");
            bool freshRemoveDisabled = complexityOpened && run.DialogControlDisabled("SecpolPropertyRemoveOverride");
            bool complexityUnselected = complexityOpened &&
                run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                run.DialogValue("SecpolPropertyEffectiveValue") == complexityExpectedEffective &&
                run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0 &&
                run.DialogControlDisabled("SecpolPropertiesApply") &&
                firstChoiceVisible && firstChoiceEnabled && freshRemoveVisible && freshRemoveDisabled;
            string complexityConfigured = run.DialogValue("SecpolPropertyConfiguredValue");
            string complexityEffective = run.DialogValue("SecpolPropertyEffectiveValue");
            bool applyInitiallyDisabled = complexityOpened && run.DialogControlDisabled("SecpolPropertiesApply");
            bool cancelNoWrite = complexityOpened && run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                originalBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
            E2EResults.Record(
                "secpol.account.first-definition.boolean-unselected-cancel-no-write",
                complexityUnselected && cancelNoWrite,
                $"Page={passwordPage}; editor opened={complexityOpened}; choice visible/enabled={firstChoiceVisible}/{firstChoiceEnabled}; Remove visible/disabled={freshRemoveVisible}/{freshRemoveDisabled}; configured='{complexityConfigured}', effective='{complexityEffective}'; Apply initially disabled={applyInitiallyDisabled}; exact bytes unchanged after Cancel={cancelNoWrite}.");

            sameValueChoiceApplied = passwordPage && OpenBooleanProperties(run, "Password must meet complexity requirements") &&
                run.SetDialogEnum("SecpolPropertyBooleanChoice", complexityChoice) &&
                run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10)) &&
                run.DialogValue("SecpolPropertyConfiguredValue") == complexityChoice &&
                run.DialogValue("SecpolPropertyEffectiveValue") == complexityExpectedEffective;
            complexity = store.Read().Get(SecurityTemplateSettingKey.SystemAccess("PasswordComplexity"));
            string sameValueTemplateText = ReadTemplateText(templatePath);
            sameValueIsConfigured = sameValueChoiceApplied && complexity.ReadStatus == SecurityTemplateReadStatus.Read && complexity.OverridePresent &&
                HasExactInfAssignment(sameValueTemplateText, "PasswordComplexity", complexityInfValue) &&
                complexity.Value is SecurityTemplateIntegerValue storedComplexity &&
                storedComplexity.Value == (nativeFlags.PasswordComplexity.Value ? 1UL : 0UL);
            removed = false;
            if (sameValueChoiceApplied && run.ClickDialogButton("SecpolPropertiesCancel") &&
                run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                run.SelectPolicyRow("Password must meet complexity requirements") &&
                run.ClickProperties() && run.WaitForDialog("SecpolPropertyBooleanValue", TimeSpan.FromSeconds(8)))
            {
                removed = run.DialogValue("SecpolPropertyConfiguredValue") == complexityChoice &&
                    run.DialogValue("SecpolPropertyEffectiveValue") == complexityExpectedEffective &&
                    run.SetDialogToggle("SecpolPropertyRemoveOverride", true) &&
                    run.ClickDialogButton("SecpolPropertiesApply") &&
                    run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10));
            }

            removedComplexity = store.Read().Get(SecurityTemplateSettingKey.SystemAccess("PasswordComplexity"));
            removedConfiguredText = run.DialogValue("SecpolPropertyConfiguredValue");
            removedEffectiveText = run.DialogValue("SecpolPropertyEffectiveValue");
            removedIsAbsent = removed && !removedComplexity.OverridePresent && removedComplexity.Value is null &&
                removedConfiguredText == "No local GPO override" && removedEffectiveText == complexityExpectedEffective;
            bool sameSheetChoiceReady = removedIsAbsent &&
                run.DialogControlVisible("SecpolPropertyBooleanChoice") &&
                run.DialogControlEnabled("SecpolPropertyBooleanChoice") &&
                !run.DialogControlVisible("SecpolPropertyBooleanValue") &&
                run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0 &&
                run.DialogControlDisabled("SecpolPropertiesApply") &&
                run.DialogControlVisible("SecpolPropertyRemoveOverride") &&
                run.DialogControlDisabled("SecpolPropertyRemoveOverride");
            bool falseAfterRemoval = sameSheetChoiceReady &&
                run.SetDialogEnum("SecpolPropertyBooleanChoice", "False") &&
                run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10)) &&
                run.DialogValue("SecpolPropertyConfiguredValue") == "False" &&
                run.DialogValue("SecpolPropertyEffectiveValue") == complexityExpectedEffective;
            bool configuredBooleanControlsRestored = falseAfterRemoval &&
                run.DialogControlVisible("SecpolPropertyBooleanValue") &&
                run.DialogControlEnabled("SecpolPropertyBooleanValue") &&
                !run.DialogControlVisible("SecpolPropertyBooleanChoice") &&
                run.DialogControlVisible("SecpolPropertyRemoveOverride") &&
                run.DialogControlEnabled("SecpolPropertyRemoveOverride");
            SecurityTemplateEntry falseAfterRemovalEntry = store.Read()
                .Get(SecurityTemplateSettingKey.SystemAccess("PasswordComplexity"));
            bool sameSheetFalsePersisted = configuredBooleanControlsRestored &&
                falseAfterRemovalEntry.ReadStatus == SecurityTemplateReadStatus.Read &&
                falseAfterRemovalEntry.OverridePresent &&
                falseAfterRemovalEntry.Value is SecurityTemplateIntegerValue { Value: 0 } &&
                HasExactInfAssignment(ReadTemplateText(templatePath), "PasswordComplexity", "0");
            complexityFalse = sameSheetFalsePersisted;
            E2EResults.Record(
                "secpol.account.first-definition.same-effective-value-is-an-explicit-override",
                complexityUnselected && sameValueIsConfigured && removedIsAbsent,
                $"Effective-value choice='{complexityChoice}' applied={sameValueChoiceApplied}; stored override={complexity.OverridePresent}, value={Describe(complexity.Value)}; exact assignment={HasExactInfAssignment(sameValueTemplateText, "PasswordComplexity", complexityInfValue)}; removal={removed}; reopened status={removedComplexity.ReadStatus}, override={removedComplexity.OverridePresent}, value={Describe(removedComplexity.Value)}; configured='{removedConfiguredText}', effective='{removedEffectiveText}'.");
            E2EResults.Record(
                "secpol.account.first-definition.remove-then-false-on-same-sheet",
                sameSheetChoiceReady && sameSheetFalsePersisted,
                $"After removal, configured/effective='{removedConfiguredText}'/'{removedEffectiveText}'; choice visible/enabled={run.DialogControlVisible("SecpolPropertyBooleanChoice")}/{run.DialogControlEnabled("SecpolPropertyBooleanChoice")}; Remove visible/disabled={run.DialogControlVisible("SecpolPropertyRemoveOverride")}/{run.DialogControlDisabled("SecpolPropertyRemoveOverride")}; Apply disabled={sameSheetChoiceReady && run.DialogControlDisabled("SecpolPropertiesApply")}; same-sheet false applied={falseAfterRemoval}; configured checkbox visible/enabled={run.DialogControlVisible("SecpolPropertyBooleanValue")}/{run.DialogControlEnabled("SecpolPropertyBooleanValue")}; Remove reenabled={run.DialogControlEnabled("SecpolPropertyRemoveOverride")}; read status={falseAfterRemovalEntry.ReadStatus}, override={falseAfterRemovalEntry.OverridePresent}, value={Describe(falseAfterRemovalEntry.Value)}.");
            if (run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromMilliseconds(150)))
            {
                _ = run.ClickDialogButton("SecpolPropertiesCancel");
                _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
            }
            }
            else
            {
                bool knownFlagDenials = passwordPage && ControlTestSupport.WaitUntil(
                    () => ContainsAccessDenial(
                        run.ListCellValue("Password must meet complexity requirements", 2),
                        run.ListCellValue("Password must meet complexity requirements", 3)) &&
                        ContainsAccessDenial(
                            run.ListCellValue("Store passwords using reversible encryption", 2),
                            run.ListCellValue("Store passwords using reversible encryption", 3)),
                    TimeSpan.FromSeconds(8));
                string complexityEffective = run.ListCellValue("Password must meet complexity requirements", 2);
                string reversibleEffective = run.ListCellValue("Store passwords using reversible encryption", 2);
                bool typedDenial = nativeFlags.AccessDenied && knownFlagDenials;
                if (!nativeFlags.AccessDenied)
                {
                    bool unavailableVisible = ContainsUnavailable(complexityEffective) && ContainsUnavailable(reversibleEffective);
                    typedDenial = unavailableVisible;
                }

                bool propertiesOpened = passwordPage && run.SelectPolicyRow("Password must meet complexity requirements") &&
                    run.ClickProperties() && run.WaitForDialog("SecpolPropertyEffectiveValue", TimeSpan.FromSeconds(8));
                bool propertiesStayUnavailable = propertiesOpened &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                    (nativeFlags.AccessDenied
                        ? ContainsAccessDenial(run.DialogValue("SecpolPropertyEffectiveValue"), run.DialogStatus)
                        : ContainsUnavailable(run.DialogValue("SecpolPropertyEffectiveValue"))) &&
                    run.DialogControlDisabled("SecpolPropertiesApply");
                bool cancelNoWrite = propertiesOpened && run.ClickDialogButton("SecpolPropertiesCancel") &&
                    run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                    originalBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
                reversibleDenied = nativeFlags.AccessDenied && ContainsAccessDenial(reversibleEffective, string.Empty);
                E2EResults.Record(
                    nativeFlags.AccessDenied
                        ? "secpol.account.first-definition.sam-native-denial-is-not-false"
                        : "secpol.account.first-definition.sam-native-failure-is-not-guessed",
                    typedDenial && propertiesStayUnavailable && cancelNoWrite,
                    $"Independent read available={nativeFlags.Available}, denied={nativeFlags.AccessDenied}, operation='{nativeFlags.Operation}', status={FormatNativeStatus(nativeFlags.NativeStatus)}, failure='{nativeFlags.Failure ?? string.Empty}'; complexity effective='{complexityEffective}', reversible effective='{reversibleEffective}'; properties opened={propertiesOpened}, configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}', Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}; exact template unchanged after Cancel={cancelNoWrite}.");
            }

            bool reversibleTrue = nativeFlags.Available
                ? ApplyFirstDefinitionBoolean(run, "Store passwords using reversible encryption", true, reversibleExpectedEffective)
                : reversibleDenied;
            bool relaxTrue = ApplyFirstDefinitionBoolean(run, "Relax minimum password length limits", true);
            bool securitySettingsSelected = run.SelectTreeItem("Security Settings");
            bool accountPoliciesRowFound = securitySettingsSelected &&
                run.WaitForRowsContaining("Account Policies", TimeSpan.FromSeconds(8)) &&
                run.ListRows().Contains("Account Policies", StringComparer.Ordinal);
            bool accountPoliciesOpened = accountPoliciesRowFound && run.ActivateListRow("Account Policies") &&
                run.WaitForRowsContaining("Account Lockout Policy", TimeSpan.FromSeconds(8)) &&
                run.ListRows().Contains("Account Lockout Policy", StringComparer.Ordinal);
            bool lockoutPage = accountPoliciesOpened && run.ActivateListRow("Account Lockout Policy") &&
                run.WaitForPageTitle("Account Lockout Policy", TimeSpan.FromSeconds(10));
            E2EResults.Record(
                "secpol.account.first-definition.lockout-navigation",
                lockoutPage,
                $"Security Settings selected={securitySettingsSelected}; Account Policies row found={accountPoliciesRowFound}; child group opened={accountPoliciesOpened}; Account Lockout Policy opened={lockoutPage}; current title='{run.PageTitle}'; rows=[{string.Join(" | ", run.ListRows())}].");
            // The password pages above wrote the template, so the lockout Cancel checks compare against the bytes
            // present when the lockout page opened rather than the seed.
            byte[] lockoutPageBytes = File.ReadAllBytes(templatePath);
            bool administratorLockoutHandled = false;
            bool administratorOverrideWritten = false;
            bool administratorOverrideShouldRemainAbsent = false;
            if (lockoutPage && nativeFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
                nativeFlags.Available && nativeFlags.AllowAdministratorLockout.HasValue)
            {
                const string administratorCaption = "Allow Administrator account lockout";
                string sameValueChoice = nativeFlags.AllowAdministratorLockout.Value ? "True" : "False";
                string sameValueInf = nativeFlags.AllowAdministratorLockout.Value ? "1" : "0";
                bool opened = OpenBooleanProperties(run, administratorCaption, out string openSteps);
                bool initialUnselected = opened &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                    run.DialogValue("SecpolPropertyEffectiveValue") == administratorLockoutExpectedEffective &&
                    run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0 &&
                    run.DialogControlVisible("SecpolPropertyBooleanChoice") &&
                    run.DialogControlEnabled("SecpolPropertyBooleanChoice") &&
                    run.DialogControlDisabled("SecpolPropertiesApply") &&
                    run.DialogControlVisible("SecpolPropertyRemoveOverride") &&
                    run.DialogControlDisabled("SecpolPropertyRemoveOverride");
                string initialState = $"configured='{run.DialogValue("SecpolPropertyConfiguredValue")}'; effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'; choice visible/enabled and unselected={run.DialogControlVisible("SecpolPropertyBooleanChoice")}/{run.DialogControlEnabled("SecpolPropertyBooleanChoice")}/{run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0}; Apply disabled={run.DialogControlDisabled("SecpolPropertiesApply")}";
                bool cancelNoWrite = initialUnselected &&
                    run.ClickDialogButton("SecpolPropertiesCancel") &&
                    run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                    lockoutPageBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
                E2EResults.Record(
                    "secpol.account.lockout.first-definition-known-effective-is-unselected",
                    initialUnselected && cancelNoWrite,
                    $"Capability={nativeFlags.AllowAdministratorLockoutSupport}; SAM bit 0x8={sameValueChoice}; open steps=[{openSteps}]; expected effective='{administratorLockoutExpectedEffective}'; dialog before Cancel: {initialState}; initial state matched={initialUnselected}; Cancel preserved exact template bytes={cancelNoWrite}.");

                bool sameValueApplied = cancelNoWrite && OpenBooleanProperties(run, administratorCaption) &&
                    run.SetDialogEnum("SecpolPropertyBooleanChoice", sameValueChoice) &&
                    run.ClickDialogButton("SecpolPropertiesApply") &&
                    run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10)) &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == sameValueChoice &&
                    run.DialogValue("SecpolPropertyEffectiveValue") == administratorLockoutExpectedEffective;
                SecurityTemplateEntry sameValueEntry = store.Read()
                    .Get(SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"));
                bool sameValuePersisted = sameValueApplied && sameValueEntry.ReadStatus == SecurityTemplateReadStatus.Read &&
                    sameValueEntry.OverridePresent &&
                    sameValueEntry.Value is SecurityTemplateIntegerValue sameValueInteger &&
                    sameValueInteger.Value == (nativeFlags.AllowAdministratorLockout.Value ? 1UL : 0UL) &&
                    HasExactInfAssignment(ReadTemplateText(templatePath), "AllowAdministratorLockout", sameValueInf);

                bool removeApplied = sameValuePersisted &&
                    run.SetDialogToggle("SecpolPropertyRemoveOverride", true) &&
                    run.ClickDialogButton("SecpolPropertiesApply") &&
                    run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10));
                SecurityTemplateEntry removedAdministrator = store.Read()
                    .Get(SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"));
                bool removalRestoresChoice = removeApplied &&
                    removedAdministrator.ReadStatus == SecurityTemplateReadStatus.Read &&
                    !removedAdministrator.OverridePresent && removedAdministrator.Value is null &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                    run.DialogValue("SecpolPropertyEffectiveValue") == administratorLockoutExpectedEffective &&
                    run.DialogControlVisible("SecpolPropertyBooleanChoice") &&
                    run.DialogControlEnabled("SecpolPropertyBooleanChoice") &&
                    run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0 &&
                    run.DialogControlDisabled("SecpolPropertiesApply") &&
                    run.DialogControlVisible("SecpolPropertyRemoveOverride") &&
                    run.DialogControlDisabled("SecpolPropertyRemoveOverride") &&
                    HasNoInfAssignment(ReadTemplateText(templatePath), "AllowAdministratorLockout");

                bool falseAfterRemoval = removalRestoresChoice &&
                    run.SetDialogEnum("SecpolPropertyBooleanChoice", "False") &&
                    run.ClickDialogButton("SecpolPropertiesApply") &&
                    run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10)) &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "False" &&
                    run.DialogValue("SecpolPropertyEffectiveValue") == administratorLockoutExpectedEffective;
                SecurityTemplateEntry falseAdministrator = store.Read()
                    .Get(SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"));
                administratorOverrideWritten = falseAfterRemoval &&
                    falseAdministrator.ReadStatus == SecurityTemplateReadStatus.Read &&
                    falseAdministrator.OverridePresent &&
                    falseAdministrator.Value is SecurityTemplateIntegerValue { Value: 0 } &&
                    HasExactInfAssignment(ReadTemplateText(templatePath), "AllowAdministratorLockout", "0");
                administratorLockoutHandled = initialUnselected && cancelNoWrite && sameValuePersisted &&
                    removalRestoresChoice && administratorOverrideWritten;
                E2EResults.Record(
                    "secpol.account.lockout.same-effective-override-remove-and-restore",
                    sameValuePersisted && removalRestoresChoice && administratorOverrideWritten,
                    $"Same-value '{sameValueChoice}' saved explicitly={sameValuePersisted}; removal restored absent/blank choice={removalRestoresChoice}; explicit False after removal persisted={administratorOverrideWritten}; final template assignment is exactly zero={HasExactInfAssignment(ReadTemplateText(templatePath), "AllowAdministratorLockout", "0")}.");
                if (run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromMilliseconds(150)))
                {
                    _ = run.ClickDialogButton("SecpolPropertiesCancel");
                    _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
                }
            }
            else if (lockoutPage && nativeFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
                nativeFlags.AccessDenied)
            {
                bool opened = run.SelectPolicyRow("Allow Administrator account lockout") &&
                    run.ClickProperties() &&
                    run.WaitForDialog("SecpolPropertyConfiguredValue", TimeSpan.FromSeconds(8));
                string effective = run.DialogValue("SecpolPropertyEffectiveValue");
                bool deniedAndNotEditable = opened &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                    ContainsAccessDenial(effective, run.DialogStatus) &&
                    !run.DialogControlVisible("SecpolPropertyBooleanChoice") &&
                    run.DialogControlDisabled("SecpolPropertiesApply");
                bool cancelNoWrite = deniedAndNotEditable &&
                    run.ClickDialogButton("SecpolPropertiesCancel") &&
                    run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                    lockoutPageBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
                SecurityTemplateEntry deniedEntry = store.Read()
                    .Get(SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"));
                administratorLockoutHandled = deniedAndNotEditable && cancelNoWrite &&
                    deniedEntry.ReadStatus == SecurityTemplateReadStatus.Read &&
                    !deniedEntry.OverridePresent && deniedEntry.Value is null;
                administratorOverrideShouldRemainAbsent = administratorLockoutHandled;
                E2EResults.Record(
                    "secpol.account.lockout.sam-denial-is-not-false-or-editable",
                    administratorLockoutHandled,
                    $"Capability=Supported; native operation='{nativeFlags.Operation}', status={FormatNativeStatus(nativeFlags.NativeStatus)}; Effective='{effective}', Properties Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}; exact template unchanged after Cancel={cancelNoWrite}.");
            }
            else if (lockoutPage && nativeFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
                nativeFlags.Available)
            {
                E2EResults.Record(
                    "secpol.account.lockout.supported-native-flag-was-read",
                    false,
                    $"The supported native reader returned no AllowAdministratorLockout Boolean (operation='{nativeFlags.Operation}', status={FormatNativeStatus(nativeFlags.NativeStatus)}, failure='{nativeFlags.Failure ?? string.Empty}').");
            }
            else if (lockoutPage)
            {
                bool opened = run.SelectPolicyRow("Allow Administrator account lockout") &&
                    run.ClickProperties() &&
                    run.WaitForDialog("SecpolPropertyConfiguredValue", TimeSpan.FromSeconds(8));
                string effective = run.DialogValue("SecpolPropertyEffectiveValue");
                bool unknownAndNotEditable = opened &&
                    run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                    effective == "Unknown" &&
                    run.DialogControlDisabled("SecpolPropertyBooleanChoice") &&
                    run.DialogControlDisabled("SecpolPropertiesApply") &&
                    run.DialogControlVisible("SecpolPropertyRemoveOverride") &&
                    run.DialogControlDisabled("SecpolPropertyRemoveOverride");
                bool cancelNoWrite = unknownAndNotEditable &&
                    run.ClickDialogButton("SecpolPropertiesCancel") &&
                    run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8)) &&
                    lockoutPageBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
                SecurityTemplateEntry unknownFallbackAdministrator = store.Read()
                    .Get(SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"));
                administratorLockoutHandled = unknownAndNotEditable && cancelNoWrite &&
                    unknownFallbackAdministrator.ReadStatus == SecurityTemplateReadStatus.Read &&
                    !unknownFallbackAdministrator.OverridePresent && unknownFallbackAdministrator.Value is null;
                administratorOverrideShouldRemainAbsent = administratorLockoutHandled;
                E2EResults.Note(
                    "secpol.account.lockout.version-support-no-parity",
                    $"The independent capability gate returned {nativeFlags.AllowAdministratorLockoutSupport}; no bit 0x8 comparison was claimed and no Boolean was guessed.");
                E2EResults.Record(
                    "secpol.account.lockout.version-fallback-remains-unknown-and-read-only",
                    administratorLockoutHandled,
                    $"Capability={nativeFlags.AllowAdministratorLockoutSupport}; oracle bit absent={nativeFlags.AllowAdministratorLockout is null}; configured='No local GPO override'; effective='{effective}'; choice enabled={run.DialogControlEnabled("SecpolPropertyBooleanChoice")}; Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}; exact template unchanged={cancelNoWrite}; configured override remains absent={administratorLockoutHandled}.");
            }

            SecurityTemplateEntry reversible = store.Read().Get(SecurityTemplateSettingKey.SystemAccess("ClearTextPassword"));
            SecurityTemplateEntry relax = store.Read().Get(SecurityTemplateSettingKey.RegistryValue(
                @"MACHINE\System\CurrentControlSet\Control\SAM\RelaxMinimumPasswordLengthLimits"));
            SecurityTemplateEntry allowAdministrator = store.Read().Get(
                SecurityTemplateSettingKey.SystemAccess("AllowAdministratorLockout"));
            string templateText = ReadTemplateText(templatePath);
            bool knownFlagsPersisted = nativeFlags.Available
                ? sameValueIsConfigured && complexityFalse && reversibleTrue && reversible.ReadStatus == SecurityTemplateReadStatus.Read &&
                    reversible.OverridePresent && reversible.Value is SecurityTemplateIntegerValue { Value: 1 } &&
                    HasExactInfAssignment(templateText, "PasswordComplexity", "0") &&
                    HasExactInfAssignment(templateText, "ClearTextPassword", "1")
                : nativeFlags.AccessDenied && reversibleDenied &&
                    complexity.ReadStatus == SecurityTemplateReadStatus.Read && !complexity.OverridePresent && complexity.Value is null &&
                    reversible.ReadStatus == SecurityTemplateReadStatus.Read && !reversible.OverridePresent && reversible.Value is null;
            bool administratorStateVerified = administratorOverrideWritten
                ? allowAdministrator.ReadStatus == SecurityTemplateReadStatus.Read && allowAdministrator.OverridePresent &&
                    allowAdministrator.Value is SecurityTemplateIntegerValue { Value: 0 } &&
                    HasExactInfAssignment(templateText, "AllowAdministratorLockout", "0")
                : administratorOverrideShouldRemainAbsent && allowAdministrator.ReadStatus == SecurityTemplateReadStatus.Read &&
                    !allowAdministrator.OverridePresent && allowAdministrator.Value is null &&
                    HasNoInfAssignment(templateText, "AllowAdministratorLockout");
            bool valuesPersisted = knownFlagsPersisted && relaxTrue && administratorLockoutHandled && administratorStateVerified &&
                relax.ReadStatus == SecurityTemplateReadStatus.Read && relax.OverridePresent && relax.Value is SecurityTemplateRegistryValue
                {
                    Kind: SecurityTemplateRegistryValueKind.Dword,
                    DwordValue: 1,
                } &&
                templateText.Contains("Unicode=yes", StringComparison.Ordinal) &&
                templateText.Contains("signature=\"$CHICAGO$\"", StringComparison.Ordinal) &&
                HasExactInfAssignment(templateText, "MinimumPasswordLength", "8") &&
                HasExactInfAssignment(templateText, "PasswordHistorySize", "12");
            bool siblingValuesRetained = HasExactInfAssignment(templateText, "MinimumPasswordLength", "8") &&
                HasExactInfAssignment(templateText, "PasswordHistorySize", "12");
            E2EResults.Record(
                "secpol.account.first-definition.explicit-values-preserve-siblings",
                valuesPersisted,
                $"Independent SAM available={nativeFlags.Available}, denied={nativeFlags.AccessDenied}, operation='{nativeFlags.Operation}', status={FormatNativeStatus(nativeFlags.NativeStatus)}; complexity explicit false applied={complexityFalse}, reversible true/denial handled={reversibleTrue}/{reversibleDenied} ({Describe(reversible.Value)}); relax true={relaxTrue} ({Describe(relax.Value)}); administrator lockout support={nativeFlags.AllowAdministratorLockoutSupport}, handled={administratorLockoutHandled}, override written={administratorOverrideWritten}, final state={Describe(allowAdministrator.Value)}; sibling values retained={siblingValuesRetained}.");
        }

        AssertNoFailuresSince(checkStart, "Account Policy first-definition Boolean workflow was incorrect.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolAccount_FirstDefinitionAuditIntegerRequiresExplicitInRangeValue()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-account-first-definition-audit-integer");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        var sandbox = new SandboxGpoStorePolicy(gpoRoot, dataRoot, Path.Combine(dataRoot, "sandbox-backups"));
        SeedFirstDefinitionAccountTemplate(sandbox, templatePath);
        byte[] originalBytes = File.ReadAllBytes(templatePath);
        var store = new SecurityTemplateStore(sandbox);
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: AccountSandboxEnvironment(dataRoot, gpoRoot)))
        {
            bool opened = run.OpenPasswordPolicy() &&
                run.WaitForRowsContaining("Minimum password length audit", TimeSpan.FromSeconds(8)) &&
                run.SelectPolicyRow("Minimum password length audit") && run.ClickProperties() &&
                run.WaitForDialog("SecpolPropertyIntegerValue", TimeSpan.FromSeconds(8));
            bool initialState = opened && run.DialogValue("SecpolPropertyIntegerValue").Length == 0 &&
                run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                run.DialogValue("SecpolPropertyEffectiveValue") == "Unknown" &&
                run.DialogControlDisabled("SecpolPropertiesApply");

            bool blankRejected = opened && run.SetDialogValue("SecpolPropertyIntegerValue", "10") &&
                run.SetDialogValue("SecpolPropertyIntegerValue", string.Empty) &&
                run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Enter a whole-number value", TimeSpan.FromSeconds(8)) &&
                run.DialogValue("SecpolPropertyIntegerValue").Length == 0;
            bool blankDidNotWrite = originalBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
            E2EResults.Record(
                "secpol.account.first-definition.audit-integer-blank-is-not-inferred",
                initialState && blankRejected && blankDidNotWrite,
                $"Opened={opened}; initial blank/unknown/no-override/Apply-disabled={initialState}; blank rejected={blankRejected}; status='{run.DialogStatus}'; exact bytes unchanged={blankDidNotWrite}.");

            bool outOfRangeRejected = run.SetDialogValue("SecpolPropertyIntegerValue", "129") &&
                run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("between 1 and 128", TimeSpan.FromSeconds(8)) &&
                originalBytes.AsSpan().SequenceEqual(File.ReadAllBytes(templatePath));
            bool validApplied = outOfRangeRejected && run.SetDialogValue("SecpolPropertyIntegerValue", "128") &&
                run.ClickDialogButton("SecpolPropertiesApply") &&
                run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10)) &&
                run.DialogValue("SecpolPropertyConfiguredValue") == "128" &&
                run.DialogValue("SecpolPropertyEffectiveValue") == "Unknown";
            SecurityTemplateEntry persisted = store.Read().Get(SecurityTemplateSettingKey.RegistryValue(
                @"MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit"));
            string templateText = ReadTemplateText(templatePath);
            bool durable = validApplied && persisted.ReadStatus == SecurityTemplateReadStatus.Read &&
                persisted.OverridePresent && persisted.Value is SecurityTemplateRegistryValue
                {
                    Kind: SecurityTemplateRegistryValueKind.Dword,
                    DwordValue: 128,
                } && HasExactInfAssignment(
                    templateText,
                    @"MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit",
                    "4,128") &&
                HasExactInfAssignment(templateText, "MinimumPasswordLength", "8") &&
                HasExactInfAssignment(templateText, "PasswordHistorySize", "12");
            E2EResults.Record(
                "secpol.account.first-definition.audit-integer-range-and-independent-readback",
                outOfRangeRejected && durable,
                $"129 rejected without write={outOfRangeRejected}; 128 applied/read back={validApplied}; entry status={persisted.ReadStatus}, override={persisted.OverridePresent}, value={Describe(persisted.Value)}; audit INF assignment present={HasExactInfAssignment(templateText, @"MACHINE\System\CurrentControlSet\Control\SAM\MinimumPasswordLengthAudit", "4,128")}; sibling entries retained.");
            if (run.WaitForDialog("SecpolPropertiesCancel", TimeSpan.FromMilliseconds(150)))
            {
                _ = run.ClickDialogButton("SecpolPropertiesCancel");
                _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
            }
        }

        AssertNoFailuresSince(checkStart, "Account Policy first-definition audit integer workflow was incorrect.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolBasicAudit_PostWriteCancellationHasNoRefreshedSnapshot()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-basic-audit-postwrite-cancel-readback");
        string gpoRoot = Path.Combine(dataRoot, "sandbox-gpo");
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        using var cancellation = new CancellationTokenSource();
        var refresher = new CancellingPolicyRefresher(cancellation);
        var sandbox = new SandboxGpoStorePolicy(
            gpoRoot,
            dataRoot,
            Path.Combine(dataRoot, "sandbox-backups"),
            refresher);
        SeedAuditTemplate(sandbox, templatePath);
        var provider = new BasicAuditPolicyProvider(sandbox);
        SecurityPolicyFamilySnapshot before = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.BasicAudit),
            CancellationToken.None);
        var changes = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.BasicAudit,
            SecurityPolicyTarget.LocalMachine,
            before.Revision,
            ImmutableArray.Create<SecurityPolicyEntryChange>(
                new SecurityPolicySetValueChange("basic-audit.logon-events", new SecurityPolicyEnumValue("failure"))));

        SecurityPolicyApplyResult result = await provider.ApplyAsync(changes, cancellation.Token);
        SecurityTemplateEntry persisted = new SecurityTemplateStore(sandbox).Read()
            .Get(SecurityTemplateSettingKey.EventAudit("AuditLogonEvents"));
        bool noStaleSnapshot = result.Status == SecurityPolicyApplyStatus.PartialFailure && result.Wrote &&
            result.RefreshedSnapshots.IsDefaultOrEmpty &&
            result.Error?.NativeErrorCode?.Code == "ReadbackCancelled";
        bool durableWriteObserved = persisted.ReadStatus == SecurityTemplateReadStatus.Read && persisted.OverridePresent &&
            persisted.Value is SecurityTemplateIntegerValue { Value: 2 };
        E2EResults.Record(
            "secpol.basic-audit.postwrite-cancellation-does-not-return-preapply-snapshot",
            noStaleSnapshot && durableWriteObserved && refresher.Cancelled,
            $"Apply={result.Status}; wrote={result.Wrote}; snapshots={(result.RefreshedSnapshots.IsDefault ? "default" : result.RefreshedSnapshots.Length)}; error={result.Error?.NativeErrorCode?.Code ?? "none"}; independently persisted={Describe(persisted.Value)}; refresher cancelled={refresher.Cancelled}.");
        AssertNoFailuresSince(checkStart, "Basic Audit post-write cancellation returned stale state or lost the committed value.");
    }

    private static bool OpenBooleanProperties(SecpolRun run, string displayName) =>
        OpenBooleanProperties(run, displayName, out _);

    private static bool OpenBooleanProperties(SecpolRun run, string displayName, out string steps)
    {
        bool rowsFound = run.WaitForRowsContaining(displayName, TimeSpan.FromSeconds(8));
        bool rowSelected = rowsFound && run.SelectPolicyRow(displayName);
        bool propertiesInvoked = rowSelected && run.ClickProperties();
        bool dialogSeen = propertiesInvoked && run.WaitForDialog("SecpolPropertyBooleanChoice", TimeSpan.FromSeconds(8));
        bool choiceReady = dialogSeen &&
            run.WaitForDialogControlVisibleAndEnabled("SecpolPropertyBooleanChoice", TimeSpan.FromSeconds(3));
        bool removeVisible = choiceReady && run.DialogControlVisible("SecpolPropertyRemoveOverride");
        bool removeDisabled = removeVisible && run.DialogControlDisabled("SecpolPropertyRemoveOverride");
        steps = $"rows found={rowsFound}; row selected={rowSelected}; Properties invoked={propertiesInvoked}; dialog seen={dialogSeen}; choice visible and enabled={choiceReady}; Remove override visible={removeVisible}; Remove override disabled={removeDisabled}";
        return removeDisabled;
    }

    private static bool ContainsAccessDenial(string effective, string status) =>
        effective.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("denied", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsUnavailable(string value) =>
        value.Contains("unknown", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("read failed", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("not applicable", StringComparison.OrdinalIgnoreCase);

    private static string FormatNativeStatus(uint? status) => status.HasValue ? $"0x{status.Value:X8}" : "unavailable";

    private static bool ApplyFirstDefinitionBoolean(
        SecpolRun run,
        string displayName,
        bool selectedValue,
        string expectedEffectiveValue = "Unknown")
    {
        bool opened = OpenBooleanProperties(run, displayName);
        bool initiallyUnselected = opened &&
            run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
            run.DialogValue("SecpolPropertyEffectiveValue") == expectedEffectiveValue &&
            run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0 &&
            run.DialogControlDisabled("SecpolPropertiesApply");
        string choice = selectedValue ? "True" : "False";
        bool applied = initiallyUnselected && run.SetDialogEnum("SecpolPropertyBooleanChoice", choice) &&
            run.ClickDialogButton("SecpolPropertiesApply") &&
            run.WaitForDialogStatus("Applied and verified", TimeSpan.FromSeconds(10)) &&
            run.DialogValue("SecpolPropertyConfiguredValue") == choice &&
            run.DialogValue("SecpolPropertyEffectiveValue") == expectedEffectiveValue;
        bool closed = run.ClickDialogButton("SecpolPropertiesCancel") &&
            run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
        return initiallyUnselected && applied && closed;
    }

    private static Dictionary<string, string> AccountSandboxEnvironment(string dataRoot, string gpoRoot) =>
        new(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
            [AccountSandboxRootEnvironmentVariable] = gpoRoot,
            ["BWC_E2E_SECPOL_FIXTURE_PATH"] = string.Empty,
        };

    private static void SeedFirstDefinitionAccountTemplate(SandboxGpoStorePolicy sandbox, string templatePath)
    {
        string text = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[System Access]",
            "MinimumPasswordAge=0",
            "MaximumPasswordAge=42",
            "MinimumPasswordLength=8",
            "PasswordHistorySize=12",
            "LockoutBadCount=5",
            "ResetLockoutCount=10",
            "LockoutDuration=10",
            string.Empty);
        WriteTemplate(sandbox, templatePath, text);
    }

    private static string ReadTemplateText(string path)
    {
        var encoding = new UnicodeEncoding(false, true, true);
        return encoding.GetString(File.ReadAllBytes(path));
    }

    private static bool HasExactInfAssignment(string text, string expectedKey, string expectedValue)
    {
        string? actualValue = null;
        int matches = 0;
        foreach (string line in text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None))
        {
            int separator = line.IndexOf('=');
            if (separator <= 0 ||
                !string.Equals(line[..separator].Trim(), expectedKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            matches++;
            actualValue = line[(separator + 1)..].Trim();
        }

        return matches == 1 && string.Equals(actualValue, expectedValue, StringComparison.Ordinal);
    }

    private static bool HasNoInfAssignment(string text, string expectedKey) =>
        !text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None).Any(line =>
        {
            int separator = line.IndexOf('=');
            return separator > 0 &&
                string.Equals(line[..separator].Trim(), expectedKey, StringComparison.OrdinalIgnoreCase);
        });

    private static void SeedAccountTemplate(SandboxGpoStorePolicy sandbox, string templatePath)
    {
        string text = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[System Access]",
            "MinimumPasswordAge=0",
            "MaximumPasswordAge=42",
            "MinimumPasswordLength=8",
            "PasswordComplexity=1",
            "PasswordHistorySize=12",
            "LockoutBadCount=5",
            "ResetLockoutCount=10",
            "LockoutDuration=10",
            "AllowAdministratorLockout=0",
            "ClearTextPassword=0",
            string.Empty);
        WriteTemplate(sandbox, templatePath, text);
    }

    private static void SeedZeroDurationAccountTemplate(SandboxGpoStorePolicy sandbox, string templatePath)
    {
        string text = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[System Access]",
            "MinimumPasswordAge=0",
            "MaximumPasswordAge=0",
            "MinimumPasswordLength=8",
            "PasswordComplexity=1",
            "PasswordHistorySize=12",
            "LockoutBadCount=5",
            "ResetLockoutCount=10",
            "LockoutDuration=0",
            "AllowAdministratorLockout=0",
            "ClearTextPassword=0",
            string.Empty);
        WriteTemplate(sandbox, templatePath, text);
    }

    private static void SeedForeverSentinelAccountTemplate(SandboxGpoStorePolicy sandbox, string templatePath)
    {
        string text = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[System Access]",
            "MinimumPasswordAge=0",
            "MaximumPasswordAge=-1",
            "MinimumPasswordLength=8",
            "PasswordComplexity=1",
            "PasswordHistorySize=12",
            "LockoutBadCount=5",
            "ResetLockoutCount=10",
            "LockoutDuration=-1",
            "AllowAdministratorLockout=0",
            "ClearTextPassword=0",
            string.Empty);
        WriteTemplate(sandbox, templatePath, text);
    }

    private static void SeedMalformedMaximumAgeTemplate(SandboxGpoStorePolicy sandbox, string templatePath)
    {
        string text = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[System Access]",
            "MinimumPasswordAge=0",
            "MaximumPasswordAge=4294967295",
            "MinimumPasswordLength=8",
            "PasswordHistorySize=12",
            "LockoutBadCount=5",
            "ResetLockoutCount=10",
            "LockoutDuration=10",
            string.Empty);
        WriteTemplate(sandbox, templatePath, text);
    }

    private static bool HasTemplateInteger(SecurityTemplateStore store, string key, ulong value)
    {
        SecurityTemplateEntry entry = store.Read().Get(SecurityTemplateSettingKey.SystemAccess(key));
        return entry.ReadStatus == SecurityTemplateReadStatus.Read && entry.OverridePresent &&
            entry.Value is SecurityTemplateIntegerValue integer && integer.Value == value;
    }

    private static bool HasTemplateForever(SecurityTemplateStore store, string key)
    {
        SecurityTemplateEntry entry = store.Read().Get(SecurityTemplateSettingKey.SystemAccess(key));
        return entry.ReadStatus == SecurityTemplateReadStatus.Read && entry.OverridePresent &&
            entry.Value is SecurityTemplateForeverValue;
    }

    private static void SeedAuditTemplate(SandboxGpoStorePolicy sandbox, string templatePath)
    {
        string text = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[Event Audit]",
            "AuditLogonEvents=1",
            string.Empty);
        WriteTemplate(sandbox, templatePath, text);
    }

    private static void WriteTemplate(SandboxGpoStorePolicy sandbox, string templatePath, string text)
    {
        var encoding = new UnicodeEncoding(false, true, true);
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];
        sandbox.EnsureWriteAllowed(templatePath);
        new GpoFileWriter(sandbox).WriteAtomic(templatePath, bytes);
    }

    private static string Describe(SecurityTemplateValue? value) => value switch
    {
        SecurityTemplateIntegerValue integer => integer.Value.ToString(),
        null => "null",
        _ => value.GetType().Name,
    };

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private sealed class CancellingPolicyRefresher(CancellationTokenSource cancellation) : IPolicyRefresher
    {
        public bool Cancelled { get; private set; }

        public void Refresh(GpoSide side)
        {
            _ = side;
            Cancelled = true;
            cancellation.Cancel();
        }
    }
}
#endif
