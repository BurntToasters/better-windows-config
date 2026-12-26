using System.Collections.Immutable;
using System.Globalization;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Secpol.SecpolDialogControls;

namespace Bwc.Secpol;

/// <summary>A staged editor for documented SRP path, hash, and URL-zone Registry.pol records.</summary>
internal sealed class SoftwareRestrictionRulePropertiesSheet : SecpolRuleSheet
{
    private const uint InternetZone = 3;

    private readonly SoftwareRestrictionRuleKind _kind;
    private readonly Guid _ruleGuid;
    private readonly SecpolRuleText _description;
    private readonly SecpolRuleText _path;
    private readonly SecpolRuleText _hash;
    private readonly SecpolRuleText _hashFile;
    private readonly SecpolRuleText _hashSize;
    private readonly SecpolRuleChoice _hashAlgorithm;
    private readonly SecpolRuleChoice _zone;
    private readonly SecpolRuleChoice _level;
    private readonly TextBox _readOnlyDetails;
    private SoftwareRestrictionPolicyRuleValue? _original;
    private string _entryId;

    /// <summary>The entry that the last save wrote. It is another one than the stored one when the level changes.</summary>
    private string? _sentEntryId;

    public SoftwareRestrictionRulePropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome? outcome,
        SoftwareRestrictionRuleKind kind,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(CreateDefinition(outcome, kind), "SecpolSoftwareRestriction", SoftwareRestrictionStrings.Get, provider, snapshot, snapshotUpdated)
    {
        _kind = kind;
        var stored = outcome?.Entry?.Configured.Value as SoftwareRestrictionPolicyRuleValue;
        _ruleGuid = stored?.RuleGuid ?? Guid.NewGuid();
        _entryId = outcome?.EntryId ?? SoftwareRestrictionPolicyProvider.GetRuleEntryId(kind, 0, _ruleGuid);

        // Each kind has its own description box, and only the boxes of one kind are visible.
        _description = Text(kind switch
        {
            SoftwareRestrictionRuleKind.Hash => "SecpolSoftwareRestrictionHashDescription",
            SoftwareRestrictionRuleKind.Zone => "SecpolSoftwareRestrictionZoneDescription",
            _ => "SecpolSoftwareRestrictionPathDescription",
        });
        _path = Text("SecpolSoftwareRestrictionPathValue");
        _hash = Text("SecpolSoftwareRestrictionHashValue");
        _hashFile = Text("SecpolSoftwareRestrictionHashFriendlyName");
        _hashSize = Text("SecpolSoftwareRestrictionHashSize");
        _hashAlgorithm = new SecpolRuleChoice(
            RequireControl<ComboBox>("SecpolSoftwareRestrictionHashAlgorithm"), ("32771", "MD5"), ("32772", "SHA-1"));
        _zone = new SecpolRuleChoice(
            RequireControl<ComboBox>("SecpolSoftwareRestrictionZoneId"),
            ("0", SoftwareRestrictionStrings.Get("ZoneMyComputer")),
            ("1", SoftwareRestrictionStrings.Get("ZoneLocalIntranet")),
            ("2", SoftwareRestrictionStrings.Get("ZoneTrustedSites")),
            ("3", SoftwareRestrictionStrings.Get("ZoneInternet")),
            ("4", SoftwareRestrictionStrings.Get("ZoneRestrictedSites")));
        _level = new SecpolRuleChoice(
            RequireControl<ComboBox>("SecpolSoftwareRestrictionLevel"),
            (Id(0), SoftwareRestrictionStrings.Get("LevelDisallowed")),
            (Id(0x20000), SoftwareRestrictionStrings.Get("LevelBasicUser")),
            (Id(0x40000), SoftwareRestrictionStrings.Get("LevelUnrestricted")));
        _readOnlyDetails = RequireControl<TextBox>("SecpolSoftwareRestrictionReadOnlyDetails");
        ShowKind();

        Fill(stored, keepEdits: false);
        bool canEdit = provider is SoftwareRestrictionPolicyProvider && (outcome is null || stored is { CanEdit: true });
        Start(
            !canEdit ? SecpolRuleState.ReadOnly : stored is null ? SecpolRuleState.New : SecpolRuleState.Saved,
            _description, _path, _hash, _hashFile, _hashSize, _hashAlgorithm, _zone, _level);
    }

