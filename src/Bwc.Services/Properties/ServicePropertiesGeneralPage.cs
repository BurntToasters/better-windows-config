using Bwc.Scm;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Services.Properties;

internal enum ServicePropertiesAction
{
    Start,
    Stop,
    Pause,
    Resume,
}

internal sealed record ServiceStartupChoice(string Label, ServiceStartMode Mode, bool DelayedStart);

/// <summary>The General page control ids and its UIA-backed values.</summary>
internal sealed class ServicePropertiesGeneralPage
{
    internal const int StartButtonId = 217;
    internal const int StopButtonId = 218;
    internal const int PauseButtonId = 219;
    internal const int ResumeButtonId = 220;

    private readonly ServicePropertiesSheet _sheet;
    private ServicePropertiesData _data;
    private readonly ComboBox _startupType;
    private readonly TextBox _startParameters;
    private readonly TextBlock _statusText;
    private readonly Button _start;
    private readonly Button _stop;
    private readonly Button _pause;
    private readonly Button _resume;
    private readonly List<ServiceStartupChoice> _choices = [];
    private int _initialChoice = -1;

    internal ServicePropertiesGeneralPage(ServicePropertiesSheet sheet, ServicePropertiesData data, bool isRemoteReadOnly)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        _sheet = sheet;
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _startupType = sheet.RequireSheetControl<ComboBox>("ServicesGeneralStartupType");
        _startParameters = sheet.RequireSheetControl<TextBox>("ServicesGeneralStartParameters");
        _statusText = sheet.RequireSheetControl<TextBlock>("ServicesGeneralStatus");
        _start = sheet.RequireSheetControl<Button>("ServicesGeneralStart");
        _stop = sheet.RequireSheetControl<Button>("ServicesGeneralStop");
        _pause = sheet.RequireSheetControl<Button>("ServicesGeneralPause");
        _resume = sheet.RequireSheetControl<Button>("ServicesGeneralResume");

        sheet.RequireSheetControl<TextBox>("ServicesGeneralServiceName").Text = data.Service.ServiceName;
        sheet.RequireSheetControl<TextBox>("ServicesGeneralDisplayName").Text = data.Configuration?.DisplayName ?? data.Service.DisplayName;
        sheet.RequireSheetControl<TextBox>("ServicesGeneralDescription").Text = data.Configuration is { } configuration
            ? configuration.Description
            : ServicePropertiesData.ErrorText(data.ConfigurationError!);
        sheet.RequireSheetControl<TextBox>("ServicesGeneralBinaryPath").Text = data.Configuration?.BinaryPath
            ?? ServicePropertiesStrings.Get("ConfigurationUnavailableValue");
        SetStatusText(StatusValue(data));

        if (data.Configuration is null)
        {
            sheet.RequireSheetControl<TextBlock>("ServicesGeneralDescriptionLabel").Text = ServicePropertiesStrings.Get("GeneralConfigurationUnavailable");
            _startupType.IsEnabled = false;
        }
        else
        {
            AddChoices(data.Configuration);
        }

        if (isRemoteReadOnly)
        {
            _startupType.IsEnabled = false;
            _startParameters.IsEnabled = false;
        }

