using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Bwc.Oracle.Capture;

// Shared output helpers: deterministic JSON (LF, no byte-order mark, no timestamps), the environment blocks
// every tracked output carries, and screenshots of a single window with PrintWindow.
internal static class Report
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static void WriteJson(string path, JsonNode node)
    {
        Util.WriteUtf8NoBom(path, ToRedactedJson(node));
        Console.WriteLine($"wrote {path}");
    }

    // The JSON text of a tracked or local output, redacted in its string values only (see RedactValues).
    internal static string ToRedactedJson(JsonNode node) =>
        RedactValues(node, CurrentTokens()).ToJsonString(Options).Replace("\r\n", "\n") + "\n";

    // The user's SID and this machine's name never reach an output file, tracked or local. The SID is what the HKEY_USERS
    // node is named after, the machine name appears in the remote node's label, and the short user name in profile paths.
    internal static List<(string Value, string Replacement)> CurrentTokens()
    {
        var tokens = new List<(string Value, string Replacement)>();
        string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;
        if (sid.Length > 0)
        {
            tokens.Add((sid, "<SID>"));
        }

        string machine = Environment.MachineName;
        if (machine.Length > 0)
        {
            tokens.Add((machine, "<COMPUTER>"));
        }

        string user = Environment.UserName;
        if (user.Length > 0)
        {
            tokens.Add((user, "<USER>"));
        }

        return tokens;
    }

    // Replaces each token only where it is a whole token: no letter or digit right before or right after it, and the case
    // is ignored. Where two tokens could match at one place, the longer one wins. A token with a dot or a hyphen is literal.
    internal static string RedactTokens(string text, IReadOnlyList<(string Value, string Replacement)> tokens)
    {
        List<(string Value, string Replacement)> ordered = tokens
            .Where(token => token.Value.Length > 0)
            .GroupBy(token => token.Value, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderByDescending(token => token.Value.Length)
            .ToList();
        if (ordered.Count == 0)
        {
            return text;
        }

        Dictionary<string, string> replacements = ordered.ToDictionary(
            token => token.Value,
            token => token.Replacement,
            StringComparer.OrdinalIgnoreCase);
        string alternatives = string.Join("|", ordered.Select(token => Regex.Escape(token.Value)));
        var matcher = new Regex(
            $"(?<![\\p{{L}}\\p{{N}}])(?:{alternatives})(?![\\p{{L}}\\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
        return matcher.Replace(text, match => replacements[match.Value]);
    }

    // A copy of the tree with the string values redacted. Property names, numbers, booleans and nulls are copied as they are,
    // so a short name never changes a key or a number.
    internal static JsonNode RedactValues(JsonNode node, IReadOnlyList<(string Value, string Replacement)> tokens)
    {
        JsonNode copy = node.DeepClone();
        RedactChildren(copy, tokens);
        return copy;
    }

    private static void RedactChildren(JsonNode node, IReadOnlyList<(string Value, string Replacement)> tokens)
    {
        if (node is JsonObject obj)
        {
            foreach (string key in obj.Select(property => property.Key).ToArray())
            {
                JsonNode? child = obj[key];
                if (child is JsonValue value && value.TryGetValue(out string? text))
                {
                    obj[key] = JsonValue.Create(RedactTokens(text ?? string.Empty, tokens));
                }
                else if (child is not null)
                {
                    RedactChildren(child, tokens);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (int index = 0; index < array.Count; index++)
            {
                JsonNode? child = array[index];
                if (child is JsonValue value && value.TryGetValue(out string? text))
                {
                    array[index] = JsonValue.Create(RedactTokens(text ?? string.Empty, tokens));
                }
                else if (child is not null)
                {
                    RedactChildren(child, tokens);
                }
            }
        }
    }

    // Tracked reasons must not change between runs, so the process and window list that a timeout message carries
    // (pids and handles) is cut off here. The full message still goes to stderr.
    internal static string StableReason(string message)
    {
        int cut = message.IndexOf(" Windows of pid ", StringComparison.Ordinal);
        return cut < 0 ? message : message[..cut];
    }

    internal static JsonObject OsInfo()
    {
        using RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false)
            ?? throw new InvalidOperationException("Cannot read the Windows NT version key.");
        return new JsonObject
        {
            ["productName"] = key.GetValue("ProductName")?.ToString(),
            ["currentBuild"] = key.GetValue("CurrentBuild")?.ToString(),
            ["ubr"] = Convert.ToInt32(key.GetValue("UBR") ?? 0),
            ["displayVersion"] = key.GetValue("DisplayVersion")?.ToString(),
            ["processArchitecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
        };
    }

    internal static JsonObject RegeditInfo() => new()
    {
        ["path"] = RegeditProcess.RegeditPath,
        ["fileVersion"] = System.Diagnostics.FileVersionInfo.GetVersionInfo(RegeditProcess.RegeditPath).FileVersion,
        ["compatLayer"] = "RunAsInvoker",
    };

    internal static JsonObject DpiInfo(uint system, uint window, bool allowDpi) => new()
    {
        ["system"] = system,
        ["window"] = window,
        ["requiredForParity"] = 96,
        ["overrideAllowed"] = allowDpi,
    };

    // Relative rectangle: position inside the reference origin, in device pixels.
    internal static JsonObject RelRect(NativeRect screen, int originX, int originY) => new()
    {
        ["x"] = screen.Left - originX,
        ["y"] = screen.Top - originY,
        ["width"] = screen.Width,
        ["height"] = screen.Height,
    };

    internal static void SaveWindow(IntPtr hwnd, string path)
    {
        if (!Win32.GetWindowRect(hwnd, out NativeRect r) || r.Width <= 0 || r.Height <= 0)
        {
            throw new InvalidOperationException($"GetWindowRect failed or empty for window 0x{hwnd:X}.");
        }

        using var bitmap = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                if (!Win32.PrintWindow(hwnd, hdc, Msg.PW_RENDERFULLCONTENT))
                {
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "PrintWindow(PW_RENDERFULLCONTENT) failed.");
                }
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        bitmap.Save(path, ImageFormat.Png);
        Console.WriteLine($"wrote {path} ({r.Width}x{r.Height})");
    }
}
