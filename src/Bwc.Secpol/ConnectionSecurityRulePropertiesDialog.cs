using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Secpol.SecpolDialogControls;

namespace Bwc.Secpol;

/// <summary>Shows source-aware rule details and stages only its Local GPO description.</summary>
internal sealed class ConnectionSecurityRulePropertiesDialog : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private const int UndoButtonId = 6707;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly string _identityEntryId;
    private readonly TextBox _description;
    private readonly ClassicEditText _descriptionText;
    private readonly TextBox _details;
    private readonly TextBlock _status;
    private readonly Button _undo;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome? _descriptionOutcome;
    private string _lastObservedDescription = string.Empty;
    private bool _allowEditing;
    private bool _loading;

    public ConnectionSecurityRulePropertiesDialog(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        string identityEntryId,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(CreateDefinition())
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _identityEntryId = identityEntryId ?? throw new ArgumentNullException(nameof(identityEntryId));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        if (snapshot.Family != SecurityPolicyFamily.ConnectionSecurity ||
            !identityEntryId.StartsWith("connection-security.rule.", StringComparison.Ordinal) ||
            !identityEntryId.EndsWith(".identity", StringComparison.Ordinal))
        {
            throw new ArgumentException("The properties view requires a connection-security identity from its snapshot.", nameof(identityEntryId));
        }

        _description = RequireControl<TextBox>("SecpolConnectionSecurityRuleDescription");
        _descriptionText = new ClassicEditText(_description);
        _details = RequireControl<TextBox>("SecpolConnectionSecurityRuleDetails");
        _status = RequireControl<TextBlock>("SecpolPropertyStatus");
        _undo = RequireControl<Button>("SecpolConnectionSecurityRuleUndo");
        _description.TextChanged += OnDescriptionChanged;
        _undo.Click += OnUndoClicked;
        LoadSnapshot(snapshot);
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (pageIndex != PageIndex || !_allowEditing || _descriptionOutcome is null)
        {
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionReadOnly"));
            return false;
        }

        if (!_descriptionText.IsChanged)
        {
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionNoChanges"));
            return true;
        }

        string sent = _descriptionText.Text;
        var changeSet = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.ConnectionSecurity,
            SecurityPolicyTarget.LocalMachine,
            _snapshot.Revision,
            ImmutableArray.Create<SecurityPolicyEntryChange>(
                new SecurityPolicySetValueChange(_descriptionOutcome.EntryId, new SecurityPolicyStringValue(sent))));
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(changeSet, CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            SetStatus(SecpolSaveText.Failure(error));
            return false;
        }

        // Only the policy refresh of Windows failed then. The new description is saved and was checked.
        bool savedButNotRefreshed = FirewallPolicyProvider.IsSavedButNotRefreshed(result);
        bool saved = savedButNotRefreshed || result.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;
        if (!saved && result.Status is not (SecurityPolicyApplyStatus.StaleRevision or SecurityPolicyApplyStatus.PartialFailure))
        {
            SetStatus(result.Status == SecurityPolicyApplyStatus.AccessDenied
                ? SecpolStrings.Get("ConnectionSecurityRuleDescriptionAccessDenied")
                : SecpolSaveText.Failure(result));
            return false;
        }

        SecurityPolicyFamilySnapshot? latest = FindRefreshedSnapshot(result) ?? await TryReadLatestAsync();
        if (latest is null)
        {
            ShowUnreadable(result, saved);
            return false;
        }

        // A refused text stays in the box, and so does a text that was typed while the save ran.
        LoadSnapshot(latest, keepDraft: !saved || _descriptionText.Text != sent);
        _snapshotUpdated(latest);
        if (!saved)
        {
            SetStatus(SecpolStrings.Get(result.Status switch
            {
                SecurityPolicyApplyStatus.PartialFailure => "ConnectionSecurityRuleDescriptionPartialRefreshed",
                _ when !_allowEditing => "ConnectionSecurityRuleDescriptionReadOnly",
                _ when !_descriptionText.IsChanged => "ConnectionSecurityRuleDescriptionStaleSame",
                _ => "ConnectionSecurityRuleDescriptionStale",
            }));
            return false;
        }

        if (!string.Equals(StoredDescription(_descriptionOutcome), sent, StringComparison.Ordinal))
        {
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionReadbackMismatch"));
            return false;
        }

        // A text that was typed while the save ran is not saved yet, so the page stays changed.
        bool typedMore = _descriptionText.IsChanged;
        SetStatus(SecpolStrings.Get(typedMore ? "ConnectionSecurityRuleDescriptionPending"
            : savedButNotRefreshed ? "ConnectionSecurityRuleDescriptionAppliedNotRefreshed"
            : "ConnectionSecurityRuleDescriptionApplied"));
        return !typedMore;
    }

    /// <summary>Shows what is known about a save after which the rule could not be read.</summary>
    private void ShowUnreadable(SecurityPolicyApplyResult result, bool saved)
    {
        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionStaleUnread"));
            return;
        }

        SetPageDirty(PageIndex, false);
        if (saved)
        {
            SetStatus(SecpolStrings.Get(result.Wrote
                ? "ConnectionSecurityRuleDescriptionReadbackFailedAfterWrite"
                : "ConnectionSecurityRuleDescriptionReadbackFailed"));
            return;
        }

        _allowEditing = false;
        _description.IsEnabled = false;
        _description.IsTabStop = false;
        _undo.IsEnabled = false;
        SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionPartialUnavailable"));
    }

    private void OnDescriptionChanged(object sender, RoutedEventArgs args)
    {
        if (_loading)
        {
            return;
        }

        string currentDescription = _description.Text;
        if (string.Equals(currentDescription, _lastObservedDescription, StringComparison.Ordinal))
        {
            return;
        }

        _lastObservedDescription = currentDescription;

        UpdateCommandState();
        SetStatus(SecpolStrings.Get(_descriptionText.IsChanged
            ? "ConnectionSecurityRuleDescriptionPending"
            : "ConnectionSecurityRuleDescriptionNoChanges"));
    }

    private void OnUndoClicked(object sender, RoutedEventArgs args)
    {
        if (!_allowEditing)
        {
            return;
        }

        _descriptionText.Load(StoredDescription(_descriptionOutcome));
        _lastObservedDescription = _description.Text;
        UpdateCommandState();
        SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionUndo"));
    }

    /// <summary>
    /// Shows the rule of a snapshot. The text that the user typed stays in the box when <paramref name="keepDraft"/> is true
    /// and the rule can still be edited.
    /// </summary>
    private void LoadSnapshot(SecurityPolicyFamilySnapshot snapshot, bool keepDraft = false)
    {
        _loading = true;
        try
        {
            string? draft = keepDraft && _descriptionText.IsChanged ? _description.Text : null;
            _snapshot = snapshot;
            string prefix = _identityEntryId[..^".identity".Length];
            SecurityPolicyEntryReadOutcome? identity = FindUniqueOutcome(snapshot, _identityEntryId);
            SecurityPolicyEntryReadOutcome? description = FindUniqueOutcome(snapshot, prefix + ".description");
            _descriptionOutcome = description;
            _allowEditing = IsEditableDescription(snapshot, identity, description);
            _descriptionText.Load(StoredDescription(description));
            if (draft is not null && _allowEditing)
            {
                _description.Text = draft;
            }

            _lastObservedDescription = _description.Text;
            _description.IsEnabled = _allowEditing;
            _description.IsTabStop = _allowEditing;
            if (_allowEditing && description?.Entry?.Definition.Constraint is SecurityPolicyStringConstraint { MaximumLength: { } maximum })
            {
                _description.MaxLength = maximum;
            }

            _details.Text = FormatDetails(snapshot, _identityEntryId);
            UpdateCommandState();
            SetStatus(_allowEditing
                ? string.Empty
                : SecpolStrings.Get("ConnectionSecurityRuleDescriptionReadOnly"));
        }
        finally
        {
            _loading = false;
        }
    }

    private static string StoredDescription(SecurityPolicyEntryReadOutcome? description) =>
        description?.Entry?.Configured is
            { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyStringValue configured }
            ? configured.Value
            : string.Empty;

    private static bool IsEditableDescription(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome? identity,
        SecurityPolicyEntryReadOutcome? description)
    {
        if (snapshot.Family != SecurityPolicyFamily.ConnectionSecurity ||
            snapshot.Target != SecurityPolicyTarget.LocalMachine ||
            identity?.Status != SecurityPolicyEntryReadStatus.Read ||
            identity.Entry?.Configured is not
                { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyRuleReferenceValue reference } ||
            !reference.RuleId.StartsWith("key:", StringComparison.Ordinal) ||
            description?.Status != SecurityPolicyEntryReadStatus.Read ||
            description.Entry?.Definition.ValueKind != SecurityPolicyValueKind.String ||
            description.Entry.Configured is not
                { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyStringValue })
        {
            return false;
        }

        int matchingIdentityCount = snapshot.Entries.Count(outcome =>
            outcome.Entry?.Configured.Value is SecurityPolicyRuleReferenceValue candidate &&
            string.Equals(candidate.RuleId, reference.RuleId, StringComparison.Ordinal));
        return matchingIdentityCount == 1;
    }

    private static string FormatDetails(SecurityPolicyFamilySnapshot snapshot, string identityEntryId)
    {
        string prefix = identityEntryId[..^".identity".Length];
        SecurityPolicyEntryReadOutcome[] entries = snapshot.Entries
            .Where(outcome => outcome.EntryId.StartsWith(prefix + ".", StringComparison.Ordinal))
            .OrderBy(outcome => FieldOrder(outcome.EntryId[(prefix.Length + 1)..]))
            .ThenBy(outcome => outcome.EntryId, StringComparer.Ordinal)
            .ToArray();
        var text = new StringBuilder();
        text.AppendLine(SecpolStrings.Get("ConnectionSecurityRuleDetailsSummary"));
        text.AppendLine(EffectiveSourceSummary(snapshot, entries));
        text.AppendLine();

        foreach (SecurityPolicyEntryReadOutcome outcome in entries)
        {
            string field = outcome.EntryId[(prefix.Length + 1)..];
            string label = FieldLabel(field);
            string configured = FormatConfigured(outcome);
            string effective = outcome.Entry?.Effective.Availability switch
            {
                SecurityPolicyEffectiveValueAvailability.Available when outcome.Entry.Effective.Value is { } value => FormatValue(value),
                SecurityPolicyEffectiveValueAvailability.Denied => SecpolStrings.Get("AccessDenied"),
                SecurityPolicyEffectiveValueAvailability.NotApplicable => SecpolStrings.Get("NotApplicable"),
                _ => SecpolStrings.Get("Unknown"),
            };
            text.Append(label)
                .Append(": ")
                .Append(configured)
                .Append("    ")
                .Append(SecpolStrings.Get("EffectiveColumn"))
                .Append(": ")
                .AppendLine(effective);
        }

        return text.ToString().TrimEnd();
    }

    private static string EffectiveSourceSummary(
        SecurityPolicyFamilySnapshot snapshot,
        IReadOnlyCollection<SecurityPolicyEntryReadOutcome> ruleEntries)
    {
        SecurityPolicyEntryReadOutcome? enumeration = FindUniqueOutcome(
            snapshot,
            FirewallPolicyProvider.ConnectionSecurityActiveRuleEnumerationEntryId);
        if (enumeration?.Entry?.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Denied)
        {
            return SecpolStrings.Get("ConnectionSecurityRuleEffectiveDenied");
        }

        if (enumeration?.Status == SecurityPolicyEntryReadStatus.Failed)
        {
            return SecpolStrings.Get("ConnectionSecurityRuleEffectiveFailed");
        }

        bool hasEffectiveValue = ruleEntries.Any(outcome =>
            outcome.Entry?.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Available);
        return hasEffectiveValue
            ? SecpolStrings.Get("ConnectionSecurityRuleEffectiveMatched")
            : SecpolStrings.Get("ConnectionSecurityRuleEffectiveUnknown");
    }

    /// <summary>The fields of a rule in the order of the details, with the key of their label.</summary>
    private static readonly (string Field, string LabelKey)[] Fields =
    [
        ("display-name", "FirewallRuleDisplayNameLabel"),
        ("description", "FirewallRuleDescriptionLabel"),
        ("inbound-security", "InboundSecurityColumn"),
        ("outbound-security", "OutboundSecurityColumn"),
        ("mode", "ConnectionSecurityFieldMode"),
        ("profiles", "FirewallRuleProfilesLabel"),
        ("tunnel-type", "ConnectionSecurityFieldTunnelType"),
        ("local-tunnel-endpoints", "ConnectionSecurityFieldLocalTunnelEndpoints"),
        ("remote-tunnel-endpoints", "ConnectionSecurityFieldRemoteTunnelEndpoints"),
        ("remote-tunnel-endpoint-dns", "ConnectionSecurityFieldRemoteTunnelEndpointDns"),
        ("users", "ConnectionSecurityFieldUsers"),
        ("machines", "ConnectionSecurityFieldMachines"),
        ("require-authorization", "ConnectionSecurityFieldRequireAuthorization"),
        ("bypass-tunnel-if-encrypted", "ConnectionSecurityFieldBypassTunnelIfEncrypted"),
        ("allow-set-key", "ConnectionSecurityFieldAllowSetKey"),
        ("allow-watch-key", "ConnectionSecurityFieldAllowWatchKey"),
        ("max-return-path-lifetime", "ConnectionSecurityFieldMaxReturnPathLifetime"),
        ("main-mode-crypto-set", "ConnectionSecurityFieldMainModeCryptoSet"),
        ("quick-mode-crypto-set", "ConnectionSecurityFieldQuickModeCryptoSet"),
        ("phase1-auth-set", "ConnectionSecurityFieldPhase1AuthSet"),
        ("phase2-auth-set", "ConnectionSecurityFieldPhase2AuthSet"),
        ("platforms", "ConnectionSecurityFieldPlatforms"),
        ("rule-group", "ConnectionSecurityFieldRuleGroup"),
        ("identity", "ConnectionSecurityFieldIdentity"),
    ];

    private static int FieldOrder(string field)
    {
        int index = Array.FindIndex(Fields, item => item.Field == field);
        return index < 0 ? Fields.Length : index;
    }

    private static string FieldLabel(string field)
    {
        int index = FieldOrder(field);
        return index < Fields.Length ? SecpolStrings.Get(Fields[index].LabelKey) : field;
    }

    private static string FormatConfigured(SecurityPolicyEntryReadOutcome outcome)
    {
        if (outcome.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } value })
        {
            string formatted = FormatValue(value);
            return outcome.Status == SecurityPolicyEntryReadStatus.Read
                ? formatted
                : $"{formatted} ({ReadStatusText(outcome.Status)})";
        }

        return outcome.Entry?.Configured.Status switch
        {
            SecurityPolicyConfiguredValueStatus.NotConfigured => SecpolStrings.Get("NotConfigured"),
            SecurityPolicyConfiguredValueStatus.Denied => SecpolStrings.Get("AccessDenied"),
            SecurityPolicyConfiguredValueStatus.NotApplicable => SecpolStrings.Get("NotApplicable"),
            _ => ReadStatusText(outcome.Status),
        };
    }

    private static string ReadStatusText(SecurityPolicyEntryReadStatus status) => SecpolStrings.Get(status switch
    {
        SecurityPolicyEntryReadStatus.Denied => "AccessDenied",
        SecurityPolicyEntryReadStatus.Unsupported => "Unsupported",
        SecurityPolicyEntryReadStatus.Failed => "Failed",
        _ => "Unknown",
    });

    private static string FormatValue(SecurityPolicyValue value) => value switch
    {
        SecurityPolicyStringValue text => text.Value.Length == 0 ? SecpolStrings.Get("EmptyValue") : text.Value,
        SecurityPolicyStringListValue list => list.Values.Length == 0 ? SecpolStrings.Get("EmptyValue") : string.Join(", ", list.Values),
        SecurityPolicyEnumValue { ValueId: "none" } => SecpolStrings.Get("None"),
        SecurityPolicyEnumValue { ValueId: "request" } => SecpolStrings.Get("Request"),
        SecurityPolicyEnumValue { ValueId: "require" } => SecpolStrings.Get("Require"),
        SecurityPolicyEnumValue { ValueId: "transport" } => SecpolStrings.Get("ConnectionSecurityModeTransport"),
        SecurityPolicyEnumValue { ValueId: "tunnel" } => SecpolStrings.Get("ConnectionSecurityModeTunnel"),
        SecurityPolicyEnumValue token => token.ValueId,
        SecurityPolicyBooleanValue boolean => boolean.Value ? SecpolStrings.Get("True") : SecpolStrings.Get("False"),
        SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        SecurityPolicyRuleReferenceValue reference => reference.RuleId,
        _ => SecpolStrings.Get("Unknown"),
    };

    private void UpdateCommandState()
    {
        bool dirty = _allowEditing && _descriptionText.IsChanged;
        SetPageDirty(PageIndex, dirty);
        _undo.IsEnabled = dirty;
    }

    private void SetStatus(string text) => SetStaticText(_status, text);

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync()
    {
        try
        {
            return await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.ConnectionSecurity, SecurityPolicyTarget.LocalMachine),
                CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Connection-security description snapshot refresh failed ({error.GetType().Name}).");
            return null;
        }
    }

    private static SecurityPolicyFamilySnapshot? FindRefreshedSnapshot(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty ? null : result.RefreshedSnapshots[^1];

    private static SecurityPolicyEntryReadOutcome? FindUniqueOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId)
    {
        SecurityPolicyEntryReadOutcome[] matches = snapshot.Entries
            .Where(outcome => string.Equals(outcome.EntryId, entryId, StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private static ClassicPropertySheetDefinition CreateDefinition()
    {
        ClassicDialogDefinition frame = new(
            SecpolStrings.Get("ConnectionSecurityRulePropertiesCaption"),
            "BWC Connection Security Rule Properties",
            560,
            435,
            [
                Button(1, "SecpolPropertiesOk", SecpolStrings.Get("PropertiesOk"), 388, 406, 52, isDefault: true),
                Button(2, "SecpolPropertiesCancel", SecpolStrings.Get("PropertiesCancel"), 444, 406, 60),
                Button(ApplyButtonId, "SecpolPropertiesApply", SecpolStrings.Get("PropertiesApply"), 508, 406, 52, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        ClassicDialogDefinition page = new(
            string.Empty,
            "BWC Connection Security Rule properties page",
            552,
            376,
            [
                Label(6701, "SecpolConnectionSecurityRuleDescriptionLabel", SecpolStrings.Get("ConnectionSecurityRuleDescriptionLabel"), 7, 8, 530, 10),
                Edit(6702, "SecpolConnectionSecurityRuleDescription", SecpolStrings.Get("ConnectionSecurityRuleDescriptionLabel"), 7, 20, 530, 38, multiline: true, tabStop: true),
                Label(6703, "SecpolConnectionSecurityRuleDetailsSummary", SecpolStrings.Get("ConnectionSecurityRuleDetailsSummary"), 7, 63, 530, 12, wrap: true),
                Edit(6704, "SecpolConnectionSecurityRuleDetails", SecpolStrings.Get("ConnectionSecurityRuleDetailsSummary"), 7, 78, 530, 240, readOnly: true, multiline: true),
                Label(6705, "SecpolPropertyStatus", string.Empty, 7, 322, 530, 24, wrap: true),
                Button(UndoButtonId, "SecpolConnectionSecurityRuleUndo", SecpolStrings.Get("ConnectionSecurityRuleUndo"), 7, 352, 64, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
        return new ClassicPropertySheetDefinition(
            frame,
            [new ClassicPropertySheetPageDefinition(SecpolStrings.Get("PropertiesTab"), page, 7, 24)]);
    }
}
