using System.Collections.Immutable;
using System.Globalization;
using System.Security.AccessControl;
using System.Text;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.AuditPolicies;

internal sealed class AdvancedAuditPolicyFormatException(string message) : Exception(message);

/// <summary>
/// Lossless row-oriented view of the MS-GPAC CSV file, as UTF-8 or as the UTF-16 that the classic editor writes for a
/// conditional global SACL. The cases are in docs/failure-modes/secpol-advanced-audit-store.md.
/// </summary>
internal sealed class AdvancedAuditPolicyDocument : IGpoSettingDocument
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    private const string Newline = "\r\n";
    private const int ColumnCount = 7;

    private static readonly string[] Header =
    [
        "Machine Name", "Policy Target", "Subcategory", "Subcategory GUID", "Inclusion Setting", "Exclusion Setting", "Setting Value",
    ];

    // The preamble of each encoding is the byte order mark that is written back.
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Utf8WithMark = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly Encoding Utf16WithMark = new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);

    private readonly List<Line> _lines;
    private readonly Encoding _encoding;
    private readonly byte[] _baseline;

    private AdvancedAuditPolicyDocument(List<Line> lines, Encoding encoding)
    {
        _lines = lines;
        _encoding = encoding;
        _baseline = ToBytes();
        Reindex();
    }

    public bool HasChanges => !ToBytes().AsSpan().SequenceEqual(_baseline);

    internal ImmutableArray<string> RawRows => _lines.Skip(1).Select(line => line.Text).ToImmutableArray();

    internal static AdvancedAuditPolicyDocument CreateEmpty()
    {
        var line = new Line(string.Join(',', Header), Newline);
        return new AdvancedAuditPolicyDocument([line], Utf8);
    }

    internal static AdvancedAuditPolicyDocument Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new AdvancedAuditPolicyFormatException($"audit.csv is larger than {MaxBytes} bytes.");
        }

        var encoding = bytes.StartsWith(Utf16WithMark.Preamble) ? Utf16WithMark
            : bytes.StartsWith(Utf8WithMark.Preamble) ? Utf8WithMark
            : Utf8;
        string text;
        try
        {
            text = encoding.GetString(bytes[encoding.Preamble.Length..]);
        }
        catch (DecoderFallbackException error)
        {
            throw new AdvancedAuditPolicyFormatException($"audit.csv contains malformed {encoding.WebName} text: {error.Message}");
        }

        // The header is text for people, so any language is accepted. A GUID in it means that a setting stands there.
        var lines = SplitLines(text);
        if (lines.Count == 0 || lines[0].Terminator != Newline || ParseFields(lines[0].Text) is not { Length: ColumnCount } header ||
            Guid.TryParse(header[3], out _))
        {
            throw new AdvancedAuditPolicyFormatException("audit.csv must start with the seven-column MS-GPAC header and a CRLF line ending.");
        }

        for (var index = 1; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.Text.Length == 0 || line.Text.StartsWith(';') || line.Text.StartsWith('#'))
            {
                continue;
            }

            var fields = ReadRow(line.Text);
            if (fields.Length != ColumnCount)
            {
                throw new AdvancedAuditPolicyFormatException($"audit.csv row {index + 1} must contain exactly seven columns.");
            }

            line.Fields = fields;
            line.Key = Identify(fields);
        }

        return new AdvancedAuditPolicyDocument(lines, encoding);
    }

    internal ImmutableArray<AdvancedAuditEntry> ReadEntries()
    {
        var entries = ImmutableArray.CreateBuilder<AdvancedAuditEntry>(AdvancedAuditSettingKey.All.Length);
        foreach (var key in AdvancedAuditSettingKey.All)
        {
            if (!_byKey.TryGetValue(key.EntryId, out var rows) || rows.Count == 0)
            {
                entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Read, false, null));
                continue;
            }

            if (rows.Count > 1)
            {
                entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Ambiguous, false, null));
                continue;
            }

            var row = rows[0];
            var fields = row.Fields!;
            try
            {
                if (key.Kind == AdvancedAuditSettingKind.SystemSubcategory)
                {
                    if (!string.IsNullOrEmpty(fields[5]))
                    {
                        entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, true, null, new AdvancedAuditPolicyFormatException($"System audit row '{key.DisplayName}' has a text in the exclusion column, which only a row of one user may have.")));
                        continue;
                    }

                    if (!int.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out var numeric) ||
                        numeric is < 0 or > 4)
                    {
                        entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, true, null, new AdvancedAuditPolicyFormatException($"System audit setting '{key.DisplayName}' must be a value from 0 through 4.")));
                        continue;
                    }

                    entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Read, true, new AdvancedAuditSystemValue((AdvancedAuditSystemSetting)numeric)));
                }
                else
                {
                    if (!string.IsNullOrEmpty(fields[3]) || !string.IsNullOrEmpty(fields[4]) || !string.IsNullOrEmpty(fields[5]))
                    {
                        entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, true, null, new AdvancedAuditPolicyFormatException($"Global SACL row '{key.DisplayName}' has non-empty reserved columns.")));
                        continue;
                    }

                    var sddl = fields[6];
                    ValidateSddl(sddl);
                    entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Read, true, new AdvancedAuditSddlValue(sddl)));
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or AdvancedAuditPolicyFormatException)
            {
                entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, true, null, error));
            }
        }

        return entries.ToImmutable();
    }

    internal void SetSystem(AdvancedAuditSettingKey key, AdvancedAuditSystemValue value)
    {
        if (key.Kind != AdvancedAuditSettingKind.SystemSubcategory)
        {
            throw new ArgumentException("A system subcategory key is required.", nameof(key));
        }

        var inclusion = value.Setting switch
        {
            AdvancedAuditSystemSetting.None => "No Auditing",
            AdvancedAuditSystemSetting.Success => "Success",
            AdvancedAuditSystemSetting.Failure => "Failure",
            AdvancedAuditSystemSetting.SuccessAndFailure => "Success and Failure",
            AdvancedAuditSystemSetting.Unchanged => throw new ArgumentException(
                "A setting that is not configured has no row in audit.csv. Remove the setting instead.", nameof(value)),
            _ => throw new ArgumentOutOfRangeException(nameof(value), "The system audit value must be from 0 through 3."),
        };
        var number = ((int)value.Setting).ToString(CultureInfo.InvariantCulture);

        // An existing row keeps its own target, name and GUID text, which can be in another language.
        SetRow(
            key,
            [Environment.MachineName, "System", key.DisplayName, key.SubcategoryGuid!, inclusion, string.Empty, number],
            fields => [.. fields[..4], inclusion, string.Empty, number]);
    }

    internal void SetSddl(AdvancedAuditSettingKey key, AdvancedAuditSddlValue value)
    {
        if (key.Kind != AdvancedAuditSettingKind.GlobalSacl)
        {
            throw new ArgumentException("A global SACL key is required.", nameof(key));
        }

        ValidateSddl(value.Sddl);
        SetRow(
            key,
            [Environment.MachineName, string.Empty, key.DisplayName, string.Empty, string.Empty, string.Empty, value.Sddl],
            fields => [.. fields[..6], value.Sddl]);
    }

    internal void Remove(AdvancedAuditSettingKey key)
    {
        if (!_byKey.TryGetValue(key.EntryId, out var rows) || rows.Count == 0)
        {
            return;
        }

        if (rows.Count != 1)
        {
            throw new InvalidOperationException($"The '{key.EntryId}' key is duplicated and cannot be removed safely.");
        }

        _lines.Remove(rows[0]);
        Reindex();
    }

    public byte[] ToBytes()
    {
        var text = string.Concat(_lines.Select(line => line.Text + line.Terminator));
        return [.. _encoding.Preamble, .. _encoding.GetBytes(text)];
    }

    private readonly Dictionary<string, List<Line>> _byKey = new(StringComparer.OrdinalIgnoreCase);

    private void SetRow(AdvancedAuditSettingKey key, string[] added, Func<string[], string[]> edited)
    {
        if (_byKey.TryGetValue(key.EntryId, out var rows) && rows.Count > 1)
        {
            throw new InvalidOperationException($"The '{key.EntryId}' key is duplicated and cannot be changed safely.");
        }

        if (rows is { Count: 1 })
        {
            var row = rows[0];
            row.Fields = edited(row.Fields!);
            row.Text = FormatRow(row.Fields, key.Kind);
        }
        else
        {
            if (_lines[^1].Terminator.Length == 0)
            {
                _lines[^1].Terminator = Newline;
            }

            _lines.Add(new Line(FormatRow(added, key.Kind), Newline) { Fields = added, Key = key });
        }

        Reindex();
    }

    private void Reindex()
    {
        _byKey.Clear();
        foreach (var line in _lines.Skip(1))
        {
            if (line.Key is not { } key)
            {
                continue;
            }

            if (!_byKey.TryGetValue(key.EntryId, out var rows))
            {
                rows = [];
                _byKey.Add(key.EntryId, rows);
            }

            rows.Add(line);
        }
    }

    private static AdvancedAuditSettingKey? Identify(string[] fields)
    {
        if (GlobalSaclKey(fields) is { } globalSacl)
        {
            return globalSacl;
        }

        // A text in the exclusion column makes a row one user's. With the target "System" it is a damaged system row.
        if (!Guid.TryParse(fields[3], out var parsed) ||
            !string.IsNullOrEmpty(fields[5]) && !fields[1].Trim().Equals("System", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var canonical = parsed.ToString("B").ToUpperInvariant();
        return AdvancedAuditSettingKey.SupportedSystemSettings.FirstOrDefault(key => string.Equals(key.SubcategoryGuid, canonical, StringComparison.OrdinalIgnoreCase));
    }

    private static AdvancedAuditSettingKey? GlobalSaclKey(string[] fields) =>
        !string.IsNullOrWhiteSpace(fields[1]) ? null
        : fields[2].Equals("FileGlobalSacl", StringComparison.OrdinalIgnoreCase) ? AdvancedAuditSettingKey.FileGlobalSacl
        : fields[2].Equals("RegistryGlobalSacl", StringComparison.OrdinalIgnoreCase) ? AdvancedAuditSettingKey.RegistryGlobalSacl
        : null;

    internal static void ValidateSddl(string sddl)
    {
        ArgumentNullException.ThrowIfNull(sddl);
        if (sddl.Length > 32768 || sddl.Any(character => character < 0x20 || character > 0x7E))
        {
            throw new ArgumentException("Global SACL SDDL must be printable ASCII and at most 32768 characters.", nameof(sddl));
        }

        if (sddl.Length == 0)
        {
            return;
        }

        RawSecurityDescriptor descriptor;
        try
        {
            descriptor = new RawSecurityDescriptor(sddl);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException("Global SACL value is not valid SDDL.", nameof(sddl), error);
        }

        if (descriptor.Owner is not null || descriptor.Group is not null || descriptor.DiscretionaryAcl is not null || descriptor.SystemAcl is null)
        {
            throw new ArgumentException("Global SDDL must contain only the required system audit ACL component.", nameof(sddl));
        }

        for (var index = 0; index < descriptor.SystemAcl.Count; index++)
        {
            if (descriptor.SystemAcl[index] is not QualifiedAce ace || ace.AceQualifier != AceQualifier.SystemAudit ||
                (ace.AceFlags & (AceFlags.SuccessfulAccess | AceFlags.FailedAccess)) == 0)
            {
                throw new ArgumentException("Global SACL entries must be successful and/or failed access audit ACEs.", nameof(sddl));
            }
        }
    }

    /// <summary>
    /// The columns of one row. A conditional global SACL holds commas and quotes that the classic editor does not escape, so
    /// its value is the rest of the line. A value in CSV quotes comes from BWC 0.4.1 and older.
    /// </summary>
    private static string[] ReadRow(string line)
    {
        var parts = line.Split(',', ColumnCount);
        return parts.Length == ColumnCount && GlobalSaclKey(parts) is not null && !parts[^1].StartsWith('"')
            ? [.. ParseFields(line[..^(parts[^1].Length + 1)]), parts[^1]]
            : ParseFields(line);
    }

    private static string FormatRow(string[] fields, AdvancedAuditSettingKind kind) =>
        kind == AdvancedAuditSettingKind.GlobalSacl
            ? FormatFields(fields[..^1]) + "," + fields[^1]
            : FormatFields(fields);

    private static string[] ParseFields(string line)
    {
        var fields = new List<string>(ColumnCount);
        var value = new StringBuilder();
        var quoted = false;
        var closedQuote = false;
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (quoted)
            {
                if (character == '"')
                {
                    if (index + 1 < line.Length && line[index + 1] == '"')
                    {
                        value.Append('"');
                        index++;
                    }
                    else
                    {
                        quoted = false;
                        closedQuote = true;
                    }
                }
                else if (character < 0x20)
                {
                    throw new AdvancedAuditPolicyFormatException("Quoted CSV fields cannot contain control characters or line breaks.");
                }
                else
                {
                    value.Append(character);
                }
            }
            else if (character == ',')
            {
                fields.Add(value.ToString());
                value.Clear();
                closedQuote = false;
            }
            else if (character == '"' && value.Length == 0 && !closedQuote)
            {
                quoted = true;
            }
            else if (closedQuote)
            {
                throw new AdvancedAuditPolicyFormatException("No characters may follow a closing quoted CSV field before the delimiter.");
            }
            else if (character == '"' || character < 0x20)
            {
                throw new AdvancedAuditPolicyFormatException("CSV quotes must be balanced and control characters are not allowed in rows.");
            }
            else
            {
                value.Append(character);
            }
        }

        if (quoted)
        {
            throw new AdvancedAuditPolicyFormatException("audit.csv contains an unterminated quoted field.");
        }

        fields.Add(value.ToString());
        return fields.ToArray();
    }

    private static string FormatFields(IEnumerable<string> fields) => string.Join(',', fields.Select(FormatField));

    private static string FormatField(string field)
    {
        // The reader accepts every character of 0x20 or more (the file is Unicode), so only control characters are refused.
        if (field.Any(character => char.IsControl(character)))
        {
            throw new ArgumentException("Generated audit.csv fields must not contain control characters or line breaks.", nameof(field));
        }

        // A row whose first field starts with '#' or ';' is read back as a comment unless that field is quoted.
        var quote = field.Contains(',') || field.Contains('"') ||
            field.Length > 0 && (field[0] is '#' or ';' || char.IsWhiteSpace(field[0]) || char.IsWhiteSpace(field[^1]));
        return quote ? "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : field;
    }

    private static List<Line> SplitLines(string text)
    {
        var lines = new List<Line>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\r')
            {
                if (index + 1 >= text.Length || text[index + 1] != '\n')
                {
                    throw new AdvancedAuditPolicyFormatException("audit.csv contains a lone CR line ending.");
                }

                lines.Add(new Line(text[start..index], Newline));
                index++;
                start = index + 1;
            }
            else if (text[index] == '\n')
            {
                throw new AdvancedAuditPolicyFormatException("audit.csv contains a lone LF line ending; MS-GPAC requires CRLF.");
            }
        }

        if (start < text.Length)
        {
            lines.Add(new Line(text[start..], string.Empty));
        }

        return lines;
    }

    private sealed class Line(string text, string terminator)
    {
        internal string Text { get; set; } = text;
        internal string Terminator { get; set; } = terminator;
        internal string[]? Fields { get; set; }
        internal AdvancedAuditSettingKey? Key { get; set; }
    }
}
