using System.Collections.Immutable;
using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.SecurityTemplates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Captured Security Options inventory and editor acceptance against an isolated Machine GPO.</summary>
[TestClass]
public sealed class SecpolSecurityOptionsTests
{
    private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_ShowsAll106RowsInClassicOrderAndIndependentSources()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        SecpolSecurityOptionsFixture fixture = SecpolSecurityOptionsFixture.Create(
            config.RepoRoot,
            config.DataRootFor("secpol-security-options-inventory"));
        (string[] expectedRows, string[] expectedSections) = SecpolSecurityOptionsFixture.ReadExpectedRows(config.RepoRoot);

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenSecurityOptions();
            string[] actualRows = run.ReadAllSecurityOptionRows().ToArray();
            bool exactInventory = opened && actualRows.SequenceEqual(expectedRows, StringComparer.Ordinal);
            string mismatches = string.Join("; ", Enumerable.Range(0, Math.Min(expectedRows.Length, actualRows.Length))
                .Where(index => !string.Equals(expectedRows[index], actualRows[index], StringComparison.Ordinal))
                .Take(5)
                .Select(index => $"{index}: expected=<{expectedRows[index]}> actual=<{actualRows[index]}>") );
            E2EResults.Record(
                "secpol.security-options.inventory-106-classic-order",
                exactInventory && expectedRows.Length == 106 && expectedSections.Length == 106 &&
                    expectedSections.Count(section => section == "Registry Values") == 100 &&
                    expectedSections.Count(section => section == "System Access") == 6,
                $"Opened={opened}; expected/actual rows={expectedRows.Length}/{actualRows.Length}; first='{actualRows.FirstOrDefault()}', last='{actualRows.LastOrDefault()}'; mismatches=[{mismatches}].");

            string[] headers = run.HeaderNames().ToArray();
            E2EResults.Record(
                "secpol.security-options.configured-effective-columns",
                headers.SequenceEqual(["Policy", "Local GPO override", "Effective"], StringComparer.Ordinal),
                $"Columns=[{string.Join(" | ", headers)}].");

            const string choiceCaption = "Accounts: Block Microsoft accounts";
            string configuredChoice = run.ListCellValue(choiceCaption, 1);
            string effectiveChoice = run.ListCellValue(choiceCaption, 2);
            E2EResults.Record(
                "secpol.security-options.configured-and-effective-are-independent",
                !string.IsNullOrWhiteSpace(configuredChoice) && !string.IsNullOrWhiteSpace(effectiveChoice) &&
                    !string.Equals(configuredChoice, effectiveChoice, StringComparison.Ordinal),
                $"'{choiceCaption}' configured/effective='{configuredChoice}'/'{effectiveChoice}'.");

            string samLogoff = run.ListCellValue("Network security: Force logoff when logon hours expire", 2);
            string smbLogoff = run.ListCellValue("Microsoft network server: Disconnect clients when logon hours expire", 2);
            E2EResults.Record(
                "secpol.security-options.sam-and-smb-logoff-sources-remain-distinct",
                samLogoff.Contains("Forever", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(smbLogoff, "True", StringComparison.Ordinal) &&
                    !string.Equals(samLogoff, smbLogoff, StringComparison.Ordinal),
                $"SAM force-logoff interval='{samLogoff}'; SMB EnableForcedLogoff='{smbLogoff}'.");

            const string deniedCaption = "Network access: Allow anonymous SID/Name translation";
            string deniedStatus = run.ListCellValue(deniedCaption, 3);
            E2EResults.Record(
                "secpol.security-options.native-error-remains-visible",
                deniedStatus.Contains("5", StringComparison.Ordinal) &&
                    (deniedStatus.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
                     deniedStatus.Contains("error", StringComparison.OrdinalIgnoreCase)),
                $"'{deniedCaption}' row status='{deniedStatus}'.");
        }

