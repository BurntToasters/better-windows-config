// - The result list is read only from the direct children of the view root: a search that walks into sibling panes reports truncation or counts the table of hosted web content as a second list, so hosted content is never searched, and zero or several visible direct lists are refused before any row action.
// Properties sheet failure cases considered before implementation:
// - The classic console frame has no UI Automation MenuBar and no HMENU (Action is a toolbar button), so no menu route may be tried.
// - The row's default action (InvokePattern, the same as a double click) opens the sheet with or without the console in the foreground; a row without it is refused and no other route is tried.
// - The sheet is a top-level #32770 of the target process owned by a hidden MMCDataWindow created on another thread, not by the frame; any other class, owner, title, process or visibility is never touched.
// - More than one new dialog, or a dialog that already existed, leaves the target ambiguous: nothing is dismissed.
// - The row must be the one exact, uniquely selected row of an allowed family at the allowed tree path; the whole list is read once to prove it and once to prove restoration, and the checks between are element-level.
// - A fresh console has no selected list row; that is a valid start, and restoration then means no list row is selected once the tree selection is restored.
// - A console that is not the foreground window has no focus to snapshot; focus is neither moved nor reported as restored, only as not applicable.
// - A console that exits or stops answering ends the observation at once: no later read, no restoration attempt and no misleading failure, and the artifact names the read and the row.
// - Only Cancel is ever invoked; OK, Apply, edits, keyboard and mouse input are never used.
// - A visible direct List/DataGrid/Table not owned by the target is never inspected; exactly one visible direct list owned by the target is required before rows are enumerated, even when only one of several lists has a matching selected row.
// - The Services console command line is read as Windows arguments: exactly one console argument must be services.msc or the absolute System32 path to it; another console path, a directory, an extra path argument, malformed quotes or an unreadable command line is refused.
// - The Services route check never starts, closes or elevates a console; an elevated, unreadable, ambiguous or non-Services console is refused before any read.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Automation;
using Bwc.Oracle.Capture.Gpedit.Driver;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Secpol;

internal static partial class SecpolProperties
{
    private static readonly TimeSpan OperationLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DialogOpenLimit = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan DialogCloseLimit = TimeSpan.FromSeconds(8);
    private const int MaxDialogElements = 180;
    private const int MaxDialogDepth = 10;
    private const int MaxFamilyRows = 400;
    internal const string RowRoute = "InvokePattern.Invoke on the exact, uniquely selected row (its default action, the same as a double click)";

    internal sealed record Target(
        Process Process,
        WinInfo Window,
        AutomationElement MainWindow,
        AutomationElement Tree,
        AutomationElement ViewRoot,
        bool IsFixture,
        Func<string?> VerifyIdentity)
    {
        internal SecpolTargetGuard? Guard { get; init; }
        internal JsonObject? ConsoleBuild { get; init; }
        internal JsonObject? OracleBuild { get; init; }
    }

    internal sealed record SheetScope(string Id, Func<string, string, bool> IsValidRequest, Func<string, IReadOnlyList<string>, bool> MatchesPath);

    private sealed record FocusSnapshot(AutomationElement Element, int ProcessId, int NativeWindowHandle, string ControlType, string AutomationId);
    private sealed record TreeSnapshot(string StableIdentity, string PathLabel, List<string> ExpansionStates);
    private sealed record RowTarget(AutomationElement List, AutomationElement Row, string ListClass, int RowIndex, int HeaderCount, int RowCount, NativeListViewObservation NativeCount);
    private sealed record RowExpectation(int RowIndex, string ListClass);
    private sealed record MinimalRows(int HeaderCount, int RowCount, List<AutomationElement> Rows, List<AutomationElement> SelectedRows, bool Truncated);
    private sealed record DialogSnapshot(JsonObject Evidence, List<AutomationElement> CancelButtons, bool Truncated, bool TabSelectionComplete);
    private sealed record SheetIdentity(
        bool Verified,
        string Class,
        string Title,
        string OwnerClass,
        IntPtr Owner,
        string OwnerRelation,
        bool TitleStartsWithRowCaption,
        string Reason);
    private sealed class PropertiesRefusal : Exception
    {
        internal PropertiesRefusal(string stage, string detail) : base(detail)
        {
            Stage = stage;
            Detail = detail;
        }

        internal string Stage { get; }
        internal string Detail { get; }
    }

    internal static readonly SheetScope PolicyScope = new("secpol-policy", IsValidRequest, MatchesFamilyPath);

    internal static bool IsSupportedFamily(string family) => family is
        "password" or "lockout" or "basic-audit" or "advanced-audit" or "global-object-access" or "public-key-auto-enrollment" or "security-options" or "user-rights";

    internal static bool IsValidRequest(string family, string rowCaption) =>
        IsSupportedFamily(family)
        && !string.IsNullOrWhiteSpace(rowCaption)
        && rowCaption.Trim().Length <= 256
        && rowCaption.IndexOfAny(['\r', '\n', '\0']) < 0
        && (family != "global-object-access" || rowCaption is "File system" or "Registry")
        && (family != "public-key-auto-enrollment" || rowCaption == "Certificate Services Client - Auto-Enrollment");

