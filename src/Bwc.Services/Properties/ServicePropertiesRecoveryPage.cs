using System.Globalization;
using Bwc.Scm;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Bwc.Services.Properties;

/// <summary>The Recovery controls from Services Properties RT_DIALOG 213.</summary>
internal sealed class ServicePropertiesRecoveryPage
{
    private const int ActionCount = 3;
    private const long ResetPeriodMaximumDays = uint.MaxValue / 86_400;
    private const long DelayMaximumMinutes = uint.MaxValue / 60_000;
    private const string AppendFailureCountSwitch = "/fail=%1%";

    private static readonly ActionChoice[] StandardChoices =
    [
        new(ServiceRecoveryActionKind.None, "RecoveryTakeNoAction"),
        new(ServiceRecoveryActionKind.RestartService, "RecoveryRestartServiceAction"),
        new(ServiceRecoveryActionKind.RunCommand, "RecoveryRunProgramAction"),
        new(ServiceRecoveryActionKind.RebootComputer, "RecoveryRestartComputerAction"),
    ];

    private readonly ServicePropertiesSheet _sheet;
    private readonly ServicePropertiesData _data;
    private readonly bool _isRemoteReadOnly;
    private ServiceRecoveryConfiguration? _configuration;
    private readonly ComboBox[] _actions;
    private readonly ActionChoice[][] _choices;
    private readonly ClassicSpinBox _resetPeriod;
    private readonly ClassicSpinBox _restartDelay;
    private readonly CheckBox _runOnNonCrash;
    private readonly Button _computerOptions;
    private readonly TextBox _program;
    private readonly Button _browse;
    private readonly TextBox _parameters;
    private readonly CheckBox _appendFailureCount;
    private long _computerDelayMinutes;
    private bool _sendComputerMessage;
    private string _computerMessage;
    private long _initialResetDays;
    private long _initialRestartDelayMinutes;
    private long _initialComputerDelayMinutes;
    private string? _initialCommand;
    private string? _initialRebootMessage;
    private string _initialSignature;

    internal ServicePropertiesRecoveryPage(ServicePropertiesSheet sheet, ServicePropertiesData data, bool isRemoteReadOnly)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        _sheet = sheet;
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _isRemoteReadOnly = isRemoteReadOnly;
        _configuration = data.RecoveryConfiguration;
        _actions =
        [
            sheet.RequireSheetControl<ComboBox>("ServicesRecoveryFirstAction"),
            sheet.RequireSheetControl<ComboBox>("ServicesRecoverySecondAction"),
            sheet.RequireSheetControl<ComboBox>("ServicesRecoverySubsequentAction"),
        ];
        _resetPeriod = sheet.RequireSheetControl<ClassicSpinBox>("ServicesRecoveryResetPeriod");
        _restartDelay = sheet.RequireSheetControl<ClassicSpinBox>("ServicesRecoveryRestartDelay");
        _runOnNonCrash = sheet.RequireSheetControl<CheckBox>("ServicesRecoveryRunOnNonCrash");
        _computerOptions = sheet.RequireSheetControl<Button>("ServicesRecoveryComputerOptions");
        _program = sheet.RequireSheetControl<TextBox>("ServicesRecoveryProgram");
        _browse = sheet.RequireSheetControl<Button>("ServicesRecoveryBrowse");
        _parameters = sheet.RequireSheetControl<TextBox>("ServicesRecoveryParameters");
        _appendFailureCount = sheet.RequireSheetControl<CheckBox>("ServicesRecoveryAppendFailureCount");
        _choices = new ActionChoice[ActionCount][];

        bool unavailable = _configuration is null;
        for (int index = 0; index < ActionCount; index++)
        {
            ServiceRecoveryAction? existing = ActionAtSlot(index);
            _choices[index] = CreateChoices(existing?.Kind);
            foreach (ActionChoice choice in _choices[index])
            {
                _actions[index].Items.Add(ServicePropertiesStrings.Get(choice.ResourceKey));
            }

            ServiceRecoveryActionKind selected = existing?.Kind ?? ServiceRecoveryActionKind.None;
            _actions[index].SelectedIndex = Array.FindIndex(_choices[index], choice => choice.Kind == selected);
        }

