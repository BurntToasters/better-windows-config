// - The result list is read only from the direct children of the view root, so a table inside a sibling pane that hosts web content is neither searched nor counted; zero or several visible direct lists stay refused.
// Properties batch failure cases considered before implementation:
// - A restoration read is usable only as a complete snapshot: a missing, truncated, unverified or mismatched applicable native count, or a changed original list class, fails restoration closed, including the read after deselection.
// - A fresh console has no selected list row; the batch starts anyway, and it is restored only when a complete snapshot shows no list row selected after the tree selection is restored.
// - A console that is not the foreground window has no focus to snapshot; focus is neither moved nor reported as restored, only as not applicable.
// - A console that exits or stops answering inside a row ends the batch at once: no later row, no restoration read and no restoration failure, and the console line names the read and the row.
// - The sheet opens only through the row's default action, so a row without InvokePattern is a partial row and never a menu or key attempt.
// - Whole-list reads dominate the time of a large family; each row reads the list once to prove its selection and once to prove its restoration, and every row is timed so the limit can be judged from the artifact.
// - Time or row bounds reached stop the batch as partial with every skipped scope in the ledger; no bound is ever reported as complete.
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Driver;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Secpol;

internal static partial class SecpolProperties
{
    private static readonly TimeSpan BatchLimit = TimeSpan.FromMinutes(45);
    private static readonly TimeSpan BatchRestoreLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan BatchTreeExpansionWait = TimeSpan.FromSeconds(3);
    private const int MaxBatchRows = 400;
    private const int MaxBatchTreeElements = 5000;

    private sealed record FamilyScope(string Family, string[] Path, string[]? PropertiesRows = null);
    private sealed record BatchExpansionChange(string Identity, string PathLabel, IReadOnlyList<SecpolInventory.PathPart> Path);
    private sealed record BatchRow(string Caption, int Index, string ListClass, AutomationElement List, AutomationElement Element, string StableIdentity);
    private sealed record BatchListSnapshot(
        AutomationElement List,
        string ListClass,
        int HeaderCount,
        int RowCount,
        List<BatchRow> Rows,
        List<BatchRow> SelectedRows,
        NativeListViewObservation NativeCount,
        bool Truncated);

    private static readonly string[] AdvancedAuditCategories =
    [
        "Account Logon", "Account Management", "Detailed Tracking", "DS Access", "Logon/Logoff",
        "Object Access", "Policy Change", "Privilege Use", "System",
    ];

    private static IReadOnlyList<FamilyScope> FixedFamilyScopes()
    {
        var scopes = new List<FamilyScope>
        {
            new("password", ["Security Settings", "Account Policies", "Password Policy"]),
            new("lockout", ["Security Settings", "Account Policies", "Account Lockout Policy"]),
            new("basic-audit", ["Security Settings", "Local Policies", "Audit Policy"]),
            new("security-options", ["Security Settings", "Local Policies", "Security Options"]),
            new("user-rights", ["Security Settings", "Local Policies", "User Rights Assignment"]),
        };
        scopes.AddRange(AdvancedAuditCategories.Select(category => new FamilyScope("advanced-audit",
        [
            "Security Settings", "Advanced Audit Policy Configuration",
            "System Audit Policies - Local Group Policy Object", category,
        ])));
        scopes.Add(new FamilyScope("global-object-access",
        [
            "Security Settings", "Advanced Audit Policy Configuration",
            "System Audit Policies - Local Group Policy Object", "Global Object Access Auditing",
        ]));
        scopes.Add(new FamilyScope("public-key-auto-enrollment",
        ["Security Settings", "Public Key Policies"],
        ["Certificate Services Client - Auto-Enrollment"]));
        return scopes;
    }

    internal static int CaptureBatchReadOnly(RepoPaths repo, bool allowElevatedReader)
    {
        JsonObject consoleBuild = SecpolBuildIdentity.ConsoleBuild();
        JsonObject oracleBuild = SecpolBuildIdentity.OracleBuild();
        var log = new SecpolOperationLog();
        using IDisposable logScope = log.Install();
        JsonObject result = NewBatchResult(fixture: false, consoleBuild, oracleBuild);
        SecpolTargetLoss? loss = null;
        bool captured = false;
        bool elevated = SessionGuards.IsElevated();
        JsonObject batchSafety = (JsonObject)result["safety"]!;
        batchSafety["elevatedReaderOptInRequested"] = allowElevatedReader;
        batchSafety["elevatedReaderOptInAccepted"] = elevated && allowElevatedReader;
        if (elevated && !allowElevatedReader)
        {
            AddFailure(result, "integrity", "elevated-reader-opt-in-required", "The already-elevated MMC reader requires the explicit --allow-elevated-reader flag; no process was started or elevated.");
        }
        else if (!elevated && allowElevatedReader)
        {
            AddFailure(result, "integrity", "elevated-reader-flag-requires-elevated-shell", "The flag is valid only when this command is already running in an elevated shell; no process was started or elevated.");
        }
        else
        {
            DateTime deadline = DateTime.UtcNow + BatchLimit;
            try
            {
                SecpolOperationLog.SetNode("(console discovery)");
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "console window discovery and identity check");
                List<SecpolCapture.Candidate> candidates = SecpolCapture.FindOpenSecpolWindowsForInventory(
                    () => SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch target discovery"));
                if (candidates.Count != 1)
                {
                    foreach (SecpolCapture.Candidate candidate in candidates) candidate.Process.Dispose();
                    AddFailure(result, "target-discovery", "ambiguous-or-missing-mmc", $"Expected exactly one already-open local Security Policy MMC, found {candidates.Count}; no process was started or controlled.");
                }
                else
                {
                    SecpolCapture.Candidate candidate = candidates[0];
                    try
                    {
                        using var health = new SecpolTargetHealth(candidate.Process.Id, candidate.Window.Hwnd, SecpolBuildIdentity.ConsoleImageName);
                        var guard = new SecpolTargetGuard(health, log);
                        try
                        {
                            Target target = OpenLiveTarget(candidate, guard, deadline, SecpolCapture.VerifyTargetForInventory,
                                "Secpol Properties batch", consoleBuild, oracleBuild);
                            result = CaptureBatchWithTarget(target, deadline, allowElevatedReader);
                            captured = result["result"]?.GetValue<string>() == "captured";
                        }
                        catch (SecpolTargetLostException lost)
                        {
                            ApplyLoss(result, lost.Loss);
                        }
                        loss = guard.Loss;
                    }
                    finally
                    {
                        candidate.Process.Dispose();
                    }
                }
            }
            catch (Exception error)
            {
                AddFailure(result, "batch", error.GetType().Name, SecpolRedactor.RedactText(error.Message));
            }
        }

        WriteArtifact(repo.Root, "properties-batch", result);
        string artifact = result["artifact"]?.GetValue<string>() ?? string.Empty;
        Console.WriteLine(loss is not null
            ? LossLine("properties-batch", loss, artifact)
            : $"secpol properties batch: {(captured ? "captured" : "partial")}; wrote {artifact}");
        return captured ? 0 : 1;
    }

