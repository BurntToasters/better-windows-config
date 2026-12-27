using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// Asks for the password of the account that runs a task. The password goes only into the credential of one save (failure
/// modes B5 to B7).
/// </summary>
internal sealed class PasswordDialog : EditorDialog
{
    private readonly string _account;
    private readonly PasswordBox _password;

    private PasswordDialog(string account)
        : base(Frame())
    {
        _account = TaskText.Account(account);
        RequireControl<TextBox>("PasswordUserText").Text = _account;
        _password = RequireControl<PasswordBox>("PasswordInput");
    }

    private TaskCredential? Credential { get; set; }

    /// <summary>The credential, which the caller disposes, or null after Cancel.</summary>
    internal static async Task<TaskCredential?> AskAsync(nint owner, string account)
    {
        var dialog = new PasswordDialog(account);
        _ = await dialog.ShowAsync(owner);
        return dialog.Credential;
    }

    protected override void OnDialogLoaded()
    {
        base.OnDialogLoaded();
        _ = _password.Focus(FocusState.Programmatic);
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (id == 1)
        {
            Credential = new TaskCredential(_account, _password.Password.ToCharArray());
        }

        _password.Password = string.Empty;
        base.OnCommand(id, automationId);
    }

    private static ClassicDialogDefinition Frame()
    {
        var layout = new EditorLayout("Password");
        return Form(
            Text("PasswordTitle"),
            "BWC password prompt",
            400,
            150,
            Label("PasswordText", Text("PasswordText"), 12, 12, 376),
            Label("PasswordUserLabel", Text("PasswordUser"), 12, 45, 90),
            layout.Shown("UserText", "PasswordUser", 108, 44, 280),
            Label("PasswordLabel", Text("PasswordLabel"), 12, 76, 90) with { LiteralText = false },
            Control(ClassicControlKind.PasswordEdit, 0, "PasswordInput", Text("PasswordName"), 108, 72, 280, 23) with { TabStop = true, TextTop = 3 },
            layout.Push(1, "Ok", 216, 112, 84) with { IsDefault = true },
            layout.Push(2, "Cancel", 306, 112, 84));
    }
}