        _resetPeriod.Text = DaysFor(_configuration?.ResetPeriod ?? TimeSpan.Zero).ToString(CultureInfo.InvariantCulture);
        _initialRestartDelayMinutes = MinutesFor(FirstDelay(ServiceRecoveryActionKind.RestartService));
        _restartDelay.Text = _initialRestartDelayMinutes.ToString(CultureInfo.InvariantCulture);
        _computerDelayMinutes = MinutesFor(FirstDelay(ServiceRecoveryActionKind.RebootComputer));
        _initialComputerDelayMinutes = _computerDelayMinutes;
        var commandParts = SplitCommand(_configuration?.Command);
        _program.Text = commandParts.Program;
        _parameters.Text = commandParts.Parameters;
        _appendFailureCount.IsChecked = commandParts.Append;
        _runOnNonCrash.IsChecked = _configuration?.RunActionsOnNonCrashFailures == true;
        _computerMessage = _configuration?.RebootMessage ?? string.Empty;
        _sendComputerMessage = _configuration?.RebootMessage is not null;
        _initialResetDays = DaysFor(_configuration?.ResetPeriod ?? TimeSpan.Zero);
        _initialCommand = _configuration?.Command;
        _initialRebootMessage = _configuration?.RebootMessage;

        if (unavailable)
        {
            string message = data.RecoveryError is null
                ? ServicePropertiesStrings.Get("RecoveryConfigurationUnavailable")
                : ServicePropertiesData.ErrorText(data.RecoveryError);
            TextBlock status = sheet.RequireSheetControl<TextBlock>("ServicesRecoveryStatus");
            status.Text = message;
            AutomationProperties.SetName(status, message);
        }

        bool canEdit = !isRemoteReadOnly && !unavailable;
        foreach (ComboBox action in _actions)
        {
            action.IsEnabled = canEdit;
            action.SelectionChanged += (_, _) => OnChanged();
        }

        _resetPeriod.IsEnabled = canEdit;
        _restartDelay.IsEnabled = canEdit;
        _runOnNonCrash.IsEnabled = canEdit;
        _computerOptions.IsEnabled = canEdit;
        _program.IsEnabled = canEdit;
        _browse.IsEnabled = canEdit;
        _parameters.IsEnabled = canEdit;
        _appendFailureCount.IsEnabled = canEdit;

