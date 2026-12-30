using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>
/// The basic form of an event trigger: one log, and if wanted one source and one event number. A query that holds more is a
/// custom query and cannot be read as this form (failure mode B23).
/// </summary>
public sealed partial record BasicEventFilter(string Log, string Source, int? EventId)
{
    /// <summary>The query as classic writes it.</summary>
    public string ToSubscription()
    {
        if (string.IsNullOrWhiteSpace(Log))
        {
            throw new ArgumentException("The log is missing.", nameof(Log));
        }

        if (Source.Contains('\'') && Source.Contains('"'))
        {
            throw new ArgumentException("The source name holds both kinds of quotation marks.", nameof(Source));
        }

        char quote = Source.Contains('\'') ? '"' : '\'';
        var conditions = new List<string>(2);
        if (Source.Length > 0)
        {
            conditions.Add($"Provider[@Name={quote}{Source}{quote}]");
        }

        if (EventId is { } id)
        {
            conditions.Add("EventID=" + id.ToString(CultureInfo.InvariantCulture));
        }

        string select = conditions.Count == 0 ? "*" : $"*[System[{string.Join(" and ", conditions)}]]";
        return new XElement(
            "QueryList",
            new XElement(
                "Query",
                new XAttribute("Id", "0"),
                new XAttribute("Path", Log),
                new XElement("Select", new XAttribute("Path", Log), select))).ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>The basic form of a query, or null for a custom one.</summary>
    public static BasicEventFilter? TryParse(string subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        try
        {
            using var reader = XmlReader.Create(new StringReader(subscription), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XElement root = XElement.Load(reader);
            if (root.Name != "QueryList"
                || root.Elements().ToArray() is not [{ } query]
                || query.Name != "Query"
                || query.Elements().ToArray() is not [{ } select]
                || select.Name != "Select"
                || (select.Attribute("Path") ?? query.Attribute("Path"))?.Value is not { Length: > 0 } log
                || (query.Attribute("Path")?.Value ?? log) != log)
            {
                return null;
            }

            Match match = BasicSelect().Match(select.Value.Trim());
            if (!match.Success)
            {
                return null;
            }

            int? id = match.Groups["id"].Success ? int.Parse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture) : null;
            return new BasicEventFilter(log, match.Groups["source"].Value, id);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\A\*(?:\[System\[(?:Provider\[@Name=(?<quote>['""])(?<source>(?:(?!\k<quote>).)+)\k<quote>\](?: and EventID=(?<id>[0-9]{1,9}))?|EventID=(?<id>[0-9]{1,9}))\]\])?\z", RegexOptions.CultureInvariant)]
    private static partial Regex BasicSelect();
}
