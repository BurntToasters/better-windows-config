using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Console.List;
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

    private void BeginFirewallOverview(TreeNode node)
    {
        _profileOverview.Visibility = Visibility.Visible;
        _profileOverviewRow.Height = new GridLength(2, GridUnitType.Star);
        _childListRow.Height = new GridLength(1, GridUnitType.Star);
        SetListColumns(_profileOverview, ProfileColumns());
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
        SetListColumns(_profileOverview, ProfileColumns());
        _profileRows = [];
        _profileOverview.SetRows([]);
        SetFolderColumns();
        _list.SetRows(node.Children.Select(child => new ConsoleListRow(child.Name) { Tag = child }));
        _pageStatus.Text = status;
    }

    private void RenderSnapshotForNode(TreeNode node, SecurityPolicyFamilySnapshot snapshot)
    {
        SecpolTreeNodeInfo info = (SecpolTreeNodeInfo)node.Tag!;
        if (info.Page == SecpolPage.FirewallProfiles)
        {
            RenderFirewallOverview(snapshot);
        }
        else if (info.Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity)
        {
            RenderFirewallRuleList(snapshot, info.Family.Value, info.RuleDirection);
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
        SetListColumns(_profileOverview, ProfileColumns());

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
            SecurityPolicyEntryReadOutcome? enabled = family == SecurityPolicyFamily.Firewall
                ? FindUnique(byId, baseId + ".enabled")
                : null;
            SecurityPolicyEntryReadOutcome? action = family == SecurityPolicyFamily.Firewall
                ? FindUnique(byId, baseId + ".action")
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
            var fields = new[] { identity, displayName, direction, enabled, action, inboundSecurity, outboundSecurity }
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
                    RuleEnabledLabel(ConfiguredBoolean(enabled)),
                    RuleActionLabel(ConfiguredEnumValue(action)),
                    effective,
                    rowStatus)
                {
                    Tag = new FirewallRuleRowTag(identity.EntryId, stableIdentity, name, ConfiguredBoolean(enabled)),
                }
                : new ConsoleListRow(
                    SecpolStrings.Format("FirewallRuleRowNameFormat", name, stableIdentity),
                    stableIdentity,
                    ConfiguredDisplay(inboundSecurity?.Entry?.Configured),
                    ConfiguredDisplay(outboundSecurity?.Entry?.Configured),
                    effective,
                    rowStatus)
                {
                    Tag = new FirewallRuleRowTag(identity.EntryId, stableIdentity, name, Enabled: null),
                };
            rows.Add(row);
        }

        _list.SetRows(rows, keepSelectionByTag: family == SecurityPolicyFamily.ConnectionSecurity, keepScroll: true);
        UpdateFirewallCommandState();
        SecurityPolicyEntryReadOutcome? enumeration = FindUnique(byId, family == SecurityPolicyFamily.Firewall
            ? FirewallRuleSaving.RuleCountEntryId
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
                    EnumerationCountFromEffective(activeConnectionEnumeration)?.ToString(CultureInfo.CurrentCulture) ?? SecpolStrings.Get("Unknown"),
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
        ConsoleListColumn[] columns = family == SecurityPolicyFamily.Firewall
            ? new[]
            {
                new ConsoleListColumn("rule", SecpolStrings.Get("NameColumn"), 270),
                new ConsoleListColumn("identity", SecpolStrings.Get("IdentityColumn"), 105),
                new ConsoleListColumn("enabled", SecpolStrings.Get("FirewallRuleEnabledLabel"), 80),
                new ConsoleListColumn("action", SecpolStrings.Get("FirewallRuleActionLabel"), 100),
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
        SetListColumns(_list, columns);
    }

    private static ConsoleListColumn[] ProfileColumns() =>
    [
        new ConsoleListColumn("policy", SecpolStrings.Get("PolicyColumn"), 300),
        new ConsoleListColumn("configured", SecpolStrings.Get("ConfiguredColumn"), 190),
        new ConsoleListColumn("effective", SecpolStrings.Get("EffectiveColumn"), 190),
        new ConsoleListColumn("status", SecpolStrings.Get("StatusColumn"), 130),
    ];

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
            return FirewallTexts.ProfileValueName(entryId);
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

    private static bool? ConfiguredBoolean(SecurityPolicyEntryReadOutcome? outcome) =>
        outcome?.Status == SecurityPolicyEntryReadStatus.Read &&
        outcome.Entry?.Configured is { Status: SecurityPolicyConfiguredValueStatus.Configured, Value: SecurityPolicyBooleanValue value }
            ? value.Value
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

    private static string RuleEnabledLabel(bool? enabled) => SecpolStrings.Get(enabled switch
    {
        true => "FirewallRuleEnabledYes",
        false => "FirewallRuleEnabledNo",
        null => "Unknown",
    });

    private static string RuleActionLabel(string? action) => SecpolStrings.Get(action switch
    {
        "allow" => "FirewallActionAllow",
        "block" => "FirewallActionBlock",
        "allow-bypass" => "FirewallActionAllowBypass",
        _ => "Unknown",
    });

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
                    _profileOverview.SetRows(_profileRows, keepScroll: true);
                }
                else if (source == _profileOverview && _profileOverview.SelectedRows.Count > 0 && _list.SelectedRows.Count > 0)
                {
                    _list.SetRows(_list.Rows, keepScroll: true);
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

    private FirewallRuleRowTag? SelectedFirewallRule =>
        (_currentNode?.Tag as SecpolTreeNodeInfo)?.RuleDirection is not null && _currentSnapshot?.Family == SecurityPolicyFamily.Firewall
            ? _list.SelectedRows.FirstOrDefault()?.Tag as FirewallRuleRowTag
            : null;

    private void UpdateFirewallCommandState()
    {
        bool rulePage = (_currentNode?.Tag as SecpolTreeNodeInfo)?.RuleDirection is not null &&
            _currentSnapshot?.Family == SecurityPolicyFamily.Firewall;
        FirewallRuleRowTag? rule = SelectedFirewallRule;
        bool free = !_modalSlot.IsReserved;
        SetPageCommand(FirewallNewRuleCommandId, rulePage, free && RuleEnumerationReadable());

        // A rule whose state was not read can be switched both ways.
        SetPageCommand(FirewallEnableRuleCommandId, rule is not null, free && rule?.Enabled != true);
        SetPageCommand(FirewallDisableRuleCommandId, rule is not null, free && rule?.Enabled != false);
        SetPageCommand(FirewallDeleteRuleCommandId, rule is not null, free);
    }

    private bool RuleEnumerationReadable() =>
        _currentSnapshot?.Entries.FirstOrDefault(entry => entry.EntryId == FirewallRuleSaving.RuleCountEntryId) is
            { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Status: SecurityPolicyConfiguredValueStatus.Configured };

    private async Task OpenFirewallRuleWizardAsync()
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        string? direction = (pageNode?.Tag as SecpolTreeNodeInfo)?.RuleDirection;
        if (_closed || provider is null || snapshot?.Family != SecurityPolicyFamily.Firewall || pageNode is null ||
            direction is null || !TryGetOwnerHandle(this, out nint owner) ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, provider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        bool reloadPage = false;
        try
        {
            var wizard = new FirewallRuleWizard(provider, snapshot, updated => ShowUpdatedSnapshot(pageNode, provider, updated), direction);
            _ = await wizard.ShowAsync(owner);
            reloadPage = wizard.NeedsReload;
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
            UpdateFrameDialogCommands();
        }

        if (reloadPage && IsPageOpen(pageNode, provider))
        {
            await DisplayNodeAsync(pageNode);
        }
    }

    private Task SetSelectedFirewallRuleEnabledAsync(bool enabled) => SelectedFirewallRule is { } rule
        ? RunFirewallRuleCommandAsync(
            new SecurityPolicySetValueChange(
                rule.IdentityEntryId[..^".identity".Length] + ".enabled",
                new SecurityPolicyBooleanValue(enabled)))
        : Task.CompletedTask;

    private Task DeleteSelectedFirewallRuleAsync() =>
        SelectedFirewallRule is { } rule && TryGetOwnerHandle(this, out nint owner)
            ? RunFirewallRuleCommandAsync(new SecurityPolicyRemoveValueChange(rule.IdentityEntryId), () => ConfirmRuleDeletionAsync(owner, rule))
            : Task.CompletedTask;

    private static async Task<bool> ConfirmRuleDeletionAsync(nint owner, FirewallRuleRowTag rule)
    {
        var question = new ClassicMessageBox(
            SecpolStrings.Get("FirewallDeleteConfirmationCaption"),
            SecpolStrings.Format("FirewallDeleteConfirmationFormat", rule.DisplayName, rule.DisplayIdentity),
            ClassicMessageIcon.Question,
            ClassicMessageButtons.OkCancel,
            SecpolStrings.Get("PropertiesOk"),
            SecpolStrings.Get("PropertiesCancel"));
        _ = await question.ShowAsync(owner);
        return question.Result == ClassicMessageResult.Ok;
    }

    /// <summary>
    /// Saves one change of the selected rule and shows the policy after it. No dialog is open during the write, so the page
    /// holds the modal slot and the window: neither a second command nor a close can come in between.
    /// </summary>
    private async Task RunFirewallRuleCommandAsync(SecurityPolicyEntryChange change, Func<Task<bool>>? confirm = null)
    {
        ISecurityPolicyProvider? provider = _currentProvider;
        SecurityPolicyFamilySnapshot? snapshot = _currentSnapshot;
        TreeNode? pageNode = _currentNode;
        if (_closed || provider is null || snapshot?.Family != SecurityPolicyFamily.Firewall || pageNode is null ||
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, provider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        try
        {
            if (confirm is not null && (!await confirm() || !IsPageOpen(pageNode, provider)))
            {
                return;
            }

            SecurityPolicyApplyResult? result = await ApplyRuleChangeAsync(provider, snapshot, change);
            SecurityPolicyFamilySnapshot? latest = await FirewallRuleSaving.ReadLatestAsync(provider, result);
            if (!IsPageOpen(pageNode, provider))
            {
                return;
            }

            if (latest is not null)
            {
                ShowUpdatedSnapshot(pageNode, provider, latest);
            }

            bool complete = result?.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;
            string status = !complete ? FirewallTexts.DescribeOutcome(result)
                : SecpolStrings.Get(latest is null ? "FirewallRuleReadbackFailedStatus" : "FirewallRuleAppliedStatus");
            Shell.StatusText = status;
            if (!complete || latest is null)
            {
                _pageStatus.Text = status;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"Firewall rule command failed with {error.GetType().Name}.");
            if (IsPageOpen(pageNode, provider))
            {
                Shell.StatusText = FirewallTexts.DescribeOutcome(null);
            }
        }
        finally
        {
            _ = _modalSlot.Release();
            UpdateFrameDialogCommands();
        }
    }

    /// <summary>Asks for one change. Null when the save ended with an error of the program.</summary>
    private async Task<SecurityPolicyApplyResult?> ApplyRuleChangeAsync(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryChange change)
    {
        try
        {
            SecurityPolicyApplyResult result = await HoldCloseAsync(() => provider.ApplyAsync(
                new SecurityPolicyChangeSet(SecurityPolicyFamily.Firewall, SecurityPolicyTarget.LocalMachine, snapshot.Revision, [change]),
                CancellationToken.None));
            if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp or SecurityPolicyApplyStatus.StaleRevision))
            {
                FirewallApplyDiagnostics.LogFailure("rule command", result);
            }

            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("rule command", error);
            return null;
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
            !_modalSlot.TryReserve(() => IsPageOpen(pageNode, provider)))
        {
            return;
        }

        UpdateFrameDialogCommands();
        try
        {
            if (snapshot.Family == SecurityPolicyFamily.ConnectionSecurity)
            {
                var properties = new ConnectionSecurityRulePropertiesDialog(
                    provider,
                    snapshot,
                    identityEntryId,
                    updated => ShowUpdatedSnapshot(pageNode, provider, updated));
                _ = await properties.ShowAsync(owner);
            }
            else
            {
                var sheet = new FirewallRulePropertiesSheet(
                    provider,
                    snapshot,
                    identityEntryId,
                    updated => ShowUpdatedSnapshot(pageNode, provider, updated),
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
            UpdateFrameDialogCommands();
        }
    }

    /// <summary>The rule of a row. Enabled is null when the state was not read, and for a connection security rule.</summary>
    private sealed record FirewallRuleRowTag(string IdentityEntryId, string DisplayIdentity, string DisplayName, bool? Enabled);
}
