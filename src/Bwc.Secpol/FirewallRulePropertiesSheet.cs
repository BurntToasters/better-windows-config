using System.Collections.Immutable;
using System.Globalization;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A sparse editor for one locally configured firewall rule and its linked filter options.</summary>
internal sealed class FirewallRulePropertiesSheet : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly string _identityEntryId;
    private readonly string _prefix;
    private readonly bool _allowEditing;
    private readonly TextBox _identity;
    private readonly RuleEditor[] _editors;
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
        : base(CreateDefinition(snapshot, allowEditing))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _identityEntryId = identityEntryId ?? throw new ArgumentNullException(nameof(identityEntryId));
        _prefix = identityEntryId[..^".identity".Length];
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _allowEditing = allowEditing && snapshot.Family == SecurityPolicyFamily.Firewall;

        _identity = RequireControl<TextBox>("SecpolFirewallRuleIdentity");
        _securityFilters = RequireControl<TextBox>("SecpolFirewallRuleSecurityFilters");
        _status = RequireControl<TextBlock>("SecpolFirewallRulePropertiesStatus");
        _editors =
        [
            TextEditor("display-name", "SecpolFirewallRuleDisplayName", text => new SecurityPolicyStringValue(text)),
            TextEditor("description", "SecpolFirewallRuleDescription", text => new SecurityPolicyStringValue(text)),
            ChoiceEditor("direction", "SecpolFirewallRuleDirection", [("inbound", "Inbound"), ("outbound", "Outbound")]),
            ChoiceEditor("action", "SecpolFirewallRuleAction", [
                ("allow", "FirewallActionAllow"),
                ("block", "FirewallActionBlock"),
                ("allow-bypass", "FirewallActionAllowBypass"),
            ]),
            ChoiceEditor("authentication", "SecpolFirewallRuleAuthentication", [
                ("not-required", "FirewallAuthenticationNotRequired"),
                ("required", "FirewallAuthenticationRequired"),
                ("no-encap", "FirewallAuthenticationNoEncapsulation"),
            ]),
            ChoiceEditor("encryption", "SecpolFirewallRuleEncryption", [
                ("not-required", "FirewallEncryptionNotRequired"),
                ("required", "FirewallEncryptionRequired"),
                ("dynamic", "FirewallEncryptionDynamic"),
            ]),
            SwitchEditor("enabled", "SecpolFirewallRuleEnabled"),
            SwitchEditor("override-block-rules", "SecpolFirewallRuleOverrideBlockRules"),
            TextEditor("protocol", "SecpolFirewallRuleProtocol", text => new SecurityPolicyStringValue(text.Trim())),
            TextEditor("local-ports", "SecpolFirewallRuleLocalPorts", ListOf),
            TextEditor("remote-ports", "SecpolFirewallRuleRemotePorts", ListOf),
            TextEditor("local-addresses", "SecpolFirewallRuleLocalAddresses", ListOf),
            TextEditor("remote-addresses", "SecpolFirewallRuleRemoteAddresses", ListOf),
            TextEditor("program", "SecpolFirewallRuleProgram", text => new SecurityPolicyStringValue(text)),
            TextEditor("service", "SecpolFirewallRuleService", text => new SecurityPolicyStringValue(text)),
            TextEditor("profiles", "SecpolFirewallRuleProfiles", text => ListOf(text.ToLowerInvariant())),
            TextEditor("interfaces", "SecpolFirewallRuleInterfaces", ListOf),
            TextEditor("interface-types", "SecpolFirewallRuleInterfaceTypes", text => new SecurityPolicyIntegerValue(ParseInterfaceTypeMask(text))),
        ];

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

        FirewallRuleProblem? problem = changes
            .OfType<SecurityPolicySetValueChange>()
            .Select(change => FirewallRuleValidator.CheckField(change.EntryId[(_prefix.Length + 1)..], change.Value))
            .FirstOrDefault(item => item is not null);
        if (problem is not null)
        {
            SetStatus(FirewallTexts.Describe(problem));
            return false;
        }

        SecurityPolicyApplyResult? result = await ApplyAsync(changes);
        SecurityPolicyFamilySnapshot? latest = await FirewallRuleSaving.ReadLatestAsync(_provider, result);
        bool savedNotRefreshed = result is not null && FirewallPolicyProvider.IsSavedButNotRefreshed(result);
        bool complete = result?.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;
        if (latest is not null && (complete || savedNotRefreshed))
        {
            _snapshotUpdated(latest);
            LoadSnapshot(latest);
            SetStatus(savedNotRefreshed ? FirewallTexts.DescribeOutcome(result) : SecpolStrings.Get("FirewallRuleAppliedStatus"));

            // Nothing is open any more, but OK would close the sheet before anybody can read about the refresh.
            return complete;
        }

        if (latest is not null)
        {
            KeepDraftOn(latest);
        }
        else
        {
            foreach (RuleEditor editor in _editors.Where(editor => editor.Edit is not null))
            {
                editor.StoredValueUnknown = true;
            }
        }

        SetPageDirty(PageIndex, BuildChanges().Length > 0);
        SetStatus(complete ? SecpolStrings.Get("FirewallRuleReadbackFailedStatus") : FirewallTexts.DescribeOutcome(result));
        return false;
    }

    /// <summary>Asks for the changes. Null when the save ended with an error of the program.</summary>
    private async Task<SecurityPolicyApplyResult?> ApplyAsync(ImmutableArray<SecurityPolicyEntryChange> changes)
    {
        try
        {
            SecurityPolicyApplyResult result = await _provider.ApplyAsync(
                new SecurityPolicyChangeSet(SecurityPolicyFamily.Firewall, SecurityPolicyTarget.LocalMachine, _snapshot.Revision, changes),
                CancellationToken.None);
            if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp or SecurityPolicyApplyStatus.StaleRevision))
            {
                FirewallApplyDiagnostics.LogFailure("rule apply", result);
            }

            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("rule apply", error);
            return null;
        }
    }

    private void OnEditorChanged(object? sender, RoutedEventArgs args)
    {
        if (!_loading)
        {
            SetPageDirty(PageIndex, BuildChanges().Length > 0);
        }
    }

    /// <summary>
    /// The fields that the user edited. Each one is measured against the policy that the sheet was filled from last, so a
    /// field that another administrator changed is no edit of this user.
    /// </summary>
    private ImmutableArray<SecurityPolicyEntryChange> BuildChanges()
    {
        var changes = ImmutableArray.CreateBuilder<SecurityPolicyEntryChange>();
        foreach (RuleEditor editor in _editors)
        {
            if (editor.Edit is { } value)
            {
                changes.Add(new SecurityPolicySetValueChange(_prefix + "." + editor.Token, value));
            }
        }

        return changes.ToImmutable();
    }

    /// <summary>
    /// Adopts a newer snapshot after a refused or failed save. The edits of the user stay, and every other control shows the
    /// new value. From now on the edits are measured against the new values, so the first value of a field can be an edit.
    /// When the rule is gone, there is nothing to edit any more, and all controls are emptied.
    /// </summary>
    private void KeepDraftOn(SecurityPolicyFamilySnapshot latest)
    {
        _snapshotUpdated(latest);
        if (!IsEditableEntry(latest, _identityEntryId))
        {
            LoadSnapshot(latest);
            return;
        }

        _snapshot = latest;
        Load(keepEdits: true);
        _securityFilters.Text = FormatSecurityFilterDetails(latest, _prefix);
    }

    private void LoadSnapshot(SecurityPolicyFamilySnapshot snapshot)
    {
        _snapshot = snapshot;
        if (ReadValue(snapshot, _identityEntryId) is SecurityPolicyRuleReferenceValue identity)
        {
            _identity.Text = identity.RuleId;
        }

        Load(keepEdits: false);
        _securityFilters.Text = FormatSecurityFilterDetails(snapshot, _prefix);
        SetStatus(HasUnreadableDetails(snapshot, _prefix)
            ? SecpolStrings.Get("FirewallRulePartialDetailsStatus")
            : string.Empty);
        SetPageDirty(PageIndex, false);
    }

    private void Load(bool keepEdits)
    {
        _loading = true;
        try
        {
            foreach (RuleEditor editor in _editors)
            {
                string entryId = _prefix + "." + editor.Token;
                bool editable = _allowEditing && IsEditableEntry(_snapshot, entryId);
                editor.Load(ReadValue(_snapshot, entryId), editable, keepEdits);
                SetControlEnabled(editor.AutomationId, editable);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private RuleEditor TextEditor(string token, string automationId, Func<string, SecurityPolicyValue> parse)
    {
        TextBox box = RequireControl<TextBox>(automationId);
        var text = new ClassicEditText(box);
        box.TextChanged += OnEditorChanged;

        // The text of the box can be another one than the value, for example without a line break. Untouched text is no edit.
        return new RuleEditor(token, automationId, () => text.IsChanged ? parse(text.Text) : null, (value, keepEdit) =>
        {
            string edit = box.Text;
            text.Load(TextOf(value));
            if (keepEdit)
            {
                box.Text = edit;
            }
        });
    }

    private RuleEditor ChoiceEditor(string token, string automationId, IEnumerable<(string Token, string LabelKey)> choices)
    {
        ComboBox combo = RequireControl<ComboBox>(automationId);
        foreach ((string choice, string labelKey) in choices)
        {
            combo.Items.Add(new ComboBoxItem { Content = SecpolStrings.Get(labelKey), Tag = choice });
        }

        combo.SelectionChanged += OnEditorChanged;
        return new RuleEditor(
            token,
            automationId,
            () => combo.SelectedItem is ComboBoxItem { Tag: string choice } ? new SecurityPolicyEnumValue(choice) : null,
            (value, keepEdit) =>
            {
                if (!keepEdit)
                {
                    combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                        value is SecurityPolicyEnumValue choice && string.Equals(item.Tag as string, choice.ValueId, StringComparison.Ordinal));
                }
            });
    }

    private RuleEditor SwitchEditor(string token, string automationId)
    {
        CheckBox box = RequireControl<CheckBox>(automationId);
        box.Checked += OnEditorChanged;
        box.Unchecked += OnEditorChanged;
        return new RuleEditor(
            token,
            automationId,
            () => new SecurityPolicyBooleanValue(box.IsChecked == true),
            (value, keepEdit) => box.IsChecked = keepEdit ? box.IsChecked : value is SecurityPolicyBooleanValue { Value: true });
    }

    private static string TextOf(SecurityPolicyValue? value) => value switch
    {
        SecurityPolicyStringValue text => text.Value,
        SecurityPolicyStringListValue list => string.Join(", ", list.Values.Select(FormatListItem)),
        SecurityPolicyIntegerValue interfaceTypes => InterfaceTypeText(interfaceTypes.Value),
        _ => string.Empty,
    };

    private static bool HasUnreadableDetails(SecurityPolicyFamilySnapshot snapshot, string prefix) =>
        snapshot.Entries.Any(outcome => outcome.EntryId.StartsWith(prefix + ".", StringComparison.Ordinal) &&
            outcome.Status is SecurityPolicyEntryReadStatus.Denied or SecurityPolicyEntryReadStatus.Failed or SecurityPolicyEntryReadStatus.Unsupported);

    private void SetStatus(string message) => SetStaticText(_status, message);

    private static SecurityPolicyValue? ReadValue(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(outcome => outcome.EntryId == entryId && outcome.Status == SecurityPolicyEntryReadStatus.Read)
            ?.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured } configured
                ? configured.Value
                : null;

    private static bool IsEditableEntry(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.Count(outcome => outcome.EntryId == entryId) == 1 &&
        snapshot.Entries.First(outcome => outcome.EntryId == entryId) is
        { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Status: SecurityPolicyConfiguredValueStatus.Configured };

    private static SecurityPolicyStringListValue ListOf(string text) => new(ParseList(text));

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
            long bit = IsInterfaceType(item, "FirewallInterfaceWired") ? 1
                : IsInterfaceType(item, "FirewallInterfaceWireless") ? 2
                : IsInterfaceType(item, "FirewallInterfaceRemoteAccess") ? 4
                : 0;
            if (bit == 0 || (mask & bit) != 0)
            {
                return -1;
            }

            mask |= bit;
        }

        return mask == 0 ? -1 : mask;
    }

    private static bool IsInterfaceType(string text, string labelKey) =>
        string.Equals(text, SecpolStrings.Get(labelKey), StringComparison.OrdinalIgnoreCase);

    private static string FormatSecurityFilterDetails(SecurityPolicyFamilySnapshot snapshot, string prefix)
    {
        var fields = new (string Token, string Label)[]
        {
            ("local-users", SecpolStrings.Get("FirewallRuleLocalUsersLabel")),
            ("remote-users", SecpolStrings.Get("FirewallRuleRemoteUsersLabel")),
            ("remote-machines", SecpolStrings.Get("FirewallRuleRemoteComputersLabel")),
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

    private static ClassicPropertySheetDefinition CreateDefinition(SecurityPolicyFamilySnapshot snapshot, bool allowEditing)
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

    /// <summary>One field of the rule: its control, and the value that filled it.</summary>
    /// <param name="token">The field name of the engine.</param>
    /// <param name="automationId">The control that shows the field.</param>
    /// <param name="read">Gets the value in the control, or null when there is none or nobody touched it.</param>
    /// <param name="show">
    /// Takes a stored value and puts it in the control. Null empties it. When the second argument is true, the control keeps
    /// what the user entered.
    /// </param>
    private sealed class RuleEditor(
        string token,
        string automationId,
        Func<SecurityPolicyValue?> read,
        Action<SecurityPolicyValue?, bool> show)
    {
        private SecurityPolicyValue? _loaded;

        public string Token { get; } = token;

        public string AutomationId { get; } = automationId;

        /// <summary>
        /// True after a save of this field when the policy could not be read again. The policy can hold the sent value then,
        /// so the value that filled the control is an edit too.
        /// </summary>
        public bool StoredValueUnknown { get; set; }

        /// <summary>The value of the user, or null when the control means the same as the value that filled it.</summary>
        public SecurityPolicyValue? Edit =>
            _loaded is not { } loaded ? null
            : read() is { } value && !FirewallRuleValidator.SameValue(Token, loaded, value) ? value
            : StoredValueUnknown ? loaded
            : null;

        /// <summary>
        /// Takes the stored value. An edit of the user stays in the control when <paramref name="keepEdit"/> is true and it
        /// means something else than the stored value.
        /// </summary>
        public void Load(SecurityPolicyValue? value, bool editable, bool keepEdit)
        {
            bool keep = keepEdit && editable && value is not null &&
                Edit is { } edit && !FirewallRuleValidator.SameValue(Token, value, edit);
            _loaded = editable ? value : null;
            StoredValueUnknown = false;
            show(value, keep);
        }
    }
}
