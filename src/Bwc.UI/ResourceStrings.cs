using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Bwc.UI;

/// <summary>
/// The one copy of how a tool opens a resource map and reads a key. Each tool keeps its own map name and its own
/// wrapper class, so no call site changes.
/// </summary>
public static class ResourceStrings
{
    /// <summary>The string for a key in a resource map, as the loader returns it (no fallback).</summary>
    public static string Get(string resourceMap, string key)
    {
        var loader = new ResourceLoader(ResourceLoader.GetDefaultResourceFilePath(), resourceMap);
        return loader.GetString(key);
    }

    /// <summary>
    /// The string for a key. A missing or empty entry gives the key name, so a blank control shows up in review and in the
    /// tests instead of staying invisible. A read that throws, other than OutOfMemoryException, goes to
    /// <paramref name="warn"/> as "<paramref name="label"/> string 'key' could not be read" and gives the key name.
    /// </summary>
    public static string GetOrKey(string resourceMap, string key, string label, Action<string>? warn)
    {
        try
        {
            string value = Get(resourceMap, key);
            return string.IsNullOrEmpty(value) ? key : value;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warn?.Invoke($"{label} string '{key}' could not be read: {ex.Message}");
            return key;
        }
    }

    /// <summary>A template with its placeholders filled in, culture as the current culture (as the tools always did).</summary>
    public static string Format(string template, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, template, arguments);
}
