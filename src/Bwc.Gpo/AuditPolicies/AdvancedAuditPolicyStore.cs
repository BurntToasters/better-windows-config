using System.Collections.Immutable;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.AuditPolicies;

/// <summary>
/// Typed local Machine-side MS-GPAC store. Its only setting file is the fixed advanced-audit audit.csv path; it edits
/// captured system subcategories and the two protocol global SACL values while retaining all other rows as opaque data.
/// </summary>
public sealed class AdvancedAuditPolicyStore
{
    private static readonly GpoFilePairFormat<AdvancedAuditPolicyDocument, AdvancedAuditPolicySnapshot> Format = new(
        "advanced-audit",
        "Bwc.Gpo.AdvancedAuditPolicyStore.v1",
        GpoFileNames.AdvancedAuditPolicyRelativePath,
        AdvancedAuditPolicyDocument.MaxBytes,
        AdvancedAuditPolicyDocument.CreateEmpty,
        bytes => AdvancedAuditPolicyDocument.Parse(bytes),
        error => error is AdvancedAuditPolicyFormatException,
        Describe,
        gptIni => gptIni.EnsureAdvancedAuditExtensionPair());

    private readonly GpoFilePairStore<AdvancedAuditPolicyDocument, AdvancedAuditPolicySnapshot> _files;

    /// <summary>Creates a store bound to the explicit local Machine GPO policy supplied by the caller.</summary>
    /// <param name="policy">The fixed GPO root, write policy, lock, backup and refresher.</param>
    /// <param name="options">Shared GPO writer options; null selects defaults.</param>
    public AdvancedAuditPolicyStore(IGpoStorePolicy policy, GpoStoreOptions? options = null)
    {
        _files = new GpoFilePairStore<AdvancedAuditPolicyDocument, AdvancedAuditPolicySnapshot>(policy, options, Format);
    }

    /// <summary>Reads the fixed audit.csv and gpt.ini files and exposes the closed typed catalog.</summary>
    /// <param name="cancellationToken">Checked before each fixed file is opened.</param>
    /// <returns>An immutable snapshot over file presence and bytes.</returns>
    public AdvancedAuditPolicySnapshot Read(CancellationToken cancellationToken = default) => _files.Read(cancellationToken);

    /// <summary>Applies explicit typed edits against an exact snapshot revision.</summary>
    /// <param name="changes">A non-implicit, scoped change set.</param>
    /// <param name="cancellationToken">Checked before locking and before the first replacement.</param>
    /// <returns>The transaction result and an independent post-operation read when available.</returns>
    public AdvancedAuditApplyResult Apply(AdvancedAuditChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var validation = Validate(changes);
        if (validation.Length > 0)
        {
            return new AdvancedAuditApplyResult(AdvancedAuditApplyStatus.ValidationRefused, false, [], null, false, null, null, validation);
        }

        AdvancedAuditEntry? refused = null;
        var result = _files.Apply(changes.ExpectedRevision, (document, snapshot) => (refused = Edit(document, snapshot, changes)) is null, cancellationToken);
        var error = result.Error ?? refused?.Error;
        ImmutableArray<AdvancedAuditValidationError> findings =
            refused is not null ? [new(refused.Key.EntryId, "AmbiguousOrUnreadable", "This row is duplicated or malformed and cannot be edited safely.")]
            : result.Status == GpoFilePairSaveStatus.Unreadable ? [new(string.Empty, "UnreadableStore", error!.Message)]
            : [];
        return new AdvancedAuditApplyResult(
            Status(result.Status, error), result.Wrote, result.WrittenPaths, result.BackupFolder, result.Refreshed, result.Snapshot, error, findings);
    }

    /// <summary>Makes the changes in the model. Returns the entry that cannot be edited, or null.</summary>
    private static AdvancedAuditEntry? Edit(AdvancedAuditPolicyDocument document, AdvancedAuditPolicySnapshot snapshot, AdvancedAuditChangeSet changes)
    {
        foreach (var change in changes.Changes)
        {
            var existing = snapshot.Get(change.Key);
            if (existing.ReadStatus is AdvancedAuditReadStatus.Ambiguous or AdvancedAuditReadStatus.Failed or AdvancedAuditReadStatus.Unsupported)
            {
                return existing;
            }

            switch (change)
            {
                case AdvancedAuditSetSystemChange set when existing.Value is AdvancedAuditSystemValue current && current.Setting == set.SystemValue.Setting:
                    break;
                case AdvancedAuditSetSystemChange set:
                    document.SetSystem(set.Key, set.SystemValue);
                    break;
                case AdvancedAuditSetSaclChange set when existing.Value is AdvancedAuditSddlValue current && string.Equals(current.Sddl, set.SaclValue.Sddl, StringComparison.Ordinal):
                    break;
                case AdvancedAuditSetSaclChange set:
                    document.SetSddl(set.Key, set.SaclValue);
                    break;
                case AdvancedAuditRemoveChange:
                    document.Remove(change.Key);
                    break;
            }
        }

        return null;
    }

