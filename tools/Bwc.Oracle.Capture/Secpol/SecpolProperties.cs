using System.Diagnostics;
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

    internal sealed record Target(
        Process Process,
        WinInfo Window,
        AutomationElement MainWindow,
        AutomationElement Tree,
        AutomationElement ViewRoot,
        bool IsFixture,
        Func<string?> VerifyIdentity);

    private sealed record FocusSnapshot(AutomationElement Element, int ProcessId, int NativeWindowHandle, string ControlType, string AutomationId);
    private sealed record TreeSnapshot(string StableIdentity, string PathLabel, List<string> ExpansionStates);
    private sealed record RowTarget(AutomationElement List, AutomationElement Row, string ListClass, int RowIndex, int HeaderCount, int RowCount, NativeListViewObservation NativeCount);
    private sealed record MinimalRows(int HeaderCount, int RowCount, List<AutomationElement> Rows, List<AutomationElement> SelectedRows, bool Truncated);
    private sealed record DialogSnapshot(JsonObject Evidence, List<AutomationElement> CancelButtons, bool Truncated, bool TabSelectionComplete);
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
        JsonObject result = NewResult(family, rowCaption, fixture: false);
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
                        SecpolCapture.VerifyTargetForInventory(candidate.Process, candidate.Window,
                            () => SecpolInventory.CheckDeadline(deadline, "Secpol Properties target identity"));
                        AutomationElement main = AutomationElement.FromHandle(candidate.Window.Hwnd);
                        SecpolInventory.ConsoleView console = SecpolInventory.FindConsoleView(main, deadline);
                        var target = new Target(candidate.Process, candidate.Window, main, console.Tree, console.EmbeddedView, false, () =>
                        {
                            try
                            {
                                SecpolCapture.VerifyTargetForInventory(candidate.Process, candidate.Window,
                                    () => SecpolInventory.CheckDeadline(deadline, "Secpol Properties identity recheck"));
                                return null;
                            }
                            catch (Exception error)
                            {
                                return error.GetType().Name + ": " + error.Message;
                            }
                        });
                        result = CaptureWithTarget(target, family, rowCaption, deadline);
                        captured = result["result"]?.GetValue<string>() == "captured";
                        if (target.VerifyIdentity() is string identityFailure)
                        {
                            AddFailure(result, "final-target-verification", "target-changed", identityFailure);
                            result["result"] = "partial";
                            captured = false;
                        }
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
        Console.WriteLine($"secpol properties: {(captured ? "captured" : "partial")}; wrote {result["artifact"]?.GetValue<string>()}");
        return captured ? 0 : 1;
    }

    internal static JsonObject CaptureFixture(Target target, string family, string rowCaption) =>
        CaptureWithTarget(target, family, rowCaption, DateTime.UtcNow + OperationLimit);

    private static JsonObject CaptureWithTarget(Target target, string family, string rowCaption, DateTime deadline)
    {
        JsonObject result = NewResult(family, rowCaption, target.IsFixture);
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
        AutomationElement? actionMenu = null;
        bool actionMenuExpandedByRun = false;
        bool propertiesCommandInvoked = false;
        bool propertyDialogVerified = false;
        bool propertyDialogClosed = false;
        bool focusRestored = false;
        bool treeSelectionRestored = false;
        bool treeExpansionUnchanged = false;
        bool rowSelectionRestored = false;
        bool actionMenuRestored = false;
        bool noUnexpectedDialog = false;
        bool cancelButtonInvoked = false;
        WinInfo? newPropertiesDialog = null;
        HashSet<IntPtr> originalDialogHandles = [];
        JsonObject? dialogEvidence = null;

        try
        {
            Require(IsValidRequest(family, rowCaption), "request-validation", "unsupported-family-or-invalid-row", "The family or exact row caption is invalid.");
            VerifyTarget(target, deadline, "initial-target-verification");
            Pass("target-identity", "One system MMC instance/window (or explicitly tagged synthetic fixture) is bound to this observation.", new JsonObject
            {
                ["pid"] = target.Process.Id,
                ["imagePath"] = target.IsFixture ? null : target.Process.MainModule?.FileName,
                ["windowClass"] = target.Window.Class,
                ["windowTitle"] = target.Window.Title,
                ["windowOwnerPid"] = NativeOwnerPid(target.Window.Hwnd),
            });

            if (target.Process.HasExited) throw Refuse("target-process", "target-exited", "The verified target process exited.");
            if (DriverNative.GetForegroundWindow() != target.Window.Hwnd)
                throw Refuse("foreground", "target-not-foreground", "Focus the already-open local Security Policy MMC before running the Properties observation.");

            List<WinInfo> initialDialogs = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd);
            List<WinInfo> initialMenus = ProbeWindows.PopupMenus(target.Process.Id);
            if (initialDialogs.Count != 0)
                throw Refuse("preexisting-dialogs", "preexisting-dialog-refused", $"Found {initialDialogs.Count} preexisting MMC dialog(s); none were inspected or dismissed.");
            if (initialMenus.Count != 0)
                throw Refuse("preexisting-menus", "preexisting-menu-refused", $"Found {initialMenus.Count} preexisting MMC popup menu(s); none were inspected or dismissed.");
            originalDialogHandles = initialDialogs.Select(dialog => dialog.Hwnd).ToHashSet();
            Pass("preexisting-dialog-check", "No preexisting MMC dialogs or popup menus were present.", new JsonObject { ["dialogCount"] = 0, ["popupMenuCount"] = 0 });

            HashSet<IntPtr> childWindows = ProbeWindows.Children(target.Window.Hwnd)
                .Where(child => child.Visible)
                .Select(child => child.Hwnd)
                .ToHashSet();
            originalFocus = CaptureFocus(target, childWindows, deadline);
            Pass("original-focus-snapshot", "Captured the focused target-owned control before any observation action.", new JsonObject
            {
                ["processId"] = originalFocus.ProcessId,
                ["nativeWindowHandle"] = "0x" + originalFocus.NativeWindowHandle.ToString("X"),
                ["controlType"] = originalFocus.ControlType,
                ["automationId"] = originalFocus.AutomationId,
            });

            List<AutomationElement> selectedTreeItems = SecpolInventory.ReadSelectedItems(target.Tree, deadline);
            if (selectedTreeItems.Count != 1)
                throw Refuse("selected-tree-path", "tree-selection-not-unique", $"Expected one selected tree item, observed {selectedTreeItems.Count}; no tree navigation was performed.");
            List<SecpolInventory.PathPart> path = SecpolInventory.ReadPathParts(target.Tree, selectedTreeItems[0], deadline);
            if (!MatchesFamilyPath(family, path.Select(part => part.Name).ToArray()))
                throw Refuse("family-scope", "selected-path-outside-family", $"The selected tree path does not match the approved '{family}' family path; no tree navigation was performed.");
            string stableIdentity = SecpolInventory.StableIdentity(path);
            originalTree = CaptureTreeSnapshot(target.Tree, path, deadline);
            Pass("selected-family-path", "Unique selected tree path matched the fixed family scope.", new JsonObject
            {
                ["family"] = family,
                ["path"] = new JsonArray(path.Select(part => (JsonNode?)JsonValue.Create(part.Name)).ToArray()),
                ["stableIdentity"] = stableIdentity,
                ["expansionStates"] = new JsonArray(originalTree.ExpansionStates.Select(state => (JsonNode?)JsonValue.Create(state)).ToArray()),
            });

            originalRow = FindSelectedRow(target, rowCaption, deadline);
            Pass("named-row-identity", "One visible family-list row exactly matched the requested caption, and the row was already the unique selected row.", new JsonObject
            {
                ["rowCaption"] = rowCaption,
                ["rowIndex"] = originalRow.RowIndex,
                ["listClass"] = originalRow.ListClass,
                ["headerCount"] = originalRow.HeaderCount,
                ["accessibleRowCount"] = originalRow.RowCount,
                ["nativeRowCountObservation"] = originalRow.NativeCount.Evidence.DeepClone(),
            });

            actionMenu = FindActionMenu(target, deadline);
            if (!actionMenu.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? actionExpandObject))
                throw Refuse("action-menu", "action-menu-expand-unavailable", "The Action menu does not expose an ExpandCollapsePattern; no other way to open Properties was attempted.");
            var actionExpand = (ExpandCollapsePattern)actionExpandObject;
            if (actionExpand.Current.ExpandCollapseState != ExpandCollapseState.Collapsed)
                throw Refuse("action-menu", "action-menu-not-collapsed", "The Action menu was already open or its state could not be distinguished; no menu item was invoked.");
            VerifySelectionBeforeAction(target, path, originalRow, rowCaption, deadline);
            VerifyTarget(target, deadline, "before-action-menu-open");
            actionExpand.Expand();
            actionMenuExpandedByRun = true;
            if (actionExpand.Current.ExpandCollapseState != ExpandCollapseState.Expanded)
                throw Refuse("action-menu", "action-menu-expansion-unverified", "Expand returned, but the Action menu was not freshly observed expanded.");
            Pass("action-menu-open", "Expanded only the verified MMC Action menu; no policy row or edit control was invoked.");

            List<AutomationElement> propertiesItems = FindDirectMenuItems(actionMenu, deadline)
                .Where(item => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(item)), "Properties", StringComparison.Ordinal))
                .ToList();
            if (propertiesItems.Count != 1)
                throw Refuse("properties-menu-item", "properties-item-ambiguous-or-missing", $"Expected one exact Action > Properties menu item, found {propertiesItems.Count}; no other command was invoked.");
            AutomationElement propertiesItem = propertiesItems[0];
            if (propertiesItem.Current.ProcessId != target.Process.Id || !propertiesItem.Current.IsEnabled)
                throw Refuse("properties-menu-item", "properties-item-not-enabled-target-owned", "The exact Properties item was disabled or did not belong to the verified target process.");
            if (!propertiesItem.TryGetCurrentPattern(InvokePattern.Pattern, out object? propertiesInvokeObject))
                throw Refuse("properties-menu-item", "properties-item-invoke-unavailable", "The exact Properties menu item did not expose InvokePattern; no other command was attempted.");

            VerifySelectionBeforeAction(target, path, originalRow, rowCaption, deadline);
            VerifyTarget(target, deadline, "before-properties-command");
            ((InvokePattern)propertiesInvokeObject).Invoke();
            propertiesCommandInvoked = true;
            Pass("named-properties-command", "Invoked only the unique enabled Action > Properties item for the already-selected exact row.", new JsonObject
            {
                ["menuItem"] = "Properties",
                ["family"] = family,
                ["rowCaption"] = rowCaption,
            });

            newPropertiesDialog = WaitForNewPropertiesDialog(target, originalDialogHandles, rowCaption, deadline);
            propertyDialogVerified = true;
            VerifyTarget(target, deadline, "properties-dialog-identity-recheck");
            VerifySelectionBeforeAction(target, path, originalRow, rowCaption, deadline);
            DialogSnapshot snapshot = CapturePropertiesDialog(target, newPropertiesDialog, rowCaption, deadline);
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
        catch (PropertiesRefusal refusal)
        {
            RecordFailure(refusal.Stage, refusal.Message.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ? "unsupported" : "refused", refusal.Detail);
        }
        catch (Exception error)
        {
            RecordFailure("observation", "failed", error.GetType().Name + ": " + error.Message);
        }
        finally
        {
            if (newPropertiesDialog is null && propertiesCommandInvoked)
            {
                List<WinInfo> openedSinceStart = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd)
                    .Where(dialog => !originalDialogHandles.Contains(dialog.Hwnd))
                    .ToList();
                if (openedSinceStart.Count == 1 && IsVerifiedPropertiesDialog(target, openedSinceStart[0], rowCaption))
                {
                    newPropertiesDialog = openedSinceStart[0];
                    propertyDialogVerified = true;
                }
            }

            if (newPropertiesDialog is not null && Win32Ext.IsWindow(newPropertiesDialog.Hwnd))
            {
                try
                {
                    VerifyTarget(target, deadline, "before-properties-cancel");
                    CancelVerifiedPropertiesDialog(target, newPropertiesDialog, deadline);
                    cancelButtonInvoked = true;
                    propertyDialogClosed = WaitClosed(newPropertiesDialog.Hwnd, deadline);
                    if (!propertyDialogClosed)
                        RecordFailure("properties-dialog-cancel", "failed", "The new Properties dialog remained open after its exact Cancel control was invoked.");
                    else
                        Pass("properties-dialog-cancel", "Dismissed only the newly opened Properties dialog using its exact Cancel button.");
                }
                catch (Exception error)
                {
                    RecordFailure("properties-dialog-cancel", "failed", error.GetType().Name + ": " + error.Message);
                }
            }
            else if (propertyDialogVerified)
            {
                propertyDialogClosed = true;
            }

            if (actionMenu is not null)
            {
                try
                {
                    if (actionMenuExpandedByRun && Win32Ext.IsWindow(target.Window.Hwnd))
                    {
                        if (actionMenu.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? restorePatternObject)
                            && ((ExpandCollapsePattern)restorePatternObject).Current.ExpandCollapseState == ExpandCollapseState.Expanded)
                        {
                            ((ExpandCollapsePattern)restorePatternObject).Collapse();
                        }
                    }
                    actionMenuRestored = ProbeWindows.PopupMenus(target.Process.Id).Count == 0;
                    if (!actionMenuRestored) RecordFailure("action-menu-restore", "failed", "An MMC popup menu remained visible after the Properties action.");
                }
                catch (Exception error)
                {
                    RecordFailure("action-menu-restore", "failed", error.GetType().Name + ": " + error.Message);
                }
            }
            else
            {
                actionMenuRestored = true;
            }

            if (originalTree is not null)
            {
                try
                {
                    VerifyTarget(target, deadline, "tree-state-restoration-check");
                    List<AutomationElement> selected = SecpolInventory.ReadSelectedItems(target.Tree, deadline);
                    treeSelectionRestored = selected.Count == 1
                        && string.Equals(SecpolInventory.StableIdentity(SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline)), originalTree.StableIdentity, StringComparison.Ordinal);
                    treeExpansionUnchanged = ExpansionStates(target.Tree, selected.Count == 1
                        ? SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline)
                        : [], deadline).SequenceEqual(originalTree.ExpansionStates, StringComparer.Ordinal);
                    if (!treeSelectionRestored) RecordFailure("tree-selection-restoration", "failed", "The original selected tree path was not still uniquely selected.");
                    if (!treeExpansionUnchanged) RecordFailure("tree-expansion-restoration", "failed", "One or more original path expansion states changed or could not be verified.");
                    if (treeSelectionRestored && treeExpansionUnchanged)
                        Pass("tree-state-restoration", "The command did not navigate or expand the console tree; original selection and path expansion states verified unchanged.");
                }
                catch (Exception error)
                {
                    RecordFailure("tree-state-restoration", "failed", error.GetType().Name + ": " + error.Message);
                }
            }
            else
            {
                treeSelectionRestored = true;
                treeExpansionUnchanged = true;
            }

            if (originalRow is not null && propertyDialogClosed)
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
                    RecordFailure("row-selection-restoration", "failed", error.GetType().Name + ": " + error.Message);
                }
            }
            else rowSelectionRestored = originalRow is null;

            if (originalFocus is not null && propertyDialogClosed && actionMenuRestored)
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
                    RecordFailure("focus-restoration", "failed", error.GetType().Name + ": " + error.Message);
                }
            }
            else focusRestored = originalFocus is null;

            try
            {
                noUnexpectedDialog = ProbeWindows.Dialogs(target.Process.Id, target.Window.Hwnd)
                    .All(dialog => originalDialogHandles.Contains(dialog.Hwnd));
                if (!noUnexpectedDialog) RecordFailure("unexpected-dialog-check", "failed", "A newly opened dialog remains; the tool did not interact with an unverified dialog.");
            }
            catch (Exception error)
            {
                RecordFailure("unexpected-dialog-check", "failed", error.GetType().Name + ": " + error.Message);
            }

            result["restoration"] = new JsonObject
            {
                ["attempted"] = propertiesCommandInvoked,
                ["propertyDialogOpened"] = propertyDialogVerified,
                ["propertyDialogClosedByCancel"] = propertyDialogClosed,
                ["treeSelectionUnchanged"] = treeSelectionRestored,
                ["treeExpansionUnchanged"] = treeExpansionUnchanged,
                ["rowSelectionUnchanged"] = rowSelectionRestored,
                ["actionMenuRestored"] = actionMenuRestored,
                ["focusRestored"] = focusRestored,
                ["noUnexpectedDialog"] = noUnexpectedDialog,
                ["restored"] = propertyDialogVerified
                    ? propertyDialogClosed && treeSelectionRestored && treeExpansionUnchanged && rowSelectionRestored && actionMenuRestored && focusRestored && noUnexpectedDialog
                    : !propertiesCommandInvoked && treeSelectionRestored && treeExpansionUnchanged && rowSelectionRestored && actionMenuRestored && noUnexpectedDialog,
            };

            if (result["safety"] is JsonObject safety)
            {
                safety["propertiesMenuItemInvoked"] = propertiesCommandInvoked;
                safety["cancelButtonInvoked"] = cancelButtonInvoked;
                safety["propertyDialogOpened"] = propertyDialogVerified;
            }
        }

        result["operations"] = operations;
        result["failures"] = failures;
        bool restored = result["restoration"]?["restored"]?.GetValue<bool>() == true;
        bool dialogComplete = dialogEvidence?[("truncated")]?.GetValue<bool>() != true
            && dialogEvidence?["tabSelectionComplete"]?.GetValue<bool>() == true;
        result["result"] = propertiesCommandInvoked && propertyDialogVerified && propertyDialogClosed && restored && dialogComplete && failures.Count == 0
            ? "captured"
            : "partial";
        return result;
    }

    private static JsonObject NewResult(string family, string rowCaption, bool fixture) => new()
    {
        ["schemaVersion"] = 1,
        ["tool"] = fixture ? "secpol-properties-fixture-e2e" : "secpol-properties-observation",
        ["capturedUtc"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["fixture"] = fixture ? "synthetic WinForms MMC-like menu/list/dialog; not classic MMC evidence" : null,
        ["environment"] = new JsonObject
        {
            ["os"] = Report.OsInfo(),
            ["elevated"] = SessionGuards.IsElevated(),
        },
        ["request"] = new JsonObject
        {
            ["family"] = family,
            ["rowCaption"] = rowCaption,
            ["rowCaptionIsExactMatchRequired"] = true,
        },
        ["safety"] = new JsonObject
        {
            ["processStarted"] = false,
            ["processClosed"] = false,
            ["elevatedExecutionAllowed"] = false,
            ["preexistingDialogsInteractedWith"] = false,
            ["policyControlsInvoked"] = false,
            ["propertiesMenuItemInvoked"] = false,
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
        SecpolInventory.CheckDeadline(deadline, label);
        if (target.Process.HasExited) throw Refuse(label, "target-exited", "The verified target process exited.");
        string? failure = target.VerifyIdentity();
        SecpolInventory.CheckDeadline(deadline, label);
        if (failure is not null) throw Refuse(label, "target-identity-changed", failure);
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

    private static RowTarget FindSelectedRow(Target target, string rowCaption, DateTime deadline)
    {
        var (listElements, searchTruncated) = SecpolInventory.FindControls(
            target.ViewRoot,
            [ControlType.List, ControlType.DataGrid, ControlType.Table],
            skipTreeContents: true,
            deadline);
        if (searchTruncated) throw Refuse("named-row-identity", "list-search-truncated", "The visible family list search was truncated; uniqueness cannot be established.");

        var exactMatches = new List<RowTarget>();
        foreach (AutomationElement list in listElements)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Properties visible list inspection");
            if (list.Current.IsOffscreen) continue;
            MinimalRows items = FindMinimalRows(list, deadline);
            if (items.Truncated || items.Rows.Count != items.RowCount || items.RowCount > MaxFamilyRows)
                throw Refuse("named-row-identity", "family-list-row-search-truncated", "The selected family list did not expose an untruncated row set; no row action was attempted.");

            NativeListViewObservation native = SecpolNativeListView.Observe(list, items.RowCount, target.Process.Id, target.Window.Hwnd);
            if (native.Applicable && (!native.CountVerified || native.CountMismatch == true))
                throw Refuse("named-row-identity", "native-uia-row-count-unverified-or-mismatched", "The selected SysListView32 native count did not match its UIA rows; no Properties action was attempted.");

            if (items.SelectedRows.Count > 1)
                throw Refuse("named-row-identity", "row-selection-not-unique", $"The visible list reported {items.SelectedRows.Count} selected rows; no row action was attempted.");
            if (items.SelectedRows.Count == 1)
            {
                AutomationElement selected = items.SelectedRows[0];
                string name = ProbeUia.Clean(selected.Current.Name ?? string.Empty);
                if (!string.Equals(name, ProbeUia.Clean(rowCaption), StringComparison.Ordinal)) continue;
                int rowIndex = items.Rows.FindIndex(row => row.Equals(selected));
                if (rowIndex < 0)
                    throw Refuse("named-row-identity", "selected-row-not-in-enumerated-set", "The selected row was absent from the complete bounded row set.");
                exactMatches.Add(new RowTarget(list, selected, list.Current.ClassName, rowIndex, items.HeaderCount, items.RowCount, native));
            }
        }

        if (exactMatches.Count != 1)
            throw Refuse("named-row-identity", "row-caption-ambiguous-or-missing", $"Expected one visible list row exactly named '{rowCaption}', found {exactMatches.Count}; no row action was attempted.");

        return exactMatches[0];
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

    private static void VerifySelectionBeforeAction(
        Target target,
        IReadOnlyList<SecpolInventory.PathPart> path,
        RowTarget originalRow,
        string rowCaption,
        DateTime deadline)
    {
        VerifyTarget(target, deadline, "selection-verification");
        List<AutomationElement> selected = SecpolInventory.ReadSelectedItems(target.Tree, deadline);
        if (selected.Count != 1
            || !string.Equals(SecpolInventory.StableIdentity(SecpolInventory.ReadPathParts(target.Tree, selected[0], deadline)), SecpolInventory.StableIdentity(path), StringComparison.Ordinal))
            throw Refuse("selection-verification", "tree-selection-changed", "The unique selected family path changed; the Properties action was stopped.");
        RowTarget freshRow = FindSelectedRow(target, rowCaption, deadline);
        if (freshRow.RowIndex != originalRow.RowIndex || !freshRow.Row.Equals(originalRow.Row))
            throw Refuse("selection-verification", "row-selection-changed", "The exact selected row changed before the Properties action.");
    }

    private static AutomationElement FindActionMenu(Target target, DateTime deadline)
    {
        SecpolInventory.CheckDeadline(deadline, "Secpol Action menu lookup");
        List<AutomationElement> menuBars = ProbeUia.OfType(target.MainWindow, ControlType.MenuBar, TreeScope.Children);
        if (menuBars.Count != 1)
            throw Refuse("action-menu", "menu-bar-ambiguous-or-missing", $"Expected one direct MenuBar on the verified MMC window, found {menuBars.Count}.");
        SecpolInventory.CheckDeadline(deadline, "Secpol Action menu lookup");
        List<AutomationElement> menus = ProbeUia.OfType(menuBars[0], ControlType.MenuItem, TreeScope.Children)
            .Where(item => string.Equals(ProbeUia.Clean(ProbeUia.NameOf(item)), "Action", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (menus.Count != 1)
            throw Refuse("action-menu", "action-menu-ambiguous-or-missing", $"Expected one exact Action menu, found {menus.Count}; no other way to invoke Properties was attempted.");
        if (menus[0].Current.ProcessId != target.Process.Id || !menus[0].Current.IsEnabled)
            throw Refuse("action-menu", "action-menu-not-enabled-target-owned", "The Action menu was disabled or did not belong to the verified target process.");
        return menus[0];
    }

    private static List<AutomationElement> FindDirectMenuItems(AutomationElement menu, DateTime deadline)
    {
        var result = new List<AutomationElement>();
        var pending = new Queue<(AutomationElement Element, int Depth)>();
        foreach (AutomationElement child in ProbeUia.Find(menu, TreeScope.Children, Condition.TrueCondition)) pending.Enqueue((child, 1));
        int inspected = 0;
        while (pending.Count > 0)
        {
            SecpolInventory.CheckDeadline(deadline, "Secpol Action menu item search");
            if (inspected++ >= 48) throw Refuse("properties-menu-item", "action-menu-item-limit", "The expanded Action menu exceeded its 48-item bound.");
            (AutomationElement current, int depth) = pending.Dequeue();
            if (current.Current.ControlType == ControlType.MenuItem) result.Add(current);
            else if (depth < 4)
            {
                foreach (AutomationElement child in ProbeUia.Find(current, TreeScope.Children, Condition.TrueCondition))
                    pending.Enqueue((child, depth + 1));
            }
        }
        return result;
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
                throw Refuse("properties-dialog-identity", "multiple-new-dialogs", $"Properties action opened {newlyOpened.Count} new dialogs; none were dismissed because the target is ambiguous.");
            if (newlyOpened.Count == 1)
            {
                if (!IsVerifiedPropertiesDialog(target, newlyOpened[0], rowCaption))
                    throw Refuse("properties-dialog-identity", "new-dialog-not-verified-properties", "The single new dialog was not a visible target-owned Properties sheet for the selected row; it was not interacted with.");
                return newlyOpened[0];
            }
            Thread.Sleep(TimeSpan.FromMilliseconds(50));
        }
        throw Refuse("properties-dialog-identity", "properties-dialog-not-observed", $"The verified row's Properties action did not produce one owned Properties dialog within {DialogOpenLimit.TotalSeconds:0} seconds.");
    }

    private static bool IsVerifiedPropertiesDialog(Target target, WinInfo dialog, string rowCaption)
    {
        Win32.GetWindowThreadProcessId(dialog.Hwnd, out uint ownerProcessId);
        return ownerProcessId == (uint)target.Process.Id
            && dialog.Owner == target.Window.Hwnd
            && dialog.Visible
            && dialog.Rect.Width > 0
            && dialog.Rect.Height > 0
            && dialog.Title.Contains("Properties", StringComparison.OrdinalIgnoreCase)
            && Win32Ext.IsWindow(dialog.Hwnd);
    }

    private static DialogSnapshot CapturePropertiesDialog(Target target, WinInfo dialog, string rowCaption, DateTime deadline)
    {
        if (!IsVerifiedPropertiesDialog(target, dialog, rowCaption))
            throw Refuse("properties-dialog-identity", "dialog-identity-changed", "The owned Properties dialog changed before its control tree was read.");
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
                ["class"] = dialog.Class,
                ["title"] = dialog.Title,
                ["ownerHwnd"] = "0x" + dialog.Owner.ToString("X"),
                ["visible"] = dialog.Visible,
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

    private static void CancelVerifiedPropertiesDialog(Target target, WinInfo dialog, DateTime deadline)
    {
        if (!IsVerifiedPropertiesDialog(target, dialog, string.Empty))
            throw Refuse("properties-dialog-cancel", "cancel-target-not-verified", "Only a newly opened owned Properties sheet may receive Cancel.");
        AutomationElement root = AutomationElement.FromHandle(dialog.Hwnd);
        var cancelButtons = FindCancelButtons(root, deadline);
        if (cancelButtons.Count != 1)
            throw Refuse("properties-dialog-cancel", "cancel-button-not-unique", $"Expected one exact Cancel button in the verified Properties dialog, found {cancelButtons.Count}.");
        AutomationElement cancel = cancelButtons[0];
        if (cancel.Current.ProcessId != target.Process.Id || !cancel.Current.IsEnabled
            || !cancel.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokeObject))
            throw Refuse("properties-dialog-cancel", "cancel-button-not-invokable", "The exact Cancel control was disabled, foreign, or lacked InvokePattern; no other dismissal route was attempted.");
        VerifyTarget(target, deadline, "before-properties-cancel");
        ((InvokePattern)invokeObject).Invoke();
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

    private static int NativeOwnerPid(IntPtr hwnd)
    {
        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        return unchecked((int)pid);
    }
}
