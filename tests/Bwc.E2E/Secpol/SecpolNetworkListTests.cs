using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.NetworkList;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Read-only checks for runtime network data and unresolved local policy inventory.</summary>
[TestClass]
public sealed class SecpolNetworkListTests
{
    private const string FixtureVariable = "BWC_E2E_SECPOL_NETWORK_LIST_FIXTURE";
    private const string PolicyRoot = @"SOFTWARE\Policies\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

#if BWC_E2E
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolNetworkList_SeparatesRuntimeNetworkFromUnknownLocalPolicyInventory()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: new Dictionary<string, string>
        {
            [FixtureVariable] = "populated",
        }))
        {
            bool opened = run.OpenNetworkList();
            string[] headers = run.NetworkListHeaderNames().ToArray();
            string[] rows = run.ListRows().ToArray();
            string runtimeDescription = run.ListCellValue("BWC E2E Public Network", 1);
            string status = run.PageStatus;
            bool propertiesDisabled = !run.PropertiesEnabled;
            string[] observedFalseFlags =
            [
                "NA_NameSetByPolicy=False",
                "NA_IconSetByPolicy=False",
                "NA_DescriptionSetByPolicy=False",
                "NA_CategorySetByPolicy=False",
                "NA_NameReadOnly=False",
                "NA_IconReadOnly=False",
                "NA_DescriptionReadOnly=False",
                "NA_CategoryReadOnly=False",
            ];

            E2EResults.Record(
                "secpol.network-list.classic-name-description-columns",
                opened && headers.SequenceEqual(["Network Name", "Description"], StringComparer.Ordinal),
                $"Opened={opened}; headers=[{string.Join(" | ", headers)}].");
            E2EResults.Record(
                "secpol.network-list.runtime-facts-are-explicit",
                opened && rows.SequenceEqual(["BWC E2E Public Network"], StringComparer.Ordinal) &&
                    runtimeDescription.Contains("Runtime category: Public", StringComparison.Ordinal) &&
                    runtimeDescription.Contains("Connected", StringComparison.Ordinal) &&
                    runtimeDescription.Contains("Internet", StringComparison.Ordinal) &&
                    runtimeDescription.Contains("Identified", StringComparison.Ordinal) &&
                    observedFalseFlags.All(flag => runtimeDescription.Contains(flag, StringComparison.Ordinal)),
                $"Rows=[{string.Join(" | ", rows)}]; description='{runtimeDescription}'.");
            E2EResults.Record(
                "secpol.network-list-local-policy-count-remains-unknown",
                status.Contains("local policy inventory", StringComparison.OrdinalIgnoreCase) &&
                    status.Contains("unavailable", StringComparison.OrdinalIgnoreCase) &&
                    !status.Contains("0 local", StringComparison.OrdinalIgnoreCase),
                $"Page status='{status}'.");
            E2EResults.Record(
                "secpol.network-list-read-only-route",
                propertiesDisabled && !run.HasEnabledApplyButton(),
                $"Properties enabled={run.PropertiesEnabled}; enabled Apply={run.HasEnabledApplyButton()}.");
        }

        AssertNoFailuresSince(checkStart, "Network List Manager runtime data was not kept distinct from local policy state.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolNetworkList_EmptyAndFailedRuntimeReadsAreNotEmptyPolicyClaims()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        using (SecpolRun emptyRun = SecpolRun.Open(additionalEnvironment: new Dictionary<string, string>
        {
            [FixtureVariable] = "empty",
        }))
        {
            bool opened = emptyRun.OpenNetworkList();
            string emptyStatus = emptyRun.PageStatus;
            E2EResults.Record(
                "secpol.network-list-empty-runtime-is-distinct",
                opened && emptyRun.NetworkListRowCount() == 0 &&
                    emptyStatus.Contains("Runtime networks: 0", StringComparison.Ordinal) &&
                    emptyStatus.Contains("local policy inventory", StringComparison.OrdinalIgnoreCase) &&
                    emptyStatus.Contains("unavailable", StringComparison.OrdinalIgnoreCase),
                $"Opened={opened}; rows={emptyRun.NetworkListRowCount()}; status='{emptyStatus}'.");
        }

        using (SecpolRun failedRun = SecpolRun.Open(additionalEnvironment: new Dictionary<string, string>
        {
            [FixtureVariable] = "failed",
        }))
        {
            bool opened = failedRun.OpenNetworkList();
            string failedStatus = failedRun.PageStatus;
            E2EResults.Record(
                "secpol.network-list-runtime-error-is-not-empty-result",
                opened && failedRun.NetworkListRowCount() == 0 &&
                    failedStatus.Contains("Runtime enumeration failed", StringComparison.OrdinalIgnoreCase) &&
                    failedStatus.Contains("0x80004005", StringComparison.OrdinalIgnoreCase) &&
                    failedStatus.Contains("local policy inventory", StringComparison.OrdinalIgnoreCase) &&
                    failedStatus.Contains("unavailable", StringComparison.OrdinalIgnoreCase),
                $"Opened={opened}; rows={failedRun.NetworkListRowCount()}; status='{failedStatus}'.");
        }

        var provider = new NetworkListPolicyProvider();
        string entryId = NetworkListPolicyProvider.RuntimeEntryPrefix + "11111111-1111-1111-1111-111111111111";
        SecurityPolicyApplyResult write = provider.ApplyAsync(
            new SecurityPolicyChangeSet(
                SecurityPolicyFamily.NetworkList,
                SecurityPolicyTarget.LocalMachine,
                "captured-runtime-revision",
                ImmutableArray.Create<SecurityPolicyEntryChange>(new SecurityPolicyRemoveValueChange(entryId))),
            CancellationToken.None).GetAwaiter().GetResult();
        E2EResults.Record(
            "secpol.network-list.provider-write-is-typed-and-refused",
            write.Status == SecurityPolicyApplyStatus.ValidationRefused && !write.Wrote &&
                write.Error?.NativeErrorCode?.Code == "ReadOnlyProvider" &&
                write.Validation?.Errors.Any(error => error.Code == SecurityPolicyValidationErrorCode.UnsupportedValue && error.EntryId == entryId) == true,
            $"Status={write.Status}; wrote={write.Wrote}; error={write.Error?.NativeErrorCode?.Code}; refused entry={write.Validation?.Errors.FirstOrDefault()?.EntryId}.");

        AssertNoFailuresSince(checkStart, "Network List runtime empty and error outcomes were conflated with policy inventory.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolNetworkList_LocalMachineGpoRowsAreScopedTypedAndReadOnly()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-network-list-gpo-records");
        SecpolNetworkListGpoFixture fixture = SecpolNetworkListGpoFixture.Create(dataRoot, "machine-gpo", "records");
        string firstHash = fixture.SourceFingerprint;
        string[] firstFiles = fixture.FilesAndDirectories();
        string expectedRepeatHash = firstHash;
        string[] expectedRepeatFiles = firstFiles;
        string firstLocalStatus;

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.EnvironmentFor("empty")))
        {
            bool opened = run.OpenNetworkList();
            string[] headers = run.NetworkListPolicyHeaderNames().ToArray();
            string[] rows = run.NetworkListPolicyRows().ToArray();
            string status = run.PageStatus;
            firstLocalStatus = run.NetworkListPolicyStatus;
            string readable = run.NetworkListPolicyCellValue("ReadableFixture", 5);
            string deleteKind = run.NetworkListPolicyCellValue("**del.OldFixture", 3);
            string deleteValuesKind = run.NetworkListPolicyCellValue("**delvals.", 3);
            string softKind = run.NetworkListPolicyCellValue("**soft.FutureFixture", 3);
            string binaryKind = run.NetworkListPolicyCellValue("BinaryFixture", 3);
            string binaryType = run.NetworkListPolicyCellValue("BinaryFixture", 4);
            string binaryBytes = run.NetworkListPolicyCellValue("BinaryFixture", 5);
            string opaqueKind = run.NetworkListPolicyCellValue("UnknownTypeFixture", 3);
            string opaqueType = run.NetworkListPolicyCellValue("UnknownTypeFixture", 4);
            string opaqueBytes = run.NetworkListPolicyCellValue("UnknownTypeFixture", 5);
            string readableType = run.NetworkListPolicyCellValue("ReadableFixture", 4);
            string dwordValue = run.NetworkListPolicyCellValue("DwordFixture", 5);
            string dwordType = run.NetworkListPolicyCellValue("DwordFixture", 4);
            string childPath = run.NetworkListPolicyCellValue("ChildFixture", 1);
            bool noSiblingPrefix = rows.All(row => !row.Contains("ShouldNotAppear", StringComparison.Ordinal)) &&
                Enumerable.Range(0, run.NetworkListPolicyRowCount())
                    .All(row => !run.NetworkListPolicyCellAt(row, 1).Contains("SignaturesExtra", StringComparison.OrdinalIgnoreCase));
            bool caseInsensitiveChildIncluded = rows.Contains("ChildFixture", StringComparer.Ordinal) &&
                string.Equals(childPath, PolicyRoot.ToLowerInvariant() + "\\{fixture-guid}", StringComparison.OrdinalIgnoreCase);
            bool noAncestorRecord = !rows.Contains("**DeleteKeys", StringComparer.Ordinal) &&
                firstLocalStatus.Contains("ancestor directives", StringComparison.OrdinalIgnoreCase) &&
                firstLocalStatus.Contains("not interpreted", StringComparison.OrdinalIgnoreCase);
            bool sourceAndCount = firstLocalStatus.Contains("Machine\\Registry.pol", StringComparison.OrdinalIgnoreCase) &&
                firstLocalStatus.Contains("8 parsed", StringComparison.OrdinalIgnoreCase) &&
                firstLocalStatus.Contains("parsed unique local signature entries", StringComparison.OrdinalIgnoreCase) &&
                firstLocalStatus.Contains("classic row count", StringComparison.OrdinalIgnoreCase) &&
                firstLocalStatus.Contains("unknown", StringComparison.OrdinalIgnoreCase) &&
                status.Contains("Runtime networks: 0", StringComparison.Ordinal);

            E2EResults.Record(
                "secpol.network-list.local-machine-policy-columns-and-source-label",
                opened && headers.SequenceEqual(["Source", "Registry key", "Value name", "Classification", "Registry type", "Stored data"], StringComparer.Ordinal) &&
                    rows.Length == 8 && rows.Contains("ReadableFixture", StringComparer.Ordinal) &&
                    run.NetworkListPolicyCellValue("ReadableFixture", 0) == "Machine\\Registry.pol" &&
                    readableType == "REG_SZ (1)" &&
                    readable.Contains("Readable fixture value; last duplicate wins", StringComparison.Ordinal) &&
                    run.NetworkListPolicyCellValue("DwordFixture", 3) == "Value" &&
                    dwordType == "REG_DWORD (4)" && dwordValue == "42 (0x0000002A)",
                $"Opened={opened}; headers=[{string.Join(" | ", headers)}]; rows={rows.Length} [{string.Join(" | ", rows)}]; readableType='{readableType}'; readable='{readable}'; dwordType='{dwordType}'; dword='{dwordValue}'.");
            E2EResults.Record(
                "secpol.network-list.local-machine-policy-directives-and-opaque-data",
                deleteKind == "Directive" && deleteValuesKind == "Directive" && softKind == "Directive" &&
                    binaryKind == "Opaque" && binaryType.Contains("REG_BINARY", StringComparison.Ordinal) &&
                    binaryBytes.Contains("DE AD BE EF", StringComparison.OrdinalIgnoreCase) &&
                    opaqueKind == "Opaque" && opaqueType.Contains("3735928559", StringComparison.Ordinal) &&
                    opaqueBytes.Contains("DE AD BE EF", StringComparison.OrdinalIgnoreCase),
                $"Delete={deleteKind}; delete-values={deleteValuesKind}; soft={softKind}; binary={binaryKind}/{binaryType}/{binaryBytes}; opaque={opaqueKind}/{opaqueType}/{opaqueBytes}.");
            E2EResults.Record(
                "secpol.network-list.local-machine-policy-exact-boundary-and-ancestor-caveat",
                noSiblingPrefix && noAncestorRecord && sourceAndCount && caseInsensitiveChildIncluded,
                $"Sibling excluded={noSiblingPrefix}; case-insensitive child included={caseInsensitiveChildIncluded}; child path='{childPath}'; ancestor omitted and caveated={noAncestorRecord}; status='{firstLocalStatus}'; page status='{status}'.");
            E2EResults.Record(
                "secpol.network-list.local-machine-policy-observation-does-not-write",
                firstHash == fixture.SourceFingerprint &&
                    firstFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase),
                $"Machine source fingerprint unchanged={firstHash == fixture.SourceFingerprint}; files after=[{string.Join(" | ", fixture.FilesAndDirectories())}].");

            fixture.SetDwordValue(43);
            string expectedDword = "43 (0x0000002B)";
            string refreshSource = fixture.SourceFingerprint;
            string[] refreshFiles = fixture.FilesAndDirectories();
            expectedRepeatHash = refreshSource;
            expectedRepeatFiles = refreshFiles;
            bool refreshed = run.RefreshNetworkList(
                () => run.NetworkListPolicyCellValue("DwordFixture", 5) == dwordValue,
                () => run.NetworkListPolicyCellValue("DwordFixture", 4) == "REG_DWORD (4)" &&
                    run.NetworkListPolicyCellValue("DwordFixture", 5) == expectedDword &&
                    !string.Equals(firstLocalStatus, run.NetworkListPolicyStatus, StringComparison.Ordinal));
            bool refreshPreserved = refreshed && refreshSource == fixture.SourceFingerprint &&
                refreshFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.network-list.local-machine-policy-refresh-does-not-write",
                refreshPreserved,
                $"Toolbar refresh produced exact new DWORD={refreshed}; value='{run.NetworkListPolicyCellValue("DwordFixture", 5)}'; status='{run.NetworkListPolicyStatus}'; test-owned source fingerprint unchanged={refreshSource == fixture.SourceFingerprint}; sandbox unchanged after refresh={refreshFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase)}; files after=[{string.Join(" | ", fixture.FilesAndDirectories())}].");
            firstLocalStatus = run.NetworkListPolicyStatus;
        }

        using (SecpolRun secondRun = SecpolRun.Open(additionalEnvironment: fixture.EnvironmentFor("empty")))
        {
            bool reopened = secondRun.OpenNetworkList();
            bool unchanged = reopened && expectedRepeatHash == fixture.SourceFingerprint &&
                expectedRepeatFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase);
            E2EResults.Record(
                "secpol.network-list.local-machine-policy-repeat-run-is-deterministic-and-read-only",
                unchanged,
                $"Machine source fingerprint unchanged={expectedRepeatHash == fixture.SourceFingerprint}; files before=[{string.Join(" | ", expectedRepeatFiles)}]; after=[{string.Join(" | ", fixture.FilesAndDirectories())}].");
            E2EResults.Record(
                "secpol.network-list.local-machine-policy-snapshot-identity-deterministic",
                reopened && string.Equals(firstLocalStatus, secondRun.NetworkListPolicyStatus, StringComparison.Ordinal),
                $"Reopened={reopened}; first='{firstLocalStatus}'; second='{secondRun.NetworkListPolicyStatus}'.");
        }

        AssertNoFailuresSince(checkStart, "Local machine Network List policy records were mis-scoped, reinterpreted, or changed by observation.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolNetworkList_MissingZeroMalformedAndDeniedSourcesStayDistinct()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        E2EConfig config = GuiGate.Config;
        string dataRoot = config.DataRootFor("secpol-network-list-gpo-source-states");
        var cases = new (string Name, string Expected)[]
        {
            ("missing", "absent"),
            ("valid-zero", "0 parsed"),
            ("malformed", "malformed"),
            ("denied", "denied"),
        };
        var observed = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach ((string name, string expected) in cases)
        {
            SecpolNetworkListGpoFixture fixture = SecpolNetworkListGpoFixture.Create(dataRoot, name, name);
            string beforeSource = fixture.SourceFingerprint;
            string[] beforeFiles = fixture.FilesAndDirectories();
            string expectedReopenSource = beforeSource;
            string[] expectedReopenFiles = beforeFiles;
            using (SecpolRun run = SecpolRun.Open(additionalEnvironment: fixture.EnvironmentFor("empty")))
            {
                bool opened = run.OpenNetworkList();
                string status = run.NetworkListPolicyStatus;
                observed.Add(name, status);
                bool classified = status.Contains(expected, StringComparison.OrdinalIgnoreCase);
                bool rowState = name == "valid-zero"
                    ? run.NetworkListPolicyRowCount() == 0 && status.Contains("0 parsed unique local signature entries", StringComparison.OrdinalIgnoreCase)
                    : run.NetworkListPolicyRowCount() == 0 && !status.Contains("parsed unique local signature entries read", StringComparison.OrdinalIgnoreCase);
                E2EResults.Record(
                    "secpol.network-list.local-machine-source-state-" + name,
                    opened && classified && rowState,
                    $"Opened={opened}; expected='{expected}'; rows={run.NetworkListPolicyRowCount()}; status='{status}'.");

                bool sourceUnchanged = beforeSource == fixture.SourceFingerprint &&
                    beforeFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase);
                E2EResults.Record(
                    "secpol.network-list.local-machine-source-state-is-not-rewritten-" + name,
                    sourceUnchanged,
                    $"Source fingerprint unchanged={beforeSource == fixture.SourceFingerprint}; fixture file tree unchanged={beforeFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase)}.");

                if (name == "malformed")
                {
                    string previousMalformedStatus = run.NetworkListPolicyStatus;
                    fixture.SetMalformedPolicyBytes([0x42, 0x41, 0x44, 0x21, 0x01, 0x00, 0x00, 0x00]);
                    string refreshSource = fixture.SourceFingerprint;
                    string[] refreshFiles = fixture.FilesAndDirectories();
                    expectedReopenSource = refreshSource;
                    expectedReopenFiles = refreshFiles;
                    bool refreshed = run.RefreshNetworkList(
                        () => run.NetworkListPolicyStatus.Contains("HeaderTruncated", StringComparison.Ordinal),
                        () => run.NetworkListPolicyStatus.Contains("BadSignature", StringComparison.Ordinal));
                    bool unchangedAfterRefresh = refreshed && refreshSource == fixture.SourceFingerprint &&
                        refreshFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase);
                    E2EResults.Record(
                        "secpol.network-list.malformed-source-survives-refresh",
                        unchangedAfterRefresh,
                        $"Toolbar refresh changed malformed status='{previousMalformedStatus}' to '{run.NetworkListPolicyStatus}'; new malformed source unchanged={refreshSource == fixture.SourceFingerprint}; sandbox unchanged after refresh={refreshFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase)}.");
                }
            }

            if (name == "malformed")
            {
                using SecpolRun reopened = SecpolRun.Open(additionalEnvironment: fixture.EnvironmentFor("empty"));
                bool reopenedPage = reopened.OpenNetworkList();
                bool stillMalformed = reopenedPage && reopened.NetworkListPolicyStatus.Contains("malformed", StringComparison.OrdinalIgnoreCase) &&
                    expectedReopenSource == fixture.SourceFingerprint &&
                    expectedReopenFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase);
                E2EResults.Record(
                    "secpol.network-list.malformed-source-survives-reopen",
                    stillMalformed,
                    $"Reopened={reopenedPage}; malformed status retained={reopened.NetworkListPolicyStatus.Contains("malformed", StringComparison.OrdinalIgnoreCase)}; expected source fingerprint unchanged={expectedReopenSource == fixture.SourceFingerprint}; sandbox unchanged={expectedReopenFiles.SequenceEqual(fixture.FilesAndDirectories(), StringComparer.OrdinalIgnoreCase)}.");
            }
        }

        bool allIdentitiesDiffer = observed.Values.Distinct(StringComparer.Ordinal).Count() == observed.Count;
        E2EResults.Record(
            "secpol.network-list.local-machine-source-state-identities-differ",
            allIdentitiesDiffer,
            string.Join(Environment.NewLine, observed.Select(pair => pair.Key + ": " + pair.Value)));

        AssertNoFailuresSince(checkStart, "Missing, zero-record, malformed and denied local machine GPO sources were conflated.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolNetworkList_LocalEntryIdentitySurvivesAValueChange()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string dataRoot = GuiGate.Config.DataRootFor("secpol-network-list-id-stability");
        SecpolNetworkListGpoFixture fixture = SecpolNetworkListGpoFixture.Create(dataRoot, "machine-gpo", "records");
        var provider = new NetworkListPolicyProvider(new EmptyRuntimeReader(), fixture.OpenStore());
        var request = new SecurityPolicyReadRequest(SecurityPolicyFamily.NetworkList);

        SecurityPolicyFamilySnapshot before = await provider.ReadAsync(request, CancellationToken.None);
        SecurityPolicyEntryReadOutcome? beforeOutcome = before.Entries.FirstOrDefault(outcome =>
            NetworkListPolicyProvider.GetLocalPolicyRecord(outcome)?.ValueName == "DwordFixture");
        NetworkListLocalPolicyRecord? beforeRecord = beforeOutcome is null
            ? null
            : NetworkListPolicyProvider.GetLocalPolicyRecord(beforeOutcome);

        fixture.SetDwordValue(43);
        SecurityPolicyFamilySnapshot after = await provider.ReadAsync(request, CancellationToken.None);
        SecurityPolicyEntryReadOutcome? afterOutcome = after.Entries.FirstOrDefault(outcome =>
            NetworkListPolicyProvider.GetLocalPolicyRecord(outcome)?.ValueName == "DwordFixture");
        NetworkListLocalPolicyRecord? afterRecord = afterOutcome is null
            ? null
            : NetworkListPolicyProvider.GetLocalPolicyRecord(afterOutcome);

        bool stableIdentity = beforeOutcome is not null && afterOutcome is not null &&
            beforeOutcome.EntryId == afterOutcome.EntryId && beforeRecord?.Identity == afterRecord?.Identity;
        bool revisionTracksValue = before.Revision != after.Revision &&
            beforeRecord?.StoredData.Contains("42 (0x0000002A)", StringComparison.Ordinal) == true &&
            afterRecord?.StoredData.Contains("43 (0x0000002B)", StringComparison.Ordinal) == true;
        E2EResults.Record(
            "secpol.network-list.local-entry-identity-stable-value-revision-changes",
            stableIdentity && revisionTracksValue,
            $"Entry ID stable={stableIdentity}; source revision changed={before.Revision != after.Revision}; before='{beforeRecord?.StoredData}', after='{afterRecord?.StoredData}'.");

        AssertNoFailuresSince(checkStart, "A local Network List record's identity changed with its configured data.");
    }
