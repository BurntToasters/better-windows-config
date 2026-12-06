using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Bwc.E2E.Harness;

/// <summary>
/// Read-only before/after guard for service configuration managed by the Services contract. It hashes the service-name
/// set, named SCM configuration values, recovery values, and TriggerInfo metadata in the 64-bit registry view. It skips
/// ACL, vendor, and runtime subtrees, never queries live SCM status, and never reports configuration data.
/// </summary>
public static class ScmGuard
{
    private const string CheckId = "scm.guard";
    private const string ServiceConfigurationPath = @"SYSTEM\CurrentControlSet\Services";
    private const int MaxListedChanges = 12;
    private const int MaxTriggerInfoDepth = 16;
    private static readonly string[] ConfigurationValueNames =
    [
        "Type",
        "Start",
        "ErrorControl",
        "ImagePath",
        "Group",
        "Tag",
        "DependOnGroup",
        "DependOnService",
        "ObjectName",
        "DisplayName",
        "DelayedAutoStart",
        "Description",
        "FailureActions",
        "FailureActionsOnNonCrashFailures",
        "ServiceSidType",
        "RequiredPrivileges",
        "LaunchProtected",
        "PreferredNode",
        "PreshutdownTimeout",
    ];

    // BITS switches its Start type between Automatic (2) and Manual (3) during long runs, and Windows does this itself.
    // Evidence: System event 7040 on 2026-12-04 (docs/audits/0.4.0.md). Only these two REG_DWORD values are tolerated.
    private static readonly ToleratedChange[] ToleratedChanges =
    [
        new("BITS", "Start", DwordHashes(2, 3)),
    ];

    private static readonly object Sync = new();
    private static Snapshot? _baseline;
    private static bool _begun;

    /// <summary>Takes the baseline snapshot before GUI tests start. This only reads registry keys and values.</summary>
    public static void Begin()
    {
        Snapshot snapshot = Capture();
        lock (Sync)
        {
            _baseline = snapshot;
            _begun = true;
        }
    }

    /// <summary>Compares the final snapshot and fails for any covered change or incomplete read.</summary>
    public static void Finish()
    {
        try
        {
            Snapshot? before;
            bool begun;
            lock (Sync)
            {
                before = _baseline;
                begun = _begun;
            }

            if (!begun || before is null)
            {
                E2EResults.Record(CheckId, false, "The baseline Service Control Manager configuration snapshot was never taken.");
                return;
            }

            if (!before.Complete)
            {
                E2EResults.Record(CheckId, false, IncompleteMessage("before", before));
                return;
            }

            Snapshot after = Capture();
            if (!after.Complete)
            {
                E2EResults.Record(CheckId, false, IncompleteMessage("after", after));
                return;
            }

            Comparison comparison = Compare(before, after);
            if (comparison.Tolerated.Count > 0)
            {
                E2EResults.Note(
                    "scm.guard.tolerated",
                    string.Join("; ", comparison.Tolerated) +
                    ": both values were Automatic or Manual (REG_DWORD 2 or 3), a Windows-driven change.");
            }

            if (comparison.Failing.Count == 0)
            {
                string summary = comparison.Tolerated.Count == 0
                    ? $"All {after.Configurations.Count} service configurations are unchanged"
                    : $"All {after.Configurations.Count} service configurations are unchanged apart from " +
                        $"{comparison.Tolerated.Count} tolerated change(s)";
                E2EResults.Record(CheckId, true, $"{summary} (digest {after.Digest[..16]}).");
                return;
            }

            IReadOnlyList<string> changes = comparison.Failing;
            E2EResults.Record(
                CheckId,
                false,
                $"Covered Service Control Manager configuration changed ({changes.Count} difference(s), " +
                $"before digest {before.Digest[..16]}, after digest {after.Digest[..16]}): " +
                string.Join("; ", changes.Take(MaxListedChanges)) +
                (changes.Count > MaxListedChanges ? $"; and {changes.Count - MaxListedChanges} more" : string.Empty) + ".");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            E2EResults.Record(CheckId, false, $"The Service Control Manager configuration guard failed ({exception.GetType().Name}).");
        }
    }

