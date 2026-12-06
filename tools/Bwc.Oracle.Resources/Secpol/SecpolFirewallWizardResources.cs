using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Bwc.Oracle.Resources.Managed;
using Bwc.Oracle.Resources.Model;
using Bwc.Oracle.Resources.Msc;

namespace Bwc.Oracle.Resources.Secpol;

/// Captures static Windows Firewall connection-security wizard strings without loading the snap-in assembly.
internal static class SecpolFirewallWizardResources
{
    private const string SnapinClsid = "FX:{b05566ac-fe9c-4368-be02-7a4cbb7cbe11}";
    private const string SnapinName = "Windows Defender Firewall with Advanced Security";
    private const string ModuleFileName = "AuthFWSnapin.dll";
    private const string SatelliteFileName = "AuthFWSnapIn.Resources.dll";
    private const string ResourcePrefix = "Microsoft.WindowsFirewall.SnapIn.CCSWizard.";
    private const string WelcomePageResource = ResourcePrefix + "WelcomePage.en.resources";
    private const int MaxSourceBytes = 128 * 1024 * 1024;
    private const int MaxWizardStreams = 64;
    private const int MaxTextEntries = 512;

    private static readonly string[] RequiredWelcomeChoices =
    [
        "radioIsolation.Text",
        "radioAuthException.Text",
        "radioServerToServer.Text",
        "radioTunnel.Text",
        "radioCustom.Text",
    ];

    public static JsonObject Collect(string systemDirectory)
    {
        string modulePath = Path.Combine(systemDirectory, ModuleFileName);
        string satellitePath = Path.Combine(systemDirectory, "en", SatelliteFileName);
        SourceEvidence module = ReadSource("snapinModule", ModuleFileName, modulePath, readResources: false);
        SourceEvidence satellite = ReadSource("englishSatellite", SatelliteFileName, satellitePath, readResources: true);
        JsonObject console = ReadConsole(systemDirectory);

        var streams = new JsonArray();
        var choices = new JsonArray();
        int textEntryCount = 0;
        string resourceAvailability = satellite.Available ? "available" : "unavailable";
        if (satellite.Available)
        {
            if (!string.Equals(satellite.AssemblyCulture, "en", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"{satellite.Path} is under the en directory but its managed assembly culture is '{satellite.AssemblyCulture ?? "(neutral)"}', expected 'en'");
            }

            List<ManagedResourceFile> wizardResources = satellite.Forms!.ResourceFiles
                .Where(file => file.Name.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                    && file.Name.EndsWith(".en.resources", StringComparison.Ordinal))
                .OrderBy(file => file.Name, StringComparer.Ordinal)
                .ToList();

            if (wizardResources.Count == 0)
            {
                throw new InvalidDataException($"{satellite.Path} is present but contains no {ResourcePrefix}*.en.resources streams");
            }
            if (wizardResources.Count > MaxWizardStreams)
            {
                throw new InvalidDataException($"{satellite.Path} contains {wizardResources.Count} Windows Firewall wizard streams, above the bounded limit of {MaxWizardStreams}");
            }

            var welcomeValues = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (ManagedResourceFile file in wizardResources)
            {
                if (file.Error is not null)
                {
                    throw new InvalidDataException($"managed resource stream '{file.Name}' could not be parsed: {file.Error}");
                }

                var textEntries = new JsonArray();
                foreach (ManagedResourceEntry entry in file.Entries
                    .Where(entry => entry.Name.EndsWith(".Text", StringComparison.Ordinal))
                    .OrderBy(entry => entry.Name, StringComparer.Ordinal))
                {
                    if (entry.Kind != "string" || entry.Value is not string value || entry.Error is not null)
                    {
                        throw new InvalidDataException(
                            $"Windows Firewall wizard control resource '{file.Name}:{entry.Name}' is not a readable string: {entry.Error ?? entry.Kind}");
                    }

                    textEntryCount++;
                    if (textEntryCount > MaxTextEntries)
                    {
                        throw new InvalidDataException($"Windows Firewall wizard text entries exceeded the bounded limit of {MaxTextEntries}");
                    }

                    textEntries.Add(new JsonObject
                    {
                        ["name"] = entry.Name,
                        ["value"] = value,
                    });

                    if (string.Equals(file.Name, WelcomePageResource, StringComparison.Ordinal)
                        && RequiredWelcomeChoices.Contains(entry.Name, StringComparer.Ordinal))
                    {
                        if (!welcomeValues.TryAdd(entry.Name, value))
                        {
                            throw new InvalidDataException($"duplicate Windows Firewall WelcomePage control key '{entry.Name}'");
                        }
                    }
                }

                streams.Add(new JsonObject
                {
                    ["name"] = file.Name,
                    ["entryCount"] = file.EntryCount,
                    ["textControlCount"] = textEntries.Count,
                    ["textControls"] = textEntries,
                });
            }

            foreach (string choiceName in RequiredWelcomeChoices)
            {
                if (!welcomeValues.TryGetValue(choiceName, out string? value) || string.IsNullOrWhiteSpace(value))
                {
                    throw new InvalidDataException($"required Windows Firewall WelcomePage control '{choiceName}' is missing or empty in {WelcomePageResource}");
                }

                choices.Add(new JsonObject
                {
                    ["resource"] = WelcomePageResource,
                    ["name"] = choiceName,
                    ["value"] = value,
                });
            }
        }

        string overallAvailability = module.Available && satellite.Available
            ? "available"
            : module.Available || satellite.Available ? "partial" : "unavailable";

        return new JsonObject
        {
            ["generator"] = "Bwc.Oracle.Resources",
            ["schemaVersion"] = 1,
            ["tool"] = "secpol-firewall-wizard-static-resources",
            ["availability"] = overallAvailability,
            ["scope"] = "Static Windows Firewall connection-security wizard string resources. This does not establish runtime page order, visibility, enabled state, applicability, or behavior.",
            ["snapin"] = new JsonObject
            {
                ["clsid"] = SnapinClsid,
                ["name"] = SnapinName,
                ["moduleFile"] = ModuleFileName,
                ["console"] = console,
            },
            ["sources"] = new JsonArray(module.ToJson(), satellite.ToJson()),
            ["resourceAvailability"] = resourceAvailability,
            ["resourceCulture"] = satellite.Available ? satellite.AssemblyCulture : null,
            ["resourceStreamCount"] = streams.Count,
            ["textControlCount"] = textEntryCount,
            ["resourceStreams"] = streams,
            ["welcomePageChoices"] = choices,
        };
    }

