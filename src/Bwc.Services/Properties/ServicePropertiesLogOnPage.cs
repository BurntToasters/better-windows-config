using Bwc.Core;
using Bwc.Scm;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Services.Properties.ServicePropertiesControls;

namespace Bwc.Services.Properties;

/// <summary>The account and interaction controls from Services Properties RT_DIALOG 212.</summary>
internal sealed class ServicePropertiesLogOnPage
{
    internal const int LocalSystemId = 226;
    internal const int ThisAccountId = 227;
    internal const int BrowseId = 245;

    private readonly ServicePropertiesSheet _sheet;
    private ServicePropertiesData _data;
    private readonly bool _isReadOnly;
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
    private bool _passwordNotSaved;
    private bool _suppressEdits;

    internal ServicePropertiesLogOnPage(ServicePropertiesSheet sheet, ServicePropertiesData data, bool isReadOnly)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        _sheet = sheet;
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _isReadOnly = isReadOnly;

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

        _localSystem.IsEnabled = !unavailable && !isReadOnly;
        _thisAccount.IsEnabled = !unavailable && !isReadOnly;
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

    internal static ClassicDialogDefinition Template(ServicePropertiesData data, bool isReadOnly)
    {
        ArgumentNullException.ThrowIfNull(data);
        bool unavailable = data.Configuration is null;
        bool localSystem = IsLocalSystem(data.Configuration?.Account);
        bool thisAccount = !localSystem;
        bool disabled = isReadOnly || unavailable;
        return new ClassicDialogDefinition(
            "Log On",
            "filemgmt.dll.mui RT_DIALOG 212",
            252,
            218,
            [
                Control(ClassicControlKind.Label, -1, "ServicesLogOnAsLabel", ServicePropertiesStrings.Get("LogOnAs"), 7, 7, 238, 8),
                Control(ClassicControlKind.RadioButton, LocalSystemId, "ServicesLogOnLocalSystem", ServicePropertiesStrings.Get("LogOnLocalSystem"), 7, 22, 238, 10, tabStop: true, isChecked: localSystem, disabled: disabled),
                Control(ClassicControlKind.CheckBox, 228, "ServicesLogOnInteractDesktop", ServicePropertiesStrings.Get("LogOnInteractDesktop"), 18, 34, 227, 10, tabStop: true, isChecked: data.Configuration?.InteractWithDesktop == true, disabled: disabled || !localSystem),
                Control(ClassicControlKind.RadioButton, ThisAccountId, "ServicesLogOnThisAccount", ServicePropertiesStrings.Get("LogOnThisAccount"), 7, 52, 80, 10, tabStop: true, isChecked: thisAccount, disabled: disabled),
                Edit(234, "ServicesLogOnAccount", ServicePropertiesStrings.Get("LogOnThisAccount"), 87, 50, 103, 14, tabStop: true, disabled: disabled || localSystem),
                Control(ClassicControlKind.Button, BrowseId, "ServicesLogOnBrowse", ServicePropertiesStrings.Get("LogOnBrowse"), 195, 50, 50, 14, tabStop: true, disabled: disabled || localSystem),
                Control(ClassicControlKind.Label, 303, "ServicesLogOnPasswordLabel", ServicePropertiesStrings.Get("LogOnPassword"), 18, 71, 69, 8),
                Password(230, "ServicesLogOnPassword", ServicePropertiesStrings.Get("LogOnPassword"), 87, 68, 104, 14, disabled: disabled || localSystem),
                Control(ClassicControlKind.Label, 304, "ServicesLogOnConfirmPasswordLabel", ServicePropertiesStrings.Get("LogOnConfirmPassword"), 18, 89, 69, 8),
                Password(231, "ServicesLogOnConfirmPassword", ServicePropertiesStrings.Get("LogOnConfirmPassword"), 87, 86, 104, 14, disabled: disabled || localSystem),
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
                || _passwordNotSaved
                || !AccountEquals(selectedAccount, _initialAccount)
                || selectedInteract != _initialInteractWithDesktop
                || (thisAccountSelected && (_password.Password.Length > 0 || _confirmation.Password.Length > 0));
        }
    }

    internal async Task<bool> ApplyAsync()
    {
        if (_isReadOnly)
        {
            return false;
        }

        if (!HasChanges)
        {
            return true;
        }

        string accountName = SelectedAccount();
        bool thisAccountSelected = _thisAccount.IsChecked == true;
        string password = thisAccountSelected ? _password.Password : string.Empty;
        string confirmation = thisAccountSelected ? _confirmation.Password : string.Empty;

        // Every way out without a write empties the boxes. Windows accepts an account without a password, so only this
        // page can tell that the typed one is not saved.
        _passwordNotSaved |= password.Length > 0 || confirmation.Length > 0;
        if (!IsValidAccount(accountName))
        {
            return await RejectAsync(ServicePropertiesStrings.Get("LogOnInvalidAccount"));
        }

        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
        {
            return await RejectAsync(ServicePropertiesStrings.Get("LogOnPasswordsMismatch"));
        }

        if (_passwordNotSaved && password.Length == 0 && await Task.Run(() => NeedsPassword(accountName)))
        {
            return await RejectAsync(ServicePropertiesStrings.Get("LogOnPasswordNotSaved"));
        }

        bool interact = _localSystem.IsChecked == true && _interactWithDesktop.IsChecked == true;
        bool accountChanged = !AccountEquals(accountName, _initialAccount);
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
            await _sheet.ReloadAfterPartialUpdateAsync(exception, Reload);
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
            Log.Warn($"Services logon configuration failed ({exception.GetType().Name}).");
            _validationFailed = true;
            _sheet.OnLogOnChanged();
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("LogOnApplyFailed"), "ServicesPropertiesErrorText");
            return false;
        }
        finally
        {
            ClearPasswords();
        }

