using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using Bwc.Gpo.Pol;
using Microsoft.Win32;

namespace Bwc.SecurityPolicy.PublicKey;

/// <summary>Strict MS-GPEF codec for the Local GPO per-certificate records and aggregate EfsBlob.</summary>
internal static class EfsRecoveryPolicyCodec
{
    internal const string PolicyKey = @"Software\Policies\Microsoft\SystemCertificates\EFS";
    internal const string CertificatesKey = PolicyKey + @"\Certificates";
    internal const string FileRecoveryOid = "1.3.6.1.4.1.311.10.3.4.1";
    private const int MaximumBlobLength = 1_048_576;
    private const int MaximumAgents = 1024;
    private const uint BinaryType = (uint)PolValueType.Binary;
    private const uint StringType = (uint)PolValueType.String;
    private static ReadOnlySpan<byte> CertificateHeader => [0x20, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00];
    private static ReadOnlySpan<byte> AggregateHeader => [0x01, 0x00, 0x01, 0x00];
    private static ReadOnlySpan<byte> DeleteValuesData => [0x20, 0x00, 0x00, 0x00];
    private static readonly ImmutableHashSet<uint> SupportedCertificatePropertyIds =
        [2, 3, 4, 6, 9, 11, 13, 15, 20, 21, 22, 24, 25, 27, 28, 29];

    internal sealed record StoredAgent(
        SecurityPolicyCertificateReference Reference,
        ImmutableArray<byte> CertificateBlob,
        ImmutableArray<byte> AggregateSid);

    internal sealed record Policy(ImmutableArray<StoredAgent> Agents);

    internal sealed record ReadResult(bool IsAbsent, Policy? Policy, string? FailureCode, string? FailureMessage)
    {
        public static ReadResult Absent { get; } = new(true, null, null, null);
        public static ReadResult Failed(string code, string message) => new(false, null, code, message);
        public static ReadResult Read(Policy policy) => new(false, policy, null, null);
    }

    internal static ReadResult ReadLocal(PolDocument policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        string[] keys = policy.GetKeys().ToArray();
        bool hasPolicyRecords = keys.Any(key => IsSameOrBelow(key, PolicyKey));
        if (!hasPolicyRecords)
        {
            return ReadResult.Absent;
        }

        try
        {
            return Read(policy);
        }
        catch (EfsFormatException error)
        {
            return ReadResult.Failed(error.Code, error.Message);
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException or OverflowException)
        {
            return ReadResult.Failed("EfsCertificateInvalid", "The Local GPO EFS certificate data is invalid.");
        }
    }