#endif

#if BWC_E2E
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void SecpolNetworkList_RawVariantTypeSurvivesPropertyDecoding()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;

        NetworkListPropertyObservation nativeUInt = DecodeRawVariant("NA_NetworkClass", VarEnum.VT_UINT, 2);
        NetworkListPropertyObservation ui4 = DecodeRawVariant("NA_NetworkClass", VarEnum.VT_UI4, 2);
        NetworkListPropertyObservation nullValue = DecodeRawVariant("NA_NetworkClass", VarEnum.VT_NULL);
        NetworkListPropertyObservation emptyValue = DecodeRawVariant("NA_NetworkClass", VarEnum.VT_EMPTY);
        NetworkListPropertyObservation nativeBoolean = DecodeRawVariant("NA_CategorySetByPolicy", VarEnum.VT_BOOL, booleanValue: false);

        bool exactTypes = nativeUInt.Status == NetworkListPropertyReadStatus.Read &&
            nativeUInt.VariantType == (ushort)VarEnum.VT_UINT && nativeUInt.Value is 2U &&
            ui4.Status == NetworkListPropertyReadStatus.Unsupported &&
            ui4.VariantType == (ushort)VarEnum.VT_UI4 && ui4.Value is 2U &&
            nullValue.Status == NetworkListPropertyReadStatus.Unsupported &&
            nullValue.VariantType == (ushort)VarEnum.VT_NULL && nullValue.Value is null &&
            emptyValue.Status == NetworkListPropertyReadStatus.Unsupported &&
            emptyValue.VariantType == (ushort)VarEnum.VT_EMPTY && emptyValue.Value is null &&
            nativeBoolean.Status == NetworkListPropertyReadStatus.Read &&
            nativeBoolean.VariantType == (ushort)VarEnum.VT_BOOL && nativeBoolean.Value is false;
        E2EResults.Record("secpol.network-list.raw-vartype-decoding", exactTypes,
            $"VT_UINT={nativeUInt.Status}/{nativeUInt.VariantType}/{nativeUInt.Value}; VT_UI4={ui4.Status}/{ui4.VariantType}/{ui4.Value}; VT_NULL={nullValue.VariantType}; VT_EMPTY={emptyValue.VariantType}; VT_BOOL={nativeBoolean.Status}/{nativeBoolean.Value}.");

        AssertNoFailuresSince(checkStart, "Network List property decoding coerced the native VARIANT type.");
    }
