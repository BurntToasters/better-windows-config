#if BWC_E2E
using System.Collections.Immutable;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Bwc.E2E.Harness;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Integration evidence for scope-local PKIClient parse and error classification.</summary>
[TestClass]
public sealed class SecpolPkiClientFailureTests
{
    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public void PublicKeyPkiClient_ParsesNullableFlagsAndKeepsSiblingScopes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        const string json = """
            {
              "autoEnrollment": [
                {"scope":"Local","succeeded":false,"policyState":null,"manageMyStore":null,"templateCheck":null,"balloonNotifications":null,"expirationPercentage":null,"storeNames":[],"failure":{"kind":"HResult","code":"0x80070005","message":"Local scope denied."}},
                {"scope":"Applied","succeeded":true,"policyState":"Enabled","manageMyStore":null,"templateCheck":true,"balloonNotifications":false,"expirationPercentage":50,"storeNames":["My"],"failure":null}
              ],
              "enrollmentPolicyServers": [
                {"scope":"ConfiguredByYou","succeeded":true,"urls":[],"failure":null},
                {"scope":"Applied","succeeded":false,"urls":[],"failure":{"kind":"Win32","code":"1314","message":"Applied server scope denied."}},
                {"scope":"All","succeeded":true,"urls":["https://enrollment.example.invalid/"],"failure":null}
              ]
            }
            """;

