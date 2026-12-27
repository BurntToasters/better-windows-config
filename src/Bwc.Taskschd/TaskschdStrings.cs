namespace Bwc.Taskschd;

/// <summary>Strings from Bwc.Taskschd/Strings/en-US. One method per file.</summary>
public static class TaskschdStrings
{
    private const string Prefix = "Bwc.Taskschd/";

    public static string Get(string key) => Read("Resources", key);

    public static string List(string key) => Read("List", key);

    public static string Commands(string key) => Read("Commands", key);

    private static string Read(string file, string key) =>
        Bwc.UI.ResourceStrings.GetOrKey(Prefix + file, key, "Task Scheduler " + file, Bwc.Core.Log.Warn);
}
