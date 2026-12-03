using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Services.Session;

// Automatic restoration is sandbox-only. A live manifest is untrusted input and never directs SCM, process, or profile writes.
internal static class ServicesRestorer
{
    private static readonly object RestoreLock = new();

    internal static RestoreResult Restore(ServicesPaths paths, IServicesSelfTestBackend backend, Action<string> log)
    {
        var result = new RestoreResult();
        if (!paths.Sandbox)
        {
            result.Errors.Add("automatic live restoration is disabled until protected C5 fixture ownership is integrated; review the fixed MMC Services state and any backup manually");
            return result;
        }

        lock (RestoreLock)
        {
            if (!File.Exists(paths.ManifestPath))
            {
                result.NothingToRestore = true;
                FileOps.DeleteFile(paths.ManifestPath + ".tmp");
                return result;
            }

            ServicesManifest manifest;
            try
            {
                manifest = ServicesManifest.Read(paths.ManifestPath);
                manifest.ValidateFor(paths);
            }
            catch (Exception ex)
            {
                result.Errors.Add($"sandbox manifest {paths.ManifestPath} cannot be trusted ({ex.GetType().Name}: {ex.Message}); backup is retained at {paths.BackupDir}");
                return result;
            }

            result.Errors.AddRange(manifest.MmcState.ValidateBackup(paths.MmcBackupDir));
            if (result.Errors.Count > 0)
            {
                foreach (string error in result.Errors) log($"restore: preflight failed: {error}");
                return result;
            }

            IReadOnlyList<ServiceConfiguration> current;
            try { current = ServicesSession.ValidateInventory(backend.ReadAll()); }
            catch (Exception ex)
            {
                result.Errors.Add($"sandbox service inventory failed before cleanup ({ex.GetType().Name}: {ex.Message})");
                return result;
            }

            result.Errors.AddRange(ServicesSession.CompareConfigurations(manifest.Services, current, manifest.OwnedServices));
            foreach (OwnedService owned in manifest.OwnedServices)
            {
                ServiceConfiguration? found = current.FirstOrDefault(service => string.Equals(service.Name, owned.Name, StringComparison.OrdinalIgnoreCase));
                if (found is not null && !FakeServicesBackend.Matches(found, owned))
                    result.Errors.Add($"sandbox fixture {owned.Name} no longer matches its synthetic identity");
            }
            if (result.Errors.Count > 0)
            {
                foreach (string error in result.Errors) log($"restore: preflight failed: {error}");
                return result;
            }

            foreach (OwnedService owned in manifest.OwnedServices)
            {
                try
                {
                    backend.DeleteOwned(owned);
                    log($"restore: removed synthetic fixture {owned.Name}");
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"synthetic fixture {owned.Name}: {ex.GetType().Name}: {ex.Message}");
                    break;
                }
            }

            if (result.Errors.Count == 0)
            {
                try
                {
                    IReadOnlyList<ServiceConfiguration> after = ServicesSession.ValidateInventory(backend.ReadAll());
                    result.Errors.AddRange(ServicesSession.CompareConfigurations(manifest.Services, after, Array.Empty<OwnedService>()));
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"sandbox service inventory failed after cleanup ({ex.GetType().Name}: {ex.Message})");
                }
            }

            if (result.Errors.Count == 0)
            {
                log("restore: sandbox MMC state");
                manifest.MmcState.Restore(paths.MmcStatePath, paths.MmcBackupDir, result.Errors);
                try
                {
                    result.Errors.AddRange(TreeSnapshot.Compare(manifest.MmcState, TreeSnapshot.Scan("Services MMC state", paths.MmcStatePath)));
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"verify sandbox MMC state: {ex.GetType().Name}: {ex.Message}");
                }
            }

            if (result.Ok)
            {
                FileOps.DeleteFile(paths.ManifestPath);
                FileOps.DeleteFile(paths.ManifestPath + ".tmp");
                log("restore: sandbox verified clean, manifest deleted");
            }
            else
            {
                foreach (string error in result.Errors) log($"restore: failed: {error}");
            }
            return result;
        }
    }
}