    protected override string EntryId => _entryId;

    protected override bool HasEdits => _description.IsChanged || _level.IsChanged || _kind switch
    {
        SoftwareRestrictionRuleKind.Path => _path.IsChanged,
        SoftwareRestrictionRuleKind.Hash => _hash.IsChanged || _hashFile.IsChanged || _hashSize.IsChanged || _hashAlgorithm.IsChanged,
        SoftwareRestrictionRuleKind.Zone => _zone.IsChanged,
        _ => false,
    };

    protected override bool CanRemove => _original is { CanRemove: true };

    /// <summary>
    /// The level is a part of the registry key, so another level is a new key. A rule with unknown data or with flags would
    /// lose them.
    /// </summary>
    private bool CanMove => State == SecpolRuleState.New || CanRemove && !_original!.RawValues.Any(value =>
        value.Name.Equals("SaferFlags", StringComparison.OrdinalIgnoreCase) && value.Data.Any(part => part != 0));

    protected override string ReadyStatusKey =>
        CanMove ? "RuleStatusReady" : CanRemove ? "RuleStatusLevelUnsupported" : "RuleStatusRemoveUnsupported";

    protected override SecpolRuleState LoadRule(SecurityPolicyFamilySnapshot snapshot, bool keepEdits)
    {
        // Another administrator can have moved the rule to another level, and it keeps its id then.
        SecurityPolicyEntryReadOutcome? outcome =
            snapshot.Entries.FirstOrDefault(entry => entry.EntryId == _sentEntryId) ??
            snapshot.Entries.FirstOrDefault(entry => entry.EntryId == _entryId) ??
            snapshot.Entries.FirstOrDefault(entry =>
                entry.Entry?.Configured.Value is SoftwareRestrictionPolicyRuleValue other && other.Kind == _kind && other.RuleGuid == _ruleGuid);
        if (outcome is null)
        {
            return SecpolRuleState.New;
        }

        if (outcome.Entry?.Configured.Value is not SoftwareRestrictionPolicyRuleValue { CanEdit: true } rule)
        {
            return SecpolRuleState.ReadOnly;
        }

        _entryId = outcome.EntryId;
        Fill(rule, keepEdits);
        return SecpolRuleState.Saved;
    }

    private void Fill(SoftwareRestrictionPolicyRuleValue? rule, bool keepEdits)
    {
        _original = rule;
        _description.Load(rule?.Description, keepEdits);
        _path.Load(rule?.ItemData, keepEdits);
        _hash.Load(rule?.ItemData, keepEdits);
        _hashFile.Load(rule?.FriendlyName, keepEdits);
        _hashSize.Load((rule?.ItemSize ?? 0).ToString(CultureInfo.InvariantCulture), keepEdits);
        _hashAlgorithm.Load(rule is { Kind: SoftwareRestrictionRuleKind.Hash } ? Id(rule.HashAlgorithm) : "32771", keepEdit: keepEdits);
        uint zone = rule?.ZoneId ?? InternetZone;
        _zone.Load(Id(zone), SoftwareRestrictionPolicyProvider.GetZoneDisplayName(zone), keepEdits);
        uint level = rule?.LevelId ?? 0;
        _level.Load(Id(level), SoftwareRestrictionPolicyProvider.GetLevelDisplayName(level), keepEdits);
        _readOnlyDetails.Text = rule is null ? string.Empty : Details(rule);
    }

    private static string Details(SoftwareRestrictionPolicyRuleValue rule)
    {
        IEnumerable<string> lines = rule.RawValues.Select(value =>
            SoftwareRestrictionStrings.Format("RawValueFormat", value.Name, value.Type, value.Data.Length));
        return string.Join(Environment.NewLine, rule.Kind == SoftwareRestrictionRuleKind.Certificate
            ? lines.Prepend($"{rule.CertificateStore}\\{rule.CertificateThumbprint}")
            : lines);
    }