    internal static int CaptureReadOnly(RepoPaths repo, string family, string rowCaption)
    {
        JsonObject consoleBuild = SecpolBuildIdentity.ConsoleBuild();
        JsonObject oracleBuild = SecpolBuildIdentity.OracleBuild();
        var log = new SecpolOperationLog();
        using IDisposable logScope = log.Install();
        JsonObject result = NewResult(family, rowCaption, fixture: false, consoleBuild, oracleBuild);
        SecpolTargetLoss? loss = null;
        bool captured = false;
        if (!IsValidRequest(family, rowCaption))
        {
            AddFailure(result, "request-validation", "unsupported-family-or-invalid-row", "Use one supported family id and one exact, nonempty row caption of at most 256 characters.");
        }
        else if (SessionGuards.IsElevated())
        {
            AddFailure(result, "integrity", "elevated-run-refused", "Secpol Properties observation is allowed only from a standard-integrity shell.");
        }
        else
        {
            DateTime deadline = DateTime.UtcNow + OperationLimit;
            try
            {
                SecpolOperationLog.SetNode("(console discovery)");
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "console window discovery and identity check");
                List<SecpolCapture.Candidate> candidates = SecpolCapture.FindOpenSecpolWindowsForInventory(
                    () => SecpolInventory.CheckDeadline(deadline, "Secpol Properties target discovery"));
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
                                "Secpol Properties", consoleBuild, oracleBuild);
                            result = CaptureWithTarget(target, family, rowCaption, deadline);
                            captured = result["result"]?.GetValue<string>() == "captured";
                            if (guard.Loss is null && target.VerifyIdentity() is string identityFailure)
                            {
                                AddFailure(result, "final-target-verification", "target-changed", identityFailure);
                                result["result"] = "partial";
                                captured = false;
                            }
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
                AddFailure(result, "capture", error.GetType().Name, SecpolRedactor.RedactText(error.Message));
            }
        }

        WriteArtifact(repo.Root, "properties", result);
        string artifact = result["artifact"]?.GetValue<string>() ?? string.Empty;
        Console.WriteLine(loss is not null
            ? LossLine("properties", loss, artifact)
            : $"secpol properties: {(captured ? "captured" : "partial")}; wrote {artifact}");
        return captured ? 0 : 1;
    }

    internal static JsonObject CaptureFixture(Target target, string family, string rowCaption, SheetScope? scope = null) =>
        CaptureWithTarget(target, family, rowCaption, DateTime.UtcNow + OperationLimit, scope);

    // Attaches under the guard, so a console lost while attaching is reported as a loss and not as a refusal.
    private static Target OpenLiveTarget(
        SecpolCapture.Candidate candidate,
        SecpolTargetGuard guard,
        DateTime deadline,
        Action<Process, WinInfo, Action?> verify,
        string label,
        JsonObject consoleBuild,
        JsonObject oracleBuild)
    {
        SecpolOperationLog.SetNode("(console attachment)");
        guard.Run(() =>
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "target identity verification");
            verify(candidate.Process, candidate.Window, () => SecpolInventory.CheckDeadline(deadline, label + " target identity"));
            return true;
        });
        AutomationElement main = guard.Run(() =>
        {
            SecpolOperationLog.Begin(SecpolReadFamily.Tree, "AutomationElement.FromHandle of the main window");
            return AutomationElement.FromHandle(candidate.Window.Hwnd);
        });
        SecpolInventory.ConsoleView console = guard.Run(() => SecpolInventory.FindConsoleView(main, deadline));
        return new Target(candidate.Process, candidate.Window, main, console.Tree, console.EmbeddedView, false, () =>
        {
            try
            {
                verify(candidate.Process, candidate.Window, () => SecpolInventory.CheckDeadline(deadline, label + " identity recheck"));
                return null;
            }
            catch (Exception error)
            {
                return error.GetType().Name + ": " + error.Message;
            }
        })
        {
            Guard = guard,
            ConsoleBuild = consoleBuild,
            OracleBuild = oracleBuild,
        };
    }

    private static T Guarded<T>(Target target, Func<T> read) => target.Guard is null ? read() : target.Guard.Run(read);

    private static void ApplyLoss(JsonObject result, SecpolTargetLoss loss)
    {
        AddFailure(result, "target-lost", "target-lost", $"The console process {loss.Phrase} during {loss.During}; the observation stopped and no later read was made.");
        result["targetLoss"] = loss.ToJson();
        result["result"] = "target-lost";
    }

    internal static string LossLine(string command, SecpolTargetLoss loss, string artifact)
    {
        string exitText = loss.Status == "exited" ? $" (exit code {loss.ExitCodeHex})" : string.Empty;
        return $"secpol {command}: target-lost; the console process {loss.Phrase}{exitText} during {loss.During}; wrote {artifact}";
    }

    private static JsonObject CaptureWithTarget(
        Target target,
        string family,
        string rowCaption,
        DateTime deadline,
        SheetScope? requestedScope = null,
        RowExpectation? expectedRow = null)
    {
        SheetScope scope = requestedScope ?? PolicyScope;
        JsonObject result = NewResult(family, rowCaption, target.IsFixture, target.ConsoleBuild, target.OracleBuild);
        JsonArray operations = [];
        JsonArray failures = [];
        result["operations"] = operations;
        result["failures"] = failures;

        void Pass(string operation, string detail, JsonObject? evidence = null)
        {
            var step = new JsonObject { ["operation"] = operation, ["status"] = "pass", ["detail"] = detail };
            if (evidence is not null) step["evidence"] = evidence;
            operations.Add(step);
        }

        void RecordFailure(string stage, string status, string detail)
        {
            operations.Add(new JsonObject { ["operation"] = stage, ["status"] = status, ["detail"] = SecpolRedactor.RedactText(detail) });
            failures.Add(new JsonObject { ["stage"] = stage, ["reason"] = status, ["detail"] = SecpolRedactor.RedactText(detail) });
        }

        FocusSnapshot? originalFocus = null;
        TreeSnapshot? originalTree = null;
        RowTarget? originalRow = null;
        SecpolTargetLoss? lossFound = null;
        bool consoleForeground = false;
        bool invokeAttempted = false;
        bool propertyDialogVerified = false;
        bool propertyDialogClosed = false;
        bool focusRestored = false;
        bool treeSelectionRestored = false;
        bool treeExpansionUnchanged = false;
        bool rowSelectionRestored = false;
        bool noUnexpectedDialog = false;
        bool cancelButtonInvoked = false;
        WinInfo? newPropertiesDialog = null;
        HashSet<IntPtr> originalDialogHandles = [];
        JsonObject? dialogEvidence = null;

        T Read<T>(Func<T> read) => Guarded(target, read);

        // A failure of a console that is gone is the loss, never a stage failure of its own.
        void Fail(string stage, Exception error)
        {
            if (error is SecpolTargetLostException lostError) lossFound ??= lostError.Loss;
            else if (target.Guard?.Assess(error) is { } assessed) lossFound ??= assessed;
            else RecordFailure(stage, "failed", error.GetType().Name + ": " + error.Message);
        }

        try
        {
            Require(scope.IsValidRequest(family, rowCaption), "request-validation", "unsupported-family-or-invalid-row", "The family or exact row caption is invalid.");
            SecpolOperationLog.SetNode($"{family} row '{rowCaption}'");
            VerifyTarget(target, deadline, "initial-target-verification");
            Pass("target-identity", "One system MMC instance/window (or explicitly tagged synthetic fixture) is bound to this observation.", new JsonObject
            {
                ["pid"] = target.Process.Id,
                ["imagePath"] = target.IsFixture ? null : target.Process.MainModule?.FileName,
                ["windowClass"] = target.Window.Class,
                ["windowTitle"] = target.Window.Title,
                ["windowOwnerPid"] = NativeOwnerPid(target.Window.Hwnd),
            });

            consoleForeground = DriverNative.GetForegroundWindow() == target.Window.Hwnd;
            Pass("foreground-state", consoleForeground
                ? "The console is the foreground window; its focus is snapshotted before and restored after the observation."
                : "The console is not the foreground window; its focus is not snapshotted, moved or restored.",
                new JsonObject { ["consoleForegroundAtStart"] = consoleForeground });

            List<WinInfo> initialDialogs = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd);
            List<WinInfo> initialMenus = ProbeWindows.PopupMenus(target.Process.Id);
            if (initialDialogs.Count != 0)
                throw Refuse("preexisting-dialogs", "preexisting-dialog-refused", $"Found {initialDialogs.Count} preexisting MMC dialog(s); none were inspected or dismissed.");
            if (initialMenus.Count != 0)
                throw Refuse("preexisting-menus", "preexisting-menu-refused", $"Found {initialMenus.Count} preexisting MMC popup menu(s); none were inspected or dismissed.");
            originalDialogHandles = initialDialogs.Select(dialog => dialog.Hwnd).ToHashSet();
            Pass("preexisting-dialog-check", "No preexisting MMC dialogs or popup menus were present.", new JsonObject { ["dialogCount"] = 0, ["popupMenuCount"] = 0 });

            if (consoleForeground)
            {
                HashSet<IntPtr> childWindows = ProbeWindows.Children(target.Window.Hwnd)
                    .Where(child => child.Visible)
                    .Select(child => child.Hwnd)
                    .ToHashSet();
                originalFocus = Read(() => CaptureFocus(target, childWindows, deadline));
                Pass("original-focus-snapshot", "Captured the focused target-owned control before any observation action.", new JsonObject
                {
                    ["processId"] = originalFocus.ProcessId,
                    ["nativeWindowHandle"] = "0x" + originalFocus.NativeWindowHandle.ToString("X"),
                    ["controlType"] = originalFocus.ControlType,
                    ["automationId"] = originalFocus.AutomationId,
                });
            }

            List<AutomationElement> selectedTreeItems = Read(() => SecpolInventory.ReadSelectedItems(target.Tree, deadline));
            if (selectedTreeItems.Count != 1)
                throw Refuse("selected-tree-path", "tree-selection-not-unique", $"Expected one selected tree item, observed {selectedTreeItems.Count}; no tree navigation was performed.");
            List<SecpolInventory.PathPart> path = Read(() => SecpolInventory.ReadPathParts(target.Tree, selectedTreeItems[0], deadline));
            if (!scope.MatchesPath(family, path.Select(part => part.Name).ToArray()))
                throw Refuse("family-scope", "selected-path-outside-family", $"The selected tree path does not match the approved '{family}' family path; no tree navigation was performed.");
            string stableIdentity = SecpolInventory.StableIdentity(path);
            originalTree = Read(() => CaptureTreeSnapshot(target.Tree, path, deadline));
            Pass("selected-family-path", "Unique selected tree path matched the fixed family scope.", new JsonObject
            {
                ["family"] = family,
                ["path"] = new JsonArray(path.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
                ["stableIdentity"] = stableIdentity,
                ["expansionStates"] = new JsonArray(originalTree.ExpansionStates.Select(state => (JsonNode?)JsonValue.Create(state)).ToArray()),
            });

            originalRow = FindSelectedRow(target, rowCaption, deadline);
            if (expectedRow is not null
                && (originalRow.RowIndex != expectedRow.RowIndex || !string.Equals(originalRow.ListClass, expectedRow.ListClass, StringComparison.Ordinal)))
                throw Refuse("named-row-identity", "row-identity-changed-after-select", "The exact row did not remain the unique selected row at its observed list index.");
            Pass("named-row-identity", "One visible family-list row exactly matched the requested caption, and the row was already the unique selected row.", new JsonObject
            {
                ["rowCaption"] = rowCaption,
                ["rowIndex"] = originalRow.RowIndex,
                ["listClass"] = originalRow.ListClass,
                ["headerCount"] = originalRow.HeaderCount,
                ["accessibleRowCount"] = originalRow.RowCount,
                ["nativeRowCountObservation"] = originalRow.NativeCount.Evidence.DeepClone(),
            });

            RowTarget verifiedRow = originalRow;
            InvokePattern invoke = Read(() =>
            {
                SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row InvokePattern lookup");
                AutomationElement.AutomationElementInformation rowInfo = verifiedRow.Row.Current;
                if (rowInfo.ProcessId != target.Process.Id || !rowInfo.IsEnabled)
                    throw Refuse("row-default-action", "row-not-enabled-target-owned", "The exact row was disabled or did not belong to the verified target process.");
                if (!verifiedRow.Row.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokeObject))
                    throw Refuse("row-default-action", "row-invoke-unavailable", "The exact row does not expose InvokePattern (its default action); no other way to open Properties was attempted.");
                return (InvokePattern)invokeObject;
            });

            VerifyPathStillSelected(target, path, deadline);
            VerifyRowStillSelected(target, verifiedRow, rowCaption, deadline);
            VerifyTarget(target, deadline, "before-row-default-action");
            invokeAttempted = true;
            SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row default action Invoke");
            Read(() =>
            {
                invoke.Invoke();
                return true;
            });
            Pass("row-default-action-invoke", "Invoked only the InvokePattern (default action) of the exact, uniquely selected row.", new JsonObject
            {
                ["route"] = RowRoute,
                ["family"] = family,
                ["rowCaption"] = rowCaption,
            });

            newPropertiesDialog = WaitForNewPropertiesDialog(target, originalDialogHandles, rowCaption, deadline);
            propertyDialogVerified = true;
            VerifyTarget(target, deadline, "properties-dialog-identity-recheck");
            VerifyPathStillSelected(target, path, deadline);
            VerifyRowStillSelected(target, verifiedRow, rowCaption, deadline);
            WinInfo sheet = newPropertiesDialog;
            DialogSnapshot snapshot = Read(() => CapturePropertiesDialog(target, sheet, rowCaption, deadline));
            dialogEvidence = snapshot.Evidence;
            result["propertiesDialog"] = snapshot.Evidence;
            Pass("properties-dialog-capture", "Captured the newly opened target-owned Properties sheet; dynamic Edit, ComboBox, ListItem and password text values were not read.", new JsonObject
            {
                ["dialogClass"] = newPropertiesDialog.Class,
                ["dialogTitle"] = newPropertiesDialog.Title,
                ["controlCount"] = snapshot.Evidence["controlCount"]?.GetValue<int>() ?? 0,
                ["selectedTabs"] = snapshot.Evidence["selectedTabs"]?.DeepClone(),
                ["truncated"] = snapshot.Truncated,
                ["cancelButtonCount"] = snapshot.CancelButtons.Count,
            });
            if (snapshot.Truncated)
                throw Refuse("properties-dialog-capture", "properties-dialog-control-limit", "The Properties control tree exceeded its bounded element/depth limit; captured controls are partial.");
            if (snapshot.CancelButtons.Count != 1)
                throw Refuse("properties-dialog-cancel", "cancel-button-not-unique", $"Expected one exact enabled Cancel button in the new Properties sheet, found {snapshot.CancelButtons.Count}; no OK or Apply control was invoked.");
        }
        catch (Exception error)
        {
            if (error is SecpolTargetLostException lostError) lossFound = lostError.Loss;
            else if (target.Guard?.Assess(error) is { } assessed) lossFound = assessed;
            else if (error is PropertiesRefusal refusal)
                RecordFailure(refusal.Stage, refusal.Message.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ? "unsupported" : "refused", refusal.Detail);
            else RecordFailure("observation", "failed", error.GetType().Name + ": " + error.Message);
        }
        finally
        {
            if (lossFound is null && newPropertiesDialog is null && invokeAttempted)
            {
                try
                {
                    List<WinInfo> openedSinceStart = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd)
                        .Where(dialog => !originalDialogHandles.Contains(dialog.Hwnd))
                        .ToList();
                    if (openedSinceStart.Count == 1 && ClassifySheet(target, openedSinceStart[0], rowCaption).Verified)
                    {
                        newPropertiesDialog = openedSinceStart[0];
                        propertyDialogVerified = true;
                    }
                }
                catch (Exception error)
                {
                    Fail("properties-dialog-identity", error);
                }
            }

            if (lossFound is null && newPropertiesDialog is not null && Win32Ext.IsWindow(newPropertiesDialog.Hwnd))
            {
                try
                {
                    VerifyTarget(target, deadline, "before-properties-cancel");
                    CancelVerifiedPropertiesDialog(target, newPropertiesDialog, rowCaption, deadline);
                    cancelButtonInvoked = true;
                    propertyDialogClosed = WaitClosed(newPropertiesDialog.Hwnd, deadline);
                    if (!propertyDialogClosed)
                        RecordFailure("properties-dialog-cancel", "failed", "The new Properties dialog remained open after its exact Cancel control was invoked.");
                    else
                        Pass("properties-dialog-cancel", "Dismissed only the newly opened Properties dialog using its exact Cancel button.");
                }
                catch (Exception error)
                {
                    Fail("properties-dialog-cancel", error);
                }
            }
            else if (lossFound is null && propertyDialogVerified)
            {
                propertyDialogClosed = true;
            }

            if (lossFound is null && originalTree is not null)
            {
                try
                {
                    VerifyTarget(target, deadline, "tree-state-restoration-check");
                    List<AutomationElement> selected = Read(() => SecpolInventory.ReadSelectedItems(target.Tree, deadline));
                    List<SecpolInventory.PathPart> restoredPath = selected.Count == 1
                        ? Read(() => SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline))
                        : [];
                    treeSelectionRestored = selected.Count == 1
                        && string.Equals(SecpolInventory.StableIdentity(restoredPath), originalTree.StableIdentity, StringComparison.Ordinal);
                    treeExpansionUnchanged = Read(() => ExpansionStates(target.Tree, restoredPath, deadline)).SequenceEqual(originalTree.ExpansionStates, StringComparer.Ordinal);
                    if (!treeSelectionRestored) RecordFailure("tree-selection-restoration", "failed", "The original selected tree path was not still uniquely selected.");
                    if (!treeExpansionUnchanged) RecordFailure("tree-expansion-restoration", "failed", "One or more original path expansion states changed or could not be verified.");
                    if (treeSelectionRestored && treeExpansionUnchanged)
                        Pass("tree-state-restoration", "The command did not navigate or expand the console tree; original selection and path expansion states verified unchanged.");
                }
                catch (Exception error)
                {
                    Fail("tree-state-restoration", error);
                }
            }
            else if (lossFound is null)
            {
                treeSelectionRestored = true;
                treeExpansionUnchanged = true;
            }

            if (lossFound is null && originalRow is not null && propertyDialogClosed)
            {
                try
                {
                    RowTarget freshRow = FindSelectedRow(target, rowCaption, deadline);
                    rowSelectionRestored = freshRow.RowIndex == originalRow.RowIndex
                        && freshRow.Row.Equals(originalRow.Row)
                        && string.Equals(ProbeUia.Clean(freshRow.Row.Current.Name ?? string.Empty), ProbeUia.Clean(rowCaption), StringComparison.Ordinal);
                    if (!rowSelectionRestored) RecordFailure("row-selection-restoration", "failed", "The exact originally selected list row did not remain selected after Cancel.");
                    else Pass("row-selection-restoration", "The command did not change row selection; the same exact row remained uniquely selected.");
                }
                catch (Exception error)
                {
                    Fail("row-selection-restoration", error);
                }
            }
            else if (lossFound is null) rowSelectionRestored = originalRow is null;

            if (lossFound is null && consoleForeground)
            {
                if (originalFocus is not null && propertyDialogClosed)
                {
                    try
                    {
                        VerifyTarget(target, deadline, "focus-restoration-check");
                        originalFocus.Element.SetFocus();
                        focusRestored = FocusMatches(originalFocus);
                        if (!focusRestored) RecordFailure("focus-restoration", "failed", "The original focused target control could not be restored and verified.");
                        else Pass("focus-restoration", "Restored and verified the original focused target control.");
                    }
                    catch (Exception error)
                    {
                        Fail("focus-restoration", error);
                    }
                }
                else if (!invokeAttempted)
                {
                    try
                    {
                        focusRestored = originalFocus is null || FocusMatches(originalFocus);
                    }
                    catch (Exception error)
                    {
                        Fail("focus-restoration", error);
                    }
                }
                else focusRestored = originalFocus is null;
            }

            if (lossFound is null)
            {
                try
                {
                    noUnexpectedDialog = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd)
                        .All(dialog => originalDialogHandles.Contains(dialog.Hwnd));
                    if (!noUnexpectedDialog) RecordFailure("unexpected-dialog-check", "failed", "A newly opened dialog remains; the tool did not interact with an unverified dialog.");
                }
                catch (Exception error)
                {
                    Fail("unexpected-dialog-check", error);
                }
            }

            bool lost = lossFound is not null;
            bool focusOk = !consoleForeground || focusRestored;
            result["restoration"] = new JsonObject
            {
                ["attempted"] = invokeAttempted && !lost,
                ["impossible"] = lost,
                ["propertyDialogOpened"] = propertyDialogVerified,
                ["propertyDialogClosedByCancel"] = propertyDialogClosed && !lost,
                ["treeSelectionUnchanged"] = treeSelectionRestored && !lost,
                ["treeExpansionUnchanged"] = treeExpansionUnchanged && !lost,
                ["rowSelectionUnchanged"] = rowSelectionRestored && !lost,
                ["consoleForegroundAtStart"] = consoleForeground,
                ["focusRestored"] = consoleForeground ? focusRestored && !lost : null,
                ["focusRestoration"] = !consoleForeground ? "not-applicable-console-was-not-foreground" : focusRestored && !lost ? "restored" : "not-restored",
                ["noUnexpectedDialog"] = noUnexpectedDialog && !lost,
                ["restored"] = !lost && (propertyDialogVerified
                    ? propertyDialogClosed && treeSelectionRestored && treeExpansionUnchanged && rowSelectionRestored && focusOk && noUnexpectedDialog
                    : !invokeAttempted && treeSelectionRestored && treeExpansionUnchanged && rowSelectionRestored && focusOk && noUnexpectedDialog),
            };

            if (result["safety"] is JsonObject safety)
            {
                safety["rowDefaultActionInvoked"] = invokeAttempted;
                safety["cancelButtonInvoked"] = cancelButtonInvoked;
                safety["propertyDialogOpened"] = propertyDialogVerified;
            }
        }

        result["operations"] = operations;
        result["failures"] = failures;
        if (lossFound is not null)
        {
            ApplyLoss(result, lossFound);
            return result;
        }

        bool restored = result["restoration"]?["restored"]?.GetValue<bool>() == true;
        bool dialogComplete = dialogEvidence?["truncated"]?.GetValue<bool>() != true
            && dialogEvidence?["tabSelectionComplete"]?.GetValue<bool>() == true;
        result["result"] = invokeAttempted && propertyDialogVerified && propertyDialogClosed && restored && dialogComplete && failures.Count == 0
            ? "captured"
            : "partial";
        return result;
    }

    private static JsonObject NewResult(string family, string rowCaption, bool fixture, JsonObject? consoleBuild, JsonObject? oracleBuild) => new()
    {
        ["schemaVersion"] = 1,
        ["tool"] = fixture ? "secpol-properties-fixture-e2e" : "secpol-properties-observation",
        ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["fixture"] = fixture ? "synthetic WinForms MMC-like frame (toolbar Action item, native list rows, sheet on its own thread under a hidden MMCDataWindow); not classic MMC evidence" : null,
        ["environment"] = new JsonObject
        {
            ["os"] = Report.OsInfo(),
            ["elevated"] = SessionGuards.IsElevated(),
        },
        ["consoleBuild"] = consoleBuild?.DeepClone(),
        ["oracleBuild"] = oracleBuild?.DeepClone(),
        ["request"] = new JsonObject
        {
            ["family"] = family,
            ["rowCaption"] = rowCaption,
            ["rowCaptionIsExactMatchRequired"] = true,
            ["route"] = RowRoute,
        },
        ["safety"] = new JsonObject
        {
            ["processStarted"] = false,
            ["processClosed"] = false,
            ["elevatedExecutionAllowed"] = false,
            ["preexistingDialogsInteractedWith"] = false,
            ["policyControlsInvoked"] = false,
            ["rowDefaultActionInvoked"] = false,
            ["cancelButtonInvoked"] = false,
            ["applyInvoked"] = false,
            ["okInvoked"] = false,
            ["editingActionsInvoked"] = false,
            ["keyboardOrMouseInputSent"] = false,
            ["editValuesRead"] = false,
            ["passwordValuesRead"] = false,
            ["listItemTextReadFromPropertiesDialog"] = false,
            ["securityStateChanged"] = false,
            ["uiaCallsSynchronous"] = true,
            ["nativeUiaCallsHaveHardTimeout"] = false,
            ["healthProbe"] = "one bounded WM_NULL with SMTO_ABORTIFHUNG, sent only after a failed read; no other message is sent",
            ["stalledNativeCall"] = "may require terminating the oracle; state restoration is then unverified",
        },
        ["result"] = "partial",
    };

    private static void AddFailure(JsonObject result, string stage, string reason, string detail)
    {
        var failure = new JsonObject { ["stage"] = stage, ["reason"] = reason, ["detail"] = SecpolRedactor.RedactText(detail) };
        if (result["failures"] is not JsonArray failures) result["failures"] = failures = [];
        failures.Add(failure.DeepClone());
        if (result["operations"] is not JsonArray operations) result["operations"] = operations = [];
        operations.Add(new JsonObject { ["operation"] = stage, ["status"] = reason, ["detail"] = SecpolRedactor.RedactText(detail) });
    }

    private static void WriteArtifact(string repositoryRoot, string subdirectory, JsonObject result)
    {
        string outputRoot = Path.Combine(repositoryRoot, "artifacts", "oracle", "secpol", subdirectory);
        string captureId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..8];
        string output = Path.Combine(outputRoot, captureId + ".json");
        result["artifact"] = output;
        Directory.CreateDirectory(outputRoot);
        string temp = output + ".tmp";
        string json = result.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(temp, SecpolRedactor.RedactJson(json.Replace("\r\n", "\n", StringComparison.Ordinal)) + "\n");
        File.Move(temp, output, overwrite: false);
    }

    private static void VerifyTarget(Target target, DateTime deadline, string label)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.Tree, "target identity verification", label);
        Guarded(target, () =>
        {
            SecpolInventory.CheckDeadline(deadline, label);
            if (target.Process.HasExited) throw Refuse(label, "target-exited", "The verified target process exited.");
            string? failure = target.VerifyIdentity();
            SecpolInventory.CheckDeadline(deadline, label);
            if (failure is not null) throw Refuse(label, "target-identity-changed", failure);
            return true;
        });
    }

    private static FocusSnapshot CaptureFocus(Target target, HashSet<IntPtr> verifiedChildren, DateTime deadline)
    {
        SecpolInventory.CheckDeadline(deadline, "Secpol Properties focused-element lookup");
        AutomationElement focused = AutomationElement.FocusedElement;
        SecpolInventory.CheckDeadline(deadline, "Secpol Properties focused-element lookup");
        AutomationElement.AutomationElementInformation current = focused.Current;
        int processId = current.ProcessId;
        int hwndValue = current.NativeWindowHandle;
        string type = current.ControlType.ProgrammaticName;
        string automationId = current.AutomationId;
        if (processId != target.Process.Id)
            throw Refuse("original-focus-snapshot", "focus-not-target-owned", $"The focused UIA element reported pid {processId}, HWND 0x{hwndValue:X}, type {type}, automation id '{automationId}'; expected target pid {target.Process.Id}.");
        if (hwndValue == 0)
        {
            if (DriverNative.GetForegroundWindow() != target.Window.Hwnd)
                throw Refuse("original-focus-snapshot", "focus-not-target-owned", "The focused UIA element had no native HWND and the verified target frame was not the foreground window.");
            return new FocusSnapshot(focused, processId, hwndValue, type, automationId);
        }
        IntPtr hwnd = new(hwndValue);
        Win32.GetWindowThreadProcessId(hwnd, out uint owner);
        if (owner != (uint)target.Process.Id || (hwnd != target.Window.Hwnd && !verifiedChildren.Contains(hwnd)))
            throw Refuse("original-focus-snapshot", "focus-outside-target-window", "The focused native HWND was not a child of the verified target MMC window.");
        return new FocusSnapshot(focused, processId, hwndValue, type, automationId);
    }

    private static bool FocusMatches(FocusSnapshot original)
    {
        AutomationElement focused = AutomationElement.FocusedElement;
        AutomationElement.AutomationElementInformation current = focused.Current;
        return current.ProcessId == original.ProcessId && current.NativeWindowHandle == original.NativeWindowHandle;
    }

    private static TreeSnapshot CaptureTreeSnapshot(
        AutomationElement tree,
        IReadOnlyList<SecpolInventory.PathPart> path,
        DateTime deadline)
    {
        var states = new List<string>();
        for (int depth = 1; depth <= path.Count; depth++)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties tree expansion snapshot");
            AutomationElement node = SecpolInventory.ReacquireNodeByPath(tree, path.Take(depth).ToArray(), deadline);
            states.Add(ReadExpansionState(node));
        }
        return new TreeSnapshot(SecpolInventory.StableIdentity(path), string.Join(" > ", path.Select(part => part.Name)), states);
    }

    private static List<string> ExpansionStates(
        AutomationElement tree,
        IReadOnlyList<SecpolInventory.PathPart> path,
        DateTime deadline)
    {
        var states = new List<string>();
        for (int depth = 1; depth <= path.Count; depth++)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties tree expansion verification");
            AutomationElement node = SecpolInventory.ReacquireNodeByPath(tree, path.Take(depth).ToArray(), deadline);
            states.Add(ReadExpansionState(node));
        }
        return states;
    }

    private static string ReadExpansionState(AutomationElement node)
    {
        if (!node.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? pattern)) return "pattern-unavailable";
        return ((ExpandCollapsePattern)pattern).Current.ExpandCollapseState.ToString();
    }

    private static bool MatchesFamilyPath(string family, IReadOnlyList<string> path)
    {
        static bool Exact(IReadOnlyList<string> actual, params string[] expected) => actual.Count == expected.Length
            && actual.Select(ProbeUia.Clean).SequenceEqual(expected, StringComparer.OrdinalIgnoreCase);
        static bool ExactOrdinal(IReadOnlyList<string> actual, params string[] expected) => actual.Count == expected.Length
            && actual.Select(ProbeUia.Clean).SequenceEqual(expected, StringComparer.Ordinal);
        return family switch
        {
            "password" => Exact(path, "Security Settings", "Account Policies", "Password Policy"),
            "lockout" => Exact(path, "Security Settings", "Account Policies", "Account Lockout Policy"),
            "basic-audit" => Exact(path, "Security Settings", "Local Policies", "Audit Policy"),
            "global-object-access" => ExactOrdinal(path, "Security Settings", "Advanced Audit Policy Configuration",
                "System Audit Policies - Local Group Policy Object", "Global Object Access Auditing"),
            "public-key-auto-enrollment" => ExactOrdinal(path, "Security Settings", "Public Key Policies"),
            "security-options" => Exact(path, "Security Settings", "Local Policies", "Security Options"),
            "user-rights" => Exact(path, "Security Settings", "Local Policies", "User Rights Assignment"),
            "advanced-audit" => IsAdvancedAuditCategory(path),
            _ => false,
        };
    }

    private static bool IsAdvancedAuditCategory(IReadOnlyList<string> path)
    {
        string[] prefix =
        [
            "Security Settings",
            "Advanced Audit Policy Configuration",
            "System Audit Policies - Local Group Policy Object",
        ];
        string[] categories =
        [
            "Account Logon", "Account Management", "Detailed Tracking", "DS Access", "Logon/Logoff",
            "Object Access", "Policy Change", "Privilege Use", "System",
        ];
        return path.Count == prefix.Length + 1
            && path.Take(prefix.Length).Select(ProbeUia.Clean).SequenceEqual(prefix, StringComparer.OrdinalIgnoreCase)
            && categories.Contains(ProbeUia.Clean(path[^1]), StringComparer.OrdinalIgnoreCase);
    }

    private static RowTarget FindSelectedRow(Target target, string rowCaption, DateTime deadline) =>
        Guarded(target, () => FindSelectedRowUnguarded(target, rowCaption, deadline));

    private static RowTarget FindSelectedRowUnguarded(Target target, string rowCaption, DateTime deadline)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "visible family list and row selection read");
        AutomationElement? list = FindSingleVisibleViewRootList(target, deadline, out string listFailure);
        if (list is null)
            throw Refuse("named-row-identity", listFailure, "Expected exactly one visible direct-child List/DataGrid/Table owned by the target before any family row was read; no row action was attempted.");

        SecpolInventory.CheckDeadline(deadline, "Secpol Properties visible list inspection");
        MinimalRows items = FindMinimalRows(list, deadline);
        if (items.Truncated || items.Rows.Count != items.RowCount || items.RowCount > MaxFamilyRows)
            throw Refuse("named-row-identity", "family-list-row-search-truncated", "The selected family list did not expose an untruncated row set; no row action was attempted.");

        NativeListViewObservation native = SecpolNativeListView.Observe(list, items.RowCount, target.Process.Id, target.Window.Hwnd);
        if (native.Applicable && (!native.CountVerified || native.CountMismatch == true))
            throw Refuse("named-row-identity", "native-uia-row-count-unverified-or-mismatched", "The selected SysListView32 native count did not match its UIA rows; no Properties action was attempted.");

        if (items.SelectedRows.Count > 1)
            throw Refuse("named-row-identity", "row-selection-not-unique", $"The visible list reported {items.SelectedRows.Count} selected rows; no row action was attempted.");
        if (items.SelectedRows.Count != 1)
            throw Refuse("named-row-identity", "row-caption-ambiguous-or-missing", $"Expected one visible list row exactly named '{rowCaption}', found 0; no row action was attempted.");

        AutomationElement selected = items.SelectedRows[0];
        string name = ProbeUia.Clean(selected.Current.Name ?? string.Empty);
        if (!string.Equals(name, ProbeUia.Clean(rowCaption), StringComparison.Ordinal))
            throw Refuse("named-row-identity", "row-caption-ambiguous-or-missing", $"Expected one visible list row exactly named '{rowCaption}', found 0; no row action was attempted.");
        int rowIndex = items.Rows.FindIndex(row => row.Equals(selected));
        if (rowIndex < 0)
            throw Refuse("named-row-identity", "selected-row-not-in-enumerated-set", "The selected row was absent from the complete bounded row set.");

        return new RowTarget(list, selected, list.Current.ClassName, rowIndex, items.HeaderCount, items.RowCount, native);
    }

    // The one visible direct-child result list of the target, shared by the single-sheet and batch readers.
    private static AutomationElement? FindSingleVisibleViewRootList(Target target, DateTime deadline, out string failure)
    {
        failure = string.Empty;
        var (lists, truncated) = SecpolInventory.FindViewRootLists(target.ViewRoot, deadline);
        if (truncated)
        {
            failure = "visible-list-search-truncated";
            return null;
        }
        List<AutomationElement> visible = lists.Where(list => !list.Current.IsOffscreen).ToList();
        if (visible.Count != 1)
        {
            failure = visible.Count == 0 ? "no-visible-policy-list" : "multiple-visible-policy-lists";
            return null;
        }
        AutomationElement list = visible[0];
        if (list.Current.ProcessId != target.Process.Id)
        {
            failure = "visible-list-not-owned-by-verified-target";
            return null;
        }
        return list;
    }

    private static MinimalRows FindMinimalRows(AutomationElement list, DateTime deadline)
    {
        const int MaxElements = 4000;
        const int MaxDepth = 10;
        var rows = new List<AutomationElement>();
        var selectedRows = new List<AutomationElement>();
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        List<AutomationElement> roots = ProbeUia.Find(list, TreeScope.Children, Condition.TrueCondition);
        SecpolInventory.CheckDeadline(deadline, "Secpol family row direct-child lookup");
        foreach (AutomationElement root in roots) pending.Enqueue((root, 1));
        int inspected = 0;
        int headerCount = 0;
        int rowCount = 0;
        bool truncated = roots.Count > MaxElements;

        while (pending.Count > 0)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol family row identity traversal");
            if (inspected >= MaxElements)
            {
                truncated = true;
                break;
            }
            (AutomationElement element, int depth) = pending.Dequeue();
            inspected++;
            ControlType type = element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty) as ControlType
                ?? ControlType.Custom;
            SecpolInventory.CheckDeadline(deadline, "Secpol family row control-type read");
            if (type == ControlType.HeaderItem)
            {
                headerCount++;
                continue;
            }
            if (type == ControlType.ListItem || type == ControlType.DataItem)
            {
                rowCount++;
                rows.Add(element);
                if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject))
                    throw Refuse("named-row-identity", "row-selection-pattern-unavailable", "A visible row lacked SelectionItemPattern, so unique row selection could not be verified.");
                SecpolInventory.CheckDeadline(deadline, "Secpol family row selection state read");
                if (((SelectionItemPattern)selectionObject).Current.IsSelected) selectedRows.Add(element);
                SecpolInventory.CheckDeadline(deadline, "Secpol family row selection state read");
                continue; // Do not descend into cells or read their values.
            }
            if (depth >= MaxDepth)
            {
                bool hasChildren = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition).Count > 0;
                SecpolInventory.CheckDeadline(deadline, "Secpol family row depth boundary lookup");
                if (hasChildren) truncated = true;
                continue;
            }
            List<AutomationElement> children = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
            SecpolInventory.CheckDeadline(deadline, "Secpol family row nested child lookup");
            int available = MaxElements - inspected - pending.Count;
            if (children.Count > available)
            {
                truncated = true;
                children = children.Take(Math.Max(0, available)).ToList();
            }
            foreach (AutomationElement child in children) pending.Enqueue((child, depth + 1));
        }
        return new MinimalRows(headerCount, rowCount, rows, selectedRows, truncated);
    }

    private static void VerifyPathStillSelected(Target target, IReadOnlyList<SecpolInventory.PathPart> path, DateTime deadline)
    {
        VerifyTarget(target, deadline, "selection-verification");
        List<AutomationElement> selected = Guarded(target, () => SecpolInventory.ReadSelectedItems(target.Tree, deadline));
        if (selected.Count != 1
            || !string.Equals(SecpolInventory.StableIdentity(Guarded(target, () => SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline))), SecpolInventory.StableIdentity(path), StringComparison.Ordinal))
            throw Refuse("selection-verification", "tree-selection-changed", "The unique selected family path changed; the Properties action was stopped.");
    }

    // The whole list was read once to prove the row unique; this element-level recheck is what runs between that proof and the action.
    private static void VerifyRowStillSelected(Target target, RowTarget row, string rowCaption, DateTime deadline)
    {
        Guarded(target, () =>
        {
            SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "exact row selection state recheck");
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties row selection recheck");
            if (!row.Row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject)
                || !((SelectionItemPattern)selectionObject).Current.IsSelected)
                throw Refuse("selection-verification", "row-selection-changed", "The exact selected row is no longer selected.");
            string name = ProbeUia.Clean(row.Row.Current.Name ?? string.Empty);
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties row selection recheck");
            if (!string.Equals(name, ProbeUia.Clean(rowCaption), StringComparison.Ordinal))
                throw Refuse("selection-verification", "row-selection-changed", "The exact selected row no longer carries the requested caption.");
            return true;
        });
    }

    private static WinInfo WaitForNewPropertiesDialog(Target target, HashSet<IntPtr> initialDialogHandles, string rowCaption, DateTime deadline)
    {
        DateTime waitUntil = DateTime.UtcNow + DialogOpenLimit;
        while (DateTime.UtcNow < waitUntil)
        {
            VerifyTarget(target, deadline, "new-properties-dialog-wait");
            List<WinInfo> newlyOpened = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd)
                .Where(dialog => !initialDialogHandles.Contains(dialog.Hwnd))
                .ToList();
            if (newlyOpened.Count > 1)
                throw Refuse("properties-dialog-identity", "multiple-new-dialogs", $"The row's default action opened {newlyOpened.Count} new dialogs; none were dismissed because the target is ambiguous.");
            if (newlyOpened.Count == 1)
            {
                SheetIdentity identity = ClassifySheet(target, newlyOpened[0], rowCaption);
                if (!identity.Verified)
                    throw Refuse("properties-dialog-identity", "new-dialog-not-verified-properties", $"The single new dialog was not a visible #32770 Properties sheet of the target owned by its frame or a hidden MMCDataWindow ({identity.Reason}); it was not interacted with.");
                return newlyOpened[0];
            }
            Thread.Sleep(TimeSpan.FromMilliseconds(50));
        }
        throw Refuse("properties-dialog-identity", "properties-dialog-not-observed", $"The verified row's default action did not produce one owned Properties dialog within {DialogOpenLimit.TotalSeconds:0} seconds.");
    }

    // The sheet is a top-level #32770 of the target process owned by its frame or by a hidden MMCDataWindow with no owner of its own.
    private static SheetIdentity ClassifySheet(Target target, WinInfo dialog, string rowCaption)
    {
        string dialogClass = ProbeWindows.ClassOf(dialog.Hwnd);
        string title = ProbeWindows.TitleOf(dialog.Hwnd);
        IntPtr owner = Win32Ext.GetWindow(dialog.Hwnd, Wm.GW_OWNER);
        string ownerClass = owner == IntPtr.Zero ? string.Empty : ProbeWindows.ClassOf(owner);
        bool startsWithRow = rowCaption.Length > 0 && title.StartsWith(rowCaption, StringComparison.Ordinal);

        Win32.GetWindowThreadProcessId(dialog.Hwnd, out uint dialogPid);
        Win32.GetWindowRect(dialog.Hwnd, out NativeRect rect);
        string reason = string.Empty;
        string relation = "none";
        if (!Win32Ext.IsWindow(dialog.Hwnd)) reason = "the window is gone";
        else if (dialogPid != (uint)target.Process.Id) reason = "it belongs to another process";
        else if (!string.Equals(dialogClass, "#32770", StringComparison.Ordinal)) reason = $"its class is '{dialogClass}'";
        else if (!Win32.IsWindowVisible(dialog.Hwnd) || rect.Width <= 0 || rect.Height <= 0) reason = "it is not visible or is empty";
        else if (!title.Contains("Properties", StringComparison.OrdinalIgnoreCase)) reason = "its title does not contain Properties";
        else if (owner == target.Window.Hwnd) relation = "main-frame";
        else if (owner != IntPtr.Zero && string.Equals(ownerClass, "MMCDataWindow", StringComparison.Ordinal))
        {
            Win32.GetWindowThreadProcessId(owner, out uint ownerPid);
            if (ownerPid != (uint)target.Process.Id) reason = "its MMCDataWindow owner belongs to another process";
            else if (Win32Ext.GetWindow(owner, Wm.GW_OWNER) != IntPtr.Zero) reason = "its MMCDataWindow owner has an owner of its own";
            else relation = "mmc-data-window";
        }
        else reason = owner == IntPtr.Zero ? "it has no owner" : $"its owner class is '{ownerClass}'";
        return new SheetIdentity(reason.Length == 0, dialogClass, title, ownerClass, owner, relation, startsWithRow, reason);
    }

    private static DialogSnapshot CapturePropertiesDialog(Target target, WinInfo dialog, string rowCaption, DateTime deadline)
    {
        SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "Properties sheet structure read");
        SheetIdentity identity = ClassifySheet(target, dialog, rowCaption);
        if (!identity.Verified)
            throw Refuse("properties-dialog-identity", "dialog-identity-changed", $"The owned Properties dialog changed before its control tree was read ({identity.Reason}).");
        AutomationElement root = AutomationElement.FromHandle(dialog.Hwnd);
        if (root.Current.ProcessId != target.Process.Id)
            throw Refuse("properties-dialog-identity", "dialog-uia-process-mismatch", "The Properties dialog UIA root belongs to another process.");

        var controls = new JsonArray();
        var selectedTabs = new JsonArray();
        var nativeTabObservations = new JsonArray();
        var nativeTabHandlesCaptured = new HashSet<IntPtr>();
        var selectionSets = new Dictionary<string, TabSelection>(StringComparer.Ordinal);
        var cancelButtons = new List<AutomationElement>();
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        pending.Enqueue((root, 0));
        bool truncated = false;
        int inspected = 0;
        int tabControlCount = 0;
        int tabItemCount = 0;
        int verifiedTabItemCount = 0;
        int selectedTabItemCount = 0;
        CacheRequest cache = NewDialogCache();

        while (pending.Count > 0)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties dialog control traversal");
            if (inspected >= MaxDialogElements)
            {
                truncated = true;
                break;
            }

            (AutomationElement element, int depth) = pending.Dequeue();
            inspected++;
            AutomationElement cached = element.GetUpdatedCache(cache);
            AutomationElement.AutomationElementInformation info = cached.Cached;
            ControlType type = info.ControlType;
            bool isPassword = info.IsPassword;
            if (type == ControlType.Tab) tabControlCount++;
            var descriptor = new JsonObject
            {
                ["type"] = type.ProgrammaticName,
                ["automationId"] = string.IsNullOrWhiteSpace(info.AutomationId) ? null : info.AutomationId,
                ["className"] = string.IsNullOrWhiteSpace(info.ClassName) ? null : info.ClassName,
                ["enabled"] = info.IsEnabled,
                ["offscreen"] = info.IsOffscreen,
                ["depth"] = depth,
                ["isPassword"] = isPassword,
                ["valueRead"] = false,
            };

            bool staticLabel = type == ControlType.Text || type == ControlType.Group || type == ControlType.Tab || type == ControlType.TabItem;
            string safeName = string.Empty;
            // Name is queried only for static labels and buttons. Dynamic controls and password controls
            // never have their Name or value queried.
            if (!isPassword && (staticLabel || type == ControlType.Button))
                safeName = ProbeUia.Clean(element.GetCurrentPropertyValue(AutomationElement.NameProperty) as string ?? string.Empty);
            if (staticLabel)
            {
                if (!info.IsOffscreen && !string.IsNullOrWhiteSpace(safeName)) descriptor["label"] = safeName;
            }
            else if (type == ControlType.Button && string.Equals(safeName, "Cancel", StringComparison.OrdinalIgnoreCase))
            {
                descriptor["label"] = "Cancel";
                cancelButtons.Add(element);
            }

            if (type == ControlType.TabItem)
            {
                tabItemCount++;
                TabSelection observation = ReadTabSelection(target, dialog.Hwnd, element, deadline);
                descriptor["selected"] = observation.Verified ? observation.Selected : null;
                descriptor["selectionVerified"] = observation.Verified;
                descriptor["selectionEvidence"] = observation.Source;
                if (observation.Verified) verifiedTabItemCount++;
                if (!string.IsNullOrWhiteSpace(observation.ContainerIdentity)
                    && observation.SelectionSetVerified)
                {
                    if (!selectionSets.TryGetValue(observation.ContainerIdentity, out TabSelection? previous)
                        || !previous.SelectionSetVerified
                        || previous.SelectedItemCount != observation.SelectedItemCount
                        || !previous.SelectedTabNames.SequenceEqual(observation.SelectedTabNames, StringComparer.Ordinal))
                        selectionSets[observation.ContainerIdentity] = observation;
                }
                if (observation.NativeEvidence is not null && nativeTabHandlesCaptured.Add(observation.NativeHandle))
                    nativeTabObservations.Add(observation.NativeEvidence.DeepClone());
            }
            if (isPassword) descriptor["childrenOmitted"] = "password-control";
            else if (type == ControlType.Edit || type == ControlType.ComboBox || type == ControlType.List
                || type == ControlType.DataGrid || type == ControlType.Table || type == ControlType.ListItem
                || type == ControlType.DataItem || type == ControlType.Document)
                descriptor["childrenOmitted"] = "dynamic-or-data-control-text-suppressed";
            else if (depth >= MaxDialogDepth)
            {
                List<AutomationElement> depthChildren = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
                if (depthChildren.Count > 0)
                {
                    truncated = true;
                    descriptor["childrenOmitted"] = "depth-limit";
                }
            }
            else
            {
                List<AutomationElement> children = ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition);
                int available = MaxDialogElements - inspected - pending.Count;
                if (children.Count > available)
                {
                    truncated = true;
                    children = children.Take(Math.Max(0, available)).ToList();
                }
                foreach (AutomationElement child in children) pending.Enqueue((child, depth + 1));
            }
            controls.Add(descriptor);
        }

        foreach (TabSelection selection in selectionSets.Values)
        {
            selectedTabItemCount += selection.SelectedItemCount;
            foreach (string name in selection.SelectedTabNames.Distinct(StringComparer.Ordinal))
                selectedTabs.Add(name);
        }
        bool tabSelectionComplete = tabControlCount == 0
            || selectionSets.Count == tabControlCount
                && selectionSets.Values.All(selection => selection.SelectionSetVerified
                    && selection.SelectedItemCount == 1
                    && selection.SelectedTabNames.Count == 1
                    && !string.IsNullOrWhiteSpace(selection.SelectedTabNames[0]));
        var evidence = new JsonObject
        {
            ["window"] = new JsonObject
            {
                ["class"] = identity.Class,
                ["title"] = identity.Title,
                ["titleStartsWithRowCaption"] = identity.TitleStartsWithRowCaption,
                ["ownerHwnd"] = "0x" + identity.Owner.ToString("X"),
                ["ownerClass"] = identity.OwnerClass,
                ["ownerRelation"] = identity.OwnerRelation,
                ["visible"] = true,
            },
            ["rowCaption"] = SecpolRedactor.RedactText(rowCaption),
            ["controlCount"] = controls.Count,
            ["controls"] = controls,
            ["selectedTabs"] = selectedTabs,
            ["tabControlsObserved"] = tabControlCount,
            ["tabItemsObserved"] = tabItemCount,
            ["tabItemsSelectionVerified"] = verifiedTabItemCount,
            ["selectedTabItemCount"] = selectedTabItemCount,
            ["tabSelectionComplete"] = tabSelectionComplete,
            ["nativeTabSelectionObservations"] = nativeTabObservations,
            ["truncated"] = truncated,
            ["valueCapture"] = "visible static labels and verified selected tab names only; dynamic control names and values, list rows, and password values were not queried",
            ["passwordValuesRead"] = false,
        };
        return new DialogSnapshot(evidence, cancelButtons, truncated, tabSelectionComplete);
    }

    private static CacheRequest NewDialogCache()
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.NativeWindowHandleProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        return cache;
    }

    private sealed record TabSelection(
        bool Selected,
        bool Verified,
        string Source,
        JsonObject? NativeEvidence,
        IntPtr NativeHandle,
        string ContainerIdentity,
        bool SelectionSetVerified,
        int SelectedItemCount,
        IReadOnlyList<string> SelectedTabNames);

    private static TabSelection ReadTabSelection(Target target, IntPtr dialogHwnd, AutomationElement tabItem, DateTime deadline)
    {
        bool? itemSelected = null;
        SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab item pattern lookup");
        if (tabItem.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? itemPattern))
        {
            itemSelected = ((SelectionItemPattern)itemPattern).Current.IsSelected;
            SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab item state read");
        }

        AutomationElement? parent = TreeWalker.ControlViewWalker.GetParent(tabItem);
        SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab parent lookup");
        bool isTab = false;
        if (parent is not null)
        {
            isTab = parent.Current.ControlType == ControlType.Tab;
            SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab parent type read");
        }
        string containerIdentity = RuntimeIdentity(isTab ? parent! : tabItem);
        NativeTabSelectionObservation? native = null;
        IntPtr nativeHandle = IntPtr.Zero;
        if (isTab)
        {
            // Record native state as independent integer evidence. The UIA provider's direct
            // TabItem order is not assumed to be the native TCM order without an explicit match.
            native = SecpolNativeTabControl.Observe(parent!, tabItem, dialogHwnd, target.Process.Id, deadline);
            nativeHandle = ReadNativeTabHandle(native);
        }
        string itemName = ProbeUia.Clean(ProbeUia.NameOf(tabItem));
        SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab item label read");
        if (itemSelected == true)
            return new(true, true, "TabItem.SelectionItemPattern.IsSelected", native?.Evidence, nativeHandle,
                containerIdentity, !string.IsNullOrWhiteSpace(itemName), 1,
                string.IsNullOrWhiteSpace(itemName) ? [] : [itemName]);

        if (isTab && parent!.TryGetCurrentPattern(SelectionPattern.Pattern, out object? selectionPattern))
        {
            AutomationElement[] selectedItems = ((SelectionPattern)selectionPattern).Current.GetSelection();
            SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab parent selection read");
            bool selectedItemsAreOwnedTabs = selectedItems.Length > 0 && selectedItems.All(selected =>
            {
                AutomationElement.AutomationElementInformation current = selected.Current;
                SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab item identity read");
                return current.ControlType == ControlType.TabItem && current.ProcessId == target.Process.Id;
            });
            if (selectedItemsAreOwnedTabs)
            {
                List<string> selectedNames = selectedItems
                    .Select(ProbeUia.NameOf)
                    .Select(ProbeUia.Clean)
                    .ToList();
                SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab safe label evidence");
                bool selectionSetVerified = selectedNames.All(name => !string.IsNullOrWhiteSpace(name));
                List<AutomationElement> directTabs = ProbeUia.OfType(parent, ControlType.TabItem, TreeScope.Children);
                SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab direct item mapping");
                var selectedIndexes = new List<int>();
                foreach (AutomationElement selected in selectedItems)
                {
                    int selectedIndex = MapSelectedTabItem(selected, directTabs, deadline);
                    if (selectedIndex < 0) break;
                    selectedIndexes.Add(selectedIndex);
                }
                int itemIndex = MapSelectedTabItem(tabItem, directTabs, deadline);
                if (selectionSetVerified && selectedIndexes.Count == selectedItems.Length && itemIndex >= 0)
                {
                    return new(selectedIndexes.Contains(itemIndex), true,
                        "Tab.SelectionPattern.GetSelection maps to one uniquely named direct TabItem",
                        native?.Evidence, nativeHandle, containerIdentity, true, selectedItems.Length, selectedNames);
                }
                if (selectionSetVerified)
                    return new(false, false,
                        "Tab.SelectionPattern.GetSelection identified selected tab label(s); direct TabItem identity mapping is ambiguous",
                        native?.Evidence, nativeHandle, containerIdentity, true, selectedItems.Length, selectedNames);
            }
        }

        if (isTab)
        {
            return new(false, false, "tab selection patterns and selected-tab label were unverified",
                native?.Evidence, nativeHandle, containerIdentity, false, 0, []);
        }

        return new(false, false, itemSelected is null
            ? "selection-pattern-unavailable-or-no-containing-tab"
            : "no-containing-tab", null, IntPtr.Zero, containerIdentity, false, 0, []);
    }

    private static string RuntimeIdentity(AutomationElement element)
    {
        try { return string.Join(",", element.GetRuntimeId()); }
        catch (InvalidOperationException) { return string.Empty; }
    }

    private static IntPtr ReadNativeTabHandle(NativeTabSelectionObservation native)
    {
        string? nativeHandleText = native.Evidence["hwnd"]?.GetValue<string>();
        if (nativeHandleText is { Length: > 2 } && nativeHandleText.StartsWith("0x", StringComparison.Ordinal)
            && ulong.TryParse(nativeHandleText.AsSpan(2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out ulong rawHandle))
            return new IntPtr(unchecked((long)rawHandle));
        return IntPtr.Zero;
    }

    private static int MapSelectedTabItem(AutomationElement selected, IReadOnlyList<AutomationElement> directTabs, DateTime deadline)
    {
        // A selected item can be mapped to one direct TabItem only when its static caption
        // uniquely identifies that item. Runtime IDs from separate provider projections do
        // not establish matching child order when captions are duplicated.
        string selectedName = ProbeUia.Clean(ProbeUia.NameOf(selected));
        SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab label read");
        if (!string.IsNullOrWhiteSpace(selectedName))
        {
            List<int> namedMatches = directTabs.Select((tab, index) => (tab, index))
                .Where(entry => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(entry.tab)), selectedName, StringComparison.Ordinal))
                .Select(entry => entry.index)
                .ToList();
            SecpolInventory.CheckDeadline(deadline, "Secpol selected-tab label mapping");
            if (namedMatches.Count == 1) return namedMatches[0];
        }
        return -1;
    }

    private static void CancelVerifiedPropertiesDialog(Target target, WinInfo dialog, string rowCaption, DateTime deadline)
    {
        if (!ClassifySheet(target, dialog, rowCaption).Verified)
            throw Refuse("properties-dialog-cancel", "cancel-target-not-verified", "Only a newly opened owned Properties sheet may receive Cancel.");
        SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "Properties sheet Cancel lookup");
        InvokePattern cancelInvoke = Guarded(target, () =>
        {
            AutomationElement root = AutomationElement.FromHandle(dialog.Hwnd);
            var cancelButtons = FindCancelButtons(root, deadline);
            if (cancelButtons.Count != 1)
                throw Refuse("properties-dialog-cancel", "cancel-button-not-unique", $"Expected one exact Cancel button in the verified Properties dialog, found {cancelButtons.Count}.");
            AutomationElement cancel = cancelButtons[0];
            if (cancel.Current.ProcessId != target.Process.Id || !cancel.Current.IsEnabled
                || !cancel.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokeObject))
                throw Refuse("properties-dialog-cancel", "cancel-button-not-invokable", "The exact Cancel control was disabled, foreign, or lacked InvokePattern; no other dismissal route was attempted.");
            return (InvokePattern)invokeObject;
        });
        VerifyTarget(target, deadline, "before-properties-cancel");
        SecpolOperationLog.Begin(SecpolReadFamily.ControlText, "Properties sheet Cancel Invoke");
        Guarded(target, () =>
        {
            cancelInvoke.Invoke();
            return true;
        });
    }

    private static List<AutomationElement> FindCancelButtons(AutomationElement dialog, DateTime deadline)
    {
        var buttons = new List<AutomationElement>();
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        pending.Enqueue((dialog, 0));
        int inspected = 0;
        while (pending.Count > 0)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties Cancel lookup");
            if (inspected++ >= MaxDialogElements) throw Refuse("properties-dialog-cancel", "cancel-search-limit", "Cancel button search exceeded the dialog element bound.");
            (AutomationElement element, int depth) = pending.Dequeue();
            ControlType type = element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty) as ControlType
                ?? ControlType.Custom;
            bool isPassword = element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty) is bool password && password;
            if (isPassword) continue;
            if (type == ControlType.Button
                && string.Equals(ProbeUia.Clean(element.GetCurrentPropertyValue(AutomationElement.NameProperty) as string ?? string.Empty), "Cancel", StringComparison.OrdinalIgnoreCase))
                buttons.Add(element);
            if (depth >= MaxDialogDepth || type == ControlType.Edit || type == ControlType.ComboBox
                || type == ControlType.List || type == ControlType.DataGrid || type == ControlType.Table
                || type == ControlType.Document)
                continue;
            foreach (AutomationElement child in ProbeUia.Find(element, TreeScope.Children, Condition.TrueCondition))
                pending.Enqueue((child, depth + 1));
        }
        return buttons;
    }

    private static bool WaitClosed(IntPtr hwnd, DateTime operationDeadline)
    {
        DateTime waitUntil = DateTime.UtcNow + DialogCloseLimit;
        while (DateTime.UtcNow < waitUntil && DateTime.UtcNow < operationDeadline)
        {
            if (!Win32Ext.IsWindow(hwnd) || !Win32.IsWindowVisible(hwnd)) return true;
            Thread.Sleep(TimeSpan.FromMilliseconds(50));
        }
        return !Win32Ext.IsWindow(hwnd) || !Win32.IsWindowVisible(hwnd);
    }

    private static JsonObject NewDialogCachePlaceholder() => new();

    private static void Require(bool condition, string stage, string reason, string detail)
    {
        if (!condition) throw Refuse(stage, reason, detail);
    }

    private static PropertiesRefusal Refuse(string stage, string reason, string detail) =>
        new(stage, $"{reason}: {detail}");

    internal const string MechanicsFamily = "mechanics-check";
    private static readonly string ConsoleProcessName = Path.GetFileNameWithoutExtension(SecpolBuildIdentity.ConsoleImageName);
    private static readonly TimeSpan RouteCheckLimit = TimeSpan.FromMinutes(3);
    internal static readonly SheetScope MechanicsScope = new("classic-mmc-mechanics", IsValidMechanicsRequest, (_, path) => path.Count > 0);

    internal static bool IsValidMechanicsRequest(string family, string rowCaption) =>
        family == MechanicsFamily
        && !string.IsNullOrWhiteSpace(rowCaption)
        && rowCaption.Trim().Length <= 256
        && rowCaption.IndexOfAny(['\r', '\n', '\0']) < 0;

    internal static int CaptureRouteCheck(RepoPaths repo)
    {
        JsonObject consoleBuild = SecpolBuildIdentity.ConsoleBuild();
        JsonObject oracleBuild = SecpolBuildIdentity.OracleBuild();
        var log = new SecpolOperationLog();
        using IDisposable logScope = log.Install();
        JsonObject result = NewRouteCheckResult(fixture: false, consoleBuild, oracleBuild);
        SecpolTargetLoss? loss = null;
        bool captured = false;
        if (SessionGuards.IsElevated())
        {
            AddFailure(result, "integrity", "elevated-run-refused", "The route check runs only from a standard-integrity shell against a standard-integrity console; nothing was started or elevated.");
        }
        else
        {
            DateTime deadline = DateTime.UtcNow + RouteCheckLimit;
            try
            {
                SecpolOperationLog.SetNode("(Services console discovery)");
                SecpolOperationLog.Begin(SecpolReadFamily.Tree, "Services console discovery and identity check");
                var skipped = new JsonArray();
                List<SecpolCapture.Candidate> candidates = FindStandardServicesConsoles(deadline, skipped);
                result["discovery"] = new JsonObject { ["servicesConsolesFound"] = candidates.Count, ["otherMmcProcessesIgnored"] = skipped };
                if (candidates.Count != 1)
                {
                    foreach (SecpolCapture.Candidate candidate in candidates) candidate.Process.Dispose();
                    AddFailure(result, "target-discovery", "ambiguous-or-missing-services-console", $"Expected exactly one already-open standard-integrity classic Services console (system mmc.exe, window class MMCMainFrame, services.msc), found {candidates.Count}; no process was started, closed or elevated.");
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
                            Target target = OpenLiveTarget(candidate, guard, deadline, VerifyServicesConsole, "Services route check", consoleBuild, oracleBuild);
                            result["console"] = new JsonObject
                            {
                                ["pid"] = candidate.Process.Id,
                                ["windowClass"] = candidate.Window.Class,
                                ["windowTitle"] = candidate.Window.Title,
                                ["integrity"] = ProcessIntegrity(candidate.Process.Id),
                                ["imageIsSystemMmc"] = true,
                                ["commandLineNamesServicesMsc"] = true,
                                ["processControl"] = "none; the console was already open and is left open",
                            };
                            RouteCheckWithTarget(target, deadline, result);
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
                AddFailure(result, "route-check", error.GetType().Name, SecpolRedactor.RedactText(error.Message));
            }
        }

        WriteArtifact(repo.Root, "route-check", result);
        string artifact = result["artifact"]?.GetValue<string>() ?? string.Empty;
        Console.WriteLine(loss is not null
            ? LossLine("route-check", loss, artifact)
            : $"secpol route-check: {(captured ? "captured" : "partial")}; wrote {artifact}");
        return captured ? 0 : 1;
    }

    private static JsonObject NewRouteCheckResult(bool fixture, JsonObject? consoleBuild, JsonObject? oracleBuild) => new()
    {
        ["schemaVersion"] = 1,
        ["tool"] = fixture ? "secpol-route-check-fixture-e2e" : "secpol-route-check",
        ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["evidenceKind"] = "classic MMC mechanics evidence (open a row's Properties sheet through its default action, read it, Cancel, restore); not policy evidence",
        ["fixture"] = fixture ? "synthetic WinForms MMC-like frame; not classic MMC evidence" : null,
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
            ["serviceChanged"] = false,
            ["okInvoked"] = false,
            ["applyInvoked"] = false,
            ["editingActionsInvoked"] = false,
            ["keyboardOrMouseInputSent"] = false,
            ["securityStateChanged"] = false,
        },
        ["checks"] = new JsonArray(),
        ["failures"] = new JsonArray(),
        ["result"] = "partial",
    };

    internal static JsonObject RouteCheckFixture(Target target)
    {
        JsonObject result = NewRouteCheckResult(fixture: true, target.ConsoleBuild, target.OracleBuild);
        RouteCheckWithTarget(target, DateTime.UtcNow + RouteCheckLimit, result);
        return result;
    }

    private static bool IsOriginalRowSelected(BatchListSnapshot snapshot, BatchRow original) =>
        snapshot.SelectedRows.Count == 1
        && snapshot.SelectedRows[0].Index == original.Index
        && string.Equals(snapshot.SelectedRows[0].ListClass, original.ListClass, StringComparison.Ordinal)
        && string.Equals(snapshot.SelectedRows[0].Caption, original.Caption, StringComparison.Ordinal);

    // Runs the single-sheet observation for the first visible row and for the last row of the one visible result list.
    internal static void RouteCheckWithTarget(Target target, DateTime deadline, JsonObject result)
    {
        var checks = (JsonArray)result["checks"]!;
        SecpolTargetLoss? lost = null;
        BatchRow? originalRow = null;
        string? originalListClass = null;
        string stablePath = string.Empty;
        bool originalKnown = false;
        bool selectionRestored = false;
        bool deselectedByRestoration = false;
        bool allCaptured = true;
        int rowsPlanned = 0;

        void Fail(string stage, Exception error)
        {
            if (error is SecpolTargetLostException lostError) lost ??= lostError.Loss;
            else if (target.Guard?.Assess(error) is { } assessed) lost ??= assessed;
            else AddFailure(result, stage, error is PropertiesRefusal refusal ? refusal.Stage : error.GetType().Name, error.Message);
        }

        try
        {
            VerifyTarget(target, deadline, "route-check-initial-target-verification");
            SecpolOperationLog.SetNode("(route check original selection)");
            List<AutomationElement> selectedTreeItems = Guarded(target, () => SecpolInventory.ReadSelectedItems(target.Tree, deadline));
            if (selectedTreeItems.Count != 1)
                throw Refuse("route-check-tree", "tree-selection-not-unique", $"Expected one selected tree item, observed {selectedTreeItems.Count}; no tree navigation was performed.");
            List<SecpolInventory.PathPart> path = Guarded(target, () => SecpolInventory.ReadPathParts(target.Tree, selectedTreeItems[0], deadline));
            stablePath = SecpolInventory.StableIdentity(path);
            BatchListSnapshot? list = TryReadBatchRows(target, stablePath, deadline, out string listFailure);
            if (list is null || list.Truncated || list.NativeCount.Applicable && (!list.NativeCount.CountVerified || list.NativeCount.CountMismatch == true))
                throw Refuse("route-check-list", "visible-result-list-unavailable", $"The visible result list was not complete and verified: {listFailure}; native={list?.NativeCount.Evidence.ToJsonString() ?? "unavailable"}.");
            if (list.SelectedRows.Count > 1)
                throw Refuse("route-check-list", "row-selection-not-unique", $"The visible list reported {list.SelectedRows.Count} selected rows; no row action was attempted.");
            originalRow = list.SelectedRows.Count == 1 ? list.SelectedRows[0] : null;
            originalListClass = list.ListClass;
            originalKnown = true;
            result["initialState"] = new JsonObject
            {
                ["treePath"] = new JsonArray(path.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
                ["treeStableIdentity"] = stablePath,
                ["listClass"] = list.ListClass,
                ["uiaRowCount"] = list.RowCount,
                ["nativeRowCountObservation"] = list.NativeCount.Evidence.DeepClone(),
                ["rowSelection"] = originalRow is null ? "none" : "one",
            };

            List<BatchRow> named = list.Rows.Where(row => IsValidMechanicsRequest(MechanicsFamily, row.Caption)).ToList();
            if (named.Count == 0)
                throw Refuse("route-check-rows", "no-nonempty-rows", "The visible result list has no row with a nonempty caption.");
            BatchRow? firstVisible = Guarded(target, () =>
            {
                SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row IsOffscreen read");
                return named.FirstOrDefault(row => !row.Element.Current.IsOffscreen);
            });
            if (firstVisible is null)
                throw Refuse("route-check-rows", "no-visible-row", "No row of the visible result list is on screen.");
            BatchRow lastRow = named[^1];
            var picks = new List<(string Role, BatchRow Row)> { ("first-visible", firstVisible) };
            if (lastRow.Index != firstVisible.Index) picks.Add(("last", lastRow));
            rowsPlanned = picks.Count;

            foreach ((string role, BatchRow row) in picks)
            {
                if (list.Rows.Count(other => string.Equals(other.Caption, row.Caption, StringComparison.Ordinal)) != 1)
                {
                    checks.Add(new JsonObject { ["role"] = role, ["rowCaption"] = row.Caption, ["rowIndex"] = row.Index, ["status"] = "unsupported", ["reason"] = "duplicate-row-caption-cannot-route-exact-row" });
                    allCaptured = false;
                    continue;
                }
                SecpolOperationLog.SetNode($"{MechanicsFamily} row '{row.Caption}'");
                bool offscreen = Guarded(target, () =>
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row IsOffscreen read");
                    return row.Element.Current.IsOffscreen;
                });
                VerifyTarget(target, deadline, "route-check-before-row-selection");
                Guarded(target, () =>
                {
                    SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, "row SelectionItemPattern Select");
                    if (row.Element.Current.ProcessId != target.Process.Id
                        || !row.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectionObject))
                        throw Refuse("route-check-row-selection", "row-selection-pattern-unavailable-or-foreign", "The exact observed row was foreign or did not expose SelectionItemPattern.");
                    ((SelectionItemPattern)selectionObject).Select();
                    return true;
                });
                JsonObject sheet = CaptureWithTarget(target, MechanicsFamily, row.Caption, deadline, MechanicsScope, new RowExpectation(row.Index, row.ListClass));
                sheet.Remove("consoleBuild");
                sheet.Remove("oracleBuild");
                checks.Add(new JsonObject
                {
                    ["role"] = role,
                    ["rowCaption"] = row.Caption,
                    ["rowIndex"] = row.Index,
                    ["offscreenWhenSelected"] = offscreen,
                    ["result"] = sheet["result"]?.GetValue<string>(),
                    ["sheet"] = sheet,
                });
                if (sheet["targetLoss"] is not null)
                {
                    lost ??= target.Guard?.Loss;
                    break;
                }
                if (sheet["result"]?.GetValue<string>() != "captured") allCaptured = false;
                if (sheet["restoration"]?["restored"]?.GetValue<bool>() != true) break;
            }
        }
        catch (Exception error)
        {
            Fail("route-check", error);
        }
        finally
        {
            lost ??= target.Guard?.Loss;
            if (lost is null && originalKnown)
            {
                try
                {
                    SecpolOperationLog.SetNode("(route check restoration)");
                    if (originalListClass is null)
                        throw Refuse("route-check-restoration", "original-list-class-unavailable", "The original result list class was never observed, so restoration could not be verified.");
                    BatchListSnapshot? after = TryReadCompleteRestorationRows(target, stablePath, originalListClass, deadline, out string afterFailure)
                        ?? throw Refuse("route-check-restoration", "result-list-snapshot-unavailable-or-incomplete", afterFailure);
                    BatchRow? original = originalRow;
                    bool hadRow = original is not null;
                    bool alreadyOriginal = !hadRow
                        ? after.SelectedRows.Count == 0
                        : IsOriginalRowSelected(after, original!);
                    if (!alreadyOriginal)
                    {
                        BatchRow? restoreTarget;
                        if (!hadRow)
                        {
                            restoreTarget = after.SelectedRows.FirstOrDefault();
                        }
                        else
                        {
                            BatchRow expected = original!;
                            restoreTarget = after.Rows.FirstOrDefault(row => row.Index == expected.Index
                                && string.Equals(row.ListClass, expected.ListClass, StringComparison.Ordinal)
                                && string.Equals(row.Caption, expected.Caption, StringComparison.Ordinal));
                        }
                        if (restoreTarget is null)
                            throw Refuse("route-check-restoration", "original-row-not-found", "The exact original row identity did not reappear in the restored visible result list.");
                        bool deselected = false;
                        Guarded(target, () =>
                        {
                            SecpolOperationLog.Begin(SecpolReadFamily.ListHeadersRows, hadRow ? "row SelectionItemPattern Select" : "row SelectionItemPattern.RemoveFromSelection");
                            if (!restoreTarget.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? pattern))
                                throw Refuse("route-check-restoration", "row-selection-pattern-unavailable", "The row to be reselected or deselected did not expose SelectionItemPattern; no row action was invoked.");
                            if (hadRow) ((SelectionItemPattern)pattern).Select();
                            else
                            {
                                ((SelectionItemPattern)pattern).RemoveFromSelection();
                                deselected = true;
                            }
                            return true;
                        });
                        if (!hadRow) deselectedByRestoration = deselected;
                        after = TryReadCompleteRestorationRows(target, stablePath, originalListClass, deadline, out afterFailure)
                            ?? throw Refuse("route-check-restoration", "result-list-snapshot-unavailable-or-incomplete", afterFailure);
                    }
                    selectionRestored = !hadRow
                        ? after.SelectedRows.Count == 0
                        : IsOriginalRowSelected(after, original!);
                    if (!selectionRestored)
                        AddFailure(result, "route-check-restoration", "row-selection-not-restored", "The original row selection identity (list class, index and exact caption) could not be restored and verified.");
                }
                catch (Exception error)
                {
                    Fail("route-check-restoration", error);
                }
            }
        }

        result["restoration"] = lost is not null
            ? new JsonObject { ["attempted"] = false, ["restored"] = false, ["impossible"] = true, ["rowSelectionRestored"] = false }
            : new JsonObject
            {
                ["attempted"] = originalKnown,
                ["restored"] = selectionRestored,
                ["rowSelectionAtStart"] = originalRow is null ? "none" : "one",
                ["rowSelectionRestored"] = selectionRestored,
                ["rowDeselectedByRestoration"] = deselectedByRestoration,
            };
        if (lost is not null)
        {
            ApplyLoss(result, lost);
            return;
        }

        result["result"] = rowsPlanned > 0 && checks.Count == rowsPlanned && allCaptured && selectionRestored && result["failures"] is JsonArray { Count: 0 }
            ? "captured"
            : "partial";
    }

    private static List<SecpolCapture.Candidate> FindStandardServicesConsoles(DateTime deadline, JsonArray ignored)
    {
        var candidates = new List<SecpolCapture.Candidate>();
        string expectedImage = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, SecpolBuildIdentity.ConsoleImageName));
        void Ignore(int pid, string reason) => ignored.Add(new JsonObject { ["pid"] = pid, ["reason"] = reason });
        try
        {
            foreach (Process process in Process.GetProcessesByName(ConsoleProcessName))
            {
                bool retained = false;
                try
                {
                    SecpolInventory.CheckDeadline(deadline, "Services console discovery");
                    string image;
                    try
                    {
                        image = process.MainModule?.FileName ?? string.Empty;
                    }
                    catch (Win32Exception error)
                    {
                        Ignore(process.Id, $"image path unreadable from this standard shell, so it is not a readable standard-integrity console (win32 error {error.NativeErrorCode})");
                        continue;
                    }
                    if (!string.Equals(Path.GetFullPath(image), expectedImage, StringComparison.OrdinalIgnoreCase))
                    {
                        Ignore(process.Id, "image is not the system mmc.exe");
                        continue;
                    }
                    string integrity = ProcessIntegrity(process.Id);
                    if (integrity != "medium")
                    {
                        Ignore(process.Id, $"console integrity is '{integrity}', not standard");
                        continue;
                    }
                    if (!IsServicesConsoleCommandLine(ProcessCommandLine(process.Id)))
                    {
                        Ignore(process.Id, "command line did not have exactly one exact services.msc console argument");
                        continue;
                    }
                    foreach (WinInfo window in ProbeWindows.TopLevel(process.Id)
                                 .Where(item => item.Class == "MMCMainFrame" && item.Visible && item.Owner == IntPtr.Zero
                                     && item.Rect.Width > 100 && item.Rect.Height > 100))
                    {
                        Win32.GetWindowThreadProcessId(window.Hwnd, out uint windowPid);
                        if (windowPid != (uint)process.Id) continue;
                        candidates.Add(new SecpolCapture.Candidate(process, window));
                        retained = true;
                    }
                }
                finally
                {
                    if (!retained) process.Dispose();
                }
            }
        }
        catch
        {
            foreach (SecpolCapture.Candidate candidate in candidates) candidate.Process.Dispose();
            throw;
        }
        return candidates;
    }

    private static void VerifyServicesConsole(Process process, WinInfo window, Action? checkDeadline)
    {
        if (process.HasExited || !process.ProcessName.Equals(ConsoleProcessName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("refused: the observed MMC process exited or changed identity");
        string expectedImage = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, SecpolBuildIdentity.ConsoleImageName));
        if (!string.Equals(Path.GetFullPath(process.MainModule?.FileName ?? string.Empty), expectedImage, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("refused: the observed process is not the system mmc.exe image");
        Win32.GetWindowThreadProcessId(window.Hwnd, out uint windowPid);
        if (windowPid != (uint)process.Id)
            throw new InvalidOperationException($"refused: the candidate window belongs to pid {windowPid}, not its observed mmc.exe pid {process.Id}");
        if (!Win32.IsWindowVisible(window.Hwnd)
            || !string.Equals(ProbeWindows.ClassOf(window.Hwnd), "MMCMainFrame", StringComparison.Ordinal)
            || Win32Ext.GetWindow(window.Hwnd, Wm.GW_OWNER) != IntPtr.Zero)
            throw new InvalidOperationException("refused: the Services console window identity changed during observation");
        checkDeadline?.Invoke();
        if (!IsServicesConsoleCommandLine(ProcessCommandLine(process.Id)))
            throw new InvalidOperationException("refused: the console command line did not have exactly one exact services.msc console argument");
        if (ProcessIntegrity(process.Id) != "medium")
            throw new InvalidOperationException("refused: the console is not standard integrity");
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevel = 25;
    private const int ProcessCommandLineInformation = 60;
    private const int MaxServicesCommandLineLength = 32768;
    private const int MaxServicesCommandArguments = 16;

    private static string ProcessIntegrity(int processId)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process == IntPtr.Zero) return $"unknown: OpenProcess failed with win32 error {Marshal.GetLastWin32Error()}";
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out IntPtr token))
                return $"unknown: OpenProcessToken failed with win32 error {Marshal.GetLastWin32Error()}";
            try
            {
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out int needed);
                if (needed <= 0) return "unknown: the token integrity size was not reported";
                IntPtr buffer = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, needed, out _))
                        return $"unknown: GetTokenInformation failed with win32 error {Marshal.GetLastWin32Error()}";
                    IntPtr sid = Marshal.ReadIntPtr(buffer);
                    byte subAuthorities = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    uint rid = (uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(subAuthorities - 1)));
                    return rid < 0x2000 ? "low" : rid < 0x3000 ? "medium" : rid < 0x4000 ? "high" : "system";
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    // One exact console argument is required: services.msc or its absolute System32 path; other arguments must be switches.
    internal static bool IsServicesConsoleCommandLine(string? commandLine) =>
        TryMatchServicesConsoleCommandLine(commandLine, out _);

    private static bool TryMatchServicesConsoleCommandLine(string? commandLine, out string failure)
    {
        failure = string.Empty;
        if (string.IsNullOrWhiteSpace(commandLine) || commandLine.Length > MaxServicesCommandLineLength
            || commandLine.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            failure = "console-command-line-empty-or-unreadable";
            return false;
        }
        if (!HasBalancedWindowsQuotes(commandLine))
        {
            failure = "console-command-line-quotes-malformed";
            return false;
        }
        IntPtr argv = CommandLineToArgvW(commandLine, out int count);
        if (argv == IntPtr.Zero || count < 2 || count > MaxServicesCommandArguments)
        {
            if (argv != IntPtr.Zero) LocalFree(argv);
            failure = "console-command-line-arguments-unreadable-or-unbounded";
            return false;
        }
        string[] arguments = new string[count];
        try
        {
            for (int index = 0; index < count; index++)
            {
                IntPtr text = Marshal.ReadIntPtr(argv, index * IntPtr.Size);
                arguments[index] = text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text) ?? string.Empty;
            }
        }
        finally
        {
            LocalFree(argv);
        }

        var consoleArguments = new List<string>();
        for (int index = 1; index < arguments.Length; index++)
        {
            string argument = arguments[index];
            if (argument.Length == 0)
            {
                failure = "console-command-line-empty-argument";
                return false;
            }
            if (LooksLikeConsolePathArgument(argument))
            {
                consoleArguments.Add(argument);
                continue;
            }
            if (!IsAllowedServicesConsoleSwitch(argument))
            {
                failure = "console-command-line-unrelated-argument";
                return false;
            }
        }
        if (consoleArguments.Count != 1)
        {
            failure = consoleArguments.Count == 0
                ? "console-command-line-has-no-services-msc-argument"
                : "console-command-line-has-more-than-one-console-path";
            return false;
        }
        if (!IsExactServicesConsolePath(consoleArguments[0]))
        {
            failure = "console-command-line-names-another-console";
            return false;
        }
        return true;
    }

    private static bool IsAllowedServicesConsoleSwitch(string argument) =>
        argument.Equals("/s", StringComparison.OrdinalIgnoreCase)
        || argument.Equals("/a", StringComparison.OrdinalIgnoreCase)
        || argument.Equals("/64", StringComparison.OrdinalIgnoreCase)
        || argument.Equals("/32", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeConsolePathArgument(string argument) =>
        argument.EndsWith(".msc", StringComparison.OrdinalIgnoreCase)
        || argument.Contains('\\', StringComparison.Ordinal)
        || argument.Contains(':', StringComparison.Ordinal)
        || argument.StartsWith(".", StringComparison.Ordinal);

    private static bool IsExactServicesConsolePath(string argument)
    {
        if (string.Equals(argument, "services.msc", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Path.IsPathFullyQualified(argument)) return false;
        try
        {
            string expected = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "services.msc"));
            return string.Equals(Path.GetFullPath(argument), expected, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool HasBalancedWindowsQuotes(string commandLine)
    {
        bool quoted = false;
        for (int index = 0; index < commandLine.Length; index++)
        {
            if (commandLine[index] == '\\')
            {
                index++;
                continue;
            }
            if (commandLine[index] == '"') quoted = !quoted;
        }
        return !quoted;
    }

    // The command line is language neutral, unlike the console title; it is read as a bare flag and never written to an artifact.
    private static string? ProcessCommandLine(int processId)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out int needed);
            if (needed <= 0) return null;
            IntPtr buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, needed, out _) != 0) return null;
                int length = Marshal.ReadInt16(buffer);
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return length == 0 || text == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(text, length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information, int length, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static int NativeOwnerPid(IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        return unchecked((int)pid);
    }
}
