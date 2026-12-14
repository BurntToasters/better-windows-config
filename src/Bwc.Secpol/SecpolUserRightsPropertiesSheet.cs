using System.Collections.Immutable;
using System.Security.Principal;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.UserRights;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A staged principal-list editor for one User Rights Assignment row.</summary>
internal sealed class SecpolUserRightsPropertiesSheet : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private const int AddButtonId = 6201;
    private const int RemoveButtonId = 6202;
    private const int UndoButtonId = 6203;
    private const int RemoveOverrideButtonId = 6204;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private SecurityPolicyEntryReadOutcome _outcome;
    private readonly bool _allowEditing;
    private readonly TextBox _configuredValue;
    private readonly TextBox _effectiveValue;
    private readonly ListBox _principals;
    private readonly TextBlock _status;
    private readonly Button _add;
    private readonly Button _remove;
    private readonly Button _undo;
    private readonly Button _removeOverride;
    private SecurityPolicyFamilySnapshot _snapshot;
    private List<SecurityPolicyPrincipal> _originalPrincipals = [];
    private List<SecurityPolicyPrincipal> _stagedPrincipals = [];
    private bool _originalOverridePresent;
    private bool _removeOverrideStaged;
    private bool _unsupportedNamePrincipal;
    private bool _updatingControls;
    private bool _readbackLocked;

    public SecpolUserRightsPropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated,
        bool allowEditing)
        : base(CreateDefinition(outcome, allowEditing))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _allowEditing = allowEditing;

        _configuredValue = RequireControl<TextBox>("SecpolUserRightsConfiguredValue");
        _effectiveValue = RequireControl<TextBox>("SecpolUserRightsEffectiveValue");
        _principals = RequireControl<ListBox>("SecpolUserRightsPrincipals");
        _status = RequireControl<TextBlock>("SecpolUserRightsStatus");
        _add = RequireControl<Button>("SecpolUserRightsAdd");
        _remove = RequireControl<Button>("SecpolUserRightsRemove");
        _undo = RequireControl<Button>("SecpolUserRightsUndo");
        _removeOverride = RequireControl<Button>("SecpolUserRightsRemoveOverride");

        _add.Click += OnAddClicked;
        _remove.Click += OnRemoveClicked;
        _undo.Click += OnUndoClicked;
        _removeOverride.Click += OnRemoveOverrideClicked;
        _principals.SelectionChanged += (_, _) => UpdateCommandState();
        LoadOutcome(snapshot, outcome);
    }

    internal bool ReadbackLocked => _readbackLocked;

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
        if (_readbackLocked)
        {
            return false;
        }

        if (pageIndex != PageIndex || !_allowEditing || _unsupportedNamePrincipal)
        {
            SetStatus(_unsupportedNamePrincipal ? SecpolStrings.Get("UserRightsStatusNameUnsupported") : SecpolStrings.Get("UserRightsStatusReadOnly"));
            return false;
        }

        SecurityPolicyEntryChange change;
        if (_removeOverrideStaged)
        {
            change = new SecurityPolicyRemoveValueChange(_outcome.EntryId);
        }
        else
        {
            change = new SecurityPolicySetValueChange(
                _outcome.EntryId,
                new SecurityPolicyPrincipalListValue(_stagedPrincipals.ToImmutableArray()));
        }

        var changes = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.UserRights,
            SecurityPolicyTarget.LocalMachine,
            _snapshot.Revision,
            ImmutableArray.Create(change));
        using var cancellation = new CancellationTokenSource();
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(changes, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            SetStatus(SecpolStrings.Get("UserRightsStatusApplyCancelled"));
            return false;
        }
        catch (SecurityPolicyException error)
        {
            SetStatus(SecpolStrings.Format("UserRightsStatusApplyFailedFormat", error.NativeErrorCode?.Code ?? error.Operation));
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"User Rights apply failed with {error.GetType().Name}.");
            SetStatus(SecpolStrings.Format("UserRightsStatusApplyFailedFormat", SecpolStrings.Get("Failed")));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            await ReloadLatestAsync(cancellation.Token);
            SetStatus(SecpolStrings.Get("UserRightsStatusStale"));
            return false;
        }

        string? readbackCode = null;
        if (result.Wrote || result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
        {
            SecurityPolicyFamilySnapshot? refreshed = FindRefreshedSnapshot(result);
            if (refreshed is null)
            {
                (refreshed, readbackCode) = await TryReadLatestAsync(cancellation.Token);
            }

            SecurityPolicyEntryReadOutcome verifiedOutcome = null!;
            string? verificationCode = null;
            if (refreshed is null || !TryVerifyConfiguredTarget(
                    refreshed,
                    changes,
                    change,
                    out verifiedOutcome,
                    out verificationCode))
            {
                Log.Warn("User Rights readback did not confirm the edited configured target.");
                LockOrDiscardAfterUnverifiedReadback(
                    pageIndex,
                    result,
                    readbackCode ?? verificationCode ?? result.Error?.NativeErrorCode?.Code);
                return false;
            }

            _snapshot = refreshed;
            _snapshotUpdated(refreshed);
            LoadOutcome(refreshed, verifiedOutcome);
        }

        if (result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
        {
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get("UserRightsStatusApplied"));
            return true;
        }

        SetStatus(SecpolStrings.Format("UserRightsStatusApplyFailedFormat", result.Error?.NativeErrorCode?.Code ?? result.Status.ToString()));
        SetPageDirty(PageIndex, result.Wrote ? false : true);
        return false;
    }

    private void OnAddClicked(object sender, RoutedEventArgs args)
    {
        if (_readbackLocked || !_allowEditing || _unsupportedNamePrincipal)
        {
            return;
        }

        if (!TryGetMountedPickerOwner(out nint pickerOwner))
        {
            SetStatus(SecpolStrings.Get("UserRightsStatusPickerUnavailable"));
            return;
        }

        DirectoryObjectPickerResult result = SecpolUserRightsDirectoryObjectPicker.Show(pickerOwner);
        if (result.Outcome == DirectoryObjectPickerOutcome.Unavailable)
        {
            SetStatus(SecpolStrings.Get("UserRightsStatusPickerUnavailable"));
            return;
        }

        if (result.Outcome != DirectoryObjectPickerOutcome.Selected || result.Selections.IsDefaultOrEmpty)
        {
            SetStatus(SecpolStrings.Get("UserRightsStatusPickerCanceled"));
            return;
        }

        bool restoredPendingRemoval = _removeOverrideStaged;
        if (_removeOverrideStaged)
        {
            _removeOverrideStaged = false;
            _stagedPrincipals = [.. _originalPrincipals];
            PopulatePrincipals();
        }

        int added = 0;
        int duplicates = 0;
        foreach (DirectoryObjectPickerSelection selection in result.Selections)
        {
            if (string.IsNullOrWhiteSpace(selection.ObjectSid))
            {
                SetStatus(SecpolStrings.Get("UserRightsStatusPickerUnavailable"));
                return;
            }

            string canonical;
            try
            {
                canonical = new SecurityIdentifier(selection.ObjectSid).Value;
            }
            catch (ArgumentException)
            {
                SetStatus(SecpolStrings.Get("UserRightsStatusPickerUnavailable"));
                return;
            }

            if (_stagedPrincipals.Any(principal => SidEquals(principal.Sid, canonical)))
            {
                duplicates++;
                continue;
            }

            string label = !string.IsNullOrWhiteSpace(selection.Upn)
                ? selection.Upn
                : !string.IsNullOrWhiteSpace(selection.Name)
                    ? selection.Name
                    : canonical;
            _stagedPrincipals.Add(new SecurityPolicyPrincipal(canonical) { DisplayName = label });
            added++;
        }

        if (added > 0)
        {
            PopulatePrincipals();
        }

        if (added > 0 || restoredPendingRemoval)
        {
            MarkDirtyIfChanged();
        }

        SetStatus(SecpolStrings.Format("UserRightsStatusAddedFormat", added, duplicates));
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs args)
    {
        if (_readbackLocked || !_allowEditing || _unsupportedNamePrincipal)
        {
            return;
        }

        SecurityPolicyPrincipal[] selected = _principals.SelectedItems
            .OfType<ListBoxItem>()
            .Select(item => item.Tag as SecurityPolicyPrincipal)
            .Where(principal => principal is not null)
            .Cast<SecurityPolicyPrincipal>()
            .ToArray();
        if (selected.Length == 0)
        {
            return;
        }

        foreach (SecurityPolicyPrincipal principal in selected)
        {
            int index = _stagedPrincipals.FindIndex(candidate => SidEquals(candidate.Sid, principal.Sid));
            if (index >= 0)
            {
                _stagedPrincipals.RemoveAt(index);
            }
        }

        PopulatePrincipals();
        MarkDirtyIfChanged();
        SetStatus(SecpolStrings.Get("UserRightsStatusRemoved"));
    }

    private bool TryGetMountedPickerOwner(out nint owner)
    {
        owner = 0;
        if (OwnerWindowHandle == 0 || IsClosedOrClosing || !IsOwnerWindowOpen)
        {
            return false;
        }

        owner = DialogWindowHandle;
        return owner != 0;
    }

    private void OnUndoClicked(object sender, RoutedEventArgs args)
    {
        if (_readbackLocked)
        {
            return;
        }

        _stagedPrincipals = [.. _originalPrincipals];
        _removeOverrideStaged = false;
        PopulatePrincipals();
        SetPageDirty(PageIndex, false);
        SetStatus(SecpolStrings.Get("UserRightsStatusUndo"));
    }

    private void OnRemoveOverrideClicked(object sender, RoutedEventArgs args)
    {
        if (_readbackLocked || !_allowEditing || !_originalOverridePresent || _unsupportedNamePrincipal)
        {
            return;
        }

        _removeOverrideStaged = true;
        _stagedPrincipals.Clear();
        PopulatePrincipals();
        SetPageDirty(PageIndex, true);
        SetStatus(SecpolStrings.Get("UserRightsStatusOverrideRemovalStaged"));
    }

    private void LoadOutcome(SecurityPolicyFamilySnapshot snapshot, SecurityPolicyEntryReadOutcome outcome)
    {
        _snapshot = snapshot;
        _updatingControls = true;
        try
        {
            _outcome = outcome;
            _configuredValue.Text = outcome.Entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Configured(outcome.Entry.Configured, SecurityPolicyFamily.UserRights);
            _effectiveValue.Text = outcome.Entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Effective(outcome.Entry.Effective);

            SecurityPolicyPrincipalListValue? configured = outcome.Entry?.Configured.Value as SecurityPolicyPrincipalListValue;
            _originalPrincipals = configured?.Principals.ToList() ?? [];
            _stagedPrincipals = [.. _originalPrincipals];
            _originalOverridePresent = outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured;
            _unsupportedNamePrincipal = _originalPrincipals.Any(principal => !string.IsNullOrWhiteSpace(principal.UnresolvedName));
            _removeOverrideStaged = false;
            PopulatePrincipals();
            SetPageDirty(PageIndex, false);
            SetStatus(_unsupportedNamePrincipal
                ? SecpolStrings.Get("UserRightsStatusNameUnsupported")
                : _allowEditing
                    ? string.Empty
                    : SecpolStrings.Get("UserRightsStatusReadOnly"));
        }
        finally
        {
            _updatingControls = false;
        }

        UpdateCommandState();
    }

    private void PopulatePrincipals()
    {
        _updatingControls = true;
        try
        {
            _principals.Items.Clear();
            foreach (SecurityPolicyPrincipal principal in _stagedPrincipals)
            {
                string label = SecpolValueFormatter.PrincipalLabel(principal, _stagedPrincipals);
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

        UpdateCommandState();
    }

    private void MarkDirtyIfChanged()
    {
        bool changed = _removeOverrideStaged || !_originalPrincipals.SequenceEqual(_stagedPrincipals, PrincipalIdentityComparer.Instance);
        SetPageDirty(PageIndex, changed);
    }

    private void UpdateCommandState()
    {
        if (_updatingControls)
        {
            return;
        }

        bool canEdit = !_readbackLocked && _allowEditing && !_unsupportedNamePrincipal;
        _add.IsEnabled = canEdit;
        _remove.IsEnabled = canEdit && _principals.SelectedItems.Count > 0;
        _undo.IsEnabled = !_readbackLocked && _allowEditing && (IsPageDirty(PageIndex) || _removeOverrideStaged);
        _removeOverride.IsEnabled = canEdit && _originalOverridePresent && !_removeOverrideStaged;
        _principals.IsEnabled = !_readbackLocked;
    }

    private async Task ReloadLatestAsync(CancellationToken cancellationToken)
    {
        var (latest, _) = await TryReadLatestAsync(cancellationToken);
        if (latest is null)
        {
            return;
        }

        _snapshot = latest;
        _snapshotUpdated(latest);
        LoadOutcome(latest, FindOutcome(latest, _outcome.EntryId));
    }

    private async Task<(SecurityPolicyFamilySnapshot? Snapshot, string? ErrorCode)> TryReadLatestAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            SecurityPolicyFamilySnapshot snapshot = await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.UserRights, SecurityPolicyTarget.LocalMachine),
                cancellationToken);
            return (snapshot, null);
        }
        catch (OperationCanceledException)
        {
            Log.Warn("User Rights readback was cancelled.");
            return (null, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"User Rights readback failed with {error.GetType().Name}.");
            return (null, (error as SecurityPolicyException)?.NativeErrorCode?.Code);
        }
    }

    private void SetStatus(string text)
    {
        _status.Text = text;
        AutomationProperties.SetName(_status, text);
    }

    private void LockOrDiscardAfterUnverifiedReadback(
        int pageIndex,
        SecurityPolicyApplyResult result,
        string? code = null)
    {
        if (result.Wrote)
        {
            LockAfterFailedReadback();
            SetStatus(ApplyErrorText(
                SecpolStrings.Get("UserRightsStatusReadbackFailed"),
                code ?? result.Error?.NativeErrorCode?.Code));
            return;
        }

        SetPageDirty(pageIndex, false);
        SetStatus(ApplyErrorText(
            SecpolStrings.Format("UserRightsStatusApplyFailedFormat", result.Status.ToString()),
            code ?? result.Error?.NativeErrorCode?.Code));
    }

    private void LockAfterFailedReadback()
    {
        _readbackLocked = true;
        _removeOverrideStaged = false;
        _stagedPrincipals = [];
        PopulatePrincipals();
        _updatingControls = true;
        try
        {
            _configuredValue.Text = SecpolStrings.Get("Unknown");
            _effectiveValue.Text = SecpolStrings.Get("Unknown");
        }
        finally
        {
            _updatingControls = false;
        }

        SetPageDirty(PageIndex, false);
        UpdateCommandState();
    }

    private static string ApplyErrorText(string message, string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? message
            : SecpolStrings.Format("ApplyErrorCodeFormat", message, code);

    private static SecurityPolicyEntryReadOutcome FindOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))
        ?? throw new InvalidDataException($"The refreshed User Rights snapshot omitted '{entryId}'.");

    private static SecurityPolicyFamilySnapshot? FindRefreshedSnapshot(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty
            ? null
            : result.RefreshedSnapshots.FirstOrDefault(snapshot =>
                snapshot.Family == result.Family && snapshot.Target == result.Target);

    private static bool TryVerifyConfiguredTarget(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyChangeSet changes,
        SecurityPolicyEntryChange change,
        out SecurityPolicyEntryReadOutcome outcome,
        out string? failureCode)
    {
        outcome = null!;
        failureCode = null;
        if (snapshot.Family != changes.Family || snapshot.Target != changes.Target || snapshot.Entries.IsDefaultOrEmpty)
        {
            return false;
        }

        SecurityPolicyEntryReadOutcome? match = null;
        foreach (SecurityPolicyEntryReadOutcome candidate in snapshot.Entries)
        {
            if (!string.Equals(candidate.EntryId, change.EntryId, StringComparison.Ordinal))
            {
                continue;
            }

            if (match is not null)
            {
                return false;
            }

            match = candidate;
        }

        if (match is null)
        {
            return false;
        }

        string? matchCode = match.Error?.NativeErrorCode?.Code;
        SecurityPolicyEntrySnapshot? entry = match.Entry;
        if (entry is null ||
            !string.Equals(entry.Definition.Id, change.EntryId, StringComparison.Ordinal) ||
            entry.Definition.ValueKind != SecurityPolicyValueKind.PrincipalList)
        {
            failureCode = matchCode;
            return false;
        }

        if (change is SecurityPolicyRemoveValueChange)
        {
            if (entry.Configured.Status != SecurityPolicyConfiguredValueStatus.NotConfigured ||
                entry.Configured.Value is not null)
            {
                failureCode = matchCode;
                return false;
            }
        }
        else if (change is SecurityPolicySetValueChange { Value: SecurityPolicyPrincipalListValue expected })
        {
            if (entry.Configured.Status != SecurityPolicyConfiguredValueStatus.Configured ||
                entry.Configured.Value is not SecurityPolicyPrincipalListValue actual ||
                !PrincipalListsMatchByCanonicalSid(expected, actual))
            {
                failureCode = matchCode;
                return false;
            }
        }
        else
        {
            failureCode = matchCode;
            return false;
        }

        outcome = match;
        return true;
    }

    private static bool PrincipalListsMatchByCanonicalSid(
        SecurityPolicyPrincipalListValue expected,
        SecurityPolicyPrincipalListValue actual)
    {
        if (expected.Principals.Length != actual.Principals.Length)
        {
            return false;
        }

        return TryCanonicalSidSet(expected.Principals, out HashSet<string> expectedSids) &&
            TryCanonicalSidSet(actual.Principals, out HashSet<string> actualSids) &&
            expectedSids.SetEquals(actualSids);
    }

    private static bool TryCanonicalSidSet(
        ImmutableArray<SecurityPolicyPrincipal> principals,
        out HashSet<string> sids)
    {
        sids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SecurityPolicyPrincipal principal in principals)
        {
            if (string.IsNullOrWhiteSpace(principal.Sid) || !string.IsNullOrWhiteSpace(principal.UnresolvedName))
            {
                return false;
            }

            string canonical;
            try
            {
                canonical = new SecurityIdentifier(principal.Sid).Value;
            }
            catch (ArgumentException)
            {
                return false;
            }

            if (!sids.Add(canonical))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SidEquals(string left, string right)
    {
        try
        {
            return string.Equals(new SecurityIdentifier(left).Value, new SecurityIdentifier(right).Value, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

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

    private static ClassicPropertySheetDefinition CreateDefinition(SecurityPolicyEntryReadOutcome outcome, bool editable)
    {
        string caption = UserRightsPolicyProvider.GetDisplayName(outcome.EntryId);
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

        var pageControls = new List<ClassicControlDefinition>
        {
            Label(6301, "SecpolUserRightsConfiguredLabel", SecpolStrings.Get("UserRightsLocalGpoConfiguredValueLabel"), 7, 8, 112, 10),
            Edit(6302, "SecpolUserRightsConfiguredValue", SecpolStrings.Get("UserRightsLocalGpoConfiguredValueLabel"), 120, 6, 246, 14),
            Label(6303, "SecpolUserRightsEffectiveLabel", SecpolStrings.Get("EffectiveValueLabel"), 7, 26, 112, 10),
            Edit(6304, "SecpolUserRightsEffectiveValue", SecpolStrings.Get("EffectiveValueLabel"), 120, 24, 246, 14),
            Label(6305, "SecpolUserRightsPrincipalsLabel", SecpolStrings.Get("UserRightsPrincipalsLabel"), 7, 45, 240, 12),
            new(ClassicControlKind.ListBox, 6306, "SecpolUserRightsPrincipals", SecpolStrings.Get("UserRightsPrincipalsLabel"), 7, 59, 270, 126)
            {
                MultiSelect = true,
                TabStop = true,
            },
            Button(AddButtonId, "SecpolUserRightsAdd", SecpolStrings.Get("UserRightsAdd"), 285, 59, 82, disabled: !editable),
            Button(RemoveButtonId, "SecpolUserRightsRemove", SecpolStrings.Get("UserRightsRemove"), 285, 77, 82, disabled: true),
            Button(UndoButtonId, "SecpolUserRightsUndo", SecpolStrings.Get("UserRightsUndo"), 285, 95, 82, disabled: true),
            Button(RemoveOverrideButtonId, "SecpolUserRightsRemoveOverride", SecpolStrings.Get("UserRightsRemoveOverride"), 285, 113, 82, disabled: true),
            Label(6307, "SecpolUserRightsStatus", SecpolStrings.Get("UserRightsStatusReadOnly"), 7, 194, 360, 54, wrap: true),
        };
        ClassicDialogDefinition page = new(
            string.Empty,
            "BWC User Rights Assignment editor page",
            374,
            256,
            pageControls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        return new ClassicPropertySheetDefinition(frame,
            [new ClassicPropertySheetPageDefinition(SecpolStrings.Get("PropertiesTab"), page, 7, 24)]);
    }

    private static ClassicControlDefinition Button(
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int width,
        bool isDefault = false,
        bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14)
        {
            IsDefault = isDefault,
            Disabled = disabled,
            TabStop = true,
        };

    private static ClassicControlDefinition Label(
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int width,
        int height,
        bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height)
        {
            WrapText = wrap,
        };

    private static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int width,
        int height) =>
        new(ClassicControlKind.Edit, id, automationId, name, x, y, width, height)
        {
            ReadOnly = true,
            TabStop = false,
        };

    private sealed class PrincipalIdentityComparer : IEqualityComparer<SecurityPolicyPrincipal>
    {
        public static PrincipalIdentityComparer Instance { get; } = new();

        public bool Equals(SecurityPolicyPrincipal? left, SecurityPolicyPrincipal? right) => left is not null && right is not null &&
            SidEquals(left.Sid, right.Sid);

        public int GetHashCode(SecurityPolicyPrincipal principal) =>
            StringComparer.OrdinalIgnoreCase.GetHashCode(principal.Sid);
    }
}

internal static class SecpolUserRightsDirectoryObjectPicker
{
#if BWC_E2E
    internal const string FixtureEnvironmentVariable = "BWC_E2E_SECPOL_USER_RIGHTS_PICKER_RESULT";
#endif

    private const uint ScopeTypeTargetComputer = 0x00000001;
    private const uint ScopeTypeUplevelJoinedDomain = 0x00000002;
    private const uint ScopeTypeDownlevelJoinedDomain = 0x00000004;
    private const uint ScopeTypeEnterpriseDomain = 0x00000008;
    private const uint ScopeTypeGlobalCatalog = 0x00000010;
    private const uint ScopeTypeExternalUplevelDomain = 0x00000020;
    private const uint ScopeTypeExternalDownlevelDomain = 0x00000040;
    private const uint ScopeTypeWorkgroup = 0x00000080;
    private const uint ScopeTypeUserEnteredUplevelScope = 0x00000100;
    private const uint ScopeTypeUserEnteredDownlevelScope = 0x00000200;
    private const uint ScopeFlagStartingScope = 0x00000001;
    private const uint ScopeFlagDefaultFilterUsers = 0x00000040;
    private const uint ScopeFlagDefaultFilterGroups = 0x00000080;
    private const uint ScopeFlagDefaultFilterServiceAccounts = 0x00000400;
    private const uint FilterUsers = 0x00000002;
    private const uint FilterBuiltInGroups = 0x00000004;
    private const uint FilterWellKnownPrincipals = 0x00000008;
    private const uint FilterUniversalSecurityGroups = 0x00000020;
    private const uint FilterGlobalSecurityGroups = 0x00000080;
    private const uint FilterDomainLocalSecurityGroups = 0x00000200;
    private const uint FilterServiceAccounts = 0x00001000;
    private const uint FilterDownlevelUsers = 0x80000001;
    private const uint FilterDownlevelLocalGroups = 0x80000002;
    private const uint FilterDownlevelGlobalGroups = 0x80000004;
    private const uint FilterDownlevelAllWellKnownSids = 0x80020000;

    internal static DirectoryObjectPickerResult Show(nint ownerHwnd)
    {
#if BWC_E2E
        string? fixture = Environment.GetEnvironmentVariable(FixtureEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fixture))
        {
            return ReadFixture(fixture);
        }
#endif

        return DirectoryObjectPicker.ShowMultiple(ownerHwnd, Scopes());
    }

    private static DirectoryObjectPickerScope[] Scopes()
    {
        uint uplevel = FilterUsers | FilterBuiltInGroups | FilterWellKnownPrincipals | FilterUniversalSecurityGroups |
            FilterGlobalSecurityGroups | FilterDomainLocalSecurityGroups | FilterServiceAccounts;
        uint downlevel = FilterDownlevelUsers | FilterDownlevelLocalGroups | FilterDownlevelGlobalGroups | FilterDownlevelAllWellKnownSids;

        // The default filter preselects users, groups, and service accounts, like the classic console, so that a typed
        // group name such as Administrators resolves without the user changing Object Types.
        const uint defaultFilter = ScopeFlagDefaultFilterUsers | ScopeFlagDefaultFilterGroups | ScopeFlagDefaultFilterServiceAccounts;
        return
        [
            new DirectoryObjectPickerScope(
                ScopeTypeTargetComputer,
                ScopeFlagStartingScope | defaultFilter,
                uplevel,
                uplevel,
                uplevel,
                downlevel),
            new DirectoryObjectPickerScope(
                ScopeTypeUplevelJoinedDomain | ScopeTypeEnterpriseDomain | ScopeTypeGlobalCatalog |
                    ScopeTypeExternalUplevelDomain | ScopeTypeUserEnteredUplevelScope,
                defaultFilter,
                uplevel,
                uplevel,
                uplevel,
                0),
            new DirectoryObjectPickerScope(
                ScopeTypeDownlevelJoinedDomain | ScopeTypeWorkgroup | ScopeTypeExternalDownlevelDomain |
                    ScopeTypeUserEnteredDownlevelScope,
                defaultFilter,
                0,
                0,
                0,
                downlevel),
        ];
    }

#if BWC_E2E
    private static DirectoryObjectPickerResult ReadFixture(string fixture)
    {
        if (string.Equals(fixture, "cancel", StringComparison.OrdinalIgnoreCase))
        {
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Cancelled, 0, null);
        }

        string[] parts = fixture.Split('|', 2);
        if (parts.Length != 2 || !string.Equals(parts[0], "selected", StringComparison.OrdinalIgnoreCase))
        {
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Unavailable, 0, null);
        }

        ImmutableArray<DirectoryObjectPickerSelection>.Builder selections = ImmutableArray.CreateBuilder<DirectoryObjectPickerSelection>();
        foreach (string item in parts[1].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] values = item.Split('|', 2);
            if (values.Length != 2 || string.IsNullOrWhiteSpace(values[0]) || string.IsNullOrWhiteSpace(values[1]))
            {
                return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Unavailable, 0, null);
            }

            try
            {
                string sid = new SecurityIdentifier(values[0]).Value;
                selections.Add(new DirectoryObjectPickerSelection(values[1], null, null, null, 0) { ObjectSid = sid });
            }
            catch (ArgumentException)
            {
                return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Unavailable, 0, null);
            }
        }

        if (selections.Count == 0)
        {
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Cancelled, 0, null);
        }

        ImmutableArray<DirectoryObjectPickerSelection> picked = selections.ToImmutable();
        return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Selected, (uint)picked.Length, picked[0])
        {
            Selections = picked,
        };
    }
#endif
}
