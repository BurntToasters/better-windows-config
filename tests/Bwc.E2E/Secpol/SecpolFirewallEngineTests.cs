#if !BWC_E2E
using System.Collections.Immutable;
using Bwc.E2E.Harness;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// The write path of the shipped firewall engine against <see cref="InMemoryFirewallStore"/>: what is sent, what is
/// verified, when the policy refresh is requested, and what the result says (F96 to F114 in
/// docs/failure-modes/secpol-firewall.md). The E2E flavor has no write path, so these tests exist in the ship flavor
/// only. They write nothing outside the process. The real store is covered by the elevated live-save case.
/// </summary>
[TestClass]
public sealed class SecpolFirewallEngineTests
{
    private const SecurityPolicyFamily Firewall = SecurityPolicyFamily.Firewall;
    private const string RefreshOperation = "RefreshLocalPolicy";

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_WriteRequestsOneRefresh()
    {
        int start = E2EResults.CheckCount;
        (string Name, SecurityPolicyFamily Family, int Writes, Func<InMemoryFirewallStore, SecurityPolicyEntryChange[]> Changes)[] cases =
        [
            ("create", Firewall, 2, _ => [Create(Draft())]),
            ("two-creates", Firewall, 4, _ => [Create(Draft("One")), Create(Draft("Two"))]),
            ("edit-with-enable", Firewall, 2, store => [Set(store.Rules[0], "enabled", true), Set(store.Rules[0], "description", "Changed")]),
            ("delete", Firewall, 1, store => [new SecurityPolicyRemoveValueChange(IdentityEntry(store.Rules[0]))]),
            ("two-profiles", Firewall, 2, _ => [Profile("Domain", true), Profile("Public", false)]),
            ("connection-description", SecurityPolicyFamily.ConnectionSecurity, 1, store =>
                [new SecurityPolicySetValueChange(DescriptionEntry(store.ConnectionRules[0]), new SecurityPolicyStringValue("Changed"))]),
        ];
        foreach (var item in cases)
        {
            InMemoryFirewallStore store = Seeded();
            SecurityPolicyApplyResult result = await ApplyAsync(store, item.Family, item.Changes(store));
            Check(
                $"refresh.{item.Name}",
                result is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true, Error: null } && store.Writes == item.Writes &&
                    store.Refreshes == 1 && store.Log[^1] == InMemoryFirewallStore.RefreshEntry &&
                    Operation(result, RefreshOperation) == SecurityPolicyOperationStatus.Completed &&
                    !FirewallPolicyProvider.IsSavedButNotRefreshed(result),
                $"{Describe(result)}; log=[{string.Join(", ", store.Log)}]");
        }

        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_NoWriteRequestsNoRefresh()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        store.Profiles["Domain"][0] = 1;
        await Expect("unchanged-profile", store, SecurityPolicyApplyStatus.NoOp, [Profile("Domain", true)]);

        store = Seeded();
        await Expect("refused-value", store, SecurityPolicyApplyStatus.ValidationRefused, [Set(store.Rules[0], "protocol", "300")]);
        await Expect("no-change", Seeded(), SecurityPolicyApplyStatus.NoOp, []);

        store = Seeded();
        SecurityPolicyFamilySnapshot old = await ReadAsync(store, Firewall);
        store.Rules[0].Description = "Changed by someone else";
        SecurityPolicyApplyResult stale = await ApplyAsync(store, Firewall, [Set(store.Rules[0], "action", new SecurityPolicyEnumValue("allow"))], old);
        ExpectResult("stale", store, SecurityPolicyApplyStatus.StaleRevision, stale);

        store = Seeded();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        SecurityPolicyApplyResult before = await store.Provider(Firewall).ApplyAsync(
            new SecurityPolicyChangeSet(Firewall, SecurityPolicyTarget.LocalMachine, old.Revision, [Create(Draft())]), cancelled.Token);
        ExpectResult("cancelled-before", store, SecurityPolicyApplyStatus.Cancelled, before);

        store = Seeded();
        store.FailWriteNumber = 1;
        store.WriteError = new UnauthorizedAccessException("Denied.");
        await Expect("access-denied", store, SecurityPolicyApplyStatus.AccessDenied, [Create(Draft())]);
        AssertChecks(start);

        async Task Expect(string name, InMemoryFirewallStore target, SecurityPolicyApplyStatus status, SecurityPolicyEntryChange[] changes) =>
            ExpectResult(name, target, status, await ApplyAsync(target, Firewall, changes));

