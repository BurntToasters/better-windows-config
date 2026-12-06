using System.Text.Json;
using System.Globalization;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Security.Principal;

namespace Bwc.E2E.Secpol;

/// <summary>UI Automation acceptance checks for the captured Security Policy frame.</summary>
[TestClass]
public sealed class SecpolFrameTests
{
    private static readonly string[] RootChildren =
    [
        "Account Policies",
        "Local Policies",
        "Windows Defender Firewall with Advanced Security",
        "Network List Manager Policies",
        "Public Key Policies",
        "Software Restriction Policies",
        "Application Control Policies",
        "IP Security Policies on Local Computer",
        "Advanced Audit Policy Configuration",
    ];

    private static readonly string[] AccountPolicyChildren =
    [
        "Password Policy",
        "Account Lockout Policy",
    ];

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_ShowsCapturedRootAndNavigatesFolderChildrenInOrder()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        using SecpolRun run = SecpolRun.Open();
        string[] initialRows = run.ListRows().ToArray();
        E2EResults.Record(
            "secpol.frame.root-child-order",
            RootChildren.SequenceEqual(initialRows, StringComparer.Ordinal),
            $"Root list order was [{string.Join(" | ", initialRows)}].");

        bool oneChildOpened = run.SelectTreeItem("Application Control Policies") &&
            run.WaitForRows(["AppLocker"], TimeSpan.FromSeconds(5));
        bool singularStatus = oneChildOpened && ControlTestSupport.WaitUntil(
            () => string.Equals(run.PageStatus, "1 item. Select a child policy to continue.", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        E2EResults.Record(
            "secpol.frame.one-child-folder-status-is-singular",
            singularStatus,
            $"Application Control Policies opened={oneChildOpened}; rows=[{string.Join(" | ", run.ListRows())}]; status='{run.PageStatus}'.");

        bool rootRestored = run.SelectTreeItem("Security Settings") && run.WaitForRows(RootChildren, TimeSpan.FromSeconds(5));
        bool accountOpened = rootRestored && run.ActivateListRow("Account Policies") &&
            run.WaitForRows(AccountPolicyChildren, TimeSpan.FromSeconds(5));
        string[] accountRows = run.ListRows().ToArray();
        bool pluralStatus = accountOpened && ControlTestSupport.WaitUntil(
            () => string.Equals(run.PageStatus, "2 items. Select a child policy to continue.", StringComparison.Ordinal),
            TimeSpan.FromSeconds(5));
        E2EResults.Record(
            "secpol.frame.account-folder-children",
            accountOpened && AccountPolicyChildren.SequenceEqual(accountRows, StringComparer.Ordinal),
            $"Account Policies child order was [{string.Join(" | ", accountRows)}].");
        E2EResults.Record(
            "secpol.frame.multi-child-folder-status-is-plural",
            pluralStatus,
            $"Account Policies child count={accountRows.Length}; status='{run.PageStatus}'.");

        E2EResults.Record(
            "secpol.frame.account-folder-tree-selection",
            run.IsTreeItemSelected("Account Policies"),
            "Opening the folder list selects the same folder in the console tree.");

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Security Policy frame failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_ShowsAccountAndBasicAuditSnapshots()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        using SecpolRun run = SecpolRun.Open();
        bool accountOpened = run.ActivateListRow("Account Policies") &&
            run.WaitForRows(AccountPolicyChildren, TimeSpan.FromSeconds(5));
        bool passwordOpened = accountOpened && run.ActivateListRow("Password Policy") &&
            run.WaitForPageTitle("Password Policy", TimeSpan.FromSeconds(10));

        string[] headers = run.HeaderNames().ToArray();
        IReadOnlyList<string> passwordRows = run.ListRows();
        E2EResults.Record(
            "secpol.frame.account-page-opens",
            passwordOpened,
            $"Password Policy page title is '{run.PageTitle}'.");
        E2EResults.Record(
            "secpol.frame.configured-effective-columns",
            headers.Contains("Local GPO override", StringComparer.Ordinal) && headers.Contains("Effective", StringComparer.Ordinal),
            $"The account snapshot headers are [{string.Join(" | ", headers)}].");
        E2EResults.Record(
            "secpol.frame.provider-caption",
            passwordRows.Contains("Enforce password history", StringComparer.Ordinal),
            $"Password Policy row captions were [{string.Join(" | ", passwordRows)}].");
        E2EResults.Record(
            "secpol.frame.no-apply-action",
            !run.HasEnabledApplyButton(),
            "The initial read-only slice exposes no enabled Apply button.");

        bool nativePropertiesOpened = run.SelectPolicyRow("Enforce password history")
            && run.ClickProperties()
            && run.WaitForDialog("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
        string nativePropertiesStatus = run.DialogStatus;
        string historyConfigured = run.DialogValue("SecpolPropertyConfiguredValue");
        string historyEffective = run.DialogValue("SecpolPropertyEffectiveValue");
        string configuredAccessibleName = run.DialogValue("SecpolPropertyConfiguredLabel");
        bool accountPropertiesBoundToProvider = nativePropertiesOpened
            && configuredAccessibleName.Contains("Local GPO override", StringComparison.OrdinalIgnoreCase)
            && historyConfigured == "Unknown"
            && MeaningfulPolicyState(historyEffective)
            && run.DialogControlEnabled("SecpolPropertyIntegerValue")
            && !run.DialogButtonEnabled("SecpolPropertiesApply");
        E2EResults.Record(
            "secpol.frame.account-properties-use-local-override-and-effective-snapshot",
            accountPropertiesBoundToProvider,
            $"Configured label='{configuredAccessibleName}', configured='{historyConfigured}', effective='{historyEffective}', status='{nativePropertiesStatus}', editor enabled={run.DialogControlEnabled("SecpolPropertyIntegerValue")}, Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}.");
        _ = run.ClickDialogButton("SecpolPropertiesCancel");
        _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));

        bool localPoliciesOpened = run.SelectTreeItem("Local Policies") &&
            run.WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], TimeSpan.FromSeconds(5));
        bool auditSelected = localPoliciesOpened && run.ActivateListRow("Audit Policy") &&
            run.WaitForPageTitle("Audit Policy", TimeSpan.FromSeconds(10)) &&
            run.WaitForRows(
                [
                    "Audit account logon events",
                    "Audit account management",
                    "Audit directory service access",
                    "Audit logon events",
                    "Audit object access",
                    "Audit policy change",
                    "Audit privilege use",
                    "Audit process tracking",
                    "Audit system events",
                ],
                TimeSpan.FromSeconds(10));
        string auditStatus = run.PageStatus;
        E2EResults.Record(
            "secpol.frame.basic-audit-native-page",
            auditSelected && auditStatus.Contains("local GPO overrides", StringComparison.OrdinalIgnoreCase) &&
                run.HeaderNames().Contains("Effective (LSA)", StringComparer.Ordinal),
            $"Audit Policy status was '{auditStatus}', headers=[{string.Join(" | ", run.HeaderNames())}].");

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Security Policy provider page failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolFrame_MissingAccountOverrideIsDistinctFromEffectiveValue()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-account-no-local-override");
        string fixturePath = SecpolPolicyFixture.CreateAccountNoOverride(dataRoot);
        string beforeHash = SecpolPolicyFixture.Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot))
        {
            bool pageOpened = run.OpenPasswordPolicy() &&
                run.WaitForRowsContaining("Enforce password history", TimeSpan.FromSeconds(8));
            string[] headers = run.HeaderNames().ToArray();
            string configured = run.ListCellValue("Enforce password history", 1);
            string effective = run.ListCellValue("Enforce password history", 2);
            bool rowDistinguishesSource = pageOpened &&
                headers.Contains("Local GPO override", StringComparer.Ordinal) &&
                headers.Contains("Effective", StringComparer.Ordinal) &&
                configured == "No local GPO override" && effective == "24";
            E2EResults.Record(
                "secpol.account.no-local-override-row-source",
                rowDistinguishesSource,
                $"Headers=[{string.Join(" | ", headers)}]; configured='{configured}', effective='{effective}'.");

            bool propertiesOpened = run.SelectPolicyRow("Enforce password history")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyConfiguredLabel", TimeSpan.FromSeconds(8));
            bool propertiesDistinguishSource = propertiesOpened &&
                run.DialogValue("SecpolPropertyConfiguredLabel").Contains("Local GPO override", StringComparison.OrdinalIgnoreCase) &&
                run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override" &&
                run.DialogValue("SecpolPropertyEffectiveValue") == "24" &&
                !run.DialogButtonEnabled("SecpolPropertiesApply");
            E2EResults.Record(
                "secpol.account.no-local-override-properties-source",
                propertiesDistinguishSource,
                $"Configured label='{run.DialogValue("SecpolPropertyConfiguredLabel")}', configured='{run.DialogValue("SecpolPropertyConfiguredValue")}', effective='{run.DialogValue("SecpolPropertyEffectiveValue")}', Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        bool unchanged = string.Equals(beforeHash, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal);
        E2EResults.Record(
            "secpol.account.no-local-override-cancel-preserves-fixture",
            unchanged,
            $"Fixture unchanged after cancelling properties={unchanged}.");
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Security Policy no-override source display failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

#if !BWC_E2E
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("ShippingReadOnly")]
    public void SecpolShipping_ReadOnlyNativeNavigationSmoke()
    {
        E2EConfig config = GuiGate.Config;
        Assert.AreEqual("ship", config.Flavor, "Run this smoke case against the current shipping publish.");
        int checkStart = E2EResults.CheckCount;
        bool ordinaryToken = !new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);
        SecpolSamPasswordFlagRead passwordFlags = SecpolSamPasswordFlagOracle.Read();
        E2EResults.Record(
            "secpol.shipping.password-flags-ordinary-token",
            ordinaryToken,
            $"Current process is not elevated={ordinaryToken}; role={passwordFlags.MachineRole?.ToString(CultureInfo.InvariantCulture) ?? "undetermined"}; independent local SAM query available={passwordFlags.Available}, denied={passwordFlags.AccessDenied}, unsupported={passwordFlags.Unsupported}, operation='{passwordFlags.Operation}', status={FormatNativeStatus(passwordFlags.NativeStatus)}, failure='{passwordFlags.Failure ?? string.Empty}'.");
        bool knownBuildNativeFlagTrue = passwordFlags.WindowsBuild != 26200 ||
            passwordFlags.Unsupported ||
            passwordFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
            (passwordFlags.Available && passwordFlags.AllowAdministratorLockout == true ||
                passwordFlags.AccessDenied && passwordFlags.AllowAdministratorLockout is null);
        E2EResults.Record(
            "secpol.shipping.lockout.sam-bit8-true-or-typed-denial-on-26200-host",
            knownBuildNativeFlagTrue,
            $"Windows build={passwordFlags.WindowsBuild?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}, UBR={passwordFlags.WindowsUbr?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}, capability={passwordFlags.AllowAdministratorLockoutSupport}, SAM available={passwordFlags.Available}, denied={passwordFlags.AccessDenied}, independently queried bit 0x8={passwordFlags.AllowAdministratorLockout?.ToString() ?? "unavailable"}.");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = config.DataRootFor("secpol-shipping-read-only"),
            ["BWC_E2E_SECPOL_FIXTURE_PATH"] = string.Empty,
        };

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
        {
            bool accountOpened = run.OpenPasswordPolicy() &&
                run.WaitForRowsContaining("Enforce password history", TimeSpan.FromSeconds(8));
            if (passwordFlags.Unsupported)
            {
                E2EResults.Note(
                    "secpol.shipping.password-flags-role-unsupported",
                    $"No password-flag parity was claimed because machine role {passwordFlags.MachineRole?.ToString(CultureInfo.InvariantCulture) ?? "undetermined"} is unsupported; the oracle stopped at '{passwordFlags.Operation}' with {passwordFlags.Failure ?? "no role result"}.");
            }
            else
            {
                bool complexityEffectiveMatches = CompareSamPasswordFlagCell(
                    run,
                    "Password must meet complexity requirements",
                    "password-complexity",
                    passwordFlags,
                    passwordFlags.PasswordComplexity);
                bool reversibleEffectiveMatches = CompareSamPasswordFlagCell(
                    run,
                    "Store passwords using reversible encryption",
                    "reversible-encryption",
                    passwordFlags,
                    passwordFlags.ReversibleEncryption);
                E2EResults.Record(
                    "secpol.shipping.password-flags-effective-native-parity",
                    accountOpened && complexityEffectiveMatches && reversibleEffectiveMatches,
                    $"Password Policy opened={accountOpened}; SAM flags available={passwordFlags.Available}, denied={passwordFlags.AccessDenied}; complexity='{run.ListCellValue("Password must meet complexity requirements", 2)}'; reversible='{run.ListCellValue("Store passwords using reversible encryption", 2)}'.");

                bool lockoutOpened = run.OpenLockoutPolicy() &&
                    run.WaitForRowsContaining("Allow Administrator account lockout", TimeSpan.FromSeconds(8));
                if (passwordFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported)
                {
                    bool lockoutEffectiveMatches = lockoutOpened && CompareSamPasswordFlagCell(
                        run,
                        "Allow Administrator account lockout",
                        "allow-administrator-lockout",
                        passwordFlags,
                        passwordFlags.AllowAdministratorLockout);
                    E2EResults.Record(
                        "secpol.shipping.lockout.allow-administrator-lockout-native-parity",
                        lockoutEffectiveMatches,
                        $"Account Lockout Policy opened={lockoutOpened}; capability=Supported; independent SAM query available={passwordFlags.Available}, denied={passwordFlags.AccessDenied}; oracle value={passwordFlags.AllowAdministratorLockout?.ToString() ?? "unavailable"}; effective='{run.ListCellValue("Allow Administrator account lockout", 2)}'; row status='{run.ListCellValue("Allow Administrator account lockout", 3)}'.");
                }
                else
                {
                    string lockoutEffective = run.ListCellValue("Allow Administrator account lockout", 2);
                    bool effectiveRemainsUnknown = lockoutOpened && lockoutEffective == "Unknown" &&
                        passwordFlags.AllowAdministratorLockout is null;
                    E2EResults.Note(
                        "secpol.shipping.lockout.allow-administrator-lockout-no-version-parity",
                        $"Capability={passwordFlags.AllowAdministratorLockoutSupport}; the supported-build gate does not authorize reading bit 0x8, so no Boolean parity was claimed.");
                    E2EResults.Record(
                        "secpol.shipping.lockout.allow-administrator-lockout-version-fallback",
                        effectiveRemainsUnknown,
                        $"Account Lockout Policy opened={lockoutOpened}; capability={passwordFlags.AllowAdministratorLockoutSupport}; independent value is absent={passwordFlags.AllowAdministratorLockout is null}; effective='{lockoutEffective}' (must remain Unknown).");
                }

                bool lockoutPropertiesOpened = lockoutOpened &&
                    run.SelectPolicyRow("Allow Administrator account lockout") &&
                    run.ClickProperties() &&
                    run.WaitForDialog("SecpolPropertyConfiguredValue", TimeSpan.FromSeconds(8));
                string lockoutConfigured = run.DialogValue("SecpolPropertyConfiguredValue");
                string lockoutPropertyEffective = run.DialogValue("SecpolPropertyEffectiveValue");
                bool lockoutChoiceVisible = run.DialogControlVisible("SecpolPropertyBooleanChoice");
                bool lockoutChoiceEnabled = run.DialogControlEnabled("SecpolPropertyBooleanChoice");
                bool lockoutRemoveVisible = run.DialogControlVisible("SecpolPropertyRemoveOverride");
                bool lockoutRemoveDisabled = !run.DialogControlEnabled("SecpolPropertyRemoveOverride");
                bool lockoutFirstDefinition = false;
                if (lockoutPropertiesOpened && lockoutConfigured == "No local GPO override")
                {
                    if (passwordFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
                        passwordFlags.Available && passwordFlags.AllowAdministratorLockout.HasValue)
                    {
                        lockoutFirstDefinition = lockoutPropertyEffective ==
                                (passwordFlags.AllowAdministratorLockout.Value ? "True" : "False") &&
                            lockoutChoiceVisible && lockoutChoiceEnabled &&
                            run.DialogSelectedItem("SecpolPropertyBooleanChoice").Length == 0 &&
                            !run.DialogButtonEnabled("SecpolPropertiesApply") &&
                            lockoutRemoveVisible && lockoutRemoveDisabled;
                    }
                    else if (passwordFlags.AllowAdministratorLockoutSupport == SecpolSamLockoutFlagSupport.Supported &&
                        passwordFlags.AccessDenied)
                    {
                        lockoutFirstDefinition = ContainsAccessDenial(lockoutPropertyEffective, run.DialogStatus) &&
                            !lockoutChoiceVisible &&
                            !run.DialogButtonEnabled("SecpolPropertiesApply") &&
                            lockoutRemoveVisible && lockoutRemoveDisabled;
                    }
                    else if (passwordFlags.AllowAdministratorLockoutSupport != SecpolSamLockoutFlagSupport.Supported ||
                        !passwordFlags.Available)
                    {
                        lockoutFirstDefinition = lockoutPropertyEffective == "Unknown" &&
                            !lockoutChoiceEnabled &&
                            !run.DialogButtonEnabled("SecpolPropertiesApply") &&
                            lockoutRemoveVisible && lockoutRemoveDisabled;
                    }
                }
                E2EResults.Record(
                    "secpol.shipping.lockout.allow-administrator-lockout-first-definition",
                    lockoutFirstDefinition,
                    $"Properties opened={lockoutPropertiesOpened}; configured='{lockoutConfigured}', effective='{lockoutPropertyEffective}'; support={passwordFlags.AllowAdministratorLockoutSupport}, native available/denied={passwordFlags.Available}/{passwordFlags.AccessDenied}; choice visible/enabled/selected='{lockoutChoiceVisible}/{lockoutChoiceEnabled}/{run.DialogSelectedItem("SecpolPropertyBooleanChoice")}', Apply enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}, Remove visible/enabled={lockoutRemoveVisible}/{run.DialogControlEnabled("SecpolPropertyRemoveOverride")}.");
                _ = run.ClickDialogButton("SecpolPropertiesCancel");
                _ = run.WaitForDialogGone("SecpolPropertyStatus", TimeSpan.FromSeconds(8));
                accountOpened = run.OpenPasswordPolicyFromTree() &&
                    run.WaitForRowsContaining("Enforce password history", TimeSpan.FromSeconds(8));
            }
            string[] accountRows = run.ListRows().ToArray();
            string[] accountHeaders = run.HeaderNames().ToArray();
            string configured = run.ListCellValue("Enforce password history", 1);
            string effective = run.ListCellValue("Enforce password history", 2);
            string accountRowStatus = run.ListCellValue("Enforce password history", 3);
            bool accountNativeUnavailable = passwordFlags.Unsupported &&
                (IsUnavailable(effective, accountRowStatus) || ContainsUnavailable(run.PageStatus));
            bool accountStateObserved = accountOpened &&
                accountRows.Contains("Enforce password history", StringComparer.Ordinal) &&
                accountHeaders.Contains("Local GPO override", StringComparer.Ordinal) &&
                accountHeaders.Contains("Effective", StringComparer.Ordinal) &&
                (MeaningfulConfiguredEffectiveState(configured, effective, accountRowStatus, run.PageStatus) || accountNativeUnavailable);
            E2EResults.Record(
                "secpol.shipping.account-provider-native-read",
                accountStateObserved,
                $"Executable='{Path.Combine(config.PublishDir, "BwcSecpol.exe")}', account page opened={accountOpened}; row present={accountRows.Contains("Enforce password history", StringComparer.Ordinal)}; headers=[{string.Join(" | ", accountHeaders)}], configured='{configured}', effective='{effective}', row status='{accountRowStatus}', page status='{run.PageStatus}'.");

            bool localPoliciesOpened = run.SelectTreeItem("Local Policies") &&
                run.WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], TimeSpan.FromSeconds(8));
            bool auditOpened = localPoliciesOpened && run.ActivateListRow("Audit Policy") &&
                run.WaitForPageTitle("Audit Policy", TimeSpan.FromSeconds(8)) &&
                run.WaitForRows(
                    [
                        "Audit account logon events",
                        "Audit account management",
                        "Audit directory service access",
                        "Audit logon events",
                        "Audit object access",
                        "Audit policy change",
                        "Audit privilege use",
                        "Audit process tracking",
                        "Audit system events",
                    ],
                    TimeSpan.FromSeconds(8));
            string auditConfigured = run.ListCellValue("Audit account logon events", 1);
            string auditEffective = run.ListCellValue("Audit account logon events", 2);
            string auditRowStatus = run.ListCellValue("Audit account logon events", 3);
            string[] auditHeaders = run.HeaderNames().ToArray();
            bool auditStateObserved = auditOpened &&
                auditHeaders.Contains("Local GPO override", StringComparer.Ordinal) &&
                auditHeaders.Contains("Effective (LSA)", StringComparer.Ordinal) &&
                run.PageStatus.Contains("SCENoApplyLegacyAuditPolicy", StringComparison.Ordinal) &&
                (MeaningfulPolicyState(auditEffective) || auditRowStatus.Contains("Access denied", StringComparison.OrdinalIgnoreCase));
            E2EResults.Record(
                "secpol.shipping.basic-audit-native-read",
                auditStateObserved,
                $"Basic Audit opened={auditOpened}; rows={run.ListRows().Count}; headers=[{string.Join(" | ", auditHeaders)}], configured='{auditConfigured}', LSA='{auditEffective}', row status='{auditRowStatus}', page status='{run.PageStatus}'.");

            bool rootRestored = run.SelectTreeItem("Security Settings") && run.WaitForRows(
                [
                    "Account Policies",
                    "Local Policies",
                    "Windows Defender Firewall with Advanced Security",
                    "Network List Manager Policies",
                    "Public Key Policies",
                    "Software Restriction Policies",
                    "Application Control Policies",
                    "IP Security Policies on Local Computer",
                    "Advanced Audit Policy Configuration",
                ],
                TimeSpan.FromSeconds(8));
            IReadOnlyDictionary<string, string[]> advancedGroups = ReadCapturedAuditGroups(config);
            bool advancedGroupsObserved = rootRestored;
            foreach ((string group, string[] expectedRows) in advancedGroups)
            {
                bool groupOpened = run.OpenAdvancedAuditGroup(group);
                string firstRow = expectedRows[0];
                string configuredValue = run.ListCellValue(firstRow, 1);
                string effectiveValue = run.ListCellValue(firstRow, 2);
                string rowStatus = run.ListCellValue(firstRow, 3);
                bool groupObserved = groupOpened && expectedRows.SequenceEqual(run.ListRows(), StringComparer.Ordinal) &&
                    run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal) &&
                    run.HeaderNames().Contains("Effective", StringComparer.Ordinal) &&
                    MeaningfulConfiguredEffectiveState(configuredValue, effectiveValue, rowStatus, run.PageStatus);
                advancedGroupsObserved &= groupObserved;
                E2EResults.Record(
                    $"secpol.shipping.advanced-audit.group.{group.Replace('/', '-').Replace(' ', '-').ToLowerInvariant()}",
                    groupObserved,
                    $"Group='{group}', opened={groupOpened}, expected rows={expectedRows.Length}, actual={run.ListRows().Count}; configured='{configuredValue}', effective='{effectiveValue}', status='{rowStatus}', page status='{run.PageStatus}'.");
            }
            E2EResults.Record(
                "secpol.shipping.advanced-audit.all-captured-groups",
                advancedGroupsObserved,
                $"Captured groups observed={advancedGroups.Count}; every group order and source state matched={advancedGroupsObserved}.");

            bool globalAuditOpened = run.OpenGlobalObjectAccessAudit();
            string globalConfigured = run.ListCellValue("File system", 1);
            string globalEffective = run.ListCellValue("File system", 2);
            string globalRowStatus = run.ListCellValue("File system", 3);
            bool globalStateObserved = globalAuditOpened &&
                run.ListRows().SequenceEqual(["File system", "Registry"], StringComparer.Ordinal) &&
                run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal) &&
                run.HeaderNames().Contains("Effective", StringComparer.Ordinal) &&
                MeaningfulConfiguredEffectiveState(globalConfigured, globalEffective, globalRowStatus, run.PageStatus);
            E2EResults.Record(
                "secpol.shipping.global-object-access-native-read",
                globalStateObserved,
                $"Global page opened={globalAuditOpened}; rows=[{string.Join(" | ", run.ListRows())}], configured='{globalConfigured}', effective='{globalEffective}', status='{globalRowStatus}', page status='{run.PageStatus}'.");

            bool firewallRootRestored = run.SelectTreeItem("Security Settings") && run.WaitForRows(
                [
                    "Account Policies",
                    "Local Policies",
                    "Windows Defender Firewall with Advanced Security",
                    "Network List Manager Policies",
                    "Public Key Policies",
                    "Software Restriction Policies",
                    "Application Control Policies",
                    "IP Security Policies on Local Computer",
                    "Advanced Audit Policy Configuration",
                ],
                TimeSpan.FromSeconds(8));
            bool firewallOpened = firewallRootRestored && run.OpenFirewallOverview();
            string[] profiles = run.ProfileRows().ToArray();
            string[] children = run.ListRows().ToArray();
            string profileConfigured = run.ProfileCellValue("Domain profile enabled", 1);
            string profileEffective = run.ProfileCellValue("Domain profile enabled", 2);
            string profileStatus = run.ProfileCellValue("Domain profile enabled", 3);
            bool firewallStateObserved = firewallOpened && profiles.Length == 9 &&
                profiles[0] == "Domain profile enabled" &&
                profiles[8] == "Public profile default outbound action" &&
                children.SequenceEqual(
                    ["Inbound Rules", "Outbound Rules", "Connection Security Rules"],
                    StringComparer.Ordinal) &&
                MeaningfulConfiguredEffectiveState(profileConfigured, profileEffective, profileStatus, run.PageStatus);
            E2EResults.Record(
                "secpol.shipping.firewall-provider-native-read",
                firewallStateObserved,
                $"Firewall overview opened={firewallOpened}; profiles={profiles.Length}; configured='{profileConfigured}', effective='{profileEffective}', row status='{profileStatus}', page status='{run.PageStatus}'; child rows=[{string.Join(" | ", children)}].");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Shipping Security Policy read-only smoke failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
