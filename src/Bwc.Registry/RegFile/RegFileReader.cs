using System.Text;

namespace Bwc.Registry;

/// <summary>
/// Parses classic regedit `.reg` text into an immutable document. The format is detected from
/// the BOM and header; the parser never writes to the registry and never returns a partial
/// document.
/// </summary>
/// <remarks>
/// <see cref="Parse(Stream)"/> and <see cref="ParseFile(string)"/> are strict: the first malformed
/// line throws. <see cref="ParseLenient(Stream)"/> and <see cref="ParseFileLenient(string)"/> match
/// classic regedit import: a malformed line is skipped and listed in
/// <see cref="RegFileDocument.Problems"/>, and only a file-level problem throws, with a
/// <see cref="RegFileParseException.Refusal"/> other than <see cref="RegFileRefusal.None"/>.
/// </remarks>
public static class RegFileReader
{
    /// <summary>Reads the stream from its current position to the end and parses it strictly.</summary>
    public static RegFileDocument Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);

        return ParseBytes(buffer.ToArray(), strict: true);
    }

    /// <summary>Reads and parses a `.reg` file strictly.</summary>
    public static RegFileDocument ParseFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        return ParseBytes(File.ReadAllBytes(path), strict: true);
    }

    /// <summary>Reads the stream from its current position to the end and parses it the way classic regedit imports.</summary>
    public static RegFileDocument ParseLenient(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);

        return ParseBytes(buffer.ToArray(), strict: false);
    }

    /// <summary>Reads and parses a `.reg` file the way classic regedit imports it.</summary>
    public static RegFileDocument ParseFileLenient(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        return ParseBytes(File.ReadAllBytes(path), strict: false);
    }

    private static RegFileDocument ParseBytes(byte[] bytes, bool strict)
    {
        string text = Decode(bytes);

        // Classic ignores blanks before the header, but not a blank line or a comment.
        int start = text.AsSpan().IndexOfAnyExcept(' ', '\t');
        ReadOnlySpan<char> header = start < 0 ? default : text.AsSpan(start);

        if (header.StartsWith(RegFileEncoding.V5Header, StringComparison.Ordinal))
        {
            // Classic reads the rest of this line as a line of its own.
            return new RegFileParser(text, start + RegFileEncoding.V5Header.Length, RegFileFormat.V5, strict).Parse();
        }

        int lineEnd = header.IndexOfAny('\r', '\n');
        ReadOnlySpan<char> line = lineEnd < 0 ? header : header[..lineEnd];

        if (line.TrimEnd(" \t").SequenceEqual(RegFileEncoding.Regedit4Header))
        {
            return new RegFileParser(text, start + line.Length, RegFileFormat.Regedit4, strict).Parse();
        }

        throw NotRegistryFile("The .reg header is missing or not recognized.");
    }

    private static string Decode(byte[] bytes)
    {
        // A binary hive starts with the lowercase signature "regf". It is not a script, so it is refused before decoding.
        if (bytes.AsSpan().StartsWith("regf"u8))
        {
            throw new RegFileParseException(
                "The file is a binary registry hive, not a registry script.",
                1,
                1,
                RegFileRefusal.BinaryHive);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            // Copied, not decoded: a name or text can hold an unpaired surrogate, which a decoder replaces. An odd
            // last byte is ignored, as classic does.
            return RegistryValueCodec.DecodeStringRaw(bytes.AsSpan(2));
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            throw NotRegistryFile("UTF-16 big-endian .reg files are not supported.");
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        return RegFileEncoding.AnsiEncoding.GetString(bytes);
    }

    private static RegFileParseException NotRegistryFile(string message) =>
        new(message, 1, 1, RegFileRefusal.NotRegistryFile);
}