        static void ExpectResult(string name, InMemoryFirewallStore target, SecurityPolicyApplyStatus status, SecurityPolicyApplyResult result) =>
            Check($"no-refresh.{name}", result.Status == status && !result.Wrote && target.Log.Count == 0 &&
                    !FirewallPolicyProvider.IsSavedButNotRefreshed(result),
                $"{Describe(result)}; log=[{string.Join(", ", target.Log)}]");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_PartialWriteStillRefreshesOnce()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        store.FailWriteNumber = 3;
        SecurityPolicyApplyResult partial = await ApplyAsync(store, Firewall, [Create(Draft("One")), Create(Draft("Two"))]);
        Check("partial.refreshes", partial is { Status: SecurityPolicyApplyStatus.PartialFailure, Wrote: true } && store.Refreshes == 1 &&
                partial.Error?.Operation == "ApplyLocalFirewallRule" && !FirewallPolicyProvider.IsSavedButNotRefreshed(partial),
            $"{Describe(partial)}; log=[{string.Join(", ", store.Log)}]");
        Check("partial.returns-current-state", HasDisplayName(partial, "One") && !HasDisplayName(partial, "Two"), Describe(partial));

        store = Seeded();
        store.FailWriteNumber = 3;
        store.RefreshError = 5;
        SecurityPolicyApplyResult both = await ApplyAsync(store, Firewall, [Create(Draft("One")), Create(Draft("Two"))]);
        Check("partial.write-error-stays-first", both.Error?.Operation == "ApplyLocalFirewallRule" && both.Status == SecurityPolicyApplyStatus.PartialFailure &&
                Operation(both, RefreshOperation) == SecurityPolicyOperationStatus.Failed && !FirewallPolicyProvider.IsSavedButNotRefreshed(both),
            Describe(both));

