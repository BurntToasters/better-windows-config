using System.Collections.Immutable;
using System.Globalization;
using System.Security.Principal;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Secpol.SecpolDialogControls;

namespace Bwc.Secpol;

/// <summary>A staged, typed editor for one AppLocker rule; no edit is sent before Apply.</summary>
internal sealed class AppLockerRulePropertiesSheet : SecpolRuleSheet
{
    private const int AddExceptionButtonId = 6;
    private const int RemoveExceptionButtonId = 7;
    private const int SelectAccountButtonId = 8;
    private const int MaximumExceptions = 128;

    /// <summary>The wait before a typed SID is looked up, because every digit of it can end a valid SID.</summary>
    private static readonly TimeSpan AccountLookupDelay = TimeSpan.FromMilliseconds(300);

    private readonly AppLockerCollectionKind _collection;
    private readonly Guid _ruleId;
    private readonly SecpolRuleText _name;
    private readonly SecpolRuleText _description;
    private readonly SecpolRuleText _sid;
    private readonly SecpolRuleChoice _action;
    private readonly SecpolRuleChoice _conditionKind;
    private readonly SecpolRuleText _path;
    private readonly SecpolRuleText _publisher;
    private readonly SecpolRuleText _product;
    private readonly SecpolRuleText _binary;
    private readonly SecpolRuleText _lowVersion;
    private readonly SecpolRuleText _highVersion;
    private readonly SecpolRuleChoice _hashAlgorithm;
    private readonly SecpolRuleText _hashData;
    private readonly SecpolRuleText _hashSource;
    private readonly SecpolRuleText _hashLength;
    private readonly TextBlock _account;
    private readonly TextBox _otherFiles;
    private readonly TextBox _exceptionsText;
    private readonly ListBox _exceptions;
    private readonly Button _selectAccount;
    private readonly Button _addException;
    private readonly Button _removeException;
    private AppLockerRulePolicyValue? _original;
    private List<AppLockerRuleCondition> _stagedExceptions = [];
    private string? _accountSid;

