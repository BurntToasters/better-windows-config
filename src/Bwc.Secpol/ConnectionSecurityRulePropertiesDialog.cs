using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
    private readonly TextBox _details;
    private readonly TextBlock _status;
    private readonly Button _undo;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome? _descriptionOutcome;
    private string _originalDescription = string.Empty;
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

        if (string.Equals(_description.Text, _originalDescription, StringComparison.Ordinal))
        {
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionNoChanges"));
            return true;
        }

        var changeSet = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.ConnectionSecurity,
            SecurityPolicyTarget.LocalMachine,
            _snapshot.Revision,
            ImmutableArray.Create<SecurityPolicyEntryChange>(
                new SecurityPolicySetValueChange(
                    _descriptionOutcome.EntryId,
                    new SecurityPolicyStringValue(_description.Text))));
        using var cancellation = new CancellationTokenSource();
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(changeSet, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionCancelled"));
            return false;
        }
        catch (SecurityPolicyException error)
        {
            SetStatus(SecpolStrings.Format(
                "ConnectionSecurityRuleDescriptionFailedFormat",
                error.NativeErrorCode?.Code ?? error.Operation));
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Connection-security description apply failed ({error.GetType().Name}).");
            SetStatus(SecpolStrings.Format("ConnectionSecurityRuleDescriptionFailedFormat", SecpolStrings.Get("Failed")));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            SecurityPolicyFamilySnapshot? latest = FindRefreshedSnapshot(result) ?? await TryReadLatestAsync(cancellation.Token);
            if (latest is not null)
            {
                LoadSnapshot(latest);
                _snapshotUpdated(latest);
            }

            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionStale"));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.AccessDenied)
        {
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionAccessDenied"));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.PartialFailure)
        {
            SecurityPolicyFamilySnapshot? latest = FindRefreshedSnapshot(result) ?? await TryReadLatestAsync(cancellation.Token);
            SetPageDirty(PageIndex, false);
            if (latest is null)
            {
                _allowEditing = false;
                _description.IsEnabled = false;
                _description.IsTabStop = false;
                _undo.IsEnabled = false;
                SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionPartialUnavailable"));
                return false;
            }

            LoadSnapshot(latest);
            _snapshotUpdated(latest);
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionPartialRefreshed"));
            return false;
        }

        if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp))
        {
            SetStatus(SecpolStrings.Format(
                "ConnectionSecurityRuleDescriptionFailedFormat",
                result.Error?.NativeErrorCode?.Code ?? result.Status.ToString()));
            return false;
        }

        SecurityPolicyFamilySnapshot? refreshed = FindRefreshedSnapshot(result) ?? await TryReadLatestAsync(cancellation.Token);
        if (refreshed is null)
        {
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get(result.Wrote
                ? "ConnectionSecurityRuleDescriptionReadbackFailedAfterWrite"
                : "ConnectionSecurityRuleDescriptionReadbackFailed"));
            return false;
        }

        SecurityPolicyEntryReadOutcome? verified = FindUniqueOutcome(refreshed, _descriptionOutcome.EntryId);
        if (verified?.Entry?.Configured is not
            { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyStringValue readback } ||
            !string.Equals(readback.Value, _description.Text, StringComparison.Ordinal))
        {
            LoadSnapshot(refreshed);
            _snapshotUpdated(refreshed);
            SetPageDirty(PageIndex, false);
            SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionReadbackMismatch"));
            return false;
        }

        LoadSnapshot(refreshed);
        _snapshotUpdated(refreshed);
        SetPageDirty(PageIndex, false);
        SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionApplied"));
        return true;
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
        SetStatus(SecpolStrings.Get(IsDirty()
            ? "ConnectionSecurityRuleDescriptionPending"
            : "ConnectionSecurityRuleDescriptionNoChanges"));
    }

    private void OnUndoClicked(object sender, RoutedEventArgs args)
    {
        if (!_allowEditing)
        {
            return;
        }

        _description.Text = _originalDescription;
        SetPageDirty(PageIndex, false);
        UpdateCommandState();
        SetStatus(SecpolStrings.Get("ConnectionSecurityRuleDescriptionUndo"));
    }

    private void LoadSnapshot(SecurityPolicyFamilySnapshot snapshot)
    {
        _loading = true;
        try
        {
            _snapshot = snapshot;
            string prefix = _identityEntryId[..^".identity".Length];
            SecurityPolicyEntryReadOutcome? identity = FindUniqueOutcome(snapshot, _identityEntryId);
            SecurityPolicyEntryReadOutcome? description = FindUniqueOutcome(snapshot, prefix + ".description");
            _descriptionOutcome = description;
            _allowEditing = IsEditableDescription(snapshot, identity, description);
            _originalDescription = description?.Entry?.Configured is
                { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyStringValue configured }
                ? configured.Value
                : string.Empty;
            _description.Text = _originalDescription;
            _lastObservedDescription = _description.Text;
            _description.IsEnabled = _allowEditing;
            _description.IsTabStop = _allowEditing;
            if (_allowEditing && description?.Entry?.Definition.Constraint is SecurityPolicyStringConstraint { MaximumLength: { } maximum })
            {
                _description.MaxLength = maximum;
            }

            _details.Text = FormatDetails(snapshot, _identityEntryId);
            _undo.IsEnabled = false;
            SetPageDirty(PageIndex, false);
            SetStatus(_allowEditing
                ? string.Empty
                : SecpolStrings.Get("ConnectionSecurityRuleDescriptionReadOnly"));
        }
        finally
        {
            _loading = false;
        }
    }

    private bool IsEditableDescription(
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
            string configured = FormatConfigured(outcome, field);
            string effective = outcome.Entry?.Effective.Availability switch
            {
                SecurityPolicyEffectiveValueAvailability.Available when outcome.Entry.Effective.Value is { } value => FormatValue(field, value),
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

    private static int FieldOrder(string field) => field switch
    {
        "display-name" => 0,
        "description" => 1,
        "inbound-security" => 2,
        "outbound-security" => 3,
        "mode" => 4,
        "profiles" => 5,
        "tunnel-type" => 6,
        "local-tunnel-endpoints" => 7,
        "remote-tunnel-endpoints" => 8,
        "remote-tunnel-endpoint-dns" => 9,
        "users" => 10,
        "machines" => 11,
        "require-authorization" => 12,
        "bypass-tunnel-if-encrypted" => 13,
        "allow-set-key" => 14,
        "allow-watch-key" => 15,
        "max-return-path-lifetime" => 16,
        "main-mode-crypto-set" => 17,
        "quick-mode-crypto-set" => 18,
        "phase1-auth-set" => 19,
        "phase2-auth-set" => 20,
        "platforms" => 21,
        "rule-group" => 22,
        _ => 100,
    };

    private static string FieldLabel(string field) => field switch
    {
        "display-name" => SecpolStrings.Get("FirewallRuleDisplayNameLabel"),
        "description" => SecpolStrings.Get("FirewallRuleDescriptionLabel"),
        "inbound-security" => SecpolStrings.Get("InboundSecurityColumn"),
        "outbound-security" => SecpolStrings.Get("OutboundSecurityColumn"),
        "profiles" => SecpolStrings.Get("FirewallRuleProfilesLabel"),
        "remote-tunnel-endpoint-dns" => "Remote tunnel endpoint DNS",
        "main-mode-crypto-set" => "Main mode crypto set",
        "quick-mode-crypto-set" => "Quick mode crypto set",
        "phase1-auth-set" => "Phase 1 authentication set",
        "phase2-auth-set" => "Phase 2 authentication set",
        _ => string.Join(' ', field.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..])),
    };

    private static string FormatConfigured(SecurityPolicyEntryReadOutcome outcome, string field)
    {
        if (outcome.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: { } value })
        {
            string formatted = FormatValue(field, value);
            return outcome.Status == SecurityPolicyEntryReadStatus.Read
                ? formatted
                : $"{formatted} ({outcome.Status})";
        }

        return outcome.Entry?.Configured.Status switch
        {
            SecurityPolicyConfiguredValueStatus.NotConfigured => SecpolStrings.Get("NotConfigured"),
            SecurityPolicyConfiguredValueStatus.Denied => SecpolStrings.Get("AccessDenied"),
            SecurityPolicyConfiguredValueStatus.NotApplicable => SecpolStrings.Get("NotApplicable"),
            _ => outcome.Status switch
            {
                SecurityPolicyEntryReadStatus.Denied => SecpolStrings.Get("AccessDenied"),
                SecurityPolicyEntryReadStatus.Unsupported => SecpolStrings.Get("Unsupported"),
                SecurityPolicyEntryReadStatus.Failed => SecpolStrings.Get("Failed"),
                _ => SecpolStrings.Get("Unknown"),
            },
        };
    }

    private static string FormatValue(string field, SecurityPolicyValue value) => value switch
    {
        SecurityPolicyStringValue text => text.Value.Length == 0 ? SecpolStrings.Get("EmptyValue") : text.Value,
        SecurityPolicyStringListValue list => list.Values.Length == 0 ? SecpolStrings.Get("EmptyValue") : string.Join(", ", list.Values),
        SecurityPolicyEnumValue { ValueId: "none" } => "None",
        SecurityPolicyEnumValue { ValueId: "request" } => "Request",
        SecurityPolicyEnumValue { ValueId: "require" } => "Require",
        SecurityPolicyEnumValue { ValueId: "transport" } => "Transport",
        SecurityPolicyEnumValue { ValueId: "tunnel" } => "Tunnel",
        SecurityPolicyEnumValue token => token.ValueId,
        SecurityPolicyBooleanValue boolean => boolean.Value ? SecpolStrings.Get("True") : SecpolStrings.Get("False"),
        SecurityPolicyIntegerValue integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        SecurityPolicyRuleReferenceValue reference => reference.RuleId,
        _ => SecpolStrings.Get("Unknown"),
    };

    private bool IsDirty() => _allowEditing && !string.Equals(_description.Text, _originalDescription, StringComparison.Ordinal);

    private void UpdateCommandState()
    {
        bool dirty = IsDirty();
        SetPageDirty(PageIndex, dirty);
        _undo.IsEnabled = dirty;
    }

    private void SetStatus(string text) => SetStaticText(_status, text);

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.ConnectionSecurity, SecurityPolicyTarget.LocalMachine),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return null;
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
                Edit(6702, "SecpolConnectionSecurityRuleDescription", SecpolStrings.Get("ConnectionSecurityRuleDescriptionLabel"), 7, 20, 530, 38, multiline: true),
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
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int width,
        int height,
        bool readOnly = false,
        bool multiline = false) =>
        new(ClassicControlKind.Edit, id, automationId, name, x, y, width, height)
        {
            ReadOnly = readOnly,
            Multiline = multiline,
            TabStop = !readOnly,
        };
}