    private static Snapshot Capture()
    {
        try
        {
            using RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey services = machine.OpenSubKey(ServiceConfigurationPath, writable: false)
                ?? throw new ScmReadFailure(null, "service-name set", "RootMissingOrAccessDenied");

            string[] serviceNames;
            try
            {
                serviceNames = services.GetSubKeyNames();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return Failed(null, "service-name set", exception.GetType().Name);
            }

            var configurations = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string serviceName in serviceNames
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(name => name, StringComparer.Ordinal))
            {
                RegistryKey? service;
                try
                {
                    service = services.OpenSubKey(serviceName, writable: false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    return Failed(serviceName, "service configuration key", exception.GetType().Name);
                }

                if (service is null)
                {
                    return Failed(serviceName, "service configuration key", "MissingOrAccessDenied");
                }

                using (service)
                {
                    try
                    {
                        configurations.Add(serviceName, CaptureConfiguration(service));
                    }
                    catch (ScmReadFailure failure)
                    {
                        return Failed(serviceName, failure.Field, failure.ErrorKind);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        return Failed(serviceName, "service configuration", exception.GetType().Name);
                    }
                }
            }

            return new Snapshot(true, configurations, SnapshotDigest(configurations), null, null, null);
        }
        catch (ScmReadFailure failure)
        {
            return Failed(failure.ServiceName, failure.Field, failure.ErrorKind);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Failed(null, "SCM registry root", exception.GetType().Name);
        }
    }

