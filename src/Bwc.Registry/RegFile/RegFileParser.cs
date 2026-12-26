using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Bwc.Registry;

/// <summary>
/// Parses the text after the header of a `.reg` file. The rules are measured against Windows, see
/// docs/failure-modes/reg-import.md. A strict parser throws at the first line that is not valid. The other
/// one skips that line, lists it, and goes on, as classic regedit does.
/// </summary>
internal sealed class RegFileParser
{
    private const string FullRootPrefix = "HKEY_";
    private const int MaxTypeDigits = 8;

    private readonly string _text;
    private readonly RegFileFormat _format;
    private readonly bool _strict;
    private readonly int[] _lineStarts;
    private readonly List<RegFileKey> _keys = new();
    private readonly List<RegFileProblem> _problems = new();
    private Section? _section;
    private int _index;

    internal RegFileParser(string text, int start, RegFileFormat format, bool strict)
    {
        _text = text;
        _index = start;
        _format = format;
        _strict = strict;

        var lineStarts = new List<int> { 0 };

        for (int position = 0; position < text.Length; position += 1)
        {
            if (text[position] == '\n')
            {
                lineStarts.Add(position + 1);
            }
        }

        _lineStarts = lineStarts.ToArray();
    }

    private bool AtEnd => _index >= _text.Length;

    internal RegFileDocument Parse()
    {
        while (true)
        {
            SkipBlankLinesAndComments();

            if (AtEnd)
            {
                break;
            }

            try
            {
                if (Peek() == '[')
                {
                    // Closed first, so the values after a bad key line never land in the section before it.
                    CloseSection();
                    _section = ParseKeyHeader();
                    continue;
                }

                int start = _index;
                RegFileValue value = ParseValue();

                if (_section is null)
                {
                    Report(Error(start, "A value line must follow a key section."));
                }
                else
                {
                    _section.Values.Add(value);
                }
            }
            catch (RegFileParseException error) when (!_strict)
            {
                Report(error);
                SkipBrokenLine();
            }
        }

        CloseSection();

        return new RegFileDocument(_format, _keys, _problems);
    }

    private void Report(RegFileParseException error)
    {
        if (_strict)
        {
            throw error;
        }

        _problems.Add(new RegFileProblem(error.Line, error.Column, error.Detail));
    }

    private void CloseSection()
    {
        if (_section is not null)
        {
            _keys.Add(new RegFileKey(_section.Path, _section.Values, _section.Delete, _section.Line));
            _section = null;
        }
    }

    private Section ParseKeyHeader()
    {
        int line = LineOf(_index);
        Advance();

        // The last ']' of the line ends the path, because a key name can hold one.
        int lineEnd = FindLineEnd();
        int close = _text.LastIndexOf(']', lineEnd - 1, lineEnd - _index);

        if (close < 0)
        {
            throw Error(lineEnd, "A key section is missing the closing ']'.");
        }

        bool delete = _text[_index] == '-';

        if (delete)
        {
            Advance();
        }

        string path = ParseKeyPath(_index, _text[_index..close]);

        // Classic ignores what follows the path. In a file of our own there is nothing.
        _index = _strict ? close + 1 : lineEnd;
        ExpectEndOfLine();

        return new Section(path, delete, line);
    }

    // Classic wants the full name of a root, ignores empty parts, and takes "." and ".." as names.
    private string ParseKeyPath(int start, string text)
    {
        if (text.Length == 0)
        {
            throw Error(start, "A key section must contain a registry path.");
        }

        string[] parts = text.Split('\\');

        if (!parts[0].StartsWith(FullRootPrefix, StringComparison.OrdinalIgnoreCase)
            || !RegistryPath.TryParse(parts[0], out _))
        {
            throw Error(start, $"The key path '{text}' does not start with the full name of a registry root.");
        }

        parts = Array.FindAll(parts, part => part.Length > 0);

        foreach (string part in parts)
        {
            if (!RegistryPath.IsValidEnumeratedName(part))
            {
                throw Error(start, $"The key path has a segment '{part}' that is not allowed.");
            }
        }

        return string.Join('\\', parts);
    }

    private RegFileValue ParseValue()
    {
        int line = LineOf(_index);
        string name;

        if (Peek() == '@')
        {
            Advance();
            name = string.Empty;
        }
        else if (Peek() == '"')
        {
            name = ParseQuotedString("value name");
        }
        else
        {
            throw Error(
                _index,
                "A value line must begin with @ or a quoted value name.");
        }

        SkipHorizontalWhitespace();

        if (Peek() != '=')
        {
            throw Error(_index, "A value line is missing '='.");
        }

        Advance();
        SkipHorizontalWhitespace();

        if (Peek() == '-')
        {
            Advance();
            ExpectEndOfLine();
            return new RegFileValue(name, 0, Array.Empty<byte>(), delete: true, line: line);
        }

        if (Peek() == '"')
        {
            string text = ParseQuotedString("string value");
            ExpectEndOfLine();
            return new RegFileValue(name, 1, RegistryValueCodec.EncodeString(text), line: line);
        }

        if (TryConsume("dword:"))
        {
            return new RegFileValue(name, 4, ParseDword(), line: line);
        }

        if (TryConsume("hex"))
        {
            return ParseHexValue(name, line);
        }

        throw Error(
            _index,
            "The value data is not a string, dword, hex, or delete marker.");
    }

