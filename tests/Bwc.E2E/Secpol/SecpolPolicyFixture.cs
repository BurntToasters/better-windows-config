using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bwc.E2E.Secpol;

/// <summary>Small file-backed E2E-only policy fixture. It lives below the current GUI run's data root.</summary>
internal static class SecpolPolicyFixture
{
    private const string FixtureFileName = "security-policy.json";

    private const string InitialFixtureJson = """
        {
          "schemaVersion": 1,
          "family": "AccountPassword",
          "revision": 1,
          "entries": [
            {
              "id": "password.minimum-length",
              "kind": "Integer",
              "constraint": { "kind": "Integer", "minimum": 1, "maximum": 20 },
              "configured": { "status": "Configured", "kind": "Integer", "boolean": null, "integer": 8, "durationSeconds": null, "indefinite": false },
              "effective": { "availability": "Available", "kind": "Integer", "boolean": null, "integer": 10, "durationSeconds": null, "indefinite": false }
            },
            {
              "id": "password.maximum-age",
              "kind": "Duration",
              "constraint": { "kind": "Duration", "minimumSeconds": 0, "maximumSeconds": null },
              "configured": { "status": "Configured", "kind": "Duration", "boolean": null, "integer": null, "durationSeconds": 2592000, "indefinite": false },
              "effective": { "availability": "Available", "kind": "Duration", "boolean": null, "integer": null, "durationSeconds": 2592000, "indefinite": false }
            },
            {
              "id": "password.minimum-age",
              "kind": "Duration",
              "constraint": { "kind": "Duration", "minimumSeconds": 0, "maximumSeconds": 31536000 },
              "configured": { "status": "Configured", "kind": "Duration", "boolean": null, "integer": null, "durationSeconds": 86400, "indefinite": false },
              "effective": { "availability": "Available", "kind": "Duration", "boolean": null, "integer": null, "durationSeconds": 86400, "indefinite": false }
            },
            {
              "id": "password.complexity",
              "kind": "Boolean",
              "constraint": { "kind": "Unconstrained" },
              "configured": { "status": "Configured", "kind": "Boolean", "boolean": true, "integer": null, "durationSeconds": null, "indefinite": false },
              "effective": { "availability": "Available", "kind": "Boolean", "boolean": false, "integer": null, "durationSeconds": null, "indefinite": false }
            }
          ]
        }
        """;

    public static string Create(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        WriteAtomically(path, InitialFixtureJson);
        return path;
    }

