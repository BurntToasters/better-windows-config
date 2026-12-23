using System.Collections.Immutable;
using System.Globalization;
using System.Net;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bwc.Secpol;

/// <summary>A staged Local GPO firewall rule wizard. It writes once, after the final page is complete.</summary>
internal sealed class FirewallRuleWizard : ClassicDialog
{
    private const int NextButtonId = 3;
    private const int FinishButtonId = 4;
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
    private readonly List<UIElement> _details;
    private readonly List<UIElement> _actionControls;
    private readonly List<UIElement> _profileControls;
    private readonly List<UIElement> _nameControls;
    private int _step;
    private bool _busy;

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

        AddEnumItems(_type, [("Program", "Program"), ("Port", "Port"), ("Custom", "Custom")]);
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

        if (id == 2)
        {
            Cancel();
        }
        else if (id == NextButtonId)
        {
            Advance();
        }
        else if (id == FinishButtonId)
        {
            _ = CreateAsync();
        }
    }

    protected override bool IsCloseAllowed() => !_busy;

    protected override bool OnDialogKey(VirtualKey key, bool control, bool shift)
    {
        if (key != VirtualKey.Enter)
        {
            return false;
        }

        if (_busy)
        {
            return true;
        }

        object? focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        if (focused is TextBox { AcceptsReturn: true } || focused is ComboBox { IsDropDownOpen: true })
        {
            return false;
        }

        // A focused button takes Enter as its own press (Cancel, Next or Finish), as in every ClassicDialog.
        if (focused is Button)
        {
            return false;
        }

        if (_step < 4)
        {
            Advance();
        }
        else
        {
            _ = CreateAsync();
        }

        return true;
    }

    private void Advance()
    {
        if (!ValidateCurrentStep())
        {
            return;
        }

        ShowStep(_step + 1);
        SetStatus(string.Empty);
    }

    private bool ValidateCurrentStep()
    {
        if (_step == 0)
        {
            return _type.SelectedItem is ComboBoxItem;
        }

        if (_step == 1)
        {
            string type = SelectedId(_type);
            if (type is "Port" or "Custom" && _protocol.Text is not ("TCP" or "UDP" or "Any" or "ICMPv4" or "ICMPv6"))
            {
                SetStatus(SecpolStrings.Get("FirewallWizardProtocolInvalid"));
                return false;
            }

            if (type == "Port" && (_protocol.Text is not ("TCP" or "UDP") || !IsValidPortList(_localPorts.Text) || !IsValidPortList(_remotePorts.Text)))
            {
                SetStatus(SecpolStrings.Get("FirewallWizardPortInvalid"));
                return false;
            }

            if (type == "Program" && (_program.Text.Length == 0 || _program.Text != "Any" && !Path.IsPathFullyQualified(_program.Text)))
            {
                SetStatus(SecpolStrings.Get("FirewallWizardProgramInvalid"));
                return false;
            }

            if (!IsValidAddressList(_localAddresses.Text) || !IsValidAddressList(_remoteAddresses.Text))
            {
                SetStatus(SecpolStrings.Get("FirewallWizardAddressInvalid"));
                return false;
            }

            return true;
        }

        if (_step == 2)
        {
            if (_action.SelectedItem is not ComboBoxItem)
            {
                SetStatus(SecpolStrings.Get("FirewallWizardActionRequired"));
                return false;
            }

            return true;
        }

        if (_step == 3)
        {
            string[] profiles = ParseList(_profiles.Text);
            if (profiles.Length == 0 || profiles.Any(profile => profile is not ("Domain" or "Private" or "Public" or "Any")) ||
                profiles.Contains("Any", StringComparer.OrdinalIgnoreCase) && profiles.Length != 1)
            {
                SetStatus(SecpolStrings.Get("FirewallWizardProfilesInvalid"));
                return false;
            }

            return true;
        }

        return false;
    }

    private async Task CreateAsync()
    {
        if (_step != 4 || string.IsNullOrWhiteSpace(_name.Text) || _name.Text.Any(char.IsControl))
        {
            SetStatus(SecpolStrings.Get("FirewallWizardNameRequired"));
            return;
        }

        if (!ValidateCurrentDraft())
        {
            return;
        }

        _busy = true;
        _next.IsEnabled = false;
        _finish.IsEnabled = false;
        try
        {
            FirewallRuleDraft draft = BuildDraft();
            var changes = new SecurityPolicyChangeSet(
                SecurityPolicyFamily.Firewall,
                SecurityPolicyTarget.LocalMachine,
                _snapshot.Revision,
                ImmutableArray.Create<SecurityPolicyEntryChange>(new FirewallRuleCreateChange(Guid.NewGuid().ToString("N"), draft)));
            SecurityPolicyApplyResult result = await _provider.ApplyAsync(changes, CancellationToken.None);
            if (result.Status == SecurityPolicyApplyStatus.StaleRevision)
            {
                // The policy changed after the wizard read it. Read the current revision so the next Finish can succeed.
                await RereadPolicyAsync();
                SetStatus(SecpolStrings.Get("FirewallWizardPolicyChangedStatus"));
                return;
            }

            if (result.Status is not (SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp))
            {
                FirewallApplyDiagnostics.LogFailure("rule creation", result);
                SetStatus(SecpolStrings.Format("FirewallRuleApplyFailedStatusFormat", result.Error?.NativeErrorCode?.Code ?? result.Status.ToString()));
                return;
            }

            SecurityPolicyFamilySnapshot? refreshed = result.RefreshedSnapshots.IsDefaultOrEmpty
                ? await _provider.ReadAsync(new SecurityPolicyReadRequest(SecurityPolicyFamily.Firewall), CancellationToken.None)
                : result.RefreshedSnapshots[^1];
            _snapshotUpdated(refreshed ?? throw new InvalidDataException("Firewall rule creation returned no verified snapshot."));
            SetStatus(SecpolStrings.Get("FirewallWizardCreatedStatus"));
            await Task.Delay(750);
            Accept();
        }
        catch (SecurityPolicyException error)
        {
            FirewallApplyDiagnostics.LogFailure("rule creation", error);
            SetStatus(SecpolStrings.Format("FirewallRuleApplyFailedStatusFormat", error.NativeErrorCode?.Code ?? error.Operation));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("rule creation", error);
            SetStatus(SecpolStrings.Get("FirewallRuleReadbackFailedStatus"));
        }
        finally
        {
            _busy = false;
            _next.IsEnabled = _step < 4;
            _finish.IsEnabled = _step == 4;
        }
    }

    /// <summary>Replaces the snapshot, and so its revision, with the current policy. A failed read keeps the old one.</summary>
    private async Task RereadPolicyAsync()
    {
        try
        {
            SecurityPolicyFamilySnapshot latest = await _provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.Firewall),
                CancellationToken.None);
            _snapshot = latest;
            _snapshotUpdated(latest);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            FirewallApplyDiagnostics.LogFailure("revision reread", error);
        }
    }

    private bool ValidateCurrentDraft()
    {
        if (!ValidateCurrentStep() && _step < 4)
        {
            return false;
        }

        if (!ValidateCurrentProfiles())
        {
            return false;
        }

        return true;
    }

    private bool ValidateCurrentProfiles()
    {
        string[] profiles = ParseList(_profiles.Text);
        if (profiles.Length == 0 || profiles.Any(profile => profile is not ("Domain" or "Private" or "Public" or "Any")) ||
            profiles.Contains("Any", StringComparer.OrdinalIgnoreCase) && profiles.Length != 1)
        {
            SetStatus(SecpolStrings.Get("FirewallWizardProfilesInvalid"));
            return false;
        }

        return true;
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
            _description.Text,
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
        _step = Math.Clamp(step, 0, 4);
        SetVisible(_details, _step == 1);
        SetVisible(_actionControls, _step == 2);
        SetVisible(_profileControls, _step == 3);
        SetVisible(_nameControls, _step == 4);
        _type.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        FindControl<UIElement>("SecpolFirewallRuleWizardTypeLabel")!.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        _next.Visibility = _step < 4 ? Visibility.Visible : Visibility.Collapsed;
        _finish.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
        _finish.IsEnabled = _step == 4 && !_busy;
        _next.IsEnabled = _step < 4 && !_busy;
        SetStatus(string.Empty);
        UpdateTypeControls();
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

    private static bool IsValidPortList(string text) => ParseList(text).Length > 0 && ParseList(text).All(value =>
    {
        if (value.Equals("Any", StringComparison.OrdinalIgnoreCase)) return true;
        string[] parts = value.Split('-', StringSplitOptions.None);
        if (parts.Length == 1) return ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) && port > 0;
        return parts.Length == 2 && ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort first) &&
            ushort.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort last) && first > 0 && last >= first;
    });

    private static bool IsValidAddressList(string text) => ParseList(text).Length > 0 && ParseList(text).All(value =>
        value.Equals("Any", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("LocalSubnet", StringComparison.OrdinalIgnoreCase) ||
        value is "DNS" or "DHCP" or "WINS" or "DefaultGateway" ||
        IPAddress.TryParse(value.Split('/')[0], out _));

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