        store = Seeded();
        using var cancel = new CancellationTokenSource();
        store.AfterWrite = cancel.Cancel;
        SecurityPolicyFamilySnapshot snapshot = await ReadAsync(store, Firewall);
        SecurityPolicyApplyResult cancelled = await store.Provider(Firewall).ApplyAsync(
            new SecurityPolicyChangeSet(Firewall, SecurityPolicyTarget.LocalMachine, snapshot.Revision, [Profile("Domain", true), Profile("Public", true)]),
            cancel.Token);
        Check("cancelled-after-write.refreshes", cancelled is { Status: SecurityPolicyApplyStatus.Cancelled, Wrote: true } && store.Writes == 1 && store.Refreshes == 1,
            $"{Describe(cancelled)}; log=[{string.Join(", ", store.Log)}]");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_RefreshFailureKeepsTheSave()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        store.RefreshError = 5;
        SecurityPolicyApplyResult result = await ApplyAsync(store, Firewall, [Create(Draft("Saved rule"))]);
        Check("refresh-failure.saved", result is { Status: SecurityPolicyApplyStatus.PartialFailure, Wrote: true, Validation.IsValid: true } &&
                store.Rules.Any(rule => rule.DisplayName == "Saved rule") && HasDisplayName(result, "Saved rule"),
            Describe(result));
        Check("refresh-failure.steps", Operation(result, "CreateLocalFirewallRule") == SecurityPolicyOperationStatus.Completed &&
                Operation(result, "VerifyLocalFirewallRuleEdit") == SecurityPolicyOperationStatus.Completed &&
                Operation(result, RefreshOperation) == SecurityPolicyOperationStatus.Failed,
            Describe(result));
        Check("refresh-failure.named", FirewallPolicyProvider.IsSavedButNotRefreshed(result) && result.Error?.Operation == RefreshOperation &&
                result.Error.NativeErrorCode == new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, "5") && store.Refreshes == 1,
            Describe(result));
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_SessionCloseErrorKeepsTheResult()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        store.CloseFails = true;
        SecurityPolicyFamilySnapshot read = await ReadAsync(store, Firewall);
        Check("close-error.read", read.Entries.Any(entry => entry.EntryId == IdentityEntry(store.Rules[0])), $"entries={read.Entries.Length}");
        string observed;
        bool pass = false;
        try
        {
            SecurityPolicyApplyResult result = await ApplyAsync(store, Firewall, [Create(Draft())], read);
            pass = result.Status == SecurityPolicyApplyStatus.Complete && store.Refreshes == 1;
            observed = Describe(result);
        }
        catch (InvalidOperationException error)
        {
            observed = "The apply threw: " + error.Message;
        }

        Check("close-error.apply", pass && store.OpenSessions == 0, $"{observed}; log=[{string.Join(", ", store.Log)}]");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_EffectiveValuesDoNotMakeAnEditStale()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        SecurityPolicyFamilySnapshot snapshot = await ReadAsync(store, Firewall);
        store.ActiveProfiles["Domain"][0] = 0;
        store.ActiveProfiles["Public"][1] = 2;
        SecurityPolicyApplyResult changed = await ApplyAsync(store, Firewall, [Profile("Domain", true)], snapshot);
        Check("revision.effective-value", changed.Status == SecurityPolicyApplyStatus.Complete, Describe(changed));

        snapshot = changed.RefreshedSnapshots.IsDefaultOrEmpty ? await ReadAsync(store, Firewall) : changed.RefreshedSnapshots[^1];
        store.ActiveReadFails = true;
        SecurityPolicyApplyResult denied = await ApplyAsync(store, Firewall, [Profile("Domain", false)], snapshot);
        Check("revision.effective-read-error", denied.Status == SecurityPolicyApplyStatus.Complete, Describe(denied));

        store.ActiveReadFails = false;
        SecurityPolicyFamilySnapshot connections = await ReadAsync(store, SecurityPolicyFamily.ConnectionSecurity);
        store.ActiveReadFails = true;
        SecurityPolicyApplyResult connection = await ApplyAsync(store, SecurityPolicyFamily.ConnectionSecurity,
            [new SecurityPolicySetValueChange(DescriptionEntry(store.ConnectionRules[0]), new SecurityPolicyStringValue("Changed"))], connections);
        Check("revision.active-connection-rules", connection.Status == SecurityPolicyApplyStatus.Complete, Describe(connection));
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_ConfiguredChangeMakesAnEditStale()
    {
        int start = E2EResults.CheckCount;
        (string Name, SecurityPolicyFamily Family, Action<InMemoryFirewallStore> Change)[] cases =
        [
            ("rule-text", Firewall, store => store.Rules[0].Description = "Other"),
            ("rule-filter", Firewall, store => store.Rules[0].Filters["RemoteAddress"] = new[] { "10.9.0.0/16" }),
            ("rule-added", Firewall, store => store.Rules.Add(new InMemoryFirewallStore.Rule { Name = "Other", DisplayName = "Other" })),
            ("profile", Firewall, store => store.Profiles["Private"][1] = 4),
            ("connection-text", SecurityPolicyFamily.ConnectionSecurity, store => store.ConnectionRules[0].Description = "Other"),
        ];
        foreach (var item in cases)
        {
            InMemoryFirewallStore store = Seeded();
            SecurityPolicyFamilySnapshot old = await ReadAsync(store, item.Family);
            item.Change(store);
            SecurityPolicyEntryChange change = item.Family == Firewall
                ? Profile("Domain", true)
                : new SecurityPolicySetValueChange(DescriptionEntry(store.ConnectionRules[0]), new SecurityPolicyStringValue("Changed"));
            SecurityPolicyApplyResult result = await ApplyAsync(store, item.Family, [change], old);
            SecurityPolicyFamilySnapshot now = await ReadAsync(store, item.Family);
            Check($"stale.{item.Name}", result.Status == SecurityPolicyApplyStatus.StaleRevision && !result.Wrote && store.Log.Count == 0 &&
                    result.RefreshedSnapshots is [var current] && current.Revision == now.Revision && current.Revision != old.Revision,
                Describe(result));
        }

        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_SecondRuleWithTheSameNameIsCreated()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        string name = store.Rules[0].DisplayName;
        SecurityPolicyApplyResult result = await ApplyAsync(store, Firewall, [Create(Draft(name))]);
        Check("same-name.created", result.Status == SecurityPolicyApplyStatus.Complete && store.Rules.Count(rule => rule.DisplayName == name) == 2 &&
                store.Rules.Select(rule => rule.Name).Distinct(StringComparer.Ordinal).Count() == store.Rules.Count,
            $"{Describe(result)}; rules={store.Rules.Count}");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_AddressFormsOfWindowsAreVerified()
    {
        int start = E2EResults.CheckCount;
        string[][] lists =
        [
            ["10.0.0.0/8"], ["10.1.2.3/8"], ["10.0.0.1-10.0.0.1"], ["10.0.0.1/32"], ["192.168.0.0/255.255.0.0"], ["2001:0DB8:0:0::1"],
            ["fe80::/64", "10.0.0.0/8", "LocalSubnet"], ["LocalSubnet6", "ff02::1"],
        ];
        foreach (string[] list in lists)
        {
            InMemoryFirewallStore store = Seeded();
            SecurityPolicyApplyResult edit = await ApplyAsync(store, Firewall, [Set(store.Rules[0], "remote-addresses", list)]);
            Check("address-form.edit", edit.Status == SecurityPolicyApplyStatus.Complete &&
                    ((string[])store.Rules[0].Filters["RemoteAddress"]).SequenceEqual(list),
                $"[{string.Join(", ", list)}]: {Describe(edit)}");
            SecurityPolicyApplyResult create = await ApplyAsync(store, Firewall, [Create(Draft("Created", remoteAddresses: list))]);
            Check("address-form.create", create.Status == SecurityPolicyApplyStatus.Complete, $"[{string.Join(", ", list)}]: {Describe(create)}");
        }

        InMemoryFirewallStore ports = Seeded();
        SecurityPolicyApplyResult port = await ApplyAsync(ports, Firewall, [Create(Draft("Ports", protocol: "6", localPorts: ["80-80", "443"]))]);
        Check("port-form.create", port.Status == SecurityPolicyApplyStatus.Complete, Describe(port));
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_WrongAddressReadbackIsAMismatch()
    {
        int start = E2EResults.CheckCount;
        string[][] wrong = [["10.0.0.0/255.255.0.0"], ["10.0.0.0/8", "11.0.0.0/8"], ["Any"], ["LocalSubnet"]];
        foreach (string[] returned in wrong)
        {
            InMemoryFirewallStore store = Seeded();
            SecurityPolicyFamilySnapshot snapshot = await ReadAsync(store, Firewall);
            SecurityPolicyEntryChange change = Set(store.Rules[0], "local-addresses", ["10.0.0.0/8"]);
            store.AfterWrite = () => store.ReturnedInstead["LocalAddress"] = returned;
            SecurityPolicyApplyResult result = await ApplyAsync(store, Firewall, [change], snapshot);
            string notes = $"returned [{string.Join(", ", returned)}]: {Describe(result)}";
            Check("wrong-readback", result is { Status: SecurityPolicyApplyStatus.PartialFailure, Wrote: true } &&
                    result.Error?.Operation == "VerifyLocalFirewallRuleEdit" && result.Error.NativeErrorCode?.Code == "ReadbackMismatch",
                notes);
            Check("wrong-readback.refreshes", store.Refreshes == 1, notes);
        }

        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_ProgramWithVariableAndServiceIsCreated()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        const string program = @"%SystemRoot%\system32\svchost.exe";
        SecurityPolicyApplyResult create = await ApplyAsync(store, Firewall, [Create(Draft("Service rule", program: program, service: "Dnscache"))]);
        InMemoryFirewallStore.Rule? created = store.Rules.SingleOrDefault(rule => rule.DisplayName == "Service rule");
        Check("program.create-with-service", create.Status == SecurityPolicyApplyStatus.Complete &&
                created?.Filters["Program"] is program && created.Filters["Service"] is "Dnscache",
            $"{Describe(create)}; sent program='{created?.Filters["Program"]}', service='{created?.Filters["Service"]}'");
        SecurityPolicyApplyResult edit = await ApplyAsync(store, Firewall, [Set(store.Rules[0], "program", "System")]);
        Check("program.edit-system", edit.Status == SecurityPolicyApplyStatus.Complete && store.Rules[0].Filters["Program"] is "System", Describe(edit));
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_PortWordsAreSavedAndKept()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        SecurityPolicyApplyResult create = await ApplyAsync(store, Firewall, [Create(Draft("RPC rule", protocol: "TCP", localPorts: ["RPC", "443"]))]);
        InMemoryFirewallStore.Rule? created = store.Rules.SingleOrDefault(rule => rule.DisplayName == "RPC rule");
        Check("port-word.create", create.Status == SecurityPolicyApplyStatus.Complete && created is not null, Describe(create));
        if (created is not null)
        {
            SecurityPolicyApplyResult edit = await ApplyAsync(store, Firewall, [Set(created, "local-ports", ["RPC", "443", "8443"])]);
            Check("port-word.edit", edit.Status == SecurityPolicyApplyStatus.Complete, Describe(edit));
        }

        SecurityPolicyApplyResult wrong = await ApplyAsync(store, Firewall, [Create(Draft("Wrong", protocol: "UDP", localPorts: ["RPC"]))]);
        Check("port-word.wrong-protocol", wrong is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false }, Describe(wrong));
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_WordsAreSentInTheSpellingOfWindows()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        FirewallRuleDraft draft = new("Lower case", string.Empty, "inbound", "block", "tcp", ["rpc"], ["any"], ["any"],
            ["localsubnet", "10.0.0.1"], "any", "any", ["Domain", "PRIVATE"]);
        SecurityPolicyApplyResult create = await ApplyAsync(store, Firewall, [Create(draft)]);
        InMemoryFirewallStore.Rule? rule = store.Rules.SingleOrDefault(candidate => candidate.DisplayName == "Lower case");
        string sent = rule is null
            ? "nothing"
            : string.Join("; ", rule.Filters.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={(pair.Value is string[] list ? string.Join(",", list) : pair.Value)}"));
        Check("spelling", create.Status == SecurityPolicyApplyStatus.Complete && rule?.Profiles == 3 &&
                sent == "LocalAddress=Any; LocalPort=RPC; Program=Any; Protocol=TCP; RemoteAddress=LocalSubnet,10.0.0.1; RemotePort=Any; Service=Any",
            $"{Describe(create)}; sent: {sent}");
        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_RefusedValueWritesNothing()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore.Rule rule = Seeded().Rules[0];
        (string Name, SecurityPolicyEntryChange Change)[] cases =
        [
            ("address-of-one-part", Set(rule, "remote-addresses", ["10"])),
            ("word-as-local-address", Set(rule, "local-addresses", ["LocalSubnet"])),
            ("reversed-range", Set(rule, "remote-addresses", ["10.0.0.9-10.0.0.1"])),
            ("empty-ports", Set(rule, "local-ports", Array.Empty<string>())),
            ("protocol-number", Set(rule, "protocol", "300")),
            ("relative-program", Set(rule, "program", "app.exe")),
            ("empty-program", Set(rule, "program", string.Empty)),
            ("pipe-in-name", Set(rule, "display-name", "a|b")),
            ("draft-ports-without-protocol", Create(Draft(localPorts: ["80"]))),
        ];
        foreach ((string name, SecurityPolicyEntryChange change) in cases)
        {
            InMemoryFirewallStore store = Seeded();
            SecurityPolicyApplyResult result = await ApplyAsync(store, Firewall, [change]);
            Check($"refused.{name}", result is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false } && store.Log.Count == 0 &&
                    result.Validation?.Errors is [var error] && error.EntryId == change.EntryId,
                $"{Describe(result)}; log=[{string.Join(", ", store.Log)}]");
        }

        AssertChecks(start);
    }

    [TestMethod]
    [TestCategory("Secpol")]
    public async Task SecpolFirewallEngine_CancelledReadEndsAsCancelled()
    {
        int start = E2EResults.CheckCount;
        InMemoryFirewallStore store = Seeded();
        using var cancel = new CancellationTokenSource();
        // The last filter of the last rule: no later step of the read looks at the token.
        store.BeforeFilterRead = (rule, filter) =>
        {
            if (rule == store.Rules[^1] && filter == "MSFT_NetNetworkLayerSecurityFilter")
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            }
        };
        string observed;
        bool pass = false;
        try
        {
            SecurityPolicyFamilySnapshot snapshot = await store.Provider(Firewall).ReadAsync(new SecurityPolicyReadRequest(Firewall), cancel.Token);
            observed = $"The read returned {snapshot.Entries.Count(entry => entry.Status == SecurityPolicyEntryReadStatus.Failed)} failed entries.";
        }
        catch (OperationCanceledException)
        {
            pass = true;
            observed = "The read ended as cancelled.";
        }

        Check("cancelled-read", pass && store.OpenSessions == 0, observed);
        AssertChecks(start);
    }

    private static InMemoryFirewallStore Seeded()
    {
        var store = new InMemoryFirewallStore();
        store.Rules.Add(new InMemoryFirewallStore.Rule { Name = "BWC-seed-1", DisplayName = "Seed rule", Description = "First" });
        store.Rules.Add(new InMemoryFirewallStore.Rule { Name = "BWC-seed-2", DisplayName = "Other rule" });
        store.ConnectionRules.Add(new InMemoryFirewallStore.Rule { Name = "BWC-connection", DisplayName = "Connection rule", Description = "First" });
        return store;
    }

    private static FirewallRuleDraft Draft(
        string name = "New rule",
        string protocol = "Any",
        string[]? localPorts = null,
        string[]? remoteAddresses = null,
        string program = "Any",
        string service = "Any") =>
        new(name, string.Empty, "inbound", "block", protocol, localPorts ?? ["Any"], ["Any"], ["Any"], remoteAddresses ?? ["Any"],
            program, service, ["any"]);

    private static FirewallRuleCreateChange Create(FirewallRuleDraft draft) => new(Guid.NewGuid().ToString("N"), draft);

    private static string IdentityEntry(InMemoryFirewallStore.Rule rule) =>
        FirewallPolicyProvider.GetRuleIdentityEntryId(Firewall, InMemoryFirewallStore.IdentityOf(rule));

    private static string DescriptionEntry(InMemoryFirewallStore.Rule rule) =>
        FirewallPolicyProvider.GetRuleIdentityEntryId(SecurityPolicyFamily.ConnectionSecurity, InMemoryFirewallStore.IdentityOf(rule))
            [..^"identity".Length] + "description";

    private static SecurityPolicySetValueChange Set(InMemoryFirewallStore.Rule rule, string field, SecurityPolicyValue value) =>
        new(FirewallPolicyProvider.GetRuleFieldEntryId(Firewall, InMemoryFirewallStore.IdentityOf(rule), field), value);

    private static SecurityPolicySetValueChange Set(InMemoryFirewallStore.Rule rule, string field, string text) =>
        Set(rule, field, new SecurityPolicyStringValue(text));

    private static SecurityPolicySetValueChange Set(InMemoryFirewallStore.Rule rule, string field, bool value) =>
        Set(rule, field, new SecurityPolicyBooleanValue(value));

    private static SecurityPolicySetValueChange Set(InMemoryFirewallStore.Rule rule, string field, string[] list) =>
        Set(rule, field, new SecurityPolicyStringListValue(list));

    private static SecurityPolicySetValueChange Profile(string profile, bool enabled) =>
        new(FirewallPolicyProvider.GetProfileEntryId(profile, "enabled"), new SecurityPolicyBooleanValue(enabled));

    private static Task<SecurityPolicyFamilySnapshot> ReadAsync(InMemoryFirewallStore store, SecurityPolicyFamily family) =>
        store.Provider(family).ReadAsync(new SecurityPolicyReadRequest(family), CancellationToken.None);

    private static async Task<SecurityPolicyApplyResult> ApplyAsync(
        InMemoryFirewallStore store,
        SecurityPolicyFamily family,
        SecurityPolicyEntryChange[] changes,
        SecurityPolicyFamilySnapshot? snapshot = null)
    {
        snapshot ??= await ReadAsync(store, family);
        return await store.Provider(family).ApplyAsync(
            new SecurityPolicyChangeSet(family, SecurityPolicyTarget.LocalMachine, snapshot.Revision, [.. changes]), CancellationToken.None);
    }

    private static SecurityPolicyOperationStatus? Operation(SecurityPolicyApplyResult result, string name) =>
        result.Operations.Where(operation => operation.Operation == name).Select(operation => (SecurityPolicyOperationStatus?)operation.Status).LastOrDefault();

    private static bool HasDisplayName(SecurityPolicyApplyResult result, string name) =>
        !result.RefreshedSnapshots.IsDefaultOrEmpty && result.RefreshedSnapshots[^1].Entries.Any(entry =>
            entry.EntryId.EndsWith(".display-name", StringComparison.Ordinal) &&
            entry.Entry?.Configured.Value is SecurityPolicyStringValue text && text.Value == name);

    private static string Describe(SecurityPolicyApplyResult result) =>
        $"status={result.Status}, wrote={result.Wrote}, steps=[{string.Join(", ", (result.Operations.IsDefault ? [] : result.Operations).Select(operation => $"{operation.Operation}:{operation.Status}"))}], " +
        $"error={result.Error?.Operation ?? "none"}/{result.Error?.NativeErrorCode?.Code ?? "none"}/{result.Error?.InnerException?.Message ?? "none"}, " +
        $"validation=[{string.Join(", ", result.Validation?.Errors is { IsDefault: false } errors ? errors.Select(error => error.Code.ToString()) : [])}]";

    private static void Check(string id, bool pass, string notes) => E2EResults.Record("secpol.firewall.engine." + id, pass, notes);

    private static void AssertChecks(int start)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }
}
#endif
