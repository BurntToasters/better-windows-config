using System.Collections.Immutable;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>What the local policy knows about the rule of a sheet.</summary>
internal enum SecpolRuleState
{
    /// <summary>The rule is not in the policy. Apply creates it.</summary>
    New,

    Saved,

    /// <summary>The rule is shown and cannot be edited.</summary>
    ReadOnly,

    /// <summary>The sheet removed the rule, and nothing is left to do.</summary>
    Removed,
}

/// <summary>
/// The common part of the sheets of one AppLocker or Software Restriction rule. It runs one command at a time, saves the
/// rule and shows the result, and it asks before a removal. After a refused save it shows the latest rule and keeps what
/// the user edited.
/// </summary>
internal abstract class SecpolRuleSheet : ClassicDialog
{
    protected const int ApplyButtonId = 3;
    protected const int RemoveButtonId = 4;
    protected const int ConfirmRemoveButtonId = 5;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly Func<string, string> _text;
    private readonly TextBlock _confirmText;
    private readonly TextBlock _status;
    private readonly Button _apply;
    private readonly Button _remove;
    private readonly Button _confirmRemove;
    private ImmutableArray<SecpolRuleField> _fields = [];
    private string _knownDraft = string.Empty;
    private bool _removeConfirmation;

    // True after a save when the policy could not be read again. It can hold another rule than the sheet compares with.
    private bool _storedRuleUnknown;

    /// <summary>
    /// <paramref name="idPrefix"/> is the start of the automation ids of the common controls, and <paramref name="text"/>
    /// reads the texts of the family.
    /// </summary>
    protected SecpolRuleSheet(
        ClassicDialogDefinition definition,
        string idPrefix,
        Func<string, string> text,
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(definition)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(snapshotUpdated);
        _provider = provider;
        Snapshot = snapshot;
        _snapshotUpdated = snapshotUpdated;
        _text = text;
        _confirmText = RequireControl<TextBlock>(idPrefix + "ConfirmRemoveText");
        _status = RequireControl<TextBlock>(idPrefix + "Status");
        _apply = RequireControl<Button>(idPrefix + "Apply");
        _remove = RequireControl<Button>(idPrefix + "RemoveRule");
        _confirmRemove = RequireControl<Button>(idPrefix + "ConfirmRemove");
        ShowRemoveConfirmation(false);
    }

    /// <summary>The policy that the sheet was filled from last.</summary>
    protected SecurityPolicyFamilySnapshot Snapshot { get; private set; }

    protected SecpolRuleState State { get; private set; }

    protected bool Busy { get; private set; }

    protected bool CanEdit => State is SecpolRuleState.New or SecpolRuleState.Saved;

    /// <summary>False when a removal of the stored rule would lose data that the app does not know.</summary>
    protected virtual bool CanRemove => true;

    /// <summary>The key of the status text for a rule that was just opened.</summary>
    protected virtual string ReadyStatusKey => "RuleStatusReady";

    /// <summary>True when the boxes do not hold the stored rule.</summary>
    protected abstract bool HasEdits { get; }

    /// <summary>The entry of the stored rule.</summary>
    protected abstract string EntryId { get; }

    /// <summary>
    /// Fills the sheet with the rule as the policy has it now and says what the policy knows about it. The edits of the user
    /// stay when <paramref name="keepEdits"/> is true. A rule that is gone leaves the boxes as they are.
    /// </summary>
    protected abstract SecpolRuleState LoadRule(SecurityPolicyFamilySnapshot snapshot, bool keepEdits);

    /// <summary>The changes that save the draft, or null when it cannot be saved. The status then says why.</summary>
    protected abstract Task<ImmutableArray<SecurityPolicyEntryChange>?> BuildChangesAsync();

    /// <summary>Shows the first state. Call it once, when the boxes have their values.</summary>
    protected void Start(SecpolRuleState state, params ImmutableArray<SecpolRuleField> fields)
    {
        _fields = fields;
        State = state;
        _knownDraft = Draft();
        SetStatus(CanEdit ? ReadyStatusKey : "RuleStatusReadOnly");
        UpdateCommandState();
        foreach (SecpolRuleField field in fields)
        {
            field.Changed += OnFieldChanged;
        }
    }

    // A close in the middle of a save would hide a failure.
    protected override bool IsCloseAllowed() => !Busy && base.IsCloseAllowed();

    protected override void OnCommand(int id, string automationId)
    {
        if (Busy)
        {
            return;
        }

        switch (id)
        {
            case 1:
                Run(SaveDraftAsync, closeWhenDone: true);
                break;
            case 2:
                Cancel();
                break;
            case ApplyButtonId:
                Run(SaveDraftAsync);
                break;
            case RemoveButtonId when State == SecpolRuleState.Saved && CanRemove:
                ShowRemoveConfirmation(true);
                SetStatus("RuleStatusRemovePrompt");
                UpdateCommandState();
                break;
            case ConfirmRemoveButtonId when State == SecpolRuleState.Saved && CanRemove && _removeConfirmation:
                Run(() => SaveAsync([new SecurityPolicyRemoveValueChange(EntryId)], removing: true));
                break;
        }
    }

    /// <summary>
    /// Runs one command and blocks the others until it has ended. An error that the command did not handle is shown, and the
    /// buttons work again after it. The command returns true when it did what the user asked for.
    /// </summary>
    protected void Run(Func<Task<bool>> command, bool closeWhenDone = false) =>
        RunAsync(command, closeWhenDone).Forget("security policy rule command");

