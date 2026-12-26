using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.SecurityTemplates;

/// <summary>A template cannot be parsed or edited without guessing.</summary>
public sealed class SecurityTemplateFormatException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Loss-minimizing parser/editor for the supported part of GptTmpl.inf.</summary>
internal sealed class SecurityTemplateDocument : IGpoSettingDocument
{
    internal const int MaxBytes = 4 * 1024 * 1024;
    private static readonly UnicodeEncoding Utf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly Regex Decimal = new("^[0-9]+$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly List<Line> _lines;
    private readonly byte[] _baseline;
    private readonly string _newLine;

    private SecurityTemplateDocument(List<Line> lines, byte[] baseline)
    {
        _lines = lines;
        _baseline = baseline;
        _newLine = _lines.Select(line => line.Terminator).FirstOrDefault(terminator => terminator.Length > 0) ?? "\r\n";
    }

    public bool HasChanges => !ToBytes().AsSpan().SequenceEqual(_baseline);

    internal static SecurityTemplateDocument CreateEmpty()
    {
        const string initial = "[Unicode]\r\nUnicode=yes\r\n[Version]\r\nsignature=\"$CHICAGO$\"\r\nRevision=1\r\n";
        var bytes = AddPreamble(Utf16Le.GetBytes(initial));
        return Parse(bytes);
    }

    internal static SecurityTemplateDocument Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new SecurityTemplateFormatException($"GptTmpl.inf is larger than {MaxBytes} bytes.");
        }

        if (!bytes.StartsWith<byte>([0xFF, 0xFE]))
        {
            throw new SecurityTemplateFormatException("GptTmpl.inf must be UTF-16LE with a byte-order mark.");
        }

        string text;
        try
        {
            text = Utf16Le.GetString(bytes[2..]);
        }
        catch (DecoderFallbackException error)
        {
            throw new SecurityTemplateFormatException("GptTmpl.inf contains invalid UTF-16LE text.", error);
        }

