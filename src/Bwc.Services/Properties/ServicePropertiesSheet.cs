using System.Text;
using Bwc.Core;
using Bwc.Scm;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Bwc.Services.Properties;

internal delegate Task<ServiceStatusRecord?> ServicePropertiesActionRunner(
    ServicePropertiesAction action,
    ServiceRecord service,
    IReadOnlyList<string>? startParameters,
    nint owner,
    CancellationToken cancellationToken);

/// <summary>The classic Services Properties sheet, starting with the General page.</summary>
internal sealed partial class ServicePropertiesSheet : ClassicPropertySheet
{
    private readonly ServicePropertiesTarget _target;
    private readonly ServicePropertiesActionRunner _actionRunner;
    private readonly ServicePropertiesGeneralPage _general;
    private readonly ServicePropertiesLogOnPage _logOn;
    private readonly ServicePropertiesRecoveryPage _recovery;
    private readonly ServicePropertiesDependenciesPage _dependencies;
    private readonly bool _isRemoteReadOnly;
    private bool _isActionRunning;

    internal ServicePropertiesSheet(
        ServicePropertiesTarget target,
        ServicePropertiesData data,
        ServicePropertiesActionRunner actionRunner)
        : base(Definition(data, target))
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        ArgumentNullException.ThrowIfNull(data);
        _actionRunner = actionRunner ?? throw new ArgumentNullException(nameof(actionRunner));
        if (_target.IsRemoteReadOnly != (_target.ComputerName is not null))
        {
            throw new ArgumentException("The Properties target's read-only state must match its computer name.", nameof(target));
        }

        if (!string.Equals(data.Service.ServiceName, _target.Service.ServiceName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The Properties data must match the captured service identity.", nameof(data));
        }

        _isRemoteReadOnly = _target.IsRemoteReadOnly;
        _general = new ServicePropertiesGeneralPage(this, data, _isRemoteReadOnly);
        _logOn = new ServicePropertiesLogOnPage(this, data, _isRemoteReadOnly);
        _recovery = new ServicePropertiesRecoveryPage(this, data, _isRemoteReadOnly);
        _dependencies = new ServicePropertiesDependenciesPage(this, _target.Manager, data);
    }

    internal bool IsActionRunning => _isActionRunning;

    internal bool IsRemoteReadOnly => _isRemoteReadOnly;

    internal IServiceManager ServiceManager => _target.Manager;

    internal nint WindowHandle => WindowNative.GetWindowHandle(this);

    internal T RequireSheetControl<T>(string automationId)
        where T : class =>
        RequireControl<T>(automationId);

    internal void OnStartupTypeChanged() => SetPageDirty(0, _general.HasStartupChange);

    internal void OnLogOnChanged() => SetPageDirty(1, _logOn.HasChanges);

    internal void OnRecoveryChanged() => SetPageDirty(2, _recovery.HasChanges);

    protected override async Task<bool> OnApplyPageAsync(int pageIndex)
    {
        if (_isRemoteReadOnly)
        {
            return false;
        }

        if (pageIndex == 1)
        {
            return await _logOn.ApplyAsync();
        }

        if (pageIndex == 2)
        {
            return await _recovery.ApplyAsync();
        }

        if (pageIndex != 0 || !_general.HasStartupChange)
        {
            return true;
        }

        ServiceStartupChoice? choice = _general.SelectedChoice;
        if (choice is null || choice.DelayedStart && choice.Mode != ServiceStartMode.Automatic)
        {
            await ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("InvalidStartupSelection"), "ServicesPropertiesErrorText");
            return false;
        }

