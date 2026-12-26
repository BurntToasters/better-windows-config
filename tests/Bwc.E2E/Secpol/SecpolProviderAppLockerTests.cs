#if BWC_E2E
using System.Text;
using System.Xml.Linq;
using Bwc.E2E.Harness;
using Bwc.Gpo.AppLocker;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.AppLocker;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>
/// AppLocker rules of several files and the default rules
/// (docs/failure-modes/secpol-applocker.md, AL20 to AL25).
/// </summary>
[TestClass]
public sealed class SecpolProviderAppLockerTests
{
    private const string EmptyPolicy = "<AppLockerPolicy Version=\"1\" />";
    private static readonly Guid RuleId = new("6f2a1a52-8a0c-4c62-9d55-5a4a3f6f2b11");
    private static readonly Guid BrokenRuleId = new("6f2a1a52-8a0c-4c62-9d55-5a4a3f6f2b12");
    private static readonly string FirstHash = "0x" + new string('A', 64);
    private static readonly string SecondHash = "0x" + new string('B', 64);
    private static readonly string ThirdHash = "0x" + new string('C', 64);

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_AppLockerRuleKeepsSeveralHashes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-applocker-several-hashes");
        Seed(policy, $$"""
            <AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="AuditOnly">
            <FileHashRule Id="{{RuleId}}" Name="Tools" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FileHashCondition>
            <FileHash Type="SHA256" Data="{{FirstHash}}" SourceFileName="a.exe" SourceFileLength="10" /><FileHash Type="SHA256" Data="{{SecondHash}}" SourceFileName="b.exe" SourceFileLength="20" />
            </FileHashCondition></Conditions></FileHashRule>
            </RuleCollection></AppLockerPolicy>
            """);
        AppLockerPolicyProvider provider = Provider(policy);
        string entryId = AppLockerPolicyProvider.GetRuleEntryId(AppLockerCollectionKind.Executable, RuleId);
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SecurityPolicyEntryReadOutcome outcome = SecpolProviderSandbox.Find(snapshot, entryId);
        E2EResults.Record(
            "secpol.provider.applocker.several-hashes-are-read",
            outcome is { Status: SecurityPolicyEntryReadStatus.Read, Entry.Configured.Value: AppLockerRulePolicyValue { Conditions: [AppLockerHashCondition { SourceFileName: "a.exe" }] } },
            SecpolProviderSandbox.Describe(outcome));

        // A sheet that shows one hash builds the condition again with only that hash.
        SecurityPolicyApplyResult renamed = await SecpolProviderSandbox.ApplyAsync(
            provider,
            snapshot.Revision,
            new SecurityPolicySetValueChange(entryId, Rule("Renamed", new AppLockerHashCondition("SHA256", FirstHash, "a.exe", 10))));
        E2EResults.Record(
            "secpol.provider.applocker.rename-keeps-hashes",
            renamed.Status == SecurityPolicyApplyStatus.Complete && Hashes(policy) == $"{FirstHash},{SecondHash}",
            $"{SecpolProviderSandbox.Describe(renamed)}; stored={Hashes(policy)}.");

