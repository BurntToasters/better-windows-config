using System.Globalization;
using Bwc.Core;
using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Bwc.Taskschd.Pages.PageLayout;

namespace Bwc.Taskschd;

/// <summary>Asks for the name of a new folder and creates it. After a problem it stays open with the name.</summary>
internal sealed class NewFolderDialog : ClassicDialog
{
    private const int OkCommand = 1;
    private const int CancelCommand = 2;
    private readonly ITaskManager _manager;
    private readonly string _parent;
    private readonly TextBox _name;
    private bool _isCreating;

    internal NewFolderDialog(ITaskManager manager, string parent)
        : base(CreateTemplate())
    {
        _manager = manager;
        _parent = parent;
        _name = RequireControl<TextBox>("NewFolderName");
        _name.TextChanged += (_, _) => SyncOk();
    }

    /// <summary>The name of the folder that was created, or null.</summary>
    internal string? CreatedName { get; private set; }

    protected override void OnDialogLoaded()
    {
        SyncOk();
        _ = _name.Focus(FocusState.Programmatic);
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (id != OkCommand)
        {
            base.OnCommand(id, automationId);
        }
        else if (!_isCreating && _name.Text.Length > 0)
        {
            CreateAsync(_name.Text).Forget("Task Scheduler new folder");
        }
    }

    private static ClassicDialogDefinition CreateTemplate() => Form(
        TaskschdStrings.Commands("FolderNameTitle"),
        "WinForms FolderNameDlg",
        341,
        100,
        Label("NewFolderLabel", TaskschdStrings.Commands("FolderNameLabel"), 12, 12, 320) with { LiteralText = false },
        Control(ClassicControlKind.Edit, 0, "NewFolderName", string.Empty, 12, 33, 320, 23) with { TabStop = true },
        Button(OkCommand, "NewFolderOk", TaskschdStrings.Text("Ok"), 178, 65, 75, 23) with { IsDefault = true },
        Button(CancelCommand, "NewFolderCancel", TaskschdStrings.Text("Cancel"), 257, 65, 75, 23));

    private void SyncOk() => SetControlEnabled("NewFolderOk", !_isCreating && _name.Text.Length > 0);

    private async Task CreateAsync(string name)
    {
        if (!TaskPaths.IsValidName(name))
        {
            string characters = string.Join(' ', TaskPaths.ForbiddenCharacters.ToCharArray());
            await ShowProblemAsync(string.Format(CultureInfo.CurrentCulture, TaskschdStrings.Commands("FolderNameInvalid"), characters));
            return;
        }

        _isCreating = true;
        SyncOk();
        try
        {
            await Task.Run(() => _manager.CreateFolder(_parent, name));
            CreatedName = name;
        }
        catch (TaskSchedulerException error)
        {
            await ShowProblemAsync($"{TaskschdStrings.Commands("FailedNewFolder")} {TaskErrorText.Describe(error)}");
            return;
        }
        finally
        {
            _isCreating = false;
            SyncOk();
        }

        Accept();
    }

    private async Task ShowProblemAsync(string text)
    {
        var message = new ClassicMessageBox(Title, text, ClassicMessageIcon.Error, ClassicMessageButtons.Ok, textAutomationId: "TaskschdOperationErrorText");
        _ = await message.ShowAsync(DialogWindowHandle);
        _ = _name.Focus(FocusState.Programmatic);
    }
}
