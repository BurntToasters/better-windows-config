using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.UserRights;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Secpol.SecpolDialogControls;

namespace Bwc.Secpol;

/// <summary>
/// The editor for the accounts of one user right. A saved list replaces the whole list, so the editor starts with the
/// accounts that have the right now, also when the local policy does not define it yet.
/// </summary>
internal sealed class SecpolUserRightsPropertiesSheet : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private const int AddButtonId = 6201;
    private const int RemoveButtonId = 6202;
    private const int UndoButtonId = 6203;
    private const int RemoveOverrideButtonId = 6204;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly bool _allowEditing;
    private readonly TextBox _configuredValue;
    private readonly TextBox _effectiveValue;
    private readonly CheckBox _define;
    private readonly ListBox _principals;
    private readonly TextBlock _status;
    private readonly Button _add;
    private readonly Button _remove;
    private readonly Button _undo;
    private readonly Button _removeOverride;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome _outcome;
    private UserRightAssignment _assignment;
    private List<SecurityPolicyPrincipal> _staged = [];
    private bool _defined;
    private bool _unsupportedNamePrincipal;
    private bool _updatingControls;
    private bool _readbackLocked;

    public SecpolUserRightsPropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated,
        bool allowEditing)
        : base(CreateDefinition(outcome))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _outcome = outcome;
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _allowEditing = allowEditing;
        _assignment = Assignment(outcome);

        _configuredValue = RequireControl<TextBox>("SecpolUserRightsConfiguredValue");
        _effectiveValue = RequireControl<TextBox>("SecpolUserRightsEffectiveValue");
        _define = RequireControl<CheckBox>("SecpolUserRightsDefine");
        _principals = RequireControl<ListBox>("SecpolUserRightsPrincipals");
        _status = RequireControl<TextBlock>("SecpolUserRightsStatus");
        _add = RequireControl<Button>("SecpolUserRightsAdd");
        _remove = RequireControl<Button>("SecpolUserRightsRemove");
        _undo = RequireControl<Button>("SecpolUserRightsUndo");
        _removeOverride = RequireControl<Button>("SecpolUserRightsRemoveOverride");

        _define.Checked += OnDefineChanged;
        _define.Unchecked += OnDefineChanged;
        _add.Click += OnAddClicked;
        _remove.Click += OnRemoveClicked;
        _undo.Click += OnUndoClicked;
        _removeOverride.Click += OnRemoveOverrideClicked;
        _principals.SelectionChanged += (_, _) => UpdateCommandState();
        LoadOutcome(snapshot, outcome);
    }

    internal bool ReadbackLocked => _readbackLocked;

    private bool OverridePresent => _assignment.Definition == UserRightDefinition.Defined;

    private bool CanEdit => !_readbackLocked && _allowEditing && !_unsupportedNamePrincipal &&
        _assignment.Definition != UserRightDefinition.Unknown;

    private ImmutableArray<SecurityPolicyPrincipal> StartingAccounts => _assignment.StartingAccounts ?? [];

    protected override void OnApplyCompleted()
    {
        if (_readbackLocked)
        {
            SetPageDirty(PageIndex, false);
        }

        UpdateCommandState();
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (pageIndex != PageIndex || !CanEdit)
        {
            return false;
        }

        SecurityPolicyEntryChange change = _defined
            ? new SecurityPolicySetValueChange(_outcome.EntryId, new SecurityPolicyPrincipalListValue([.. _staged]))
            {
                StartedFrom = _outcome.Entry?.Effective,
            }
            : new SecurityPolicyRemoveValueChange(_outcome.EntryId);

        // Nobody can see here who loses the right, so the user has to know that the list replaces an unknown one.
        if (_defined && _assignment.StartingAccounts is null && !await ConfirmReplaceUnknownAsync())
        {
            return false;
        }

        var changes = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.UserRights,
            SecurityPolicyTarget.LocalMachine,
            _snapshot.Revision,
            [change]);
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(changes, CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetStatus(SecpolSaveText.Failure(error));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            var (latest, _) = await TryReadLatestAsync();
            if (latest is not null)
            {
                _snapshotUpdated(latest);
                LoadOutcome(latest, SecpolConfiguredReadback.FindOutcome(latest, _outcome.EntryId));
            }

            SetStatus(latest is null ? SecpolSaveText.Failure(result) : SecpolStrings.Get("StaleRevisionStatus"));
            return false;
        }

        bool saved = result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;

        // After a rollback the old files are back, so there is nothing to read again and the edit stays in the list.
        if (result.RolledBack || !result.Wrote && !saved)
        {
            SetStatus(SecpolSaveText.Failure(result));
            return false;
        }

        SecurityPolicyFamilySnapshot? refreshed = SecpolConfiguredReadback.FindRefreshedSnapshot(result);
        SecurityPolicyNativeErrorCode? readbackError = null;
        if (refreshed is null)
        {
            (refreshed, readbackError) = await TryReadLatestAsync();
        }

        SecurityPolicyEntryReadOutcome? verified = null;
        if (refreshed is null || !TryVerifyConfiguredTarget(refreshed, changes, change, out verified))
        {
            Log.Warn("User Rights readback did not confirm the edited configured target.");
            LockOrDiscardAfterUnverifiedReadback(result, readbackError ?? verified?.Error?.NativeErrorCode);
            return false;
        }

        _snapshotUpdated(refreshed);
        LoadOutcome(refreshed, verified);
        SetStatus(saved ? SecpolStrings.Get("ApplySuccess") : SecpolSaveText.Failure(result));
        return saved;
    }

    private async Task<bool> ConfirmReplaceUnknownAsync()
    {
        string caption = UserRightsPolicyProvider.GetDisplayName(_outcome.EntryId);
        var prompt = new ConfirmDialog(
            SecpolStrings.Format("PropertiesCaptionFormat", caption),
            SecpolStrings.Format("UserRightsReplaceQuestion", caption));
        return await prompt.ShowAsync(DialogWindowHandle) && prompt.Result == ClassicMessageResult.Yes;
    }

    private void OnDefineChanged(object sender, RoutedEventArgs args)
    {
        if (_updatingControls)
        {
            return;
        }

        if (_define.IsChecked == true)
        {
            _defined = true;
            RefreshDraft();
            return;
        }

        RestoreStart();
        SetStatus(OpeningStatus());
    }

    private void OnAddClicked(object sender, RoutedEventArgs args)
    {
        if (!CanEdit)
        {
            return;
        }

        // The list is empty while the removal of the override waits for Apply. Picking an account takes the removal back,
        // so the account goes to the list that the user wanted to remove, and not to an empty one.
        bool removalStaged = OverridePresent && !_defined;
        List<SecurityPolicyPrincipal> accounts = removalStaged ? [.. StartingAccounts] : _staged;
        int? added = SecpolAccountPicker.PickAndAdd(PickerOwner(), serviceAccounts: true, accounts, out string status);
        if (added > 0 || added is not null && removalStaged)
        {
            _staged = accounts;
            _defined = true;
            RefreshDraft();
        }

        SetStatus(status);
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs args)
    {
        SecurityPolicyPrincipal[] selected =
        [
            .. _principals.SelectedItems.OfType<ListBoxItem>().Select(item => item.Tag).OfType<SecurityPolicyPrincipal>(),
        ];
        if (!CanEdit || selected.Length == 0)
        {
            return;
        }

        _ = _staged.RemoveAll(account => selected.Any(item => SecpolAccountPicker.SameSid(item.Sid, account.Sid)));
        _defined = true;
        RefreshDraft();
        SetStatus(SecpolStrings.Get("UserRightsStatusRemoved"));
    }

    private void OnUndoClicked(object sender, RoutedEventArgs args)
    {
        RestoreStart();
        SetStatus(SecpolStrings.Get("ChangesUndone"));
    }

    private void OnRemoveOverrideClicked(object sender, RoutedEventArgs args)
    {
        if (!CanEdit || !OverridePresent)
        {
            return;
        }

        _defined = false;
        _staged = [];
        RefreshDraft();
        SetStatus(SecpolStrings.Get("UserRightsStatusOverrideRemovalStaged"));
    }

    private nint PickerOwner() =>
        OwnerWindowHandle == 0 || IsClosedOrClosing || !IsOwnerWindowOpen ? 0 : DialogWindowHandle;

    private void LoadOutcome(SecurityPolicyFamilySnapshot snapshot, SecurityPolicyEntryReadOutcome outcome)
    {
        _snapshot = snapshot;
        _outcome = outcome;
        _assignment = Assignment(outcome);
        _configuredValue.Text = outcome.Entry is null
            ? SecpolValueFormatter.EntryStatus(outcome.Status)
            : SecpolValueFormatter.Configured(outcome.Entry.Configured, SecurityPolicyFamily.UserRights);
        _effectiveValue.Text = outcome.Entry is null
            ? SecpolValueFormatter.EntryStatus(outcome.Status)
            : SecpolValueFormatter.Effective(outcome.Entry.Effective);
        _unsupportedNamePrincipal = StartingAccounts.Any(principal => !string.IsNullOrWhiteSpace(principal.UnresolvedName));
        RestoreStart();
        SetStatus(OpeningStatus());
    }

    private void RestoreStart()
    {
        _staged = [.. StartingAccounts];
        _defined = OverridePresent;
        RefreshDraft();
    }

    private string OpeningStatus() =>
        !_allowEditing ? SecpolStrings.Get("ReadOnlyProperties")
        : _assignment.Definition == UserRightDefinition.Unknown ? SecpolStrings.Get("LocalPolicyUnreadable")
        : _unsupportedNamePrincipal ? SecpolStrings.Get("UserRightsStatusNameUnsupported")
        : _assignment.StartingAccounts is null ? SecpolStrings.Get("UserRightsStatusHoldersUnknown")
        : string.Empty;

    /// <summary>Shows the draft and marks the page as changed when it differs from the saved state.</summary>
    private void RefreshDraft()
    {
        _updatingControls = true;
        try
        {
            _define.IsChecked = _defined;
            _principals.Items.Clear();
            foreach (SecurityPolicyPrincipal principal in _staged)
            {
                string label = SecpolValueFormatter.PrincipalLabel(principal, _staged);
                var item = new ListBoxItem { Content = label, Tag = principal };
                AutomationProperties.SetAutomationId(item, PrincipalAutomationId(principal));
                AutomationProperties.SetName(item, label);
                _principals.Items.Add(item);
            }
        }
        finally
        {
            _updatingControls = false;
        }

        SetPageDirty(PageIndex, _defined != OverridePresent || _defined && !SameAccounts(StartingAccounts, _staged));
        UpdateCommandState();
    }

    private void UpdateCommandState()
    {
        if (_updatingControls)
        {
            return;
        }

        _define.IsEnabled = CanEdit && !OverridePresent;
        _add.IsEnabled = CanEdit;
        _remove.IsEnabled = CanEdit && _principals.SelectedItems.Count > 0;
        _undo.IsEnabled = CanEdit && IsPageDirty(PageIndex);
        _removeOverride.IsEnabled = CanEdit && OverridePresent && _defined;
        _principals.IsEnabled = !_readbackLocked;
    }

    private Task<(SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyNativeErrorCode? Error)> TryReadLatestAsync() =>
        SecpolConfiguredReadback.TryReadLatestAsync(
            _provider, SecurityPolicyFamily.UserRights, SecurityPolicyTarget.LocalMachine);

    private void SetStatus(string text) => SetStaticText(_status, text);

    private void LockOrDiscardAfterUnverifiedReadback(
        SecurityPolicyApplyResult result,
        SecurityPolicyNativeErrorCode? error)
    {
        if (!result.Wrote)
        {
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolSaveText.WithCode(SecpolStrings.Get("ApplyReadbackFailedWithoutWrite"), error));
            return;
        }

        _readbackLocked = true;
        _staged = [];
        _defined = OverridePresent;
        RefreshDraft();
        _configuredValue.Text = SecpolStrings.Get("Unknown");
        _effectiveValue.Text = SecpolStrings.Get("Unknown");
        SetPageDirty(PageIndex, false);
        SetStatus(SecpolSaveText.WithCode(
            SecpolStrings.Get("UserRightsStatusReadbackFailed"),
            error ?? result.Error?.NativeErrorCode));
    }

    private static UserRightAssignment Assignment(SecurityPolicyEntryReadOutcome outcome) => outcome.Entry is { } entry
        ? UserRightsPolicyProvider.GetAssignment(entry)
        : new UserRightAssignment(UserRightDefinition.Unknown, null, null);

    /// <summary>Checks that the saved row says what was sent. The caller gets the row in any case, for its error.</summary>
    private static bool TryVerifyConfiguredTarget(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyChangeSet changes,
        SecurityPolicyEntryChange change,
        [NotNullWhen(true)] out SecurityPolicyEntryReadOutcome? match) =>
        SecpolConfiguredReadback.TryFindConfiguredEntry(snapshot, changes, change, out match) &&
        match is not null &&
        (change is not SecurityPolicySetValueChange { Value: SecurityPolicyPrincipalListValue expected } ||
         match.Entry?.Configured.Value is SecurityPolicyPrincipalListValue actual &&
         actual.Principals.Length == expected.Principals.Length &&
         actual.Principals.All(account => string.IsNullOrWhiteSpace(account.UnresolvedName)) &&
         SameAccounts(expected.Principals, actual.Principals));

    /// <summary>The order of the accounts has no meaning in a user right.</summary>
    private static bool SameAccounts(
        IReadOnlyCollection<SecurityPolicyPrincipal> left,
        IReadOnlyCollection<SecurityPolicyPrincipal> right) =>
        left.Count == right.Count &&
        left.All(account => right.Any(other => SecpolAccountPicker.SameSid(account.Sid, other.Sid)));

    private static string PrincipalAutomationId(SecurityPolicyPrincipal principal)
    {
        if (!string.IsNullOrWhiteSpace(principal.Sid))
        {
            return "SecpolUserRightsPrincipal_" + principal.Sid.Replace('-', '_');
        }

        string identity = principal.UnresolvedName ?? principal.DisplayName ?? "unresolved";
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity));
        return "SecpolUserRightsPrincipal_Name_" + Convert.ToHexString(hash.AsSpan(0, 8));
    }

    private static ClassicPropertySheetDefinition CreateDefinition(SecurityPolicyEntryReadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        string caption = UserRightsPolicyProvider.GetDisplayName(outcome.EntryId);
        string configuredLabel = SecpolStrings.Get("UserRightsLocalGpoConfiguredValueLabel");
        string effectiveLabel = SecpolStrings.Get("EffectiveValueLabel");
        string accountsLabel = SecpolStrings.Get("UserRightsPrincipalsLabel");
        ClassicDialogDefinition frame = new(
            SecpolStrings.Format("PropertiesCaptionFormat", caption),
            "BWC User Rights principal properties sheet",
            380,
            334,
            [
                Button(1, "SecpolUserRightsOk", SecpolStrings.Get("PropertiesOk"), 202, 307, 52, isDefault: true),
                Button(2, "SecpolUserRightsCancel", SecpolStrings.Get("PropertiesCancel"), 258, 307, 60),
                Button(ApplyButtonId, "SecpolUserRightsApply", SecpolStrings.Get("PropertiesApply"), 322, 307, 52, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        // LoadOutcome fills the controls and turns on the ones that can be used.
        ClassicDialogDefinition page = new(
            string.Empty,
            "BWC User Rights Assignment editor page",
            374,
            256,
            [
                Label(6301, "SecpolUserRightsConfiguredLabel", configuredLabel, 7, 8, 112, 10),
                Edit(6302, "SecpolUserRightsConfiguredValue", configuredLabel, 120, 6, 246, 14, readOnly: true),
                Label(6303, "SecpolUserRightsEffectiveLabel", effectiveLabel, 7, 26, 112, 10),
                Edit(6304, "SecpolUserRightsEffectiveValue", effectiveLabel, 120, 24, 246, 14, readOnly: true),
                new(ClassicControlKind.CheckBox, 6308, "SecpolUserRightsDefine", SecurityOptionsStrings.Get("DefineSetting"), 7, 43, 270, 14)
                {
                    Disabled = true,
                    TabStop = true,
                },
                Label(6305, "SecpolUserRightsPrincipalsLabel", accountsLabel, 7, 60, 240, 12),
                new(ClassicControlKind.ListBox, 6306, "SecpolUserRightsPrincipals", accountsLabel, 7, 72, 270, 113)
                {
                    MultiSelect = true,
                    TabStop = true,
                },
                Button(AddButtonId, "SecpolUserRightsAdd", SecpolStrings.Get("UserRightsAdd"), 285, 72, 82, disabled: true),
                Button(RemoveButtonId, "SecpolUserRightsRemove", SecpolStrings.Get("UserRightsRemove"), 285, 90, 82, disabled: true),
                Button(UndoButtonId, "SecpolUserRightsUndo", SecpolStrings.Get("UserRightsUndo"), 285, 108, 82, disabled: true),
                Button(RemoveOverrideButtonId, "SecpolUserRightsRemoveOverride", SecpolStrings.Get("UserRightsRemoveOverride"), 285, 126, 82, disabled: true),
                Label(6307, "SecpolUserRightsStatus", string.Empty, 7, 194, 360, 54, wrap: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        return new ClassicPropertySheetDefinition(frame,
            [new ClassicPropertySheetPageDefinition(SecpolStrings.Get("PropertiesTab"), page, 7, 24)]);
    }
}
