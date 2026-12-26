using System.Collections.Immutable;
using System.Globalization;

namespace Bwc.SecurityPolicy.Firewall;

/// <summary>Why <see cref="FirewallRuleValidator"/> refuses a value.</summary>
public enum FirewallRuleProblemKind
{
    /// <summary>The field needs a value and has none.</summary>
    Missing,

    /// <summary>The value has the wrong type for the field. This is a caller error, not a typing error.</summary>
    WrongType,

    /// <summary>Windows does not take this text in this field, or a list has it twice.</summary>
    Invalid,

    /// <summary>The value is valid alone and not together with the rest: Any in a longer list, or ports that do not go
    /// with the protocol or the direction.</summary>
    Conflict,
}

/// <summary>One refused value of a firewall rule.</summary>
/// <param name="Field">The field token, for example <c>remote-addresses</c>, as in <c>GetRuleFieldEntryId</c>.</param>
/// <param name="Kind">The reason.</param>
/// <param name="Item">The refused text, or the refused member of a list. Null when the whole value is meant.</param>
public sealed record FirewallRuleProblem(string Field, FirewallRuleProblemKind Kind, string? Item = null);

/// <summary>
/// The one check and the one comparison of firewall rule values, for the engine and for every page that edits a rule.
/// The rules come from the documentation of New-NetFirewallRule, the semantic checks of MS-FASP FW_RULE, and the forms
/// that Windows returns for real rules. Values are never changed here.
/// </summary>
public static class FirewallRuleValidator
{
    private const string AnyWord = "Any";
    private const int MaximumTextLength = 32768;
    private const int MaximumListLength = 256;

    // MS-FASP FW_RULE: names and descriptions have fewer than 10,000 characters, programs and services fewer than 260.
    private const int NameLimit = 10000;
    private const int PathLimit = 260;

    private const int AnyProtocol = 256;
    private const int TcpProtocol = 6;
    private const int UdpProtocol = 17;

    private static readonly ImmutableDictionary<string, int> ProtocolNames = ImmutableDictionary.CreateRange(
        StringComparer.OrdinalIgnoreCase,
        new KeyValuePair<string, int>[]
        {
            new(AnyWord, AnyProtocol), new("ICMPv4", 1), new("TCP", TcpProtocol), new("UDP", UdpProtocol), new("ICMPv6", 58),
        });

    // The ports that Windows finds itself: the side of the rule, the protocol and the direction where a word can match.
    private static readonly ImmutableArray<PortWord> PortWords =
    [
        new("RPC", "local-ports", TcpProtocol, "inbound"),
        new("RPCEPMap", "local-ports", TcpProtocol, "inbound"),
        new("IPHTTPSIn", "local-ports", TcpProtocol, "inbound"),
        new("Teredo", "local-ports", UdpProtocol, "inbound"),
        new("PlayToDiscovery", "local-ports", UdpProtocol, "inbound"),
        new("IPHTTPSOut", "remote-ports", TcpProtocol, "outbound"),
    ];

    private static readonly ImmutableArray<string> ProfileWords = [AnyWord, "Domain", "Private", "Public"];

    /// <summary>Checks one value alone.</summary>
    /// <param name="field">A field token of <c>FirewallPolicyProvider.GetRuleFieldEntryId</c>.</param>
    /// <param name="value">The value that would be saved.</param>
    /// <returns>The problem, or null when Windows can take the value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The field is not a field of a firewall rule.</exception>
    public static FirewallRuleProblem? CheckField(string field, SecurityPolicyValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        SecurityPolicyValueKind kind = FirewallPolicyProvider.GetRuleFieldKind(field)
            ?? throw new ArgumentOutOfRangeException(nameof(field), field, "The firewall rule has no such field.");
        return (kind, value) switch
        {
            (SecurityPolicyValueKind.String, SecurityPolicyStringValue text) => CheckText(field, text.Value),
            (SecurityPolicyValueKind.StringList, SecurityPolicyStringListValue list) => CheckList(field, list.Values),
            (SecurityPolicyValueKind.Enum, SecurityPolicyEnumValue choice) => CheckChoice(field, choice.ValueId),
            (SecurityPolicyValueKind.Integer, SecurityPolicyIntegerValue number) =>
                field == "interface-types" && number.Value is < 0 or > 7
                    ? new FirewallRuleProblem(field, FirewallRuleProblemKind.Invalid, number.Value.ToString(CultureInfo.InvariantCulture))
                    : null,
            (SecurityPolicyValueKind.Boolean, SecurityPolicyBooleanValue) => null,
            _ => new FirewallRuleProblem(field, FirewallRuleProblemKind.WrongType),
        };
    }

