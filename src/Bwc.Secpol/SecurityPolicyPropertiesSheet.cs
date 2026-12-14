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
    private readonly bool _allowRemoveOverride;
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
        _allowRemoveOverride = allowRemoveOverride;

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

        if (_enumValue is not null && _outcome.Entry?.Definition.Constraint is SecurityPolicyEnumConstraint enumConstraint)
        {
            foreach (string valueId in enumConstraint.AllowedValueIds)
            {
                _enumValue.Items.Add(new ComboBoxItem { Content = EnumDisplayValue(_snapshot.Family, valueId), Tag = valueId });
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
        bool removingOverride = _removeOverride?.IsChecked == true;
        if (pageIndex != 0 || _readbackLocked || (removingOverride
                ? !_allowRemoveOverride || !CanRemoveOverride(_outcome)
                : !_editable))
        {
            return false;
        }

        SecurityPolicyEntryChange change;
        if (_removeOverride?.IsChecked == true)
        {
            if (!_allowRemoveOverride || !CanRemoveOverride(_outcome))
            {
                SetStatus(SecpolStrings.Get("ReadOnlyProperties"));
                return false;
            }

            change = new SecurityPolicyRemoveValueChange(_outcome.EntryId);
        }
        else
        {
            if (!TryBuildValue(out SecurityPolicyValue? value, out string validationText))
            {
                SetStatus(validationText);
                return false;
            }

            change = new SecurityPolicySetValueChange(_outcome.EntryId, value!);
        }

        var changes = new SecurityPolicyChangeSet(
            _snapshot.Family,
            _snapshot.Target,
            _snapshot.Revision,
            ImmutableArray.Create(change));

        using var cancellation = new CancellationTokenSource();
        try
        {
            SecurityPolicyApplyResult result = await _provider.ApplyAsync(changes, cancellation.Token);
            if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
            {
                SecurityPolicyFamilySnapshot latest = await _provider.ReadAsync(
                    new SecurityPolicyReadRequest(_snapshot.Family, _snapshot.Target),
                    cancellation.Token);
                ApplySnapshotToControls(latest, FindOutcome(latest, _outcome.EntryId));
                _snapshotUpdated(latest);
                SetPageDirty(pageIndex, false);
                SetStatus(SecpolStrings.Get("StaleRevisionStatus"));
                return false;
            }

            SecurityPolicyFamilySnapshot? refreshed = null;
            if (result.Wrote || result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
            {
                try
                {
                    refreshed = FindRefreshedSnapshot(result) ?? await _provider.ReadAsync(
                        new SecurityPolicyReadRequest(_snapshot.Family, _snapshot.Target),
                        cancellation.Token);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Log.Warn($"Security Policy readback failed with {error.GetType().Name}.");
                    string? code = (error as SecurityPolicyException)?.NativeErrorCode?.Code
                        ?? result.Error?.NativeErrorCode?.Code;
                    LockOrDiscardAfterUnverifiedReadback(pageIndex, result, code);
                    return false;
                }

                if (refreshed is null || !TryVerifyConfiguredTarget(refreshed, changes, change, out SecurityPolicyEntryReadOutcome verifiedOutcome))
                {
                    Log.Warn("Security Policy readback did not confirm the edited configured target.");
                    LockOrDiscardAfterUnverifiedReadback(pageIndex, result);
                    return false;
                }

                ApplySnapshotToControls(refreshed, verifiedOutcome);
                _snapshotUpdated(refreshed);
            }

            if (result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
            {
                SetPageDirty(pageIndex, false);
                SetStatus(SecpolStrings.Get("ApplySuccess"));
                return true;
            }

            SetStatus(ApplyResultText(result));
            if (result.Wrote)
            {
                SetPageDirty(pageIndex, false);
            }

            return false;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus(SecpolStrings.Get("ApplyCancelled"));
            return false;
        }
        catch (SecurityPolicyException error)
        {
            SetStatus(ApplyErrorText(SecpolStrings.Get("ApplyUnknownFailure"), error.NativeErrorCode?.Code));
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Security Policy apply failed with {error.GetType().Name}.");
            SetStatus(SecpolStrings.Get("ApplyUnknownFailure"));
            return false;
        }
    }

    private static ClassicPropertySheetDefinition CreateDefinition(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        bool allowRemoveOverride)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(outcome);
        string caption = DisplayName(snapshot.Family, outcome);
        ClassicDialogDefinition frame = new(
            SecpolStrings.Format("PropertiesCaptionFormat", caption),
            "BWC Security Policy typed properties sheet",
            330,
            snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit ? 300 : 270,
            [
                Button(1, "SecpolPropertiesOk", SecpolStrings.Get("PropertiesOk"), 152, snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit ? 277 : 247, 52, isDefault: true),
                Button(2, "SecpolPropertiesCancel", SecpolStrings.Get("PropertiesCancel"), 208, snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit ? 277 : 247, 60),
                Button(ApplyButtonId, "SecpolPropertiesApply", SecpolStrings.Get("PropertiesApply"), 272, snapshot.Family == SecurityPolicyFamily.GlobalObjectAccessAudit ? 277 : 247, 52, disabled: true),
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
        SecurityPolicyEntrySnapshot? entry = outcome.Entry;
        bool editable = IsEditable(outcome, family);
        bool firstDefinitionAccountValue = IsFirstDefinitionAccountValue(outcome, family);
        SecurityPolicyValue? initialValue = firstDefinitionAccountValue ? null : CurrentValue(entry);
        string configuredText = entry is null
            ? SecpolValueFormatter.EntryStatus(outcome.Status)
            : SecpolValueFormatter.Configured(entry.Configured, family, outcome.EntryId);
        string effectiveText = entry is null
            ? SecpolValueFormatter.EntryStatus(outcome.Status)
            : SecpolValueFormatter.Effective(entry.Effective, family, outcome.EntryId);
        string configuredLabel = family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout or SecurityPolicyFamily.BasicAudit or
            SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit or SecurityPolicyFamily.AppLocker
            ? SecpolStrings.Get("LocalGpoOverrideConfiguredValueLabel")
            : SecpolStrings.Get("ConfiguredValueLabel");
        var controls = new List<ClassicControlDefinition>
        {
            Label(5101, "SecpolPropertyConfiguredLabel", configuredLabel, 7, 8, 90, 10),
            Edit(5102, "SecpolPropertyConfiguredValue", configuredLabel, configuredText, 100, 6, 200, 14, readOnly: true),
            Label(5103, "SecpolPropertyEffectiveLabel", SecpolStrings.Get("EffectiveValueLabel"), 7, 26, 90, 10),
            Edit(5104, "SecpolPropertyEffectiveValue", SecpolStrings.Get("EffectiveValueLabel"), effectiveText, 100, 24, 200, 14, readOnly: true),
            Label(5105, "SecpolPropertyConstraintLabel", SecpolStrings.Get("ConstraintLabel"), 7, 44, 90, 10),
            Edit(5106, "SecpolPropertyConstraint", SecpolStrings.Get("ConstraintLabel"), entry is null ? SecpolStrings.Get("Unknown") : ConstraintText(entry.Definition, family), 7, 56, 293, 22, readOnly: true, multiline: true),
        };

        if (entry is null)
        {
            controls.Add(Label(5107, "SecpolPropertyEditorUnavailable", SecpolStrings.Get("ReadOnlyProperties"), 7, 91, 293, 26, wrap: true));
        }
        else
        {
            AddEditorControls(controls, family, outcome, initialValue, editable);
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
                Checked = false,
                Disabled = !CanRemoveOverride(outcome),
                TabStop = CanRemoveOverride(outcome),
            });
        }

        controls.Add(Label(5108, "SecpolPropertyStatus", editable ? string.Empty : SecpolStrings.Get("ReadOnlyProperties"), 7, globalSacl ? 180 : 154, 293, globalSacl ? 38 : 27, wrap: true));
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
        SecurityPolicyEntryReadOutcome outcome,
        SecurityPolicyValue? currentValue,
        bool editable)
    {
        SecurityPolicyEntrySnapshot entry = outcome.Entry!;
        SecurityPolicyValueKind kind = entry.Definition.ValueKind;
        switch (kind)
        {
            case SecurityPolicyValueKind.Boolean:
                controls.Add(new ClassicControlDefinition(
                    ClassicControlKind.CheckBox,
                    5110,
                    "SecpolPropertyBooleanValue",
                    SecpolStrings.Get("BooleanEditorName"),
                    8,
                    91,
                    292,
                    14)
                {
                    Checked = currentValue is SecurityPolicyBooleanValue { Value: true },
                    Disabled = !editable,
                    TabStop = editable,
                });
                controls.Add(Label(5124, "SecpolPropertyBooleanChoiceLabel", SecpolStrings.Get("NewValueLabel"), 7, 89, 90, 12));
                controls.Add(new ClassicControlDefinition(
                    ClassicControlKind.ComboBox,
                    5125,
                    "SecpolPropertyBooleanChoice",
                    SecpolStrings.Get("BooleanEditorName"),
                    101,
                    86,
                    199,
                    18)
                {
                    Disabled = !editable,
                    TabStop = editable,
                });
                break;
            case SecurityPolicyValueKind.Integer:
                controls.Add(Label(5111, "SecpolPropertyIntegerLabel", SecpolStrings.Get("IntegerEditorName"), 7, 89, 90, 12));
                controls.Add(Edit(
                    5112,
                    "SecpolPropertyIntegerValue",
                    SecpolStrings.Get("IntegerEditorName"),
                    currentValue is SecurityPolicyIntegerValue integer
                        ? integer.Value.ToString(CultureInfo.CurrentCulture)
                        : string.Empty,
                    101,
                    87,
                    199,
                    16,
                    disabled: !editable,
                    tabStop: editable));
                break;
            case SecurityPolicyValueKind.Duration:
                controls.Add(Label(5113, "SecpolPropertyDurationLabel", SecpolStrings.Get("DurationEditorName"), 7, 89, 90, 12));
                controls.Add(Edit(
                    5114,
                    "SecpolPropertyDurationSeconds",
                    SecpolStrings.Get("DurationEditorName"),
                    currentValue is SecurityPolicyDurationValue duration
                        ? duration.Value.TotalSeconds.ToString("0.################", CultureInfo.CurrentCulture)
                        : string.Empty,
                    101,
                    87,
                    199,
                    16,
                    disabled: !editable || currentValue is SecurityPolicyIndefiniteDurationValue,
                    tabStop: editable));
                controls.Add(new ClassicControlDefinition(
                    ClassicControlKind.CheckBox,
                    5115,
                    "SecpolPropertyForever",
                    family == SecurityPolicyFamily.AccountLockout && entry.Definition.Id == "lockout.duration"
                        ? SecpolStrings.Get("LockoutIndefiniteDuration")
                        : SecpolStrings.Get("Forever"),
                    101,
                    107,
                    199,
                    14)
                {
                    Checked = currentValue is SecurityPolicyIndefiniteDurationValue,
                    Disabled = !editable || !AllowsIndefinite(family, entry.Definition),
                    TabStop = editable && AllowsIndefinite(family, entry.Definition),
                });
                break;
            case SecurityPolicyValueKind.Enum:
                controls.Add(Label(5116, "SecpolPropertyEnumLabel", SecpolStrings.Get("EnumEditorName"), 7, 89, 90, 12));
                controls.Add(new ClassicControlDefinition(
                    ClassicControlKind.ComboBox,
                    5117,
                    "SecpolPropertyEnumValue",
                    SecpolStrings.Get("EnumEditorName"),
                    101,
                    86,
                    199,
                    18)
                {
                    Disabled = !editable,
                    TabStop = editable,
                });
                break;
            case SecurityPolicyValueKind.String when family == SecurityPolicyFamily.GlobalObjectAccessAudit:
                controls.Add(Label(5120, "SecpolPropertySaclLabel", SecpolStrings.Get("SaclPreviewLabel"), 7, 88, 293, 12));
                controls.Add(Edit(
                    5121,
                    "SecpolPropertySaclPreview",
                    SecpolStrings.Get("SaclPreviewLabel"),
                    currentValue is SecurityPolicyStringValue sddl ? sddl.Value : "S:",
                    7,
                    101,
                    293,
                    32,
                    readOnly: true,
                    multiline: true));
                controls.Add(Button(5122, "SecpolPropertyEditSacl", SecpolStrings.Get("SaclEdit"), 7, 140, 100, disabled: !editable));
                controls.Add(Button(5123, "SecpolPropertyUndoSacl", SecpolStrings.Get("SaclUndo"), 112, 140, 80, disabled: !editable));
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
            _integerValue.TextChanged += OnEditorChanged;
        }

        if (_durationSeconds is not null)
        {
            _durationSeconds.TextChanged += OnEditorChanged;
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

    private void OnEditorChanged(object sender, RoutedEventArgs args)
    {
        if (!_updatingControls)
        {
            _valueEditorDirty = true;
            SetPageDirty(0, _editable);
        }
    }

    private void OnEditorChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_updatingControls)
        {
            if (ReferenceEquals(sender, _booleanChoice) &&
                IsFirstDefinitionAccountValue(_outcome, _snapshot.Family))
            {
                SetStatus(_booleanChoice?.SelectedItem is ComboBoxItem { Tag: bool }
                    ? string.Empty
                    : SecpolStrings.Get("BooleanChoiceRequired"));
            }

            _valueEditorDirty = true;
            SetPageDirty(0, _editable);
        }
    }

    private void OnForeverChanged(object sender, RoutedEventArgs args)
    {
        if (_durationSeconds is not null)
        {
            _durationSeconds.IsEnabled = _editable && _removeOverride?.IsChecked != true && _forever?.IsChecked != true;
        }

        if (!_updatingControls)
        {
            _valueEditorDirty = true;
            SetPageDirty(0, _editable);
        }
    }

    private void OnRemoveOverrideChanged(object sender, RoutedEventArgs args)
    {
        UpdateEditorEnabledState();
        if (!_updatingControls)
        {
            bool removeOverride = _allowRemoveOverride && _removeOverride?.IsChecked == true && CanRemoveOverride(_outcome);
            if (_booleanChoice is not null)
            {
                SetStatus(removeOverride || _booleanChoice.SelectedItem is ComboBoxItem { Tag: bool }
                    ? string.Empty
                    : SecpolStrings.Get("BooleanChoiceRequired"));
            }

            bool saclChanged = _saclPreview is not null && !string.Equals(_stagedSacl, _initialSacl, StringComparison.Ordinal);
            SetPageDirty(0, removeOverride || _valueEditorDirty || saclChanged);
        }
    }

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

        if (!_updatingControls)
        {
            bool removeOverride = _allowRemoveOverride && _removeOverride?.IsChecked == true && CanRemoveOverride(_outcome);
            SetPageDirty(0, removeOverride || !string.Equals(_stagedSacl, _initialSacl, StringComparison.Ordinal));
            UpdateEditorEnabledState();
        }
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

            bool firstDefinitionAccountValue = IsFirstDefinitionAccountValue(outcome, snapshot.Family);
            SecurityPolicyValue? current = firstDefinitionAccountValue ? null : CurrentValue(entry);
            bool removeOverrideAvailable = _allowRemoveOverride && CanRemoveOverride(outcome);
            if (_removeOverride is not null)
            {
                _removeOverride.IsChecked = false;
                _removeOverride.IsEnabled = removeOverrideAvailable;
            }

            if (_integerValue is not null)
            {
                _integerValue.Text = current is SecurityPolicyIntegerValue integer
                    ? integer.Value.ToString(CultureInfo.CurrentCulture)
                    : string.Empty;
                _integerValue.IsEnabled = _editable;
            }

            if (_booleanValue is not null)
            {
                bool firstDefinition = firstDefinitionAccountValue;
                _booleanValue.IsThreeState = firstDefinition;
                _booleanValue.IsChecked = firstDefinition
                    ? null
                    : current is SecurityPolicyBooleanValue { Value: true };
                _booleanValue.Visibility = firstDefinition ? Visibility.Collapsed : Visibility.Visible;
                _booleanValue.IsEnabled = _editable && !firstDefinition;
                _booleanValue.IsTabStop = _editable && !firstDefinition;
            }

            if (_booleanChoice is not null)
            {
                bool firstDefinition = firstDefinitionAccountValue;
                bool? selectedValue = firstDefinition
                    ? null
                    : current is SecurityPolicyBooleanValue boolean ? boolean.Value : null;
                _booleanChoice.SelectedIndex = selectedValue switch
                {
                    false => 0,
                    true => 1,
                    null => -1,
                };
                _booleanChoice.Visibility = firstDefinition ? Visibility.Visible : Visibility.Collapsed;
                _booleanChoice.IsEnabled = _editable && firstDefinition;
                _booleanChoice.IsTabStop = _editable && firstDefinition;
            }

            if (_booleanChoiceLabel is not null)
            {
                _booleanChoiceLabel.Visibility = IsFirstDefinitionAccountValue(outcome, snapshot.Family)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }

            if (_durationSeconds is not null)
            {
                _durationSeconds.Text = current is SecurityPolicyDurationValue duration
                    ? duration.Value.TotalSeconds.ToString("0.################", CultureInfo.CurrentCulture)
                    : string.Empty;
                _durationSeconds.IsEnabled = _editable && current is not SecurityPolicyIndefiniteDurationValue;
            }

            if (_forever is not null)
            {
                _forever.IsChecked = current is SecurityPolicyIndefiniteDurationValue;
                _forever.IsEnabled = _editable && entry is not null && AllowsIndefinite(snapshot.Family, entry.Definition);
            }

            if (_enumValue is not null)
            {
                string? currentId = current is SecurityPolicyEnumValue choice ? choice.ValueId : null;
                _enumValue.SelectedIndex = currentId is null
                    ? -1
                    : Enumerable.Range(0, _enumValue.Items.Count)
                        .FirstOrDefault(index => _enumValue.Items[index] is ComboBoxItem item &&
                            string.Equals(item.Tag as string, currentId, StringComparison.Ordinal), -1);
                _enumValue.IsEnabled = _editable;
            }

            if (_saclPreview is not null)
            {
                _initialSacl = current is SecurityPolicyStringValue { Value.Length: > 0 } sddl ? sddl.Value : "S:";
                _stagedSacl = _initialSacl;
                _saclPreview.Text = _stagedSacl;
            }

            string status = _editable ? string.Empty : SecpolStrings.Get("ReadOnlyProperties");
            if (IsFirstDefinitionAccountValue(outcome, snapshot.Family) &&
                entry?.Definition.ValueKind == SecurityPolicyValueKind.Boolean)
            {
                status = SecpolStrings.Get("BooleanChoiceRequired");
            }

            if (entry?.Definition.Constraint is SecurityPolicyUnknownValueConstraint)
            {
                status = SecpolStrings.Get("NoKnownConstraints");
            }

            SetStatus(status);
        }
        finally
        {
            _updatingControls = false;
            UpdateEditorEnabledState();
        }
    }

    private void LockOrDiscardAfterUnverifiedReadback(
        int pageIndex,
        SecurityPolicyApplyResult result,
        string? code = null)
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
            SetPageDirty(pageIndex, false);
        }

        SetStatus(ApplyErrorText(message, code ?? result.Error?.NativeErrorCode?.Code));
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
                if (IsFirstDefinitionAccountValue(_outcome, _snapshot.Family))
                {
                    if (_booleanChoice?.SelectedItem is not ComboBoxItem { Tag: bool selectedValue })
                    {
                        errorText = SecpolStrings.Get("BooleanChoiceRequired");
                        return false;
                    }

                    value = new SecurityPolicyBooleanValue(selectedValue);
                    return true;
                }

                if (_booleanValue?.IsChecked is not bool checkedValue)
                {
                    errorText = SecpolStrings.Get("BooleanChoiceRequired");
                    return false;
                }

                value = new SecurityPolicyBooleanValue(checkedValue);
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

                if (_durationSeconds is null ||
                    !long.TryParse(_durationSeconds.Text, NumberStyles.None, CultureInfo.CurrentCulture, out long seconds) ||
                    seconds < 0 ||
                    seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
                {
                    errorText = SecpolStrings.Get("ValueMustBeDuration");
                    return false;
                }

                TimeSpan duration = TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond);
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

    private static bool IsEditable(SecurityPolicyEntryReadOutcome outcome, SecurityPolicyFamily family)
    {
        if (outcome.Entry is not { } entry || entry.Definition.Constraint is SecurityPolicyUnknownValueConstraint)
        {
            return false;
        }

        bool configuredReadable = entry.Configured.Status is SecurityPolicyConfiguredValueStatus.Configured or
            SecurityPolicyConfiguredValueStatus.NotConfigured;
        if (family is SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit)
        {
            if (!configuredReadable)
            {
                return false;
            }
        }
        else if (outcome.Status != SecurityPolicyEntryReadStatus.Read)
        {
            return false;
        }

        if (IsFirstDefinitionAccountValue(outcome, family))
        {
            return true;
        }

        SecurityPolicyValue? current = CurrentValue(entry);
        if (current is null)
        {
            return ((family is SecurityPolicyFamily.BasicAudit or SecurityPolicyFamily.AdvancedAudit) &&
                    entry.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured &&
                    entry.Definition.ValueKind == SecurityPolicyValueKind.Enum &&
                    entry.Definition.Constraint is SecurityPolicyEnumConstraint { AllowedValueIds.IsDefaultOrEmpty: false }) ||
                family == SecurityPolicyFamily.GlobalObjectAccessAudit &&
                    entry.Definition.ValueKind == SecurityPolicyValueKind.String &&
                    entry.Definition.Constraint is SecurityPolicyStringConstraint;
        }

        bool typeMatches = current is not null && entry.Definition.ValueKind switch
        {
            SecurityPolicyValueKind.Boolean => current is SecurityPolicyBooleanValue,
            SecurityPolicyValueKind.Integer => current is SecurityPolicyIntegerValue,
            SecurityPolicyValueKind.Duration => current is SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue,
            SecurityPolicyValueKind.Enum => current is SecurityPolicyEnumValue,
            SecurityPolicyValueKind.String => current is SecurityPolicyStringValue,
            _ => false,
        };
        if (!typeMatches)
        {
            return false;
        }

        return entry.Definition.ValueKind switch
        {
            SecurityPolicyValueKind.Boolean => entry.Definition.Constraint is SecurityPolicyUnconstrainedValue,
            SecurityPolicyValueKind.Integer => entry.Definition.Constraint is SecurityPolicyUnconstrainedValue or SecurityPolicyIntegerConstraint,
            SecurityPolicyValueKind.Duration => entry.Definition.Constraint is SecurityPolicyUnconstrainedValue or SecurityPolicyDurationConstraint,
            SecurityPolicyValueKind.Enum => entry.Definition.Constraint is SecurityPolicyEnumConstraint { AllowedValueIds.IsDefaultOrEmpty: false },
            SecurityPolicyValueKind.String => entry.Definition.Constraint is SecurityPolicyStringConstraint,
            _ => false,
        };
    }

    private static bool IsFirstDefinitionAccountValue(
        SecurityPolicyEntryReadOutcome outcome,
        SecurityPolicyFamily family)
    {
        SecurityPolicyEntrySnapshot? entry = outcome.Entry;
        if (outcome.Status != SecurityPolicyEntryReadStatus.Read ||
            entry is null ||
            !string.Equals(entry.Definition.Id, outcome.EntryId, StringComparison.Ordinal) ||
            entry.Configured.Status != SecurityPolicyConfiguredValueStatus.NotConfigured ||
            entry.Configured.Value is not null)
        {
            return false;
        }

        string id = outcome.EntryId;
        bool supportedKnownSamBoolean =
            (family == SecurityPolicyFamily.AccountPassword &&
                id is ("password.complexity" or "password.reversible-encryption") ||
             family == SecurityPolicyFamily.AccountLockout &&
                id == "lockout.allow-administrator-lockout") &&
            entry.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Available &&
            entry.Effective.Value is SecurityPolicyBooleanValue;
        bool unresolvedEffective = entry.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Unknown &&
            entry.Effective.Value is null;
        if (!supportedKnownSamBoolean && !unresolvedEffective)
        {
            return false;
        }

        bool supportedBoolean = family switch
        {
            SecurityPolicyFamily.AccountPassword => id is
                "password.complexity" or
                "password.reversible-encryption" or
                "password.relax-minimum-length-limits",
            SecurityPolicyFamily.AccountLockout => id == "lockout.allow-administrator-lockout",
            _ => false,
        };
        if (supportedBoolean)
        {
            return entry.Definition.ValueKind == SecurityPolicyValueKind.Boolean &&
                entry.Definition.Constraint is SecurityPolicyUnconstrainedValue;
        }

        return family == SecurityPolicyFamily.AccountPassword &&
            id == "password.minimum-length-audit" &&
            entry.Definition.ValueKind == SecurityPolicyValueKind.Integer &&
            entry.Definition.Constraint is SecurityPolicyIntegerConstraint { Minimum: 1, Maximum: 128 };
    }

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
        bool firstDefinitionBoolean = IsFirstDefinitionAccountValue(_outcome, _snapshot.Family);
        if (_integerValue is not null)
        {
            _integerValue.IsEnabled = enabled;
        }

        if (_booleanValue is not null)
        {
            _booleanValue.IsEnabled = enabled && !firstDefinitionBoolean;
            _booleanValue.IsTabStop = enabled && !firstDefinitionBoolean;
        }

        if (_removeOverride is not null)
        {
            bool canRemove = !_readbackLocked && _allowRemoveOverride && CanRemoveOverride(_outcome);
            _removeOverride.IsEnabled = canRemove;
            _removeOverride.IsTabStop = canRemove;
        }

        if (_durationSeconds is not null)
        {
            _durationSeconds.IsEnabled = enabled && _forever?.IsChecked != true;
        }

        if (_forever is not null)
        {
            _forever.IsEnabled = enabled && _outcome.Entry is { } entry && AllowsIndefinite(_snapshot.Family, entry.Definition);
        }

        if (_enumValue is not null)
        {
            _enumValue.IsEnabled = enabled;
        }

        if (_booleanChoice is not null)
        {
            _booleanChoice.IsEnabled = enabled && firstDefinitionBoolean;
            _booleanChoice.IsTabStop = enabled && firstDefinitionBoolean;
        }

        if (_editSacl is not null)
        {
            _editSacl.IsEnabled = enabled;
        }

        if (_undoSacl is not null)
        {
            _undoSacl.IsEnabled = enabled && !string.Equals(_stagedSacl, _initialSacl, StringComparison.Ordinal);
        }
    }

    private static bool CanRemoveOverride(SecurityPolicyEntryReadOutcome outcome) =>
        outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured;

    private static bool AllowsIndefinite(SecurityPolicyFamily family, SecurityPolicyEntryDefinition definition) =>
        definition.Constraint is SecurityPolicyUnconstrainedValue or SecurityPolicyDurationConstraint { Maximum: null } ||
        AccountPolicyProvider.AllowsIndefiniteDuration(family, definition.Id);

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

        string minText = range.Minimum?.ToString("g", CultureInfo.CurrentCulture) ?? SecpolStrings.Get("DurationConstraintMinimum");
        string maxText = range.Maximum?.ToString("g", CultureInfo.CurrentCulture) ?? SecpolStrings.Get("DurationConstraintMaximum");
        errorText = SecpolStrings.Format("DurationRangeErrorFormat", minText, maxText);
        return false;
    }

    private static string ConstraintText(SecurityPolicyEntryDefinition definition, SecurityPolicyFamily family) => definition.Constraint switch
    {
        SecurityPolicyUnknownValueConstraint => SecpolStrings.Get("NoKnownConstraints"),
        SecurityPolicyUnconstrainedValue => SecpolStrings.Get("UnconstrainedDescription"),
        SecurityPolicyIntegerConstraint range => SecpolStrings.Format(
            "IntegerConstraintFormat",
            range.Minimum?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("IntegerConstraintMinimum"),
            range.Maximum?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("IntegerConstraintMaximum")),
        SecurityPolicyDurationConstraint range => SecpolStrings.Format(
            "DurationConstraintFormat",
            range.Minimum?.ToString("g", CultureInfo.CurrentCulture) ?? SecpolStrings.Get("DurationConstraintMinimum"),
            range.Maximum?.ToString("g", CultureInfo.CurrentCulture) ?? SecpolStrings.Get("DurationConstraintMaximum")),
        SecurityPolicyEnumConstraint choices => SecpolStrings.Format(
            "EnumConstraintFormat",
            string.Join(", ", choices.AllowedValueIds.Select(valueId => EnumDisplayValue(family, valueId)))),
        SecurityPolicyStringConstraint range => $"{range.MinimumLength} - {range.MaximumLength}",
        SecurityPolicyPrincipalListConstraint range => $"{range.MinimumCount} - {range.MaximumCount}",
        _ => SecpolStrings.Get("NoKnownConstraints"),
    };

    private static SecurityPolicyEntryReadOutcome FindOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))
        ?? new SecurityPolicyEntryReadOutcome(entryId, SecurityPolicyEntryReadStatus.Unknown);

    private static bool TryVerifyConfiguredTarget(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyChangeSet changes,
        SecurityPolicyEntryChange change,
        out SecurityPolicyEntryReadOutcome outcome)
    {
        outcome = null!;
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

        SecurityPolicyEntrySnapshot? entry = match?.Entry;
        if (entry?.Definition is null || !string.Equals(entry.Definition.Id, change.EntryId, StringComparison.Ordinal))
        {
            return false;
        }

        if (change is SecurityPolicyRemoveValueChange)
        {
            if (entry.Configured.Status != SecurityPolicyConfiguredValueStatus.NotConfigured ||
                entry.Configured.Value is not null)
            {
                return false;
            }
        }
        else if (change is SecurityPolicySetValueChange setValue)
        {
            if (entry.Configured.Status != SecurityPolicyConfiguredValueStatus.Configured ||
                entry.Configured.Value is null ||
                entry.Configured.Value.GetType() != setValue.Value.GetType())
            {
                return false;
            }

            bool accountScalar = changes.Family is SecurityPolicyFamily.AccountPassword or SecurityPolicyFamily.AccountLockout &&
                setValue.Value is SecurityPolicyBooleanValue or SecurityPolicyIntegerValue or
                    SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue;
            if (accountScalar && !object.Equals(entry.Configured.Value, setValue.Value))
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        outcome = match!;
        return true;
    }

    private static SecurityPolicyFamilySnapshot? FindRefreshedSnapshot(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty
            ? null
            : result.RefreshedSnapshots.FirstOrDefault(snapshot => snapshot.Family == result.Family && snapshot.Target == result.Target);

    private string ApplyResultText(SecurityPolicyApplyResult result)
    {
        string text = result.Status switch
        {
            SecurityPolicyApplyStatus.ValidationRefused => SecpolStrings.Get("ApplyValidationRefused"),
            SecurityPolicyApplyStatus.AccessDenied => SecpolStrings.Get("ApplyAccessDenied"),
            SecurityPolicyApplyStatus.Cancelled => SecpolStrings.Get("ApplyCancelled"),
            SecurityPolicyApplyStatus.PartialFailure => SecpolStrings.Get(result.Wrote
                ? "ApplyPartialFailure"
                : "ApplyPartialFailureWithoutWrite"),
            _ => SecpolStrings.Get("ApplyUnknownFailure"),
        };

        SecurityPolicyValidationError? validation = result.Validation?.Errors.FirstOrDefault();
        if (validation is not null)
        {
            text = SecpolStrings.Format("ValidationErrorFormat", text, validation.Code.ToString());
        }

        return ApplyErrorText(text, result.Error?.NativeErrorCode?.Code);
    }

    private static string ApplyErrorText(string message, string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? message
            : SecpolStrings.Format("ApplyErrorCodeFormat", message, code);

    private void SetStatus(string message) => SetStaticText(_status, message);

    private static string DisplayName(SecurityPolicyFamily family, SecurityPolicyEntryReadOutcome outcome)
    {
        try
        {
            return family switch
            {
                SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity =>
                    FirewallPolicyProvider.GetDisplayName(outcome.EntryId),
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
            return outcome.EntryId;
        }
    }

    private static string EnumDisplayValue(SecurityPolicyFamily family, string valueId)
    {
        if (family == SecurityPolicyFamily.AppLocker)
        {
            return valueId switch
            {
                "not-configured" => AppLockerStrings.Get("EnforcementNotConfigured"),
                "enforced" => AppLockerStrings.Get("EnforcementEnforced"),
                "audit-only" => AppLockerStrings.Get("EnforcementAuditOnly"),
                _ => valueId,
            };
        }

        return valueId.ToLowerInvariant() switch
        {
            "allow" => SecpolStrings.Get("Allow"),
            "block" => SecpolStrings.Get("Block"),
            "inbound" => SecpolStrings.Get("Inbound"),
            "outbound" => SecpolStrings.Get("Outbound"),
            "none" => SecpolStrings.Get("AuditNone"),
            "unchanged" => SecpolStrings.Get("AuditUnchanged"),
            "success" => SecpolStrings.Get("AuditSuccess"),
            "failure" => SecpolStrings.Get("AuditFailure"),
            "both" => SecpolStrings.Get("AuditBoth"),
            "success-and-failure" => SecpolStrings.Get("AuditSuccessAndFailure"),
            "request" => SecpolStrings.Get("Request"),
            "require" => SecpolStrings.Get("Require"),
            _ => valueId,
        };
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
        string accessibleName,
        string _,
        int x,
        int y,
        int width,
        int height,
        bool readOnly = false,
        bool disabled = false,
        bool multiline = false,
        bool tabStop = false) =>
        new(ClassicControlKind.Edit, id, automationId, accessibleName, x, y, width, height)
        {
            ReadOnly = readOnly,
            Disabled = disabled,
            Multiline = multiline,
            TabStop = tabStop,
        };
}