    private static SourceEvidence ReadSource(string role, string fileName, string path, bool readResources)
    {
        var evidence = new SourceEvidence(role, fileName, path);
        if (!File.Exists(path))
        {
            return evidence;
        }

        using var stableSource = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stableSource.Length > MaxSourceBytes)
        {
            throw new InvalidDataException($"{path} is {stableSource.Length} bytes, above the bounded source limit of {MaxSourceBytes}");
        }

        evidence.Available = true;
        evidence.SizeBytes = stableSource.Length;
        evidence.Sha256 = Convert.ToHexString(SHA256.HashData(stableSource)).ToLowerInvariant();

        if (readResources)
        {
            stableSource.Position = 0;
            evidence.AssemblyCulture = ReadAssemblyCulture(stableSource, path);
            evidence.Forms = new FormsFile();
            ManagedResources.Read(Path.GetFileNameWithoutExtension(fileName), path, evidence.Forms);
        }

        stableSource.Position = 0;
        string hashAfterRead = Convert.ToHexString(SHA256.HashData(stableSource)).ToLowerInvariant();
        if (!string.Equals(evidence.Sha256, hashAfterRead, StringComparison.Ordinal))
        {
            throw new IOException($"{path} changed while its managed resources were being read");
        }

        return evidence;
    }

    private static string? ReadAssemblyCulture(Stream stream, string path)
    {
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (!pe.HasMetadata)
        {
            throw new InvalidDataException($"{path} has no managed metadata");
        }

        MetadataReader metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly)
        {
            throw new InvalidDataException($"{path} has metadata but no assembly definition");
        }

        AssemblyDefinition assembly = metadata.GetAssemblyDefinition();
        return assembly.Culture.IsNil ? null : metadata.GetString(assembly.Culture);
    }

    private static JsonObject ReadConsole(string systemDirectory)
    {
        string[] candidates =
        [
            Path.Combine(systemDirectory, "en-US", "WF.msc"),
            Path.Combine(systemDirectory, "WF.msc"),
        ];
        string? path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
        {
            return new JsonObject
            {
                ["availability"] = "unavailable",
                ["candidatePaths"] = new JsonArray(candidates.Select(candidate => (JsonNode?)JsonValue.Create(candidate)).ToArray()),
            };
        }

        using FileStream stableSource = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stableSource.Length > MaxSourceBytes)
        {
            throw new InvalidDataException($"{path} is {stableSource.Length} bytes, above the bounded console source limit of {MaxSourceBytes}");
        }

        string hash = Convert.ToHexString(SHA256.HashData(stableSource)).ToLowerInvariant();
        JsonObject parsed = ConsoleFileParser.Parse(path);
        stableSource.Position = 0;
        string hashAfterRead = Convert.ToHexString(SHA256.HashData(stableSource)).ToLowerInvariant();
        if (!string.Equals(hash, hashAfterRead, StringComparison.Ordinal))
        {
            throw new IOException($"{path} changed while its snap-in association was being read");
        }

        JsonArray snapins = parsed["snapins"] as JsonArray ?? [];
        JsonObject[] matches = snapins
            .OfType<JsonObject>()
            .Where(snapin => string.Equals((string?)snapin["CLSID"], SnapinClsid, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidDataException($"{path} contains {matches.Length} matching entries for Windows Firewall snap-in {SnapinClsid}; expected exactly one");
        }

        return new JsonObject
        {
            ["availability"] = "available",
            ["path"] = path,
            ["sizeBytes"] = stableSource.Length,
            ["sha256"] = hash,
            ["matchingSnapinClsid"] = SnapinClsid,
            ["matchingSnapinCount"] = matches.Length,
        };
    }

    private sealed class SourceEvidence(string role, string fileName, string path)
    {
        public string Role { get; } = role;
        public string FileName { get; } = fileName;
        public string Path { get; } = path;
        public bool Available { get; set; }
        public long? SizeBytes { get; set; }
        public string? Sha256 { get; set; }
        public string? AssemblyCulture { get; set; }
        public FormsFile? Forms { get; set; }

        public JsonObject ToJson() => new()
        {
            ["role"] = Role,
            ["fileName"] = FileName,
            ["path"] = Path,
            ["available"] = Available,
            ["availability"] = Available ? "available" : "unavailable",
            ["sizeBytes"] = SizeBytes,
            ["sha256"] = Sha256,
            ["assemblyCulture"] = AssemblyCulture,
        };
    }
}
