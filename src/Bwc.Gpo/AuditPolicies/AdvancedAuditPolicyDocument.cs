using System.Collections.Immutable;
using System.Globalization;
using System.Security.AccessControl;
using System.Text;

namespace Bwc.Gpo.AuditPolicies;

internal sealed class AdvancedAuditPolicyFormatException(string message) : Exception(message);

/// <summary>Lossless row-oriented view of the fixed MS-GPAC UTF-8 CSV file.</summary>
internal sealed class AdvancedAuditPolicyDocument
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    private static readonly string[] Header =
    [
        "Machine Name", "Policy Target", "Subcategory", "Subcategory GUID", "Inclusion Setting", "Exclusion Setting", "Setting Value",
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private readonly List<Line> _lines;
    private readonly bool _hasBom;
    private readonly byte[] _baseline;

    private AdvancedAuditPolicyDocument(List<Line> lines, bool hasBom, string newline)
    {
        _lines = lines;
        _hasBom = hasBom;
        Newline = newline;
        _baseline = ToBytes();
        Reindex();
    }

    internal string Newline { get; }

    internal bool HasChanges => !ToBytes().AsSpan().SequenceEqual(_baseline);

    internal ImmutableArray<string> RawRows => _lines.Skip(1).Select(line => line.Text).ToImmutableArray();

    internal static AdvancedAuditPolicyDocument CreateEmpty()
    {
        var line = new Line(string.Join(',', Header), "\r\n");
        return new AdvancedAuditPolicyDocument([line], false, "\r\n");
    }

    internal static AdvancedAuditPolicyDocument Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new AdvancedAuditPolicyFormatException($"audit.csv is larger than {MaxBytes} bytes.");
        }

        if (bytes.StartsWith<byte>([0xFF, 0xFE]) || bytes.StartsWith<byte>([0xFE, 0xFF]))
        {
            throw new AdvancedAuditPolicyFormatException("audit.csv is UTF-16; the MS-GPAC file is UTF-8.");
        }

        var hasBom = bytes.StartsWith<byte>(Utf8Bom);
        string text;
        try
        {
            text = StrictUtf8.GetString(hasBom ? bytes[Utf8Bom.Length..] : bytes);
        }
        catch (DecoderFallbackException error)
        {
            throw new AdvancedAuditPolicyFormatException($"audit.csv contains malformed UTF-8: {error.Message}");
        }

        var lines = SplitLines(text, out var newline);
        if (lines.Count == 0 || lines[0].Text != string.Join(',', Header) || lines[0].Terminator != "\r\n")
        {
            throw new AdvancedAuditPolicyFormatException("audit.csv must start with the exact MS-GPAC header and CRLF line ending.");
        }

        if (newline != "\r\n")
        {
            throw new AdvancedAuditPolicyFormatException("audit.csv records must use the MS-GPAC CRLF line ending.");
        }

        for (var index = 1; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.Text.Length == 0 || line.Text.StartsWith(';') || line.Text.StartsWith('#'))
            {
                continue;
            }

            var fields = ParseFields(line.Text);
            if (fields.Length != 7)
            {
                throw new AdvancedAuditPolicyFormatException($"audit.csv row {index + 1} must contain exactly seven columns.");
            }

            line.Fields = fields;
            line.Key = Identify(fields);
        }

        return new AdvancedAuditPolicyDocument(lines, hasBom, newline);
    }

    internal ImmutableArray<AdvancedAuditEntry> ReadEntries(Exception? fileError)
    {
        var entries = ImmutableArray.CreateBuilder<AdvancedAuditEntry>(AdvancedAuditSettingKey.All.Length);
        foreach (var key in AdvancedAuditSettingKey.All)
        {
            if (fileError is not null)
            {
                entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, false, null, fileError));
                continue;
            }

            if (!_byKey.TryGetValue(key.EntryId, out var rows) || rows.Count == 0)
            {
                entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Read, false, null));
                continue;
            }

            if (rows.Count > 1)
            {
                entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Ambiguous, false, null, null, rows.Count));
                continue;
            }

            var row = rows[0];
            var fields = row.Fields!;
            try
            {
                if (key.Kind == AdvancedAuditSettingKind.SystemSubcategory)
                {
                    if (!fields[1].Trim().Equals("System", StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrWhiteSpace(fields[2]) || !string.IsNullOrEmpty(fields[5]) ||
                        !IsSystemInclusion(fields[4]))
                    {
                        entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, true, null, new AdvancedAuditPolicyFormatException($"System audit row '{key.DisplayName}' has invalid reserved or required columns.")));
                        continue;
                    }

                    if (!int.TryParse(fields[6], NumberStyles.None, CultureInfo.InvariantCulture, out var numeric) ||
                        numeric is < 0 or > 4)
                    {
                        entries.Add(new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, true, null, new AdvancedAuditPolicyFormatException($"System audit setting '{key.DisplayName}' must be protocol value 0 through 4.")));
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

        var numeric = (int)value.Setting;
        if (numeric is < 0 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "The system audit value must be protocol value 0 through 4.");
        }

        var inclusion = value.Setting switch
        {
            AdvancedAuditSystemSetting.Unchanged => "Not Specified",
            AdvancedAuditSystemSetting.Success => "Success",
            AdvancedAuditSystemSetting.Failure => "Failure",
            AdvancedAuditSystemSetting.SuccessAndFailure => "Success and Failure",
            AdvancedAuditSystemSetting.None => "No Auditing",
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
        SetRow(key, fields =>
        [
            fields[0],
            "System",
            key.DisplayName,
            key.SubcategoryGuid!,
            inclusion,
            string.Empty,
            numeric.ToString(CultureInfo.InvariantCulture),
        ]);
    }

    internal void SetSddl(AdvancedAuditSettingKey key, AdvancedAuditSddlValue value)
    {
        if (key.Kind != AdvancedAuditSettingKind.GlobalSacl)
        {
            throw new ArgumentException("A global SACL key is required.", nameof(key));
        }

        ValidateSddl(value.Sddl);
        SetRow(key, fields => [fields[0], string.Empty, key.DisplayName, string.Empty, string.Empty, string.Empty, value.Sddl]);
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

    internal byte[] ToBytes()
    {
        var text = string.Concat(_lines.Select(line => line.Text + line.Terminator));
        var body = StrictUtf8.GetBytes(text);
        if (!_hasBom)
        {
            return body;
        }

        var bytes = new byte[Utf8Bom.Length + body.Length];
        Utf8Bom.CopyTo(bytes, 0);
        body.CopyTo(bytes, Utf8Bom.Length);
        return bytes;
    }

    private readonly Dictionary<string, List<Line>> _byKey = new(StringComparer.OrdinalIgnoreCase);

    private void SetRow(AdvancedAuditSettingKey key, Func<string[], string[]> fields)
    {
        if (_byKey.TryGetValue(key.EntryId, out var rows) && rows.Count > 1)
        {
            throw new InvalidOperationException($"The '{key.EntryId}' key is duplicated and cannot be changed safely.");
        }

        if (rows is { Count: 1 })
        {
            var row = rows[0];
            row.Fields = fields(row.Fields!);
            row.Text = FormatFields(row.Fields);
        }
        else
        {
            var initial = new[] { Environment.MachineName, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty };
            var newLine = new Line(FormatFields(fields(initial)), Newline) { Fields = fields(initial), Key = key };
            if (_lines.Count > 0 && _lines[^1].Terminator.Length == 0)
            {
                _lines[^1].Terminator = Newline;
            }

            _lines.Add(newLine);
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
        if (fields[1].Trim().Equals("System", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(fields[3], out var parsed))
        {
            var canonical = parsed.ToString("B").ToUpperInvariant();
            return AdvancedAuditSettingKey.SupportedSystemSettings.FirstOrDefault(key => string.Equals(key.SubcategoryGuid, canonical, StringComparison.OrdinalIgnoreCase));
        }

        if (string.IsNullOrWhiteSpace(fields[1]))
        {
            if (fields[2].Equals("FileGlobalSacl", StringComparison.OrdinalIgnoreCase)) return AdvancedAuditSettingKey.FileGlobalSacl;
            if (fields[2].Equals("RegistryGlobalSacl", StringComparison.OrdinalIgnoreCase)) return AdvancedAuditSettingKey.RegistryGlobalSacl;
        }

        return null;
    }

    private static bool IsSystemInclusion(string inclusion) =>
        inclusion.Equals("Success", StringComparison.OrdinalIgnoreCase) ||
        inclusion.Equals("Failure", StringComparison.OrdinalIgnoreCase) ||
        inclusion.Equals("Success and Failure", StringComparison.OrdinalIgnoreCase) ||
        inclusion.Equals("No Auditing", StringComparison.OrdinalIgnoreCase) ||
        inclusion.Equals("Not Specified", StringComparison.OrdinalIgnoreCase);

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

    private static string[] ParseFields(string line)
    {
        var fields = new List<string>(7);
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
        // The reader accepts every character of 0x20 or more (the file is UTF-8), so only control characters are refused.
        if (field.Any(character => char.IsControl(character)))
        {
            throw new ArgumentException("Generated audit.csv fields must not contain control characters or line breaks.", nameof(field));
        }

        // A row whose first field starts with '#' or ';' is read back as a comment unless that field is quoted.
        var quote = field.Contains(',') || field.Contains('"') ||
            field.Length > 0 && (field[0] is '#' or ';' || char.IsWhiteSpace(field[0]) || char.IsWhiteSpace(field[^1]));
        return quote ? "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : field;
    }

    private static List<Line> SplitLines(string text, out string newline)
    {
        newline = "\r\n";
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

                lines.Add(new Line(text[start..index], "\r\n"));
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
