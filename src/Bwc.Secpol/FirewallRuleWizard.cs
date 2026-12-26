using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

/// <summary>A staged Local GPO firewall rule wizard. It writes once, after the final page is complete.</summary>
internal sealed class FirewallRuleWizard : ClassicDialog
{
    private const int NextButtonId = 3;
    private const int FinishButtonId = 4;
    private const int CloseButtonId = 5;
    private const int DetailsStep = 1;
    private const int ActionStep = 2;
    private const int ProfilesStep = 3;
    private const int NameStep = 4;
    private readonly ISecurityPolicyProvider _provider;
    private SecurityPolicyFamilySnapshot _snapshot;
    private readonly Action<SecurityPolicyFamilySnapshot> _snapshotUpdated;
    private readonly string _direction;
    private readonly TextBlock _status;
    private readonly ComboBox _type;
    private readonly TextBox _protocol;
    private readonly TextBox _localPorts;
    private readonly TextBox _remotePorts;
    private readonly TextBox _localAddresses;
    private readonly TextBox _remoteAddresses;
    private readonly TextBox _program;
    private readonly TextBox _service;
    private readonly ComboBox _action;
    private readonly TextBox _profiles;
    private readonly TextBox _name;
    private readonly TextBox _description;
    private readonly Button _next;
    private readonly Button _finish;
    private readonly Button _cancel;
    private readonly Button _close;
    private readonly List<UIElement> _details;
    private readonly List<UIElement> _actionControls;
    private readonly List<UIElement> _profileControls;
    private readonly List<UIElement> _nameControls;
    private int _step;
    private bool _busy;

    /// <summary>The rule is in the policy, so nothing in this window may create it again.</summary>
    private bool _ruleWritten;

    /// <summary>True when the rule was written and this window could not show the policy after it to the page.</summary>
    public bool NeedsReload { get; private set; }

    public FirewallRuleWizard(
        ISecurityPolicyProvider provider,
        SecurityPolicyFamilySnapshot snapshot,
        Action<SecurityPolicyFamilySnapshot> snapshotUpdated,
        string direction)
        : base(CreateDefinition(direction))
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _snapshotUpdated = snapshotUpdated ?? throw new ArgumentNullException(nameof(snapshotUpdated));
        _direction = direction is "inbound" or "outbound" ? direction : throw new ArgumentOutOfRangeException(nameof(direction));
        _status = RequireControl<TextBlock>("SecpolFirewallRuleWizardStatus");
        _type = RequireControl<ComboBox>("SecpolFirewallRuleWizardType");
        _protocol = RequireControl<TextBox>("SecpolFirewallWizardProtocol");
        _localPorts = RequireControl<TextBox>("SecpolFirewallWizardLocalPorts");
        _remotePorts = RequireControl<TextBox>("SecpolFirewallWizardRemotePorts");
        _localAddresses = RequireControl<TextBox>("SecpolFirewallWizardLocalAddresses");
        _remoteAddresses = RequireControl<TextBox>("SecpolFirewallWizardRemoteAddresses");
        _program = RequireControl<TextBox>("SecpolFirewallWizardProgram");
        _service = RequireControl<TextBox>("SecpolFirewallWizardService");
        _action = RequireControl<ComboBox>("SecpolFirewallWizardAction");
        _profiles = RequireControl<TextBox>("SecpolFirewallWizardProfiles");
        _name = RequireControl<TextBox>("SecpolFirewallWizardName");
        _description = RequireControl<TextBox>("SecpolFirewallWizardDescription");
        _next = RequireControl<Button>("SecpolFirewallWizardNext");
        _finish = RequireControl<Button>("SecpolFirewallWizardFinish");
        _cancel = RequireControl<Button>("SecpolFirewallWizardCancel");
        _close = RequireControl<Button>("SecpolFirewallWizardClose");
        _close.Visibility = Visibility.Collapsed;

