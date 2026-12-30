using Bwc.TaskScheduler;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>The General page: name, description, account and options.</summary>
internal sealed partial class TaskEditorDialog
{
    private static readonly string[] OfferedVersions = ["1.2", "1.3", "1.4", "1.6"];
    private string[] _versions = OfferedVersions;
    private string _account = string.Empty;
    private bool _isGroup;
    private bool _isServiceAccount;
    private TaskLogonType _loadedLogon;
    private string _loadedAccount = string.Empty;

    private void CreateGeneral()
    {
        foreach (string id in new[] { "EditorLoggedOn", "EditorAnyLogon" })
        {
            RequireControl<RadioButton>(id).Checked += (_, _) => SyncAccount();
        }
    }

    private void LoadGeneral()
    {
        RequireControl<TextBox>("EditorTaskName").Text = _task?.Name ?? _request.Name;
        RequireControl<TextBox>("EditorTaskLocation").Text = _task is { } task ? TaskPaths.ParentOf(task.Path) : _request.Folder;
        string author = _document.Registration.AuthorText;
        RequireControl<TextBox>("EditorTaskAuthor").Text = IsNew && author.Length == 0 ? _currentUser : author;
        RequireControl<TextBox>("EditorTaskDescription").Text = LineEnds(_document.Registration.DescriptionText);

        TaskPrincipal principal = _document.Principal;
        _loadedLogon = principal.LogonType;
        _loadedAccount = principal.GroupId.Length > 0 ? principal.GroupId : principal.UserId;
        ShowAccount(_loadedAccount.Length > 0 ? _loadedAccount : _currentUser, principal.LogonType == TaskLogonType.Group);
        SetOn(principal.LogonType is TaskLogonType.InteractiveToken or TaskLogonType.Group ? "EditorLoggedOn" : "EditorAnyLogon", true);
        SetOn("EditorNoPassword", principal.LogonType == TaskLogonType.S4U);
        SetOn("EditorHighest", principal.IsHighestAvailable);
        SetOn("EditorHidden", _document.Settings.IsHidden);

        // A level that is not offered is shown and kept (failure mode A3).
        _versions = OfferedVersions.Contains(_document.Version) ? OfferedVersions : [_document.Version, .. OfferedVersions];
        ComboBox version = RequireControl<ComboBox>("EditorTaskVersion");
        version.ItemsSource = _versions.Select(TaskText.Version).ToArray();
        version.SelectedIndex = Array.IndexOf(_versions, _document.Version);
        SyncAccount();
    }

    // A text box has only carriage returns between its lines.
    private static string LineEnds(string text) => text.ReplaceLineEndings("\r");

    private void ShowAccount(string account, bool isGroup)
    {
        _account = account;
        _isGroup = isGroup;
        _isServiceAccount = !isGroup && TaskPrincipal.IsServiceAccount(account);
        RequireControl<TextBox>("EditorAccount").Text = TaskText.Account(account);
    }

    /// <summary>
    /// A group runs only when a member is logged on, and a service account always runs (failure modes B2 and B3).
    /// </summary>
    private void SyncAccount()
    {
        bool isFixed = _isGroup || _isServiceAccount;
        SetControlEnabled("EditorLoggedOn", !isFixed);
        SetControlEnabled("EditorAnyLogon", !isFixed);
        SetControlEnabled("EditorNoPassword", !isFixed && IsOn("EditorAnyLogon"));
        if (isFixed || !IsOn("EditorAnyLogon"))
        {
            SetOn("EditorNoPassword", false);
        }
    }

    private async Task ChooseAccountAsync()
    {
        PickedAccount? account = TaskAccountPicker.Pick(DialogWindowHandle, withGroups: true, out string? problem);
        if (problem is not null)
        {
            await ShowMessageAsync(problem);
        }
        else if (account is not null)
        {
            bool wasFixed = _isGroup || _isServiceAccount;
            ShowAccount(account.Name, account.IsGroup);
            if (_isGroup || _isServiceAccount || wasFixed)
            {
                SetOn(_isServiceAccount ? "EditorAnyLogon" : "EditorLoggedOn", true);
            }

            SyncAccount();
        }
    }

    private EditProblem? ApplyGeneral(TaskDocument document)
    {
        if (IsNew)
        {
            TextBox box = RequireControl<TextBox>("EditorTaskName");
            string name = box.Text.Trim();
            if (name.Length == 0)
            {
                return EditProblem.From("ProblemName", box);
            }

            if (!TaskPaths.IsValidName(name))
            {
                return EditProblem.From("ProblemNameInvalid", box, string.Join(" ", TaskPaths.ForbiddenCharacters.ToCharArray()));
            }

            if (document.Registration.AuthorText.Length == 0)
            {
                document.Registration.SetAuthor(_currentUser);
            }

            if (document.Registration.Created is null)
            {
                document.Registration.SetCreated(TaskTime.FromLocal(DateTime.Now));
            }
        }

        TextBox descriptionBox = RequireControl<TextBox>("EditorTaskDescription");
        string description = descriptionBox.Text;
        if (EditProblem.ForCharacters(description, descriptionBox) is { } wrong)
        {
            return wrong;
        }

        if (description != LineEnds(document.Registration.DescriptionText))
        {
            document.Registration.SetDescription(description.ReplaceLineEndings(Environment.NewLine));
        }

        ApplyAccount(document.Principal);
        document.Principal.IsHighestAvailable = IsOn("EditorHighest");
        document.Settings.IsHidden = IsOn("EditorHidden");
        int version = RequireControl<ComboBox>("EditorTaskVersion").SelectedIndex;
        if (version >= 0)
        {
            document.Version = _versions[version];
        }

        return null;
    }

    private void ApplyAccount(TaskPrincipal principal)
    {
        if (_isGroup)
        {
            principal.SetGroup(_account);
            return;
        }

        TaskLogonType logon = _isServiceAccount ? TaskLogonType.ServiceAccount
            : IsOn("EditorLoggedOn") ? TaskLogonType.InteractiveToken
            : IsOn("EditorNoPassword") ? TaskLogonType.S4U
            : TaskLogonType.Password;

        // A logon type that the page cannot show stays until the user chooses another one (failure mode B5a).
        if (_isServiceAccount && _account == _loadedAccount)
        {
            return;
        }

        bool isShownAsPassword = _loadedLogon is TaskLogonType.InteractiveTokenOrPassword or TaskLogonType.Unknown;
        if (_account != _loadedAccount || (logon != _loadedLogon && !(isShownAsPassword && logon == TaskLogonType.Password)))
        {
            principal.SetUser(_account, logon);
        }
    }
}