        _resetPeriod.TextChanged += (_, _) => OnChanged();
        _restartDelay.TextChanged += (_, _) => OnChanged();
        _runOnNonCrash.Checked += (_, _) => OnChanged();
        _runOnNonCrash.Unchecked += (_, _) => OnChanged();
        _computerOptions.Click += async (_, _) => await RunGuardedAsync(EditComputerOptionsAsync, "recovery options");
        _program.TextChanged += (_, _) => OnChanged();
        _browse.Click += async (_, _) => await RunGuardedAsync(BrowseProgramAsync, "program browse");
        _parameters.TextChanged += (_, _) => OnChanged();
        _appendFailureCount.Checked += (_, _) => OnChanged();
        _appendFailureCount.Unchecked += (_, _) => OnChanged();
        _initialSignature = Signature();
    }

    internal static ClassicDialogDefinition Template(ServicePropertiesData data, bool isRemoteReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        bool unavailable = data.RecoveryConfiguration is null;
        bool disabled = isRemoteReadOnly || unavailable;
        return new ClassicDialogDefinition(
            "Recovery",
            "filemgmt.dll.mui RT_DIALOG 213",
            252,
            218,
            [
                Control(ClassicControlKind.Label, 10059, "ServicesRecoveryHelp", ServicePropertiesStrings.Get("RecoveryHelp"), 7, 7, 238, 16),
                Control(ClassicControlKind.Label, 290, "ServicesRecoveryFirstActionLabel", ServicePropertiesStrings.Get("RecoveryFirstFailure"), 7, 32, 92, 8),
                Combo(247, "ServicesRecoveryFirstAction", ServicePropertiesStrings.Get("RecoveryFirstFailure"), 104, 30, 141, 16, disabled),
                Control(ClassicControlKind.Label, 291, "ServicesRecoverySecondActionLabel", ServicePropertiesStrings.Get("RecoverySecondFailure"), 7, 49, 92, 8),
                Combo(236, "ServicesRecoverySecondAction", ServicePropertiesStrings.Get("RecoverySecondFailure"), 104, 47, 141, 16, disabled),
                Control(ClassicControlKind.Label, 292, "ServicesRecoverySubsequentActionLabel", ServicePropertiesStrings.Get("RecoverySubsequentFailure"), 7, 66, 92, 8),
                Combo(237, "ServicesRecoverySubsequentAction", ServicePropertiesStrings.Get("RecoverySubsequentFailure"), 104, 64, 141, 16, disabled),
                Control(ClassicControlKind.Label, 293, "ServicesRecoveryResetPeriodLabel", ServicePropertiesStrings.Get("RecoveryResetCount"), 7, 83, 92, 8),
                Spinner(238, "ServicesRecoveryResetPeriod", ServicePropertiesStrings.Get("RecoveryResetCount"), 104, 81, 40, 14, 0, ResetPeriodMaximumDays, disabled),
                Control(ClassicControlKind.Label, 972, "ServicesRecoveryDays", ServicePropertiesStrings.Get("RecoveryDays"), 150, 83, 95, 8),
                Control(ClassicControlKind.Label, 249, "ServicesRecoveryRestartDelayLabel", ServicePropertiesStrings.Get("RecoveryRestartService"), 7, 100, 92, 8),
                Spinner(309, "ServicesRecoveryRestartDelay", ServicePropertiesStrings.Get("RecoveryRestartService"), 104, 98, 40, 14, 0, DelayMaximumMinutes, disabled),
                Control(ClassicControlKind.Label, 250, "ServicesRecoveryMinutes", ServicePropertiesStrings.Get("RecoveryMinutes"), 150, 100, 95, 8),
                Control(ClassicControlKind.CheckBox, 975, "ServicesRecoveryRunOnNonCrash", ServicePropertiesStrings.Get("RecoveryRunOnNonCrash"), 7, 122, 127, 8, tabStop: true, isChecked: data.RecoveryConfiguration?.RunActionsOnNonCrashFailures == true, disabled: disabled),
                Control(ClassicControlKind.Button, 246, "ServicesRecoveryComputerOptions", ServicePropertiesStrings.Get("RecoveryComputerOptions"), 135, 120, 110, 14, tabStop: true, disabled: disabled),
                Control(ClassicControlKind.GroupBox, 251, "ServicesRecoveryRunProgramGroup", ServicePropertiesStrings.Get("RecoveryRunProgram"), 7, 139, 238, 80),
                Control(ClassicControlKind.Label, 252, "ServicesRecoveryProgramLabel", ServicePropertiesStrings.Get("RecoveryProgram"), 16, 152, 168, 8),
                Edit(235, "ServicesRecoveryProgram", ServicePropertiesStrings.Get("RecoveryProgram"), 16, 162, 165, 14, tabStop: true, disabled: disabled),
                Control(ClassicControlKind.Button, 239, "ServicesRecoveryBrowse", ServicePropertiesStrings.Get("RecoveryBrowse"), 186, 162, 50, 14, tabStop: true, disabled: disabled),
                Control(ClassicControlKind.Label, 253, "ServicesRecoveryParametersLabel", ServicePropertiesStrings.Get("RecoveryParameters"), 16, 186, 108, 8),
                Edit(240, "ServicesRecoveryParameters", ServicePropertiesStrings.Get("RecoveryParameters"), 126, 183, 110, 14, tabStop: true, disabled: disabled),
                Control(ClassicControlKind.CheckBox, 310, "ServicesRecoveryAppendFailureCount", ServicePropertiesStrings.Get("RecoveryAppendFailureCount"), 16, 202, 219, 10, tabStop: true, disabled: disabled),
                Control(ClassicControlKind.Label, -1, "ServicesRecoveryStatus", unavailable ? ServicePropertiesStrings.Get("RecoveryConfigurationUnavailable") : string.Empty, 7, 23, 238, 8),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    internal bool HasChanges => _configuration is not null && !string.Equals(_initialSignature, Signature(), StringComparison.Ordinal);

    internal async Task<bool> ApplyAsync()
    {
        if (_isRemoteReadOnly)
        {
            return false;
        }

        if (_configuration is null || !HasChanges)
        {
            return _configuration is not null;
        }

        if (!TryBuildConfiguration(out ServiceRecoveryConfiguration? change, out string errorKey))
        {
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesStrings.Get(errorKey), "ServicesPropertiesErrorText");
            return false;
        }

        try
        {
            await Task.Run(() => _sheet.ServiceManager.ChangeRecoveryConfiguration(_data.Service.ServiceName, change!));
        }
        catch (ScmException exception) when (ServicePropertiesData.IsPartialUpdate(exception))
        {
            await _sheet.ReloadAfterPartialUpdateAsync(exception);
            return false;
        }
        catch (ScmException exception)
        {
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesData.ErrorText(exception), "ServicesPropertiesErrorText");
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Bwc.Core.Log.Warn($"Services recovery configuration failed ({exception.GetType().Name}).");
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("RecoveryApplyFailed"), "ServicesPropertiesErrorText");
            return false;
        }

        _configuration = change;
        _initialResetDays = DaysFor(change!.ResetPeriod);
        _initialRestartDelayMinutes = MinutesFor(FirstDelay(ServiceRecoveryActionKind.RestartService));
        _initialComputerDelayMinutes = _computerDelayMinutes;
        _initialCommand = change.Command;
        _initialRebootMessage = change.RebootMessage;
        _initialSignature = Signature();
        _sheet.OnRecoveryChanged();
        return true;
    }

    /// <summary>Replaces the page values with the configuration the service holds after a partly applied write.</summary>
    internal void Reload(ServicePropertiesData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.RecoveryConfiguration is not { } configuration)
        {
            return;
        }

        _configuration = configuration;
        for (int index = 0; index < ActionCount; index++)
        {
            ServiceRecoveryAction? existing = ActionAtSlot(index);
            _actions[index].Items.Clear();
            _choices[index] = CreateChoices(existing?.Kind);
            foreach (ActionChoice choice in _choices[index])
            {
                _actions[index].Items.Add(ServicePropertiesStrings.Get(choice.ResourceKey));
            }

            ServiceRecoveryActionKind selected = existing?.Kind ?? ServiceRecoveryActionKind.None;
            _actions[index].SelectedIndex = Array.FindIndex(_choices[index], choice => choice.Kind == selected);
        }

        _resetPeriod.Text = DaysFor(configuration.ResetPeriod).ToString(CultureInfo.InvariantCulture);
        _initialRestartDelayMinutes = MinutesFor(FirstDelay(ServiceRecoveryActionKind.RestartService));
        _restartDelay.Text = _initialRestartDelayMinutes.ToString(CultureInfo.InvariantCulture);
        _computerDelayMinutes = MinutesFor(FirstDelay(ServiceRecoveryActionKind.RebootComputer));
        _initialComputerDelayMinutes = _computerDelayMinutes;
        var parts = SplitCommand(configuration.Command);
        _program.Text = parts.Program;
        _parameters.Text = parts.Parameters;
        _appendFailureCount.IsChecked = parts.Append;
        _runOnNonCrash.IsChecked = configuration.RunActionsOnNonCrashFailures;
        _computerMessage = configuration.RebootMessage ?? string.Empty;
        _sendComputerMessage = configuration.RebootMessage is not null;
        _initialResetDays = DaysFor(configuration.ResetPeriod);
        _initialCommand = configuration.Command;
        _initialRebootMessage = configuration.RebootMessage;
        _initialSignature = Signature();
        OnChanged();
    }

    private async Task RunGuardedAsync(Func<Task> action, string name)
    {
        // An exception that escapes an async event handler would end the app, so it is logged and shown here.
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Bwc.Core.Log.Warn($"Services {name} failed ({exception.GetType().Name}).");
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("PageActionFailed"), "ServicesPropertiesErrorText");
        }
    }

    private async Task EditComputerOptionsAsync()
    {
        if (_isRemoteReadOnly || _configuration is null)
        {
            return;
        }

        var dialog = new ServiceRecoveryComputerOptionsDialog(
            ServicePropertiesStrings.Get("RecoveryComputerOptionsTitle"),
            _computerDelayMinutes,
            _sendComputerMessage,
            _computerMessage);
        if (await dialog.ShowAsync(_sheet.WindowHandle))
        {
            _computerDelayMinutes = dialog.DelayMinutes;
            _sendComputerMessage = dialog.SendMessage;
            _computerMessage = dialog.Message;
            OnChanged();
        }
    }

    private async Task BrowseProgramAsync()
    {
        if (_isRemoteReadOnly || _configuration is null)
        {
            return;
        }

        var prompt = new TextPromptDialog(
            ServicePropertiesStrings.Get("RecoveryBrowseTitle"),
            ServicePropertiesStrings.Get("RecoveryBrowsePrompt"),
            _program.Text);
        if (await prompt.ShowAsync(_sheet.WindowHandle))
        {
            _program.Text = prompt.Value;
        }
    }

    private bool TryBuildConfiguration(out ServiceRecoveryConfiguration? change, out string errorKey)
    {
        change = null;
        errorKey = "RecoveryResetPeriodInvalid";
        if (!_resetPeriod.TryGetValue(out long days) || days < 0 || days > ResetPeriodMaximumDays)
        {
            return false;
        }

        errorKey = "RecoveryRestartDelayInvalid";
        if (!_restartDelay.TryGetValue(out long restartMinutes) || restartMinutes < 0 || restartMinutes > DelayMaximumMinutes)
        {
            return false;
        }

        ServiceRecoveryConfiguration original = _configuration!;
        var selectedKinds = new ServiceRecoveryActionKind[ActionCount];
        int lastChangedActionSlot = -1;
        for (int index = 0; index < ActionCount; index++)
        {
            if (_actions[index].SelectedIndex < 0 || _actions[index].SelectedIndex >= _choices[index].Length)
            {
                errorKey = "RecoveryActionInvalid";
                return false;
            }

            ServiceRecoveryActionKind kind = _choices[index][_actions[index].SelectedIndex].Kind;
            selectedKinds[index] = kind;
            ServiceRecoveryAction? old = ActionAtSlot(index);
            ServiceRecoveryActionKind oldKind = old?.Kind ?? ServiceRecoveryActionKind.None;
            if (kind != oldKind)
            {
                lastChangedActionSlot = index;
            }
        }

        bool restartDelayChanged = restartMinutes != _initialRestartDelayMinutes;
        bool computerDelayChanged = _computerDelayMinutes != _initialComputerDelayMinutes;
        // Windows repeats the last stored action for every later failure, so all shown slots are written once any changed.
        // A service with no actions gets three Take No Action entries, which carry the reset period.
        bool actionsChanged = lastChangedActionSlot >= 0 || original.Actions.Count == 0;
        int actionCount = actionsChanged ? Math.Max(original.Actions.Count, ActionCount) : original.Actions.Count;
        var actions = new List<ServiceRecoveryAction>(actionCount);
        for (int index = 0; index < actionCount; index++)
        {
            ServiceRecoveryAction? existing = ActionAtSlot(index);
            ServiceRecoveryAction old = existing ?? new ServiceRecoveryAction(ServiceRecoveryActionKind.None, TimeSpan.Zero);
            ServiceRecoveryActionKind kind = index < ActionCount ? selectedKinds[index] : old.Kind;
            bool actionChanged = index < ActionCount && kind != old.Kind;
            TimeSpan delay = actionChanged
                ? DelayForNewAction(kind, restartMinutes)
                : index < ActionCount && kind == ServiceRecoveryActionKind.RestartService && restartDelayChanged
                    ? TimeSpan.FromMinutes(restartMinutes)
                    : index < ActionCount && kind == ServiceRecoveryActionKind.RebootComputer && computerDelayChanged
                        ? TimeSpan.FromMinutes(_computerDelayMinutes)
                        : old.Delay;
            actions.Add(new ServiceRecoveryAction(kind, delay));
        }

        string command = string.Equals(_program.Text, SplitCommand(_initialCommand).Program, StringComparison.Ordinal)
            && string.Equals(_parameters.Text, SplitCommand(_initialCommand).Parameters, StringComparison.Ordinal)
            && (_appendFailureCount.IsChecked == true) == SplitCommand(_initialCommand).Append
                ? _initialCommand ?? string.Empty
                : CombineCommand(_program.Text, _parameters.Text, _appendFailureCount.IsChecked == true);
        TimeSpan resetPeriod = days == _initialResetDays && _configuration is not null
            ? _configuration.ResetPeriod
            : TimeSpan.FromDays(days);
        string? rebootMessage = _sendComputerMessage
            ? (_sendComputerMessage == (_initialRebootMessage is not null) && _computerMessage == _initialRebootMessage
                ? _initialRebootMessage
                : _computerMessage)
            : null;
        change = original with
        {
            Actions = actions,
            ResetPeriod = resetPeriod,
            Command = command.Length == 0 ? null : command,
            RebootMessage = rebootMessage,
            RunActionsOnNonCrashFailures = _runOnNonCrash.IsChecked == true,
        };
        return true;
    }

    private string Signature()
    {
        var values = new List<string>(capacity: 12)
        {
            _actions[0].SelectedIndex.ToString(CultureInfo.InvariantCulture),
            _actions[1].SelectedIndex.ToString(CultureInfo.InvariantCulture),
            _actions[2].SelectedIndex.ToString(CultureInfo.InvariantCulture),
            _resetPeriod.Text,
            _restartDelay.Text,
            _program.Text,
            _parameters.Text,
            (_runOnNonCrash.IsChecked == true).ToString(),
            (_appendFailureCount.IsChecked == true).ToString(),
            _computerDelayMinutes.ToString(CultureInfo.InvariantCulture),
            _sendComputerMessage.ToString(),
            _computerMessage,
        };
        return string.Join("\u001f", values);
    }

    private void OnChanged() => _sheet.OnRecoveryChanged();

    private TimeSpan FirstDelay(ServiceRecoveryActionKind kind) =>
        _configuration?.Actions.FirstOrDefault(action => action.Kind == kind)?.Delay ?? TimeSpan.Zero;

    private ServiceRecoveryAction? ActionAtSlot(int index)
    {
        IReadOnlyList<ServiceRecoveryAction>? actions = _configuration?.Actions;
        if (actions is null || actions.Count == 0 || index < 0)
        {
            return null;
        }

        return actions[Math.Min(index, actions.Count - 1)];
    }

    private TimeSpan DelayForNewAction(ServiceRecoveryActionKind kind, long restartMinutes) => kind switch
    {
        ServiceRecoveryActionKind.RestartService => TimeSpan.FromMinutes(restartMinutes),
        ServiceRecoveryActionKind.RebootComputer => TimeSpan.FromMinutes(_computerDelayMinutes),
        _ => TimeSpan.Zero,
    };

    private static ActionChoice[] CreateChoices(ServiceRecoveryActionKind? existing)
    {
        var choices = StandardChoices.ToList();
        if (existing is { } current && choices.All(choice => choice.Kind != current))
        {
            choices.Add(new ActionChoice(current, "RecoveryUnrepresentedAction"));
        }

        return choices.ToArray();
    }

    private static long DaysFor(TimeSpan period) => Math.Clamp(
        (long)Math.Round(period.TotalDays, MidpointRounding.AwayFromZero),
        0,
        ResetPeriodMaximumDays);

    private static long MinutesFor(TimeSpan delay) => Math.Clamp(
        (long)Math.Round(delay.TotalMinutes, MidpointRounding.AwayFromZero),
        0,
        DelayMaximumMinutes);

    private static (string Program, string Parameters, bool Append) SplitCommand(string? command)
    {
        string value = command?.Trim() ?? string.Empty;
        bool append = false;
        string suffix = " " + AppendFailureCountSwitch;
        if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^suffix.Length].TrimEnd();
            append = true;
        }
        else if (string.Equals(value, AppendFailureCountSwitch, StringComparison.OrdinalIgnoreCase))
        {
            value = string.Empty;
            append = true;
        }

        if (value.Length == 0)
        {
            return (string.Empty, string.Empty, append);
        }

        int split;
        if (value[0] == '"')
        {
            split = value.IndexOf('"', 1);
            if (split < 0)
            {
                return (value, string.Empty, append);
            }

            string program = value[1..split];
            return (program, value[(split + 1)..].TrimStart(), append);
        }

        split = value.IndexOfAny([' ', '\t']);
        return split < 0
            ? (value, string.Empty, append)
            : (value[..split], value[(split + 1)..].TrimStart(), append);
    }

    private static string CombineCommand(string program, string parameters, bool append)
    {
        program = program.Trim();
        parameters = parameters.Trim();
        string quotedProgram = program.Contains(' ') && !(program.StartsWith('"') && program.EndsWith('"'))
            ? $"\"{program}\""
            : program;
        string value = string.Join(" ", new[] { quotedProgram, parameters }.Where(part => part.Length > 0));
        if (append)
        {
            value = string.Join(" ", new[] { value, AppendFailureCountSwitch }.Where(part => part.Length > 0));
        }

        return value;
    }

    private static ClassicControlDefinition Control(
        ClassicControlKind kind,
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int cx,
        int cy,
        bool tabStop = false,
        bool isChecked = false,
        bool disabled = false) => new(kind, id, automationId, text, x, y, cx, cy)
    {
        TabStop = tabStop,
        Checked = isChecked,
        Disabled = disabled,
    };

    private static ClassicControlDefinition Combo(int id, string automationId, string name, int x, int y, int cx, int cy, bool disabled) =>
        new(ClassicControlKind.ComboBox, id, automationId, name, x, y, cx, cy)
        {
            TabStop = true,
            Disabled = disabled,
        };

    private static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int cx,
        int cy,
        bool tabStop,
        bool disabled) => new(ClassicControlKind.Edit, id, automationId, name, x, y, cx, cy)
    {
        TabStop = tabStop,
        Disabled = disabled,
    };

    private static ClassicControlDefinition Spinner(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int cx,
        int cy,
        long minimum,
        long maximum,
        bool disabled) => new(ClassicControlKind.Spinner, id, automationId, name, x, y, cx, cy)
    {
        TabStop = true,
        Disabled = disabled,
        Minimum = minimum,
        Maximum = maximum,
        Step = 1,
    };

    private sealed record ActionChoice(ServiceRecoveryActionKind Kind, string ResourceKey);
}

