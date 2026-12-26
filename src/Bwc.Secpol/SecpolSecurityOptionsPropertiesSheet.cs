using System.Collections.Immutable;
using System.ComponentModel;
using System.Globalization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SecurityOptions;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Secpol.SecpolDialogControls;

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
    private const int DefineSettingId = 6633;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly SecurityOptionsSetting _setting;
    private readonly TextBox _configuredValue;
    private readonly TextBox _effectiveValue;
    private readonly TextBox _displayUnit;
    private readonly TextBlock _status;
    private readonly CheckBox? _booleanValue;
    private readonly TextBlock? _booleanChoiceLabel;
    private readonly ComboBox? _booleanChoice;
    private readonly ComboBox? _choiceValue;
    private readonly TextBox? _textBox;
    private readonly ClassicEditText? _text;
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
    private readonly Button? _editDacl;
    private readonly CheckBox _removeOverride;
    private readonly CheckBox _defineSetting;
    private readonly Button _undo;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome _outcome;
    private SecurityPolicyValue? _initialValue;
    private List<string> _stagedStrings = [];
    private List<SecurityPolicyPrincipal> _stagedPrincipals = [];
    private uint _unknownFlagBits;
    private bool _valueEdited;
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

        _configuredValue = RequireControl<TextBox>("SecpolPropertyConfiguredValue");
        _effectiveValue = RequireControl<TextBox>("SecpolPropertyEffectiveValue");
        _displayUnit = RequireControl<TextBox>("SecpolPropertyDisplayUnit");
        _status = RequireControl<TextBlock>("SecpolPropertyStatus");
        _booleanValue = FindControl<CheckBox>("SecpolPropertyBooleanValue");
        _choiceValue = FindControl<ComboBox>("SecpolPropertyEnumValue");
        _booleanChoiceLabel = FindControl<TextBlock>("SecpolPropertyBooleanChoiceLabel");
        _booleanChoice = FindControl<ComboBox>("SecpolPropertyBooleanChoice");
        _textBox = FindControl<TextBox>("SecpolPropertyStringValue");
        _text = _textBox is null ? null : new ClassicEditText(_textBox);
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
        _editDacl = FindControl<Button>("SecpolPropertyEditDacl");
        _removeOverride = RequireControl<CheckBox>("SecpolPropertyRemoveOverride");
        _defineSetting = RequireControl<CheckBox>("SecpolPropertyDefineSetting");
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

        if (_booleanChoice is not null)
        {
            _booleanChoice.Items.Add(new ComboBoxItem { Content = SecpolStrings.Get("False"), Tag = false });
            _booleanChoice.Items.Add(new ComboBoxItem { Content = SecpolStrings.Get("True"), Tag = true });
            _booleanChoice.SelectionChanged += (_, _) => MarkDirty();
        }

        if (_textBox is not null)
        {
            _textBox.TextChanged += (_, _) => OnTextChanged();
        }

        if (_emptyList is not null)
        {
            _emptyList.Checked += (_, _) => MarkDirty();
            _emptyList.Unchecked += (_, _) => MarkDirty();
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

        _removeOverride.Checked += (_, _) => RefreshDirty();
        _removeOverride.Unchecked += (_, _) => RefreshDirty();
        _defineSetting.Checked += (_, _) => OnDefineChanged();
        _defineSetting.Unchecked += (_, _) => OnDefineChanged();
        _undo.Click += OnUndoClicked;
        if (_editDacl is not null)
        {
            _editDacl.Click += OnEditDaclClicked;
        }

        LoadOutcome(snapshot, outcome);
    }

    internal bool ReadbackLocked => _readbackLocked;

    private bool OverridePresent => _outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured;

    /// <summary>Only the local policy has to be known. A value in force that Windows denies does not lock the row.</summary>
    private bool CanEdit => !_readbackLocked && _outcome.Entry is { } entry &&
        (IsE2EReadOnlyProvider(_provider) ||
         entry.Configured.Status is SecurityPolicyConfiguredValueStatus.Configured or SecurityPolicyConfiguredValueStatus.NotConfigured);

    /// <summary>
    /// What the permission editor starts with: the shown descriptor, or the one that Windows uses without a value. Null
    /// when Microsoft documents none. A guess would take rights away from accounts that nobody named.
    /// </summary>
    private string? StartingDescriptor => _daclPreview is null ? null
        : _daclPreview.Text.Length > 0 ? _daclPreview.Text
        : _setting.DefaultSecurityDescriptor;

    /// <summary>
    /// True when the value has parts that the user can leave as they are. They come from the value in force while the row is
    /// not defined, and the save writes them too.
    /// </summary>
    private bool EditsParts => _setting.EditorKind is SecurityOptionsEditorKind.Flags or SecurityOptionsEditorKind.Multiline or
        SecurityOptionsEditorKind.StringList or SecurityOptionsEditorKind.PrincipalList or SecurityOptionsEditorKind.SecurityDescriptor;

    protected override void OnApplyCompleted()
    {
        if (_readbackLocked)
        {
            SetPageDirty(PageIndex, false);
        }

        // The sheet re-enables its controls before this callback, so a state set during the apply is refreshed here.
        UpdateCommandState();
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (pageIndex != PageIndex || !CanEdit)
        {
            return false;
        }

        SecurityPolicyEntryChange change;
        if (_removeOverride.IsChecked == true)
        {
            change = new SecurityPolicyRemoveValueChange(_outcome.EntryId);
        }
        else if (EditorValue() is not { } value)
        {
            SetStatus(MissingValueText());
            return false;
        }
        else if (value is SecurityPolicyIntegerValue number && (number.Value < _setting.Minimum || number.Value > _setting.Maximum))
        {
            SetStatus(NumberRangeText());
            return false;
        }
        else
        {
            change = new SecurityPolicySetValueChange(_outcome.EntryId, value)
            {
                StartedFrom = EditsParts ? _outcome.Entry?.Effective : null,
            };
        }

        var changes = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.SecurityOptions,
            SecurityPolicyTarget.LocalMachine,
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
            SecurityPolicyFamilySnapshot? latest = SecpolConfiguredReadback.FindRefreshedSnapshot(result);
            if (latest is null)
            {
                (latest, _) = await TryReadLatestAsync();
            }

            if (latest is not null)
            {
                _snapshotUpdated(latest);
                LoadOutcome(latest, SecpolConfiguredReadback.FindOutcome(latest, _outcome.EntryId));
            }

            SetStatus(latest is null ? SecpolSaveText.Failure(result) : SecpolStrings.Get("StaleRevisionStatus"));
            return false;
        }

        bool saved = result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;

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

        SecurityPolicyEntryReadOutcome verifiedOutcome;
        SecurityPolicyNativeErrorCode? configuredError = null;
        if (refreshed is null ||
            !TryVerifyConfiguredTarget(refreshed, changes, change, out verifiedOutcome, out configuredError))
        {
            Log.Warn("Security Options readback did not confirm the edited configured target.");
            LockOrDiscardAfterUnverifiedReadback(result, readbackError ?? configuredError);
            return false;
        }

        _snapshotUpdated(refreshed);
        LoadOutcome(refreshed, verifiedOutcome);
        SetStatus(saved ? SecpolStrings.Get("ApplySuccess") : SecpolSaveText.Failure(result));
        return saved;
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

        // LoadOutcome fills the controls and turns on the ones that can be used.
        AddEditorControls(controls, setting);
        controls.Add(new(ClassicControlKind.CheckBox, DefineSettingId, "SecpolPropertyDefineSetting", SecurityOptionsStrings.Get("DefineSetting"), 7, 252, 300, 14)
        {
            Disabled = true,
            TabStop = true,
        });
        controls.Add(new(ClassicControlKind.CheckBox, RemoveOverrideId, "SecpolPropertyRemoveOverride", SecurityOptionsStrings.Get("RemoveOverride"), 7, 274, 280, 14)
        {
            Disabled = true,
            TabStop = true,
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
        SecurityOptionsSetting setting)
    {
        int y = 65;
        switch (setting.EditorKind)
        {
            case SecurityOptionsEditorKind.Boolean:
                controls.Add(new(ClassicControlKind.CheckBox, 6610, "SecpolPropertyBooleanValue", SecurityOptionsStrings.Get("BooleanValueLabel"), 116, y, 300, 14)
                {
                    TabStop = true,
                });
                controls.Add(Label(6634, "SecpolPropertyBooleanChoiceLabel", SecurityOptionsStrings.Get("ChoiceValueLabel"), 7, y + 2, 104, 10));
                controls.Add(new(ClassicControlKind.ComboBox, 6635, "SecpolPropertyBooleanChoice", SecurityOptionsStrings.Get("ChoiceValueLabel"), 116, y, 190, 90)
                {
                    TabStop = true,
                });
                break;
            case SecurityOptionsEditorKind.Choice:
                controls.Add(Label(6611, "SecpolPropertyEnumValueLabel", SecurityOptionsStrings.Get("ChoiceValueLabel"), 7, y + 2, 104, 10));
                controls.Add(new(ClassicControlKind.ComboBox, 6612, "SecpolPropertyEnumValue", SecurityOptionsStrings.Get("ChoiceValueLabel"), 116, y, 310, 90)
                {
                    TabStop = true,
                });
                break;
            case SecurityOptionsEditorKind.Integer:
                controls.Add(Label(6613, "SecpolPropertyStringValueLabel", SecurityOptionsStrings.Get("IntegerValueLabel"), 7, y + 2, 104, 10));
                controls.Add(Edit(6614, "SecpolPropertyStringValue", SecurityOptionsStrings.Get("IntegerValueLabel"), 116, y, 190, 14, tabStop: true));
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
                        TabStop = true,
                    });
                    flagY += 16;
                }

                controls.Add(Label(6616, "SecpolPropertyUnknownBitsLabel", SecurityOptionsStrings.Get("UnknownBitsLabel"), 7, flagY + 2, 104, 10));
                controls.Add(Edit(6617, "SecpolPropertyUnknownBits", SecurityOptionsStrings.Get("UnknownBitsLabel"), 116, flagY, 160, 14, readOnly: true));
                break;
            case SecurityOptionsEditorKind.Multiline:
                controls.Add(Label(6618, "SecpolPropertyStringValueLabel", SecurityOptionsStrings.Get("StringValueLabel"), 7, y, 104, 10));
                controls.Add(Edit(6619, "SecpolPropertyStringValue", SecurityOptionsStrings.Get("StringValueLabel"), 7, y + 14, 419, 100, multiline: true, tabStop: true));
                controls.Add(new(ClassicControlKind.CheckBox, 6620, "SecpolPropertyEmptyList", SecurityOptionsStrings.Get("StringListEmptyList"), 7, y + 118, 300, 14)
                {
                    TabStop = true,
                });
                break;
            case SecurityOptionsEditorKind.String:
                controls.Add(Label(6621, "SecpolPropertyStringValueLabel", SecurityOptionsStrings.Get("StringValueLabel"), 7, y + 2, 104, 10));
                controls.Add(Edit(6622, "SecpolPropertyStringValue", SecurityOptionsStrings.Get("StringValueLabel"), 116, y, 310, 14, tabStop: true));
                break;
            case SecurityOptionsEditorKind.StringList:
                controls.Add(Label(6623, "SecpolPropertyStringListLabel", SecurityOptionsStrings.Get("StringListLabel"), 7, y, 104, 10));
                controls.Add(new(ClassicControlKind.ListBox, 6624, "SecpolPropertyStringList", SecurityOptionsStrings.Get("StringListLabel"), 7, y + 14, 306, 100)
                {
                    TabStop = true,
                });
                controls.Add(Edit(6625, "SecpolPropertyStringListNewValue", SecurityOptionsStrings.Get("StringListNewValueLabel"), 7, y + 118, 306, 14, tabStop: true));
                controls.Add(Button(ListAddId, "SecpolPropertyStringListAdd", SecurityOptionsStrings.Get("StringListAdd"), 319, y + 118, 52));
                controls.Add(Button(ListRemoveId, "SecpolPropertyStringListRemove", SecurityOptionsStrings.Get("StringListRemove"), 373, y + 118, 53, disabled: true));
                break;
            case SecurityOptionsEditorKind.PrincipalList:
                controls.Add(Label(6626, "SecpolPropertyPrincipalListLabel", SecurityOptionsStrings.Get("PrincipalListLabel"), 7, y, 104, 10));
                controls.Add(new(ClassicControlKind.ListBox, 6627, "SecpolPropertyPrincipalList", SecurityOptionsStrings.Get("PrincipalListLabel"), 7, y + 14, 306, 100)
                {
                    TabStop = true,
                });
                controls.Add(Button(PrincipalAddId, "SecpolPropertyPrincipalAdd", SecurityOptionsStrings.Get("PrincipalAdd"), 319, y + 14, 107));
                controls.Add(Button(PrincipalRemoveId, "SecpolPropertyPrincipalRemove", SecurityOptionsStrings.Get("PrincipalRemove"), 319, y + 32, 107, disabled: true));
                break;
            case SecurityOptionsEditorKind.SecurityDescriptor:
                controls.Add(Label(6628, "SecpolPropertyDaclPreviewLabel", SecurityOptionsStrings.Get("SecurityDescriptorLabel"), 7, y, 120, 10));
                controls.Add(Edit(6629, "SecpolPropertyDaclPreview", SecurityOptionsStrings.Get("SecurityDescriptorLabel"), 7, y + 14, 419, 100, readOnly: true, multiline: true));
                controls.Add(Button(DaclEditId, "SecpolPropertyEditDacl", SecurityOptionsStrings.Get("EditSecurity"), 319, y + 118, 107));
                break;
            default:
                controls.Add(Label(6632, "SecpolPropertyEditorUnavailable", SecpolStrings.Get("UnsupportedEditor"), 7, y, 419, 30, wrap: true));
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
                : SecpolValueFormatter.Configured(outcome.Entry.Configured, SecurityPolicyFamily.SecurityOptions, outcome.EntryId);
            _effectiveValue.Text = outcome.Entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Effective(outcome.Entry.Effective, SecurityPolicyFamily.SecurityOptions, outcome.EntryId);
            _displayUnit.Text = _setting.DisplayUnitResourceKey is not null
                ? SecurityOptionsStrings.Get(_setting.DisplayUnitResourceKey)
                : _setting.DisplayUnit ?? SecpolStrings.Get("NotApplicable");
            _initialValue = CurrentValue(outcome.Entry);
            _removeOverride.IsChecked = false;
            _defineSetting.IsChecked = OverridePresent;
            _valueEdited = false;

            if (_booleanValue is not null && _booleanChoice is not null && _booleanChoiceLabel is not null)
            {
                // A check box always says yes or no, so an unknown value gets a list without a selection.
                bool known = _initialValue is SecurityPolicyBooleanValue;
                _booleanValue.IsChecked = _initialValue is SecurityPolicyBooleanValue { Value: true };
                _booleanValue.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
                _booleanChoice.SelectedIndex = -1;
                _booleanChoice.Visibility = known ? Visibility.Collapsed : Visibility.Visible;
                _booleanChoiceLabel.Visibility = _booleanChoice.Visibility;
            }

            if (_choiceValue is not null)
            {
                string? selected = (_initialValue as SecurityPolicyEnumValue)?.ValueId;
                _choiceValue.SelectedItem = _choiceValue.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => string.Equals(item.Tag as string, selected, StringComparison.Ordinal));
            }

            _text?.Load(_initialValue switch
            {
                SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
                SecurityPolicyStringListValue lines => string.Join(Environment.NewLine, lines.Values),
                SecurityPolicyStringValue text => text.Value,
                _ => null,
            });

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
                    _unknownBits.Text = _initialValue is null
                        ? string.Empty
                        : "0x" + _unknownFlagBits.ToString("X8", CultureInfo.InvariantCulture);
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

            SetStatus(!CanEdit ? SecpolStrings.Get("LocalPolicyUnreadable")
                : _daclPreview is not null && StartingDescriptor is null ? SecurityOptionsStrings.Get("StatusNoDescriptor")
                : string.Empty);
            SetPageDirty(PageIndex, false);
        }
        finally
        {
            _loading = false;
        }

        UpdateCommandState();
    }

    /// <summary>
    /// The value that the controls show, or null when they show none that can be saved. An empty list and an empty text are
    /// values of their own: the policy then says "nobody" or "nothing".
    /// </summary>
    private SecurityPolicyValue? EditorValue()
    {
        switch (_setting.EditorKind)
        {
            case SecurityOptionsEditorKind.Boolean:
                bool? chosen = _initialValue is SecurityPolicyBooleanValue
                    ? _booleanValue?.IsChecked
                    : (_booleanChoice?.SelectedItem as ComboBoxItem)?.Tag as bool?;
                return chosen is null ? null : new SecurityPolicyBooleanValue(chosen.Value);
            case SecurityOptionsEditorKind.Choice:
                return (_choiceValue?.SelectedItem as ComboBoxItem)?.Tag is string choice
                    ? new SecurityPolicyEnumValue(choice)
                    : null;
            case SecurityOptionsEditorKind.Integer:
                return long.TryParse(_text?.Text, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
                    ? new SecurityPolicyIntegerValue(number)
                    : null;
            case SecurityOptionsEditorKind.Flags:
                uint raw = _unknownFlagBits;
                foreach ((SecurityOptionsFlag flag, CheckBox control) in _setting.Flags.Zip(_flagValues))
                {
                    raw |= control.IsChecked == true ? flag.Mask : 0;
                }

                return new SecurityPolicyIntegerValue(raw);
            case SecurityOptionsEditorKind.Multiline:
                string lines = _text?.Text ?? string.Empty;
                return new SecurityPolicyStringListValue(
                    _emptyList?.IsChecked == true || lines.Length == 0 ? [] : SplitLines(lines));
            case SecurityOptionsEditorKind.String:
                return new SecurityPolicyStringValue(_text?.Text ?? string.Empty);
            case SecurityOptionsEditorKind.StringList:
                return new SecurityPolicyStringListValue(_stagedStrings);
            case SecurityOptionsEditorKind.PrincipalList:
                return new SecurityPolicyPrincipalListValue(_stagedPrincipals.ToImmutableArray());
            case SecurityOptionsEditorKind.SecurityDescriptor:
                return _daclPreview is { Text: { Length: > 0 } descriptor }
                    ? new SecurityPolicyStringValue(descriptor)
                    : null;
            default:
                return null;
        }
    }

    private string MissingValueText() => _setting.EditorKind == SecurityOptionsEditorKind.Integer
        ? NumberRangeText()
        : SecurityOptionsStrings.Get("StatusChooseValue");

    private string NumberRangeText() => string.Format(
        CultureInfo.CurrentCulture,
        SecurityOptionsStrings.Get("StatusNumberRangeFormat"),
        _setting.Minimum,
        _setting.Maximum);

    private static SecurityPolicyValue? CurrentValue(SecurityPolicyEntrySnapshot? entry)
    {
        if (entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } configured })
        {
            return configured;
        }

        if (entry?.Effective is { Availability: SecurityPolicyEffectiveValueAvailability.Available, Value: { } effective })
        {
            return effective;
        }

        // An unknown or denied value has no shown value, so the editors stay empty and nothing is preselected.
        return null;
    }

    /// <summary>
    /// WinUI raises the event of a text that the app put into the box after the app has finished, so only the text itself
    /// can say whether the user changed it.
    /// </summary>
    private void OnTextChanged()
    {
        if (_text?.IsChanged == true || _valueEdited)
        {
            MarkDirty();
        }
    }

    /// <summary>Takes an edit of the value. It defines the setting, so the check box says so.</summary>
    private void MarkDirty()
    {
        if (_loading)
        {
            return;
        }

        _valueEdited = true;
        _loading = true;
        _defineSetting.IsChecked = true;
        _loading = false;
        SetStatus(string.Empty);
        RefreshDirty();
    }

    private void OnDefineChanged()
    {
        if (_loading)
        {
            return;
        }

        if (_defineSetting.IsChecked != true)
        {
            LoadOutcome(_snapshot, _outcome);
            return;
        }

        // The user asked for a value, so the one that Windows uses is shown before it is saved.
        if (_daclPreview is not null)
        {
            _daclPreview.Text = StartingDescriptor ?? string.Empty;
        }

        SetStatus(EditorValue() is null ? MissingValueText() : string.Empty);
        RefreshDirty();
    }

    private void RefreshDirty()
    {
        if (_loading)
        {
            return;
        }

        SetPageDirty(PageIndex, HasStagedChange());
        UpdateCommandState();
    }

    /// <summary>
    /// A change is staged when the override is removed, when a setting is defined and its value is there, or when the
    /// value of a defined setting is another one. Text that is no value counts as well, so that Apply can say why.
    /// </summary>
    private bool HasStagedChange()
    {
        if (_removeOverride.IsChecked == true)
        {
            return true;
        }

        SecurityPolicyValue? value = EditorValue();
        return OverridePresent
            ? _valueEdited && !ValuesEqual(_initialValue, value)
            : _defineSetting.IsChecked == true && (_valueEdited || value is not null);
    }

    private void OnAddStringClicked(object sender, RoutedEventArgs args)
    {
        if (!CanEdit || _newListValue is null)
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
        int? added = SecpolAccountPicker.PickAndAdd(
            ChildDialogOwner(), serviceAccounts: false, _stagedPrincipals, out string status);
        if (added > 0)
        {
            PopulatePrincipals();
            MarkDirty();
        }

        SetStatus(status);
    }

    private void OnRemovePrincipalClicked(object sender, RoutedEventArgs args)
    {
        SecurityPolicyPrincipal? principal = (_principals?.SelectedItem as ListBoxItem)?.Tag as SecurityPolicyPrincipal;
        if (principal is null)
        {
            return;
        }

        int index = _stagedPrincipals.FindIndex(candidate => SecpolAccountPicker.SameSid(candidate.Sid, principal.Sid));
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
        nint owner = ChildDialogOwner();
        if (_daclPreview is null || StartingDescriptor is not { } start || owner == 0)
        {
            SetStatus(SecurityOptionsStrings.Get("StatusDaclUnavailable"));
            return;
        }

        string? edited;
        try
        {
            edited = SecurityOptionsDaclPicker.Show(
                owner,
                SecurityOptionsStrings.Get(_setting.CaptionResourceKey),
                start,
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

        // Looking at the default that Windows uses is not an edit.
        if (edited is null || string.Equals(edited, start, StringComparison.Ordinal))
        {
            SetStatus(SecurityOptionsStrings.Get("StatusDaclUnchanged"));
            return;
        }

        _daclPreview.Text = edited;
        MarkDirty();
    }

    private nint ChildDialogOwner() =>
        OwnerWindowHandle == 0 || IsClosedOrClosing || !IsOwnerWindowOpen ? 0 : DialogWindowHandle;

    private void OnUndoClicked(object sender, RoutedEventArgs args)
    {
        LoadOutcome(_snapshot, _outcome);
        SetStatus(SecpolStrings.Get("ChangesUndone"));
    }

    private void UpdateCommandState()
    {
        if (_loading)
        {
            return;
        }

        bool enabled = CanEdit && _removeOverride.IsChecked != true;
        Enable(_booleanValue, enabled);
        Enable(_booleanChoice, enabled);
        Enable(_choiceValue, enabled);
        Enable(_textBox, enabled && _emptyList?.IsChecked != true);
        foreach (CheckBox flag in _flagValues)
        {
            Enable(flag, enabled);
        }

        Enable(_emptyList, enabled);
        Enable(_newListValue, enabled);
        Enable(_addListValue, enabled);
        Enable(_removeListValue, enabled && _stringList?.SelectedItem is ListBoxItem);
        Enable(_addPrincipal, enabled);
        Enable(_removePrincipal, enabled && _principals?.SelectedItem is ListBoxItem);
        Enable(_editDacl, enabled && StartingDescriptor is not null);
        Enable(_defineSetting, enabled && !OverridePresent && (_daclPreview is null || StartingDescriptor is not null));
        Enable(_removeOverride, CanEdit && OverridePresent);
        Enable(_undo, CanEdit && (IsPageDirty(PageIndex) || _defineSetting.IsChecked == true && !OverridePresent));
    }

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
        out SecurityPolicyNativeErrorCode? configuredError)
    {
        outcome = null!;
        bool matched = SecpolConfiguredReadback.TryFindConfiguredEntry(
            snapshot, changes, change, out SecurityPolicyEntryReadOutcome? match);
        configuredError = match?.Entry?.Configured.Status is
            SecurityPolicyConfiguredValueStatus.Denied or SecurityPolicyConfiguredValueStatus.Unknown
            ? match.Error?.NativeErrorCode
            : null;
        if (!matched)
        {
            return false;
        }

        SecurityPolicyEntrySnapshot entry = match!.Entry!;
        if (!DefinitionMatches(entry.Definition))
        {
            return false;
        }

        if (change is SecurityPolicySetValueChange setValue && !ValuesEqual(setValue.Value, entry.Configured.Value))
        {
            return false;
        }

        outcome = match;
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
        _loading = true;
        _removeOverride.IsChecked = false;
        _loading = false;
        _configuredValue.Text = SecpolStrings.Get("Unknown");
        _effectiveValue.Text = SecpolStrings.Get("Unknown");
        SetPageDirty(PageIndex, false);
        UpdateCommandState();
        SetStatus(SecpolSaveText.WithCode(
            SecurityOptionsStrings.Get("StatusReadbackFailed"),
            error ?? result.Error?.NativeErrorCode));
    }

    private static bool PrincipalListsEqual(
        ImmutableArray<SecurityPolicyPrincipal> left,
        ImmutableArray<SecurityPolicyPrincipal> right) =>
        left.Length == right.Length && left.Zip(right).All(pair =>
            string.Equals(pair.First.Sid, pair.Second.Sid, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(pair.First.UnresolvedName, pair.Second.UnresolvedName, StringComparison.Ordinal));

    private static bool IsE2EReadOnlyProvider(ISecurityPolicyProvider provider)
    {
#if BWC_E2E
        return provider is E2ESecpolReadOnlyProvider;
#else
        _ = provider;
        return false;
#endif
    }

    private Task<(SecurityPolicyFamilySnapshot? Snapshot, SecurityPolicyNativeErrorCode? Error)> TryReadLatestAsync() =>
        SecpolConfiguredReadback.TryReadLatestAsync(
            _provider, SecurityPolicyFamily.SecurityOptions, SecurityPolicyTarget.LocalMachine);

    private void SetStatus(string text) => SetStaticText(_status, text);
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
