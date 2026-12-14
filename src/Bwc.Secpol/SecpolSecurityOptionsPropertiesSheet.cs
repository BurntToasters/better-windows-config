using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using System.Security.Principal;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SecurityOptions;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A row-scoped editor for one captured Security Options policy.</summary>
internal sealed class SecpolSecurityOptionsPropertiesSheet : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private const int RemoveOverrideId = 6401;
    private const int UndoId = 6402;
    private const int ListAddId = 6403;
    private const int ListRemoveId = 6404;
    private const int PrincipalAddId = 6405;
    private const int PrincipalRemoveId = 6406;
    private const int DaclEditId = 6407;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly SecurityOptionsSetting _setting;
    private readonly bool _allowEditing;
    private readonly TextBox _configuredValue;
    private readonly TextBox _effectiveValue;
    private readonly TextBox _displayUnit;
    private readonly TextBlock _status;
    private readonly CheckBox? _booleanValue;
    private readonly ComboBox? _choiceValue;
    private readonly TextBox? _numberOrString;
    private readonly List<CheckBox> _flagValues = [];
    private readonly TextBox? _unknownBits;
    private readonly CheckBox? _emptyList;
    private readonly ListBox? _stringList;
    private readonly TextBox? _newListValue;
    private readonly Button? _addListValue;
    private readonly Button? _removeListValue;
    private readonly ListBox? _principals;
    private readonly Button? _addPrincipal;
    private readonly Button? _removePrincipal;
    private readonly TextBox? _daclPreview;
    private readonly TextBox? _editorVariant;
    private readonly Button? _editDacl;
    private readonly CheckBox _removeOverride;
    private readonly Button _undo;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome _outcome;
    private SecurityPolicyValue? _initialValue;
    private List<string> _stagedStrings = [];
    private List<SecurityPolicyPrincipal> _stagedPrincipals = [];
    private uint _unknownFlagBits;
    private bool _overridePresent;
    private bool _loading;
    private bool _readbackLocked;

    public SecpolSecurityOptionsPropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(CreateDefinition(snapshot, outcome))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _setting = SecurityOptionsPolicyProvider.GetSetting(outcome.EntryId);
        _allowEditing = outcome.Entry is not null &&
            (IsE2EReadOnlyProvider(provider) ||
             ((outcome.Status is SecurityPolicyEntryReadStatus.Read or SecurityPolicyEntryReadStatus.Unknown or SecurityPolicyEntryReadStatus.Denied) &&
              (outcome.Entry.Configured.Status is SecurityPolicyConfiguredValueStatus.Configured or SecurityPolicyConfiguredValueStatus.NotConfigured)));

        _configuredValue = RequireControl<TextBox>("SecpolPropertyConfiguredValue");
        _effectiveValue = RequireControl<TextBox>("SecpolPropertyEffectiveValue");
        _displayUnit = RequireControl<TextBox>("SecpolPropertyDisplayUnit");
        _status = RequireControl<TextBlock>("SecpolPropertyStatus");
        _booleanValue = FindControl<CheckBox>("SecpolPropertyBooleanValue");
        _choiceValue = FindControl<ComboBox>("SecpolPropertyEnumValue");
        _numberOrString = FindControl<TextBox>("SecpolPropertyStringValue");
        _unknownBits = FindControl<TextBox>("SecpolPropertyUnknownBits");
        _emptyList = FindControl<CheckBox>("SecpolPropertyEmptyList");
        _stringList = FindControl<ListBox>("SecpolPropertyStringList");
        _newListValue = FindControl<TextBox>("SecpolPropertyStringListNewValue");
        _addListValue = FindControl<Button>("SecpolPropertyStringListAdd");
        _removeListValue = FindControl<Button>("SecpolPropertyStringListRemove");
        _principals = FindControl<ListBox>("SecpolPropertyPrincipalList");
        _addPrincipal = FindControl<Button>("SecpolPropertyPrincipalAdd");
        _removePrincipal = FindControl<Button>("SecpolPropertyPrincipalRemove");
        _daclPreview = FindControl<TextBox>("SecpolPropertyDaclPreview");
        _editorVariant = FindControl<TextBox>("SecpolPropertyEditorVariant");
        _editDacl = FindControl<Button>("SecpolPropertyEditDacl");
        _removeOverride = RequireControl<CheckBox>("SecpolPropertyRemoveOverride");
        _undo = RequireControl<Button>("SecpolPropertyUndo");

        if (_choiceValue is not null)
        {
            foreach (SecurityOptionsChoice choice in _setting.Choices)
            {
                string caption = SecurityOptionsStrings.Get(choice.ResourceKey);
                var item = new ComboBoxItem { Content = caption, Tag = choice.Value };
                AutomationProperties.SetName(item, caption);
                _choiceValue.Items.Add(item);
            }

            _choiceValue.SelectionChanged += (_, _) => MarkDirty();
        }

        foreach (SecurityOptionsFlag flag in _setting.Flags)
        {
            CheckBox checkBox = RequireControl<CheckBox>("SecpolPropertyFlag_" + flag.Mask.ToString(CultureInfo.InvariantCulture));
            checkBox.Tag = flag.Mask;
            checkBox.Checked += (_, _) => MarkDirty();
            checkBox.Unchecked += (_, _) => MarkDirty();
            _flagValues.Add(checkBox);
        }

        if (_booleanValue is not null)
        {
            _booleanValue.Checked += (_, _) => MarkDirty();
            _booleanValue.Unchecked += (_, _) => MarkDirty();
        }

        if (_numberOrString is not null)
        {
            _numberOrString.TextChanged += (_, _) => MarkDirty();
        }

        if (_emptyList is not null)
        {
            _emptyList.Checked += (_, _) => UpdateEmptyListState();
            _emptyList.Unchecked += (_, _) => UpdateEmptyListState();
        }

        _stringList?.SelectionChanged += (_, _) => UpdateCommandState();
        if (_addListValue is not null)
        {
            _addListValue.Click += OnAddStringClicked;
        }

        if (_removeListValue is not null)
        {
            _removeListValue.Click += OnRemoveStringClicked;
        }

        _principals?.SelectionChanged += (_, _) => UpdateCommandState();
        if (_addPrincipal is not null)
        {
            _addPrincipal.Click += OnAddPrincipalClicked;
        }

        if (_removePrincipal is not null)
        {
            _removePrincipal.Click += OnRemovePrincipalClicked;
        }

        _removeOverride.Checked += (_, _) => MarkDirty();
        _removeOverride.Unchecked += (_, _) => MarkDirty();
        _undo.Click += OnUndoClicked;
        if (_editDacl is not null)
        {
            _editDacl.Click += OnEditDaclClicked;
        }

        LoadOutcome(snapshot, outcome);
    }

    internal bool ReadbackLocked => _readbackLocked;

    protected override void OnApplyCompleted()
    {
        if (_readbackLocked)
        {
            SetPageDirty(PageIndex, false);
            UpdateCommandState();
        }
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (pageIndex != PageIndex || !_allowEditing || _readbackLocked)
        {
            SetStatus(SecurityOptionsStrings.Get("StatusReadOnly"));
            return false;
        }

        SecurityPolicyEntryChange change;
        if (_removeOverride.IsChecked == true)
        {
            change = new SecurityPolicyRemoveValueChange(_outcome.EntryId);
        }
        else if (!TryBuildValue(out SecurityPolicyValue? value))
        {
            SetStatus(SecurityOptionsStrings.Get("StatusInvalidValue"));
            return false;
        }
        else
        {
            change = new SecurityPolicySetValueChange(_outcome.EntryId, value!);
        }

        var changes = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.SecurityOptions,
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
            SetStatus(SecurityOptionsStrings.Get("StatusCancelled"));
            return false;
        }
        catch (SecurityPolicyException error)
        {
            SetStatus(ErrorText(error));
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Security Options apply failed with {error.GetType().Name}.");
            SetStatus(SecurityOptionsStrings.Get("StatusApplyFailed"));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            SecurityPolicyFamilySnapshot? latest = FindRefreshedSnapshot(result);
            if (latest is null)
            {
                (latest, _) = await TryReadLatestAsync(cancellation.Token);
            }

            if (latest is not null)
            {
                _snapshot = latest;
                _snapshotUpdated(latest);
                LoadOutcome(latest, FindOutcome(latest, _outcome.EntryId));
            }

            SetStatus(SecurityOptionsStrings.Get("StatusStale"));
            return false;
        }

        bool verifyReadback = result.Wrote ||
            result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;
        if (!verifyReadback)
        {
            SetStatus(result.Error is not null ? ErrorText(result.Error) : SecurityOptionsStrings.Get("StatusApplyFailed"));
            return false;
        }

        SecurityPolicyFamilySnapshot? refreshed = FindRefreshedSnapshot(result);
        string? readbackCode = null;
        if (refreshed is null)
        {
            (refreshed, readbackCode) = await TryReadLatestAsync(cancellation.Token);
        }

        SecurityPolicyEntryReadOutcome verifiedOutcome = null!;
        string? configuredCode = null;
        if (refreshed is null ||
            !TryVerifyConfiguredTarget(refreshed, changes, change, out verifiedOutcome, out configuredCode))
        {
            Log.Warn(result.Wrote
                ? "Security Options readback did not confirm the committed configured target."
                : "Security Options readback did not confirm the edited configured target.");
            LockOrDiscardAfterUnverifiedReadback(result, readbackCode ?? configuredCode);
            return false;
        }

        _snapshot = refreshed;
        _snapshotUpdated(refreshed);
        LoadOutcome(refreshed, verifiedOutcome);
        SetPageDirty(pageIndex, false);

        if (result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp)
        {
            SetStatus(SecurityOptionsStrings.Get("StatusApplied"));
            return true;
        }

        SetStatus(result.Error is not null ? ErrorText(result.Error) : SecurityOptionsStrings.Get("StatusApplyFailed"));
        return false;
    }

    private static ClassicPropertySheetDefinition CreateDefinition(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(outcome);
        SecurityOptionsSetting setting = SecurityOptionsPolicyProvider.GetSetting(outcome.EntryId);
        string title = SecurityOptionsStrings.Get(setting.CaptionResourceKey);
        ClassicDialogDefinition frame = new(
            SecpolStrings.Format("PropertiesCaptionFormat", title),
            "BWC Security Options properties sheet",
            440,
            368,
            [
                Button(1, "SecpolPropertiesOk", SecpolStrings.Get("PropertiesOk"), 260, 343, 52, isDefault: true),
                Button(2, "SecpolPropertiesCancel", SecpolStrings.Get("PropertiesCancel"), 316, 343, 60),
                Button(ApplyButtonId, "SecpolPropertiesApply", SecpolStrings.Get("PropertiesApply"), 380, 343, 52, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        var controls = new List<ClassicControlDefinition>
        {
            Label(6601, "SecpolPropertyConfiguredLabel", SecurityOptionsStrings.Get("PropertyConfiguredValueLabel"), 7, 7, 104, 10),
            Edit(6602, "SecpolPropertyConfiguredValue", SecurityOptionsStrings.Get("PropertyConfiguredValueLabel"), 116, 5, 310, 14, readOnly: true),
            Label(6603, "SecpolPropertyEffectiveLabel", SecurityOptionsStrings.Get("PropertyEffectiveValueLabel"), 7, 25, 104, 10),
            Edit(6604, "SecpolPropertyEffectiveValue", SecurityOptionsStrings.Get("PropertyEffectiveValueLabel"), 116, 23, 310, 14, readOnly: true),
            Label(6605, "SecpolPropertyDisplayUnitLabel", SecurityOptionsStrings.Get("DisplayUnitLabel"), 7, 43, 104, 10),
            Edit(6606, "SecpolPropertyDisplayUnit", SecurityOptionsStrings.Get("DisplayUnitLabel"), 116, 41, 310, 14, readOnly: true),
        };

        AddEditorControls(controls, setting, outcome);
        controls.Add(new(ClassicControlKind.CheckBox, RemoveOverrideId, "SecpolPropertyRemoveOverride", SecurityOptionsStrings.Get("RemoveOverride"), 7, 274, 280, 14)
        {
            Checked = false,
            Disabled = outcome.Entry?.Configured.Status != SecurityPolicyConfiguredValueStatus.Configured,
            TabStop = outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured,
        });
        controls.Add(Button(UndoId, "SecpolPropertyUndo", SecurityOptionsStrings.Get("Undo"), 336, 274, 88, disabled: true));
        controls.Add(Label(6607, "SecpolPropertyStatus", string.Empty, 7, 294, 420, 39, wrap: true));

        ClassicDialogDefinition page = new(
            SecpolStrings.Get("PropertiesTab"),
            "BWC Security Options typed editor page",
            432,
            338,
            controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        return new ClassicPropertySheetDefinition(frame,
            [new ClassicPropertySheetPageDefinition(SecpolStrings.Get("PropertiesTab"), page, 7, 24)]);
    }

    private static void AddEditorControls(
        ICollection<ClassicControlDefinition> controls,
        SecurityOptionsSetting setting,
        SecurityPolicyEntryReadOutcome outcome)
    {
        int y = 65;
        bool editable = outcome.Entry is not null;
        switch (setting.EditorKind)
        {
            case SecurityOptionsEditorKind.Boolean:
                controls.Add(new(ClassicControlKind.CheckBox, 6610, "SecpolPropertyBooleanValue", SecurityOptionsStrings.Get("BooleanValueLabel"), 116, y, 300, 14)
                {
                    Checked = false,
                    Disabled = !editable,
                    TabStop = true,
                });
                break;
            case SecurityOptionsEditorKind.Choice:
                controls.Add(Label(6611, "SecpolPropertyEnumValueLabel", SecurityOptionsStrings.Get("ChoiceValueLabel"), 7, y + 2, 104, 10));
                controls.Add(new(ClassicControlKind.ComboBox, 6612, "SecpolPropertyEnumValue", SecurityOptionsStrings.Get("ChoiceValueLabel"), 116, y, 310, 90)
                {
                    Disabled = !editable,
                    TabStop = true,
                });
                break;
            case SecurityOptionsEditorKind.Integer:
                controls.Add(Label(6613, "SecpolPropertyStringValueLabel", SecurityOptionsStrings.Get("IntegerValueLabel"), 7, y + 2, 104, 10));
                controls.Add(Edit(6614, "SecpolPropertyStringValue", SecurityOptionsStrings.Get("IntegerValueLabel"), 116, y, 190, 14, disabled: !editable, tabStop: true));
                break;
            case SecurityOptionsEditorKind.Flags:
                controls.Add(Label(6615, "SecpolPropertyFlagsLabel", SecurityOptionsStrings.Get("FlagsLabel"), 7, y + 2, 104, 10));
                int flagY = y;
                int id = 6620;
                foreach (SecurityOptionsFlag flag in setting.Flags)
                {
                    controls.Add(new(ClassicControlKind.CheckBox, id++, "SecpolPropertyFlag_" + flag.Mask.ToString(CultureInfo.InvariantCulture),
                        SecurityOptionsStrings.Get(flag.ResourceKey), 116, flagY, 310, 14)
                    {
                        Checked = false,
                        Disabled = !editable,
                        TabStop = true,
                    });
                    flagY += 16;
                }

                controls.Add(Label(6616, "SecpolPropertyUnknownBitsLabel", SecurityOptionsStrings.Get("UnknownBitsLabel"), 7, flagY + 2, 104, 10));
                controls.Add(Edit(6617, "SecpolPropertyUnknownBits", SecurityOptionsStrings.Get("UnknownBitsLabel"), 116, flagY, 160, 14, readOnly: true));
                break;
            case SecurityOptionsEditorKind.Multiline:
                controls.Add(Label(6618, "SecpolPropertyStringValueLabel", SecurityOptionsStrings.Get("StringValueLabel"), 7, y, 104, 10));
                controls.Add(Edit(6619, "SecpolPropertyStringValue", SecurityOptionsStrings.Get("StringValueLabel"), 7, y + 14, 419, 100, disabled: !editable, multiline: true, tabStop: true));
                controls.Add(new(ClassicControlKind.CheckBox, 6620, "SecpolPropertyEmptyList", SecurityOptionsStrings.Get("StringListEmptyList"), 7, y + 118, 300, 14)
                {
                    Disabled = !editable,
                    TabStop = true,
                });
                break;
            case SecurityOptionsEditorKind.String:
                controls.Add(Label(6621, "SecpolPropertyStringValueLabel", SecurityOptionsStrings.Get("StringValueLabel"), 7, y + 2, 104, 10));
                controls.Add(Edit(6622, "SecpolPropertyStringValue", SecurityOptionsStrings.Get("StringValueLabel"), 116, y, 310, 14, disabled: !editable, tabStop: true));
                break;
            case SecurityOptionsEditorKind.StringList:
                controls.Add(Label(6623, "SecpolPropertyStringListLabel", SecurityOptionsStrings.Get("StringListLabel"), 7, y, 104, 10));
                controls.Add(new(ClassicControlKind.ListBox, 6624, "SecpolPropertyStringList", SecurityOptionsStrings.Get("StringListLabel"), 7, y + 14, 306, 100)
                {
                    TabStop = true,
                });
                controls.Add(Edit(6625, "SecpolPropertyStringListNewValue", SecurityOptionsStrings.Get("StringListNewValueLabel"), 7, y + 118, 306, 14, disabled: !editable, tabStop: true));
                controls.Add(Button(ListAddId, "SecpolPropertyStringListAdd", SecurityOptionsStrings.Get("StringListAdd"), 319, y + 118, 52, disabled: !editable));
                controls.Add(Button(ListRemoveId, "SecpolPropertyStringListRemove", SecurityOptionsStrings.Get("StringListRemove"), 373, y + 118, 53, disabled: true));
                break;
            case SecurityOptionsEditorKind.PrincipalList:
                controls.Add(Label(6626, "SecpolPropertyPrincipalListLabel", SecurityOptionsStrings.Get("PrincipalListLabel"), 7, y, 104, 10));
                controls.Add(new(ClassicControlKind.ListBox, 6627, "SecpolPropertyPrincipalList", SecurityOptionsStrings.Get("PrincipalListLabel"), 7, y + 14, 306, 100)
                {
                    TabStop = true,
                });
                controls.Add(Button(PrincipalAddId, "SecpolPropertyPrincipalAdd", SecurityOptionsStrings.Get("PrincipalAdd"), 319, y + 14, 107, disabled: !editable));
                controls.Add(Button(PrincipalRemoveId, "SecpolPropertyPrincipalRemove", SecurityOptionsStrings.Get("PrincipalRemove"), 319, y + 32, 107, disabled: true));
                break;
            case SecurityOptionsEditorKind.SecurityDescriptor:
                controls.Add(Label(6628, "SecpolPropertyDaclPreviewLabel", SecurityOptionsStrings.Get("SecurityDescriptorLabel"), 7, y, 120, 10));
                controls.Add(Edit(6629, "SecpolPropertyDaclPreview", SecurityOptionsStrings.Get("SecurityDescriptorLabel"), 7, y + 14, 419, 100, readOnly: true, multiline: true));
                controls.Add(Button(DaclEditId, "SecpolPropertyEditDacl", SecurityOptionsStrings.Get("EditSecurity"), 319, y + 118, 107, disabled: !editable));
                controls.Add(Label(6630, "SecpolPropertyEditorVariantLabel", SecurityOptionsStrings.Get("EditorTypeLabel"), 7, y + 138, 104, 10));
                controls.Add(Edit(6631, "SecpolPropertyEditorVariant", SecurityOptionsStrings.Get("EditorTypeLabel"), 116, y + 136, 200, 14, readOnly: true));
                break;
            default:
                controls.Add(Label(6632, "SecpolPropertyEditorUnavailable", SecurityOptionsStrings.Get("StatusReadOnly"), 7, y, 419, 30, wrap: true));
                break;
        }
    }

    private void LoadOutcome(SecurityPolicyFamilySnapshot snapshot, SecurityPolicyEntryReadOutcome outcome)
    {
        _snapshot = snapshot;
        _outcome = outcome;
        _loading = true;
        try
        {
            _configuredValue.Text = outcome.Entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Configured(outcome.Entry.Configured, SecurityPolicyFamily.SecurityOptions);
            _effectiveValue.Text = outcome.Entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : FormatEffective(outcome.Entry.Effective);
            _displayUnit.Text = _setting.DisplayUnitResourceKey is not null
                ? SecurityOptionsStrings.Get(_setting.DisplayUnitResourceKey)
                : _setting.DisplayUnit ?? SecpolStrings.Get("NotApplicable");
            _initialValue = CurrentValue(outcome.Entry);
            _overridePresent = outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured;
            _removeOverride.IsChecked = false;

            if (_booleanValue is not null)
            {
                _booleanValue.IsChecked = (_initialValue as SecurityPolicyBooleanValue)?.Value == true;
            }

            if (_choiceValue is not null)
            {
                string? selected = (_initialValue as SecurityPolicyEnumValue)?.ValueId;
                ComboBoxItem? match = _choiceValue.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(item.Tag as string, selected, StringComparison.Ordinal));
                _choiceValue.SelectedItem = match ?? _choiceValue.Items.OfType<ComboBoxItem>().FirstOrDefault();
            }

            if (_numberOrString is not null)
            {
                _numberOrString.Text = _setting.EditorKind switch
                {
                    SecurityOptionsEditorKind.Integer when _initialValue is SecurityPolicyIntegerValue integer =>
                        integer.Value.ToString(CultureInfo.InvariantCulture),
                    SecurityOptionsEditorKind.String => (_initialValue as SecurityPolicyStringValue)?.Value ?? string.Empty,
                    SecurityOptionsEditorKind.Multiline => MultiLineText(_initialValue),
                    _ => string.Empty,
                };
            }

            if (_emptyList is not null)
            {
                _emptyList.IsChecked = _initialValue is SecurityPolicyStringListValue { Values.IsEmpty: true };
            }

            if (_setting.EditorKind == SecurityOptionsEditorKind.Flags)
            {
                uint raw = _initialValue is SecurityPolicyIntegerValue integer && integer.Value is >= 0 and <= uint.MaxValue
                    ? (uint)integer.Value
                    : 0;
                uint knownMask = 0;
                foreach (SecurityOptionsFlag flag in _setting.Flags)
                {
                    knownMask |= flag.Mask;
                    RequireControl<CheckBox>("SecpolPropertyFlag_" + flag.Mask.ToString(CultureInfo.InvariantCulture)).IsChecked =
                        (raw & flag.Mask) == flag.Mask;
                }

                _unknownFlagBits = raw & ~knownMask;
                if (_unknownBits is not null)
                {
                    _unknownBits.Text = "0x" + _unknownFlagBits.ToString("X8", CultureInfo.InvariantCulture);
                }
            }

            _stagedStrings = (_initialValue as SecurityPolicyStringListValue)?.Values.ToList() ?? [];
            PopulateStringList();
            _stagedPrincipals = (_initialValue as SecurityPolicyPrincipalListValue)?.Principals.ToList() ?? [];
            PopulatePrincipals();
            if (_daclPreview is not null)
            {
                _daclPreview.Text = (_initialValue as SecurityPolicyStringValue)?.Value ?? string.Empty;
            }

            if (_editorVariant is not null)
            {
                _editorVariant.Text = SecurityOptionsStrings.Get("SecurityDescriptorVariant");
            }

            _status.Text = _allowEditing ? string.Empty : SecurityOptionsStrings.Get("StatusReadOnly");
            SetPageDirty(PageIndex, false);
        }
        finally
        {
            _loading = false;
        }

        UpdateCommandState();
    }

    private bool TryBuildValue(out SecurityPolicyValue? value)
    {
        value = null;
        if (_setting.EditorKind == SecurityOptionsEditorKind.Boolean && _booleanValue is not null)
        {
            value = new SecurityPolicyBooleanValue(_booleanValue.IsChecked == true);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Choice &&
            _choiceValue?.SelectedItem is ComboBoxItem choice && choice.Tag is string choiceValue)
        {
            value = new SecurityPolicyEnumValue(choiceValue);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Integer && _numberOrString is not null &&
            long.TryParse(_numberOrString.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long integer))
        {
            value = new SecurityPolicyIntegerValue(integer);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Flags)
        {
            uint raw = _unknownFlagBits;
            foreach ((SecurityOptionsFlag flag, CheckBox control) in _setting.Flags.Zip(_flagValues))
            {
                if (control.IsChecked == true)
                {
                    raw |= flag.Mask;
                }
            }

            value = new SecurityPolicyIntegerValue(raw);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Multiline && _numberOrString is not null)
        {
            string[] lines = _emptyList?.IsChecked == true ? [] : SplitLines(_numberOrString.Text);
            value = new SecurityPolicyStringListValue(lines);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.String && _numberOrString is not null)
        {
            value = new SecurityPolicyStringValue(_numberOrString.Text);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.StringList)
        {
            value = new SecurityPolicyStringListValue(_stagedStrings);
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.PrincipalList)
        {
            value = new SecurityPolicyPrincipalListValue(_stagedPrincipals.ToImmutableArray());
            return true;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.SecurityDescriptor && _daclPreview is not null &&
            !string.IsNullOrWhiteSpace(_daclPreview.Text))
        {
            value = new SecurityPolicyStringValue(_daclPreview.Text);
            return true;
        }

        return false;
    }

    private SecurityPolicyValue? CurrentEditorValue()
    {
        if (_setting.EditorKind == SecurityOptionsEditorKind.SecurityDescriptor)
        {
            return _daclPreview is null ? null : new SecurityPolicyStringValue(_daclPreview.Text);
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Boolean)
        {
            return new SecurityPolicyBooleanValue(_booleanValue?.IsChecked == true);
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Choice)
        {
            return _choiceValue?.SelectedItem is ComboBoxItem item && item.Tag is string value
                ? new SecurityPolicyEnumValue(value)
                : null;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Integer)
        {
            return _numberOrString is not null &&
                long.TryParse(_numberOrString.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long integer)
                ? new SecurityPolicyIntegerValue(integer)
                : null;
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Flags)
        {
            uint raw = _unknownFlagBits;
            foreach ((SecurityOptionsFlag flag, CheckBox control) in _setting.Flags.Zip(_flagValues))
            {
                if (control.IsChecked == true)
                {
                    raw |= flag.Mask;
                }
            }

            return new SecurityPolicyIntegerValue(raw);
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.Multiline)
        {
            return new SecurityPolicyStringListValue(_emptyList?.IsChecked == true ? [] : SplitLines(_numberOrString?.Text ?? string.Empty));
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.String)
        {
            return new SecurityPolicyStringValue(_numberOrString?.Text ?? string.Empty);
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.StringList)
        {
            return new SecurityPolicyStringListValue(_stagedStrings);
        }

        if (_setting.EditorKind == SecurityOptionsEditorKind.PrincipalList)
        {
            return new SecurityPolicyPrincipalListValue(_stagedPrincipals.ToImmutableArray());
        }

        return null;
    }

    private SecurityPolicyValue? CurrentValue(SecurityPolicyEntrySnapshot? entry)
    {
        if (entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } configured })
        {
            return configured;
        }

        if (entry?.Effective is { Availability: SecurityPolicyEffectiveValueAvailability.Available, Value: { } effective })
        {
            return effective;
        }

        return DefaultValue();
    }

    private SecurityPolicyValue DefaultValue() => _setting.EditorKind switch
    {
        SecurityOptionsEditorKind.Boolean => new SecurityPolicyBooleanValue(false),
        SecurityOptionsEditorKind.Integer or SecurityOptionsEditorKind.Flags => new SecurityPolicyIntegerValue(0),
        SecurityOptionsEditorKind.Choice when !_setting.Choices.IsDefaultOrEmpty => new SecurityPolicyEnumValue(_setting.Choices[0].Value),
        SecurityOptionsEditorKind.Choice => new SecurityPolicyEnumValue(string.Empty),
        SecurityOptionsEditorKind.Multiline or SecurityOptionsEditorKind.StringList => new SecurityPolicyStringListValue([]),
        SecurityOptionsEditorKind.PrincipalList => new SecurityPolicyPrincipalListValue(ImmutableArray<SecurityPolicyPrincipal>.Empty),
        SecurityOptionsEditorKind.SecurityDescriptor or SecurityOptionsEditorKind.String => new SecurityPolicyStringValue(string.Empty),
        _ => new SecurityPolicyStringValue(string.Empty),
    };

    private void MarkDirty()
    {
        if (_loading)
        {
            return;
        }

        SetPageDirty(PageIndex, _removeOverride.IsChecked == true || !ValuesEqual(_initialValue, CurrentEditorValue()));
        UpdateCommandState();
    }

    private void UpdateEmptyListState()
    {
        if (_loading)
        {
            return;
        }

        if (_numberOrString is not null && _setting.EditorKind == SecurityOptionsEditorKind.Multiline)
        {
            _numberOrString.IsEnabled = _allowEditing && _emptyList?.IsChecked != true && _removeOverride.IsChecked != true;
        }

        MarkDirty();
    }

    private void OnAddStringClicked(object sender, RoutedEventArgs args)
    {
        if (!_allowEditing || _newListValue is null)
        {
            return;
        }

        _stagedStrings.Add(_newListValue.Text);
        _newListValue.Text = string.Empty;
        PopulateStringList();
        MarkDirty();
    }

    private void OnRemoveStringClicked(object sender, RoutedEventArgs args)
    {
        if (_stringList?.SelectedItem is not ListBoxItem { Tag: int index } || index < 0 || index >= _stagedStrings.Count)
        {
            return;
        }

        _stagedStrings.RemoveAt(index);
        PopulateStringList();
        MarkDirty();
    }

    private void PopulateStringList()
    {
        if (_stringList is null)
        {
            return;
        }

        _stringList.Items.Clear();
        for (int index = 0; index < _stagedStrings.Count; index++)
        {
            string text = _stagedStrings[index];
            var item = new ListBoxItem
            {
                Content = text.Length == 0 ? SecurityOptionsStrings.Get("EmptyStringItem") : text,
                Tag = index,
            };
            AutomationProperties.SetName(item, text.Length == 0 ? SecurityOptionsStrings.Get("EmptyStringItem") : text);
            AutomationProperties.SetAutomationId(item, "SecpolPropertyStringListItem_" + index.ToString(CultureInfo.InvariantCulture));
            _stringList.Items.Add(item);
        }

        UpdateCommandState();
    }

    private void OnAddPrincipalClicked(object sender, RoutedEventArgs args)
    {
        if (!TryGetMountedChildDialogOwner(out nint pickerOwner))
        {
            SetStatus(SecurityOptionsStrings.Get("StatusPickerUnavailable"));
            return;
        }

        DirectoryObjectPickerResult result = SecurityOptionsPrincipalPicker.Show(pickerOwner);
        if (result.Outcome == DirectoryObjectPickerOutcome.Unavailable ||
            result.Outcome == DirectoryObjectPickerOutcome.Selected && result.Selections.IsDefaultOrEmpty)
        {
            SetStatus(SecurityOptionsStrings.Get("StatusPickerUnavailable"));
            return;
        }

        if (result.Outcome != DirectoryObjectPickerOutcome.Selected || result.Selections.IsDefaultOrEmpty)
        {
            SetStatus(SecurityOptionsStrings.Get("StatusPickerCancelled"));
            return;
        }

        int added = 0;
        int duplicates = 0;
        foreach (DirectoryObjectPickerSelection selection in result.Selections)
        {
            if (string.IsNullOrWhiteSpace(selection.ObjectSid))
            {
                SetStatus(SecurityOptionsStrings.Get("StatusPickerUnavailable"));
                return;
            }

            string sid;
            try
            {
                sid = new SecurityIdentifier(selection.ObjectSid).Value;
            }
            catch (ArgumentException)
            {
                SetStatus(SecurityOptionsStrings.Get("StatusPickerUnavailable"));
                return;
            }

            if (_stagedPrincipals.Any(principal => SidEquals(principal.Sid, sid)))
            {
                duplicates++;
                continue;
            }

            string? label = selection.Upn ?? selection.Name;
            _stagedPrincipals.Add(new SecurityPolicyPrincipal(sid) { DisplayName = label });
            added++;
        }

        PopulatePrincipals();
        MarkDirty();
        SetStatus(string.Format(CultureInfo.CurrentCulture, SecurityOptionsStrings.Get("StatusAdded"), added, duplicates));
    }

    private void OnRemovePrincipalClicked(object sender, RoutedEventArgs args)
    {
        SecurityPolicyPrincipal? principal = (_principals?.SelectedItem as ListBoxItem)?.Tag as SecurityPolicyPrincipal;
        if (principal is null)
        {
            return;
        }

        int index = _stagedPrincipals.FindIndex(candidate => SidEquals(candidate.Sid, principal.Sid));
        if (index >= 0)
        {
            _stagedPrincipals.RemoveAt(index);
            PopulatePrincipals();
            MarkDirty();
            SetStatus(SecurityOptionsStrings.Get("StatusRemoved"));
        }
    }

    private void PopulatePrincipals()
    {
        if (_principals is null)
        {
            return;
        }

        _principals.Items.Clear();
        foreach (SecurityPolicyPrincipal principal in _stagedPrincipals)
        {
            string label = SecpolValueFormatter.PrincipalLabel(principal, _stagedPrincipals);
            var item = new ListBoxItem { Content = label, Tag = principal };
            AutomationProperties.SetName(item, label);
            AutomationProperties.SetAutomationId(item, "SecpolPropertyPrincipal_" + principal.Sid.Replace('-', '_'));
            _principals.Items.Add(item);
        }

        UpdateCommandState();
    }

    private void OnEditDaclClicked(object sender, RoutedEventArgs args)
    {
        if (_daclPreview is null || string.IsNullOrWhiteSpace(_daclPreview.Text))
        {
            SetStatus(SecurityOptionsStrings.Get("StatusDaclUnavailable"));
            return;
        }

        if (!TryGetMountedChildDialogOwner(out nint editorOwner))
        {
            SetStatus(SecurityOptionsStrings.Get("StatusDaclUnavailable"));
            return;
        }

        string? edited;
        try
        {
            edited = SecurityOptionsDaclPicker.Show(
                editorOwner,
                SecurityOptionsStrings.Get(_setting.CaptionResourceKey),
                _daclPreview.Text,
                _setting.EntryId);
        }
        catch (Win32Exception error)
        {
            SetStatus(string.Format(CultureInfo.CurrentCulture, SecurityOptionsStrings.Get("StatusDaclFailed"), error.NativeErrorCode));
            return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"The detached Security Options DACL editor failed with {error.GetType().Name}.");
            SetStatus(SecurityOptionsStrings.Get("StatusDaclUnavailable"));
            return;
        }
        if (edited is null)
        {
            SetStatus(SecurityOptionsStrings.Get("StatusDaclCancelled"));
            return;
        }

        _daclPreview.Text = edited;
        MarkDirty();
    }

    private bool TryGetMountedChildDialogOwner(out nint owner)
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
        LoadOutcome(_snapshot, _outcome);
        SetStatus(SecurityOptionsStrings.Get("Undo"));
    }

    private void UpdateCommandState()
    {
        if (_loading)
        {
            return;
        }

        bool enabled = _allowEditing && !_readbackLocked && _removeOverride.IsChecked != true;
        if (_booleanValue is not null)
        {
            _booleanValue.IsEnabled = enabled;
        }

        if (_choiceValue is not null)
        {
            _choiceValue.IsEnabled = enabled;
        }

        if (_numberOrString is not null)
        {
            _numberOrString.IsEnabled = enabled &&
                (_setting.EditorKind != SecurityOptionsEditorKind.Multiline || _emptyList?.IsChecked != true);
        }

        foreach (CheckBox flag in _flagValues)
        {
            flag.IsEnabled = enabled;
        }

        if (_emptyList is not null)
        {
            _emptyList.IsEnabled = enabled;
        }

        if (_newListValue is not null)
        {
            _newListValue.IsEnabled = enabled;
        }

        if (_addListValue is not null)
        {
            _addListValue.IsEnabled = enabled;
        }

        if (_removeListValue is not null)
        {
            _removeListValue.IsEnabled = enabled && _stringList?.SelectedItem is ListBoxItem;
        }

        if (_addPrincipal is not null)
        {
            _addPrincipal.IsEnabled = enabled;
        }

        if (_removePrincipal is not null)
        {
            _removePrincipal.IsEnabled = enabled && _principals?.SelectedItem is ListBoxItem;
        }

        if (_editDacl is not null)
        {
            _editDacl.IsEnabled = enabled && _initialValue is SecurityPolicyStringValue { Value.Length: > 0 };
        }

        _removeOverride.IsEnabled = _allowEditing && !_readbackLocked && _overridePresent;
        _undo.IsEnabled = !_readbackLocked && (IsPageDirty(PageIndex) || _removeOverride.IsChecked == true);
    }

    private string FormatEffective(SecurityPolicyEffectiveValue effective)
    {
        if (effective.Availability != SecurityPolicyEffectiveValueAvailability.Available || effective.Value is null)
        {
            return SecpolValueFormatter.Effective(effective);
        }

        return FormatValue(effective.Value);
    }

    private string FormatValue(SecurityPolicyValue value) => value switch
    {
        SecurityPolicyEnumValue choice => _setting.Choices.FirstOrDefault(item => item.Value == choice.ValueId) is { } found
            ? SecurityOptionsStrings.Get(found.ResourceKey)
            : choice.ValueId,
        SecurityPolicyIntegerValue integer when _setting.EditorKind == SecurityOptionsEditorKind.Flags =>
            FormatFlags((uint)Math.Clamp(integer.Value, 0, uint.MaxValue)),
        SecurityPolicyStringListValue { Values.IsEmpty: true } => SecpolStrings.Get("EmptyList"),
        SecurityPolicyStringListValue strings => string.Join(", ", strings.Values),
        _ => SecpolValueFormatter.Value(value),
    };

    private string FormatFlags(uint value)
    {
        uint knownMask = 0;
        var names = new List<string>();
        foreach (SecurityOptionsFlag flag in _setting.Flags)
        {
            knownMask |= flag.Mask;
            if ((value & flag.Mask) == flag.Mask)
            {
                names.Add(SecurityOptionsStrings.Get(flag.ResourceKey));
            }
        }

        uint unknown = value & ~knownMask;
        if (unknown != 0)
        {
            names.Add("0x" + unknown.ToString("X8", CultureInfo.InvariantCulture));
        }

        return names.Count == 0 ? SecurityOptionsStrings.Get("NoFlagsSet") : string.Join(", ", names);
    }

    private static string MultiLineText(SecurityPolicyValue? value) => value switch
    {
        SecurityPolicyStringListValue values => string.Join(Environment.NewLine, values.Values),
        SecurityPolicyStringValue text => text.Value,
        _ => string.Empty,
    };

    private static string[] SplitLines(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n', StringSplitOptions.None);

    private static bool ValuesEqual(SecurityPolicyValue? left, SecurityPolicyValue? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        return (left, right) switch
        {
            (SecurityPolicyStringListValue first, SecurityPolicyStringListValue second) =>
                first.Values.SequenceEqual(second.Values, StringComparer.Ordinal),
            (SecurityPolicyPrincipalListValue first, SecurityPolicyPrincipalListValue second) =>
                PrincipalListsEqual(first.Principals, second.Principals),
            _ => Equals(left, right),
        };
    }

    private bool TryVerifyConfiguredTarget(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyChangeSet changes,
        SecurityPolicyEntryChange change,
        out SecurityPolicyEntryReadOutcome outcome,
        out string? configuredCode)
    {
        outcome = null!;
        configuredCode = null;
        if (snapshot.Family != changes.Family || snapshot.Target != changes.Target ||
            snapshot.Entries.IsDefaultOrEmpty)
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

        if (match?.Entry?.Configured.Status is
            SecurityPolicyConfiguredValueStatus.Denied or SecurityPolicyConfiguredValueStatus.Unknown)
        {
            configuredCode = match.Error?.NativeErrorCode?.Code;
        }

        SecurityPolicyEntrySnapshot? entry = match?.Entry;
        if (entry?.Definition is null ||
            !string.Equals(entry.Definition.Id, change.EntryId, StringComparison.Ordinal) ||
            !DefinitionMatches(entry.Definition))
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
                !ValuesEqual(setValue.Value, entry.Configured.Value))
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

    private bool DefinitionMatches(SecurityPolicyEntryDefinition definition)
    {
        SecurityPolicyEntryDefinition? expected = _outcome.Entry?.Definition;
        if (expected is null)
        {
            return false;
        }

        if (definition.Constraint is SecurityPolicyEnumConstraint actual &&
            expected.Constraint is SecurityPolicyEnumConstraint source)
        {
            return string.Equals(definition.Id, expected.Id, StringComparison.Ordinal) &&
                definition.ValueKind == expected.ValueKind &&
                actual.AllowedValueIds.SequenceEqual(source.AllowedValueIds, StringComparer.Ordinal);
        }

        return Equals(definition, expected);
    }

    private void LockOrDiscardAfterUnverifiedReadback(SecurityPolicyApplyResult result, string? code)
    {
        if (result.Wrote)
        {
            LockAfterUnverifiedWrite();
        }
        else
        {
            SetPageDirty(PageIndex, false);
        }

        string message = SecurityOptionsStrings.Get(result.Wrote ? "StatusReadbackFailed" : "StatusApplyFailed");
        SetStatus(ApplyErrorText(message, code ?? result.Error?.NativeErrorCode?.Code));
    }

    private void LockAfterUnverifiedWrite()
    {
        _readbackLocked = true;
        bool wasLoading = _loading;
        _loading = true;
        try
        {
            _removeOverride.IsChecked = false;
        }
        finally
        {
            _loading = wasLoading;
        }

        _configuredValue.Text = SecpolStrings.Get("Unknown");
        _effectiveValue.Text = SecpolStrings.Get("Unknown");
        SetPageDirty(PageIndex, false);
        UpdateCommandState();
    }

    private static string ApplyErrorText(string message, string? code) =>
        string.IsNullOrWhiteSpace(code)
            ? message
            : SecpolStrings.Format("ApplyErrorCodeFormat", message, code);

    private static bool PrincipalListsEqual(
        ImmutableArray<SecurityPolicyPrincipal> left,
        ImmutableArray<SecurityPolicyPrincipal> right) =>
        left.Length == right.Length && left.Zip(right).All(pair =>
            string.Equals(pair.First.Sid, pair.Second.Sid, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(pair.First.UnresolvedName, pair.Second.UnresolvedName, StringComparison.Ordinal));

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

    private static bool IsE2EReadOnlyProvider(ISecurityPolicyProvider provider)
    {
#if BWC_E2E
        return provider is E2ESecpolReadOnlyProvider;
#else
        _ = provider;
        return false;
#endif
    }

    private async Task<(SecurityPolicyFamilySnapshot? Snapshot, string? ErrorCode)> TryReadLatestAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            SecurityPolicyFamilySnapshot snapshot = await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.SecurityOptions, SecurityPolicyTarget.LocalMachine),
                cancellationToken);
            return (snapshot, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Security Options readback failed with {error.GetType().Name}.");
            return (null, (error as SecurityPolicyException)?.NativeErrorCode?.Code);
        }
    }

    private static SecurityPolicyEntryReadOutcome FindOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))
        ?? new SecurityPolicyEntryReadOutcome(entryId, SecurityPolicyEntryReadStatus.Unknown);

    private static SecurityPolicyFamilySnapshot? FindRefreshedSnapshot(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty
            ? null
            : result.RefreshedSnapshots.FirstOrDefault(snapshot => snapshot.Family == result.Family && snapshot.Target == result.Target);

    private static string ErrorText(SecurityPolicyException error) =>
        error.NativeErrorCode is null
            ? error.Message
            : $"{error.Message} ({error.NativeErrorCode.Code})";

    private void SetStatus(string text) => SetStaticText(_status, text);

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

internal static class SecurityOptionsPrincipalPicker
{
#if BWC_E2E
    internal const string FixtureEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_PRINCIPAL_RESULT";
#endif

    internal static DirectoryObjectPickerResult Show(nint ownerHwnd)
    {
#if BWC_E2E
        string? fixture = Environment.GetEnvironmentVariable(FixtureEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fixture))
        {
            if (string.Equals(fixture, "cancel", StringComparison.OrdinalIgnoreCase))
            {
                return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Cancelled, 0, null);
            }

            if (fixture.StartsWith("selected|", StringComparison.OrdinalIgnoreCase))
            {
                string[] parts = fixture["selected|".Length..].Split('|', 2);
                if (parts.Length == 2)
                {
                    return FromFixtureSelection(parts[0], parts[1]);
                }
            }

            return FromFixtureSelection(fixture, fixture);
        }
#endif
        return DirectoryObjectPicker.ShowMultiple(ownerHwnd, Scopes());
    }

