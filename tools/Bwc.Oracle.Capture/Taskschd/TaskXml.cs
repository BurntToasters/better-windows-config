using System.Security;
using System.Xml.Linq;

namespace Bwc.Oracle.Capture.Taskschd;

/// Builds the task definitions of the probe. Every task is disabled unless the case says otherwise, and the only program
/// is cmd.exe (TP-2).
internal static class TaskXml
{
    internal static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    internal const string FarStart = "2099-01-01T08:00:00";
    internal const string Exit0 = "<Exec><Command>%SystemRoot%\\System32\\cmd.exe</Command><Arguments>/c exit 0</Arguments></Exec>";
    internal const string InteractivePrincipal = "<LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel>";

    internal static string Build(
        string triggers = "",
        string actions = Exit0,
        string? principal = InteractivePrincipal,
        string settings = "",
        bool enabled = false,
        string info = "",
        string version = "1.2",
        string extra = "")
    {
        string principals = principal is null ? "" : $"<Principals><Principal id=\"Author\">{principal}</Principal></Principals>";
        string context = principal is null ? "" : " Context=\"Author\"";
        return $"<Task version=\"{version}\" xmlns=\"{Ns}\">"
            + $"<RegistrationInfo><Author>{SecurityElement.Escape("BWC oracle")}</Author>{info}</RegistrationInfo>"
            + $"<Triggers>{triggers}</Triggers>{principals}"
            + $"<Settings>{settings}<Enabled>{(enabled ? "true" : "false")}</Enabled></Settings>{extra}"
            + $"<Actions{context}>{actions}</Actions></Task>";
    }

    internal static string Calendar(string schedule, string start = FarStart) =>
        $"<CalendarTrigger><StartBoundary>{start}</StartBoundary>{schedule}</CalendarTrigger>";

    internal static XElement Root(string xml) => XDocument.Parse(xml).Root!;

    internal static string? Value(string xml, params string[] path)
    {
        XElement? element = Root(xml);
        foreach (string name in path)
        {
            element = element?.Element(Ns + name);
        }
        return element?.Value;
    }

    internal static string? Part(string xml, string name) => Root(xml).Element(Ns + name)?.ToString(SaveOptions.DisableFormatting).Replace($" xmlns=\"{Ns}\"", "", StringComparison.Ordinal);

    /// Names the first difference of two definitions by element path, or null when they are equal in content.
    internal static string? FirstDifference(string left, string right) => Compare(Root(left), Root(right), "Task");

    private static string? Compare(XElement a, XElement b, string path)
    {
        if (a.Name != b.Name)
        {
            return $"{path}: <{a.Name.LocalName}> became <{b.Name.LocalName}>";
        }
        string attributesA = string.Join(";", a.Attributes().Where(x => !x.IsNamespaceDeclaration).OrderBy(x => x.Name.LocalName).Select(x => $"{x.Name.LocalName}={x.Value}"));
        string attributesB = string.Join(";", b.Attributes().Where(x => !x.IsNamespaceDeclaration).OrderBy(x => x.Name.LocalName).Select(x => $"{x.Name.LocalName}={x.Value}"));
        if (attributesA != attributesB)
        {
            return $"{path}: attributes '{attributesA}' became '{attributesB}'";
        }
        List<XElement> childrenA = [.. a.Elements()];
        List<XElement> childrenB = [.. b.Elements()];
        if (childrenA.Count == 0 && childrenB.Count == 0)
        {
            return a.Value == b.Value ? null : $"{path}: '{a.Value}' became '{b.Value}'";
        }
        for (int i = 0; i < Math.Max(childrenA.Count, childrenB.Count); i++)
        {
            if (i >= childrenA.Count)
            {
                return $"{path}: <{childrenB[i].Name.LocalName}> was added";
            }
            if (i >= childrenB.Count)
            {
                return $"{path}: <{childrenA[i].Name.LocalName}> was lost";
            }
            string? inner = Compare(childrenA[i], childrenB[i], path + "/" + childrenA[i].Name.LocalName);
            if (inner is not null)
            {
                return inner;
            }
        }
        return null;
    }
}
