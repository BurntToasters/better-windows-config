using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Services.Session;

// Session execution is sandbox-only until a protected C5 fixture adapter is integrated.
internal static class ServicesSession
{
    internal static void RunCore(
        ServicesPaths paths,
        IServicesSelfTestBackend backend,
        IReadOnlyList<OwnedService> owned,
        Action<ServicesContext> body,
        bool simulateCrash)
    {
        if (!paths.Sandbox)
            throw new ServicesRefusal("refused: live service mutation is unavailable until the protected C5 fixture adapter is integrated");

        Directory.CreateDirectory(paths.OutputDir);
        RequireNoManifest(paths);
        ValidateOwnedPlan(owned);
        IReadOnlyList<ServiceConfiguration> before = ValidateInventory(backend.ReadAll());
        var names = new HashSet<string>(before.Select(service => service.Name), StringComparer.OrdinalIgnoreCase);
        foreach (OwnedService service in owned)
        {
            if (names.Contains(service.Name))
                throw new ServicesRefusal($"refused: planned synthetic fixture {service.Name} already exists");
        }

        if (Directory.Exists(paths.BackupDir)) FileOps.DeleteTree(paths.BackupDir);
        Directory.CreateDirectory(paths.BackupDir);
        try
        {
            TreeSnapshot mmcState = TreeSnapshot.Scan("Services MMC state", paths.MmcStatePath);
            mmcState.CopyToBackup(paths.MmcBackupDir);
            List<string> backupErrors = mmcState.ValidateBackup(paths.MmcBackupDir);
            backupErrors.AddRange(TreeSnapshot.Compare(mmcState, TreeSnapshot.Scan("Services MMC state", paths.MmcStatePath)));
            IReadOnlyList<ServiceConfiguration> afterBackup = ValidateInventory(backend.ReadAll());
            backupErrors.AddRange(CompareConfigurations(before, afterBackup, Array.Empty<OwnedService>()));
            if (backupErrors.Count > 0)
                throw new InvalidOperationException("sandbox service and MMC backup failed preflight: " + string.Join("; ", backupErrors));

            var manifest = new ServicesManifest
            {
                Command = "selftest",
                CreatedUtc = DateTime.UtcNow.ToString("O"),
                Sandbox = true,
                MmcState = mmcState,
                Services = before.ToList(),
                OwnedServices = owned.Select(Clone).ToList(),
            };
            manifest.WriteNew(paths);
            Console.WriteLine($"selftest: sandbox backup verified; manifest written to {paths.ManifestPath}");

            Exception? failure = null;
            RestoreResult? restored = null;
            try
            {
                body(new ServicesContext(paths, manifest, backend, CancellationToken.None));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (simulateCrash)
                {
                    Console.WriteLine("selftest: left the sandbox manifest in place to simulate interruption");
                }
                else
                {
                    restored = ServicesRestorer.Restore(paths, backend, Console.WriteLine);
                }
            }

            if (restored is { Ok: false })
            {
                if (failure is not null) Console.Error.WriteLine($"selftest: body also failed: {failure.Message}");
                throw new ServicesRestoreException(restored.Errors);
            }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        catch
        {
            if (!File.Exists(paths.ManifestPath) && Directory.Exists(paths.BackupDir)) FileOps.DeleteTree(paths.BackupDir);
            throw;
        }
    }

    internal static void RequireNoManifest(ServicesPaths paths)
    {
        if (File.Exists(paths.ManifestPath))
        {
            string when = File.GetLastWriteTime(paths.ManifestPath).ToString("yyyy-MM-dd HH:mm:ss");
            throw new ServicesRefusal($"refused: a sandbox backup manifest exists ({paths.ManifestPath}, written {when}); restore it in the sandbox first");
        }
    }

    internal static IReadOnlyList<ServiceConfiguration> ValidateInventory(IReadOnlyList<ServiceConfiguration> services)
    {
        if (services.Count == 0) throw new InvalidDataException("synthetic service inventory is empty");
        if (services.Any(service => service is null || string.IsNullOrWhiteSpace(service.Name)
            || !System.Text.RegularExpressions.Regex.IsMatch(service.BinaryPathSha256, "^[0-9a-fA-F]{64}$")))
            throw new InvalidDataException("synthetic service configuration is missing its name or redacted path hash");
        if (services.Select(service => service.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != services.Count)
            throw new InvalidDataException("synthetic service inventory contains duplicate names");
        return services.OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static List<string> CompareConfigurations(
        IReadOnlyList<ServiceConfiguration> expected,
        IReadOnlyList<ServiceConfiguration> actual,
        IReadOnlyList<OwnedService> owned)
    {
        var errors = new List<string>();
        var ownedNames = new HashSet<string>(owned.Select(service => service.Name), StringComparer.OrdinalIgnoreCase);
        var expectedMap = expected.Where(service => !ownedNames.Contains(service.Name)).ToDictionary(service => service.Name, StringComparer.OrdinalIgnoreCase);
        var actualMap = actual.Where(service => !ownedNames.Contains(service.Name)).ToDictionary(service => service.Name, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, ServiceConfiguration want) in expectedMap)
        {
            if (!actualMap.Remove(name, out ServiceConfiguration? have)) errors.Add($"service configuration disappeared: {name}");
            else if (want != have) errors.Add($"service configuration changed: {name}");
        }
        foreach (string name in actualMap.Keys) errors.Add($"unowned service appeared during sandbox capture: {name}");
        return errors;
    }

    private static void ValidateOwnedPlan(IReadOnlyList<OwnedService> owned)
    {
        if (owned.Count == 0) throw new ServicesRefusal("refused: sandbox session requires an owned synthetic fixture record");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (OwnedService service in owned)
        {
            if (!service.Name.StartsWith("BwcE2E-", StringComparison.Ordinal) || !names.Add(service.Name)
                || !System.Text.RegularExpressions.Regex.IsMatch(service.BinaryPathSha256, "^[0-9a-fA-F]{64}$"))
                throw new ServicesRefusal("refused: synthetic fixture records must have unique BwcE2E names and redacted path hashes");
        }
    }

    private static OwnedService Clone(OwnedService value) => new()
    {
        Name = value.Name,
        DisplayName = value.DisplayName,
        BinaryPathSha256 = value.BinaryPathSha256,
    };
}

internal sealed class ServicesContext
{
    internal ServicesContext(ServicesPaths paths, ServicesManifest manifest, IServicesSelfTestBackend backend, CancellationToken token)
    {
        Paths = paths;
        Manifest = manifest;
        Backend = backend;
        Token = token;
    }

    internal ServicesPaths Paths { get; }
    internal ServicesManifest Manifest { get; }
    internal IServicesSelfTestBackend Backend { get; }
    internal CancellationToken Token { get; }
    internal void ThrowIfCancelled() => Token.ThrowIfCancellationRequested();
}
