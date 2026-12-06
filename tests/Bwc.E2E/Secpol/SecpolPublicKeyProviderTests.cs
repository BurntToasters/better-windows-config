#if BWC_E2E
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Sandbox GPO acceptance checks for the Public Key Policies provider.</summary>
[TestClass]
public sealed class SecpolPublicKeyProviderTests
{
    private const string EfsKey = @"Software\Policies\Microsoft\SystemCertificates\EFS";
    private const string EfsCertificatesKey = EfsKey + @"\Certificates";
    private const string ForeignKey = @"Software\Policies\Bwc\PublicKeyPreservation";
    private const string ForeignName = "OpaqueBlob";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyProvider_EfsRoundTripsBothRepresentationsAndPreservesUnrelatedBytes()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string runRoot = GuiGate.Config.DataRootFor("secpol-public-key-provider");
        string gpoRoot = Path.Combine(runRoot, "sandbox-gpo");
        string backupRoot = Path.Combine(runRoot, "sandbox-backups");
        var policy = new SandboxGpoStorePolicy(gpoRoot, runRoot, backupRoot);

        using X509Certificate2 existingCertificate = CreateEfsCertificate("existing");
        using X509Certificate2 addedCertificate = CreateEfsCertificate("added");
        byte[] existingDer = existingCertificate.RawData;
        byte[] addedDer = addedCertificate.RawData;
        string existingId = existingCertificate.GetCertHashString(HashAlgorithmName.SHA1);
        string addedId = addedCertificate.GetCertHashString(HashAlgorithmName.SHA1);
        byte[] existingBlob = MakeCertificateBlob(existingDer);
        byte[] foreignBlob = [0xF1, 0x00, 0x7E, 0xA9, 0x13, 0x44];
        Seed(policy, existingId, existingBlob, MakeEfsBlob(existingDer), foreignBlob);

        byte[] startingBytes = File.ReadAllBytes(GpoFileNames.PolPath(gpoRoot, GpoSide.Machine));
        var provider = new PublicKeyPolicyProvider(policy);
        SecurityPolicyFamilySnapshot before = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        SecurityPolicyEntryReadOutcome efs = Find(before, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId);
        bool initialRead = efs.Status == SecurityPolicyEntryReadStatus.Read &&
            efs.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
            efs.Entry.Configured.Value is SecurityPolicyCertificateReferenceListValue { Certificates.Length: 1 };
        E2EResults.Record(
            "secpol.public-key.efs-reads-configured-list",
            initialRead,
            $"Read status={efs.Status}; configured={efs.Entry?.Configured.Status}; error={efs.Error?.NativeErrorCode?.Code ?? "none"}; local GPO bytes={startingBytes.Length}.");

        var twoCertificates = new SecurityPolicyCertificateReferenceListValue(
        [
            Reference("EFS", existingId, existingDer, "Existing fixture certificate"),
            Reference("EFS", addedId, addedDer, "Added fixture certificate"),
        ]);
        SecurityPolicyApplyResult applied = await provider.ApplyAsync(
            ChangeSet(before, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, twoCertificates),
            CancellationToken.None);
        GpoSnapshot afterSave = new GpoStore(policy).Open();
        PolDocument document = afterSave.Machine.Pol ?? throw new AssertFailedException("Sandbox Registry.pol did not reopen.");
        PolRecord preservedCertificate = document.GetValue(EfsCertificatesKey + "\\" + existingId, "Blob")
            ?? throw new AssertFailedException("Existing EFS certificate record is missing.");
        PolRecord createdCertificate = document.GetValue(EfsCertificatesKey + "\\" + addedId, "Blob")
            ?? throw new AssertFailedException("New EFS certificate record is missing.");
        PolRecord aggregate = document.GetValue(EfsKey, "EfsBlob")
            ?? throw new AssertFailedException("Aggregate EfsBlob is missing.");
        string aggregateIds = string.Join("|", ReadEfsBlobCertificateIds(aggregate.Data.Span));
        bool representationsMatch = applied.Status == SecurityPolicyApplyStatus.Complete && applied.Wrote &&
            preservedCertificate.Data.Span.SequenceEqual(existingBlob) &&
            createdCertificate.Data.Span.SequenceEqual(MakeCertificateBlob(addedDer)) &&
            aggregate.Type == (uint)PolValueType.Binary &&
            aggregateIds == string.Join("|", existingId, addedId) &&
            IsEmptyKeyInstruction(document, EfsKey + @"\CRLs") &&
            IsEmptyKeyInstruction(document, EfsKey + @"\CTLs");
        E2EResults.Record(
            "secpol.public-key.efs-aggregate-and-per-certificate-match",
            representationsMatch,
            $"Apply={applied.Status}; wrote={applied.Wrote}; error={applied.Error?.NativeErrorCode?.Code ?? "none"}; ordered EfsBlob IDs={aggregateIds}; existing certificate bytes exact={preservedCertificate.Data.Span.SequenceEqual(existingBlob)}; CRLs/CTLs empty instructions={IsEmptyKeyInstruction(document, EfsKey + @"\CRLs")}/{IsEmptyKeyInstruction(document, EfsKey + @"\CTLs")}. ");

