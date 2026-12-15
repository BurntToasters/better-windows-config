using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A staged EFS recovery-agent editor backed by the Local GPO Public Key provider.</summary>
internal sealed class SecpolPublicKeyRecoveryPropertiesSheet : ClassicPropertySheet
{
    private const int PageIndex = 0;
    private const int AddButtonId = 6501;
    private const int RemoveButtonId = 6502;
    private const int UndoButtonId = 6503;
    private const int RemoveOverrideButtonId = 6504;

    private readonly ISecurityPolicyProvider _provider;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly bool _allowEditing;
    private readonly TextBox _configured;
    private readonly TextBox _effective;
    private readonly ListBox _agents;
    private readonly TextBlock _status;
    private readonly Button _add;
    private readonly Button _remove;
    private readonly Button _undo;
    private readonly Button _removeOverride;
    private SecurityPolicyFamilySnapshot _snapshot;
    private SecurityPolicyEntryReadOutcome _outcome;
    private List<SecurityPolicyCertificateReference> _originalAgents = [];
    private List<SecurityPolicyCertificateReference> _stagedAgents = [];
    private bool _originalOverridePresent;
    private bool _removeOverrideStaged;
    private bool _loading;

    internal SecpolPublicKeyRecoveryPropertiesSheet(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        SecurityPolicyEntryReadOutcome outcome,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated,
        bool allowEditing)
        : base(CreateDefinition(outcome, allowEditing))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _outcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _allowEditing = allowEditing && outcome.EntryId == PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId &&
            outcome.Status == SecurityPolicyEntryReadStatus.Read && outcome.Entry is not null;

        _configured = RequireControl<TextBox>("SecpolPublicKeyConfiguredValue");
        _effective = RequireControl<TextBox>("SecpolPublicKeyEffectiveValue");
        _agents = RequireControl<ListBox>("SecpolPublicKeyRecoveryAgents");
        _status = RequireControl<TextBlock>("SecpolPublicKeyRecoveryStatus");
        _add = RequireControl<Button>("SecpolPublicKeyAddRecoveryAgent");
        _remove = RequireControl<Button>("SecpolPublicKeyRemoveRecoveryAgent");
        _undo = RequireControl<Button>("SecpolPublicKeyUndoRecoveryAgents");
        _removeOverride = RequireControl<Button>("SecpolPublicKeyRemoveRecoveryOverride");

