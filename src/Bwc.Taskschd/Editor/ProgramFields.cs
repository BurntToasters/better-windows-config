using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// "Start a program": the program, its arguments and its folder. Variables stay as text (failure mode D2).
/// </summary>
internal sealed class ProgramFields(IClassicPageHost host)
{
    private readonly TextBox _program = host.PageControl<TextBox>("ActionProgramPath");
    private readonly TextBox _arguments = host.PageControl<TextBox>("ActionArgumentsText");
    private readonly TextBox _folder = host.PageControl<TextBox>("ActionStartInText");

    internal Control FocusTarget => _program;

    internal void Load(ExecAction? action)
    {
        _program.Text = action?.Command ?? string.Empty;
        _arguments.Text = action?.Arguments ?? string.Empty;
        _folder.Text = action?.WorkingDirectory ?? string.Empty;
    }

    /// <summary>Lets the user choose the program. The path gets quotes when it has a space, as Windows needs it.</summary>
    internal void Browse(nint owner)
    {
        string? path = CommonFileDialogs.ShowOpen(
            owner,
            TaskschdStrings.Editor("BrowseTitle"),
            [(TaskschdStrings.Editor("BrowsePrograms"), "*.exe;*.com;*.bat;*.cmd;*.ps1;*.vbs;*.js"), (TaskschdStrings.Editor("BrowseAll"), "*.*")]);
        if (path is not null)
        {
            _program.Text = path.Contains(' ') ? $"\"{path}\"" : path;
            _ = _program.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        }
    }

    /// <summary>Writes what differs into the action, or returns what is wrong.</summary>
    internal EditProblem? TryApply(ref ExecAction? action)
    {
        string program = _program.Text.Trim();
        if (program.Length == 0)
        {
            return EditProblem.From("ActionProblemProgram", _program);
        }

        // Windows does not remove the quotation marks here, so the program would not start (failure mode D3).
        string folder = _folder.Text.Trim();
        if (folder.Contains('"'))
        {
            return EditProblem.From("ActionProblemStartIn", _folder);
        }

        action ??= new ExecAction(program);
        action.Command = action.Command == _program.Text ? _program.Text : program;
        if (action.Arguments != _arguments.Text)
        {
            action.Arguments = _arguments.Text;
        }

        if (action.WorkingDirectory != _folder.Text)
        {
            action.WorkingDirectory = folder;
        }

        return null;
    }
}