        SecurityPolicyFamilySnapshot after = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        SecurityPolicyEntryReadOutcome reread = Find(after, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId);
        bool orderedReadback = reread.Entry?.Configured.Value is SecurityPolicyCertificateReferenceListValue readList &&
            readList.Certificates.Select(certificate => certificate.CertificateId)
                .SequenceEqual([existingId, addedId], StringComparer.OrdinalIgnoreCase);
        E2EResults.Record(
            "secpol.public-key.efs-post-save-readback-order",
            orderedReadback,
            $"Read status={reread.Status}; ordered list={string.Join("|", (reread.Entry?.Configured.Value as SecurityPolicyCertificateReferenceListValue)?.Certificates.Select(item => item.CertificateId) ?? [])}.");

        string beforeStaleHash = Hash(GpoFileNames.PolPath(gpoRoot, GpoSide.Machine));
        SecurityPolicyApplyResult stale = await provider.ApplyAsync(
            ChangeSet(before, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, twoCertificates),
            CancellationToken.None);
        bool staleRefused = stale.Status == SecurityPolicyApplyStatus.StaleRevision &&
            Hash(GpoFileNames.PolPath(gpoRoot, GpoSide.Machine)) == beforeStaleHash;
        E2EResults.Record(
            "secpol.public-key.stale-revision-refuses-write",
            staleRefused,
            $"Stale status={stale.Status}; file unchanged={Hash(GpoFileNames.PolPath(gpoRoot, GpoSide.Machine)) == beforeStaleHash}.");

        SecurityPolicyApplyResult removed = await provider.ApplyAsync(
            new SecurityPolicyChangeSet(
                SecurityPolicyFamily.PublicKey,
                SecurityPolicyTarget.LocalMachine,
                after.Revision,
                [new SecurityPolicyRemoveValueChange(PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId)]),
            CancellationToken.None);
        PolDocument cleared = new GpoStore(policy).Open().Machine.Pol ?? throw new AssertFailedException("Sandbox Registry.pol did not reopen after removal.");
        bool removedOverrideOnly = removed.Status == SecurityPolicyApplyStatus.Complete && removed.Wrote &&
            cleared.GetValue(EfsKey, "EfsBlob") is null &&
            cleared.GetValue(EfsCertificatesKey + "\\" + existingId, "Blob") is null &&
            cleared.GetValue(EfsCertificatesKey + "\\" + addedId, "Blob") is null &&
            cleared.GetValue(ForeignKey, ForeignName)?.Data.Span.SequenceEqual(foreignBlob) == true;
        E2EResults.Record(
            "secpol.public-key.remove-last-agent-removes-override-and-keeps-foreign-record",
            removedOverrideOnly,
            $"Remove status={removed.Status}; foreign blob preserved={cleared.GetValue(ForeignKey, ForeignName)?.Data.Span.SequenceEqual(foreignBlob) == true}.");

