using System.Security;
using System.Xml;
using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>
/// The model of one task over its XML text. A document without an edit gives back the identical text. Parts that the model
/// does not know stay where they are (docs/contracts/task-scheduler-engine.md, "The task model").
/// </summary>
public sealed class TaskDocument
{
    private const int DefinitionMalformed = unchecked((int)0x8004131A); // SCHED_E_MALFORMEDXML
    private const long MaxCharacters = 16 * 1024 * 1024;
    private const string AuthorId = "Author";
    private static readonly string[] TopOrder = ["RegistrationInfo", "Triggers", "Principals", "Settings", "Data", "Actions"];
    private static readonly XNamespace Ns = XmlPart.Namespace;

    // The definition that Windows makes for a new task, with the principal of a user who is logged on.
    private const string NewTask =
        "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><RegistrationInfo /><Triggers />"
        + "<Principals><Principal id=\"Author\"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>"
        + "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>true</DisallowStartIfOnBatteries>"
        + "<StopIfGoingOnBatteries>true</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>"
        + "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><IdleSettings><StopOnIdleEnd>true</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>"
        + "<AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><RunOnlyIfIdle>false</RunOnlyIfIdle>"
        + "<WakeToRun>false</WakeToRun><ExecutionTimeLimit>P3D</ExecutionTimeLimit><Priority>7</Priority></Settings><Actions Context=\"Author\" /></Task>";

    /// <summary>False when the text has a character that XML does not allow (failure mode B13).</summary>
    public static bool CanStore(string text)
    {
        try
        {
            _ = XmlPart.Clean(nameof(text), text);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private readonly string _original;
    private readonly XDocument _document;
    private bool _touched;

    private TaskDocument(string original, XDocument document)
    {
        _original = original;
        _document = document;
        _document.Changed += (_, _) => _touched = true;
        var root = new XmlPart(Root, TopOrder);
        Registration = new TaskRegistration(root.Child("RegistrationInfo"));
        Settings = new TaskSettings(root.Child("Settings"));
        Principal = new TaskPrincipal(new XmlPart(FindPrincipal, RequirePrincipal));
    }

    public TaskRegistration Registration { get; }

    public TaskPrincipal Principal { get; }

    public TaskSettings Settings { get; }

    /// <summary>The level of the definition, for example 1.2.</summary>
    public string Version
    {
        get => Root.Attribute("version")?.Value ?? string.Empty;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (Version != value)
            {
                Root.SetAttributeValue("version", value);
            }
        }
    }

    public IReadOnlyList<TaskTrigger> Triggers => [.. Items("Triggers").Select(TaskTrigger.From)];

    public IReadOnlyList<TaskAction> Actions => [.. Items("Actions").Select(TaskAction.From)];

    /// <summary>True when the content differs from the text that was read.</summary>
    public bool IsChanged => _touched && !XNode.DeepEquals(Load(_original), _document);

    private XElement Root => _document.Root!;

    /// <summary>Reads a definition. A text that is no definition raises <see cref="TaskSchedulerException"/>.</summary>
    public static TaskDocument Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        return new TaskDocument(xml, Load(xml));
    }

    /// <summary>A new task with the defaults of Windows and without triggers and actions.</summary>
    public static TaskDocument CreateNew() => Parse(NewTask);

    /// <summary>An independent copy with the same edits.</summary>
    public TaskDocument Clone()
    {
        var copy = new TaskDocument(_original, new XDocument(_document)) { _touched = _touched };
        return copy;
    }

    /// <summary>The text for Windows. It has no declaration after an edit, because a wrong one is refused (B17).</summary>
    public string ToXml() => IsChanged ? Root.ToString(SaveOptions.DisableFormatting) : _original;

    public void AddTrigger(TaskTrigger trigger) => Add("Triggers", trigger);

    public void RemoveTrigger(TaskTrigger trigger) => Own("Triggers", trigger).Remove();

    public void ReplaceTrigger(TaskTrigger old, TaskTrigger replacement) => ReplaceItem("Triggers", old, replacement);

    public void AddAction(TaskAction action) => Add("Actions", action);

    public void RemoveAction(TaskAction action) => Own("Actions", action).Remove();

    public void ReplaceAction(TaskAction old, TaskAction replacement) => ReplaceItem("Actions", old, replacement);

    /// <summary>Moves an action up (negative) or down in the order in which the actions run.</summary>
    public void MoveAction(TaskAction action, int offset)
    {
        XElement element = Own("Actions", action);
        List<XElement> all = [.. Items("Actions")];
        int from = all.IndexOf(element);
        int to = Math.Clamp(from + offset, 0, all.Count - 1);
        if (to == from)
        {
            return;
        }

        XElement neighbor = all[to];
        element.Remove();
        if (to < from)
        {
            neighbor.AddBeforeSelf(element);
        }
        else
        {
            neighbor.AddAfterSelf(element);
        }
    }

    internal static XElement ReadRoot(string xml) => Load(xml).Root!;

    /// <summary>Reads only the hidden mark, for the list of tasks.</summary>
    internal static bool ReadHidden(string xml)
    {
        try
        {
            return Parse(xml).Settings.IsHidden;
        }
        catch (TaskSchedulerException)
        {
            return false;
        }
    }

    private static XDocument Load(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxCharacters,
            };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.Root?.Name != Ns + "Task")
            {
                throw new TaskSchedulerException("ReadDefinition", DefinitionMalformed) { Element = document.Root?.Name.LocalName };
            }

            return document;
        }
        catch (Exception error) when (error is XmlException or SecurityException)
        {
            throw new TaskSchedulerException("ReadDefinition", DefinitionMalformed, error);
        }
    }

    private IEnumerable<XElement> Items(string container) => Root.Element(Ns + container)?.Elements() ?? [];

    private void Add(string container, TaskItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        new XmlPart(Root, TopOrder).Require(container).Add(item.Detached());
    }

    private void ReplaceItem(string container, TaskItem old, TaskItem replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        Own(container, old).ReplaceWith(replacement.Detached());
    }

    private XElement Own(string container, TaskItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Element.Parent is { } parent && parent == Root.Element(Ns + container)
            ? item.Element
            : throw new InvalidOperationException("The trigger or action belongs to another document.");
    }

    // Windows uses the principal that the actions name. Without a name it uses the first one (B14).
    private XElement? FindPrincipal()
    {
        IEnumerable<XElement> all = Items("Principals").Where(element => element.Name == Ns + "Principal");
        string? context = Root.Element(Ns + "Actions")?.Attribute("Context")?.Value;
        return all.FirstOrDefault(element => context is not null && element.Attribute("id")?.Value == context) ?? all.FirstOrDefault();
    }

    private XElement RequirePrincipal()
    {
        if (FindPrincipal() is { } existing)
        {
            return existing;
        }

        var top = new XmlPart(Root, TopOrder);
        XElement actions = top.Require("Actions");
        string id = actions.Attribute("Context")?.Value ?? AuthorId;
        var principal = new XElement(Ns + "Principal", new XAttribute("id", id));
        top.Require("Principals").Add(principal);
        actions.SetAttributeValue("Context", id);
        return principal;
    }
}
