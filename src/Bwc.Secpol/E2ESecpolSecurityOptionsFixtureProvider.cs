#if BWC_E2E
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Bwc.Core;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SecurityOptions;

namespace Bwc.Secpol;

/// <summary>Constructs the Security Options provider only from an explicit run-scoped template and read fixture.</summary>
internal static class E2ESecpolSecurityOptionsFixtureProvider
{
    internal const string SandboxEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_SANDBOX_ROOT";
    internal const string EffectiveFixtureEnvironmentVariable = "BWC_E2E_SECPOL_SECURITY_OPTIONS_EFFECTIVE_FIXTURE_PATH";
    private const int MaximumFixtureBytes = 512 * 1024;

    internal static ISecurityPolicyProvider? CreateIfRequested()
    {
        string? sandboxRoot = Environment.GetEnvironmentVariable(SandboxEnvironmentVariable);
        string? effectivePath = Environment.GetEnvironmentVariable(EffectiveFixtureEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(sandboxRoot) && string.IsNullOrWhiteSpace(effectivePath))
        {
            return null;
        }

        string runRoot = Path.GetFullPath(AppPaths.BaseDirectory);
        if (string.IsNullOrWhiteSpace(sandboxRoot) || string.IsNullOrWhiteSpace(effectivePath))
        {
            throw FixtureError("Create", "FixturePairRequired");
        }

        string gpoRoot = ValidateContainedPath(sandboxRoot, runRoot, requireFile: false);
        string fixturePath = ValidateContainedPath(effectivePath, runRoot, requireFile: true);
        if (!string.Equals(Path.GetDirectoryName(gpoRoot), runRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(fixturePath), runRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw FixtureError("ValidatePaths", "FixturePathsMustShareRunRoot");
        }

        var sandbox = new SandboxGpoStorePolicy(gpoRoot, runRoot, Path.Combine(runRoot, "gpo-backup"));
        return new SecurityOptionsPolicyProvider(sandbox, effectiveReader: new EffectiveReader(fixturePath));
    }

    private static string ValidateContainedPath(string configuredPath, string runRoot, bool requireFile)
    {
        try
        {
            if (!Path.IsPathFullyQualified(configuredPath))
            {
                throw new ArgumentException("Fixture paths must be absolute.");
            }

            string full = Path.GetFullPath(configuredPath);
            string prefix = Path.TrimEndingDirectorySeparator(runRoot) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Fixture paths must remain below the current E2E data root.");
            }

            string? parent = Path.GetDirectoryName(full);
            if (parent is null || !Directory.Exists(parent))
            {
                throw new DirectoryNotFoundException("The fixture parent directory is missing.");
            }

            if (requireFile ? !File.Exists(full) : !Directory.Exists(full))
            {
                throw new FileNotFoundException("The configured fixture path is missing.");
            }

            for (string? current = requireFile ? parent : full;
                 current is not null && current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                 current = Path.GetDirectoryName(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new UnauthorizedAccessException("Fixture paths cannot cross a reparse point.");
                }

                if (string.Equals(current, runRoot, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            if (requireFile && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("The effective fixture cannot be a reparse point.");
            }

            return full;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw FixtureError("ValidatePaths", "FixturePathRefused", error);
        }
    }

    private static SecurityPolicyException FixtureError(string operation, string code, Exception? inner = null) =>
        new(
            SecurityPolicyFamily.SecurityOptions,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            "The isolated Security Options fixture was refused (" + code + ").",
            inner);

    private sealed class EffectiveReader : ISecurityOptionsEffectiveReaderForE2E
    {
        private readonly string _path;
        private DateTime _readAt;
        private FixtureDocument _document;

        public EffectiveReader(string path)
        {
            _path = path;
            _readAt = File.GetLastWriteTimeUtc(path);
            _document = ReadDocument(path);
        }

        public SecurityOptionsEffectiveObservation Read(SecurityOptionsSetting setting, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A test changes the file to act as another program that changes a value of Windows.
            DateTime changedAt = File.GetLastWriteTimeUtc(_path);
            if (changedAt != _readAt)
            {
                _document = ReadDocument(_path);
                _readAt = changedAt;
            }

            if (_document.Errors.TryGetValue(setting.EntryId, out JsonElement error))
            {
                string operation = ReadString(error, "operation") ?? "ReadEffectiveFixture";
                string code = ReadString(error, "nativeErrorCode") ?? "FixtureNativeErrorUnavailable";
                SecurityPolicyNativeErrorKind kind = Enum.TryParse(
                    ReadString(error, "nativeErrorKind"),
                    ignoreCase: false,
                    out SecurityPolicyNativeErrorKind parsedKind)
                    ? parsedKind
                    : SecurityPolicyNativeErrorKind.Provider;
                SecurityPolicyException exception = new(
                    SecurityPolicyFamily.SecurityOptions,
                    operation,
                    setting.EntryId,
                    new SecurityPolicyNativeErrorCode(kind, code),
                    $"The effective fixture recorded native error {code}.");
                SecurityPolicyEffectiveValue unavailable = string.Equals(ReadString(error, "availability"), "Denied", StringComparison.OrdinalIgnoreCase)
                    ? SecurityPolicyEffectiveValue.Denied
                    : SecurityPolicyEffectiveValue.Unknown;
                return new SecurityOptionsEffectiveObservation(unavailable, exception);
            }

            if (_document.Unavailable.Contains(setting.EntryId))
            {
                return new SecurityOptionsEffectiveObservation(SecurityPolicyEffectiveValue.Unknown);
            }

            return _document.Values.TryGetValue(setting.EntryId, out JsonElement value)
                ? DecodeValue(setting, value)
                : new SecurityOptionsEffectiveObservation(SecurityPolicyEffectiveValue.Unknown);
        }

        private SecurityOptionsEffectiveObservation DecodeValue(SecurityOptionsSetting setting, JsonElement item)
        {
            string kind = ReadString(item, "kind") ?? string.Empty;
            string text = ReadString(item, "value") ?? string.Empty;
            SecurityPolicyValue? value = kind switch
            {
                "Dword" when setting.EditorKind == SecurityOptionsEditorKind.Choice => new SecurityPolicyEnumValue(text),
                "Dword" when setting.EditorKind == SecurityOptionsEditorKind.Boolean && TryUnsigned(text, out ulong boolean) && boolean <= 1 =>
                    new SecurityPolicyBooleanValue(boolean == 1),
                "Dword" when setting.EditorKind is SecurityOptionsEditorKind.Integer or SecurityOptionsEditorKind.Flags &&
                    TryUnsigned(text, out ulong integer) && integer <= long.MaxValue => new SecurityPolicyIntegerValue((long)integer),
                "Integer" when setting.EditorKind == SecurityOptionsEditorKind.Boolean && TryUnsigned(text, out ulong integerBoolean) && integerBoolean <= 1 =>
                    new SecurityPolicyBooleanValue(integerBoolean == 1),
                "Integer" when setting.EditorKind == SecurityOptionsEditorKind.String && text.Length > 0 => new SecurityPolicyStringValue(text),
                "SamForever" => new SecurityPolicyIndefiniteDurationValue(),
                "SamSeconds" when TryUnsigned(text, out ulong seconds) && seconds <= long.MaxValue =>
                    new SecurityPolicyDurationValue(TimeSpan.FromSeconds(seconds)),
                "SmbBoolean" when bool.TryParse(text, out bool smb) => new SecurityPolicyBooleanValue(smb),
                "String" => new SecurityPolicyStringValue(text),
                _ => null,
            };

            return value is null
                ? new SecurityOptionsEffectiveObservation(SecurityPolicyEffectiveValue.Unknown)
                : new SecurityOptionsEffectiveObservation(SecurityPolicyEffectiveValue.Available(value));
        }

        private static FixtureDocument ReadDocument(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length is <= 0 or > MaximumFixtureBytes ||
                    (info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw FixtureError("ReadEffectiveFixture", "FixtureUnavailable");
                }

                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("schemaVersion", out JsonElement schema) || schema.GetInt32() != 1 ||
                    !root.TryGetProperty("values", out JsonElement values) || values.ValueKind != JsonValueKind.Object)
                {
                    throw FixtureError("ReadEffectiveFixture", "FixtureInvalid");
                }

                return new FixtureDocument(
                    ReadObject(values),
                    root.TryGetProperty("errors", out JsonElement errors) ? ReadObject(errors) : ImmutableDictionary<string, JsonElement>.Empty,
                    root.TryGetProperty("unavailable", out JsonElement unavailable) ? ReadObject(unavailable).Keys.ToImmutableHashSet(StringComparer.Ordinal) : ImmutableHashSet<string>.Empty);
            }
            catch (SecurityPolicyException)
            {
                throw;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
            {
                throw FixtureError("ReadEffectiveFixture", "FixtureInvalid", error);
            }
        }

        private static ImmutableDictionary<string, JsonElement> ReadObject(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("A fixture property must be a JSON object.");
            }

            return element.EnumerateObject().ToImmutableDictionary(
                property => property.Name,
                property => property.Value.Clone(),
                StringComparer.Ordinal);
        }

        private static string? ReadString(JsonElement element, string propertyName) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(propertyName, out JsonElement value)
                ? value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => value.GetRawText(),
                    _ => null,
                }
                : null;

        private static bool TryUnsigned(string text, out ulong value) =>
            ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private sealed record FixtureDocument(
        ImmutableDictionary<string, JsonElement> Values,
        ImmutableDictionary<string, JsonElement> Errors,
        ImmutableHashSet<string> Unavailable);
}
#endif