        AssertNoFailuresSince(checkStart, "Public Key EFS representation, preservation, stale revision, or removal diverged.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyProvider_E2EFlavorRefusesWritesWithoutAnExplicitSandbox()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        var provider = new PublicKeyPolicyProvider();
        SecurityPolicyFamilySnapshot snapshot = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        using X509Certificate2 certificate = CreateEfsCertificate("read-only");
        var value = new SecurityPolicyCertificateReferenceListValue(
        [Reference("EFS", certificate.GetCertHashString(HashAlgorithmName.SHA1), certificate.RawData, "Read-only proof")]);
        SecurityPolicyApplyResult result = await provider.ApplyAsync(
            ChangeSet(snapshot, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, value), CancellationToken.None);
        E2EResults.Record(
            "secpol.public-key.e2e-default-provider-denies-write",
            result.Status == SecurityPolicyApplyStatus.ValidationRefused && !result.Wrote,
            $"Default E2E apply status={result.Status}; wrote={result.Wrote}.");
        AssertNoFailuresSince(checkStart, "The E2E provider exposed a writer without an explicit sandbox.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyProvider_RequiresRecoveryEkuAndNeverImportsCertificate()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string runRoot = GuiGate.Config.DataRootFor("secpol-public-key-recovery-eku");
        string gpoRoot = Path.Combine(runRoot, "sandbox-gpo");
        var policy = new SandboxGpoStorePolicy(gpoRoot, runRoot, Path.Combine(runRoot, "sandbox-backups"));
        var provider = new PublicKeyPolicyProvider(policy);
        SecurityPolicyFamilySnapshot before = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        string registryPolPath = GpoFileNames.PolPath(gpoRoot, GpoSide.Machine);

        using X509Certificate2 ordinaryEfs = CreateEfsCertificate("ordinary-efs", "1.3.6.1.4.1.311.10.3.4");
        var ordinaryValue = new SecurityPolicyCertificateReferenceListValue(
        [Reference("EFS", ordinaryEfs.GetCertHashString(HashAlgorithmName.SHA1), ordinaryEfs.RawData, "ordinary EFS")]);
        SecurityPolicyApplyResult wrongEku = await provider.ApplyAsync(
            ChangeSet(before, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, ordinaryValue), CancellationToken.None);
        bool noWriteForOrdinaryEfs = wrongEku.Status == SecurityPolicyApplyStatus.ValidationRefused &&
            !wrongEku.Wrote && !File.Exists(registryPolPath);
        E2EResults.Record(
            "secpol.public-key.ordinary-efs-eku-rejected-before-write",
            noWriteForOrdinaryEfs,
            $"Status={wrongEku.Status}; wrote={wrongEku.Wrote}; sandbox Registry.pol absent={noWriteForOrdinaryEfs}.");

        using X509Certificate2 recovery = CreateEfsCertificate("recovery-agent", "1.3.6.1.4.1.311.10.3.4.1");
        using X509Certificate2 publicOnly = X509CertificateLoader.LoadCertificate(recovery.RawData);
        string thumbprint = publicOnly.GetCertHashString(HashAlgorithmName.SHA1);
        var recoveryValue = new SecurityPolicyCertificateReferenceListValue(
        [Reference("EFS", thumbprint, publicOnly.RawData, "recovery agent")]);
        SecurityPolicyApplyResult accepted = await provider.ApplyAsync(
            ChangeSet(before, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, recoveryValue), CancellationToken.None);
        using var machineStore = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        machineStore.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        bool noMachineStoreImport = !machineStore.Certificates.Cast<X509Certificate2>()
            .Any(certificate => string.Equals(certificate.GetCertHashString(HashAlgorithmName.SHA1), thumbprint, StringComparison.OrdinalIgnoreCase));
        bool acceptedPublicOnly = accepted.Status == SecurityPolicyApplyStatus.Complete && accepted.Wrote &&
            !publicOnly.HasPrivateKey && noMachineStoreImport;
        E2EResults.Record(
            "secpol.public-key.recovery-eku-accepted-as-public-der-without-store-import",
            acceptedPublicOnly,
            $"Status={accepted.Status}; wrote={accepted.Wrote}; error={accepted.Error?.NativeErrorCode?.Code ?? "none"}; exported fixture has private key={publicOnly.HasPrivateKey}; machine My store contains certificate={ !noMachineStoreImport }.");

        AssertNoFailuresSince(checkStart, "EFS recovery EKU validation or certificate-store isolation failed.");
    }

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task PublicKeyProvider_RejectsOutOfDateAdmissionsButPreservesExistingExpiredAgent()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string runRoot = GuiGate.Config.DataRootFor("secpol-public-key-certificate-validity");
        string gpoRoot = Path.Combine(runRoot, "sandbox-gpo");
        var policy = new SandboxGpoStorePolicy(gpoRoot, runRoot, Path.Combine(runRoot, "sandbox-backups"));
        var provider = new PublicKeyPolicyProvider(policy);
        string registryPolPath = GpoFileNames.PolPath(gpoRoot, GpoSide.Machine);
        SecurityPolicyFamilySnapshot absent = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);

