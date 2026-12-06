#if BWC_E2E
using System.Collections.Immutable;
using System.Text.Json;
using Bwc.Core;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;

namespace Bwc.Secpol;

/// <summary>Constructs SRP with a run-root-confined GPO and an independent, immutable SAFER read fixture.</summary>
internal static class E2ESecpolSoftwareRestrictionFixtureProvider
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_SOFTWARE_RESTRICTION_SANDBOX_ROOT";
    internal const string EffectiveEnvironmentVariable = "BWC_E2E_SECPOL_SOFTWARE_RESTRICTION_EFFECTIVE_PATH";
    private const int MaximumFixtureBytes = 256 * 1024;

    internal static ISecurityPolicyProvider? CreateIfRequested()
    {
        string? sandboxRoot = Environment.GetEnvironmentVariable(SandboxEnvironmentVariable);
        string? effectivePath = Environment.GetEnvironmentVariable(EffectiveEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(sandboxRoot) && string.IsNullOrWhiteSpace(effectivePath)) return null;
        string runRoot = Path.GetFullPath(AppPaths.BaseDirectory);
        if (string.IsNullOrWhiteSpace(sandboxRoot) || string.IsNullOrWhiteSpace(effectivePath))
        {
            throw FixtureError("ValidatePaths", "FixturePairRequired");
        }

        string gpoRoot = ValidateContainedPath(sandboxRoot, runRoot, requireDirectory: true);
        string fixturePath = ValidateContainedPath(effectivePath, runRoot, requireDirectory: false);
        if (!string.Equals(Path.GetDirectoryName(gpoRoot), runRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(fixturePath), runRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw FixtureError("ValidatePaths", "FixturePathsMustShareRunRoot");
        }

        var sandbox = new SandboxGpoStorePolicy(gpoRoot, runRoot, Path.Combine(runRoot, "secpol-srp-backup"));
        return new SoftwareRestrictionPolicyProvider(sandbox, effectiveReader: new EffectiveReader(fixturePath));
    }

    private static string ValidateContainedPath(string configuredPath, string runRoot, bool requireDirectory)
    {
        if (!Path.IsPathFullyQualified(configuredPath)) throw FixtureError("ValidatePaths", "AbsolutePathRequired");
        string full = Path.GetFullPath(configuredPath);
        string prefix = Path.TrimEndingDirectorySeparator(runRoot) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw FixtureError("ValidatePaths", "PathOutsideRunRoot");
        if (requireDirectory ? !Directory.Exists(full) : !File.Exists(full)) throw FixtureError("ValidatePaths", "FixturePathMissing");

        string? current = requireDirectory ? full : Path.GetDirectoryName(full);
        while (current is not null && current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw FixtureError("ValidatePaths", "ReparsePointRefused");
            if (string.Equals(Path.GetDirectoryName(current), runRoot, StringComparison.OrdinalIgnoreCase)) break;
            current = Path.GetDirectoryName(current);
        }

        if (!requireDirectory && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) throw FixtureError("ValidatePaths", "ReparsePointRefused");
        return full;
    }

    private static SecurityPolicyException FixtureError(string operation, string code) =>
        new(SecurityPolicyFamily.SoftwareRestriction, operation, null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            $"The isolated SRP fixture was refused ({code}).");

    private sealed class EffectiveReader : ISoftwareRestrictionEffectiveReaderForE2E
    {
        private readonly SoftwareRestrictionPolicyNativeSnapshot _snapshot;

        public EffectiveReader(string path) => _snapshot = ReadSnapshot(path);

        public SoftwareRestrictionPolicyNativeSnapshot Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return _snapshot;
        }

        private static SoftwareRestrictionPolicyNativeSnapshot ReadSnapshot(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length is 0 or > MaximumFixtureBytes) throw FixtureError("ReadEffectiveFixture", "FixtureSizeInvalid");
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("levels", out JsonElement levelsElement) || levelsElement.ValueKind != JsonValueKind.Array)
            {
                throw FixtureError("ReadEffectiveFixture", "LevelsMissing");
            }

            var levels = ImmutableArray.CreateBuilder<uint>();
            foreach (JsonElement item in levelsElement.EnumerateArray())
            {
                if (!item.TryGetUInt32(out uint level)) throw FixtureError("ReadEffectiveFixture", "LevelInvalid");
                levels.Add(level);
            }

            return new SoftwareRestrictionPolicyNativeSnapshot(
                levels.ToImmutable(),
                RequiredBoolean(root, "transparentEnforcement"),
                RequiredUInt32(root, "defaultLevel"),
                RequiredBoolean(root, "evaluateUserScope"),
                RequiredUInt32(root, "scopeFlags"),
                RequiredUInt32(root, "defaultLevelFlags"),
                RequiredBoolean(root, "authenticodeEnabled"),
                ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure>.Empty.WithComparers(StringComparer.Ordinal));
        }

        private static bool RequiredBoolean(JsonElement root, string name) =>
            root.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : throw FixtureError("ReadEffectiveFixture", "BooleanInvalid");

        private static uint RequiredUInt32(JsonElement root, string name) =>
            root.TryGetProperty(name, out JsonElement value) && value.TryGetUInt32(out uint number)
                ? number
                : throw FixtureError("ReadEffectiveFixture", "IntegerInvalid");
    }
}
#endif
