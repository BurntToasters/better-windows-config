using System.Globalization;
using Bwc.Core;
using Bwc.Gpo.Comments;
using Bwc.Gpo.Store;
using Bwc.Policy.Admx;
using Bwc.Policy.Model;
using Bwc.UI;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace Bwc.Gpedit.Editor.Dialog;

/// <summary>The save of the setting dialog, and the messages for a change that cannot be saved.</summary>
public sealed partial class PolicySettingDialog
{
    /// <summary>
    /// Saves the pending change. True when it is saved (also when the policy refresh failed after the write, which the dialog
    /// reports); false when nothing was written because of a problem or a failure, with the message shown and the change kept.
    /// </summary>
    private async Task<bool> ApplyAsync()
    {
        if (IsReadOnly || _busy)
        {
            return false;
        }

        PolicyRef target = _order[_index];
        PolicyState state = SelectedState;
        string comment = _commentText.Text;
        bool stateIntent = state != _baseState || (_optionsDirty && state == PolicyState.Enabled);
        bool commentIntent = _commentKnown && !string.Equals(comment, _baseComment, StringComparison.Ordinal);

        // Only a comment changed: the state is not applied again, so its values and its order in the file stay as they are.
        PolicyEdit? edit = stateIntent ? BuildEdit(state) : null;
        if (edit is { State: PolicyState.Enabled })
        {
            IReadOnlyList<PolicyEditProblem> problems = PolicyEditValidator.Validate(target.Policy, edit);
            if (problems.Count > 0)
            {
                ShowProblem(target.Policy, problems[0]);
                return false;
            }
        }

        if (commentIntent && !CmtxDocument.CanStoreText(comment))
        {
            ShowMessage(
                DialogStrings.Get("DialogMessageCaption"),
                DialogStrings.Get("DialogCommentCharacterText"),
                () => _comment.Focus(FocusState.Programmatic));
            return false;
        }

        PolicyApplyOutcome outcome;
        var baseline = new PolicySaveBaseline(_snapshot, _baseComment);
        SetBusy(true);
        try
        {
            // The save can wait for the write lock for seconds, so it never runs on the thread of the window.
            outcome = await Task.Run(() => _store.Apply(target, edit, comment, new PolicySaveIntent(stateIntent, commentIntent), baseline));
        }
        catch (GpoStoreException ex)
        {
            SetBusy(false);
            if (ex.WrittenFiles.Count > 0)
            {
                _recoveryDirty = true;
                try
                {
                    // Keep the pending controls, but compare them with the files that reached disk.
                    _snapshot = ReadSnapshot(target) ?? _snapshot;
                    _stateKnown = _snapshot is not null;
                    _baseState = _snapshot?.State ?? _baseState;
                    _baseComment = ReadComment(target) ?? _baseComment;
                    _options?.Rebase(_snapshot);
                    _optionsBaseline = _options?.StoredFingerprint() ?? string.Empty;
                    _optionsDirty = _options?.Fingerprint() != _optionsBaseline;
                }
                catch (Exception rereadFailure) when (rereadFailure is not OutOfMemoryException)
                {
                    UiDiagnostics.Warn?.Invoke($"The setting '{target.Policy.FullName}' could not be rebased after a partial save: {rereadFailure.Message}");
                }

                UpdateButtons();

                try
                {
                    Applied?.Invoke(this, target);
                }
                catch (Exception hostFailure) when (hostFailure is not OutOfMemoryException)
                {
                    UiDiagnostics.Warn?.Invoke($"The policy list could not be refreshed after a partial save: {hostFailure.Message}");
                }
            }

            UiDiagnostics.Warn?.Invoke($"The setting '{target.Policy.FullName}' was not saved ({ex.Reason}): {ex.Message}");
            SaveErrorMessage message = SaveErrorMessages.For(ex);
            ShowMessage(DialogStrings.Get("DialogMessageCaption"), message.Text, textId: message.AutomationId);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetBusy(false);
            UiDiagnostics.Warn?.Invoke($"The setting '{target.Policy.FullName}' could not be applied: {ex.Message}");
            ShowMessage(DialogStrings.Get("DialogMessageCaption"), DialogStrings.Get("DialogFailedText"));
            return false;
        }

        SetBusy(false);
        if (!outcome.IsApplied)
        {
            if (outcome.Conflicts.Count > 0)
            {
                ShowConflict(outcome.Conflicts);
            }
            else
            {
                ShowProblem(target.Policy, outcome.Problems[0]);
            }

            return false;
        }

        if (edit is null)
        {
            // Only the comment was saved. The state and the options keep the baseline the dialog opened with, so a change that
            // another editor made to them is still a conflict on the next save (docs/failure-modes/gpedit-dialog.md, W22).
            _baseComment = comment;
            _recoveryDirty = false;
        }
        else
        {
            _snapshot = ReadSnapshot(target);
            _stateKnown = _snapshot is not null;
            // Keep the state the user just applied as the dialog baseline. The reader can classify an Enabled policy with every
            // boolean unchecked as Disabled, but that must not disable the option controls before the user can change one.
            _baseState = _stateKnown ? state : PolicyState.NotConfigured;
            _baseComment = comment;
            _options?.Rebase(_snapshot);
            _optionsBaseline = _options?.Fingerprint() ?? string.Empty;
            _optionsDirty = false;
            _recoveryDirty = false;
            if (!_stateKnown)
            {
                _loading = true;
                try
                {
                    _notConfigured.IsChecked = false;
                    _enabled.IsChecked = false;
                    _disabled.IsChecked = false;
                }
                finally
                {
                    _loading = false;
                }
            }

            // The save read the files again: a comment of another program, or a comment file that was repaired or damaged
            // meanwhile, is seen now.
            if (ReadComment(target) != (_commentKnown ? _baseComment : null))
            {
                LoadComment(target);
            }

            UpdateLocks();
        }

#if BWC_E2E
        _applyCount++;
#endif
        UpdateButtons();
        try
        {
            Applied?.Invoke(this, target);
        }
        catch (Exception handlerFailure) when (handlerFailure is not OutOfMemoryException)
        {
            // The save is finished and the files are on disk, so a failing handler does not make it a failed save.
            UiDiagnostics.Warn?.Invoke($"The policy list could not be refreshed after saving '{target.Policy.FullName}': {handlerFailure.Message}");
        }

        if (outcome.RefreshFailure is not null)
        {
            // The files are on disk and the change is applied; only the policy refresh failed. The message is a notice.
            UiDiagnostics.Warn?.Invoke($"The policy refresh after saving '{target.Policy.FullName}' failed: {outcome.RefreshFailure.Message}");
            SaveErrorMessage notice = SaveErrorMessages.ForRefresh();
            await ShowMessageAndWaitAsync(DialogStrings.Get("DialogMessageCaption"), notice.Text, null, notice.AutomationId);
        }

        return true;
    }

