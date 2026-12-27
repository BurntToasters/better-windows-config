using System.Xml.Linq;

namespace Bwc.TaskScheduler;

/// <summary>
/// Compares the definition that was sent with the one that Windows stored. It knows by name what Windows rewrites, and
/// every other change is a difference (docs/failure-modes/taskschd-engine.md, B8, B12, C5 and C6).
/// </summary>
public static class TaskComparison
{
    private static readonly HashSet<string> Durations = new(StringComparer.Ordinal)
    {
        "ExecutionTimeLimit", "Interval", "Duration", "Delay", "RandomDelay", "WaitTimeout", "DeleteExpiredTaskAfter", "Period", "Deadline",
    };

    // Stands for the element of a trigger of any kind.
    private const string AnyTrigger = "Trigger";

    private static readonly HashSet<string> Times = new(StringComparer.Ordinal) { "StartBoundary", "EndBoundary", "Date" };

    // Windows leaves out an element that has the default value. The names are the element and the one that holds it.
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.Ordinal)
    {
        ["Principal/RunLevel"] = "LeastPrivilege",
        ["Settings/AllowHardTerminate"] = "true",
        ["Settings/AllowStartOnDemand"] = "true",
        ["Settings/DisallowStartIfOnBatteries"] = "true",
        ["Settings/DisallowStartOnRemoteAppSession"] = "false",
        ["Settings/Enabled"] = "true",
        ["Settings/ExecutionTimeLimit"] = "PT72H",
        ["Settings/Hidden"] = "false",
        ["Settings/MultipleInstancesPolicy"] = "IgnoreNew",
        ["Settings/Priority"] = "7",
        ["Settings/RunOnlyIfIdle"] = "false",
        ["Settings/RunOnlyIfNetworkAvailable"] = "false",
        ["Settings/StartWhenAvailable"] = "false",
        ["Settings/StopIfGoingOnBatteries"] = "true",
        ["Settings/WakeToRun"] = "false",
        ["IdleSettings/RestartOnIdle"] = "false",
        ["IdleSettings/StopOnIdleEnd"] = "true",
        ["Repetition/StopAtDurationEnd"] = "false",
        [AnyTrigger + "/Enabled"] = "true",
    };

    // Windows sets these itself, whatever was sent.
    private static readonly HashSet<string> SetByWindows = new(StringComparer.Ordinal) { "RegistrationInfo/URI", "Settings/UseUnifiedSchedulingEngine" };

    // The order of the children has a meaning only here. Windows sorts the others.
    private static readonly HashSet<string> Lists = new(StringComparer.Ordinal) { "Triggers", "Actions" };

    public static IReadOnlyList<TaskDifference> Compare(string sent, string stored)
    {
        var differences = new List<TaskDifference>();
        CompareElements(TaskDocument.ReadRoot(sent), TaskDocument.ReadRoot(stored), string.Empty, differences);
        return differences;
    }

    private static void CompareElements(XElement sent, XElement stored, string path, List<TaskDifference> differences)
    {
        CompareAttributes(sent, stored, path, differences);
        if (!sent.HasElements && !stored.HasElements)
        {
            if (!IsSameValue(sent, stored))
            {
                differences.Add(new TaskDifference(path, sent.Value, stored.Value));
            }

            return;
        }

        foreach ((string name, XElement? left, XElement? right) in Lists.Contains(sent.Name.LocalName) ? ByPosition(sent, stored) : ByName(sent, stored))
        {
            string child = path.Length == 0 ? name : path + "/" + name;
            if (SetByWindows.Contains(child))
            {
                continue;
            }

            if (left is not null && right is not null)
            {
                CompareElements(left, right, child, differences);
            }
            else if (!IsDefault((left ?? right)!))
            {
                differences.Add(new TaskDifference(child, left?.Value, right?.Value));
            }
        }
    }

    private static void CompareAttributes(XElement sent, XElement stored, string path, List<TaskDifference> differences)
    {
        foreach (XName name in sent.Attributes().Concat(stored.Attributes()).Where(attribute => !attribute.IsNamespaceDeclaration).Select(attribute => attribute.Name).Distinct())
        {
            string? left = sent.Attribute(name)?.Value;
            string? right = stored.Attribute(name)?.Value;
            if (left != right)
            {
                differences.Add(new TaskDifference($"{path}@{name.LocalName}", left, right));
            }
        }
    }

    private static IEnumerable<(string Name, XElement? Sent, XElement? Stored)> ByPosition(XElement sent, XElement stored)
    {
        XElement[] left = [.. sent.Elements()];
        XElement[] right = [.. stored.Elements()];
        for (int index = 0; index < Math.Max(left.Length, right.Length); index++)
        {
            XElement? first = left.ElementAtOrDefault(index);
            XElement? second = right.ElementAtOrDefault(index);
            if (first is not null && second is not null && first.Name != second.Name)
            {
                yield return (Label(first, index), first, null);
                yield return (Label(second, index), null, second);
            }
            else
            {
                yield return (Label(first ?? second!, index), first, second);
            }
        }

        static string Label(XElement element, int index) => $"{element.Name.LocalName}[{index + 1}]";
    }

    private static IEnumerable<(string Name, XElement? Sent, XElement? Stored)> ByName(XElement sent, XElement stored)
    {
        foreach (XName name in sent.Elements().Concat(stored.Elements()).Select(element => element.Name).Distinct())
        {
            XElement[] left = [.. sent.Elements(name)];
            XElement[] right = [.. stored.Elements(name)];
            for (int index = 0; index < Math.Max(left.Length, right.Length); index++)
            {
                yield return (name.LocalName, left.ElementAtOrDefault(index), right.ElementAtOrDefault(index));
            }
        }
    }

    private static bool IsDefault(XElement element) => !element.HasAttributes
        && (element.HasElements
            ? element.Elements().All(IsDefault)
            : Defaults.TryGetValue($"{OwnerOf(element)}/{element.Name.LocalName}", out string? value) && IsSameValue(element, element.Value, value));

    private static string? OwnerOf(XElement element) =>
        element.Parent?.Parent?.Name.LocalName == "Triggers" ? AnyTrigger : element.Parent?.Name.LocalName;

    private static bool IsSameValue(XElement sent, XElement stored) => IsSameValue(sent, sent.Value, stored.Value);

    private static bool IsSameValue(XElement sent, string left, string right)
    {
        if (left == right)
        {
            return true;
        }

        string name = sent.Name.LocalName;
        return sent.Parent?.Name.LocalName == "RegistrationInfo" && name != "Date" ? IsSameText(left, right)
            : Durations.Contains(name) ? TaskDuration.Parse(left.Trim()) == TaskDuration.Parse(right.Trim())
            : Times.Contains(name) ? TaskTime.Parse(left.Trim()) == TaskTime.Parse(right.Trim())
            : name is "UserId" or "GroupId" && TaskAccounts.IsSame(left, right);
    }

    private static bool IsSameText(string left, string right) => Stored(left) == Stored(right);

    private static string Stored(string text) => text.ReplaceLineEndings("\n").Trim();
}
