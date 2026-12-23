using System.Collections.Immutable;
using System.Globalization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A staged editor for documented SRP path, hash, and URL-zone Registry.pol records.</summary>
internal sealed class SoftwareRestrictionRulePropertiesSheet : ClassicDialog
{
    private const int ApplyButtonId = 3;
    private const int RemoveButtonId = 4;
    private const int ConfirmRemoveButtonId = 5;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly SecurityPolicyEntryReadOutcome? _outcome;
    private readonly SoftwareRestrictionRuleKind _kind;
    private readonly SoftwareRestrictionPolicyRuleValue? _original;
    private readonly bool _canEdit;
    private readonly bool _canRemove;
    private string _entryId;
    private readonly Guid _ruleGuid;
    private readonly TextBox _pathDescription;
    private readonly TextBox _pathValue;
    private readonly ComboBox _pathLevel;
    private readonly TextBox _hashDescription;
    private readonly TextBox _hashFriendlyName;
    private readonly TextBox _hashValue;
    private readonly TextBox _hashSize;
    private readonly ComboBox _hashAlgorithm;
    private readonly TextBox _zoneDescription;
    private readonly ComboBox _zoneId;
    private readonly TextBox _readOnlyDetails;
    private readonly TextBlock _status;
    private readonly TextBlock _confirmText;
    private readonly Button _apply;
    private readonly Button _remove;
    private readonly Button _confirmRemove;
    private SecurityPolicyFamilySnapshot _snapshot;
    private bool _loading;
    private bool _busy;
    private bool _removeConfirmation;
    private bool _removed;
    private string? _createdEntryId;

    public SoftwareRestrictionRulePropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome? outcome,
        SoftwareRestrictionRuleKind kind,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(CreateDefinition(snapshot, outcome, kind))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _outcome = outcome;
        _kind = kind;
        _original = outcome?.Entry?.Configured.Value as SoftwareRestrictionPolicyRuleValue;
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _ruleGuid = _original?.RuleGuid ?? Guid.NewGuid();
        uint levelId = _original?.LevelId ?? 0;
        _entryId = outcome?.EntryId ?? SoftwareRestrictionPolicyProvider.GetRuleEntryId(kind, levelId, _ruleGuid);
        _canEdit = provider is SoftwareRestrictionPolicyProvider &&
            (outcome is null || _original is { CanEdit: true });
        _canRemove = _canEdit && _original is { CanRemove: true };

        _pathDescription = RequireControl<TextBox>("SecpolSoftwareRestrictionPathDescription");
        _pathValue = RequireControl<TextBox>("SecpolSoftwareRestrictionPathValue");
        _pathLevel = RequireControl<ComboBox>("SecpolSoftwareRestrictionPathLevel");
        _hashDescription = RequireControl<TextBox>("SecpolSoftwareRestrictionHashDescription");
        _hashFriendlyName = RequireControl<TextBox>("SecpolSoftwareRestrictionHashFriendlyName");
        _hashValue = RequireControl<TextBox>("SecpolSoftwareRestrictionHashValue");
        _hashSize = RequireControl<TextBox>("SecpolSoftwareRestrictionHashSize");
        _hashAlgorithm = RequireControl<ComboBox>("SecpolSoftwareRestrictionHashAlgorithm");
        _zoneDescription = RequireControl<TextBox>("SecpolSoftwareRestrictionZoneDescription");
        _zoneId = RequireControl<ComboBox>("SecpolSoftwareRestrictionZoneId");
        _readOnlyDetails = RequireControl<TextBox>("SecpolSoftwareRestrictionReadOnlyDetails");
        _status = RequireControl<TextBlock>("SecpolSoftwareRestrictionStatus");
        _confirmText = RequireControl<TextBlock>("SecpolSoftwareRestrictionConfirmRemoveText");
        _apply = RequireControl<Button>("SecpolSoftwareRestrictionApply");
        _remove = RequireControl<Button>("SecpolSoftwareRestrictionRemoveRule");
        _confirmRemove = RequireControl<Button>("SecpolSoftwareRestrictionConfirmRemove");