        var lines = SplitLines(text);
        ValidatePreamble(lines);
        return new SecurityTemplateDocument(lines, bytes.ToArray());
    }

    internal SecurityTemplateEntry ReadEntry(SecurityTemplateSettingKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var occurrences = FindAssignments(key);
        if (occurrences.Error is not null)
        {
            return new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Failed, occurrences.Matches.Length > 0, null, occurrences.Error);
        }

        if (occurrences.Matches.Length == 0)
        {
            return new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Read, false, null, null);
        }

        if (occurrences.Matches.Length != 1)
        {
            return new SecurityTemplateEntry(
                key,
                SecurityTemplateReadStatus.Unsupported,
                true,
                null,
                new SecurityTemplateFormatException($"The template contains more than one '{key.NativeName}' assignment."));
        }

        try
        {
            return new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Read, true, ParseValue(key, occurrences.Matches[0].Value), null);
        }
        catch (Exception error) when (error is FormatException or OverflowException or ArgumentException or SecurityTemplateFormatException)
        {
            return new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Unsupported, true, null, error);
        }
    }

    internal void Set(SecurityTemplateSettingKey key, SecurityTemplateValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        var entry = ReadEntry(key);
        if (entry.ReadStatus != SecurityTemplateReadStatus.Read)
        {
            throw new SecurityTemplateFormatException($"'{key.EntryId}' is ambiguous or malformed and cannot be edited.", entry.Error);
        }

        if (entry.OverridePresent && ValuesEqual(entry.Value!, value))
        {
            return;
        }

        var formatted = FormatValue(key, value);
        var occurrences = FindAssignments(key);
        if (occurrences.Error is not null || occurrences.Matches.Length > 1)
        {
            throw new SecurityTemplateFormatException($"'{key.EntryId}' is ambiguous and cannot be edited.", occurrences.Error);
        }

        if (occurrences.Matches.Length == 1)
        {
            var line = _lines[occurrences.Matches[0].LineIndex];
            line.Text = ReplaceValue(line.Text, formatted);
            return;
        }

        InsertAssignment(key, formatted);
    }

    internal void Remove(SecurityTemplateSettingKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var entry = ReadEntry(key);
        if (entry.ReadStatus != SecurityTemplateReadStatus.Read)
        {
            throw new SecurityTemplateFormatException($"'{key.EntryId}' is ambiguous or malformed and cannot be edited.", entry.Error);
        }

        if (!entry.OverridePresent)
        {
            return;
        }

        var occurrences = FindAssignments(key);
        if (occurrences.Error is not null || occurrences.Matches.Length != 1)
        {
            throw new SecurityTemplateFormatException($"'{key.EntryId}' is ambiguous and cannot be edited.", occurrences.Error);
        }

        _lines.RemoveAt(occurrences.Matches[0].LineIndex);
    }

    public byte[] ToBytes() => AddPreamble(Utf16Le.GetBytes(string.Concat(_lines.Select(line => line.Text + line.Terminator))));

    private static SecurityTemplateValue ParseValue(SecurityTemplateSettingKey key, string text)
    {
        var value = StripInlineComment(text).Trim();
        switch (key.Section)
        {
            case SecurityTemplateSection.SystemAccess:
                if (key.NativeName is "NewAdministratorName" or "NewGuestName")
                {
                    return new SecurityTemplateStringValue(ParseText(value));
                }

                if (value == "-1" && IsForeverKey(key))
                {
                    return new SecurityTemplateForeverValue();
                }

                return new SecurityTemplateIntegerValue(ParseUInt32(value));

            case SecurityTemplateSection.EventAudit:
                var auditValue = ParseUInt32(value);
                if (auditValue > 4)
                {
                    throw new FormatException("The Event Audit value must be from 0 through 4.");
                }

                return new SecurityTemplateIntegerValue(auditValue);

            case SecurityTemplateSection.PrivilegeRights:
                return ParsePrincipals(value);

            case SecurityTemplateSection.RegistryValues:
                return ParseRegistryValue(key, value);

            default:
                throw new SecurityTemplateFormatException("The section is outside the supported security-template catalog.");
        }
    }

    private static SecurityTemplateValue ParseRegistryValue(SecurityTemplateSettingKey key, string raw)
    {
        var comma = raw.IndexOf(',');
        if (comma <= 0 || !Decimal.IsMatch(raw[..comma].Trim()) || !ushort.TryParse(raw[..comma].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var kindValue))
        {
            throw new FormatException("The Registry Values line has no valid type prefix.");
        }

        var kind = (SecurityTemplateRegistryValueKind)kindValue;
        if (key.RegistryKind != kind)
        {
            throw new FormatException("The Registry Values line's type does not match the captured catalog.");
        }

        var data = raw[(comma + 1)..].Trim();
        return kind switch
        {
            SecurityTemplateRegistryValueKind.String => SecurityTemplateRegistryValue.String(ParseText(data)),
            SecurityTemplateRegistryValueKind.ExpandString => SecurityTemplateRegistryValue.ExpandString(ParseText(data)),
            SecurityTemplateRegistryValueKind.Dword => SecurityTemplateRegistryValue.Dword(ParseUInt32(data)),
            SecurityTemplateRegistryValueKind.Binary => SecurityTemplateRegistryValue.Binary(ParseBinary(data)),
            SecurityTemplateRegistryValueKind.MultiString => SecurityTemplateRegistryValue.MultiString(ParseMultiString(data)),
            _ => throw new FormatException("The Registry Values line uses an unsupported native type."),
        };
    }

    private static SecurityTemplatePrincipalListValue ParsePrincipals(string text)
    {
        if (text.Length == 0)
        {
            return new SecurityTemplatePrincipalListValue(Array.Empty<SecurityTemplatePrincipal>());
        }

        var values = SplitCommaList(text);
        return new SecurityTemplatePrincipalListValue(values.Select(value =>
            value.StartsWith('*')
                ? SecurityTemplatePrincipal.Sid(value[1..])
                : SecurityTemplatePrincipal.UnresolvedName(value)));
    }

    private static ImmutableArray<byte> ParseBinary(string text)
    {
        if (text.Length == 0)
        {
            return ImmutableArray<byte>.Empty;
        }

        var values = SplitCommaList(text);
        var bytes = ImmutableArray.CreateBuilder<byte>(values.Length);
        foreach (var value in values)
        {
            var token = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
            var style = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? NumberStyles.AllowHexSpecifier : NumberStyles.None;
            if (!byte.TryParse(token, style, CultureInfo.InvariantCulture, out var data))
            {
                throw new FormatException("A Registry Values binary item is not a byte.");
            }

            bytes.Add(data);
        }

        return bytes.ToImmutable();
    }

    private static ImmutableArray<string> ParseMultiString(string text)
    {
        if (text.Length == 0)
        {
            return ImmutableArray<string>.Empty;
        }

        return SplitCommaList(text).ToImmutableArray();
    }

    private static string[] SplitCommaList(string text)
    {
        var values = new List<string>();
        var start = 0;
        var quoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '"')
            {
                quoted = !quoted;
            }
            else if (text[index] == ',' && !quoted)
            {
                values.Add(ParseText(text[start..index].Trim()));
                start = index + 1;
            }
        }

        if (quoted)
        {
            throw new FormatException("A Registry Values list contains an unmatched quote.");
        }

        values.Add(ParseText(text[start..].Trim()));
        return values.ToArray();
    }

    private static string ParseText(string text)
    {
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            text = text[1..^1];
        }
        else if (text.Contains('"'))
        {
            throw new FormatException("A security-template text value has an unmatched quote.");
        }

        if (text.Any(character => char.IsControl(character) || character is '\r' or '\n' or '\0' or '"'))
        {
            throw new FormatException("A security-template text value contains a control character or quote.");
        }

        return text;
    }

    private static uint ParseUInt32(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (uint.TryParse(trimmed.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexValue))
            {
                return hexValue;
            }
        }
        else if (Decimal.IsMatch(trimmed) && uint.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        throw new FormatException("The security-template integer is outside the supported unsigned 32-bit range.");
    }

    private static string FormatValue(SecurityTemplateSettingKey key, SecurityTemplateValue value)
    {
        switch (key.Section)
        {
            case SecurityTemplateSection.SystemAccess when key.NativeName is "NewAdministratorName" or "NewGuestName":
                if (value is not SecurityTemplateStringValue text)
                {
                    throw new ArgumentException("This System Access key requires a string value.", nameof(value));
                }

                ValidateText(text.Value, nameof(value));
                return Quote(text.Value);

            case SecurityTemplateSection.SystemAccess when value is SecurityTemplateForeverValue && IsForeverKey(key):
                return "-1";

            case SecurityTemplateSection.SystemAccess:
                return FormatInteger(value);

            case SecurityTemplateSection.EventAudit:
                var auditValue = GetInteger(value);
                if (auditValue > 4)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "Event Audit values must be from 0 through 4.");
                }

                return auditValue.ToString(CultureInfo.InvariantCulture);

            case SecurityTemplateSection.PrivilegeRights:
                if (value is not SecurityTemplatePrincipalListValue principals)
                {
                    throw new ArgumentException("A Privilege Rights key requires an ordered principal list.", nameof(value));
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var principal in principals.Principals)
                {
                    var identity = principal.Kind == SecurityTemplatePrincipalKind.Sid ? "*" + principal.Value : principal.Value;
                    if (!seen.Add(identity))
                    {
                        throw new ArgumentException("A privilege assignment cannot contain duplicate principals.", nameof(value));
                    }
                }

                return string.Join(',', principals.Principals.Select(principal =>
                    principal.Kind == SecurityTemplatePrincipalKind.Sid ? "*" + principal.Value : principal.Value));

            case SecurityTemplateSection.RegistryValues:
                if (value is not SecurityTemplateRegistryValue registry || registry.Kind != key.RegistryKind)
                {
                    throw new ArgumentException("The Registry Values payload kind does not match the captured catalog.", nameof(value));
                }

                return FormatRegistryValue(registry);

            default:
                throw new ArgumentException("The setting is outside the supported security-template catalog.", nameof(key));
        }
    }

    private static string FormatRegistryValue(SecurityTemplateRegistryValue value) => value.Kind switch
    {
        SecurityTemplateRegistryValueKind.String => "1," + Quote(ValidateText(value.Text!, nameof(value))),
        SecurityTemplateRegistryValueKind.ExpandString => "2," + Quote(ValidateText(value.Text!, nameof(value))),
        SecurityTemplateRegistryValueKind.Dword => "4," + value.DwordValue!.Value.ToString(CultureInfo.InvariantCulture),
        SecurityTemplateRegistryValueKind.Binary => "3," + string.Join(',', value.BinaryValue.Select(item => item.ToString(CultureInfo.InvariantCulture))),
        SecurityTemplateRegistryValueKind.MultiString => "7," + string.Join(',', value.MultiStringValue.Select((item, index) =>
            FormatMultiStringItem(item, nameof(value), index == value.MultiStringValue.Length - 1))),
        _ => throw new ArgumentOutOfRangeException(nameof(value)),
    };

    private static string FormatMultiStringItem(string value, string parameterName, bool isFinalItem)
    {
        ValidateText(value, parameterName);
        if (value.Contains(','))
        {
            throw new ArgumentException("A MultiString item cannot contain a comma in the supported INF representation.", parameterName);
        }

        return value.Length == 0 || value.Contains(';') ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal) ||
            (isFinalItem && value.EndsWith('\\'))
            ? Quote(value)
            : value;
    }

    private static string ValidateText(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (value.Any(character => char.IsControl(character) || character is '\r' or '\n' or '\0' or '"'))
        {
            throw new ArgumentException("A security-template value cannot contain control characters or quotes.", parameterName);
        }

        return value;
    }

    private static string Quote(string value) => "\"" + value + "\"";

    private static string FormatInteger(SecurityTemplateValue value) => GetInteger(value).ToString(CultureInfo.InvariantCulture);

    /// <summary>Only these two native names have a "never" value, written as -1. Every other key refuses it.</summary>
    private static bool IsForeverKey(SecurityTemplateSettingKey key) => key.NativeName is "MaximumPasswordAge" or "LockoutDuration";

    private static uint GetInteger(SecurityTemplateValue value)
    {
        if (value is not SecurityTemplateIntegerValue integer || integer.Value > uint.MaxValue)
        {
            throw new ArgumentException("This security-template key requires an unsigned 32-bit integer.", nameof(value));
        }

        return (uint)integer.Value;
    }

    private static bool ValuesEqual(SecurityTemplateValue left, SecurityTemplateValue right) => (left, right) switch
    {
        (SecurityTemplateIntegerValue a, SecurityTemplateIntegerValue b) => a.Value == b.Value,
        (SecurityTemplateForeverValue, SecurityTemplateForeverValue) => true,
        (SecurityTemplateStringValue a, SecurityTemplateStringValue b) => string.Equals(a.Value, b.Value, StringComparison.Ordinal),
        (SecurityTemplatePrincipalListValue a, SecurityTemplatePrincipalListValue b) =>
            a.Principals.Length == b.Principals.Length && a.Principals.Zip(b.Principals).All(pair => pair.First == pair.Second),
        (SecurityTemplateRegistryValue a, SecurityTemplateRegistryValue b) => RegistryValuesEqual(a, b),
        _ => false,
    };

    private static bool RegistryValuesEqual(SecurityTemplateRegistryValue left, SecurityTemplateRegistryValue right) =>
        left.Kind != right.Kind ? false : left.Kind switch
        {
            SecurityTemplateRegistryValueKind.String or SecurityTemplateRegistryValueKind.ExpandString =>
                string.Equals(left.Text, right.Text, StringComparison.Ordinal),
            SecurityTemplateRegistryValueKind.Dword => left.DwordValue == right.DwordValue,
            SecurityTemplateRegistryValueKind.Binary => left.BinaryValue.SequenceEqual(right.BinaryValue),
            SecurityTemplateRegistryValueKind.MultiString => left.MultiStringValue.SequenceEqual(right.MultiStringValue, StringComparer.Ordinal),
            _ => false,
        };

    private (ImmutableArray<Assignment> Matches, Exception? Error) FindAssignments(SecurityTemplateSettingKey key)
    {
        var matchingSections = new List<int>();
        for (var index = 0; index < _lines.Count; index++)
        {
            if (string.Equals(SectionOf(_lines[index].Text), SectionName(key.Section), StringComparison.OrdinalIgnoreCase))
            {
                matchingSections.Add(index);
            }
        }

        if (matchingSections.Count > 1)
        {
            var duplicates = ImmutableArray.CreateBuilder<Assignment>();
            foreach (var section in matchingSections)
            {
                var sectionEnd = _lines.Count;
                for (var index = section + 1; index < _lines.Count; index++)
                {
                    if (SectionOf(_lines[index].Text) is not null)
                    {
                        sectionEnd = index;
                        break;
                    }
                }

                for (var index = section + 1; index < sectionEnd; index++)
                {
                    if (TryParseAssignment(_lines[index].Text, out var nativeName, out var value) &&
                        string.Equals(nativeName, key.NativeName, StringComparison.OrdinalIgnoreCase))
                    {
                        duplicates.Add(new Assignment(index, value));
                    }
                }
            }

            return (duplicates.ToImmutable(), new SecurityTemplateFormatException($"The template contains duplicate [{SectionName(key.Section)}] sections."));
        }

        if (matchingSections.Count == 0)
        {
            return (ImmutableArray<Assignment>.Empty, null);
        }

        var header = matchingSections[0];
        var end = _lines.Count;
        for (var index = header + 1; index < _lines.Count; index++)
        {
            if (SectionOf(_lines[index].Text) is not null)
            {
                end = index;
                break;
            }
        }

        var matches = ImmutableArray.CreateBuilder<Assignment>();
        for (var index = header + 1; index < end; index++)
        {
            if (!TryParseAssignment(_lines[index].Text, out var nativeName, out var value))
            {
                continue;
            }

            if (string.Equals(nativeName, key.NativeName, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(new Assignment(index, value));
            }
        }

        return (matches.ToImmutable(), null);
    }

    private void InsertAssignment(SecurityTemplateSettingKey key, string value)
    {
        var header = -1;
        var end = _lines.Count;
        for (var index = 0; index < _lines.Count; index++)
        {
            if (!string.Equals(SectionOf(_lines[index].Text), SectionName(key.Section), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            header = index;
            end = _lines.Count;
            for (var candidate = index + 1; candidate < _lines.Count; candidate++)
            {
                if (SectionOf(_lines[candidate].Text) is not null)
                {
                    end = candidate;
                    break;
                }
            }

            break;
        }

        if (header < 0)
        {
            if (_lines.Count > 0 && _lines[^1].Text.Length > 0)
            {
                if (_lines[^1].Terminator.Length == 0)
                {
                    _lines[^1].Terminator = _newLine;
                }

                _lines.Add(new Line(string.Empty, _newLine));
            }

            _lines.Add(new Line("[" + SectionName(key.Section) + "]", _newLine));
            _lines.Add(new Line(key.NativeName + " = " + value, _newLine));
            return;
        }

        if (end > 0 && _lines[end - 1].Terminator.Length == 0)
        {
            _lines[end - 1].Terminator = _newLine;
        }

        _lines.Insert(end, new Line(key.NativeName + " = " + value, _newLine));
    }

    private static string ReplaceValue(string line, string replacement)
    {
        var equals = line.IndexOf('=');
        if (equals < 0)
        {
            throw new SecurityTemplateFormatException("The setting line no longer contains an equals sign.");
        }

        var valueStart = equals + 1;
        while (valueStart < line.Length && char.IsWhiteSpace(line[valueStart]))
        {
            valueStart++;
        }

        var commentAt = FindInlineComment(line, valueStart);
        var valueEnd = commentAt < 0 ? line.Length : commentAt;
        while (valueEnd > valueStart && char.IsWhiteSpace(line[valueEnd - 1]))
        {
            valueEnd--;
        }

        return line[..valueStart] + replacement + line[valueEnd..];
    }

    private static bool TryParseAssignment(string line, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        var trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is ';' or '#')
        {
            return false;
        }

        var equals = line.IndexOf('=');
        if (equals <= 0)
        {
            return false;
        }

        key = line[..equals].Trim();
        var start = equals + 1;
        while (start < line.Length && char.IsWhiteSpace(line[start]))
        {
            start++;
        }

        var commentAt = FindInlineComment(line, start);
        var end = commentAt < 0 ? line.Length : commentAt;
        value = line[start..end].TrimEnd();
        return key.Length > 0;
    }

    private static int FindInlineComment(string line, int start)
    {
        var quoted = false;
        for (var index = start; index < line.Length; index++)
        {
            if (line[index] == '"')
            {
                quoted = !quoted;
            }
            else if (line[index] == ';' && !quoted)
            {
                return index;
            }
        }

        return -1;
    }

    private static string StripInlineComment(string value)
    {
        var index = FindInlineComment(value, 0);
        return index < 0 ? value : value[..index];
    }

    private static string? SectionOf(string line)
    {
        var value = line.Trim();
        return value.Length >= 2 && value[0] == '[' && value[^1] == ']' ? value[1..^1].Trim() : null;
    }

    private static string SectionName(SecurityTemplateSection section) => section switch
    {
        SecurityTemplateSection.SystemAccess => "System Access",
        SecurityTemplateSection.EventAudit => "Event Audit",
        SecurityTemplateSection.PrivilegeRights => "Privilege Rights",
        SecurityTemplateSection.RegistryValues => "Registry Values",
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    private static void ValidatePreamble(IReadOnlyList<Line> lines)
    {
        var unicode = -1;
        var version = -1;
        for (var index = 0; index < lines.Count; index++)
        {
            var section = SectionOf(lines[index].Text);
            if (unicode < 0 && string.Equals(section, "Unicode", StringComparison.OrdinalIgnoreCase))
            {
                unicode = index;
            }
            else if (version < 0 && string.Equals(section, "Version", StringComparison.OrdinalIgnoreCase))
            {
                version = index;
            }
        }
        if (unicode < 0 || version <= unicode || !ContainsAssignment(lines, unicode, version, "Unicode", "yes"))
        {
            throw new SecurityTemplateFormatException("GptTmpl.inf does not contain the required Unicode preamble.");
        }

        var nextSection = lines.Count;
        for (var index = version + 1; index < lines.Count; index++)
        {
            if (SectionOf(lines[index].Text) is not null)
            {
                nextSection = index;
                break;
            }
        }

        if (!ContainsAssignment(lines, version, nextSection, "signature", "\"$CHICAGO$\"") ||
            !ContainsAssignment(lines, version, nextSection, "Revision", "1"))
        {
            throw new SecurityTemplateFormatException("GptTmpl.inf does not contain the required Version preamble.");
        }
    }

    private static bool ContainsAssignment(IReadOnlyList<Line> lines, int start, int end, string key, string expected)
    {
        for (var index = start + 1; index < end; index++)
        {
            if (TryParseAssignment(lines[index].Text, out var nativeKey, out var value) &&
                string.Equals(nativeKey, key, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(value.Trim(), expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static List<Line> SplitLines(string text)
    {
        var lines = new List<Line>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            string? terminator = null;
            if (text[index] == '\r')
            {
                terminator = index + 1 < text.Length && text[index + 1] == '\n' ? "\r\n" : "\r";
            }
            else if (text[index] == '\n')
            {
                terminator = "\n";
            }

            if (terminator is null)
            {
                continue;
            }

            lines.Add(new Line(text[start..index], terminator));
            index += terminator.Length - 1;
            start = index + 1;
        }

        if (start < text.Length)
        {
            lines.Add(new Line(text[start..], string.Empty));
        }

        return lines;
    }

    private static byte[] AddPreamble(byte[] body)
    {
        var bytes = new byte[body.Length + 2];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        body.CopyTo(bytes, 2);
        return bytes;
    }

    private sealed class Line(string text, string terminator)
    {
        internal string Text { get; set; } = text;

        internal string Terminator { get; set; } = terminator;
    }

    private sealed record Assignment(int LineIndex, string Value);
}
