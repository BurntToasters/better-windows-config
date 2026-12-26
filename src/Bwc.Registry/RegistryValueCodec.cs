using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Bwc.Registry;

/// <summary>
/// Lossless encode and decode helpers for the common registry value types. Decoders are
/// tolerant of odd byte lengths so data read from the registry never fails merely because it
/// was written by an unusual producer.
/// </summary>
public static class RegistryValueCodec
{
    /// <summary>
    /// Decodes UTF-16LE text for display and stops at the first NUL. An odd trailing byte is
    /// ignored because it cannot form a complete UTF-16 code unit.
    /// </summary>
    public static string DecodeString(ReadOnlySpan<byte> data)
    {
        string raw = DecodeStringRaw(data);
        int nul = raw.IndexOf('\0');
        return nul >= 0 ? raw[..nul] : raw;
    }

    /// <summary>
    /// Decodes every complete UTF-16LE code unit, including NUL characters and any stored
    /// terminator. An odd trailing byte is ignored. An unpaired surrogate is kept as it is, not
    /// replaced, so the caller can tell that the data cannot be written as text.
    /// </summary>
    public static string DecodeStringRaw(ReadOnlySpan<byte> data)
    {
        int length = data.Length - (data.Length % 2);
        var units = new char[length / 2];

        for (int index = 0; index < units.Length; index += 1)
        {
            int offset = index * 2;
            units[index] = (char)(data[offset] | (data[offset + 1] << 8));
        }

        return new string(units);
    }

    /// <summary>Encodes text as UTF-16LE with one terminating NUL.</summary>
    public static byte[] EncodeString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        byte[] result = new byte[(value.Length * 2) + 2];
        CopyUnits(value, result);
        return result;
    }

    // Copied, not encoded: an encoder replaces an unpaired surrogate, so an edit elsewhere in the text would change it.
    private static void CopyUnits(ReadOnlySpan<char> text, Span<byte> destination) =>
        MemoryMarshal.AsBytes(text).CopyTo(destination);

    public static bool IsValidDword(ReadOnlySpan<byte> data) => data.Length == 4;

    public static bool IsValidQword(ReadOnlySpan<byte> data) => data.Length == 8;

    public static uint DecodeDword(ReadOnlySpan<byte> data)
    {
        if (!IsValidDword(data))
        {
            throw new ArgumentException("A REG_DWORD value must be exactly 4 bytes.", nameof(data));
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(data);
    }

    public static uint DecodeDwordBigEndian(ReadOnlySpan<byte> data)
    {
        if (!IsValidDword(data))
        {
            throw new ArgumentException("A REG_DWORD value must be exactly 4 bytes.", nameof(data));
        }

        return BinaryPrimitives.ReadUInt32BigEndian(data);
    }

    public static byte[] EncodeDword(uint value)
    {
        byte[] result = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(result, value);
        return result;
    }

    public static byte[] EncodeDwordBigEndian(uint value)
    {
        byte[] result = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(result, value);
        return result;
    }

    public static ulong DecodeQword(ReadOnlySpan<byte> data)
    {
        if (!IsValidQword(data))
        {
            throw new ArgumentException("A REG_QWORD value must be exactly 8 bytes.", nameof(data));
        }

        return BinaryPrimitives.ReadUInt64LittleEndian(data);
    }

    public static byte[] EncodeQword(ulong value)
    {
        byte[] result = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(result, value);
        return result;
    }

    /// <summary>
    /// Splits UTF-16LE multi-string data on NUL. Interior empty strings are preserved. A
    /// trailing single NUL is treated as one terminator and a trailing double NUL as the
    /// classic list terminator. The encoding cannot distinguish an empty list from one empty
    /// string when both use the same two NUL bytes.
    /// </summary>
    public static MultiStringDecodeResult DecodeMultiString(ReadOnlySpan<byte> data)
    {
        // A stray odd byte is not part of any code unit, so the terminator is decided on the prefix.
        int length = data.Length - (data.Length % 2);
        bool hasDoubleNullTerminator = HasDoubleNullTerminator(data[..length]);
        string text = DecodeStringRaw(data[..length]);

        if (text.Length == 0)
        {
            return new MultiStringDecodeResult(Array.Empty<string>(), hasDoubleNullTerminator);
        }

        int contentLength = text.Length;
        if (hasDoubleNullTerminator && contentLength >= 2)
        {
            contentLength -= 2;
        }
        else if (text[contentLength - 1] == '\0')
        {
            contentLength -= 1;
        }

        if (contentLength == 0)
        {
            return new MultiStringDecodeResult(Array.Empty<string>(), hasDoubleNullTerminator);
        }

        return new MultiStringDecodeResult(
            text[..contentLength].Split('\0'),
            hasDoubleNullTerminator);
    }

    /// <summary>Joins strings with NUL and appends the classic double-NUL terminator.</summary>
    public static byte[] EncodeMultiString(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        StringBuilder builder = new();
        foreach (string value in values)
        {
            builder.Append(value);
            builder.Append('\0');
        }

        builder.Append('\0');

        if (values.Count == 0)
        {
            builder.Append('\0');
        }

        byte[] result = new byte[builder.Length * 2];
        CopyUnits(builder.ToString(), result);
        return result;
    }

    /// <summary>
    /// Encodes the strings for a value that was read as <paramref name="original"/>. When the strings
    /// are the ones decoded from the original, the original bytes are returned unchanged. Otherwise the
    /// strings are encoded and the odd trailing byte of the original, which
    /// <see cref="DecodeMultiString"/> ignores, is kept after them.
    /// </summary>
    public static byte[] EncodeMultiString(IReadOnlyList<string> values, ReadOnlySpan<byte> original)
    {
        ArgumentNullException.ThrowIfNull(values);

        if (DecodeMultiString(original).Strings.SequenceEqual(values))
        {
            return original.ToArray();
        }

        byte[] encoded = EncodeMultiString(values);
        if (original.Length % 2 == 0)
        {
            return encoded;
        }

        byte[] result = new byte[encoded.Length + 1];
        encoded.CopyTo(result, 0);
        result[^1] = original[^1];
        return result;
    }

    private static bool HasDoubleNullTerminator(ReadOnlySpan<byte> data) =>
        data.Length >= 4
        && data[^1] == 0
        && data[^2] == 0
        && data[^3] == 0
        && data[^4] == 0;
}

/// <summary>The strings and terminator observation from <see cref="RegistryValueCodec.DecodeMultiString"/>.</summary>
public sealed class MultiStringDecodeResult
{
    public MultiStringDecodeResult(IReadOnlyList<string> strings, bool hasDoubleNullTerminator)
    {
        ArgumentNullException.ThrowIfNull(strings);

        Strings = strings;
        HasDoubleNullTerminator = hasDoubleNullTerminator;
    }

    public IReadOnlyList<string> Strings { get; }

    public bool HasDoubleNullTerminator { get; }
}