#endif

#if !BWC_E2E
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("ShippingReadOnly")]
    public void SecpolShipping_NetworkListReadOnlyNativeReference()
    {
        E2EConfig config = GuiGate.Config;
        Assert.AreEqual("ship", config.Flavor, "Run this read-only case against the shipping publish.");
        int checkStart = E2EResults.CheckCount;
        IReadOnlyList<ReferenceNetwork> reference = [];
        Exception? referenceFailure = null;
        var referenceThread = new Thread(() =>
        {
            try
            {
                reference = ReadReferenceNetworks();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                referenceFailure = error;
            }
        });
        referenceThread.SetApartmentState(ApartmentState.MTA);
        referenceThread.Start();
        referenceThread.Join();

        string machinePolicyPath = GpoFileNames.PolPath(
            Path.Combine(Environment.SystemDirectory, "GroupPolicy"),
            GpoSide.Machine);
        PolRecord[] expectedLocalRecords = PolDocument.Parse(File.ReadAllBytes(machinePolicyPath))
            .EnumerateRecords()
            .Where(record => IsWithinNetworkListPolicyRoot(record.Key))
            .ToArray();

        using (SecpolRun run = SecpolRun.Open(additionalEnvironment: new Dictionary<string, string>
        {
            [FixtureVariable] = string.Empty,
            [E2EConfig.DataRootEnvironmentVariable] = config.DataRootFor("secpol-shipping-network-list"),
        }))
        {
            bool opened = run.OpenNetworkList();
            string[] rows = run.ListRows().ToArray();
            string status = run.PageStatus;
            bool countMatches = referenceFailure is null && run.NetworkListRowCount() == reference.Count &&
                status.Contains($"Runtime networks: {reference.Count}", StringComparison.Ordinal);
            ReferenceNetwork? sample = reference.FirstOrDefault(item => item.Name.Length > 0 && item.Description.Length > 0);
            string renderedDescription = sample is null ? string.Empty : run.ListCellValue(sample.Name, 1);
            bool sampleMatches = sample is null
                ? reference.Count == 0
                : rows.Contains(sample.Name, StringComparer.Ordinal) &&
                    renderedDescription.Contains(sample.Description, StringComparison.Ordinal);
            string[] localPolicyRows = run.NetworkListPolicyRows().ToArray();
            string localPolicyStatus = run.NetworkListPolicyStatus;
            bool localPolicyMatchesSource = localPolicyRows.Length == expectedLocalRecords.Length &&
                expectedLocalRecords.All(record => localPolicyRows.Contains(record.ValueName, StringComparer.Ordinal)) &&
                localPolicyStatus.Contains("parsed", StringComparison.OrdinalIgnoreCase) &&
                localPolicyStatus.Contains(expectedLocalRecords.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            bool classicCountRemainsUnknown = localPolicyStatus.Contains("classic row count", StringComparison.OrdinalIgnoreCase) &&
                localPolicyStatus.Contains("unknown", StringComparison.OrdinalIgnoreCase);
            bool readOnly = !run.PropertiesEnabled && !run.HasEnabledApplyButton();
            E2EResults.Record("secpol.shipping.network-list-native-read-only-reference",
                opened && referenceFailure is null && countMatches && sampleMatches && readOnly,
                $"Opened={opened}; COM error='{referenceFailure?.Message}'; reference count={reference.Count}; UI count={run.NetworkListRowCount()}; sample='{sample?.Name}'/'{sample?.Description}'; rendered='{renderedDescription}'; read-only={readOnly}.");
            E2EResults.Record("secpol.shipping.network-list-machine-gpo-source-matches-ui",
                opened && localPolicyMatchesSource && classicCountRemainsUnknown,
                $"Machine source='{machinePolicyPath}'; parsed unique local signature entries={expectedLocalRecords.Length}; UI rows={localPolicyRows.Length} [{string.Join(" | ", localPolicyRows)}]; status='{localPolicyStatus}'; classic count remains unknown={classicCountRemainsUnknown}.");
        }

        AssertNoFailuresSince(checkStart, "The normal Network List Manager page diverged from the independent COM observation.");
    }
#endif

    private static IReadOnlyList<ReferenceNetwork> ReadReferenceNetworks()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Network List Manager requires Windows.");
        int init = CoInitializeEx(IntPtr.Zero, 0);
        if (init < 0) Marshal.ThrowExceptionForHR(init);
        object? managerObject = null;
        IReferenceNetworkEnumerator? enumerator = null;
        IReferenceNetworkListManager? manager = null;
        try
        {
            Type managerType = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), true)!;
            managerObject = Activator.CreateInstance(managerType) ?? throw new COMException("NLM activation returned null.");
            manager = (IReferenceNetworkListManager)managerObject;
            int getResult = manager.GetNetworks(3, out enumerator);
            if (getResult < 0) Marshal.ThrowExceptionForHR(getResult);
            if (enumerator is null) throw new COMException("NLM returned no enumerator.", unchecked((int)0x8000FFFF));

            var observed = new List<ReferenceNetwork>();
            while (true)
            {
                var items = new IReferenceNetwork[1];
                int next = enumerator.Next(1, items, out uint fetched);
                if (next == 1 && fetched == 0) break;
                if (next < 0) Marshal.ThrowExceptionForHR(next);
                if (next != 0 || fetched != 1 || items[0] is null)
                    throw new COMException("NLM reference enumeration returned an invalid count.", unchecked((int)0x8000FFFF));

                try
                {
                    int idResult = items[0].GetNetworkId(out Guid id);
                    if (idResult < 0) Marshal.ThrowExceptionForHR(idResult);
                    int nameResult = items[0].GetName(out string? name);
                    if (nameResult < 0) Marshal.ThrowExceptionForHR(nameResult);
                    int descriptionResult = items[0].GetDescription(out string? description);
                    if (descriptionResult < 0) Marshal.ThrowExceptionForHR(descriptionResult);
                    observed.Add(new ReferenceNetwork(id, name ?? string.Empty, description ?? string.Empty));
                }
                finally
                {
                    ReleaseReferenceCom(items[0]);
                }
            }

            return observed;
        }
        finally
        {
            ReleaseReferenceCom(enumerator);
            ReleaseReferenceCom(manager);
            if (manager is null) ReleaseReferenceCom(managerObject);
            CoUninitialize();
        }
    }

    private static void ReleaseReferenceCom(object? value)
    {
        if (value is null || !Marshal.IsComObject(value)) return;
        try { _ = Marshal.ReleaseComObject(value); }
        catch (InvalidComObjectException) { }
    }

    private static bool IsWithinNetworkListPolicyRoot(string key) =>
        string.Equals(key, PolicyRoot, StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(PolicyRoot + "\\", StringComparison.OrdinalIgnoreCase);

#if BWC_E2E
    private sealed class EmptyRuntimeReader : INetworkListRuntimeReaderForE2E
    {
        public NetworkListRuntimeReadResult Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new NetworkListRuntimeReadResult(ImmutableArray<NetworkListRuntimeValue>.Empty);
        }
    }

    private static NetworkListPropertyObservation DecodeRawVariant(
        string propertyName,
        VarEnum type,
        int unsignedPayload = 0,
        bool booleanValue = false)
    {
        const int variantSize = 32;
        const int dataOffset = 8;
        IntPtr variant = Marshal.AllocCoTaskMem(variantSize);
        try
        {
            Marshal.Copy(new byte[variantSize], 0, variant, variantSize);
            Marshal.WriteInt16(variant, 0, unchecked((short)type));
            if (type == VarEnum.VT_BOOL)
            {
                Marshal.WriteInt16(variant, dataOffset, booleanValue ? (short)-1 : (short)0);
            }
            else
            {
                Marshal.WriteInt32(variant, dataOffset, unsignedPayload);
            }

            return NetworkListPropertyVariantDecoder.DecodeNativeForE2E(propertyName, variant);
        }
        finally
        {
            _ = VariantClear(variant);
            Marshal.FreeCoTaskMem(variant);
        }
    }