        _startupType.SelectionChanged += (_, _) => _sheet.OnStartupTypeChanged();
        ApplyStatus(data.Status, data.StatusError);
    }

    internal static ClassicDialogDefinition Template(ServicePropertiesData data, bool isRemoteReadOnly = false) => new(
        "General",
        "filemgmt.dll.mui RT_DIALOG 211",
        252,
        218,
        [
            Control(ClassicControlKind.Label, 262, "ServicesGeneralServiceNameLabel", ServicePropertiesStrings.Get("GeneralServiceName"), 7, 9, 58, 8),
            Edit(214, "ServicesGeneralServiceName", ServicePropertiesStrings.Get("GeneralServiceName"), 67, 9, 178, 12, readOnly: true, tabStop: true, borderless: true),
            Control(ClassicControlKind.Label, 264, "ServicesGeneralDisplayNameLabel", ServicePropertiesStrings.Get("GeneralDisplayName"), 7, 24, 57, 8),
            Edit(213, "ServicesGeneralDisplayName", ServicePropertiesStrings.Get("GeneralDisplayName"), 67, 24, 178, 12, readOnly: true, borderless: true),
            Control(ClassicControlKind.Label, 305, "ServicesGeneralDescriptionLabel", ServicePropertiesStrings.Get("GeneralDescription"), 7, 43, 57, 8),
            Edit(221, "ServicesGeneralDescription", ServicePropertiesStrings.Get("GeneralDescription"), 67, 40, 178, 22, readOnly: true, multiline: true),
            Control(ClassicControlKind.Label, 283, "ServicesGeneralPathLabel", ServicePropertiesStrings.Get("GeneralPath"), 7, 69, 65, 8),
            Edit(215, "ServicesGeneralBinaryPath", ServicePropertiesStrings.Get("GeneralPath"), 7, 79, 238, 12, readOnly: true, borderless: true),
            Control(ClassicControlKind.Label, 285, "ServicesGeneralStartupTypeLabel", ServicePropertiesStrings.Get("GeneralStartupType"), 7, 96, 55, 8),
            Control(ClassicControlKind.ComboBox, 224, "ServicesGeneralStartupType", PlainControlName("GeneralStartupType"), 67, 94, 178, 16, tabStop: true, disabled: isRemoteReadOnly),
            Control(ClassicControlKind.Label, -1, "ServicesGeneralSeparator", string.Empty, 7, 130, 237, 1),
            Control(ClassicControlKind.Label, 284, "ServicesGeneralStatusLabel", ServicePropertiesStrings.Get("GeneralServiceStatus"), 7, 137, 58, 8),
            Control(ClassicControlKind.Label, 216, "ServicesGeneralStatus", ServicePropertiesStrings.Get("StatusUnknown"), 67, 137, 178, 8),
            Button(StartButtonId, "ServicesGeneralStart", ServicePropertiesStrings.Get("GeneralStart"), 7, 152, 56, 14, disabled: isRemoteReadOnly || !CanStart(data.Status, data.Configuration)),
            Button(StopButtonId, "ServicesGeneralStop", ServicePropertiesStrings.Get("GeneralStop"), 67, 152, 56, 14, disabled: isRemoteReadOnly || !CanStop(data.Status)),
            Button(PauseButtonId, "ServicesGeneralPause", ServicePropertiesStrings.Get("GeneralPause"), 127, 152, 57, 14, disabled: isRemoteReadOnly || !CanPause(data.Status)),
            Button(ResumeButtonId, "ServicesGeneralResume", ServicePropertiesStrings.Get("GeneralResume"), 189, 152, 56, 14, disabled: isRemoteReadOnly || !CanResume(data.Status)),
            Control(ClassicControlKind.Label, -1, "ServicesGeneralStartHelp", ServicePropertiesStrings.Get("GeneralStartHelp"), 7, 173, 238, 25, wrapText: true),
            Control(ClassicControlKind.Label, 263, "ServicesGeneralStartParametersLabel", ServicePropertiesStrings.Get("GeneralStartParameters"), 7, 204, 72, 8),
            Edit(225, "ServicesGeneralStartParameters", PlainControlName("GeneralStartParameters"), 79, 201, 166, 14, tabStop: true, disabled: isRemoteReadOnly),
        ])
    {
        FontFace = ClassicDialogMetrics.TemplateFontFace,
        FontPointSize = 8,
    };

    internal ServiceConfigurationRecord? Configuration => _data.Configuration;

    internal ServiceStartupChoice? SelectedChoice =>
        _startupType.SelectedIndex >= 0 && _startupType.SelectedIndex < _choices.Count
            ? _choices[_startupType.SelectedIndex]
            : null;

    internal bool HasStartupChange => _data.Configuration is not null && _startupType.SelectedIndex != _initialChoice;

    internal ServiceStatusRecord? Status => _data.Status;

    internal string StartParameters => _startParameters.Text ?? string.Empty;

    internal void UpdateConfiguration(ServiceConfigurationRecord configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _data = _data with { Configuration = configuration, ConfigurationError = null };
        _initialChoice = _choices.FindIndex(choice =>
            choice.Mode == configuration.StartMode && choice.DelayedStart == configuration.DelayedStart);
        if (_initialChoice >= 0)
        {
            _startupType.SelectedIndex = _initialChoice;
        }
    }

    /// <summary>Replaces the startup type and status with the values the service holds after a partly applied write.</summary>
    internal void Reload(ServicePropertiesData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        if (data.Configuration is { } configuration)
        {
            UpdateConfiguration(configuration);
        }

        ApplyStatus(data.Status, data.StatusError);
        _sheet.OnStartupTypeChanged();
    }

    internal void ApplyStatus(ServiceStatusRecord? status, ScmException? error = null)
    {
        if (status is not null)
        {
            _data = _data with { Status = status, StatusError = null };
            SetStatusText(StatusText(status.State));
        }
        else if (error is not null && _data.Status is null)
        {
            _data = _data with { StatusError = error };
            SetStatusText(ServicePropertiesData.ErrorText(error));
        }

        ServiceStatusRecord? current = _data.Status;
        _start.IsEnabled = !_sheet.IsRemoteReadOnly && !_sheet.IsActionRunning && CanStart(current, _data.Configuration);
        _stop.IsEnabled = !_sheet.IsRemoteReadOnly && !_sheet.IsActionRunning && CanStop(current);
        _pause.IsEnabled = !_sheet.IsRemoteReadOnly && !_sheet.IsActionRunning && CanPause(current);
        _resume.IsEnabled = !_sheet.IsRemoteReadOnly && !_sheet.IsActionRunning && CanResume(current);
    }

    private void SetStatusText(string text)
    {
        _statusText.Text = text;
        AutomationProperties.SetName(_statusText, text);
    }

    internal static bool CanStart(ServiceStatusRecord? status, ServiceConfigurationRecord? configuration) =>
        status?.State == ServiceState.Stopped && configuration?.StartMode != ServiceStartMode.Disabled;

    internal static bool CanStop(ServiceStatusRecord? status) =>
        status is { State: ServiceState.Running or ServiceState.Paused } &&
        status.AcceptedControls.HasFlag(ServiceAcceptedControls.Stop);

    internal static bool CanPause(ServiceStatusRecord? status) =>
        status is { State: ServiceState.Running } &&
        status.AcceptedControls.HasFlag(ServiceAcceptedControls.PauseContinue);

    internal static bool CanResume(ServiceStatusRecord? status) =>
        status is { State: ServiceState.Paused } &&
        status.AcceptedControls.HasFlag(ServiceAcceptedControls.PauseContinue);

    private void AddChoices(ServiceConfigurationRecord configuration)
    {
        AddChoice(ServicePropertiesStrings.Get("StartupAutomatic"), ServiceStartMode.Automatic, delayedStart: false);
        AddChoice(ServicePropertiesStrings.Get("StartupAutomaticDelayed"), ServiceStartMode.Automatic, delayedStart: true);
        AddChoice(ServicePropertiesStrings.Get("StartupManual"), ServiceStartMode.Manual, delayedStart: false);
        AddChoice(ServicePropertiesStrings.Get("StartupDisabled"), ServiceStartMode.Disabled, delayedStart: false);

        int selected = _choices.FindIndex(choice =>
            choice.Mode == configuration.StartMode && choice.DelayedStart == configuration.DelayedStart);
        if (selected < 0)
        {
            string unknown = configuration.StartMode switch
            {
                ServiceStartMode.Boot => ServicePropertiesStrings.Get("StartupBoot"),
                ServiceStartMode.System => ServicePropertiesStrings.Get("StartupSystem"),
                _ => ServicePropertiesStrings.Get("StartupUnknown"),
            };
            _choices.Add(new ServiceStartupChoice(unknown, configuration.StartMode, configuration.DelayedStart));
            _startupType.Items.Add(unknown);
            selected = _choices.Count - 1;
            _startupType.IsEnabled = false;
        }

        _startupType.SelectedIndex = selected;
        _initialChoice = selected;
    }

    private void AddChoice(string label, ServiceStartMode mode, bool delayedStart)
    {
        _choices.Add(new ServiceStartupChoice(label, mode, delayedStart));
        _startupType.Items.Add(label);
    }

    private static string StatusValue(ServicePropertiesData data) => data.Status is { } status
        ? StatusText(status.State)
        : ServicePropertiesData.ErrorText(data.StatusError!);

    private static string PlainControlName(string key) =>
        ServicePropertiesStrings.Get(key).Replace("&", string.Empty, StringComparison.Ordinal);

    private static string StatusText(ServiceState state) => ServicePropertiesStrings.Get(state switch
    {
        ServiceState.Stopped => "StatusStopped",
        ServiceState.StartPending => "StatusStartPending",
        ServiceState.StopPending => "StatusStopPending",
        ServiceState.Running => "StatusRunning",
        ServiceState.ContinuePending => "StatusContinuePending",
        ServiceState.PausePending => "StatusPausePending",
        ServiceState.Paused => "StatusPaused",
        _ => "StatusUnknown",
    });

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
        bool disabled = false,
        bool wrapText = false) => new(kind, id, automationId, text, x, y, cx, cy)
    {
        TabStop = tabStop,
        Disabled = disabled,
        WrapText = wrapText,
    };

    private static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int cx,
        int cy,
        bool readOnly = false,
        bool multiline = false,
        bool tabStop = false,
        bool disabled = false,
        bool borderless = false) => new(ClassicControlKind.Edit, id, automationId, name, x, y, cx, cy)
    {
        ReadOnly = readOnly,
        Borderless = borderless,
        Multiline = multiline,
        TabStop = tabStop,
        Disabled = disabled,
    };

    private static ClassicControlDefinition Button(
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int cx,
        int cy,
        bool disabled) => new(ClassicControlKind.Button, id, automationId, text, x, y, cx, cy)
    {
        TabStop = true,
        Disabled = disabled,
    };
}