        using X509Certificate2 expired = CreateEfsCertificate(
            "expired-new-admission",
            notBefore: DateTimeOffset.UtcNow.AddDays(-30),
            notAfter: DateTimeOffset.UtcNow.AddDays(-10));
        using X509Certificate2 future = CreateEfsCertificate(
            "future-new-admission",
            notBefore: DateTimeOffset.UtcNow.AddDays(10),
            notAfter: DateTimeOffset.UtcNow.AddDays(30));
        var expiredValue = new SecurityPolicyCertificateReferenceListValue(
        [Reference("EFS", expired.GetCertHashString(HashAlgorithmName.SHA1), expired.RawData, "Expired new agent")]);
        var futureValue = new SecurityPolicyCertificateReferenceListValue(
        [Reference("EFS", future.GetCertHashString(HashAlgorithmName.SHA1), future.RawData, "Future new agent")]);
        SecurityPolicyApplyResult expiredNew = await provider.ApplyAsync(
            ChangeSet(absent, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, expiredValue), CancellationToken.None);
        bool expiredStopped = expiredNew.Status == SecurityPolicyApplyStatus.ValidationRefused && !expiredNew.Wrote &&
            expiredNew.Error?.NativeErrorCode?.Code == "CertificateExpired" && !File.Exists(registryPolPath);
        E2EResults.Record(
            "secpol.public-key.expired-new-admission-refused-before-write",
            expiredStopped,
            $"Status={expiredNew.Status}; code={expiredNew.Error?.NativeErrorCode?.Code ?? "none"}; wrote={expiredNew.Wrote}; Registry.pol absent={ !File.Exists(registryPolPath) }.");

        SecurityPolicyApplyResult futureNew = await provider.ApplyAsync(
            ChangeSet(absent, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, futureValue), CancellationToken.None);
        bool futureStopped = futureNew.Status == SecurityPolicyApplyStatus.ValidationRefused && !futureNew.Wrote &&
            futureNew.Error?.NativeErrorCode?.Code == "CertificateNotYetValid" && !File.Exists(registryPolPath);
        E2EResults.Record(
            "secpol.public-key-future-new-admission-refused-before-write",
            futureStopped,
            $"Status={futureNew.Status}; code={futureNew.Error?.NativeErrorCode?.Code ?? "none"}; wrote={futureNew.Wrote}; Registry.pol absent={ !File.Exists(registryPolPath) }.");

        string expiredId = expired.GetCertHashString(HashAlgorithmName.SHA1);
        byte[] originalExpiredBlob = MakeCertificateBlob(expired.RawData);
        byte[] foreignBlob = [0xA1, 0x11, 0x00, 0x7F];
        Seed(policy, expiredId, originalExpiredBlob, MakeEfsBlob(expired.RawData), foreignBlob);
        SecurityPolicyFamilySnapshot seeded = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        SecurityPolicyEntryReadOutcome seededEfs = Find(seeded, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId);
        SecurityPolicyCertificateReferenceListValue? existingList =
            seededEfs.Entry?.Configured.Value as SecurityPolicyCertificateReferenceListValue;
        bool expiredReadable = seededEfs.Status == SecurityPolicyEntryReadStatus.Read && existingList is { Certificates.Length: 1 } &&
            string.Equals(existingList.Certificates[0].CertificateId, expiredId, StringComparison.OrdinalIgnoreCase);
        E2EResults.Record(
            "secpol.public-key-existing-expired-agent-remains-readable",
            expiredReadable,
            $"Status={seededEfs.Status}; configured={seededEfs.Entry?.Configured.Status}; expired agent surfaced={expiredReadable}; DER bytes={existingList?.Certificates.FirstOrDefault()?.EncodedCertificate.Length ?? 0}.");