        Show(await ReadStoredConfigurationAsync(accountName, interact));

        if (accountChanged)
        {
            await _sheet.ShowPropertiesMessageAsync(
                ServicePropertiesStrings.Get("LogOnRestartRequired"),
                "ServicesLogOnRestartText",
                isError: false);
            if (await Task.Run(() => ServiceAccounts.NeedsLogonRight(accountName)))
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
                    Log.Warn($"Services logon right grant failed ({exception.GetType().Name}).");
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

        Show(configuration);
    }

    /// <summary>Windows can store an account in another spelling than the written one, so the page reads it again.</summary>
    private async Task<ServiceConfigurationRecord> ReadStoredConfigurationAsync(string writtenAccount, bool writtenInteract)
    {
        try
        {
            return await Task.Run(() => _sheet.ServiceManager.GetConfiguration(_data.Service.ServiceName));
        }
        catch (ScmException exception)
        {
            Log.Warn($"The saved service account could not be read again (Win32 error {exception.NativeErrorCode}).");
            return _data.Configuration! with { Account = writtenAccount, InteractWithDesktop = writtenInteract };
        }
    }

    /// <summary>Shows one stored configuration, which is then the state without edits.</summary>
    private void Show(ServiceConfigurationRecord configuration)
    {
        _data = _data with { Configuration = configuration };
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
        _passwordNotSaved = false;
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
            Log.Warn($"Services {name} failed ({exception.GetType().Name}).");
            await _sheet.ShowPropertiesMessageAsync(ServicePropertiesStrings.Get("PageActionFailed"), "ServicesPropertiesErrorText");
        }
    }

    private void OnAccountModeChanged()
    {
        if (_suppressEdits)
        {
            return;
        }

        if (_localSystem.IsChecked == true)
        {
            ClearPasswords();
            _passwordNotSaved = false;
        }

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
        bool canEdit = !_isReadOnly && _data.Configuration is not null;
        _account.IsEnabled = canEdit && !localSystem;
        _browse.IsEnabled = canEdit && !localSystem;
        _password.IsEnabled = canEdit && !localSystem;
        _confirmation.IsEnabled = canEdit && !localSystem;
        _interactWithDesktop.IsEnabled = canEdit && localSystem;
    }

    private async Task BrowseAsync()
    {
        if (_isReadOnly || _data.Configuration is null || _localSystem.IsChecked == true)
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
            || accountName.Equals(".\\LocalSystem", StringComparison.OrdinalIgnoreCase)
            || accountName.Equals("NT AUTHORITY\\LocalSystem", StringComparison.OrdinalIgnoreCase)
            || accountName.Equals("NT AUTHORITY\\SYSTEM", StringComparison.OrdinalIgnoreCase));

    /// <summary>Built-in, virtual and managed service accounts have no password that a user can type.</summary>
    private static bool NeedsPassword(string accountName) =>
        !accountName.EndsWith('$') && ServiceAccounts.NeedsLogonRight(accountName);

    private static bool AccountEquals(string left, string right) =>
        (IsLocalSystem(left) && IsLocalSystem(right))
        || string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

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