    internal static JsonObject CaptureBatchFixture(Target target) =>
        CaptureBatchWithTarget(target, DateTime.UtcNow + BatchLimit, allowElevatedReader: false);

    private static JsonObject NewBatchResult(bool fixture, JsonObject? consoleBuild, JsonObject? oracleBuild) => new()
    {
        ["schemaVersion"] = 1,
        ["tool"] = fixture ? "secpol-properties-batch-fixture-e2e" : "secpol-properties-batch-observation",
        ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["fixture"] = fixture ? "synthetic WinForms MMC-like frame (toolbar Action item, native list rows, sheet on its own thread under a hidden MMCDataWindow); not classic MMC evidence" : null,
        ["environment"] = new JsonObject
        {
            ["os"] = Report.OsInfo(),
            ["elevated"] = SessionGuards.IsElevated(),
        },
        ["consoleBuild"] = consoleBuild?.DeepClone(),
        ["oracleBuild"] = oracleBuild?.DeepClone(),
        ["route"] = RowRoute,
        ["safety"] = new JsonObject
        {
            ["processStarted"] = false,
            ["processClosed"] = false,
            ["elevatedExecutionAllowed"] = false,
            ["elevatedReaderOptInRequested"] = false,
            ["elevatedReaderOptInAccepted"] = false,
            ["preexistingDialogsInteractedWith"] = false,
            ["policyControlsInvoked"] = false,
            ["rowDefaultActionInvocations"] = 0,
            ["cancelButtonInvocations"] = 0,
            ["applyInvoked"] = false,
            ["okInvoked"] = false,
            ["editingActionsInvoked"] = false,
            ["keyboardOrMouseInputSent"] = false,
            ["editValuesRead"] = false,
            ["passwordValuesRead"] = false,
            ["listItemTextReadFromPropertiesDialog"] = false,
            ["otherButtonsOrMenusInvoked"] = false,
            ["securityStateChanged"] = false,
            ["uiaCallsSynchronous"] = true,
            ["nativeUiaCallsHaveHardTimeout"] = false,
            ["healthProbe"] = "one bounded WM_NULL with SMTO_ABORTIFHUNG, sent only after a failed read; no other message is sent",
            ["stalledNativeCall"] = "may require terminating the oracle; tree and row restoration then remain unverified",
            ["treeAndRowPatternsUsed"] = new JsonArray("ExpandCollapsePattern.Expand", "ExpandCollapsePattern.Collapse", "SelectionItemPattern.Select", "SelectionItemPattern.RemoveFromSelection (only to restore a start with no selected row)", "InvokePattern.Invoke (row default action)"),
        },
        ["bounds"] = new JsonObject
        {
            ["timeLimitMinutes"] = BatchLimit.TotalMinutes,
            ["maxRows"] = MaxBatchRows,
            ["maxTreeElements"] = MaxBatchTreeElements,
            ["maxFamilyScopes"] = 16,
            ["maxVisibleListRowsPerFamily"] = MaxFamilyRows,
        },
        ["families"] = new JsonArray(),
        ["rows"] = new JsonArray(),
        ["failures"] = new JsonArray(),
        ["completeness"] = "not-asserted; every missing, ambiguous, unsupported, partial or bounded family/row remains in the ledger",
        ["result"] = "partial",
    };

