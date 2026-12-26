#if BWC_E2E
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SoftwareRestriction;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// Texts and stored values of Software Restriction rules
/// (docs/failure-modes/secpol-software-restriction.md, F39 to F42).
/// </summary>
[TestClass]
public sealed class SecpolProviderSoftwareRestrictionTests
{
    private const string Root = SoftwareRestrictionPolicyProvider.SaferKey;
    private static readonly byte[] OldTime = BitConverter.GetBytes(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc());

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_SoftwareRestrictionRuleTextNamesLevelAndZone()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-srp-rule-text");
        PolDocument document = PolDocument.Create();
        (uint Level, string Name)[] levels =
        [
            (0, "Disallowed"), (0x1000, "Untrusted"), (0x10000, "Constrained"), (0x20000, "Basic User"), (0x40000, "Unrestricted"), (0x30000, "0x30000"),
        ];
        foreach ((uint level, _) in levels)
        {
            document.SetValue(AddRule(document, level, "Paths", Id(level, 1)), "ItemData", PolValueType.String, Text(@"C:\Tools"));
            document.SetValue(AddRule(document, level, "Hashes", Id(level, 2)), "ItemData", PolValueType.Binary, new byte[20]);
            document.SetValue(Key(level, "Hashes", Id(level, 2)), "ItemSize", PolValueType.QWord, BitConverter.GetBytes(5UL));
            document.SetValue(Key(level, "Hashes", Id(level, 2)), "HashAlg", PolValueType.DWord, BitConverter.GetBytes(32772));
        }

        string[] zones = ["My Computer", "Local intranet", "Trusted sites", "Internet", "Restricted sites"];
        for (uint zone = 0; zone < zones.Length; zone++)
        {
            document.SetValue(AddRule(document, 0, "UrlZones", Id(zone, 3)), "ItemData", PolValueType.DWord, BitConverter.GetBytes(zone));
        }

        SecpolProviderSandbox.SeedPol(policy, document);
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(Provider(policy));
        foreach ((uint level, string name) in levels)
        {
            string path = RuleText(snapshot, SoftwareRestrictionRuleKind.Path, level, Id(level, 1));
            string hash = RuleText(snapshot, SoftwareRestrictionRuleKind.Hash, level, Id(level, 2));
            E2EResults.Record(
                $"secpol.provider.software-restriction.level-in-rule-text.{level:X}",
                path.Contains(name, StringComparison.Ordinal) && hash.Contains(name, StringComparison.Ordinal) &&
                    (level == 0 || !path.Contains("Disallowed", StringComparison.Ordinal)),
                $"path: {path}; hash: {hash}.");
        }

        for (uint zone = 0; zone < zones.Length; zone++)
        {
            string text = RuleText(snapshot, SoftwareRestrictionRuleKind.Zone, 0, Id(zone, 3));
            E2EResults.Record(
                $"secpol.provider.software-restriction.zone-in-rule-text.{zone}",
                text.Contains(zones[zone], StringComparison.Ordinal) && text.Contains("Disallowed", StringComparison.Ordinal),
                $"zone: {text}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The text of a rule does not say what the rule does.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_SoftwareRestrictionEditWritesTypeAndTime()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-srp-type-and-time");
        PolDocument document = PolDocument.Create();
        Guid edited = Id(0, 1);
        Guid sibling = Id(0, 2);
        document.SetValue(AddRule(document, 0, "Paths", edited), "ItemData", PolValueType.String, Text(@"C:\Tools"));
        document.SetValue(AddRule(document, 0, "Paths", sibling), "ItemData", PolValueType.String, Text(@"C:\Other"));
        SecpolProviderSandbox.SeedPol(policy, document);
        SoftwareRestrictionPolicyProvider provider = Provider(policy);
        string entryId = SoftwareRestrictionPolicyProvider.GetRuleEntryId(SoftwareRestrictionRuleKind.Path, 0, edited);

        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SoftwareRestrictionPolicyRuleValue rule = Rule(snapshot, entryId);
        SecurityPolicyApplyResult same = await SecpolProviderSandbox.ApplyAsync(provider, snapshot.Revision, new SecurityPolicySetValueChange(entryId, rule));
        E2EResults.Record(
            "secpol.provider.software-restriction.same-rule-writes-nothing",
            same is { Status: SecurityPolicyApplyStatus.NoOp, Wrote: false } && Time(policy, edited).AsSpan().SequenceEqual(OldTime),
            SecpolProviderSandbox.Describe(same));

        foreach ((string path, PolValueType type) in new[]
        {
            (@"%ProgramFiles%\App", PolValueType.ExpandString),
            (@"C:\Tools\New", PolValueType.String),
        })
        {
            snapshot = await SecpolProviderSandbox.ReadAsync(provider);
            DateTime start = DateTime.UtcNow.AddSeconds(-1);
            SecurityPolicyApplyResult applied = await SecpolProviderSandbox.ApplyAsync(
                provider,
                snapshot.Revision,
                new SecurityPolicySetValueChange(entryId, Rule(snapshot, entryId) with { ItemData = path }));
            PolRecord? data = SecpolProviderSandbox.ReadPol(policy).GetValue(Key(0, "Paths", edited), "ItemData");
            E2EResults.Record(
                $"secpol.provider.software-restriction.path-type.{type}",
                applied is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } && data?.Type == (uint)type && data.Data.Span.SequenceEqual(Text(path)),
                $"{SecpolProviderSandbox.Describe(applied)}; stored type={data?.Type}.");

            long stamp = BitConverter.ToInt64(Time(policy, edited));
            E2EResults.Record(
                $"secpol.provider.software-restriction.edit-writes-time.{type}",
                stamp >= start.ToFileTimeUtc() && stamp <= DateTime.UtcNow.AddSeconds(1).ToFileTimeUtc() && Time(policy, sibling).AsSpan().SequenceEqual(OldTime),
                $"edited={DateTime.FromFileTimeUtc(stamp):o}; other rule kept its time={Time(policy, sibling).AsSpan().SequenceEqual(OldTime)}.");
        }