    public static string CreateAccountNoOverride(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "AccountPassword",
            ["revision"] = 1,
            ["entries"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "password.enforce-history",
                    ["kind"] = "Integer",
                    ["constraint"] = new JsonObject
                    {
                        ["kind"] = "Integer",
                        ["minimum"] = 0,
                        ["maximum"] = 24,
                    },
                    ["configured"] = NotConfigured("Integer"),
                    ["effective"] = EffectiveInteger(24),
                },
            },
        };

        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static string CreateBasicAudit(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "BasicAudit",
            ["revision"] = 1,
            ["entries"] = new JsonArray(),
        };
        JsonArray entries = document["entries"]!.AsArray();
        Add("basic-audit.account-logon", "AuditAccountLogon", "success", "both");
        Add("basic-audit.account-management", "AuditAccountManage", "failure", "success");
        Add("basic-audit.directory-service-access", "AuditDSAccess", "none", "none");
        Add("basic-audit.logon-events", "AuditLogonEvents", "both", "both");
        Add("basic-audit.object-access", "AuditObjectAccess", "success", "failure");
        Add("basic-audit.policy-change", "AuditPolicyChange", "failure", "failure");
        Add("basic-audit.privilege-use", "AuditPrivilegeUse", "none", "none");
        Add("basic-audit.process-tracking", "AuditProcessTracking", "success", "success");
        Add("basic-audit.system-events", "AuditSystemEvents", "both", "none");
        AddMetadata("basic-audit.status.auditing-mode", new JsonObject { ["status"] = "NotApplicable", ["kind"] = "Boolean" }, EffectiveBoolean(true));
        AddMetadata("basic-audit.status.legacy-policy-override", NotConfigured("Boolean"), EffectiveBoolean(false));
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;

        void Add(string id, string templateKey, string configured, string effective)
        {
            var allowedValues = new JsonArray(
                JsonValue.Create("none"),
                JsonValue.Create("success"),
                JsonValue.Create("failure"),
                JsonValue.Create("both"));
            var entry = new JsonObject
            {
                ["id"] = id,
                ["kind"] = "Enum",
                ["constraint"] = new JsonObject
                {
                    ["kind"] = "Enum",
                    ["allowedValueIds"] = allowedValues,
                },
                ["configured"] = ConfiguredEnum(configured),
                ["effective"] = EffectiveEnum(effective),
            };
            entry["templateKey"] = templateKey;
            entries.Add(entry);
        }

        void AddMetadata(string id, JsonObject configured, JsonObject effective)
        {
            entries.Add(new JsonObject
            {
                ["id"] = id,
                ["kind"] = "Boolean",
                ["constraint"] = Constraint("Unconstrained"),
                ["configured"] = configured,
                ["effective"] = effective,
            });
        }
    }

    public static string CreateAdvancedAudit(string dataRoot, string capturedCatalogPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(capturedCatalogPath);
        using JsonDocument capture = JsonDocument.Parse(File.ReadAllBytes(capturedCatalogPath));
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "AdvancedAudit",
            ["revision"] = 1,
            ["entries"] = new JsonArray(),
        };
        JsonArray entries = document["entries"]!.AsArray();
        int index = 0;
        foreach (JsonElement row in capture.RootElement.GetProperty("rows").EnumerateArray().Where(row => row.GetProperty("match").GetBoolean()))
        {
            string guid = row.GetProperty("native").GetProperty("guid").GetString()
                ?? throw new InvalidDataException("The captured advanced audit catalog has a row without a native GUID.");
            string entryId = $"advanced-audit.{Guid.Parse(guid).ToString("D").ToLowerInvariant()}";
            JsonObject configured = (index % 4) switch
            {
                0 => ConfiguredEnum("success"),
                1 => NotConfigured("Enum"),
                2 => ConfiguredEnum("none"),
                _ => ConfiguredEnum("success-and-failure"),
            };
            JsonObject effective = index == 2
                ? new JsonObject { ["availability"] = "Denied", ["kind"] = "Enum" }
                : EffectiveEnum((index % 4) switch
                {
                    0 => "success",
                    1 => "failure",
                    2 => "success-and-failure",
                    _ => "none",
                });
            entries.Add(new JsonObject
            {
                ["id"] = entryId,
                ["kind"] = "Enum",
                ["constraint"] = new JsonObject
                {
                    ["kind"] = "Enum",
                    ["allowedValueIds"] = new JsonArray(
                        JsonValue.Create("success"),
                        JsonValue.Create("failure"),
                        JsonValue.Create("success-and-failure"),
                        JsonValue.Create("none")),
                },
                ["configured"] = configured,
                ["effective"] = effective,
            });
            index++;
        }

        if (index != 60)
        {
            throw new InvalidDataException($"The captured advanced audit catalog contained {index} matched rows instead of 60.");
        }

        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static string CreateGlobalObjectAccessAudit(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "GlobalObjectAccessAudit",
            ["revision"] = 1,
            ["entries"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "global-object-access-audit.file",
                    ["kind"] = "String",
                    ["constraint"] = new JsonObject { ["kind"] = "String", ["minimumLength"] = 0, ["maximumLength"] = 32768 },
                    ["configured"] = ConfiguredText("S:(AU;SA;FA;;;WD)"),
                    ["effective"] = EffectiveText("S:(AU;FA;FA;;;WD)"),
                },
                new JsonObject
                {
                    ["id"] = "global-object-access-audit.registry",
                    ["kind"] = "String",
                    ["constraint"] = new JsonObject { ["kind"] = "String", ["minimumLength"] = 0, ["maximumLength"] = 32768 },
                    ["configured"] = NotConfigured("String"),
                    ["effective"] = new JsonObject { ["availability"] = "Denied", ["kind"] = "String" },
                },
            },
        };

        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static string CreateSecurityOptionsBoolean(string dataRoot, string entryId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "SecurityOptions",
            ["revision"] = 1,
            ["entries"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = entryId,
                    ["kind"] = "Boolean",
                    ["constraint"] = Constraint("Unconstrained"),
                    ["configured"] = ConfiguredBoolean(true),
                    ["effective"] = EffectiveBoolean(true),
                },
            },
        };
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    /// <summary>Writes one Boolean row with no local override. Its effective value is known only when requested.</summary>
    public static string CreateSecurityOptionsBooleanWithoutOverride(string dataRoot, string entryId, bool effectiveKnown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "SecurityOptions",
            ["revision"] = 1,
            ["entries"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = entryId,
                    ["kind"] = "Boolean",
                    ["constraint"] = Constraint("Unconstrained"),
                    ["configured"] = new JsonObject
                    {
                        ["status"] = "NotConfigured",
                        ["kind"] = "Boolean",
                    },
                    ["effective"] = effectiveKnown
                        ? new JsonObject { ["availability"] = "Available", ["kind"] = "Boolean", ["boolean"] = true }
                        : new JsonObject { ["availability"] = "Unknown", ["kind"] = "Boolean" },
                },
            },
        };
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static string CreateFirewall(
        string dataRoot,
        bool includeDirectionalRules = false,
        bool includeUnclassifiedRule = false,
        bool includeEditableRuleDetails = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "Firewall",
            ["revision"] = 1,
            ["entries"] = new JsonArray(),
        };
        JsonArray entries = document["entries"]!.AsArray();

        AddProfile("domain", "enabled", "Boolean", Constraint("Unconstrained"), ConfiguredBoolean(false), EffectiveBoolean(true));
        AddProfile("domain", "default-inbound-action", "Enum", EnumConstraint(), NotConfigured("Enum"), EffectiveEnum("block"));
        AddProfile("domain", "default-outbound-action", "Enum", EnumConstraint(), ConfiguredEnum("allow"), EffectiveEnum("allow"));
        AddProfile("private", "enabled", "Boolean", Constraint("Unconstrained"), NotConfigured("Boolean"), EffectiveBoolean(true));
        AddProfile("private", "default-inbound-action", "Enum", EnumConstraint(), NotConfigured("Enum"), EffectiveEnum("block"));
        AddProfile("private", "default-outbound-action", "Enum", EnumConstraint(), NotConfigured("Enum"), EffectiveEnum("allow"));
        AddProfile("public", "enabled", "Boolean", Constraint("Unconstrained"), NotConfigured("Boolean"), EffectiveBoolean(true));
        AddProfile("public", "default-inbound-action", "Enum", EnumConstraint(), NotConfigured("Enum"), EffectiveEnum("block"));
        AddProfile("public", "default-outbound-action", "Enum", EnumConstraint(), NotConfigured("Enum"), EffectiveEnum("allow"));

        int ruleCount = (includeDirectionalRules ? 2 : 0) + (includeUnclassifiedRule ? 1 : 0);
        AddEntry(
            "firewall.rules.enumeration",
            "Integer",
            Constraint("Unconstrained"),
            ConfiguredInteger(ruleCount),
            EffectiveUnknown("Integer"));
        if (includeDirectionalRules)
        {
            const string inboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E inbound sample";
            const string outboundId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E outbound sample";
            AddFirewallRule(inboundId, "E2E inbound sample", "inbound");
            AddFirewallRule(outboundId, "E2E outbound sample", "outbound");
            if (includeEditableRuleDetails)
            {
                AddFirewallRuleDetails(
                    inboundId,
                    "allow",
                    "TCP",
                    ["443", "8443"],
                    ["Any"],
                    ["10.20.0.0/255.255.0.0"],
                    ["192.0.2.7"],
                    @"C:\E2E\InboundSample.exe",
                    "E2EInboundService",
                    ["domain", "private"],
                    ["Ethernet"],
                    ["wired"]);
                AddFirewallRuleDetails(
                    outboundId,
                    "block",
                    "UDP",
                    ["53"],
                    ["Any"],
                    ["Any"],
                    ["198.51.100.0/255.255.255.0"],
                    "Any",
                    "Any",
                    ["public"],
                    ["Wi-Fi"],
                    ["wireless"]);
            }
        }

        if (includeUnclassifiedRule)
        {
            AddFirewallRule(
                "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|E2E direction unavailable",
                "E2E direction unavailable",
                direction: null);
        }

        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;

        void AddProfile(
            string profile,
            string field,
            string kind,
            JsonObject constraint,
            JsonObject configured,
            JsonObject effective) => AddEntry(
                $"firewall.profile.{profile}.{field}", kind, constraint, configured, effective);

        void AddEntry(string id, string kind, JsonObject constraint, JsonObject configured, JsonObject effective)
        {
            entries.Add(new JsonObject
            {
                ["id"] = id,
                ["kind"] = kind,
                ["constraint"] = constraint,
                ["configured"] = configured,
                ["effective"] = effective,
            });
        }

        void AddFirewallRule(string nativeId, string name, string? direction)
        {
            string encoded = "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(nativeId))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            string prefix = "firewall.rule." + encoded;
            AddEntry(
                prefix + ".identity",
                "RuleReference",
                Constraint("Unknown"),
                ConfiguredRule(nativeId),
                EffectiveUnknown("RuleReference"));
            AddEntry(
                prefix + ".display-name",
                "String",
                Constraint("String"),
                ConfiguredText(name),
                EffectiveUnknown("String"));
            AddEntry(
                prefix + ".description",
                "String",
                Constraint("String"),
                ConfiguredText("E2E fixture rule"),
                EffectiveUnknown("String"));
            AddEntry(
                prefix + ".direction",
                "Enum",
                EnumConstraint(["inbound", "outbound"]),
                direction is null ? UnknownConfigured("Enum") : ConfiguredEnum(direction),
                EffectiveUnknown("Enum"));
        }

        void AddFirewallRuleDetails(
            string nativeId,
            string action,
            string protocol,
            string[] localPorts,
            string[] remotePorts,
            string[] localAddresses,
            string[] remoteAddresses,
            string program,
            string service,
            string[] profiles,
            string[] interfaces,
            string[] interfaceTypes)
        {
            string encoded = "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(nativeId))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            string prefix = "firewall.rule." + encoded;
            AddEntry(prefix + ".action", "Enum", EnumConstraint(), ConfiguredEnum(action), EffectiveUnknown("Enum"));
            AddEntry(prefix + ".enabled", "Boolean", Constraint("Unconstrained"), ConfiguredBoolean(true), EffectiveUnknown("Boolean"));
            AddEntry(prefix + ".protocol", "String", Constraint("String"), ConfiguredText(protocol), EffectiveUnknown("String"));
            AddEntry(prefix + ".local-ports", "StringList", StringListConstraint(), ConfiguredStringList(localPorts), EffectiveUnknown("StringList"));
            AddEntry(prefix + ".remote-ports", "StringList", StringListConstraint(), ConfiguredStringList(remotePorts), EffectiveUnknown("StringList"));
            AddEntry(prefix + ".local-addresses", "StringList", StringListConstraint(), ConfiguredStringList(localAddresses), EffectiveUnknown("StringList"));
            AddEntry(prefix + ".remote-addresses", "StringList", StringListConstraint(), ConfiguredStringList(remoteAddresses), EffectiveUnknown("StringList"));
            AddEntry(prefix + ".program", "String", Constraint("String"), ConfiguredText(program), EffectiveUnknown("String"));
            AddEntry(prefix + ".service", "String", Constraint("String"), ConfiguredText(service), EffectiveUnknown("String"));
            AddEntry(prefix + ".profiles", "StringList", StringListConstraint(), ConfiguredStringList(profiles), EffectiveUnknown("StringList"));
            AddEntry(prefix + ".interfaces", "StringList", StringListConstraint(), ConfiguredStringList(interfaces), EffectiveUnknown("StringList"));
            AddEntry(prefix + ".interface-types", "Integer", Constraint("Integer"), ConfiguredInteger(interfaceTypes.Length == 0 ? 0 : InterfaceTypeMask(interfaceTypes)), EffectiveUnknown("Integer"));
            AddEntry(prefix + ".authentication", "Enum", EnumConstraint(["not-required", "required", "no-encap"]), ConfiguredEnum("no-encap"), EffectiveUnknown("Enum"));
            AddEntry(prefix + ".encryption", "Enum", EnumConstraint(["not-required", "required", "dynamic"]), ConfiguredEnum("required"), EffectiveUnknown("Enum"));
            AddEntry(prefix + ".local-users", "String", Constraint("String"), ConfiguredText("E2E Local User"), EffectiveUnknown("String"));
            AddEntry(prefix + ".remote-users", "String", Constraint("String"), ConfiguredText("E2E Remote User"), EffectiveUnknown("String"));
            AddEntry(prefix + ".remote-machines", "String", Constraint("String"), ConfiguredText("E2E Remote Machine"), EffectiveUnknown("String"));
            AddEntry(prefix + ".override-block-rules", "Boolean", Constraint("Unconstrained"), ConfiguredBoolean(false), EffectiveUnknown("Boolean"));
        }

        int InterfaceTypeMask(IEnumerable<string> interfaceTypes)
        {
            int mask = 0;
            foreach (string interfaceType in interfaceTypes)
            {
                mask |= interfaceType switch
                {
                    "wired" => 1,
                    "wireless" => 2,
                    "remote-access" => 4,
                    _ => 0,
                };
            }

            return mask;
        }
    }

    public static string CreateConnectionSecurity(
        string dataRoot,
        bool includeActiveMatch = false,
        bool includeUnrelatedSibling = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "ConnectionSecurity",
            ["revision"] = 1,
            ["entries"] = new JsonArray(),
        };
        JsonArray entries = document["entries"]!.AsArray();
        entries.Add(new JsonObject
        {
            ["id"] = "connection-security.rules.enumeration",
            ["kind"] = "Integer",
            ["constraint"] = Constraint("Unconstrained"),
            ["configured"] = ConfiguredInteger(includeUnrelatedSibling ? 2 : 1),
            ["effective"] = EffectiveUnknown("Integer"),
        });
        entries.Add(new JsonObject
        {
            ["id"] = "connection-security.active-rules.enumeration",
            ["kind"] = "Integer",
            ["constraint"] = Constraint("Unconstrained"),
            ["configured"] = NotApplicable("Integer"),
            ["effective"] = includeActiveMatch ? EffectiveInteger(1) : EffectiveUnknown("Integer"),
        });

        const string nativeId = "key:localhost|MSFT_NetIPsecRule|MSFT_NetIPsecRule|E2E connection sample";
        string encoded = "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(nativeId))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        string prefix = "connection-security.rule." + encoded;
        entries.Add(new JsonObject
        {
            ["id"] = prefix + ".identity",
            ["kind"] = "RuleReference",
            ["constraint"] = Constraint("Unknown"),
            ["configured"] = ConfiguredRule(nativeId),
            ["effective"] = EffectiveUnknown("RuleReference"),
        });
        entries.Add(new JsonObject
        {
            ["id"] = prefix + ".display-name",
            ["kind"] = "String",
            ["constraint"] = Constraint("Unknown"),
            ["configured"] = ConfiguredText("E2E connection sample"),
            ["effective"] = EffectiveUnknown("String"),
        });
        entries.Add(new JsonObject
        {
            ["id"] = prefix + ".inbound-security",
            ["kind"] = "Enum",
            ["constraint"] = Constraint("Unknown"),
            ["configured"] = ConfiguredEnum("request"),
            ["effective"] = includeActiveMatch ? EffectiveEnum("require") : EffectiveUnknown("Enum"),
        });
        entries.Add(new JsonObject
        {
            ["id"] = prefix + ".outbound-security",
            ["kind"] = "Enum",
            ["constraint"] = Constraint("Unknown"),
            ["configured"] = ConfiguredEnum("require"),
            ["effective"] = includeActiveMatch ? EffectiveEnum("request") : EffectiveUnknown("Enum"),
        });
        AddConnectionDetail(prefix, "description", "String", ConfiguredText("E2E connection detail"));
        AddConnectionDetail(prefix, "mode", "Enum", ConfiguredEnum("tunnel"));
        AddConnectionDetail(prefix, "profiles", "StringList", ConfiguredStringList(["domain", "private"]));
        AddConnectionDetail(prefix, "tunnel-type", "Integer", ConfiguredInteger(1));
        AddConnectionDetail(prefix, "require-authorization", "Boolean", ConfiguredBoolean(true));
        AddConnectionDetail(prefix, "bypass-tunnel-if-encrypted", "Boolean", ConfiguredBoolean(false));
        AddConnectionDetail(prefix, "local-tunnel-endpoints", "StringList", ConfiguredStringList(["192.0.2.10"]));
        AddConnectionDetail(prefix, "remote-tunnel-endpoints", "StringList", ConfiguredStringList(["198.51.100.10"]));
        AddConnectionDetail(prefix, "main-mode-crypto-set", "String", ConfiguredText("E2E Main Mode"));
        AddConnectionDetail(prefix, "phase1-auth-set", "String", ConfiguredText("E2E Phase1 Auth"));
        AddConnectionDetail(prefix, "phase2-auth-set", "String", ConfiguredText("E2E Phase2 Auth"));
        AddConnectionDetail(prefix, "rule-group", "String", ConfiguredText("E2E Group"));

        if (includeUnrelatedSibling)
        {
            const string siblingNativeId = "key:localhost|MSFT_NetIPsecRule|MSFT_NetIPsecRule|E2E unchanged sibling";
            string siblingEncoded = "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(siblingNativeId))
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            string siblingPrefix = "connection-security.rule." + siblingEncoded;
            entries.Add(new JsonObject
            {
                ["id"] = siblingPrefix + ".identity",
                ["kind"] = "RuleReference",
                ["constraint"] = Constraint("Unknown"),
                ["configured"] = ConfiguredRule(siblingNativeId),
                ["effective"] = EffectiveUnknown("RuleReference"),
            });
            entries.Add(new JsonObject
            {
                ["id"] = siblingPrefix + ".display-name",
                ["kind"] = "String",
                ["constraint"] = Constraint("Unknown"),
                ["configured"] = ConfiguredText("E2E unchanged sibling"),
                ["effective"] = EffectiveUnknown("String"),
            });
            entries.Add(new JsonObject
            {
                ["id"] = siblingPrefix + ".inbound-security",
                ["kind"] = "Enum",
                ["constraint"] = Constraint("Unknown"),
                ["configured"] = ConfiguredEnum("require"),
                ["effective"] = EffectiveUnknown("Enum"),
            });
            entries.Add(new JsonObject
            {
                ["id"] = siblingPrefix + ".outbound-security",
                ["kind"] = "Enum",
                ["constraint"] = Constraint("Unknown"),
                ["configured"] = ConfiguredEnum("request"),
                ["effective"] = EffectiveUnknown("Enum"),
            });
            AddConnectionDetail(siblingPrefix, "description", "String", ConfiguredText("Sibling description stays untouched"));
            AddConnectionDetail(siblingPrefix, "mode", "Enum", ConfiguredEnum("transport"));
            AddConnectionDetail(siblingPrefix, "profiles", "StringList", ConfiguredStringList(["private"]));
            AddConnectionDetail(siblingPrefix, "local-tunnel-endpoints", "StringList", ConfiguredStringList(["203.0.113.10"]));
            AddConnectionDetail(siblingPrefix, "remote-tunnel-endpoints", "StringList", ConfiguredStringList(["203.0.113.20"]));
            AddConnectionDetail(siblingPrefix, "rule-group", "String", ConfiguredText("E2E sibling group"));
        }

        void AddConnectionDetail(string rulePrefix, string field, string kind, JsonObject configured) => entries.Add(new JsonObject
        {
            ["id"] = rulePrefix + "." + field,
            ["kind"] = kind,
            ["constraint"] = field == "description"
                ? StringConstraint(0, 32768)
                : Constraint("Unknown"),
            ["configured"] = configured,
            ["effective"] = EffectiveUnknown(kind),
        });

        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static string CreateEmptyConnectionSecurity(string dataRoot, bool activeStoreDenied)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        Directory.CreateDirectory(dataRoot);
        string path = Path.Combine(dataRoot, FixtureFileName);
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["family"] = "ConnectionSecurity",
            ["revision"] = 1,
            ["entries"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "connection-security.rules.enumeration",
                    ["kind"] = "Integer",
                    ["constraint"] = Constraint("Unconstrained"),
                    ["configured"] = ConfiguredInteger(0),
                    ["effective"] = EffectiveUnknown("Integer"),
                },
                new JsonObject
                {
                    ["id"] = "connection-security.active-rules.enumeration",
                    ["kind"] = "Integer",
                    ["constraint"] = Constraint("Unconstrained"),
                    ["configured"] = NotApplicable("Integer"),
                    ["effective"] = activeStoreDenied ? EffectiveDenied("Integer") : EffectiveInteger(0),
                },
            },
        };

        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    public static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public static long Revision(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("revision").GetInt64();
    }

    public static long Integer(string path, string entryId, string state, string field)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        return entry.GetProperty(state).GetProperty(field).GetInt64();
    }

    public static bool Boolean(string path, string entryId, string state, string field)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        return entry.GetProperty(state).GetProperty(field).GetBoolean();
    }

    public static bool IsIndefinite(string path, string entryId, string state, string field)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        return entry.GetProperty(state).GetProperty(field).GetBoolean();
    }

    public static string ValueStatus(string path, string entryId, string state, string field)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        return entry.GetProperty(state).GetProperty(field).GetString() ?? string.Empty;
    }

    public static string EnumValue(string path, string entryId, string state)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        JsonElement value = entry.GetProperty(state);
        return value.TryGetProperty("enumValue", out JsonElement enumValue)
            ? enumValue.GetString() ?? string.Empty
            : string.Empty;
    }

    public static string StringValue(string path, string entryId, string state)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        JsonElement value = entry.GetProperty(state);
        return value.TryGetProperty("text", out JsonElement text)
            ? text.GetString() ?? string.Empty
            : string.Empty;
    }

    public static string[] StringListValue(string path, string entryId, string state)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        JsonElement value = entry.GetProperty(state);
        return value.TryGetProperty("strings", out JsonElement strings)
            ? strings.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray()
            : [];
    }

    public static string FirewallRuleEntryId(string nativeId, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nativeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        string encoded = "b64-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(nativeId))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return $"firewall.rule.{encoded}.{field}";
    }

    public static string FindFirewallRuleNativeId(string path, string displayName)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        foreach (JsonElement entry in document.RootElement.GetProperty("entries").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString() ?? string.Empty;
            if (!id.StartsWith("firewall.rule.", StringComparison.Ordinal) ||
                !id.EndsWith(".display-name", StringComparison.Ordinal) ||
                !string.Equals(entry.GetProperty("configured").GetProperty("text").GetString(), displayName, StringComparison.Ordinal))
            {
                continue;
            }

            string identityId = id[..^".display-name".Length] + ".identity";
            JsonElement identity = FindEntry(document.RootElement, identityId);
            return identity.GetProperty("configured").GetProperty("ruleId").GetString()
                ?? throw new InvalidDataException("The Firewall rule identity value is missing.");
        }

        throw new InvalidDataException($"The Firewall fixture has no rule named '{displayName}'.");
    }

    public static string ConfiguredDescriptor(string path, string entryId)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        JsonElement configured = entry.GetProperty("configured");
        return configured.GetProperty("status").GetString() + ":" +
            (configured.TryGetProperty("enumValue", out JsonElement value) ? value.GetString() : string.Empty);
    }

    public static string EffectiveDescriptor(string path, string entryId)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement entry = FindEntry(document.RootElement, entryId);
        JsonElement effective = entry.GetProperty("effective");
        return effective.GetProperty("availability").GetString() + ":" +
            (effective.TryGetProperty("enumValue", out JsonElement value) ? value.GetString() : string.Empty);
    }

    public static int OperationCount(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.TryGetProperty("operations", out JsonElement operations)
            ? operations.GetArrayLength()
            : 0;
    }

    public static bool HasEntry(string path, string entryId)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("entries").EnumerateArray()
            .Any(entry => string.Equals(entry.GetProperty("id").GetString(), entryId, StringComparison.Ordinal));
    }

    public static string OperationStatus(string path, int index)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("operations")[index].GetProperty("status").GetString() ?? string.Empty;
    }

    public static string[] OperationEntryIds(string path, int index)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        return document.RootElement.GetProperty("operations")[index]
            .GetProperty("entryIds")
            .EnumerateArray()
            .Select(value => value.GetString() ?? string.Empty)
            .ToArray();
    }

    public static bool OperationJournalHasValueFields(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        if (!document.RootElement.TryGetProperty("operations", out JsonElement operations))
        {
            return false;
        }

        return operations.EnumerateArray().Any(operation => operation.EnumerateObject().Any(property =>
            property.Name.Contains("value", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(property.Name, "configured", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(property.Name, "effective", StringComparison.OrdinalIgnoreCase)));
    }

    private static JsonObject Constraint(string kind) => new() { ["kind"] = kind };

    private static JsonObject StringConstraint(int minimumLength, int maximumLength) => new()
    {
        ["kind"] = "String",
        ["minimumLength"] = minimumLength,
        ["maximumLength"] = maximumLength,
    };

    private static JsonObject EnumConstraint(params string[] allowedValueIds) => new()
    {
        ["kind"] = "Enum",
        ["allowedValueIds"] = new JsonArray((allowedValueIds.Length == 0 ? ["allow", "block", "allow-bypass"] : allowedValueIds)
            .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
    };

    private static JsonObject StringListConstraint() => new()
    {
        ["kind"] = "StringList",
        ["minimumCount"] = 0,
        ["maximumCount"] = 256,
    };

    private static JsonObject ConfiguredBoolean(bool value) => Configured("Boolean", new JsonObject { ["boolean"] = value });
    private static JsonObject EffectiveBoolean(bool value) => Effective("Boolean", new JsonObject { ["boolean"] = value });
    private static JsonObject ConfiguredEnum(string value) => Configured("Enum", new JsonObject { ["enumValue"] = value });
    private static JsonObject EffectiveEnum(string value) => Effective("Enum", new JsonObject { ["enumValue"] = value });
    private static JsonObject ConfiguredInteger(long value) => Configured("Integer", new JsonObject { ["integer"] = value });
    private static JsonObject EffectiveInteger(long value) => Effective("Integer", new JsonObject { ["integer"] = value });
    private static JsonObject ConfiguredText(string value) => Configured("String", new JsonObject { ["text"] = value });
    private static JsonObject EffectiveText(string value) => Effective("String", new JsonObject { ["text"] = value });
    private static JsonObject ConfiguredStringList(string[] values) => Configured("StringList", new JsonObject { ["strings"] = new JsonArray(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) });
    private static JsonObject ConfiguredRule(string value) => Configured("RuleReference", new JsonObject { ["ruleId"] = value });
    private static JsonObject UnknownConfigured(string kind) => new() { ["status"] = "Unknown", ["kind"] = kind };
    private static JsonObject NotConfigured(string kind) => new() { ["status"] = "NotConfigured", ["kind"] = kind };
    private static JsonObject NotApplicable(string kind) => new() { ["status"] = "NotApplicable", ["kind"] = kind };
    private static JsonObject EffectiveUnknown(string kind) => new() { ["availability"] = "Unknown", ["kind"] = kind };
    private static JsonObject EffectiveDenied(string kind) => new() { ["availability"] = "Denied", ["kind"] = kind };

    private static JsonObject Configured(string kind, JsonObject value)
    {
        value["status"] = "Configured";
        value["kind"] = kind;
        return value;
    }

    private static JsonObject Effective(string kind, JsonObject value)
    {
        value["availability"] = "Available";
        value["kind"] = kind;
        return value;
    }

    /// <summary>Simulates an external policy update while a dialog still holds an older revision.</summary>
    public static void AdvanceMinimumLengthRevision(string path, long newValue)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        document["revision"] = Revision(path) + 1;
        JsonArray entries = document["entries"]?.AsArray()
            ?? throw new InvalidDataException("The E2E security policy fixture has no entries array.");
        JsonObject entry = entries
            .Select(node => node?.AsObject())
            .FirstOrDefault(node => string.Equals(node?["id"]?.GetValue<string>(), "password.minimum-length", StringComparison.Ordinal))
            ?? throw new InvalidDataException("The E2E fixture has no minimum password length entry.");
        entry["configured"]!["integer"] = newValue;
        entry["effective"]!["integer"] = newValue;
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Changes the configured number of one row by one unit (one day for a length of time).</summary>
    public static void MakeConfiguredDifferFromEffective(string path, string entryId)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        JsonObject entry = document["entries"]!.AsArray().Select(node => node!.AsObject())
            .First(node => string.Equals(node["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal));
        string field = entry["kind"]!.GetValue<string>() == "Duration" ? "durationSeconds" : "integer";
        long effective = entry["effective"]![field]!.GetValue<long>();
        entry["configured"]![field] = effective + (field == "integer" ? 1 : 24 * 60 * 60);
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Makes the value in force of one row "access denied", as Windows answers without administrator rights.</summary>
    public static void DenyEffective(string path, string entryId)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        JsonObject entry = document["entries"]!.AsArray().Select(node => node!.AsObject())
            .First(node => string.Equals(node["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal));
        entry["effective"] = EffectiveDenied(entry["kind"]!.GetValue<string>());
        entry["readStatus"] = "Denied";
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// Changes the text in force of one row from outside of the app. The local policy and its revision stay as they are.
    /// </summary>
    public static void ChangeEffectiveText(string path, string entryId, string value)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        JsonObject entry = document["entries"]!.AsArray().Select(node => node!.AsObject())
            .First(node => string.Equals(node["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal));
        entry["effective"] = EffectiveText(value);
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void AdvanceBasicAuditRevision(string path, string entryId, string configuredValue)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        document["revision"] = Revision(path) + 1;
        JsonArray entries = document["entries"]?.AsArray()
            ?? throw new InvalidDataException("The E2E security policy fixture has no entries array.");
        JsonObject entry = entries
            .Select(node => node?.AsObject())
            .FirstOrDefault(node => string.Equals(node?["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal))
            ?? throw new InvalidDataException("The E2E fixture has no requested Basic Audit entry.");
        entry["configured"] = ConfiguredEnum(configuredValue);
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void AdvanceAuditRevision(string path, string entryId, string configuredValue)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        document["revision"] = Revision(path) + 1;
        JsonArray entries = document["entries"]?.AsArray()
            ?? throw new InvalidDataException("The E2E security policy fixture has no entries array.");
        JsonObject entry = entries
            .Select(node => node?.AsObject())
            .FirstOrDefault(node => string.Equals(node?["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal))
            ?? throw new InvalidDataException("The E2E fixture has no requested audit policy entry.");
        entry["configured"] = ConfiguredEnum(configuredValue);
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void AdvanceFirewallRuleRevision(string path, string nativeId, string action) =>
        AdvanceFirewallRule(path, nativeId, "action", ConfiguredEnum(action));

    /// <summary>Changes a list of a rule from outside of the app, for example its addresses.</summary>
    public static void AdvanceFirewallRuleList(string path, string nativeId, string field, string[] values) =>
        AdvanceFirewallRule(path, nativeId, field, ConfiguredStringList(values));

    /// <summary>Changes a text of a rule from outside of the app, for example its description.</summary>
    public static void AdvanceFirewallRuleText(string path, string nativeId, string field, string value) =>
        AdvanceFirewallRule(path, nativeId, field, ConfiguredText(value));

    private static void AdvanceFirewallRule(string path, string nativeId, string field, JsonObject configured)
    {
        JsonObject document = JsonNode.Parse(File.ReadAllBytes(path))?.AsObject()
            ?? throw new InvalidDataException("The E2E security policy fixture is not a JSON object.");
        document["revision"] = Revision(path) + 1;
        JsonArray entries = document["entries"]?.AsArray()
            ?? throw new InvalidDataException("The E2E security policy fixture has no entries array.");
        string entryId = FirewallRuleEntryId(nativeId, field);
        JsonObject entry = entries
            .Select(node => node?.AsObject())
            .FirstOrDefault(node => string.Equals(node?["id"]?.GetValue<string>(), entryId, StringComparison.Ordinal))
            ?? throw new InvalidDataException("The E2E fixture has no requested Firewall rule entry.");
        entry["configured"] = configured;
        WriteAtomically(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static JsonElement FindEntry(JsonElement root, string entryId) => root
        .GetProperty("entries")
        .EnumerateArray()
        .First(entry => string.Equals(entry.GetProperty("id").GetString(), entryId, StringComparison.Ordinal));

    private static void WriteAtomically(string path, string text)
    {
        string temporaryPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
