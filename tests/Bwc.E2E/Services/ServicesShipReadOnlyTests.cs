using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Editing;
using Bwc.E2E.Harness;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Services;

/// <summary>Read-only comparison of the shipping Services UI with the local Win32_Service enumeration.</summary>
[TestClass]
public sealed class ServicesShipReadOnlyTests
{
    private const string ListId = "ServicesList";
    private const string LocalRootName = "Services (Local)";
    private const string StableServiceName = "EventLog";
    private const int SwMaximize = 3;
    private static readonly TimeSpan UiTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(60);
    private static readonly PropertyPageDefinition[] PropertyPages =
    [
        new("general", 0, "General", "ServicesGeneralServiceNameLabel", "Service name:"),
        new("logon", 1, "Log On", "ServicesLogOnAsLabel", "Log on as:"),
        new("recovery", 2, "Recovery", "ServicesRecoveryHelp", "Select the computer's response if this service fails."),
        new("dependencies", 3, "Dependencies", "ServicesDependenciesPrerequisitesLabel", "This service depends on the following system components:"),
    ];
    private static readonly string[] ObsoleteLogOnControlIds =
    [
        "ServicesLogOnProfilesHelp",
        "ServicesLogOnProfiles",
        "ServicesLogOnProfilesUnavailable",
        "ServicesLogOnEnable",
        "ServicesLogOnDisable",
    ];
    private static readonly JsonSerializerOptions ArtifactJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [TestMethod]
    [TestCategory("Services")]
    public void ServicesShipReadOnly_ListMatchesLocalWin32ServiceEnumeration()
    {
        E2EConfig config = GuiGate.Config;
        if (!string.Equals(config.Flavor, "ship", StringComparison.Ordinal))
        {
            Assert.Inconclusive("This read-only local SCM scenario runs only against the shipping Services publish.");
        }

        int checkStart = E2EResults.CheckCount;
        ServiceQueryResult? query = null;
        List<IndexedName> actualRows = [];
        List<IndexConflict> indexConflicts = [];
        List<string> unindexedRows = [];
        List<string> rejectedGridObservations = [];
        List<string> rejectedUnindexedObservations = [];
        Dictionary<int, int> rowRealizations = [];
        Dictionary<int, int> rejectedCellReads = [];
        List<NameDifference> multisetDifferences = [];
        PropertiesObservation? properties = null;
        string screenshotPath = string.Empty;
        string? failure = null;
        string? queryError = null;
        string? gridScanError = null;
        string artifactPath = ArtifactPath(config);
        AppSession? session = null;
        int gridRowCount = 0;
        var gridScan = new GridScanMetrics();
        var scanTimer = new Stopwatch();
        bool queryAttempted = false;
        bool queryTimedOut = false;
        long queryElapsedMilliseconds = 0;

        try
        {
            bool elevated = IsCurrentTokenElevated();
            E2EResults.Record(
                "services.ship.readonly.ordinary-token",
                !elevated,
                $"Current Windows token is elevated={elevated}; the local SCM scenario requires an ordinary token.");
            if (elevated)
            {
                failure = "Refusing the shipping Services scenario because the current token is elevated.";
                Assert.Fail(failure);
            }

            ControlTestSupport.PrepareDpi();
            queryAttempted = true;
            var queryTimer = Stopwatch.StartNew();
            try
            {
                query = EnumerateLocalServices();
                queryElapsedMilliseconds = query.ElapsedMilliseconds;
            }
            catch (Exception ex) when (ex is not AssertFailedException)
            {
                queryTimer.Stop();
                queryElapsedMilliseconds = queryTimer.ElapsedMilliseconds;
                queryTimedOut = ex is TimeoutException;
                queryError = $"{ex.GetType().Name}: {ex.Message}";
                failure = $"The bounded local Win32_Service query failed: {queryError}";
                E2EResults.Record("services.ship.readonly.win32-service-query", false, failure);
                Assert.Fail(failure);
            }
            bool exactServiceNameJoin = query.JoinMissingNames.Length == 0
                && query.Services.Length > 0
                && query.Services.Select(service => service.Name).Distinct(StringComparer.Ordinal).Count() == query.Services.Length;
            E2EResults.Record(
                "services.ship.readonly.get-service-join",
                exactServiceNameJoin,
                $"Win32_Service records={query.Services.Length}, exact Name joins missing={query.JoinMissingNames.Length}, raw CIM display disagreements={query.RawDisplayDisagreements.Length}.");
            if (!exactServiceNameJoin)
            {
                failure = $"Local Get-Service did not join every Win32_Service record by exact Name: [{string.Join(", ", query.JoinMissingNames)}].";
                Assert.Fail(failure);
            }

            E2EResults.Record(
                "services.ship.readonly.win32-service-query",
                query.Services.Length > 0 && query.ExitCode == 0,
                $"The bounded local Win32_Service query exited {query.ExitCode}, returned {query.Services.Length} service(s) in {query.ElapsedMilliseconds} ms, and produced UTF-8 JSON ({query.JsonSha256}).");
            if (query.Services.Length == 0 || query.ExitCode != 0)
            {
                failure = "The independent local Win32_Service enumeration returned no services or a failing exit code.";
                Assert.Fail(failure);
            }

            Win32Service? stableService = query.Services.FirstOrDefault(
                service => string.Equals(service.Name, StableServiceName, StringComparison.Ordinal));
            bool stableServiceUnique = stableService is not null
                && query.Services.Count(service => string.Equals(
                    service.DisplayName,
                    stableService.DisplayName,
                    StringComparison.Ordinal)) == 1;
            E2EResults.Record(
                "services.ship.readonly.stable-service-present",
                stableServiceUnique,
                stableService is null
                    ? $"The stable local service identity '{StableServiceName}' is absent from Win32_Service."
                    : $"'{StableServiceName}' is present with display name '{stableService.DisplayName}', unique by display name={stableServiceUnique}.");
            if (!stableServiceUnique || stableService is null)
            {
                failure = $"Could not uniquely identify local service '{StableServiceName}' for the General-page read.";
                Assert.Fail(failure);
            }
            Win32Service selectedService = stableService!;

            config.EnsureServicesExecutableExists();
            session = new AppSession(
                config,
                config.ServicesExePath,
                environment: config.DataRootEnvironment("services-ship-readonly"));
            using var driver = new EditingDriver(session);
            _ = Win32.ShowWindow(session.MainHwnd, SwMaximize);
            AutomationElement root = session.WaitForElement("ServicesRoot", UiTimeout);
            AutomationElement? localRoot = root.FindAllDescendants(cf => cf.ByControlType(ControlType.TreeItem))
                .FirstOrDefault(element => string.Equals(element.Name, LocalRootName, StringComparison.Ordinal));
            bool localTarget = localRoot is not null && session.Window.Name == "Services";
            E2EResults.Record(
                "services.ship.readonly.local-target",
                localTarget,
                $"Local Services root present={localRoot is not null}; window title='{session.Window.Name}'. No remote target was supplied.");
            if (!localTarget)
            {
                failure = "The shipping Services window did not expose the expected local Services root.";
                Assert.Fail(failure);
            }

            AutomationElement list = session.WaitForElement(ListId, UiTimeout);
            if (session.Find("ConsoleListHeader_name") is null)
            {
                driver.OpenMenu(59004);
                bool detailsSelected = driver.WaitForElement("MenuCommand_1007", TimeSpan.FromSeconds(5)) is not null
                    && driver.Invoke("MenuCommand_1007");
                bool detailsReady = detailsSelected && WaitUntil(
                    () => session.Find("ConsoleListHeader_name") is not null,
                    TimeSpan.FromSeconds(5));
                E2EResults.Record(
                    "services.ship.readonly.details-view",
                    detailsReady,
                    $"The Services Details view and Name column are available={detailsReady}.");
                if (!detailsReady)
                {
                    failure = "Could not expose the shipping Services Details list for its UIA grid read.";
                    Assert.Fail(failure);
                }
            }

            string[] expectedHeaders = ["Name", "Description", "Status", "Startup Type", "Log On As"];
            string[] headerIds = ["name", "description", "status", "startup", "logon"];
            string[] actualHeaders = headerIds
                .Select(id => session.Find("ConsoleListHeader_" + id)?.Name ?? string.Empty)
                .ToArray();
            bool headersMatch = actualHeaders.SequenceEqual(expectedHeaders, StringComparer.Ordinal);
            E2EResults.Record(
                "services.ship.readonly.localized-list-headers",
                headersMatch,
                $"Visible list headers=[{string.Join(" | ", actualHeaders)}], expected=[{string.Join(" | ", expectedHeaders)}].");

            var grid = list.Patterns.Grid.Pattern;
            var scroll = list.Patterns.Scroll.Pattern;
            int reportedRows = WaitForGridRows(list, UiTimeout);
            gridRowCount = reportedRows;
            E2EResults.Record(
                "services.ship.readonly.grid-count",
                reportedRows > 0,
                $"Native UIA GridPattern reports {reportedRows} service row(s) and {grid.ColumnCount.Value} visible column(s).");
            if (reportedRows <= 0)
            {
                failure = "The shipping Services list did not report any rows through its native UIA Grid pattern.";
                Assert.Fail(failure);
            }

            var observedByIndex = new SortedDictionary<int, string>();
            bool propertiesAttempted = false;
            string? propertiesError = null;
            HashSet<int> previousViewportIndices = [];

            void InspectPropertiesInViewport(HashSet<int> visibleIndices)
            {
                if (propertiesAttempted)
                {
                    return;
                }

                foreach (int index in visibleIndices.Order())
                {
                    if (!observedByIndex.TryGetValue(index, out string? displayName)
                        || !string.Equals(displayName, selectedService.DisplayName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    propertiesAttempted = true;
                    AutomationElement? row = FindRow(session!, index);
                    if (row is null)
                    {
                        propertiesError = $"UIA realized target row {index}, but it could not be reacquired for the General-page inspection.";
                    }
                    else
                    {
                        properties = InspectPropertiesPagesAndCancel(config, session!, driver, row, selectedService, out screenshotPath, out propertiesError);
                    }

                    return;
                }
            }

            HashSet<int> CaptureViewport()
            {
                HashSet<int> visibleIndices = CaptureRealizedGridRows(
                    list,
                    reportedRows,
                    observedByIndex,
                    rowRealizations,
                    rejectedCellReads,
                    indexConflicts,
                    unindexedRows,
                    rejectedGridObservations,
                    rejectedUnindexedObservations,
                    gridScan);
                gridScan.ViewportCaptures++;
                InspectPropertiesInViewport(visibleIndices);
                return visibleIndices;
            }

            scanTimer.Start();
            try
            {
                scroll.SetScrollPercent(-1, 0);
                Thread.Sleep(15);
                previousViewportIndices = CaptureViewport();

                int initialViewportRows = previousViewportIndices.Count;
                double measuredViewSizePercent = initialViewportRows > 0
                    ? 100.0 * initialViewportRows / reportedRows
                    : 100.0 / reportedRows;
                double patternViewSizePercent = scroll.VerticalViewSize.ValueOrDefault;
                gridScan.PatternViewSizePercent = double.IsFinite(patternViewSizePercent)
                    && patternViewSizePercent > 0
                    && patternViewSizePercent <= 100
                    ? patternViewSizePercent
                    : 0;
                double effectiveViewSizePercent = gridScan.PatternViewSizePercent > 0
                    ? Math.Min(gridScan.PatternViewSizePercent, measuredViewSizePercent)
                    : measuredViewSizePercent;
                if (!double.IsFinite(effectiveViewSizePercent) || effectiveViewSizePercent <= 0)
                {
                    effectiveViewSizePercent = Math.Max(0.25, 100.0 / reportedRows);
                }

                gridScan.EffectiveViewSizePercent = effectiveViewSizePercent;
                gridScan.ViewportStepPercent = Math.Max(0.25, effectiveViewSizePercent * 0.5);
                const int maximumViewportSteps = 512;
                int consecutiveStagnantMoves = 0;

                for (int step = 0; step < maximumViewportSteps && scanTimer.Elapsed < ScanTimeout; step++)
                {
                    if (observedByIndex.Count == reportedRows)
                    {
                        break;
                    }

                    double before = scroll.VerticalScrollPercent.ValueOrDefault;
                    if (!double.IsFinite(before))
                    {
                        before = 0;
                    }

                    before = Math.Clamp(before, 0, 100);
                    if (before >= 99.99)
                    {
                        break;
                    }

                    double requestedPercent = Math.Min(100, before + gridScan.ViewportStepPercent);
                    if (requestedPercent <= before + 0.01)
                    {
                        gridScan.StagnantMoves++;
                        break;
                    }

                    int coverageBefore = observedByIndex.Count;
                    scroll.SetScrollPercent(-1, requestedPercent);
                    Thread.Sleep(15);
                    double after = scroll.VerticalScrollPercent.ValueOrDefault;
                    if (!double.IsFinite(after))
                    {
                        after = before;
                    }

                    HashSet<int> currentViewportIndices = CaptureViewport();

                    int overlapRows = CountOverlap(previousViewportIndices, currentViewportIndices);
                    gridScan.ViewportOverlapRows.Add(overlapRows);
                    if (overlapRows == 0
                        && previousViewportIndices.Count > 0
                        && currentViewportIndices.Count > 0
                        && after < 99.99)
                    {
                        gridScan.OverlapRecoveryAttempts++;
                        double midpoint = before + ((after - before) / 2.0);
                        if (midpoint > before + 0.01 && midpoint < after - 0.01)
                        {
                            scroll.SetScrollPercent(-1, midpoint);
                            Thread.Sleep(15);
                            HashSet<int> midpointIndices = CaptureViewport();
                            int midpointOverlap = CountOverlap(previousViewportIndices, midpointIndices);
                            gridScan.ViewportOverlapRows.Add(midpointOverlap);
                            currentViewportIndices = midpointIndices;
                            after = scroll.VerticalScrollPercent.ValueOrDefault;
                            if (midpointOverlap > 0)
                            {
                                gridScan.OverlapRecoverySuccesses++;
                            }
                            else
                            {
                                gridScan.NonoverlappingTransitions++;
                            }
                        }
                        else
                        {
                            gridScan.NonoverlappingTransitions++;
                        }

                        gridScan.ViewportStepPercent = Math.Max(0.25, gridScan.ViewportStepPercent * 0.5);
                    }

                    bool gainedRows = observedByIndex.Count > coverageBefore;
                    bool changedViewport = !previousViewportIndices.SetEquals(currentViewportIndices);
                    bool advancedScroll = after > before + 0.01;
                    if (!gainedRows && !changedViewport && !advancedScroll)
                    {
                        gridScan.StagnationRecoveryAttempts++;
                        for (int recovery = 0; recovery < 3 && !gainedRows && scanTimer.Elapsed < ScanTimeout; recovery++)
                        {
                            double currentPercent = scroll.VerticalScrollPercent.ValueOrDefault;
                            if (double.IsFinite(currentPercent) && currentPercent >= 99.99)
                            {
                                break;
                            }

                            int recoveryCoverageBefore = observedByIndex.Count;
                            scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                            Thread.Sleep(15);
                            currentViewportIndices = CaptureViewport();
                            gridScan.StagnationSmallMoves++;
                            gridScan.ViewportOverlapRows.Add(CountOverlap(previousViewportIndices, currentViewportIndices));
                            gainedRows = observedByIndex.Count > recoveryCoverageBefore;
                            changedViewport = !previousViewportIndices.SetEquals(currentViewportIndices);
                        }

                        if (!gainedRows && !changedViewport)
                        {
                            consecutiveStagnantMoves++;
                            gridScan.StagnantMoves++;
                        }
                        else
                        {
                            consecutiveStagnantMoves = 0;
                        }
                    }
                    else
                    {
                        consecutiveStagnantMoves = 0;
                    }

                    previousViewportIndices = currentViewportIndices;
                    if (consecutiveStagnantMoves >= 2 || observedByIndex.Count == reportedRows)
                    {
                        break;
                    }

                    double finalPercent = scroll.VerticalScrollPercent.ValueOrDefault;
                    if (double.IsFinite(finalPercent) && finalPercent >= 99.99)
                    {
                        break;
                    }
                }

                int viewportRowEstimate = Math.Max(1, initialViewportRows);
                int maximumTopIndex = Math.Max(0, reportedRows - viewportRowEstimate);
                int[] missingBeforeRepair = Enumerable.Range(0, reportedRows)
                    .Where(index => !observedByIndex.ContainsKey(index))
                    .ToArray();
                foreach (int missingIndex in missingBeforeRepair)
                {
                    if (scanTimer.Elapsed >= ScanTimeout)
                    {
                        break;
                    }

                    if (observedByIndex.ContainsKey(missingIndex))
                    {
                        continue;
                    }

                    int targetTopIndex = Math.Clamp(missingIndex - (viewportRowEstimate / 2), 0, maximumTopIndex);
                    double targetPercent = maximumTopIndex == 0
                        ? 0
                        : 100.0 * targetTopIndex / maximumTopIndex;
                    scroll.SetScrollPercent(-1, Math.Clamp(targetPercent, 0, 100));
                    Thread.Sleep(15);
                    gridScan.GapRepairTargets++;

                    for (int attempt = 0; attempt < 4
                        && !observedByIndex.ContainsKey(missingIndex)
                        && scanTimer.Elapsed < ScanTimeout;
                        attempt++)
                    {
                        _ = CaptureViewport();
                        gridScan.GapRepairCaptures++;
                        if (observedByIndex.ContainsKey(missingIndex))
                        {
                            break;
                        }

                        if (attempt < 3)
                        {
                            scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                            Thread.Sleep(15);
                        }
                    }

                    if (observedByIndex.ContainsKey(missingIndex))
                    {
                        gridScan.GapRowsRecovered++;
                    }
                }
            }
            catch (Exception ex) when (ex is not AssertFailedException)
            {
                gridScanError = $"UIA grid scan failed ({ex.GetType().Name}): {ex.Message}";
            }

            scanTimer.Stop();
            gridScan.ElapsedMilliseconds = scanTimer.ElapsedMilliseconds;
            actualRows = observedByIndex.Select(pair => new IndexedName(pair.Key, pair.Value)).ToList();
            int[] missingIndices = Enumerable.Range(0, reportedRows)
                .Where(index => !observedByIndex.ContainsKey(index))
                .ToArray();
            multisetDifferences = CompareNameMultisets(query.Services.Select(service => service.DisplayName), observedByIndex.Values);
            bool allRowsCaptured = missingIndices.Length == 0
                && observedByIndex.Count == reportedRows
                && indexConflicts.Count == 0
                && unindexedRows.Count == 0
                && gridScanError is null;
            E2EResults.Record(
                "services.ship.readonly.all-grid-rows",
                allRowsCaptured,
                $"UIA grid count={reportedRows}, unique indexed rows={observedByIndex.Count}, missing indices=[{string.Join(",", missingIndices)}], index conflicts={indexConflicts.Count}, rejected indexed reads={rejectedCellReads.Values.Sum()}, rejected unindexed observations={rejectedUnindexedObservations.Count}, automation ids unavailable={gridScan.AutomationIdUnavailableObservations}, unindexed realizations={unindexedRows.Count}, realized row observations={rowRealizations.Values.Sum()}, viewport captures={gridScan.ViewportCaptures}, overlap rows=[{string.Join(",", gridScan.ViewportOverlapRows)}], view size={gridScan.EffectiveViewSizePercent:F2}%, step={gridScan.ViewportStepPercent:F2}%, gap repair targets={gridScan.GapRepairTargets}, recovered gaps={gridScan.GapRowsRecovered}, stagnation small moves={gridScan.StagnationSmallMoves}, unexpected scan error='{gridScanError}', elapsed={scanTimer.ElapsedMilliseconds} ms.");

            bool exactCount = reportedRows == query.Services.Length && observedByIndex.Count == reportedRows;
            E2EResults.Record(
                "services.ship.readonly.reference-count",
                exactCount,
                $"Win32_Service count={query.Services.Length}, UIA GridPattern.RowCount={reportedRows}, unique indexed UIA rows={observedByIndex.Count}.");

            bool namesMatch = multisetDifferences.Count == 0;
            E2EResults.Record(
                "services.ship.readonly.display-name-multiset",
                namesMatch,
                namesMatch
                    ? $"The UIA grid's indexed display-name multiset matches {query.Services.Length} local Win32_Service records, including duplicate names."
                    : $"Expected {query.Services.Length} Win32_Service records and saw {observedByIndex.Count} indexed UIA rows; differences={JsonSerializer.Serialize(multisetDifferences, ArtifactJsonOptions)}.");

            bool generalReadable = properties is { Opened: true, IdentityMatches: true, Readable: true };
            E2EResults.Record(
                "services.ship.readonly.general-readable",
                generalReadable,
                properties?.Summary ?? propertiesError ?? "The General Properties sheet was not opened.");
            bool labelsMatch = properties?.LocalizedLabelsMatch == true;
            E2EResults.Record(
                "services.ship.readonly.localized-properties-labels",
                labelsMatch,
                properties?.LocalizedLabelsSummary ?? propertiesError ?? "The General Properties visible labels were not captured.");
            bool cancelClosed = properties?.CancelEnabled == true && properties.CancelInvoked && properties.Closed;
            E2EResults.Record(
                "services.ship.readonly.general-cancel",
                cancelClosed,
                properties is null
                    ? propertiesError ?? "No General Properties sheet was available to cancel."
                    : $"Cancel enabled={properties.CancelEnabled}, invoked={properties.CancelInvoked}, sheet closed={properties.Closed}; {propertiesError}");

            if (string.IsNullOrEmpty(screenshotPath))
            {
                try
                {
                    screenshotPath = E2EResults.CaptureScreenshot("services-ship-readonly-list", session);
                }
                catch (Exception ex)
                {
                    E2EResults.Record(
                        "services.ship.readonly.screenshot",
                        false,
                        $"Could not save the Services screenshot ({ex.GetType().Name}): {ex.Message}");
                }
            }

            E2EResults.Note(
                "services.ship.readonly.artifact-paths",
                $"comparison={artifactPath}; screenshot={screenshotPath}; querySha256={query.JsonSha256}; uiNamesSha256={HashNames(observedByIndex)}.");
        }
        catch (Exception ex) when (ex is not AssertFailedException)
        {
            failure ??= $"Shipping Services read-only scenario failed ({ex.GetType().Name}): {ex.Message}";
            E2EResults.Record("services.ship.readonly.unhandled", false, failure);
        }
        finally
        {
            try
            {
                WriteArtifact(
                    artifactPath,
                    config,
                    query,
                    queryAttempted,
                    queryTimedOut,
                    queryElapsedMilliseconds,
                    queryError,
                    gridScanError,
                    gridRowCount,
                    gridScan,
                    actualRows,
                    rowRealizations,
                    rejectedCellReads,
                    indexConflicts,
                    unindexedRows,
                    rejectedGridObservations,
                    rejectedUnindexedObservations,
                    multisetDifferences,
                    properties,
                    screenshotPath,
                    failure);
                E2EResults.Note("services.ship.readonly.artifact-written", artifactPath);
            }
            catch (Exception ex)
            {
                E2EResults.Record(
                    "services.ship.readonly.artifact-written",
                    false,
                    $"Could not write the shipping Services evidence JSON ({ex.GetType().Name}): {ex.Message}; path='{artifactPath}'.");
            }

            session?.Dispose();
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        if (failure is not null && failures.Count == 0)
        {
            Assert.Fail(failure);
        }

        Assert.AreEqual(0, failures.Count, $"Shipping Services read-only comparison failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static ServiceQueryResult EnumerateLocalServices()
    {
        string powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");
        if (!File.Exists(powershell))
        {
            throw new FileNotFoundException("Windows PowerShell was not found for the bounded local Win32_Service query.", powershell);
        }

        const string script = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $cimServices = @(Get-CimInstance -ClassName Win32_Service -ErrorAction Stop)
            $displayNames = [System.Collections.Generic.Dictionary[string,string]]::new([System.StringComparer]::Ordinal)
            $statuses = [System.Collections.Generic.Dictionary[string,string]]::new([System.StringComparer]::Ordinal)
            foreach ($service in @(Get-Service -ErrorAction Stop)) {
                $displayNames[[string]$service.Name] = [string]$service.DisplayName
                $statuses[[string]$service.Name] = [string]$service.Status
            }
            $joined = [System.Collections.Generic.List[object]]::new()
            $missing = [System.Collections.Generic.List[string]]::new()
            foreach ($service in $cimServices) {
                $name = [string]$service.Name
                if (-not $displayNames.ContainsKey($name)) {
                    $missing.Add($name)
                    continue
                }
                $joined.Add([pscustomobject]@{
                    Name = $name
                    CimDisplayName = [string]$service.DisplayName
                    DisplayName = [string]$displayNames[$name]
                    Status = [string]$statuses[$name]
                })
            }
            $result = [pscustomobject]@{
                Services = $joined.ToArray()
                MissingServiceNames = $missing.ToArray()
            }
            ConvertTo-Json -InputObject $result -Depth 5 -Compress
            """;

        var startInfo = new ProcessStartInfo(powershell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));

        using var process = new Process { StartInfo = startInfo };
        var timer = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException("The bounded local Win32_Service query process did not start.");
        }

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit((int)QueryTimeout.TotalMilliseconds))
        {
            try
            {
                process.Kill(entireProcessTree: false);
                _ = process.WaitForExit((int)TimeSpan.FromSeconds(5).TotalMilliseconds);
                _ = Task.WhenAll(outputTask, errorTask).Wait(TimeSpan.FromSeconds(5));
            }
            catch (InvalidOperationException)
            {
                // The process exited between the timeout check and the bounded own-process cleanup.
            }

            throw new TimeoutException(
                $"The local Win32_Service query exceeded {QueryTimeout.TotalSeconds:0} seconds; only its PowerShell process was terminated.");
        }

        process.WaitForExit();
        timer.Stop();
        string json = outputTask.GetAwaiter().GetResult().Trim();
        string error = errorTask.GetAwaiter().GetResult().Trim();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The local Win32_Service query exited {process.ExitCode}; stderr='{Limit(error, 1600)}'.");
        }

        ServiceQueryPayload payload = JsonSerializer.Deserialize<ServiceQueryPayload>(json)
            ?? throw new InvalidOperationException("The local Win32_Service/Get-Service join returned empty JSON.");
        Win32Service[] services = payload.Services ?? [];
        string[] missingServiceNames = payload.MissingServiceNames ?? [];
        if (services.Any(service => string.IsNullOrEmpty(service.Name) || service.DisplayName is null || service.CimDisplayName is null || service.Status is null))
        {
            throw new InvalidOperationException("The local Win32_Service/Get-Service JSON contained a missing name or display name.");
        }

        return new ServiceQueryResult(
            services,
            missingServiceNames,
            json,
            process.ExitCode,
            timer.ElapsedMilliseconds,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant(),
            Limit(error, 1600),
            services.Where(service => !string.Equals(service.CimDisplayName, service.DisplayName, StringComparison.Ordinal)).ToArray());
    }

    private static int WaitForGridRows(AutomationElement list, TimeSpan timeout)
    {
        int rows = 0;
        bool ready = WaitUntil(
            () =>
            {
                try
                {
                    rows = list.Patterns.Grid.Pattern.RowCount.Value;
                    return rows > 0;
                }
                catch (Exception)
                {
                    return false;
                }
            },
            timeout);
        return ready ? rows : 0;
    }

    private static int CountOverlap(HashSet<int> first, HashSet<int> second) =>
        first.Count(second.Contains);

    private static HashSet<int> CaptureRealizedGridRows(
        AutomationElement list,
        int reportedRows,
        SortedDictionary<int, string> namesByIndex,
        Dictionary<int, int> realizationCounts,
        Dictionary<int, int> rejectedCellReads,
        List<IndexConflict> conflicts,
        List<string> unindexedRows,
        List<string> rejectedGridObservations,
        List<string> rejectedUnindexedObservations,
        GridScanMetrics gridScan)
    {
        var visibleIndices = new HashSet<int>();
        AutomationElement[] realizedRows = list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem));
        var gridPattern = list.Patterns.Grid.Pattern;
        foreach (AutomationElement row in realizedRows)
        {
            const string rowPrefix = "ConsoleListRow_";
            string? automationId = null;
            string? automationIdError = null;
            try
            {
                automationId = row.AutomationId;
            }
            catch (Exception ex) when (IsTransientGridObservationError(ex))
            {
                automationIdError = ex.GetType().Name;
            }

            if (string.IsNullOrEmpty(automationId))
            {
                automationId = null;
            }

            bool automationIdAvailable = automationId is not null;
            if (!automationIdAvailable)
            {
                gridScan.AutomationIdUnavailableObservations++;
            }

            bool gridItemSupported;
            int rowIndex;
            try
            {
                gridItemSupported = row.Patterns.GridItem.IsSupported;
                if (!gridItemSupported)
                {
                    unindexedRows.Add($"automationId={automationId ?? "<unavailable>"}:GridItemUnsupported");
                    continue;
                }

                rowIndex = row.Patterns.GridItem.Pattern.Row.Value;
            }
            catch (Exception ex) when (IsTransientGridObservationError(ex))
            {
                rejectedUnindexedObservations.Add(
                    $"automationId={automationId ?? "<unavailable>"}:GridItem.Row:{ex.GetType().Name}");
                continue;
            }

            if (rowIndex < 0 || rowIndex >= reportedRows)
            {
                conflicts.Add(new IndexConflict(rowIndex, "<outside grid>", "<invalid row index>"));
                continue;
            }

            if (!automationIdAvailable)
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add(
                    $"index={rowIndex}:AutomationIdUnavailable:{automationIdError ?? "null"}");
                continue;
            }

            if (automationId is not null
                && automationId.StartsWith(rowPrefix, StringComparison.Ordinal)
                && int.TryParse(automationId[rowPrefix.Length..], out int automationIndex)
                && automationIndex != rowIndex)
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add(
                    $"index={rowIndex}:AutomationIdIndexMismatch:{automationIndex}");
                continue;
            }

            visibleIndices.Add(rowIndex);
            realizationCounts[rowIndex] = realizationCounts.GetValueOrDefault(rowIndex) + 1;
            string? rowName;
            try
            {
                rowName = row.Name;
            }
            catch (Exception ex) when (IsTransientGridObservationError(ex))
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add($"index={rowIndex}:Name:{ex.GetType().Name}");
                continue;
            }

            if (string.IsNullOrEmpty(rowName))
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add($"index={rowIndex}:Name:{(rowName is null ? "null" : "empty")}");
                continue;
            }

            if (namesByIndex.TryGetValue(rowIndex, out string? previous))
            {
                if (!string.Equals(previous, rowName, StringComparison.Ordinal))
                {
                    conflicts.Add(new IndexConflict(rowIndex, previous, rowName));
                }

                continue;
            }

            string? displayName;
            try
            {
                AutomationElement cell = gridPattern.GetItem(rowIndex, 0);
                if (cell.ControlType != ControlType.DataItem || !cell.Patterns.GridItem.IsSupported
                    || cell.Patterns.GridItem.Pattern.Row.Value != rowIndex)
                {
                    rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                    continue;
                }

                displayName = cell.Name;
            }
            catch (Exception ex) when (IsTransientGridObservationError(ex))
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add($"index={rowIndex}:GridCell:{ex.GetType().Name}");
                continue;
            }

            if (string.IsNullOrEmpty(displayName))
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add($"index={rowIndex}:GridCell.Name:{(displayName is null ? "null" : "empty")}");
                continue;
            }

            if (!string.Equals(displayName, rowName, StringComparison.Ordinal))
            {
                rejectedCellReads[rowIndex] = rejectedCellReads.GetValueOrDefault(rowIndex) + 1;
                rejectedGridObservations.Add($"index={rowIndex}:GridCell.NameMismatch");
                continue;
            }

            namesByIndex.Add(rowIndex, displayName);
        }

        return visibleIndices;
    }

    private static bool IsTransientGridObservationError(Exception exception) =>
        exception is FlaUI.Core.Exceptions.PropertyNotSupportedException
            or FlaUI.Core.Exceptions.ElementNotAvailableException;

    private static PropertiesObservation InspectPropertiesPagesAndCancel(
        E2EConfig config,
        AppSession session,
        EditingDriver driver,
        AutomationElement row,
        Win32Service expected,
        out string screenshotPath,
        out string? error)
    {
        screenshotPath = string.Empty;
        error = null;
        bool invoked = false;
        bool opened = false;
        bool identityMatches = false;
        bool readable = false;
        bool returnedToGeneral = false;
        bool cancelEnabled = false;
        bool cancelInvoked = false;
        bool closed = false;
        bool localizedLabelsMatch = false;
        string serviceName = string.Empty;
        string displayName = string.Empty;
        string expectedCaption = $"{expected.DisplayName} Properties (Local Computer)";
        string status = string.Empty;
        string observedCaption = string.Empty;
        string cancelLabel = string.Empty;
        string startLabel = string.Empty;
        var pages = new List<PropertyPageObservation>();

        try
        {
            if (!session.EnsureForeground(TimeSpan.FromSeconds(3)))
            {
                error = "The Services window could not be foregrounded before activating the selected local service row.";
            }
            else
            {
                invoked = row.Patterns.Invoke.IsSupported && driver.Invoke(row.AutomationId ?? string.Empty);
                opened = invoked && driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromSeconds(10)) is not null;
                if (!opened || !driver.IsForegroundOwnedDialog())
                {
                    error = $"Properties did not open as an owned foreground sheet; Invoke={invoked}, opened={opened}.";
                }
                else
                {
                    observedCaption = Win32.TitleOf(Win32.GetForegroundWindow());
                    serviceName = driver.TextOf("ServicesGeneralServiceName");
                    displayName = driver.TextOf("ServicesGeneralDisplayName");
                    status = driver.WaitForElement("ServicesGeneralStatus", TimeSpan.FromSeconds(3))?.Name ?? string.Empty;
                    cancelLabel = driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromSeconds(3))?.Name ?? string.Empty;
                    startLabel = driver.WaitForElement("ServicesGeneralStart", TimeSpan.FromSeconds(3))?.Name ?? string.Empty;
                    AutomationElement? binaryPath = driver.WaitForElement("ServicesGeneralBinaryPath", TimeSpan.FromSeconds(3));
                    AutomationElement? startupType = driver.WaitForElement("ServicesGeneralStartupType", TimeSpan.FromSeconds(3));
                    bool generalValuesReadable = serviceName.Length > 0
                        && displayName.Length > 0
                        && status.Length > 0
                        && binaryPath is not null
                        && startupType is not null;
                    identityMatches = string.Equals(serviceName, expected.Name, StringComparison.Ordinal)
                        && string.Equals(displayName, expected.DisplayName, StringComparison.Ordinal)
                        && string.Equals(row.Name, expected.DisplayName, StringComparison.Ordinal)
                        && string.Equals(observedCaption, expectedCaption, StringComparison.Ordinal);

                    foreach (PropertyPageDefinition page in PropertyPages)
                    {
                        pages.Add(InspectPropertyPage(config, session, driver, page));
                    }

                    returnedToGeneral = SelectPropertyPage(driver, 0);
                    AutomationElement? generalTab = driver.WaitForElement("ClassicDialogTab_0", TimeSpan.FromSeconds(3));
                    returnedToGeneral = returnedToGeneral
                        && string.Equals(generalTab?.Name, "General", StringComparison.Ordinal)
                        && generalTab?.Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true;
                    bool allPagesReadable = pages.Count == PropertyPages.Length && pages.All(page => page.Matches);
                    readable = generalValuesReadable && allPagesReadable && returnedToGeneral;
                    localizedLabelsMatch = identityMatches
                        && allPagesReadable
                        && returnedToGeneral
                        && string.Equals(status, expected.Status, StringComparison.Ordinal)
                        && string.Equals(cancelLabel, "Cancel", StringComparison.Ordinal)
                        && string.Equals(startLabel, "Start", StringComparison.Ordinal);
                    screenshotPath = pages.FirstOrDefault(page => page.Key == "general")?.ScreenshotPath ?? string.Empty;

                    string[] pageErrors = pages
                        .Where(page => page.Error is not null)
                        .Select(page => $"{page.Key}: {page.Error}")
                        .ToArray();
                    if (pageErrors.Length > 0)
                    {
                        error = string.Join(" ", pageErrors);
                    }

                    if (!returnedToGeneral)
                    {
                        error = string.IsNullOrEmpty(error)
                            ? "The Properties sheet could not return to the selected General tab."
                            : error + " The sheet could not return to the selected General tab.";
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not AssertFailedException)
        {
            error ??= $"Properties-page inspection failed ({ex.GetType().Name}): {ex.Message}";
        }
        finally
        {
            try
            {
                AutomationElement? cancel = driver.WaitForElement("ServicesPropertySheetCancel", TimeSpan.FromMilliseconds(300));
                cancelEnabled = cancel?.IsEnabled == true;
                if (cancelEnabled)
                {
                    cancelInvoked = driver.Invoke("ServicesPropertySheetCancel");
                    closed = cancelInvoked && driver.WaitForNoDialog(TimeSpan.FromSeconds(8));
                }
            }
            catch (Exception ex) when (ex is not AssertFailedException)
            {
                error ??= $"The Properties sheet could not be dismissed with Cancel ({ex.GetType().Name}): {ex.Message}";
            }
        }

        if (!cancelEnabled || !cancelInvoked || !closed)
        {
            error ??= $"Cancel enabled={cancelEnabled}, invoked={cancelInvoked}, sheet closed={closed}.";
        }

        return new PropertiesObservation(
            invoked,
            opened,
            identityMatches,
            readable,
            localizedLabelsMatch,
            returnedToGeneral,
            cancelEnabled,
            cancelInvoked,
            closed,
            serviceName,
            displayName,
            status,
            observedCaption,
            expectedCaption,
            cancelLabel,
            startLabel,
            pages,
            error);
    }

    private static PropertyPageObservation InspectPropertyPage(
        E2EConfig config,
        AppSession session,
        EditingDriver driver,
        PropertyPageDefinition page)
    {
        bool selected = false;
        string tabName = string.Empty;
        string controlName = string.Empty;
        string screenshotPath = string.Empty;
        bool controlMatches = false;
        bool obsoleteControlsAbsent = page.Key != "logon";
        bool logOnSheetOwned = false;
        string? error = null;

        try
        {
            selected = SelectPropertyPage(driver, page.TabIndex);
            AutomationElement? tab = driver.WaitForElement("ClassicDialogTab_" + page.TabIndex, TimeSpan.FromSeconds(3));
            tabName = tab?.Name ?? string.Empty;
            AutomationElement? control = driver.WaitForElement(page.StableControlAutomationId, TimeSpan.FromSeconds(3));
            controlName = control?.Name ?? string.Empty;
            controlMatches = string.Equals(controlName, page.ExpectedControlName, StringComparison.Ordinal);
            if (page.Key == "logon")
            {
                logOnSheetOwned = driver.IsForegroundOwnedDialog();
                obsoleteControlsAbsent = selected
                    && logOnSheetOwned
                    && ObsoleteLogOnControlIds.All(id => driver.WaitForElement(id, TimeSpan.FromMilliseconds(100)) is null);
            }

            if (selected && tab is not null && control is not null && controlMatches)
            {
                screenshotPath = page.Key == "general"
                    ? E2EResults.CaptureScreenshot("services-ship-readonly-general", session)
                    : CapturePropertyLabelRegion(config, session, control, page.Key);
            }
        }
        catch (Exception ex) when (ex is not AssertFailedException)
        {
            error = $"{page.ExpectedTabName} page inspection failed ({ex.GetType().Name}): {ex.Message}";
        }
        if (page.Key == "logon")
        {
            E2EResults.Record(
                "services.ship.readonly.logon-obsolete-controls-absent",
                obsoleteControlsAbsent,
                $"Selected real Log On page={selected}, owned foreground sheet={logOnSheetOwned}, obsolete control ids absent={obsoleteControlsAbsent}.");
        }

        bool screenshotSaved = screenshotPath.Length > 0 && File.Exists(screenshotPath);
        var observation = new PropertyPageObservation(
            page.Key,
            page.TabIndex,
            page.ExpectedTabName,
            tabName,
            page.StableControlAutomationId,
            page.ExpectedControlName,
            controlName,
            selected && string.Equals(tabName, page.ExpectedTabName, StringComparison.Ordinal),
            controlMatches,
            obsoleteControlsAbsent,
            screenshotPath,
            error);
        E2EResults.Record(
            "services.ship.readonly.properties.page." + page.Key,
            observation.Matches && screenshotSaved,
            $"{page.ExpectedTabName} selected={observation.Selected}, tab='{tabName}', trusted label id='{page.StableControlAutomationId}' name='{controlName}' matches={controlMatches}, obsolete Log On controls absent={obsoleteControlsAbsent}, settled focused screenshot saved={screenshotSaved}, error='{error}'.");
        return observation;
    }

    private static bool SelectPropertyPage(EditingDriver driver, int index)
    {
        AutomationElement? tab = driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromSeconds(3));
        if (tab?.Patterns.SelectionItem.IsSupported != true)
        {
            return false;
        }

        try
        {
            tab.Patterns.SelectionItem.Pattern.Select();
            return WaitUntil(
                () => driver.WaitForElement("ClassicDialogTab_" + index, TimeSpan.FromMilliseconds(100))?
                    .Patterns.SelectionItem.PatternOrDefault?.IsSelected.ValueOrDefault == true,
                TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string CapturePropertyLabelRegion(
        E2EConfig config,
        AppSession session,
        AutomationElement trustedLabel,
        string pageKey)
    {
        IntPtr window = Win32.GetForegroundWindow();
        if (window == IntPtr.Zero || Win32.ProcessIdOf(window) != (uint)session.ProcessId)
        {
            throw new InvalidOperationException("The Properties page was not the owned foreground window for its focused screenshot.");
        }

        if (!Win32.GetWindowRect(window, out Win32.NativeRect nativeBounds))
        {
            throw new InvalidOperationException("Could not get the Properties window bounds for its focused screenshot.");
        }

        var windowBounds = Rectangle.FromLTRB(nativeBounds.Left, nativeBounds.Top, nativeBounds.Right, nativeBounds.Bottom);
        Rectangle captureBounds = Rectangle.Intersect(trustedLabel.BoundingRectangle, windowBounds);
        if (captureBounds.Width <= 0 || captureBounds.Height <= 0)
        {
            throw new InvalidOperationException($"The {pageKey} trusted label had no screenshot bounds inside the Properties window.");
        }

        Directory.CreateDirectory(config.ScreenshotsDir);
        string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        string path = Path.Combine(config.ScreenshotsDir, $"services-ship-readonly-properties-{pageKey}-{stamp}.png");
        using Bitmap image = WindowCapture.CaptureRegion(
            window,
            captureBounds.Location,
            captureBounds.Width,
            captureBounds.Height);
        image.Save(path, ImageFormat.Png);
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            throw new InvalidOperationException($"The focused {pageKey} Properties screenshot was not written to '{path}'.");
        }

        return path;
    }

    private static AutomationElement? FindRow(AppSession session, int index) =>
        session.Find("ConsoleListRow_" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static List<NameDifference> CompareNameMultisets(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        Dictionary<string, int> expectedCounts = CountNames(expected);
        Dictionary<string, int> actualCounts = CountNames(actual);
        return expectedCounts.Keys.Concat(actualCounts.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => new NameDifference(
                name,
                expectedCounts.GetValueOrDefault(name),
                actualCounts.GetValueOrDefault(name)))
            .Where(difference => difference.ExpectedCount != difference.ActualCount)
            .ToList();
    }

    private static Dictionary<string, int> CountNames(IEnumerable<string> names)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in names)
        {
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        return counts;
    }

    private static string HashNames(SortedDictionary<int, string> namesByIndex)
    {
        string json = JsonSerializer.Serialize(namesByIndex.Select(pair => new IndexedName(pair.Key, pair.Value)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static string ArtifactPath(E2EConfig config) => Path.Combine(
        config.ArtifactsDir,
        "services-ship-readonly",
        config.RunId,
        "comparison.json");

    private static void WriteArtifact(
        string path,
        E2EConfig config,
        ServiceQueryResult? query,
        bool queryAttempted,
        bool queryTimedOut,
        long queryElapsedMilliseconds,
        string? queryError,
        string? gridScanError,
        int gridRowCount,
        GridScanMetrics gridScan,
        IReadOnlyList<IndexedName> rows,
        IReadOnlyDictionary<int, int> rowRealizations,
        IReadOnlyDictionary<int, int> rejectedCellReads,
        IReadOnlyList<IndexConflict> indexConflicts,
        IReadOnlyList<string> unindexedRows,
        IReadOnlyList<string> rejectedGridObservations,
        IReadOnlyList<string> rejectedUnindexedObservations,
        IReadOnlyList<NameDifference> multisetDifferences,
        PropertiesObservation? properties,
        string screenshotPath,
        string? failure)
    {
        string? directory = Path.GetDirectoryName(path);
        if (directory is null)
        {
            throw new InvalidOperationException("The Services comparison artifact has no parent directory.");
        }

        Directory.CreateDirectory(directory);
        var artifact = new
        {
            runId = config.RunId,
            rid = config.Rid,
            flavor = config.Flavor,
            startedUtc = config.StartedUtc,
            elevatedToken = IsCurrentTokenElevated(),
            query = new
            {
                attempted = queryAttempted,
                process = "Windows PowerShell Get-CimInstance Win32_Service joined by exact Name to Get-Service",
                timeoutSeconds = QueryTimeout.TotalSeconds,
                timedOut = queryTimedOut,
                completed = query is not null,
                exitCode = query?.ExitCode,
                elapsedMilliseconds = queryElapsedMilliseconds,
                error = queryError,
                stderr = query?.Error,
                jsonSha256 = query?.JsonSha256,
                missingServiceNames = query?.JoinMissingNames,
                rawCimDisplayDisagreementCount = query?.RawDisplayDisagreements.Length,
                rawCimDisplayDisagreements = query?.RawDisplayDisagreements,
                outputJson = query?.Json,
                services = query?.Services,
            },
            ui = new
            {
                gridRowCount,
                gridScanError,
                gridScan = new
                {
                    elapsedMilliseconds = gridScan.ElapsedMilliseconds,
                    patternViewSizePercent = gridScan.PatternViewSizePercent,
                    effectiveViewSizePercent = gridScan.EffectiveViewSizePercent,
                    viewportStepPercent = gridScan.ViewportStepPercent,
                    viewportCaptures = gridScan.ViewportCaptures,
                    viewportOverlapRows = gridScan.ViewportOverlapRows,
                    overlapRecoveryAttempts = gridScan.OverlapRecoveryAttempts,
                    overlapRecoverySuccesses = gridScan.OverlapRecoverySuccesses,
                    nonoverlappingTransitions = gridScan.NonoverlappingTransitions,
                    gapRepairTargets = gridScan.GapRepairTargets,
                    gapRepairCaptures = gridScan.GapRepairCaptures,
                    gapRowsRecovered = gridScan.GapRowsRecovered,
                    stagnationRecoveryAttempts = gridScan.StagnationRecoveryAttempts,
                    stagnationSmallMoves = gridScan.StagnationSmallMoves,
                    stagnantMoves = gridScan.StagnantMoves,
                    automationIdUnavailableObservations = gridScan.AutomationIdUnavailableObservations,
                },
                indexedRows = rows,
                gridRowRealizationCounts = rowRealizations.OrderBy(pair => pair.Key)
                    .Select(pair => new { index = pair.Key, count = pair.Value }),
                rejectedGridCellReadCounts = rejectedCellReads.OrderBy(pair => pair.Key)
                    .Select(pair => new { index = pair.Key, count = pair.Value }),
                indexConflicts,
                unindexedRowCount = unindexedRows.Count,
                unindexedRows,
                rejectedGridObservations,
                rejectedUnindexedObservationCount = rejectedUnindexedObservations.Count,
                rejectedUnindexedObservations,
                multisetDifferences,
                uiNamesSha256 = HashRows(rows),
            },
            generalProperties = properties,
            screenshotPath,
            failure,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(artifact, ArtifactJsonOptions), new UTF8Encoding(false));
    }

    private static string HashRows(IEnumerable<IndexedName> rows)
    {
        string json = JsonSerializer.Serialize(rows.OrderBy(row => row.Index));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    private static bool IsCurrentTokenElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(condition, timeout);

    private static string Limit(string value, int maximum) =>
        value.Length <= maximum ? value : value[..maximum] + "…";

    private sealed record Win32Service(string Name, string CimDisplayName, string DisplayName, string Status);

    private sealed record ServiceQueryPayload(Win32Service[] Services, string[] MissingServiceNames);

    private sealed record ServiceQueryResult(
        Win32Service[] Services,
        string[] JoinMissingNames,
        string Json,
        int ExitCode,
        long ElapsedMilliseconds,
        string JsonSha256,
        string Error,
        Win32Service[] RawDisplayDisagreements);

    private sealed record IndexedName(int Index, string DisplayName);

    private sealed record IndexConflict(int Index, string FirstName, string LaterName);

    private sealed record NameDifference(string DisplayName, int ExpectedCount, int ActualCount);

    private sealed record PropertyPageDefinition(
        string Key,
        int TabIndex,
        string ExpectedTabName,
        string StableControlAutomationId,
        string ExpectedControlName);

    private sealed record PropertyPageObservation(
        string Key,
        int TabIndex,
        string ExpectedTabName,
        string TabName,
        string StableControlAutomationId,
        string ExpectedControlName,
        string ControlName,
        bool Selected,
        bool ControlMatches,
        bool ObsoleteControlsAbsent,
        string ScreenshotPath,
        string? Error)
    {
        public bool Matches => Selected
            && string.Equals(TabName, ExpectedTabName, StringComparison.Ordinal)
            && ControlMatches
            && ObsoleteControlsAbsent;

        public string Summary =>
            $"{ExpectedTabName}: selected={Selected}, tab='{TabName}', fixed label id='{StableControlAutomationId}', label='{ControlName}', obsolete Log On controls absent={ObsoleteControlsAbsent}, screenshot='{ScreenshotPath}', error='{Error}'.";
    }

    private sealed class GridScanMetrics
    {
        public long ElapsedMilliseconds { get; set; }

        public double PatternViewSizePercent { get; set; }

        public double EffectiveViewSizePercent { get; set; }

        public double ViewportStepPercent { get; set; }

        public int ViewportCaptures { get; set; }

        public List<int> ViewportOverlapRows { get; } = [];

        public int OverlapRecoveryAttempts { get; set; }

        public int OverlapRecoverySuccesses { get; set; }

        public int NonoverlappingTransitions { get; set; }

        public int GapRepairTargets { get; set; }

        public int GapRepairCaptures { get; set; }

        public int GapRowsRecovered { get; set; }

        public int StagnationRecoveryAttempts { get; set; }

        public int StagnationSmallMoves { get; set; }

        public int StagnantMoves { get; set; }

        public int AutomationIdUnavailableObservations { get; set; }
    }

    private sealed record PropertiesObservation(
        bool Invoked,
        bool Opened,
        bool IdentityMatches,
        bool Readable,
        bool LocalizedLabelsMatch,
        bool ReturnedToGeneral,
        bool CancelEnabled,
        bool CancelInvoked,
        bool Closed,
        string ServiceName,
        string DisplayName,
        string Status,
        string Caption,
        string ExpectedCaption,
        string CancelLabel,
        string StartLabel,
        IReadOnlyList<PropertyPageObservation> Pages,
        string? Error)
    {
        public string Summary =>
            $"Properties opened={Opened} via Invoke={Invoked}, selected row/title identity match={IdentityMatches}, four pages accessible={Readable}, service='{ServiceName}', display='{DisplayName}', status='{Status}', returned to General={ReturnedToGeneral}, Cancel closed sheet={Closed}, error='{Error}'.";

        public string LocalizedLabelsSummary =>
            $"caption='{Caption}', expected local caption='{ExpectedCaption}', General service='{ServiceName}', display='{DisplayName}', status='{Status}', Cancel='{CancelLabel}', Start='{StartLabel}', pages=[{string.Join(" | ", Pages.Select(page => page.Summary))}], localized labels match={LocalizedLabelsMatch}.";
    }
}
