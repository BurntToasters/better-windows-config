using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.NetworkList;

/// <summary>Reads the local machine Registry.pol model without saving, refreshing, or touching user policy.</summary>
internal sealed class NetworkListLocalPolicyReader
{
    public const string PolicyRoot = @"SOFTWARE\Policies\Microsoft\Windows NT\CurrentVersion\NetworkList\Signatures";
    public const string SourceLabel = @"Machine\Registry.pol";
    public const int MaxDisplayedRecords = 512;
    private const int MaxDisplayedDataBytes = 256;
    private const int MaxDisplayedTextChars = 512;
    private const int MaxSourceIdentityBytes = 64 * 1024 * 1024;

    private readonly GpoStore _store;

    public NetworkListLocalPolicyReader(GpoStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public NetworkListLocalPolicyInventory Read(CancellationToken cancellationToken)
    {
        string sourcePath = GpoFileNames.PolPath(_store.Policy.GpoRoot, GpoSide.Machine);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            GpoSnapshot snapshot = _store.Open(cancellationToken);
            GpoSideSnapshot machine = snapshot.Machine;
            if (!machine.PolExists)
            {
                return EmptyState(
                    NetworkListLocalPolicySourceStatus.Missing,
                    sourcePath,
                    "RegistryPolMissing",
                    "The local machine Registry.pol file is absent.");
            }

            if (machine.Pol is null)
            {
                return FromFailure(sourcePath, machine.PolFailure);
            }

            byte[] canonicalBytes = machine.Pol.ToBytes();
            if (canonicalBytes.Length > MaxSourceIdentityBytes)
            {
                return EmptyState(
                    NetworkListLocalPolicySourceStatus.Failed,
                    sourcePath,
                    "RegistryPolTooLarge",
                    "The parsed local machine Registry.pol exceeds the bounded snapshot identity size.");
            }

            var records = ImmutableArray.CreateBuilder<NetworkListLocalPolicyRecord>();
            int parsedUniqueEntryCount = 0;
            bool storedDataTruncated = false;
            foreach (PolRecord record in machine.Pol.EnumerateRecords())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsWithinPolicyRoot(record.Key))
                {
                    continue;
                }

                parsedUniqueEntryCount++;
                if (records.Count < MaxDisplayedRecords)
                {
                    NetworkListLocalPolicyRecord displayed = Describe(record);
                    records.Add(displayed);
                    storedDataTruncated |= displayed.StoredDataTruncated;
                }
            }

