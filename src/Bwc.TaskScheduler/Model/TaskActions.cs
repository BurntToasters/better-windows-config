using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>What a task does. Only "Start a program" can be made and edited.</summary>
public abstract class TaskAction : TaskItem
{
    private protected TaskAction(XElement element)
        : base(element)
    {
    }

    /// <summary>A copy that belongs to no document.</summary>
    public TaskAction Clone() => From(new XElement(Element));

    internal static TaskAction From(XElement element) =>
        element.Name == XmlPart.Namespace + "Exec" ? new ExecAction(element) : new UnknownAction(element);
}

/// <summary>"Start a program".</summary>
public sealed class ExecAction : TaskAction
{
    private readonly XmlPart _part;

    public ExecAction(string command)
        : this(New("Exec"))
    {
        Command = command;
    }

    internal ExecAction(XElement element)
        : base(element)
    {
        _part = new XmlPart(element, "Command", "Arguments", "WorkingDirectory");
    }

    public string Command
    {
        get => _part.Text("Command");
        set => _part.SetText("Command", value);
    }

    public string Arguments
    {
        get => _part.Text("Arguments");
        set => _part.SetText("Arguments", value);
    }

    public string WorkingDirectory
    {
        get => _part.Text("WorkingDirectory");
        set => _part.SetText("WorkingDirectory", value);
    }
}

/// <summary>
/// An action that is shown and kept but cannot be edited: COM handler, e-mail, message, or a future kind.
/// </summary>
public sealed class UnknownAction : TaskAction
{
    internal UnknownAction(XElement element)
        : base(element)
    {
    }

    /// <summary>The text of a direct child, or an empty text.</summary>
    public string Value(string name) => Element.Element(XmlPart.Namespace + name)?.Value ?? string.Empty;
}
