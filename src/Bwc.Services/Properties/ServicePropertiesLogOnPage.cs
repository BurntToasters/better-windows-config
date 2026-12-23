using Bwc.Scm;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Services.Properties;

/// <summary>The account and interaction controls from Services Properties RT_DIALOG 212.</summary>
internal sealed class ServicePropertiesLogOnPage
{
    internal const int LocalSystemId = 226;
    internal const int ThisAccountId = 227;
    internal const int BrowseId = 245;

    private readonly ServicePropertiesSheet _sheet;
    private ServicePropertiesData _data;
    private readonly bool _isRemoteReadOnly;
    private readonly RadioButton _localSystem;
    private readonly RadioButton _thisAccount;
    private readonly CheckBox _interactWithDesktop;
    private readonly TextBox _account;
    private readonly Button _browse;
    private readonly PasswordBox _password;
    private readonly PasswordBox _confirmation;
    private string _initialAccount;
    private bool _initialInteractWithDesktop;
    private bool _validationFailed;
    private bool _suppressEdits;

    internal ServicePropertiesLogOnPage(ServicePropertiesSheet sheet, ServicePropertiesData data, bool isRemoteReadOnly)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        _sheet = sheet;
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _isRemoteReadOnly = isRemoteReadOnly;

        _localSystem = sheet.RequireSheetControl<RadioButton>("ServicesLogOnLocalSystem");
        _thisAccount = sheet.RequireSheetControl<RadioButton>("ServicesLogOnThisAccount");
        _interactWithDesktop = sheet.RequireSheetControl<CheckBox>("ServicesLogOnInteractDesktop");
        _account = sheet.RequireSheetControl<TextBox>("ServicesLogOnAccount");
        _browse = sheet.RequireSheetControl<Button>("ServicesLogOnBrowse");
        _password = sheet.RequireSheetControl<PasswordBox>("ServicesLogOnPassword");
        _confirmation = sheet.RequireSheetControl<PasswordBox>("ServicesLogOnConfirmPassword");

        ServiceConfigurationRecord? configuration = data.Configuration;
        _initialAccount = configuration?.Account ?? string.Empty;
        _initialInteractWithDesktop = configuration?.InteractWithDesktop == true;
        bool isLocalSystem = IsLocalSystem(_initialAccount);
        _localSystem.IsChecked = isLocalSystem;
        _thisAccount.IsChecked = !isLocalSystem;
        _interactWithDesktop.IsChecked = _initialInteractWithDesktop;
        _account.Text = isLocalSystem ? string.Empty : _initialAccount;

        bool unavailable = configuration is null;
        if (unavailable)
        {
            string message = ServicePropertiesStrings.Get("LogOnConfigurationUnavailable");
            TextBlock status = sheet.RequireSheetControl<TextBlock>("ServicesLogOnStatus");
            status.Text = message;
            AutomationProperties.SetName(status, message);
        }

        _localSystem.IsEnabled = !unavailable && !isRemoteReadOnly;
        _thisAccount.IsEnabled = !unavailable && !isRemoteReadOnly;
        _account.IsEnabled = !unavailable && !isRemoteReadOnly && !isLocalSystem;
        _browse.IsEnabled = !unavailable && !isRemoteReadOnly && !isLocalSystem;
        _password.IsEnabled = !unavailable && !isRemoteReadOnly && !isLocalSystem;
        _confirmation.IsEnabled = !unavailable && !isRemoteReadOnly && !isLocalSystem;
        _interactWithDesktop.IsEnabled = !unavailable && !isRemoteReadOnly && isLocalSystem;