        AssertNoFailuresSince(checkStart, "Security Options did not match the captured row and source contract.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_UsesScopedEditorsAndPreservesNativeEncoding()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        SecpolSecurityOptionsFixture fixture = SecpolSecurityOptionsFixture.Create(
            config.RepoRoot,
            config.DataRootFor("secpol-security-options-editors"));

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool opened = run.OpenSecurityOptions();
            bool sparseChoiceOpened = opened && run.SelectPolicyRow("Accounts: Block Microsoft accounts")
                && run.ClickProperties() && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout);
            string[] sparseChoices = run.DialogComboNames("SecpolPropertyEnumValue").ToArray();
            bool sparseChoice = sparseChoiceOpened && sparseChoices.SequenceEqual(
                ["This policy is disabled", "Users can't add Microsoft accounts", "Users can't add or log on with Microsoft accounts"],
                StringComparer.Ordinal);
            bool sparseChoiceApplied = sparseChoice && run.SetDialogEnum(
                    "SecpolPropertyEnumValue",
                    "Users can't add or log on with Microsoft accounts")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool dwordEncodingPreserved = fixture.ReadConfigured(SecpolSecurityOptionsFixture.NoConnectedUserKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: 3 };
            E2EResults.Record(
                "secpol.security-options.sparse-choice-keeps-dword-value",
                sparseChoiceApplied && dwordEncodingPreserved,
                $"Choices=[{string.Join(" | ", sparseChoices)}]; persisted DWORD={((SecurityTemplateRegistryValue?)fixture.ReadConfigured(SecpolSecurityOptionsFixture.NoConnectedUserKey).Value)?.DwordValue}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            const string flagsCaption = "Network security: Minimum session security for NTLM SSP based (including secure RPC) clients";
            bool flagsOpened = run.SelectPolicyRow(flagsCaption) && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyFlag_524288", DialogTimeout);
            bool knownFlagsPresent = flagsOpened && run.DialogToggleValue("SecpolPropertyFlag_524288")
                && run.DialogToggleValue("SecpolPropertyFlag_536870912")
                && run.DialogValue("SecpolPropertyUnknownBits").Contains("1", StringComparison.Ordinal);
            bool flagsApplied = knownFlagsPresent && run.SetDialogToggle("SecpolPropertyFlag_524288", false)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool unknownBitsPreserved = fixture.ReadConfigured(SecpolSecurityOptionsFixture.NtlmMinimumClientKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: 0x20000001 };
            E2EResults.Record(
                "secpol.security-options.flag-mask-preserves-unknown-bits",
                flagsApplied && unknownBitsPreserved,
                $"Flags rendered={knownFlagsPresent}; persisted DWORD=0x{((SecurityTemplateRegistryValue?)fixture.ReadConfigured(SecpolSecurityOptionsFixture.NtlmMinimumClientKey).Value)?.DwordValue:X8}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool binaryRowSelected = run.SelectPolicyRow("Audit: Audit the use of Backup and Restore privilege");
            bool binaryPropertiesClicked = binaryRowSelected && run.ClickProperties();
            bool binaryOpened = binaryPropertiesClicked && run.WaitForDialog("SecpolPropertyBooleanValue", DialogTimeout);
            bool binaryApplied = binaryOpened && run.SetDialogToggle("SecpolPropertyBooleanValue", false)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool binaryKindPreserved = fixture.ReadConfigured(SecpolSecurityOptionsFixture.FullPrivilegeAuditingKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.Binary } value &&
                value.BinaryValue.SequenceEqual(new byte[] { 0x00 });
            E2EResults.Record(
                "secpol.security-options.binary-boolean-keeps-binary-kind",
                binaryApplied && binaryKindPreserved,
                $"Row selected={binaryRowSelected}; Properties clicked={binaryPropertiesClicked}; Boolean editor opened={binaryOpened}; binary payload=[{string.Join(",", ((SecurityTemplateRegistryValue?)fixture.ReadConfigured(SecpolSecurityOptionsFixture.FullPrivilegeAuditingKey).Value)?.BinaryValue.ToArray() ?? Array.Empty<byte>())}].");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool textNumberOpened = run.SelectPolicyRow("Interactive logon: Number of previous logons to cache (in case domain controller is not available)")
                && run.ClickProperties() && run.WaitForDialog("SecpolPropertyStringValue", DialogTimeout);
            bool textNumberApplied = textNumberOpened && run.DialogValue("SecpolPropertyStringValue") == "25"
                && run.SetDialogValue("SecpolPropertyStringValue", "26")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool stringEncodingPreserved = fixture.ReadConfigured(SecpolSecurityOptionsFixture.CachedLogonsCountKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.String, Text: "26" };
            E2EResults.Record(
                "secpol.security-options.string-backed-number-keeps-string-kind",
                textNumberApplied && stringEncodingPreserved,
                $"Text editor opened={textNumberOpened}; persisted string='{((SecurityTemplateRegistryValue?)fixture.ReadConfigured(SecpolSecurityOptionsFixture.CachedLogonsCountKey).Value)?.Text}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool textEnumOpened = run.SelectPolicyRow("Devices: Allowed to format and eject removable media")
                && run.ClickProperties() && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout);
            bool textEnumApplied = textEnumOpened && run.SetDialogEnum(
                    "SecpolPropertyEnumValue",
                    "Administrators and Interactive Users")
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool stringEnumEncodingPreserved = fixture.ReadConfigured(SecpolSecurityOptionsFixture.AllocateDasdKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.String, Text: "2" };
            E2EResults.Record(
                "secpol.security-options.string-backed-enum-keeps-string-kind",
                textEnumApplied && stringEnumEncodingPreserved,
                $"String enum editor opened={textEnumOpened}; persisted='{((SecurityTemplateRegistryValue?)fixture.ReadConfigured(SecpolSecurityOptionsFixture.AllocateDasdKey).Value)?.Text}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool literalEmptyOpened = run.SelectPolicyRow("Interactive logon: Message title for users attempting to log on")
                && run.ClickProperties() && run.WaitForDialog("SecpolPropertyStringValue", DialogTimeout);
            SecurityTemplateEntry emptyEntry = fixture.ReadConfigured(SecpolSecurityOptionsFixture.LegalNoticeCaptionKey);
            E2EResults.Record(
                "secpol.security-options.literal-empty-differs-from-absence",
                literalEmptyOpened && emptyEntry.OverridePresent &&
                    emptyEntry.Value is SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.String, Text: "" } &&
                    fixture.ReadConfigured(SecpolSecurityOptionsFixture.AbsentMultiStringKey).OverridePresent == false,
                $"Literal empty present={emptyEntry.OverridePresent}; value='{((SecurityTemplateRegistryValue?)emptyEntry.Value)?.Text}'; other list absent={fixture.ReadConfigured(SecpolSecurityOptionsFixture.AbsentMultiStringKey).OverridePresent == false}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool multilineOpened = run.SelectPolicyRow("Interactive logon: Message text for users attempting to log on")
                && run.ClickProperties() && run.WaitForDialog("SecpolPropertyStringValue", DialogTimeout);
            string multiline = run.DialogValue("SecpolPropertyStringValue");
            E2EResults.Record(
                "secpol.security-options.multiline-order-preserved-on-cancel",
                multilineOpened && multiline.Contains("First line", StringComparison.Ordinal) &&
                    multiline.IndexOf("First line", StringComparison.Ordinal) < multiline.IndexOf("Second line", StringComparison.Ordinal),
                $"Multiline editor preserved ordered lines='{multiline.Replace(Environment.NewLine, " | ", StringComparison.Ordinal)}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool orderedListRowSelected = run.SelectPolicyRow("Network access: Named Pipes that can be accessed anonymously");
            bool orderedListPropertiesClicked = orderedListRowSelected && run.ClickProperties();
            bool orderedListOpened = orderedListPropertiesClicked && run.WaitForDialog("SecpolPropertyStringList", DialogTimeout);
            string[] listItems = run.DialogListItems("SecpolPropertyStringList").ToArray();
            E2EResults.Record(
                "secpol.security-options-multistring-order-preserved",
                orderedListOpened && listItems.SequenceEqual(["pipe-z", "pipe-a"], StringComparer.Ordinal),
                $"Row selected={orderedListRowSelected}; Properties clicked={orderedListPropertiesClicked}; editor opened={orderedListOpened}; multi-string editor items=[{string.Join(" | ", listItems)}].");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            const string missingNativeValueCaption = "Network access: Shares that can be accessed anonymously";
            string missingConfigured = run.ListCellValue(missingNativeValueCaption, 1);
            string missingEffective = run.ListCellValue(missingNativeValueCaption, 2);
            string missingStatus = run.ListCellValue(missingNativeValueCaption, 3);
            bool missingValueIsUnknown = missingConfigured.Contains("No local GPO override", StringComparison.OrdinalIgnoreCase)
                && missingEffective.Contains("Unknown", StringComparison.OrdinalIgnoreCase)
                && missingStatus.Contains("Unknown", StringComparison.OrdinalIgnoreCase)
                && !missingStatus.Contains("error", StringComparison.OrdinalIgnoreCase)
                && !missingStatus.Contains("denied", StringComparison.OrdinalIgnoreCase);
            bool missingValueEditorOpened = run.SelectPolicyRow(missingNativeValueCaption)
                && run.ClickProperties() && run.WaitForDialog("SecpolPropertyStringList", DialogTimeout);
            bool missingValueStaged = missingValueEditorOpened
                && run.SetDialogValue("SecpolPropertyStringListNewValue", "share-e2e")
                && run.ClickDialogButton("SecpolPropertyStringListAdd")
                && run.DialogListItems("SecpolPropertyStringList").SequenceEqual(["share-e2e"], StringComparer.Ordinal);
            bool missingValueEditApplied = missingValueStaged
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            SecurityTemplateEntry missingValueOverride = fixture.ReadConfigured(SecpolSecurityOptionsFixture.AbsentMultiStringKey);
            bool missingValueOverrideSaved = missingValueOverride.Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.MultiString } savedList &&
                savedList.MultiStringValue.SequenceEqual(["share-e2e"], StringComparer.Ordinal);
            bool unknownEffectiveDidNotBlockEdit = missingValueEditApplied && missingValueOverrideSaved
                && run.DialogValue("SecpolPropertyEffectiveValue").Contains("Unknown", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.security-options.absent-native-value-is-unknown-and-local-override-remains-editable",
                missingValueIsUnknown && unknownEffectiveDidNotBlockEdit,
                $"Configured/effective/status='{missingConfigured}'/'{missingEffective}'/'{missingStatus}'; staged={missingValueStaged}; applied={missingValueEditApplied}; override persisted={missingValueOverrideSaved}; effective remains='{run.DialogValue("SecpolPropertyEffectiveValue")}'.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            const string principalCaption = "User Account Control: Allow remote logon with elevated privileges for specified domain users and groups when Administrator protection is enabled";
            bool principalOpened = run.SelectPolicyRow(principalCaption) && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyPrincipalList", DialogTimeout);
            string[] principalsBefore = run.DialogListItems("SecpolPropertyPrincipalList").ToArray();
            bool principalStaged = principalOpened && principalsBefore.SequenceEqual(
                    [@"BWC-E2E\UnresolvedGroup"],
                    StringComparer.Ordinal)
                && run.ClickDialogButton("SecpolPropertyPrincipalAdd");
            string[] principalsAfter = run.DialogListItems("SecpolPropertyPrincipalList").ToArray();
            bool principalApplied = principalStaged && principalsAfter.SequenceEqual(
                    [@"BWC-E2E\UnresolvedGroup", "S-1-5-21-111-222-333-1002"],
                    StringComparer.Ordinal)
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool principalIdentityAndOrderPreserved = fixture.ReadConfigured(SecpolSecurityOptionsFixture.RemoteAdminAllowListKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.MultiString } principalValue &&
                principalValue.MultiStringValue.SequenceEqual(
                    [@"BWC-E2E\UnresolvedGroup", "S-1-5-21-111-222-333-1002"],
                    StringComparer.Ordinal);
            E2EResults.Record(
                "secpol.security-options.principal-picker-retains-unresolved-name-and-sid-order",
                principalApplied && principalIdentityAndOrderPreserved,
                $"Principal picker kept the unresolved name before the selected SID and preserved the same order in storage={principalIdentityAndOrderPreserved}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            (string Caption, string Unit)[] unitRows =
            [
                ("Domain member: Maximum machine account password age", "days"),
                ("Interactive logon: Machine account lockout threshold", "invalid logon attempts"),
                ("Interactive logon: Machine inactivity limit", "seconds"),
                ("Interactive logon: Number of previous logons to cache (in case domain controller is not available)", "logons"),
                ("Interactive logon: Prompt user to change password before expiration", "days"),
                ("Microsoft network server: Amount of idle time required before suspending session", "minutes"),
            ];
            foreach ((string caption, string unit) in unitRows)
            {
                bool unitRowSelected = run.SelectPolicyRow(caption);
                bool unitPropertiesClicked = unitRowSelected && run.ClickProperties();
                bool unitOpened = unitPropertiesClicked && run.WaitForDialog("SecpolPropertyDisplayUnit", DialogTimeout);
                bool unitMatched = unitOpened && run.DialogValue("SecpolPropertyDisplayUnit") == unit;
                E2EResults.Record(
                    "secpol.security-options.display-unit." + unit,
                    unitMatched,
                    $"'{caption}' selected={unitRowSelected}, Properties clicked={unitPropertiesClicked}, editor opened={unitOpened}; unit='{run.DialogValue("SecpolPropertyDisplayUnit")}', expected='{unit}'.");
                _ = run.ClickDialogButton("SecpolPropertiesCancel");
            }
        }

        AssertNoFailuresSince(checkStart, "A Security Options editor changed the captured native encoding or value semantics.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_UsesBothDaclPickersAndRejectsStaleEdits()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        SecpolSecurityOptionsFixture fixture = SecpolSecurityOptionsFixture.Create(
            config.RepoRoot,
            config.DataRootFor("secpol-security-options-dacl-stale"));
        string expectedDacl = "O:SYG:SYD:(A;;GA;;;SY)(A;;GR;;;BU)";

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.Environment))
        {
            bool firstPicker = run.OpenSecurityOptions()
                && run.SelectPolicyRow("Domain controller: Allow computer account re-use during domain join")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyDaclPreview", DialogTimeout)
                && run.DialogValue("SecpolPropertyEditorVariant") == "DaclSecurityDescriptor"
                && run.ClickDialogButton("SecpolPropertyEditDacl");
            bool firstApplied = firstPicker && run.DialogValue("SecpolPropertyDaclPreview") == expectedDacl
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool firstEncoding = fixture.ReadConfigured(SecpolSecurityOptionsFixture.ComputerAccountReuseAllowListKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.String, Text: var dacl } && dacl == expectedDacl;
            E2EResults.Record(
                "secpol.security-options.computer-reuse-uses-dacl-picker-and-string-sddl",
                firstApplied && firstEncoding,
                $"Picker opened={firstPicker}; String SDDL persisted={firstEncoding}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            bool secondRowSelected = run.SelectPolicyRow("Domain controller: Allow vulnerable Netlogon secure channel connections");
            SecurityTemplateRegistryValue? secondBeforeValue = fixture.ReadConfigured(SecpolSecurityOptionsFixture.VulnerableChannelAllowListKey).Value
                as SecurityTemplateRegistryValue;
            bool secondBeforeDiffers = secondBeforeValue is { Kind: SecurityTemplateRegistryValueKind.String } &&
                !string.Equals(secondBeforeValue.Text, expectedDacl, StringComparison.Ordinal);
            bool secondPropertiesClicked = secondRowSelected && run.ClickProperties();
            bool secondSheetOpened = secondPropertiesClicked && run.WaitForDialog("SecpolPropertyDaclPreview", DialogTimeout);
            bool secondDaclEditor = secondSheetOpened && run.DialogValue("SecpolPropertyEditorVariant") == "DaclSecurityDescriptor";
            bool secondPicker = secondDaclEditor && run.ClickDialogButton("SecpolPropertyEditDacl");
            bool secondPreviewMatches = secondPicker && run.DialogValue("SecpolPropertyDaclPreview") == expectedDacl;
            bool secondApplyClicked = secondPreviewMatches && run.ClickDialogButton("SecpolPropertiesApply");
            bool secondStatusObserved = secondApplyClicked && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool secondApplied = secondPreviewMatches && secondStatusObserved;
            bool secondEncoding = fixture.ReadConfigured(SecpolSecurityOptionsFixture.VulnerableChannelAllowListKey).Value is
                SecurityTemplateRegistryValue { Kind: SecurityTemplateRegistryValueKind.String, Text: var secondDacl } && secondDacl == expectedDacl;
            E2EResults.Record(
                "secpol.security-options-vulnerable-netlogon-uses-distinct-dacl-picker",
                secondBeforeDiffers && secondApplied && secondEncoding,
                $"Selected={secondRowSelected}; initial SDDL differs={secondBeforeDiffers}; Properties clicked={secondPropertiesClicked}; sheet={secondSheetOpened}; DACL editor={secondDaclEditor}; native picker={secondPicker}; preview matches={secondPreviewMatches}; Apply clicked={secondApplyClicked}; status observed={secondStatusObserved}; String SDDL persisted={secondEncoding}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");

            string beforeStaleTemplateHash = fixture.TemplateSha256();
            string beforeStaleGptIniHash = fixture.GptIniSha256();
            SecurityTemplateRegistryValue? beforeStaleValue = fixture.ReadConfigured(SecpolSecurityOptionsFixture.NoConnectedUserKey).Value
                as SecurityTemplateRegistryValue;
            bool beforeStaleIsExpected = beforeStaleValue is
                { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: 1 };
            bool staged = run.SelectPolicyRow("Accounts: Block Microsoft accounts") && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout)
                && run.SetDialogEnum("SecpolPropertyEnumValue", "Users can't add or log on with Microsoft accounts");
            fixture.SetExternalOverride(
                SecpolSecurityOptionsFixture.NoConnectedUserNativeKey,
                SecurityTemplateRegistryValue.Dword(0));
            string afterExternalTemplateHash = fixture.TemplateSha256();
            string afterExternalGptIniHash = fixture.GptIniSha256();
            SecurityTemplateRegistryValue? afterExternalValue = fixture.ReadConfigured(SecpolSecurityOptionsFixture.NoConnectedUserKey).Value
                as SecurityTemplateRegistryValue;
            bool externalChangeWasWritten = beforeStaleTemplateHash != afterExternalTemplateHash &&
                afterExternalValue is { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: 0 };
            bool staleApplyClicked = staged && run.ClickDialogButton("SecpolPropertiesApply");
            bool staleStatusObserved = staleApplyClicked && run.WaitForDialogStatus("changed since it was read", DialogTimeout);
            string afterStaleApplyTemplateHash = fixture.TemplateSha256();
            string afterStaleApplyGptIniHash = fixture.GptIniSha256();
            SecurityTemplateRegistryValue? afterStaleApplyValue = fixture.ReadConfigured(SecpolSecurityOptionsFixture.NoConnectedUserKey).Value
                as SecurityTemplateRegistryValue;
            bool externalValuePreserved = externalChangeWasWritten &&
                afterExternalValue is { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: 0 } &&
                afterStaleApplyValue is { Kind: SecurityTemplateRegistryValueKind.Dword, DwordValue: 0 } &&
                afterExternalTemplateHash == afterStaleApplyTemplateHash &&
                afterExternalGptIniHash == afterStaleApplyGptIniHash;
            bool staleRefused = beforeStaleIsExpected && staleStatusObserved && externalValuePreserved;
            E2EResults.Record(
                "secpol.security-options.stale-external-change-is-preserved",
                staleRefused,
                $"Initial DWORD={beforeStaleValue?.DwordValue}; initial baseline verified={beforeStaleIsExpected}; staged={staged}; external DWORD={afterExternalValue?.DwordValue}; Registry.pol hash changed={beforeStaleTemplateHash != afterExternalTemplateHash}; gpt.ini hash changed={beforeStaleGptIniHash != afterExternalGptIniHash}; Apply clicked={staleApplyClicked}; stale status observed={staleStatusObserved}; post-refusal DWORD={afterStaleApplyValue?.DwordValue}; Registry.pol unchanged after refusal={afterExternalTemplateHash == afterStaleApplyTemplateHash}; gpt.ini unchanged after refusal={afterExternalGptIniHash == afterStaleApplyGptIniHash}; external value preserved={externalValuePreserved}; stale edit refused={staleRefused}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        var nativeEnvironment = new Dictionary<string, string>(fixture.Environment, StringComparer.Ordinal)
        {
            [SecpolSecurityOptionsFixture.PrincipalPickerResultEnvironmentVariable] = string.Empty,
            [SecpolSecurityOptionsFixture.DaclPickerResultEnvironmentVariable] = string.Empty,
        };
        using (SecpolRun native = SecpolRun.Open(additionalEnvironment: nativeEnvironment))
        {
            const string principalCaption = "User Account Control: Allow remote logon with elevated privileges for specified domain users and groups when Administrator protection is enabled";
            string principalTemplateBefore = fixture.TemplateSha256();
            string principalGptIniBefore = fixture.GptIniSha256();
            bool principalSheetOpened = native.OpenSecurityOptions()
                && native.SelectPolicyRow(principalCaption)
                && native.ClickProperties()
                && native.WaitForDialog("SecpolPropertyPrincipalList", DialogTimeout);
            string[] principalRowsBeforeNative = native.DialogListItems("SecpolPropertyPrincipalList").ToArray();
            nint principalSheetHandle = native.CaptureDialogWindowContaining(
                "SecpolPropertyStatus",
                out string principalSheetCaptureDetails);
            bool principalMainModal = principalSheetHandle != 0 && !native.IsMainWindowEnabled;
            bool principalPickerStarted = principalSheetOpened && principalSheetHandle != 0 &&
                native.StartDialogButtonInvoke("SecpolPropertyPrincipalAdd");
            SecpolRun.NativePropertiesChildDialogObservation principalPicker = principalPickerStarted
                ? native.WaitForNativeChildDialog(principalSheetHandle, TimeSpan.FromSeconds(10))
                : native.ObserveNativeChildDialog(principalSheetHandle);
            bool principalPickerShown = principalPicker.CandidateCount > 0;
            bool principalPickerOwnerCorrect = principalPickerShown && principalPicker.CandidateCount == 1 &&
                principalPicker.NativeDialogHandle != 0 && principalPicker.NativeDialogProcessMatches &&
                principalPicker.NativeDialogClass == "#32770" && principalPicker.NativeDialogVisible && principalPicker.NativeDialogEnabled &&
                principalPicker.PropertiesWindowHandle == principalSheetHandle &&
                principalPicker.DirectOwnerHandle == principalSheetHandle && principalPicker.OwnerChainContainsProperties;
            bool principalSheetDisabled = principalPickerShown && principalPicker.NativeDialogHandle != 0 && !principalPicker.PropertiesWindowEnabled;
            bool principalMainDisabled = principalPickerShown && !principalPicker.MainWindowEnabled;
            bool principalPickerCancelled = principalPickerShown && native.CancelObservedNativeChildDialog(principalPicker, TimeSpan.FromSeconds(5));
            SecpolRun.NativePropertiesChildDialogObservation principalAfterCancel = native.ObserveNativeChildDialog(principalSheetHandle);
            bool noPrincipalNativeDialogRemains = principalAfterCancel.CandidateCount == 0;
            if (principalPickerShown && !noPrincipalNativeDialogRemains)
            {
                E2EResults.Record(
                    "secpol.security-options.native-principal-picker-closed-before-uia",
                    false,
                    $"The native principal picker remained visible after targeted Cancel; {principalAfterCancel.Diagnostic}");
                throw new AssertFailedException("The native principal picker remains open; the test will not query UIA while it is modal.");
            }
            bool principalUnavailable = principalSheetOpened && principalPickerStarted && !principalPickerShown &&
                native.DialogStatus.Contains("unavailable", StringComparison.OrdinalIgnoreCase);
            bool principalSheetRestored = native.IsUserRightsPropertiesWindowEnabled(principalSheetHandle);
            string[] principalRowsAfterCancel = native.DialogListItems("SecpolPropertyPrincipalList").ToArray();
            bool principalNoStaging = principalRowsBeforeNative.SequenceEqual(principalRowsAfterCancel, StringComparer.Ordinal) &&
                native.DialogControlDisabled("SecpolPropertiesApply");
            bool principalSandboxUnchanged = fixture.TemplateSha256() == principalTemplateBefore &&
                fixture.GptIniSha256() == principalGptIniBefore;
            bool principalNativeOutcomeSafe = principalUnavailable
                ? principalSheetOpened && principalMainModal && principalSheetRestored && principalNoStaging && principalSandboxUnchanged
                : principalPickerCancelled && principalSheetDisabled && principalMainDisabled && principalMainModal &&
                    principalSheetRestored && principalNoStaging && principalSandboxUnchanged;
            E2EResults.Record(
                "secpol.security-options.native-principal-picker-is-owned-by-properties-sheet",
                principalUnavailable || principalPickerOwnerCorrect,
                $"Sheet opened={principalSheetOpened}; sheet HWND=0x{principalSheetHandle.ToInt64():X}; " +
                    $"picker HWND=0x{principalPicker.NativeDialogHandle.ToInt64():X}; direct owner=0x{principalPicker.DirectOwnerHandle.ToInt64():X}; " +
                    $"owner chain includes sheet={principalPicker.OwnerChainContainsProperties}; unavailable={principalUnavailable}; " +
                    $"marker captured before launch: {principalSheetCaptureDetails}; visible/enabled={principalPicker.NativeDialogVisible}/{principalPicker.NativeDialogEnabled}; " +
                    $"no native dialog remains after Cancel={noPrincipalNativeDialogRemains}; {principalPicker.Diagnostic}");
            E2EResults.Record(
                "secpol.security-options.native-principal-cancel-restores-sheet-without-staging",
                principalNativeOutcomeSafe,
                $"Main modal before picker={principalMainModal}; sheet disabled={principalSheetDisabled}; main disabled={principalMainDisabled}; " +
                    $"cancelled={principalPickerCancelled}; sheet restored={principalSheetRestored}; no staging={principalNoStaging}; " +
                    $"sandbox unchanged={principalSandboxUnchanged}; before='{string.Join("|", principalRowsBeforeNative)}'; " +
                    $"after='{string.Join("|", principalRowsAfterCancel)}'.");
            _ = native.ClickDialogButton("SecpolPropertiesCancel");
            bool principalSheetClosed = native.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            bool mainRestoredAfterPrincipal = principalSheetClosed && ControlTestSupport.WaitUntil(
                () => native.IsMainWindowEnabled,
                TimeSpan.FromSeconds(5));

            string daclTemplateBefore = fixture.TemplateSha256();
            string daclGptIniBefore = fixture.GptIniSha256();
            bool daclSheetOpened = principalSheetClosed && mainRestoredAfterPrincipal &&
                native.SelectPolicyRow("Domain controller: Allow computer account re-use during domain join")
                && native.ClickProperties()
                && native.WaitForDialog("SecpolPropertyDaclPreview", DialogTimeout);
            string daclPreviewBefore = native.DialogValue("SecpolPropertyDaclPreview");
            nint daclSheetHandle = native.CaptureDialogWindowContaining(
                "SecpolPropertyStatus",
                out string daclSheetCaptureDetails);
            bool daclMainModal = daclSheetHandle != 0 && !native.IsMainWindowEnabled;
            bool daclEditorStarted = daclSheetOpened && daclSheetHandle != 0 &&
                native.StartDialogButtonInvoke("SecpolPropertyEditDacl");
            SecpolRun.NativePropertiesChildDialogObservation daclEditor = daclEditorStarted
                ? native.WaitForNativeChildDialog(daclSheetHandle, TimeSpan.FromSeconds(10))
                : native.ObserveNativeChildDialog(daclSheetHandle);
            bool daclEditorShown = daclEditor.CandidateCount > 0;
            bool daclEditorOwnerCorrect = daclEditorShown && daclEditor.CandidateCount == 1 &&
                daclEditor.NativeDialogHandle != 0 && daclEditor.NativeDialogProcessMatches &&
                daclEditor.NativeDialogClass == "#32770" && daclEditor.NativeDialogVisible && daclEditor.NativeDialogEnabled &&
                daclEditor.PropertiesWindowHandle == daclSheetHandle &&
                daclEditor.DirectOwnerHandle == daclSheetHandle && daclEditor.OwnerChainContainsProperties;
            bool daclSheetDisabled = daclEditorShown && daclEditor.NativeDialogHandle != 0 && !daclEditor.PropertiesWindowEnabled;
            bool daclMainDisabled = daclEditorShown && !daclEditor.MainWindowEnabled;
            bool daclEditorCancelled = daclEditorShown && native.CancelObservedNativeChildDialog(daclEditor, TimeSpan.FromSeconds(5));
            SecpolRun.NativePropertiesChildDialogObservation daclAfterCancel = native.ObserveNativeChildDialog(daclSheetHandle);
            bool noDaclNativeDialogRemains = daclAfterCancel.CandidateCount == 0;
            if (daclEditorShown && !noDaclNativeDialogRemains)
            {
                E2EResults.Record(
                    "secpol.security-options.native-dacl-editor-closed-before-uia",
                    false,
                    $"The native DACL editor remained visible after targeted Cancel; {daclAfterCancel.Diagnostic}");
                throw new AssertFailedException("The native DACL editor remains open; the test will not query UIA while it is modal.");
            }
            bool daclUnavailable = daclSheetOpened && daclEditorStarted && !daclEditorShown &&
                native.DialogStatus.Contains("unavailable", StringComparison.OrdinalIgnoreCase);
            bool daclSheetRestored = native.IsUserRightsPropertiesWindowEnabled(daclSheetHandle);
            bool daclDraftUnchanged = native.DialogValue("SecpolPropertyDaclPreview") == daclPreviewBefore &&
                native.DialogControlDisabled("SecpolPropertiesApply");
            bool daclSandboxUnchanged = fixture.TemplateSha256() == daclTemplateBefore &&
                fixture.GptIniSha256() == daclGptIniBefore;
            bool daclNativeOutcomeSafe = daclUnavailable
                ? daclSheetOpened && daclMainModal && daclSheetRestored && daclDraftUnchanged && daclSandboxUnchanged
                : daclEditorCancelled && daclSheetDisabled && daclMainDisabled && daclMainModal &&
                    daclSheetRestored && daclDraftUnchanged && daclSandboxUnchanged;
            E2EResults.Record(
                "secpol.security-options.native-dacl-editor-is-owned-by-properties-sheet",
                daclUnavailable || daclEditorOwnerCorrect,
                $"Sheet opened={daclSheetOpened}; sheet HWND=0x{daclSheetHandle.ToInt64():X}; " +
                    $"editor HWND=0x{daclEditor.NativeDialogHandle.ToInt64():X}; direct owner=0x{daclEditor.DirectOwnerHandle.ToInt64():X}; " +
                    $"owner chain includes sheet={daclEditor.OwnerChainContainsProperties}; unavailable={daclUnavailable}; " +
                    $"marker captured before launch: {daclSheetCaptureDetails}; visible/enabled={daclEditor.NativeDialogVisible}/{daclEditor.NativeDialogEnabled}; " +
                    $"no native dialog remains after Cancel={noDaclNativeDialogRemains}; {daclEditor.Diagnostic}");
            E2EResults.Record(
                "secpol.security-options.native-dacl-cancel-restores-sheet-without-staging",
                daclNativeOutcomeSafe,
                $"Main modal before editor={daclMainModal}; sheet disabled={daclSheetDisabled}; main disabled={daclMainDisabled}; " +
                    $"cancelled={daclEditorCancelled}; sheet restored={daclSheetRestored}; draft unchanged={daclDraftUnchanged}; " +
                    $"sandbox unchanged={daclSandboxUnchanged}; preview='{daclPreviewBefore}'.");
            _ = native.ClickDialogButton("SecpolPropertiesCancel");
            bool daclSheetClosed = native.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            bool mainRestoredAfterDacl = daclSheetClosed && ControlTestSupport.WaitUntil(
                () => native.IsMainWindowEnabled,
                TimeSpan.FromSeconds(5));
            E2EResults.Record(
                "secpol.security-options.main-window-restored-after-native-properties-close",
                mainRestoredAfterPrincipal && daclSheetClosed && mainRestoredAfterDacl,
                $"Main restored after principal sheet={mainRestoredAfterPrincipal}; DACL sheet closed={daclSheetClosed}; " +
                    $"main restored after DACL sheet={mainRestoredAfterDacl}.");
        }

        AssertNoFailuresSince(checkStart, "Security Options DACL picker or stale-edit handling failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_DefaultE2EProviderRejectsWritesWithoutSandbox()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-security-options-no-fixture");
        IReadOnlyDictionary<string, string> environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = dataRoot,
        };

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: environment))
        {
            bool opened = run.OpenSecurityOptions()
                && run.SelectPolicyRow("Accounts: Block Microsoft accounts")
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyEnumValue", DialogTimeout);
            bool staged = opened && run.SetDialogEnum(
                "SecpolPropertyEnumValue",
                "Users can't add or log on with Microsoft accounts");
            bool refused = staged && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("explicit E2E fixture", DialogTimeout);
            E2EResults.Record(
                "secpol.security-options.default-e2e-write-is-refused",
                refused,
                $"Default E2E Security Options apply was refused without a sandbox: {run.DialogStatus}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "The fixture-free E2E Security Options provider accepted a write.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_UnverifiedConfiguredReadbackLocksCommittedSheet()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        const string caption = "Audit: Audit the use of Backup and Restore privilege";
        string entryId = SecpolSecurityOptionsFixture.FullPrivilegeAuditingKey.EntryId;
        string dataRoot = config.DataRootFor("secpol-security-options-unverified-readback");
        string fixturePath = SecpolPolicyFixture.CreateSecurityOptionsBoolean(dataRoot, entryId);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SecpolSecurityOptionsFixture.SandboxEnvironmentVariable] = string.Empty,
            [SecpolSecurityOptionsFixture.EffectiveFixtureEnvironmentVariable] = string.Empty,
            ["BWC_E2E_SECPOL_FIXTURE_OMIT_CHANGED_ENTRY_AFTER_WRITE"] = "1",
        };
        string hashAfterApply = string.Empty;

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = OpenSecurityOptionsBooleanEditor(run, caption);
            bool fixtureLoaded = editorOpened
                && SecpolPolicyFixture.Revision(fixturePath) == 1
                && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            bool initialValue = fixtureLoaded
                && run.DialogValue("SecpolPropertyConfiguredValue") == "True"
                && run.DialogToggleValue("SecpolPropertyBooleanValue")
                && run.DialogControlEnabled("SecpolPropertyBooleanValue");
            bool staged = initialValue && run.SetDialogToggle("SecpolPropertyBooleanValue", false);
            bool applyReturned = staged
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("could not be read back", DialogTimeout);
            bool settled = applyReturned && ControlTestSupport.WaitUntil(
                () => run.DialogButtonEnabled("SecpolPropertiesCancel")
                    && run.DialogControlVisible("SecpolPropertyBooleanValue")
                    && run.DialogControlDisabled("SecpolPropertyBooleanValue")
                    && run.DialogControlVisible("SecpolPropertyRemoveOverride")
                    && run.DialogControlDisabled("SecpolPropertyRemoveOverride")
                    && run.DialogControlVisible("SecpolPropertiesApply")
                    && run.DialogControlDisabled("SecpolPropertiesApply"),
                DialogTimeout);
            string status = run.DialogStatus;
            bool notVerified = !status.Contains("Applied and verified", StringComparison.OrdinalIgnoreCase);
            bool unknownValues = run.DialogValue("SecpolPropertyConfiguredValue") == "Unknown"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "Unknown";
            bool committed = SecpolPolicyFixture.Revision(fixturePath) == 2
                && !SecpolPolicyFixture.Boolean(fixturePath, entryId, "configured", "boolean")
                && !SecpolPolicyFixture.Boolean(fixturePath, entryId, "effective", "boolean")
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && SecpolPolicyFixture.OperationEntryIds(fixturePath, 0).SequenceEqual([entryId], StringComparer.Ordinal)
                && SecpolPolicyFixture.OperationStatus(fixturePath, 0) == "Completed";
            E2EResults.Record(
                "secpol.security-options.unverified-readback-locks-committed-sheet",
                editorOpened && initialValue && staged && applyReturned && settled && notVerified && unknownValues && committed,
                $"Editor opened={editorOpened}; fixture loaded without write={fixtureLoaded}; initial value={initialValue}; staged={staged}; status='{status}'; verified success shown={!notVerified}; configured/effective='{run.DialogValue("SecpolPropertyConfiguredValue")}'/'{run.DialogValue("SecpolPropertyEffectiveValue")}'; Apply/Cancel enabled={run.DialogButtonEnabled("SecpolPropertiesApply")}/{run.DialogButtonEnabled("SecpolPropertiesCancel")}; independently persisted revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}, entry='{entryId}', configured={SecpolPolicyFixture.Boolean(fixturePath, entryId, "configured", "boolean")}.");
            hashAfterApply = SecpolPolicyFixture.Hash(fixturePath);
            bool cancelled = run.DialogButtonEnabled("SecpolPropertiesCancel")
                && run.ClickDialogButton("SecpolPropertiesCancel")
                && run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            bool refreshed = cancelled && ControlTestSupport.WaitUntil(
                () => run.ListCellValue(caption, 1) == "False"
                    && run.ListCellValue(caption, 2) == "False",
                DialogTimeout);
            E2EResults.Record(
                "secpol.security-options.unverified-readback.same-process-refresh",
                refreshed,
                $"Cancel closed the locked sheet={cancelled}; same-process configured/effective='{run.ListCellValue(caption, 1)}'/'{run.ListCellValue(caption, 2)}'.");
            bool reopened = refreshed
                && run.SelectPolicyRow(caption)
                && run.ClickProperties()
                && run.WaitForDialog("SecpolPropertyBooleanValue", DialogTimeout);
            bool recovered = reopened
                && run.DialogControlVisible("SecpolPropertyBooleanValue")
                && run.DialogValue("SecpolPropertyConfiguredValue") == "False"
                && !run.DialogToggleValue("SecpolPropertyBooleanValue")
                && run.DialogControlEnabled("SecpolPropertyBooleanValue")
                && run.DialogControlVisible("SecpolPropertiesApply")
                && run.DialogControlDisabled("SecpolPropertiesApply");
            E2EResults.Record(
                "secpol.security-options.unverified-readback.same-process-recovery",
                recovered,
                $"Reopened={reopened}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}'; toggle={run.DialogToggleValue("SecpolPropertyBooleanValue")}; editor enabled={run.DialogControlEnabled("SecpolPropertyBooleanValue")}; Apply disabled={run.DialogControlDisabled("SecpolPropertiesApply")}.");
            if (reopened)
            {
                _ = run.ClickDialogButton("SecpolPropertiesCancel");
                _ = run.WaitForDialogGone("SecpolPropertyStatus", DialogTimeout);
            }
        }

        bool noSecondWrite = string.Equals(hashAfterApply, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)
            && SecpolPolicyFixture.Revision(fixturePath) == 2
            && SecpolPolicyFixture.OperationCount(fixturePath) == 1;
        E2EResults.Record(
            "secpol.security-options.unverified-readback.no-second-write",
            noSecondWrite,
            $"Post-apply and post-recovery bytes match={string.Equals(hashAfterApply, SecpolPolicyFixture.Hash(fixturePath), StringComparison.Ordinal)}; revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}.");
        AssertNoFailuresSince(checkStart, "An unverifiable Security Options readback was reported as verified or retried a write.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_UnknownEffectiveValueIsNotPreselected()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        const string caption = "Audit: Audit the use of Backup and Restore privilege";
        string entryId = SecpolSecurityOptionsFixture.FullPrivilegeAuditingKey.EntryId;
        string dataRoot = config.DataRootFor("secpol-security-options-unknown-effective");
        string fixturePath = SecpolPolicyFixture.CreateSecurityOptionsBooleanWithoutOverride(dataRoot, entryId, effectiveKnown: false);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SecpolSecurityOptionsFixture.SandboxEnvironmentVariable] = string.Empty,
            [SecpolSecurityOptionsFixture.EffectiveFixtureEnvironmentVariable] = string.Empty,
        };
        string hashBefore = SecpolPolicyFixture.Hash(fixturePath);

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = OpenSecurityOptionsBooleanEditor(run, caption);
            bool loadedWithoutWrite = editorOpened
                && SecpolPolicyFixture.Hash(fixturePath) == hashBefore
                && SecpolPolicyFixture.OperationCount(fixturePath) == 0;
            bool noPreselection = loadedWithoutWrite
                && run.DialogValue("SecpolPropertyConfiguredValue") == "No local GPO override"
                && run.DialogValue("SecpolPropertyEffectiveValue") == "Unknown"
                && !run.DialogToggleValue("SecpolPropertyBooleanValue")
                && !run.DialogToggleValue("SecpolPropertyDefineSetting")
                && run.DialogControlDisabled("SecpolPropertiesApply");
            bool chosen = noPreselection
                && run.SetDialogToggle("SecpolPropertyBooleanValue", true)
                && run.DialogButtonEnabled("SecpolPropertiesApply");
            bool applied = chosen
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool written = applied
                && SecpolPolicyFixture.Revision(fixturePath) == 2
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && SecpolPolicyFixture.Boolean(fixturePath, entryId, "configured", "boolean");
            E2EResults.Record(
                "secpol.security-options.unknown-effective-not-preselected",
                editorOpened && loadedWithoutWrite && noPreselection && chosen && applied && written,
                $"Editor opened={editorOpened}; loaded without write={loadedWithoutWrite}; configured='{run.DialogValue("SecpolPropertyConfiguredValue")}'; effective='{run.DialogValue("SecpolPropertyEffectiveValue")}'; no preselected value={noPreselection}; Apply enabled after a choice={chosen}; status='{run.DialogStatus}'; written after the choice={written}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "A Security Options row with an unknown effective value preselected or wrote a value.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_DefineSettingWritesShownEffectiveValue()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        const string caption = "Audit: Audit the use of Backup and Restore privilege";
        string entryId = SecpolSecurityOptionsFixture.FullPrivilegeAuditingKey.EntryId;
        string dataRoot = config.DataRootFor("secpol-security-options-define-setting");
        string fixturePath = SecpolPolicyFixture.CreateSecurityOptionsBooleanWithoutOverride(dataRoot, entryId, effectiveKnown: true);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SecpolSecurityOptionsFixture.SandboxEnvironmentVariable] = string.Empty,
            [SecpolSecurityOptionsFixture.EffectiveFixtureEnvironmentVariable] = string.Empty,
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = OpenSecurityOptionsBooleanEditor(run, caption);
            bool showsEffective = editorOpened
                && run.DialogValue("SecpolPropertyEffectiveValue") == "True"
                && run.DialogToggleValue("SecpolPropertyBooleanValue")
                && !run.DialogToggleValue("SecpolPropertyDefineSetting")
                && run.DialogControlDisabled("SecpolPropertiesApply");
            bool defined = showsEffective
                && run.SetDialogToggle("SecpolPropertyDefineSetting", true)
                && run.DialogButtonEnabled("SecpolPropertiesApply");
            bool applied = defined
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool written = applied
                && SecpolPolicyFixture.Revision(fixturePath) == 2
                && SecpolPolicyFixture.OperationCount(fixturePath) == 1
                && SecpolPolicyFixture.Boolean(fixturePath, entryId, "configured", "boolean");
            E2EResults.Record(
                "secpol.security-options.define-setting-writes-shown-value",
                editorOpened && showsEffective && defined && applied && written,
                $"Editor opened={editorOpened}; shows effective True with define unchecked={showsEffective}; define ticked enables Apply={defined}; status='{run.DialogStatus}'; revision={SecpolPolicyFixture.Revision(fixturePath)}, operations={SecpolPolicyFixture.OperationCount(fixturePath)}, configured written={written}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Defining a Security Options row at its shown effective value did not write that value.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSecurityOptions_ApplyReleaseKeepsCommandStates()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        const string caption = "Audit: Audit the use of Backup and Restore privilege";
        string entryId = SecpolSecurityOptionsFixture.FullPrivilegeAuditingKey.EntryId;
        string dataRoot = config.DataRootFor("secpol-security-options-apply-release");
        string fixturePath = SecpolPolicyFixture.CreateSecurityOptionsBoolean(dataRoot, entryId);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SecpolSecurityOptionsFixture.SandboxEnvironmentVariable] = string.Empty,
            [SecpolSecurityOptionsFixture.EffectiveFixtureEnvironmentVariable] = string.Empty,
        };

        using (SecpolRun run = SecpolRun.Open(fixturePath, dataRoot, environment))
        {
            bool editorOpened = OpenSecurityOptionsBooleanEditor(run, caption);
            bool staged = editorOpened && run.SetDialogToggle("SecpolPropertyBooleanValue", false);
            bool applied = staged
                && run.ClickDialogButton("SecpolPropertiesApply")
                && run.WaitForDialogStatus("Applied and verified", DialogTimeout);
            bool released = applied && ControlTestSupport.WaitUntil(
                () => run.DialogControlDisabled("SecpolPropertiesApply")
                    && run.DialogControlEnabled("SecpolPropertyBooleanValue")
                    && run.DialogControlEnabled("SecpolPropertyRemoveOverride")
                    && run.DialogControlEnabled("SecpolPropertiesCancel"),
                DialogTimeout);
            E2EResults.Record(
                "secpol.security-options.apply-release-keeps-command-states",
                editorOpened && staged && applied && released,
                $"Editor opened={editorOpened}; staged={staged}; status='{run.DialogStatus}'; after release Apply disabled={run.DialogControlDisabled("SecpolPropertiesApply")}, editor enabled={run.DialogControlEnabled("SecpolPropertyBooleanValue")}, Remove override enabled={run.DialogControlEnabled("SecpolPropertyRemoveOverride")}.");
            _ = run.ClickDialogButton("SecpolPropertiesCancel");
        }

        AssertNoFailuresSince(checkStart, "Security Options command states were lost when the apply released the sheet.");
    }

    private static bool OpenSecurityOptionsBooleanEditor(SecpolRun run, string caption)
    {
        return run.SelectTreeItem("Local Policies")
            && run.WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], DialogTimeout)
            && run.ActivateListRow("Security Options")
            && run.WaitForPageTitle("Security Options", DialogTimeout)
            && run.WaitForRowsContaining(caption, DialogTimeout)
            && run.SelectPolicyRow(caption)
            && run.ClickProperties()
            && run.WaitForDialog("SecpolPropertyBooleanValue", DialogTimeout);
    }

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
