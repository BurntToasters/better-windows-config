using System.Collections.Immutable;
using System.Text.Json;
using Bwc.Gpo.SecurityTemplates;

namespace Bwc.SecurityPolicy.SecurityOptions;

/// <summary>Editor selected by the captured classic SecEdit display metadata and the typed storage catalog.</summary>
public enum SecurityOptionsEditorKind
{
    Boolean,
    Integer,
    Choice,
    Flags,
    Multiline,
    StringList,
    PrincipalList,
    SecurityDescriptor,
    String,
}

/// <summary>One registered numeric choice. The value is the exact raw value used by the template.</summary>
public sealed record SecurityOptionsChoice(string Value, string Caption, string ResourceKey, string Resource);

/// <summary>One registered bit mask. Unlisted bits remain part of the user's value.</summary>
public sealed record SecurityOptionsFlag(uint Mask, string Caption, string ResourceKey, string Resource);

/// <summary>A closed, captured Security Options row with separate display metadata and template storage kind.</summary>
public sealed class SecurityOptionsSetting
{
    internal SecurityOptionsSetting(
        string entryId,
        string section,
        string key,
        string caption,
        string captionResourceKey,
        SecurityOptionsEditorKind editorKind,
        string storageKind,
        SecurityTemplateSettingKey templateKey,
        string? displayUnit,
        string? displayUnitResourceKey,
        long minimum,
        long maximum,
        string? defaultSecurityDescriptor,
        ImmutableArray<SecurityOptionsChoice> choices,
        ImmutableArray<SecurityOptionsFlag> flags,
        string effectiveSource)
    {
        EntryId = entryId;
        Section = section;
        Key = key;
        Caption = caption;
        CaptionResourceKey = captionResourceKey;
        EditorKind = editorKind;
        StorageKind = storageKind;
        TemplateKey = templateKey;
        DisplayUnit = displayUnit;
        DisplayUnitResourceKey = displayUnitResourceKey;
        Minimum = minimum;
        Maximum = maximum;
        DefaultSecurityDescriptor = defaultSecurityDescriptor;
        Choices = choices;
        Flags = flags;
        EffectiveSource = effectiveSource;
    }

    /// <summary>Stable ID shared with the closed SecurityTemplateSettingKey catalog.</summary>
    public string EntryId { get; }

    /// <summary>Classic subsection: Registry Values or System Access.</summary>
    public string Section { get; }

    /// <summary>Native Registry Values name or System Access key.</summary>
    public string Key { get; }

    /// <summary>Captured English fallback caption.</summary>
    public string Caption { get; }

    /// <summary>Resource key for the runtime-localized row caption.</summary>
    public string CaptionResourceKey { get; }

    /// <summary>The typed editor selected for this row.</summary>
    public SecurityOptionsEditorKind EditorKind { get; }

    /// <summary>Actual GptTmpl storage kind, which is distinct from the registered display metadata.</summary>
    public string StorageKind { get; }

    /// <summary>The existing typed GPO key used by SecurityTemplateStore.</summary>
    public SecurityTemplateSettingKey TemplateKey { get; }

    /// <summary>Unit label attached to this setting, when the classic editor specifies one.</summary>
    public string? DisplayUnit { get; }

    /// <summary>Runtime resource key for the unit label, when available.</summary>
    public string? DisplayUnitResourceKey { get; }

    /// <summary>Smallest number that can be saved: the documented one, or 0 when Microsoft documents no range.</summary>
    public long Minimum { get; }

    /// <summary>Largest number that can be saved: the documented one, or the largest DWORD.</summary>
    public long Maximum { get; }

    /// <summary>
    /// Security descriptor that Windows uses without a value, or null when Microsoft documents none. A start for the
    /// editor, not a value that is set.
    /// </summary>
    public string? DefaultSecurityDescriptor { get; }

    /// <summary>Registered sparse choice values. The list is never expanded into a contiguous range.</summary>
    public ImmutableArray<SecurityOptionsChoice> Choices { get; }

    /// <summary>Registered flag masks. Unknown bits are preserved by the editor and provider.</summary>
    public ImmutableArray<SecurityOptionsFlag> Flags { get; }

    /// <summary>Documented source used for the effective value.</summary>
    public string EffectiveSource { get; }
}