        using X509Certificate2 valid = CreateEfsCertificate("valid-admission");
        string validId = valid.GetCertHashString(HashAlgorithmName.SHA1);
        var withValid = new SecurityPolicyCertificateReferenceListValue(
        [
            existingList!.Certificates[0],
            Reference("EFS", validId, valid.RawData, "Valid new agent"),
        ]);
        SecurityPolicyApplyResult addValid = await provider.ApplyAsync(
            ChangeSet(seeded, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, withValid), CancellationToken.None);
        PolDocument afterKeep = new GpoStore(policy).Open().Machine.Pol
            ?? throw new AssertFailedException("Registry.pol was absent after applying a second recovery agent.");
        PolRecord? keptExpired = afterKeep.GetValue(EfsCertificatesKey + "\\" + expiredId, "Blob");
        bool oldAgentPreserved = addValid.Status == SecurityPolicyApplyStatus.Complete && addValid.Wrote &&
            keptExpired?.Data.Span.SequenceEqual(originalExpiredBlob) == true &&
            afterKeep.GetValue(EfsCertificatesKey + "\\" + validId, "Blob") is not null;
        E2EResults.Record(
            "secpol.public-key-expired-existing-agent-preserved-byte-for-byte-on-other-addition",
            oldAgentPreserved,
            $"Add status={addValid.Status}; wrote={addValid.Wrote}; expired Blob exact={keptExpired?.Data.Span.SequenceEqual(originalExpiredBlob) == true}; new valid Blob present={afterKeep.GetValue(EfsCertificatesKey + "\\" + validId, "Blob") is not null}.");

        SecurityPolicyFamilySnapshot afterAdd = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        var onlyValid = new SecurityPolicyCertificateReferenceListValue(
        [Reference("EFS", validId, valid.RawData, "Valid new agent")]);
        SecurityPolicyApplyResult removeExpired = await provider.ApplyAsync(
            ChangeSet(afterAdd, PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId, onlyValid),
            CancellationToken.None);
        PolDocument afterRemove = new GpoStore(policy).Open().Machine.Pol
            ?? throw new AssertFailedException("Registry.pol was absent after removing an existing expired agent.");
        SecurityPolicyFamilySnapshot afterExpiredRemoval = await provider.ReadAsync(
            new SecurityPolicyReadRequest(SecurityPolicyFamily.PublicKey), CancellationToken.None);
        SecurityPolicyCertificateReferenceListValue? remaining = Find(
            afterExpiredRemoval,
            PublicKeyPolicyProvider.EfsRecoveryAgentsEntryId).Entry?.Configured.Value as SecurityPolicyCertificateReferenceListValue;
        PolRecord? remainingValidBlob = afterRemove.GetValue(EfsCertificatesKey + "\\" + validId, "Blob");
        bool removalAvailable = removeExpired.Status == SecurityPolicyApplyStatus.Complete && removeExpired.Wrote &&
            afterRemove.GetValue(EfsCertificatesKey + "\\" + expiredId, "Blob") is null &&
            remainingValidBlob?.Data.Span.SequenceEqual(MakeCertificateBlob(valid.RawData)) == true &&
            remaining is { Certificates.Length: 1 } &&
            string.Equals(remaining.Certificates[0].CertificateId, validId, StringComparison.OrdinalIgnoreCase) &&
            remaining.Certificates[0].EncodedCertificate.AsSpan().SequenceEqual(valid.RawData) &&
            afterRemove.GetValue(ForeignKey, ForeignName)?.Data.Span.SequenceEqual(foreignBlob) == true;
        E2EResults.Record(
            "secpol.public-key-existing-expired-agent-can-be-removed-while-preserving-valid-agent",
            removalAvailable,
            $"Remove status={removeExpired.Status}; expired Blob removed={afterRemove.GetValue(EfsCertificatesKey + "\\" + expiredId, "Blob") is null}; valid Blob exact={remainingValidBlob?.Data.Span.SequenceEqual(MakeCertificateBlob(valid.RawData)) == true}; sole valid DER remains={remaining?.Certificates.Length == 1 && remaining.Certificates[0].EncodedCertificate.AsSpan().SequenceEqual(valid.RawData)}; foreign Blob preserved={afterRemove.GetValue(ForeignKey, ForeignName)?.Data.Span.SequenceEqual(foreignBlob) == true}.");