#endif

    private sealed record ReferenceNetwork(Guid Id, string Name, string Description);

    [ComImport]
    [Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IReferenceNetworkListManager
    {
        [PreserveSig]
        int GetNetworks(uint flags, [MarshalAs(UnmanagedType.Interface)] out IReferenceNetworkEnumerator? networks);
    }

    [ComImport]
    [Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IReferenceNetworkEnumerator
    {
        [PreserveSig] int GetNewEnum([MarshalAs(UnmanagedType.IUnknown)] out object? enumerator);
        [PreserveSig]
        int Next(uint count,
            [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0, ArraySubType = UnmanagedType.Interface)] IReferenceNetwork[] networks,
            out uint fetched);
        [PreserveSig] int Skip(uint count);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone([MarshalAs(UnmanagedType.Interface)] out IReferenceNetworkEnumerator? networks);
    }

    [ComImport]
    [Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IReferenceNetwork
    {
        [PreserveSig] int GetName([MarshalAs(UnmanagedType.BStr)] out string? name);
        [PreserveSig] int SetName([MarshalAs(UnmanagedType.BStr)] string name);
        [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.BStr)] out string? description);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
        [PreserveSig] int GetNetworkId(out Guid networkId);
        [PreserveSig] int GetDomainType(out uint domainType);
        [PreserveSig] int GetNetworkConnections([MarshalAs(UnmanagedType.Interface)] out object? connections);
        [PreserveSig] int GetTimeCreatedAndConnected(out uint createdLow, out uint createdHigh, out uint connectedLow, out uint connectedHigh);
        [PreserveSig] int GetIsConnectedToInternet(out short connected);
        [PreserveSig] int GetIsConnected(out short connected);
        [PreserveSig] int GetConnectivity(out uint connectivity);
        [PreserveSig] int GetCategory(out uint category);
        [PreserveSig] int SetCategory(uint category);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, int coInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

#if BWC_E2E
    [DllImport("oleaut32.dll", ExactSpelling = true)]
    private static extern int VariantClear(IntPtr variant);
#endif

    private static void AssertNoFailuresSince(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