    private async Task RunAsync(Func<Task<bool>> command, bool closeWhenDone)
    {
        bool done = false;
        Busy = true;
        UpdateCommandState();
        try
        {
            done = await command();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetStatusText(SecpolSaveText.Failure(error));
        }
        finally
        {
            Busy = false;
            UpdateCommandState();
        }

        if (done && closeWhenDone && !IsClosedOrClosing)
        {
            Accept();
        }
    }

    private async Task<bool> SaveDraftAsync()
    {
        if (!CanEdit)
        {
            return true;
        }

        if (State == SecpolRuleState.Saved && !HasEdits && !_storedRuleUnknown)
        {
            SetStatus("RuleStatusNoChanges");
            return true;
        }

        return await BuildChangesAsync() is { } changes && await SaveAsync(changes, removing: false);
    }

    private async Task<bool> SaveAsync(ImmutableArray<SecurityPolicyEntryChange> changes, bool removing)
    {
        string sent = Draft();
        SecurityPolicyApplyResult result = await _provider.ApplyAsync(
            new SecurityPolicyChangeSet(Snapshot.Family, SecurityPolicyTarget.LocalMachine, Snapshot.Revision, changes),
            CancellationToken.None);
        bool saved = result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;
        bool stale = result.Status == SecurityPolicyApplyStatus.StaleRevision;
        SecurityPolicyFamilySnapshot? latest = result.RefreshedSnapshots.IsDefaultOrEmpty ? null : result.RefreshedSnapshots[^1];
        if (latest is null && (saved || stale || result.Wrote))
        {
            latest = await TryReadLatestAsync();
            _storedRuleUnknown = latest is null;
        }

        ShowRemoveConfirmation(false);
        bool wasSaved = State == SecpolRuleState.Saved;
        if (saved && removing)
        {
            State = SecpolRuleState.Removed;
        }
        else if (latest is not null)
        {
            // The user can type while the save runs, and such a text is an edit too.
            State = LoadRule(latest, keepEdits: !saved || Draft() != sent);
            _knownDraft = Draft();
        }

        if (latest is not null)
        {
            _storedRuleUnknown = false;
            Snapshot = latest;
            _snapshotUpdated(latest);
        }

        if (saved)
        {
            bool confirmed = latest is not null && State is SecpolRuleState.Saved or SecpolRuleState.Removed;
            bool typedMore = State == SecpolRuleState.Saved && HasEdits;
            SetStatus(!confirmed ? "RuleStatusReadbackFailed" : typedMore ? "RuleStatusStaged" : "RuleStatusApplied");
            return confirmed && !typedMore;
        }

        if (stale)
        {
            SetStatus(latest is null ? "RuleStatusStaleUnread"
                : State == SecpolRuleState.ReadOnly ? "RuleStatusReadOnly"
                : State == SecpolRuleState.New && wasSaved ? "RuleStatusRemovedElsewhere"
                : "RuleStatusStale");
        }
        else if (result.Wrote && !result.RolledBack)
        {
            SetStatus("RuleStatusReadbackFailed");
        }
        else
        {
            SetStatusText(SecpolSaveText.Failure(result));
        }

        return false;
    }

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync()
    {
        try
        {
            return await _provider.ReadAsync(
                new SecurityPolicyReadRequest(Snapshot.Family, SecurityPolicyTarget.LocalMachine),
                CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"The policy could not be read after a save of a rule ({error.GetType().Name}).");
            return null;
        }
    }

    /// <summary>Says that something was edited. A field calls it by itself.</summary>
    protected void OnEdited(string statusKey = "RuleStatusStaged")
    {
        if (CanEdit)
        {
            SetStatus(statusKey);
            UpdateCommandState();
        }
    }

    // A box reports a change after the program filled it, and the text about a save must not be replaced then.
    private void OnFieldChanged()
    {
        string draft = Draft();
        if (draft != _knownDraft)
        {
            _knownDraft = draft;
            if (!Busy)
            {
                OnEdited();
            }
        }
    }

    private string Draft() => string.Join('\0', _fields.Select(field => field.Shown));

    private void ShowRemoveConfirmation(bool visible)
    {
        _removeConfirmation = visible;
        _confirmText.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _confirmRemove.Visibility = _confirmText.Visibility;
    }

    protected virtual void UpdateCommandState()
    {
        foreach (SecpolRuleField field in _fields)
        {
            field.Box.IsEnabled = CanEdit;
        }

        _apply.IsEnabled = CanEdit && !Busy;
        _remove.IsEnabled = State == SecpolRuleState.Saved && CanRemove && !Busy && !_removeConfirmation;
        _confirmRemove.IsEnabled = _removeConfirmation && !Busy;
    }

    protected void SetStatus(string key) => SetStatusText(_text(key));

    protected void SetStatusText(string text) => SetStaticText(_status, text);

    protected void SetVisible(IEnumerable<string> automationIds, bool visible)
    {
        foreach (string id in automationIds)
        {
            RequireControl<FrameworkElement>(id).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    protected static ClassicControlDefinition Edit(int id, string automationId, string accessibleName, int x, int y, int width,
        int height = 18, bool readOnly = false, bool multiline = false, bool disabled = false) =>
        SecpolDialogControls.Edit(id, automationId, accessibleName, x, y, width, height, readOnly, disabled, multiline,
            tabStop: !readOnly && !disabled);

    protected static ClassicControlDefinition Combo(int id, string automationId, string accessibleName, int x, int y, int width, bool disabled) =>
        new(ClassicControlKind.ComboBox, id, automationId, accessibleName, x, y, width, 18) { Disabled = disabled, TabStop = !disabled };
}