            return new NetworkListLocalPolicyInventory(
                NetworkListLocalPolicySourceStatus.Available,
                SourceLabel,
                sourcePath,
                SnapshotIdentity(sourcePath, "available", canonicalBytes),
                parsedUniqueEntryCount,
                records.ToImmutable(),
                parsedUniqueEntryCount > records.Count,
                storedDataTruncated,
                null,
                null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            NetworkListLocalPolicySourceStatus state = IsAccessDenied(error)
                ? NetworkListLocalPolicySourceStatus.Denied
                : NetworkListLocalPolicySourceStatus.Failed;
            string code = ErrorCode(error);
            string detail = state == NetworkListLocalPolicySourceStatus.Denied
                ? "Access to the local machine Registry.pol was denied."
                : "The local machine Registry.pol could not be read.";
            return EmptyState(state, sourcePath, code, detail);
        }
    }

    public static bool IsWithinPolicyRoot(string key) =>
        string.Equals(key, PolicyRoot, StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith(PolicyRoot + "\\", StringComparison.OrdinalIgnoreCase);

    private static NetworkListLocalPolicyInventory FromFailure(string sourcePath, Exception? error)
    {
        if (error is PolFormatException format)
        {
            return EmptyState(
                NetworkListLocalPolicySourceStatus.Malformed,
                sourcePath,
                format.Reason.ToString(),
                $"Registry.pol is malformed at byte offset {format.Offset} ({format.Reason}).");
        }

        if (error is GpoStoreException { Win32Error: 5 })
        {
            return EmptyState(
                NetworkListLocalPolicySourceStatus.Denied,
                sourcePath,
                "Win32_5",
                "Access to the local machine Registry.pol was denied (Win32 5).");
        }

        string code = ErrorCode(error);
        string detail = error is null
            ? "The local machine Registry.pol read failed without a diagnostic."
            : $"The local machine Registry.pol read failed ({code}).";
        return EmptyState(NetworkListLocalPolicySourceStatus.Failed, sourcePath, code, detail);
    }

    private static bool IsAccessDenied(Exception error) =>
        error is UnauthorizedAccessException ||
        error is GpoStoreException { Win32Error: 5 };

    private static string ErrorCode(Exception? error) => error switch
    {
        null => "UnknownFailure",
        GpoStoreException store when store.Win32Error != 0 => $"Win32_{store.Win32Error}",
        GpoStoreException store => store.Reason.ToString(),
        PolFormatException format => format.Reason.ToString(),
        UnauthorizedAccessException => "AccessDenied",
        IOException => "IoFailure",
        _ => error.GetType().Name,
    };

    private static NetworkListLocalPolicyInventory EmptyState(
        NetworkListLocalPolicySourceStatus state,
        string sourcePath,
        string? errorCode,
        string? errorDetail) =>
        new(
            state,
            SourceLabel,
            sourcePath,
            SnapshotIdentity(sourcePath, state.ToString().ToLowerInvariant(), Encoding.UTF8.GetBytes(errorCode ?? string.Empty)),
            0,
            ImmutableArray<NetworkListLocalPolicyRecord>.Empty,
            false,
            false,
            errorCode,
            errorDetail);

    private static NetworkListLocalPolicyRecord Describe(PolRecord record)
    {
        NetworkListLocalPolicyRecordClassification classification;
        string storedData;
        bool truncated;

        if (record.IsInstruction)
        {
            classification = NetworkListLocalPolicyRecordClassification.Directive;
            (storedData, truncated) = RawHex(record.Data.Span);
        }
        else if (TryReadStoredValue(record.Type, record.Data.Span, out storedData, out truncated))
        {
            classification = NetworkListLocalPolicyRecordClassification.Value;
        }
        else
        {
            classification = NetworkListLocalPolicyRecordClassification.Opaque;
            (storedData, truncated) = RawHex(record.Data.Span);
        }

        return new NetworkListLocalPolicyRecord(
            StableRecordIdentity(record.Key, record.ValueName),
            SourceLabel,
            record.Key,
            record.ValueName,
            record.Type,
            RegistryTypeName(record.Type),
            classification,
            storedData,
            record.Data.Length,
            truncated);
    }

    private static string StableRecordIdentity(string key, string valueName)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(key.ToUpperInvariant());
        byte[] valueNameBytes = Encoding.UTF8.GetBytes(valueName.ToUpperInvariant());
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendFramed(hash, keyBytes);
        AppendFramed(hash, valueNameBytes);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void AppendFramed(IncrementalHash hash, ReadOnlySpan<byte> bytes)
    {
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static bool TryReadStoredValue(uint type, ReadOnlySpan<byte> data, out string display, out bool truncated)
    {
        display = string.Empty;
        truncated = false;
        switch (type)
        {
            case 1: // REG_SZ
            case 2: // REG_EXPAND_SZ; text is shown literally, never expanded.
                if (!TryDecodeUtf16(data, out string? text))
                {
                    return false;
                }

                display = EscapeText(text, out truncated);
                return true;
            case 7: // REG_MULTI_SZ; the NUL separators are shown literally.
                if (!IsValidMultiString(data) || !TryDecodeUtf16(data, out string? multiString))
                {
                    return false;
                }

                display = EscapeText(multiString, out truncated);
                return true;
            case 4: // REG_DWORD
                if (data.Length != sizeof(uint))
                {
                    return false;
                }

                uint dword = BinaryPrimitives.ReadUInt32LittleEndian(data);
                display = dword.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    " (0x" + dword.ToString("X8", System.Globalization.CultureInfo.InvariantCulture) + ")";
                return true;
            case 11: // REG_QWORD
                if (data.Length != sizeof(ulong))
                {
                    return false;
                }

                ulong qword = BinaryPrimitives.ReadUInt64LittleEndian(data);
                display = qword.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    " (0x" + qword.ToString("X16", System.Globalization.CultureInfo.InvariantCulture) + ")";
                return true;
            default:
                return false;
        }
    }

    private static bool TryDecodeUtf16(ReadOnlySpan<byte> data, out string text)
    {
        text = string.Empty;
        if (data.Length < 2 || data.Length % 2 != 0 || BinaryPrimitives.ReadUInt16LittleEndian(data[^2..]) != 0)
        {
            return false;
        }

        try
        {
            text = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true)
                .GetString(data[..^2]);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool IsValidMultiString(ReadOnlySpan<byte> data)
    {
        if (data.Length < sizeof(ushort) || data.Length % sizeof(ushort) != 0)
        {
            return false;
        }

        int unitCount = data.Length / sizeof(ushort);

        // Windows accepts the empty sequence as one null; also accept the conventional double-null form.
        if (unitCount == 1)
        {
            return MultiStringUnitAt(data, 0) == 0;
        }

        if (unitCount == 2)
        {
            return MultiStringUnitAt(data, 0) == 0 && MultiStringUnitAt(data, 1) == 0;
        }

        int cursor = 0;
        while (cursor < unitCount)
        {
            int terminator = cursor;
            while (terminator < unitCount && MultiStringUnitAt(data, terminator) != 0)
            {
                terminator++;
            }

            if (terminator == unitCount || terminator == cursor)
            {
                return false;
            }

            int sequenceTerminator = terminator + 1;
            if (sequenceTerminator < unitCount && MultiStringUnitAt(data, sequenceTerminator) == 0)
            {
                return sequenceTerminator == unitCount - 1;
            }

            cursor = sequenceTerminator;
        }

        return false;
    }

    private static ushort MultiStringUnitAt(ReadOnlySpan<byte> data, int index) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data[(index * sizeof(ushort))..]);

    private static string EscapeText(string value, out bool truncated)
    {
        var result = new StringBuilder(Math.Min(value.Length + 8, MaxDisplayedTextChars));
        int index = 0;
        truncated = false;
        while (index < value.Length)
        {
            char character = value[index];
            int characterCount = 1;
            string token;
            if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                token = value.Substring(index, 2);
                characterCount = 2;
            }
            else if (char.IsSurrogate(character))
            {
                token = "\\u" + ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture);
            }
            else
            {
                token = character switch
                {
                    '\0' => "\\0",
                    '\r' => "\\r",
                    '\n' => "\\n",
                    '\t' => "\\t",
                    '\\' => "\\\\",
                    _ when char.IsControl(character) => "\\u" + ((int)character).ToString("X4", System.Globalization.CultureInfo.InvariantCulture),
                    _ => character.ToString(),
                };
            }

            int nextIndex = index + characterCount;
            bool hasMore = nextIndex < value.Length;
            if (result.Length + token.Length + (hasMore ? 1 : 0) > MaxDisplayedTextChars)
            {
                truncated = true;
                break;
            }

            result.Append(token);
            index = nextIndex;
        }

        if (index < value.Length)
        {
            truncated = true;
        }

        if (truncated)
        {
            result.Append('…');
        }

        return result.ToString();
    }

    private static (string Display, bool Truncated) RawHex(ReadOnlySpan<byte> data)
    {
        int length = Math.Min(data.Length, MaxDisplayedDataBytes);
        var result = new StringBuilder(length * 3 + 32);
        for (int index = 0; index < length; index++)
        {
            if (index > 0)
            {
                result.Append(' ');
            }

            result.Append(data[index].ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }

        bool truncated = data.Length > length;
        if (truncated)
        {
            result.Append(" … (")
                .Append((data.Length - length).ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(" bytes omitted by display bound)");
        }

        return (result.ToString(), truncated);
    }

    private static string RegistryTypeName(uint type) => type switch
    {
        0 => "REG_NONE",
        1 => "REG_SZ",
        2 => "REG_EXPAND_SZ",
        3 => "REG_BINARY",
        4 => "REG_DWORD",
        5 => "REG_DWORD_BIG_ENDIAN",
        6 => "REG_LINK",
        7 => "REG_MULTI_SZ",
        8 => "REG_RESOURCE_LIST",
        9 => "REG_FULL_RESOURCE_DESCRIPTOR",
        10 => "REG_RESOURCE_REQUIREMENTS_LIST",
        11 => "REG_QWORD",
        _ => "REG_TYPE_" + type.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string SnapshotIdentity(string sourcePath, string state, ReadOnlySpan<byte> modelBytes)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(sourcePath));
        hash.AppendData([0]);
        hash.AppendData(Encoding.UTF8.GetBytes(state));
        hash.AppendData([0]);
        hash.AppendData(modelBytes);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