    public AppLockerRulePropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        AppLockerCollectionKind collection,
        SecurityPolicyEntryReadOutcome? outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated)
        : base(CreateDefinition(collection, outcome), "SecpolAppLocker", AppLockerStrings.Get, provider, snapshot, snapshotUpdated)
    {
        _collection = collection;
        var stored = outcome?.Entry?.Configured.Value as AppLockerRulePolicyValue;
        _ruleId = stored?.RuleId ?? Guid.NewGuid();
        EntryId = AppLockerPolicyProvider.GetRuleEntryId(collection, _ruleId);

        _name = Text("SecpolAppLockerRuleName");
        _description = Text("SecpolAppLockerRuleDescription");
        _sid = Text("SecpolAppLockerRuleSid");
        _action = new SecpolRuleChoice(
            RequireControl<ComboBox>("SecpolAppLockerRuleAction"),
            ("allow", AppLockerStrings.Get("RuleAllow")),
            ("deny", AppLockerStrings.Get("RuleDeny")));
        _conditionKind = new SecpolRuleChoice(RequireControl<ComboBox>("SecpolAppLockerRuleConditionKind"), ConditionKinds(collection));
        _path = Text("SecpolAppLockerRuleConditionValue");
        _publisher = Text("SecpolAppLockerRulePublisher");
        _product = Text("SecpolAppLockerRuleProduct");
        _binary = Text("SecpolAppLockerRuleBinary");
        _lowVersion = Text("SecpolAppLockerRuleLowVersion");
        _highVersion = Text("SecpolAppLockerRuleHighVersion");
        _hashAlgorithm = new SecpolRuleChoice(RequireControl<ComboBox>("SecpolAppLockerRuleHashAlgorithm"), HashAlgorithms);
        _hashData = Text("SecpolAppLockerRuleHashData");
        _hashSource = Text("SecpolAppLockerRuleHashSource");
        _hashLength = Text("SecpolAppLockerRuleHashLength");
        _account = RequireControl<TextBlock>("SecpolAppLockerRuleAccount");
        _otherFiles = RequireControl<TextBox>("SecpolAppLockerRuleOtherFiles");
        _exceptionsText = RequireControl<TextBox>("SecpolAppLockerRuleExceptionsText");
        _exceptions = RequireControl<ListBox>("SecpolAppLockerRuleExceptions");
        _selectAccount = RequireControl<Button>("SecpolAppLockerSelectAccount");
        _addException = RequireControl<Button>("SecpolAppLockerAddException");
        _removeException = RequireControl<Button>("SecpolAppLockerRemoveException");

        Fill(stored, keepEdits: false);
        bool canEdit = provider is AppLockerPolicyProvider && (outcome is null || stored is not null);
        Start(
            !canEdit ? SecpolRuleState.ReadOnly : stored is null ? SecpolRuleState.New : SecpolRuleState.Saved,
            _name, _description, _sid, _action, _conditionKind, _path, _publisher, _product, _binary, _lowVersion, _highVersion,
            _hashAlgorithm, _hashData, _hashSource, _hashLength);
        _conditionKind.Changed += UpdateConditionFields;
        _sid.Changed += ShowAccountName;
        _exceptions.SelectionChanged += (_, _) => UpdateCommandState();
        ShowAccountName();
    }

    private static (string Id, string Caption)[] HashAlgorithms => [("SHA1", "SHA1"), ("SHA256", "SHA256")];

    protected override string EntryId { get; }

    protected override bool HasEdits =>
        _name.IsChanged || _description.IsChanged || _sid.IsChanged || _action.IsChanged || ConditionChanged ||
        !_stagedExceptions.SequenceEqual(StoredExceptions);

    private IEnumerable<AppLockerRuleCondition> StoredExceptions => _original?.Exceptions ?? [];

    private AppLockerRuleCondition? StoredCondition => _original?.Conditions.FirstOrDefault();

    /// <summary>The condition is edited when its kind or a box of the shown kind is. Hidden boxes do not count.</summary>
    private bool ConditionChanged => _conditionKind.IsChanged || _conditionKind.Shown switch
    {
        "path" => _path.IsChanged,
        "publisher" => _publisher.IsChanged || _product.IsChanged || _binary.IsChanged || _lowVersion.IsChanged || _highVersion.IsChanged,
        "hash" => _hashAlgorithm.IsChanged || _hashData.IsChanged || _hashSource.IsChanged || _hashLength.IsChanged,
        _ => false,
    };

    protected override void OnCommand(int id, string automationId)
    {
        if (Busy)
        {
            return;
        }

        switch (id)
        {
            case SelectAccountButtonId when CanEdit:
                Run(SelectAccountAsync);
                break;
            case AddExceptionButtonId when CanEdit:
                Run(AddExceptionAsync);
                break;
            case RemoveExceptionButtonId when CanEdit:
                RemoveSelectedException();
                break;
            default:
                base.OnCommand(id, automationId);
                break;
        }
    }

    protected override SecpolRuleState LoadRule(SecurityPolicyFamilySnapshot snapshot, bool keepEdits)
    {
        SecurityPolicyEntryReadOutcome? outcome =
            snapshot.Entries.FirstOrDefault(entry => string.Equals(entry.EntryId, EntryId, StringComparison.Ordinal));
        if (outcome is null || outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured)
        {
            return SecpolRuleState.New;
        }

        if (outcome.Entry?.Configured.Value is not AppLockerRulePolicyValue rule)
        {
            return SecpolRuleState.ReadOnly;
        }

        Fill(rule, keepEdits);
        return SecpolRuleState.Saved;
    }

    private void Fill(AppLockerRulePolicyValue? rule, bool keepEdits)
    {
        // The condition is one value. A box that the user edited must stay in sight, so its kind stays with it.
        string? editedKind = keepEdits && ConditionChanged ? _conditionKind.Shown : null;
        AppLockerRuleCondition[] removed = keepEdits ? [.. StoredExceptions.Except(_stagedExceptions)] : [];
        AppLockerRuleCondition[] added = keepEdits ? [.. _stagedExceptions.Except(StoredExceptions)] : [];
        _original = rule;
        _stagedExceptions = [.. StoredExceptions.Where(exception => !removed.Contains(exception)), .. added.Except(StoredExceptions)];
        PopulateExceptions();

        _name.Load(rule?.Name, keepEdits);
        _description.Load(rule?.Description, keepEdits);
        _sid.Load(rule?.UserOrGroupSid, keepEdits);
        _action.Load(rule?.Action == AppLockerRuleAction.Deny ? "deny" : "allow", keepEdit: keepEdits);
        _path.Load((StoredCondition as AppLockerPathCondition)?.Path, keepEdits);
        var publisher = StoredCondition as AppLockerPublisherCondition;
        _publisher.Load(publisher?.PublisherName, keepEdits);
        _product.Load(publisher?.ProductName, keepEdits);
        _binary.Load(publisher?.BinaryName, keepEdits);
        _lowVersion.Load(publisher?.LowVersion, keepEdits);
        _highVersion.Load(publisher?.HighVersion, keepEdits);
        var hash = StoredCondition as AppLockerHashCondition;
        _hashAlgorithm.Load(hash?.Algorithm ?? string.Empty, keepEdit: keepEdits);
        _hashData.Load(hash?.Data, keepEdits);
        _hashSource.Load(hash?.SourceFileName, keepEdits);
        _hashLength.Load(hash?.SourceFileLength.ToString(CultureInfo.InvariantCulture), keepEdits);
        _otherFiles.Text = hash is { HashCount: > 1 }
            ? string.Join(Environment.NewLine, hash.AdditionalHashes.Select(file =>
                AppLockerStrings.Format("RuleOtherFileFormat", file.SourceFileName, file.SourceFileLength, file.Algorithm, file.Data)))
            : string.Empty;
        _conditionKind.Load(StoredCondition switch
        {
            AppLockerPublisherCondition => "publisher",
            AppLockerHashCondition => "hash",
            null when _collection == AppLockerCollectionKind.PackagedApp => "publisher",
            _ => "path",
        });
        if (editedKind is not null)
        {
            _conditionKind.Edit(editedKind);
        }

        UpdateConditionFields();
    }

    protected override async Task<ImmutableArray<SecurityPolicyEntryChange>?> BuildChangesAsync()
    {
        if (BuildRule() is not { } rule)
        {
            SetStatus("RuleStatusInvalid");
            return null;
        }

        SecurityPolicyEntryChange change = new SecurityPolicySetValueChange(EntryId, rule);
        if (State == SecpolRuleState.Saved)
        {
            return [change];
        }

        switch (AppLockerPolicyProvider.WouldBeFirstRule(Snapshot, _collection))
        {
            case null:
                SetStatus("RuleStatusPolicyUnreadable");
                return null;
            case false:
                return [change];
        }

        var question = new ClassicMessageBox(
            AppLockerStrings.Get("AppLocker"),
            AppLockerStrings.Get("FirstRuleQuestion"),
            ClassicMessageIcon.Warning,
            ClassicMessageButtons.YesNoCancel,
            textAutomationId: "SecpolAppLockerFirstRuleText");
        _ = await question.ShowAsync(DialogWindowHandle);
        switch (question.Result)
        {
            case ClassicMessageResult.No:
                return [change];
            case ClassicMessageResult.Yes:
                // The rule can be a default rule itself, when someone removed it while the sheet was open.
                return
                [
                    .. AppLockerPolicyProvider.GetDefaultRules(_collection)
                        .Where(other => other.RuleId != rule.RuleId)
                        .Select(other => new SecurityPolicySetValueChange(AppLockerPolicyProvider.GetRuleEntryId(_collection, other.RuleId), other)),
                    change,
                ];
            default:
                SetStatus("RuleStatusStaged");
                return null;
        }
    }

    /// <summary>The rule as the sheet shows it, with the stored value of everything that was not edited, or null.</summary>
    private AppLockerRulePolicyValue? BuildRule() =>
        string.IsNullOrWhiteSpace(_name.Text) || ReadSid() is not { } sid || ReadCondition() is not { } condition ||
        _stagedExceptions.Count > MaximumExceptions
            ? null
            : new AppLockerRulePolicyValue(
                _ruleId,
                _collection,
                _name.Text,
                _description.Text,
                sid,
                _action.Shown == "deny" ? AppLockerRuleAction.Deny : AppLockerRuleAction.Allow,
                [condition],
                _stagedExceptions);

    private string? ReadSid()
    {
        if (_original is not null && !_sid.IsChanged)
        {
            return _original.UserOrGroupSid;
        }

        try
        {
            return new SecurityIdentifier(_sid.Text.Trim()).Value;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private AppLockerRuleCondition? ReadCondition()
    {
        if (StoredCondition is { } stored && !ConditionChanged)
        {
            return stored;
        }

        AppLockerRuleCondition? condition = BuildCondition(new ConditionFields(
            _conditionKind.Shown, _path.Text, _publisher.Text, _product.Text, _binary.Text, _lowVersion.Text, _highVersion.Text,
            _hashAlgorithm.Shown, _hashData.Text, _hashSource.Text, _hashLength.Text));

        // An edit of the first file must not lose the other files.
        return condition is AppLockerHashCondition hash && StoredCondition is AppLockerHashCondition { HashCount: > 1 } storedHash
            ? hash with { AdditionalHashes = storedHash.AdditionalHashes }
            : condition;
    }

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

    private static AppLockerRuleCondition? BuildCondition(ConditionFields fields) => fields.Kind switch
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
            long.TryParse(fields.HashLength, NumberStyles.None, CultureInfo.InvariantCulture, out long length) =>
            new AppLockerHashCondition(fields.HashAlgorithm, fields.HashData, fields.HashSource, length),
        _ => null,
    };

    private Task<bool> SelectAccountAsync()
    {
        nint owner = OwnerWindowHandle != 0 && !IsClosedOrClosing && IsOwnerWindowOpen ? DialogWindowHandle : 0;
        var picked = new List<SecurityPolicyPrincipal>();
        if (SecpolAccountPicker.PickAndAdd(owner, serviceAccounts: true, picked, out string status) is null)
        {
            SetStatusText(status);
            return Task.FromResult(false);
        }

        if (picked is not [var account])
        {
            SetStatus("RuleStatusOneAccount");
            return Task.FromResult(false);
        }

        _sid.Edit(account.Sid);
        if (_sid.IsChanged)
        {
            OnEdited();
        }

        return Task.FromResult(true);
    }

    private void ShowAccountName()
    {
        string? sid = ReadSid();
        if (sid != _accountSid)
        {
            _accountSid = sid;
            SetStaticText(_account, string.Empty);
            if (sid is not null)
            {
                ShowAccountNameAsync(sid).Forget("AppLocker account name");
            }
        }
    }

    private async Task ShowAccountNameAsync(string sid)
    {
        await Task.Delay(AccountLookupDelay);
        string? name = sid == _accountSid ? await Task.Run(() => FindAccountName(sid)) : null;

        // Another SID can stand in the box by now, and the name must not stand beside it.
        if (name is not null && sid == _accountSid && !IsClosedOrClosing)
        {
            SetStaticText(_account, name);
        }
    }

    private static string? FindAccountName(string sid)
    {
        try
        {
            return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Adds an exception from its own prompt. The primary condition fields are not read or changed, so Apply writes
    /// the rule's condition as it was and the staged exception beside it.
    /// </summary>
    private async Task<bool> AddExceptionAsync()
    {
        var prompt = new ExceptionConditionDialog(_collection);
        if (!await prompt.ShowAsync(DialogWindowHandle) || prompt.Condition is not { } exception)
        {
            return false;
        }

        if (Equals(exception, StoredCondition) || _stagedExceptions.Contains(exception))
        {
            SetStatus("RuleStatusDuplicateException");
            return false;
        }

        _stagedExceptions.Add(exception);
        PopulateExceptions();
        OnEdited("RuleStatusExceptionStaged");
        return true;
    }

    private void RemoveSelectedException()
    {
        int selectedIndex = _exceptions.SelectedIndex;
        if (selectedIndex < 0 || selectedIndex >= _stagedExceptions.Count)
        {
            return;
        }

        _stagedExceptions.RemoveAt(selectedIndex);
        PopulateExceptions();
        OnEdited("RuleStatusExceptionStaged");
    }

    private void PopulateExceptions()
    {
        _exceptionsText.Text = _stagedExceptions.Count == 0
            ? AppLockerStrings.Get("RuleNoExceptions")
            : string.Join(Environment.NewLine, _stagedExceptions.Select(SecpolValueFormatter.AppLockerCondition));
        _exceptions.Items.Clear();
        foreach (AppLockerRuleCondition exception in _stagedExceptions)
        {
            _exceptions.Items.Add(new ListBoxItem { Content = SecpolValueFormatter.AppLockerCondition(exception) });
        }
    }

    private void UpdateConditionFields()
    {
        string kind = _conditionKind.Shown;
        SetVisible(["SecpolAppLockerRulePathLabel", "SecpolAppLockerRuleConditionValue"], kind == "path");
        SetVisible([
            "SecpolAppLockerRulePublisherLabel", "SecpolAppLockerRulePublisher",
            "SecpolAppLockerRuleProductLabel", "SecpolAppLockerRuleProduct",
            "SecpolAppLockerRuleBinaryLabel", "SecpolAppLockerRuleBinary",
            "SecpolAppLockerRuleLowVersionLabel", "SecpolAppLockerRuleLowVersion",
            "SecpolAppLockerRuleHighVersionLabel", "SecpolAppLockerRuleHighVersion",
        ], kind == "publisher");
        SetVisible([
            "SecpolAppLockerRuleHashAlgorithmLabel", "SecpolAppLockerRuleHashAlgorithm",
            "SecpolAppLockerRuleHashDataLabel", "SecpolAppLockerRuleHashData",
            "SecpolAppLockerRuleHashSourceLabel", "SecpolAppLockerRuleHashSource",
            "SecpolAppLockerRuleHashLengthLabel", "SecpolAppLockerRuleHashLength",
        ], kind == "hash");
        SetVisible(["SecpolAppLockerRuleOtherFilesLabel", "SecpolAppLockerRuleOtherFiles"],
            kind == "hash" && StoredCondition is AppLockerHashCondition { HashCount: > 1 });
    }

    protected override void UpdateCommandState()
    {
        base.UpdateCommandState();
        _conditionKind.Box.IsEnabled &= _collection != AppLockerCollectionKind.PackagedApp;
        _selectAccount.IsEnabled = CanEdit && !Busy;
        _addException.IsEnabled = CanEdit && !Busy;
        _removeException.IsEnabled = CanEdit && !Busy && _exceptions.SelectedIndex >= 0;
    }

    private SecpolRuleText Text(string automationId) => new(RequireControl<TextBox>(automationId));

    private static (string Id, string Caption)[] ConditionKinds(AppLockerCollectionKind collection) =>
        collection == AppLockerCollectionKind.PackagedApp
            ? [("publisher", AppLockerStrings.Get("ConditionPublisher"))]
            : [
                ("path", AppLockerStrings.Get("ConditionPath")),
                ("publisher", AppLockerStrings.Get("ConditionPublisher")),
                ("hash", AppLockerStrings.Get("ConditionHash")),
            ];

    /// <summary>
    /// The prompt for one exception condition. It has its own fields, so the rule's primary condition is not touched.
    /// Its kinds and validation are those of the rule's condition. OK stages the condition on the rule sheet.
    /// </summary>
    private sealed class ExceptionConditionDialog : ClassicDialog
    {
        private readonly SecpolRuleChoice _kind;
        private readonly TextBox _path;
        private readonly TextBox _publisher;
        private readonly TextBox _product;
        private readonly TextBox _binary;
        private readonly TextBox _lowVersion;
        private readonly TextBox _highVersion;
        private readonly SecpolRuleChoice _hashAlgorithm;
        private readonly TextBox _hashData;
        private readonly TextBox _hashSource;
        private readonly TextBox _hashLength;

        public ExceptionConditionDialog(AppLockerCollectionKind collection)
            : base(CreateExceptionDefinition(collection))
        {
            (string Id, string Caption)[] kinds = ConditionKinds(collection);
            _kind = new SecpolRuleChoice(RequireControl<ComboBox>("SecpolAppLockerExceptionKind"), kinds);
            _path = RequireControl<TextBox>("SecpolAppLockerExceptionPath");
            _publisher = RequireControl<TextBox>("SecpolAppLockerExceptionPublisher");
            _product = RequireControl<TextBox>("SecpolAppLockerExceptionProduct");
            _binary = RequireControl<TextBox>("SecpolAppLockerExceptionBinary");
            _lowVersion = RequireControl<TextBox>("SecpolAppLockerExceptionLowVersion");
            _highVersion = RequireControl<TextBox>("SecpolAppLockerExceptionHighVersion");
            _hashAlgorithm = new SecpolRuleChoice(RequireControl<ComboBox>("SecpolAppLockerExceptionHashAlgorithm"), HashAlgorithms);
            _hashData = RequireControl<TextBox>("SecpolAppLockerExceptionHashData");
            _hashSource = RequireControl<TextBox>("SecpolAppLockerExceptionHashSource");
            _hashLength = RequireControl<TextBox>("SecpolAppLockerExceptionHashLength");

            _kind.Load(kinds[0].Id);
            _kind.Changed += UpdateFieldVisibility;
            UpdateFieldVisibility();
        }

        /// <summary>The exception condition after OK succeeded.</summary>
        public AppLockerRuleCondition? Condition { get; private set; }

        protected override bool TryAccept()
        {
            Condition = BuildCondition(ReadFields());
            if (Condition is not null)
            {
                return true;
            }

            ShowErrorAsync().Forget("exception condition error");
            return false;
        }

        private ConditionFields ReadFields() => new(
            _kind.Shown, _path.Text, _publisher.Text, _product.Text, _binary.Text,
            _lowVersion.Text, _highVersion.Text, _hashAlgorithm.Shown, _hashData.Text, _hashSource.Text,
            _hashLength.Text);

        private async Task ShowErrorAsync()
        {
            // The error is owned by this prompt, so the prompt stays disabled until the error closes.
            ModalDialogWindow error = ErrorDialog.ForMessage(Title, AppLockerStrings.Get("RuleStatusInvalidException"));
            _ = await error.ShowAsync(DialogWindowHandle);
            _ = _kind.Box.Focus(FocusState.Programmatic);
        }

        private void UpdateFieldVisibility()
        {
            string kind = _kind.Shown;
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
        Button(SelectAccountButtonId, "SecpolAppLockerSelectAccount", AppLockerStrings.Get("SelectAccount"), 297, 73, 56, disabled: !editable),
        Label(7139, "SecpolAppLockerRuleAccount", string.Empty, 359, 75, 203, 10),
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
        Label(7137, "SecpolAppLockerRuleOtherFilesLabel", AppLockerStrings.Get("RuleOtherFilesLabel"), 7, 211, 90, 10),
        Edit(7138, "SecpolAppLockerRuleOtherFiles", AppLockerStrings.Get("RuleOtherFilesLabel"), 102, 208, 460, 22, readOnly: true, multiline: true),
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
}
