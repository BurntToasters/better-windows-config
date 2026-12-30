using System.Collections.Concurrent;

namespace Bwc.Taskschd;

/// <summary>
/// Strings from Bwc.Taskschd/Strings/en-US. One method per file. Each text is read once, because the rows of a list need
/// the same few texts many times.
/// </summary>
public static class TaskschdStrings
{
    private const string Prefix = "Bwc.Taskschd/";
    private static readonly ConcurrentDictionary<(string File, string Key), string> Cache = new();

    public static string Get(string key) => Read("Resources", key);

    public static string List(string key) => Read("List", key);

    public static string Commands(string key) => Read("Commands", key);

    public static string Text(string key) => Read("Text", key);

    public static string Page(string key) => Read("Pages", key);

    public static string Home(string key) => Read("Home", key);

    public static string Editor(string key) => Read("Editor", key);

    private static string Read(string file, string key) =>
        Cache.GetOrAdd((file, key), static item => Bwc.UI.ResourceStrings.GetOrKey(Prefix + item.File, item.Key, "Task Scheduler " + item.File, Bwc.Core.Log.Warn));
}