    private static JsonObject CaptureBatchWithTarget(Target target, DateTime deadline, bool allowElevatedReader)
    {
        Stopwatch batchTimer = Stopwatch.StartNew();
        JsonObject result = NewBatchResult(target.IsFixture, target.ConsoleBuild, target.OracleBuild);
        JsonObject safetyMetadata = (JsonObject)result["safety"]!;
        safetyMetadata["elevatedReaderOptInRequested"] = allowElevatedReader;
        safetyMetadata["elevatedReaderOptInAccepted"] = allowElevatedReader && SessionGuards.IsElevated();
        JsonArray families = (JsonArray)result["families"]!;
        JsonArray rows = (JsonArray)result["rows"]!;
        JsonArray failures = (JsonArray)result["failures"]!;
        var expansionChanges = new Dictionary<string, BatchExpansionChange>(StringComparer.Ordinal);
        FocusSnapshot? originalFocus = null;
        TreeSnapshot? originalTree = null;
        BatchRow? originalRow = null;
        string? originalListClass = null;
        IReadOnlyList<SecpolInventory.PathPart> originalPath = [];
        HashSet<IntPtr> originalDialogs = [];
        SecpolTargetLoss? batchLoss = null;
        bool stop = false;
        bool truncated = false;
        bool consoleForeground = false;
        bool initialRowKnown = false;
        int rowsAttempted = 0;
        int rowsCaptured = 0;
        int rowsExcluded = 0;
        int rowsTimed = 0;
        double rowMillisecondsTotal = 0;
        double slowestRowMilliseconds = 0;
        string? slowestRow = null;
        int treeElementsObserved = 0;
        bool treeRestored = false;
        bool expansionRestored = false;
        bool rowRestored = false;
        bool rowDeselectedByRestoration = false;
        bool focusRestored = false;
        bool dialogsRestored = false;
        JsonArray expansionLedger = [];

        void Failure(string stage, string reason, string detail)
        {
            failures.Add(new JsonObject
            {
                ["stage"] = stage,
                ["reason"] = reason,
                ["detail"] = SecpolRedactor.RedactText(detail),
            });
        }

        // A console that is gone is the loss; anything else stays the stage failure the caller records.
        bool TakeLoss(Exception error)
        {
            if (error is SecpolTargetLostException lostError) batchLoss ??= lostError.Loss;
            else if (target.Guard?.Assess(error) is { } assessed) batchLoss ??= assessed;
            return batchLoss is not null;
        }

        void FamilyLedger(FamilyScope scope, string status, string reason, int rowCount = 0,
            string? stableIdentity = null, JsonObject? evidence = null)
        {
            var entry = new JsonObject
            {
                ["family"] = scope.Family,
                ["path"] = new JsonArray(scope.Path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                ["status"] = status,
                ["reason"] = reason,
                ["rowCount"] = rowCount,
                ["stableIdentity"] = stableIdentity,
            };
            if (scope.PropertiesRows is not null)
            {
                entry["propertiesRowAllowlist"] = new JsonArray(scope.PropertiesRows
                    .Select(caption => (JsonNode?)JsonValue.Create(caption)).ToArray());
                entry["siblingPropertiesObserved"] = false;
            }
            if (evidence is not null) entry["evidence"] = evidence.DeepClone();
            families.Add(entry);
        }

        try
        {
            VerifyTarget(target, deadline, "batch-initial-target-verification");
            consoleForeground = DriverNative.GetForegroundWindow() == target.Window.Hwnd;
            List<WinInfo> initialDialogs = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd);
            List<WinInfo> initialMenus = ProbeWindows.PopupMenus(target.Process.Id);
            if (initialDialogs.Count != 0 || initialMenus.Count != 0)
                throw Refuse("batch-preexisting-ui", "preexisting-dialog-or-menu-refused", $"Found {initialDialogs.Count} preexisting dialog(s) and {initialMenus.Count} popup menu(s); none were inspected or dismissed.");
            originalDialogs = initialDialogs.Select(dialog => dialog.Hwnd).ToHashSet();

            List<AutomationElement> selectedTreeItems = Guarded(target, () => SecpolInventory.ReadSelectedItems(target.Tree, deadline));
            if (selectedTreeItems.Count != 1)
                throw Refuse("batch-original-selection", "tree-selection-not-unique", $"Expected one selected tree item before batch; observed {selectedTreeItems.Count}.");
            originalPath = Guarded(target, () => SecpolInventory.ReadPathParts(target.Tree, selectedTreeItems[0], deadline));
            if (originalPath.Count == 0) throw Refuse("batch-original-selection", "empty-original-path", "The selected tree item had no stable path.");
            originalTree = Guarded(target, () => CaptureTreeSnapshot(target.Tree, originalPath, deadline));
            if (originalTree.ExpansionStates.Any(state => state == "pattern-unavailable"))
                throw Refuse("batch-original-expansion", "expansion-state-unavailable", "An original selected-path expansion state could not be observed; no batch navigation was performed.");

            if (consoleForeground)
            {
                HashSet<IntPtr> targetChildren = ProbeWindows.Children(target.Window.Hwnd)
                    .Where(child => child.Visible)
                    .Select(child => child.Hwnd)
                    .ToHashSet();
                originalFocus = Guarded(target, () => CaptureFocus(target, targetChildren, deadline));
            }
            string originalStablePath = SecpolInventory.StableIdentity(originalPath);
            BatchListSnapshot? initialList = TryReadBatchRows(target, originalStablePath, deadline, out string initialListFailure);
            bool initialNativeListIncomplete = initialList?.NativeCount.Applicable == true
                && (!initialList.NativeCount.CountVerified || initialList.NativeCount.CountMismatch == true);
            result["initialListObservation"] = initialList is null
                ? new JsonObject
                {
                    ["status"] = "unavailable",
                    ["reason"] = initialListFailure,
                }
                : new JsonObject
                {
                    ["status"] = initialList.Truncated || initialNativeListIncomplete ? "partial" : "observed",
                    ["listClass"] = initialList.ListClass,
                    ["headerCount"] = initialList.HeaderCount,
                    ["uiaRowCount"] = initialList.RowCount,
                    ["nativeRowCountObservation"] = initialList.NativeCount.Evidence.DeepClone(),
                    ["selectedRows"] = initialList.SelectedRows.Count,
                };
            if (initialList is null || initialList.Truncated || initialNativeListIncomplete || initialList.SelectedRows.Count > 1)
                throw Refuse("batch-original-row", "original-row-selection-unavailable",
                    $"The initial selected family view did not expose a complete list with at most one selected row; {initialListFailure}; native={initialList?.NativeCount.Evidence.ToJsonString() ?? "unavailable"}.");
            originalRow = initialList.SelectedRows.Count == 1 ? initialList.SelectedRows[0] : null;
            originalListClass = initialList.ListClass;
            initialRowKnown = true;

            result["initialState"] = new JsonObject
            {
                ["treePath"] = new JsonArray(originalPath.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
                ["treeStableIdentity"] = originalTree.StableIdentity,
                ["expansionStates"] = new JsonArray(originalTree.ExpansionStates.Select(state => (JsonNode?)JsonValue.Create(state)).ToArray()),
                ["consoleForegroundAtStart"] = consoleForeground,
                ["rowSelection"] = originalRow is null ? "none" : "one",
                ["rowCaption"] = originalRow?.Caption,
                ["rowIndex"] = originalRow?.Index,
                ["rowListClass"] = originalRow?.ListClass,
                ["focusControlType"] = originalFocus?.ControlType,
                ["focusAutomationId"] = originalFocus?.AutomationId,
            };

            foreach (FamilyScope scope in FixedFamilyScopes())
            {
                SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch family scope");
                SecpolOperationLog.SetNode(string.Join(" > ", scope.Path));
                if (rowsAttempted >= MaxBatchRows)
                {
                    truncated = true;
                    FamilyLedger(scope, "skipped", "batch-row-limit-reached");
                    Failure("batch-bound", "row-limit-reached", $"Stopped after the {MaxBatchRows}-row batch bound.");
                    stop = true;
                    break;
                }

                if (!TrySelectFamilyPath(target, scope.Family, scope.Path, expansionChanges, ref treeElementsObserved, deadline,
                        out List<SecpolInventory.PathPart> path, out string pathFailure))
                {
                    FamilyLedger(scope, "unsupported", pathFailure);
                    continue;
                }

                string stablePath = SecpolInventory.StableIdentity(path);
                JsonObject settledView = SecpolInventory.ObserveSettledViewForProperties(
                    target.Process, target.Window, target.ViewRoot, target.Tree, path, originalPath, deadline);
                if (settledView["settled"]?.GetValue<bool>() != true
                    || settledView["truncated"]?.GetValue<bool>() == true
                    || settledView["nativeListCountMismatches"]?.GetValue<int>() > 0
                    || settledView["nativeListCountsUnverified"]?.GetValue<int>() > 0)
                {
                    FamilyLedger(scope, "partial", "view-did-not-settle-or-native-list-incomplete", stableIdentity: stablePath, evidence: settledView);
                    Failure("family-view", "view-unsettled-or-incomplete", $"The selected '{string.Join(" > ", scope.Path)}' view did not settle completely with verified native list counts: {settledView.ToJsonString()}");
                    continue;
                }

                VerifyTreePathSelected(target, path, deadline);
                BatchListSnapshot? snapshot = TryReadBatchRows(target, stablePath, deadline, out string rowsFailure);
                VerifyTreePathSelected(target, path, deadline);
                if (snapshot is null)
                {
                    bool incompleteList = rowsFailure.Contains("truncated", StringComparison.Ordinal)
                        || rowsFailure.Contains("over-bound", StringComparison.Ordinal)
                        || rowsFailure.Contains("mismatch", StringComparison.Ordinal)
                        || rowsFailure.Contains("unverified", StringComparison.Ordinal);
                    FamilyLedger(scope, incompleteList ? "partial" : "unsupported", rowsFailure, stableIdentity: stablePath);
                    if (incompleteList)
                        Failure("family-rows", "visible-list-incomplete", rowsFailure);
                    continue;
                }
                bool nativeListIncomplete = snapshot.NativeCount.Applicable
                    && (!snapshot.NativeCount.CountVerified || snapshot.NativeCount.CountMismatch == true);
                if (snapshot.Truncated || nativeListIncomplete || snapshot.Rows.Count > MaxFamilyRows)
                {
                    string reason = snapshot.NativeCount.CountMismatch == true
                        ? "native-ui-automation-row-count-mismatch"
                        : snapshot.NativeCount.CountVerified == false && snapshot.NativeCount.Applicable
                            ? "native-list-count-unverified"
                            : rowsFailure.Length > 0 ? rowsFailure : "family-row-limit-or-search-truncated";
                    JsonObject rowEvidence = new()
                    {
                        ["listClass"] = snapshot.ListClass,
                        ["headerCount"] = snapshot.HeaderCount,
                        ["uiaRowCount"] = snapshot.RowCount,
                        ["nativeRowCountObservation"] = snapshot.NativeCount.Evidence.DeepClone(),
                    };
                    FamilyLedger(scope, "partial", reason, snapshot.RowCount, stablePath, rowEvidence);
                    Failure("family-rows", reason, $"The selected '{string.Join(" > ", scope.Path)}' list was incomplete: {snapshot.NativeCount.Evidence.ToJsonString()}");
                    truncated |= snapshot.Truncated || snapshot.Rows.Count > MaxFamilyRows;
                    continue;
                }

                JsonObject completeListEvidence = new()
                {
                    ["listClass"] = snapshot.ListClass,
                    ["headerCount"] = snapshot.HeaderCount,
                    ["uiaRowCount"] = snapshot.RowCount,
                    ["nativeRowCountObservation"] = snapshot.NativeCount.Evidence.DeepClone(),
                    ["settledView"] = settledView.DeepClone(),
                };
                if (scope.PropertiesRows is not null)
                {
                    completeListEvidence["propertiesRowAllowlist"] = new JsonArray(scope.PropertiesRows
                        .Select(caption => (JsonNode?)JsonValue.Create(caption)).ToArray());
                    completeListEvidence["propertiesSheetsOpenedForSiblings"] = 0;
                }
                FamilyLedger(scope, "observed", "settled-unique-family-path-and-visible-row-list", snapshot.Rows.Count, stablePath, completeListEvidence);
                Dictionary<string, int> captionCounts = snapshot.Rows
                    .GroupBy(row => row.Caption, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
                foreach (BatchRow row in snapshot.Rows)
                {
                    if (rowsAttempted >= MaxBatchRows)
                    {
                        truncated = true;
                        Failure("batch-bound", "row-limit-reached", $"Stopped after the {MaxBatchRows}-row batch bound.");
                        stop = true;
                        break;
                    }
                    if (string.IsNullOrWhiteSpace(row.Caption) || row.Caption.Length > 256
                        || row.Caption.IndexOfAny(['\r', '\n', '\0']) >= 0)
                    {
                        rows.Add(new JsonObject
                        {
                            ["family"] = scope.Family,
                            ["path"] = new JsonArray(scope.Path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                            ["status"] = "unsupported",
                            ["reason"] = "row-caption-empty-or-invalid",
                            ["rowIndex"] = row.Index,
                            ["stableIdentity"] = row.StableIdentity,
                        });
                        continue;
                    }
                    if (scope.PropertiesRows is not null
                        && !scope.PropertiesRows.Contains(row.Caption, StringComparer.Ordinal))
                    {
                        rowsExcluded++;
                        rows.Add(new JsonObject
                        {
                            ["family"] = scope.Family,
                            ["path"] = new JsonArray(scope.Path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                            ["rowCaption"] = row.Caption,
                            ["rowIndex"] = row.Index,
                            ["listClass"] = row.ListClass,
                            ["stableIdentity"] = row.StableIdentity,
                            ["status"] = "excluded",
                            ["reason"] = "outside-fixed-properties-row-allowlist",
                            ["visibleListEntryObserved"] = true,
                            ["entryClassification"] = "unknown; no sibling navigation performed",
                            ["selectionAttempted"] = false,
                            ["propertiesSheetObserved"] = false,
                        });
                        continue;
                    }
                    if (!IsValidRequest(scope.Family, row.Caption))
                    {
                        rows.Add(new JsonObject
                        {
                            ["family"] = scope.Family,
                            ["path"] = new JsonArray(scope.Path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                            ["rowCaption"] = row.Caption,
                            ["rowIndex"] = row.Index,
                            ["stableIdentity"] = row.StableIdentity,
                            ["status"] = "unsupported",
                            ["reason"] = "row-caption-outside-family-allowlist",
                        });
                        continue;
                    }
                    if (captionCounts[row.Caption] != 1)
                    {
                        rows.Add(new JsonObject
                        {
                            ["family"] = scope.Family,
                            ["path"] = new JsonArray(scope.Path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                            ["rowCaption"] = row.Caption,
                            ["rowIndex"] = row.Index,
                            ["stableIdentity"] = row.StableIdentity,
                            ["status"] = "unsupported",
                            ["reason"] = "duplicate-row-caption-cannot-route-exact-properties-command",
                        });
                        continue;
                    }

                    rowsAttempted++;
                    JsonObject ledger = new()
                    {
                        ["family"] = scope.Family,
                        ["path"] = new JsonArray(scope.Path.Select(part => (JsonNode?)JsonValue.Create(part)).ToArray()),
                        ["rowCaption"] = row.Caption,
                        ["rowIndex"] = row.Index,
                        ["listClass"] = row.ListClass,
                        ["stableIdentity"] = row.StableIdentity,
                        ["status"] = "partial",
                    };
                    rows.Add(ledger);
                    SecpolOperationLog.SetNode($"{scope.Family} row '{row.Caption}'");
                    Stopwatch rowTimer = Stopwatch.StartNew();

                    try
                    {
                        VerifyTarget(target, deadline, "batch-before-row-selection");
                        VerifyTreePathSelected(target, path, deadline);
                        Guarded(target, () =>
                        {
                            SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row SelectionItemPattern Select");
                            if (row.Element.Current.ProcessId != target.Process.Id
                                || row.List.Current.ProcessId != target.Process.Id
                                || !row.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject))
                                throw Refuse("batch-row-selection", "row-selection-pattern-unavailable-or-foreign", "The exact observed family row was foreign or did not expose SelectionItemPattern.");
                            ((SelectionItemPattern)selectionObject).Select();
                            return true;
                        });

                        JsonObject properties = CaptureWithTarget(target, scope.Family, row.Caption, deadline, null, new RowExpectation(row.Index, row.ListClass));
                        properties.Remove("consoleBuild");
                        properties.Remove("oracleBuild");
                        ledger["propertiesObservation"] = properties;
                        if (properties["targetLoss"] is not null)
                        {
                            batchLoss ??= target.Guard?.Loss;
                            ledger["status"] = "target-lost";
                            ledger["reason"] = "target-lost";
                            stop = true;
                            break;
                        }
                        bool propertiesRestored = properties["restoration"]?["restored"]?.GetValue<bool>() == true;
                        string propertyStatus = properties["result"]?.GetValue<string>() ?? "partial";
                        if (propertyStatus == "captured" && propertiesRestored)
                        {
                            ledger["status"] = "captured";
                            rowsCaptured++;
                        }
                        else if (propertiesRestored && properties["safety"]?["rowDefaultActionInvoked"]?.GetValue<bool>() != true)
                        {
                            ledger["status"] = "unsupported";
                            ledger["reason"] = "approved-row-properties-operation-was-not-available";
                        }
                        else
                        {
                            ledger["status"] = "partial";
                            ledger["reason"] = "properties-observation-or-row-restoration-incomplete";
                        }

                        if (!propertiesRestored)
                        {
                            Failure("row-restoration", "row-restoration-failed", $"Properties observation for '{row.Caption}' did not restore its starting UI state; batch stopped.");
                            stop = true;
                            break;
                        }
                    }
                    catch (Exception error)
                    {
                        if (TakeLoss(error))
                        {
                            ledger["status"] = "target-lost";
                            ledger["reason"] = "target-lost";
                        }
                        else
                        {
                            ledger["status"] = "partial";
                            ledger["reason"] = error.GetType().Name;
                            ledger["detail"] = SecpolRedactor.RedactText(error.Message);
                            Failure("row-observation", error.GetType().Name, error.Message);
                        }
                        stop = true;
                        break;
                    }
                    finally
                    {
                        double elapsed = Math.Round(rowTimer.Elapsed.TotalMilliseconds, 1);
                        ledger["elapsedMilliseconds"] = elapsed;
                        rowsTimed++;
                        rowMillisecondsTotal += elapsed;
                        if (elapsed > slowestRowMilliseconds)
                        {
                            slowestRowMilliseconds = elapsed;
                            slowestRow = $"{scope.Family}: {row.Caption}";
                        }
                    }
                }

                if (stop) break;
            }
        }
        catch (Exception error)
        {
            if (!TakeLoss(error)) Failure("batch", error.GetType().Name, error.Message);
            stop = true;
        }
        finally
        {
            batchLoss ??= target.Guard?.Loss;
            if (batchLoss is null)
            {
                DateTime restoreDeadline = DateTime.UtcNow + BatchRestoreLimit;
                try
                {
                    List<WinInfo> remainingDialogs = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd);
                    dialogsRestored = remainingDialogs.All(dialog => originalDialogs.Contains(dialog.Hwnd));
                    if (!dialogsRestored)
                        throw Refuse("batch-restoration", "unexpected-dialog-remains", "A new dialog remains after the per-row Properties observer; no unverified dialog was interacted with.");

                    if (originalTree is null || originalPath.Count == 0)
                        throw Refuse("batch-restoration", "original-tree-state-unavailable", "The original selection snapshot was unavailable.");

                    SecpolOperationLog.SetNode("(restoration)");
                    RestoreBatchExpansions(target, expansionChanges.Values, expansionLedger, restoreDeadline, out expansionRestored);
                    SelectTreePath(target, originalPath, restoreDeadline);
                    List<AutomationElement> restoredSelection = Guarded(target, () => SecpolInventory.ReadSelectedItems(target.Tree, restoreDeadline));
                    treeRestored = restoredSelection.Count == 1
                        && string.Equals(SecpolInventory.StableIdentity(Guarded(target, () => SecpolInventory.ReadPathParts(target.Tree, restoredSelection[0], restoreDeadline))), originalTree.StableIdentity, StringComparison.Ordinal);
                    if (!treeRestored) throw Refuse("batch-restoration", "original-tree-selection-not-restored", "The original selected tree path was not uniquely selected after restoration.");

                    List<string> restoredExpansionStates = Guarded(target, () => ExpansionStates(target.Tree, originalPath, restoreDeadline));
                    if (!restoredExpansionStates.SequenceEqual(originalTree.ExpansionStates, StringComparer.Ordinal))
                        throw Refuse("batch-restoration", "original-expansion-state-not-restored", "One or more initial selected-path expansion states changed or could not be verified.");
                    expansionRestored = expansionRestored && true;

                    if (!initialRowKnown || originalListClass is null)
                        throw Refuse("batch-restoration", "original-row-snapshot-unavailable", "The original row and list class were never observed.");
                    JsonObject originalView = SecpolInventory.ObserveSettledViewForProperties(
                        target.Process, target.Window, target.ViewRoot, target.Tree, originalPath, originalPath, restoreDeadline);
                    if (originalView["settled"]?.GetValue<bool>() != true || originalView["truncated"]?.GetValue<bool>() == true)
                        throw Refuse("batch-restoration", "original-view-did-not-settle", "The original result view did not settle after restoring tree selection.");
                    BatchListSnapshot? restoredRows = TryReadCompleteRestorationRows(target, originalTree.StableIdentity,
                        originalListClass, restoreDeadline, out string originalRowFailure);
                    if (restoredRows is null)
                        throw Refuse("batch-restoration", "original-list-snapshot-unavailable-or-incomplete", originalRowFailure);
                    if (originalRow is null)
                    {
                        if (restoredRows.SelectedRows.Count == 1)
                        {
                            BatchRow leftover = restoredRows.SelectedRows[0];
                            bool deselected = false;
                            Guarded(target, () =>
                            {
                                SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row SelectionItemPattern.RemoveFromSelection");
                                if (!leftover.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? leftoverPattern))
                                    throw Refuse("batch-restoration", "row-selection-pattern-unavailable", "The leftover selected row did not expose SelectionItemPattern; no deselection was invoked.");
                                ((SelectionItemPattern)leftoverPattern).RemoveFromSelection();
                                deselected = true;
                                return true;
                            });
                            rowDeselectedByRestoration = deselected;
                            restoredRows = TryReadCompleteRestorationRows(target, originalTree.StableIdentity,
                                originalListClass, restoreDeadline, out originalRowFailure)
                                ?? throw Refuse("batch-restoration", "original-list-snapshot-unavailable-or-incomplete", originalRowFailure);
                        }
                        rowRestored = restoredRows.SelectedRows.Count == 0;
                        if (!rowRestored) throw Refuse("batch-restoration", "original-row-selection-not-restored", $"The original start had no selected list row, but {restoredRows.SelectedRows.Count} remained selected after the tree selection was restored.");
                    }
                    else
                    {
                        BatchRow original = originalRow;
                        BatchRow? matchingOriginal = restoredRows.Rows.FirstOrDefault(row => row.Index == original.Index
                            && string.Equals(row.ListClass, original.ListClass, StringComparison.Ordinal)
                            && string.Equals(row.Caption, original.Caption, StringComparison.Ordinal));
                        if (matchingOriginal is null
                            || !matchingOriginal.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? originalRowPattern))
                            throw Refuse("batch-restoration", "original-row-not-found", "The exact original row identity did not reappear in the restored visible result list.");
                        ((SelectionItemPattern)originalRowPattern).Select();
                        RowTarget verifiedOriginalRow = FindSelectedRow(target, originalRow.Caption, restoreDeadline);
                        rowRestored = verifiedOriginalRow.RowIndex == originalRow.Index
                            && string.Equals(verifiedOriginalRow.ListClass, originalRow.ListClass, StringComparison.Ordinal)
                            && string.Equals(ProbeUia.Clean(verifiedOriginalRow.Row.Current.Name ?? string.Empty), originalRow.Caption, StringComparison.Ordinal);
                        if (!rowRestored) throw Refuse("batch-restoration", "original-row-selection-not-restored", "The exact original row was not uniquely selected after restoration.");
                    }

                    if (consoleForeground)
                    {
                        if (originalFocus is not null)
                        {
                            originalFocus.Element.SetFocus();
                            focusRestored = FocusMatches(originalFocus);
                        }
                        if (!focusRestored) throw Refuse("batch-restoration", "original-focus-not-restored", "The original target-owned focus was not restored and verified.");
                    }
                    VerifyTarget(target, restoreDeadline, "batch-final-target-verification");
                    dialogsRestored = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd)
                        .All(dialog => originalDialogs.Contains(dialog.Hwnd));
                    if (!dialogsRestored) throw Refuse("batch-restoration", "unexpected-dialog-remains", "A newly opened dialog remained after restoration.");
                }
                catch (Exception error)
                {
                    if (!TakeLoss(error)) Failure("restoration", error.GetType().Name, error.Message);
                    stop = true;
                }
            }
        }

        bool lost = batchLoss is not null;
        bool allRowsAccountedFor = rows.OfType<JsonObject>().All(entry => entry["status"]?.GetValue<string>() is "captured" or "excluded");
        bool autoEnrollmentTargetCaptured = rows.OfType<JsonObject>().Any(entry =>
            entry["family"]?.GetValue<string>() == "public-key-auto-enrollment"
            && entry["rowCaption"]?.GetValue<string>() == "Certificate Services Client - Auto-Enrollment"
            && entry["status"]?.GetValue<string>() == "captured");
        bool allFamiliesFound = families.OfType<JsonObject>().All(entry => entry["status"]?.GetValue<string>() == "observed");
        bool restored = !lost && treeRestored && expansionRestored && rowRestored && (!consoleForeground || focusRestored) && dialogsRestored;
        result["rowsAttempted"] = rowsAttempted;
        result["rowsCaptured"] = rowsCaptured;
        result["rowsExcluded"] = rowsExcluded;
        result["treeElementsObserved"] = treeElementsObserved;
        result["elapsedMilliseconds"] = Math.Round(batchTimer.Elapsed.TotalMilliseconds, 1);
        result["timing"] = new JsonObject
        {
            ["totalMilliseconds"] = Math.Round(batchTimer.Elapsed.TotalMilliseconds, 1),
            ["limitMilliseconds"] = BatchLimit.TotalMilliseconds,
            ["rowsTimed"] = rowsTimed,
            ["meanRowMilliseconds"] = rowsTimed == 0 ? null : Math.Round(rowMillisecondsTotal / rowsTimed, 1),
            ["slowestRowMilliseconds"] = slowestRowMilliseconds,
            ["slowestRow"] = slowestRow,
        };
        result["truncated"] = truncated;
        result["familiesAttempted"] = families.Count;
        result["restoration"] = lost
            ? new JsonObject
            {
                ["attempted"] = false,
                ["restored"] = false,
                ["impossible"] = true,
                ["impossibleReason"] = $"target-lost: the console process {batchLoss!.Phrase} during {batchLoss.During}, so no restoration read was made",
                ["treeSelectionRestored"] = false,
                ["expansionStatesRestored"] = false,
                ["expansionChanges"] = expansionLedger,
                ["rowSelectionRestored"] = false,
                ["consoleForegroundAtStart"] = consoleForeground,
                ["focusRestored"] = null,
                ["focusRestoration"] = "impossible-target-lost",
                ["dialogsRestored"] = false,
            }
            : new JsonObject
            {
                ["attempted"] = true,
                ["restored"] = restored,
                ["treeSelectionRestored"] = treeRestored,
                ["expansionStatesRestored"] = expansionRestored,
                ["expansionChanges"] = expansionLedger,
                ["rowSelectionRestored"] = rowRestored,
                ["rowSelectionAtStart"] = originalRow is null ? "none" : "one",
                ["rowDeselectedByRestoration"] = rowDeselectedByRestoration,
                ["consoleForegroundAtStart"] = consoleForeground,
                ["focusRestored"] = consoleForeground ? focusRestored : null,
                ["focusRestoration"] = !consoleForeground ? "not-applicable-console-was-not-foreground" : focusRestored ? "restored" : "not-restored",
                ["dialogsRestored"] = dialogsRestored,
            };
        JsonObject safety = (JsonObject)result["safety"]!;
        safety["rowDefaultActionInvocations"] = rows.OfType<JsonObject>()
            .Sum(entry => entry["propertiesObservation"]?["safety"]?["rowDefaultActionInvoked"]?.GetValue<bool>() == true ? 1 : 0);
        safety["cancelButtonInvocations"] = rows.OfType<JsonObject>()
            .Sum(entry => entry["propertiesObservation"]?["safety"]?["cancelButtonInvoked"]?.GetValue<bool>() == true ? 1 : 0);
        safety["securityStateChanged"] = false;
        if (lost)
        {
            Failure("target-lost", "target-lost", $"The console process {batchLoss!.Phrase} during {batchLoss.During}; the batch stopped and no later read was made.");
            result["targetLoss"] = batchLoss.ToJson();
            result["result"] = "target-lost";
            return result;
        }

        result["result"] = restored && !truncated && allRowsAccountedFor && autoEnrollmentTargetCaptured
            && allFamiliesFound && failures.Count == 0 && !stop
            ? "captured"
            : "partial";
        return result;
    }

    private static bool TrySelectFamilyPath(
        Target target,
        string family,
        IReadOnlyList<string> names,
        IDictionary<string, BatchExpansionChange> expansionChanges,
        ref int treeElementsObserved,
        DateTime deadline,
        out List<SecpolInventory.PathPart> path,
        out string failure)
    {
        path = [];
        failure = string.Empty;
        AutomationElement parent = target.Tree;
        for (int depth = 0; depth < names.Count; depth++)
        {
            if (depth > 0 && !EnsureBatchNodeExpanded(target, parent, path, expansionChanges,
                    ref treeElementsObserved, deadline, out failure))
                return false;

            List<AutomationElement> children = ReadBatchTreeChildren(parent, ref treeElementsObserved, deadline);
            string wanted = ProbeUia.Clean(names[depth]);
            var matches = new List<int>();
            for (int index = 0; index < children.Count; index++)
            {
                SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch exact path match");
                string childName = ProbeUia.Clean(ProbeUia.NameOf(children[index]));
                SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch exact path match");
                StringComparison comparison = family is "global-object-access" or "public-key-auto-enrollment"
                    ? StringComparison.Ordinal
                    : StringComparison.OrdinalIgnoreCase;
                if (string.Equals(childName, wanted, comparison)) matches.Add(index);
            }
            if (matches.Count != 1)
            {
                failure = matches.Count == 0 ? "fixed-family-path-component-not-present" : "fixed-family-path-component-ambiguous";
                return false;
            }
            int matchedIndex = matches[0];
            string actualName = ProbeUia.Clean(ProbeUia.NameOf(children[matchedIndex]));
            path.Add(new SecpolInventory.PathPart(actualName, matchedIndex));
            parent = children[matchedIndex];
        }

        AutomationElement selectedNode = SecpolInventory.ReacquireNodeByPath(target.Tree, path, deadline);
        VerifyTarget(target, deadline, "batch-before-tree-selection");
        if (selectedNode.Current.ProcessId != target.Process.Id
            || !selectedNode.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject))
        {
            failure = "fixed-family-tree-item-was-foreign-or-not-selectable";
            return false;
        }
        ((SelectionItemPattern)selectionObject).Select();
        VerifyTreePathSelected(target, path, deadline);
        failure = string.Empty;
        return true;
    }

