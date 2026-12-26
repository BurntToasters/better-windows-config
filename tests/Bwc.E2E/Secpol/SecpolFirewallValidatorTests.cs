using System.Collections.Immutable;
using Bwc.E2E.Harness;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// The one check of firewall rule values that the engine, the wizard and the properties sheet share (F102 to F112 in
/// docs/failure-modes/secpol-firewall.md). The accepted and refused texts come from the documentation of
/// New-NetFirewallRule, the semantic checks of MS-FASP FW_RULE, and the answers of the Windows firewall API.
/// Nothing is read from or written to the firewall.
/// </summary>
[TestClass]
public sealed class SecpolFirewallValidatorTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_Addresses()
    {
        int start = E2EResults.CheckCount;
        string[] both =
        [
            "Any", "any", "10.0.0.1", "10.0.0.0/8", "10.1.2.3/8", "10.0.0.0/255.0.0.0", "10.0.0.1/32", "10.0.0.1-10.0.0.9",
            "10.0.0.1-10.0.0.1", "0.0.0.0-255.255.255.255", "fe80::1", "FE80::1", "fe80::/64", "2001:db8::1/64", "::/0",
            "fe80::1-fe80::9", "::ffff:10.0.0.1",
        ];
        string[] remoteOnly =
        [
            "LocalSubnet", "localsubnet", "LocalSubnet4", "LocalSubnet6", "DNS", "dns", "DNS4", "DHCP", "WINS", "DefaultGateway",
            "defaultgateway6", "Internet", "Intranet", "IntranetRemoteAccess", "PlayToDevice", "CaptivePortal",
        ];
        string[] never =
        [
            "10", "192.168.1", "010.0.0.1", "0x0a.0.0.1", "10.0.0.256", "10.0.0.1.2", "10.0.0.0/abc", "10.0.0.0/33", "10.0.0.0/",
            "/8", "10.0.0.0/-1", "10.0.0.0/8/8", "10.0.0.0/255.0.255.0", "10.0.0.0/255.0.0", "fe80::/129", "fe80::/255.0.0.0",
            "fe80::1%5", "[fe80::1]", "[fe80::1]:80", "10.0.0.9-10.0.0.1", "10.0.0.1-fe80::1", "10.0.0.1-", "-10.0.0.1",
            "10.0.0.1-10.0.0.2-10.0.0.3", "10.0.0.1 - 10.0.0.9", " 10.0.0.1", "", " ", "LocalSubnet5", "Any4", "MyPC", "10.0.0.1:80",
        ];
        foreach (string text in both)
        {
            Accepts("local-addresses", text);
            Accepts("remote-addresses", text);
        }

        foreach (string text in remoteOnly)
        {
            Accepts("remote-addresses", text);
            Refuses("local-addresses", FirewallRuleProblemKind.Invalid, text);
        }

        foreach (string text in never)
        {
            Refuses("local-addresses", FirewallRuleProblemKind.Invalid, text);
            Refuses("remote-addresses", FirewallRuleProblemKind.Invalid, text);
        }

        Accepts("remote-addresses", "LocalSubnet6", "ff02::1", "fe80::/64");
        Refuses("remote-addresses", FirewallRuleProblemKind.Invalid, "10.0.0.1", "10.0.0.1");
        Refuses("remote-addresses", FirewallRuleProblemKind.Conflict, "Any", "10.0.0.1");
        Refuses("remote-addresses", FirewallRuleProblemKind.Missing);
        FirewallRuleProblem? named = FirewallRuleValidator.CheckField("remote-addresses", List("10.0.0.1", "192.168.1"));
        Check("address.names-the-refused-item", named?.Item == "192.168.1" && named.Field == "remote-addresses", $"problem={named}");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_Ports()
    {
        int start = E2EResults.CheckCount;
        foreach (string field in new[] { "local-ports", "remote-ports" })
        {
            foreach (string text in new[] { "Any", "any", "80", "0", "65535", "80-90", "80-80", "0-65535" })
            {
                Accepts(field, text);
            }

            foreach (string text in new[] { "65536", "-1", "90-80", "80-", "-80", "80-90-100", "0x50", "8 0", "http", "", "RPC-", "Teredo-80" })
            {
                Refuses(field, FirewallRuleProblemKind.Invalid, text);
            }

            Accepts(field, "80", "443", "5000-5010");
            Refuses(field, FirewallRuleProblemKind.Conflict, "Any", "80");
            Refuses(field, FirewallRuleProblemKind.Invalid, "80", "80");
            Refuses(field, FirewallRuleProblemKind.Missing);
        }

        foreach (string word in new[] { "RPC", "rpc", "RPCEPMap", "Teredo", "IPHTTPSIn", "PlayToDiscovery" })
        {
            Accepts("local-ports", word);
            Refuses("remote-ports", FirewallRuleProblemKind.Invalid, word);
        }

        Accepts("remote-ports", "IPHTTPSOut");
        Refuses("local-ports", FirewallRuleProblemKind.Invalid, "IPHTTPSOut");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_Protocols()
    {
        int start = E2EResults.CheckCount;
        foreach (string text in new[] { "Any", "any", "TCP", "tcp", "UDP", "ICMPv4", "icmpv6", "0", "1", "6", "47", "255" })
        {
            AcceptsText("protocol", text);
        }

        foreach (string text in new[] { "256", "300", "65535", "-1", "GRE", "ICMP", "6 ", "TCP,UDP" })
        {
            RefusesText("protocol", FirewallRuleProblemKind.Invalid, text);
        }

        RefusesText("protocol", FirewallRuleProblemKind.Missing, string.Empty);
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_Programs()
    {
        int start = E2EResults.CheckCount;
        string[] accepted =
        [
            "Any", "any", "System", "system", @"C:\Windows\notepad.exe", @"%SystemRoot%\system32\svchost.exe",
            @"%ProgramFiles%\Example\app.exe", @"%ProgramFiles(x86)%\Example\app.exe", @"\\server\share\app.exe",
        ];
        string[] refused =
        [
            "app.exe", @"..\app.exe", @"C:app.exe", @"\Windows\notepad.exe", @"%BwcNoSuchVariable%\app.exe", @"Example\%SystemRoot%\app.exe",
            @"C:\a*b.exe", @"C:\a?.exe", @"C:\a|b.exe", "C:/Windows/notepad.exe", "\"C:\\app.exe\"", @"C:\a<b.exe", @"C:\" + new string('a', 260),
        ];
        foreach (string text in accepted)
        {
            AcceptsText("program", text);
        }

        foreach (string text in refused)
        {
            RefusesText("program", FirewallRuleProblemKind.Invalid, text);
        }

        RefusesText("program", FirewallRuleProblemKind.Missing, string.Empty);
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_Texts()
    {
        int start = E2EResults.CheckCount;
        AcceptsText("display-name", "Any name, with (signs) & more");
        RefusesText("display-name", FirewallRuleProblemKind.Missing, " ");
        RefusesText("display-name", FirewallRuleProblemKind.Invalid, "a|b");
        RefusesText("display-name", FirewallRuleProblemKind.Invalid, "all");
        RefusesText("display-name", FirewallRuleProblemKind.Invalid, "a\nb");
        RefusesText("display-name", FirewallRuleProblemKind.Invalid, new string('a', 10000));
        AcceptsText("display-name", new string('a', 9999));
        AcceptsText("description", string.Empty);
        RefusesText("description", FirewallRuleProblemKind.Invalid, "a|b");
        RefusesText("description", FirewallRuleProblemKind.Invalid, new string('a', 10000));
        AcceptsText("service", "Any");
        AcceptsText("service", "Dnscache");
        AcceptsText("service", "*");
        RefusesText("service", FirewallRuleProblemKind.Missing, string.Empty);
        RefusesText("service", FirewallRuleProblemKind.Invalid, @"a\b");
        RefusesText("service", FirewallRuleProblemKind.Invalid, "a/b");
        RefusesText("service", FirewallRuleProblemKind.Invalid, "a|b");
        Accepts("profiles", "Domain", "PRIVATE");
        Accepts("profiles", "Any");
        Refuses("profiles", FirewallRuleProblemKind.Conflict, "any", "domain");
        Refuses("profiles", FirewallRuleProblemKind.Invalid, "home");
        Refuses("profiles", FirewallRuleProblemKind.Missing);
        FirewallRuleProblem? type = FirewallRuleValidator.CheckField("profiles", new SecurityPolicyStringValue("any"));
        Check("text.wrong-type", type?.Kind == FirewallRuleProblemKind.WrongType, $"problem={type}");
        bool unknownThrows = false;
        try
        {
            _ = FirewallRuleValidator.CheckField("no-such-field", new SecurityPolicyStringValue("any"));
        }
        catch (ArgumentOutOfRangeException)
        {
            unknownThrows = true;
        }

        Check("text.unknown-field-throws", unknownThrows, "An unknown field is a caller error.");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_Drafts()
    {
        int start = E2EResults.CheckCount;
        CheckDraft("program-and-service", Draft(program: @"%SystemRoot%\system32\svchost.exe", service: "Dnscache"));
        CheckDraft("ports-of-tcp", Draft(protocol: "TCP", localPorts: ["80", "443"]));
        CheckDraft("ports-of-lower-case-tcp", Draft(protocol: "tcp", localPorts: ["80"]));
        CheckDraft("ports-of-number-17", Draft(protocol: "17", localPorts: ["53"]));
        CheckDraft("ports-of-any", Draft(protocol: "Any", localPorts: ["80"]), ("local-ports", FirewallRuleProblemKind.Conflict));
        CheckDraft("ports-of-47", Draft(protocol: "47", remotePorts: ["80"]), ("remote-ports", FirewallRuleProblemKind.Conflict));
        CheckDraft("protocol-47", Draft(protocol: "47"));
        CheckDraft("rpc-inbound-tcp", Draft(protocol: "TCP", localPorts: ["RPC", "443"]));
        CheckDraft("rpc-udp", Draft(protocol: "UDP", localPorts: ["RPC"]), ("local-ports", FirewallRuleProblemKind.Conflict));
        CheckDraft("rpc-outbound", Draft(direction: "outbound", protocol: "TCP", localPorts: ["RPC"]), ("local-ports", FirewallRuleProblemKind.Conflict));
        CheckDraft("teredo-inbound-udp", Draft(protocol: "UDP", localPorts: ["Teredo"]));
        CheckDraft("teredo-tcp", Draft(protocol: "TCP", localPorts: ["Teredo"]), ("local-ports", FirewallRuleProblemKind.Conflict));
        CheckDraft("iphttps-outbound-tcp", Draft(direction: "outbound", protocol: "TCP", remotePorts: ["IPHTTPSOut"]));
        CheckDraft("iphttps-inbound-remote", Draft(protocol: "TCP", remotePorts: ["IPHTTPSOut"]), ("remote-ports", FirewallRuleProblemKind.Conflict));
        CheckDraft(
            "all-problems-are-returned",
            Draft(name: "", program: "app.exe", remoteAddresses: ["10"]),
            ("display-name", FirewallRuleProblemKind.Missing),
            ("remote-addresses", FirewallRuleProblemKind.Invalid),
            ("program", FirewallRuleProblemKind.Invalid));
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public void SecpolFirewallValidator_SameValue()
    {
        int start = E2EResults.CheckCount;
        (string Field, string[] Left, string[] Right, bool Same)[] lists =
        [
            ("remote-addresses", ["10.0.0.0/8"], ["10.0.0.0/255.0.0.0"], true),
            ("remote-addresses", ["10.1.2.3/8"], ["10.0.0.0/255.0.0.0"], true),
            ("remote-addresses", ["10.0.0.0/8"], ["10.0.0.0-10.255.255.255"], true),
            ("remote-addresses", ["10.0.0.1-10.0.0.1"], ["10.0.0.1"], true),
            ("remote-addresses", ["10.0.0.1/32"], ["10.0.0.1/255.255.255.255"], true),
            ("remote-addresses", ["2001:0DB8:0:0::1"], ["2001:db8::1"], true),
            ("remote-addresses", ["LOCALSUBNET", "10.0.0.1"], ["10.0.0.1", "LocalSubnet"], true),
            ("remote-addresses", ["LocalSubnet"], ["LocalSubnet4", "LocalSubnet6"], true),
            ("remote-addresses", ["any"], ["Any"], true),
            ("remote-addresses", ["10.0.0.0/8"], ["10.0.0.0/9"], false),
            ("remote-addresses", ["10.0.0.0/8"], ["10.0.0.0"], false),
            ("remote-addresses", ["10.0.0.0/8"], ["11.0.0.0/8"], false),
            ("remote-addresses", ["10.0.0.0/8", "11.0.0.0/8"], ["10.0.0.0/8"], false),
            ("remote-addresses", ["LocalSubnet"], ["LocalSubnet4"], false),
            ("remote-addresses", ["Any"], ["0.0.0.0-255.255.255.255"], false),
            ("remote-addresses", ["::ffff:10.0.0.1"], ["10.0.0.1"], false),
            ("remote-addresses", ["Any"], ["LocalSubnet"], false),
            ("local-addresses", ["fe80::/64"], ["fe80::-fe80::ffff:ffff:ffff:ffff"], true),
            ("local-ports", ["80-80", "rpc"], ["RPC", "80"], true),
            ("local-ports", ["80-90"], ["80-91"], false),
            ("local-ports", ["80"], ["80", "443"], false),
            ("local-ports", ["RPC"], ["RPCEPMap"], false),
            ("profiles", ["Any"], ["domain", "private", "public"], true),
            ("profiles", ["Any"], ["domain", "private"], false),
            ("interfaces", ["Ethernet", "Wi-Fi"], ["wi-fi", "Ethernet"], true),
            ("interfaces", ["Ethernet"], ["Wi-Fi"], false),
        ];
        foreach ((string field, string[] left, string[] right, bool same) in lists)
        {
            Same(field, List(left), List(right), same);
        }

        (string Field, string Left, string Right, bool Same)[] texts =
        [
            ("protocol", "6", "TCP", true),
            ("protocol", "udp", "17", true),
            ("protocol", "icmpv4", "1", true),
            ("protocol", "58", "ICMPv6", true),
            ("protocol", "047", "47", true),
            ("protocol", "TCP", "UDP", false),
            ("protocol", "Any", "0", false),
            ("program", @"C:\App\A.exe", @"c:\app\a.exe", true),
            ("program", @"%SystemRoot%\notepad.exe", @"C:\Windows\notepad.exe", false),
            ("service", "dnscache", "Dnscache", true),
            ("display-name", "Rule", "rule", false),
            ("description", "a", "b", false),
        ];
        foreach ((string field, string left, string right, bool same) in texts)
        {
            Same(field, new SecurityPolicyStringValue(left), new SecurityPolicyStringValue(right), same);
        }

        Same("action", new SecurityPolicyEnumValue("allow"), new SecurityPolicyEnumValue("block"), false);
        Same("protocol", new SecurityPolicyStringValue("TCP"), List("TCP"), false);
        AssertChecks(start);
    }

    private static FirewallRuleDraft Draft(
        string name = "Validator rule",
        string direction = "inbound",
        string protocol = "Any",
        string[]? localPorts = null,
        string[]? remotePorts = null,
        string[]? remoteAddresses = null,
        string program = "Any",
        string service = "Any") =>
        new(name, string.Empty, direction, "block", protocol, localPorts ?? ["Any"], remotePorts ?? ["Any"], ["Any"],
            remoteAddresses ?? ["Any"], program, service, ["any"]);

    private static SecurityPolicyStringListValue List(params string[] items) => new(items.ToImmutableArray());

    private static void Accepts(string field, params string[] items) =>
        CheckValue(field, List(items), null, string.Join(", ", items));

    private static void Refuses(string field, FirewallRuleProblemKind kind, params string[] items) =>
        CheckValue(field, List(items), kind, string.Join(", ", items));

    private static void AcceptsText(string field, string text) => CheckValue(field, new SecurityPolicyStringValue(text), null, text);

    private static void RefusesText(string field, FirewallRuleProblemKind kind, string text) =>
        CheckValue(field, new SecurityPolicyStringValue(text), kind, text);

    private static void CheckValue(string field, SecurityPolicyValue value, FirewallRuleProblemKind? expected, string shown)
    {
        FirewallRuleProblem? problem = FirewallRuleValidator.CheckField(field, value);
        shown = shown.Length <= 60 ? shown : $"{shown[..60]}... ({shown.Length} characters)";
        Check(
            $"{field}.{(expected is null ? "accepts" : "refuses")}",
            problem?.Kind == expected && (problem is null || problem.Field == field),
            $"'{shown.Replace("\n", "<newline>", StringComparison.Ordinal)}': expected={expected?.ToString() ?? "accepted"}, observed={problem?.ToString() ?? "accepted"}");
    }

    private static void CheckDraft(string name, FirewallRuleDraft draft, params (string Field, FirewallRuleProblemKind Kind)[] expected)
    {
        ImmutableArray<FirewallRuleProblem> problems = FirewallRuleValidator.CheckDraft(draft);
        Check(
            $"draft.{name}",
            problems.Select(problem => (problem.Field, problem.Kind)).OrderBy(item => item.Field, StringComparer.Ordinal)
                .SequenceEqual(expected.OrderBy(item => item.Field, StringComparer.Ordinal)),
            $"expected=[{string.Join("; ", expected)}], observed=[{string.Join("; ", problems)}]");
    }

    private static void Same(string field, SecurityPolicyValue left, SecurityPolicyValue right, bool expected)
    {
        bool forward = FirewallRuleValidator.SameValue(field, left, right);
        bool backward = FirewallRuleValidator.SameValue(field, right, left);
        Check($"same-value.{field}", forward == expected && backward == expected,
            $"{Show(left)} against {Show(right)}: expected={expected}, observed={forward}/{backward}");
    }

    private static string Show(SecurityPolicyValue value) => value switch
    {
        SecurityPolicyStringListValue list => $"[{string.Join(", ", list.Values)}]",
        SecurityPolicyStringValue text => $"'{text.Value}'",
        _ => value.ToString() ?? string.Empty,
    };

    private static void Check(string id, bool pass, string notes) => E2EResults.Record("secpol.firewall.validator." + id, pass, notes);

    private static void AssertChecks(int start)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