        AssertNoFailuresSince(checkStart, "EFS certificate validity admission or existing expired-agent preservation failed.");
    }

    private static void Seed(SandboxGpoStorePolicy policy, string thumbprint, byte[] certificateBlob, byte[] aggregate, byte[] foreignBlob)
    {
        var store = new GpoStore(policy);
        _ = store.Save(GpoSide.Machine, edit =>
        {
            PolDocument policyDocument = edit.Pol;
            policyDocument.SetValue(EfsCertificatesKey + "\\" + thumbprint, "Blob", PolValueType.Binary, certificateBlob);
            policyDocument.SetValue(EfsKey, "EfsBlob", PolValueType.Binary, aggregate);
            policyDocument.AddDeleteValuesInstruction(EfsKey + @"\CRLs");
            policyDocument.AddDeleteValuesInstruction(EfsKey + @"\CTLs");
            policyDocument.SetValue(ForeignKey, ForeignName, PolValueType.Binary, foreignBlob);
        });
    }

    internal static void SeedExpiredAgent(
        SandboxGpoStorePolicy policy,
        string thumbprint,
        byte[] encodedCertificate,
        byte[] foreignBlob) =>
        Seed(policy, thumbprint, MakeCertificateBlob(encodedCertificate), MakeEfsBlob(encodedCertificate), foreignBlob);

    private static SecurityPolicyEntryReadOutcome Find(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.Single(entry => entry.EntryId == entryId);

    private static SecurityPolicyChangeSet ChangeSet(
        SecurityPolicyFamilySnapshot snapshot,
        string entryId,
        SecurityPolicyValue value) => new(
            SecurityPolicyFamily.PublicKey,
            SecurityPolicyTarget.LocalMachine,
            snapshot.Revision,
            [new SecurityPolicySetValueChange(entryId, value)]);

    private static SecurityPolicyCertificateReference Reference(string store, string id, byte[] der, string label) =>
        new(store, id, ImmutableArray.CreateRange(der), label);

    private static bool IsEmptyKeyInstruction(PolDocument document, string key)
    {
        IReadOnlyList<PolRecord> records = document.GetRecords(key);
        return records.Count == 1 && records[0].ValueName == "**delvals." &&
            records[0].Type == (uint)PolValueType.String &&
            records[0].Data.Span.SequenceEqual(new byte[] { 0x20, 0x00, 0x00, 0x00 });
    }

    private static byte[] MakeCertificateBlob(byte[] der)
    {
        byte[] result = new byte[12 + der.Length];
        new byte[] { 0x20, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00 }.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), checked((uint)der.Length));
        der.CopyTo(result, 12);
        return result;
    }

    private static byte[] MakeEfsBlob(byte[] der)
    {
        byte[] result = new byte[8 + 32 + der.Length];
        new byte[] { 0x01, 0x00, 0x01, 0x00 }.CopyTo(result, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), checked((uint)(32 + der.Length)));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), checked((uint)(28 + der.Length)));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(20), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(24), checked((uint)der.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(28), 28);
        der.CopyTo(result, 40);
        return result;
    }

    private static IEnumerable<string> ReadEfsBlobCertificateIds(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < 8 || !blob[..4].SequenceEqual(new byte[] { 0x01, 0x00, 0x01, 0x00 }))
        {
            throw new InvalidDataException("EfsBlob has an invalid header.");
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(blob[4..]);
        if (count is 0 or > 1024) throw new InvalidDataException("EfsBlob has an invalid key count.");
        int cursor = 8;
        var ids = new List<string>(checked((int)count));
        for (uint index = 0; index < count; index++)
        {
            if (blob.Length - cursor < 32) throw new InvalidDataException("EfsBlob key header is truncated.");
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(blob[cursor..]);
            uint certificateLength = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 16)..]);
            uint certificateOffset = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 20)..]);
            if (length < 32 || length > blob.Length - cursor || certificateLength is 0 or > 1_048_576 ||
                certificateOffset < 28 || certificateOffset > length - 4 || certificateLength > length - 4 - certificateOffset)
            {
                throw new InvalidDataException("EfsBlob key lengths are invalid.");
            }

            int derOffset = checked(cursor + 4 + (int)certificateOffset);
            using X509Certificate2 certificate = X509CertificateLoader.LoadCertificate(blob.Slice(derOffset, checked((int)certificateLength)));
            ids.Add(certificate.GetCertHashString(HashAlgorithmName.SHA1));
            cursor = checked(cursor + (int)length);
        }

        if (cursor != blob.Length) throw new InvalidDataException("EfsBlob contains trailing bytes.");
        return ids;
    }

    private static X509Certificate2 CreateEfsCertificate(
        string label,
        string ekuOid = "1.3.6.1.4.1.311.10.3.4.1",
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=BWC Public Key " + label, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var usages = new OidCollection { new Oid(ekuOid) };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usages, critical: true));
        return request.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-1),
            notAfter ?? DateTimeOffset.UtcNow.AddDays(14));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void AssertNoFailuresSince(int checkStart, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(checkStart);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
#endif
