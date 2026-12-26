using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Bwc.Oracle.Capture;

// Captures the whole HKCU\...\Applets\Regedit key tree (value names, exact REG_* types and raw bytes,
// subkey names) so that classic regedit's own state (LastKey, FindFlags, View, Favorites, window
// placement) can be restored exactly after a capture. AppletBackup keeps it as a file; Describe() is
// compared before and after so a mismatch fails the run instead of being silently accepted.
internal sealed class AppletSnapshot
{
    private readonly bool _rootExisted;
    private readonly Node _root;

    private AppletSnapshot(AppletKey key, bool rootExisted, Node root)
    {
        Key = key;
        _rootExisted = rootExisted;
        _root = root;
    }

    private sealed class Node
    {
        internal Dictionary<string, RegistryNative.RawValue> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal Dictionary<string, Node> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal AppletKey Key { get; }

    internal static AppletSnapshot Capture(AppletKey applet)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(applet.SubPath, writable: false);
        if (key is null)
        {
            return new AppletSnapshot(applet, rootExisted: false, new Node());
        }

        return new AppletSnapshot(applet, rootExisted: true, ReadNode(key));
    }

    // Names and data are stored as bytes, so a name with half a surrogate pair and data that is not text stay what they are. The plain
    // name beside them is for a person who reads the file.
    internal JsonObject ToJson() => new()
    {
        ["key"] = Key.SubPath,
        ["existed"] = _rootExisted,
        ["root"] = ToJson(_root),
    };

    private static JsonObject ToJson(Node node) => new()
    {
        ["values"] = new JsonArray(node.Values.Select(pair => (JsonNode?)new JsonObject
        {
            ["name"] = pair.Key,
            ["nameUtf16"] = NameToHex(pair.Key),
            ["type"] = pair.Value.Type,
            ["data"] = Util.Hex(pair.Value.Data),
        }).ToArray()),
        ["keys"] = new JsonArray(node.Children.Select(pair => (JsonNode?)new JsonObject
        {
            ["name"] = pair.Key,
            ["nameUtf16"] = NameToHex(pair.Key),
            ["content"] = ToJson(pair.Value),
        }).ToArray()),
    };

    internal static AppletSnapshot FromJson(JsonObject json, AppletKey applet)
    {
        string subPath = json["key"]!.GetValue<string>();
        if (!string.Equals(subPath, applet.SubPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new JsonException($"The file holds the key HKCU\\{subPath}.");
        }

        return new AppletSnapshot(applet, json["existed"]!.GetValue<bool>(), NodeFromJson(json["root"]!.AsObject()));
    }

    private static Node NodeFromJson(JsonObject json)
    {
        var node = new Node();
        foreach (JsonNode? value in json["values"]!.AsArray())
        {
            node.Values.Add(
                NameFromHex(value!["nameUtf16"]!.GetValue<string>()),
                new RegistryNative.RawValue(value["type"]!.GetValue<uint>(), Convert.FromHexString(value["data"]!.GetValue<string>())));
        }

        foreach (JsonNode? child in json["keys"]!.AsArray())
        {
            node.Children.Add(NameFromHex(child!["nameUtf16"]!.GetValue<string>()), NodeFromJson(child["content"]!.AsObject()));
        }

        return node;
    }

    private static string NameToHex(string name) => Util.Hex(MemoryMarshal.AsBytes(name.AsSpan()).ToArray());

    private static string NameFromHex(string hex) => new(MemoryMarshal.Cast<byte, char>(Convert.FromHexString(hex)));

    private static Node ReadNode(RegistryKey key)
    {
        var node = new Node();
        foreach (string name in key.GetValueNames())
        {
            RegistryNative.RawValue? raw = RegistryNative.QueryRaw(key.Handle, name);
            if (raw is not null)
            {
                node.Values[name] = raw.Value;
            }
        }

        foreach (string child in key.GetSubKeyNames())
        {
            using RegistryKey? sub = key.OpenSubKey(child, writable: false);
            if (sub is not null)
            {
                node.Children[child] = ReadNode(sub);
            }
        }

        return node;
    }

    // One line per key or value, sorted, with hex bytes. Two snapshots are equal when their descriptions are.
    internal string Describe()
    {
        if (!_rootExisted)
        {
            return "applet key absent";
        }

        var lines = new List<string>();
        Flatten(_root, string.Empty, lines);
        lines.Sort(StringComparer.Ordinal);
        return string.Join("\n", lines);
    }

    private static void Flatten(Node node, string path, List<string> lines)
    {
        lines.Add($"K {path}");
        foreach (var (name, value) in node.Values)
        {
            lines.Add($"V {path}|{name}|{value.Type}|{Util.Hex(value.Data)}");
        }

        foreach (var (name, child) in node.Children)
        {
            Flatten(child, path + @"\" + name, lines);
        }
    }

    // Short form used in the run log.
    internal string Summary()
    {
        if (!_rootExisted)
        {
            return "applet key absent";
        }

        int keys = 0;
        int values = 0;
        Count(_root, ref keys, ref values);
        string[] managed = { "LastKey", "View", "FindFlags" };
        var parts = managed.Select(name =>
        {
            if (_root.Values.TryGetValue(name, out RegistryNative.RawValue v))
            {
                return $"{name}=type {v.Type} {Util.Hex(v.Data)}";
            }

            return $"{name}=<absent>";
        });
        return $"applet key present with {keys} subkeys and {values} values; " + string.Join("; ", parts);
    }

    private static void Count(Node node, ref int keys, ref int values)
    {
        keys++;
        values += node.Values.Count;
        foreach (Node child in node.Children.Values)
        {
            Count(child, ref keys, ref values);
        }
    }

    internal void Restore()
    {
        if (!_rootExisted)
        {
            RegistryGuard.DeleteAppletKeyTree(Key);
        }
        else
        {
            RestoreNode(Key, string.Empty, _root);
        }

        AppletSnapshot after = Capture(Key);
        if (after.Describe() != Describe())
        {
            throw new InvalidOperationException($"Applet restore mismatch after restore. Before: {Summary()}. After: {after.Summary()}.");
        }
    }

    private static void RestoreNode(AppletKey applet, string relative, Node expected)
    {
        using RegistryKey key = RegistryGuard.OpenOrCreateAppletKey(applet, relative);

        foreach (string name in key.GetValueNames())
        {
            if (!expected.Values.ContainsKey(name))
            {
                RegistryGuard.DeleteAppletValue(applet, relative, name);
            }
        }

        foreach (var (name, value) in expected.Values)
        {
            RegistryNative.RawValue? current = RegistryNative.QueryRaw(key.Handle, name);
            if (current is null || current.Value.Type != value.Type || !current.Value.Data.AsSpan().SequenceEqual(value.Data))
            {
                RegistryGuard.SetAppletValue(applet, relative, name, value.Type, value.Data);
            }
        }

        foreach (string child in key.GetSubKeyNames())
        {
            if (!expected.Children.ContainsKey(child))
            {
                RegistryGuard.DeleteAppletSubtree(applet, Join(relative, child));
            }
        }

        foreach (var (child, node) in expected.Children)
        {
            RestoreNode(applet, Join(relative, child), node);
        }
    }

    private static string Join(string relative, string child) => relative.Length == 0 ? child : relative + @"\" + child;
}
