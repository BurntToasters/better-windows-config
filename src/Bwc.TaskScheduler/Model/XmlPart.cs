using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>
/// One element of a definition that can be missing. Reading never adds anything. A value is written only when it differs
/// from the value that is there or from the default, and a new element goes to its place in the schema.
/// </summary>
internal sealed class XmlPart(Func<XElement?> find, Func<XElement> require, params string[] order)
{
    internal static readonly XNamespace Namespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal XmlPart(XElement element, params string[] order)
        : this(() => element, () => element, order)
    {
    }

    internal XElement? Element => find();

    /// <summary>The part for a child element, which is made when something is written into it.</summary>
    internal XmlPart Child(string name, params string[] childOrder) =>
        new(() => find()?.Element(Namespace + name), () => Require(name), childOrder);

    internal XElement Require(string name)
    {
        XElement parent = require();
        XElement? child = parent.Element(Namespace + name);
        if (child is null)
        {
            child = new XElement(Namespace + name);
            Insert(parent, child);
        }

        return child;
    }

    internal void Replace(string name, XElement? value)
    {
        XElement? old = find()?.Element(Namespace + name);
        if (old is not null && value is not null)
        {
            old.ReplaceWith(value);
        }
        else if (old is not null)
        {
            old.Remove();
        }
        else if (value is not null)
        {
            Insert(require(), value);
        }
    }

    internal string Text(string name) => find()?.Element(Namespace + name)?.Value ?? string.Empty;

    internal void SetText(string name, string? value)
    {
        string text = Clean(name, value);
        if (Text(name) == text)
        {
            return;
        }

        if (text.Length == 0)
        {
            Replace(name, null);
        }
        else
        {
            Require(name).Value = text;
        }
    }

    internal bool Flag(string name, bool fallback) => Text(name).Trim() switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => fallback,
    };

    internal void SetFlag(string name, bool value, bool fallback)
    {
        if (Flag(name, fallback) != value)
        {
            Require(name).Value = value ? "true" : "false";
        }
    }

    internal int Number(string name, int fallback) =>
        int.TryParse(Text(name), NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int number) ? number : fallback;

    internal void SetNumber(string name, int value, int fallback)
    {
        if (Number(name, fallback) != value)
        {
            Require(name).Value = value.ToString(CultureInfo.InvariantCulture);
        }
    }

    internal TaskDuration? Duration(string name) => Text(name) is { Length: > 0 } text ? TaskDuration.Parse(text) : null;

    internal void SetDuration(string name, TaskDuration? value)
    {
        if (Duration(name) != value)
        {
            SetText(name, value?.Text);
        }
    }

    internal TaskTime? Time(string name) => Text(name) is { Length: > 0 } text ? TaskTime.Parse(text) : null;

    internal void SetTime(string name, TaskTime? value)
    {
        if (Time(name) != value)
        {
            SetText(name, value?.Text);
        }
    }

    /// <summary>A text as it can be stored: line feeds, and no character that XML does not allow (B12, B13).</summary>
    internal static string Clean(string name, string? value)
    {
        string text = (value ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        try
        {
            return XmlConvert.VerifyXmlChars(text);
        }
        catch (XmlException error)
        {
            throw new ArgumentException("The text holds a character that a task cannot store.", name, error);
        }
    }

    private void Insert(XElement parent, XElement child)
    {
        int place = Array.IndexOf(order, child.Name.LocalName);
        XElement? next = place < 0
            ? null
            : parent.Elements().FirstOrDefault(sibling => Array.IndexOf(order, sibling.Name.LocalName) > place);
        if (next is null)
        {
            parent.Add(child);
        }
        else
        {
            next.AddBeforeSelf(child);
        }
    }
}