    private RegFileValue ParseHexValue(string name, int line)
    {
        uint type = 3;

        if (Peek() == '(')
        {
            Advance();
            int typeStart = _index;

            while (IsHexDigit(Peek()))
            {
                Advance();
            }

            int digits = _index - typeStart;

            if (digits == 0)
            {
                throw Error(typeStart, "A hex type number is missing.");
            }

            if (digits > MaxTypeDigits)
            {
                throw Error(typeStart, "The hex type number is too large.");
            }

            type = uint.Parse(
                _text.AsSpan(typeStart, digits),
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture);

            if (Peek() != ')')
            {
                throw Error(_index, "A hex type number is missing the closing ')'.");
            }

            Advance();
        }

        if (Peek() != ':')
        {
            throw Error(_index, "A hex value is missing ':'.");
        }

        Advance();
        byte[] data = ParseHexData();

        if (_format == RegFileFormat.Regedit4 && RegFileEncoding.HoldsAnsiHex(type))
        {
            data = RegFileEncoding.ConvertAnsiToUnicodeBytes(data);
        }

        return new RegFileValue(name, type, data, line: line);
    }

    private byte[] ParseDword()
    {
        SkipHorizontalWhitespace();
        uint value = 0;
        int digits = 0;

        while (IsHexDigit(Peek()))
        {
            if (digits == 8)
            {
                throw Error(
                    _index,
                    "A dword value must have at most eight hexadecimal digits.");
            }

            value = (value << 4) | (uint)HexValue(Peek());
            digits += 1;
            Advance();
        }

        if (digits == 0)
        {
            throw Error(
                _index,
                "A dword value must have one to eight hexadecimal digits.");
        }

        ExpectEndOfLine();

        byte[] data = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, value);
        return data;
    }

    private byte[] ParseHexData()
    {
        var bytes = new List<byte>();
        SkipHorizontalWhitespace();

        // Before the first byte and after each comma: a byte, a continuation, or the end of the value.
        while (!AtEndOfData())
        {
            if (Peek() == '\\' && !MoveToContinuationLine())
            {
                return bytes.ToArray();
            }

            bytes.Add(ParseHexByte());
            SkipHorizontalWhitespace();

            if (AtEndOfData())
            {
                break;
            }

            if (Peek() != ',')
            {
                throw Error(
                    _index,
                    Peek() == '\\'
                        ? "A hex line continuation needs a comma before the backslash."
                        : "Unexpected character in hex data.");
            }

            Advance();
            SkipHorizontalWhitespace();
        }

        ExpectEndOfLine();
        return bytes.ToArray();
    }

    private byte ParseHexByte()
    {
        int start = _index;

        if (!IsHexDigit(Peek()))
        {
            throw Error(start, "A hex value contains an invalid hexadecimal digit.");
        }

        int value = HexValue(Peek());
        Advance();

        if (IsHexDigit(Peek()))
        {
            value = (value << 4) | HexValue(Peek());
            Advance();
        }
        else if (_strict)
        {
            throw Error(start, "A hex byte must have exactly two hexadecimal digits.");
        }

        return (byte)value;
    }

    // Moves from the backslash to the next line that holds bytes. Returns false when the file ends first: the
    // value then keeps the bytes read so far. The line found has to start with a byte, and is lost if it does not.
    private bool MoveToContinuationLine()
    {
        int backslash = _index;
        Advance();
        SkipHorizontalWhitespace();

        if (!AtEndOfData())
        {
            throw Error(
                backslash,
                "A hex line continuation must be the last character on its line.");
        }

        SkipBlankLinesAndComments();

        if (AtEnd && _strict)
        {
            throw Error(
                backslash,
                "A hex line continuation reaches the end of the file.");
        }

        return !AtEnd;
    }

    private string ParseQuotedString(string what)
    {
        int start = _index;

        try
        {
            return ReadQuotedString(what);
        }
        catch (RegFileParseException) when (!_strict)
        {
            SkipPastString(start);
            throw;
        }
    }

    // Moves past the closing quote of a string that did not parse, honoring the escape rules. Without a closing
    // quote, the rest of the file is skipped, so no line inside an open string runs as a key or a value.
    // Classic runs those lines, and a delete line in a text with line breaks then deletes a key.
    private void SkipPastString(int quote)
    {
        int position = quote + 1;

        while (position < _text.Length && _text[position] != '"')
        {
            position += _text[position] == '\\' ? 2 : 1;
        }

        int end = Math.Min(position, _text.Length);

        // A quote at the start of a line may as well open the name of a value. If a key line was skipped, that
        // value belongs to the skipped key, so no section is known until the next key line.
        if (LineStartsAt(end) && SkippedKeyLine(quote, end))
        {
            CloseSection();
        }

        _index = Math.Min(end + 1, _text.Length);
    }

    private bool SkippedKeyLine(int start, int end)
    {
        for (int position = _text.IndexOf('[', start, end - start);
             position >= 0;
             position = _text.IndexOf('[', position + 1, end - position - 1))
        {
            if (LineStartsAt(position))
            {
                return true;
            }
        }

        return false;
    }

    // Reports whether only blanks stand before position on its line.
    private bool LineStartsAt(int position)
    {
        do
        {
            position -= 1;
        }
        while (position >= 0 && IsBlank(_text[position]));

        return position < 0 || IsLineEnd(_text[position]);
    }

    private string ReadQuotedString(string what)
    {
        int start = _index;
        Advance();
        var builder = new StringBuilder();

        while (!AtEnd)
        {
            char character = Peek();

            if (character == '"')
            {
                Advance();
                return builder.ToString();
            }

            if (IsLineEnd(character))
            {
                throw Error(start, $"The {what} is missing its closing quote.");
            }

            if (character == '\\')
            {
                int escapeStart = _index;
                Advance();

                if (AtEnd)
                {
                    throw Error(
                        escapeStart,
                        "A quoted string ends with an incomplete escape sequence.");
                }

                char escape = Peek();
                Advance();
                builder.Append(escape switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    _ => throw Error(
                        escapeStart,
                        $"The escape sequence '\\{escape}' is not recognized."),
                });
                continue;
            }

            builder.Append(character);
            Advance();
        }

        throw Error(start, $"The {what} is missing its closing quote.");
    }

    private void SkipBlankLinesAndComments()
    {
        while (true)
        {
            SkipHorizontalWhitespace();

            if (AtEnd || !AtEndOfData())
            {
                return;
            }

            SkipRestOfLine();
        }
    }

    // Skips the rest of a line that did not parse, and the lines of bytes that go on with it. Those are not lines
    // of their own, so they are not listed again.
    private void SkipBrokenLine()
    {
        bool continued;

        do
        {
            int last = FindLineEnd() - 1;

            while (last >= 0 && IsBlank(_text[last]))
            {
                last -= 1;
            }

            continued = last >= 0 && _text[last] == '\\';
            SkipRestOfLine();

            if (continued)
            {
                SkipHorizontalWhitespace();
            }
        }
        while (continued && IsHexDigit(Peek()));
    }

    private void SkipRestOfLine()
    {
        _index = FindLineEnd();

        if (!AtEnd && Peek() == '\r')
        {
            Advance();
        }

        if (!AtEnd && Peek() == '\n')
        {
            Advance();
        }
    }

    // A comment can follow a value of every form.
    private void ExpectEndOfLine()
    {
        SkipHorizontalWhitespace();

        if (!AtEndOfData())
        {
            throw Error(
                _index,
                "Unexpected characters at the end of the line.");
        }

        SkipRestOfLine();
    }

    private bool AtEndOfData() => AtEnd || Peek() == ';' || IsLineEnd(Peek());

    private void SkipHorizontalWhitespace()
    {
        while (!AtEnd && IsBlank(Peek()))
        {
            Advance();
        }
    }

    private int FindLineEnd()
    {
        int position = _index;

        while (position < _text.Length && !IsLineEnd(_text[position]))
        {
            position += 1;
        }

        return position;
    }

    private bool TryConsume(string token)
    {
        if (string.CompareOrdinal(_text, _index, token, 0, token.Length) != 0)
        {
            return false;
        }

        _index += token.Length;
        return true;
    }

    private char Peek() => AtEnd ? '\0' : _text[_index];

    private void Advance() => _index += 1;

    private static bool IsBlank(char character) => character is ' ' or '\t';

    private static bool IsLineEnd(char character) => character is '\r' or '\n';

    private static bool IsHexDigit(char character) => char.IsAsciiHexDigit(character);

    private static int HexValue(char character) => character switch
    {
        >= '0' and <= '9' => character - '0',
        >= 'a' and <= 'f' => character - 'a' + 10,
        _ => character - 'A' + 10,
    };

    private int LineOf(int position)
    {
        int found = Array.BinarySearch(_lineStarts, position);
        return found < 0 ? ~found : found + 1;
    }

    private RegFileParseException Error(int position, string message)
    {
        int line = LineOf(position);
        return new RegFileParseException(message, line, position - _lineStarts[line - 1] + 1);
    }

    private sealed record Section(string Path, bool Delete, int Line)
    {
        public List<RegFileValue> Values { get; } = new();
    }
}