    internal static ReadResult ReadEffectiveRegistry()
    {
        try
        {
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Policies\Microsoft\SystemCertificates\EFS",
                writable: false);
            if (root is null)
            {
                return ReadResult.Read(new Policy(ImmutableArray<StoredAgent>.Empty));
            }

            PolDocument document = PolDocument.Create();
            object? aggregateValue = root.GetValue("EfsBlob", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (aggregateValue is byte[] aggregateBytes)
            {
                document.SetValue(PolicyKey, "EfsBlob", PolValueType.Binary, aggregateBytes);
            }
            else if (aggregateValue is not null)
            {
                return ReadResult.Failed("EfsBlobTypeInvalid", "The effective EFS aggregate has an unexpected registry type.");
            }

            using (RegistryKey? certificates = root.OpenSubKey("Certificates", writable: false))
            {
                if (certificates is not null)
                {
                    foreach (string thumbprint in certificates.GetSubKeyNames())
                    {
                        using RegistryKey? certificateKey = certificates.OpenSubKey(thumbprint, writable: false);
                        if (certificateKey is null) continue;
                        object? blob = certificateKey.GetValue("Blob", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (blob is byte[] certificateBytes)
                        {
                            document.SetValue(CertificatesKey + "\\" + thumbprint, "Blob", PolValueType.Binary, certificateBytes);
                        }
                        else
                        {
                            return ReadResult.Failed("CertificateBlobTypeInvalid", "An effective EFS certificate has an unexpected registry type.");
                        }
                    }
                }
            }

            foreach (string emptySubkey in new[] { "CRLs", "CTLs" })
            {
                using RegistryKey? child = root.OpenSubKey(emptySubkey, writable: false);
                if (child is null) continue;
                if (child.GetValueNames().Length != 0)
                {
                    return ReadResult.Failed("EfsEmptySubkeyContainsValues", "An effective EFS CRL or CTL subkey is not empty.");
                }

                document.AddDeleteValuesInstruction(PolicyKey + "\\" + emptySubkey);
            }

            return Read(document);
        }
        catch (UnauthorizedAccessException)
        {
            return ReadResult.Failed("5", "Access to the effective EFS recovery policy was denied.");
        }
        catch (System.Security.SecurityException)
        {
            return ReadResult.Failed("5", "Access to the effective EFS recovery policy was denied.");
        }
        catch (EfsFormatException error)
        {
            return ReadResult.Failed(error.Code, error.Message);
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException or OverflowException or IOException)
        {
            return ReadResult.Failed("EfsEffectiveReadFailed", "The effective EFS recovery policy could not be read.");
        }
    }

    internal static void ValidateSelectedList(SecurityPolicyCertificateReferenceListValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Certificates.IsDefaultOrEmpty || value.Certificates.Length > MaximumAgents)
        {
            throw new EfsFormatException("EfsAgentCountInvalid", "An EFS recovery policy requires between one and 1024 certificates.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SecurityPolicyCertificateReference certificate in value.Certificates)
        {
            if (!string.Equals(certificate.StoreId, "EFS", StringComparison.Ordinal))
            {
                throw new EfsFormatException("CertificateStoreInvalid", "A recovery-agent reference is not scoped to the EFS policy collection.");
            }

            if (!seen.Add(certificate.CertificateId))
            {
                throw new EfsFormatException("DuplicateCertificate", "An EFS recovery certificate appears more than once.");
            }

            using X509Certificate2 parsed = LoadCertificate(certificate.EncodedCertificate.AsSpan());
            if (!string.Equals(parsed.GetCertHashString(HashAlgorithmName.SHA1), certificate.CertificateId, StringComparison.OrdinalIgnoreCase))
            {
                throw new EfsFormatException("CertificateThumbprintMismatch", "A recovery-agent certificate does not match its SHA-1 identity.");
            }

            using RSA? rsa = parsed.GetRSAPublicKey();
            using ECDsa? ecdsa = parsed.GetECDsaPublicKey();
            if (rsa is null && ecdsa is null)
            {
                throw new EfsFormatException("CertificatePublicKeyUnsupported", "An EFS recovery certificate must contain an RSA or ECC public key.");
            }

            X509EnhancedKeyUsageExtension[] ekuExtensions = parsed.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
            if (ekuExtensions.Length != 1 ||
                !ekuExtensions[0].EnhancedKeyUsages.Cast<Oid>().Any(oid => string.Equals(oid.Value, FileRecoveryOid, StringComparison.Ordinal)))
            {
                throw new EfsFormatException("CertificatePurposeUnsupported", "The selected certificate is not enabled for EFS file recovery.");
            }
        }
    }

    internal static void ValidateNewAdmissions(
        SecurityPolicyCertificateReferenceListValue desired,
        SecurityPolicyCertificateReferenceListValue? current,
        DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(desired);
        var existingIds = current?.Certificates
            .Select(item => item.CertificateId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (SecurityPolicyCertificateReference reference in desired.Certificates)
        {
            if (existingIds.Contains(reference.CertificateId))
            {
                continue;
            }

            using X509Certificate2 certificate = LoadCertificate(reference.EncodedCertificate.AsSpan());
            if (certificate.NotBefore.ToUniversalTime() > utcNow)
            {
                throw new EfsFormatException(
                    "CertificateNotYetValid",
                    "A newly selected EFS recovery certificate is not yet valid.");
            }

            if (certificate.NotAfter.ToUniversalTime() < utcNow)
            {
                throw new EfsFormatException(
                    "CertificateExpired",
                    "A newly selected EFS recovery certificate has expired.");
            }
        }
    }

    internal static byte[] CreateCertificateBlob(ReadOnlySpan<byte> der)
    {
        if (der.IsEmpty || der.Length > MaximumBlobLength - 12)
        {
            throw new EfsFormatException("CertificateLengthInvalid", "The EFS recovery certificate is outside the supported size range.");
        }

        byte[] result = new byte[checked(12 + der.Length)];
        CertificateHeader.CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), checked((uint)der.Length));
        der.CopyTo(result.AsSpan(12));
        return result;
    }

    internal static byte[] CreateAggregate(IReadOnlyList<StoredAgent> orderedAgents)
    {
        if (orderedAgents.Count is 0 or > MaximumAgents)
        {
            throw new EfsFormatException("EfsAgentCountInvalid", "An EFS aggregate must contain a positive, bounded certificate count.");
        }

        long totalLength = 8;
        foreach (StoredAgent agent in orderedAgents)
        {
            totalLength = checked(totalLength + 32 + agent.AggregateSid.Length + agent.Reference.EncodedCertificate.Length);
        }

        if (totalLength > MaximumBlobLength)
        {
            throw new EfsFormatException("EfsAggregateTooLarge", "The EFS aggregate exceeds the supported size limit.");
        }

        byte[] result = new byte[checked((int)totalLength)];
        AggregateHeader.CopyTo(result);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), checked((uint)orderedAgents.Count));
        int cursor = 8;
        foreach (StoredAgent agent in orderedAgents)
        {
            int sidLength = agent.AggregateSid.Length;
            int certificateLength = agent.Reference.EncodedCertificate.Length;
            int entryLength = checked(32 + sidLength + certificateLength);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor), checked((uint)entryLength));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor + 4), checked((uint)(entryLength - 4)));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor + 8), sidLength == 0 ? 0u : 28u);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor + 12), 2u);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor + 16), checked((uint)certificateLength));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(cursor + 20), checked((uint)(28 + sidLength)));
            agent.AggregateSid.AsSpan().CopyTo(result.AsSpan(cursor + 32));
            agent.Reference.EncodedCertificate.AsSpan().CopyTo(result.AsSpan(cursor + 32 + sidLength));
            cursor = checked(cursor + entryLength);
        }

        return result;
    }

    internal static string? ValidateForEdit(PolDocument policy)
    {
        string[] keys = policy.GetKeys().Where(key => IsSameOrBelow(key, PolicyKey)).ToArray();
        if (keys.Length == 0) return null;

        ReadResult read = ReadLocal(policy);
        if (read.Policy is null)
        {
            throw new EfsFormatException(read.FailureCode ?? "EfsPolicyInvalid", read.FailureMessage ?? "The Local GPO EFS policy is not editable.");
        }

        string certRootPrefix = CertificatesKey + "\\";
        foreach (string key in keys)
        {
            if (key.StartsWith(certRootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                IReadOnlyList<PolRecord> records = policy.GetRecords(key);
                if (records.Count != 1 || !string.Equals(records[0].ValueName, "Blob", StringComparison.OrdinalIgnoreCase))
                {
                    throw new EfsFormatException("CertificateKeyHasUnknownRecords", "An EFS certificate key contains records this editor cannot safely preserve.");
                }
            }
        }

        return null;
    }

    internal static void SetPolicy(PolDocument policy, SecurityPolicyCertificateReferenceListValue value)
    {
        ValidateSelectedList(value);
        ValidateForEdit(policy);
        ReadResult existingRead = ReadLocal(policy);
        Dictionary<string, StoredAgent> existing = existingRead.Policy?.Agents
            .ToDictionary(agent => agent.Reference.CertificateId, StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, StoredAgent>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<StoredAgent>(value.Certificates.Length);
        foreach (SecurityPolicyCertificateReference reference in value.Certificates)
        {
            if (existing.TryGetValue(reference.CertificateId, out StoredAgent? stored))
            {
                if (!stored.Reference.EncodedCertificate.AsSpan().SequenceEqual(reference.EncodedCertificate.AsSpan()))
                {
                    throw new EfsFormatException("ThumbprintCollision", "An existing EFS recovery thumbprint maps to different certificate bytes.");
                }

                ordered.Add(stored with { Reference = reference });
            }
            else
            {
                ordered.Add(new StoredAgent(reference, ImmutableArray.CreateRange(CreateCertificateBlob(reference.EncodedCertificate.AsSpan())), ImmutableArray<byte>.Empty));
            }
        }

        var desiredIds = new HashSet<string>(ordered.Select(agent => agent.Reference.CertificateId), StringComparer.OrdinalIgnoreCase);
        foreach (StoredAgent stale in existing.Values.Where(agent => !desiredIds.Contains(agent.Reference.CertificateId)))
        {
            string certificateKey = CertificatesKey + "\\" + stale.Reference.CertificateId;
            policy.RemoveValue(certificateKey, "Blob");
            _ = policy.RemoveInstructions(certificateKey, "Blob");
        }

        foreach (StoredAgent agent in ordered)
        {
            string certificateKey = CertificatesKey + "\\" + agent.Reference.CertificateId;
            policy.RemoveInstructions(certificateKey, "Blob");
            policy.SetValue(certificateKey, "Blob", PolValueType.Binary, agent.CertificateBlob.AsSpan());
        }

        policy.AddDeleteValuesInstruction(PolicyKey + @"\CRLs");
        policy.AddDeleteValuesInstruction(PolicyKey + @"\CTLs");
        policy.RemoveInstructions(PolicyKey, "EfsBlob");
        policy.SetValue(PolicyKey, "EfsBlob", PolValueType.Binary, CreateAggregate(ordered));
    }

    internal static void RemovePolicy(PolDocument policy)
    {
        ValidateForEdit(policy);
        ReadResult read = ReadLocal(policy);
        if (read.Policy is null) return;
        foreach (StoredAgent agent in read.Policy.Agents)
        {
            string certificateKey = CertificatesKey + "\\" + agent.Reference.CertificateId;
            policy.RemoveValue(certificateKey, "Blob");
            _ = policy.RemoveInstructions(certificateKey, "Blob");
        }

        policy.RemoveValue(PolicyKey, "EfsBlob");
        _ = policy.RemoveInstructions(PolicyKey, "EfsBlob");
        foreach (string subkey in new[] { "CRLs", "CTLs" })
        {
            policy.RemoveDeleteValuesInstruction(PolicyKey + "\\" + subkey);
        }
    }

    private static ReadResult Read(PolDocument policy, Func<string, string, byte[]?> getLocalValue)
    {
        byte[]? aggregate = getLocalValue(PolicyKey, "EfsBlob");
        string certPrefix = CertificatesKey + "\\";
        string[] certificateKeys = policy.GetKeys()
            .Where(key => key.StartsWith(certPrefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (aggregate is null && certificateKeys.Length == 0)
        {
            bool emptyMarkers = IsDeleteValuesInstruction(policy, PolicyKey + @"\CRLs") ||
                IsDeleteValuesInstruction(policy, PolicyKey + @"\CTLs");
            if (!emptyMarkers) return ReadResult.Absent;
            throw new EfsFormatException("EfsAggregateMissing", "The Local GPO contains empty EFS subkey instructions without a recovery-agent aggregate.");
        }

        if (aggregate is null || certificateKeys.Length == 0)
        {
            throw new EfsFormatException("EfsRepresentationsIncomplete", "The per-certificate EFS records and aggregate are not both present.");
        }

        if (!IsDeleteValuesInstruction(policy, PolicyKey + @"\CRLs") || !IsDeleteValuesInstruction(policy, PolicyKey + @"\CTLs"))
        {
            throw new EfsFormatException("EfsEmptySubkeysMissing", "The EFS recovery policy does not declare both required empty CRL and CTL subkeys.");
        }

        var byThumbprint = new Dictionary<string, StoredAgent>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in certificateKeys)
        {
            string tail = key[certPrefix.Length..];
            if (tail.Contains('\\') || tail.Length != 40 || !tail.All(Uri.IsHexDigit))
            {
                throw new EfsFormatException("CertificateKeyInvalid", "An EFS certificate key is not named by a 40-character SHA-1 thumbprint.");
            }

            IReadOnlyList<PolRecord> records = policy.GetRecords(key);
            if (records.Count != 1 || !string.Equals(records[0].ValueName, "Blob", StringComparison.OrdinalIgnoreCase) || records[0].Type != BinaryType)
            {
                throw new EfsFormatException("CertificateBlobRecordInvalid", "An EFS certificate key must contain exactly one binary Blob value.");
            }

            byte[] serialized = records[0].Data.ToArray();
            byte[] der = ParseCertificateBlob(serialized);
            using X509Certificate2 certificate = LoadCertificate(der);
            string actualThumbprint = certificate.GetCertHashString(HashAlgorithmName.SHA1);
            if (!string.Equals(tail, actualThumbprint, StringComparison.OrdinalIgnoreCase))
            {
                throw new EfsFormatException("CertificateThumbprintMismatch", "An EFS certificate key does not match the certificate's SHA-1 identity.");
            }

            var reference = new SecurityPolicyCertificateReference(
                "EFS",
                actualThumbprint,
                ImmutableArray.CreateRange(der),
                certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false));
            if (!byThumbprint.TryAdd(actualThumbprint, new StoredAgent(reference, ImmutableArray.CreateRange(serialized), ImmutableArray<byte>.Empty)))
            {
                throw new EfsFormatException("DuplicateCertificate", "The Local GPO contains duplicate EFS recovery-agent thumbprints.");
            }
        }

        ImmutableArray<EfsAggregateAgent> aggregateAgents = ParseAggregate(aggregate);
        if (aggregateAgents.Length != byThumbprint.Count)
        {
            throw new EfsFormatException("EfsAggregateMembershipMismatch", "The EFS aggregate and per-certificate keys have different counts.");
        }

        var ordered = ImmutableArray.CreateBuilder<StoredAgent>(aggregateAgents.Length);
        var aggregateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (EfsAggregateAgent item in aggregateAgents)
        {
            string thumbprint = item.Reference.CertificateId;
            if (!aggregateIds.Add(thumbprint) || !byThumbprint.TryGetValue(thumbprint, out StoredAgent? stored) ||
                !stored.Reference.EncodedCertificate.AsSpan().SequenceEqual(item.Reference.EncodedCertificate.AsSpan()))
            {
                throw new EfsFormatException("EfsAggregateMembershipMismatch", "The EFS aggregate certificate identities do not match the per-certificate keys.");
            }

            ordered.Add(stored with { AggregateSid = item.Sid });
        }

        return ReadResult.Read(new Policy(ordered.ToImmutable()));
    }

    private static ReadResult Read(PolDocument policy)
    {
        byte[]? Get(string key, string valueName)
        {
            PolRecord? record = policy.GetValue(key, valueName);
            if (record is null) return null;
            if (record.Type != BinaryType)
            {
                throw new EfsFormatException("EfsBlobTypeInvalid", "An EFS certificate value has an unexpected Registry.pol type.");
            }

            return record.Data.ToArray();
        }

        return Read(policy, Get);
    }

    private static bool IsDeleteValuesInstruction(PolDocument policy, string key)
    {
        IReadOnlyList<PolRecord> records = policy.GetRecords(key);
        return records.Count == 1 &&
            string.Equals(records[0].ValueName, "**delvals.", StringComparison.OrdinalIgnoreCase) &&
            records[0].Type == StringType && records[0].Data.Span.SequenceEqual(DeleteValuesData);
    }

    private static byte[] ParseCertificateBlob(ReadOnlySpan<byte> blob)
    {
        if (blob.IsEmpty || blob.Length > MaximumBlobLength)
        {
            throw new EfsFormatException("CertificateBlobLengthInvalid", "An EFS certificate Blob has an invalid size.");
        }

        int cursor = 0;
        while (cursor <= blob.Length - 12)
        {
            if (blob.Slice(cursor, 8).SequenceEqual(CertificateHeader))
            {
                uint certificateLength = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 8)..]);
                if (certificateLength is 0 or > MaximumBlobLength || certificateLength != (uint)(blob.Length - cursor - 12))
                {
                    throw new EfsFormatException("CertificateDerLengthInvalid", "An EFS certificate Blob has an invalid DER length.");
                }

                byte[] der = blob.Slice(cursor + 12, checked((int)certificateLength)).ToArray();
                using X509Certificate2 _ = LoadCertificate(der);
                return der;
            }

            uint propertyId = BinaryPrimitives.ReadUInt32LittleEndian(blob[cursor..]);
            if (!SupportedCertificatePropertyIds.Contains(propertyId))
            {
                throw new EfsFormatException("CertificatePropertyUnsupported", "An EFS certificate Blob contains an unrecognized property descriptor.");
            }

            if (blob.Length - cursor < 12 || BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 4)..]) != 1)
            {
                throw new EfsFormatException("CertificatePropertyHeaderInvalid", "An EFS certificate property header is malformed.");
            }

            uint propertyLength = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 8)..]);
            if (propertyLength > MaximumBlobLength || propertyLength > blob.Length - cursor - 12)
            {
                throw new EfsFormatException("CertificatePropertyLengthInvalid", "An EFS certificate property exceeds its serialized bounds.");
            }

            cursor = checked(cursor + 12 + (int)propertyLength);
        }

        throw new EfsFormatException("CertificateDerMissing", "An EFS certificate Blob does not contain an encoded certificate.");
    }

    private sealed record EfsAggregateAgent(SecurityPolicyCertificateReference Reference, ImmutableArray<byte> Sid);

    private static ImmutableArray<EfsAggregateAgent> ParseAggregate(ReadOnlySpan<byte> blob)
    {
        if (blob.Length < 8 || blob.Length > MaximumBlobLength || !blob[..4].SequenceEqual(AggregateHeader))
        {
            throw new EfsFormatException("EfsAggregateHeaderInvalid", "The EFS aggregate header is invalid.");
        }

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(blob[4..]);
        if (count is 0 or > MaximumAgents)
        {
            throw new EfsFormatException("EfsAgentCountInvalid", "The EFS aggregate must contain a positive, bounded recovery-agent count.");
        }

        var result = ImmutableArray.CreateBuilder<EfsAggregateAgent>(checked((int)count));
        int cursor = 8;
        for (uint index = 0; index < count; index++)
        {
            if (blob.Length - cursor < 32)
            {
                throw new EfsFormatException("EfsKeyHeaderTruncated", "The EFS aggregate contains a truncated key header.");
            }

            uint length1 = BinaryPrimitives.ReadUInt32LittleEndian(blob[cursor..]);
            uint length2 = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 4)..]);
            uint sidOffset = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 8)..]);
            uint reserved1 = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 12)..]);
            uint certificateLength = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 16)..]);
            uint certificateOffset = BinaryPrimitives.ReadUInt32LittleEndian(blob[(cursor + 20)..]);
            if (length1 < 32 || length1 > blob.Length - cursor || length2 != length1 - 4 || reserved1 != 2 ||
                certificateLength is 0 or > MaximumBlobLength || certificateOffset < 28)
            {
                throw new EfsFormatException("EfsKeyHeaderInvalid", "An EFS aggregate key has an invalid length or reserved field.");
            }

            int sidLength = 0;
            ImmutableArray<byte> sid = ImmutableArray<byte>.Empty;
            if (sidOffset != 0)
            {
                if (sidOffset != 28 || certificateOffset < sidOffset + 8)
                {
                    throw new EfsFormatException("EfsSidOffsetInvalid", "An EFS aggregate key has an unsupported SID offset.");
                }

                int sidAbsolute = checked(cursor + 4 + (int)sidOffset);
                if (sidAbsolute > cursor + (int)length1 - 8)
                {
                    throw new EfsFormatException("EfsSidTruncated", "An EFS aggregate SID is truncated.");
                }

                byte subAuthorityCount = blob[sidAbsolute + 1];
                sidLength = checked(8 + (subAuthorityCount * 4));
                if (sidLength > (int)length1 - 32 || certificateOffset != sidOffset + (uint)sidLength)
                {
                    throw new EfsFormatException("EfsSidLengthInvalid", "An EFS aggregate SID length is invalid.");
                }

                byte[] sidBytes = blob.Slice(sidAbsolute, sidLength).ToArray();
                _ = new SecurityIdentifier(sidBytes, 0);
                sid = ImmutableArray.CreateRange(sidBytes);
            }
            else if (certificateOffset != 28)
            {
                throw new EfsFormatException("EfsCertificateOffsetInvalid", "An EFS aggregate key without a SID has an invalid certificate offset.");
            }

            int certificateAbsolute = checked(cursor + 4 + (int)certificateOffset);
            if (certificateAbsolute < cursor + 32 + sidLength ||
                certificateLength > (uint)(cursor + (int)length1 - certificateAbsolute))
            {
                throw new EfsFormatException("EfsCertificateLengthInvalid", "An EFS aggregate certificate is outside its key bounds.");
            }

            byte[] der = blob.Slice(certificateAbsolute, checked((int)certificateLength)).ToArray();
            using X509Certificate2 certificate = LoadCertificate(der);
            string thumbprint = certificate.GetCertHashString(HashAlgorithmName.SHA1);
            var reference = new SecurityPolicyCertificateReference(
                "EFS",
                thumbprint,
                ImmutableArray.CreateRange(der),
                certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false));
            result.Add(new EfsAggregateAgent(reference, sid));
            cursor = checked(cursor + (int)length1);
        }

        if (cursor != blob.Length)
        {
            throw new EfsFormatException("EfsAggregateTrailingData", "The EFS aggregate contains trailing data after its declared key count.");
        }

        return result.ToImmutable();
    }

    private static X509Certificate2 LoadCertificate(ReadOnlySpan<byte> der)
    {
        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadCertificate(der);
        }
        catch (CryptographicException error)
        {
            throw new EfsFormatException("CertificateDerInvalid", "An EFS recovery certificate is not valid DER.", error);
        }

        if (!certificate.RawData.AsSpan().SequenceEqual(der))
        {
            certificate.Dispose();
            throw new EfsFormatException("CertificateDerInvalid", "An EFS recovery certificate contains trailing or non-canonical data.");
        }

        return certificate;
    }

    private static bool IsSameOrBelow(string key, string root) =>
        string.Equals(key, root, StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

    internal sealed class EfsFormatException : Exception
    {
        public string Code { get; }

        public EfsFormatException(string code, string message, Exception? innerException = null)
            : base(message, innerException)
        {
            Code = code;
        }
    }
}