    /// <summary>
    /// Checks a whole new rule: each value alone, and the ports against the protocol and the direction. A wizard page
    /// can take the problems of its own fields and leave the others for later pages.
    /// </summary>
    /// <returns>All problems in the order of the fields, empty when the rule can be created.</returns>
    public static ImmutableArray<FirewallRuleProblem> CheckDraft(FirewallRuleDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var problems = ImmutableArray.CreateBuilder<FirewallRuleProblem>();
        foreach ((string field, SecurityPolicyValue value) in FirewallPolicyProvider.GetDraftValues(draft))
        {
            if (CheckField(field, value) is { } problem)
            {
                problems.Add(problem);
            }
            else if (field is "local-ports" or "remote-ports" && value is SecurityPolicyStringListValue ports &&
                CheckPortsOfDraft(field, ports.Values, draft) is { } conflict)
            {
                problems.Add(conflict);
            }
        }

        return problems.ToImmutable();
    }

    /// <summary>
    /// Says whether two values of a field mean the same for Windows. Windows returns some values in another form than it
    /// got them, for example <c>10.0.0.0/8</c> as <c>10.0.0.0/255.0.0.0</c>, so a compare by text finds changes that are
    /// none. The order of a list does not count.
    /// </summary>
    public static bool SameValue(string field, SecurityPolicyValue left, SecurityPolicyValue right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        return (left, right) switch
        {
            (SecurityPolicyStringListValue first, SecurityPolicyStringListValue second) =>
                Members(field, first.Values).SetEquals(Members(field, second.Values)),
            (SecurityPolicyStringValue first, SecurityPolicyStringValue second) => field switch
            {
                "protocol" => ProtocolNumber(first.Value) is { } number
                    ? number == ProtocolNumber(second.Value)
                    : string.Equals(first.Value, second.Value, StringComparison.OrdinalIgnoreCase),
                "program" or "service" => string.Equals(first.Value, second.Value, StringComparison.OrdinalIgnoreCase),
                _ => string.Equals(first.Value, second.Value, StringComparison.Ordinal),
            },
            _ => Equals(left, right),
        };
    }

    /// <summary>Gives a word the spelling that Windows uses and returns every other text unchanged.</summary>
    internal static string SpellLikeWindows(string field, string text)
    {
        IEnumerable<string> words = field switch
        {
            "protocol" => ProtocolNames.Keys,
            "program" => [AnyWord, "System"],
            "service" => [AnyWord],
            "local-ports" or "remote-ports" => PortWords.Where(word => word.Field == field).Select(word => word.Text).Append(AnyWord),
            "local-addresses" or "remote-addresses" => FirewallAddress.Words.Append(AnyWord),
            _ => [],
        };
        return words.FirstOrDefault(word => string.Equals(word, text, StringComparison.OrdinalIgnoreCase)) ?? text;
    }

    private static FirewallRuleProblem? CheckText(string field, string text)
    {
        bool invalid = text.Length > MaximumTextLength || HasForbiddenControlCharacter(field, text) || field switch
        {
            "display-name" => text.Length >= NameLimit || text.Contains('|', StringComparison.Ordinal) ||
                text.Equals("All", StringComparison.OrdinalIgnoreCase),
            "description" => text.Length >= NameLimit || text.Contains('|', StringComparison.Ordinal),
            "protocol" => text.Length != 0 && ProtocolNumber(text) is null,
            "program" => text.Length != 0 && !IsProgram(text),
            "service" => text.Length >= PathLimit || text.AsSpan().ContainsAny('/', '\\', '|'),
            _ => false,
        };
        if (invalid)
        {
            return new FirewallRuleProblem(field, FirewallRuleProblemKind.Invalid, text);
        }

        bool needsText = field is "display-name" or "protocol" or "program" or "service";
        return needsText && string.IsNullOrWhiteSpace(text) ? new FirewallRuleProblem(field, FirewallRuleProblemKind.Missing) : null;
    }

    /// <summary>
    /// A description can have several lines, and Windows forbids only the pipe character in it. A line break or a tab in any
    /// other text, and every other control character, is a mistake.
    /// </summary>
    internal static bool HasForbiddenControlCharacter(string field, string text) =>
        text.Any(character => char.IsControl(character) && !(field == "description" && character is '\r' or '\n' or '\t'));