#endif

#if !BWC_E2E
    private static bool CompareSamPasswordFlagCell(
        SecpolRun run,
        string caption,
        string checkName,
        SecpolSamPasswordFlagRead native,
        bool? expected)
    {
        bool settled = ControlTestSupport.WaitUntil(
            () => native.Available && expected.HasValue
                ? string.Equals(run.ListCellValue(caption, 2), expected.Value ? "True" : "False", StringComparison.Ordinal)
                : native.AccessDenied
                    ? ContainsAccessDenial(run.ListCellValue(caption, 2), run.ListCellValue(caption, 3))
                    : IsUnavailable(run.ListCellValue(caption, 2), run.ListCellValue(caption, 3)),
            TimeSpan.FromSeconds(8));
        string effective = run.ListCellValue(caption, 2);
        string status = run.ListCellValue(caption, 3);

        if (native.Available && expected.HasValue)
        {
            bool matches = settled && string.Equals(effective, expected.Value ? "True" : "False", StringComparison.Ordinal);
            E2EResults.Record(
                $"secpol.shipping.password-flags.{checkName}",
                matches,
                $"Native SAM value={expected.Value}; Effective cell='{effective}'; row status='{status}'; operation='{native.Operation}', status={FormatNativeStatus(native.NativeStatus)}.");
            return matches;
        }

        if (native.AccessDenied)
        {
            bool denied = settled && ContainsAccessDenial(effective, status);
            E2EResults.Record(
                $"secpol.shipping.password-flags.{checkName}-typed-denial",
                denied,
                $"SAM access was denied at '{native.Operation}' (status {FormatNativeStatus(native.NativeStatus)}); Effective cell='{effective}', row status='{status}'.");
            return denied;
        }

        bool unavailable = settled && IsUnavailable(effective, status);
        E2EResults.Record(
            $"secpol.shipping.password-flags.{checkName}-native-error-visible",
            unavailable,
            $"No parity comparison was possible: independent SAM read failed at '{native.Operation}' (status {FormatNativeStatus(native.NativeStatus)}, failure='{native.Failure ?? string.Empty}'); Effective cell='{effective}', row status='{status}'.");
        E2EResults.Note(
            $"secpol.shipping.password-flags.{checkName}-unverified",
            "The independent SAM query did not return a value; this row was not compared for Boolean parity.");
        return unavailable;
    }

    private static bool ContainsAccessDenial(string effective, string status) =>
        effective.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("denied", StringComparison.OrdinalIgnoreCase);

    private static bool IsUnavailable(string effective, string status) =>
        ContainsUnavailable(effective) || ContainsUnavailable(status);

    private static bool ContainsUnavailable(string value) =>
        value.Contains("unknown", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("unavailable", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("read failed", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("not applicable", StringComparison.OrdinalIgnoreCase);

    private static string FormatNativeStatus(uint? status) => status.HasValue ? $"0x{status.Value:X8}" : "unavailable";

    private static bool MeaningfulConfiguredEffectiveState(
        string configured,
        string effective,
        string rowStatus,
        string pageStatus) =>
        (MeaningfulPolicyState(configured) && MeaningfulPolicyState(effective)) ||
        rowStatus.Contains("Access denied", StringComparison.OrdinalIgnoreCase) ||
        pageStatus.Contains("Access denied", StringComparison.OrdinalIgnoreCase);
#endif

    private static bool MeaningfulPolicyState(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
        !value.Equals("Unavailable", StringComparison.OrdinalIgnoreCase) &&
        !value.Equals("Read failed", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, string[]> ReadCapturedAuditGroups(E2EConfig config)
    {
        string path = Path.Combine(
            config.RepoRoot,
            "docs",
            "parity",
            "oracle",
            "secpol",
            "audit-subcategories.json");
        using JsonDocument capture = JsonDocument.Parse(File.ReadAllBytes(path));
        return capture.RootElement.GetProperty("rows")
            .EnumerateArray()
            .Where(row => row.GetProperty("match").GetBoolean())
            .GroupBy(row => row.GetProperty("classicCategory").GetString()!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Select(row => row.GetProperty("classicCaption").GetString()!).ToArray(),
                StringComparer.Ordinal);
    }
}

internal sealed partial class SecpolRun : IDisposable
{
    internal const string RootId = "SecpolRoot";
    internal const string TreeId = "SecpolTree";
    internal const string ListId = "SecpolList";
    internal const string OverviewListId = "SecpolProfileOverview";

    private const string ExeName = "BwcSecpol.exe";

    private SecpolRun(AppSession session)
    {
        Session = session;
    }

    internal AppSession Session { get; }

    internal string PageTitle => Session.Find("SecpolPageTitle")?.Name ?? string.Empty;

    internal string PageStatus => Session.Find("SecpolPageStatus")?.Name ?? string.Empty;

    internal static SecpolRun Open(
        string? fixturePath = null,
        string? fixtureDataRoot = null,
        IReadOnlyDictionary<string, string>? additionalEnvironment = null)
    {
        ControlTestSupport.PrepareDpi();
        E2EConfig config = GuiGate.Config;
        string exePath = Path.Combine(config.PublishDir, ExeName);
        if (!File.Exists(exePath))
        {
            throw new FileNotFoundException(
                $"The Security Policy executable was not found. Publish it to '{config.PublishDir}' before running this E2E case.",
                exePath);
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        if (fixturePath is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fixtureDataRoot);
            environment[E2EConfig.DataRootEnvironmentVariable] = fixtureDataRoot;
            environment["BWC_E2E_SECPOL_FIXTURE_PATH"] = fixturePath;
            environment["BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE"] = string.Empty;
            environment["BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED"] = string.Empty;
            environment["BWC_E2E_SECPOL_SACL_PICKER_RESULT"] = string.Empty;
            environment["BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT"] = string.Empty;
        }

        if (additionalEnvironment is not null)
        {
            foreach ((string key, string value) in additionalEnvironment)
            {
                environment[key] = value;
            }
        }

        var session = new AppSession(config, exePath, environment: environment.Count == 0 ? null : environment);
        var run = new SecpolRun(session);
        try
        {
            _ = session.WaitForElement(RootId, TimeSpan.FromSeconds(20));
            _ = session.WaitForElement(TreeId, TimeSpan.FromSeconds(5));
            _ = session.WaitForElement(ListId, TimeSpan.FromSeconds(5));
            return run;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    internal IReadOnlyList<string> ListRows()
    {
        AutomationElement? list = Session.Find(ListId);
        return list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .Select(item => item.Name ?? string.Empty)
            .Where(name => name.Length > 0)
            .ToArray() ?? [];
    }

    internal IReadOnlyList<string> HeaderNames() => new[]
    {
        Session.Find("ConsoleListHeader_policy")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_configured")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_effective")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_description")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_assigned")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_last-modified")?.Name ?? string.Empty,
    }.Where(name => name.Length > 0).ToArray();

    internal bool ActivateListRow(string name)
    {
        AutomationElement? list = Session.Find(ListId);
        AutomationElement? row = list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.Ordinal));
        if (row?.Patterns.Invoke.IsSupported != true)
        {
            return false;
        }

        row.Patterns.Invoke.Pattern.Invoke();
        return true;
    }

    internal bool IsTreeItemSelected(string name)
    {
        AutomationElement? tree = Session.Find(TreeId);
        AutomationElement? item = tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .FirstOrDefault(element => string.Equals(element.Name, name, StringComparison.Ordinal));
        return item?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
    }

    internal bool SelectTreeItem(string name)
    {
        AutomationElement? tree = Session.Find(TreeId);
        AutomationElement? item = tree?.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
            .FirstOrDefault(element => string.Equals(element.Name, name, StringComparison.Ordinal));
        if (item?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        item.Patterns.SelectionItem.Pattern.Select();
        return true;
    }

    internal bool HasEnabledApplyButton() => Session.Window
        .FindAllDescendants(cf => cf.ByControlType(ControlType.Button).And(cf.ByName("Apply")))
        .Any(button => button.IsEnabled);

    internal bool WaitForRows(IReadOnlyList<string> expected, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => expected.SequenceEqual(ListRows(), StringComparer.Ordinal),
            timeout);

    internal bool WaitForPageTitle(string expected, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => string.Equals(PageTitle, expected, StringComparison.Ordinal),
            timeout);

    public void Dispose()
    {
        Session.Close();
        Session.Dispose();
        _dialogAutomation.Dispose();
    }
}
