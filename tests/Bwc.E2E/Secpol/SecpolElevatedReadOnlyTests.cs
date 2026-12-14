using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bwc.E2E.Controls;
using Bwc.E2E.Gpedit.Interop;
using Bwc.E2E.Harness;
using Bwc.E2E.Installer;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Independent, read-only comparison of the shipping account-policy page and local SAM values.</summary>
[TestClass]
public sealed class SecpolElevatedReadOnlyTests
{
    private const uint ErrorAccessDenied = 5;
    private static readonly string[] ShipAssemblies =
    [
        "BwcSecpol.dll",
        "Bwc.Secpol.dll",
        "Bwc.SecurityPolicy.dll",
        "Bwc.Gpo.dll",
        "Bwc.UI.dll",
        "Bwc.Core.dll",
    ];

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
    };

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("Elevated")]
    [TestCategory("E2EOnly")]
    public void SecpolElevated_ReadOnlyShippingAccountPolicyMatchesNative()
    {
        E2EConfig config = GuiGate.Config;
        int checkStart = E2EResults.CheckCount;
        bool elevated = MachineNative.IsCurrentProcessElevated();
        if (!elevated)
        {
            Assert.Inconclusive("This read-only Secpol case runs only through the already elevated E2E runner.");
        }

        string hostFlavorProblem = HostFlavorProblem(config);
        E2EResults.Record(
            "secpol.elevated.host-flavor",
            hostFlavorProblem.Length == 0,
            hostFlavorProblem.Length == 0
                ? $"The elevated test host and its Secpol app head are E2E flavor in '{config.PublishDir}'."
                : hostFlavorProblem);

        string shipDirectory = InteropShip.PublishDir();
        string shipExe = Path.Combine(shipDirectory, "BwcSecpol.exe");
        string shipMetadataProblem = ShipFlavorProblem(shipDirectory, shipExe);
        string[] hostFlavorEvidence = ReadFlavorEvidence(config.PublishDir);
        string[] shipFlavorEvidence = ReadFlavorEvidence(shipDirectory);
        E2EResults.Record(
            "secpol.elevated.shipping-publish",
            shipMetadataProblem.Length == 0,
            shipMetadataProblem.Length == 0
                ? $"The target is the verified ship application '{shipExe}'."
                : shipMetadataProblem);

        string[] fixtureEnvironmentVariables = Environment.GetEnvironmentVariables().Keys
            .OfType<string>()
            .Where(name => name.StartsWith("BWC_E2E_SECPOL_", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        bool noFixtureEnvironment = fixtureEnvironmentVariables.Length == 0;
        E2EResults.Record(
            "secpol.elevated.no-fixture-environment",
            noFixtureEnvironment,
            noFixtureEnvironment
                ? "No Security Policy fixture selector is present in the elevated test process."
                : $"Refused to launch the app because fixture selector names are present: {string.Join(", ", fixtureEnvironmentVariables)}.");

        bool runnerGateHeld = GuiGate.IsHeld;
        E2EResults.Record(
            "secpol.elevated.runner-guard-active",
            runnerGateHeld,
            runnerGateHeld
                ? "The assembly-level serialized runner guard is active; this case also uses its GPO snapshot implementation."
                : "The assembly-level GUI runner guard is not active.");

        GpoGuard.Snapshot? before = null;
        GpoGuard.Snapshot? after = null;
        string? beforeError = null;
        string? afterError = null;
        NativeReadResult? passwordRead = null;
        NativeReadResult? lockoutRead = null;
        var rows = new List<DisplayedRow>();
        string? applicationError = null;
        SecpolRun? run = null;

        try
        {
            before = TryCaptureGpo(out beforeError);
            bool baselineComplete = before is not null && IsCompleteSnapshot(before);
            E2EResults.Record(
                "secpol.elevated.gpo-baseline",
                baselineComplete,
                baselineComplete
                    ? $"Captured {before!.Entries.Count} entries from the real GPO root; SHA-256 tree digest {before.Digest}."
                    : $"The real GPO baseline is incomplete: {beforeError ?? DescribeUnreadable(before)}.");

            bool prerequisitesPassed = hostFlavorProblem.Length == 0 &&
                shipMetadataProblem.Length == 0 &&
                noFixtureEnvironment &&
                runnerGateHeld &&
                baselineComplete;
            if (prerequisitesPassed)
            {
                passwordRead = ReadModals(level: 0, fieldCount: 5);
                lockoutRead = ReadModals(level: 3, fieldCount: 3);
                run = SecpolRun.OpenShipping(shipExe, config.DataRootFor("secpol-elevated-readonly"));

                ComparePasswordPage(run, passwordRead, rows);
                CompareLockoutPage(run, lockoutRead, rows);
                E2EResults.Record(
                    "secpol.elevated.read-only-controls",
                    !run.HasEnabledApplyButton(),
                    "No enabled Apply action was exposed on the shipping account-policy pages; this case opens no properties sheet and invokes no apply API.");
            }
            else
            {
                applicationError = "The app was not launched because one or more flavor, fixture, runner, or GPO-baseline checks failed.";
            }
        }
        catch (Exception error)
        {
            applicationError = $"{error.GetType().Name}: {error.Message}";
            E2EResults.Record("secpol.elevated.execution", false, applicationError);
        }
        finally
        {
            try
            {
                run?.Dispose();
            }
            catch (Exception error)
            {
                E2EResults.Record("secpol.elevated.application-close", false, $"{error.GetType().Name}: {error.Message}");
            }
            after = TryCaptureGpo(out afterError);
            IReadOnlyList<string> changes = before is not null && after is not null
                ? GpoGuard.Compare(before, after)
                : ["before or after snapshot unavailable"];
            bool unchanged = before is not null && after is not null &&
                IsCompleteSnapshot(before) && IsCompleteSnapshot(after) &&
                changes.Count == 0 && string.Equals(before.Digest, after.Digest, StringComparison.Ordinal);
            E2EResults.Record(
                "secpol.elevated.gpo-digest-unchanged",
                unchanged,
                unchanged
                    ? $"The real GPO tree stayed unchanged: {before!.Digest} ({before.Entries.Count} entries)."
                    : $"The real GPO digest was not proven unchanged. Before='{before?.Digest ?? beforeError}', after='{after?.Digest ?? afterError}', differences=[{string.Join("; ", changes)}].");

            var report = new ReadOnlyReport(
                SchemaVersion: 1,
                RunId: config.RunId,
                StartedUtc: config.StartedUtc,
                CompletedUtc: DateTimeOffset.UtcNow,
                HostFlavor: config.Flavor,
                HostPublishDirectory: config.PublishDir,
                HostFlavorProblem: hostFlavorProblem,
                HostAssemblyFlavorMetadata: hostFlavorEvidence,
                ShipPublishDirectory: shipDirectory,
                ShipExecutable: shipExe,
                ExpectedShipFlavor: "ship",
                ShipFlavorProblem: shipMetadataProblem,
                ShipAssemblyFlavorMetadata: shipFlavorEvidence,
                ElevatedToken: elevated,
                FixtureEnvironmentVariables: fixtureEnvironmentVariables,
                RunnerGuardHeld: runnerGateHeld,
                PasswordPolicyNativeRead: passwordRead,
                LockoutPolicyNativeRead: lockoutRead,
                DisplayedRows: rows.ToArray(),
                GpoBefore: ToEvidence(before),
                GpoAfter: ToEvidence(after),
                GpoDifferences: changes.ToArray(),
                PolicyWriteAttempts: 0,
                ElevationAttempts: 0,
                MarkerInspected: false,
                ScheduledTaskOperations: 0,
                ProviderApplyInvoked: false,
                ApplicationError: applicationError);
            string reportPath = WriteReport(config, report);
            E2EResults.Record(
                "secpol.elevated.report-written",
                reportPath.Length > 0,
                reportPath.Length > 0 ? $"Wrote the read-only preflight report to '{reportPath}'." : "The read-only preflight report could not be written.");

            E2EResults.Note(
                "secpol.elevated.actions",
                "policyWriteAttempts=0; elevationAttempts=0; markerInspected=false; scheduledTaskOperations=0; providerApplyInvoked=false.");
            E2EResults.Record(
                "secpol.elevated.no-policy-writes",
                true,
                "Attempted policy writes=0. The case contains no Apply call, policy save, marker access, elevation request, or scheduled-task operation.");
        }

        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"Elevated Security Policy preflight failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private static void ComparePasswordPage(SecpolRun run, NativeReadResult native, List<DisplayedRow> observations)
    {
        string[] captions = [
            "Enforce password history",
            "Maximum password age",
            "Minimum password age",
            "Minimum password length",
        ];
        string[] pageRows = [
            "Enforce password history",
            "Maximum password age",
            "Minimum password age",
            "Minimum password length",
            "Minimum password length audit",
            "Password must meet complexity requirements",
            "Relax minimum password length limits",
            "Store passwords using reversible encryption",
        ];
        bool pageOpened = run.OpenPasswordPolicy() &&
            run.WaitForRows(pageRows, TimeSpan.FromSeconds(10));
        E2EResults.Record(
            "secpol.elevated.password-page",
            pageOpened,
            $"Password Policy opened={pageOpened}; title='{run.PageTitle}', page status='{run.PageStatus}'; rows=[{string.Join(" | ", run.ListRows())}].");
        if (!pageOpened)
        {
            return;
        }

        bool valuesSettled = WaitForEffectiveRows(run, captions, native, TimeSpan.FromSeconds(12));
        E2EResults.Record(
            "secpol.elevated.password-effective-read-settled",
            valuesSettled,
            $"Password Policy effective cells reached a settled value or typed error; page status='{run.PageStatus}'.");

        bool headers = run.HeaderNames().Contains("Effective", StringComparer.Ordinal) &&
            run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal);
        E2EResults.Record("secpol.elevated.password-source-columns", headers, $"Headers=[{string.Join(" | ", run.HeaderNames())}].");
        CompareRows(
            run,
            "password",
            native,
            [
                new RowMapping("Enforce password history", 4, FormatInteger),
                new RowMapping("Maximum password age", 1, FormatPasswordMaximumAge),
                new RowMapping("Minimum password age", 2, FormatDuration),
                new RowMapping("Minimum password length", 0, FormatInteger),
            ],
            observations);
        E2EResults.Record(
            "secpol.elevated.password-no-apply",
            !run.HasEnabledApplyButton(),
            "Password Policy has no enabled Apply action.");
    }

    private static void CompareLockoutPage(SecpolRun run, NativeReadResult native, List<DisplayedRow> observations)
    {
        string[] captions = [
            "Account lockout duration",
            "Account lockout threshold",
            "Reset account lockout counter after",
        ];
        string[] pageRows = [
            "Account lockout duration",
            "Account lockout threshold",
            "Allow Administrator account lockout",
            "Reset account lockout counter after",
        ];
        bool pageOpened = run.OpenLockoutPolicy() &&
            run.WaitForRows(pageRows, TimeSpan.FromSeconds(10));
        E2EResults.Record(
            "secpol.elevated.lockout-page",
            pageOpened,
            $"Account Lockout Policy opened={pageOpened}; title='{run.PageTitle}', page status='{run.PageStatus}'; rows=[{string.Join(" | ", run.ListRows())}].");
        if (!pageOpened)
        {
            return;
        }

        bool valuesSettled = WaitForEffectiveRows(run, captions, native, TimeSpan.FromSeconds(12));
        E2EResults.Record(
            "secpol.elevated.lockout-effective-read-settled",
            valuesSettled,
            $"Account Lockout Policy effective cells reached a settled value or typed error; page status='{run.PageStatus}'.");

        bool headers = run.HeaderNames().Contains("Effective", StringComparer.Ordinal) &&
            run.HeaderNames().Contains("Local GPO override", StringComparer.Ordinal);
        E2EResults.Record("secpol.elevated.lockout-source-columns", headers, $"Headers=[{string.Join(" | ", run.HeaderNames())}].");
        CompareRows(
            run,
            "lockout",
            native,
            [
                new RowMapping("Account lockout duration", 0, FormatLockoutDuration),
                new RowMapping("Account lockout threshold", 2, FormatInteger),
                new RowMapping("Reset account lockout counter after", 1, FormatDuration),
            ],
            observations);
        E2EResults.Record(
            "secpol.elevated.lockout-no-apply",
            !run.HasEnabledApplyButton(),
            "Account Lockout Policy has no enabled Apply action.");
    }

    private static void CompareRows(
        SecpolRun run,
        string family,
        NativeReadResult native,
        IReadOnlyList<RowMapping> mappings,
        List<DisplayedRow> observations)
    {
        string pageStatus = run.PageStatus;
        string outcome = native.Available ? "Available" : native.AccessDenied ? "AccessDenied" : "NativeFailure";
        string nativeNotes =
            $"NetUserModalsGet(level {native.Level}) outcome={outcome}, status={native.Status?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}, buffer release={native.BufferReleaseStatus?.ToString(CultureInfo.InvariantCulture) ?? "not-applicable"}, error='{native.Error ?? string.Empty}'.";
        if (native.Available || native.AccessDenied)
        {
            E2EResults.Record($"secpol.elevated.{family}.native-outcome", true, nativeNotes);
        }
        else
        {
            E2EResults.Note($"secpol.elevated.{family}.native-outcome-unverified", nativeNotes);
        }

        foreach (RowMapping mapping in mappings)
        {
            string configured = run.ListCellValue(mapping.Caption, 1);
            string effective = run.ListCellValue(mapping.Caption, 2);
            string status = run.ListCellValue(mapping.Caption, 3);
            string expected = native.Available && mapping.NativeIndex < native.Values.Length
                ? mapping.Format(native.Values[mapping.NativeIndex])
                : string.Empty;

            bool? match;
            string comparison;
            if (native.Available)
            {
                match = string.Equals(expected, effective, StringComparison.Ordinal);
                comparison = match.Value ? "Native value matches the Effective cell." : "Native value does not match the Effective cell.";
                E2EResults.Record(
                    $"secpol.elevated.{family}.{Slug(mapping.Caption)}",
                    match.Value,
                    $"Configured='{configured}', Effective='{effective}', native expected='{expected}', native status={native.Status}; {comparison}");
            }
            else if (native.AccessDenied)
            {
                match = ShowsDenial(effective, status);
                comparison = match.Value
                    ? "Win32 access denied is presented as a typed denial."
                    : "NetUserModalsGet returned Win32 access denied, but the UI did not present a typed denial.";
                E2EResults.Record(
                    $"secpol.elevated.{family}.{Slug(mapping.Caption)}.typed-denial",
                    match.Value,
                    $"Configured='{configured}', Effective='{effective}', row status='{status}', native status={native.Status}; {comparison}");
            }
            else
            {
                bool unavailable = ShowsUnavailableValue(effective, status);
                match = null;
                comparison = unavailable
                    ? "The failed native read remains unavailable in the UI; parity is unverified and this row is not compared."
                    : "The failed native read was not presented as an unavailable value.";
                E2EResults.Record(
                    $"secpol.elevated.{family}.{Slug(mapping.Caption)}.native-error-visible",
                    unavailable,
                    $"Configured='{configured}', Effective='{effective}', row status='{status}', native status={native.Status}; {comparison}");
                E2EResults.Note(
                    $"secpol.elevated.{family}.{Slug(mapping.Caption)}.unverified",
                    $"No value comparison was possible because NetUserModalsGet returned {native.Outcome} (status {native.Status?.ToString(CultureInfo.InvariantCulture) ?? "unavailable"}).");
            }

            observations.Add(new DisplayedRow(
                Family: family,
                Caption: mapping.Caption,
                Configured: configured,
                Effective: effective,
                RowStatus: status,
                PageStatus: pageStatus,
                NativeStatus: native.Status,
                NativeOutcome: outcome,
                NativeExpectedValue: expected,
                Compared: native.Available || native.AccessDenied,
                Matches: match));
        }
    }

    private static bool WaitForEffectiveRows(
        SecpolRun run,
        IReadOnlyList<string> captions,
        NativeReadResult native,
        TimeSpan timeout) =>
        ControlTestSupport.WaitUntil(
            () => captions.All(caption =>
            {
                string effective = run.ListCellValue(caption, 2);
                string status = run.ListCellValue(caption, 3);
                if (native.Available)
                {
                    return IsSettledValue(effective);
                }

                return native.AccessDenied
                    ? ShowsDenial(effective, status)
                    : ShowsUnavailableValue(effective, status);
            }),
            timeout);

    private static bool IsSettledValue(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !value.Equals("Unknown", StringComparison.OrdinalIgnoreCase) &&
        !value.Equals("Unavailable", StringComparison.OrdinalIgnoreCase) &&
        !value.Equals("Read failed", StringComparison.OrdinalIgnoreCase) &&
        !value.Equals("Loading", StringComparison.OrdinalIgnoreCase);

    private static bool ShowsDenial(string effective, string rowStatus) =>
        Contains(effective, "denied") || Contains(rowStatus, "denied");

    private static bool ShowsUnavailableValue(string effective, string rowStatus) =>
        IsUnavailable(effective) || IsUnavailable(rowStatus);

    private static bool IsUnavailable(string value) =>
        Contains(value, "unknown") || Contains(value, "unavailable") || Contains(value, "read failed") ||
        Contains(value, "failed") || Contains(value, "unsupported") || Contains(value, "not applicable");

    private static bool Contains(string value, string part) =>
        value.Contains(part, StringComparison.OrdinalIgnoreCase);

    private static string FormatInteger(uint value) => value.ToString(CultureInfo.CurrentCulture);

    private static string FormatPasswordMaximumAge(uint seconds) =>
        seconds == uint.MaxValue ? "Forever" : FormatDuration(seconds);

    private static string FormatLockoutDuration(uint seconds) =>
        seconds is 0 or uint.MaxValue ? "Until an administrator unlocks the account" : FormatDuration(seconds);

    private static string FormatDuration(uint seconds) => TimeSpan.FromSeconds(seconds).ToString("g", CultureInfo.CurrentCulture);

    internal static NativeReadResult ReadModals(uint level, int fieldCount)
    {
        IntPtr buffer = IntPtr.Zero;
        uint status;
        try
        {
            status = NetUserModalsGet(null, level, out buffer);
        }
        catch (DllNotFoundException error)
        {
            return new NativeReadResult(level, null, null, [], "Netapi32Unavailable", error.GetType().Name);
        }
        catch (EntryPointNotFoundException error)
        {
            return new NativeReadResult(level, null, null, [], "EntryPointUnavailable", error.GetType().Name);
        }

        uint? releaseStatus = null;
        if (status != 0)
        {
            if (buffer != IntPtr.Zero)
            {
                releaseStatus = NetApiBufferFree(buffer);
            }

            return new NativeReadResult(
                level,
                status,
                releaseStatus,
                [],
                status == ErrorAccessDenied ? "AccessDenied" : "NativeStatus",
                null);
        }

        if (buffer == IntPtr.Zero)
        {
            return new NativeReadResult(level, status, null, [], "UnexpectedNullBuffer", null);
        }

        uint[] values;
        string? decodeError = null;
        try
        {
            values = Enumerable.Range(0, fieldCount)
                .Select(index => unchecked((uint)Marshal.ReadInt32(buffer, index * sizeof(uint))))
                .ToArray();
        }
        catch (Exception error)
        {
            values = [];
            decodeError = $"StructureDecodeFailed:{error.GetType().Name}";
        }
        finally
        {
            releaseStatus = NetApiBufferFree(buffer);
        }

        string? failure = decodeError ?? (releaseStatus == 0 ? null : "BufferReleaseFailed");
        return new NativeReadResult(
            level,
            status,
            releaseStatus,
            values,
            failure ?? "Success",
            decodeError);
    }

    internal static string HostFlavorProblem(E2EConfig config)
    {
        if (!string.Equals(config.Flavor, "e2e", StringComparison.OrdinalIgnoreCase))
        {
            return $"The elevated test host flavor is '{config.Flavor}', expected e2e.";
        }

        string? e2eProblem = FlavorMetadata.E2EProblem(config.PublishDir);
        if (e2eProblem is not null)
        {
            return $"The E2E test publish is not fully verified: {e2eProblem}.";
        }

        foreach (string assembly in ShipAssemblies)
        {
            string assemblyProblem = AssemblyFlavorProblem(Path.Combine(config.PublishDir, assembly), "E2E");
            if (assemblyProblem.Length > 0)
            {
                return assemblyProblem;
            }
        }

        return string.Empty;
    }

    internal static string ShipFlavorProblem(string publishDirectory, string exePath)
    {
        if (!File.Exists(exePath))
        {
            return $"The shipping Security Policy executable is missing: '{exePath}'.";
        }

        foreach (string assembly in ShipAssemblies)
        {
            string problem = AssemblyFlavorProblem(Path.Combine(publishDirectory, assembly), "ship");
            if (problem.Length > 0)
            {
                return problem;
            }
        }

        return string.Empty;
    }

    private static string AssemblyFlavorProblem(string path, string expected)
    {
        if (!File.Exists(path))
        {
            return $"Required assembly '{path}' is missing.";
        }

        IReadOnlyList<string> values;
        try
        {
            values = FlavorMetadata.ReadValues(path);
        }
        catch (Exception error) when (error is BadImageFormatException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return $"Assembly flavor metadata could not be read from '{path}' ({error.GetType().Name}).";
        }

        return values.Count == 1 && string.Equals(values[0], expected, StringComparison.Ordinal)
            ? string.Empty
            : $"Assembly '{path}' declares {FlavorMetadata.AttributeName}=[{string.Join(", ", values)}], expected exactly '{expected}'.";
    }

    internal static string[] ReadFlavorEvidence(string publishDirectory) => ShipAssemblies
        .Select(assembly =>
        {
            string path = Path.Combine(publishDirectory, assembly);
            if (!File.Exists(path))
            {
                return $"{assembly}=missing";
            }

            try
            {
                IReadOnlyList<string> values = FlavorMetadata.ReadValues(path);
                return $"{assembly}={string.Join(",", values)}";
            }
            catch (Exception error) when (error is BadImageFormatException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return $"{assembly}=unreadable:{error.GetType().Name}";
            }
        })
        .ToArray();

    internal static GpoGuard.Snapshot? TryCaptureGpo(out string? error)
    {
        try
        {
            error = null;
            return GpoGuard.Capture(GpoGuard.RealRoot);
        }
        catch (Exception exception)
        {
            error = $"{exception.GetType().Name}: {exception.Message}";
            return null;
        }
    }

    internal static bool IsCompleteSnapshot(GpoGuard.Snapshot snapshot) =>
        !snapshot.Entries.Any(entry => entry.Kind.StartsWith("unreadable:", StringComparison.Ordinal));

    private static string DescribeUnreadable(GpoGuard.Snapshot? snapshot)
    {
        if (snapshot is null)
        {
            return "no snapshot is available";
        }

        string[] entries = snapshot.Entries
            .Where(entry => entry.Kind.StartsWith("unreadable:", StringComparison.Ordinal))
            .Select(entry => $"{entry.Path} ({entry.Kind})")
            .Take(8)
            .ToArray();
        return entries.Length == 0 ? "snapshot is unavailable" : string.Join("; ", entries);
    }

    private static GpoEvidence? ToEvidence(GpoGuard.Snapshot? snapshot) => snapshot is null
        ? null
        : new GpoEvidence(
            snapshot.Root,
            snapshot.Exists,
            snapshot.Entries.Count,
            snapshot.Digest,
            snapshot.Entries.Count(entry => entry.Kind.StartsWith("unreadable:", StringComparison.Ordinal)));

    private static string WriteReport(E2EConfig config, ReadOnlyReport report)
    {
        string directory = Path.Combine(config.ArtifactsDir, "secpol-elevated-readonly");
        string path = Path.Combine(directory, $"{config.RunId}.json");
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions) + Environment.NewLine);
            return path;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return string.Empty;
        }
    }

    private static string Slug(string caption) =>
        string.Concat(caption.Select(character => char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-'))
            .Trim('-');

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint NetUserModalsGet(string? serverName, uint level, out IntPtr buffer);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("netapi32.dll", ExactSpelling = true)]
    private static extern uint NetApiBufferFree(IntPtr buffer);

    private sealed record RowMapping(string Caption, int NativeIndex, Func<uint, string> Format);

    internal sealed record NativeReadResult(
        uint Level,
        uint? Status,
        uint? BufferReleaseStatus,
        uint[] Values,
        string Outcome,
        string? Error)
    {
        public bool Available => Status == 0 && BufferReleaseStatus == 0 && Error is null && Values.Length > 0;

        public bool AccessDenied => Status == ErrorAccessDenied && BufferReleaseStatus is null or 0;
    }

    private sealed record DisplayedRow(
        string Family,
        string Caption,
        string Configured,
        string Effective,
        string RowStatus,
        string PageStatus,
        uint? NativeStatus,
        string NativeOutcome,
        string NativeExpectedValue,
        bool Compared,
        bool? Matches);

    private sealed record GpoEvidence(string Root, bool Exists, int EntryCount, string Digest, int UnreadableEntryCount);

    private sealed record ReadOnlyReport(
        int SchemaVersion,
        string RunId,
        DateTimeOffset StartedUtc,
        DateTimeOffset CompletedUtc,
        string HostFlavor,
        string HostPublishDirectory,
        string HostFlavorProblem,
        string[] HostAssemblyFlavorMetadata,
        string ShipPublishDirectory,
        string ShipExecutable,
        string ExpectedShipFlavor,
        string ShipFlavorProblem,
        string[] ShipAssemblyFlavorMetadata,
        bool ElevatedToken,
        string[] FixtureEnvironmentVariables,
        bool RunnerGuardHeld,
        NativeReadResult? PasswordPolicyNativeRead,
        NativeReadResult? LockoutPolicyNativeRead,
        DisplayedRow[] DisplayedRows,
        GpoEvidence? GpoBefore,
        GpoEvidence? GpoAfter,
        string[] GpoDifferences,
        int PolicyWriteAttempts,
        int ElevationAttempts,
        bool MarkerInspected,
        int ScheduledTaskOperations,
        bool ProviderApplyInvoked,
        string? ApplicationError);
}
