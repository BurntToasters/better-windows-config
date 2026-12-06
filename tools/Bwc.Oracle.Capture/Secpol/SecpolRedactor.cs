using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Security.Principal;

namespace Bwc.Oracle.Capture.Secpol;

// Failure cases considered before implementation: scanning serialized JSON can corrupt object keys; a computer or user
// token can occur inside words such as Architecture or search; qualified and short user names can overlap; and SID,
// computer, and user values must all be redacted without rewriting non-string JSON values.
internal static class SecpolRedactor
{
    private sealed record Token(string Value, string Group);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static string RedactJson(string json)
    {
        JsonNode? root = JsonNode.Parse(json) ?? throw new InvalidDataException("Secpol JSON redaction received a null document.");
        RedactNodeValues(root, CreateTextRedactor());
        return root.ToJsonString(JsonOptions);
    }

    internal static string RedactText(string text) => CreateTextRedactor()(text);

    private static Func<string, string> CreateTextRedactor()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;

        string machine = Environment.MachineName;
        string shortUser = Environment.UserName;
        string qualifiedUser;
        try
        {
            qualifiedUser = WindowsIdentity.GetCurrent().Name ?? string.Empty;
        }
        catch (Exception error) when (error is InvalidOperationException or System.Security.SecurityException or PlatformNotSupportedException)
        {
            qualifiedUser = string.Empty;
        }

        var tokens = new List<Token>();
        if (machine.Length > 0) tokens.Add(new Token(machine, "computer"));
        if (qualifiedUser.Length > 0) tokens.Add(new Token(qualifiedUser, "user"));
        if (shortUser.Length > 0) tokens.Add(new Token(shortUser, "user"));

        List<Token> unique = tokens
            .GroupBy(token => token.Value, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(token => token.Group == "computer" ? 0 : 1).First())
            .OrderByDescending(token => token.Value.Length)
            .ToList();
        Dictionary<string, string> replacements = unique.ToDictionary(
            token => token.Value,
            token => token.Group,
            StringComparer.OrdinalIgnoreCase);
        string alternatives = string.Join("|", unique.Select(token => Regex.Escape(token.Value)));
        Regex? matcher = unique.Count == 0
            ? null
            : new Regex($"(?<![\\p{{L}}\\p{{N}}_])(?:{alternatives})(?![\\p{{L}}\\p{{N}}_])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        return text =>
        {
            if (sid.Length > 0) text = text.Replace(sid, "<SID>", StringComparison.OrdinalIgnoreCase);
            return matcher is null
                ? text
                : matcher.Replace(text, match => replacements[match.Value] == "computer" ? "<COMPUTER>" : "<USER>");
        };
    }

    private static void RedactNodeValues(JsonNode node, Func<string, string> redactText)
    {
        if (node is JsonObject obj)
        {
            foreach (string key in obj.Select(property => property.Key).ToArray())
            {
                JsonNode? child = obj[key];
                if (TryGetString(child, out string value))
                {
                    obj[key] = JsonValue.Create(redactText(value));
                }
                else if (child is not null)
                {
                    RedactNodeValues(child, redactText);
                }
            }
        }
        else if (node is JsonArray array)
        {
            for (int index = 0; index < array.Count; index++)
            {
                JsonNode? child = array[index];
                if (TryGetString(child, out string value))
                {
                    array[index] = JsonValue.Create(redactText(value));
                }
                else if (child is not null)
                {
                    RedactNodeValues(child, redactText);
                }
            }
        }
    }

    private static bool TryGetString(JsonNode? node, out string value)
    {
        if (node is JsonValue jsonValue && jsonValue.TryGetValue(out string? text))
        {
            value = text ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