    private static FirewallRuleProblem? CheckChoice(string field, string valueId)
    {
        bool known = field switch
        {
            "direction" => valueId is "inbound" or "outbound",
            "action" => valueId is "allow" or "block" or "allow-bypass",
            "edge-traversal" => valueId is "block" or "allow" or "defer-to-user" or "defer-to-app",
            "authentication" => valueId is "not-required" or "required" or "no-encap",
            "encryption" => valueId is "not-required" or "required" or "dynamic",
            _ => false,
        };
        return known ? null : new FirewallRuleProblem(field, FirewallRuleProblemKind.Invalid, valueId);
    }

    private static FirewallRuleProblem? CheckList(string field, ImmutableArray<string> items)
    {
        bool hasAnyWord = field is "profiles" or "local-ports" or "remote-ports" or "local-addresses" or "remote-addresses";
        if (items.Length == 0)
        {
            return hasAnyWord ? new FirewallRuleProblem(field, FirewallRuleProblemKind.Missing) : null;
        }

        if (items.Length > MaximumListLength)
        {
            return new FirewallRuleProblem(field, FirewallRuleProblemKind.Invalid);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in items)
        {
            bool valid = !string.IsNullOrWhiteSpace(item) && !item.Any(char.IsControl) && seen.Add(item) && field switch
            {
                "profiles" => ProfileWords.Contains(item, StringComparer.OrdinalIgnoreCase),
                "local-ports" or "remote-ports" => IsAny(item) || PortRange(item) is not null || FindPortWord(field, item) is not null,
                "local-addresses" => IsAny(item) || FirewallAddress.TryParse(item, out _),
                "remote-addresses" => IsAny(item) || FirewallAddress.TryParse(item, out _) || FirewallAddress.IsWord(item),
                _ => true,
            };
            if (!valid)
            {
                return new FirewallRuleProblem(field, FirewallRuleProblemKind.Invalid, item);
            }
        }

        return hasAnyWord && items.Length > 1 && items.FirstOrDefault(IsAny) is { } any
            ? new FirewallRuleProblem(field, FirewallRuleProblemKind.Conflict, any)
            : null;
    }

    private static FirewallRuleProblem? CheckPortsOfDraft(string field, ImmutableArray<string> ports, FirewallRuleDraft draft)
    {
        int? protocol = ProtocolNumber(draft.Protocol);
        foreach (string port in ports)
        {
            bool fits = IsAny(port) ||
                (FindPortWord(field, port) is { } word
                    ? word.Protocol == protocol && word.Direction == draft.Direction
                    : protocol is TcpProtocol or UdpProtocol);
            if (!fits)
            {
                return new FirewallRuleProblem(field, FirewallRuleProblemKind.Conflict, port);
            }
        }

        return null;
    }

    private static bool IsAny(string text) => text.Equals(AnyWord, StringComparison.OrdinalIgnoreCase);

    private static int? ProtocolNumber(string text) =>
        ProtocolNames.TryGetValue(text, out int named)
            ? named
            : byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out byte number) ? number : null;

    /// <summary>
    /// A program is Any, System, or an absolute path. Windows keeps a variable in the path and expands it itself, so the
    /// expanded path decides. A variable that does not exist stays in the text, and the path is then not absolute.
    /// </summary>
    private static bool IsProgram(string text) =>
        SpellLikeWindows("program", text) is AnyWord or "System" ||
        text.Length < PathLimit && !text.AsSpan().ContainsAny("/*?\"<>|") &&
        Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(text));

    private static (ushort First, ushort Last)? PortRange(string text)
    {
        string[] parts = text.Split('-');
        if (parts.Length > 2 ||
            !ushort.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort first) ||
            !ushort.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort last))
        {
            return null;
        }

        return first <= last ? (first, last) : null;
    }

    private static PortWord? FindPortWord(string field, string text) =>
        PortWords.FirstOrDefault(word => word.Field == field && string.Equals(word.Text, text, StringComparison.OrdinalIgnoreCase));

    /// <summary>The members of a list in a form that is equal for equal meaning.</summary>
    private static HashSet<string> Members(string field, ImmutableArray<string> items)
    {
        IEnumerable<string> members = field switch
        {
            "profiles" when items.Any(IsAny) => ProfileWords.Where(word => !IsAny(word)),
            "local-ports" or "remote-ports" => items.Select(item => PortRange(item) is { } range ? $"{range.First}-{range.Last}" : item),
            "local-addresses" or "remote-addresses" => items.SelectMany(FirewallAddress.Members),
            _ => items,
        };
        return new HashSet<string>(members, StringComparer.OrdinalIgnoreCase);
    }

    private sealed record PortWord(string Text, string Field, int Protocol, string Direction);
}
