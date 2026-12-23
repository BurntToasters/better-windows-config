using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.Update.Tests;

/// <summary>
/// Full path over a loopback server: a signed manifest, the manifest check, the installer download,
/// the same-version refusal, the helper's verify-then-hand-off, and the elevated helper's copy, verify, and start
/// (both on a fake host). It writes artifacts/update-verifier/result.json.
/// </summary>
[TestClass]
public sealed class UpdateEndToEndTests
{
    [TestMethod]
    public async Task Check_Then_Apply_Writes_Artifact()
    {
        var steps = new List<Step>();
        var finished = false;
        try
        {
            await using var s = new Scenario(version: "0.2.0", channel: "beta");
            var payload = s.AddInstaller(Architectures.X64);
            s.Publish();
            var checker = new UpdateChecker(s.Options());

            var check = await checker.CheckAsync(s.Request(current: "0.1.0"), CancellationToken.None);
            steps.Add(new Step("check: signed manifest with a trusted comment that binds version, channel and expiry", check.Ok, check.Detail));
            Assert.IsTrue(check.Ok, check.Detail);
            Assert.AreEqual(0, s.Server.Hits("/bwc/win-x64.exe"), "the check does not download the installer");

            var download = await checker.DownloadAsync(s.Request(current: "0.1.0"), CancellationToken.None);
            steps.Add(new Step("download: installer verified against the manifest and its signature, receipt written", download.Ok, download.Detail));
            Assert.IsTrue(download.Ok, download.Detail);

            var host = new FakeHost { HelperDirectory = s.Dir.Sub("install") };
            var installDir = host.HelperDirectory;
            var options = s.Options() with { ProgramFilesRoot = null, ProtectedAcl = ProtectedAcl.ForCurrentUser() };
            var request = new ApplyRequest(
                download.Value!.InstallerPath,
                download.Value.ReceiptPath,
                s.StagingRoot,
                "0.1.0",
                Architectures.X64,
                installDir,
                [],
                TimeSpan.FromSeconds(2),
                []);
            var apply = await new UpdateApplier(options, host).ApplyAsync(request, CancellationToken.None);
            var handedOff = apply.Failure == UpdateFailure.None && apply.ElevatedHelperStarted && !apply.InstallerStarted
                && host.ElevatedRuns.Count == 1 && host.Runs.Count == 0 && host.SeenInstallerSha256 == payload.Sha256;
            steps.Add(new Step("apply: verified, then the elevated helper is started with the staging folder only", handedOff, apply.Detail));
            Assert.IsTrue(handedOff, apply.Detail);

            // The elevated half, as the elevated helper runs it: copy into the protected root, verify the copy, start it.
            host.Elevated = true;
            host.SeenInstallerSha256 = null;
            var elevated = new ElevatedApplier(options, host).Apply(
                new ElevatedApplyRequest(host.ElevatedRuns[0].Folder, s.StagingRoot, installDir, "0.1.0", Architectures.X64));
            var startedFromCopy = elevated.Failure == UpdateFailure.None && elevated.InstallerStarted && host.Runs.Count == 1
                && host.SeenInstallerSha256 == payload.Sha256
                && string.Equals(Path.GetDirectoryName(Path.GetDirectoryName(host.Runs[0].Path)), installDir + ProtectedStore.FolderSuffix, StringComparison.OrdinalIgnoreCase);
            steps.Add(new Step("apply-elevated: the copy in the protected root is verified and started, with the verified bytes", startedFromCopy, elevated.Detail));
            Assert.IsTrue(startedFromCopy, elevated.Detail);

            var again = await checker.CheckAsync(s.Request(current: "0.2.0"), CancellationToken.None);
            steps.Add(new Step("refuse: same version is not offered again", !again.Ok && again.Failure == UpdateFailure.SameVersion, again.Detail));
            Assert.AreEqual(UpdateFailure.SameVersion, again.Failure, again.Detail);

            finished = true;
        }
        finally
        {
            WriteArtifact(steps, "result", finished);
        }
    }

