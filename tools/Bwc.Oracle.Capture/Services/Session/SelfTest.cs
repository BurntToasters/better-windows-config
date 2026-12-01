using System.Text.Json.Nodes;
using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Services.Session;

// The acceptance run uses temporary paths and an in-memory backend. It never calls SCM write APIs or starts MMC.
internal static class ServicesSelfTest
{
    internal static int Run(RepoPaths repo)
    {
        string output = Path.Combine(repo.Root, "artifacts", "oracle", "services", "selftest");
        if (Directory.Exists(output)) FileOps.DeleteTree(output);
        Directory.CreateDirectory(output);
        var cases = new JsonArray();
        bool allPass = true;

        void Case(string name, Action action)
        {
            bool pass = true;
            string detail = "ok";
            try { action(); }
            catch (Exception ex) { pass = false; detail = ex.GetType().Name + ": " + ex.Message; }
            Console.WriteLine($"selftest: {(pass ? "PASS" : "FAIL")} {name}{(pass ? string.Empty : " - " + detail)}");
            cases.Add(new JsonObject { ["case"] = name, ["pass"] = pass, ["detail"] = detail });
            allPass &= pass;
        }

        Case("manifest and verified backups precede the session callback", () =>
        {
            ServicesPaths paths = NewPaths(repo, "ordered");
            Prepare(paths);
            var backend = FakeServicesBackend.With("Alpha");
            OwnedService owned = Fixture("BwcE2E-selftest-1");
            ServicesSession.RunCore(paths, backend, new[] { owned }, context =>
            {
                Expect(File.Exists(paths.ManifestPath), "callback ran before manifest write");
                Expect(ServicesManifest.Read(paths.ManifestPath).MmcState.ValidateBackup(paths.MmcBackupDir).Count == 0,
                    "callback ran before MMC backup verification");
                backend.AddOwned(owned);
            }, simulateCrash: false);
            Expect(!File.Exists(paths.ManifestPath), "successful restore kept the manifest");
            Expect(!backend.Contains("BwcE2E-selftest-1"), "owned fixture was not removed");
            Expect(backend.Contains("Alpha"), "unowned service was removed");
        });

        Case("a second session refuses a prior manifest without running its callback", () =>
        {
            ServicesPaths paths = NewPaths(repo, "existing");
            Prepare(paths);
            var backend = FakeServicesBackend.With("Alpha");
            OwnedService owned = Fixture("BwcE2E-selftest-existing");
            ServicesSession.RunCore(paths, backend, new[] { owned }, _ => { }, simulateCrash: true);
            string manifest = File.ReadAllText(paths.ManifestPath);
            bool called = false;
            bool refused = false;
            try { ServicesSession.RunCore(paths, backend, new[] { owned }, _ => called = true, simulateCrash: false); }
            catch (ServicesRefusal) { refused = true; }
            Expect(refused && !called, "the unfinished session was not refused");
            Expect(File.ReadAllText(paths.ManifestPath) == manifest, "refusal changed the original manifest");
            RestoreResult firstRestore = ServicesRestorer.Restore(paths, backend, _ => { });
            Expect(firstRestore.Ok && !firstRestore.NothingToRestore, "crash restore failed");
            RestoreResult repeatedRestore = ServicesRestorer.Restore(paths, backend, _ => { });
            Expect(repeatedRestore.Ok && repeatedRestore.NothingToRestore, "repeat restore was not an idempotent no-op");
        });

        Case("a changed unowned service prevents fixture cleanup and keeps the manifest", () =>
        {
            ServicesPaths paths = NewPaths(repo, "foreign-change");
            Prepare(paths);
            var backend = FakeServicesBackend.With("Alpha");
            OwnedService owned = Fixture("BwcE2E-selftest-2");
            ServicesSession.RunCore(paths, backend, new[] { owned }, context =>
            {
                backend.AddOwned(owned);
                backend.Change("Alpha", "C:\\changed\\alpha.exe");
            }, simulateCrash: true);
            RestoreResult refused = ServicesRestorer.Restore(paths, backend, _ => { });
            Expect(!refused.Ok && File.Exists(paths.ManifestPath), "changed unowned service was accepted");
            Expect(backend.Contains(owned.Name), "restore removed an owned service before validating other services");
            backend.Change("Alpha", "synthetic:alpha");
            Expect(ServicesRestorer.Restore(paths, backend, _ => { }).Ok, "restore did not recover after the foreign change was reverted");
        });

        Case("a replaced owned fixture is never deleted", () =>
        {
            ServicesPaths paths = NewPaths(repo, "owned-replaced");
            Prepare(paths);
            var backend = FakeServicesBackend.With("Alpha");
            OwnedService owned = Fixture("BwcE2E-selftest-3");
            ServicesSession.RunCore(paths, backend, new[] { owned }, context =>
            {
                backend.AddOwned(owned);
                backend.Change(owned.Name, "C:\\foreign\\replacement.exe");
            }, simulateCrash: true);
            RestoreResult refused = ServicesRestorer.Restore(paths, backend, _ => { });
            Expect(!refused.Ok && File.Exists(paths.ManifestPath), "replacement identity was accepted");
            Expect(backend.Contains(owned.Name), "replacement service was deleted");
        });

        Case("a corrupt manifest is retained and cannot trigger cleanup", () =>
        {
            ServicesPaths paths = NewPaths(repo, "corrupt-manifest");
            Prepare(paths);
            File.WriteAllText(paths.ManifestPath, "{bad json");
            var backend = FakeServicesBackend.With("Alpha");
            RestoreResult refused = ServicesRestorer.Restore(paths, backend, _ => { });
            Expect(!refused.Ok && File.Exists(paths.ManifestPath), "corrupt manifest was removed or accepted");
            Expect(backend.Contains("Alpha"), "corrupt manifest caused service cleanup");
        });

        Case("a damaged MMC backup is rejected before any live state is changed", () =>
        {
            ServicesPaths paths = NewPaths(repo, "damaged-backup");
            Prepare(paths);
            var backend = FakeServicesBackend.With("Alpha");
            OwnedService owned = Fixture("BwcE2E-selftest-4");
            ServicesSession.RunCore(paths, backend, new[] { owned }, context =>
            {
                backend.AddOwned(owned);
                File.WriteAllText(paths.MmcStatePath, "changed");
            }, simulateCrash: true);
            File.AppendAllText(Path.Combine(paths.MmcBackupDir, "root.file"), "damage");
            RestoreResult refused = ServicesRestorer.Restore(paths, backend, _ => { });
            Expect(!refused.Ok && File.Exists(paths.ManifestPath), "damaged backup did not retain manifest");
            Expect(backend.Contains(owned.Name), "damaged backup triggered service deletion");
            Expect(File.ReadAllText(paths.MmcStatePath) == "changed", "damaged backup partially restored MMC state");
        });

        var artifact = new JsonObject { ["schemaVersion"] = 1, ["tool"] = "services-selftest", ["passed"] = allPass, ["cases"] = cases };
        File.WriteAllText(Path.Combine(output, "selftest.json"), artifact.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        Console.WriteLine($"selftest: artifact {Path.Combine(output, "selftest.json")}");
        return allPass ? 0 : 1;
    }

    private static ServicesPaths NewPaths(RepoPaths repo, string label) => ServicesPaths.ForSandbox(repo, label);

    private static void Prepare(ServicesPaths paths)
    {
        if (Directory.Exists(paths.OutputDir)) FileOps.DeleteTree(paths.OutputDir);
        Directory.CreateDirectory(paths.OutputDir);
        Directory.CreateDirectory(paths.BackupDir);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.MmcStatePath)!);
        File.WriteAllText(paths.MmcStatePath, "original");
    }

    private static OwnedService Fixture(string name) => new()
    {
        Name = name,
        DisplayName = "BWC Oracle " + name,
        BinaryPathSha256 = new string('a', 64),
    };

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