        SecurityPolicyApplyResult replaced = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(entryId, Rule("Renamed", new AppLockerHashCondition("SHA256", ThirdHash, "c.exe", 30))));
        E2EResults.Record(
            "secpol.provider.applocker.new-first-hash-keeps-the-others",
            replaced.Status == SecurityPolicyApplyStatus.Complete && Hashes(policy) == $"{ThirdHash},{SecondHash}",
            $"{SecpolProviderSandbox.Describe(replaced)}; stored={Hashes(policy)}.");

        // A condition that gives the whole list is written as it is, with more files or with one file only.
        var threeFiles = new AppLockerHashCondition("SHA256", FirstHash, "a.exe", 10)
        {
            AdditionalHashes = [new("SHA256", SecondHash, "b.exe", 20), new("SHA256", ThirdHash, "c.exe", 30)],
        };
        SecurityPolicyApplyResult exact = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(entryId, Rule("Renamed", threeFiles)));
        string afterExact = Hashes(policy);
        AppLockerRulePolicyValue? readBack = SecpolProviderSandbox.Find(await SecpolProviderSandbox.ReadAsync(provider), entryId).Entry?.Configured.Value as AppLockerRulePolicyValue;
        SecurityPolicyApplyResult single = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(entryId, Rule("Renamed", threeFiles with { AdditionalHashes = [] })));
        E2EResults.Record(
            "secpol.provider.applocker.given-hash-list-is-written",
            exact.Status == SecurityPolicyApplyStatus.Complete && afterExact == $"{FirstHash},{SecondHash},{ThirdHash}" &&
                readBack?.Conditions is [AppLockerHashCondition { HashCount: 3 } stored] && stored == threeFiles &&
                single.Status == SecurityPolicyApplyStatus.Complete && Hashes(policy) == FirstHash,
            $"three files: {SecpolProviderSandbox.Describe(exact)}, stored={afterExact}; one file: {SecpolProviderSandbox.Describe(single)}, stored={Hashes(policy)}.");

        SecurityPolicyApplyResult removed = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicyRemoveValueChange(entryId));
        E2EResults.Record(
            "secpol.provider.applocker.several-hashes-can-be-removed",
            removed.Status == SecurityPolicyApplyStatus.Complete && Hashes(policy).Length == 0,
            SecpolProviderSandbox.Describe(removed));
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A hash rule of several files was not kept whole.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_AppLockerExceptionKeepsSeveralHashes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-applocker-exception-hashes");
        Seed(policy, $$"""
            <AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="AuditOnly">
            <FilePathRule Id="{{RuleId}}" Name="Tools" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="C:\Tools\*" /></Conditions><Exceptions><FileHashCondition>
            <FileHash Type="SHA256" Data="{{FirstHash}}" SourceFileName="a.exe" SourceFileLength="10" /><FileHash Type="SHA256" Data="{{SecondHash}}" SourceFileName="b.exe" SourceFileLength="20" />
            </FileHashCondition></Exceptions></FilePathRule>
            <FileHashRule Id="{{BrokenRuleId}}" Name="Broken" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FileHashCondition>
            <FileHash Type="SHA256" Data="{{FirstHash}}" SourceFileName="a.exe" SourceFileLength="10" /><FileHash Type="SHA256" Data="0x12" SourceFileName="b.exe" SourceFileLength="20" />
            </FileHashCondition></Conditions></FileHashRule>
            </RuleCollection></AppLockerPolicy>
            """);
        AppLockerPolicyProvider provider = Provider(policy);
        string entryId = AppLockerPolicyProvider.GetRuleEntryId(AppLockerCollectionKind.Executable, RuleId);
        string brokenId = AppLockerPolicyProvider.GetRuleEntryId(AppLockerCollectionKind.Executable, BrokenRuleId);
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        SecurityPolicyApplyResult renamed = await SecpolProviderSandbox.ApplyAsync(
            provider,
            snapshot.Revision,
            new SecurityPolicySetValueChange(entryId, new AppLockerRulePolicyValue(
                RuleId, AppLockerCollectionKind.Executable, "Renamed", string.Empty, "S-1-1-0", AppLockerRuleAction.Allow,
                [new AppLockerPathCondition(@"C:\Tools\*")],
                [new AppLockerHashCondition("SHA256", FirstHash, "a.exe", 10)])));
        string stored = string.Join(",", XDocument.Load(PolicyPath(policy)).Descendants("Exceptions").Descendants("FileHash").Select(hash => (string?)hash.Attribute("Data")));
        E2EResults.Record(
            "secpol.provider.applocker.exception-keeps-hashes",
            renamed.Status == SecurityPolicyApplyStatus.Complete && stored == $"{FirstHash},{SecondHash}",
            $"{SecpolProviderSandbox.Describe(renamed)}; stored={stored}.");

        // The reader does not understand one hash of this rule, so an edit cannot know what it would drop.
        byte[] before = File.ReadAllBytes(PolicyPath(policy));
        SecurityPolicyEntryReadOutcome broken = SecpolProviderSandbox.Find(snapshot, brokenId);
        SecurityPolicyApplyResult refused = await SecpolProviderSandbox.ApplyAsync(
            provider,
            (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
            new SecurityPolicySetValueChange(brokenId, new AppLockerRulePolicyValue(
                BrokenRuleId, AppLockerCollectionKind.Executable, "Renamed", string.Empty, "S-1-1-0", AppLockerRuleAction.Allow,
                [new AppLockerHashCondition("SHA256", FirstHash, "a.exe", 10)])));
        E2EResults.Record(
            "secpol.provider.applocker.unreadable-rule-is-not-edited",
            broken.Status == SecurityPolicyEntryReadStatus.Unsupported &&
                refused is { Status: SecurityPolicyApplyStatus.ValidationRefused, Wrote: false } &&
                before.AsSpan().SequenceEqual(File.ReadAllBytes(PolicyPath(policy))),
            $"row={broken.Status}/{broken.Error?.NativeErrorCode?.Code}; {SecpolProviderSandbox.Describe(refused)}.");
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "An edit dropped a hash that it did not show.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_AppLockerFirstRuleAndDefaultRules()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-applocker-first-rule");
        Seed(policy, $$"""
            <AppLockerPolicy Version="1">
            <RuleCollection Type="Exe" EnforcementMode="Enabled"><RuleCollectionExtensions><ThresholdExtensions><Services EnforcementMode="Enabled" /></ThresholdExtensions></RuleCollectionExtensions></RuleCollection>
            <RuleCollection Type="Script" EnforcementMode="AuditOnly" />
            <RuleCollection Type="Dll" EnforcementMode="NotConfigured"><FileFutureRule Id="{{BrokenRuleId}}" /></RuleCollection>
            </AppLockerPolicy>
            """);
        AppLockerPolicyProvider provider = Provider(policy);
        SecurityPolicyFamilySnapshot snapshot = await SecpolProviderSandbox.ReadAsync(provider);
        E2EResults.Record(
            "secpol.provider.applocker.first-rule-answer",
            FirstRuleAnswers(snapshot) == "Executable=True,WindowsInstaller=True,Script=False,PackagedApp=True,Dll=False",
            FirstRuleAnswers(snapshot));

        SecurityPolicyEntryReadOutcome[] extensions = [.. snapshot.Entries.Where(entry => AppLockerPolicyProvider.IsCollectionSettingsEntry(entry.EntryId))];
        E2EResults.Record(
            "secpol.provider.applocker.collection-settings-are-not-a-rule",
            extensions is [{ Status: SecurityPolicyEntryReadStatus.Unsupported } row] && row.Error?.NativeErrorCode?.Code == "UnsupportedCollectionExtensions" &&
                AppLockerPolicyProvider.TryGetCollection(row.EntryId, out AppLockerCollectionKind owner) && owner == AppLockerCollectionKind.Executable,
            string.Join(" | ", extensions.Select(entry => $"{entry.EntryId}: {entry.Error?.Message}")));

        string[] rules = [.. Enum.GetValues<AppLockerCollectionKind>().SelectMany(kind => AppLockerPolicyProvider.GetDefaultRules(kind)).Select(Describe)];
        E2EResults.Record(
            "secpol.provider.applocker.default-rules",
            rules.SequenceEqual(ExpectedDefaultRules, StringComparer.Ordinal),
            string.Join(" | ", rules.Except(ExpectedDefaultRules, StringComparer.Ordinal)));

        AppLockerRulePolicyValue[] saved =
        [
            Rule("New", new AppLockerPathCondition(@"C:\Tools\*")),
            .. AppLockerPolicyProvider.GetDefaultRules(AppLockerCollectionKind.Executable),
            .. AppLockerPolicyProvider.GetDefaultRules(AppLockerCollectionKind.WindowsInstaller),
            .. AppLockerPolicyProvider.GetDefaultRules(AppLockerCollectionKind.PackagedApp),
        ];
        SecurityPolicyApplyResult applied = await SecpolProviderSandbox.ApplyAsync(
            provider,
            snapshot.Revision,
            [.. saved.Select(rule => new SecurityPolicySetValueChange(AppLockerPolicyProvider.GetRuleEntryId(rule.Collection, rule.RuleId), rule))]);
        SecurityPolicyFamilySnapshot after = await SecpolProviderSandbox.ReadAsync(provider);
        string[] stored = [.. after.Entries.Select(entry => entry.Entry?.Configured.Value).OfType<AppLockerRulePolicyValue>().Select(Describe).Order(StringComparer.Ordinal)];
        E2EResults.Record(
            "secpol.provider.applocker.default-rules-with-the-new-rule",
            applied.Status == SecurityPolicyApplyStatus.Complete && stored.SequenceEqual(saved.Select(Describe).Order(StringComparer.Ordinal), StringComparer.Ordinal) &&
                XDocument.Load(PolicyPath(policy)).Descendants("RuleCollectionExtensions").Count() == 1 &&
                FirstRuleAnswers(after) == "Executable=False,WindowsInstaller=False,Script=False,PackagedApp=False,Dll=False",
            $"{SecpolProviderSandbox.Describe(applied)}; rules={stored.Length}; {FirstRuleAnswers(after)}.");

        SandboxGpoStorePolicy broken = SecpolProviderSandbox.Create("provider-applocker-first-rule-broken");
        Seed(broken, "<AppLockerPolicy Version=\"1\">");
        string unreadable = FirstRuleAnswers(await SecpolProviderSandbox.ReadAsync(Provider(broken)));
        E2EResults.Record(
            "secpol.provider.applocker.first-rule-unknown-for-unreadable-policy",
            unreadable == "Executable=unknown,WindowsInstaller=unknown,Script=unknown,PackagedApp=unknown,Dll=unknown",
            unreadable);
        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "The first rule of a collection cannot be saved together with the default rules.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecpolProvider_AppLockerRuleChangesItsKind()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        SandboxGpoStorePolicy policy = SecpolProviderSandbox.Create("provider-applocker-rule-kind");
        Seed(policy, $$"""
            <AppLockerPolicy Version="1"><RuleCollection Type="Exe" EnforcementMode="AuditOnly">
            <FilePathRule Id="{{RuleId}}" Name="Tools" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="C:\Tools\*" /></Conditions></FilePathRule>
            <FilePathRule Id="{{BrokenRuleId}}" Name="Second" Description="" UserOrGroupSid="S-1-1-0" Action="Allow"><Conditions><FilePathCondition Path="C:\Second\*" /></Conditions></FilePathRule>
            </RuleCollection></AppLockerPolicy>
            """);
        AppLockerPolicyProvider provider = Provider(policy);
        string entryId = AppLockerPolicyProvider.GetRuleEntryId(AppLockerCollectionKind.Executable, RuleId);
        (string Element, AppLockerRuleCondition Condition)[] steps =
        [
            ("FileHashRule", new AppLockerHashCondition("SHA256", FirstHash, "a.exe", 10)),
            ("FilePublisherRule", new AppLockerPublisherCondition("O=CONTOSO", "*", "*", "0.0.0.0", "*")),
            ("FilePathRule", new AppLockerPathCondition(@"C:\Tools\*")),
        ];
        foreach ((string element, AppLockerRuleCondition condition) in steps)
        {
            SecurityPolicyApplyResult applied = await SecpolProviderSandbox.ApplyAsync(
                provider,
                (await SecpolProviderSandbox.ReadAsync(provider)).Revision,
                new SecurityPolicySetValueChange(entryId, Rule("Tools", condition)));
            XElement[] rules = [.. XDocument.Load(PolicyPath(policy)).Descendants("RuleCollection").Single().Elements()];
            AppLockerRulePolicyValue? readBack = SecpolProviderSandbox.Find(await SecpolProviderSandbox.ReadAsync(provider), entryId).Entry?.Configured.Value as AppLockerRulePolicyValue;
            string stored = string.Join(",", rules.Select(rule => $"{rule.Name.LocalName}:{(string?)rule.Attribute("Name")}"));
            E2EResults.Record(
                $"secpol.provider.applocker.kind-becomes-{element}",
                applied.Status == SecurityPolicyApplyStatus.Complete && stored == $"{element}:Tools,FilePathRule:Second" &&
                    (string?)rules[0].Attribute("Id") == RuleId.ToString() &&
                    readBack?.Conditions is [var only] && only.GetType() == condition.GetType(),
                $"{SecpolProviderSandbox.Describe(applied)}; stored={stored}; read={readBack?.Conditions.SingleOrDefault()?.GetType().Name ?? "none"}.");
        }

        SecpolProviderSandbox.AssertNoFailuresSince(checkStart, "A rule that changes its kind is stored under the element of the old kind.");
    }

    private static string FirstRuleAnswers(SecurityPolicyFamilySnapshot snapshot) =>
        string.Join(",", Enum.GetValues<AppLockerCollectionKind>()
            .Select(kind => $"{kind}={AppLockerPolicyProvider.WouldBeFirstRule(snapshot, kind)?.ToString() ?? "unknown"}"));

    private static string Describe(AppLockerRulePolicyValue rule) =>
        $"{rule.Collection}; {rule.RuleId}; {rule.Name}; {rule.Action}; {rule.UserOrGroupSid}; {rule.Conditions.Single()}";

    // The rules that "Create Default Rules" makes in the classic console.
    private static string[] ExpectedDefaultRules { get; } =
    [
        DefaultPathRule("Executable", "921cc481-6e17-4653-8f75-050b80acca20", "All files located in the Program Files folder", "S-1-1-0", @"%PROGRAMFILES%\*"),
        DefaultPathRule("Executable", "a61c8b2c-a319-4cd0-9690-d2177cad7b51", "All files located in the Windows folder", "S-1-1-0", @"%WINDIR%\*"),
        DefaultPathRule("Executable", "fd686d83-a829-4351-8ff4-27c7de5755d2", "All files", "S-1-5-32-544", "*"),
        DefaultPublisherRule("WindowsInstaller", "b7af7102-efde-4369-8a89-7a6a392d1473", "All digitally signed Windows Installer files"),
        DefaultPathRule("WindowsInstaller", "5b290184-345a-4453-b184-45305f6d9a54", @"All Windows Installer files in %systemdrive%\Windows\Installer", "S-1-1-0", @"%WINDIR%\Installer\*"),
        DefaultPathRule("WindowsInstaller", "64ad46ff-0d71-4fa0-a30b-3f3d30c5433d", "All Windows Installer files", "S-1-5-32-544", "*.*"),
        DefaultPathRule("Script", "06dce67b-934c-454f-a263-2515c8796a5d", "All scripts located in the Program Files folder", "S-1-1-0", @"%PROGRAMFILES%\*"),
        DefaultPathRule("Script", "9428c672-5fc3-47f4-808a-a0011f36dd2c", "All scripts located in the Windows folder", "S-1-1-0", @"%WINDIR%\*"),
        DefaultPathRule("Script", "ed97d0cb-15ff-430f-b82c-8d7832957725", "All scripts", "S-1-5-32-544", "*"),
        DefaultPublisherRule("PackagedApp", "a9e18c21-ff8f-43cf-b9fc-db40eed693ba", "All signed packaged apps"),
        DefaultPathRule("Dll", "3737732c-99b7-41d4-9037-9cddfb0de0d0", "All DLLs located in the Program Files folder", "S-1-1-0", @"%PROGRAMFILES%\*"),
        DefaultPathRule("Dll", "bac4b0bf-6f1b-40e8-8627-8545fa89c8b6", "Microsoft Windows DLLs", "S-1-1-0", @"%WINDIR%\*"),
        DefaultPathRule("Dll", "fe64f59f-6fca-45e5-a731-0f6715327c38", "All DLLs", "S-1-5-32-544", "*"),
    ];

    private static string DefaultPathRule(string collection, string id, string name, string sid, string path) =>
        $"{collection}; {id}; (Default Rule) {name}; Allow; {sid}; {new AppLockerPathCondition(path)}";

    private static string DefaultPublisherRule(string collection, string id, string name) =>
        $"{collection}; {id}; (Default Rule) {name}; Allow; S-1-1-0; {new AppLockerPublisherCondition("*", "*", "*", "0.0.0.0", "*")}";

    private static AppLockerRulePolicyValue Rule(string name, AppLockerRuleCondition condition) =>
        new(RuleId, AppLockerCollectionKind.Executable, name, string.Empty, "S-1-1-0", AppLockerRuleAction.Allow, [condition]);

    private static AppLockerPolicyProvider Provider(SandboxGpoStorePolicy policy) => new(policy, null, new EffectiveReader());

    private static void Seed(SandboxGpoStorePolicy policy, string xml) =>
        SecpolProviderSandbox.Write(policy, PolicyPath(policy), Encoding.UTF8.GetBytes(xml));

    private static string PolicyPath(SandboxGpoStorePolicy policy) =>
        Path.Combine(policy.GpoRoot, AppLockerPolicyStore.SandboxPolicyRelativePath);

    private static string Hashes(SandboxGpoStorePolicy policy) =>
        string.Join(",", XDocument.Load(PolicyPath(policy)).Descendants("FileHash").Select(hash => (string?)hash.Attribute("Data")));

    private sealed class EffectiveReader : IAppLockerEffectivePolicyReaderForE2E
    {
        public string Read(CancellationToken cancellationToken) => EmptyPolicy;
    }
}
#endif
