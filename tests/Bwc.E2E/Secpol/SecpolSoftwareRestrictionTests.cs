using Bwc.E2E.Controls;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Software Restriction Policies sandbox list, native separation, and sparse path-rule authoring checks.</summary>
[TestClass]
public sealed class SecpolSoftwareRestrictionTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(8);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_AbsentLocalStateCreatesOnlyDocumentedSandboxDefaults()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SecpolSoftwareRestrictionFixture.FixturePaths fixture = SecpolSoftwareRestrictionFixture.CreateAbsent(
            GuiGate.Config.DataRootFor("secpol-software-restriction-create-defaults"));
        byte[] originalBytes = File.ReadAllBytes(fixture.RegistryPolPath);
        PolDocument before = PolDocument.Parse(originalBytes);
        PolRecord? outsideBefore = before.GetValue(@"Software\Policies\Bwc\PreservationProbe", "DoNotRewrite");
        bool noLocalSrpRecords = !before.EnumerateRecords().Any(record =>
            record.Key.Equals(SecpolSoftwareRestrictionFixture.SaferKey, StringComparison.OrdinalIgnoreCase) ||
            record.Key.StartsWith(SecpolSoftwareRestrictionFixture.SaferKey + "\\", StringComparison.OrdinalIgnoreCase));
        bool shippingCreationDisabled = !new SoftwareRestrictionPolicyProvider().CanCreateFromKnownDefaults;

        bool initialState = false;
        bool sandboxDefaultsCreated = false;
        bool commandsTransitioned = false;
        string initialConfigured = string.Empty;
        string initialEffective = string.Empty;
        string createdConfigured = string.Empty;
        string createdEffective = string.Empty;
        string initialStatus = string.Empty;
        string createdStatus = string.Empty;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: EnvironmentFor(fixture)))
        {
            bool opened = run.OpenSoftwareRestriction();
            bool initialSnapshotReady = opened && run.WaitForSoftwareRestrictionNoPolicySnapshot(WaitTimeout);
            initialConfigured = run.ListCellValue("Default security level", 1);
            initialEffective = run.ListCellValue("Default security level", 2);
            initialStatus = run.PageStatus;
            bool defaultRowSelected = run.SelectPolicyRow("Default security level", requirePropertiesEnabled: false);
            bool propertyActionDisabled = defaultRowSelected && run.PropertiesDisabled;
            bool commandState = run.SoftwareRestrictionCommandVisible("SecpolSoftwareRestrictionCreate") &&
                run.SoftwareRestrictionCommandEnabled("SecpolSoftwareRestrictionCreate") &&
                new[] { "SecpolSoftwareRestrictionNewPathRule", "SecpolSoftwareRestrictionNewHashRule", "SecpolSoftwareRestrictionNewZoneRule" }
                    .All(command => run.SoftwareRestrictionCommandVisible(command) && !run.SoftwareRestrictionCommandEnabled(command));
            initialState = initialSnapshotReady && noLocalSrpRecords &&
                initialConfigured.Equals("No local GPO override", StringComparison.OrdinalIgnoreCase) &&
                initialEffective.Contains("Disallowed", StringComparison.OrdinalIgnoreCase) &&
                initialStatus.Contains("No Software Restriction Policies Defined", StringComparison.OrdinalIgnoreCase) &&
                commandState && propertyActionDisabled && shippingCreationDisabled;
            E2EResults.Record(
                "secpol.srp.absent-local-state-and-command-availability",
                initialState,
                $"Opened={opened}; snapshot ready={initialSnapshotReady}; local/effective='{initialConfigured}'/'{initialEffective}'; status='{initialStatus}'; create visible/enabled={run.SoftwareRestrictionCommandVisible("SecpolSoftwareRestrictionCreate")}/{run.SoftwareRestrictionCommandEnabled("SecpolSoftwareRestrictionCreate")}; rules disabled={commandState}; row Properties disabled={propertyActionDisabled}; shipping create disabled={shippingCreationDisabled}; no local records={noLocalSrpRecords}.");

            bool clicked = initialState && run.ClickSoftwareRestrictionCreate();
            commandsTransitioned = clicked &&
                run.WaitForSoftwareRestrictionCommandState("SecpolSoftwareRestrictionCreate", visible: false, enabled: false, WaitTimeout) &&
                new[] { "SecpolSoftwareRestrictionNewPathRule", "SecpolSoftwareRestrictionNewHashRule", "SecpolSoftwareRestrictionNewZoneRule" }
                    .All(command => run.WaitForSoftwareRestrictionCommandState(command, visible: true, enabled: true, WaitTimeout));
            createdConfigured = run.ListCellValue("Default security level", 1);
            createdEffective = run.ListCellValue("Default security level", 2);
            createdStatus = run.PageStatus;
            sandboxDefaultsCreated = clicked && commandsTransitioned &&
                createdConfigured.Contains("Unrestricted", StringComparison.OrdinalIgnoreCase) &&
                createdEffective.Contains("Disallowed", StringComparison.OrdinalIgnoreCase) &&
                createdStatus.Contains("created with the documented defaults", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.srp.sandbox-create-keeps-effective-source-separate",
                sandboxDefaultsCreated,
                $"Create invoked={clicked}; command state changed={commandsTransitioned}; local/effective='{createdConfigured}'/'{createdEffective}'; status='{createdStatus}'.");
        }

        PolDocument after = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
        PolRecord? defaultLevel = after.GetValue(SecpolSoftwareRestrictionFixture.SaferKey, "DefaultLevel");
        PolRecord? transparent = after.GetValue(SecpolSoftwareRestrictionFixture.SaferKey, "TransparentEnabled");
        PolRecord? outsideAfter = after.GetValue(@"Software\Policies\Bwc\PreservationProbe", "DoNotRewrite");
        bool documentedDwordDefaults = defaultLevel is { Type: (uint)PolValueType.DWord } &&
            defaultLevel.Data.Span.SequenceEqual(BitConverter.GetBytes(0x00040000U)) &&
            transparent is { Type: (uint)PolValueType.DWord } &&
            transparent.Data.Span.SequenceEqual(BitConverter.GetBytes(1U));
        bool unknownDefaultsRemainPending = after.GetValue(SecpolSoftwareRestrictionFixture.SaferKey, "PolicyScope") is null &&
            after.GetValue(SecpolSoftwareRestrictionFixture.SaferKey, "ExecutableTypes") is null;
        bool outsideRecordPreserved = outsideBefore is not null && outsideAfter is not null &&
            outsideBefore.Type == outsideAfter.Type && outsideBefore.Data.Span.SequenceEqual(outsideAfter.Data.Span);
        bool noRuleRecords = !after.EnumerateRecords().Any(record => record.Key.StartsWith(
            SecpolSoftwareRestrictionFixture.SaferKey + "\\", StringComparison.OrdinalIgnoreCase));
        bool onlyKnownChanges = documentedDwordDefaults && unknownDefaultsRemainPending && outsideRecordPreserved &&
            after.GetRecords(SecpolSoftwareRestrictionFixture.SaferKey).Count == 2 && noRuleRecords;
        E2EResults.Record(
            "secpol.srp.sandbox-create-writes-only-evidenced-defaults-in-one-sparse-change",
            sandboxDefaultsCreated && onlyKnownChanges && !originalBytes.AsSpan().SequenceEqual(File.ReadAllBytes(fixture.RegistryPolPath)),
            $"Documented DWORD defaults={documentedDwordDefaults}; unknown PolicyScope/ExecutableTypes remain absent={unknownDefaultsRemainPending}; unrelated record preserved={outsideRecordPreserved}; no inferred rule records={onlyKnownChanges}; full MMC default-set interoperability remains unverified.");

        AssertNoFailuresSince(checkStart, "Absent-local SRP state or sandbox creation did not match the documented, fail-closed contract.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_LocalRegistryPolAndEffectiveSaferValuesStaySeparate()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SecpolSoftwareRestrictionFixture.FixturePaths fixture = SecpolSoftwareRestrictionFixture.Create(
            GuiGate.Config.DataRootFor("secpol-software-restriction-source-separation"));

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: EnvironmentFor(fixture)))
        {
            bool opened = run.OpenSoftwareRestriction();
            bool snapshotReady = false;
            SoftwareRestrictionUiSnapshot? snapshot = null;
            if (opened)
            {
                snapshotReady = WaitForPopulatedSourceSnapshot(run, fixture.CertificateThumbprint, out SoftwareRestrictionUiSnapshot captured);
                snapshot = captured;
            }

            SoftwareRestrictionUiSnapshot observed = snapshot ?? CaptureSourceSnapshot(run);
            string[] rows = observed.Rows;
            E2EResults.Record(
                "secpol.srp.local-effective-rows",
                opened && snapshotReady && rows.Contains("Default security level", StringComparer.Ordinal) &&
                    rows.Contains("Transparent enforcement", StringComparer.Ordinal) &&
                    rows.Contains(SecpolSoftwareRestrictionFixture.RuleDescription, StringComparer.Ordinal) &&
                    rows.Contains("Hash rule sample", StringComparer.Ordinal) &&
                    rows.Contains("Internet zone rule", StringComparer.Ordinal) &&
                    rows.Any(row => row.Contains(fixture.CertificateThumbprint[..8], StringComparison.OrdinalIgnoreCase)),
                $"Opened={opened}; populated snapshot ready={snapshotReady}; rows=[{string.Join(" | ", rows)}]; default=[{observed.DefaultConfigured} | {observed.DefaultEffective}]; enforcement=[{observed.EnforcementConfigured} | {observed.EnforcementEffective}]; page status='{observed.PageStatus}'.");
            E2EResults.Record(
                "secpol.srp.independent-effective-values",
                opened && snapshotReady && observed.DefaultConfigured.Contains("Basic User", StringComparison.OrdinalIgnoreCase) &&
                    observed.DefaultEffective.Contains("Unrestricted", StringComparison.OrdinalIgnoreCase) &&
                    observed.EnforcementConfigured.Contains("Skip DLLs", StringComparison.OrdinalIgnoreCase) &&
                    observed.EnforcementEffective.Contains("Disabled", StringComparison.OrdinalIgnoreCase),
                $"Snapshot ready={snapshotReady}; Default=[{observed.DefaultConfigured} | {observed.DefaultEffective}]; enforcement=[{observed.EnforcementConfigured} | {observed.EnforcementEffective}].");
            E2EResults.Record(
                "secpol.srp.unsupported-rule-retained-read-only",
                opened && snapshotReady && rows.Any(row => row.Contains("Unsupported", StringComparison.OrdinalIgnoreCase)) &&
                    rows.Any(row => row.Contains(fixture.CertificateThumbprint[..8], StringComparison.OrdinalIgnoreCase)),
                $"Snapshot ready={snapshotReady}; thumbprint prefix='{fixture.CertificateThumbprint[..8]}'; unsupported rows=[{string.Join(" | ", rows.Where(row => row.Contains("Unsupported", StringComparison.OrdinalIgnoreCase)))}]; all rows=[{string.Join(" | ", rows)}].");
        }

        AssertNoFailuresSince(checkStart, "Software Restriction Policy source separation failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_SparsePathEditCreateRemovePreservesUnknownRecords()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        long started = DateTime.UtcNow.ToFileTimeUtc();
        SecpolSoftwareRestrictionFixture.FixturePaths fixture = SecpolSoftwareRestrictionFixture.Create(
            GuiGate.Config.DataRootFor("secpol-software-restriction-sparse-edit"));
        PolDocument original = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
        Dictionary<string, PolValueFingerprint> originalPathRecords = CaptureRecords(original, SecpolSoftwareRestrictionFixture.PathRuleKey);
        bool edited = false;
        bool created = false;
        bool removed = false;
        bool vendorRemovalRefused = false;
        string? siblingKey = null;
        string? removalTargetKey = null;
        Dictionary<string, PolValueFingerprint> siblingRecordsBeforeRemoval = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, PolValueFingerprint> targetRecordsBeforeRemoval = new(StringComparer.OrdinalIgnoreCase);

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: EnvironmentFor(fixture)))
        {
            bool opened = run.OpenSoftwareRestriction();
            bool editSheet = opened && run.SelectPolicyRow(SecpolSoftwareRestrictionFixture.RuleDescription) && run.ClickProperties()
                && run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            bool staged = editSheet && run.SetDialogValue("SecpolSoftwareRestrictionPathDescription", "Edited path sample") &&
                run.SetDialogValue("SecpolSoftwareRestrictionPathValue", @"%SYSTEM32%\CALC.EXE");
            edited = staged && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout) && run.WaitForRowsContaining("Edited path sample", WaitTimeout);
            E2EResults.Record("secpol.srp.path-edit-readback", edited, $"Staged={staged}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionPathDescription", WaitTimeout);

            bool vendorRuleSheet = edited && run.SelectPolicyRow("Edited path sample") && run.ClickProperties() &&
                run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            vendorRemovalRefused = vendorRuleSheet && run.DialogControlDisabled("SecpolSoftwareRestrictionRemoveRule") &&
                run.SoftwareRestrictionDialogStatus.Contains("unrecognized", StringComparison.OrdinalIgnoreCase);
            E2EResults.Record("secpol.srp.vendor-bearing-rule-removal-refused", vendorRemovalRefused,
                $"Sheet opened={vendorRuleSheet}; Remove enabled={run.DialogButtonEnabled("SecpolSoftwareRestrictionRemoveRule")}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionPathDescription", WaitTimeout);

            bool hashSheet = opened && run.SelectPolicyRow("Hash rule sample") && run.ClickProperties()
                && run.WaitForDialog("SecpolSoftwareRestrictionHashDescription", WaitTimeout);
            bool stagedHash = hashSheet && run.SetDialogValue("SecpolSoftwareRestrictionHashDescription", "Edited hash sample") &&
                run.SetDialogValue("SecpolSoftwareRestrictionHashFriendlyName", "edited.exe") &&
                run.SetDialogValue("SecpolSoftwareRestrictionHashValue", "A0B1C2D3E4F506172839405060708090") &&
                run.SetDialogValue("SecpolSoftwareRestrictionHashSize", "99") &&
                run.SetDialogEnum("SecpolSoftwareRestrictionHashAlgorithm", "MD5");
            bool editedHash = stagedHash && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout) && run.WaitForRowsContaining("Edited hash sample", WaitTimeout);
            E2EResults.Record("secpol.srp.hash-edit-readback", editedHash, $"Staged={stagedHash}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionHashDescription", WaitTimeout);

            bool zoneSheet = opened && run.SelectPolicyRow("Internet zone rule") && run.ClickProperties()
                && run.WaitForDialog("SecpolSoftwareRestrictionZoneDescription", WaitTimeout);
            bool stagedZone = zoneSheet && run.SetDialogValue("SecpolSoftwareRestrictionZoneDescription", "Edited zone sample") &&
                run.SetDialogEnum("SecpolSoftwareRestrictionZoneId", "Trusted sites");
            bool editedZone = stagedZone && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout) && run.WaitForRowsContaining("Edited zone sample", WaitTimeout);
            E2EResults.Record("secpol.srp.zone-edit-readback", editedZone, $"Staged={stagedZone}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionZoneDescription", WaitTimeout);

            bool newRule = opened && run.ClickSoftwareRestrictionNewPathRule() &&
                run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            bool stagedNew = newRule && run.SetDialogValue("SecpolSoftwareRestrictionPathDescription", "Created path sibling") &&
                run.SetDialogValue("SecpolSoftwareRestrictionPathValue", @"%SYSTEM32%\NOTEPAD.EXE") &&
                run.SetDialogEnum("SecpolSoftwareRestrictionLevel", "Unrestricted");
            created = stagedNew && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout) && run.WaitForRowsContaining("Created path sibling", WaitTimeout);
            E2EResults.Record("secpol.srp.path-create-readback", created, $"Staged={stagedNew}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionPathDescription", WaitTimeout);

            PolDocument beforeRemoval = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
            siblingKey = FindRuleKey(beforeRemoval, "Created path sibling", "Paths");
            if (siblingKey is not null)
            {
                siblingRecordsBeforeRemoval = CaptureRecords(beforeRemoval, siblingKey);
            }

            bool removalTarget = opened && run.ClickSoftwareRestrictionNewPathRule() &&
                run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            bool stagedTarget = removalTarget && run.SetDialogValue("SecpolSoftwareRestrictionPathDescription", "Removal target sample") &&
                run.SetDialogValue("SecpolSoftwareRestrictionPathValue", @"%SYSTEM32%\CALC.EXE") &&
                run.SetDialogEnum("SecpolSoftwareRestrictionLevel", "Unrestricted");
            bool targetCreated = stagedTarget && run.ClickDialogButton("SecpolSoftwareRestrictionApply") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout) &&
                run.WaitForRowsContaining("Removal target sample", WaitTimeout);
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            PolDocument beforeTargetRemoval = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
            removalTargetKey = FindRuleKey(beforeTargetRemoval, "Removal target sample", "Paths");
            if (removalTargetKey is not null)
            {
                targetRecordsBeforeRemoval = CaptureRecords(beforeTargetRemoval, removalTargetKey);
            }

            bool removeSheet = targetCreated && removalTargetKey is not null &&
                HasOnlyKnownPathValues(targetRecordsBeforeRemoval) &&
                run.SelectPolicyRow("Removal target sample") && run.ClickProperties() &&
                run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            removed = removeSheet && run.ClickDialogButton("SecpolSoftwareRestrictionRemoveRule") &&
                run.ClickDialogButton("SecpolSoftwareRestrictionConfirmRemove") &&
                run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout) && run.WaitForRowsContaining("Created path sibling", WaitTimeout);
            E2EResults.Record("secpol.srp.path-remove-readback", removed,
                $"Opened={removeSheet}; target key='{removalTargetKey}'; target known-only={HasOnlyKnownPathValues(targetRecordsBeforeRemoval)}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
        }

        PolDocument after = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
        string pathKey = SecpolSoftwareRestrictionFixture.PathRuleKey;
        string rulePath = after.GetValue(pathKey, "ItemData") is { } pathValue
            ? System.Text.Encoding.Unicode.GetString(pathValue.Data.Span).TrimEnd('\0')
            : string.Empty;
        string unknownValue = after.GetValue(@"Software\Policies\Bwc\PreservationProbe", "DoNotRewrite") is { } sentinel
            ? System.Text.Encoding.Unicode.GetString(sentinel.Data.Span).TrimEnd('\0')
            : string.Empty;
        byte[]? pathMetadata = after.GetValue(pathKey, "VendorMetadata")?.Data.ToArray();
        // The time in the sample is in 2028, so the new time is compared with the run and not with the old one.
        bool newPathTime = after.GetValue(pathKey, "LastModified") is { Type: (uint)PolValueType.QWord, Data.Length: sizeof(long) } pathTime &&
            BitConverter.ToInt64(pathTime.Data.Span) is var savedAt && savedAt >= started && savedAt <= DateTime.UtcNow.ToFileTimeUtc();
        bool editedVendorRulePreserved =
            rulePath.Equals(@"%SYSTEM32%\CALC.EXE", StringComparison.OrdinalIgnoreCase) &&
            after.GetValue(pathKey, "Description") is { } retainedDescription &&
            System.Text.Encoding.Unicode.GetString(retainedDescription.Data.Span).TrimEnd('\0') == "Edited path sample" &&
            newPathTime &&
            unknownValue == fixture.OutsideRecordValue &&
            pathMetadata is not null && pathMetadata.AsSpan().SequenceEqual(new byte[] { 0x71, 0x00, 0xFF, 0x18 }) &&
            original.GetValue(SecpolSoftwareRestrictionFixture.PathRuleVendorChildKey, "VendorChildMetadata") is { } originalNested &&
            after.GetValue(SecpolSoftwareRestrictionFixture.PathRuleVendorChildKey, "VendorChildMetadata") is { } retainedNested &&
            originalNested.Type == retainedNested.Type && originalNested.Data.Span.SequenceEqual(retainedNested.Data.Span) &&
            HasOnlyExpectedEditedPathValues(originalPathRecords, CaptureRecords(after, pathKey)) &&
            siblingKey is not null && SameRecords(siblingRecordsBeforeRemoval, CaptureRecords(after, siblingKey)) &&
            siblingKey.Contains(@"\262144\Paths\{", StringComparison.OrdinalIgnoreCase) &&
            after.GetValue(siblingKey, "ItemData") is { } siblingItemData && siblingItemData.Type == (uint)PolValueType.ExpandString &&
            siblingItemData.Data.Span.SequenceEqual(System.Text.Encoding.Unicode.GetBytes("%SYSTEM32%\\NOTEPAD.EXE\0")) &&
            removalTargetKey is not null && !after.EnumerateRecords().Any(record =>
                record.Key.Equals(removalTargetKey, StringComparison.OrdinalIgnoreCase)) &&
            after.GetValue(SecpolSoftwareRestrictionFixture.SaferKey, "ExecutableTypes") is not null &&
            after.GetValue(SecpolSoftwareRestrictionFixture.HashRuleKey, "ItemData") is { } hashItem &&
            Convert.ToHexString(hashItem.Data.Span).Equals("A0B1C2D3E4F506172839405060708090", StringComparison.Ordinal) &&
            after.GetValue(SecpolSoftwareRestrictionFixture.HashRuleKey, "Description") is { } hashDescription &&
            System.Text.Encoding.Unicode.GetString(hashDescription.Data.Span).TrimEnd('\0') == "Edited hash sample" &&
            after.GetValue(SecpolSoftwareRestrictionFixture.HashRuleKey, "FriendlyName") is { } hashName &&
            System.Text.Encoding.Unicode.GetString(hashName.Data.Span).TrimEnd('\0') == "edited.exe" &&
            after.GetValue(SecpolSoftwareRestrictionFixture.HashRuleKey, "ItemSize") is { } hashSize &&
            BitConverter.ToUInt64(hashSize.Data.Span) == 99 &&
            after.GetValue(SecpolSoftwareRestrictionFixture.ZoneRuleKey, "ItemData") is { } zoneItem &&
            zoneItem.Data.Span.SequenceEqual(BitConverter.GetBytes(2U)) &&
            after.GetValue(SecpolSoftwareRestrictionFixture.ZoneRuleKey, "Description") is { } zoneDescription &&
            System.Text.Encoding.Unicode.GetString(zoneDescription.Data.Span).TrimEnd('\0') == "Edited zone sample" &&
            after.GetValue($@"Software\Policies\Microsoft\SystemCertificates\TrustedPublisher\Certificates\{fixture.CertificateThumbprint}", "Blob") is not null &&
            after.GetValue(SecpolSoftwareRestrictionFixture.SaferKey + @"\0\UnknownRules\{5ce29a9b-4bcb-4a67-b37e-90f3f5a05167}", "VendorUnknownValue") is not null;
