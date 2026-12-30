using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>
/// One trigger or action. It is a view of its element, and an item that is in no document owns its element.
/// </summary>
public abstract class TaskItem
{
    private protected TaskItem(XElement element) => Element = element;

    /// <summary>The name of the element, for example TimeTrigger.</summary>
    public string ElementName => Element.Name.LocalName;

    internal XElement Element { get; }

    /// <summary>True when both are the same place in a document. A document makes a new view for each read.</summary>
    public bool IsSame(TaskItem other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ReferenceEquals(Element, other.Element);
    }

    /// <summary>The element without the namespace, for a display of its content.</summary>
    public override string ToString() =>
        Element.ToString(SaveOptions.DisableFormatting).Replace($" xmlns=\"{XmlPart.Namespace}\"", string.Empty, StringComparison.Ordinal);

    internal XElement Detached() => Element.Parent is null ? Element : new XElement(Element);

    private protected static XElement New(string name) => new(XmlPart.Namespace + name);
}
