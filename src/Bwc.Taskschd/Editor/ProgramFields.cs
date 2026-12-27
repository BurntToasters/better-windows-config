using Bwc.TaskScheduler;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Taskschd.Editor;

/// <summary>
/// "Start a program": the program, its arguments and its folder. Variables stay as text (failure mode D2).
/// </summary>
internal sealed class ProgramFields
{
    private readonly TextBox _program;
    private readonly TextBox _arguments;
    private readonly TextBox _folder;

    // A box with one line cuts a text at its first line break (failure mode A3).
    private readonly ClassicEditText _programText;
    private readonly ClassicEditText _argumentsText;
    private readonly ClassicEditText _folderText;

    internal ProgramFields(IClassicPageHost host)
    {
        _program = host.PageControl<TextBox>("ActionProgramPath");
        _arguments = host.PageControl<TextBox>("ActionArgumentsText");
        _folder = host.PageControl<TextBox>("ActionStartInText");
        _programText = new ClassicEditText(_program);
        _argumentsText = new ClassicEditText(_arguments);
        _folderText = new ClassicEditText(_folder);
    }

    internal Control FocusTarget => _program;

    internal void Load(ExecAction? action)
    {
        _programText.Load(action?.Command);
        _argumentsText.Load(action?.Arguments);
        _folderText.Load(action?.WorkingDirectory);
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
            _program.Text = ProgramText.Quote(path);
            _ = _program.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Asks what to do when the program box seems to hold arguments, too, and changes the boxes. False when the user wants
    /// to go back (failure mode D1).
    /// </summary>
    internal async Task<bool> SeparateArgumentsAsync(Func<string, Task<ClassicMessageResult>> ask)
    {
        string text = _programText.Text.Trim();
        if (!_programText.IsChanged || text.Length == 0)
        {
            return true;
        }

        ProgramText read = await Task.Run(() => ProgramText.Read(text));
        if (read.Arguments.Length == 0)
        {
            _program.Text = read.Program;
            return true;
        }

        string question = string.Join(
            Environment.NewLine,
            TaskschdStrings.Editor("SplitQuestion"),
            string.Empty,
            read.Program,
            string.Empty,
            TaskschdStrings.Editor("SplitArguments"),
            string.Empty,
            read.Arguments,
            string.Empty,
            TaskschdStrings.Editor("SplitChoices"));
        switch (await ask(question))
        {
            case ClassicMessageResult.Yes:
                _program.Text = read.Program;
                _arguments.Text = $"{read.Arguments} {_argumentsText.Text}".TrimEnd();
                return true;
            case ClassicMessageResult.No:
                _program.Text = ProgramText.Quote(text);
                return true;
            default:
                _ = _program.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
                return false;
        }
    }

    /// <summary>Writes what differs into the action, or returns what is wrong.</summary>
    internal EditProblem? TryApply(ref ExecAction? action)
    {
        string program = _programText.Text.Trim();
        if (program.Length == 0)
        {
            return EditProblem.From("ActionProblemProgram", _program);
        }

        // Windows does not remove the quotation marks here, so the program would not start (failure mode D3).
        string folder = _folderText.Text.Trim();
        if (folder.Contains('"'))
        {
            return EditProblem.From("ActionProblemStartIn", _folder);
        }

        if ((EditProblem.ForCharacters(program, _program)
            ?? EditProblem.ForCharacters(_argumentsText.Text, _arguments)
            ?? EditProblem.ForCharacters(folder, _folder)) is { } wrong)
        {
            return wrong;
        }

        if (action is null)
        {
            action = new ExecAction(program);
        }
        else if (_programText.IsChanged)
        {
            action.Command = program;
        }

        if (_argumentsText.IsChanged)
        {
            action.Arguments = _argumentsText.Text;
        }

        if (_folderText.IsChanged)
        {
            action.WorkingDirectory = folder;
        }

        return null;
    }
}
