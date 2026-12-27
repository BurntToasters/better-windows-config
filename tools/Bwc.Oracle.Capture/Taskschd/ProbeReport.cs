using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bwc.Oracle.Capture.Taskschd;

/// Collects the cases and writes them without the names of the user and the computer (TP-6, TP-7).
internal sealed partial class ProbeReport(string runId)
{
    private readonly JsonArray _cases = [];
    private readonly JsonArray _details = [];

    internal int Count => _cases.Count;

    /// Runs one case. The body returns what was observed. A refused call is a result, not a failure of the probe.
    internal void Case(string id, string question, Func<JsonNode?> body)
    {
        var entry = new JsonObject { ["id"] = id, ["question"] = question };
        try
        {
            JsonNode? observed = body();
            entry["accepted"] = true;
            entry["observed"] = observed;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or InvalidOperationException))
        {
            entry["accepted"] = false;
            entry["hresult"] = $"0x{error.HResult:X8}";
            _details.Add(new JsonObject { ["id"] = id, ["message"] = Redact(error.Message) });
        }
        _cases.Add(JsonNode.Parse(Redact(entry.ToJsonString()))!);
        Console.WriteLine($"  {id}: {(entry["accepted"]!.GetValue<bool>() ? "accepted" : "refused " + entry["hresult"])}");
    }

    internal static JsonNode Try(Func<JsonNode?> body)
    {
        try
        {
            return new JsonObject { ["accepted"] = true, ["observed"] = body() };
        }
        catch (Exception error) when (error is not (OutOfMemoryException or InvalidOperationException))
        {
            return new JsonObject { ["accepted"] = false, ["hresult"] = $"0x{error.HResult:X8}" };
        }
    }

    internal void Write(string trackedPath, string detailPath, JsonObject header)
    {
        var root = new JsonObject { ["schemaVersion"] = 1, ["tool"] = "taskschd-interface-probe" };
        foreach (var (name, value) in header)
        {
            root[name] = value?.DeepClone();
        }
        root["cases"] = _cases.DeepClone();
        string text = Redact(root.ToJsonString(Options));
        CheckPrivate(text);
        string details = Redact(_details.ToJsonString(Options));
        CheckPrivate(details);
        Directory.CreateDirectory(Path.GetDirectoryName(trackedPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(detailPath)!);
        File.WriteAllText(trackedPath, text + Environment.NewLine);
        File.WriteAllText(detailPath, details + Environment.NewLine);
    }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string User = Environment.UserName;
    private static readonly string Computer = Environment.MachineName;
    private static readonly string Domain = Environment.UserDomainName;

    private string Redact(string text)
    {
        text = AccountSid().Replace(text, "<sid>");
        foreach (string separator in new[] { @"\\", @"\", @"\u005C" })
        {
            text = text.Replace(Domain + separator + User, "<user>", StringComparison.OrdinalIgnoreCase);
        }
        text = Whole(User).Replace(text, "<user>");
        text = Whole(Computer).Replace(text, "<computer>");
        return text.Replace(runId, "<run>", StringComparison.Ordinal);
    }

    private static void CheckPrivate(string text)
    {
        string? sid = WindowsIdentity.GetCurrent().User?.Value;
        if (Whole(User).IsMatch(text) || Whole(Computer).IsMatch(text) || (sid is not null && text.Contains(sid, StringComparison.Ordinal)) || AccountSid().IsMatch(text))
        {
            throw new InvalidOperationException("the result still holds an account, a computer name or a SID; nothing was written");
        }
    }

    private static Regex Whole(string name) => new($"(?<![A-Za-z0-9]){Regex.Escape(name)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"S-1-5-21(?:-[0-9]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex AccountSid();
}