    protected override Task<ImmutableArray<SecurityPolicyEntryChange>?> BuildChangesAsync()
    {
        if (BuildRule() is not { } rule)
        {
            SetStatus("RuleStatusInvalid");
            return Task.FromResult<ImmutableArray<SecurityPolicyEntryChange>?>(null);
        }

        _sentEntryId = State == SecpolRuleState.Saved && !_level.IsChanged
            ? _entryId
            : SoftwareRestrictionPolicyProvider.GetRuleEntryId(_kind, rule.LevelId, _ruleGuid);
        SecurityPolicyEntryChange change = new SecurityPolicySetValueChange(_sentEntryId, rule);

        // One change set moves the rule, so the policy never has two rules or none.
        ImmutableArray<SecurityPolicyEntryChange> changes = State == SecpolRuleState.Saved && _sentEntryId != _entryId
            ? [new SecurityPolicyRemoveValueChange(_entryId), change]
            : [change];
        return Task.FromResult<ImmutableArray<SecurityPolicyEntryChange>?>(changes);
    }

    /// <summary>The rule as the sheet shows it, with the stored value of everything that was not edited, or null.</summary>
    private SoftwareRestrictionPolicyRuleValue? BuildRule()
    {
        if (!uint.TryParse(_level.Shown, NumberStyles.None, CultureInfo.InvariantCulture, out uint level))
        {
            return null;
        }

        SoftwareRestrictionPolicyRuleValue rule =
            _original ?? new SoftwareRestrictionPolicyRuleValue(_kind, string.Empty, level, _ruleGuid, string.Empty, canEdit: true);

        // The provider makes the key of a new rule and of a moved one.
        rule = rule with
        {
            Description = _description.Text,
            LevelId = level,
            NativeKey = State == SecpolRuleState.Saved && !_level.IsChanged ? rule.NativeKey : string.Empty,
        };
        return _kind switch
        {
            SoftwareRestrictionRuleKind.Path when !string.IsNullOrWhiteSpace(_path.Text) => rule with { ItemData = _path.Text },
            SoftwareRestrictionRuleKind.Hash when !string.IsNullOrWhiteSpace(_hash.Text) &&
                uint.TryParse(_hashAlgorithm.Shown, NumberStyles.None, CultureInfo.InvariantCulture, out uint algorithm) &&
                ulong.TryParse(_hashSize.Text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong size) => rule with
                {
                    FriendlyName = _hashFile.Text,
                    ItemData = _hash.IsChanged ? _hash.Text.Trim().ToUpperInvariant() : _hash.Text,
                    ItemSize = size,
                    HashAlgorithm = algorithm,
                },
            SoftwareRestrictionRuleKind.Zone when uint.TryParse(_zone.Shown, NumberStyles.None, CultureInfo.InvariantCulture, out uint zone) =>
                rule with { ZoneId = zone },
            _ => null,
        };
    }

    protected override void UpdateCommandState()
    {
        base.UpdateCommandState();
        _level.Box.IsEnabled = CanEdit && CanMove;
    }

    private void ShowKind()
    {
        SetVisible([
            "SecpolSoftwareRestrictionPathDescriptionLabel", "SecpolSoftwareRestrictionPathDescription",
            "SecpolSoftwareRestrictionPathValueLabel", "SecpolSoftwareRestrictionPathValue",
        ], _kind == SoftwareRestrictionRuleKind.Path);
        SetVisible([
            "SecpolSoftwareRestrictionHashDescriptionLabel", "SecpolSoftwareRestrictionHashDescription",
            "SecpolSoftwareRestrictionHashFriendlyNameLabel", "SecpolSoftwareRestrictionHashFriendlyName",
            "SecpolSoftwareRestrictionHashValueLabel", "SecpolSoftwareRestrictionHashValue",
            "SecpolSoftwareRestrictionHashSizeLabel", "SecpolSoftwareRestrictionHashSize",
            "SecpolSoftwareRestrictionHashAlgorithmLabel", "SecpolSoftwareRestrictionHashAlgorithm",
        ], _kind == SoftwareRestrictionRuleKind.Hash);
        SetVisible([
            "SecpolSoftwareRestrictionZoneDescriptionLabel", "SecpolSoftwareRestrictionZoneDescription",
            "SecpolSoftwareRestrictionZoneIdLabel", "SecpolSoftwareRestrictionZoneId",
        ], _kind == SoftwareRestrictionRuleKind.Zone);
        bool hasEditor = _kind is SoftwareRestrictionRuleKind.Path or SoftwareRestrictionRuleKind.Hash or SoftwareRestrictionRuleKind.Zone;
        SetVisible(["SecpolSoftwareRestrictionLevelLabel", "SecpolSoftwareRestrictionLevel"], hasEditor);
        SetVisible(["SecpolSoftwareRestrictionReadOnlyDetails"], !hasEditor);
    }

