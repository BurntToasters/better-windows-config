using System.Collections.Immutable;
using System.Globalization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AccountPolicies;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.SecurityPolicy.AdvancedAudit;
using Bwc.SecurityPolicy.BasicAudit;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Secpol.SecpolDialogControls;

namespace Bwc.Secpol;

/// <summary>A typed, provider-backed properties sheet for one captured policy outcome.</summary>
internal sealed class SecurityPolicyPropertiesSheet : ClassicPropertySheet
{
    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly TextBox _configuredValue;
    private readonly TextBox _effectiveValue;
    private readonly TextBox _constraintDescription;
    private readonly TextBlock _status;
    private readonly TextBox? _integerValue;
    private readonly CheckBox? _booleanValue;
    private readonly ComboBox? _booleanChoice;
    private readonly TextBlock? _booleanChoiceLabel;
    private readonly TextBox? _durationSeconds;
    private readonly CheckBox? _forever;
    private readonly ComboBox? _enumValue;
    private readonly CheckBox? _removeOverride;
    private readonly TextBox? _saclPreview;
    private readonly Button? _editSacl;
    private readonly Button? _undoSacl;
    private readonly ClassicEditText? _integerText;
    private readonly ClassicEditText? _durationText;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome _outcome;
    private bool _editable;
    private bool _readbackLocked;
    private bool _updatingControls;
    private bool _valueEditorDirty;
    private string _initialSacl = "S:";
    private string _stagedSacl = "S:";

