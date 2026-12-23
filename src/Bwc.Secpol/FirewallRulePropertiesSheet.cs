using System.Collections.Immutable;
using System.Globalization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A sparse editor for one locally configured firewall rule and its linked filter options.</summary>
internal sealed class FirewallRulePropertiesSheet : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly string _identityEntryId;
    private readonly bool _allowEditing;
    private readonly TextBox _identity;
    private readonly TextBox _displayName;
    private readonly TextBox _description;
    private readonly ComboBox _direction;
    private readonly ComboBox _action;
    private readonly ComboBox _authentication;
    private readonly ComboBox _encryption;
    private readonly CheckBox _enabled;
    private readonly CheckBox _overrideBlockRules;
    private readonly TextBox _protocol;
    private readonly TextBox _localPorts;
    private readonly TextBox _remotePorts;
    private readonly TextBox _localAddresses;
    private readonly TextBox _remoteAddresses;
    private readonly TextBox _program;
    private readonly TextBox _service;
    private readonly TextBox _profiles;
    private readonly TextBox _interfaces;
    private readonly TextBox _interfaceTypes;
    private readonly TextBox _securityFilters;
    private readonly TextBlock _status;
    private SecurityPolicyFamilySnapshot _snapshot;
    private bool _loading;

    public FirewallRulePropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        string identityEntryId,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated,
        bool allowEditing)
        : base(CreateDefinition(snapshot, identityEntryId, allowEditing))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _identityEntryId = identityEntryId ?? throw new ArgumentNullException(nameof(identityEntryId));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _allowEditing = allowEditing && snapshot.Family == SecurityPolicyFamily.Firewall;

        _identity = RequireControl<TextBox>("SecpolFirewallRuleIdentity");
        _displayName = RequireControl<TextBox>("SecpolFirewallRuleDisplayName");
        _description = RequireControl<TextBox>("SecpolFirewallRuleDescription");
        _direction = RequireControl<ComboBox>("SecpolFirewallRuleDirection");
        _action = RequireControl<ComboBox>("SecpolFirewallRuleAction");
        _authentication = RequireControl<ComboBox>("SecpolFirewallRuleAuthentication");
        _encryption = RequireControl<ComboBox>("SecpolFirewallRuleEncryption");
        _enabled = RequireControl<CheckBox>("SecpolFirewallRuleEnabled");
        _overrideBlockRules = RequireControl<CheckBox>("SecpolFirewallRuleOverrideBlockRules");
        _protocol = RequireControl<TextBox>("SecpolFirewallRuleProtocol");
        _localPorts = RequireControl<TextBox>("SecpolFirewallRuleLocalPorts");
        _remotePorts = RequireControl<TextBox>("SecpolFirewallRuleRemotePorts");
        _localAddresses = RequireControl<TextBox>("SecpolFirewallRuleLocalAddresses");
        _remoteAddresses = RequireControl<TextBox>("SecpolFirewallRuleRemoteAddresses");
        _program = RequireControl<TextBox>("SecpolFirewallRuleProgram");
        _service = RequireControl<TextBox>("SecpolFirewallRuleService");
        _profiles = RequireControl<TextBox>("SecpolFirewallRuleProfiles");
        _interfaces = RequireControl<TextBox>("SecpolFirewallRuleInterfaces");
        _interfaceTypes = RequireControl<TextBox>("SecpolFirewallRuleInterfaceTypes");
        _securityFilters = RequireControl<TextBox>("SecpolFirewallRuleSecurityFilters");
        _status = RequireControl<TextBlock>("SecpolFirewallRulePropertiesStatus");

        AddEnumItems(_direction, [("inbound", SecpolStrings.Get("Inbound")), ("outbound", SecpolStrings.Get("Outbound"))]);
        AddEnumItems(_action, [("allow", SecpolStrings.Get("FirewallActionAllow")), ("block", SecpolStrings.Get("FirewallActionBlock")), ("allow-bypass", SecpolStrings.Get("FirewallActionAllowBypass"))]);
        AddEnumItems(_authentication, [
            ("not-required", SecpolStrings.Get("FirewallAuthenticationNotRequired")),
            ("required", SecpolStrings.Get("FirewallAuthenticationRequired")),
            ("no-encap", SecpolStrings.Get("FirewallAuthenticationNoEncapsulation")),
        ]);
        AddEnumItems(_encryption, [
            ("not-required", SecpolStrings.Get("FirewallEncryptionNotRequired")),
            ("required", SecpolStrings.Get("FirewallEncryptionRequired")),
            ("dynamic", SecpolStrings.Get("FirewallEncryptionDynamic")),
        ]);
        _displayName.TextChanged += OnEditorChanged;
        _description.TextChanged += OnEditorChanged;
        _direction.SelectionChanged += OnEditorChanged;
        _action.SelectionChanged += OnEditorChanged;
        _authentication.SelectionChanged += OnEditorChanged;
        _encryption.SelectionChanged += OnEditorChanged;
        _enabled.Checked += OnEditorChanged;
        _enabled.Unchecked += OnEditorChanged;
        _overrideBlockRules.Checked += OnEditorChanged;
        _overrideBlockRules.Unchecked += OnEditorChanged;
        foreach (TextBox editor in EditableTextBoxes())
        {
            editor.TextChanged += OnEditorChanged;
        }

        LoadSnapshot(snapshot);
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (pageIndex != PageIndex || !_allowEditing)
        {
            SetStatus(SecpolStrings.Get("FirewallRuleReadOnlyStatus"));
            return false;
        }

        ImmutableArray<SecurityPolicyEntryChange> changes = BuildChanges();
        if (changes.IsEmpty)
        {
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get("FirewallRuleNoChangesStatus"));
            return true;
        }

        var changeSet = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.Firewall,
            SecurityPolicyTarget.LocalMachine,
            _snapshot.Revision,
            changes);
        using var cancellation = new CancellationTokenSource();
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(changeSet, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            SetStatus(SecpolStrings.Get("FirewallRuleApplyCancelledStatus"));
            return false;
        }
        catch (SecurityPolicyException error)
        {
            FirewallApplyDiagnostics.LogFailure("rule apply", error);
            SetStatus(SecpolStrings.Format("FirewallRuleApplyFailedStatusFormat", error.NativeErrorCode?.Code ?? error.Operation));
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("rule apply", error);
            SetStatus(SecpolStrings.Format("FirewallRuleApplyFailedStatusFormat", SecpolStrings.Get("Failed")));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            SecurityPolicyFamilySnapshot? latest = await TryReadLatestAsync(cancellation.Token);
            if (latest is not null)
            {
                KeepDraftOn(latest);
            }

            SetPageDirty(PageIndex, BuildChanges().Length > 0);
            SetStatus(SecpolStrings.Get("FirewallRuleStaleStatus"));
            return false;
        }

        if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp))
        {
            SecurityPolicyFamilySnapshot? latest = result.RefreshedSnapshots.IsDefaultOrEmpty
                ? await TryReadLatestAsync(cancellation.Token)
                : result.RefreshedSnapshots[^1];
            if (latest is not null)
            {
                KeepDraftOn(latest);
            }

            SetPageDirty(PageIndex, BuildChanges().Length > 0);
            FirewallApplyDiagnostics.LogFailure("rule apply", result);
            SetStatus(SecpolStrings.Format(
                "FirewallRuleApplyFailedStatusFormat",
                result.Error?.NativeErrorCode?.Code ?? result.Status.ToString()));
            return false;
        }

        SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.IsDefaultOrEmpty
            ? await TryReadLatestAsync(cancellation.Token)
            : result.RefreshedSnapshots[^1];
        if (refreshed is null)
        {
            SetStatus(SecpolStrings.Get("FirewallRuleReadbackFailedStatus"));
            return false;
        }

        _snapshot = refreshed;
        _snapshotUpdated(refreshed);
        LoadSnapshot(refreshed);
        SetPageDirty(PageIndex, false);
        SetStatus(SecpolStrings.Get("FirewallRuleAppliedStatus"));
        return true;
    }

    private void OnEditorChanged(object? sender, RoutedEventArgs args)
    {
        if (!_loading)
        {
            SetPageDirty(PageIndex, BuildChanges().Length > 0);
        }
    }

    private ImmutableArray<SecurityPolicyEntryChange> BuildChanges()
    {
        string prefix = _identityEntryId[..^".identity".Length];
        var values = new (string Token, SecurityPolicyValue Value)[]
        {
            ("display-name", new SecurityPolicyStringValue(_displayName.Text)),
            ("description", new SecurityPolicyStringValue(_description.Text)),
            ("direction", new SecurityPolicyEnumValue(SelectedEnumId(_direction))),
            ("action", new SecurityPolicyEnumValue(SelectedEnumId(_action))),
            ("authentication", new SecurityPolicyEnumValue(SelectedEnumId(_authentication))),
            ("encryption", new SecurityPolicyEnumValue(SelectedEnumId(_encryption))),
            ("enabled", new SecurityPolicyBooleanValue(_enabled.IsChecked == true)),
            ("override-block-rules", new SecurityPolicyBooleanValue(_overrideBlockRules.IsChecked == true)),
            ("protocol", new SecurityPolicyStringValue(_protocol.Text)),
            ("local-ports", new SecurityPolicyStringListValue(ParseList(_localPorts.Text))),
            ("remote-ports", new SecurityPolicyStringListValue(ParseList(_remotePorts.Text))),
            ("local-addresses", new SecurityPolicyStringListValue(ParseList(_localAddresses.Text))),
            ("remote-addresses", new SecurityPolicyStringListValue(ParseList(_remoteAddresses.Text))),
            ("program", new SecurityPolicyStringValue(_program.Text)),
            ("service", new SecurityPolicyStringValue(_service.Text)),
            ("profiles", new SecurityPolicyStringListValue(ParseList(_profiles.Text).Select(value => value.ToLowerInvariant()))),
            ("interfaces", new SecurityPolicyStringListValue(ParseList(_interfaces.Text))),
            ("interface-types", new SecurityPolicyIntegerValue(ParseInterfaceTypeMask(_interfaceTypes.Text))),
        };
        var changes = ImmutableArray.CreateBuilder<SecurityPolicyEntryChange>();
        foreach ((string token, SecurityPolicyValue value) in values)
        {
            string entryId = prefix + "." + token;
            if (ReadValue(_snapshot, entryId) is { } original && IsEditableEntry(_snapshot, entryId) && !ValuesEqual(original, value))
            {
                changes.Add(new SecurityPolicySetValueChange(entryId, value));
            }
        }

        return changes.ToImmutable();
    }

    /// <summary>
    /// Adopts a newer snapshot after a refused or failed save and keeps the user's draft. The editors reload only when the
    /// rule is gone, because a reload replaces the draft with the configured values.
    /// </summary>
    private void KeepDraftOn(SecurityPolicyFamilySnapshot latest)
    {
        _snapshot = latest;
        _snapshotUpdated(latest);
        if (!IsEditableEntry(latest, _identityEntryId))
        {
            LoadSnapshot(latest);
        }
    }

    private void LoadSnapshot(SecurityPolicyFamilySnapshot snapshot)
    {
        _loading = true;
        try
        {
            _snapshot = snapshot;
            string prefix = _identityEntryId[..^".identity".Length];
            _identity.Text = RuleIdentityText(snapshot, _identityEntryId);
            SetTextEditor(_displayName, prefix + ".display-name");
            SetTextEditor(_description, prefix + ".description");
            SetCombo(_direction, prefix + ".direction");
            SetCombo(_action, prefix + ".action");
            SetCombo(_authentication, prefix + ".authentication");
            SetCombo(_encryption, prefix + ".encryption");
            SetCheckBox(_enabled, prefix + ".enabled");
            SetCheckBox(_overrideBlockRules, prefix + ".override-block-rules");
            SetTextEditor(_protocol, prefix + ".protocol");
            SetTextEditor(_localPorts, prefix + ".local-ports");
            SetTextEditor(_remotePorts, prefix + ".remote-ports");
            SetTextEditor(_localAddresses, prefix + ".local-addresses");
            SetTextEditor(_remoteAddresses, prefix + ".remote-addresses");
            SetTextEditor(_program, prefix + ".program");
            SetTextEditor(_service, prefix + ".service");
            SetTextEditor(_profiles, prefix + ".profiles");
            SetTextEditor(_interfaces, prefix + ".interfaces");
            SetTextEditor(_interfaceTypes, prefix + ".interface-types");
            _securityFilters.Text = FormatSecurityFilterDetails(snapshot, prefix);
            _securityFilters.IsReadOnly = true;
            _securityFilters.IsEnabled = true;
            _identity.IsReadOnly = true;
            _identity.IsEnabled = true;
            SetStatus(HasUnreadableDetails(snapshot, prefix)
                ? SecpolStrings.Get("FirewallRulePartialDetailsStatus")
                : string.Empty);
        }
        finally
        {
            _loading = false;
        }

        SetPageDirty(PageIndex, false);
    }

    private void SetTextEditor(TextBox editor, string entryId, bool editable = true)
    {
        SecurityPolicyValue? value = ReadValue(_snapshot, entryId);
        editor.Text = value switch
        {
            SecurityPolicyStringValue text => text.Value,
            SecurityPolicyStringListValue list => string.Join(", ", list.Values.Select(FormatListItem)),
            SecurityPolicyIntegerValue integer when entryId.EndsWith(".interface-types", StringComparison.Ordinal) => InterfaceTypeText(integer.Value),
            SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
            _ => string.Empty,
        };
        editor.IsEnabled = editable && _allowEditing && IsEditableEntry(_snapshot, entryId);
    }

    private void SetCombo(ComboBox combo, string entryId)
    {
        SecurityPolicyValue? value = ReadValue(_snapshot, entryId);
        string? selected = value is SecurityPolicyEnumValue enumValue ? enumValue.ValueId : null;
        combo.SelectedIndex = -1;
        for (int index = 0; index < combo.Items.Count; index++)
        {
            if (combo.Items[index] is ComboBoxItem item && item.Tag is string token &&
                string.Equals(token, selected, StringComparison.Ordinal))
            {
                combo.SelectedIndex = index;
                break;
            }
        }

        combo.IsEnabled = _allowEditing && IsEditableEntry(_snapshot, entryId);
    }

    private void SetCheckBox(CheckBox checkBox, string entryId)
    {
        checkBox.IsChecked = ReadValue(_snapshot, entryId) is SecurityPolicyBooleanValue { Value: true };
        checkBox.IsEnabled = _allowEditing && IsEditableEntry(_snapshot, entryId);
    }

    private static bool HasUnreadableDetails(SecurityPolicyFamilySnapshot snapshot, string prefix) =>
        snapshot.Entries.Any(outcome => outcome.EntryId.StartsWith(prefix + ".", StringComparison.Ordinal) &&
            outcome.Status is SecurityPolicyEntryReadStatus.Denied or SecurityPolicyEntryReadStatus.Failed or SecurityPolicyEntryReadStatus.Unsupported);

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _provider.ReadAsync(new SecurityPolicyReadRequest(_snapshot.Family), cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Firewall rule readback failed with {error.GetType().Name}.");
            return null;
        }
    }

    private void SetStatus(string message) => SetStaticText(_status, message);

    private IEnumerable<TextBox> EditableTextBoxes()
    {
        yield return _displayName;
        yield return _description;
        yield return _protocol;
        yield return _localPorts;
        yield return _remotePorts;
        yield return _localAddresses;
        yield return _remoteAddresses;
        yield return _program;
        yield return _service;
        yield return _profiles;
        yield return _interfaces;
        yield return _interfaceTypes;
    }

    private static SecurityPolicyValue? ReadValue(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(outcome => outcome.EntryId == entryId && outcome.Status == SecurityPolicyEntryReadStatus.Read)
            ?.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured } configured
                ? configured.Value
                : null;

    private static bool IsEditableEntry(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.Count(outcome => outcome.EntryId == entryId) == 1 &&
        snapshot.Entries.First(outcome => outcome.EntryId == entryId) is
        { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Status: SecurityPolicyConfiguredValueStatus.Configured };

    private static bool ValuesEqual(SecurityPolicyValue? left, SecurityPolicyValue? right) =>
        left is SecurityPolicyStringListValue leftList && right is SecurityPolicyStringListValue rightList
            ? leftList.Values.SequenceEqual(rightList.Values, StringComparer.Ordinal)
            : Equals(left, right);

    private static string RuleIdentityText(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        ReadValue(snapshot, entryId) is SecurityPolicyRuleReferenceValue identity ? identity.RuleId : entryId;

    private static string SelectedEnumId(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Tag: string token } ? token : string.Empty;

    private static void AddEnumItems(ComboBox combo, IEnumerable<(string Token, string Label)> items)
    {
        foreach ((string token, string label) in items)
        {
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = token });
        }
    }

    private static string[] ParseList(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string FormatListItem(string value) => value switch
    {
        "any" => SecpolStrings.Get("Any"),
        "domain" => SecpolStrings.Get("Domain"),
        "private" => SecpolStrings.Get("Private"),
        "public" => SecpolStrings.Get("Public"),
        _ => value,
    };

    private static string InterfaceTypeText(long value)
    {
        if (value < 0 || (value & ~7L) != 0)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        var labels = new List<string>();
        if ((value & 1) != 0) labels.Add(SecpolStrings.Get("FirewallInterfaceWired"));
        if ((value & 2) != 0) labels.Add(SecpolStrings.Get("FirewallInterfaceWireless"));
        if ((value & 4) != 0) labels.Add(SecpolStrings.Get("FirewallInterfaceRemoteAccess"));
        return labels.Count == 0 ? SecpolStrings.Get("Any") : string.Join(", ", labels);
    }

    private static long ParseInterfaceTypeMask(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text.Trim(), SecpolStrings.Get("Any"), StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long numeric))
        {
            return numeric;
        }

        long mask = 0;
        foreach (string item in ParseList(text))
        {
            long bit = item switch
            {
                "Wired" => 1,
                "Wireless" => 2,
                "Remote access" => 4,
                _ => 0,
            };
            if (bit == 0 || (mask & bit) != 0)
            {
                return -1;
            }

            mask |= bit;
        }

        return mask == 0 ? -1 : mask;
    }

    private static string FormatSecurityFilterDetails(SecurityPolicyFamilySnapshot snapshot, string prefix)
    {
        var fields = new (string Token, string Label)[]
        {
            ("local-users", "Local users"),
            ("remote-users", "Remote users"),
            ("remote-machines", "Remote machines"),
        };
        var lines = new List<string>();
        foreach ((string token, string label) in fields)
        {
            SecurityPolicyEntryReadOutcome? outcome = snapshot.Entries.FirstOrDefault(entry => entry.EntryId == prefix + "." + token);
            if (outcome is null)
            {
                continue;
            }

            string value = outcome.Entry?.Configured switch
            {
                { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } configured } => FormatSecurityFilterValue(configured),
                { Status: SecurityPolicyConfiguredValueStatus.NotConfigured } => SecpolStrings.Get("NotConfigured"),
                { Status: SecurityPolicyConfiguredValueStatus.Denied } => SecpolStrings.Get("AccessDenied"),
                _ => outcome.Status switch
                {
                    SecurityPolicyEntryReadStatus.Unsupported => SecpolStrings.Get("Unsupported"),
                    SecurityPolicyEntryReadStatus.Denied => SecpolStrings.Get("AccessDenied"),
                    SecurityPolicyEntryReadStatus.Failed => SecpolStrings.Get("Failed"),
                    _ => SecpolStrings.Get("Unknown"),
                },
            };
            if (outcome.Status is not SecurityPolicyEntryReadStatus.Read)
            {
                value += $" ({outcome.Status})";
            }

            lines.Add($"{label}: {value}");
        }

        return lines.Count == 0 ? SecpolStrings.Get("FirewallRuleNoSecurityFilterStatus") : string.Join(Environment.NewLine, lines);
    }

    private static string FormatSecurityFilterValue(SecurityPolicyValue value) => value switch
    {
        SecurityPolicyStringValue text => EscapeControlCharacters(text.Value),
        SecurityPolicyStringListValue list => string.Join(", ", list.Values.Select(EscapeControlCharacters)),
        SecurityPolicyEnumValue token => token.ValueId,
        SecurityPolicyBooleanValue boolean => boolean.Value ? SecpolStrings.Get("True") : SecpolStrings.Get("False"),
        SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        _ => SecpolStrings.Get("Unknown"),
    };

    private static string EscapeControlCharacters(string value) => string.Concat(value.Select(character =>
        char.IsControl(character) ? $"\\u{(int)character:X4}" : character.ToString()));

    private static ClassicPropertySheetDefinition CreateDefinition(
        SecurityPolicyFamilySnapshot snapshot,
        string identityEntryId,
        bool allowEditing)
    {
        string caption = snapshot.Family == SecurityPolicyFamily.ConnectionSecurity
            ? SecpolStrings.Get("ConnectionSecurityRulePropertiesCaption")
            : SecpolStrings.Get("FirewallRulePropertiesCaption");
        ClassicDialogDefinition frame = new(
            caption,
            "BWC Firewall rule properties sheet",
            470,
            510,
            [
                Button(1, "SecpolFirewallRulePropertiesOk", SecpolStrings.Get("PropertiesOk"), 292, 483, 52, isDefault: true),
                Button(2, "SecpolFirewallRulePropertiesCancel", SecpolStrings.Get("PropertiesCancel"), 348, 483, 60),
                Button(ApplyButtonId, "SecpolFirewallRulePropertiesApply", SecpolStrings.Get("PropertiesApply"), 412, 483, 52, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        bool editable = allowEditing && snapshot.Family == SecurityPolicyFamily.Firewall;
        var controls = new List<ClassicControlDefinition>
        {
            Label(6401, "SecpolFirewallRuleIdentityLabel", SecpolStrings.Get("IdentityColumn"), 7, 7, 84, 10),
            Edit(6402, "SecpolFirewallRuleIdentity", SecpolStrings.Get("IdentityColumn"), 98, 5, 358, 20, readOnly: true),
            Label(6403, "SecpolFirewallRuleDisplayNameLabel", SecpolStrings.Get("FirewallRuleDisplayNameLabel"), 7, 31, 84, 10),
            Edit(6404, "SecpolFirewallRuleDisplayName", SecpolStrings.Get("FirewallRuleDisplayNameLabel"), 98, 29, 358, 20, disabled: !editable),
            Label(6405, "SecpolFirewallRuleDescriptionLabel", SecpolStrings.Get("FirewallRuleDescriptionLabel"), 7, 55, 84, 10),
            Edit(6406, "SecpolFirewallRuleDescription", SecpolStrings.Get("FirewallRuleDescriptionLabel"), 98, 53, 358, 32, multiline: true, disabled: !editable),
            Label(6407, "SecpolFirewallRuleDirectionLabel", SecpolStrings.Get("DirectionColumn"), 7, 91, 84, 10),
            Combo(6408, "SecpolFirewallRuleDirection", SecpolStrings.Get("DirectionColumn"), 98, 88, 150, !editable),
            Label(6409, "SecpolFirewallRuleActionLabel", SecpolStrings.Get("FirewallRuleActionLabel"), 260, 91, 84, 10),
            Combo(6410, "SecpolFirewallRuleAction", SecpolStrings.Get("FirewallRuleActionLabel"), 348, 88, 108, !editable),
            CheckBox(6411, "SecpolFirewallRuleEnabled", SecpolStrings.Get("FirewallRuleEnabledLabel"), 98, 112, 180, !editable),
            Label(6412, "SecpolFirewallRuleProtocolLabel", SecpolStrings.Get("FirewallRuleProtocolLabel"), 7, 136, 84, 10),
            Edit(6413, "SecpolFirewallRuleProtocol", SecpolStrings.Get("FirewallRuleProtocolLabel"), 98, 134, 150, disabled: !editable),
            Label(6414, "SecpolFirewallRuleLocalPortsLabel", SecpolStrings.Get("FirewallRuleLocalPortsLabel"), 260, 136, 84, 10),
            Edit(6415, "SecpolFirewallRuleLocalPorts", SecpolStrings.Get("FirewallRuleLocalPortsLabel"), 348, 134, 108, disabled: !editable),
            Label(6416, "SecpolFirewallRuleRemotePortsLabel", SecpolStrings.Get("FirewallRuleRemotePortsLabel"), 7, 160, 84, 10),
            Edit(6417, "SecpolFirewallRuleRemotePorts", SecpolStrings.Get("FirewallRuleRemotePortsLabel"), 98, 158, 150, disabled: !editable),
            Label(6418, "SecpolFirewallRuleLocalAddressesLabel", SecpolStrings.Get("FirewallRuleLocalAddressesLabel"), 260, 160, 84, 10),
            Edit(6419, "SecpolFirewallRuleLocalAddresses", SecpolStrings.Get("FirewallRuleLocalAddressesLabel"), 348, 158, 108, disabled: !editable),
            Label(6420, "SecpolFirewallRuleRemoteAddressesLabel", SecpolStrings.Get("FirewallRuleRemoteAddressesLabel"), 7, 184, 84, 10),
            Edit(6421, "SecpolFirewallRuleRemoteAddresses", SecpolStrings.Get("FirewallRuleRemoteAddressesLabel"), 98, 182, 150, disabled: !editable),
            Label(6422, "SecpolFirewallRuleProgramLabel", SecpolStrings.Get("FirewallRuleProgramLabel"), 260, 184, 84, 10),
            Edit(6423, "SecpolFirewallRuleProgram", SecpolStrings.Get("FirewallRuleProgramLabel"), 348, 182, 108, disabled: !editable),
            Label(6424, "SecpolFirewallRuleServiceLabel", SecpolStrings.Get("FirewallRuleServiceLabel"), 7, 208, 84, 10),
            Edit(6425, "SecpolFirewallRuleService", SecpolStrings.Get("FirewallRuleServiceLabel"), 98, 206, 150, disabled: !editable),
            Label(6426, "SecpolFirewallRuleProfilesLabel", SecpolStrings.Get("FirewallRuleProfilesLabel"), 260, 208, 84, 10),
            Edit(6427, "SecpolFirewallRuleProfiles", SecpolStrings.Get("FirewallRuleProfilesLabel"), 348, 206, 108, disabled: !editable),
            Label(6428, "SecpolFirewallRuleInterfacesLabel", SecpolStrings.Get("FirewallRuleInterfacesLabel"), 7, 232, 84, 10),
            Edit(6429, "SecpolFirewallRuleInterfaces", SecpolStrings.Get("FirewallRuleInterfacesLabel"), 98, 230, 150, disabled: !editable),
            Label(6430, "SecpolFirewallRuleInterfaceTypesLabel", SecpolStrings.Get("FirewallRuleInterfaceTypesLabel"), 260, 232, 84, 10),
            Edit(6431, "SecpolFirewallRuleInterfaceTypes", SecpolStrings.Get("FirewallRuleInterfaceTypesLabel"), 348, 230, 108, disabled: !editable),
            Label(6432, "SecpolFirewallRuleAuthenticationLabel", SecpolStrings.Get("FirewallRuleAuthenticationLabel"), 7, 256, 84, 10),
            Combo(6433, "SecpolFirewallRuleAuthentication", SecpolStrings.Get("FirewallRuleAuthenticationLabel"), 98, 253, 150, !editable),
            Label(6434, "SecpolFirewallRuleEncryptionLabel", SecpolStrings.Get("FirewallRuleEncryptionLabel"), 260, 256, 84, 10),
            Combo(6435, "SecpolFirewallRuleEncryption", SecpolStrings.Get("FirewallRuleEncryptionLabel"), 348, 253, 108, !editable),
            CheckBox(6436, "SecpolFirewallRuleOverrideBlockRules", SecpolStrings.Get("FirewallRuleOverrideBlockRulesLabel"), 98, 276, 358, !editable),
            Label(6437, "SecpolFirewallRuleSecurityFiltersLabel", SecpolStrings.Get("FirewallRuleSecurityFiltersLabel"), 7, 301, 449, 10),
            Edit(6438, "SecpolFirewallRuleSecurityFilters", SecpolStrings.Get("FirewallRuleSecurityFiltersLabel"), 7, 314, 449, 28, readOnly: true, multiline: true),
            Label(6439, "SecpolFirewallRulePropertiesStatus", string.Empty, 7, 345, 449, 20, wrap: true),
        };
        var page = new ClassicDialogDefinition(
            string.Empty,
            "BWC Firewall rule detail page",
            464,
            370,
            controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
        return new ClassicPropertySheetDefinition(frame, [new ClassicPropertySheetPageDefinition(SecpolStrings.Get("PropertiesTab"), page, 7, 24)]);
    }

    private static ClassicControlDefinition Button(int id, string automationId, string text, int x, int y, int width, bool isDefault = false, bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14) { IsDefault = isDefault, Disabled = disabled, TabStop = true };

    private static ClassicControlDefinition Label(int id, string automationId, string text, int x, int y, int width, int height, bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private static ClassicControlDefinition Edit(int id, string automationId, string name, int x, int y, int width, int height = 16,
        bool readOnly = false, bool multiline = false, bool disabled = false) =>
        new(ClassicControlKind.Edit, id, automationId, name, x, y, width, height)
        {
            ReadOnly = readOnly,
            Multiline = multiline,
            Disabled = disabled,
            TabStop = !readOnly && !disabled,
        };

    private static ClassicControlDefinition Combo(int id, string automationId, string text, int x, int y, int width, bool disabled) =>
        new(ClassicControlKind.ComboBox, id, automationId, text, x, y, width, 18) { Disabled = disabled, TabStop = !disabled };

    private static ClassicControlDefinition CheckBox(int id, string automationId, string text, int x, int y, int width, bool disabled) =>
        new(ClassicControlKind.CheckBox, id, automationId, text, x, y, width, 14) { Disabled = disabled, TabStop = !disabled };
}
