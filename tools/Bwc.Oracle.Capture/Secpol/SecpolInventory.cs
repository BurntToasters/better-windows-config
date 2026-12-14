// Inventory failure cases considered before implementation:
// - A node or row limit can omit reachable content; every bound must be emitted as truncation and never imply completeness.
// - Duplicate/localized captions can collide; stable identities must encode the full ancestor path and each sibling ordinal.
// - Selection or expansion can alter MMC view state, including when traversal fails; the original selection and each revealed node's
//   expansion state must be saved before changing it and restored in finally, with every restoration failure recorded.
// - A selected path may leave stale rows visible; capture must verify the selected TreeItem before associating list rows with its path.
// - UIA patterns can be missing, ambiguous, denied, unavailable, or slow; preserve exact process/window checks and emit explicit failures.
// - A privileged MMC may hide its image/window metadata from an ordinary caller; refuse with an elevation hint, retaining the Win32 error.
// - The process, owner, title, or target tree can change during enumeration; verify identity before and after observation.
// - A timeout during navigation or cleanup can leave view state uncertain; stop traversal, attempt every safe restoration, and record uncertainty.
// - MMC can expose an unexpanded lazy node as Collapsed, then realize it as LeafNode; only a fresh positive LeafNode read is a leaf, while any other failed expansion remains a failure.
// - An AutomationElement can become stale as MMC realizes lazy children; reacquire each target by its full name/index path before acting or verifying it.
// - A tree provider can publish the selection change after Select returns; re-read the target and unique selection through fresh path-based UIA queries before attribution.
// - Some tree providers expose SelectionItemPattern.IsSelected but return an empty SelectionPattern.GetSelection array; use the same bounded TreeItem fallback before refusing attribution.
// - An empty selected-item array is ambiguous: accept the target only when its fresh IsSelected is true and SelectionPattern explicitly reports a single-select tree; otherwise refuse list attribution.
// - Restoring nodes whose expansion was never changed can itself fail or alter the view; record and restore only observed inventory-owned expansion changes.
// - Broad result-pane searches can traverse every row and cell or the console tree; search only from the verified embedded view and stop at row controls.
// - Header/row counts can exceed bounds, and a changed MMC pane class/layout can defeat the expected direct path; emit explicit truncation or failure rather than claiming completeness.
// - A synthetic fixture can have different provider behavior from MMC; keep its result distinct from machine evidence and preserve live identity checks.
// - A bounded search for List/DataGrid/Table controls can hit depth/element caps inside custom MMC views and falsely report incomplete list discovery while omitting visible content.
// - A visible result pane may consist of meaningful Text/Custom/Pane controls with no list, or mix them with multiple visible lists; capture the visible control tree and each visible list separately.
// - A discovered list may be offscreen while a custom pane is the actual visible view; report zero visible lists without treating the offscreen candidate as captured or complete list evidence.
// - Selecting a tree item may leave old list/custom content visible while a provider asynchronously repaints; require repeated identical content observations within a bound and retain unstable observations as partial.
// - UIA element references can be invalidated during a repaint between samples; reacquire the visible control tree and retry only transient ElementNotAvailable failures within the settle bound, recording retry counts.
// - Mixed views can have hidden, offscreen, nested, or numerous list controls; include all visible columns and mark only actual visible-tree/list bounds as truncation.
// - A legitimate HTML/native view can be deeper than the current control-tree depth cap; raise depth only while element and deadline caps remain active, and fixture-test a nested leaf beyond the old boundary.
// - Row labels alone omit configured values; capture each visible column cell only when UIA Grid coordinates or row-child coordinates demonstrably map it to the matching header, otherwise write an explicit unknown with its reason.
// - A table can expose no GridPattern, mismatched dimensions, missing cells, or inconsistent row/column coordinates; preserve per-column unknowns and fail or truncate on actual bounds rather than guessing.
// - A value-only repaint can occur with unchanged row labels; include every captured cell value in the settled-content fingerprint so the value transition resets the stable-sample count.
// - A password Edit can appear inside visible custom content; never read its ValuePattern or TextPattern value, even while observing non-list controls.
// - Cell counts can grow as rows and columns multiply; cap grid dimensions, per-list cells, and cumulative cells, and make any omitted values explicit and partial.
// - Re-reading a large synthetic grid can exhaust the settle bound before three stable samples; keep the offline fixture small enough for repeatable settlement, while live over-bound views remain explicitly partial.
// - Overall view changes can be caused by labels as well as settings values; report whether the cell-value fingerprint itself changed during settling so the fixture proves delayed values were sampled.
// - GridPattern.GetItem crashes the classic MMC list (invalid virtual call in its provider) and, when it survives, returns the column's HeaderItem for row 0 and null for every other row; the oracle never calls it, for any list.
// - MMC row children expose their text only as Name and carry no GridItem, TableItem, or ValuePattern coordinates; map them by position only after the headers are verified and the child count, row label, and bounds all agree.
// - A row can have fewer or more direct children than the list has columns (hidden or merged cells, a truncated child list); any count other than the exact column count leaves every value of that row unknown.
// - Columns can be reordered or resized between the header read and the row read; every child's left edge, and every later child's right edge, must match its header within 2 pixels, otherwise the row stays unknown.
// - The first column's child can span the whole row, so only its left edge is compared; its right edge proves nothing and must not be required to match.
// - An offscreen row reports empty bounds and cannot prove its own column positions; accept it only when another row of the same list in the same capture passed the full bounds proof and none failed it.
// - A row whose children are only partly offscreen has inconsistent bounds; treat it as a failed bounds proof, never as an offscreen row.
// - An empty or whitespace row label proves nothing about the first child; refuse positional mapping for it.
// - A cell can have empty text; read ValuePattern or TextPattern as a fallback, and keep it an explicit unknown with a reason when nothing readable remains, never an invented empty string.
// - ProbeUia.Trim cuts text at 400 characters and appends an ellipsis; a long account list used as a cell value would be a wrong value marked captured, so cell text is taken raw, cut only at MaxVisibleTextCharacters, and flagged truncated when cut.
// - The row label in the rows JSON is the ProbeUia.Trim form of the row Name; compare it only with the first child's text under the same trimming, while the captured value stays raw.
// - Columns past the visible right edge report empty header bounds and empty child bounds; each such column is an explicit unknown saying it is outside the visible area, never a guess and never a reason to drop the visible columns.
// - A visible row's child must expose bounds exactly where its header does; a child with bounds under a clipped header, or without bounds under a visible header, is a bounds mismatch.
// - If the first column's header has no bounds, nothing anchors the positional mapping; refuse the whole row.
// - An offscreen row accepted through other proven rows can read only the columns whose header has bounds; the clipped columns stay unknown.
// - Probing coordinate patterns on every cell of a large list wastes cross-process calls when the provider has none; decide per list from its first rows, and map rows without coordinates only by the positional proof.
// - The console can crash mid-read and stay alive with visible windows while Windows collects it, so Process.HasExited stays false; a failed read classifies the target (responding, not-responding, exited) before it is reported.
// - A lost target must end the traversal at once: no later read, no restoration attempt, and no stable-path failure invented after the loss; restoration is recorded as impossible because the target was lost.
// - A target that answers again is not lost, and a deadline overrun while it answers keeps today's partial result; only a target that exited or stays unresponsive is a loss, and its result starts with target-lost.
// - The loss artifact must say which read family and exact call was in progress, the recent calls, the exit code (or why it is unknown), and a crash dump name in %LOCALAPPDATA% form; it is written for a loss before the traversal starts and in final verification too.
// - Console and oracle builds must be recorded before the first read, so a break after a Windows or oracle change can be compared with an older artifact; the fixture artifact carries both.
// - A swallowed provider failure (a COM error turned into an unknown cell value) can hide a dead target; it is reported to the guard so the target is checked once, without extra work on a healthy run.
// - A read-family skip must name every skipped family (and those it implies), keep their values unknown with the reason "skipped by operator", and never report captured or return 0; the tree and the view walk cannot be skipped.
// - Control text cut by ProbeUia.Trim at 400 characters without textTruncated would be a wrong value presented as whole; control text is taken raw and cut only at the flagged MaxVisibleTextCharacters bound.
// - An unelevated reader of an elevated console cannot hold the process handle; the exit code is then unknown with the reason and the run continues on the window probe.
// - Header identity must be the raw UIA Name on both sides: ProbeUia.Clean deletes ampersands and trims, so a genuine 'Audit Events ' HeaderItem was
//   refused against the cleaned TablePattern name and every value of that column stayed unknown.
// - The headers JSON description is ProbeUia.Trim-cut at 400 characters; identity must come from the full cached raw HeaderItem Name, and a header
//   description that was cut must be refused rather than matched as a prefix or presented as the full column name.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;
using Rect = System.Windows.Rect;

namespace Bwc.Oracle.Capture.Secpol;

// This command changes only the existing MMC tree's selection and expansion state while inventorying it.
// It restores those UI states in a finally block and never invokes menus, buttons, or policy controls.
// UIA operations run synchronously; elapsed time is checked between calls, not enforced inside a native call. A stalled
// native call may require terminating this process, in which case finally cannot run and view restoration is unverified.
internal static class SecpolInventory
{
    private static readonly TimeSpan TotalDeadline = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RestoreDeadline = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ExpansionWait = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ContentSettleLimit = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ContentSettleMinimum = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan ContentSettlePoll = TimeSpan.FromMilliseconds(100);
    private const int MaxNodes = 1200;
    private const int MaxDepth = 48;
    private const int MaxListsPerNode = 16;
    private const int MaxHeadersPerList = 64;
    private const int MaxRowsPerList = 400;
    private const int MaxTotalListControls = 2400;
    private const int MaxTotalHeaders = 6000;
    private const int MaxTotalRows = 24000;
    private const int MaxVisibleControlSearchElements = 200;
    private const int MaxVisibleControlSearchDepth = 4;
    private const int MaxVisibleViewElements = 1600;
    private const int MaxVisibleViewDepth = 24;
    private const int MaxVisibleTextCharacters = 4096;
    private const int MaxTransientViewSnapshotRetries = 12;
    private const int MaxPaneObservationElements = 200;
    private const int MaxPaneObservationDepth = 4;
    private const int MaxCellValuesPerList = 4800;
    private const int MaxTotalCellValues = 24000;
    private const int CoordinateProbeRows = 3;
    private const double BoundsTolerancePixels = 2;
    private const string ClippedColumnReason = "column is outside the visible area of the list (its header exposes no bounds); widening the console window makes it readable";
    private const string CachedNameSource = "cached Name of direct row child";

    internal sealed record PathPart(string Name, int SiblingIndex);
    internal sealed record ConsoleView(AutomationElement EmbeddedView, AutomationElement Tree);

    private sealed class NodeState
    {
        internal required string Name { get; init; }
        internal required string Identity { get; init; }
        internal required List<PathPart> Path { get; init; }
        internal required int Depth { get; init; }
        internal ExpandCollapseState? InitialExpansion { get; init; }
        internal bool ExpansionReadFailed { get; init; }
        internal bool? InitiallySelected { get; init; }
        internal bool ExpansionActionAttempted { get; set; }
        internal bool ExpansionChanged { get; set; }
        internal bool ExpansionRestored { get; set; }
        internal bool LeafRealized { get; set; }
        internal JsonObject? Evidence { get; set; }
    }

    private sealed record ExpansionObservation(
        ExpandCollapseState? State,
        bool ExpandActionAvailable,
        bool ExpandActionAttempted,
        bool ExpansionChanged,
        bool LeafRealized,
        string? Failure);

    internal sealed record RunOptions(
        SecpolTargetGuard? Guard,
        JsonObject? ConsoleBuild,
        JsonObject? OracleBuild,
        JsonObject? LiveEvidence,
        SecpolReadSkip Skip)
    {
        internal static readonly RunOptions Default = new(null, null, null, null, SecpolReadSkip.None);
    }

    private sealed record SelectionObservation(bool Verified, string? Detail);

    private sealed record SelectionSetObservation(bool Verified, string Description);

    internal sealed record PaneItems(
        JsonArray Headers,
        int HeaderCount,
        JsonArray Rows,
        int RowCount,
        bool Truncated,
        List<AutomationElement> HeaderElements,
        List<AutomationElement> RowElements);

    private sealed record CellValueCapture(int Captured, int Unknown, int Observed, bool Truncated, string Status, string Method);

    private sealed record CellCoordinates(int Row, int Column, AutomationElement? ContainingGrid);

    private sealed record CellValueRead(
        string? Value,
        string? Source,
        string? Reason,
        bool Truncated,
        bool ValueAvailable);

    private sealed record ViewSample(
        JsonObject Evidence,
        string Fingerprint,
        string CellValueFingerprint,
        int ListControls,
        int Headers,
        int Rows,
        int CellValuesCaptured,
        int CellValuesUnknown,
        int CellValuesObserved,
        int NativeListCountsCaptured,
        int NativeListCountMismatches,
        int NativeListCountsUnverified,
        bool Truncated);

    private sealed record SettledViewObservation(
        ViewSample Sample,
        bool Settled,
        int Samples,
        int StableSamples,
        bool ChangedDuringObservation,
        bool CellValuesChangedDuringObservation,
        bool CellValueChangeResetSettling,
        int TransientRetries,
        double ElapsedMilliseconds);

    private sealed class InventoryRun
    {
        private readonly Process process;
        private readonly WinInfo window;
        private readonly AutomationElement resultPaneRoot;
        private readonly AutomationElement tree;
        private readonly string? fixtureName;
        private Action? beforeFrameCommandCapture;
        private readonly DateTime deadline;
        private readonly List<NodeState> states = [];
        private readonly HashSet<string> identities = new(StringComparer.Ordinal);
        private readonly JsonArray nodes = [];
        private readonly JsonArray failures = [];
        private readonly List<PathPart> originalSelectionPath;
        private readonly RunOptions options;
        private bool restoreStarted;
        private bool truncated;
        private bool stopped;
        private int visited;
        private int listControlsCaptured;
        private int headersCaptured;
        private int rowsCaptured;
        private int cellValuesCaptured;
        private int cellValuesUnknown;
        private int cellValuesObserved;
        private int nativeListCountsCaptured;
        private int nativeListCountMismatches;
        private int nativeListCountsUnverified;
        private int frameCommandObservations;
        private int frameCommandObservationsUnknown;
        private int frameCommandSelectionMismatches;
        private int frameCommandObservationsTruncated;
        private int frameCommandSourcesIncomplete;

        internal InventoryRun(Process process, WinInfo window, AutomationElement resultPaneRoot, AutomationElement tree,
            List<PathPart> originalSelectionPath, DateTime deadline, string? fixtureName = null,
            Action? beforeFrameCommandCapture = null, RunOptions? options = null)
        {
            this.options = options ?? RunOptions.Default;
            this.process = process;
            this.window = window;
            this.resultPaneRoot = resultPaneRoot;
            this.tree = tree;
            this.originalSelectionPath = originalSelectionPath;
            this.deadline = deadline;
            this.fixtureName = fixtureName;
            if (beforeFrameCommandCapture is not null && fixtureName is null)
                throw new ArgumentException("A selection-mismatch callback is allowed only for an explicit offline fixture.", nameof(beforeFrameCommandCapture));
            this.beforeFrameCommandCapture = beforeFrameCommandCapture;
        }