#if BWC_E2E
    private static DirectoryObjectPickerResult FromFixtureSelection(string sidText, string name)
    {
        try
        {
            string sid = new SecurityIdentifier(sidText).Value;
            var selection = new DirectoryObjectPickerSelection(name, null, null, null, 0) { ObjectSid = sid };
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Selected, 1, selection)
            {
                Selections = ImmutableArray.Create(selection),
            };
        }
        catch (ArgumentException)
        {
            return new DirectoryObjectPickerResult(DirectoryObjectPickerOutcome.Unavailable, 0, null);
        }
    }
#endif

    private static DirectoryObjectPickerScope[] Scopes()
    {
        const uint targetComputer = 0x00000001;
        const uint uplevelJoinedDomain = 0x00000002;
        const uint downlevelJoinedDomain = 0x00000004;
        const uint enterpriseDomain = 0x00000008;
        const uint globalCatalog = 0x00000010;
        const uint workgroup = 0x00000080;
        const uint userEnteredUplevelScope = 0x00000100;
        const uint userEnteredDownlevelScope = 0x00000200;
        const uint startingScope = 0x00000001;
        const uint filterUsers = 0x00000002;
        const uint filterGroups = 0x00000004 | 0x00000020 | 0x00000080 | 0x00000200;
        const uint filterDownlevel = 0x80000001 | 0x80000002 | 0x80000004 | 0x80020000;
        uint filter = filterUsers | filterGroups;

        // The default filter preselects users and groups, so that a typed group name such as Administrators resolves
        // without the user changing Object Types.
        const uint defaultFilter = 0x00000040 | 0x00000080;
        return
        [
            new DirectoryObjectPickerScope(targetComputer, startingScope | defaultFilter, filter, filter, filter, filterDownlevel),
            new DirectoryObjectPickerScope(
                uplevelJoinedDomain | enterpriseDomain | globalCatalog | userEnteredUplevelScope,
                defaultFilter,
                filter,
                filter,
                filter,
                0),
            new DirectoryObjectPickerScope(
                downlevelJoinedDomain | workgroup | userEnteredDownlevelScope,
                defaultFilter,
                0,
                0,
                0,
                filterDownlevel),
        ];
    }
}

internal static class SecurityOptionsDaclPicker
{
#if BWC_E2E
    internal const string FixtureEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_DACL_RESULT";
#endif

    internal static string? Show(nint ownerHwnd, string objectName, string sddl, string entryId)
    {
#if BWC_E2E
        string? fixture = Environment.GetEnvironmentVariable(FixtureEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fixture))
        {
            if (string.Equals(fixture, "cancel", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                _ = new System.Security.AccessControl.RawSecurityDescriptor(fixture);
                return fixture;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
#endif
        return DetachedDaclEditor.Show(ownerHwnd, objectName, sddl, entryId);
    }
}