/// <summary>The Restart Computer Options child dialog from Services Properties RT_DIALOG 214.</summary>
internal sealed class ServiceRecoveryComputerOptionsDialog : ClassicDialog
{
    private readonly ClassicSpinBox _delay;
    private readonly CheckBox _sendMessage;
    private readonly TextBox _message;

    internal ServiceRecoveryComputerOptionsDialog(string title, long delayMinutes, bool sendMessage, string message)
        : base(CreateTemplate(title))
    {
        _delay = RequireControl<ClassicSpinBox>("ServicesRecoveryComputerDelay");
        _sendMessage = RequireControl<CheckBox>("ServicesRecoveryComputerMessageEnabled");
        _message = RequireControl<TextBox>("ServicesRecoveryComputerMessage");
        _delay.Text = delayMinutes.ToString(CultureInfo.InvariantCulture);
        _sendMessage.IsChecked = sendMessage;
        _message.Text = message;
        _sendMessage.Checked += (_, _) => UpdateMessageEnabled();
        _sendMessage.Unchecked += (_, _) => UpdateMessageEnabled();
        UpdateMessageEnabled();
    }

    internal long DelayMinutes { get; private set; }

    internal bool SendMessage { get; private set; }

    internal string Message { get; private set; } = string.Empty;

    protected override bool TryAccept()
    {
        if (!_delay.TryGetValue(out long delay) || delay < 0 || delay > uint.MaxValue / 60_000)
        {
            _ = ShowInvalidAsync();
            return false;
        }

        DelayMinutes = delay;
        SendMessage = _sendMessage.IsChecked == true;
        Message = _message.Text;
        return true;
    }