    private PolicyEdit BuildEdit(PolicyState state)
    {
        switch (state)
        {
            case PolicyState.Disabled:
                return PolicyEdit.Disabled;
            case PolicyState.NotConfigured:
                return PolicyEdit.NotConfigured;
        }

        return PolicyEdit.EnabledWith(_options?.ReadValues() ?? new Dictionary<string, ElementValue>());
    }

    // ---- messages ------------------------------------------------------------------------------

    private void ShowProblem(PolicyDefinition policy, PolicyEditProblem problem)
    {
        if (_options?.Describe(problem) is { } message)
        {
            ShowMessage(message.Caption, message.Text, message.AfterClose);
            return;
        }

        if (problem.Kind == PolicyProblemKind.Required)
        {
            string caption = string.Format(CultureInfo.CurrentCulture, DialogStrings.Get("DialogRequiredCaption"), FieldLabel(policy, problem.ElementId));
            ShowMessage(caption, DialogStrings.Get("DialogRequiredText"));
        }
        else
        {
            ShowMessage(DialogStrings.Get("DialogMessageCaption"), DialogStrings.Get("DialogProblemText"));
        }
    }

    private void ShowConflict(IReadOnlyList<PolicySaveConflictField> conflicts)
    {
        string[] fields = conflicts.Select(field => DialogStrings.Get(field switch
        {
            PolicySaveConflictField.StateOptions => "DialogSaveConflictStateOptions",
            PolicySaveConflictField.Comment => "DialogSaveConflictComment",
            _ => "DialogSaveConflictStateOptions",
        })).ToArray();
        string text = string.Format(
            CultureInfo.CurrentCulture,
            DialogStrings.Get("DialogSaveConflict"),
            string.Join(", ", fields));
        ShowMessage(DialogStrings.Get("DialogMessageCaption"), text, textId: "DialogSaveConflict");
    }

    /// <summary>The label that the presentation gives an element, without its colon; the element id when it has none.</summary>
    private static string FieldLabel(PolicyDefinition policy, string elementId)
    {
        string? label = policy.Presentation?.Controls
            .FirstOrDefault(c => string.Equals(c.RefId, elementId, StringComparison.OrdinalIgnoreCase))?.Label;
        return string.IsNullOrWhiteSpace(label) ? elementId : label.Trim().TrimEnd(':').TrimEnd();
    }

    private void ShowMessage(string caption, string text, Action? afterClose = null, string? textId = null)
    {
        ShowMessageAndWaitAsync(caption, text, afterClose, textId).Forget("policy setting message");
    }

    /// <summary>Shows a message box and completes when it has been closed. A message that is already open wins.</summary>
    private Task ShowMessageAndWaitAsync(string caption, string text, Action? afterClose, string? textId)
    {
        if (_messageOpen)
        {
            return Task.CompletedTask;
        }

        _messageOpen = true;
        return ShowMessageAsync(caption, text, afterClose, textId);
    }

    private async Task ShowMessageAsync(string caption, string text, Action? afterClose, string? textId)
    {
        try
        {
            var box = new ClassicMessageBox(
                caption,
                text,
                ClassicMessageIcon.Warning,
                ClassicMessageButtons.Ok,
                textAutomationId: textId ?? "DialogMessage");
            _ = await box.ShowAsync(WindowNative.GetWindowHandle(this));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            UiDiagnostics.Warn?.Invoke("A message of the setting dialog could not be shown: " + ex.Message);
        }
        finally
        {
            _messageOpen = false;
            if (afterClose is not null)
            {
                // After the message box has gone and the dialog is active again, so the focus stays where it is put.
                _ = DispatcherQueue.TryEnqueue(() => afterClose());
            }
        }
    }
}