        _localSystem.Checked += (_, _) => OnAccountModeChanged();
        _thisAccount.Checked += (_, _) => OnAccountModeChanged();
        _interactWithDesktop.Checked += (_, _) => OnEdited();
        _interactWithDesktop.Unchecked += (_, _) => OnEdited();
        _account.TextChanged += (_, _) => OnEdited();
        _password.PasswordChanged += (_, _) => OnEdited();
        _confirmation.PasswordChanged += (_, _) => OnEdited();
        _browse.Click += async (_, _) => await RunGuardedAsync(BrowseAsync, "account browse");
        UpdateEnablement();
    }

    internal static ClassicDialogDefinition Template(ServicePropertiesData data, bool isRemoteReadOnly = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        bool unavailable = data.Configuration is null;
        bool localSystem = IsLocalSystem(data.Configuration?.Account);
        bool thisAccount = !localSystem;
        bool remote = isRemoteReadOnly || unavailable;
        return new ClassicDialogDefinition(
            "Log On",
            "filemgmt.dll.mui RT_DIALOG 212",
            252,
            218,
            [
                Control(ClassicControlKind.Label, -1, "ServicesLogOnAsLabel", ServicePropertiesStrings.Get("LogOnAs"), 7, 7, 238, 8),
                Control(ClassicControlKind.RadioButton, LocalSystemId, "ServicesLogOnLocalSystem", ServicePropertiesStrings.Get("LogOnLocalSystem"), 7, 22, 238, 10, tabStop: true, isChecked: localSystem, disabled: remote),
                Control(ClassicControlKind.CheckBox, 228, "ServicesLogOnInteractDesktop", ServicePropertiesStrings.Get("LogOnInteractDesktop"), 18, 34, 227, 10, tabStop: true, isChecked: data.Configuration?.InteractWithDesktop == true, disabled: remote || !localSystem),
                Control(ClassicControlKind.RadioButton, ThisAccountId, "ServicesLogOnThisAccount", ServicePropertiesStrings.Get("LogOnThisAccount"), 7, 52, 80, 10, tabStop: true, isChecked: thisAccount, disabled: remote),
                Edit(234, "ServicesLogOnAccount", ServicePropertiesStrings.Get("LogOnThisAccount"), 87, 50, 103, 14, tabStop: true, disabled: remote || localSystem),
                Control(ClassicControlKind.Button, BrowseId, "ServicesLogOnBrowse", ServicePropertiesStrings.Get("LogOnBrowse"), 195, 50, 50, 14, tabStop: true, disabled: remote || localSystem),
                Control(ClassicControlKind.Label, 303, "ServicesLogOnPasswordLabel", ServicePropertiesStrings.Get("LogOnPassword"), 18, 71, 69, 8),
                Password(230, "ServicesLogOnPassword", ServicePropertiesStrings.Get("LogOnPassword"), 87, 68, 104, 14, disabled: remote || localSystem),
                Control(ClassicControlKind.Label, 304, "ServicesLogOnConfirmPasswordLabel", ServicePropertiesStrings.Get("LogOnConfirmPassword"), 18, 89, 69, 8),
                Password(231, "ServicesLogOnConfirmPassword", ServicePropertiesStrings.Get("LogOnConfirmPassword"), 87, 86, 104, 14, disabled: remote || localSystem),
                Control(ClassicControlKind.Label, -2, "ServicesLogOnStatus", unavailable ? ServicePropertiesStrings.Get("LogOnConfigurationUnavailable") : string.Empty, 7, 106, 238, 10),
            ])
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    internal bool HasChanges
    {
        get
        {
            string selectedAccount = SelectedAccount();
            bool selectedInteract = _localSystem.IsChecked == true && _interactWithDesktop.IsChecked == true;
            bool thisAccountSelected = _thisAccount.IsChecked == true;
            return _validationFailed
                || !AccountEquals(selectedAccount, _initialAccount)
                || selectedInteract != _initialInteractWithDesktop
                || (thisAccountSelected && (_password.Password.Length > 0 || _confirmation.Password.Length > 0));
        }
    }

    internal async Task<bool> ApplyAsync()
    {
        if (_isRemoteReadOnly)
        {
            return false;
        }

        if (!HasChanges)
        {
            return true;
        }

        string accountName = SelectedAccount();
        if (!IsValidAccount(accountName))
        {
            return await RejectAsync(ServicePropertiesStrings.Get("LogOnInvalidAccount"));
        }

        bool thisAccountSelected = _thisAccount.IsChecked == true;
        string password = thisAccountSelected ? _password.Password : string.Empty;
        string confirmation = thisAccountSelected ? _confirmation.Password : string.Empty;
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            return await RejectAsync(ServicePropertiesStrings.Get("LogOnPasswordsMismatch"));
        }

        bool interact = _localSystem.IsChecked == true && _interactWithDesktop.IsChecked == true;
        bool accountChanged = !AccountEquals(accountName, _initialAccount);
        bool interactionChanged = interact != _initialInteractWithDesktop;
        ServiceAccountChange account = password.Length == 0
            ? ServiceAccountChange.WithoutPasswordChange(accountName, interact)
            : new ServiceAccountChange(accountName, password.AsMemory(), interact);
        try
        {
            var change = new ServiceConfigurationChange(Account: account);
            await Task.Run(() => _sheet.ServiceManager.ChangeConfiguration(_data.Service.ServiceName, change));
        }
        catch (ScmException exception) when (ServicePropertiesData.IsPartialUpdate(exception))
        {
            await _sheet.ReloadAfterPartialUpdateAsync(exception);
            return false;
        }
        catch (ScmException exception)
        {
            _validationFailed = true;
            _sheet.OnLogOnChanged();
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesData.ErrorText(exception), "ServicesPropertiesErrorText");
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Bwc.Core.Log.Warn($"Services logon configuration failed ({exception.GetType().Name}).");
            _validationFailed = true;
            _sheet.OnLogOnChanged();
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("LogOnApplyFailed"), "ServicesPropertiesErrorText");
            return false;
        }
        finally
        {
            ClearPasswords();
        }

        ServiceConfigurationRecord? current = _data.Configuration;
        if (current is not null)
        {
            _data = _data with
            {
                Configuration = current with { Account = accountName, InteractWithDesktop = interact },
            };
        }

        _initialAccount = accountName;
        _initialInteractWithDesktop = interact;
        _validationFailed = false;
        _sheet.OnLogOnChanged();

        if (accountChanged)
        {
            await _sheet.ShowPropertiesMessageAsync(
                ServicePropertiesStrings.Get("LogOnRestartRequired"),
                "ServicesLogOnRestartText",
                isError: false);
            if (!IsBuiltInAccount(accountName))
            {
                bool grantSucceeded = false;
                try
                {
                    await Task.Run(() => _sheet.ServiceManager.GrantLogonRight(_data.Service.ServiceName, accountName));
                    grantSucceeded = true;
                }
                catch (ScmException exception)
                {
                    string messageKey = string.Equals(exception.Operation, "LookupAccountName", StringComparison.Ordinal)
                        ? "LogOnRightAccountLookupFailed"
                        : "LogOnRightGrantFailed";
                    await _sheet.ShowPropertiesMessageAsync(
                        ServicePropertiesStrings.Get(messageKey) + " " + ServicePropertiesData.ErrorText(exception),
                        "ServicesLogOnRightErrorText");
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Bwc.Core.Log.Warn($"Services logon right grant failed ({exception.GetType().Name}).");
                    await _sheet.ShowPropertiesMessageAsync(
                        ServicePropertiesStrings.Get("LogOnRightGrantFailed"),
                        "ServicesLogOnRightErrorText");
                }

                if (grantSucceeded)
                {
                    await _sheet.ShowPropertiesMessageAsync(
                        ServicePropertiesStrings.Get("LogOnRightGrantSucceeded"),
                        "ServicesLogOnRightSuccessText",
                        isError: false);
                }
            }
        }

        _ = interactionChanged;
        return true;
    }

    /// <summary>Replaces the account state with the configuration the service holds after a partly applied write.</summary>
    internal void Reload(ServicePropertiesData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        if (data.Configuration is not { } configuration)
        {
            return;
        }

        _initialAccount = configuration.Account;
        _initialInteractWithDesktop = configuration.InteractWithDesktop;
        bool isLocalSystem = IsLocalSystem(_initialAccount);
        _suppressEdits = true;
        try
        {
            _localSystem.IsChecked = isLocalSystem;
            _thisAccount.IsChecked = !isLocalSystem;
            _interactWithDesktop.IsChecked = _initialInteractWithDesktop;
            _account.Text = isLocalSystem ? string.Empty : _initialAccount;
            ClearPasswords();
        }
        finally
        {
            _suppressEdits = false;
        }

        _validationFailed = false;
        UpdateEnablement();
        _sheet.OnLogOnChanged();
    }

    internal void RefreshEnablement() => UpdateEnablement();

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

    private void OnAccountModeChanged()
    {
        if (_localSystem.IsChecked == true)
        {
            ClearPasswords();
        }

        _validationFailed = false;
        UpdateEnablement();
        OnEdited();
    }

    private void OnEdited()
    {
        if (_suppressEdits)
        {
            return;
        }

        _validationFailed = false;
        _sheet.OnLogOnChanged();
    }

    private void UpdateEnablement()
    {
        bool localSystem = _localSystem.IsChecked == true;
        bool canEdit = !_isRemoteReadOnly && _data.Configuration is not null;
        _account.IsEnabled = canEdit && !localSystem;
        _browse.IsEnabled = canEdit && !localSystem;
        _password.IsEnabled = canEdit && !localSystem;
        _confirmation.IsEnabled = canEdit && !localSystem;
        _interactWithDesktop.IsEnabled = canEdit && localSystem;
    }

    private async Task BrowseAsync()
    {
        if (_isRemoteReadOnly || _data.Configuration is null || _localSystem.IsChecked == true)
        {
            return;
        }

        ServiceAccountPicker.Outcome outcome = ServiceAccountPicker.Show(_sheet.WindowHandle, out string? accountName);
        if (outcome == ServiceAccountPicker.Outcome.Cancelled)
        {
            return;
        }

        if (outcome == ServiceAccountPicker.Outcome.Selected && !string.IsNullOrWhiteSpace(accountName))
        {
            _account.Text = accountName;
            _ = _account.Focus(Microsoft.UI.Xaml.FocusState.Keyboard);
            return;
        }

        var prompt = new TextPromptDialog(
            ServicePropertiesStrings.Get("LogOnBrowseTitle"),
            ServicePropertiesStrings.Get("LogOnBrowsePrompt"),
            _account.Text);
        if (await prompt.ShowAsync(_sheet.WindowHandle))
        {
            _account.Text = prompt.Value;
            _ = _account.Focus(Microsoft.UI.Xaml.FocusState.Keyboard);
        }
    }

    private async Task<bool> RejectAsync(string message)
    {
        _validationFailed = true;
        ClearPasswords();
        _sheet.OnLogOnChanged();
        await _sheet.ShowPropertiesMessageAsync(message, "ServicesPropertiesErrorText");
        return false;
    }

    private void ClearPasswords()
    {
        _suppressEdits = true;
        try
        {
            _password.Password = string.Empty;
            _confirmation.Password = string.Empty;
        }
        finally
        {
            _suppressEdits = false;
        }
    }

    private string SelectedAccount() => _localSystem.IsChecked == true ? "LocalSystem" : _account.Text.Trim();

    private static bool IsValidAccount(string accountName) =>
        !string.IsNullOrWhiteSpace(accountName)
        && string.Equals(accountName, accountName.Trim(), StringComparison.Ordinal)
        && !accountName.Any(char.IsControl)
        && !accountName.StartsWith('\\')
        && !accountName.EndsWith('\\')
        && !accountName.Contains("\\\\", StringComparison.Ordinal);

    private static bool IsLocalSystem(string? accountName) => accountName is not null
        && (accountName.Equals("LocalSystem", StringComparison.OrdinalIgnoreCase)
            || accountName.Equals("Local System", StringComparison.OrdinalIgnoreCase)
            || accountName.Equals("NT AUTHORITY\\LocalSystem", StringComparison.OrdinalIgnoreCase));

    private static bool IsBuiltInAccount(string accountName) => IsLocalSystem(accountName)
        || accountName.Equals("NT AUTHORITY\\LocalService", StringComparison.OrdinalIgnoreCase)
        || accountName.Equals("NT AUTHORITY\\NetworkService", StringComparison.OrdinalIgnoreCase)
        || accountName.Equals("LocalService", StringComparison.OrdinalIgnoreCase)
        || accountName.Equals("NetworkService", StringComparison.OrdinalIgnoreCase);

    private static bool AccountEquals(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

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

    private static ClassicControlDefinition Edit(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int cx,
        int cy,
        bool tabStop = false,
        bool disabled = false) => new(ClassicControlKind.Edit, id, automationId, name, x, y, cx, cy)
    {
        TabStop = tabStop,
        Disabled = disabled,
    };

    private static ClassicControlDefinition Password(
        int id,
        string automationId,
        string name,
        int x,
        int y,
        int cx,
        int cy,
        bool disabled = false) => new(ClassicControlKind.PasswordEdit, id, automationId, name, x, y, cx, cy)
    {
        // Tab eligibility belongs to the template; live enablement can change after a radio selection.
        TabStop = true,
        Disabled = disabled,
    };
}