        try
        {
            var change = new ServiceConfigurationChange(choice.Mode, choice.DelayedStart);
            ServiceConfigurationRecord current = _general.Configuration
                ?? throw new InvalidOperationException("The service configuration was unavailable during Apply.");
            await Task.Run(() => _target.Manager.ChangeConfiguration(_target.Service.ServiceName, change));
            _general.UpdateConfiguration(current with { StartMode = choice.Mode, DelayedStart = choice.DelayedStart });
            return true;
        }
        catch (ScmException exception) when (ServicePropertiesData.IsPartialUpdate(exception))
        {
            await ReloadAfterPartialUpdateAsync(exception);
            return false;
        }
        catch (ScmException exception)
        {
            await ShowPropertiesMessageAsync(ServicePropertiesData.ErrorText(exception), "ServicesPropertiesErrorText");
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Bwc.Core.Log.Warn($"Services startup configuration failed ({exception.GetType().Name}).");
            await ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("ConfigurationApplyFailed"), "ServicesPropertiesErrorText");
            return false;
        }
    }

    /// <summary>
    /// Reads the service again and shows its saved values on every page, because a partly applied write
    /// saved some of the requested changes. The message then says which changes were not saved.
    /// </summary>
    internal async Task ReloadAfterPartialUpdateAsync(ScmException exception)
    {
        ServicePropertiesData data = await ServicePropertiesData.ReadAsync(_target);
        _general.Reload(data);
        _logOn.Reload(data);
        _recovery.Reload(data);
        await ShowPropertiesMessageAsync(
            ServicePropertiesStrings.Get("PartialUpdateReloaded") + " " + ServicePropertiesData.ErrorText(exception),
            "ServicesPropertiesErrorText");
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (_isRemoteReadOnly && id is ServicePropertiesGeneralPage.StartButtonId
            or ServicePropertiesGeneralPage.StopButtonId
            or ServicePropertiesGeneralPage.PauseButtonId
            or ServicePropertiesGeneralPage.ResumeButtonId)
        {
            return;
        }

        switch (id)
        {
            case ServicePropertiesGeneralPage.StartButtonId:
                _ = RunActionAsync(ServicePropertiesAction.Start);
                return;
            case ServicePropertiesGeneralPage.StopButtonId:
                _ = RunActionAsync(ServicePropertiesAction.Stop);
                return;
            case ServicePropertiesGeneralPage.PauseButtonId:
                _ = RunActionAsync(ServicePropertiesAction.Pause);
                return;
            case ServicePropertiesGeneralPage.ResumeButtonId:
                _ = RunActionAsync(ServicePropertiesAction.Resume);
                return;
            default:
                base.OnCommand(id, automationId);
                return;
        }
    }

    protected override void OnApplyCompleted()
    {
        // A reload during Apply can change enabled states while every page is held disabled, and the release
        // restores the states from before. Set them again once the pages are released.
        _general.ApplyStatus(_general.Status);
        _logOn.RefreshEnablement();
        base.OnApplyCompleted();
    }

    protected override void OnActivePageChanged(int pageIndex)
    {
        if (pageIndex == 3)
        {
            _dependencies.Activate();
        }
        else
        {
            _dependencies.Deactivate();
        }
    }

    private static ClassicPropertySheetDefinition Definition(ServicePropertiesData data, ServicePropertiesTarget target)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(target);
        string displayName = data.Configuration?.DisplayName ?? data.Service.DisplayName;
        string computerName = target.IsRemoteReadOnly
            ? target.ComputerName ?? string.Empty
            : ServicePropertiesStrings.Get("PropertiesLocalComputer");
        ClassicDialogDefinition frame = new(
            ServicePropertiesStrings.Format("PropertiesCaptionFormat", displayName, computerName),
            "Services Properties sheet frame",
            270,
            258,
            [
                FrameButton(1, "ServicesPropertySheetOk", ServicePropertiesStrings.Get("PropertiesOk"), 102, 239, 50, 14, isDefault: true),
                FrameButton(2, "ServicesPropertySheetCancel", ServicePropertiesStrings.Get("PropertiesCancel"), 158, 239, 50, 14),
                FrameButton(ClassicPropertySheet.ApplyButtonId, "ServicesPropertySheetApply", ServicePropertiesStrings.Get("PropertiesApply"), 214, 239, 50, 14, disabled: true),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
        return new ClassicPropertySheetDefinition(
            frame,
            [new ClassicPropertySheetPageDefinition(
                ServicePropertiesStrings.Get("PropertiesTabGeneral"),
                ServicePropertiesGeneralPage.Template(data, target.IsRemoteReadOnly),
                6,
                18),
            new ClassicPropertySheetPageDefinition(
                ServicePropertiesStrings.Get("PropertiesTabLogOn"),
                ServicePropertiesLogOnPage.Template(data, target.IsRemoteReadOnly),
                6,
                18),
            new ClassicPropertySheetPageDefinition(
                ServicePropertiesStrings.Get("PropertiesTabRecovery"),
                ServicePropertiesRecoveryPage.Template(data, target.IsRemoteReadOnly),
                6,
                18),
            new ClassicPropertySheetPageDefinition(
                ServicePropertiesStrings.Get("PropertiesTabDependencies"),
                ServicePropertiesDependenciesPage.Template(data),
                6,
                18)]);
    }

    private async Task RunActionAsync(ServicePropertiesAction action)
    {
        if (_isActionRunning || _isRemoteReadOnly)
        {
            return;
        }

        _isActionRunning = true;
        _general.ApplyStatus(_general.Status);
        using var cancellation = new CancellationTokenSource();
        try
        {
            IReadOnlyList<string>? parameters = action == ServicePropertiesAction.Start
                ? ParseStartParameters(_general.StartParameters)
                : null;
            ServiceStatusRecord? status = await _actionRunner(
                action,
                _target.Service,
                parameters,
                WindowNative.GetWindowHandle(this),
                cancellation.Token);
            _general.ApplyStatus(status);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Bwc.Core.Log.Warn($"Services Properties action failed ({exception.GetType().Name}).");
            await ShowScmErrorAsync(ServicePropertiesStrings.Get("ActionFailed"));
        }
        finally
        {
            _isActionRunning = false;
            _general.ApplyStatus(_general.Status);
        }
    }

    private Task ShowScmErrorAsync(string message) =>
        ShowPropertiesMessageAsync(message, "ServicesPropertiesErrorText");

    internal async Task ShowPropertiesMessageAsync(string message, string automationId, bool isError = true)
    {
        var dialog = new ClassicMessageBox(
            ServicePropertiesStrings.Get("ActionErrorCaption"),
            isError ? ServicePropertiesStrings.Format("ActionErrorFormat", message) : message,
            isError ? ClassicMessageIcon.Error : ClassicMessageIcon.Information,
            ClassicMessageButtons.Ok,
            textAutomationId: automationId,
            selectableText: true);
        _ = await dialog.ShowAsync(WindowHandle);
    }

    private static IReadOnlyList<string> ParseStartParameters(string parameters)
    {
        var arguments = new List<string>();
        var argument = new StringBuilder();
        bool quoted = false;
        bool started = false;
        for (int index = 0; index < parameters.Length;)
        {
            char current = parameters[index];
            if (char.IsWhiteSpace(current) && !quoted)
            {
                if (started)
                {
                    arguments.Add(argument.ToString());
                    argument.Clear();
                    started = false;
                }

                index++;
                continue;
            }

            if (current == '\\')
            {
                int start = index;
                while (index < parameters.Length && parameters[index] == '\\')
                {
                    index++;
                }

                int slashes = index - start;
                if (index < parameters.Length && parameters[index] == '"')
                {
                    argument.Append('\\', slashes / 2);
                    if ((slashes & 1) != 0)
                    {
                        argument.Append('"');
                    }
                    else
                    {
                        quoted = !quoted;
                    }

                    started = true;
                    index++;
                }
                else
                {
                    argument.Append('\\', slashes);
                    started = true;
                }

                continue;
            }

            if (current == '"')
            {
                quoted = !quoted;
                started = true;
                index++;
                continue;
            }

            argument.Append(current);
            started = true;
            index++;
        }

        if (started)
        {
            arguments.Add(argument.ToString());
        }

        return arguments;
    }

    private static ClassicControlDefinition FrameButton(
        int id,
        string automationId,
        string text,
        int x,
        int y,
        int cx,
        int cy,
        bool isDefault = false,
        bool disabled = false) => new(ClassicControlKind.Button, id, automationId, text, x, y, cx, cy)
    {
        IsDefault = isDefault,
        TabStop = true,
        Disabled = disabled,
    };
}