    private static string Id(uint value) => value.ToString(CultureInfo.InvariantCulture);

    private SecpolRuleText Text(string automationId) => new(RequireControl<TextBox>(automationId));

    private static ClassicDialogDefinition CreateDefinition(
        SecurityPolicyEntryReadOutcome? outcome,
        SoftwareRestrictionRuleKind kind)
    {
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
        return new ClassicDialogDefinition(caption, SoftwareRestrictionStrings.Get("DialogHelpText"), 460, 365, Controls(kind, editable, outcome is not null))
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static ClassicControlDefinition[] Controls(SoftwareRestrictionRuleKind kind, bool editable, bool hasOutcome)
    {
        // The level is the last row of each kind.
        int levelY = kind switch
        {
            SoftwareRestrictionRuleKind.Hash => 183,
            SoftwareRestrictionRuleKind.Zone => 227,
            _ => 51,
        };
        return
        [
            Label(8201, "SecpolSoftwareRestrictionPathDescriptionLabel", SoftwareRestrictionStrings.Get("RuleDescription"), 7, 10, 115, 12),
            Edit(8202, "SecpolSoftwareRestrictionPathDescription", SoftwareRestrictionStrings.Get("RuleDescription"), 124, 7, 320, disabled: !editable),
            Label(8203, "SecpolSoftwareRestrictionPathValueLabel", SoftwareRestrictionStrings.Get("PathValue"), 7, 32, 115, 12),
            Edit(8204, "SecpolSoftwareRestrictionPathValue", SoftwareRestrictionStrings.Get("PathValue"), 124, 29, 320, disabled: !editable),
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
            Label(8205, "SecpolSoftwareRestrictionLevelLabel", SoftwareRestrictionStrings.Get("SecurityLevel"), 7, levelY + 3, 115, 12),
            Combo(8206, "SecpolSoftwareRestrictionLevel", SoftwareRestrictionStrings.Get("SecurityLevel"), 124, levelY, 220, disabled: !editable),
            Edit(8221, "SecpolSoftwareRestrictionReadOnlyDetails", SoftwareRestrictionStrings.Get("RuleDetails"), 7, 230, 437, 48, readOnly: true, multiline: true),
            Label(8222, "SecpolSoftwareRestrictionConfirmRemoveText", SoftwareRestrictionStrings.Get("RuleStatusRemoveConfirm"), 7, 282, 280, 22, wrap: true),
            Button(ConfirmRemoveButtonId, "SecpolSoftwareRestrictionConfirmRemove", SoftwareRestrictionStrings.Get("ConfirmRemove"), 315, 282, 122, disabled: true),
            Label(8223, "SecpolSoftwareRestrictionStatus", SoftwareRestrictionStrings.Get("RuleStatusReady"), 7, 306, 437, 24, wrap: true),
            Button(RemoveButtonId, "SecpolSoftwareRestrictionRemoveRule", SoftwareRestrictionStrings.Get("RemoveRule"), 7, 335, 90, disabled: !editable || !hasOutcome),
            Button(1, "SecpolSoftwareRestrictionOk", SecpolStrings.Get("PropertiesOk"), 266, 335, 52, isDefault: true),
            Button(2, "SecpolSoftwareRestrictionCancel", SecpolStrings.Get("PropertiesCancel"), 322, 335, 60),
            Button(ApplyButtonId, "SecpolSoftwareRestrictionApply", SecpolStrings.Get("PropertiesApply"), 386, 335, 58, disabled: !editable),
        ];
    }
}