    public SecurityPolicyPropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated,
        bool allowRemoveOverride = false)
        : base(CreateDefinition(snapshot, outcome, allowRemoveOverride))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));

        _configuredValue = RequireControl<TextBox>("SecpolPropertyConfiguredValue");
        _effectiveValue = RequireControl<TextBox>("SecpolPropertyEffectiveValue");
        _constraintDescription = RequireControl<TextBox>("SecpolPropertyConstraint");
        _status = RequireControl<TextBlock>("SecpolPropertyStatus");
        _integerValue = FindControl<TextBox>("SecpolPropertyIntegerValue");
        _booleanValue = FindControl<CheckBox>("SecpolPropertyBooleanValue");
        _booleanChoice = FindControl<ComboBox>("SecpolPropertyBooleanChoice");
        _booleanChoiceLabel = FindControl<TextBlock>("SecpolPropertyBooleanChoiceLabel");
        _durationSeconds = FindControl<TextBox>("SecpolPropertyDurationSeconds");
        _forever = FindControl<CheckBox>("SecpolPropertyForever");
        _enumValue = FindControl<ComboBox>("SecpolPropertyEnumValue");
        _removeOverride = FindControl<CheckBox>("SecpolPropertyRemoveOverride");
        _saclPreview = FindControl<TextBox>("SecpolPropertySaclPreview");
        _editSacl = FindControl<Button>("SecpolPropertyEditSacl");
        _undoSacl = FindControl<Button>("SecpolPropertyUndoSacl");
        _integerText = _integerValue is null ? null : new ClassicEditText(_integerValue);
        _durationText = _durationSeconds is null ? null : new ClassicEditText(_durationSeconds);

        if (_enumValue is not null && _outcome.Entry?.Definition.Constraint is SecurityPolicyEnumConstraint enumConstraint)
        {
            foreach (string valueId in enumConstraint.AllowedValueIds)
            {
                _enumValue.Items.Add(new ComboBoxItem { Content = SecpolValueFormatter.EnumValue(valueId, _snapshot.Family), Tag = valueId });
            }
        }

        if (_booleanChoice is not null)
        {
            _booleanChoice.Items.Add(new ComboBoxItem { Content = SecpolStrings.Get("False"), Tag = false });
            _booleanChoice.Items.Add(new ComboBoxItem { Content = SecpolStrings.Get("True"), Tag = true });
        }

        if (_editSacl is not null)
        {
            _editSacl.Click += OnEditSaclClicked;
        }

        if (_undoSacl is not null)
        {
            _undoSacl.Click += OnUndoSaclClicked;
        }

        HookEditorEvents();
        ApplySnapshotToControls(snapshot, outcome);
    }

    internal bool ReadbackLocked => _readbackLocked;

    protected override void OnApplyCompleted()
    {
        if (_readbackLocked)
        {
            SetPageDirty(0, false);
        }

        UpdateEditorEnabledState();
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        bool removeOverride = IsRemovalStaged;
        if (pageIndex != 0 || _readbackLocked || !removeOverride && !_editable)
        {
            return false;
        }

        SecurityPolicyEntryChange change;
        if (removeOverride)
        {
            change = new SecurityPolicyRemoveValueChange(_outcome.EntryId);
        }
        else if (TryBuildValue(out SecurityPolicyValue? value, out string validationText))
        {
            // An audit list without a local definition starts from the one in force and is saved as a whole.
            change = new SecurityPolicySetValueChange(_outcome.EntryId, value!)
            {
                StartedFrom = _snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit ? _outcome.Entry?.Effective : null,
            };
        }
        else
        {
            SetStatus(validationText);
            return false;
        }

        var changes = new SecurityPolicyChangeSet(
            _snapshot.Family,
            _snapshot.Target,
            _snapshot.Revision,
            ImmutableArray.Create(change));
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
                ShowSnapshot(latest, SecpolConfiguredReadback.FindOutcome(latest, _outcome.EntryId));
            }

            SetStatus(latest is null ? SecpolSaveText.Failure(result) : SecpolStrings.Get("StaleRevisionStatus"));
            return false;
        }

        // Only the policy refresh of Windows failed then. The new value is saved and was checked.
        bool savedButNotRefreshed = _snapshot.Family == SecurityPolicyFamily.Firewall && FirewallPolicyProvider.IsSavedButNotRefreshed(result);
        bool saved = savedButNotRefreshed || result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;

        // After a rollback the old files are back, so there is nothing to read again and the edit stays on the page.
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

        if (refreshed is null || !TryVerifyConfiguredTarget(refreshed, changes, change, out SecurityPolicyEntryReadOutcome verifiedOutcome))
        {
            Log.Warn("Security Policy readback did not confirm the edited configured target.");
            LockOrDiscardAfterUnverifiedReadback(result, readbackError);
            return false;
        }

        ShowSnapshot(refreshed, verifiedOutcome);
        SetStatus(savedButNotRefreshed ? SecpolStrings.Get("FirewallRuleSavedNotRefreshedStatus")
            : saved ? SecpolStrings.Get("ApplySuccess")
            : SecpolSaveText.Failure(result));
        return saved;
    }

    /// <summary>Shows values that were read again. The page has no change after that.</summary>
    private void ShowSnapshot(SecurityPolicyFamilySnapshot snapshot, SecurityPolicyEntryReadOutcome outcome)
    {
        ApplySnapshotToControls(snapshot, outcome);
        _snapshotUpdated(snapshot);
        SetPageDirty(0, false);
    }

    private Task<(SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyNativeErrorCode? Error)> TryReadLatestAsync() =>
        SecpolConfiguredReadback.TryReadLatestAsync(_provider, _snapshot.Family, _snapshot.Target);

    private static ClassicPropertySheetDefinition CreateDefinition(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        bool allowRemoveOverride)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(outcome);
        string caption = DisplayName(snapshot.Family, outcome);
        bool globalSacl = snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit;
        int buttonTop = globalSacl ? 277 : 247;
        ClassicDialogDefinition frame = new(
            SecpolStrings.Format("PropertiesCaptionFormat", caption),
            "BWC Security Policy typed properties sheet",
            330,
            globalSacl ? 300 : 270,
            [
                Button(1, "SecpolPropertiesOk", SecpolStrings.Get("PropertiesOk"), 152, buttonTop, 52, isDefault: true),
                Button(2, "SecpolPropertiesCancel", SecpolStrings.Get("PropertiesCancel"), 208, buttonTop, 60),
                Button(ApplyButtonId, "SecpolPropertiesApply", SecpolStrings.Get("PropertiesApply"), 272, buttonTop, 52, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        ClassicDialogDefinition page = CreatePageTemplate(snapshot.Family, outcome, allowRemoveOverride);
        return new ClassicPropertySheetDefinition(
            frame,
            [new ClassicPropertySheetPageDefinition(SecpolStrings.Get("PropertiesTab"), page, 7, 24)]);
    }

    private static ClassicDialogDefinition CreatePageTemplate(
        SecurityPolicyFamily family,
        SecurityPolicyEntryReadOutcome outcome,
        bool allowRemoveOverride)
    {
        // ApplySnapshotToControls fills the controls and turns on the ones that can be used.
        string configuredLabel = family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout or SecurityPolicyFamily.BasicAudit or
            SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit or SecurityPolicyFamily.AppLocker
            ? SecpolStrings.Get("LocalGpoOverrideConfiguredValueLabel")
            : SecpolStrings.Get("ConfiguredValueLabel");
        var controls = new List<ClassicControlDefinition>
        {
            Label(5101, "SecpolPropertyConfiguredLabel", configuredLabel, 7, 8, 90, 10),
            Edit(5102, "SecpolPropertyConfiguredValue", configuredLabel, 100, 6, 200, 14, readOnly: true),
            Label(5103, "SecpolPropertyEffectiveLabel", SecpolStrings.Get("EffectiveValueLabel"), 7, 26, 90, 10),
            Edit(5104, "SecpolPropertyEffectiveValue", SecpolStrings.Get("EffectiveValueLabel"), 100, 24, 200, 14, readOnly: true),
            Label(5105, "SecpolPropertyConstraintLabel", SecpolStrings.Get("ConstraintLabel"), 7, 44, 90, 10),
            Edit(5106, "SecpolPropertyConstraint", SecpolStrings.Get("ConstraintLabel"), 7, 56, 293, 22, readOnly: true, multiline: true),
        };

        if (outcome.Entry is { } entry)
        {
            AddEditorControls(controls, family, entry.Definition);
        }

        bool globalSacl = family == SecurityPolicyFamily.GlobalObjectAccessAudit;
        if (allowRemoveOverride)
        {
            controls.Add(new ClassicControlDefinition(
                ClassicControlKind.CheckBox,
                5119,
                "SecpolPropertyRemoveOverride",
                SecpolStrings.Get("RemoveLocalPolicyOverride"),
                8,
                globalSacl ? 158 : 130,
                292,
                14)
            {
                Disabled = true,
                TabStop = true,
            });
        }

        controls.Add(Label(5108, "SecpolPropertyStatus", string.Empty, 7, globalSacl ? 180 : 154, 293, globalSacl ? 38 : 27, wrap: true));
        return new ClassicDialogDefinition(
            SecpolStrings.Get("PropertiesTab"),
            "BWC Security Policy typed properties page",
            307,
            globalSacl ? 228 : 190,
            controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static void AddEditorControls(
        ICollection<ClassicControlDefinition> controls,
        SecurityPolicyFamily family,
        SecurityPolicyEntryDefinition definition)
    {
        switch (definition.ValueKind)
        {
            case SecurityPolicyValueKind.Boolean:
                controls.Add(new(ClassicControlKind.CheckBox, 5110, "SecpolPropertyBooleanValue", SecpolStrings.Get("BooleanEditorName"), 8, 91, 292, 14)
                {
                    TabStop = true,
                });
                controls.Add(Label(5124, "SecpolPropertyBooleanChoiceLabel", SecpolStrings.Get("NewValueLabel"), 7, 89, 90, 12));
                controls.Add(new(ClassicControlKind.ComboBox, 5125, "SecpolPropertyBooleanChoice", SecpolStrings.Get("BooleanEditorName"), 101, 86, 199, 18)
                {
                    TabStop = true,
                });
                break;
            case SecurityPolicyValueKind.Integer:
                controls.Add(Label(5111, "SecpolPropertyIntegerLabel", SecpolStrings.Get("IntegerEditorName"), 7, 89, 90, 12));
                controls.Add(Edit(5112, "SecpolPropertyIntegerValue", SecpolStrings.Get("IntegerEditorName"), 101, 87, 199, 16, tabStop: true));
                break;
            case SecurityPolicyValueKind.Duration:
                string durationName = SecpolStrings.Get(DurationUnit(definition) switch
                {
                    SecurityPolicyDurationUnit.Days => "DurationEditorNameDays",
                    SecurityPolicyDurationUnit.Minutes => "DurationEditorNameMinutes",
                    _ => "DurationEditorName",
                });
                controls.Add(Label(5113, "SecpolPropertyDurationLabel", durationName, 7, 89, 90, 12));
                controls.Add(Edit(5114, "SecpolPropertyDurationSeconds", durationName, 101, 87, 199, 16, tabStop: true));
                controls.Add(new(
                    ClassicControlKind.CheckBox,
                    5115,
                    "SecpolPropertyForever",
                    SecpolValueFormatter.Value(new SecurityPolicyIndefiniteDurationValue(), family, definition.Id),
                    101,
                    107,
                    199,
                    14)
                {
                    TabStop = true,
                });
                break;
            case SecurityPolicyValueKind.Enum:
                controls.Add(Label(5116, "SecpolPropertyEnumLabel", SecpolStrings.Get("EnumEditorName"), 7, 89, 90, 12));
                controls.Add(new(ClassicControlKind.ComboBox, 5117, "SecpolPropertyEnumValue", SecpolStrings.Get("EnumEditorName"), 101, 86, 199, 18)
                {
                    TabStop = true,
                });
                break;
            case SecurityPolicyValueKind.String when family == SecurityPolicyFamily.GlobalObjectAccessAudit:
                controls.Add(Label(5120, "SecpolPropertySaclLabel", SecpolStrings.Get("SaclPreviewLabel"), 7, 88, 293, 12));
                controls.Add(Edit(5121, "SecpolPropertySaclPreview", SecpolStrings.Get("SaclPreviewLabel"), 7, 101, 293, 32, readOnly: true, multiline: true));
                controls.Add(Button(5122, "SecpolPropertyEditSacl", SecpolStrings.Get("SaclEdit"), 7, 140, 100));
                controls.Add(Button(5123, "SecpolPropertyUndoSacl", SecpolStrings.Get("SaclUndo"), 112, 140, 80));
                break;
            default:
                controls.Add(Label(5118, "SecpolPropertyEditorUnavailable", SecpolStrings.Get("UnsupportedEditor"), 7, 91, 293, 26, wrap: true));
                break;
        }
    }

    private void HookEditorEvents()
    {
        if (_integerValue is not null)
        {
            _integerValue.TextChanged += (_, _) => OnTextChanged(_integerText);
        }

        if (_durationSeconds is not null)
        {
            _durationSeconds.TextChanged += (_, _) => OnTextChanged(_durationText);
        }

        if (_booleanValue is not null)
        {
            _booleanValue.Checked += OnEditorChanged;
            _booleanValue.Unchecked += OnEditorChanged;
        }

        if (_forever is not null)
        {
            _forever.Checked += OnForeverChanged;
            _forever.Unchecked += OnForeverChanged;
        }

        if (_enumValue is not null)
        {
            _enumValue.SelectionChanged += OnEditorChanged;
        }

        if (_booleanChoice is not null)
        {
            _booleanChoice.SelectionChanged += OnEditorChanged;
        }

        if (_removeOverride is not null)
        {
            _removeOverride.Checked += OnRemoveOverrideChanged;
            _removeOverride.Unchecked += OnRemoveOverrideChanged;
        }
    }

    private void OnEditorChanged(object sender, RoutedEventArgs args) => MarkEdited();

    private void OnEditorChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_updatingControls && ReferenceEquals(sender, _booleanChoice))
        {
            SetStatus(OpeningStatus());
        }

        MarkEdited();
    }

    /// <summary>
    /// WinUI raises the event of a text that the app put into the box after the app has finished, so a flag cannot tell it
    /// from an edit. Taking it for one wrote an override back that the user had just removed.
    /// </summary>
    private void OnTextChanged(ClassicEditText? text)
    {
        if (text?.IsChanged == true)
        {
            MarkEdited();
        }
    }

    private void MarkEdited()
    {
        if (!_updatingControls)
        {
            _valueEditorDirty = true;
            SetPageDirty(0, _editable);
        }
    }

    private void OnForeverChanged(object sender, RoutedEventArgs args)
    {
        UpdateEditorEnabledState();
        MarkEdited();
    }

    private void OnRemoveOverrideChanged(object sender, RoutedEventArgs args)
    {
        UpdateEditorEnabledState();
        if (!_updatingControls)
        {
            SetStatus(IsRemovalStaged ? string.Empty : OpeningStatus());
            SetPageDirty(0, IsRemovalStaged || _valueEditorDirty || SaclChanged);
        }
    }

    private bool IsRemovalStaged => _removeOverride?.IsChecked == true && CanRemoveOverride(_outcome);

    private bool SaclChanged => !string.Equals(_stagedSacl, _initialSacl, StringComparison.Ordinal);

    private void OnEditSaclClicked(object sender, RoutedEventArgs args)
    {
        if (!_editable || _readbackLocked || _removeOverride?.IsChecked == true)
        {
            return;
        }

#if BWC_E2E
        string? fixtureResult = Environment.GetEnvironmentVariable("BWC_E2E_SECPOL_SACL_PICKER_RESULT");
        if (!string.IsNullOrWhiteSpace(fixtureResult))
        {
            SetStagedSacl(fixtureResult);
            return;
        }
#endif

        string objectName = _outcome.EntryId == "global-object-access-audit.registry" ? "Registry" : "File System";
        try
        {
            string? edited = DetachedSaclEditor.Show(DialogWindowHandle, objectName, _stagedSacl);
            if (edited is not null)
            {
                SetStagedSacl(edited);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"The detached Windows auditing editor failed ({error.GetType().Name}).");
            SetStatus(SecpolStrings.Get("SaclEditorOpenFailed"));
        }
    }

    private void OnUndoSaclClicked(object sender, RoutedEventArgs args)
    {
        if (_readbackLocked)
        {
            return;
        }

        SetStagedSacl(_initialSacl);
    }

    private void SetStagedSacl(string value)
    {
        _stagedSacl = value;
        if (_saclPreview is not null)
        {
            _saclPreview.Text = value;
        }

        SetPageDirty(0, IsRemovalStaged || SaclChanged);
        UpdateEditorEnabledState();
    }

    private void ApplySnapshotToControls(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome)
    {
        _updatingControls = true;
        try
        {
            _snapshot = snapshot;
            _outcome = outcome;
            _valueEditorDirty = false;
            SecurityPolicyEntrySnapshot? entry = outcome.Entry;
            SecurityPolicyValue? current = CurrentValue(entry);
            _editable = IsEditable(outcome, snapshot.Family);
            _configuredValue.Text = entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Configured(entry.Configured, snapshot.Family, outcome.EntryId);
            _effectiveValue.Text = entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Effective(entry.Effective, snapshot.Family, outcome.EntryId);
            _constraintDescription.Text = entry is null
                ? SecpolStrings.Get("Unknown")
                : ConstraintText(entry.Definition, snapshot.Family);
            if (_removeOverride is not null)
            {
                _removeOverride.IsChecked = false;
            }

            _integerText?.Load((current as SecurityPolicyIntegerValue)?.Value.ToString(CultureInfo.CurrentCulture));
            if (_booleanValue is not null && _booleanChoice is not null && _booleanChoiceLabel is not null)
            {
                bool choose = NeedsBooleanChoice(outcome, snapshot.Family);
                _booleanValue.IsChecked = current is SecurityPolicyBooleanValue { Value: true };
                _booleanValue.Visibility = choose ? Visibility.Collapsed : Visibility.Visible;
                _booleanChoice.SelectedIndex = -1;
                _booleanChoice.Visibility = choose ? Visibility.Visible : Visibility.Collapsed;
                _booleanChoiceLabel.Visibility = _booleanChoice.Visibility;
            }

            // A value that is not a whole number of the unit cannot be typed here, so the box stays empty and only the
            // line above shows it.
            _durationText?.Load(current is SecurityPolicyDurationValue duration
                ? SecpolValueFormatter.WholeUnits(duration.Value, DurationUnit(entry!.Definition))?.ToString(CultureInfo.CurrentCulture)
                : null);
            if (_forever is not null)
            {
                _forever.IsChecked = current is SecurityPolicyIndefiniteDurationValue;
            }

            if (_enumValue is not null)
            {
                string? currentId = (current as SecurityPolicyEnumValue)?.ValueId;
                _enumValue.SelectedItem = _enumValue.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(item.Tag as string, currentId, StringComparison.Ordinal));
            }

            if (_saclPreview is not null)
            {
                _initialSacl = current is SecurityPolicyStringValue { Value.Length: > 0 } sddl ? sddl.Value : "S:";
                _stagedSacl = _initialSacl;
                _saclPreview.Text = _stagedSacl;
            }

            SetStatus(OpeningStatus());
        }
        finally
        {
            _updatingControls = false;
            UpdateEditorEnabledState();
        }
    }

    /// <summary>Says why the value cannot be edited, or what the user has to do first.</summary>
    private string OpeningStatus()
    {
        if (_outcome.Entry is not { } entry ||
            entry.Configured.Status is SecurityPolicyConfiguredValueStatus.Unknown or SecurityPolicyConfiguredValueStatus.Denied)
        {
            return SecpolStrings.Get("LocalPolicyUnreadable");
        }

        if (!_editable)
        {
            return SecpolStrings.Get(entry.Definition.Constraint is SecurityPolicyUnknownValueConstraint
                ? "NoKnownConstraints"
                : "ReadOnlyProperties");
        }

        return NeedsBooleanChoice(_outcome, _snapshot.Family) && _booleanChoice?.SelectedItem is null
            ? SecpolStrings.Get("BooleanChoiceRequired")
            : string.Empty;
    }

    private void LockOrDiscardAfterUnverifiedReadback(
        SecurityPolicyApplyResult result,
        SecurityPolicyNativeErrorCode? readbackError)
    {
        string message = SecpolStrings.Get(result.Wrote
            ? "ApplyReadbackFailedAfterWrite"
            : "ApplyReadbackFailedWithoutWrite");
        if (result.Wrote)
        {
            LockAfterFailedReadback();
        }
        else
        {
            SetPageDirty(0, false);
        }

        SetStatus(SecpolSaveText.WithCode(message, readbackError ?? result.Error?.NativeErrorCode));
    }

    private void LockAfterFailedReadback()
    {
        _readbackLocked = true;
        _editable = false;
        _valueEditorDirty = false;
        _updatingControls = true;
        try
        {
            if (_removeOverride is not null)
            {
                _removeOverride.IsChecked = false;
            }
        }
        finally
        {
            _updatingControls = false;
        }

        _configuredValue.Text = SecpolStrings.Get("Unknown");
        _effectiveValue.Text = SecpolStrings.Get("Unknown");
        SetPageDirty(0, false);
        UpdateEditorEnabledState();
    }

    private bool TryBuildValue(out SecurityPolicyValue? value, out string errorText)
    {
        value = null;
        errorText = string.Empty;
        SecurityPolicyEntryDefinition? definition = _outcome.Entry?.Definition;
        if (definition is null || !_editable)
        {
            errorText = SecpolStrings.Get("ReadOnlyProperties");
            return false;
        }

        switch (definition.ValueKind)
        {
            case SecurityPolicyValueKind.Boolean:
                bool? chosen = NeedsBooleanChoice(_outcome, _snapshot.Family)
                    ? (_booleanChoice?.SelectedItem as ComboBoxItem)?.Tag as bool?
                    : _booleanValue?.IsChecked;
                if (chosen is null)
                {
                    errorText = SecpolStrings.Get("BooleanChoiceRequired");
                    return false;
                }

                value = new SecurityPolicyBooleanValue(chosen.Value);
                return true;
            case SecurityPolicyValueKind.Integer:
                if (_integerValue is null || !long.TryParse(_integerValue.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out long integer))
                {
                    errorText = SecpolStrings.Get("ValueMustBeInteger");
                    return false;
                }

                if (!WithinIntegerConstraint(integer, definition.Constraint, out string integerRangeError))
                {
                    errorText = integerRangeError;
                    return false;
                }

                value = new SecurityPolicyIntegerValue(integer);
                return true;
            case SecurityPolicyValueKind.Duration:
                if (_forever?.IsChecked == true)
                {
                    if (!AllowsIndefinite(_snapshot.Family, definition))
                    {
                        errorText = SecpolStrings.Get("UnsupportedEditor");
                        return false;
                    }

                    value = new SecurityPolicyIndefiniteDurationValue();
                    return true;
                }

                SecurityPolicyDurationUnit? unit = DurationUnit(definition);
                long unitTicks = SecpolValueFormatter.UnitTicks(unit);
                if (_durationSeconds is null ||
                    !long.TryParse(_durationSeconds.Text, NumberStyles.None, CultureInfo.CurrentCulture, out long count) ||
                    count > TimeSpan.MaxValue.Ticks / unitTicks)
                {
                    errorText = SecpolStrings.Get(unit switch
                    {
                        SecurityPolicyDurationUnit.Days => "ValueMustBeDays",
                        SecurityPolicyDurationUnit.Minutes => "ValueMustBeMinutes",
                        _ => "ValueMustBeDuration",
                    });
                    return false;
                }

                TimeSpan duration = TimeSpan.FromTicks(count * unitTicks);
                if (!WithinDurationConstraint(duration, definition.Constraint, out string durationRangeError))
                {
                    errorText = durationRangeError;
                    return false;
                }

                value = new SecurityPolicyDurationValue(duration);
                return true;
            case SecurityPolicyValueKind.Enum:
                if (_enumValue?.SelectedItem is not ComboBoxItem { Tag: string enumValue } ||
                    definition.Constraint is not SecurityPolicyEnumConstraint enumConstraint ||
                    !enumConstraint.AllowedValueIds.Contains(enumValue, StringComparer.Ordinal))
                {
                    errorText = SecpolStrings.Get("EnumSelectionRequired");
                    return false;
                }

                value = new SecurityPolicyEnumValue(enumValue);
                return true;
            case SecurityPolicyValueKind.String when _snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit:
                if (definition.Constraint is not SecurityPolicyStringConstraint stringRange ||
                    _stagedSacl.Length < stringRange.MinimumLength || _stagedSacl.Length > stringRange.MaximumLength)
                {
                    errorText = SecpolStrings.Get("SaclValueOutOfRange");
                    return false;
                }

                value = new SecurityPolicyStringValue(_stagedSacl);
                return true;
            default:
                errorText = SecpolStrings.Get("UnsupportedEditor");
                return false;
        }
    }

    /// <summary>
    /// Only the local policy has to be known before it can be changed. Without administrator rights Windows often denies
    /// the value that is in force, and that is no reason to lock the row.
    /// </summary>
    private static bool IsEditable(SecurityPolicyEntryReadOutcome outcome, SecurityPolicyFamily family)
    {
        if (outcome.Entry is not { } entry ||
            outcome.Status == SecurityPolicyEntryReadStatus.Unsupported ||
            family == SecurityPolicyFamily.PublicKey ||
            entry.Configured.Status is not (SecurityPolicyConfiguredValueStatus.Configured or SecurityPolicyConfiguredValueStatus.NotConfigured))
        {
            return false;
        }

        // No value at all is fine, the user gives the first one. A value of another type is one that the app does not
        // understand, so it must not be written over.
        SecurityPolicyValue? current = CurrentValue(entry);
        SecurityPolicyValueConstraint constraint = entry.Definition.Constraint;
        return entry.Definition.ValueKind switch
        {
            SecurityPolicyValueKind.Boolean => current is null or SecurityPolicyBooleanValue &&
                constraint is SecurityPolicyUnconstrainedValue,
            SecurityPolicyValueKind.Integer => current is null or SecurityPolicyIntegerValue &&
                constraint is SecurityPolicyUnconstrainedValue or SecurityPolicyIntegerConstraint,
            SecurityPolicyValueKind.Duration => current is null or SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue &&
                constraint is SecurityPolicyUnconstrainedValue or SecurityPolicyDurationConstraint,
            SecurityPolicyValueKind.Enum => current is null or SecurityPolicyEnumValue &&
                constraint is SecurityPolicyEnumConstraint { AllowedValueIds.IsDefaultOrEmpty: false },
            SecurityPolicyValueKind.String => family == SecurityPolicyFamily.GlobalObjectAccessAudit &&
                current is null or SecurityPolicyStringValue &&
                constraint is SecurityPolicyStringConstraint,
            _ => false,
        };
    }

    /// <summary>
    /// A check box always says yes or no. A row that is not defined gets a list without a selection when the user has to
    /// decide first: always for an account policy, and for the others when the value in force is not known.
    /// </summary>
    private static bool NeedsBooleanChoice(SecurityPolicyEntryReadOutcome outcome, SecurityPolicyFamily family) =>
        outcome.Entry is { } entry &&
        entry.Definition.ValueKind == SecurityPolicyValueKind.Boolean &&
        entry.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured &&
        (family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout || CurrentValue(entry) is null);

    private static SecurityPolicyValue? CurrentValue(SecurityPolicyEntrySnapshot? entry)
    {
        if (entry is null)
        {
            return null;
        }

        if (entry.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured && entry.Configured.Value is { } configured)
        {
            return configured;
        }

        return entry.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Available
            ? entry.Effective.Value
            : null;
    }

    private void UpdateEditorEnabledState()
    {
        bool enabled = _editable && !_readbackLocked && _removeOverride?.IsChecked != true;
        Enable(_integerValue, enabled);
        Enable(_booleanValue, enabled);
        Enable(_booleanChoice, enabled);
        Enable(_durationSeconds, enabled && _forever?.IsChecked != true);
        Enable(_forever, enabled && _outcome.Entry is { } entry && AllowsIndefinite(_snapshot.Family, entry.Definition));
        Enable(_enumValue, enabled);
        Enable(_editSacl, enabled);
        Enable(_undoSacl, enabled && SaclChanged);
        Enable(_removeOverride, !_readbackLocked && CanRemoveOverride(_outcome));
    }

    private static bool CanRemoveOverride(SecurityPolicyEntryReadOutcome outcome) =>
        outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured;

    private static bool AllowsIndefinite(SecurityPolicyFamily family, SecurityPolicyEntryDefinition definition) =>
        definition.Constraint is SecurityPolicyUnconstrainedValue or SecurityPolicyDurationConstraint { Maximum: null } ||
        AccountPolicyProvider.AllowsIndefiniteDuration(family, definition.Id);

    private static SecurityPolicyDurationUnit? DurationUnit(SecurityPolicyEntryDefinition definition) =>
        (definition.Constraint as SecurityPolicyDurationConstraint)?.Unit;

    private static bool WithinIntegerConstraint(long value, SecurityPolicyValueConstraint constraint, out string errorText)
    {
        if (constraint is not SecurityPolicyIntegerConstraint range)
        {
            errorText = string.Empty;
            return constraint is SecurityPolicyUnconstrainedValue;
        }

        long? minimum = range.Minimum;
        long? maximum = range.Maximum;
        bool valid = (!minimum.HasValue || value >= minimum.Value) && (!maximum.HasValue || value <= maximum.Value);
        if (valid)
        {
            errorText = string.Empty;
            return true;
        }

        string minText = minimum?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("IntegerConstraintMinimum");
        string maxText = maximum?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("IntegerConstraintMaximum");
        errorText = SecpolStrings.Format("IntegerRangeErrorFormat", minText, maxText);
        return false;
    }

    private static bool WithinDurationConstraint(TimeSpan value, SecurityPolicyValueConstraint constraint, out string errorText)
    {
        if (constraint is not SecurityPolicyDurationConstraint range)
        {
            errorText = string.Empty;
            return constraint is SecurityPolicyUnconstrainedValue;
        }

        bool valid = (!range.Minimum.HasValue || value >= range.Minimum.Value) &&
            (!range.Maximum.HasValue || value <= range.Maximum.Value);
        if (valid)
        {
            errorText = string.Empty;
            return true;
        }

        errorText = SecpolStrings.Format("DurationRangeErrorFormat", MinimumText(range), MaximumText(range));
        return false;
    }

    private static string MinimumText(SecurityPolicyDurationConstraint range) => range.Minimum is { } minimum
        ? SecpolValueFormatter.Duration(minimum, range.Unit)
        : SecpolStrings.Get("DurationConstraintMinimum");

    private static string MaximumText(SecurityPolicyDurationConstraint range) => range.Maximum is { } maximum
        ? SecpolValueFormatter.Duration(maximum, range.Unit)
        : SecpolStrings.Get("DurationConstraintMaximum");

    private static string ConstraintText(SecurityPolicyEntryDefinition definition, SecurityPolicyFamily family) => definition.Constraint switch
    {
        SecurityPolicyUnknownValueConstraint => SecpolStrings.Get("NoKnownConstraints"),
        SecurityPolicyUnconstrainedValue => SecpolStrings.Get("UnconstrainedDescription"),
        SecurityPolicyIntegerConstraint range => SecpolStrings.Format(
            "IntegerConstraintFormat",
            range.Minimum?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("IntegerConstraintMinimum"),
            range.Maximum?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("IntegerConstraintMaximum")),
        SecurityPolicyDurationConstraint range => SecpolStrings.Format(
            "DurationConstraintFormat", MinimumText(range), MaximumText(range)),
        SecurityPolicyEnumConstraint choices => SecpolStrings.Format(
            "EnumConstraintFormat",
            string.Join(", ", choices.AllowedValueIds.Select(valueId => SecpolValueFormatter.EnumValue(valueId, family)))),
        SecurityPolicyStringConstraint range => $"{range.MinimumLength} - {range.MaximumLength}",
        SecurityPolicyPrincipalListConstraint range => $"{range.MinimumCount} - {range.MaximumCount}",
        _ => SecpolStrings.Get("NoKnownConstraints"),
    };

    private static bool TryVerifyConfiguredTarget(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyChangeSet changes,
        SecurityPolicyEntryChange change,
        out SecurityPolicyEntryReadOutcome outcome)
    {
        outcome = null!;
        if (!SecpolConfiguredReadback.TryFindConfiguredEntry(
                snapshot, changes, change, out SecurityPolicyEntryReadOutcome? match))
        {
            return false;
        }

        if (change is SecurityPolicySetValueChange setValue)
        {
            bool accountScalar = changes.Family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout &&
                setValue.Value is SecurityPolicyBooleanValue or SecurityPolicyIntegerValue or
                    SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue;
            if (accountScalar && !object.Equals(match!.Entry!.Configured.Value, setValue.Value))
            {
                return false;
            }
        }

        outcome = match!;
        return true;
    }

    private void SetStatus(string message) => SetStaticText(_status, message);

    private static string DisplayName(SecurityPolicyFamily family, SecurityPolicyEntryReadOutcome outcome)
    {
        try
        {
            return family switch
            {
                SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity =>
                    FirewallTexts.ProfileValueName(outcome.EntryId),
                SecurityPolicyFamily.BasicAudit =>
                    SecpolStrings.Get(BasicAuditPolicyProvider.GetDisplayNameResourceKey(outcome.EntryId)),
                SecurityPolicyFamily.AdvancedAudit when AdvancedAuditPolicyProvider.IsPolicyEntry(outcome.EntryId) =>
                    SecpolStrings.Get(AdvancedAuditPolicyProvider.GetDisplayNameResourceKey(outcome.EntryId)),
                SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit =>
                    SecpolStrings.Get(outcome.EntryId switch
                    {
                        "global-object-access-audit.file" => "GlobalObjectAccessFileSystem",
                        "global-object-access-audit.registry" => "GlobalObjectAccessRegistry",
                        _ => throw new KeyNotFoundException(),
                    }),
                SecurityPolicyFamily.AppLocker when AppLockerPolicyProvider.IsEnforcementEntry(outcome.EntryId) =>
                    AppLockerStrings.Get("EnforcementMode"),
                SecurityPolicyFamily.AppLocker => AppLockerPolicyProvider.GetDisplayName(outcome.EntryId),
                _ => AccountPolicyProvider.GetDisplayName(outcome.EntryId),
            };
        }
        catch (KeyNotFoundException)
        {
            return SecpolStrings.Get("PolicyEntryNameUnavailable");
        }
    }
}
