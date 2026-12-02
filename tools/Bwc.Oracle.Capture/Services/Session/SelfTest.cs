using System.Text.Json.Nodes;
using Bwc.Oracle.Capture;
using Bwc.Oracle.Capture.Gpedit.Probe;
using Bwc.Oracle.Capture.Gpedit.Session;
using Bwc.Oracle.Capture.Services;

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

        Case("the production capture parser writes every E/P/M/A/C effect as unmeasured without reading MMC", () =>
        {
            string[] arguments = ["services", "capture", "--groups", "E,P,M,A,C"];
            int commandResult = ServicesCommands.RunSandboxedSelfTest(repo, arguments);
            Expect(commandResult == 0, "the production command parser refused the fixed sandbox capture");

            string commandArtifacts = Path.Combine(output, "command");
            string[] files = Directory.GetFiles(commandArtifacts, "*.json", SearchOption.TopDirectoryOnly);
            Expect(files.Length == 1, "the sandbox command did not write exactly one artifact");
            JsonObject artifact = JsonNode.Parse(File.ReadAllText(files[0]))?.AsObject()
                ?? throw new InvalidOperationException("sandbox command artifact was not a JSON object");
            HashSet<string> expectedCases = ServicesCasesLE.ListCases
                .Concat(ServicesCasesPMAC.ListCases)
                .Select(description => description[..description.IndexOf(':')])
                .Where(name => name.StartsWith("E/", StringComparison.Ordinal)
                    || name.StartsWith("P/", StringComparison.Ordinal)
                    || name.StartsWith("M/", StringComparison.Ordinal)
                    || name.StartsWith("A/", StringComparison.Ordinal)
                    || name.StartsWith("C/", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            HashSet<string> actualCases = (artifact["unmeasured"] as JsonArray ?? new JsonArray())
                .OfType<JsonObject>()
                .Select(item => item["case"]?.GetValue<string>() ?? string.Empty)
                .ToHashSet(StringComparer.Ordinal);
            Expect(actualCases.SetEquals(expectedCases), "the command artifact did not contain every unmeasured E/P/M/A/C case");
            Expect(artifact["measuredCaseCount"]?.GetValue<int>() == 0, "sandbox command reported a measured service effect");
            Expect(artifact["sandboxedSelfTest"]?.GetValue<bool>() == true, "artifact did not prove sandbox mode");
            Expect(artifact["liveMmcObservation"]?.GetValue<string>() == "none", "sandbox command inspected a live MMC window");
            Expect(artifact["serviceControl"]?.GetValue<string>() == "none", "sandbox command enabled service control");
            Expect(artifact["mmc"] is null, "sandbox command attached live MMC metadata");

            int invalidArguments = ServicesCommands.RunSandboxedSelfTest(
                repo,
                "services",
                "capture",
                "--groups",
                "E,P,M,A,C",
                "--unexpected");
            Expect(invalidArguments == 2, "the production parser accepted an extra capture argument");
            Expect(Directory.GetFiles(commandArtifacts, "*.json", SearchOption.TopDirectoryOnly).Length == 1,
                "an invalid parser request produced another artifact");

            int listResult = ServicesCommands.RunSandboxedSelfTest(repo, "services", "capture", "--groups", "L");
            Expect(listResult == 0, "the production parser refused the fixed sandbox L shape case");
            JsonObject listArtifact = Directory.GetFiles(commandArtifacts, "*.json", SearchOption.TopDirectoryOnly)
                .Select(path => JsonNode.Parse(File.ReadAllText(path))?.AsObject())
                .Where(candidate => candidate is not null
                    && (candidate["groups"] as JsonArray)?.Any(group => group?.GetValue<string>() == "L") == true)
                .SingleOrDefault() ?? throw new InvalidOperationException("the sandbox L artifact was not written");
            Expect(listArtifact["sandboxedSelfTest"]?.GetValue<bool>() == true, "L shape case did not prove sandbox mode");
            Expect(listArtifact["liveMmcObservation"]?.GetValue<string>() == "none" && listArtifact["mmc"] is null,
                "sandbox L shape case inspected or identified a live MMC window");
            Expect(listArtifact["measuredCaseCount"]?.GetValue<int>() == 0 && listArtifact["serviceControl"]?.GetValue<string>() == "none",
                "sandbox L shape case reported a live measurement or service action");
            JsonObject list = listArtifact["L"]?.AsObject() ?? throw new InvalidOperationException("sandbox L artifact has no list shape");
            JsonObject win32 = list["win32"]?.AsObject() ?? throw new InvalidOperationException("sandbox L artifact has no bounded Win32 counts");
            Expect(win32["rowCount"]?.GetValue<int>() == 3 && win32["headerCount"]?.GetValue<int>() == 5,
                "sandbox L artifact did not retain only its row/header counts");
            string[] expectedHeaders = ["Name", "Description", "Status", "Startup Type", "Log On As"];
            string[] actualHeaders = (list["uiaHeaders"] as JsonArray ?? new JsonArray())
                .Select(header => header?.GetValue<string>() ?? string.Empty)
                .ToArray();
            Expect(actualHeaders.SequenceEqual(expectedHeaders), "sandbox L artifact did not retain exactly five fixed headers");
            Expect(!ContainsForbiddenListData(listArtifact), "sandbox L artifact contains a title, UIA tree/value, or dynamic list row");
        });

        Case("status and restore preserve fixed-path legacy manifest compatibility without trusting content", () =>
        {
            ServicesPaths paths = ServicesPaths.ForSandbox(repo, "compatibility");
            Directory.CreateDirectory(Path.GetDirectoryName(paths.ManifestPath)!);
            const string malformed = "{not-json-and-must-not-be-parsed}";
            File.WriteAllText(paths.ManifestPath, malformed);

            TextWriter originalOut = Console.Out;
            TextWriter originalError = Console.Error;
            using var capturedOut = new StringWriter();
            using var capturedError = new StringWriter();
            try
            {
                Console.SetOut(capturedOut);
                Console.SetError(capturedError);
                int status = ServicesCommands.RunSandboxedSelfTest(repo, "services", "status");
                Expect(status == 0 && capturedOut.ToString().Contains("present", StringComparison.OrdinalIgnoreCase),
                    "status did not report only fixed-path manifest presence");
                Expect(File.ReadAllText(paths.ManifestPath) == malformed, "status changed the legacy manifest");

                capturedOut.GetStringBuilder().Clear();
                capturedError.GetStringBuilder().Clear();
                int restore = ServicesCommands.RunSandboxedSelfTest(repo, "services", "restore");
                Expect(restore == 2 && capturedError.ToString().Contains("manual", StringComparison.OrdinalIgnoreCase),
                    "restore did not refuse with a manual recovery direction");
                Expect(File.ReadAllText(paths.ManifestPath) == malformed, "restore parsed, changed, or deleted the legacy manifest");

                File.Delete(paths.ManifestPath);
                capturedOut.GetStringBuilder().Clear();
                capturedError.GetStringBuilder().Clear();
                int emptyRestore = ServicesCommands.RunSandboxedSelfTest(repo, "services", "restore");
                Expect(emptyRestore == 0 && capturedOut.ToString().Contains("no legacy manifest", StringComparison.OrdinalIgnoreCase),
                    "restore without a fixed-path manifest did not report a no-op");
                Expect(!Directory.EnumerateFiles(Path.GetDirectoryName(paths.ManifestPath)!, "*", SearchOption.AllDirectories).Any(),
                    "compatibility restore wrote files into the sandbox backup directory");
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }
        });

        Case("manual UI policy rejects foreign windows and dynamic metadata", () =>
        {
            IntPtr main = (IntPtr)1;
            IntPtr nested = (IntPtr)2;
            IntPtr nestedOwner = (IntPtr)3;
            IntPtr unrelated = (IntPtr)4;
            IntPtr otherConsole = (IntPtr)5;
            IntPtr foreign = (IntPtr)6;
            IntPtr foreignOwner = (IntPtr)10;
            IntPtr cycleA = (IntPtr)7;
            IntPtr cycleB = (IntPtr)8;
            IntPtr secondOwned = (IntPtr)9;
            IntPtr foreignWindow = (IntPtr)12;
            var ownerMap = new Dictionary<IntPtr, IntPtr>
            {
                [nested] = nestedOwner,
                [nestedOwner] = main,
                [unrelated] = otherConsole,
                [otherConsole] = IntPtr.Zero,
                [foreign] = foreignOwner,
                [foreignOwner] = main,
                [cycleA] = cycleB,
                [cycleB] = cycleA,
                [secondOwned] = main,
                [foreignWindow] = main,
            };
            var foreignHandles = new HashSet<IntPtr> { foreignOwner, foreignWindow };
            var windows = new[]
            {
                new TestOwnerWindow(nested, nestedOwner, Visible: true),
                new TestOwnerWindow(unrelated, otherConsole, Visible: true),
                new TestOwnerWindow(foreign, foreignOwner, Visible: true),
                new TestOwnerWindow(cycleA, cycleB, Visible: true),
                new TestOwnerWindow((IntPtr)11, main, Visible: false),
                new TestOwnerWindow(foreignWindow, main, Visible: true),
            };
            IReadOnlyList<TestOwnerWindow> selected = ServicesDriver.FilterOwnedWindows(
                windows,
                item => item.Visible,
                item => item.Hwnd,
                item => item.Owner,
                main,
                handle => ownerMap.GetValueOrDefault(handle),
                handle => !foreignHandles.Contains(handle));
            Expect(selected.Select(item => item.Hwnd).SequenceEqual([nested]),
                "owner-chain selection included another console, a foreign owner, a cycle, or a hidden window");
            Expect(ServicesDriver.TryGetUniqueOwnedWindow(selected, out TestOwnerWindow? unique) && unique?.Hwnd == nested,
                "one exact owned window was not accepted");
            IReadOnlyList<TestOwnerWindow> ambiguous = ServicesDriver.FilterOwnedWindows(
                windows.Append(new TestOwnerWindow(secondOwned, main, Visible: true)),
                item => item.Visible,
                item => item.Hwnd,
                item => item.Owner,
                main,
                handle => ownerMap.GetValueOrDefault(handle),
                handle => !foreignHandles.Contains(handle));
            Expect(ambiguous.Count == 2 && !ServicesDriver.TryGetUniqueOwnedWindow(ambiguous, out _),
                "multiple exact-main-owned windows were not rejected as ambiguous");

            string[] classicPages = ["General", "Log On", "Recovery", "Dependencies"];
            Expect(ServicesDriver.HasExactClassicPageNames(classicPages), "the exact four classic page labels were rejected");
            Expect(ServicesDriver.HasExactClassicPageLayout(classicPages, 4), "the exact four-tab classic page layout was rejected");
            Expect(!ServicesDriver.HasExactClassicPageLayout(classicPages, 5), "a fifth unrecognized tab did not invalidate an exact classic-page claim");
            Expect(!ServicesDriver.HasExactClassicPageNames(["General", "Other 1", "Other 2", "Other 3"]),
                "four unrelated tab labels were reported as the four classic pages");
            Expect(!ServicesDriver.HasExactClassicPageNames(["General", "Log On", "Recovery", "Recovery"]),
                "a duplicate page label was accepted as a complete page set");
            Expect(ServicesDriver.SafeObservationLabel("TabItem", "General") == "General", "a fixed page label was not retained");
            Expect(ServicesDriver.SafeObservationLabel("Button", "Start") == "Start", "a fixed control label was not retained");
            Expect(ServicesDriver.SafeObservationLabel("Edit", "secret-target") is null,
                "an edit control name was retained");
            Expect(ServicesDriver.SafeObservationLabel("ListItem", "private service") is null,
                "a dynamic list item label was retained");

            JsonObject sanitized = ServicesDriver.SanitizeObservationMetadata(new JsonObject
            {
                ["type"] = "Edit",
                ["name"] = "secret-target",
                ["value"] = "machine.example",
                ["automationId"] = "dynamic-id",
                ["className"] = "Edit",
                ["enabled"] = true,
            });
            Expect(sanitized["name"] is null && sanitized["value"] is null && sanitized["automationId"] is null,
                "dynamic UIA name, value, or id escaped structural metadata filtering");
            Expect(sanitized["className"]?.GetValue<string>() == "Edit" && sanitized["enabled"]?.GetValue<bool>() == true,
                "safe structural metadata was discarded");

            string success = ServicesDriver.SummarizeManualPageObservationStatus(["P"], new JsonArray(
                new JsonObject { ["activePageControls"] = new JsonObject(), ["fixtureBinding"] = "none" }));
            string unavailable = ServicesDriver.SummarizeManualPageObservationStatus(["P"], new JsonArray(
                new JsonObject { ["observation"] = "unavailable", ["reason"] = "timeout" }));
            string mixed = ServicesDriver.SummarizeManualPageObservationStatus(["P"], new JsonArray(
                new JsonObject { ["activePageControls"] = new JsonObject(), ["fixtureBinding"] = "none" },
                new JsonObject { ["observation"] = "unavailable", ["reason"] = "timeout" }));
            Expect(success.Contains("successful=1; unavailable=0", StringComparison.Ordinal), "successful page observation was not counted");
            Expect(unavailable.Contains("successful=0; unavailable=1", StringComparison.Ordinal), "unavailable page observation was reported as successful");
            Expect(mixed.Contains("successful=1; unavailable=1", StringComparison.Ordinal), "mixed page observation status lost the failure count");
        });

        Case("manual Properties recognizes only a unique hidden MMCDataWindow sheet", () =>
        {
            IntPtr mainHwnd = (IntPtr)21;
            IntPtr dataHwnd = (IntPtr)22;
            IntPtr sheetHwnd = (IntPtr)23;
            IntPtr otherHwnd = (IntPtr)24;
            NativeRect mainRect = new() { Left = 0, Top = 0, Right = 1000, Bottom = 800 };
            WinInfo main = new(mainHwnd, "MMCMainFrame", string.Empty, true, IntPtr.Zero, mainRect);
            WinInfo dataWindow = new(dataHwnd, "MMCDataWindow", string.Empty, false, IntPtr.Zero, new NativeRect());
            WinInfo sheet = new(sheetHwnd, "#32770", string.Empty, true, dataHwnd, mainRect);
            var windows = new[] { main, dataWindow, sheet };
            var processWindows = new HashSet<IntPtr> { mainHwnd, dataHwnd, sheetHwnd, otherHwnd };
            var knownTabs = new HashSet<IntPtr> { sheetHwnd };

            bool Find(IReadOnlyList<WinInfo> candidates, out ServicesDriver.ManualPropertySheetCandidate? selected) =>
                ServicesDriver.TryFindIndirectManualPropertySheet(
                    candidates,
                    mainHwnd,
                    processWindows.Contains,
                    knownTabs.Contains,
                    out selected);

            Expect(Find(windows, out ServicesDriver.ManualPropertySheetCandidate? selected)
                && selected is not null
                && selected.Window.Hwnd == sheetHwnd
                && selected.Association == ServicesDriver.ManualPropertySheetAssociation.HiddenMmcDataWindow,
                "the unique same-process hidden MMCDataWindow sheet with known pages was not selected");
            JsonObject association = ServicesDriver.ManualPropertySheetAssociationMetadata(selected!.Association);
            Expect(association["association"]?.GetValue<string>() == "unique-hidden-MMCDataWindow-owner"
                && association["ownerChainVerified"] is null
                && association["title"] is null
                && association["name"] is null
                && association["value"] is null,
                "the indirect association was not recorded separately from an owner chain to the main frame");
            JsonObject directAssociation = ServicesDriver.ManualPropertySheetAssociationMetadata(ServicesDriver.ManualPropertySheetAssociation.MainOwnerChain);
            Expect(directAssociation["ownerChainVerified"]?.GetValue<bool>() == true,
                "the existing direct owner-chain claim was not preserved");

            knownTabs.Clear();
            Expect(!Find(windows, out _), "a sheet with unknown tabs was accepted");
            knownTabs.Add(sheetHwnd);

            WinInfo secondSheet = new(otherHwnd, "#32770", string.Empty, true, mainHwnd, mainRect);
            Expect(!Find(windows.Append(secondSheet).ToArray(), out _), "a competing direct-owned sheet did not make the indirect case ambiguous");
            WinInfo unrelatedSheet = new(otherHwnd, "#32770", string.Empty, true, IntPtr.Zero, mainRect);
            Expect(!Find(windows.Append(unrelatedSheet).ToArray(), out _), "another visible sheet did not make the indirect case ambiguous");
            WinInfo secondDataWindow = new(otherHwnd, "MMCDataWindow", string.Empty, false, IntPtr.Zero, new NativeRect());
            Expect(!Find(windows.Append(secondDataWindow).ToArray(), out _), "multiple MMCDataWindow windows were accepted");
            WinInfo visibleDataWindow = dataWindow with { Visible = true };
            Expect(!Find(new[] { main, visibleDataWindow, sheet }, out _), "a visible MMCDataWindow was accepted");
            WinInfo ownedDataWindow = dataWindow with { Owner = mainHwnd };
            Expect(!Find(new[] { main, ownedDataWindow, sheet }, out _), "an owned MMCDataWindow was accepted");
            WinInfo wrongSheetOwner = sheet with { Owner = mainHwnd };
            Expect(!Find(new[] { main, dataWindow, wrongSheetOwner }, out _), "a sheet not directly owned by MMCDataWindow was accepted");
            WinInfo secondMain = new(otherHwnd, "MMCMainFrame", string.Empty, true, IntPtr.Zero, mainRect);
            Expect(!Find(windows.Append(secondMain).ToArray(), out _), "multiple visible main frames were accepted");

            processWindows.Remove(dataHwnd);
            Expect(!Find(windows, out _), "a data window outside the verified MMC PID was accepted");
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

    private static bool ContainsForbiddenListData(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj.Any(entry => entry.Key is "title" or "name" or "value" or "uiaTree" or "children" or "rows" or "items")) return true;
            return obj.Any(entry => ContainsForbiddenListData(entry.Value));
        }
        if (node is JsonArray array) return array.Any(ContainsForbiddenListData);
        return false;
    }

    private sealed record TestOwnerWindow(IntPtr Hwnd, IntPtr Owner, bool Visible);

    private static void Expect(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