        _add.Click += OnAddClicked;
        _remove.Click += OnRemoveClicked;
        _undo.Click += OnUndoClicked;
        _removeOverride.Click += OnRemoveOverrideClicked;
        _agents.SelectionChanged += (_, _) => UpdateCommandState();
        LoadOutcome(snapshot, outcome);
    }

    protected override void OnApplyCompleted()
    {
        // The sheet re-enables its controls before this callback, so a state set during the apply is refreshed here.
        UpdateCommandState();
    }

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (pageIndex != PageIndex || !_allowEditing)
        {
            SetStatus(PublicKeyStrings.Get("RecoveryAgentReadOnly"));
            return false;
        }

        SecurityPolicyEntryChange change = _removeOverrideStaged
            ? new SecurityPolicyRemoveValueChange(_outcome.EntryId)
            : new SecurityPolicySetValueChange(
                _outcome.EntryId,
                new SecurityPolicyCertificateReferenceListValue(_stagedAgents.ToImmutableArray()));
        var changes = new SecurityPolicyChangeSet(
            SecurityPolicyFamily.PublicKey,
            SecurityPolicyTarget.LocalMachine,
            _snapshot.Revision,
            ImmutableArray.Create(change));
        using var cancellation = new CancellationTokenSource();
        SecurityPolicyApplyResult result;
        try
        {
            result = await _provider.ApplyAsync(changes, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            SetStatus(PublicKeyStrings.Get("RecoveryAgentApplyCancelled"));
            return false;
        }
        catch (SecurityPolicyException error)
        {
            SetStatus(SecpolStrings.Format("FirewallRuleApplyFailedStatusFormat", error.NativeErrorCode?.Code ?? error.Operation));
            return false;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"EFS recovery-agent apply failed ({error.GetType().Name}).");
            SetStatus(PublicKeyStrings.Get("RecoveryAgentApplyFailed"));
            return false;
        }

        if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
        {
            SecurityPolicyFamilySnapshot? latest = GetRefreshed(result) ?? await TryReadLatestAsync(cancellation.Token);
            if (latest is not null)
            {
                _snapshot = latest;
                _snapshotUpdated(latest);
                LoadOutcome(latest, FindOutcome(latest));
            }

            SetPageDirty(PageIndex, false);
            SetStatus(PublicKeyStrings.Get("RecoveryAgentStale"));
            return false;
        }

        if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp))
        {
            SecurityPolicyFamilySnapshot? latest = GetRefreshed(result);
            if (latest is not null)
            {
                _snapshot = latest;
                _snapshotUpdated(latest);
                LoadOutcome(latest, FindOutcome(latest));
            }

            SetPageDirty(PageIndex, !result.Wrote);
            SetStatus(result.Status == SecurityPolicyApplyStatus.AccessDenied
                ? PublicKeyStrings.Get("RecoveryAgentAccessDenied")
                : result.Wrote
                    ? PublicKeyStrings.Get("RecoveryAgentPartial")
                    : PublicKeyStrings.Get("RecoveryAgentApplyFailed"));
            return false;
        }

        SecurityPolicyFamilySnapshot? refreshed = GetRefreshed(result) ?? await TryReadLatestAsync(cancellation.Token);
        if (refreshed is null)
        {
            SetStatus(PublicKeyStrings.Get("RecoveryAgentReadbackFailed"));
            return false;
        }

        _snapshot = refreshed;
        _snapshotUpdated(refreshed);
        LoadOutcome(refreshed, FindOutcome(refreshed));
        SetPageDirty(PageIndex, false);
        SetStatus(PublicKeyStrings.Get("RecoveryAgentApplied"));
        return true;
    }

    private async void OnAddClicked(object sender, RoutedEventArgs args)
    {
        if (!_allowEditing) return;
        ImmutableArray<SecurityPolicyCertificateReference> references;
        try
        {
            references = await PublicKeyRecoveryAgentWizard.RunAsync(DialogWindowHandle);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"EFS recovery-agent wizard failed ({error.GetType().Name}).");
            SetStatus(PublicKeyStrings.Get("RecoveryAgentWizardUnavailable"));
            return;
        }

        if (references.IsDefaultOrEmpty)
        {
            SetStatus(PublicKeyStrings.Get("RecoveryAgentWizardCancelled"));
            return;
        }

        int added = 0;
        foreach (SecurityPolicyCertificateReference reference in references)
        {
            if (_stagedAgents.Any(item => string.Equals(item.CertificateId, reference.CertificateId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            _stagedAgents.Add(reference);
            added++;
        }

        if (added == 0)
        {
            SetStatus(PublicKeyStrings.Get("RecoveryAgentAlreadyPresent"));
            return;
        }

        _removeOverrideStaged = false;
        PopulateAgents();
        MarkDirtyIfChanged();
        SetStatus(PublicKeyStrings.Get("RecoveryAgentSelected"));
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs args)
    {
        if (!_allowEditing || _agents.SelectedItems.Count == 0) return;
        var selected = _agents.SelectedItems.Cast<ListBoxItem>()
            .Select(item => item.Tag as SecurityPolicyCertificateReference)
            .Where(item => item is not null)
            .Cast<SecurityPolicyCertificateReference>()
            .ToHashSet(CertificateIdentityComparer.Instance);
        _stagedAgents.RemoveAll(selected.Contains);
        _removeOverrideStaged = _stagedAgents.Count == 0 && _originalOverridePresent;
        PopulateAgents();
        MarkDirtyIfChanged();
        SetStatus(_stagedAgents.Count == 0
            ? PublicKeyStrings.Get("RecoveryAgentRemoveLast")
            : PublicKeyStrings.Get("RecoveryAgentRemoved"));
    }

    private void OnUndoClicked(object sender, RoutedEventArgs args)
    {
        _stagedAgents = [.. _originalAgents];
        _removeOverrideStaged = false;
        PopulateAgents();
        SetPageDirty(PageIndex, false);
        SetStatus(PublicKeyStrings.Get("RecoveryAgentUndo"));
    }

    private void OnRemoveOverrideClicked(object sender, RoutedEventArgs args)
    {
        if (!_allowEditing || !_originalOverridePresent || _removeOverrideStaged) return;
        _removeOverrideStaged = true;
        _stagedAgents.Clear();
        PopulateAgents();
        SetPageDirty(PageIndex, true);
        SetStatus(PublicKeyStrings.Get("RecoveryAgentOverrideRemovalStaged"));
    }

    private void LoadOutcome(SecurityPolicyFamilySnapshot snapshot, SecurityPolicyEntryReadOutcome outcome)
    {
        _snapshot = snapshot;
        _outcome = outcome;
        _loading = true;
        try
        {
            SecurityPolicyConfiguredValue configured = outcome.Entry?.Configured ?? SecurityPolicyConfiguredValue.Unknown;
            _configured.Text = SecpolValueFormatter.Configured(configured, SecurityPolicyFamily.PublicKey, outcome.EntryId);
            _effective.Text = outcome.Entry is null
                ? SecpolValueFormatter.EntryStatus(outcome.Status)
                : SecpolValueFormatter.Effective(outcome.Entry.Effective, SecurityPolicyFamily.PublicKey, outcome.EntryId);
            _originalAgents = configured.Value is SecurityPolicyCertificateReferenceListValue list
                ? list.Certificates.ToList()
                : [];
            _stagedAgents = [.. _originalAgents];
            _originalOverridePresent = configured.Status == SecurityPolicyConfiguredValueStatus.Configured;
            _removeOverrideStaged = false;
            PopulateAgents();
            SetPageDirty(PageIndex, false);
            SetStatus(!_allowEditing ? PublicKeyStrings.Get("RecoveryAgentReadOnly") : string.Empty);
        }
        finally
        {
            _loading = false;
        }

        UpdateCommandState();
    }

    private void PopulateAgents()
    {
        _loading = true;
        try
        {
            _agents.Items.Clear();
            foreach (SecurityPolicyCertificateReference agent in _stagedAgents)
            {
                string subject = string.IsNullOrWhiteSpace(agent.DisplayName) ? agent.CertificateId : agent.DisplayName;
                string label = $"{subject}  ({agent.CertificateId})";
                var item = new ListBoxItem { Content = label, Tag = agent };
                AutomationProperties.SetAutomationId(item, "SecpolPublicKeyRecoveryAgent_" + agent.CertificateId);
                AutomationProperties.SetName(item, label);
                _agents.Items.Add(item);
            }
        }
        finally
        {
            _loading = false;
        }

        UpdateCommandState();
    }

    private void MarkDirtyIfChanged()
    {
        bool dirty = _removeOverrideStaged || _originalAgents.Count != _stagedAgents.Count ||
            !_originalAgents.Zip(_stagedAgents).All(pair =>
                string.Equals(pair.First.CertificateId, pair.Second.CertificateId, StringComparison.OrdinalIgnoreCase) &&
                pair.First.EncodedCertificate.AsSpan().SequenceEqual(pair.Second.EncodedCertificate.AsSpan()));
        SetPageDirty(PageIndex, dirty);
    }

    private void UpdateCommandState()
    {
        if (_loading) return;
        _add.IsEnabled = _allowEditing;
        _remove.IsEnabled = _allowEditing && _agents.SelectedItems.Count > 0;
        _undo.IsEnabled = _allowEditing && IsPageDirty(PageIndex);
        _removeOverride.IsEnabled = _allowEditing && _originalOverridePresent && !_removeOverrideStaged;
    }

    private void SetStatus(string text) => SetStaticText(_status, text);

    private async Task<SecurityPolicyFamilySnapshot?> TryReadLatestAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey, SecurityPolicyTarget.LocalMachine),
                cancellationToken);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"EFS recovery-agent readback failed ({error.GetType().Name}).");
            return null;
        }
    }

    private SecurityPolicyEntryReadOutcome FindOutcome(SecurityPolicyFamilySnapshot snapshot) =>
        snapshot.Entries.FirstOrDefault(entry => entry.EntryId == PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId)
        ?? throw new InvalidDataException("The refreshed Public Key snapshot omitted the EFS row.");

    private static SecurityPolicyFamilySnapshot? GetRefreshed(SecurityPolicyApplyResult result) =>
        result.RefreshedSnapshots.IsDefaultOrEmpty ? null : result.RefreshedSnapshots[^1];

    internal static SecurityPolicyCertificateReference ToReference(X509Certificate2 certificate)
    {
        using RSA? rsa = certificate.GetRSAPublicKey();
        using ECDsa? ecdsa = certificate.GetECDsaPublicKey();
        X509EnhancedKeyUsageExtension[] ekuExtensions = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        if ((rsa is null && ecdsa is null) || ekuExtensions.Length != 1 || !ekuExtensions[0].EnhancedKeyUsages.Cast<Oid>()
            .Any(oid => string.Equals(oid.Value, "1.3.6.1.4.1.311.10.3.4.1", StringComparison.Ordinal)))
        {
            throw new InvalidDataException("The selected certificate does not have the File Recovery EKU and a supported public key.");
        }

        return new SecurityPolicyCertificateReference(
            "EFS",
            certificate.GetCertHashString(HashAlgorithmName.SHA1),
            ImmutableArray.CreateRange(certificate.RawData),
            certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false));
    }

    private static ClassicPropertySheetDefinition CreateDefinition(SecurityPolicyEntryReadOutcome outcome, bool editable)
    {
        ClassicDialogDefinition frame = new(
            PublicKeyStrings.Get("RecoveryAgentsCaption"),
            "BWC Public Key Policies recovery-agent properties sheet",
            430,
            342,
            [
                Button(1, "SecpolPublicKeyOk", PublicKeyStrings.Get("RecoveryAgentOk"), 260, 315, 52, isDefault: true),
                Button(2, "SecpolPublicKeyCancel", PublicKeyStrings.Get("RecoveryAgentCancel"), 316, 315, 52),
                Button(ClassicPropertySheet.ApplyButtonId, "SecpolPublicKeyApply", PublicKeyStrings.Get("RecoveryAgentApply"), 372, 315, 52, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };

        bool canEdit = editable && outcome.Status == SecurityPolicyEntryReadStatus.Read && outcome.Entry is not null;
        var controls = new List<ClassicControlDefinition>
        {
            Label(6501, "SecpolPublicKeyConfiguredLabel", PublicKeyStrings.Get("RecoveryAgentsConfigured"), 7, 8, 138, 10),
            Edit(6502, "SecpolPublicKeyConfiguredValue", PublicKeyStrings.Get("RecoveryAgentsConfigured"), 148, 6, 270, 16),
            Label(6503, "SecpolPublicKeyEffectiveLabel", PublicKeyStrings.Get("RecoveryAgentsEffective"), 7, 28, 138, 10),
            Edit(6504, "SecpolPublicKeyEffectiveValue", PublicKeyStrings.Get("RecoveryAgentsEffective"), 148, 26, 270, 16),
            Label(6505, "SecpolPublicKeyRecoveryAgentsLabel", PublicKeyStrings.Get("RecoveryAgentsConfigured"), 7, 48, 260, 10),
            new(ClassicControlKind.ListBox, 6506, "SecpolPublicKeyRecoveryAgents", PublicKeyStrings.Get("RecoveryAgentsConfigured"), 7, 62, 300, 155)
            {
                MultiSelect = true,
                TabStop = true,
            },
            Button(AddButtonId, "SecpolPublicKeyAddRecoveryAgent", PublicKeyStrings.Get("RecoveryAgentAdd"), 314, 62, 104, disabled: !canEdit),
            Button(RemoveButtonId, "SecpolPublicKeyRemoveRecoveryAgent", PublicKeyStrings.Get("RecoveryAgentRemove"), 314, 82, 104, disabled: true),
            Button(UndoButtonId, "SecpolPublicKeyUndoRecoveryAgents", PublicKeyStrings.Get("RecoveryAgentUndoLabel"), 314, 102, 104, disabled: true),
            Button(RemoveOverrideButtonId, "SecpolPublicKeyRemoveRecoveryOverride", PublicKeyStrings.Get("RecoveryAgentRemoveOverride"), 314, 122, 104, disabled: true),
            Label(6507, "SecpolPublicKeyRecoveryStatus", SecpolValueFormatter.EntryStatus(outcome.Status), 7, 226, 411, 42, wrap: true),
        };
        var page = new ClassicDialogDefinition(string.Empty, "BWC EFS recovery-agent editor page", 426, 278, controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
        return new ClassicPropertySheetDefinition(frame,
            [new ClassicPropertySheetPageDefinition(PublicKeyStrings.Get("PropertiesTab"), page, 7, 24)]);
    }

    private static ClassicControlDefinition Button(
        int id, string automationId, string text, int x, int y, int width,
        bool isDefault = false, bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14)
        {
            IsDefault = isDefault,
            Disabled = disabled,
            TabStop = true,
        };

    private static ClassicControlDefinition Label(
        int id, string automationId, string text, int x, int y, int width, int height, bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private static ClassicControlDefinition Edit(
        int id, string automationId, string name, int x, int y, int width, int height) =>
        new(ClassicControlKind.Edit, id, automationId, name, x, y, width, height)
        {
            ReadOnly = true,
            TabStop = false,
        };

    private sealed class CertificateIdentityComparer : IEqualityComparer<SecurityPolicyCertificateReference>
    {
        public static CertificateIdentityComparer Instance { get; } = new();
        public bool Equals(SecurityPolicyCertificateReference? left, SecurityPolicyCertificateReference? right) =>
            left is not null && right is not null && string.Equals(left.CertificateId, right.CertificateId, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode(SecurityPolicyCertificateReference item) => StringComparer.OrdinalIgnoreCase.GetHashCode(item.CertificateId);
    }
}

/// <summary>The Local GPO Add Recovery Agent Wizard for public-only .cer files.</summary>
internal sealed class PublicKeyRecoveryAgentWizard : ClassicDialog
{
    private const int BackButtonId = 6501;
    private const int NextButtonId = 6502;
    private const int BrowseDirectoryButtonId = 1003;
    private const int BrowseFoldersButtonId = 1004;
    private const int MaximumCertificateFileBytes = 1_048_576;

    private readonly TextBlock _welcomeHeading;
    private readonly TextBlock _welcomeCopy;
    private readonly TextBlock _welcomeScope;
    private readonly TextBlock _welcomeNext;
    private readonly TextBlock _selectCopy;
    private readonly TextBlock _selectHeading;
    private readonly ListBox _selectAgents;
    private readonly Button _browseDirectory;
    private readonly Button _browseFolders;
    private readonly TextBlock _directoryUnavailable;
    private readonly TextBlock _status;
    private readonly TextBlock _completionHeading;
    private readonly TextBlock _completionSuccess;
    private readonly TextBlock _completionAgentsLabel;
    private readonly ListBox _completionAgents;
    private readonly TextBlock _completionClose;
    private readonly Button _back;
    private readonly Button _next;
    private readonly Button _finish;
    private readonly Button _cancel;
    private readonly List<SecurityPolicyCertificateReference> _references = [];
    private WizardPage _page;

    private PublicKeyRecoveryAgentWizard()
        : base(CreateDefinition())
    {
        _welcomeHeading = RequireControl<TextBlock>("SecpolPublicKeyWizardWelcome");
        _welcomeCopy = RequireControl<TextBlock>("SecpolPublicKeyWizardWelcomeCopy");
        _welcomeScope = RequireControl<TextBlock>("SecpolPublicKeyWizardWelcomeScope");
        _welcomeNext = RequireControl<TextBlock>("SecpolPublicKeyWizardWelcomeNext");
        _selectCopy = RequireControl<TextBlock>("SecpolPublicKeyWizardSelectCopy");
        _selectHeading = RequireControl<TextBlock>("SecpolPublicKeyWizardSelectHeading");
        _selectAgents = RequireControl<ListBox>("SecpolPublicKeyWizardAgents");
        _browseDirectory = RequireControl<Button>("SecpolPublicKeyWizardBrowseDirectory");
        _browseFolders = RequireControl<Button>("SecpolPublicKeyWizardBrowseFolders");
        _directoryUnavailable = RequireControl<TextBlock>("SecpolPublicKeyWizardDirectoryUnavailable");
        _status = RequireControl<TextBlock>("SecpolPublicKeyWizardStatus");
        _completionHeading = RequireControl<TextBlock>("SecpolPublicKeyWizardCompletion");
        _completionSuccess = RequireControl<TextBlock>("SecpolPublicKeyWizardCompletionSuccess");
        _completionAgentsLabel = RequireControl<TextBlock>("SecpolPublicKeyWizardCompletionAgentsLabel");
        _completionAgents = RequireControl<ListBox>("SecpolPublicKeyWizardCompletionAgents");
        _completionClose = RequireControl<TextBlock>("SecpolPublicKeyWizardCompletionClose");
        _back = RequireControl<Button>("SecpolPublicKeyWizardBack");
        _next = RequireControl<Button>("SecpolPublicKeyWizardNext");
        _finish = RequireControl<Button>("SecpolPublicKeyWizardFinish");
        _cancel = RequireControl<Button>("SecpolPublicKeyWizardCancel");
        SetStaticText(_directoryUnavailable, DirectoryUnavailableText());
        ShowPage(WizardPage.Welcome);
    }

    internal ImmutableArray<SecurityPolicyCertificateReference> SelectedReferences { get; private set; } =
        ImmutableArray<SecurityPolicyCertificateReference>.Empty;

    internal static async Task<ImmutableArray<SecurityPolicyCertificateReference>> RunAsync(nint ownerHwnd)
    {
        string phase = "construction";
        try
        {
            var wizard = new PublicKeyRecoveryAgentWizard();
            phase = "show";
            bool accepted = await wizard.ShowAsync(ownerHwnd);
            return accepted ? wizard.SelectedReferences : ImmutableArray<SecurityPolicyCertificateReference>.Empty;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            string diagnostic = error is InvalidOperationException && error.Message.StartsWith("The mnemonic '", StringComparison.Ordinal)
                ? error.Message
                : error.GetType().Name;
            Log.Warn($"The EFS recovery-agent wizard failed during {phase} ({diagnostic}).");
            throw;
        }
    }

    protected override void OnCommand(int id, string automationId)
    {
        switch (id)
        {
            case 1 when _page == WizardPage.Completion && _references.Count > 0:
                SelectedReferences = _references.ToImmutableArray();
                Accept();
                return;
            case 1:
                return;
            case 2:
                SelectedReferences = ImmutableArray<SecurityPolicyCertificateReference>.Empty;
                Cancel();
                return;
            case BackButtonId:
                ShowPage(_page switch
                {
                    WizardPage.Select => WizardPage.Welcome,
                    WizardPage.Completion => WizardPage.Select,
                    _ => WizardPage.Welcome,
                });
                return;
            case NextButtonId when _page == WizardPage.Welcome:
                ShowPage(WizardPage.Select);
                return;
            case NextButtonId when _page == WizardPage.Select && _references.Count > 0:
                PopulateCompletionAgents();
                ShowPage(WizardPage.Completion);
                return;
            case NextButtonId:
                SetWizardStatus(PublicKeyStrings.Get("RecoveryAgentWizardSelectAtLeastOne"));
                return;
            case BrowseFoldersButtonId when _page == WizardPage.Select:
                BrowseCertificateFile();
                return;
            case BrowseDirectoryButtonId:
                SetWizardStatus(DirectoryUnavailableText());
                return;
            default:
                base.OnCommand(id, automationId);
                return;
        }
    }

    private void BrowseCertificateFile()
    {
        string? path;
        try
        {
            path = CommonFileDialogs.ShowOpen(
                DialogWindowHandle,
                PublicKeyStrings.Get("RecoveryAgentWizardCaption"),
                [(PublicKeyStrings.Get("RecoveryAgentWizardCerFilter"), "*.cer")]);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn($"The EFS recovery-agent Open dialog failed ({error.GetType().Name}).");
            SetWizardStatus(PublicKeyStrings.Get("RecoveryAgentWizardOpenFailed"));
            return;
        }

        if (path is null)
        {
            SetWizardStatus(PublicKeyStrings.Get("RecoveryAgentWizardSelectionCancelled"));
            return;
        }

        try
        {
            SecurityPolicyCertificateReference reference = LoadCertificateReference(path);
            if (_references.Any(item => string.Equals(item.CertificateId, reference.CertificateId, StringComparison.OrdinalIgnoreCase)))
            {
                SetWizardStatus(PublicKeyStrings.Get("RecoveryAgentAlreadyPresent"));
                return;
            }

            _references.Add(reference);
            PopulateSelectAgents();
            _next.IsEnabled = true;
            SetWizardStatus(PublicKeyStrings.Get("RecoveryAgentWizardCertificateAdded"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or
                                      ArgumentException or InvalidDataException or NotSupportedException)
        {
            Log.Warn($"The selected EFS recovery-agent certificate was refused ({error.GetType().Name}).");
            SetWizardStatus(error is InvalidDataException
                ? PublicKeyStrings.Get("RecoveryAgentInvalidCertificate")
                : PublicKeyStrings.Get("RecoveryAgentWizardFileUnavailable"));
        }
        catch (RecoveryCertificateValidityException error)
        {
            Log.Info($"The selected EFS recovery-agent certificate was outside its validity period (notYetValid={error.NotYetValid}).");
            SetWizardStatus(PublicKeyStrings.Get(error.NotYetValid
                ? "RecoveryAgentWizardCertificateNotYetValid"
                : "RecoveryAgentWizardCertificateExpired"));
        }
    }

    private static SecurityPolicyCertificateReference LoadCertificateReference(string path)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidDataException("The selected certificate path is not fully qualified.");
        }

        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("The selected certificate file is a reparse point.");
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaximumCertificateFileBytes)
        {
            throw new InvalidDataException("The selected certificate file has an invalid size.");
        }

        using var buffer = new MemoryStream(checked((int)stream.Length));
        stream.CopyTo(buffer);
        using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(buffer.ToArray());
        DateTime utcNow = DateTime.UtcNow;
        if (certificate.NotBefore.ToUniversalTime() > utcNow)
        {
            throw new RecoveryCertificateValidityException(notYetValid: true);
        }

        if (certificate.NotAfter.ToUniversalTime() < utcNow)
        {
            throw new RecoveryCertificateValidityException(notYetValid: false);
        }

        return SecpolPublicKeyRecoveryPropertiesSheet.ToReference(certificate);
    }

    private sealed class RecoveryCertificateValidityException(bool notYetValid) : Exception
    {
        internal bool NotYetValid { get; } = notYetValid;
    }

    private void PopulateSelectAgents()
    {
        _selectAgents.Items.Clear();
        foreach (SecurityPolicyCertificateReference reference in _references)
        {
            string subject = string.IsNullOrWhiteSpace(reference.DisplayName) ? reference.CertificateId : reference.DisplayName;
            string label = $"{subject}  ({reference.CertificateId})";
            var item = new ListBoxItem { Content = label, Tag = reference };
            AutomationProperties.SetAutomationId(item, "SecpolPublicKeyWizardAgent_" + reference.CertificateId);
            AutomationProperties.SetName(item, label);
            _selectAgents.Items.Add(item);
        }
    }

    private void PopulateCompletionAgents()
    {
        _completionAgents.Items.Clear();
        foreach (SecurityPolicyCertificateReference reference in _references)
        {
            string subject = string.IsNullOrWhiteSpace(reference.DisplayName) ? reference.CertificateId : reference.DisplayName;
            string label = $"{subject}  ({reference.CertificateId})";
            var item = new ListBoxItem { Content = label, Tag = reference };
            AutomationProperties.SetAutomationId(item, "SecpolPublicKeyWizardCompletionAgent_" + reference.CertificateId);
            AutomationProperties.SetName(item, label);
            _completionAgents.Items.Add(item);
        }
    }

    private void ShowPage(WizardPage page)
    {
        _page = page;
        SetPageControlsVisible(
            [_welcomeHeading, _welcomeCopy, _welcomeScope, _welcomeNext],
            page == WizardPage.Welcome);
        SetPageControlsVisible(
            [_selectCopy, _selectHeading, _selectAgents, _browseDirectory, _browseFolders, _directoryUnavailable, _status],
            page == WizardPage.Select);
        SetPageControlsVisible(
            [_completionHeading, _completionSuccess, _completionAgentsLabel, _completionAgents, _completionClose],
            page == WizardPage.Completion);

        _back.Visibility = page == WizardPage.Welcome ? Visibility.Collapsed : Visibility.Visible;
        _back.IsEnabled = page != WizardPage.Welcome;
        _next.Visibility = page == WizardPage.Completion ? Visibility.Collapsed : Visibility.Visible;
        _next.IsEnabled = page != WizardPage.Select || _references.Count > 0;
        _finish.Visibility = page == WizardPage.Completion ? Visibility.Visible : Visibility.Collapsed;
        _finish.IsEnabled = page == WizardPage.Completion && _references.Count > 0;
        _cancel.Visibility = Visibility.Visible;
        if (page == WizardPage.Select && string.IsNullOrEmpty(_status.Text))
        {
            SetWizardStatus(string.Empty);
        }
    }

    private static void SetPageControlsVisible(IEnumerable<FrameworkElement> controls, bool visible)
    {
        foreach (FrameworkElement control in controls)
        {
            control.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetWizardStatus(string text) => SetStaticText(_status, text);

    private static string DirectoryUnavailableText() => LocalMachineDomainScope.Read() switch
    {
        LocalMachineJoinState.Workgroup => PublicKeyStrings.Get("RecoveryAgentWizardDirectoryUnavailableWorkgroup"),
        LocalMachineJoinState.Domain => PublicKeyStrings.Get("RecoveryAgentWizardDirectoryUnavailableDomain"),
        LocalMachineJoinState.Unjoined => PublicKeyStrings.Get("RecoveryAgentWizardDirectoryUnavailableUnjoined"),
        _ => PublicKeyStrings.Get("RecoveryAgentWizardDirectoryUnavailableUnknown"),
    };

    private static ClassicDialogDefinition CreateDefinition()
    {
        const int wizardWidth = 362;
        const int wizardHeight = 228;
        var controls = new List<ClassicControlDefinition>
        {
            Label(7001, "SecpolPublicKeyWizardWelcome", PublicKeyStrings.Get("RecoveryAgentWizardWelcomeHeading"), 20, 10, 320, 22, true),
            Label(7002, "SecpolPublicKeyWizardWelcomeCopy", PublicKeyStrings.Get("RecoveryAgentWizardWelcomeCopy"), 20, 38, 320, 42, true),
            Label(7003, "SecpolPublicKeyWizardWelcomeScope", PublicKeyStrings.Get("RecoveryAgentWizardWelcomeScope"), 20, 84, 320, 30, true),
            Label(7004, "SecpolPublicKeyWizardWelcomeNext", PublicKeyStrings.Get("RecoveryAgentWizardWelcomeNext"), 20, 124, 320, 10),

            Label(7010, "SecpolPublicKeyWizardSelectCopy", PublicKeyStrings.Get("RecoveryAgentWizardSelectCopy"), 14, 8, 330, 38, true),
            Label(7011, "SecpolPublicKeyWizardSelectHeading", PublicKeyStrings.Get("RecoveryAgentWizardSelectHeading"), 14, 50, 205, 10),
            new(ClassicControlKind.ListBox, 7012, "SecpolPublicKeyWizardAgents", PublicKeyStrings.Get("RecoveryAgentWizardSelectHeading"), 14, 63, 205, 102)
            {
                MultiSelect = false,
                TabStop = true,
            },
            Button(BrowseDirectoryButtonId, "SecpolPublicKeyWizardBrowseDirectory", PublicKeyStrings.Get("RecoveryAgentWizardBrowseDirectory"), 226, 63, 112, disabled: true),
            Button(BrowseFoldersButtonId, "SecpolPublicKeyWizardBrowseFolders", PublicKeyStrings.Get("RecoveryAgentWizardBrowseFolders"), 226, 82, 112),
            Label(7013, "SecpolPublicKeyWizardDirectoryUnavailable", PublicKeyStrings.Get("RecoveryAgentWizardDirectoryUnavailable"), 226, 106, 112, 48, true),
            Label(7014, "SecpolPublicKeyWizardStatus", string.Empty, 14, 172, 330, 18, true),

            Label(7020, "SecpolPublicKeyWizardCompletion", PublicKeyStrings.Get("RecoveryAgentWizardCompletionHeading"), 14, 8, 330, 24, true),
            Label(7021, "SecpolPublicKeyWizardCompletionSuccess", PublicKeyStrings.Get("RecoveryAgentWizardCompletionSuccess"), 14, 38, 330, 18, true),
            Label(7022, "SecpolPublicKeyWizardCompletionAgentsLabel", PublicKeyStrings.Get("RecoveryAgentWizardCompletionAgents"), 14, 60, 330, 18, true),
            new(ClassicControlKind.ListBox, 7023, "SecpolPublicKeyWizardCompletionAgents", PublicKeyStrings.Get("RecoveryAgentWizardCompletionAgents"), 14, 82, 330, 76)
            {
                MultiSelect = false,
                TabStop = false,
            },
            Label(7024, "SecpolPublicKeyWizardCompletionClose", PublicKeyStrings.Get("RecoveryAgentWizardCompletionClose"), 14, 164, 330, 12, true),

            Button(BackButtonId, "SecpolPublicKeyWizardBack", PublicKeyStrings.Get("RecoveryAgentWizardBack"), 178, 203, 44),
            Button(NextButtonId, "SecpolPublicKeyWizardNext", PublicKeyStrings.Get("RecoveryAgentWizardNext"), 223, 203, 44, isDefault: true),
            Button(1, "SecpolPublicKeyWizardFinish", PublicKeyStrings.Get("RecoveryAgentWizardFinish"), 268, 203, 44, disabled: true),
            Button(2, "SecpolPublicKeyWizardCancel", PublicKeyStrings.Get("RecoveryAgentWizardCancel"), 313, 203, 44),
        };

        return new ClassicDialogDefinition(
            PublicKeyStrings.Get("RecoveryAgentWizardCaption"),
            "BWC Add Recovery Agent Wizard",
            wizardWidth,
            wizardHeight,
            controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static ClassicControlDefinition Button(
        int id, string automationId, string text, int x, int y, int width,
        bool isDefault = false, bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14)
        {
            IsDefault = isDefault,
            Disabled = disabled,
            TabStop = true,
        };

    private static ClassicControlDefinition Label(
        int id, string automationId, string text, int x, int y, int width, int height, bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private enum WizardPage { Welcome, Select, Completion }
}

/// <summary>Reads only the local join type to explain why directory-sourced agents are unavailable.</summary>
internal static class LocalMachineDomainScope
{
    internal static LocalMachineJoinState Read()
    {
        IntPtr allocatedName = IntPtr.Zero;
        try
        {
            int status = NetGetJoinInformation(IntPtr.Zero, out allocatedName, out JoinStatus joinStatus);
            if (status != 0)
            {
                return LocalMachineJoinState.Unknown;
            }

            return joinStatus switch
            {
                JoinStatus.WorkgroupName => LocalMachineJoinState.Workgroup,
                JoinStatus.DomainName => LocalMachineJoinState.Domain,
                JoinStatus.Unjoined => LocalMachineJoinState.Unjoined,
                _ => LocalMachineJoinState.Unknown,
            };
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return LocalMachineJoinState.Unknown;
        }
        finally
        {
            if (allocatedName != IntPtr.Zero)
            {
                _ = NetApiBufferFree(allocatedName);
            }
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(IntPtr server, out IntPtr nameBuffer, out JoinStatus bufferType);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    private enum JoinStatus
    {
        Unknown = 0,
        Unjoined = 1,
        WorkgroupName = 2,
        DomainName = 3,
    }
}

internal enum LocalMachineJoinState { Unknown, Workgroup, Unjoined, Domain }