    [TestMethod]
    public async Task Cancel_OneDownload_LeavesConcurrentDownloadToFinish()
    {
        var steps = new List<Step>();
        var finished = false;
        try
        {
            await using var slow = new Scenario(version: "0.2.0", channel: "beta");
            await using var fast = new Scenario(version: "0.3.0", channel: "beta");
            byte[] slowBytes = Payloads.Pattern(4096, seed: 8);
            _ = slow.AddInstaller(
                Architectures.X64,
                size: 4096,
                bytes: slowBytes,
                route: new Route(Body: slowBytes, BeforeBodyDelay: TimeSpan.FromSeconds(4)));
            var fastPayload = fast.AddInstaller(Architectures.X64, size: 4096);
            slow.Publish();
            fast.Publish();

            string stagingRoot = slow.Dir.Sub("shared-staging");
            Directory.CreateDirectory(stagingRoot);
            string slowId = Guid.NewGuid().ToString("N");
            string fastId = Guid.NewGuid().ToString("N");
            var slowRequest = slow.Request(current: "0.1.0") with { StagingRoot = stagingRoot, StagingFolderName = slowId };
            var fastRequest = fast.Request(current: "0.1.0") with { StagingRoot = stagingRoot, StagingFolderName = fastId };
            using var cancelSlow = new CancellationTokenSource();
            var slowChecker = new UpdateChecker(slow.Options(stall: TimeSpan.FromSeconds(10)));
            var fastChecker = new UpdateChecker(fast.Options());

            Task<Outcome<ReadyUpdate>> slowDownload = slowChecker.DownloadAsync(slowRequest, cancelSlow.Token);
            bool slowReachedInstaller = await WaitForAsync(
                () => slow.Server.Hits("/bwc/win-x64.exe") > 0,
                TimeSpan.FromSeconds(5));
            Assert.IsTrue(slowReachedInstaller, "the delayed local installer response started");

            Task<Outcome<ReadyUpdate>> fastDownload = fastChecker.DownloadAsync(fastRequest, CancellationToken.None);
            bool fastReachedInstaller = await WaitForAsync(
                () => fast.Server.Hits("/bwc/win-x64.exe") > 0,
                TimeSpan.FromSeconds(5));
            Assert.IsTrue(fastReachedInstaller, "the independent installer response started");
            Assert.IsTrue(Directory.Exists(Path.Combine(stagingRoot, slowId)));
            Assert.IsTrue(Directory.Exists(Path.Combine(stagingRoot, fastId)));

            cancelSlow.Cancel();
            Outcome<ReadyUpdate> slowResult = await slowDownload;
            bool canceled = !slowResult.Ok && slowResult.Failure == UpdateFailure.Canceled;
            steps.Add(new Step("cancel: the delayed operation reports Canceled", canceled, slowResult.Detail));
            Assert.IsTrue(canceled, slowResult.Detail);

            // Model a helper killed after creating its receiptless operation folder, then run the same scoped cleanup
            // that the Hub uses after it has waited for that helper to exit.
            string abandonedSlowFolder = Path.Combine(stagingRoot, slowId);
            Directory.CreateDirectory(abandonedSlowFolder);
            File.WriteAllText(Path.Combine(abandonedSlowFolder, "partial.bin"), "partial");
            bool removedOnlySlow = StagingCleanup.DiscardOperation(stagingRoot, slowId)
                && !Directory.Exists(abandonedSlowFolder)
                && Directory.Exists(Path.Combine(stagingRoot, fastId));
            steps.Add(new Step("cleanup: only the canceled operation's receiptless folder is removed", removedOnlySlow, string.Empty));
            Assert.IsTrue(removedOnlySlow, "operation cleanup must leave the other live stage untouched");

            Outcome<ReadyUpdate> fastResult = await fastDownload;
            bool verified = fastResult.Ok
                && fastResult.Value!.FolderPath == Path.Combine(stagingRoot, fastId)
                && File.ReadAllBytes(fastResult.Value.InstallerPath).SequenceEqual(fastPayload.Bytes)
                && fastResult.Value.Receipt.Sha256 == fastPayload.Sha256;
            steps.Add(new Step("concurrent: the other download finishes installer verification and writes its receipt", verified, fastResult.Detail));
            Assert.IsTrue(verified, fastResult.Detail);
            Assert.IsFalse(Directory.Exists(abandonedSlowFolder));

            finished = true;
        }
        finally
        {
            WriteArtifact(steps, "cancel-ownership", finished);
        }
    }

    private sealed record Step(string Name, bool Pass, string Detail);

    private static async Task<bool> WaitForAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(25);
        }

        return condition();
    }

    private static void WriteArtifact(List<Step> steps, string name, bool finished)
    {
        var folder = Path.Combine(RepoPaths.Root(), "artifacts", "update-verifier");
        Directory.CreateDirectory(folder);
        var result = new
        {
            schema = 1,
            scenario = name == "result" ? "check-then-apply" : name,
            pass = finished && steps.All(step => step.Pass),
            steps = steps.Select(step => new { step.Name, step.Pass }),
        };
        File.WriteAllText(
            Path.Combine(folder, name + ".json"),
            JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }
}