        Guid created = Id(0, 3);
        string createdId = SoftwareRestrictionPolicyProvider.GetRuleEntryId(SoftwareRestrictionRuleKind.Path, 0, created);
        SecurityPolicyApplyResult added = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(createdId, new SoftwareRestrictionPolicyRuleValue(
                SoftwareRestrictionRuleKind.Path, string.Empty, 0, created, "New rule", @"C:\Plain", canEdit: true)));
        uint? createdType = SecpolProviderSandbox.ReadPol(policy).GetValue(Key(0, "Paths", created), "ItemData")?.Type;
        E2EResults.Record(
            "secpol.provider.software-restriction.new-path-type",
            added.Status == SecurityPolicyApplyStatus.Complete && createdType == (uint)PolValueType.String,
            $"{SecpolProviderSandbox.Describe(added)}; stored type={createdType}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A changed rule was not stored in the form that Windows writes.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_DesignatedFileTypesHaveNoDot()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-srp-file-types");
        SecpolProviderSandbox.SeedPol(policy, PolDocument.Create());
        SoftwareRestrictionPolicyProvider provider = Provider(policy);

        SecurityPolicyApplyResult applied = await ApplyTypes(provider, "ADE", ".bat", "EXE");
        PolRecord? stored = SecpolProviderSandbox.ReadPol(policy).GetValue(Root, "ExecutableTypes");
        string[] storedTypes = stored is null ? [] : Encoding.Unicode.GetString(stored.Data.Span).TrimEnd('\0').Split('\0');
        E2EResults.Record(
            "secpol.provider.software-restriction.file-types-round-trip",
            applied is { Status: SecurityPolicyApplyStatus.Complete, Wrote: true } && stored?.Type == (uint)PolValueType.MultiString &&
                storedTypes.SequenceEqual(["ADE", "bat", "EXE"], StringComparer.Ordinal),
            $"{SecpolProviderSandbox.Describe(applied)}; stored={string.Join(",", storedTypes)}.");

        foreach (string[] list in new string[][] { ["EXE", ".exe"], [string.Empty], ["."], ["..EXE"], [@"A\B"], ["EXE BAT"] })
        {
            SecurityPolicyApplyResult refused = await ApplyTypes(provider, list);
            E2EResults.Record(
                "secpol.provider.software-restriction.bad-file-types-refused",
                refused is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false },
                $"list={string.Join("|", list)}; {SecpolProviderSandbox.Describe(refused)}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The designated file types are not stored in the form that Windows uses.");
    }

    private static async Task<SecurityPolicyApplyResult> ApplyTypes(SoftwareRestrictionPolicyProvider provider, params string[] types) =>
        await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(SoftwareRestrictionPolicyProvider.DesignatedFileTypesEntryId, new SecurityPolicyStringListValue(types)));

    private static SoftwareRestrictionPolicyProvider Provider(SandboxGpoStorePolicy policy) => new(policy, null, new SaferReader());

    private static string RuleText(SecurityPolicyFamilySnapshot snapshot, SoftwareRestrictionRuleKind kind, uint level, Guid id)
    {
        string entryId = SoftwareRestrictionPolicyProvider.GetRuleEntryId(kind, level, id);
        return SoftwareRestrictionPolicyProvider.GetValueDisplayName(entryId, Rule(snapshot, entryId));
    }

    private static SoftwareRestrictionPolicyRuleValue Rule(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        SecpolProviderSandbox.Find(snapshot, entryId).Entry?.Configured.Value as SoftwareRestrictionPolicyRuleValue
        ?? throw new AssertFailedException($"The rule '{entryId}' was not read.");

    private static byte[] Time(SandboxGpoStorePolicy policy, Guid id) =>
        SecpolProviderSandbox.ReadPol(policy).GetValue(Key(0, "Paths", id), "LastModified")?.Data.ToArray()
        ?? throw new AssertFailedException("The rule has no time.");

    private static Guid Id(uint number, byte kind) => new(number + 1, kind, 1, 1, 1, 1, 1, 1, 1, 1, 1);

    private static string Key(uint level, string layout, Guid id) =>
        string.Create(CultureInfo.InvariantCulture, $@"{Root}\{level}\{layout}\{{{id:D}}}");

    private static byte[] Text(string value) => Encoding.Unicode.GetBytes(value + "\0");

    /// <summary>Adds a rule without its data and returns its key.</summary>
    private static string AddRule(PolDocument document, uint level, string layout, Guid id)
    {
        string key = Key(level, layout, id);
        document.SetValue(key, "Description", PolValueType.String, Text("Rule"));
        document.SetValue(key, "SaferFlags", PolValueType.DWord, BitConverter.GetBytes(0));
        document.SetValue(key, "LastModified", PolValueType.QWord, OldTime);
        return key;
    }

    private sealed class SaferReader : ISoftwareRestrictionEffectiveReaderForE2E
    {
        public SoftwareRestrictionPolicyNativeSnapshot Read(CancellationToken cancellationToken) => new(
            [0, 0x40000], false, 0x40000, true, 0, 0, false, ImmutableDictionary<string, SoftwareRestrictionPolicyNativeFailure>.Empty);
    }
}
#endif