#if BWC_E2E
        byte[] beforeRefusedRemoval = File.ReadAllBytes(fixture.RegistryPolPath);
        var sandboxPolicy = new Bwc.Gpo.Store.SandboxGpoStorePolicy(
            fixture.GpoRoot, fixture.DataRoot, Path.Combine(fixture.DataRoot, "sandbox-backups"));
        var sandboxProvider = new SoftwareRestrictionPolicyProvider(sandboxPolicy);
        SecurityPolicyFamilySnapshot snapshot = sandboxProvider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.SoftwareRestriction, SecurityPolicyTarget.LocalMachine),
            CancellationToken.None).GetAwaiter().GetResult();
        string vendorEntryId = SoftwareRestrictionPolicyProvider.GetRuleEntryId(
            SoftwareRestrictionRuleKind.Path, 0, Guid.Parse(SecpolSoftwareRestrictionFixture.RuleGuid));
        SecurityPolicyApplyResult refusedVendorRemoval = sandboxProvider.ApplyAsync(
            new SecurityPolicyChangeSet(
                SecurityPolicyFamily.SoftwareRestriction,
                SecurityPolicyTarget.LocalMachine,
                snapshot.Revision,
                [new SecurityPolicyRemoveValueChange(vendorEntryId)]),
            CancellationToken.None).GetAwaiter().GetResult();
        bool backendRefusedWithoutWrite = refusedVendorRemoval.Status == SecurityPolicyApplyStatus.ValidationRefused &&
            !refusedVendorRemoval.Wrote &&
            refusedVendorRemoval.Validation?.Errors.Any(error =>
                error.Code == SecurityPolicyValidationErrorCode.UnsupportedValue && error.EntryId == vendorEntryId) == true &&
            beforeRefusedRemoval.AsSpan().SequenceEqual(File.ReadAllBytes(fixture.RegistryPolPath));
        E2EResults.Record("secpol.srp.vendor-bearing-rule-backend-refusal", backendRefusedWithoutWrite,
            $"Status={refusedVendorRemoval.Status}; wrote={refusedVendorRemoval.Wrote}; file unchanged={beforeRefusedRemoval.AsSpan().SequenceEqual(File.ReadAllBytes(fixture.RegistryPolPath))}.");
