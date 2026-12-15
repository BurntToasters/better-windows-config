using System.Collections.Immutable;
using System.Globalization;
using System.Security.Principal;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A staged, typed editor for one AppLocker rule; no edit is sent before Apply.</summary>
internal sealed class AppLockerRulePropertiesSheet : ClassicDialog
{
    private const int ApplyButtonId = 3;
    private const int RemoveButtonId = 4;
    private const int ConfirmRemoveButtonId = 5;
    private const int AddExceptionButtonId = 6;
    private const int RemoveExceptionButtonId = 7;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly AppLockerCollectionKind _collection;
    private readonly Guid _ruleId;
    private readonly bool _canEdit;
    private readonly TextBox _name;
    private readonly TextBox _description;
    private readonly TextBox _sid;
    private readonly ComboBox _action;
    private readonly ComboBox _conditionKind;
    private readonly TextBox _path;
    private readonly TextBox _publisher;
    private readonly TextBox _product;
    private readonly TextBox _binary;
    private readonly TextBox _lowVersion;
    private readonly TextBox _highVersion;
    private readonly ComboBox _hashAlgorithm;
    private readonly TextBox _hashData;
    private readonly TextBox _hashSource;
    private readonly TextBox _hashLength;
    private readonly TextBox _exceptionsText;
    private readonly ListBox _exceptions;
    private readonly TextBlock _confirmText;
    private readonly TextBlock _status;
    private readonly Button _apply;
    private readonly Button _remove;
    private readonly Button _confirmRemove;
    private readonly Button _addException;
    private readonly Button _removeException;
    private SecurityPolicyFamilySnapshot _snapshot;
    private AppLockerRulePolicyValue? _originalRule;
    private List<AppLockerRuleCondition> _stagedExceptions = [];
    private bool _loading;
    private bool _busy;
    private bool _removeConfirmation;
    private bool _removed;
    private string _entryId;

    public AppLockerRulePropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        AppLockerCollectionKind collection,
        SecurityPolicyEntryReadOutcome? outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : this(provider, snapshot, collection, outcome, ruleId: Guid.NewGuid(), snapshotUpdated)
    {
    }

    private AppLockerRulePropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        AppLockerCollectionKind collection,
        SecurityPolicyEntryReadOutcome? outcome,
        Guid ruleId,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(CreateDefinition(collection, outcome))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _collection = collection;
        _ruleId = outcome?.Entry?.Configured.Value is AppLockerRulePolicyValue existingRule ? existingRule.RuleId : ruleId;
        _entryId = AppLockerPolicyProvider.GetRuleEntryId(collection, _ruleId);
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _originalRule = outcome?.Entry?.Configured.Value as AppLockerRulePolicyValue;
        _canEdit = provider is AppLockerPolicyProvider && (outcome is null || _originalRule is not null);

        _name = RequireControl<TextBox>("SecpolAppLockerRuleName");
        _description = RequireControl<TextBox>("SecpolAppLockerRuleDescription");
        _sid = RequireControl<TextBox>("SecpolAppLockerRuleSid");
        _action = RequireControl<ComboBox>("SecpolAppLockerRuleAction");
        _conditionKind = RequireControl<ComboBox>("SecpolAppLockerRuleConditionKind");
        _path = RequireControl<TextBox>("SecpolAppLockerRuleConditionValue");
        _publisher = RequireControl<TextBox>("SecpolAppLockerRulePublisher");
        _product = RequireControl<TextBox>("SecpolAppLockerRuleProduct");
        _binary = RequireControl<TextBox>("SecpolAppLockerRuleBinary");
        _lowVersion = RequireControl<TextBox>("SecpolAppLockerRuleLowVersion");
        _highVersion = RequireControl<TextBox>("SecpolAppLockerRuleHighVersion");
        _hashAlgorithm = RequireControl<ComboBox>("SecpolAppLockerRuleHashAlgorithm");
        _hashData = RequireControl<TextBox>("SecpolAppLockerRuleHashData");
        _hashSource = RequireControl<TextBox>("SecpolAppLockerRuleHashSource");
        _hashLength = RequireControl<TextBox>("SecpolAppLockerRuleHashLength");
        _exceptionsText = RequireControl<TextBox>("SecpolAppLockerRuleExceptionsText");
        _exceptions = RequireControl<ListBox>("SecpolAppLockerRuleExceptions");
        _confirmText = RequireControl<TextBlock>("SecpolAppLockerConfirmRemoveText");
        _status = RequireControl<TextBlock>("SecpolAppLockerStatus");
        _apply = RequireControl<Button>("SecpolAppLockerApply");
        _remove = RequireControl<Button>("SecpolAppLockerRemoveRule");
        _confirmRemove = RequireControl<Button>("SecpolAppLockerConfirmRemove");
        _addException = RequireControl<Button>("SecpolAppLockerAddException");
        _removeException = RequireControl<Button>("SecpolAppLockerRemoveException");