    private static bool EnsureBatchNodeExpanded(
        Target target,
        AutomationElement node,
        IReadOnlyList<SecpolInventory.PathPart> path,
        IDictionary<string, BatchExpansionChange> expansionChanges,
        ref int treeElementsObserved,
        DateTime deadline,
        out string failure)
    {
        failure = string.Empty;
        SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch ancestor identity");
        if (node.Current.ProcessId != target.Process.Id)
        {
            failure = "family-ancestor-not-owned-by-verified-target";
            return false;
        }
        SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch expansion-state read");
        if (!node.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? patternObject))
        {
            failure = "family-ancestor-expansion-pattern-unavailable";
            return false;
        }
        var pattern = (ExpandCollapsePattern)patternObject;
        ExpandCollapseState state = pattern.Current.ExpandCollapseState;
        if (state is ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded) return true;
        if (state == ExpandCollapseState.LeafNode)
        {
            failure = "family-ancestor-observed-as-leaf";
            return false;
        }
        if (state != ExpandCollapseState.Collapsed)
        {
            failure = "family-ancestor-expansion-state-unknown";
            return false;
        }

        List<SecpolInventory.PathPart> stablePath = path.ToList();
        string identity = SecpolInventory.StableIdentity(stablePath);
        if (!expansionChanges.ContainsKey(identity))
        {
            expansionChanges.Add(identity, new BatchExpansionChange(identity,
                string.Join(" > ", stablePath.Select(part => part.Name)), stablePath));
        }
        VerifyTarget(target, deadline, "batch-before-tree-expand");
        pattern.Expand();
        DateTime settleDeadline = DateTime.UtcNow + BatchTreeExpansionWait;
        while (DateTime.UtcNow < settleDeadline)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch expansion wait");
            state = pattern.Current.ExpandCollapseState;
            if (state is ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded or ExpandCollapseState.LeafNode)
                break;
            Thread.Sleep(TimeSpan.FromMilliseconds(50));
        }
        if (state is not (ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded or ExpandCollapseState.LeafNode))
        {
            failure = "family-ancestor-expansion-not-observed";
            return false;
        }
        List<AutomationElement> children = ReadBatchTreeChildren(node, ref treeElementsObserved, deadline);
        if (state == ExpandCollapseState.LeafNode || children.Count == 0)
        {
            failure = "family-ancestor-realized-as-leaf-or-empty";
            return false;
        }
        return true;
    }

    private static List<AutomationElement> ReadBatchTreeChildren(AutomationElement parent, ref int observed, DateTime deadline)
    {
        SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch bounded tree child read");
        List<AutomationElement> children = ProbeUia.OfType(parent, ControlType.TreeItem, TreeScope.Children);
        SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch bounded tree child read");
        observed += children.Count;
        if (observed > MaxBatchTreeElements)
            throw Refuse("batch-bound", "tree-element-limit-reached", $"Tree traversal exceeded the {MaxBatchTreeElements}-element aggregate bound.");
        return children;
    }

    private static void VerifyTreePathSelected(Target target, IReadOnlyList<SecpolInventory.PathPart> path, DateTime deadline)
    {
        VerifyTarget(target, deadline, "batch-tree-selection-verification");
        List<AutomationElement> selected = Guarded(target, () => SecpolInventory.ReadSelectedItems(target.Tree, deadline));
        if (selected.Count != 1
            || !string.Equals(SecpolInventory.StableIdentity(Guarded(target, () => SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline))),
                SecpolInventory.StableIdentity(path), StringComparison.Ordinal))
            throw Refuse("batch-tree-selection-verification", "family-tree-selection-not-unique", "The target family path was not the one uniquely selected tree item.");
    }

    private static BatchListSnapshot? TryReadBatchRows(
        Target target,
        string stablePath,
        DateTime deadline,
        out string failure)
    {
        string reason = string.Empty;
        BatchListSnapshot? snapshot = Guarded(target, () => TryReadBatchRowsUnguarded(target, stablePath, deadline, out reason));
        failure = reason;
        return snapshot;
    }

    // A restoration read is evidence only when the whole list is complete and belongs to the original list class.
    private static BatchListSnapshot? TryReadCompleteRestorationRows(
        Target target,
        string stablePath,
        string expectedListClass,
        DateTime deadline,
        out string failure)
    {
        BatchListSnapshot? snapshot = TryReadBatchRows(target, stablePath, deadline, out failure);
        if (snapshot is null) return null;
        if (snapshot.Truncated)
        {
            failure = "restoration-visible-list-truncated";
            return null;
        }
        if (snapshot.NativeCount.Applicable && (!snapshot.NativeCount.CountVerified || snapshot.NativeCount.CountMismatch == true))
        {
            failure = snapshot.NativeCount.CountMismatch == true
                ? "restoration-native-list-count-mismatch"
                : "restoration-native-list-count-unverified";
            return null;
        }
        if (!string.Equals(snapshot.ListClass, expectedListClass, StringComparison.Ordinal))
        {
            failure = $"restoration-list-class-changed: expected '{expectedListClass}', observed '{snapshot.ListClass}'";
            return null;
        }
        return snapshot;
    }

    private static BatchListSnapshot? TryReadBatchRowsUnguarded(
        Target target,
        string stablePath,
        DateTime deadline,
        out string failure)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "visible family list rows read");
        AutomationElement? list = FindSingleVisibleViewRootList(target, deadline, out failure);
        if (list is null) return null;
        MinimalRows items = FindMinimalRows(list, deadline);
        if (items.Truncated || items.Rows.Count != items.RowCount || items.RowCount > MaxFamilyRows)
        {
            failure = "visible-list-row-search-truncated-or-over-bound";
            var unverified = new NativeListViewObservation(false, false, null, items.RowCount, null, new JsonObject
            {
                ["status"] = "not-read-because-ui-automation-row-set-was-truncated-or-over-bound",
                ["uiaAccessibleRowCount"] = items.RowCount,
                ["headersCaptured"] = items.HeaderCount,
                ["nativeCountRead"] = false,
                ["namesSynthesized"] = false,
            });
            return new BatchListSnapshot(list, list.Current.ClassName, items.HeaderCount, items.RowCount, [], [], unverified, true);
        }
        if (items.RowCount == 0)
        {
            failure = "visible-policy-list-has-no-rows";
            return null;
        }
        NativeListViewObservation native = SecpolNativeListView.Observe(list, items.RowCount, target.Process.Id, target.Window.Hwnd);
        if (native.Applicable && (!native.CountVerified || native.CountMismatch == true))
        {
            failure = "native-list-count-unverified-or-mismatched";
            return new BatchListSnapshot(list, list.Current.ClassName, items.HeaderCount, items.RowCount, [], [], native, false);
        }

        var rows = new List<BatchRow>();
        var selectedRows = new List<BatchRow>();
        for (int index = 0; index < items.Rows.Count; index++)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch row identity read");
            AutomationElement row = items.Rows[index];
            string caption = ProbeUia.Clean(row.Current.Name ?? string.Empty);
            string rowIdentity = stablePath + "/" + Uri.EscapeDataString(list.Current.ClassName) + ":" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ":" + Uri.EscapeDataString(caption);
            var batchRow = new BatchRow(caption, index, list.Current.ClassName, list, row, rowIdentity);
            rows.Add(batchRow);
            if (items.SelectedRows.Any(selected => selected.Equals(row))) selectedRows.Add(batchRow);
        }
        return new BatchListSnapshot(list, list.Current.ClassName, items.HeaderCount, items.RowCount, rows, selectedRows, native, false);
    }

    private static void SelectTreePath(Target target, IReadOnlyList<SecpolInventory.PathPart> path, DateTime deadline)
    {
        AutomationElement node = SecpolInventory.ReacquireNodeByPath(target.Tree, path, deadline);
        VerifyTarget(target, deadline, "batch-restore-tree-selection");
        if (node.Current.ProcessId != target.Process.Id
            || !node.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject))
            throw Refuse("batch-restoration", "original-tree-item-not-selectable", "The original tree item was foreign or lacked SelectionItemPattern.");
        ((SelectionItemPattern)selectionObject).Select();
        VerifyTreePathSelected(target, path, deadline);
    }

    private static void RestoreBatchExpansions(
        Target target,
        IEnumerable<BatchExpansionChange> changes,
        JsonArray ledger,
        DateTime deadline,
        out bool restored)
    {
        restored = true;
        foreach (BatchExpansionChange change in changes.OrderByDescending(change => change.Path.Count))
        {
            var entry = new JsonObject
            {
                ["stableIdentity"] = change.Identity,
                ["path"] = change.PathLabel,
                ["originalState"] = "Collapsed",
            };
            try
            {
                AutomationElement node = SecpolInventory.ReacquireNodeByPath(target.Tree, change.Path, deadline);
                if (!node.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? patternObject))
                    throw Refuse("batch-restoration", "expansion-pattern-unavailable", $"Could not restore expansion at '{change.PathLabel}'.");
                var pattern = (ExpandCollapsePattern)patternObject;
                ExpandCollapseState state = pattern.Current.ExpandCollapseState;
                if (state == ExpandCollapseState.Expanded)
                {
                    pattern.Collapse();
                    WaitForExpansionState(pattern, ExpandCollapseState.Collapsed, deadline, change.PathLabel);
                    entry["status"] = "collapsed-back-to-original";
                }
                else if (state == ExpandCollapseState.Collapsed)
                {
                    entry["status"] = "already-restored";
                }
                else if (state == ExpandCollapseState.LeafNode)
                {
                    entry["status"] = "realized-leaf-no-expanded-state-remains";
                    entry["leafRealized"] = true;
                }
                else
                {
                    throw Refuse("batch-restoration", "expansion-state-unknown", $"Expansion state at '{change.PathLabel}' was {state}.");
                }
            }
            catch (Exception error)
            {
                restored = false;
                entry["status"] = "failed";
                entry["detail"] = SecpolRedactor.RedactText(error.Message);
                ledger.Add(entry);
                throw;
            }
            ledger.Add(entry);
        }
    }

    private static void WaitForExpansionState(
        ExpandCollapsePattern pattern,
        ExpandCollapseState expected,
        DateTime deadline,
        string pathLabel)
    {
        DateTime waitUntil = DateTime.UtcNow + BatchTreeExpansionWait;
        while (DateTime.UtcNow < waitUntil)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties batch tree restoration");
            ExpandCollapseState state = pattern.Current.ExpandCollapseState;
            if (state == expected || expected == ExpandCollapseState.Collapsed && state == ExpandCollapseState.LeafNode) return;
            Thread.Sleep(TimeSpan.FromMilliseconds(50));
        }
        throw Refuse("batch-restoration", "expansion-state-not-restored", $"The tree node '{pathLabel}' did not return to {expected}.");
    }
}