#else
        bool backendRefusedWithoutWrite = false;
#endif

        bool preserved = edited && created && removed && vendorRemovalRefused && backendRefusedWithoutWrite && editedVendorRulePreserved;
        E2EResults.Record("secpol.srp.registrypol-sparse-preservation", preserved,
            $"Edited vendor rule retained={editedVendorRulePreserved}; time of the edit saved={newPathTime}; known target removed={removalTargetKey is not null && !after.EnumerateRecords().Any(record => record.Key.Equals(removalTargetKey, StringComparison.OrdinalIgnoreCase))}; sibling='{siblingKey}' exact records retained={siblingKey is not null && SameRecords(siblingRecordsBeforeRemoval, CaptureRecords(after, siblingKey))}; outside='{unknownValue}'.");
        AssertNoFailuresSince(checkStart, "Software Restriction Policy sparse authoring failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_OkStoresEditAndClosesSheet()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SecpolSoftwareRestrictionFixture.FixturePaths fixture = SecpolSoftwareRestrictionFixture.Create(
            GuiGate.Config.DataRootFor("secpol-software-restriction-ok-applies"));

        bool closedAfterOk = false;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: EnvironmentFor(fixture)))
        {
            bool opened = run.OpenSoftwareRestriction();
            bool editSheet = opened && run.SelectPolicyRow(SecpolSoftwareRestrictionFixture.RuleDescription) && run.ClickProperties()
                && run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            bool staged = editSheet && run.SetDialogValue("SecpolSoftwareRestrictionPathDescription", "OK edited path sample");
            bool pressedOk = staged && run.ClickDialogButton("SecpolSoftwareRestrictionOk");
            closedAfterOk = pressedOk && run.WaitForDialogGone("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            E2EResults.Record(
                "secpol.srp.ok-closes-sheet",
                closedAfterOk,
                $"Staged={staged}; OK pressed={pressedOk}; sheet closed={closedAfterOk}.");
        }

        PolDocument after = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
        string storedDescription = after.GetValue(SecpolSoftwareRestrictionFixture.PathRuleKey, "Description") is { } description
            ? System.Text.Encoding.Unicode.GetString(description.Data.Span).TrimEnd('\0')
            : string.Empty;
        bool editStored = closedAfterOk && storedDescription == "OK edited path sample";
        E2EResults.Record(
            "secpol.srp.ok-stores-edit",
            editStored,
            $"Stored description='{storedDescription}'; sheet closed={closedAfterOk}.");
        AssertNoFailuresSince(checkStart, "Software Restriction Policy OK did not store the staged edit and close the sheet.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolSoftwareRestriction_CreateThenChangeLevelLeavesOneRule()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SecpolSoftwareRestrictionFixture.FixturePaths fixture = SecpolSoftwareRestrictionFixture.Create(
            GuiGate.Config.DataRootFor("secpol-software-restriction-create-relevel"));
        const string createdDescription = "W3 created rule";

        bool created = false;
        bool releveled = false;
        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: EnvironmentFor(fixture)))
        {
            bool opened = run.OpenSoftwareRestriction();
            bool commandReady = opened && run.WaitForSoftwareRestrictionCommandState(
                "SecpolSoftwareRestrictionNewPathRule", visible: true, enabled: true, WaitTimeout);
            bool newRule = commandReady && run.ClickSoftwareRestrictionNewPathRule()
                && run.WaitForDialog("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
            bool stagedCreate = newRule && run.SetDialogValue("SecpolSoftwareRestrictionPathDescription", createdDescription)
                && run.SetDialogValue("SecpolSoftwareRestrictionPathValue", @"%SYSTEM32%\WORDPAD.EXE")
                && run.SetDialogEnum("SecpolSoftwareRestrictionLevel", "Unrestricted");
            created = stagedCreate && run.ClickDialogButton("SecpolSoftwareRestrictionApply")
                && run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout)
                && run.WaitForRowsContaining(createdDescription, WaitTimeout);
            E2EResults.Record(
                "secpol.srp.create-first-apply-readback",
                created,
                $"Staged={stagedCreate}; status='{run.SoftwareRestrictionDialogStatus}'.");

            bool stagedRelevel = created && run.SetDialogEnum("SecpolSoftwareRestrictionLevel", "Basic User")
                && run.WaitForSoftwareRestrictionDialogStatus("Changes are staged", WaitTimeout);
            releveled = stagedRelevel && run.ClickDialogButton("SecpolSoftwareRestrictionApply")
                && run.WaitForSoftwareRestrictionDialogStatus("Applied and verified", WaitTimeout);
            E2EResults.Record(
                "secpol.srp.create-relevel-second-apply-readback",
                releveled,
                $"Staged={stagedRelevel}; status='{run.SoftwareRestrictionDialogStatus}'.");
            _ = run.ClickDialogButton("SecpolSoftwareRestrictionCancel");
            _ = run.WaitForDialogGone("SecpolSoftwareRestrictionPathDescription", WaitTimeout);
        }

        PolDocument after = PolDocument.Parse(File.ReadAllBytes(fixture.RegistryPolPath));
        List<string> createdKeys = FindRuleKeys(after, createdDescription, "Paths");
        bool exactlyOne = createdKeys.Count == 1;
        bool atNewLevel = exactlyOne && createdKeys[0].Contains(@"\131072\Paths\{", StringComparison.OrdinalIgnoreCase);
        E2EResults.Record(
            "secpol.srp.create-relevel-leaves-one-rule-at-new-level",
            created && releveled && atNewLevel,
            $"Rules with the description={createdKeys.Count}; keys=[{string.Join(" | ", createdKeys)}].");
        AssertNoFailuresSince(checkStart, "Software Restriction Policy re-level after create left a second rule or failed.");
    }

    private static List<string> FindRuleKeys(PolDocument document, string description, string collection) =>
        document.GetKeys().Where(key => key.Contains("\\" + collection + "\\{", StringComparison.OrdinalIgnoreCase) &&
            document.GetValue(key, "Description") is { Type: (uint)PolValueType.String } record &&
            System.Text.Encoding.Unicode.GetString(record.Data.Span).TrimEnd('\0').Equals(description, StringComparison.Ordinal))
            .ToList();

    private static string? FindRuleKey(PolDocument document, string description, string collection)
    {
        foreach (string key in document.GetKeys().Where(key => key.Contains("\\" + collection + "\\{", StringComparison.OrdinalIgnoreCase)))
        {
            PolRecord? record = document.GetValue(key, "Description");
            if (record is { Type: (uint)PolValueType.String } &&
                System.Text.Encoding.Unicode.GetString(record.Data.Span).TrimEnd('\0').Equals(description, StringComparison.Ordinal))
            {
                return key;
            }
        }

        return null;
    }

    private static Dictionary<string, PolValueFingerprint> CaptureRecords(PolDocument document, string key) =>
        document.GetRecords(key).ToDictionary(
            record => record.ValueName,
            record => new PolValueFingerprint(record.Type, record.Data.ToArray()),
            StringComparer.OrdinalIgnoreCase);

    private static bool SameRecords(
        IReadOnlyDictionary<string, PolValueFingerprint> left,
        IReadOnlyDictionary<string, PolValueFingerprint> right) =>
        left.Count == right.Count && left.All(pair => right.TryGetValue(pair.Key, out PolValueFingerprint? value) &&
            value.Type == pair.Value.Type && value.Data.AsSpan().SequenceEqual(pair.Value.Data));

    private static bool HasOnlyKnownPathValues(IReadOnlyDictionary<string, PolValueFingerprint> records) =>
        records.Keys.All(name => new[] { "Description", "ItemData", "SaferFlags", "LastModified" }
            .Contains(name, StringComparer.OrdinalIgnoreCase));

    private static bool HasOnlyExpectedEditedPathValues(
        IReadOnlyDictionary<string, PolValueFingerprint> before,
        IReadOnlyDictionary<string, PolValueFingerprint> after) =>
        before.Count == after.Count && before.All(pair =>
        {
            if (!after.TryGetValue(pair.Key, out PolValueFingerprint? value) || value is null) return false;
            if (pair.Key.Equals("Description", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Equals("ItemData", StringComparison.OrdinalIgnoreCase) ||
                pair.Key.Equals("LastModified", StringComparison.OrdinalIgnoreCase)) return value.Type == pair.Value.Type;
            return value.Type == pair.Value.Type && value.Data.AsSpan().SequenceEqual(pair.Value.Data);
        });

    private static bool WaitForPopulatedSourceSnapshot(
        SecpolRun run,
        string certificateThumbprint,
        out SoftwareRestrictionUiSnapshot snapshot)
    {
        SoftwareRestrictionUiSnapshot? latest = null;
        bool ready = ControlTestSupport.WaitUntil(() =>
        {
            SoftwareRestrictionUiSnapshot current = CaptureSourceSnapshot(run);
            latest = current;
            string thumbprintPrefix = certificateThumbprint[..8];
            return current.PageTitle == "Software Restriction Policies" &&
                current.Rows.Contains("Default security level", StringComparer.Ordinal) &&
                current.Rows.Contains("Transparent enforcement", StringComparer.Ordinal) &&
                current.Rows.Contains(SecpolSoftwareRestrictionFixture.RuleDescription, StringComparer.Ordinal) &&
                current.Rows.Contains("Hash rule sample", StringComparer.Ordinal) &&
                current.Rows.Contains("Internet zone rule", StringComparer.Ordinal) &&
                current.Rows.Any(row => row.Contains(thumbprintPrefix, StringComparison.OrdinalIgnoreCase)) &&
                current.Rows.Any(row => row.Contains("Unsupported", StringComparison.OrdinalIgnoreCase)) &&
                current.DefaultConfigured.Contains("Basic User", StringComparison.OrdinalIgnoreCase) &&
                current.DefaultEffective.Contains("Unrestricted", StringComparison.OrdinalIgnoreCase) &&
                current.EnforcementConfigured.Contains("Skip DLLs", StringComparison.OrdinalIgnoreCase) &&
                current.EnforcementEffective.Contains("Disabled", StringComparison.OrdinalIgnoreCase);
        }, WaitTimeout);

        snapshot = latest ?? CaptureSourceSnapshot(run);
        return ready;
    }

    private static SoftwareRestrictionUiSnapshot CaptureSourceSnapshot(SecpolRun run) => new(
        run.PageTitle,
        run.ListRows().ToArray(),
        run.ListCellValue("Default security level", 1),
        run.ListCellValue("Default security level", 2),
        run.ListCellValue("Transparent enforcement", 1),
        run.ListCellValue("Transparent enforcement", 2),
        run.PageStatus);

    private sealed record SoftwareRestrictionUiSnapshot(
        string PageTitle,
        string[] Rows,
        string DefaultConfigured,
        string DefaultEffective,
        string EnforcementConfigured,
        string EnforcementEffective,
        string PageStatus);

    private sealed record PolValueFingerprint(uint Type, byte[] Data);

    private static IReadOnlyDictionary<string, string> EnvironmentFor(SecpolSoftwareRestrictionFixture.FixturePaths fixture) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [E2EConfig.DataRootEnvironmentVariable] = fixture.DataRoot,
            [SecpolSoftwareRestrictionFixture.SandboxEnvironmentVariable] = fixture.GpoRoot,
            [SecpolSoftwareRestrictionFixture.EffectiveEnvironmentVariable] = fixture.EffectivePath,
        };

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