        AddEnumItems(_action,
        [
            ("allow", AppLockerStrings.Get("RuleAllow")),
            ("deny", AppLockerStrings.Get("RuleDeny")),
        ]);
        IEnumerable<(string Token, string Label)> conditionKinds = collection == AppLockerCollectionKind.PackagedApp
            ? [("publisher", AppLockerStrings.Get("ConditionPublisher"))]
            : [
                ("path", AppLockerStrings.Get("ConditionPath")),
                ("publisher", AppLockerStrings.Get("ConditionPublisher")),
                ("hash", AppLockerStrings.Get("ConditionHash")),
            ];
        AddEnumItems(_conditionKind, conditionKinds);
        AddEnumItems(_hashAlgorithm, [("SHA1", "SHA1"), ("SHA256", "SHA256")]);

        foreach (TextBox editor in EditableTextBoxes())
        {
            editor.TextChanged += (_, _) => OnEditorChanged();
        }

        _action.SelectionChanged += (_, _) => OnEditorChanged();
        _hashAlgorithm.SelectionChanged += (_, _) => OnEditorChanged();
        _conditionKind.SelectionChanged += (_, _) =>
        {
            UpdateConditionFields();
            OnEditorChanged();
        };
        _exceptions.SelectionChanged += (_, _) => UpdateCommandState();
        _confirmRemove.Visibility = Visibility.Collapsed;
        _confirmText.Visibility = Visibility.Collapsed;
        LoadRule(_originalRule);
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_busy)
        {
            return;
        }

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
        else if (id == AddExceptionButtonId)
        {
            _ = AddExceptionAsync();
        }
        else if (id == RemoveExceptionButtonId)
        {
            RemoveSelectedException();
        }
    }

    private void LoadRule(AppLockerRulePolicyValue? rule)
    {
        _loading = true;
        try
        {
            _originalRule = rule;
            _stagedExceptions = rule?.Exceptions.ToList() ?? [];
            _name.Text = rule?.Name ?? string.Empty;
            _description.Text = rule?.Description ?? string.Empty;
            _sid.Text = rule?.UserOrGroupSid ?? string.Empty;
            SelectEnum(_action, rule?.Action == AppLockerRuleAction.Deny ? "deny" : "allow");
            AppLockerRuleCondition? condition = rule?.Conditions.FirstOrDefault();
            switch (condition)
            {
                case AppLockerPathCondition path:
                    SelectEnum(_conditionKind, "path");
                    _path.Text = path.Path;
                    break;
                case AppLockerPublisherCondition publisher:
                    SelectEnum(_conditionKind, "publisher");
                    _publisher.Text = publisher.PublisherName;
                    _product.Text = publisher.ProductName;
                    _binary.Text = publisher.BinaryName;
                    _lowVersion.Text = publisher.LowVersion ?? string.Empty;
                    _highVersion.Text = publisher.HighVersion ?? string.Empty;
                    break;
                case AppLockerHashCondition hash:
                    SelectEnum(_conditionKind, "hash");
                    SelectEnum(_hashAlgorithm, hash.Algorithm);
                    _hashData.Text = hash.Data;
                    _hashSource.Text = hash.SourceFileName;
                    _hashLength.Text = hash.SourceFileLength.ToString(CultureInfo.InvariantCulture);
                    break;
                default:
                    SelectEnum(_conditionKind, _collection == AppLockerCollectionKind.PackagedApp ? "publisher" : "path");
                    break;
            }

            SetEditorsEnabled(_canEdit);
            _remove.IsEnabled = _canEdit && rule is not null;
            _apply.IsEnabled = _canEdit;
            _exceptionsText.IsReadOnly = true;
            PopulateExceptions();
            SetStatus(_canEdit ? AppLockerStrings.Get("RuleStatusReady") : AppLockerStrings.Get("RuleStatusReadOnly"));
            UpdateConditionFields();
            UpdateCommandState();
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
        if (!_canEdit || _removed || !TryBuildRule(out AppLockerRulePolicyValue? rule))
        {
            SetStatus(AppLockerStrings.Get("RuleStatusInvalid"));
            return false;
        }

        return await ApplyChangesAsync([new SecurityPolicySetValueChange(_entryId, rule!)]);
    }

    private async Task RemoveRuleAsync()
    {
        if (!_canEdit || _originalRule is null || _removed || !_removeConfirmation)
        {
            return;
        }

        _confirmRemove.IsEnabled = false;
        await ApplyChangesAsync([new SecurityPolicyRemoveValueChange(_entryId)], isRemove: true);
    }

    private async Task<bool> ApplyChangesAsync(ImmutableArray<SecurityPolicyEntryChange> changes, bool isRemove = false)
    {
        _busy = true;
        UpdateCommandState();
        using var cancellation = new CancellationTokenSource();
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(
                new SecurityPolicyChangeSet(
                    SecurityPolicyFamily.AppLocker,
                    SecurityPolicyTarget.LocalMachine,
                    _snapshot.Revision,
                    changes),
                cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            SetStatus(AppLockerStrings.Get("RuleStatusCancelled"));
            _busy = false;
            UpdateCommandState();
            return false;
        }
        catch (SecurityPolicyException error)
        {
            SetStatus(AppLockerStrings.Format("RuleStatusApplyFailedFormat", error.NativeErrorCode?.Code ?? error.Operation));
            _busy = false;
            UpdateCommandState();
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"AppLocker rule apply failed ({error.GetType().Name}).");
            SetStatus(AppLockerStrings.Format("RuleStatusApplyFailedFormat", SecpolStrings.Get("Failed")));
            _busy = false;
            UpdateCommandState();
            return false;
        }

        SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.IsDefaultOrEmpty
            ? null
            : result.RefreshedSnapshots[^1];
        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            refreshed ??= await TryReadLatestAsync();
            if (refreshed is not null)
            {
                _snapshot = refreshed;
                _snapshotUpdated(refreshed);
            }

            SetStatus(AppLockerStrings.Get("RuleStatusStale"));
            _busy = false;
            UpdateCommandState();
            return false;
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
            bool applied = false;
            if (isRemove)
            {
                _removed = true;
                _removeConfirmation = false;
                _confirmText.Visibility = Visibility.Collapsed;
                _confirmRemove.Visibility = Visibility.Collapsed;
                SetStatus(AppLockerStrings.Get("RuleStatusApplied"));
                applied = true;
            }
            else if (FindOutcome(refreshed, _entryId)?.Entry?.Configured.Value is AppLockerRulePolicyValue appliedRule)
            {
                _entryId = AppLockerPolicyProvider.GetRuleEntryId(_collection, appliedRule.RuleId);
                LoadRule(appliedRule);
                SetStatus(AppLockerStrings.Get("RuleStatusApplied"));
                applied = true;
            }
            else
            {
                SetStatus(AppLockerStrings.Get("RuleStatusReadbackFailed"));
            }

            _busy = false;
            UpdateCommandState();
            return applied;
        }

        if (result.Wrote)
        {
            SetStatus(AppLockerStrings.Get("RuleStatusReadbackFailed"));
        }
        else
        {
            SetStatus(AppLockerStrings.Format(
                result.Status == SecurityPolicyApplyStatus.AccessDenied ? "RuleStatusAccessDenied" : "RuleStatusApplyFailedFormat",
                result.Error?.NativeErrorCode?.Code ?? result.Status.ToString()));
        }

        _busy = false;
        UpdateCommandState();
        return false;
    }

    private bool TryBuildRule(out AppLockerRulePolicyValue? rule)
    {
        rule = null;
        if (!Guid.TryParse(_ruleId.ToString("D"), out Guid ruleId) || ruleId == Guid.Empty ||
            string.IsNullOrWhiteSpace(_name.Text) || string.IsNullOrWhiteSpace(_sid.Text) ||
            SelectedId(_action) is not ("allow" or "deny") || !TryReadCondition(out AppLockerRuleCondition? condition))
        {
            return false;
        }

        string sid;
        try
        {
            sid = new SecurityIdentifier(_sid.Text.Trim()).Value;
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (_stagedExceptions.Count > 128 || _stagedExceptions.Distinct().Count() != _stagedExceptions.Count)
        {
            return false;
        }

        AppLockerRuleAction action = SelectedId(_action) == "deny" ? AppLockerRuleAction.Deny : AppLockerRuleAction.Allow;
        rule = new AppLockerRulePolicyValue(
            ruleId,
            _collection,
            _name.Text,
            _description.Text,
            sid,
            action,
            [condition!],
            _stagedExceptions);
        return true;
    }

    private bool TryReadCondition(out AppLockerRuleCondition? condition) =>
        TryBuildCondition(
            new ConditionFields(
                SelectedId(_conditionKind), _path.Text, _publisher.Text, _product.Text, _binary.Text,
                _lowVersion.Text, _highVersion.Text, SelectedId(_hashAlgorithm), _hashData.Text, _hashSource.Text,
                _hashLength.Text),
            out condition);

    /// <summary>The text of every condition field, read from the rule sheet or from the exception prompt.</summary>
    private sealed record ConditionFields(
        string Kind,
        string Path,
        string Publisher,
        string Product,
        string Binary,
        string LowVersion,
        string HighVersion,
        string HashAlgorithm,
        string HashData,
        string HashSource,
        string HashLength);

    private static bool TryBuildCondition(ConditionFields fields, out AppLockerRuleCondition? condition)
    {
        condition = fields.Kind switch
        {
            "path" when !string.IsNullOrWhiteSpace(fields.Path) => new AppLockerPathCondition(fields.Path),
            "publisher" when !string.IsNullOrWhiteSpace(fields.Publisher) && !string.IsNullOrWhiteSpace(fields.Product) &&
                !string.IsNullOrWhiteSpace(fields.Binary) &&
                (string.IsNullOrWhiteSpace(fields.LowVersion) == string.IsNullOrWhiteSpace(fields.HighVersion)) =>
                new AppLockerPublisherCondition(
                    fields.Publisher,
                    fields.Product,
                    fields.Binary,
                    string.IsNullOrWhiteSpace(fields.LowVersion) ? null : fields.LowVersion,
                    string.IsNullOrWhiteSpace(fields.HighVersion) ? null : fields.HighVersion),
            "hash" when fields.HashAlgorithm is "SHA1" or "SHA256" &&
                !string.IsNullOrWhiteSpace(fields.HashData) && !string.IsNullOrWhiteSpace(fields.HashSource) &&
                long.TryParse(fields.HashLength, NumberStyles.None, CultureInfo.InvariantCulture, out long length) && length >= 0 =>
                new AppLockerHashCondition(fields.HashAlgorithm, fields.HashData, fields.HashSource, length),
            _ => null,
        };
        return condition is not null;
    }

    /// <summary>
    /// Adds an exception from its own prompt. The primary condition fields are not read or changed, so Apply writes
    /// the rule's condition as it was and the staged exception beside it.
    /// </summary>
    private async Task AddExceptionAsync()
    {
        if (!_canEdit)
        {
            return;
        }

        var prompt = new ExceptionConditionDialog(_collection);
        if (!await prompt.ShowAsync(DialogWindowHandle) || prompt.Condition is not { } exception)
        {
            return;
        }

        if (Equals(exception, _originalRule?.Conditions.FirstOrDefault()) || _stagedExceptions.Contains(exception))
        {
            SetStatus(AppLockerStrings.Get("RuleStatusDuplicateException"));
            return;
        }

        _stagedExceptions.Add(exception);
        PopulateExceptions();
        SetStatus(AppLockerStrings.Get("RuleStatusExceptionStaged"));
        OnEditorChanged();
    }

    private void RemoveSelectedException()
    {
        int selectedIndex = _exceptions.SelectedIndex;
        if (!_canEdit || selectedIndex < 0 || selectedIndex >= _stagedExceptions.Count)
        {
            return;
        }

        _stagedExceptions.RemoveAt(selectedIndex);
        PopulateExceptions();
        SetStatus(AppLockerStrings.Get("RuleStatusExceptionStaged"));
        OnEditorChanged();
    }

    private void PopulateExceptions()
    {
        _exceptionsText.Text = _stagedExceptions.Count == 0
            ? AppLockerStrings.Get("RuleNoExceptions")
            : string.Join(Environment.NewLine, _stagedExceptions.Select(ConditionSummary));
        _exceptions.Items.Clear();
        foreach (AppLockerRuleCondition exception in _stagedExceptions)
        {
            _exceptions.Items.Add(new ListBoxItem { Content = ConditionSummary(exception), Tag = exception });
        }

        UpdateCommandState();
    }

    private void UpdateConditionFields()
    {
        string kind = SelectedId(_conditionKind);
        SetFieldVisibility(["SecpolAppLockerRulePathLabel", "SecpolAppLockerRuleConditionValue"], kind == "path");
        SetFieldVisibility([
            "SecpolAppLockerRulePublisherLabel", "SecpolAppLockerRulePublisher",
            "SecpolAppLockerRuleProductLabel", "SecpolAppLockerRuleProduct",
            "SecpolAppLockerRuleBinaryLabel", "SecpolAppLockerRuleBinary",
            "SecpolAppLockerRuleLowVersionLabel", "SecpolAppLockerRuleLowVersion",
            "SecpolAppLockerRuleHighVersionLabel", "SecpolAppLockerRuleHighVersion",
        ], kind == "publisher");
        SetFieldVisibility([
            "SecpolAppLockerRuleHashAlgorithmLabel", "SecpolAppLockerRuleHashAlgorithm",
            "SecpolAppLockerRuleHashDataLabel", "SecpolAppLockerRuleHashData",
            "SecpolAppLockerRuleHashSourceLabel", "SecpolAppLockerRuleHashSource",
            "SecpolAppLockerRuleHashLengthLabel", "SecpolAppLockerRuleHashLength",
        ], kind == "hash");
    }

    private void SetFieldVisibility(IEnumerable<string> automationIds, bool visible)
    {
        foreach (string id in automationIds)
        {
            if (FindControl<FrameworkElement>(id) is { } element)
            {
                element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    private void SetEditorsEnabled(bool enabled)
    {
        foreach (Control editor in EditableControls())
        {
            editor.IsEnabled = enabled;
        }

        _exceptionsText.IsEnabled = true;
        _exceptionsText.IsReadOnly = true;
        _removeException.IsEnabled = enabled;
        _addException.IsEnabled = enabled;
        _remove.IsEnabled = enabled && _originalRule is not null;
        _apply.IsEnabled = enabled;
    }

    private void OnEditorChanged()
    {
        if (!_loading && !_busy && !_removed)
        {
            SetStatus(AppLockerStrings.Get("RuleStatusStaged"));
            UpdateCommandState();
        }
    }

    private void SetStatus(string value)
    {
        SetStaticText(_status, value);
    }

    private void ShowRemoveConfirmation()
    {
        if (!_canEdit || _originalRule is null || _removed)
        {
            return;
        }

        _removeConfirmation = true;
        SetStaticText(_confirmText, AppLockerStrings.Get("RuleStatusRemoveConfirm"));
        _confirmText.Visibility = Visibility.Visible;
        _confirmRemove.Visibility = Visibility.Visible;
        SetStatus(AppLockerStrings.Get("RuleStatusRemovePrompt"));
        UpdateCommandState();
    }

    private void UpdateCommandState()
    {
        _removeException.IsEnabled = _canEdit && !_busy && _exceptions.SelectedIndex >= 0;
        _addException.IsEnabled = _canEdit && !_busy;
        _apply.IsEnabled = _canEdit && !_busy && !_removed;
        _remove.IsEnabled = _canEdit && !_busy && _originalRule is not null && !_removed && !_removeConfirmation;
        _confirmRemove.IsEnabled = _canEdit && !_busy && _removeConfirmation;
    }

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync()
    {
        try
        {
            return await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.AppLocker, SecurityPolicyTarget.LocalMachine),
                CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"AppLocker readback failed ({error.GetType().Name}).");
            return null;
        }
    }

    private static SecurityPolicyEntryReadOutcome? FindOutcome(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(entry => string.Equals(entry.EntryId, entryId, StringComparison.Ordinal));

    private static string ConditionSummary(AppLockerRuleCondition condition) => condition switch
    {
        AppLockerPathCondition path => AppLockerStrings.Format("RulePathSummaryFormat", path.Path),
        AppLockerPublisherCondition publisher => AppLockerStrings.Format("RulePublisherSummaryFormat", publisher.PublisherName, publisher.ProductName, publisher.BinaryName),
        AppLockerHashCondition hash => AppLockerStrings.Format("RuleHashSummaryFormat", hash.Algorithm, hash.Data),
        _ => AppLockerStrings.Get("UnsupportedRule"),
    };

    private IEnumerable<TextBox> EditableTextBoxes() =>
    [
        _name, _description, _sid, _path, _publisher, _product, _binary,
        _lowVersion, _highVersion, _hashData, _hashSource, _hashLength,
    ];

    private IEnumerable<Control> EditableControls() =>
    [
        _name, _description, _sid, _action, _conditionKind, _path,
        _publisher, _product, _binary, _lowVersion, _highVersion,
        _hashAlgorithm, _hashData, _hashSource, _hashLength,
    ];

    private static string SelectedId(ComboBox combo) =>
        combo.SelectedItem is ComboBoxItem { Tag: string value } ? value : string.Empty;

    private static void AddEnumItems(ComboBox combo, IEnumerable<(string Token, string Label)> items)
    {
        foreach ((string token, string label) in items)
        {
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = token });
        }
    }

    private static void SelectEnum(ComboBox combo, string value)
    {
        for (int index = 0; index < combo.Items.Count; index++)
        {
            if (combo.Items[index] is ComboBoxItem { Tag: string token } && string.Equals(token, value, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = index;
                return;
            }
        }
    }

    /// <summary>
    /// The prompt for one exception condition. It has its own fields, so the rule's primary condition is not touched.
    /// Its kinds and validation are those of the rule's condition. OK stages the condition on the rule sheet.
    /// </summary>
    private sealed class ExceptionConditionDialog : ClassicDialog
    {
        private readonly ComboBox _kind;
        private readonly TextBox _path;
        private readonly TextBox _publisher;
        private readonly TextBox _product;
        private readonly TextBox _binary;
        private readonly TextBox _lowVersion;
        private readonly TextBox _highVersion;
        private readonly ComboBox _hashAlgorithm;
        private readonly TextBox _hashData;
        private readonly TextBox _hashSource;
        private readonly TextBox _hashLength;

        public ExceptionConditionDialog(AppLockerCollectionKind collection)
            : base(CreateExceptionDefinition(collection))
        {
            _kind = RequireControl<ComboBox>("SecpolAppLockerExceptionKind");
            _path = RequireControl<TextBox>("SecpolAppLockerExceptionPath");
            _publisher = RequireControl<TextBox>("SecpolAppLockerExceptionPublisher");
            _product = RequireControl<TextBox>("SecpolAppLockerExceptionProduct");
            _binary = RequireControl<TextBox>("SecpolAppLockerExceptionBinary");
            _lowVersion = RequireControl<TextBox>("SecpolAppLockerExceptionLowVersion");
            _highVersion = RequireControl<TextBox>("SecpolAppLockerExceptionHighVersion");
            _hashAlgorithm = RequireControl<ComboBox>("SecpolAppLockerExceptionHashAlgorithm");
            _hashData = RequireControl<TextBox>("SecpolAppLockerExceptionHashData");
            _hashSource = RequireControl<TextBox>("SecpolAppLockerExceptionHashSource");
            _hashLength = RequireControl<TextBox>("SecpolAppLockerExceptionHashLength");

            IEnumerable<(string Token, string Label)> conditionKinds = collection == AppLockerCollectionKind.PackagedApp
                ? [("publisher", AppLockerStrings.Get("ConditionPublisher"))]
                : [
                    ("path", AppLockerStrings.Get("ConditionPath")),
                    ("publisher", AppLockerStrings.Get("ConditionPublisher")),
                    ("hash", AppLockerStrings.Get("ConditionHash")),
                ];
            AddEnumItems(_kind, conditionKinds);
            AddEnumItems(_hashAlgorithm, [("SHA1", "SHA1"), ("SHA256", "SHA256")]);
            SelectEnum(_kind, collection == AppLockerCollectionKind.PackagedApp ? "publisher" : "path");
            _kind.SelectionChanged += (_, _) => UpdateFieldVisibility();
            UpdateFieldVisibility();
        }

        /// <summary>The exception condition after OK succeeded.</summary>
        public AppLockerRuleCondition? Condition { get; private set; }

        protected override bool TryAccept()
        {
            if (TryBuildCondition(ReadFields(), out AppLockerRuleCondition? condition))
            {
                Condition = condition;
                return true;
            }

            ShowErrorAsync().Forget("exception condition error");
            return false;
        }

        private ConditionFields ReadFields() => new(
            SelectedId(_kind), _path.Text, _publisher.Text, _product.Text, _binary.Text,
            _lowVersion.Text, _highVersion.Text, SelectedId(_hashAlgorithm), _hashData.Text, _hashSource.Text,
            _hashLength.Text);

        private async Task ShowErrorAsync()
        {
            // The error is owned by this prompt, so the prompt stays disabled until the error closes.
            ModalDialogWindow error = ErrorDialog.ForMessage(Title, AppLockerStrings.Get("RuleStatusInvalidException"));
            _ = await error.ShowAsync(DialogWindowHandle);
            _ = _kind.Focus(FocusState.Programmatic);
        }

        private void UpdateFieldVisibility()
        {
            string kind = SelectedId(_kind);
            SetFieldVisibility(["SecpolAppLockerExceptionPathLabel", "SecpolAppLockerExceptionPath"], kind == "path");
            SetFieldVisibility([
                "SecpolAppLockerExceptionPublisherLabel", "SecpolAppLockerExceptionPublisher",
                "SecpolAppLockerExceptionProductLabel", "SecpolAppLockerExceptionProduct",
                "SecpolAppLockerExceptionBinaryLabel", "SecpolAppLockerExceptionBinary",
                "SecpolAppLockerExceptionLowVersionLabel", "SecpolAppLockerExceptionLowVersion",
                "SecpolAppLockerExceptionHighVersionLabel", "SecpolAppLockerExceptionHighVersion",
            ], kind == "publisher");
            SetFieldVisibility([
                "SecpolAppLockerExceptionHashAlgorithmLabel", "SecpolAppLockerExceptionHashAlgorithm",
                "SecpolAppLockerExceptionHashDataLabel", "SecpolAppLockerExceptionHashData",
                "SecpolAppLockerExceptionHashSourceLabel", "SecpolAppLockerExceptionHashSource",
                "SecpolAppLockerExceptionHashLengthLabel", "SecpolAppLockerExceptionHashLength",
            ], kind == "hash");
        }

        private void SetFieldVisibility(IEnumerable<string> automationIds, bool visible)
        {
            foreach (string id in automationIds)
            {
                if (FindControl<FrameworkElement>(id) is { } element)
                {
                    element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }

        private static ClassicDialogDefinition CreateExceptionDefinition(AppLockerCollectionKind collection) =>
            new(AppLockerStrings.Get("AddException"), "BWC AppLocker exception editor", 345, 160, ExceptionControls(collection))
            {
                FontFace = ClassicDialogMetrics.TemplateFontFace,
                FontPointSize = 8,
            };

        private static ClassicControlDefinition[] ExceptionControls(AppLockerCollectionKind collection) =>
        [
            Label(7301, "SecpolAppLockerExceptionKindLabel", AppLockerStrings.Get("RuleConditionKindLabel"), 7, 8, 90, 10),
            Combo(7302, "SecpolAppLockerExceptionKind", AppLockerStrings.Get("RuleConditionKindLabel"), 102, 5, 190,
                disabled: collection == AppLockerCollectionKind.PackagedApp),
            Label(7303, "SecpolAppLockerExceptionPathLabel", AppLockerStrings.Get("RuleConditionValueLabel"), 7, 30, 90, 10),
            Edit(7304, "SecpolAppLockerExceptionPath", AppLockerStrings.Get("RuleConditionValueLabel"), 102, 27, 236, 18),
            Label(7305, "SecpolAppLockerExceptionPublisherLabel", AppLockerStrings.Get("PublisherNameLabel"), 7, 30, 90, 10),
            Edit(7306, "SecpolAppLockerExceptionPublisher", AppLockerStrings.Get("PublisherNameLabel"), 102, 27, 236, 18),
            Label(7307, "SecpolAppLockerExceptionProductLabel", AppLockerStrings.Get("ProductNameLabel"), 7, 52, 90, 10),
            Edit(7308, "SecpolAppLockerExceptionProduct", AppLockerStrings.Get("ProductNameLabel"), 102, 49, 236, 18),
            Label(7309, "SecpolAppLockerExceptionBinaryLabel", AppLockerStrings.Get("BinaryNameLabel"), 7, 74, 90, 10),
            Edit(7310, "SecpolAppLockerExceptionBinary", AppLockerStrings.Get("BinaryNameLabel"), 102, 71, 236, 18),
            Label(7311, "SecpolAppLockerExceptionLowVersionLabel", AppLockerStrings.Get("LowVersionLabel"), 7, 96, 90, 10),
            Edit(7312, "SecpolAppLockerExceptionLowVersion", AppLockerStrings.Get("LowVersionLabel"), 102, 93, 236, 18),
            Label(7313, "SecpolAppLockerExceptionHighVersionLabel", AppLockerStrings.Get("HighVersionLabel"), 7, 118, 90, 10),
            Edit(7314, "SecpolAppLockerExceptionHighVersion", AppLockerStrings.Get("HighVersionLabel"), 102, 115, 236, 18),
            Label(7315, "SecpolAppLockerExceptionHashAlgorithmLabel", AppLockerStrings.Get("HashAlgorithmLabel"), 7, 30, 90, 10),
            Combo(7316, "SecpolAppLockerExceptionHashAlgorithm", AppLockerStrings.Get("HashAlgorithmLabel"), 102, 27, 190, disabled: false),
            Label(7317, "SecpolAppLockerExceptionHashDataLabel", AppLockerStrings.Get("HashDataLabel"), 7, 52, 90, 10),
            Edit(7318, "SecpolAppLockerExceptionHashData", AppLockerStrings.Get("HashDataLabel"), 102, 49, 236, 18),
            Label(7319, "SecpolAppLockerExceptionHashSourceLabel", AppLockerStrings.Get("HashSourceLabel"), 7, 74, 90, 10),
            Edit(7320, "SecpolAppLockerExceptionHashSource", AppLockerStrings.Get("HashSourceLabel"), 102, 71, 236, 18),
            Label(7321, "SecpolAppLockerExceptionHashLengthLabel", AppLockerStrings.Get("HashLengthLabel"), 7, 96, 90, 10),
            Edit(7322, "SecpolAppLockerExceptionHashLength", AppLockerStrings.Get("HashLengthLabel"), 102, 93, 236, 18),
            Button(1, "SecpolAppLockerExceptionOk", SecpolStrings.Get("PropertiesOk"), 225, 140, 52, isDefault: true),
            Button(2, "SecpolAppLockerExceptionCancel", SecpolStrings.Get("PropertiesCancel"), 281, 140, 56),
        ];
    }

    private static ClassicDialogDefinition CreateDefinition(
        AppLockerCollectionKind collection,
        SecurityPolicyEntryReadOutcome? outcome)
    {
        string caption = outcome?.Entry?.Configured.Value is AppLockerRulePolicyValue rule
            ? rule.Name
            : AppLockerStrings.Get(outcome is null ? "CreateRuleCaption" : "RulePropertiesCaption");
        bool editable = outcome is null || outcome.Entry?.Configured.Value is AppLockerRulePolicyValue;
        return new ClassicDialogDefinition(
            caption,
            "BWC AppLocker rule detail editor",
            580,
            474,
            Controls(collection, outcome, editable))
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static ClassicControlDefinition[] Controls(AppLockerCollectionKind collection, SecurityPolicyEntryReadOutcome? outcome, bool editable) =>
    [
        Label(7101, "SecpolAppLockerRuleProperties", AppLockerStrings.Get(outcome is null ? "CreateRuleCaption" : "RulePropertiesCaption"), 7, 7, 560, 12),
        Label(7102, "SecpolAppLockerRuleNameLabel", AppLockerStrings.Get("RuleNameLabel"), 7, 23, 90, 10),
        Edit(7103, "SecpolAppLockerRuleName", AppLockerStrings.Get("RuleNameLabel"), 102, 21, 460, 18, disabled: !editable),
        Label(7104, "SecpolAppLockerRuleDescriptionLabel", AppLockerStrings.Get("RuleDescriptionLabel"), 7, 45, 90, 10),
        Edit(7105, "SecpolAppLockerRuleDescription", AppLockerStrings.Get("RuleDescriptionLabel"), 102, 43, 460, 28, multiline: true, disabled: !editable),
        Label(7106, "SecpolAppLockerRuleSidLabel", AppLockerStrings.Get("RuleSidLabel"), 7, 75, 90, 10),
        Edit(7107, "SecpolAppLockerRuleSid", AppLockerStrings.Get("RuleSidLabel"), 102, 73, 190, 18, disabled: !editable),
        Label(7108, "SecpolAppLockerRuleActionLabel", AppLockerStrings.Get("RuleActionLabel"), 7, 97, 90, 10),
        Combo(7109, "SecpolAppLockerRuleAction", AppLockerStrings.Get("RuleActionLabel"), 102, 94, 190, disabled: !editable),
        Label(7110, "SecpolAppLockerRuleConditionKindLabel", AppLockerStrings.Get("RuleConditionKindLabel"), 7, 120, 90, 10),
        Combo(7111, "SecpolAppLockerRuleConditionKind", AppLockerStrings.Get("RuleConditionKindLabel"), 102, 117, 190, disabled: !editable || collection == AppLockerCollectionKind.PackagedApp),
        Label(7112, "SecpolAppLockerRulePathLabel", AppLockerStrings.Get("RuleConditionValueLabel"), 7, 145, 90, 10),
        Edit(7113, "SecpolAppLockerRuleConditionValue", AppLockerStrings.Get("RuleConditionValueLabel"), 102, 142, 460, 18, disabled: !editable),
        Label(7114, "SecpolAppLockerRulePublisherLabel", AppLockerStrings.Get("PublisherNameLabel"), 7, 145, 90, 10),
        Edit(7115, "SecpolAppLockerRulePublisher", AppLockerStrings.Get("PublisherNameLabel"), 102, 142, 460, 18, disabled: !editable),
        Label(7116, "SecpolAppLockerRuleProductLabel", AppLockerStrings.Get("ProductNameLabel"), 7, 167, 90, 10),
        Edit(7117, "SecpolAppLockerRuleProduct", AppLockerStrings.Get("ProductNameLabel"), 102, 164, 460, 18, disabled: !editable),
        Label(7118, "SecpolAppLockerRuleBinaryLabel", AppLockerStrings.Get("BinaryNameLabel"), 7, 189, 90, 10),
        Edit(7119, "SecpolAppLockerRuleBinary", AppLockerStrings.Get("BinaryNameLabel"), 102, 186, 460, 18, disabled: !editable),
        Label(7120, "SecpolAppLockerRuleLowVersionLabel", AppLockerStrings.Get("LowVersionLabel"), 7, 211, 90, 10),
        Edit(7121, "SecpolAppLockerRuleLowVersion", AppLockerStrings.Get("LowVersionLabel"), 102, 208, 190, 18, disabled: !editable),
        Label(7122, "SecpolAppLockerRuleHighVersionLabel", AppLockerStrings.Get("HighVersionLabel"), 304, 211, 90, 10),
        Edit(7123, "SecpolAppLockerRuleHighVersion", AppLockerStrings.Get("HighVersionLabel"), 399, 208, 163, 18, disabled: !editable),
        Label(7124, "SecpolAppLockerRuleHashAlgorithmLabel", AppLockerStrings.Get("HashAlgorithmLabel"), 7, 145, 90, 10),
        Combo(7125, "SecpolAppLockerRuleHashAlgorithm", AppLockerStrings.Get("HashAlgorithmLabel"), 102, 142, 190, disabled: !editable),
        Label(7126, "SecpolAppLockerRuleHashDataLabel", AppLockerStrings.Get("HashDataLabel"), 7, 167, 90, 10),
        Edit(7127, "SecpolAppLockerRuleHashData", AppLockerStrings.Get("HashDataLabel"), 102, 164, 460, 18, disabled: !editable),
        Label(7128, "SecpolAppLockerRuleHashSourceLabel", AppLockerStrings.Get("HashSourceLabel"), 7, 189, 90, 10),
        Edit(7129, "SecpolAppLockerRuleHashSource", AppLockerStrings.Get("HashSourceLabel"), 102, 186, 300, 18, disabled: !editable),
        Label(7130, "SecpolAppLockerRuleHashLengthLabel", AppLockerStrings.Get("HashLengthLabel"), 410, 189, 70, 10),
        Edit(7131, "SecpolAppLockerRuleHashLength", AppLockerStrings.Get("HashLengthLabel"), 484, 186, 78, 18, disabled: !editable),
        Label(7132, "SecpolAppLockerRuleExceptionsLabel", AppLockerStrings.Get("RuleExceptionsLabel"), 7, 237, 90, 10),
        new(ClassicControlKind.ListBox, 7133, "SecpolAppLockerRuleExceptions", AppLockerStrings.Get("RuleExceptionsLabel"), 102, 234, 330, 58) { TabStop = true },
        Button(AddExceptionButtonId, "SecpolAppLockerAddException", AppLockerStrings.Get("AddException"), 440, 234, 122, disabled: !editable),
        Button(RemoveExceptionButtonId, "SecpolAppLockerRemoveException", AppLockerStrings.Get("RemoveException"), 440, 253, 122, disabled: !editable),
        Edit(7134, "SecpolAppLockerRuleExceptionsText", AppLockerStrings.Get("RuleExceptionsLabel"), 7, 295, 555, 28, readOnly: true, multiline: true),
        Label(7135, "SecpolAppLockerConfirmRemoveText", AppLockerStrings.Get("RuleStatusRemoveConfirm"), 7, 327, 360, 28, wrap: true),
        Button(ConfirmRemoveButtonId, "SecpolAppLockerConfirmRemove", AppLockerStrings.Get("RuleConfirmRemove"), 440, 327, 122, disabled: true),
        Label(7136, "SecpolAppLockerStatus", AppLockerStrings.Get("RuleStatusReadOnly"), 7, 360, 555, 22, wrap: true),
        Button(RemoveButtonId, "SecpolAppLockerRemoveRule", AppLockerStrings.Get("RuleRemove"), 7, 440, 100, disabled: !editable || outcome is null),
        Button(1, "SecpolAppLockerOk", SecpolStrings.Get("PropertiesOk"), 382, 440, 52, isDefault: true),
        Button(2, "SecpolAppLockerCancel", SecpolStrings.Get("PropertiesCancel"), 438, 440, 60),
        Button(ApplyButtonId, "SecpolAppLockerApply", SecpolStrings.Get("PropertiesApply"), 502, 440, 68, disabled: !editable),
    ];

    private static ClassicControlDefinition Button(int id, string automationId, string text, int x, int y, int width, bool isDefault = false, bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14) { IsDefault = isDefault, Disabled = disabled, TabStop = true };

    private static ClassicControlDefinition Label(int id, string automationId, string text, int x, int y, int width, int height, bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private static ClassicControlDefinition Edit(int id, string automationId, string accessibleName, int x, int y, int width, int height = 16,
        bool readOnly = false, bool multiline = false, bool disabled = false) =>
        new(ClassicControlKind.Edit, id, automationId, accessibleName, x, y, width, height)
        {
            ReadOnly = readOnly,
            Multiline = multiline,
            Disabled = disabled,
            TabStop = !readOnly && !disabled,
        };

    private static ClassicControlDefinition Combo(int id, string automationId, string accessibleName, int x, int y, int width, bool disabled) =>
        new(ClassicControlKind.ComboBox, id, automationId, accessibleName, x, y, width, 18) { Disabled = disabled, TabStop = !disabled };
}