        Assembly assembly = typeof(PublicKeyPolicyProvider).Assembly;
        Type readerType = assembly.GetType("Bwc.SecurityPolicy.PublicKey.PkiClientNativeReader", throwOnError: true)!;
        MethodInfo parse = readerType.GetMethod("Parse", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(readerType.FullName, "Parse");
        var snapshot = (PublicKeyPkiReadSnapshot)(parse.Invoke(null, [json])
            ?? throw new InvalidDataException("The PKIClient parser returned no snapshot."));

        bool scopeFailuresRemainLocal = !snapshot.LocalAutoEnrollment.Succeeded &&
            snapshot.LocalAutoEnrollment.Failure is { Kind: "HResult", Code: "0x80070005" } &&
            snapshot.AppliedAutoEnrollment.Succeeded &&
            snapshot.ConfiguredByYouServers.Succeeded &&
            !snapshot.AppliedServers.Succeeded &&
            snapshot.AppliedServers.Failure is { Kind: "Win32", Code: "1314" } &&
            snapshot.AllServers.Succeeded;
        E2EResults.Record(
            "secpol.public-key.pki-parser-preserves-independent-scope-results",
            scopeFailuresRemainLocal,
            $"Local failed={ !snapshot.LocalAutoEnrollment.Succeeded }; Applied auto succeeded={snapshot.AppliedAutoEnrollment.Succeeded}; server scopes succeeded={snapshot.ConfiguredByYouServers.Succeeded}/{snapshot.AppliedServers.Succeeded}/{snapshot.AllServers.Succeeded}. ");

        PublicKeyAutoEnrollmentScopeRead applied = snapshot.AppliedAutoEnrollment;
        bool nullableFlagsRemainNullable = applied.Succeeded &&
            applied.ManageMyStore is null &&
            applied.TemplateCheck == true &&
            applied.BalloonNotifications == false &&
            applied.ExpirationPercentage == 50 &&
            applied.StoreNames.SequenceEqual(["My"], StringComparer.Ordinal);
        E2EResults.Record(
            "secpol.public-key.pki-parser-preserves-nullable-native-flags",
            nullableFlagsRemainNullable,
            $"Applied succeeded={applied.Succeeded}; manageMyStore={applied.ManageMyStore?.ToString() ?? "null"}; templateCheck={applied.TemplateCheck?.ToString() ?? "null"}; balloonNotifications={applied.BalloonNotifications?.ToString() ?? "null"}. ");

        AssertNoFailuresSince(checkStart, "PKIClient parsing collapsed independent scope errors or converted a missing Boolean to false.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyProvider_ClassifiesOnlyExactAccessDeniedCodesAndPreservesSourceValues()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string runRoot = GuiGate.Config.DataRootFor("secpol-pkiclient-failure-mapping");
        FailureCase[] cases =
        [
            new("win32-access-denied", "Win32", "5", true),
            new("win32-privilege-not-held", "Win32", "1314", true),
            new("hresult-access-denied", "HResult", "0x80070005", true),
            new("hresult-privilege-not-held", "HResult", "0x80070522", true),
            new("foreign-hresult-access-suffix", "HResult", "0x80040005", false),
            new("foreign-hresult-privilege-suffix", "HResult", "0x80040522", false),
            new("provider-code-five", "Provider", "5", false),
        ];

        foreach (FailureCase testCase in cases)
        {
            PublicKeyNativeFailure failure = new(testCase.Kind, testCase.Code, "Synthetic read-only scope failure.");
            var native = new PublicKeyPkiReadSnapshot(
                new PublicKeyAutoEnrollmentScopeRead("Local", true, "Enabled", true, true, false, 25, ImmutableArray<string>.Empty),
                new PublicKeyAutoEnrollmentScopeRead("Applied", false, Failure: failure),
                new PublicKeyEnrollmentPolicyServerScopeRead("ConfiguredByYou", true, ImmutableArray<string>.Empty),
                new PublicKeyEnrollmentPolicyServerScopeRead("Applied", false, Failure: failure),
                new PublicKeyEnrollmentPolicyServerScopeRead("All", true, ImmutableArray<string>.Empty));
            string fixtureRoot = Path.Combine(runRoot, testCase.Id);
            var policy = new SandboxGpoStorePolicy(
                Path.Combine(fixtureRoot, "gpo"),
                fixtureRoot,
                Path.Combine(fixtureRoot, "backups"));
            var provider = new PublicKeyPolicyProvider(policy, effectiveReader: new FailureFixtureReader(native));
            SecurityPolicyFamilySnapshot snapshot = await provider.ReadAsync(
                new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
            SecurityPolicyEntryReadOutcome auto = Find(snapshot, PublicKeyPolicyProvider.AutoEnrollmentManageMyStoreEntryId);
            SecurityPolicyEntryReadOutcome servers = Find(snapshot, PublicKeyPolicyProvider.EnrollmentPolicyServersEntryId);
            SecurityPolicyEntryReadStatus expectedStatus = testCase.Denied
                ? SecurityPolicyEntryReadStatus.Denied
                : SecurityPolicyEntryReadStatus.Failed;
            SecurityPolicyEffectiveValueAvailability expectedEffective = testCase.Denied
                ? SecurityPolicyEffectiveValueAvailability.Denied
                : SecurityPolicyEffectiveValueAvailability.Unknown;
            SecurityPolicyNativeErrorKind expectedKind = Enum.Parse<SecurityPolicyNativeErrorKind>(testCase.Kind);
            bool outcomesPreserveSource = auto.Status == expectedStatus &&
                servers.Status == expectedStatus &&
                auto.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured &&
                servers.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.NotConfigured &&
                auto.Entry?.Effective.Availability == expectedEffective &&
                servers.Entry?.Effective.Availability == expectedEffective &&
                auto.Error?.NativeErrorCode is { } autoError && autoError.Kind == expectedKind && autoError.Code == testCase.Code &&
                servers.Error?.NativeErrorCode is { } serverError && serverError.Kind == expectedKind && serverError.Code == testCase.Code;
            E2EResults.Record(
                $"secpol.public-key.pki-failure-mapping.{testCase.Id}",
                outcomesPreserveSource,
                $"Expected {expectedKind}:{testCase.Code} => {expectedStatus}/{expectedEffective}; auto={auto.Status}/{auto.Entry?.Configured.Status}/{auto.Entry?.Effective.Availability}/{auto.Error?.NativeErrorCode?.Kind}:{auto.Error?.NativeErrorCode?.Code}; servers={servers.Status}/{servers.Entry?.Configured.Status}/{servers.Entry?.Effective.Availability}/{servers.Error?.NativeErrorCode?.Kind}:{servers.Error?.NativeErrorCode?.Code}.");
        }

        AssertNoFailuresSince(checkStart, "PKIClient failure classification did not preserve configured/effective scope boundaries and exact native error identity.");
    }

    private static SecurityPolicyEntryReadOutcome Find(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.Single(entry => entry.EntryId == entryId);

    private static void AssertNoFailuresSince(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private sealed record FailureCase(string Id, string Kind, string Code, bool Denied);

    private sealed class FailureFixtureReader(PublicKeyPkiReadSnapshot snapshot) : IPublicKeyEffectiveReaderForE2E
    {
        public PublicKeyPkiReadSnapshot Read(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return snapshot;
        }
    }
}
#endif