        internal JsonObject Execute()
        {
            JsonObject restoration = new() { ["attempted"] = false, ["restored"] = false };
            try
            {
                SecpolOperationLog.SetNode("(console tree roots)");
                List<AutomationElement> roots = RunSynchronously(
                    () => ReadChildren(tree, "console tree root", deadline),
                    deadline,
                    "Secpol console tree roots");
                if (roots.Count == 0)
                {
                    ThrowIfLost(new InvalidOperationException("The Secpol console tree exposed no root TreeItems."));
                    AddFailure("tree-root", "no-root-tree-items", "The Secpol console tree exposed no root TreeItems.");
                }
                else
                {
                    for (int i = 0; i < roots.Count && !stopped; i++)
                    {
                        Visit(roots[i], [], i);
                    }
                }
            }
            catch (SecpolTargetLostException)
            {
                stopped = true;
            }
            catch (Exception error)
            {
                AddFailure("inventory", error.GetType().Name, error.Message);
            }
            finally
            {
                if (options.Guard?.Loss is { } earlyLoss)
                {
                    restoration = RestorationImpossible(earlyLoss);
                }
                else
                {
                    try
                    {
                        restoration = RestoreView();
                    }
                    catch (SecpolTargetLostException)
                    {
                        restoration = RestorationImpossible(options.Guard!.Loss!);
                    }
                    catch (Exception error)
                    {
                        AddFailure("restore", error.GetType().Name, error.Message);
                        restoration = new JsonObject
                        {
                            ["attempted"] = true,
                            ["restored"] = false,
                            ["selectionRestored"] = false,
                            ["failures"] = new JsonArray(Failure("restore", error, null)),
                        };
                    }
                }
            }

            SecpolTargetLoss? loss = options.Guard?.Loss;
            if (loss is not null) AddFailure("target-lost", "target-lost", $"The console process {loss.Phrase} during {loss.During}; the traversal stopped and no later read was made.");

            JsonObject mmcEvidence = fixtureName is null
                ? options.LiveEvidence ?? LiveMmcEvidence(process, window)
                : new JsonObject
                {
                    ["fixtureName"] = fixtureName,
                    ["window"] = SecpolCapture.CaptureWindow(window),
                    ["processControl"] = "synthetic WinForms TreeView/ListView fixture only",
                    ["treeDiscovery"] = "explicit fixture TreeView handle",
                    ["resultPaneDiscovery"] = "explicit synthetic fixture panel handle; mixed visible control tree and list rows are observed separately",
                };

            JsonObject result = new()
            {
                ["schemaVersion"] = 1,
                ["tool"] = fixtureName is null ? "secpol-tree-inventory" : "secpol-inventory-fixture-e2e",
                ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["environment"] = new JsonObject
                {
                    ["os"] = Report.OsInfo(),
                    ["elevated"] = SessionGuards.IsElevated(),
                },
                ["consoleBuild"] = options.ConsoleBuild,
                ["oracleBuild"] = options.OracleBuild,
                ["mmc"] = mmcEvidence,
                ["originalSelectionPath"] = new JsonArray(originalSelectionPath.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
                ["originalSelectionStableIdentity"] = StableIdentity(originalSelectionPath),
                ["nodesVisited"] = visited,
                ["resultListControlsCaptured"] = listControlsCaptured,
                ["headersCaptured"] = headersCaptured,
                ["rowsCaptured"] = rowsCaptured,
                ["cellValuesCaptured"] = cellValuesCaptured,
                ["cellValuesUnknown"] = cellValuesUnknown,
                ["cellValuesObserved"] = cellValuesObserved,
                ["nativeListCountsCaptured"] = nativeListCountsCaptured,
                ["nativeListCountMismatches"] = nativeListCountMismatches,
                ["nativeListCountsUnverified"] = nativeListCountsUnverified,
                ["frameCommandObservations"] = frameCommandObservations,
                ["frameCommandObservationsUnknown"] = frameCommandObservationsUnknown,
                ["frameCommandSelectionMismatches"] = frameCommandSelectionMismatches,
                ["frameCommandObservationsTruncated"] = frameCommandObservationsTruncated,
                ["frameCommandSourcesIncomplete"] = frameCommandSourcesIncomplete,
                ["frameCommandStateCompleteness"] = frameCommandObservations == 0 || frameCommandObservationsUnknown > 0
                    || frameCommandSelectionMismatches > 0 || frameCommandObservationsTruncated > 0 || frameCommandSourcesIncomplete > 0
                    ? "incomplete"
                    : "incomplete-dynamic-and-context-menus-unknown",
                ["bounds"] = new JsonObject
                {
                    ["maxNodes"] = MaxNodes,
                    ["maxDepth"] = MaxDepth,
                    ["timeLimitSeconds"] = TotalDeadline.TotalSeconds,
                    ["maxListsPerNode"] = MaxListsPerNode,
                    ["maxTotalListControls"] = MaxTotalListControls,
                    ["maxHeadersPerList"] = MaxHeadersPerList,
                    ["maxTotalHeaders"] = MaxTotalHeaders,
                    ["maxRowsPerList"] = MaxRowsPerList,
                    ["maxTotalRows"] = MaxTotalRows,
                    ["maxVisibleControlSearchElements"] = MaxVisibleControlSearchElements,
                    ["maxVisibleControlSearchDepth"] = MaxVisibleControlSearchDepth,
                    ["maxVisibleViewElements"] = MaxVisibleViewElements,
                    ["maxVisibleViewDepth"] = MaxVisibleViewDepth,
                    ["maxVisibleTextCharacters"] = MaxVisibleTextCharacters,
                    ["maxCellValuesPerList"] = MaxCellValuesPerList,
                    ["maxTotalCellValues"] = MaxTotalCellValues,
                    ["contentSettleLimitMilliseconds"] = ContentSettleLimit.TotalMilliseconds,
                    ["contentSettleMinimumMilliseconds"] = ContentSettleMinimum.TotalMilliseconds,
                    ["contentSettlePollMilliseconds"] = ContentSettlePoll.TotalMilliseconds,
                    ["maxPaneObservationElements"] = MaxPaneObservationElements,
                    ["maxPaneObservationDepth"] = MaxPaneObservationDepth,
                },
                ["nodes"] = nodes,
                ["truncated"] = truncated,
                ["completeness"] = "not-asserted",
                ["skippedFamilies"] = options.Skip.ToJson(),
                ["targetLoss"] = loss?.ToJson(),
                ["failures"] = failures,
                ["restoration"] = restoration,
                ["safety"] = SafetyJson(),
            };
            if (fixtureName is not null) result["fixture"] = fixtureName;
            result["result"] = loss is not null
                ? $"target-lost; the console process {loss.Phrase}; evidence is partial and restoration was impossible"
                : truncated || failures.Count > 0 || restoration["restored"]?.GetValue<bool>() != true || options.Skip.Any
                    ? "partial"
                    : "captured; completeness not asserted";
            return result;
        }

        private JsonObject CaptureFrameCommands(IReadOnlyList<PathPart> expectedPath)
        {
            using IDisposable familyScope = SecpolOperationLog.Family(SecpolReadFamily.FrameCommands);
            bool selectedBefore = RunSynchronously(
                () => IsOnlySelectionAtPath(tree, expectedPath, deadline),
                deadline,
                "Secpol pre-command selection verification");
            List<PathPart>? actualPath = ReadCurrentSelectionPath();
            if (!selectedBefore)
            {
                return SecpolFrameCommandState.SelectionMismatch(expectedPath, actualPath,
                    "The expected TreeItem was not the unique selection immediately before command sampling.");
            }

            JsonObject? observed = null;
            Exception? captureError = null;
            try
            {
                if (fixtureName is null)
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.FrameCommands, "target identity verification before command observation");
                    RunSynchronously(() =>
                    {
                        SecpolCapture.VerifyTargetForInventory(process, window, () => CheckDeadline(deadline, "Secpol command target identity"));
                        return true;
                    }, deadline, "Secpol command target identity verification");
                }

                SecpolOperationLog.Begin(SecpolReadFamily.FrameCommands, "passive frame command observation (HMENU and toolbars)");
                observed = RunSynchronously(
                    () => SecpolFrameCommandState.Capture(window.Hwnd, process.Id, deadline),
                    deadline,
                    "Secpol passive frame command observation");
            }
            catch (Exception error) when (error is not SecpolTargetLostException)
            {
                captureError = error;
            }

            bool selectedAfter = RunSynchronously(
                () => IsOnlySelectionAtPath(tree, expectedPath, deadline),
                deadline,
                "Secpol post-command selection verification");
            actualPath = ReadCurrentSelectionPath();
            if (!selectedAfter)
            {
                return SecpolFrameCommandState.SelectionMismatch(expectedPath, actualPath,
                    "The unique selected TreeItem changed during passive command sampling; all sampled command values were discarded.");
            }

            if (captureError is not null)
            {
                return SecpolFrameCommandState.ObservationFailure(expectedPath, actualPath,
                    "Passive command observation failed: " + captureError.GetType().Name,
                    selectedPathVerified: true);
            }

