using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Bwc.Core;
using Bwc.SecurityPolicy.AdvancedAudit;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Console.List;
using Bwc.UI.Console.Shell;
using Bwc.UI.Dialogs;
using Bwc.UI.Tree;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private const int FirewallNewRuleCommandId = 140;
    private const int FirewallEnableRuleCommandId = 141;
    private const int FirewallDisableRuleCommandId = 142;
    private const int FirewallDeleteRuleCommandId = 143;
    private IReadOnlyList<ConsoleListRow> _profileRows = [];
    private bool _changingListSelection;
    private bool _firewallCommandsRegistered;

    private static bool IsFirewallOverview(TreeNode node, SecpolTreeNodeInfo info) =>
        node.Children.Count > 0 && info.Family == SecurityPolicyFamily.Firewall &&
        info.PathLabel == "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object";

    private void BeginFirewallOverview(TreeNode node)
    {
        _profileOverview.Visibility = Visibility.Visible;
        _profileOverviewRow.Height = new GridLength(2, GridUnitType.Star);
        _childListRow.Height = new GridLength(1, GridUnitType.Star);
        _profileOverview.SetColumns(ProfileColumns());
        _profileRows = [];
        _profileOverview.SetRows(_profileRows);
        SetFolderColumns();
        _list.SetRows(node.Children.Select(child => new ConsoleListRow(child.Name) { Tag = child }));
        _pageStatus.Text = SecpolStrings.Get("LoadingFirewallProfiles");
    }

    private void HideFirewallOverview()
    {
        _profileOverview.Visibility = Visibility.Collapsed;
        _profileOverviewRow.Height = new GridLength(0);
        _childListRow.Height = new GridLength(1, GridUnitType.Star);
        _profileRows = [];
        _profileOverview.SetRows([]);
        UpdateFirewallCommandState();
    }

    private void SetFirewallOverviewReadFailure(TreeNode node, string status)
    {
        _profileOverview.SetColumns(ProfileColumns());
        _profileRows = [];
        _profileOverview.SetRows([]);
        SetFolderColumns();
        _list.SetRows(node.Children.Select(child => new ConsoleListRow(child.Name) { Tag = child }));
        _pageStatus.Text = status;
    }

    private void RenderSnapshotForNode(TreeNode node, SecurityPolicyFamilySnapshot snapshot)
    {
        SecpolTreeNodeInfo info = (SecpolTreeNodeInfo)node.Tag!;
        if (IsFirewallOverview(node, info))
        {
            RenderFirewallOverview(snapshot);
        }
        else if (info.Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity)
        {
            RenderFirewallRuleList(snapshot, info.Family.Value, RuleDirectionForPath(info.PathLabel));
        }
        else if (info.Family is SecurityPolicyFamily.AdvancedAudit or SecurityPolicyFamily.GlobalObjectAccessAudit)
        {
            RenderSnapshot(snapshot, node);
        }
        else
        {
            RenderSnapshot(snapshot);
        }

        UpdateFirewallCommandState();
    }

    private void RenderFirewallOverview(SecurityPolicyFamilySnapshot snapshot)
    {
        _profileOverview.Visibility = Visibility.Visible;
        _profileOverviewRow.Height = new GridLength(2, GridUnitType.Star);
        _childListRow.Height = new GridLength(1, GridUnitType.Star);
        _profileOverview.SetColumns(ProfileColumns());

        ConsoleListRow[] rows = snapshot.Entries
            .Where(outcome => outcome.EntryId.StartsWith("firewall.profile.", StringComparison.Ordinal))
            .Select(outcome => new ConsoleListRow(
                FirewallProfileCaption(outcome.EntryId),
                ConfiguredDisplay(outcome.Entry?.Configured),
                EffectiveDisplay(outcome.Entry?.Effective),
                StatusLabel(outcome.Status, outcome.Error?.NativeErrorCode?.Code))
            {
                Tag = outcome,
            })
            .ToArray();
        _profileRows = rows;
        _profileOverview.SetRows(rows);

        int failed = snapshot.Entries.Count(outcome => outcome.EntryId.StartsWith("firewall.profile.", StringComparison.Ordinal) &&
            outcome.Status is SecurityPolicyEntryReadStatus.Denied or SecurityPolicyEntryReadStatus.Failed);
        _pageStatus.Text = failed == 0
            ? SecpolStrings.Get("FirewallProfileOverviewStatus")
            : SecpolStrings.Format("FirewallProfilePartialStatus", failed);
    }

    private void RenderFirewallRuleList(
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyFamily family,
        string? requestedDirection)
    {
        SetFirewallRuleColumns(family);
        EnsureFirewallCommandsRegistered();
        var byId = snapshot.Entries
            .GroupBy(outcome => outcome.EntryId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        string rulePrefix = family == SecurityPolicyFamily.Firewall
            ? "firewall.rule."
            : "connection-security.rule.";
        SecurityPolicyEntryReadOutcome[] identities = snapshot.Entries
            .Where(outcome => outcome.EntryId.StartsWith(rulePrefix, StringComparison.Ordinal) &&
                outcome.EntryId.EndsWith(".identity", StringComparison.Ordinal))
            .ToArray();
        SecurityPolicyEntryReadOutcome? activeConnectionEnumeration = family == SecurityPolicyFamily.ConnectionSecurity
            ? FindUnique(byId, FirewallPolicyProvider.ConnectionSecurityActiveRuleEnumerationEntryId)
            : null;
        var rows = new List<ConsoleListRow>();
        var unresolvedDirections = new List<string>();

        foreach (SecurityPolicyEntryReadOutcome identity in identities)
        {
            string baseId = identity.EntryId[..^".identity".Length];
            SecurityPolicyEntryReadOutcome? displayName = FindUnique(byId, baseId + ".display-name");
            SecurityPolicyEntryReadOutcome? direction = family == SecurityPolicyFamily.Firewall
                ? FindUnique(byId, baseId + ".direction")
                : null;
            SecurityPolicyEntryReadOutcome? inboundSecurity = family == SecurityPolicyFamily.ConnectionSecurity
                ? FindUnique(byId, baseId + ".inbound-security")
                : null;
            SecurityPolicyEntryReadOutcome? outboundSecurity = family == SecurityPolicyFamily.ConnectionSecurity
                ? FindUnique(byId, baseId + ".outbound-security")
                : null;

            string? knownDirection = ConfiguredEnumValue(direction);
            if (requestedDirection is not null)
            {
                if (knownDirection is not null && !string.Equals(knownDirection, requestedDirection, StringComparison.Ordinal))
                {
                    continue;
                }

                if (knownDirection is null)
                {
                    unresolvedDirections.Add(FormatUnclassifiedRule(displayName, identity, direction));
                    continue;
                }
            }

            string stableIdentity = RuleFingerprint(RuleIdentity(identity) ?? baseId);
            string name = RuleDisplayName(displayName, stableIdentity);
            var fields = new[] { identity, displayName, direction, inboundSecurity, outboundSecurity }
                .Where(item => item is not null)
                .Cast<SecurityPolicyEntryReadOutcome>()
                .ToArray();
            string rowStatus = CombinedRuleStatus(fields);
            string effective = family == SecurityPolicyFamily.ConnectionSecurity
                ? ConnectionSecurityEffectivePair(inboundSecurity, outboundSecurity)
                : identity.Entry is { } identityEntry
                    ? SecpolValueFormatter.Effective(identityEntry.Effective)
                    : SecpolStrings.Get("Unknown");

            ConsoleListRow row = family == SecurityPolicyFamily.Firewall
                ? new ConsoleListRow(
                    SecpolStrings.Format("FirewallRuleRowNameFormat", name, stableIdentity),
                    stableIdentity,
                    knownDirection is null ? SecpolStrings.Get("Unknown") : DirectionLabel(knownDirection),
                    effective,
                    rowStatus)
                {
                    Tag = new FirewallRuleRowTag(identity.EntryId, stableIdentity, name),
                }
                : new ConsoleListRow(
                    SecpolStrings.Format("FirewallRuleRowNameFormat", name, stableIdentity),
                    stableIdentity,
                    ConfiguredDisplay(inboundSecurity?.Entry?.Configured),
                    ConfiguredDisplay(outboundSecurity?.Entry?.Configured),
                    effective,
                    rowStatus)
                {
                    Tag = new FirewallRuleRowTag(identity.EntryId, stableIdentity, name),
                };
            rows.Add(row);
        }

        _list.SetRows(rows, keepSelectionByTag: family == SecurityPolicyFamily.ConnectionSecurity);
        UpdateFirewallCommandState();
        SecurityPolicyEntryReadOutcome? enumeration = FindUnique(byId, family == SecurityPolicyFamily.Firewall
            ? "firewall.rules.enumeration"
            : "connection-security.rules.enumeration");
        long? reportedCount = EnumerationCount(enumeration);
        bool enumerationReadable = enumeration?.Status == SecurityPolicyEntryReadStatus.Read && reportedCount.HasValue;

        if (!enumerationReadable)
        {
            _pageStatus.Text = enumeration is null
                ? SecpolStrings.Get("RuleEnumerationUnavailable")
                : SafeReadError(enumeration.Error);
            if (family == SecurityPolicyFamily.ConnectionSecurity)
            {
                _pageStatus.Text = SecpolStrings.Format(
                    "ConnectionSecurityActiveStorePageStatusFormat",
                    _pageStatus.Text,
                    ActiveConnectionSecurityStatus(activeConnectionEnumeration));
            }
        }
        else if (reportedCount == 0 && identities.Length == 0)
        {
            _pageStatus.Text = family == SecurityPolicyFamily.Firewall
                ? SecpolStrings.Get("FirewallRulesEmpty")
                : SecpolStrings.Format(
                    "ConnectionSecurityLocalEmptyStatusFormat",
                    SecpolStrings.Get("ConnectionSecurityRulesEmpty"),
                    ActiveConnectionSecurityStatus(activeConnectionEnumeration));
        }
        else if (reportedCount != identities.Length)
        {
            _pageStatus.Text = SecpolStrings.Format("RuleEnumerationMismatchFormat", reportedCount, identities.Length);
        }
        else if (requestedDirection is not null && rows.Count == 0 && unresolvedDirections.Count == 0)
        {
            _pageStatus.Text = SecpolStrings.Format("FirewallDirectionEmptyFormat", DirectionLabel(requestedDirection));
        }
        else
        {
            _pageStatus.Text = family == SecurityPolicyFamily.ConnectionSecurity
                ? SecpolStrings.Format(
                    "ConnectionSecurityLocalRulesStatusFormat",
                    EnumerationCountFromEffective(activeConnectionEnumeration)?.ToString() ?? SecpolStrings.Get("Unknown"),
                    ActiveConnectionSecurityStatus(activeConnectionEnumeration))
                : SecpolStrings.Get("LocalConfiguredRulesStatus");
        }

        if (unresolvedDirections.Count > 0)
        {
            _pageStatus.Text = SecpolStrings.Format(
                "FirewallDirectionUnknownFormat",
                string.Join("; ", unresolvedDirections),
                _pageStatus.Text);
        }

        if (rows.Any(row => row.Tag is FirewallRuleRowTag) &&
            snapshot.Entries.Any(outcome => outcome.EntryId.StartsWith(rulePrefix, StringComparison.Ordinal) &&
                outcome.Status is SecurityPolicyEntryReadStatus.Denied or SecurityPolicyEntryReadStatus.Failed))
        {
            _pageStatus.Text = SecpolStrings.Get("FirewallRulePartialStatus") + " " + _pageStatus.Text;
        }
    }

    private void SetFirewallRuleColumns(SecurityPolicyFamily family)
    {
        IReadOnlyList<ConsoleListColumn> columns = family == SecurityPolicyFamily.Firewall
            ? new[]
            {
                new ConsoleListColumn("rule", SecpolStrings.Get("NameColumn"), 270),
                new ConsoleListColumn("identity", SecpolStrings.Get("IdentityColumn"), 105),
                new ConsoleListColumn("direction", SecpolStrings.Get("DirectionColumn"), 110),
                new ConsoleListColumn("effective", SecpolStrings.Get("EffectiveColumn"), 120),
                new ConsoleListColumn("status", SecpolStrings.Get("StatusColumn"), 120),
            }
            : new[]
            {
                new ConsoleListColumn("rule", SecpolStrings.Get("NameColumn"), 260),
                new ConsoleListColumn("identity", SecpolStrings.Get("IdentityColumn"), 105),
                new ConsoleListColumn("inboundSecurity", SecpolStrings.Get("InboundSecurityColumn"), 145),
                new ConsoleListColumn("outboundSecurity", SecpolStrings.Get("OutboundSecurityColumn"), 145),
                new ConsoleListColumn("effective", SecpolStrings.Get("EffectiveColumn"), 120),
                new ConsoleListColumn("status", SecpolStrings.Get("StatusColumn"), 120),
            };
        _list.SetColumns(columns);
    }

    private static IReadOnlyList<ConsoleListColumn> ProfileColumns() =>
    [
        new ConsoleListColumn("policy", SecpolStrings.Get("PolicyColumn"), 300),
        new ConsoleListColumn("configured", SecpolStrings.Get("ConfiguredColumn"), 190),
        new ConsoleListColumn("effective", SecpolStrings.Get("EffectiveColumn"), 190),
        new ConsoleListColumn("status", SecpolStrings.Get("StatusColumn"), 130),
    ];

    private static string? RuleDirectionForPath(string pathLabel) => pathLabel switch
    {
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Inbound Rules" => "inbound",
        "Security Settings > Windows Defender Firewall with Advanced Security > Windows Defender Firewall with Advanced Security - Local Group Policy Object > Outbound Rules" => "outbound",
        _ => null,
    };

    private static SecurityPolicyEntryReadOutcome? FindUnique(
        IReadOnlyDictionary<string, SecurityPolicyEntryReadOutcome[]> byId,
        string id) =>
        byId.TryGetValue(id, out SecurityPolicyEntryReadOutcome[]? matches) && matches.Length == 1
            ? matches[0]
            : null;

    private static long? EnumerationCount(SecurityPolicyEntryReadOutcome? outcome) =>
        outcome?.Status == SecurityPolicyEntryReadStatus.Read &&
        outcome.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyIntegerValue count }
            ? count.Value
            : null;

    private static long? EnumerationCountFromEffective(SecurityPolicyEntryReadOutcome? outcome) =>
        outcome?.Entry?.Effective is
        {
            Availability: SecurityPolicyEffectiveValueAvailability.Available,
            Value: SecurityPolicyIntegerValue count
        }
            ? count.Value
            : null;

    private static string ActiveConnectionSecurityStatus(SecurityPolicyEntryReadOutcome? outcome)
    {
        if (outcome is null)
        {
            return SecpolStrings.Get("ConnectionSecurityActiveStoreUnknown");
        }

        if (outcome.Entry?.Effective is
            {
                Availability: SecurityPolicyEffectiveValueAvailability.Available,
                Value: SecurityPolicyIntegerValue count
            })
        {
            return SecpolStrings.Format("ConnectionSecurityActiveStoreCountFormat", count.Value);
        }

        if (outcome.Entry?.Effective.Availability == SecurityPolicyEffectiveValueAvailability.Denied)
        {
            return SecpolStrings.Format(
                "ConnectionSecurityActiveStoreDeniedFormat",
                outcome.Error?.NativeErrorCode?.Code ?? SecpolStrings.Get("AccessDenied"));
        }

        if (outcome.Status == SecurityPolicyEntryReadStatus.Failed)
        {
            return SecpolStrings.Format(
                "ConnectionSecurityActiveStoreFailedFormat",
                outcome.Error?.NativeErrorCode?.Code ?? SecpolStrings.Get("Failed"));
        }

        return SecpolStrings.Get("ConnectionSecurityActiveStoreUnknown");
    }

    private static string ConnectionSecurityEffectivePair(
        SecurityPolicyEntryReadOutcome? inbound,
        SecurityPolicyEntryReadOutcome? outbound)
    {
        SecurityPolicyEffectiveValue? inboundEffective = inbound?.Entry?.Effective;
        SecurityPolicyEffectiveValue? outboundEffective = outbound?.Entry?.Effective;
        if (inboundEffective is null || outboundEffective is null)
        {
            return SecpolStrings.Get("Unknown");
        }

        if (inboundEffective.Availability == SecurityPolicyEffectiveValueAvailability.Unknown &&
            outboundEffective.Availability == SecurityPolicyEffectiveValueAvailability.Unknown)
        {
            return SecpolStrings.Get("Unknown");
        }

        if (inboundEffective.Availability == SecurityPolicyEffectiveValueAvailability.Denied &&
            outboundEffective.Availability == SecurityPolicyEffectiveValueAvailability.Denied)
        {
            return SecpolStrings.Get("AccessDenied");
        }

        if (inboundEffective.Availability == SecurityPolicyEffectiveValueAvailability.NotApplicable &&
            outboundEffective.Availability == SecurityPolicyEffectiveValueAvailability.NotApplicable)
        {
            return SecpolStrings.Get("NotApplicable");
        }

        return SecpolStrings.Format(
            "ConnectionSecurityEffectivePairFormat",
            EffectiveDisplay(inboundEffective),
            EffectiveDisplay(outboundEffective));
    }

    private static string FirewallProfileCaption(string entryId)
    {
        try
        {
            return FirewallPolicyProvider.GetDisplayName(entryId);
        }
        catch (KeyNotFoundException)
        {
            return SecpolStrings.Format("UnknownFirewallProfileFormat", RuleFingerprint(entryId));
        }
    }

    private static string? ConfiguredEnumValue(SecurityPolicyEntryReadOutcome? outcome) =>
        outcome?.Status == SecurityPolicyEntryReadStatus.Read &&
        outcome.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyEnumValue value }
            ? value.ValueId
            : null;

    private static string? RuleIdentity(SecurityPolicyEntryReadOutcome outcome) =>
        outcome.Entry?.Configured.Value is SecurityPolicyRuleReferenceValue value
            ? value.RuleId
            : null;

    private static string RuleFingerprint(string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
    }

    private static string RuleDisplayName(SecurityPolicyEntryReadOutcome? outcome, string identity) =>
        outcome?.Status == SecurityPolicyEntryReadStatus.Read &&
        outcome.Entry?.Configured.Value is SecurityPolicyStringValue { Value.Length: > 0 } name
            ? name.Value
            : SecpolStrings.Format("UnnamedRuleFormat", identity);

    private static string FormatUnclassifiedRule(
        SecurityPolicyEntryReadOutcome? displayName,
        SecurityPolicyEntryReadOutcome identity,
        SecurityPolicyEntryReadOutcome? direction)
    {
        string fingerprint = RuleFingerprint(RuleIdentity(identity) ?? identity.EntryId);
        string name = RuleDisplayName(displayName, fingerprint);
        string? error = direction?.Error?.NativeErrorCode?.Code;
        return string.IsNullOrWhiteSpace(error)
            ? SecpolStrings.Format("FirewallUnclassifiedRuleFormat", name, fingerprint)
            : SecpolStrings.Format("FirewallUnclassifiedRuleErrorFormat", name, fingerprint, error);
    }

    private static string CombinedRuleStatus(IReadOnlyList<SecurityPolicyEntryReadOutcome> fields)
    {
        SecurityPolicyEntryReadOutcome? firstFailure = fields.FirstOrDefault(field =>
            field.Status != SecurityPolicyEntryReadStatus.Read ||
            field.Entry?.Configured.Status is SecurityPolicyConfiguredValueStatus.Denied or SecurityPolicyConfiguredValueStatus.Unknown);
        if (firstFailure is null)
        {
            return SecpolStrings.Get("Read");
        }

        SecurityPolicyEntryReadStatus status = firstFailure.Status != SecurityPolicyEntryReadStatus.Read
            ? firstFailure.Status
            : firstFailure.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Denied
                ? SecurityPolicyEntryReadStatus.Denied
                : SecurityPolicyEntryReadStatus.Unknown;
        return StatusLabel(status, firstFailure.Error?.NativeErrorCode?.Code);
    }

    private static string ConfiguredDisplay(SecurityPolicyConfiguredValue? configured) =>
        configured is null ? SecpolStrings.Get("Unknown") : ConfiguredValueLabel(configured);

    private static string EffectiveDisplay(SecurityPolicyEffectiveValue? effective) =>
        effective is null ? SecpolStrings.Get("Unknown") : EffectiveValueLabel(effective);

    private static string DirectionLabel(string direction) => direction switch
    {
        "inbound" => SecpolStrings.Get("Inbound"),
        "outbound" => SecpolStrings.Get("Outbound"),
        _ => SecpolStrings.Get("Unknown"),
    };

    private void OnProfileOverviewSelectionChanged(object? sender, EventArgs args) =>
        OnConsoleListSelectionChanged(_profileOverview);

    private void OnConsoleListSelectionChanged(ConsoleList source)
    {
        if (!_changingListSelection)
        {
            _changingListSelection = true;
            try
            {
                if (source == _list && _list.SelectedRows.Count > 0 && _profileOverview.SelectedRows.Count > 0)
                {
                    _profileOverview.SetRows(_profileRows);
                }
                else if (source == _profileOverview && _profileOverview.SelectedRows.Count > 0 && _list.SelectedRows.Count > 0)
                {
                    _list.SetRows(_list.Rows);
                }
            }
            finally
            {
                _changingListSelection = false;
            }
        }

        UpdatePropertiesCommandState();
        UpdateFirewallCommandState();
    }

    private void EnsureFirewallCommandsRegistered()
    {
        if (_firewallCommandsRegistered)
        {
            return;
        }

        Shell.Toolbar.AddExtensionButton(FirewallNewRuleCommandId, SecpolStrings.Get("FirewallNewRule"), "", toolTip: SecpolStrings.Get("FirewallNewRule"), idText: "SecpolFirewallNewRule", toggle: false);
        Shell.Toolbar.AddExtensionButton(FirewallEnableRuleCommandId, SecpolStrings.Get("FirewallEnableRule"), "", toolTip: SecpolStrings.Get("FirewallEnableRule"), idText: "SecpolFirewallEnableRule", toggle: false);
        Shell.Toolbar.AddExtensionButton(FirewallDisableRuleCommandId, SecpolStrings.Get("FirewallDisableRule"), "", toolTip: SecpolStrings.Get("FirewallDisableRule"), idText: "SecpolFirewallDisableRule", toggle: false);
        Shell.Toolbar.AddExtensionButton(FirewallDeleteRuleCommandId, SecpolStrings.Get("FirewallDeleteRule"), "", toolTip: SecpolStrings.Get("FirewallDeleteRule"), idText: "SecpolFirewallDeleteRule", toggle: false);
        Shell.Toolbar.SetButtonVisible(FirewallNewRuleCommandId, false);
        Shell.Toolbar.SetButtonVisible(FirewallEnableRuleCommandId, false);
        Shell.Toolbar.SetButtonVisible(FirewallDisableRuleCommandId, false);
        Shell.Toolbar.SetButtonVisible(FirewallDeleteRuleCommandId, false);
        Shell.ToolbarCommandInvoked += OnFirewallToolbarCommand;
        _firewallCommandsRegistered = true;
    }

    private void UpdateFirewallCommandState()
    {
        if (!_firewallCommandsRegistered && _currentSnapshot?.Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity)
        {
            EnsureFirewallCommandsRegistered();
        }

        if (!_firewallCommandsRegistered)
        {
            return;
        }

        bool rulePage = _currentNode?.Tag is SecpolTreeNodeInfo info &&
            info.Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity &&
            info.PathLabel.EndsWith(" > Inbound Rules", StringComparison.Ordinal) ||
            _currentNode?.Tag is SecpolTreeNodeInfo outboundInfo &&
            outboundInfo.Family == SecurityPolicyFamily.Firewall &&
            outboundInfo.PathLabel.EndsWith(" > Outbound Rules", StringComparison.Ordinal) ||
            _currentNode?.Tag is SecpolTreeNodeInfo connectionInfo &&
            connectionInfo.Family == SecurityPolicyFamily.ConnectionSecurity &&
            connectionInfo.PathLabel.EndsWith(" > Connection Security Rules", StringComparison.Ordinal);
        bool firewallPage = rulePage && _currentSnapshot?.Family == SecurityPolicyFamily.Firewall;
        bool selectedRule = _list.SelectedRows.FirstOrDefault()?.Tag is FirewallRuleRowTag;
        Shell.Toolbar.SetButtonVisible(FirewallNewRuleCommandId, firewallPage);
        Shell.Toolbar.SetButtonVisible(FirewallEnableRuleCommandId, selectedRule && firewallPage);
        Shell.Toolbar.SetButtonVisible(FirewallDisableRuleCommandId, selectedRule && firewallPage);
        Shell.Toolbar.SetButtonVisible(FirewallDeleteRuleCommandId, selectedRule && firewallPage);
        Shell.Toolbar.SetButtonEnabled(FirewallNewRuleCommandId, firewallPage && RuleEnumerationReadable());
        Shell.Toolbar.SetButtonEnabled(FirewallEnableRuleCommandId, selectedRule && firewallPage);
        Shell.Toolbar.SetButtonEnabled(FirewallDisableRuleCommandId, selectedRule && firewallPage);
        Shell.Toolbar.SetButtonEnabled(FirewallDeleteRuleCommandId, selectedRule && firewallPage);
    }

    private void OnFirewallToolbarCommand(object? sender, ConsoleToolbarEventArgs args)
    {
        switch (args.Id)
        {
            case FirewallNewRuleCommandId:
                _ = OpenFirewallRuleWizardAsync();
                break;
            case FirewallEnableRuleCommandId:
                _ = SetSelectedFirewallRuleEnabledAsync(true);
                break;
            case FirewallDisableRuleCommandId:
                _ = SetSelectedFirewallRuleEnabledAsync(false);
                break;
            case FirewallDeleteRuleCommandId:
                _ = DeleteSelectedFirewallRuleAsync();
                break;
        }
    }

    private bool RuleEnumerationReadable()
    {
        string entryId = _currentSnapshot?.Family == SecurityPolicyFamily.Firewall
            ? "firewall.rules.enumeration"
            : "connection-security.rules.enumeration";
        return _currentSnapshot?.Entries.FirstOrDefault(entry => entry.EntryId == entryId) is
            { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Status: SecurityPolicyConfiguredValueStatus.Configured };
    }

    private async Task OpenFirewallRuleWizardAsync()
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        string? direction = pageNode?.Tag is SecpolTreeNodeInfo info ? RuleDirectionForPath(info.PathLabel) : null;
        if (_closed || provider is null || snapshot?.Family != SecurityPolicyFamily.Firewall || pageNode is null ||
            direction is null || !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider)))
        {
            return;
        }

        UpdateFirewallCommandState();
        try
        {
            var wizard = new FirewallRuleWizard(
                provider,
                snapshot,
                updated =>
                {
                    if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider))
                    {
                        return;
                    }

                    _currentSnapshot = updated;
                    RenderSnapshotForNode(pageNode, updated);
                },
                direction);
            _ = await wizard.ShowAsync(owner);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Firewall rule wizard could not be opened ({error.GetType().Name}: {error.Message}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode))
            {
                Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFirewallCommandState();
        }
    }

    private async Task SetSelectedFirewallRuleEnabledAsync(bool enabled)
    {
        if (_list.SelectedRows.FirstOrDefault()?.Tag is not FirewallRuleRowTag tag)
        {
            return;
        }

        string entryId = tag.IdentityEntryId[..^".identity".Length] + ".enabled";
        await ApplyFirewallRuleChangesAsync([
            new SecurityPolicySetValueChange(entryId, new SecurityPolicyBooleanValue(enabled))]);
    }

    private async Task DeleteSelectedFirewallRuleAsync()
    {
        if (_list.SelectedRows.FirstOrDefault()?.Tag is not FirewallRuleRowTag tag ||
            !TryGetOwnerHandle(this, out nint owner))
        {
            return;
        }

        var confirm = new ConfirmDialog(
            SecpolStrings.Get("FirewallDeleteConfirmationCaption"),
            SecpolStrings.Format("FirewallDeleteConfirmationFormat", tag.DisplayName, tag.DisplayIdentity),
            SecpolStrings.Get("PropertiesOk"),
            SecpolStrings.Get("PropertiesCancel"));
        _ = await confirm.ShowAsync(owner);
        if (confirm.Result != ClassicMessageResult.Yes)
        {
            return;
        }

        await ApplyFirewallRuleChangesAsync([new SecurityPolicyRemoveValueChange(tag.IdentityEntryId)]);
    }

    private async Task ApplyFirewallRuleChangesAsync(ImmutableArray<SecurityPolicyEntryChange> changes)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is null || snapshot?.Family != SecurityPolicyFamily.Firewall || pageNode is null ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider)))
        {
            return;
        }

        UpdateFirewallCommandState();
        try
        {
            var changeSet = new SecurityPolicyChangeSet(
                SecurityPolicyFamily.Firewall,
                SecurityPolicyTarget.LocalMachine,
                snapshot.Revision,
                changes);
            SecurityPolicyApplyResult result = await provider.ApplyAsync(changeSet, CancellationToken.None);
            if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider))
            {
                return;
            }

            if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
            {
                Shell.StatusText = SecpolStrings.Get("FirewallRuleStaleStatus");
            }
            else if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp))
            {
                FirewallApplyDiagnostics.LogFailure("rule command", result);
                Shell.StatusText = SecpolStrings.Format(
                    "FirewallRuleApplyFailedStatusFormat",
                    result.Error?.NativeErrorCode?.Code ?? result.Status.ToString());
            }

            SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.IsDefaultOrEmpty
                ? await provider.ReadAsync(new SecurityPolicyReadRequest(SecurityPolicyFamily.Firewall), CancellationToken.None)
                : result.RefreshedSnapshots[^1];
            if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider))
            {
                return;
            }

            _currentSnapshot = refreshed;
            RenderSnapshotForNode(pageNode, refreshed);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Firewall rule command failed with {error.GetType().Name}.");
            if (!_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider))
            {
                Shell.StatusText = SecpolStrings.Get("FirewallRuleReadbackFailedStatus");
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFirewallCommandState();
        }
    }

    private async Task OpenFirewallRulePropertiesAsync(string identityEntryId)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        SecurityPolicyEntryReadOutcome[] matches = snapshot?.Entries
            .Where(outcome => string.Equals(outcome.EntryId, identityEntryId, StringComparison.Ordinal))
            .Take(2)
            .ToArray() ?? [];
        if (_closed || provider is null || snapshot is null || pageNode is null ||
            snapshot.Family is not (SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity) ||
            matches.Length != 1 || matches[0].Status != SecurityPolicyEntryReadStatus.Read ||
            !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => !_closed && ReferenceEquals(_currentNode, pageNode) && ReferenceEquals(_currentProvider, provider)))
        {
            return;
        }

        UpdatePropertiesCommandState();
        try
        {
            if (snapshot.Family == SecurityPolicyFamily.ConnectionSecurity)
            {
                var properties = new ConnectionSecurityRulePropertiesDialog(
                    provider,
                    snapshot,
                    identityEntryId,
                    updated =>
                    {
                        if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider))
                        {
                            return;
                        }

                        _currentSnapshot = updated;
                        RenderSnapshotForNode(pageNode, updated);
                    });
                _ = await properties.ShowAsync(owner);
            }
            else
            {
                var sheet = new FirewallRulePropertiesSheet(
                    provider,
                    snapshot,
                    identityEntryId,
                    updated =>
                    {
                        if (_closed || !ReferenceEquals(_currentNode, pageNode) || !ReferenceEquals(_currentProvider, provider))
                        {
                            return;
                        }

                        _currentSnapshot = updated;
                        RenderSnapshotForNode(pageNode, updated);
                    },
                    allowEditing: true);
                _ = await sheet.ShowAsync(owner);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Firewall rule properties could not be opened ({error.GetType().Name}: {error.Message}).");
            if (!_closed && ReferenceEquals(_currentNode, pageNode))
            {
                Shell.StatusText = SecpolStrings.Get("PropertiesOpenFailed");
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdatePropertiesCommandState();
        }
    }

    private sealed record FirewallRuleRowTag(string IdentityEntryId, string DisplayIdentity, string DisplayName);
}