    private static ClassicDialogDefinition CreateTemplate(string title) => new(
        title,
        "filemgmt.dll.mui RT_DIALOG 214",
        252,
        148,
        [
            new ClassicControlDefinition(ClassicControlKind.Label, 307, "ServicesRecoveryComputerDelayLabel", ServicePropertiesStrings.Get("RecoveryComputerDelay"), 7, 10, 73, 8),
            new ClassicControlDefinition(ClassicControlKind.Spinner, 311, "ServicesRecoveryComputerDelay", ServicePropertiesStrings.Get("RecoveryComputerDelay"), 92, 7, 30, 14)
            {
                TabStop = true,
                Minimum = 0,
                Maximum = uint.MaxValue / 60_000,
            },
            new ClassicControlDefinition(ClassicControlKind.Label, 302, "ServicesRecoveryComputerMinutes", ServicePropertiesStrings.Get("RecoveryMinutes"), 130, 10, 46, 8),
            new ClassicControlDefinition(ClassicControlKind.CheckBox, 321, "ServicesRecoveryComputerMessageEnabled", ServicePropertiesStrings.Get("RecoveryComputerMessageEnabled"), 7, 35, 237, 10)
            {
                TabStop = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Edit, 308, "ServicesRecoveryComputerMessage", ServicePropertiesStrings.Get("RecoveryComputerMessageEnabled"), 19, 47, 225, 65)
            {
                TabStop = true,
                Multiline = true,
                Disabled = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Button, 1, "DialogPrimary", "OK", 140, 127, 50, 14)
            {
                TabStop = true,
                IsDefault = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Button, 2, "DialogSecondary", "Cancel", 194, 127, 50, 14)
            {
                TabStop = true,
            },
        ])
    {
        FontFace = ClassicDialogMetrics.TemplateFontFace,
        FontPointSize = 8,
    };

    private void UpdateMessageEnabled() => _message.IsEnabled = _sendMessage.IsChecked == true;

    private async Task ShowInvalidAsync() =>
        _ = await new ClassicMessageBox(
            ServicePropertiesStrings.Get("RecoveryComputerOptionsTitle"),
            ServicePropertiesStrings.Get("RecoveryComputerOptionsInvalid"),
            ClassicMessageIcon.Error,
            ClassicMessageButtons.Ok,
            textAutomationId: "ServicesPropertiesErrorText").ShowAsync(WindowNative.GetWindowHandle(this));
}