    private static ImmutableArray<AdvancedAuditValidationError> Validate(AdvancedAuditChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<AdvancedAuditValidationError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validator = AdvancedAuditPolicyDocument.CreateEmpty();
        foreach (var change in changes.Changes)
        {
            if (change?.Key is not { } key)
            {
                errors.Add(new AdvancedAuditValidationError(string.Empty, "UnknownSetting", "A change must name one fixed audit setting."));
                continue;
            }

            AdvancedAuditSettingKey captured;
            try
            {
                captured = AdvancedAuditSettingKey.Resolve(key.EntryId);
            }
            catch (ArgumentException)
            {
                errors.Add(new AdvancedAuditValidationError(key.EntryId, "UnknownSetting", "The setting is outside the captured advanced-audit catalog."));
                continue;
            }

            if (captured.Kind != key.Kind || !string.Equals(captured.SubcategoryGuid, key.SubcategoryGuid, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new AdvancedAuditValidationError(key.EntryId, "UnknownSetting", "The setting key does not match the closed catalog."));
                continue;
            }

            if (!seen.Add(captured.EntryId))
            {
                errors.Add(new AdvancedAuditValidationError(captured.EntryId, "DuplicateEdit", "A setting may appear only once in a change set."));
                continue;
            }

            try
            {
                switch (change)
                {
                    case AdvancedAuditSetSystemChange set when captured.Kind == AdvancedAuditSettingKind.SystemSubcategory && set.SystemValue is not null:
                        validator.SetSystem(captured, set.SystemValue);
                        break;
                    case AdvancedAuditSetSaclChange set when captured.Kind == AdvancedAuditSettingKind.GlobalSacl && set.SaclValue is not null:
                        validator.SetSddl(captured, set.SaclValue);
                        break;
                    case AdvancedAuditRemoveChange:
                        validator.Remove(captured);
                        break;
                    default:
                        errors.Add(new AdvancedAuditValidationError(captured.EntryId, "UnsupportedOperation", "The operation and value type do not match the selected setting."));
                        break;
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or AdvancedAuditPolicyFormatException or ArgumentOutOfRangeException)
            {
                errors.Add(new AdvancedAuditValidationError(captured.EntryId, "InvalidValue", error.Message));
            }
        }

        return errors.ToImmutable();
    }

    private static AdvancedAuditPolicySnapshot Describe(GpoFilePairContent<AdvancedAuditPolicyDocument> content)
    {
        var entries = content.Document?.ReadEntries() ?? AdvancedAuditSettingKey.All
            .Select(key => new AdvancedAuditEntry(key, AdvancedAuditReadStatus.Failed, false, null, content.SettingError))
            .ToImmutableArray();
        return new AdvancedAuditPolicySnapshot(
            content.Revision, content.SettingFile.Exists, content.GptFile.Exists, entries, content.Document?.RawRows ?? [], content.SettingError, content.GptIniError);
    }

    private static AdvancedAuditApplyStatus Status(GpoFilePairSaveStatus status, Exception? error) => status switch
    {
        GpoFilePairSaveStatus.Applied => AdvancedAuditApplyStatus.Applied,
        GpoFilePairSaveStatus.NoOp => AdvancedAuditApplyStatus.NoOp,
        GpoFilePairSaveStatus.Refused => AdvancedAuditApplyStatus.ValidationRefused,
        GpoFilePairSaveStatus.Unreadable when error is AdvancedAuditPolicyFormatException => AdvancedAuditApplyStatus.ValidationRefused,
        GpoFilePairSaveStatus.Unreadable => Status(GpoFilePairErrors.Classify(error!), null),
        GpoFilePairSaveStatus.Stale => AdvancedAuditApplyStatus.Stale,
        GpoFilePairSaveStatus.Cancelled => AdvancedAuditApplyStatus.Cancelled,
        GpoFilePairSaveStatus.AccessDenied => AdvancedAuditApplyStatus.AccessDenied,
        GpoFilePairSaveStatus.RolledBack => AdvancedAuditApplyStatus.RolledBack,
        GpoFilePairSaveStatus.PartialFailure => AdvancedAuditApplyStatus.PartialFailure,
        _ => AdvancedAuditApplyStatus.Failed,
    };
}