            if (fixtureName is null)
            {
                try
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.FrameCommands, "target identity re-verification after command observation");
                    RunSynchronously(() =>
                    {
                        SecpolCapture.VerifyTargetForInventory(process, window, () => CheckDeadline(deadline, "Secpol command target identity"));
                        return true;
                    }, deadline, "Secpol command target identity re-verification");
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    return SecpolFrameCommandState.ObservationFailure(expectedPath, actualPath,
                        "The verified target identity changed during command observation: " + error.GetType().Name,
                        selectedPathVerified: true);
                }
            }

            if (observed is null)
                return SecpolFrameCommandState.ObservationFailure(expectedPath, actualPath,
                    "The passive command sampler returned no observation.", selectedPathVerified: true);
            observed["expectedSelectedPath"] = new JsonArray(expectedPath.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray());
            observed["actualSelectedPath"] = new JsonArray(actualPath?.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()
                ?? Array.Empty<JsonNode?>());
            observed["selectedPathVerified"] = true;
            return observed;
        }

        private List<PathPart>? ReadCurrentSelectionPath()
        {
            List<AutomationElement> current = RunSynchronously(
                () => ReadSelectedItems(tree, deadline),
                deadline,
                "Secpol current command selection read");
            if (current.Count != 1) return null;
            return RunSynchronously(
                () => ReadPathParts(tree, current[0], deadline),
                deadline,
                "Secpol current command selection path");
        }

        private void Visit(AutomationElement element, List<PathPart> parentPath, int siblingIndex)
        {
            if (stopped) return;
            if (DateTime.UtcNow >= deadline)
            {
                StopAtBound("time-limit", $"Inventory stopped at the {TotalDeadline.TotalMinutes:0}-minute time limit.");
                return;
            }
            if (visited >= MaxNodes)
            {
                StopAtBound("node-limit", $"Inventory stopped at the {MaxNodes}-node limit.");
                return;
            }

            visited++;
            SecpolOperationLog.SetNode(parentPath.Count == 0 ? "(console tree roots)" : string.Join(" > ", parentPath.Select(part => part.Name)));
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "TreeItem Name read", null, siblingIndex);
            string name = RunSynchronously(() => ProbeUia.Clean(ProbeUia.NameOf(element)), deadline, "Secpol tree item name");
            var path = new List<PathPart>(parentPath) { new(name, siblingIndex) };
            SecpolOperationLog.SetNode(string.Join(" > ", path.Select(part => part.Name)));
            string identity = StableIdentity(path);
            if (!identities.Add(identity))
            {
                AddFailure("tree-identity", "duplicate-path-identity", "Two UIA TreeItems produced the same path identity.", identity);
                return;
            }

            ExpandCollapseState? initialExpansion = null;
            bool expansionReadFailed = false;
            try
            {
                initialExpansion = RunSynchronously(() => ReadExpansionAtPath(tree, path, deadline), deadline, "Secpol tree item expansion state");
            }
            catch (Exception error) when (error is not SecpolTargetLostException)
            {
                expansionReadFailed = true;
            }

            bool? initiallySelected = null;
            try
            {
                initiallySelected = RunSynchronously(() => IsSelectedAtPath(tree, path, deadline), deadline, "Secpol tree item selection state");
            }
            catch (Exception error) when (error is not SecpolTargetLostException)
            {
                // This is observational metadata; the exact original selection is restored separately.
            }

            var state = new NodeState
            {
                Name = name,
                Identity = identity,
                Path = path,
                Depth = path.Count,
                InitialExpansion = initialExpansion,
                ExpansionReadFailed = expansionReadFailed,
                InitiallySelected = initiallySelected,
                LeafRealized = initialExpansion == ExpandCollapseState.LeafNode,
            };
            states.Add(state);

            JsonObject node = new()
            {
                ["path"] = PathJson(path),
                ["pathLabel"] = string.Join(" > ", path.Select(part => part.Name)),
                ["stableIdentity"] = identity,
                ["initialExpansionState"] = initialExpansion?.ToString() ?? (expansionReadFailed ? "unavailable" : "unsupported"),
                ["initiallySelected"] = initiallySelected,
                ["selectionStatus"] = "not-attempted",
                ["listStatus"] = "not-captured",
                ["childrenCount"] = 0,
                ["leafRealization"] = initialExpansion == ExpandCollapseState.LeafNode ? "observed-initially" : null,
                ["failures"] = new JsonArray(),
            };
            nodes.Add(node);
            state.Evidence = node;

            if (path.Count > MaxDepth)
            {
                truncated = true;
                NodeFailure(node, "depth-limit", $"Path depth exceeds the {MaxDepth}-level limit.");
                return;
            }
            if (expansionReadFailed)
            {
                NodeFailure(node, "expansion-state", "Could not read the original tree expansion state.");
            }

            bool selected = false;
            string? selectionDetail = null;
            try
            {
                SelectionObservation observation = RunSynchronously(() => SelectPathAndVerify(tree, path, deadline), deadline, "Secpol tree item selection");
                selected = observation.Verified;
                selectionDetail = observation.Detail;
                node["selectionStatus"] = selected ? "selected-and-verified" : "selection-pattern-unavailable-or-not-selected";
                node["selectionVerification"] = selectionDetail;
            }
            catch (Exception error) when (error is not SecpolTargetLostException)
            {
                node["selectionStatus"] = "selection-failed";
                NodeFailure(node, "select", error.GetType().Name + ": " + error.Message);
            }

            if (!selected && node["selectionStatus"]?.GetValue<string>() != "selection-failed")
            {
                NodeFailure(node, "select", selectionDetail ?? "The selected TreeItem could not be verified; result-list data was not attributed to this path.");
            }
            if (selected)
            {
                try
                {
                    SettledViewObservation observation = RunSynchronously(
                        () => CaptureSettledView(tree, path, resultPaneRoot, deadline),
                        deadline,
                        "Secpol settled view observation");
                    bool sameSelection = RunSynchronously(() => IsOnlySelectionAtPath(tree, path, deadline), deadline, "Secpol post-list selection verification");
                    if (!sameSelection)
                    {
                        node["listStatus"] = "discarded-selection-changed";
                        NodeFailure(node, "post-list-selection", "The target TreeItem was not still the unique selected item immediately after settled view observation; content was discarded.");
                        truncated = true;
                        stopped = true;
                        return;
                    }

                    ViewSample sample = observation.Sample;
                    JsonObject lists = sample.Evidence;
                    lists["contentSettlement"] = new JsonObject
                    {
                        ["status"] = observation.Settled ? "settled" : "unstable",
                        ["sampleCount"] = observation.Samples,
                        ["stableSampleCount"] = observation.StableSamples,
                        ["changedDuringObservation"] = observation.ChangedDuringObservation,
                        ["cellValuesChangedDuringObservation"] = observation.CellValuesChangedDuringObservation,
                        ["cellValueChangeResetSettling"] = observation.CellValueChangeResetSettling,
                        ["transientSnapshotRetries"] = observation.TransientRetries,
                        ["elapsedMilliseconds"] = Math.Round(observation.ElapsedMilliseconds, 1),
                        ["fingerprint"] = sample.Fingerprint,
                        ["method"] = "repeated visible-control, list-header, row-label, and captured cell-value snapshots; requires three consecutive identical samples after minimum settle delay",
                    };
                    string freshness = observation.Settled
                        ? "content settled across repeated observations; selected path was verified throughout; authoritative provider linkage between tree node and view content remains unavailable"
                        : "content did not settle within the observation bound; latest visible snapshot is retained as partial evidence";
                    lists["contentFreshness"] = freshness;
                    lists["rowFreshness"] = freshness;
                    node["resultLists"] = lists;
                    node["listStatus"] = lists["status"]?.GetValue<string>() ?? "unavailable";

                    if (lists["contentReadFailures"] is JsonArray { Count: > 0 } contentReadFailures)
                    {
                        string readFailureDetail = string.Join("; ", contentReadFailures
                            .Take(8)
                            .Select(failure => failure?["detail"]?.GetValue<string>())
                            .Where(detail => !string.IsNullOrWhiteSpace(detail)));
                        NodeFailure(node, "view-content-read", readFailureDetail.Length == 0
                            ? "One or more visible controls exposed a content read failure."
                            : readFailureDetail);
                    }

                    if (sample.Truncated)
                    {
                        truncated = true;
                        JsonArray? reasons = lists["truncationReasons"] as JsonArray;
                        string detail = reasons is { Count: > 0 }
                            ? string.Join("; ", reasons!.Select(reason => reason?.GetValue<string>()).Where(reason => !string.IsNullOrWhiteSpace(reason)))
                            : "Visible view controls, lists, headers, or rows exceeded a capture limit.";
                        NodeFailure(node, "view-limit", detail);
                    }

                    if (!observation.Settled)
                    {
                        NodeFailure(node, "content-settle", $"Visible view content did not reach three identical observations within {ContentSettleLimit.TotalSeconds:0.###} seconds.");
                        return;
                    }

                    listControlsCaptured += sample.ListControls;
                    headersCaptured += sample.Headers;
                    rowsCaptured += sample.Rows;
                    cellValuesCaptured += sample.CellValuesCaptured;
                    cellValuesUnknown += sample.CellValuesUnknown;
                    cellValuesObserved += sample.CellValuesObserved;
                    nativeListCountsCaptured += sample.NativeListCountsCaptured;
                    nativeListCountMismatches += sample.NativeListCountMismatches;
                    nativeListCountsUnverified += sample.NativeListCountsUnverified;
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    node["listStatus"] = "view-capture-failed";
                    NodeFailure(node, "visible-view", error.GetType().Name + ": " + error.Message);
                }
            }

            if (selected && options.Skip.Contains(SecpolReadFamily.FrameCommands))
            {
                node["frameCommands"] = new JsonObject
                {
                    ["status"] = "unknown",
                    ["skipped"] = true,
                    ["reason"] = SecpolReadSkip.Reason,
                    ["completeness"] = "incomplete",
                };
            }
            else if (selected)
            {
                try
                {
                    if (beforeFrameCommandCapture is { } fixtureCallback)
                    {
                        beforeFrameCommandCapture = null;
                        fixtureCallback();
                    }

                    JsonObject frameCommands = CaptureFrameCommands(path);
                    node["frameCommands"] = frameCommands;
                    frameCommandObservations++;
                    if (frameCommands["status"]?.GetValue<string>() == "selection-mismatch")
                    {
                        frameCommandSelectionMismatches++;
                        NodeFailure(node, "frame-command-selection", frameCommands["reason"]?.GetValue<string>()
                            ?? "The selected TreeItem changed during command-state observation; command values were discarded.");
                    }
                    else
                    {
                        if (frameCommands["status"]?.GetValue<string>() != "observed") frameCommandObservationsUnknown++;
                        if (frameCommands["nativeMenu"]?["status"]?.GetValue<string>() != "observed"
                            || frameCommands["uiaToolbars"]?["status"]?.GetValue<string>() != "observed")
                            frameCommandSourcesIncomplete++;
                        if (frameCommands["nativeMenu"]?["truncated"]?.GetValue<bool>() == true
                            || frameCommands["uiaToolbars"]?["truncated"]?.GetValue<bool>() == true)
                            frameCommandObservationsTruncated++;
                    }
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    node["frameCommands"] = SecpolFrameCommandState.ObservationFailure(path, null,
                        "Command state observation failed before attribution: " + error.GetType().Name,
                        selectedPathVerified: false);
                    frameCommandObservations++;
                    frameCommandObservationsUnknown++;
                    frameCommandSourcesIncomplete++;
                    NodeFailure(node, "frame-command-capture", error.GetType().Name + ": " + error.Message);
                }
            }

            List<AutomationElement> children = [];
            if (initialExpansion == ExpandCollapseState.Collapsed)
            {
                try
                {
                    ExpansionObservation expansion = RunSynchronously(
                        () => TryExpandAndObserve(tree, state, deadline),
                        deadline,
                        "Secpol tree item expansion");
                    state.ExpansionActionAttempted = expansion.ExpandActionAttempted;
                    state.ExpansionChanged = expansion.ExpansionChanged;
                    state.LeafRealized |= expansion.LeafRealized;
                    node["expansionObservation"] = new JsonObject
                    {
                        ["actualState"] = expansion.State?.ToString(),
                        ["expandPatternAvailable"] = expansion.ExpandActionAvailable,
                        ["expandActionAttempted"] = expansion.ExpandActionAttempted,
                        ["viewStateChangedByInventory"] = expansion.ExpansionChanged,
                        ["leafRealized"] = expansion.LeafRealized,
                    };
                    if (expansion.Failure is not null) NodeFailure(node, "expand", expansion.Failure);
                    if (expansion.LeafRealized)
                    {
                        node["leafRealization"] = expansion.ExpandActionAttempted
                            ? "observed-after-expand-attempt"
                            : "observed-after-reacquire";
                    }
                    else if (expansion.State == ExpandCollapseState.Expanded)
                    {
                        children = WaitForChildren(tree, state.Path);
                        if (children.Count == 0) NodeFailure(node, "expand", "The node is Expanded but exposes no direct child TreeItems.");
                    }
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    node["expansionObservation"] = new JsonObject
                    {
                        ["expandActionAttempted"] = state.ExpansionActionAttempted,
                        ["viewStateChangedByInventory"] = state.ExpansionChanged,
                        ["leafRealized"] = state.LeafRealized,
                        ["observationInterrupted"] = true,
                    };
                    NodeFailure(node, "expand", error.GetType().Name + ": " + error.Message);
                }
            }
            else if (initialExpansion == ExpandCollapseState.Expanded)
            {
                try
                {
                    children = WaitForChildren(tree, state.Path);
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    NodeFailure(node, "children", error.GetType().Name + ": " + error.Message);
                }
            }
            else if (initialExpansion == ExpandCollapseState.PartiallyExpanded)
            {
                node["expansionObservation"] = new JsonObject
                {
                    ["actualState"] = "PartiallyExpanded",
                    ["expandActionAttempted"] = false,
                    ["viewStateChangedByInventory"] = false,
                };
                try
                {
                    children = RunSynchronously(() => ReadChildrenAtPath(tree, state.Path, "partially expanded Secpol tree item", deadline), deadline, "Secpol tree children");
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    NodeFailure(node, "children", error.GetType().Name + ": " + error.Message);
                }
            }
            else if (initialExpansion is null && !expansionReadFailed)
            {
                try
                {
                    children = RunSynchronously(() => ReadChildrenAtPath(tree, state.Path, "Secpol tree item", deadline), deadline, "Secpol tree children");
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    NodeFailure(node, "children", error.GetType().Name + ": " + error.Message);
                }
            }

            node["childrenCount"] = children.Count;
            for (int i = 0; i < children.Count && !stopped; i++)
            {
                Visit(children[i], path, i);
            }
        }

        private SettledViewObservation CaptureSettledView(
            AutomationElement treeRoot,
            IReadOnlyList<PathPart> path,
            AutomationElement viewRoot,
            DateTime operationDeadline)
        {
            var stopwatch = Stopwatch.StartNew();
            DateTime settleDeadline = DateTime.UtcNow + ContentSettleLimit;
            int transientRetries = 0;
            ViewSample ReadSample()
            {
                while (true)
                {
                    try
                    {
                        return CaptureVisibleViewSample(viewRoot, operationDeadline);
                    }
                    catch (ElementNotAvailableException error)
                    {
                        transientRetries++;
                        if (transientRetries >= MaxTransientViewSnapshotRetries || DateTime.UtcNow >= settleDeadline)
                            throw new InvalidOperationException($"visible view controls remained unavailable after {transientRetries} bounded snapshot retries", error);
                        CheckDeadline(operationDeadline, "Secpol visible-view invalidation retry");
                        Thread.Sleep(TimeSpan.FromMilliseconds(50));
                    }
                }
            }

            ViewSample current = ReadSample();
            int samples = 1;
            int stableSamples = 1;
            bool changedDuringObservation = false;
            bool cellValuesChangedDuringObservation = false;
            bool cellValueChangeResetSettling = false;

            while (stableSamples < 3 || stopwatch.Elapsed < ContentSettleMinimum)
            {
                CheckDeadline(operationDeadline, "Secpol visible-view settle wait");
                if (DateTime.UtcNow >= settleDeadline) break;
                Thread.Sleep(ContentSettlePoll);
                CheckDeadline(operationDeadline, "Secpol visible-view settle wait");

                bool targetStillSelected = IsOnlySelectionAtPath(treeRoot, path, operationDeadline);
                if (!targetStillSelected)
                    throw new InvalidOperationException("the target TreeItem stopped being the unique selected item while visible view content was settling");

                ViewSample next = ReadSample();
                samples++;
                bool viewFingerprintChanged = !string.Equals(current.Fingerprint, next.Fingerprint, StringComparison.Ordinal);
                bool cellValueFingerprintChanged = !string.Equals(current.CellValueFingerprint, next.CellValueFingerprint, StringComparison.Ordinal);
                if (!viewFingerprintChanged)
                {
                    stableSamples++;
                }
                else
                {
                    changedDuringObservation = true;
                    stableSamples = 1;
                }
                if (cellValueFingerprintChanged)
                {
                    cellValuesChangedDuringObservation = true;
                    cellValueChangeResetSettling |= viewFingerprintChanged;
                }
                current = next;
                if (stableSamples >= 3 && stopwatch.Elapsed >= ContentSettleMinimum)
                    return new(current, true, samples, stableSamples, changedDuringObservation, cellValuesChangedDuringObservation, cellValueChangeResetSettling, transientRetries, stopwatch.Elapsed.TotalMilliseconds);
            }

            return new(current, false, samples, stableSamples, changedDuringObservation, cellValuesChangedDuringObservation, cellValueChangeResetSettling, transientRetries, stopwatch.Elapsed.TotalMilliseconds);
        }

        internal JsonObject ObserveSettledViewForProperties(
            AutomationElement treeRoot,
            IReadOnlyList<PathPart> path,
            AutomationElement viewRoot,
            DateTime operationDeadline)
        {
            SettledViewObservation observation = CaptureSettledView(treeRoot, path, viewRoot, operationDeadline);
            ViewSample sample = observation.Sample;
            var nativeListObservations = new JsonArray();
            if (sample.Evidence["lists"] is JsonArray visibleLists)
            {
                foreach (JsonObject list in visibleLists.OfType<JsonObject>())
                {
                    JsonObject? control = list["control"] as JsonObject;
                    nativeListObservations.Add(new JsonObject
                    {
                        ["paneIndex"] = list["paneIndex"]?.DeepClone(),
                        ["kind"] = list["kind"]?.DeepClone(),
                        ["className"] = control?["className"]?.DeepClone(),
                        ["headerCount"] = list["headerCount"]?.DeepClone(),
                        ["uiaRowCount"] = list["rowCount"]?.DeepClone(),
                        ["nativeRowCountObservation"] = list["nativeRowCountObservation"]?.DeepClone(),
                        ["rowCountMismatch"] = list["rowCountMismatch"]?.DeepClone(),
                        ["completeness"] = list["completeness"]?.DeepClone(),
                        ["truncated"] = list["truncated"]?.DeepClone(),
                    });
                }
            }
            return new JsonObject
            {
                ["status"] = observation.Settled ? "settled" : "unstable",
                ["settled"] = observation.Settled,
                ["sampleCount"] = observation.Samples,
                ["stableSampleCount"] = observation.StableSamples,
                ["elapsedMilliseconds"] = Math.Round(observation.ElapsedMilliseconds, 1),
                ["changedDuringObservation"] = observation.ChangedDuringObservation,
                ["cellValuesChangedDuringObservation"] = observation.CellValuesChangedDuringObservation,
                ["fingerprint"] = sample.Fingerprint,
                ["visibleListControls"] = sample.ListControls,
                ["headersCaptured"] = sample.Headers,
                ["rowsCaptured"] = sample.Rows,
                ["cellValuesCaptured"] = sample.CellValuesCaptured,
                ["cellValuesUnknown"] = sample.CellValuesUnknown,
                ["nativeListCountsCaptured"] = sample.NativeListCountsCaptured,
                ["nativeListCountMismatches"] = sample.NativeListCountMismatches,
                ["nativeListCountsUnverified"] = sample.NativeListCountsUnverified,
                ["nativeListObservations"] = nativeListObservations,
                ["truncated"] = sample.Truncated,
                ["method"] = "existing inventory settling observes repeated visible controls, headers, row labels and mapped cell values; selected full tree path is checked throughout",
            };
        }

        private ViewSample CaptureVisibleViewSample(AutomationElement root, DateTime operationDeadline)
        {
            var visibleControls = new JsonArray();
            var lists = new JsonArray();
            var truncationReasons = new JsonArray();
            var contentReadFailures = new JsonArray();
            var pending = new Queue<(AutomationElement Element, int Depth, int ParentIndex)>();
            pending.Enqueue((root, 0, -1));
            CacheRequest cache = NewListElementCache();
            int inspected = 0;
            int visibleListControls = 0;
            int offscreenListControls = 0;
            int visibleContentControls = 0;
            int capturedHeaders = 0;
            int capturedRows = 0;
            int capturedCellValues = 0;
            int unknownCellValues = 0;
            int observedCellValues = 0;
            int nativeListCountsCaptured = 0;
            int nativeListCountMismatches = 0;
            int nativeListCountsUnverified = 0;
            int availableListControls = Math.Min(MaxListsPerNode, Math.Max(0, MaxTotalListControls - listControlsCaptured));
            int availableHeaders = Math.Max(0, MaxTotalHeaders - headersCaptured);
            int availableRows = Math.Max(0, MaxTotalRows - rowsCaptured);
            int availableCellValues = Math.Max(0, MaxTotalCellValues - cellValuesObserved);
            bool visibleViewTruncated = false;
            bool listTruncated = false;

            while (pending.Count > 0)
            {
                CheckDeadline(operationDeadline, "Secpol visible-control observation");
                if (inspected >= MaxVisibleViewElements)
                {
                    visibleViewTruncated = true;
                    AddTruncationReason(truncationReasons, "visible-control-element-limit");
                    break;
                }

                (AutomationElement element, int depth, int parentIndex) = pending.Dequeue();
                inspected++;
                SecpolOperationLog.Begin(SecpolReadFamily.ViewWalk, "cached element read", null, inspected);
                CheckDeadline(operationDeadline, "Secpol visible-control cached read");
                AutomationElement cached = element.GetUpdatedCache(cache);
                CheckDeadline(operationDeadline, "Secpol visible-control cached read");
                AutomationElement.AutomationElementInformation info = cached.Cached;
                ControlType type = info.ControlType;
                bool isOffscreen = info.IsOffscreen;
                bool isListControl = type == ControlType.List || type == ControlType.DataGrid || type == ControlType.Table;
                if (isOffscreen && !element.Equals(root))
                {
                    if (isListControl) offscreenListControls++;
                    continue;
                }

                int controlIndex = visibleControls.Count;
                JsonObject descriptor = DescribeVisibleControl(element, cached, depth, parentIndex, operationDeadline,
                    readText: !options.Skip.Contains(SecpolReadFamily.ControlText));
                visibleControls.Add(descriptor);
                if (descriptor["meaningfulContent"]?.GetValue<bool>() == true) visibleContentControls++;
                if (descriptor["textTruncated"]?.GetValue<bool>() == true)
                {
                    visibleViewTruncated = true;
                    AddTruncationReason(truncationReasons, "visible-control-text-length-limit");
                }
                if (descriptor["readFailures"] is JsonArray { Count: > 0 } readFailures)
                {
                    foreach (JsonNode? readFailure in readFailures)
                    {
                        contentReadFailures.Add(new JsonObject
                        {
                            ["controlIndex"] = controlIndex,
                            ["type"] = descriptor["type"]?.DeepClone(),
                            ["name"] = descriptor["name"]?.DeepClone(),
                            ["detail"] = readFailure?.DeepClone(),
                        });
                    }
                }

                if (info.IsPassword) continue;
                if (type == ControlType.Tree) continue;
                if (isListControl)
                {
                    int listIndex = visibleListControls++;
                    descriptor["listIndex"] = listIndex;
                    if (listIndex >= availableListControls)
                    {
                        descriptor["listCaptureStatus"] = "visible-list-limit-reached";
                        listTruncated = true;
                        AddTruncationReason(truncationReasons, "visible-list-control-limit");
                        continue;
                    }

                    int headerLimit = Math.Min(MaxHeadersPerList, Math.Max(0, availableHeaders - capturedHeaders));
                    int rowLimit = Math.Min(MaxRowsPerList, Math.Max(0, availableRows - capturedRows));
                    bool skipRows = options.Skip.Contains(SecpolReadFamily.ListHeadersRows);
                    bool skipNative = options.Skip.Contains(SecpolReadFamily.NativeListCount);
                    bool skipCells = options.Skip.Contains(SecpolReadFamily.CellValues);
                    PaneItems items = skipRows
                        ? new PaneItems(new JsonArray(), 0, new JsonArray(), 0, false, [], [])
                        : FindPaneItems(element, operationDeadline, headerLimit, rowLimit);
                    if (!skipNative)
                        SecpolOperationLog.Begin(SecpolReadFamily.NativeListCount, "native list view count (UIA identity read, window checks, LVM_GETITEMCOUNT)", null, listIndex);
                    NativeListViewObservation nativeList = skipNative
                        ? new NativeListViewObservation(false, false, null, items.RowCount, null, new JsonObject
                        {
                            ["status"] = "skipped",
                            ["reason"] = SecpolReadSkip.Reason,
                            ["namesSynthesized"] = false,
                        })
                        : SecpolNativeListView.Observe(element, items.RowCount, process.Id, window.Hwnd);
                    int cellValueLimit = Math.Min(MaxCellValuesPerList, Math.Max(0, availableCellValues - observedCellValues));
                    CellValueCapture cellCapture = skipCells
                        ? SkippedCellValues(items)
                        : CaptureListCellValues(element, items, cellValueLimit, operationDeadline);
                    CheckDeadline(operationDeadline, "Secpol result-list description");
                    string kind = type == ControlType.List ? "list" : type == ControlType.DataGrid ? "dataGrid" : "table";
                    var listJson = new JsonObject
                    {
                        ["kind"] = kind,
                        ["paneIndex"] = listIndex,
                        ["control"] = DescribeCachedListElement(cached),
                        ["headerCount"] = skipRows ? null : items.HeaderCount,
                        ["headers"] = skipRows ? null : items.Headers,
                        ["headerCaptureMode"] = skipRows ? SecpolReadSkip.Reason : "cached UIA header element properties",
                        ["rowCount"] = skipRows ? null : items.RowCount,
                        ["nativeRowCountObservation"] = nativeList.Evidence,
                        ["rowCountMismatch"] = nativeList.CountMismatch,
                        ["completeness"] = skipRows || skipNative || skipCells
                            ? "incomplete-skipped-by-operator"
                            : SecpolNativeListView.Completeness(nativeList, items.Truncated, cellCapture.Truncated),
                        ["rows"] = skipRows ? null : items.Rows,
                        ["rowCaptureMode"] = "cached UIA row element properties with bounded per-column values; recursive row/cell descendants are not traversed",
                        ["cellValueCaptureStatus"] = cellCapture.Status,
                        ["cellValueCaptureMode"] = cellCapture.Method,
                        ["cellValuesCaptured"] = cellCapture.Captured,
                        ["cellValuesUnknown"] = cellCapture.Unknown,
                        ["cellValuesObserved"] = cellCapture.Observed,
                        ["cellValuesTruncated"] = cellCapture.Truncated,
                        ["itemSearchLimit"] = MaxPaneObservationElements,
                        ["truncated"] = SecpolNativeListView.RequiresIncompleteObservation(nativeList, items.Truncated || cellCapture.Truncated),
                    };
                    if (skipRows || skipNative || skipCells)
                    {
                        var listSkips = new JsonArray();
                        if (skipRows) listSkips.Add(SecpolReadFamilies.Name(SecpolReadFamily.ListHeadersRows));
                        if (skipCells) listSkips.Add(SecpolReadFamilies.Name(SecpolReadFamily.CellValues));
                        if (skipNative) listSkips.Add(SecpolReadFamilies.Name(SecpolReadFamily.NativeListCount));
                        listJson["skippedFamilies"] = listSkips;
                        listJson["skipReason"] = SecpolReadSkip.Reason;
                    }
                    lists.Add(listJson);
                    capturedHeaders += items.Headers.Count;
                    capturedRows += items.Rows.Count;
                    capturedCellValues += cellCapture.Captured;
                    unknownCellValues += cellCapture.Unknown;
                    observedCellValues += cellCapture.Observed;
                    if (nativeList.Applicable && nativeList.CountVerified) nativeListCountsCaptured++;
                    else if (nativeList.Applicable) nativeListCountsUnverified++;
                    if (nativeList.CountMismatch == true) nativeListCountMismatches++;
                    if (SecpolNativeListView.RequiresIncompleteObservation(nativeList, items.Truncated || cellCapture.Truncated))
                    {
                        listTruncated = true;
                        if (items.Truncated) AddTruncationReason(truncationReasons, "visible-list-header-row-or-item-limit");
                        if (cellCapture.Truncated) AddTruncationReason(truncationReasons, "visible-list-cell-value-limit");
                        if (nativeList.CountMismatch == true) AddTruncationReason(truncationReasons, "uia-native-list-row-count-mismatch");
                        else if (nativeList.Applicable && !nativeList.CountVerified) AddTruncationReason(truncationReasons, "native-list-row-count-unverified");
                    }
                    continue;
                }

                if (depth >= MaxVisibleViewDepth)
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.ViewWalk, "depth boundary child query", null, inspected);
                    List<AutomationElement> depthChildren = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
                    CheckDeadline(operationDeadline, "Secpol visible-control depth boundary");
                    if (depthChildren.Count > 0)
                    {
                        visibleViewTruncated = true;
                        AddTruncationReason(truncationReasons, "visible-control-depth-limit");
                    }
                    continue;
                }

                SecpolOperationLog.Begin(SecpolReadFamily.ViewWalk, "child enumeration", null, inspected);
                List<AutomationElement> children = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
                CheckDeadline(operationDeadline, "Secpol visible-control child enumeration");
                int availableChildren = MaxVisibleViewElements - inspected - pending.Count;
                if (children.Count > availableChildren)
                {
                    visibleViewTruncated = true;
                    AddTruncationReason(truncationReasons, "visible-control-element-limit");
                    children = children.Take(Math.Max(0, availableChildren)).ToList();
                }
                foreach (AutomationElement child in children) pending.Enqueue((child, depth + 1, controlIndex));
            }

            bool isTruncated = visibleViewTruncated || listTruncated;
            string status = lists.Count > 0
                ? "captured"
                : visibleContentControls > 0 ? "visible-content-only"
                : visibleControls.Count > 0 ? "visible-control-tree-only"
                : "no-visible-content";
            var evidence = new JsonObject
            {
                ["status"] = status,
                ["captureMode"] = "bounded visible UIA control-tree walk; tree descendants are inventoried separately; visible list headers, row labels, and coordinate-mapped cell values are captured",
                ["visibleControls"] = visibleControls,
                ["visibleControlCount"] = visibleControls.Count,
                ["visibleContentControlCount"] = visibleContentControls,
                ["contentReadFailures"] = contentReadFailures,
                ["visibleListControlCount"] = visibleListControls,
                ["offscreenListControlCandidatesIgnored"] = offscreenListControls,
                ["totalListControlsFound"] = visibleListControls,
                ["listControlsCaptured"] = lists.Count,
                ["cellValuesCaptured"] = capturedCellValues,
                ["cellValuesUnknown"] = unknownCellValues,
                ["cellValuesObserved"] = observedCellValues,
                ["nativeListCountsCaptured"] = nativeListCountsCaptured,
                ["nativeListCountMismatches"] = nativeListCountMismatches,
                ["nativeListCountsUnverified"] = nativeListCountsUnverified,
                ["lists"] = lists,
                ["visibleViewTruncated"] = visibleViewTruncated,
                ["visiblePaneSearchTruncated"] = visibleViewTruncated,
                ["truncated"] = isTruncated,
                ["truncationReasons"] = truncationReasons,
                ["bounds"] = new JsonObject
                {
                    ["maxVisibleViewElements"] = MaxVisibleViewElements,
                    ["maxVisibleViewDepth"] = MaxVisibleViewDepth,
                    ["maxVisibleTextCharacters"] = MaxVisibleTextCharacters,
                    ["maxListsPerNode"] = MaxListsPerNode,
                    ["maxPaneObservationElements"] = MaxPaneObservationElements,
                    ["maxCellValuesPerList"] = MaxCellValuesPerList,
                },
            };
            string fingerprint = VisibleContentFingerprint(evidence);
            string cellValueFingerprint = CellValueContentFingerprint(evidence);
            return new ViewSample(evidence, fingerprint, cellValueFingerprint, lists.Count, capturedHeaders, capturedRows,
                capturedCellValues, unknownCellValues, observedCellValues, nativeListCountsCaptured,
                nativeListCountMismatches, nativeListCountsUnverified, isTruncated);
        }

        private JsonObject RestorationImpossible(SecpolTargetLoss loss)
        {
            foreach (NodeState state in states.Where(state => state.ExpansionActionAttempted))
                SetExpansionRestoration(state, "not attempted: the target was lost");
            return new JsonObject
            {
                ["attempted"] = restoreStarted,
                ["restored"] = false,
                ["impossible"] = true,
                ["impossibleReason"] = $"target-lost: the console process {loss.Phrase}, so no view state could be read or restored",
                ["expansionStatesCaptured"] = states.Count(state => state.InitialExpansion is not null),
                ["expansionActionAttempts"] = states.Count(state => state.ExpansionActionAttempted),
                ["expansionChangesCaptured"] = states.Count(state => state.ExpansionChanged),
                ["expansionChangesRestored"] = 0,
                ["selectionRestored"] = false,
                ["failures"] = new JsonArray(),
            };
        }

        private JsonObject RestoreView()
        {
            restoreStarted = true;
            var restoreFailures = new JsonArray();
            bool restored = true;
            int expansionChangesRestored = 0;
            DateTime restoreEnd = DateTime.UtcNow + RestoreDeadline;

            List<NodeState> attemptedExpansions = states.Where(state => state.ExpansionActionAttempted)
                .OrderByDescending(state => state.Depth).ToList();
            for (int i = 0; i < attemptedExpansions.Count; i++)
            {
                if (DateTime.UtcNow >= restoreEnd)
                {
                    AddSkippedRestore(attemptedExpansions.Skip(i), "restore-time-limit", restoreFailures);
                    restored = false;
                    break;
                }
                if (RestoreExpansion(attemptedExpansions[i], restoreFailures, restoreEnd))
                {
                    if (attemptedExpansions[i].ExpansionChanged) expansionChangesRestored++;
                }
                else restored = false;
            }

            bool selectionRestored = false;
            try
            {
                SelectionObservation selectionObservation = RunSynchronously(() => SelectPathAndVerify(tree, originalSelectionPath, restoreEnd), restoreEnd, "original Secpol selection restoration");
                selectionRestored = selectionObservation.Verified;
                if (!selectionRestored)
                {
                    restored = false;
                    restoreFailures.Add(new JsonObject { ["stage"] = "restore-selection", ["reason"] = selectionObservation.Detail ?? "original selection could not be reselected and verified" });
                }
            }
            catch (Exception error) when (error is not SecpolTargetLostException)
            {
                restored = false;
                restoreFailures.Add(Failure("restore-selection", error, null));
            }

            return new JsonObject
            {
                ["attempted"] = true,
                ["restored"] = restored && selectionRestored,
                ["expansionStatesCaptured"] = states.Count(state => state.InitialExpansion is not null),
                ["expansionActionAttempts"] = attemptedExpansions.Count,
                ["expansionChangesCaptured"] = states.Count(state => state.ExpansionChanged),
                ["expansionChangesRestored"] = expansionChangesRestored,
                ["leafNodesRealized"] = states.Count(state => state.LeafRealized),
                ["selectionRestored"] = selectionRestored,
                ["failures"] = restoreFailures,
            };
        }

        private static void AddSkippedRestore(IEnumerable<NodeState> skipped, string reason, JsonArray failures)
        {
            foreach (NodeState state in skipped)
            {
                SetExpansionRestoration(state, "not attempted: " + reason);
                failures.Add(new JsonObject
                {
                    ["stage"] = "restore-expansion",
                    ["stableIdentity"] = state.Identity,
                    ["reason"] = reason,
                });
            }
        }

        private static void SetExpansionRestoration(NodeState state, string status)
        {
            if (state.Evidence is not null) state.Evidence["expansionRestoration"] = status;
        }

        private bool RestoreExpansion(NodeState state, JsonArray restoreFailures, DateTime restoreEnd)
        {
            Exception? actionFailure = null;
            try
            {
                ExpandCollapseState? current = RunSynchronously(
                    () => ReadExpansionAtPath(tree, state.Path, restoreEnd),
                    restoreEnd,
                    "Secpol tree expansion restoration state");
                if (current == ExpandCollapseState.LeafNode)
                {
                    state.LeafRealized = true;
                    if (!state.ExpansionChanged)
                    {
                        state.ExpansionRestored = true;
                        SetExpansionRestoration(state, "leaf-realized; no expanded view state required restoration");
                        return true;
                    }
                    SetExpansionRestoration(state, "failed; expanded state became LeafNode before collapse could be verified");
                    restoreFailures.Add(new JsonObject
                    {
                        ["stage"] = "restore-expansion",
                        ["stableIdentity"] = state.Identity,
                        ["expected"] = state.InitialExpansion?.ToString(),
                        ["actual"] = "LeafNode",
                        ["reason"] = "an observed expansion change no longer exposes a collapsible node",
                    });
                    return false;
                }
                if (current == state.InitialExpansion)
                {
                    state.ExpansionRestored = true;
                    SetExpansionRestoration(state, "captured state already present and verified");
                    return true;
                }
                if (state.InitialExpansion != ExpandCollapseState.Collapsed || current != ExpandCollapseState.Expanded)
                {
                    SetExpansionRestoration(state, "failed; observed state cannot be safely restored");
                    restoreFailures.Add(new JsonObject
                    {
                        ["stage"] = "restore-expansion",
                        ["stableIdentity"] = state.Identity,
                        ["expected"] = state.InitialExpansion?.ToString(),
                        ["actual"] = current?.ToString(),
                        ["reason"] = "only a verified inventory expansion from Collapsed to Expanded can be restored",
                    });
                    return false;
                }

                // The state may have changed before the action completed or the immediate verification may have timed out.
                // The captured state was Collapsed and the current state is Expanded, so this is an observed change to restore.
                state.ExpansionChanged = true;
                try
                {
                    bool collapsed = RunSynchronously(
                        () => SetExpansionAtPath(tree, state.Path, ExpandCollapseState.Collapsed, restoreEnd),
                        restoreEnd,
                        "Secpol tree expansion restoration action");
                    if (!collapsed)
                    {
                        SetExpansionRestoration(state, "failed; collapse pattern unavailable or state not verified");
                        restoreFailures.Add(new JsonObject
                        {
                            ["stage"] = "restore-expansion",
                            ["stableIdentity"] = state.Identity,
                            ["expected"] = "Collapsed",
                            ["reason"] = "Collapse pattern was unavailable or did not restore the captured state",
                        });
                        return false;
                    }
                }
                catch (Exception error) when (error is not SecpolTargetLostException)
                {
                    actionFailure = error;
                }

                ExpandCollapseState? after = RunSynchronously(
                    () => ReadExpansionAtPath(tree, state.Path, restoreEnd),
                    restoreEnd,
                    "Secpol expansion restoration verification");
                if (after != ExpandCollapseState.Collapsed)
                {
                    SetExpansionRestoration(state, "failed; state did not verify as Collapsed");
                    restoreFailures.Add(new JsonObject
                    {
                        ["stage"] = "restore-expansion",
                        ["stableIdentity"] = state.Identity,
                        ["expected"] = "Collapsed",
                        ["actual"] = after?.ToString(),
                        ["reason"] = "restored expansion state did not verify",
                    });
                    return false;
                }
                state.ExpansionRestored = true;
                SetExpansionRestoration(state, "collapsed state restored and verified");
                if (actionFailure is not null)
                {
                    restoreFailures.Add(Failure("restore-expansion-action", actionFailure, state.Identity));
                    SetExpansionRestoration(state, "collapsed state verified after a UIA action error; error remains reported");
                    return false;
                }
                return true;
            }
            catch (Exception error) when (error is not SecpolTargetLostException)
            {
                SetExpansionRestoration(state, "failed: " + error.GetType().Name + ": " + error.Message);
                restoreFailures.Add(Failure("restore-expansion", error, state.Identity));
                return false;
            }
        }

        private bool SetExpansionAtPath(AutomationElement root, IReadOnlyList<PathPart> path, ExpandCollapseState desired, DateTime operationDeadline)
        {
            AutomationElement element = ReacquireNodeByPath(root, path, operationDeadline);
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern lookup for restoration");
            CheckDeadline(operationDeadline, "Secpol expansion pattern lookup");
            if (!element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? patternObject)) return false;
            CheckDeadline(operationDeadline, "Secpol expansion pattern lookup");
            var pattern = (ExpandCollapsePattern)patternObject;
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern.Current read for restoration");
            ExpandCollapseState current = pattern.Current.ExpandCollapseState;
            CheckDeadline(operationDeadline, "Secpol expansion state read");
            if (current != desired)
            {
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern.Collapse for restoration");
                if (desired == ExpandCollapseState.Expanded) pattern.Expand();
                else if (desired == ExpandCollapseState.Collapsed) pattern.Collapse();
                else return false;
                CheckDeadline(operationDeadline, "Secpol tree expansion restore action");
            }
            AutomationElement fresh = ReacquireNodeByPath(root, path, operationDeadline);
            ExpandCollapseState? restoredState = ReadExpansion(fresh, operationDeadline);
            CheckDeadline(operationDeadline, "Secpol expansion state verification");
            return restoredState == desired;
        }

        private List<AutomationElement> WaitForChildren(AutomationElement root, IReadOnlyList<PathPart> path)
        {
            DateTime end = DateTime.UtcNow + ExpansionWait;
            List<AutomationElement> previous = [];
            int stablePolls = 0;
            while (DateTime.UtcNow < end && DateTime.UtcNow < deadline)
            {
                List<AutomationElement> current = RunSynchronously(
                    () => ReadChildrenAtPath(root, path, "expanded Secpol tree item", deadline),
                    deadline,
                    "Secpol child items after expansion");
                if (current.Count > 0 && current.Count == previous.Count)
                {
                    stablePolls++;
                    if (stablePolls >= 2) return current;
                }
                else
                {
                    stablePolls = 0;
                }
                previous = current;
                Thread.Sleep(100);
            }
            return previous;
        }

        private ExpansionObservation TryExpandAndObserve(AutomationElement root, NodeState state, DateTime operationDeadline)
        {
            AutomationElement element = ReacquireNodeByPath(root, state.Path, operationDeadline);
            ExpandCollapseState? before = ReadExpansion(element, operationDeadline);
            if (before == ExpandCollapseState.LeafNode)
            {
                state.LeafRealized = true;
                return new(before, false, false, false, true, null);
            }
            if (before != ExpandCollapseState.Collapsed)
            {
                return new(before, false, false, false, false,
                    $"expected the captured Collapsed state before expansion, but reacquired {before?.ToString() ?? "unsupported"}");
            }

            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern lookup before Expand");
            CheckDeadline(operationDeadline, "Secpol expansion pattern lookup");
            if (!element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? patternObject))
            {
                ExpandCollapseState? actualWithoutPattern = ReadExpansionAtPath(root, state.Path, operationDeadline);
                bool realizedWithoutPattern = actualWithoutPattern == ExpandCollapseState.LeafNode;
                state.LeafRealized |= realizedWithoutPattern;
                return new(actualWithoutPattern, false, false, false, realizedWithoutPattern,
                    realizedWithoutPattern ? null : "ExpandCollapsePattern is unavailable and a fresh state read did not verify LeafNode");
            }
            CheckDeadline(operationDeadline, "Secpol expansion pattern lookup");

            state.ExpansionActionAttempted = true;
            Exception? actionFailure = null;
            try
            {
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern.Expand");
                ((ExpandCollapsePattern)patternObject).Expand();
            }
            catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            {
                actionFailure = error;
            }
            CheckDeadline(operationDeadline, "Secpol tree expansion action");

            ExpandCollapseState? after = ReadExpansionAtPath(root, state.Path, operationDeadline);
            if (after == ExpandCollapseState.LeafNode)
            {
                state.LeafRealized = true;
                bool expectedLeafRefusal = actionFailure is InvalidOperationException invalidOperation
                    && invalidOperation.Message.Contains("Operation cannot be performed", StringComparison.OrdinalIgnoreCase);
                string? leafFailure = actionFailure is null || expectedLeafRefusal
                    ? null
                    : actionFailure.GetType().Name + ": " + actionFailure.Message;
                return new(after, true, true, false, true, leafFailure);
            }
            if (after == ExpandCollapseState.Expanded)
            {
                state.ExpansionChanged = true;
                string? expandedFailure = actionFailure is null ? null : actionFailure.GetType().Name + ": " + actionFailure.Message;
                return new(after, true, true, true, false, expandedFailure);
            }
            string failure = actionFailure is null
                ? $"Expand action did not produce Expanded or LeafNode; reacquired state was {after?.ToString() ?? "unsupported"}"
                : actionFailure.GetType().Name + ": " + actionFailure.Message;
            return new(after, true, true, false, false, failure);
        }

        private static ExpandCollapseState? ReadExpansionAtPath(AutomationElement root, IReadOnlyList<PathPart> path, DateTime operationDeadline) =>
            ReadExpansion(ReacquireNodeByPath(root, path, operationDeadline), operationDeadline);

        private static bool IsSelectedAtPath(AutomationElement root, IReadOnlyList<PathPart> path, DateTime operationDeadline) =>
            IsSelected(ReacquireNodeByPath(root, path, operationDeadline), operationDeadline);

        private static List<AutomationElement> ReadChildrenAtPath(
            AutomationElement root,
            IReadOnlyList<PathPart> path,
            string label,
            DateTime operationDeadline) =>
            ReadChildren(ReacquireNodeByPath(root, path, operationDeadline), label, operationDeadline);

        private static SelectionObservation SelectPathAndVerify(AutomationElement root, IReadOnlyList<PathPart> path, DateTime operationDeadline)
        {
            AutomationElement element = ReacquireNodeByPath(root, path, operationDeadline);
            return SelectAndVerify(root, path, element, operationDeadline);
        }

        private static bool IsOnlySelectionAtPath(AutomationElement root, IReadOnlyList<PathPart> path, DateTime operationDeadline)
        {
            AutomationElement expected = ReacquireNodeByPath(root, path, operationDeadline);
            if (!IsSelected(expected, operationDeadline)) return false;
            return VerifyUniqueSelection(root, expected, operationDeadline).Verified;
        }

        private static List<AutomationElement> ReadChildren(AutomationElement parent, string label, DateTime operationDeadline)
        {
            return ReadDirectTreeChildren(parent, label, operationDeadline);
        }

        private static ExpandCollapseState? ReadExpansion(AutomationElement element, DateTime operationDeadline)
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern lookup");
            CheckDeadline(operationDeadline, "Secpol expansion pattern lookup");
            if (!element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? pattern)) return null;
            CheckDeadline(operationDeadline, "Secpol expansion pattern lookup");
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ExpandCollapsePattern.Current read");
            ExpandCollapseState state = ((ExpandCollapsePattern)pattern).Current.ExpandCollapseState;
            CheckDeadline(operationDeadline, "Secpol expansion state read");
            return state;
        }

        private static bool IsSelected(AutomationElement element, DateTime operationDeadline)
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionItemPattern lookup");
            CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
            if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? pattern)) return false;
            CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionItemPattern.Current.IsSelected read");
            bool selected = ((SelectionItemPattern)pattern).Current.IsSelected;
            CheckDeadline(operationDeadline, "Secpol selection state read");
            return selected;
        }

        private static SelectionObservation SelectAndVerify(
            AutomationElement tree,
            IReadOnlyList<PathPart> path,
            AutomationElement element,
            DateTime operationDeadline)
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionItemPattern lookup for selection");
            CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
            if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? patternObject))
                return new(false, "SelectionItemPattern is unavailable on the target TreeItem.");
            CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
            var pattern = (SelectionItemPattern)patternObject;
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionItemPattern.Current.IsSelected read before Select");
            if (!pattern.Current.IsSelected)
            {
                CheckDeadline(operationDeadline, "Secpol selection state read");
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionItemPattern.Select");
                pattern.Select();
                CheckDeadline(operationDeadline, "Secpol tree selection action");
            }
            AutomationElement fresh = ReacquireNodeByPath(tree, path, operationDeadline);
            bool selectedNow = IsSelected(fresh, operationDeadline);
            if (!selectedNow)
                return new(false, "SelectionItemPattern.Select returned, but a fresh path-based IsSelected read was false.");
            SelectionSetObservation uniqueness = VerifyUniqueSelection(tree, fresh, operationDeadline);
            return new(uniqueness.Verified, uniqueness.Description);
        }

        private static SelectionSetObservation VerifyUniqueSelection(
            AutomationElement tree,
            AutomationElement expected,
            DateTime operationDeadline)
        {
            List<AutomationElement> selected = ReadSelectedItems(tree, operationDeadline);
            if (selected.Count == 1 && selected[0].Equals(expected))
                return new(true, "The unique selected TreeItem matches the target.");
            if (selected.Count > 0)
            {
                string observed = string.Join(", ", selected.Take(4).Select(item => "'" + ProbeUia.Clean(ProbeUia.NameOf(item)) + "'"));
                return new(false, $"The tree selection provider reports {selected.Count} selected TreeItems ({observed}); the target must be the unique selection.");
            }

            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionPattern lookup for selection mode");
            CheckDeadline(operationDeadline, "Secpol selection mode lookup");
            if (!tree.TryGetCurrentPattern(SelectionPattern.Pattern, out object? selectionObject))
                return new(false, "The tree reports no selected TreeItems and exposes no SelectionPattern to establish single-select mode.");
            CheckDeadline(operationDeadline, "Secpol selection mode lookup");
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionPattern.Current.CanSelectMultiple read");
            bool allowsMultiple = ((SelectionPattern)selectionObject).Current.CanSelectMultiple;
            CheckDeadline(operationDeadline, "Secpol selection mode read");
            return allowsMultiple
                ? new(false, "The tree reports no selected TreeItems and allows multiple selection; target uniqueness is unverified.")
                : new(true, "The target IsSelected state is true and the tree reports single-select mode, although GetSelection returned no items.");
        }

        private static bool IsOnlySelection(AutomationElement tree, AutomationElement expected, DateTime operationDeadline)
        {
            List<AutomationElement> selected = ReadSelectedItems(tree, operationDeadline);
            return selected.Count == 1 && selected[0].Equals(expected);
        }

        private T RunSynchronously<T>(Func<T> operation, DateTime operationDeadline, string label) =>
            options.Guard is { } guard
                ? guard.Run(() => SecpolInventory.RunSynchronously(operation, operationDeadline, label))
                : SecpolInventory.RunSynchronously(operation, operationDeadline, label);

        private void StopAtBound(string reason, string detail)
        {
            if (stopped) return;
            stopped = true;
            truncated = true;
            failures.Add(new JsonObject { ["stage"] = "bound", ["reason"] = reason, ["detail"] = detail });
        }

        private void AddFailure(string stage, string reason, string detail, string? identity = null)
        {
            var failure = new JsonObject { ["stage"] = stage, ["reason"] = reason, ["detail"] = detail };
            if (identity is not null) failure["stableIdentity"] = identity;
            failures.Add(failure);
        }

        // A dead target can answer a read with an empty result instead of an error, so every anomaly is followed by one health check.
        private void ThrowIfLost(Exception evidence)
        {
            if (options.Guard?.Assess(evidence) is { } lost) throw new SecpolTargetLostException(lost, evidence);
        }

        private void NodeFailure(JsonObject node, string stage, string detail)
        {
            ThrowIfLost(new InvalidOperationException(detail));
            var failure = new JsonObject { ["stage"] = stage, ["detail"] = detail };
            (node["failures"] as JsonArray)?.Add(failure.DeepClone());
            AddFailure(stage, "node-observation-failed", detail, node["stableIdentity"]?.GetValue<string>());
        }
    }

    private static JsonObject LiveMmcEvidence(Process process, WinInfo window) => new()
    {
        ["pid"] = process.Id,
        ["startUtcTicks"] = process.StartTime.ToUniversalTime().Ticks,
        ["imagePath"] = process.MainModule?.FileName,
        ["window"] = SecpolCapture.CaptureWindow(window),
        ["processControl"] = "tree UIA patterns only",
        ["treeDiscovery"] = "direct-child UIA class/type path: MDIClient/Pane > MMCChildFrm/Window > MMCViewWindow/Pane > SysTreeView32/Tree",
        ["resultPaneDiscovery"] = "bounded visible UIA control-tree walk from the verified MMCViewWindow; tree descendants are skipped and each visible list is observed separately",
    };

    private static JsonObject SafetyJson() => new()
    {
        ["processStarted"] = false,
        ["processClosed"] = false,
        ["policyControlsInvoked"] = false,
        ["buttonsOrMenusInvoked"] = false,
        ["keyboardInputSent"] = false,
        ["editingActionsInvoked"] = false,
        ["viewTextReadOnly"] = true,
        ["cellValueCaptureReadOnly"] = true,
        ["passwordValuesRead"] = false,
        ["treePatternsUsed"] = new JsonArray("ExpandCollapsePattern.Expand", "ExpandCollapsePattern.Collapse", "SelectionItemPattern.Select"),
        ["uiaCallsSynchronous"] = true,
        ["hardNativeCallTimeouts"] = false,
        ["stalledNativeCall"] = "may require terminating inventory; if terminated, finally cannot restore the MMC view",
        ["healthProbe"] = "one bounded WM_NULL with SMTO_ABORTIFHUNG, sent only after a failed read; no other message is sent",
        ["securityStateChanged"] = false,
    };

    private static JsonObject LossOnlyResult(RunOptions options, SecpolTargetLoss loss, string? fixtureName, JsonObject? mmcEvidence) => new()
    {
        ["schemaVersion"] = 1,
        ["tool"] = fixtureName is null ? "secpol-tree-inventory" : "secpol-inventory-fixture-e2e",
        ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["environment"] = new JsonObject
        {
            ["os"] = Report.OsInfo(),
            ["elevated"] = SessionGuards.IsElevated(),
        },
        ["consoleBuild"] = options.ConsoleBuild,
        ["oracleBuild"] = options.OracleBuild,
        ["mmc"] = mmcEvidence,
        ["nodesVisited"] = 0,
        ["nodes"] = new JsonArray(),
        ["truncated"] = false,
        ["completeness"] = "not-asserted",
        ["skippedFamilies"] = options.Skip.ToJson(),
        ["targetLoss"] = loss.ToJson(),
        ["failures"] = new JsonArray(LossFailure(loss)),
        ["restoration"] = new JsonObject
        {
            ["attempted"] = false,
            ["restored"] = false,
            ["impossible"] = true,
            ["impossibleReason"] = $"target-lost: the console process {loss.Phrase} before the traversal started, so no view state had been changed",
            ["selectionRestored"] = false,
            ["failures"] = new JsonArray(),
        },
        ["safety"] = SafetyJson(),
        ["result"] = LossResult(loss),
    };

    private static JsonObject LossFailure(SecpolTargetLoss loss) => new()
    {
        ["stage"] = "target-lost",
        ["reason"] = "target-lost",
        ["detail"] = $"The console process {loss.Phrase} during {loss.During}; the traversal stopped and no later read was made.",
    };

    private static string LossResult(SecpolTargetLoss loss) =>
        $"target-lost; the console process {loss.Phrase}; evidence is partial and restoration was impossible";

    private static string WriteInventoryArtifact(RepoPaths repo, JsonObject result)
    {
        string outputRoot = Path.Combine(repo.Root, "artifacts", "oracle", "secpol", "inventory");
        string captureId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8];
        string output = Path.Combine(outputRoot, captureId + ".json");
        Directory.CreateDirectory(outputRoot);
        string temp = output + ".tmp";
        string json = result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(temp, SecpolRedactor.RedactJson(json.Replace("\r\n", "\n", StringComparison.Ordinal)) + "\n");
        File.Move(temp, output, overwrite: false);
        return output;
    }

    internal static int Capture(RepoPaths repo, SecpolReadSkip? skip = null)
    {
        skip ??= SecpolReadSkip.None;
        JsonObject consoleBuild = SecpolBuildIdentity.ConsoleBuild();
        JsonObject oracleBuild = SecpolBuildIdentity.OracleBuild();
        var log = new SecpolOperationLog();
        using IDisposable logScope = log.Install();
        DateTime deadline = DateTime.UtcNow + TotalDeadline;
        Action checkDeadline = () => CheckDeadline(deadline, "Secpol inventory");
        string mscPath = Path.Combine(Environment.SystemDirectory, "secpol.msc");
        if (!File.Exists(mscPath)) throw new FileNotFoundException("Local Security Policy is not installed on this Windows image; no process was inspected", mscPath);

        SecpolOperationLog.SetNode("(console discovery)");
        SecpolOperationLog.Begin(SecpolReadFamily.Tree, "console window discovery and identity check");
        List<SecpolCapture.Candidate> candidates = SecpolCapture.FindOpenSecpolWindowsForInventory(checkDeadline);
        if (candidates.Count != 1)
        {
            foreach (SecpolCapture.Candidate found in candidates) found.Process.Dispose();
            throw new InvalidOperationException($"refused: expected exactly one already-open local Security Policy MMC window, found {candidates.Count}; no process was started or controlled");
        }

        SecpolCapture.Candidate candidate = candidates[0];
        using var health = new SecpolTargetHealth(candidate.Process.Id, candidate.Window.Hwnd, "mmc.exe");
        try
        {
            var guard = new SecpolTargetGuard(health, log);
            var options = new RunOptions(guard, consoleBuild, oracleBuild, LiveMmcEvidence(candidate.Process, candidate.Window), skip);
            JsonObject result;
            try
            {
                SecpolOperationLog.SetNode("(console attachment)");
                guard.Run(() =>
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.Tree, "target identity verification");
                    SecpolCapture.VerifyTargetForInventory(candidate.Process, candidate.Window, checkDeadline);
                    return true;
                });
                AutomationElement mainWindow = guard.Run(() =>
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.Tree, "AutomationElement.FromHandle of the main window");
                    return RunSynchronously(() => AutomationElement.FromHandle(candidate.Window.Hwnd), deadline, "Secpol main window attachment");
                });
                ConsoleView consoleView = guard.Run(() => RunSynchronously(
                    () => FindConsoleView(mainWindow, deadline),
                    deadline,
                    "Secpol console embedded view lookup"));
                AutomationElement tree = consoleView.Tree;

                SecpolOperationLog.SetNode("(original selection)");
                List<AutomationElement> selected = guard.Run(() =>
                {
                    List<AutomationElement> found = RunSynchronously(
                        () => ReadSelectedItems(tree, deadline),
                        deadline,
                        "original Secpol tree selection lookup");
                    if (found.Count != 1)
                        throw new InvalidOperationException($"refused: expected one verifiable original tree selection, found {found.Count}; no tree navigation was performed");
                    return found;
                });
                guard.Run(() =>
                {
                    bool hasSelectionItemPattern = RunSynchronously(
                        () => HasSelectionItemPattern(selected[0], deadline),
                        deadline,
                        "original Secpol selection pattern check");
                    if (!hasSelectionItemPattern)
                        throw new InvalidOperationException("refused: the original tree selection has no SelectionItemPattern for reliable restoration; no tree navigation was performed");
                    return true;
                });

                List<PathPart> originalPath = guard.Run(() => RunSynchronously(
                    () => ReadPathParts(tree, selected[0], deadline),
                    deadline,
                    "original Secpol selection path"));
                var run = new InventoryRun(candidate.Process, candidate.Window, consoleView.EmbeddedView, tree, originalPath, deadline,
                    options: options);
                result = run.Execute();
                if (guard.Loss is null)
                {
                    try
                    {
                        SecpolOperationLog.SetNode("(final verification)");
                        guard.Run(() =>
                        {
                            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "final target identity verification");
                            SecpolCapture.VerifyTargetForInventory(candidate.Process, candidate.Window, checkDeadline);
                            return true;
                        });
                    }
                    catch (SecpolTargetLostException lost)
                    {
                        (result["failures"] as JsonArray)?.Add(LossFailure(lost.Loss));
                        result["targetLoss"] = lost.Loss.ToJson();
                        result["result"] = LossResult(lost.Loss);
                    }
                    catch (Exception error)
                    {
                        (result["failures"] as JsonArray)?.Add(Failure("final-target-verification", error, null));
                        result["result"] = "partial";
                    }
                }
            }
            catch (SecpolTargetLostException lost)
            {
                result = LossOnlyResult(options, lost.Loss, null, options.LiveEvidence);
            }

            string output = WriteInventoryArtifact(repo, result);
            if (guard.Loss is { } loss)
            {
                string exitText = loss.Status == "exited" ? $" (exit code {loss.ExitCodeHex})" : string.Empty;
                Console.WriteLine($"secpol inventory: target-lost; the console process {loss.Phrase}{exitText} during {loss.During}; wrote {output}");
                return 1;
            }

            bool restored = result["restoration"]?["restored"]?.GetValue<bool>() == true;
            bool completeTraversal = result["truncated"]?.GetValue<bool>() == false && result["failures"] is JsonArray { Count: 0 };
            bool complete = restored && completeTraversal && !skip.Any;
            string skipText = skip.Any
                ? "skipped by operator: " + string.Join(", ", skip.Requested.Concat(skip.Implied).Select(SecpolReadFamilies.Name)) + "; "
                : string.Empty;
            Console.WriteLine($"secpol inventory: {(complete ? "captured" : "partial")}; {skipText}completeness not asserted; wrote {output}");
            return complete ? 0 : 1;
        }
        finally
        {
            candidate.Process.Dispose();
        }
    }

    internal static JsonObject ExecuteFixtureE2e(
        AutomationElement resultPaneRoot,
        AutomationElement tree,
        WinInfo fixtureWindow,
        string fixtureName,
        Action? beforeFrameCommandCapture = null,
        Process? targetProcess = null,
        SecpolReadSkip? skip = null,
        TimeSpan? exitWait = null)
    {
        JsonObject consoleBuild = SecpolBuildIdentity.ConsoleBuild();
        JsonObject oracleBuild = SecpolBuildIdentity.OracleBuild();
        var log = new SecpolOperationLog();
        using IDisposable logScope = log.Install();
        DateTime deadline = DateTime.UtcNow + TotalDeadline;
        Process process = targetProcess ?? Process.GetCurrentProcess();
        try
        {
            using var health = new SecpolTargetHealth(
                process.Id, fixtureWindow.Hwnd, Path.GetFileName(Environment.ProcessPath) ?? "Bwc.Oracle.Capture.exe", exitWait);
            var guard = new SecpolTargetGuard(health, log);
            var options = new RunOptions(guard, consoleBuild, oracleBuild, null, skip ?? SecpolReadSkip.None);
            try
            {
                SecpolOperationLog.SetNode("(fixture original selection)");
                List<AutomationElement> selected = guard.Run(() =>
                {
                    List<AutomationElement> found = RunSynchronously(
                        () => ReadSelectedItems(tree, deadline),
                        deadline,
                        "fixture original tree selection lookup");
                    if (found.Count != 1) throw new InvalidOperationException($"fixture expected one selected TreeItem, found {found.Count}");
                    return found;
                });
                guard.Run(() =>
                {
                    if (!RunSynchronously(() => HasSelectionItemPattern(selected[0], deadline), deadline, "fixture selection pattern check"))
                        throw new InvalidOperationException("fixture original selection does not expose SelectionItemPattern");
                    return true;
                });
                List<PathPart> originalPath = guard.Run(() => RunSynchronously(
                    () => ReadPathParts(tree, selected[0], deadline),
                    deadline,
                    "fixture original selection path"));
                var run = new InventoryRun(process, fixtureWindow, resultPaneRoot, tree, originalPath, deadline, fixtureName,
                    beforeFrameCommandCapture, options);
                return run.Execute();
            }
            catch (SecpolTargetLostException lost)
            {
                return LossOnlyResult(options, lost.Loss, fixtureName, new JsonObject
                {
                    ["fixtureName"] = fixtureName,
                    ["window"] = SecpolCapture.CaptureWindow(fixtureWindow),
                });
            }
        }
        finally
        {
            if (targetProcess is null) process.Dispose();
        }
    }

    internal static JsonObject ObserveSettledViewForProperties(
        Process process,
        WinInfo window,
        AutomationElement resultPaneRoot,
        AutomationElement tree,
        IReadOnlyList<PathPart> selectedPath,
        IReadOnlyList<PathPart> initialPath,
        DateTime deadline)
    {
        var run = new InventoryRun(process, window, resultPaneRoot, tree, initialPath.ToList(), deadline, "properties-batch");
        return run.ObserveSettledViewForProperties(tree, selectedPath, resultPaneRoot, deadline);
    }

    private static bool HasSelectionItemPattern(AutomationElement element, DateTime operationDeadline)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionItemPattern lookup of the original selection");
        CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
        bool available = element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _);
        CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
        return available;
    }

    internal static List<AutomationElement> ReadSelectedItems(AutomationElement tree, DateTime operationDeadline)
    {
        try
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionPattern lookup");
            CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
            if (tree.TryGetCurrentPattern(SelectionPattern.Pattern, out object? selectionObject))
            {
                CheckDeadline(operationDeadline, "Secpol selection pattern lookup");
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "SelectionPattern.GetSelection");
                AutomationElement[] selected = ((SelectionPattern)selectionObject).Current.GetSelection();
                CheckDeadline(operationDeadline, "Secpol selected-item list read");
                var result = new List<AutomationElement>();
                foreach (AutomationElement element in selected)
                {
                    CheckDeadline(operationDeadline, "Secpol selected-item identity read");
                    SecpolOperationLog.Begin(SecpolReadFamily.Tree, "selected TreeItem ControlType read");
                    bool isTreeItem = element.Current.ControlType == ControlType.TreeItem;
                    CheckDeadline(operationDeadline, "Secpol selected-item identity read");
                    if (!isTreeItem) continue;
                    SecpolOperationLog.Begin(SecpolReadFamily.Tree, "selected TreeItem SelectionItemPattern lookup");
                    if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? itemPattern)) continue;
                    CheckDeadline(operationDeadline, "Secpol selected-item pattern read");
                    SecpolOperationLog.Begin(SecpolReadFamily.Tree, "selected TreeItem IsSelected read");
                    bool isSelected = ((SelectionItemPattern)itemPattern).Current.IsSelected;
                    CheckDeadline(operationDeadline, "Secpol selected-item state read");
                    if (isSelected) result.Add(element);
                }
                if (result.Count > 0) return result;
            }
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The property-condition fallback is read-only and uses the same selected-item invariant; the failure is reported so a dead target is still found.
            SecpolOperationLog.ReportSwallowed(error);
        }

        var fallback = new List<AutomationElement>();
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        List<AutomationElement> roots = ReadDirectTreeChildren(tree, "selected-item fallback root lookup", operationDeadline);
        bool truncatedFallback = roots.Count > MaxVisibleControlSearchElements;
        foreach (AutomationElement root in roots.Take(MaxVisibleControlSearchElements)) pending.Enqueue((root, 1));
        int inspected = 0;
        while (pending.Count > 0)
        {
            CheckDeadline(operationDeadline, "Secpol selected-item fallback traversal");
            if (inspected >= MaxVisibleControlSearchElements)
            {
                truncatedFallback = true;
                break;
            }
            (AutomationElement candidate, int depth) = pending.Dequeue();
            inspected++;
            CheckDeadline(operationDeadline, "Secpol selected-item fallback state read");
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "selected-item fallback SelectionItemPattern lookup", null, inspected);
            if (candidate.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? pattern))
            {
                CheckDeadline(operationDeadline, "Secpol selected-item fallback pattern read");
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "selected-item fallback IsSelected read", null, inspected);
                bool selected = ((SelectionItemPattern)pattern).Current.IsSelected;
                CheckDeadline(operationDeadline, "Secpol selected-item fallback state read");
                if (selected) fallback.Add(candidate);
            }

            List<AutomationElement> children = ReadDirectTreeChildren(candidate, "selected-item fallback child lookup", operationDeadline);
            if (depth >= MaxVisibleControlSearchDepth)
            {
                if (children.Count > 0) truncatedFallback = true;
                continue;
            }
            int available = MaxVisibleControlSearchElements - inspected - pending.Count;
            if (children.Count > available)
            {
                truncatedFallback = true;
                children = children.Take(Math.Max(0, available)).ToList();
            }
            foreach (AutomationElement child in children) pending.Enqueue((child, depth + 1));
        }
        if (truncatedFallback)
            throw new InvalidOperationException("selected-item fallback exceeded its bounded direct TreeItem traversal; selection remains unverified");
        return fallback;
    }

    internal static List<PathPart> ReadPathParts(AutomationElement tree, AutomationElement selected, DateTime operationDeadline)
    {
        var path = new List<PathPart>();
        AutomationElement? current = selected;
        for (int depth = 0; depth < MaxDepth && current is not null && !current.Equals(tree); depth++)
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "path TreeItem ControlType read", null, depth);
            CheckDeadline(operationDeadline, "Secpol selected path read");
            if (current.Current.ControlType != ControlType.TreeItem) break;
            CheckDeadline(operationDeadline, "Secpol selected path read");
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "path TreeItem Name read", null, depth);
            string name = ProbeUia.Clean(current.Current.Name);
            CheckDeadline(operationDeadline, "Secpol selected path read");
            AutomationElement child = current;
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "TreeWalker.GetParent", null, depth);
            AutomationElement? parent = TreeWalker.ControlViewWalker.GetParent(current);
            CheckDeadline(operationDeadline, "Secpol selected path parent read");
            if (parent is null) throw new InvalidOperationException("the original selection path ended before the UIA console tree");
            List<AutomationElement> siblings = ReadDirectTreeChildren(parent, "original selection sibling lookup", operationDeadline);
            int index = siblings.FindIndex(sibling => sibling.Equals(child));
            if (index < 0) throw new InvalidOperationException("the original selection was absent from its direct UIA parent children");
            path.Insert(0, new PathPart(name, index));
            current = parent;
        }
        if (current is null || !current.Equals(tree)) throw new InvalidOperationException($"the original selection path exceeded the {MaxDepth}-level bound or could not reach the console tree");
        return path;
    }

    internal static AutomationElement ReacquireNodeByPath(AutomationElement tree, IReadOnlyList<PathPart> path, DateTime operationDeadline)
    {
        AutomationElement current = tree;
        int level = 0;
        foreach (PathPart part in path)
        {
            level++;
            List<AutomationElement> children = ReadDirectTreeChildren(current, "Secpol stable path reacquisition", operationDeadline, level);
            if (part.SiblingIndex < 0 || part.SiblingIndex >= children.Count)
                throw new InvalidOperationException($"Secpol stable path no longer has sibling index {part.SiblingIndex} at '{part.Name}'");
            current = children[part.SiblingIndex];
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "TreeItem Name read for path verification level", null, level);
            CheckDeadline(operationDeadline, "Secpol stable path name verification");
            string currentName = ProbeUia.Clean(ProbeUia.NameOf(current));
            CheckDeadline(operationDeadline, "Secpol stable path name verification");
            if (!string.Equals(currentName, part.Name, StringComparison.Ordinal))
                throw new InvalidOperationException($"Secpol stable path mismatch at sibling {part.SiblingIndex}: expected '{part.Name}', observed '{currentName}'");
        }
        return current;
    }

    private static List<AutomationElement> ReadDirectTreeChildren(AutomationElement parent, string label, DateTime operationDeadline, int level = -1)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.Tree, "TreeItem child query", label, level);
        CheckDeadline(operationDeadline, label + " child lookup");
        List<AutomationElement> children = ProbeUia.OfType(parent, ControlType.TreeItem, TreeScope.Children);
        CheckDeadline(operationDeadline, label + " child lookup");
        return children;
    }

    internal static string StableIdentity(IReadOnlyList<PathPart> path) =>
        string.Join("/", path.Select(part => part.SiblingIndex.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)
            + ":" + Uri.EscapeDataString(part.Name)));

    private static JsonArray PathJson(IReadOnlyList<PathPart> path) =>
        new(path.Select(part => (JsonNode?)new JsonObject
        {
            ["name"] = part.Name,
            ["siblingIndex"] = part.SiblingIndex,
        }).ToArray());

    private static JsonObject Failure(string stage, Exception error, string? identity) => new()
    {
        ["stage"] = stage,
        ["errorType"] = error.GetType().Name,
        ["detail"] = SecpolRedactor.RedactText(error.Message),
        ["stableIdentity"] = identity,
    };

    internal static ConsoleView FindConsoleView(AutomationElement mainWindow, DateTime deadline)
    {
        AutomationElement workspace = FindSingleDirectChild(mainWindow, "MDIClient", ControlType.Pane, deadline);
        AutomationElement childWindow = FindSingleDirectChild(workspace, "MMCChildFrm", ControlType.Window, deadline);
        AutomationElement embeddedView = FindSingleDirectChild(childWindow, "MMCViewWindow", ControlType.Pane, deadline);
        AutomationElement tree = FindSingleDirectChild(embeddedView, "SysTreeView32", ControlType.Tree, deadline);
        return new ConsoleView(embeddedView, tree);
    }

    private static AutomationElement FindSingleDirectChild(
        AutomationElement parent,
        string expectedClass,
        ControlType expectedType,
        DateTime deadline)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.Tree, "child query by class", expectedClass);
        CheckDeadline(deadline, $"Secpol {expectedClass} child lookup");
        List<AutomationElement> candidates = ProbeUia.OfClass(parent, expectedClass, TreeScope.Children);
        CheckDeadline(deadline, $"Secpol {expectedClass} child lookup");
        if (candidates.Count != 1)
            throw new InvalidOperationException($"refused: expected exactly one direct UIA child with class {expectedClass}, found {candidates.Count}; no tree navigation was performed");

        SecpolOperationLog.Begin(SecpolReadFamily.Tree, "ControlType read", expectedClass);
        CheckDeadline(deadline, $"Secpol {expectedClass} control type read");
        ControlType actualType = candidates[0].Current.ControlType;
        CheckDeadline(deadline, $"Secpol {expectedClass} control type read");
        if (actualType != expectedType)
            throw new InvalidOperationException($"refused: direct UIA child class {expectedClass} had control type {actualType.ProgrammaticName}, expected {expectedType.ProgrammaticName}; no tree navigation was performed");
        return candidates[0];
    }

    // The result list is a direct child of the view root; panes beside it host web content whose own tables are not result lists.
    internal static (List<AutomationElement> Matches, bool Truncated) FindViewRootLists(AutomationElement viewRoot, DateTime deadline)
    {
        var matches = new List<AutomationElement>();
        CheckDeadline(deadline, "Secpol view root child lookup");
        List<AutomationElement> children = ProbeUia.Find(viewRoot, TreeScope.Children, Condition.TrueCondition);
        CheckDeadline(deadline, "Secpol view root child lookup");
        bool truncated = children.Count > MaxVisibleControlSearchElements;
        foreach (AutomationElement child in children.Take(MaxVisibleControlSearchElements))
        {
            CheckDeadline(deadline, "Secpol view root child control type read");
            ControlType type = child.Current.ControlType;
            if (type == ControlType.List || type == ControlType.DataGrid || type == ControlType.Table) matches.Add(child);
        }
        return (matches, truncated);
    }

    private static CacheRequest NewListElementCache()
    {
        var cache = new CacheRequest
        {
            TreeScope = TreeScope.Element,
            AutomationElementMode = AutomationElementMode.Full,
        };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.FrameworkIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.NativeWindowHandleProperty);
        cache.Add(AutomationElement.LocalizedControlTypeProperty);
        return cache;
    }

    private static JsonObject DescribeCachedListElement(AutomationElement cachedElement)
    {
        AutomationElement.AutomationElementInformation info = cachedElement.Cached;
        return new JsonObject
        {
            ["type"] = info.ControlType.ProgrammaticName.Replace("ControlType.", string.Empty, StringComparison.Ordinal),
            ["name"] = ProbeUia.Trim(info.Name),
            ["automationId"] = info.AutomationId,
            ["className"] = info.ClassName,
            ["framework"] = info.FrameworkId,
            ["rect"] = ProbeUia.Rect(info.BoundingRectangle),
            ["enabled"] = info.IsEnabled,
            ["offscreen"] = info.IsOffscreen,
            ["hwnd"] = info.NativeWindowHandle == 0 ? null : JsonValue.Create("0x" + info.NativeWindowHandle.ToString("X")),
            ["localizedType"] = info.LocalizedControlType,
        };
    }

    private static JsonObject DescribeVisibleControl(
        AutomationElement element,
        AutomationElement cachedElement,
        int depth,
        int parentIndex,
        DateTime operationDeadline,
        bool readText)
    {
        AutomationElement.AutomationElementInformation info = cachedElement.Cached;
        JsonObject result = DescribeCachedListElement(cachedElement);
        result["depth"] = depth;
        result["parentIndex"] = parentIndex < 0 ? null : parentIndex;

        if (info.IsPassword)
        {
            result["name"] = null;
            result["meaningfulContent"] = false;
            result["textTruncated"] = false;
            result["passwordValueExcluded"] = true;
            result["readFailures"] = new JsonArray();
            return result;
        }

        string? value = null;
        string? text = null;
        bool contentTruncated = false;
        var readFailures = new JsonArray();

        bool shouldReadValue = readText && (info.ControlType == ControlType.Edit || info.ControlType == ControlType.Document);
        if (shouldReadValue)
        {
            try
            {
                SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "ValuePattern lookup");
                CheckDeadline(operationDeadline, "Secpol visible-control value pattern lookup");
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object? valueObject))
                {
                    CheckDeadline(operationDeadline, "Secpol visible-control value pattern read");
                    SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "ValuePattern.Current.Value read");
                    string observed = ((ValuePattern)valueObject).Current.Value;
                    CheckDeadline(operationDeadline, "Secpol visible-control value read");
                    value = ClipCellText(observed, out bool valueCut);
                    contentTruncated |= valueCut;
                }
            }
            catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            {
                SecpolOperationLog.ReportSwallowed(error);
                readFailures.Add(error.GetType().Name + ": " + error.Message);
            }
        }

        bool shouldReadText = readText && (info.ControlType == ControlType.Document
            || (string.IsNullOrWhiteSpace(info.Name)
                && (info.ControlType == ControlType.Text || info.ControlType == ControlType.Custom || info.ControlType == ControlType.Pane)));
        if (shouldReadText)
        {
            try
            {
                SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "TextPattern lookup");
                CheckDeadline(operationDeadline, "Secpol visible-control text pattern lookup");
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out object? textObject))
                {
                    CheckDeadline(operationDeadline, "Secpol visible-control text pattern read");
                    SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "TextPattern.DocumentRange.GetText");
                    string observed = ((TextPattern)textObject).DocumentRange.GetText(MaxVisibleTextCharacters + 1);
                    CheckDeadline(operationDeadline, "Secpol visible-control text read");
                    text = ClipCellText(observed, out bool textCut);
                    contentTruncated |= textCut;
                }
            }
            catch (Exception error) when (error is InvalidOperationException or ElementNotAvailableException or System.Runtime.InteropServices.COMException)
            {
                SecpolOperationLog.ReportSwallowed(error);
                readFailures.Add(error.GetType().Name + ": " + error.Message);
            }
        }

        if (!readText)
        {
            result["textStatus"] = "unknown";
            result["textReason"] = SecpolReadSkip.Reason;
        }
        if (value is not null) result["value"] = value;
        if (text is not null) result["text"] = text;
        result["meaningfulContent"] = !string.IsNullOrWhiteSpace(info.Name)
            || !string.IsNullOrWhiteSpace(value)
            || !string.IsNullOrWhiteSpace(text);
        result["textTruncated"] = contentTruncated;
        result["readFailures"] = readFailures;
        return result;
    }

    private static string VisibleContentFingerprint(JsonObject evidence)
    {
        var canonical = new StringBuilder();
        void Add(string? value) => canonical.Append(value?.Length ?? -1).Append(':').Append(value).Append('\n');
        if (evidence["visibleControls"] is JsonArray controls)
        {
            foreach (JsonNode? entry in controls)
            {
                JsonObject? control = entry as JsonObject;
                Add(control?["type"]?.GetValue<string>());
                Add(control?["name"]?.GetValue<string>());
                Add(control?["value"]?.GetValue<string>());
                Add(control?["text"]?.GetValue<string>());
            }
        }
        if (evidence["lists"] is JsonArray lists)
        {
            foreach (JsonNode? entry in lists)
            {
                JsonObject? list = entry as JsonObject;
                Add(list?["kind"]?.GetValue<string>());
                if (list?["headers"] is JsonArray headers)
                    foreach (JsonNode? header in headers) Add((header as JsonObject)?["name"]?.GetValue<string>());
                if (list?["rows"] is JsonArray rows)
                {
                    foreach (JsonNode? rowEntry in rows)
                    {
                        JsonObject? row = rowEntry as JsonObject;
                        Add(row?["name"]?.GetValue<string>());
                        if (row?["values"] is JsonArray values)
                        {
                            foreach (JsonNode? valueEntry in values)
                            {
                                JsonObject? cell = valueEntry as JsonObject;
                                Add(cell?["columnIndex"]?.ToJsonString());
                                Add(cell?["headerOrdinal"]?.ToJsonString());
                                Add(cell?["columnName"]?.GetValue<string>());
                                Add(cell?["status"]?.GetValue<string>());
                                Add(cell?["value"]?.GetValue<string>());
                                Add(cell?["reason"]?.GetValue<string>());
                            }
                        }
                    }
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    private static string CellValueContentFingerprint(JsonObject evidence)
    {
        var canonical = new StringBuilder();
        void Add(string? value) => canonical.Append(value?.Length ?? -1).Append(':').Append(value).Append('\n');
        if (evidence["lists"] is JsonArray lists)
        {
            foreach (JsonNode? entry in lists)
            {
                JsonObject? list = entry as JsonObject;
                Add(list?["kind"]?.GetValue<string>());
                if (list?["rows"] is not JsonArray rows) continue;
                foreach (JsonNode? rowEntry in rows)
                {
                    JsonObject? row = rowEntry as JsonObject;
                    Add(row?["name"]?.GetValue<string>());
                    if (row?["values"] is not JsonArray values) continue;
                    foreach (JsonNode? valueEntry in values)
                    {
                        JsonObject? cell = valueEntry as JsonObject;
                        Add(cell?["columnIndex"]?.ToJsonString());
                        Add(cell?["headerOrdinal"]?.ToJsonString());
                        Add(cell?["columnName"]?.GetValue<string>());
                        Add(cell?["status"]?.GetValue<string>());
                        Add(cell?["value"]?.GetValue<string>());
                        Add(cell?["reason"]?.GetValue<string>());
                    }
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    private static void AddTruncationReason(JsonArray reasons, string reason)
    {
        if (!reasons.Any(existing => string.Equals(existing?.GetValue<string>(), reason, StringComparison.Ordinal)))
            reasons.Add(reason);
    }

    private static CellValueCapture CaptureListCellValues(
        AutomationElement listControl,
        PaneItems items,
        int valueLimit,
        DateTime deadline)
    {
        int captured = 0;
        int unknown = 0;
        int observed = 0;
        bool truncated = false;
        string[] headerNames = items.Headers
            .OfType<JsonObject>()
            .Select(header => header["name"]?.GetValue<string>() ?? string.Empty)
            .ToArray();

        void AddCaptured(JsonArray values, int columnIndex, int headerOrdinal, string? columnName, CellValueRead cell, string mappingEvidence)
        {
            if (observed >= valueLimit)
            {
                truncated = true;
                return;
            }
            values.Add(new JsonObject
            {
                ["columnIndex"] = columnIndex,
                ["headerOrdinal"] = headerOrdinal,
                ["columnName"] = columnName,
                ["value"] = cell.Value,
                ["status"] = cell.Truncated ? "captured-truncated" : "captured",
                ["source"] = cell.Source,
                ["mappingEvidence"] = mappingEvidence,
                ["valueTruncated"] = cell.Truncated,
            });
            captured++;
            observed++;
            truncated |= cell.Truncated;
        }

        void AddUnknown(JsonArray values, int? columnIndex, int? headerOrdinal, string? columnName, string reason)
        {
            if (observed >= valueLimit)
            {
                truncated = true;
                return;
            }
            values.Add(new JsonObject
            {
                ["columnIndex"] = columnIndex,
                ["headerOrdinal"] = headerOrdinal,
                ["columnName"] = columnName,
                ["value"] = null,
                ["status"] = "unknown",
                ["reason"] = reason,
            });
            unknown++;
            observed++;
        }

        void AddUnknownColumns(JsonArray values, string reason, bool mappingVerified)
        {
            if (headerNames.Length == 0)
            {
                AddUnknown(values, null, null, null, reason + "; no visible column header was available");
                return;
            }
            for (int headerOrdinal = 0; headerOrdinal < headerNames.Length; headerOrdinal++)
            {
                AddUnknown(values,
                    mappingVerified ? headerOrdinal : null,
                    headerOrdinal,
                    headerNames[headerOrdinal],
                    reason);
                if (observed >= valueLimit)
                {
                    truncated = true;
                    break;
                }
            }
        }

        void StoreRowValues(int rowIndex, JsonArray values, int capturedBefore, int unknownBefore, bool rowTruncated)
        {
            if (rowIndex >= items.Rows.Count || items.Rows[rowIndex] is not JsonObject row) return;
            row["values"] = values;
            int rowCaptured = captured - capturedBefore;
            int rowUnknown = unknown - unknownBefore;
            row["cellValuesStatus"] = rowTruncated || (values.Count < Math.Max(1, headerNames.Length))
                ? "truncated"
                : rowCaptured == 0 ? "unknown"
                : rowUnknown == 0 ? "captured"
                : "partially-unknown";
            row["cellValuesTruncated"] = rowTruncated || values.Count < Math.Max(1, headerNames.Length);
        }

        SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "GridPattern lookup");
        bool hasGrid = listControl.TryGetCurrentPattern(GridPattern.Pattern, out object? gridObject);
        int columnCount = items.HeaderCount;
        string? refusal = null;
        bool refusalHeadersVerified = false;
        if (hasGrid)
        {
            CheckDeadline(deadline, "Secpol list GridPattern read");
            var grid = (GridPattern)gridObject!;
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "GridPattern.Current.RowCount read");
            int gridRows = grid.Current.RowCount;
            CheckDeadline(deadline, "Secpol list grid row count read");
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "GridPattern.Current.ColumnCount read");
            int gridColumns = grid.Current.ColumnCount;
            CheckDeadline(deadline, "Secpol list grid column count read");
            columnCount = gridColumns;
            bool headerMappingVerified = TryReadTableColumnHeaders(listControl, items, gridColumns, deadline, out string headerFailure);

            if (gridColumns <= 0 || gridColumns > MaxHeadersPerList || gridColumns != items.HeaderCount)
            {
                headerMappingVerified = false;
                headerFailure = $"GridPattern.ColumnCount was {gridColumns}, observed header count was {items.HeaderCount}, or the column count exceeded {MaxHeadersPerList}.";
                if (gridColumns > MaxHeadersPerList) truncated = true;
            }
            if (!headerMappingVerified)
                refusal = headerFailure;
            else if (gridRows < items.RowElements.Count)
            {
                refusal = $"GridPattern.RowCount {gridRows} is smaller than the {items.RowElements.Count} observed row controls.";
                refusalHeadersVerified = true;
            }
        }
        else if (!TryReadTableColumnHeaders(listControl, items, columnCount, deadline, out string directHeaderFailure))
            refusal = "GridPattern is unavailable and " + directHeaderFailure;

        if (refusal is not null)
        {
            for (int rowIndex = 0; rowIndex < items.Rows.Count; rowIndex++)
            {
                var values = new JsonArray();
                int capturedBefore = captured;
                int unknownBefore = unknown;
                AddUnknownColumns(values, refusal, refusalHeadersVerified);
                StoreRowValues(rowIndex, values, capturedBefore, unknownBefore, truncated);
                if (observed >= valueLimit && rowIndex + 1 < items.Rows.Count) truncated = true;
            }
            return new(captured, unknown, observed, truncated, CellValueStatus(captured, unknown),
                DescribeCellValueMethod(hasGrid, false, false, false, false) + " The column mapping was refused: " + refusal);
        }

        CacheRequest rowCache = NewListElementCache();
        Rect[] headerBounds = items.Headers.Select(header => RectFromJson(header?["rect"])).ToArray();
        int plannedRows = Math.Min(items.Rows.Count, (valueLimit + columnCount - 1) / columnCount);
        var plans = new List<RowCellPlan>(plannedRows);
        bool probeCoordinates = true;
        bool coordinatesSeen = false;
        int rowsWithoutCoordinates = 0;
        int boundsProvenRows = 0;
        int boundsMismatchedRows = 0;
        for (int rowIndex = 0; rowIndex < plannedRows; rowIndex++)
        {
            string rowName = items.Rows[rowIndex]?["name"]?.GetValue<string>() ?? string.Empty;
            List<AutomationElement> children = ReadRowChildren(rowCache, items.RowElements[rowIndex], deadline, rowIndex);
            if (children.Count > MaxHeadersPerList)
            {
                truncated = true;
                children = children.Take(MaxHeadersPerList).ToList();
            }

            var coordinateCells = new Dictionary<int, AutomationElement>();
            bool anyCoordinates = false;
            if (probeCoordinates)
            {
                foreach (AutomationElement child in children)
                {
                    CellCoordinates? coordinates = TryReadCellCoordinates(child, deadline);
                    if (coordinates is null) continue;
                    anyCoordinates = true;
                    if (coordinates.ContainingGrid is not null
                        && coordinates.ContainingGrid.Equals(listControl)
                        && coordinates.Row == rowIndex
                        && coordinates.Column >= 0
                        && coordinates.Column < columnCount)
                        coordinateCells.TryAdd(coordinates.Column, child);
                }
                if (anyCoordinates) coordinatesSeen = true;
                else if (!coordinatesSeen && children.Count > 0 && ++rowsWithoutCoordinates >= CoordinateProbeRows)
                    probeCoordinates = false;
            }

            RowMappingDecision? decision = null;
            if (coordinateCells.Count == 0)
            {
                var childBounds = new List<Rect>(children.Count);
                var childTexts = new List<string?>(children.Count);
                foreach (AutomationElement child in children)
                {
                    AutomationElement.AutomationElementInformation info = child.Cached;
                    childBounds.Add(info.BoundingRectangle);
                    childTexts.Add(info.IsPassword ? null : ProbeUia.Trim(info.Name));
                }
                decision = DecidePositionalRowMapping(headerBounds, childBounds, childTexts, columnCount, rowName);
                if (decision.Verdict == RowMappingVerdict.BoundsProven) boundsProvenRows++;
                else if (decision.Verdict == RowMappingVerdict.BoundsMismatch) boundsMismatchedRows++;
            }
            plans.Add(new RowCellPlan(children, coordinateCells, decision));
        }
        bool offscreenRowsAccepted = OffscreenRowsMayUsePositionalMapping(boundsProvenRows, boundsMismatchedRows);
        bool usedCoordinates = false;
        bool usedBounds = false;
        bool usedOffscreen = false;
        bool usedClipped = false;

        for (int rowIndex = 0; rowIndex < items.Rows.Count; rowIndex++)
        {
            var values = new JsonArray();
            int capturedBefore = captured;
            int unknownBefore = unknown;
            bool rowTruncated = false;
            if (rowIndex >= plans.Count)
            {
                AddUnknownColumns(values, "cell value was not observed because the bounded per-list cell-value limit was reached", mappingVerified: true);
                truncated = true;
                StoreRowValues(rowIndex, values, capturedBefore, unknownBefore, true);
                continue;
            }

            RowCellPlan plan = plans[rowIndex];
            string rowName = items.Rows[rowIndex]?["name"]?.GetValue<string>() ?? string.Empty;
            int requested = Math.Max(0, Math.Min(columnCount, valueLimit - observed));
            if (requested < columnCount)
            {
                truncated = true;
                rowTruncated = true;
            }

            void AddLimitUnknown(int columnIndex) => AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex],
                "cell value was not observed because the bounded per-list cell-value limit was reached");

            if (plan.CoordinateCells.Count > 0)
            {
                var reads = new Dictionary<int, CellValueRead>();
                foreach ((int column, AutomationElement child) in plan.CoordinateCells)
                    if (column < requested) reads[column] = ReadCellValue(child, deadline, nameFirst: false);
                bool rowLabelMatched = reads.TryGetValue(0, out CellValueRead? firstCell)
                    && firstCell.ValueAvailable
                    && string.Equals(ProbeUia.Trim(firstCell.Value), rowName, StringComparison.Ordinal);
                bool rowMappingVerified = rowLabelMatched
                    || TryReadCellCoordinates(items.RowElements[rowIndex], deadline) is { } rowCoordinates
                        && CoordinatesMatch(rowCoordinates, listControl, rowIndex, 0);
                string coordinateEvidence = "direct row child GridItem/TableItem coordinates matched TablePattern headers; "
                    + (rowLabelMatched ? "row proven by the captured row label" : "row proven by its own GridItem/TableItem coordinates");
                for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    if (columnIndex >= requested) AddLimitUnknown(columnIndex);
                    else if (!reads.TryGetValue(columnIndex, out CellValueRead? cell))
                        AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex],
                            "direct row children did not expose a cell with verifiable GridItem/TableItem row and column coordinates");
                    else if (!rowMappingVerified)
                        AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex],
                            "direct row cells could not be linked to the captured row label or row coordinates");
                    else if (!cell.ValueAvailable)
                        AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex], cell.Reason ?? "cell provider exposes no readable value");
                    else
                    {
                        AddCaptured(values, columnIndex, columnIndex, headerNames[columnIndex], cell, coordinateEvidence);
                        usedCoordinates = true;
                        rowTruncated |= cell.Truncated;
                    }
                }
                StoreRowValues(rowIndex, values, capturedBefore, unknownBefore, rowTruncated);
                continue;
            }

            RowMappingDecision decision = plan.Decision!;
            bool offscreen = decision.Verdict == RowMappingVerdict.OffscreenAwaitingProof;
            bool accepted = decision.Verdict == RowMappingVerdict.BoundsProven || offscreen && offscreenRowsAccepted;
            if (!accepted)
            {
                string reason = offscreen
                    ? boundsMismatchedRows > 0
                        ? "row is offscreen without bounds and another row of this list failed the bounds proof; positional mapping is not accepted"
                        : "row is offscreen without bounds and no other row of this list passed the bounds proof; positional mapping is not accepted"
                    : decision.Reason;
                for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    if (columnIndex >= requested) AddLimitUnknown(columnIndex);
                    else AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex], reason);
                }
                StoreRowValues(rowIndex, values, capturedBefore, unknownBefore, rowTruncated);
                continue;
            }

            string positionalEvidence = "positional direct row child; TablePattern headers verified; child count equals the column count; first child text equals the row label; "
                + (offscreen
                    ? $"row is offscreen without bounds, accepted because {boundsProvenRows} other row(s) of this list passed the bounds proof and none failed it; only columns whose header has bounds are read"
                    : $"child bounds matched header bounds within {BoundsTolerancePixels} px for every column whose header has bounds");
            for (int columnIndex = 0; columnIndex < columnCount; columnIndex++)
            {
                if (columnIndex >= requested)
                {
                    AddLimitUnknown(columnIndex);
                    continue;
                }
                if (!decision.VisibleColumns[columnIndex])
                {
                    AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex], ClippedColumnReason);
                    usedClipped = true;
                    continue;
                }
                CellValueRead cell = ReadCellValue(plan.Children[columnIndex], deadline, nameFirst: true);
                if (!cell.ValueAvailable)
                {
                    AddUnknown(values, columnIndex, columnIndex, headerNames[columnIndex], cell.Reason ?? "cell provider exposes no readable value");
                    continue;
                }
                AddCaptured(values, columnIndex, columnIndex, headerNames[columnIndex], cell, positionalEvidence);
                if (offscreen) usedOffscreen = true;
                else usedBounds = true;
                rowTruncated |= cell.Truncated;
            }
            StoreRowValues(rowIndex, values, capturedBefore, unknownBefore, rowTruncated);
        }

        return new(captured, unknown, observed, truncated, CellValueStatus(captured, unknown),
            DescribeCellValueMethod(hasGrid, usedCoordinates, usedBounds, usedOffscreen, usedClipped));
    }

    private static CellValueCapture SkippedCellValues(PaneItems items)
    {
        foreach (JsonObject row in items.Rows.OfType<JsonObject>())
        {
            row["cellValuesStatus"] = "unknown";
            row["cellValuesReason"] = SecpolReadSkip.Reason;
        }
        return new(0, 0, 0, false, "unknown", SecpolReadSkip.Reason);
    }

    private static string CellValueStatus(int captured, int unknown) =>
        captured == 0 ? unknown == 0 ? "unsupported" : "unknown" : unknown == 0 ? "captured" : "partially-unknown";

    private static string DescribeCellValueMethod(bool gridPresent, bool coordinates, bool bounds, bool offscreen, bool clipped)
    {
        var proofs = new List<string>();
        if (coordinates)
            proofs.Add("GridItem/TableItem coordinates of direct row children matched TablePattern headers and a captured row label or row coordinates");
        if (bounds)
            proofs.Add($"direct row children mapped by position after TablePattern headers, exact child count, row label, and child bounds within {BoundsTolerancePixels} px of the header bounds agreed");
        if (offscreen)
            proofs.Add("offscreen rows without bounds mapped by position only because other rows of the same list passed the bounds proof and none failed it");
        if (clipped)
            proofs.Add("columns whose headers expose no bounds lie outside the visible area of the list and stay unknown");
        string mapping = proofs.Count == 0 ? "no row cell mapping was proven, so values remain unknown" : string.Join("; ", proofs);
        return (gridPresent ? "GridPattern row and column counts checked" : "GridPattern unavailable")
            + "; cells are read from each row's direct children with one cached child query per row and GridPattern.GetItem is never called; "
            + mapping + ".";
    }

    private sealed record RowCellPlan(
        List<AutomationElement> Children,
        Dictionary<int, AutomationElement> CoordinateCells,
        RowMappingDecision? Decision);

    internal enum RowMappingVerdict { BoundsProven, OffscreenAwaitingProof, BoundsMismatch, Refused }

    internal sealed record RowMappingDecision(RowMappingVerdict Verdict, string Reason, IReadOnlyList<bool>? Columns = null)
    {
        internal IReadOnlyList<bool> VisibleColumns => Columns ?? [];
    }

    private static Rect RectFromJson(JsonNode? rect) =>
        rect is JsonArray { Count: 4 } parts
            ? new Rect(parts[0]!.GetValue<int>(), parts[1]!.GetValue<int>(), parts[2]!.GetValue<int>(), parts[3]!.GetValue<int>())
            : Rect.Empty;

    private static bool HasBounds(Rect bounds) =>
        !bounds.IsEmpty && double.IsFinite(bounds.Left) && double.IsFinite(bounds.Right);

    // Positional column mapping is a proof, not a guess: the caller supplies header and child bounds in column order.
    // The first child may span the whole row, so only its left edge is compared. A column whose header has no bounds lies past the
    // visible right edge: it is reported as not visible and never mapped. A visible row's child must have bounds exactly where its header does.
    internal static RowMappingDecision DecidePositionalRowMapping(
        IReadOnlyList<Rect> headerBounds,
        IReadOnlyList<Rect> childBounds,
        IReadOnlyList<string?> childTexts,
        int columnCount,
        string rowLabel)
    {
        if (columnCount <= 0 || headerBounds.Count != columnCount)
            return new(RowMappingVerdict.Refused, $"{headerBounds.Count} header bounds were available for {columnCount} columns");
        if (childBounds.Count != columnCount || childTexts.Count != columnCount)
            return new(RowMappingVerdict.Refused, $"row has {childBounds.Count} direct children but the list has {columnCount} columns");
        if (string.IsNullOrEmpty(rowLabel) || !string.Equals(childTexts[0], rowLabel, StringComparison.Ordinal))
            return new(RowMappingVerdict.Refused, "first direct child text did not equal the row label");
        if (!HasBounds(headerBounds[0]))
            return new(RowMappingVerdict.Refused, "the first column header exposed no bounds");

        bool[] visible = headerBounds.Select(HasBounds).ToArray();
        if (!childBounds.Any(HasBounds))
            return new(RowMappingVerdict.OffscreenAwaitingProof, "row children expose no bounds", visible);
        for (int column = 0; column < columnCount; column++)
        {
            if (HasBounds(childBounds[column]) != visible[column])
                return new(RowMappingVerdict.BoundsMismatch, $"direct child {column} bounds presence disagreed with its column header");
            if (!visible[column]) continue;
            if (Math.Abs(childBounds[column].Left - headerBounds[column].Left) > BoundsTolerancePixels)
                return new(RowMappingVerdict.BoundsMismatch, $"direct child {column} left edge did not match its column header");
            if (column > 0 && Math.Abs(childBounds[column].Right - headerBounds[column].Right) > BoundsTolerancePixels)
                return new(RowMappingVerdict.BoundsMismatch, $"direct child {column} right edge did not match its column header");
        }
        return new(RowMappingVerdict.BoundsProven, string.Empty, visible);
    }

    internal static bool OffscreenRowsMayUsePositionalMapping(int boundsProvenRows, int boundsMismatchedRows) =>
        boundsProvenRows > 0 && boundsMismatchedRows == 0;

    private static List<AutomationElement> ReadRowChildren(CacheRequest cache, AutomationElement rowElement, DateTime deadline, int rowIndex)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "row child query row", null, rowIndex);
        CheckDeadline(deadline, "Secpol row child lookup");
        List<AutomationElement> children;
        using (cache.Activate())
            children = ProbeUia.Find(rowElement, TreeScope.Children, Condition.TrueCondition);
        CheckDeadline(deadline, "Secpol row child lookup");
        return children;
    }

    private static bool CoordinatesMatch(CellCoordinates coordinates, AutomationElement grid, int row, int column) =>
        coordinates.Row == row
        && coordinates.Column == column
        && coordinates.ContainingGrid is not null
        && coordinates.ContainingGrid.Equals(grid);

    private static bool TryReadTableColumnHeaders(
        AutomationElement listControl,
        PaneItems items,
        int expectedColumnCount,
        DateTime deadline,
        out string failure)
    {
        failure = string.Empty;
        if (expectedColumnCount <= 0 || items.HeaderCount != expectedColumnCount
            || items.HeaderElements.Count != expectedColumnCount || items.Headers.Count != expectedColumnCount)
        {
            failure = $"observed {items.HeaderCount} UIA headers but expected {expectedColumnCount} columns";
            return false;
        }
        SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "TablePattern lookup");
        CheckDeadline(deadline, "Secpol TablePattern header lookup");
        if (!listControl.TryGetCurrentPattern(TablePattern.Pattern, out object? tableObject))
        {
            failure = "TablePattern.GetColumnHeaders is unavailable";
            return false;
        }
        CheckDeadline(deadline, "Secpol TablePattern header lookup");
        SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "TablePattern.GetColumnHeaders");
        AutomationElement[] tableHeaders = ((TablePattern)tableObject).Current.GetColumnHeaders();
        CheckDeadline(deadline, "Secpol TablePattern header read");
        if (tableHeaders.Length != expectedColumnCount)
        {
            failure = $"TablePattern returned {tableHeaders.Length} column headers for {expectedColumnCount} columns";
            return false;
        }
        for (int column = 0; column < expectedColumnCount; column++)
        {
            // Both sides are the raw UIA Name: ProbeUia.Clean deletes '&' and trims, which would turn a genuine trailing space into a mismatch.
            string observedHeader = items.HeaderElements[column].Cached.Name ?? string.Empty;
            string describedHeader = items.Headers[column]?["name"]?.GetValue<string>() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(observedHeader))
            {
                failure = $"observed HeaderItem column {column} has an empty or whitespace-only Name";
                return false;
            }
            if (!string.Equals(describedHeader, observedHeader, StringComparison.Ordinal))
            {
                failure = $"observed HeaderItem column {column} description '{describedHeader}' is not the full raw Name '{observedHeader}'; a truncated description is refused";
                return false;
            }
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "TablePattern header Name read column", null, column);
            string tableHeader = ProbeUia.NameOf(tableHeaders[column]);
            CheckDeadline(deadline, "Secpol TablePattern header identity read");
            if (string.IsNullOrWhiteSpace(tableHeader)
                || !string.Equals(observedHeader, tableHeader, StringComparison.Ordinal))
            {
                failure = $"TablePattern column {column} header '{tableHeader}' did not match observed HeaderItem '{observedHeader}'";
                return false;
            }
        }
        return true;
    }

    private static CellCoordinates? TryReadCellCoordinates(AutomationElement element, DateTime deadline)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "cell GridItemPattern lookup");
        CheckDeadline(deadline, "Secpol cell coordinate pattern lookup");
        if (element.TryGetCurrentPattern(GridItemPattern.Pattern, out object? gridItemObject))
        {
            CheckDeadline(deadline, "Secpol GridItemPattern read");
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "GridItemPattern.Current read");
            GridItemPattern.GridItemPatternInformation current = ((GridItemPattern)gridItemObject).Current;
            int row = current.Row;
            int column = current.Column;
            AutomationElement grid = current.ContainingGrid;
            CheckDeadline(deadline, "Secpol GridItemPattern coordinates read");
            return new CellCoordinates(row, column, grid);
        }
        SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "cell TableItemPattern lookup");
        CheckDeadline(deadline, "Secpol TableItemPattern lookup");
        if (element.TryGetCurrentPattern(TableItemPattern.Pattern, out object? tableItemObject))
        {
            CheckDeadline(deadline, "Secpol TableItemPattern read");
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "TableItemPattern.Current read");
            TableItemPattern.TableItemPatternInformation current = ((TableItemPattern)tableItemObject).Current;
            int row = current.Row;
            int column = current.Column;
            AutomationElement grid = current.ContainingGrid;
            CheckDeadline(deadline, "Secpol TableItemPattern coordinates read");
            return new CellCoordinates(row, column, grid);
        }
        return null;
    }

    // Cell text is raw: ProbeUia.Trim would cut it at 400 characters unmarked, so the only cut is the flagged MaxVisibleTextCharacters bound.
    internal static string ClipCellText(string observed, out bool truncated)
    {
        truncated = observed.Length > MaxVisibleTextCharacters;
        return truncated ? observed[..MaxVisibleTextCharacters] : observed;
    }

    private static CellValueRead NameRead(string name)
    {
        string value = ClipCellText(name, out bool truncated);
        return new(value, CachedNameSource, null, truncated, true);
    }

    private static CellValueRead ReadCellValue(AutomationElement cachedElement, DateTime deadline, bool nameFirst)
    {
        AutomationElement.AutomationElementInformation info = cachedElement.Cached;
        if (info.IsPassword)
            return new(null, null, "password cell value is excluded", false, false);

        string name = info.Name ?? string.Empty;
        if (nameFirst && !string.IsNullOrWhiteSpace(name)) return NameRead(name);

        try
        {
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "cell ValuePattern lookup");
            CheckDeadline(deadline, "Secpol cell ValuePattern lookup");
            if (cachedElement.TryGetCurrentPattern(ValuePattern.Pattern, out object? valueObject))
            {
                CheckDeadline(deadline, "Secpol cell ValuePattern read");
                SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "cell ValuePattern.Current.Value read");
                string observed = ((ValuePattern)valueObject).Current.Value;
                CheckDeadline(deadline, "Secpol cell ValuePattern value read");
                string value = ClipCellText(observed, out bool isTruncated);
                return new(value, "ValuePattern.Value", null, isTruncated, true);
            }
        }
        catch (ElementNotAvailableException)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            SecpolOperationLog.ReportSwallowed(error);
            return new(null, null, "ValuePattern read failed: " + error.GetType().Name + ": " + error.Message, false, false);
        }

        if (!string.IsNullOrWhiteSpace(name)) return NameRead(name);

        try
        {
            SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "cell TextPattern lookup");
            CheckDeadline(deadline, "Secpol cell TextPattern lookup");
            if (cachedElement.TryGetCurrentPattern(TextPattern.Pattern, out object? textObject))
            {
                CheckDeadline(deadline, "Secpol cell TextPattern read");
                SecpolOperationLog.Begin(SecpolReadFamily.CellValues, "cell TextPattern.DocumentRange.GetText");
                string observed = ((TextPattern)textObject).DocumentRange.GetText(MaxVisibleTextCharacters + 1);
                CheckDeadline(deadline, "Secpol cell TextPattern value read");
                string value = ClipCellText(observed, out bool isTruncated);
                return new(value, "TextPattern.DocumentRange", null, isTruncated, true);
            }
        }
        catch (ElementNotAvailableException)
        {
            throw;
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            SecpolOperationLog.ReportSwallowed(error);
            return new(null, null, "TextPattern read failed: " + error.GetType().Name + ": " + error.Message, false, false);
        }
        return new(null, null, "cell exposes no non-password ValuePattern, Name, or TextPattern value", false, false);
    }

    internal static PaneItems FindPaneItems(
        AutomationElement pane,
        DateTime deadline,
        int headerLimit,
        int rowLimit)
    {
        var headerNodes = new JsonArray();
        var rowNodes = new JsonArray();
        var headerElements = new List<AutomationElement>();
        var rowElements = new List<AutomationElement>();
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "list direct child query");
        List<AutomationElement> roots = ProbeUia.Find(pane, TreeScope.Children, Condition.TrueCondition);
        CheckDeadline(deadline, "Secpol result-list direct child lookup");
        bool truncated = roots.Count > MaxPaneObservationElements;
        foreach (AutomationElement root in roots.Take(MaxPaneObservationElements)) pending.Enqueue((root, 1));
        int inspected = 0;
        int headerCount = 0;
        int rowCount = 0;
        CacheRequest cache = NewListElementCache();

        while (pending.Count > 0)
        {
            CheckDeadline(deadline, "Secpol result-list item search");
            if (inspected >= MaxPaneObservationElements)
            {
                truncated = true;
                break;
            }
            (AutomationElement element, int depth) = pending.Dequeue();
            inspected++;
            SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "cached item read", null, inspected);
            CheckDeadline(deadline, "Secpol result-list cached item read");
            AutomationElement cached = element.GetUpdatedCache(cache);
            CheckDeadline(deadline, "Secpol result-list cached item read");
            ControlType type = cached.Cached.ControlType;
            if (type == ControlType.HeaderItem)
            {
                headerCount++;
                if (headerNodes.Count < headerLimit)
                {
                    headerNodes.Add(DescribeCachedListElement(cached));
                    // The cached element carries the full raw Name; the JSON description is ProbeUia.Trim-cut and cannot prove identity.
                    headerElements.Add(cached);
                }
                else truncated = true;
                continue;
            }
            if (type == ControlType.ListItem || type == ControlType.DataItem)
            {
                rowCount++;
                if (rowNodes.Count < rowLimit)
                {
                    rowNodes.Add(DescribeCachedListElement(cached));
                    rowElements.Add(element);
                }
                else truncated = true;
                continue;
            }
            if (depth >= MaxPaneObservationDepth)
            {
                SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "depth boundary child query", null, inspected);
                List<AutomationElement> depthChildren = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
                CheckDeadline(deadline, "Secpol result-list depth-boundary lookup");
                if (depthChildren.Count > 0) truncated = true;
                continue;
            }

            SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "nested child query", null, inspected);
            List<AutomationElement> children = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
            CheckDeadline(deadline, "Secpol result-list nested child lookup");
            int available = MaxPaneObservationElements - inspected - pending.Count;
            if (children.Count > available)
            {
                truncated = true;
                children = children.Take(Math.Max(0, available)).ToList();
            }
            foreach (AutomationElement child in children) pending.Enqueue((child, depth + 1));
        }
        return new PaneItems(headerNodes, headerCount, rowNodes, rowCount, truncated, headerElements, rowElements);
    }

    private static T RunSynchronously<T>(Func<T> operation, DateTime deadline, string label)
    {
        CheckDeadline(deadline, label);
        T result = operation();
        CheckDeadline(deadline, label);
        return result;
    }

    internal static void CheckDeadline(DateTime deadline, string label)
    {
        SecpolOperationLog.Step(label);
        if (DateTime.UtcNow >= deadline)
        {
            throw new TimeoutException($"{label}: inventory deadline elapsed between synchronous UIA calls; the native call was not interrupted.");
        }
    }
}