        AddEnumItems(_type, [
            ("Program", SecpolStrings.Get("FirewallRuleProgramLabel")),
            ("Port", SecpolStrings.Get("FirewallWizardTypePort")),
            ("Custom", SecpolStrings.Get("FirewallWizardTypeCustom")),
        ]);
        AddEnumItems(_action, [("allow", SecpolStrings.Get("FirewallActionAllow")), ("block", SecpolStrings.Get("FirewallActionBlock"))]);
        _type.SelectedIndex = 0;
        _action.SelectedIndex = 0;
        _protocol.Text = "TCP";
        _localPorts.Text = "Any";
        _remotePorts.Text = "Any";
        _localAddresses.Text = "Any";
        _remoteAddresses.Text = "Any";
        _program.Text = "Any";
        _service.Text = "Any";
        _profiles.Text = "Domain, Private, Public";
        _name.Text = string.Empty;
        _description.Text = string.Empty;
        _type.SelectionChanged += (_, _) => UpdateTypeControls();

        _details = FindControls([
            "SecpolFirewallWizardProtocolLabel", "SecpolFirewallWizardProtocol",
            "SecpolFirewallWizardLocalPortsLabel", "SecpolFirewallWizardLocalPorts",
            "SecpolFirewallWizardRemotePortsLabel", "SecpolFirewallWizardRemotePorts",
            "SecpolFirewallWizardLocalAddressesLabel", "SecpolFirewallWizardLocalAddresses",
            "SecpolFirewallWizardRemoteAddressesLabel", "SecpolFirewallWizardRemoteAddresses",
            "SecpolFirewallWizardProgramLabel", "SecpolFirewallWizardProgram",
            "SecpolFirewallWizardServiceLabel", "SecpolFirewallWizardService",
        ]);
        _actionControls = FindControls(["SecpolFirewallWizardActionLabel", "SecpolFirewallWizardAction"]);
        _profileControls = FindControls(["SecpolFirewallWizardProfilesLabel", "SecpolFirewallWizardProfiles"]);
        _nameControls = FindControls([
            "SecpolFirewallWizardNameLabel", "SecpolFirewallWizardName",
            "SecpolFirewallWizardDescriptionLabel", "SecpolFirewallWizardDescription",
        ]);
        ShowStep(0);
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_busy)
        {
            return;
        }

        if (_ruleWritten)
        {
            // Enter also presses the default button while it is disabled, so only the two ways to close count here.
            if (id is 2 or CloseButtonId)
            {
                Accept();
            }
        }
        else if (id == 2)
        {
            Cancel();
        }
        else if (id == NextButtonId)
        {
            Advance();
        }
        else if (id == FinishButtonId)
        {
            CreateAsync().Forget("firewall rule creation");
        }
    }

    protected override bool IsCloseAllowed() => !_busy;

    private void Advance()
    {
        FirewallRuleProblem? problem = FirewallRuleValidator.CheckDraft(BuildDraft()).FirstOrDefault(item => StepOf(item.Field) == _step);
        if (problem is not null)
        {
            SetStatus(FirewallTexts.Describe(problem));
            return;
        }

        ShowStep(_step + 1);
    }

    /// <summary>The page that holds a field.</summary>
    private static int StepOf(string field) => field switch
    {
        "action" => ActionStep,
        "profiles" => ProfilesStep,
        "display-name" or "description" => NameStep,
        _ => DetailsStep,
    };

    private async Task CreateAsync()
    {
        FirewallRuleDraft draft = BuildDraft();
        if (FirewallRuleValidator.CheckDraft(draft).FirstOrDefault() is { } problem)
        {
            ShowStep(StepOf(problem.Field));
            SetStatus(FirewallTexts.Describe(problem));
            return;
        }

        _busy = true;
        UpdateButtons();
        try
        {
            SecurityPolicyFamilySnapshot before = _snapshot;
            SecurityPolicyApplyResult? result = await ApplyAsync(draft);
            SecurityPolicyFamilySnapshot? latest = await FirewallRuleSaving.ReadLatestAsync(_provider, result);
            bool complete = result?.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp;

            // Decided before anything else can fail. Windows takes two rules with one name, so a second Finish after a
            // written rule makes a second rule.
            _ruleWritten = complete || result?.Wrote == true || latest is not null && HasNewRuleNamed(before, latest, draft.DisplayName);
            NeedsReload = _ruleWritten && latest is null;
            if (latest is not null)
            {
                AdoptSnapshot(latest);
            }

            SetStatus(OutcomeText(result, policyRead: latest is not null));
            if (complete && latest is not null)
            {
                await Task.Delay(750);
                Accept();
            }
        }
        finally
        {
            _busy = false;
            if (!IsClosedOrClosing)
            {
                UpdateButtons();
                if (_ruleWritten)
                {
                    LeaveOnlyClose();
                }
            }
        }
    }

    /// <summary>Asks for the new rule. Null when the save ended with an error of the program.</summary>
    private async Task<SecurityPolicyApplyResult?> ApplyAsync(FirewallRuleDraft draft)
    {
        try
        {
            SecurityPolicyApplyResult result = await _provider.ApplyAsync(
                new SecurityPolicyChangeSet(
                    SecurityPolicyFamily.Firewall,
                    SecurityPolicyTarget.LocalMachine,
                    _snapshot.Revision,
                    [new FirewallRuleCreateChange(Guid.NewGuid().ToString("N"), draft)]),
                CancellationToken.None);
            if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp or SecurityPolicyApplyStatus.StaleRevision))
            {
                FirewallApplyDiagnostics.LogFailure("rule creation", result);
            }

            return result;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("rule creation", error);
            return null;
        }
    }

    /// <summary>
    /// Takes the newest policy, and with it the revision for the next Finish, and shows it on the page behind this window.
    /// </summary>
    private void AdoptSnapshot(SecurityPolicyFamilySnapshot latest)
    {
        _snapshot = latest;
        try
        {
            _snapshotUpdated(latest);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("rule list update", error);
            NeedsReload = true;
        }
    }

    private string OutcomeText(SecurityPolicyApplyResult? result, bool policyRead)
    {
        if (result is not null && FirewallPolicyProvider.IsSavedButNotRefreshed(result))
        {
            return FirewallTexts.DescribeOutcome(result);
        }

        if (_ruleWritten)
        {
            return SecpolStrings.Get(!policyRead
                ? "FirewallWizardCreatedUnreadStatus"
                : result?.Status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp
                    ? "FirewallWizardCreatedStatus"
                    : "FirewallWizardCreatedUnverifiedStatus");
        }

        return result?.Status == SecurityPolicyApplyStatus.StaleRevision
            ? SecpolStrings.Get("FirewallWizardPolicyChangedStatus")
            : FirewallTexts.DescribeOutcome(result);
    }

    /// <summary>
    /// Says whether the policy has a rule with this name that it did not have before. A create can fail and still leave its
    /// rule behind, and the result does not always know it.
    /// </summary>
    private static bool HasNewRuleNamed(SecurityPolicyFamilySnapshot before, SecurityPolicyFamilySnapshot latest, string name)
    {
        var known = before.Entries.Select(entry => entry.EntryId).ToHashSet(StringComparer.Ordinal);
        return latest.Entries.Any(entry =>
            entry.EntryId.EndsWith(".display-name", StringComparison.Ordinal) && !known.Contains(entry.EntryId) &&
            entry.Entry?.Configured.Value is SecurityPolicyStringValue text && string.Equals(text.Value, name, StringComparison.Ordinal));
    }

    /// <summary>The rule exists. Its last page stays readable, and Close is the only command left.</summary>
    private void LeaveOnlyClose()
    {
        SetControlEnabled("SecpolFirewallWizardName", false);
        SetControlEnabled("SecpolFirewallWizardDescription", false);
        _cancel.Visibility = Visibility.Collapsed;
        _close.Visibility = Visibility.Visible;
        SetDefaultButton("SecpolFirewallWizardClose");
        _ = _close.Focus(FocusState.Programmatic);
    }

    private FirewallRuleDraft BuildDraft()
    {
        string type = SelectedId(_type);
        string protocol = type == "Program" ? "Any" : _protocol.Text;
        string[] ports = type == "Port" || type == "Custom"
            ? ParseList(_localPorts.Text)
            : ["Any"];
        string[] remotePorts = type == "Port" || type == "Custom"
            ? ParseList(_remotePorts.Text)
            : ["Any"];
        string program = type == "Program" || type == "Custom" ? _program.Text : "Any";
        string service = type == "Custom" ? _service.Text : "Any";
        string action = SelectedId(_action);
        return new FirewallRuleDraft(
            _name.Text.Trim(),
            ClassicEditText.WithCrLf(_description.Text),
            _direction,
            action,
            protocol,
            ports,
            remotePorts,
            ParseList(_localAddresses.Text),
            ParseList(_remoteAddresses.Text),
            program,
            service,
            ParseList(_profiles.Text).Select(profile => profile.ToLowerInvariant()));
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, NameStep);
        SetVisible(_details, _step == DetailsStep);
        SetVisible(_actionControls, _step == ActionStep);
        SetVisible(_profileControls, _step == ProfilesStep);
        SetVisible(_nameControls, _step == NameStep);
        _type.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        FindControl<UIElement>("SecpolFirewallRuleWizardTypeLabel")!.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        _next.Visibility = _step < NameStep ? Visibility.Visible : Visibility.Collapsed;
        _finish.Visibility = _step == NameStep ? Visibility.Visible : Visibility.Collapsed;
        SetDefaultButton(_step < NameStep ? "SecpolFirewallWizardNext" : "SecpolFirewallWizardFinish");
        UpdateButtons();
        SetStatus(string.Empty);
        UpdateTypeControls();
    }

    private void UpdateButtons()
    {
        _next.IsEnabled = _step < NameStep && !_busy;
        _finish.IsEnabled = _step == NameStep && !_busy && !_ruleWritten;
    }

    private void UpdateTypeControls()
    {
        bool port = SelectedId(_type) is "Port" or "Custom";
        SetControlEnabled("SecpolFirewallWizardProtocol", port);
        SetControlEnabled("SecpolFirewallWizardLocalPorts", port);
        SetControlEnabled("SecpolFirewallWizardRemotePorts", port);
        SetControlEnabled("SecpolFirewallWizardProgram", SelectedId(_type) is "Program" or "Custom");
        SetControlEnabled("SecpolFirewallWizardService", SelectedId(_type) == "Custom");
    }

    private List<UIElement> FindControls(IEnumerable<string> ids) =>
        ids.Select(id => FindControl<UIElement>(id) ?? throw new InvalidOperationException($"The wizard template is missing '{id}'."))
            .ToList();

    private static void SetVisible(IEnumerable<UIElement> controls, bool visible)
    {
        foreach (UIElement control in controls)
        {
            control.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetStatus(string text) => SetStaticText(_status, text);

    private static string[] ParseList(string text) => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string SelectedId(ComboBox combo) => combo.SelectedItem is ComboBoxItem { Tag: string token } ? token : string.Empty;

    private static void AddEnumItems(ComboBox combo, IEnumerable<(string Token, string Label)> items)
    {
        foreach ((string token, string label) in items)
        {
            combo.Items.Add(new ComboBoxItem { Content = label, Tag = token });
        }
    }

    private static ClassicDialogDefinition CreateDefinition(string direction)
    {
        var controls = new List<ClassicControlDefinition>
        {
            Button(2, "SecpolFirewallWizardCancel", SecpolStrings.Get("PropertiesCancel"), 350, 275, 55),
            Button(NextButtonId, "SecpolFirewallWizardNext", SecpolStrings.Get("FirewallWizardNext"), 410, 275, 54, isDefault: true),
            Button(FinishButtonId, "SecpolFirewallWizardFinish", SecpolStrings.Get("WizardFinish"), 410, 275, 54, disabled: true),
            Button(CloseButtonId, "SecpolFirewallWizardClose", SecpolStrings.Get("FirewallWizardClose"), 350, 275, 55),
            Label(6501, "SecpolFirewallWizardIntro", SecpolStrings.Get("FirewallWizardIntro"), 7, 7, 457, 24, wrap: true),
            Label(6502, "SecpolFirewallRuleWizardTypeLabel", SecpolStrings.Get("FirewallWizardType"), 7, 39, 100, 10),
            Combo(6503, "SecpolFirewallRuleWizardType", SecpolStrings.Get("FirewallWizardType"), 110, 36, 220),
            Label(6504, "SecpolFirewallWizardProtocolLabel", SecpolStrings.Get("FirewallRuleProtocolLabel"), 7, 40, 100, 10),
            Edit(6505, "SecpolFirewallWizardProtocol", SecpolStrings.Get("FirewallRuleProtocolLabel"), 110, 38, 115),
            Label(6506, "SecpolFirewallWizardLocalPortsLabel", SecpolStrings.Get("FirewallRuleLocalPortsLabel"), 235, 40, 100, 10),
            Edit(6507, "SecpolFirewallWizardLocalPorts", SecpolStrings.Get("FirewallRuleLocalPortsLabel"), 340, 38, 124),
            Label(6508, "SecpolFirewallWizardRemotePortsLabel", SecpolStrings.Get("FirewallRuleRemotePortsLabel"), 7, 64, 100, 10),
            Edit(6509, "SecpolFirewallWizardRemotePorts", SecpolStrings.Get("FirewallRuleRemotePortsLabel"), 110, 62, 115),
            Label(6510, "SecpolFirewallWizardLocalAddressesLabel", SecpolStrings.Get("FirewallRuleLocalAddressesLabel"), 235, 64, 100, 10),
            Edit(6511, "SecpolFirewallWizardLocalAddresses", SecpolStrings.Get("FirewallRuleLocalAddressesLabel"), 340, 62, 124),
            Label(6512, "SecpolFirewallWizardRemoteAddressesLabel", SecpolStrings.Get("FirewallRuleRemoteAddressesLabel"), 7, 88, 100, 10),
            Edit(6513, "SecpolFirewallWizardRemoteAddresses", SecpolStrings.Get("FirewallRuleRemoteAddressesLabel"), 110, 86, 115),
            Label(6514, "SecpolFirewallWizardProgramLabel", SecpolStrings.Get("FirewallRuleProgramLabel"), 235, 88, 100, 10),
            Edit(6515, "SecpolFirewallWizardProgram", SecpolStrings.Get("FirewallRuleProgramLabel"), 340, 86, 124),
            Label(6516, "SecpolFirewallWizardServiceLabel", SecpolStrings.Get("FirewallRuleServiceLabel"), 7, 112, 100, 10),
            Edit(6517, "SecpolFirewallWizardService", SecpolStrings.Get("FirewallRuleServiceLabel"), 110, 110, 115),
            Label(6518, "SecpolFirewallWizardActionLabel", SecpolStrings.Get("FirewallRuleActionLabel"), 7, 40, 100, 10),
            Combo(6519, "SecpolFirewallWizardAction", SecpolStrings.Get("FirewallRuleActionLabel"), 110, 37, 150),
            Label(6520, "SecpolFirewallWizardProfilesLabel", SecpolStrings.Get("FirewallRuleProfilesLabel"), 7, 40, 100, 10),
            Edit(6521, "SecpolFirewallWizardProfiles", SecpolStrings.Get("FirewallRuleProfilesLabel"), 110, 37, 300),
            Label(6522, "SecpolFirewallWizardNameLabel", SecpolStrings.Get("FirewallRuleDisplayNameLabel"), 7, 40, 100, 10),
            Edit(6523, "SecpolFirewallWizardName", SecpolStrings.Get("FirewallRuleDisplayNameLabel"), 110, 37, 350),
            Label(6524, "SecpolFirewallWizardDescriptionLabel", SecpolStrings.Get("FirewallRuleDescriptionLabel"), 7, 64, 100, 10),
            Edit(6525, "SecpolFirewallWizardDescription", SecpolStrings.Get("FirewallRuleDescriptionLabel"), 110, 62, 350, 36, multiline: true),
            Label(6526, "SecpolFirewallRuleWizardStatus", string.Empty, 7, 150, 457, 36, wrap: true),
        };
        return new ClassicDialogDefinition(
            SecpolStrings.Get(direction == "outbound" ? "FirewallWizardOutboundCaption" : "FirewallWizardCaption"),
            "BWC Firewall rule creation wizard",
            472,
            300,
            controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static ClassicControlDefinition Button(int id, string automationId, string text, int x, int y, int width, bool isDefault = false, bool disabled = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14) { IsDefault = isDefault, Disabled = disabled, TabStop = !disabled };

    private static ClassicControlDefinition Label(int id, string automationId, string text, int x, int y, int width, int height, bool wrap = false) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height) { WrapText = wrap };

    private static ClassicControlDefinition Edit(int id, string automationId, string name, int x, int y, int width, int height = 16, bool multiline = false) =>
        new(ClassicControlKind.Edit, id, automationId, name, x, y, width, height) { Multiline = multiline, TabStop = true };

    private static ClassicControlDefinition Combo(int id, string automationId, string text, int x, int y, int width) =>
        new(ClassicControlKind.ComboBox, id, automationId, text, x, y, width, 18) { TabStop = true };
}

/// <summary>
/// Writes one diagnostic line for a failed firewall apply. It names the failed apply operation and the underlying
/// exception, and carries no rule name, path, address, or other draft value: the provider's own messages are fixed
/// text. Building the line never throws, so a logging problem cannot change an apply result.
/// </summary>
internal static class FirewallApplyDiagnostics
{
    private const int MaxMessageLength = 300;
    private const int MaxMismatchLength = 3000;
    private const string MismatchDetailPrefix = "firewall-readback-mismatch ";

    internal static void LogFailure(string context, SecurityPolicyApplyResult result)
    {
        try
        {
            string failedOperations = result.Operations.IsDefaultOrEmpty
                ? "none"
                : string.Join(
                    ",",
                    result.Operations
                        .Where(operation => operation.Status == SecurityPolicyOperationStatus.Failed)
                        .Select(operation => operation.Operation)
                        .DefaultIfEmpty("none"));
            Log.Warn(
                $"Firewall {context} failed: status={result.Status}, wrote={result.Wrote}, failedOperations={failedOperations}, " +
                Describe(result.Error));
            LogReadbackMismatch(context, result.Error);
        }
        catch (Exception)
        {
            // A diagnostic problem must not change the apply result.
        }
    }

    /// <summary>
    /// Writes the per-field detail of a readback mismatch as its own line. The provider carries it as the inner
    /// exception message; display-name and description appear only as lengths.
    /// </summary>
    private static void LogReadbackMismatch(string context, SecurityPolicyException? error)
    {
        try
        {
            if (error?.InnerException is { } inner &&
                inner.Message.StartsWith(MismatchDetailPrefix, StringComparison.Ordinal))
            {
                Log.Warn($"Firewall {context} readback mismatch: " + Sanitize(inner.Message, MaxMismatchLength));
            }
        }
        catch (Exception)
        {
            // A diagnostic problem must not change the apply result.
        }
    }

    internal static void LogFailure(string context, Exception error)
    {
        try
        {
            Log.Warn($"Firewall {context} failed: " + Describe(error));
        }
        catch (Exception)
        {
            // A diagnostic problem must not change the apply result.
        }
    }

    private static string Describe(Exception? error)
    {
        if (error is null)
        {
            return "operation=none, native=none, inner=none";
        }

        string operation = "none";
        string native = "none";
        if (error is SecurityPolicyException policy)
        {
            operation = policy.Operation;
            if (policy.NativeErrorCode is { } code)
            {
                native = code.Kind + ":" + code.Code;
            }
        }

        Exception innermost = error;
        for (int depth = 0; depth < 8 && innermost.InnerException is { } next; depth++)
        {
            innermost = next;
        }

        string inner = ReferenceEquals(innermost, error) && error is SecurityPolicyException
            ? "none"
            : innermost.GetType().Name + ": " + Sanitize(innermost.Message);
        return $"operation={operation}, native={native}, inner={inner}";
    }

    private static string Sanitize(string? message, int maxLength = MaxMessageLength)
    {
        string text = new((message ?? string.Empty).Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        return text.Length <= maxLength ? text : text[..maxLength];
    }
}