    private static IReadOnlyDictionary<string, string> CaptureConfiguration(RegistryKey service)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] rootValueNames = ReadValueNames(service, "SCM configuration values");
        foreach (string configuredName in ConfigurationValueNames)
        {
            string? actualName = rootValueNames.FirstOrDefault(
                name => string.Equals(name, configuredName, StringComparison.OrdinalIgnoreCase));
            if (actualName is not null)
            {
                fields[configuredName] = HashValue(service, actualName, configuredName);
            }
        }

        string[] subKeyNames = ReadSubKeyNames(service, "TriggerInfo");
        string? triggerInfoName = subKeyNames.FirstOrDefault(
            name => string.Equals(name, "TriggerInfo", StringComparison.OrdinalIgnoreCase));
        if (triggerInfoName is null)
        {
            return fields;
        }

        try
        {
            using RegistryKey triggerInfo = service.OpenSubKey(triggerInfoName, writable: false)
                ?? throw new ScmReadFailure("TriggerInfo", "MissingOrAccessDenied");
            CaptureTriggerTree(triggerInfo, "TriggerInfo", fields, depth: 0);
        }
        catch (ScmReadFailure)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ScmReadFailure("TriggerInfo", exception.GetType().Name);
        }

        return fields;
    }

    private static void CaptureTriggerTree(
        RegistryKey key,
        string fieldPath,
        Dictionary<string, string> fields,
        int depth)
    {
        if (depth > MaxTriggerInfoDepth)
        {
            throw new ScmReadFailure(fieldPath, "TriggerInfoDepthExceeded");
        }

        fields[fieldPath + "/<key>"] = HashBytes("key-present"u8);
        string[] valueNames = ReadValueNames(key, fieldPath);
        foreach (string valueName in valueNames
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(name => name, StringComparer.Ordinal))
        {
            string field = fieldPath + "/" + valueName.ToUpperInvariant();
            fields[field] = HashValue(key, valueName, field);
        }

        string[] subKeyNames = ReadSubKeyNames(key, fieldPath);
        foreach (string subKeyName in subKeyNames
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(name => name, StringComparer.Ordinal))
        {
            string childPath = fieldPath + "/" + subKeyName.ToUpperInvariant();
            RegistryKey child;
            try
            {
                child = key.OpenSubKey(subKeyName, writable: false)
                    ?? throw new ScmReadFailure(childPath, "MissingOrAccessDenied");
            }
            catch (ScmReadFailure)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new ScmReadFailure(childPath, exception.GetType().Name);
            }

            using (child)
            {
                CaptureTriggerTree(child, childPath, fields, depth + 1);
            }
        }
    }

    private static string[] ReadValueNames(RegistryKey key, string field)
    {
        try
        {
            return key.GetValueNames();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ScmReadFailure(field, exception.GetType().Name);
        }
    }

    private static string[] ReadSubKeyNames(RegistryKey key, string field)
    {
        try
        {
            return key.GetSubKeyNames();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ScmReadFailure(field, exception.GetType().Name);
        }
    }

    private static string HashValue(RegistryKey key, string valueName, string field)
    {
        try
        {
            RegistryValueKind kind = key.GetValueKind(valueName);
            object? value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value is null)
            {
                throw new InvalidDataException("The registry value was not returned.");
            }

            return EncodeAndHash(kind, value);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new ScmReadFailure(field, exception.GetType().Name);
        }
    }

    // Shared by the capture and the tolerance hashes so both always encode a value the same way.
    internal static string EncodeAndHash(RegistryValueKind kind, object value)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((int)kind);
            WriteValue(writer, value);
        }

        return HashBytes(stream.ToArray());
    }

    private static IReadOnlySet<string> DwordHashes(params int[] values) =>
        values.Select(value => EncodeAndHash(RegistryValueKind.DWord, value)).ToHashSet(StringComparer.Ordinal);

    private static void WriteValue(BinaryWriter writer, object value)
    {
        switch (value)
        {
            case string text:
                writer.Write((byte)1);
                writer.Write(text);
                break;
            case string[] strings:
                writer.Write((byte)2);
                writer.Write(strings.Length);
                foreach (string text in strings)
                {
                    writer.Write(text);
                }
                break;
            case byte[] bytes:
                writer.Write((byte)3);
                writer.Write(bytes.Length);
                writer.Write(bytes);
                break;
            case int number:
                writer.Write((byte)4);
                writer.Write(number);
                break;
            case long number:
                writer.Write((byte)5);
                writer.Write(number);
                break;
            default:
                throw new InvalidDataException("The registry value type cannot be hashed safely.");
        }
    }

    internal static Comparison Compare(Snapshot before, Snapshot after)
    {
        var failing = new List<string>();
        var tolerated = new List<string>();
        foreach (KeyValuePair<string, IReadOnlyDictionary<string, string>> service in before.Configurations)
        {
            if (!after.Configurations.TryGetValue(service.Key, out IReadOnlyDictionary<string, string>? current))
            {
                failing.Add($"service '{service.Key}' removed");
                continue;
            }

            foreach (KeyValuePair<string, string> field in service.Value)
            {
                if (!current.TryGetValue(field.Key, out string? currentHash))
                {
                    failing.Add($"service '{service.Key}' field '{field.Key}' removed");
                }
                else if (!string.Equals(field.Value, currentHash, StringComparison.Ordinal))
                {
                    if (IsTolerated(service.Key, field.Key, field.Value, currentHash))
                    {
                        tolerated.Add($"service '{service.Key}' field '{field.Key}' changed");
                    }
                    else
                    {
                        failing.Add($"service '{service.Key}' field '{field.Key}' changed");
                    }
                }
            }

            foreach (string field in current.Keys)
            {
                if (!service.Value.ContainsKey(field))
                {
                    failing.Add($"service '{service.Key}' field '{field}' added");
                }
            }
        }

        foreach (string serviceName in after.Configurations.Keys)
        {
            if (!before.Configurations.ContainsKey(serviceName))
            {
                failing.Add($"service '{serviceName}' added");
            }
        }

        return new Comparison(failing, tolerated);
    }

    private static bool IsTolerated(string serviceName, string field, string beforeHash, string afterHash)
    {
        foreach (ToleratedChange change in ToleratedChanges)
        {
            if (string.Equals(change.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(change.Field, field, StringComparison.OrdinalIgnoreCase) &&
                change.AllowedHashes.Contains(beforeHash) &&
                change.AllowedHashes.Contains(afterHash))
            {
                return true;
            }
        }

        return false;
    }

    private static string SnapshotDigest(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> configurations)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            foreach (KeyValuePair<string, IReadOnlyDictionary<string, string>> service in configurations
                .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Key, StringComparer.Ordinal))
            {
                writer.Write(service.Key.ToUpperInvariant());
                foreach (KeyValuePair<string, string> field in service.Value
                    .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.Key, StringComparer.Ordinal))
                {
                    writer.Write(field.Key.ToUpperInvariant());
                    writer.Write(field.Value);
                }
            }
        }

        return HashBytes(stream.ToArray());
    }

    private static string HashBytes(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static Snapshot Failed(string? serviceName, string field, string errorKind) =>
        new(false, new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase), string.Empty, serviceName, field, errorKind);

    private static string IncompleteMessage(string phase, Snapshot snapshot)
    {
        string field = snapshot.ErrorField ?? "unknown field";
        string target = snapshot.ErrorServiceName is { } serviceName
            ? $"service '{serviceName}' field '{field}'"
            : $"SCM registry field '{field}'";
        return $"The {phase}-run Service Control Manager configuration snapshot could not verify {target}; access was denied or not confirmed ({snapshot.ErrorKind ?? "unknown error"}). This is a failed check, not a pass.";
    }

    private sealed class ScmReadFailure : Exception
    {
        public ScmReadFailure(string? serviceName, string field, string errorKind)
        {
            ServiceName = serviceName;
            Field = field;
            ErrorKind = errorKind;
        }

        public ScmReadFailure(string field, string errorKind)
            : this(null, field, errorKind)
        {
        }

        public string? ServiceName { get; }

        public string Field { get; }

        public string ErrorKind { get; }
    }

    internal sealed record Snapshot(
        bool Complete,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Configurations,
        string Digest,
        string? ErrorServiceName,
        string? ErrorField,
        string? ErrorKind);

    internal sealed record Comparison(IReadOnlyList<string> Failing, IReadOnlyList<string> Tolerated);

    private sealed record ToleratedChange(string ServiceName, string Field, IReadOnlySet<string> AllowedHashes);
}