internal static class SecurityOptionsCatalog
{
    private const string ResourceName = "Bwc.SecurityPolicy.SecurityOptions.security-options-catalog.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static ImmutableArray<SecurityOptionsSetting> Load()
    {
        using Stream stream = typeof(SecurityOptionsCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"The embedded Security Options catalog '{ResourceName}' is missing.");
        CatalogDocument document = JsonSerializer.Deserialize<CatalogDocument>(stream, JsonOptions)
            ?? throw new InvalidDataException("The embedded Security Options catalog is empty.");
        if (document.SchemaVersion != 1 || document.Rows is null || document.Rows.Count != 106)
        {
            throw new InvalidDataException("The embedded Security Options catalog does not contain its captured 106-row schema.");
        }

        var settings = ImmutableArray.CreateBuilder<SecurityOptionsSetting>(document.Rows.Count);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CatalogRow row in document.Rows)
        {
            SecurityTemplateSettingKey templateKey = row.Section switch
            {
                "Registry Values" => SecurityTemplateSettingKey.RegistryValue(row.Key.Replace('/', '\\')),
                "System Access" => SecurityTemplateSettingKey.SystemAccess(row.Key),
                _ => throw new InvalidDataException($"The Security Options row '{row.Key}' has an unknown subsection."),
            };
            if (!string.Equals(row.EntryId, templateKey.EntryId, StringComparison.OrdinalIgnoreCase) ||
                !ids.Add(row.EntryId))
            {
                throw new InvalidDataException($"The Security Options row '{row.Key}' has an invalid or duplicate stable ID.");
            }

            if (templateKey.Section == SecurityTemplateSection.RegistryValues &&
                !string.Equals(row.StorageKind, templateKey.RegistryKind?.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The Security Options row '{row.Key}' storage kind does not match the typed GPO catalog.");
            }

            if (templateKey.Section == SecurityTemplateSection.SystemAccess &&
                row.StorageKind is not ("SystemAccessInteger" or "SystemAccessString"))
            {
                throw new InvalidDataException($"The System Access row '{row.Key}' has an unsupported template value kind.");
            }

            ImmutableArray<SecurityOptionsChoice> choices = (row.Choices ?? [])
                .Select(choice => new SecurityOptionsChoice(
                    choice.Value,
                    choice.Caption,
                    choice.ResourceKey,
                    choice.Resource))
                .ToImmutableArray();
            ImmutableArray<SecurityOptionsFlag> flags = (row.Flags ?? [])
                .Select(flag => new SecurityOptionsFlag(
                    uint.Parse(flag.Mask, System.Globalization.CultureInfo.InvariantCulture),
                    flag.Caption,
                    flag.ResourceKey,
                    flag.Resource))
                .ToImmutableArray();
            settings.Add(new SecurityOptionsSetting(
                row.EntryId,
                row.Section,
                row.Key,
                row.Caption,
                row.CaptionResourceKey,
                Enum.Parse<SecurityOptionsEditorKind>(row.EditorKind, ignoreCase: false),
                row.StorageKind,
                templateKey,
                row.DisplayUnit,
                row.DisplayUnitResourceKey,
                row.Minimum ?? 0,
                row.Maximum ?? uint.MaxValue,
                row.DefaultSecurityDescriptor,
                choices,
                flags,
                row.EffectiveSource));
        }

        ImmutableArray<SecurityOptionsSetting> result = settings.ToImmutable();
        if (result.Count(setting => setting.Section == "Registry Values") != 100 ||
            result.Count(setting => setting.Section == "System Access") != 6 ||
            result.Sum(setting => setting.Choices.Length + setting.Flags.Length) != 85 ||
            result.Count(setting => setting.DisplayUnit is not null) != 6)
        {
            throw new InvalidDataException("The Security Options catalog failed its 100+6 row, 85 choice/flag, or six-unit integrity check.");
        }

        return result;
    }

    private sealed class CatalogDocument
    {
        public int SchemaVersion { get; init; }

        public List<CatalogRow>? Rows { get; init; }
    }

    private sealed class CatalogRow
    {
        public string EntryId { get; init; } = string.Empty;

        public string Section { get; init; } = string.Empty;

        public string Key { get; init; } = string.Empty;

        public string Caption { get; init; } = string.Empty;

        public string CaptionResourceKey { get; init; } = string.Empty;

        public string EditorKind { get; init; } = string.Empty;

        public string StorageKind { get; init; } = string.Empty;

        public string? DisplayUnit { get; init; }

        public string? DisplayUnitResourceKey { get; init; }

        public long? Minimum { get; init; }

        public long? Maximum { get; init; }

        public string? DefaultSecurityDescriptor { get; init; }

        public List<CatalogChoice>? Choices { get; init; }

        public List<CatalogFlag>? Flags { get; init; }

        public string EffectiveSource { get; init; } = string.Empty;
    }

    private sealed class CatalogChoice
    {
        public string Value { get; init; } = string.Empty;

        public string Caption { get; init; } = string.Empty;

        public string ResourceKey { get; init; } = string.Empty;

        public string Resource { get; init; } = string.Empty;
    }

    private sealed class CatalogFlag
    {
        public string Mask { get; init; } = string.Empty;

        public string Caption { get; init; } = string.Empty;

        public string ResourceKey { get; init; } = string.Empty;

        public string Resource { get; init; } = string.Empty;
    }
}