        AddItems(_pathLevel,
        [
            ("disallowed", SoftwareRestrictionStrings.Get("LevelDisallowed")),
            ("normal-user", SoftwareRestrictionStrings.Get("LevelBasicUser")),
            ("unrestricted", SoftwareRestrictionStrings.Get("LevelUnrestricted")),
        ]);
        AddItems(_hashAlgorithm, [("32771", "MD5"), ("32772", "SHA-1")]);
        AddItems(_zoneId,
        [
            ("0", SoftwareRestrictionStrings.Get("ZoneMyComputer")),
            ("1", SoftwareRestrictionStrings.Get("ZoneLocalIntranet")),
            ("2", SoftwareRestrictionStrings.Get("ZoneTrustedSites")),
            ("3", SoftwareRestrictionStrings.Get("ZoneInternet")),
            ("4", SoftwareRestrictionStrings.Get("ZoneRestrictedSites")),
        ]);

        foreach (TextBox editor in EditableTextBoxes()) editor.TextChanged += (_, _) => OnEditorChanged();
        _pathLevel.SelectionChanged += (_, _) => OnEditorChanged();
        _hashAlgorithm.SelectionChanged += (_, _) => OnEditorChanged();
        _zoneId.SelectionChanged += (_, _) => OnEditorChanged();
        _confirmText.Visibility = Visibility.Collapsed;
        _confirmRemove.Visibility = Visibility.Collapsed;
        LoadRule();
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_busy) return;
        if (id == 1)
        {
            _ = ApplyAndCloseAsync();
        }
        else if (id == 2)
        {
            Cancel();
        }
        else if (id == ApplyButtonId)
        {
            _ = ApplyRuleAsync();
        }
        else if (id == RemoveButtonId)
        {
            ShowRemoveConfirmation();
        }
        else if (id == ConfirmRemoveButtonId)
        {
            _ = RemoveRuleAsync();
        }
    }

    private void LoadRule()
    {
        _loading = true;
        try
        {
            SetVisible("SecpolSoftwareRestrictionPathDescriptionLabel", _kind == SoftwareRestrictionRuleKind.Path);
            SetVisible("SecpolSoftwareRestrictionPathDescription", _kind == SoftwareRestrictionRuleKind.Path);
            SetVisible("SecpolSoftwareRestrictionPathValueLabel", _kind == SoftwareRestrictionRuleKind.Path);
            SetVisible("SecpolSoftwareRestrictionPathValue", _kind == SoftwareRestrictionRuleKind.Path);
            SetVisible("SecpolSoftwareRestrictionPathLevelLabel", _kind == SoftwareRestrictionRuleKind.Path);
            SetVisible("SecpolSoftwareRestrictionPathLevel", _kind == SoftwareRestrictionRuleKind.Path);
            foreach (string id in new[] { "SecpolSoftwareRestrictionHashDescriptionLabel", "SecpolSoftwareRestrictionHashDescription",
                         "SecpolSoftwareRestrictionHashFriendlyNameLabel", "SecpolSoftwareRestrictionHashFriendlyName",
                         "SecpolSoftwareRestrictionHashValueLabel", "SecpolSoftwareRestrictionHashValue",
                         "SecpolSoftwareRestrictionHashSizeLabel", "SecpolSoftwareRestrictionHashSize",
                         "SecpolSoftwareRestrictionHashAlgorithmLabel", "SecpolSoftwareRestrictionHashAlgorithm" })
            {
                SetVisible(id, _kind == SoftwareRestrictionRuleKind.Hash);
            }

            SetVisible("SecpolSoftwareRestrictionZoneDescriptionLabel", _kind == SoftwareRestrictionRuleKind.Zone);
            SetVisible("SecpolSoftwareRestrictionZoneDescription", _kind == SoftwareRestrictionRuleKind.Zone);
            SetVisible("SecpolSoftwareRestrictionZoneIdLabel", _kind == SoftwareRestrictionRuleKind.Zone);
            SetVisible("SecpolSoftwareRestrictionZoneId", _kind == SoftwareRestrictionRuleKind.Zone);
            bool readOnly = _kind is SoftwareRestrictionRuleKind.Certificate or SoftwareRestrictionRuleKind.Unsupported;
            SetVisible("SecpolSoftwareRestrictionReadOnlyDetails", readOnly);
            if (_original is { } rule)
            {
                _pathDescription.Text = rule.Description;
                _pathValue.Text = rule.ItemData;
                SelectItem(_pathLevel, LevelToken(rule.LevelId));
                _hashDescription.Text = rule.Description;
                _hashFriendlyName.Text = rule.FriendlyName;
                _hashValue.Text = rule.ItemData;
                _hashSize.Text = rule.ItemSize.ToString(CultureInfo.InvariantCulture);
                SelectItem(_hashAlgorithm, rule.HashAlgorithm.ToString(CultureInfo.InvariantCulture));
                _zoneDescription.Text = rule.Description;
                SelectItem(_zoneId, (rule.ZoneId ?? 3).ToString(CultureInfo.InvariantCulture));
                _readOnlyDetails.Text = rule.Kind == SoftwareRestrictionRuleKind.Certificate
                    ? $"{rule.CertificateStore}\\{rule.CertificateThumbprint}{Environment.NewLine}{string.Join(Environment.NewLine, rule.RawValues.Select(item => $"{item.Name}: REG_BINARY ({item.Data.Length} bytes)"))}"
                    : string.Join(Environment.NewLine, rule.RawValues.Select(item => $"{item.Name}: type {item.Type}, {item.Data.Length} bytes"));
            }
            else
            {
                SelectItem(_pathLevel, "disallowed");
                SelectItem(_hashAlgorithm, "32771");
                SelectItem(_zoneId, "3");
                _hashSize.Text = "0";
            }

            foreach (TextBox editor in EditableTextBoxes()) editor.IsEnabled = _canEdit;
            _pathLevel.IsEnabled = _canEdit && _original is null;
            _hashAlgorithm.IsEnabled = _canEdit;
            _zoneId.IsEnabled = _canEdit;
            SetStatus(!_canEdit
                ? SoftwareRestrictionStrings.Get("RuleStatusReadOnly")
                : _original is not null && !_canRemove
                    ? SoftwareRestrictionStrings.Get("RuleStatusRemoveUnsupported")
                    : SoftwareRestrictionStrings.Get("RuleStatusReady"));
            _remove.IsEnabled = _canRemove;
            _apply.IsEnabled = _canEdit;
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task ApplyAndCloseAsync()
    {
        // OK runs the Apply path. A sheet with nothing to apply (read-only, or its rule was removed) closes as is.
        if (!_canEdit || _removed)
        {
            Accept();
            return;
        }

        if (await ApplyRuleAsync())
        {
            Accept();
        }
    }

    private async Task<bool> ApplyRuleAsync()
    {
        if (!_canEdit || _removed || !TryBuildRule(out SoftwareRestrictionPolicyRuleValue? value))
        {
            SetStatus(SoftwareRestrictionStrings.Get("RuleStatusInvalid"));
            return false;
        }

        if (_original is not null)
        {
            return (await ApplyChangesAsync([new SecurityPolicySetValueChange(_entryId, value!)])).Applied;
        }

        // The entry ID carries the level. A new rule that changes level replaces the rule this sheet created,
        // so the policy keeps one rule for it, not one per level.
        string entryId = SoftwareRestrictionPolicyProvider.GetRuleEntryId(_kind, value!.LevelId, _ruleGuid);
        var changes = ImmutableArray.CreateBuilder<SecurityPolicyEntryChange>();
        if (_createdEntryId is not null && _createdEntryId != entryId)
        {
            changes.Add(new SecurityPolicyRemoveValueChange(_createdEntryId));
        }

        changes.Add(new SecurityPolicySetValueChange(entryId, value!));
        _entryId = entryId;
        (bool applied, bool wrote) = await ApplyChangesAsync(changes.ToImmutable());
        if (applied || wrote)
        {
            _createdEntryId = entryId;
        }
        else if (_createdEntryId is not null)
        {
            // Nothing was written, so Remove still acts on the rule this sheet created.
            _entryId = _createdEntryId;
        }

        return applied;
    }

    private async Task RemoveRuleAsync()
    {
        if (!_canRemove || _original is null || _removed || !_removeConfirmation) return;
        _confirmRemove.IsEnabled = false;
        await ApplyChangesAsync([new SecurityPolicyRemoveValueChange(_entryId)], removing: true);
    }

    private async Task<(bool Applied, bool Wrote)> ApplyChangesAsync(ImmutableArray<SecurityPolicyEntryChange> changes, bool removing = false)
    {
        _busy = true;
        UpdateCommandState();
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(new SecurityPolicyChangeSet(
                SecurityPolicyFamily.SoftwareRestriction,
                SecurityPolicyTarget.LocalMachine,
                _snapshot.Revision,
                changes), CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Software Restriction Policy save failed ({error.GetType().Name}).");
            SetStatus(SoftwareRestrictionStrings.Format("RuleStatusApplyFailedFormat", error.GetType().Name));
            _busy = false;
            UpdateCommandState();
            return (false, false);
        }

        SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.IsDefaultOrEmpty ? null : result.RefreshedSnapshots[^1];
        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            refreshed ??= await TryReadLatestAsync();
            if (refreshed is not null)
            {
                _snapshot = refreshed;
                _snapshotUpdated(refreshed);
            }

            SetStatus(SoftwareRestrictionStrings.Get("RuleStatusStale"));
            _busy = false;
            UpdateCommandState();
            return (false, false);
        }

        if (refreshed is null && (result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp || result.Wrote))
        {
            refreshed = await TryReadLatestAsync();
        }

        if (refreshed is not null)
        {
            _snapshot = refreshed;
            _snapshotUpdated(refreshed);
        }

        if (result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp && refreshed is not null)
        {
            bool succeeded = false;
            if (removing)
            {
                _removed = true;
                _removeConfirmation = false;
                _confirmText.Visibility = Visibility.Collapsed;
                _confirmRemove.Visibility = Visibility.Collapsed;
                SetStatus(SoftwareRestrictionStrings.Get("RuleStatusApplied"));
                succeeded = true;
            }
            else if (refreshed.Entries.FirstOrDefault(item => item.EntryId == _entryId)?.Entry?.Configured.Value is SoftwareRestrictionPolicyRuleValue applied)
            {
                _ = applied;
                SetStatus(SoftwareRestrictionStrings.Get("RuleStatusApplied"));
                succeeded = true;
            }
            else
            {
                SetStatus(SoftwareRestrictionStrings.Get("RuleStatusReadbackFailed"));
            }

            _busy = false;
            UpdateCommandState();
            return (succeeded, result.Wrote);
        }

        SetStatus(result.Error?.NativeErrorCode?.Code == "5"
            ? SoftwareRestrictionStrings.Get("RuleStatusAccessDenied")
            : result.Wrote
                ? SoftwareRestrictionStrings.Get("RuleStatusReadbackFailed")
                : SoftwareRestrictionStrings.Format("RuleStatusApplyFailedFormat", result.Error?.NativeErrorCode?.Code ?? result.Status.ToString()));
        _busy = false;
        UpdateCommandState();
        return (false, result.Wrote);
    }

    private bool TryBuildRule(out SoftwareRestrictionPolicyRuleValue? rule)
    {
        rule = null;
        if (_kind == SoftwareRestrictionRuleKind.Path)
        {
            if (string.IsNullOrWhiteSpace(_pathValue.Text) || string.IsNullOrWhiteSpace(Selected(_pathLevel)) && _original is null) return false;
            uint level = _original?.LevelId ?? LevelId(Selected(_pathLevel));
            rule = _original is { } existing
                ? existing with { Description = _pathDescription.Text, ItemData = _pathValue.Text }
                : new SoftwareRestrictionPolicyRuleValue(_kind, string.Empty, level, _ruleGuid,
                    _pathDescription.Text, _pathValue.Text, (uint)Bwc.Gpo.Pol.PolValueType.ExpandString, canEdit: true);
            return true;
        }

        if (_kind == SoftwareRestrictionRuleKind.Hash)
        {
            if (!uint.TryParse(Selected(_hashAlgorithm), NumberStyles.None, CultureInfo.InvariantCulture, out uint algorithm) ||
                !ulong.TryParse(_hashSize.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong size) ||
                string.IsNullOrWhiteSpace(_hashValue.Text)) return false;
            rule = _original is { } existing
                ? existing with { Description = _hashDescription.Text, FriendlyName = _hashFriendlyName.Text,
                    ItemData = _hashValue.Text.Trim().ToUpperInvariant(), ItemSize = size, HashAlgorithm = algorithm }
                : new SoftwareRestrictionPolicyRuleValue(_kind, string.Empty, 0, _ruleGuid, _hashDescription.Text,
                    _hashValue.Text.Trim().ToUpperInvariant(), friendlyName: _hashFriendlyName.Text, itemSize: size,
                    hashAlgorithm: algorithm, canEdit: true);
            return true;
        }

        if (_kind == SoftwareRestrictionRuleKind.Zone && uint.TryParse(Selected(_zoneId), NumberStyles.None, CultureInfo.InvariantCulture, out uint zoneId))
        {
            rule = _original is { } existing
                ? existing with { Description = _zoneDescription.Text, ZoneId = zoneId }
                : new SoftwareRestrictionPolicyRuleValue(_kind, string.Empty, 0, _ruleGuid, _zoneDescription.Text,
                    zoneId: zoneId, canEdit: true);
            return true;
        }

        return false;
    }

    private void ShowRemoveConfirmation()
    {
        if (!_canRemove || _original is null || _removed) return;
        _removeConfirmation = true;
        _confirmText.Text = SoftwareRestrictionStrings.Get("RuleStatusRemoveConfirm");
        _confirmText.Visibility = Visibility.Visible;
        _confirmRemove.Visibility = Visibility.Visible;
        SetStatus(SoftwareRestrictionStrings.Get("RuleStatusRemoveConfirm"));
        UpdateCommandState();
    }

    private void OnEditorChanged()
    {
        if (!_loading && !_busy && !_removed) SetStatus(SoftwareRestrictionStrings.Get("RuleStatusStaged"));
        UpdateCommandState();
    }

    private void UpdateCommandState()
    {
        _apply.IsEnabled = _canEdit && !_busy && !_removed;
        _remove.IsEnabled = _canRemove && !_busy && !_removed;
        _confirmRemove.IsEnabled = _canRemove && !_busy && _removeConfirmation;
    }

    private void SetStatus(string text) => SetStaticText(_status, text);

    private void SetVisible(string id, bool visible)
    {
        FrameworkElement? element = FindControl<FrameworkElement>(id);
        if (element is not null) element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync()
    {
        try
        {
            return await _provider.ReadAsync(new SecurityPolicyReadRequest(SecurityPolicyFamily.SoftwareRestriction), CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Software Restriction Policy readback failed ({error.GetType().Name}).");
            return null;
        }
    }

    private static string Selected(ComboBox combo) => combo.SelectedItem is ComboBoxItem { Tag: string value } ? value : string.Empty;

    private static void AddItems(ComboBox combo, IEnumerable<(string Id, string Caption)> items)
    {
        foreach ((string id, string caption) in items) combo.Items.Add(new ComboBoxItem { Content = caption, Tag = id });
    }

    private static void SelectItem(ComboBox combo, string id)
    {
        for (int index = 0; index < combo.Items.Count; index++)
        {
            if (combo.Items[index] is ComboBoxItem { Tag: string token } && string.Equals(token, id, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = index;
                return;
            }
        }
    }

    private static string LevelToken(uint value) => value switch
    {
        0 => "disallowed",
        0x20000 => "normal-user",
        0x40000 => "unrestricted",
        _ => "disallowed",
    };

    private static uint LevelId(string token) => token switch
    {
        "normal-user" => 0x20000,
        "unrestricted" => 0x40000,
        _ => 0,
    };

    private IEnumerable<TextBox> EditableTextBoxes() =>
        [_pathDescription, _pathValue, _hashDescription, _hashFriendlyName, _hashValue, _hashSize, _zoneDescription];

    private static ClassicDialogDefinition CreateDefinition(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome? outcome,
        SoftwareRestrictionRuleKind kind)
    {
        _ = snapshot;
        string caption = outcome?.Entry?.Configured.Value is SoftwareRestrictionPolicyRuleValue rule && !string.IsNullOrEmpty(rule.Description)
            ? rule.Description
            : SoftwareRestrictionStrings.Get(kind switch
            {
                SoftwareRestrictionRuleKind.Path => outcome is null ? "PathRuleCreateCaption" : "PathRulePropertiesCaption",
                SoftwareRestrictionRuleKind.Hash => outcome is null ? "HashRuleCreateCaption" : "HashRulePropertiesCaption",
                SoftwareRestrictionRuleKind.Zone => outcome is null ? "ZoneRuleCreateCaption" : "ZoneRulePropertiesCaption",
                SoftwareRestrictionRuleKind.Certificate => "CertificateRulePropertiesCaption",
                _ => "UnsupportedRulePropertiesCaption",
            });
        bool editable = outcome is null || outcome.Entry?.Configured.Value is SoftwareRestrictionPolicyRuleValue { CanEdit: true };
        return new ClassicDialogDefinition(caption, SoftwareRestrictionStrings.Get("DialogHelpText"), 460, 365, Controls(editable, outcome is not null))
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static ClassicControlDefinition[] Controls(bool editable, bool hasOutcome) =>
    [
        Label(8201, "SecpolSoftwareRestrictionPathDescriptionLabel", SoftwareRestrictionStrings.Get("RuleDescription"), 7, 10, 115, 12),
        Edit(8202, "SecpolSoftwareRestrictionPathDescription", SoftwareRestrictionStrings.Get("RuleDescription"), 124, 7, 320, disabled: !editable),
        Label(8203, "SecpolSoftwareRestrictionPathValueLabel", SoftwareRestrictionStrings.Get("PathValue"), 7, 32, 115, 12),
        Edit(8204, "SecpolSoftwareRestrictionPathValue", SoftwareRestrictionStrings.Get("PathValue"), 124, 29, 320, disabled: !editable),
        Label(8205, "SecpolSoftwareRestrictionPathLevelLabel", SoftwareRestrictionStrings.Get("SecurityLevel"), 7, 54, 115, 12),
        Combo(8206, "SecpolSoftwareRestrictionPathLevel", SoftwareRestrictionStrings.Get("SecurityLevel"), 124, 51, 220, disabled: !editable || hasOutcome),
        Label(8207, "SecpolSoftwareRestrictionHashDescriptionLabel", SoftwareRestrictionStrings.Get("RuleDescription"), 7, 76, 115, 12),
        Edit(8208, "SecpolSoftwareRestrictionHashDescription", SoftwareRestrictionStrings.Get("RuleDescription"), 124, 73, 320, disabled: !editable),
        Label(8209, "SecpolSoftwareRestrictionHashFriendlyNameLabel", SoftwareRestrictionStrings.Get("FriendlyName"), 7, 98, 115, 12),
        Edit(8210, "SecpolSoftwareRestrictionHashFriendlyName", SoftwareRestrictionStrings.Get("FriendlyName"), 124, 95, 320, disabled: !editable),
        Label(8211, "SecpolSoftwareRestrictionHashValueLabel", SoftwareRestrictionStrings.Get("HashValue"), 7, 120, 115, 12),
        Edit(8212, "SecpolSoftwareRestrictionHashValue", SoftwareRestrictionStrings.Get("HashValue"), 124, 117, 320, disabled: !editable),
        Label(8213, "SecpolSoftwareRestrictionHashSizeLabel", SoftwareRestrictionStrings.Get("FileSize"), 7, 142, 115, 12),
        Edit(8214, "SecpolSoftwareRestrictionHashSize", SoftwareRestrictionStrings.Get("FileSize"), 124, 139, 120, disabled: !editable),
        Label(8215, "SecpolSoftwareRestrictionHashAlgorithmLabel", SoftwareRestrictionStrings.Get("HashAlgorithm"), 7, 164, 115, 12),
        Combo(8216, "SecpolSoftwareRestrictionHashAlgorithm", SoftwareRestrictionStrings.Get("HashAlgorithm"), 124, 161, 180, disabled: !editable),
        Label(8217, "SecpolSoftwareRestrictionZoneDescriptionLabel", SoftwareRestrictionStrings.Get("RuleDescription"), 7, 186, 115, 12),
        Edit(8218, "SecpolSoftwareRestrictionZoneDescription", SoftwareRestrictionStrings.Get("RuleDescription"), 124, 183, 320, disabled: !editable),
        Label(8219, "SecpolSoftwareRestrictionZoneIdLabel", SoftwareRestrictionStrings.Get("InternetZone"), 7, 208, 115, 12),
        Combo(8220, "SecpolSoftwareRestrictionZoneId", SoftwareRestrictionStrings.Get("InternetZone"), 124, 205, 220, disabled: !editable),
        Edit(8221, "SecpolSoftwareRestrictionReadOnlyDetails", SoftwareRestrictionStrings.Get("RuleDetails"), 7, 230, 437, 48, readOnly: true, multiline: true),
        Label(8222, "SecpolSoftwareRestrictionConfirmRemoveText", SoftwareRestrictionStrings.Get("RuleStatusRemoveConfirm"), 7, 282, 280, 22, wrap: true),
        Button(ConfirmRemoveButtonId, "SecpolSoftwareRestrictionConfirmRemove", SoftwareRestrictionStrings.Get("ConfirmRemove"), 315, 282, 122, disabled: true),
        Label(8223, "SecpolSoftwareRestrictionStatus", SoftwareRestrictionStrings.Get("RuleStatusReady"), 7, 306, 437, 24, wrap: true),
        Button(RemoveButtonId, "SecpolSoftwareRestrictionRemoveRule", SoftwareRestrictionStrings.Get("RemoveRule"), 7, 335, 90, disabled: !editable || !hasOutcome),
        Button(1, "SecpolSoftwareRestrictionOk", SecpolStrings.Get("PropertiesOk"), 266, 335, 52, isDefault: true),
        Button(2, "SecpolSoftwareRestrictionCancel", SecpolStrings.Get("PropertiesCancel"), 322, 335, 60),
        Button(ApplyButtonId, "SecpolSoftwareRestrictionApply", SecpolStrings.Get("PropertiesApply"), 386, 335, 58, disabled: !editable),
    ];

    private static ClassicControlDefinition Button(int id, string automationId, string text, int x, int y, int width,
        bool isDefault = false, bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14)
        {
            IsDefault = isDefault,
            Disabled = disabled,
            TabStop = true,
        };

    private static ClassicControlDefinition Label(int id, string automationId, string text, int x, int y, int width, int height, bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private static ClassicControlDefinition Edit(int id, string automationId, string text, int x, int y, int width,
        int height = 18, bool readOnly = false, bool multiline = false, bool disabled = false) =>
        new(ClassicControlKind.Edit, id, automationId, text, x, y, width, height)
        {
            ReadOnly = readOnly,
            Multiline = multiline,
            Disabled = disabled,
            TabStop = !readOnly && !disabled,
        };

    private static ClassicControlDefinition Combo(int id, string automationId, string text, int x, int y, int width, bool disabled) =>
        new(ClassicControlKind.ComboBox, id, automationId, text, x, y, width, 18) { Disabled = disabled, TabStop = !disabled };
}
