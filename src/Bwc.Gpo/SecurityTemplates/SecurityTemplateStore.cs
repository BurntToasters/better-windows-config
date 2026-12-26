using System.Collections.Immutable;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.SecurityTemplates;

/// <summary>
/// Typed, local Machine-side authoring for the captured part of GptTmpl.inf. The only writable targets are the fixed
/// security template and gpt.ini paths under the injected GPO policy. All mutations use the shared Bwc.Gpo lock,
/// backup, path policy, atomic writer and policy refresher.
/// </summary>
public sealed class SecurityTemplateStore
{
    private static readonly GpoFilePairFormat<SecurityTemplateDocument, SecurityTemplateSnapshot> Format = new(
        "security-template",
        "Bwc.Gpo.SecurityTemplateStore.v1",
        GpoFileNames.SecurityTemplateRelativePath,
        SecurityTemplateDocument.MaxBytes,
        SecurityTemplateDocument.CreateEmpty,
        bytes => SecurityTemplateDocument.Parse(bytes),
        error => error is SecurityTemplateFormatException,
        Describe,
        gptIni => gptIni.EnsureSecurityTemplateExtensionPair());

    private readonly GpoFilePairStore<SecurityTemplateDocument, SecurityTemplateSnapshot> _files;

    /// <summary>Creates a store scoped to the local Machine GPO defined by <paramref name="policy"/>.</summary>
    /// <param name="policy">The explicit GPO root, lock, backup, path policy and refresher.</param>
    /// <param name="options">Shared GPO writer options; null selects the defaults.</param>
    public SecurityTemplateStore(IGpoStorePolicy policy, GpoStoreOptions? options = null)
    {
        _files = new GpoFilePairStore<SecurityTemplateDocument, SecurityTemplateSnapshot>(policy, options, Format);
    }

    /// <summary>Reads every catalog setting, preserving absent overrides separately from explicit values.</summary>
    /// <param name="cancellationToken">Checked before opening each fixed file.</param>
    /// <returns>An immutable snapshot with a revision over both files' presence and exact bytes.</returns>
    public SecurityTemplateSnapshot Read(CancellationToken cancellationToken = default) => _files.Read(cancellationToken);

    /// <summary>
    /// Validates and applies one explicit set of local Machine template changes. The expected revision is checked again
    /// under Bwc.Gpo's process lock. A started multi-file save completes its recovery boundary regardless of cancellation.
    /// </summary>
    /// <param name="changes">The edits and exact source snapshot revision.</param>
    /// <param name="cancellationToken">Checked before the lock and immediately before the first file write.</param>
    /// <returns>The save disposition and, when readable, an independent post-operation snapshot.</returns>
    public SecurityTemplateApplyResult Apply(SecurityTemplateChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var validation = Validate(changes);
        if (validation.Length > 0)
        {
            return new SecurityTemplateApplyResult(SecurityTemplateApplyStatus.ValidationRefused, false, [], null, false, null, null, validation);
        }

        var result = _files.Apply(changes.ExpectedRevision, (document, _) => Edit(document, changes), cancellationToken);
        return new SecurityTemplateApplyResult(
            Status(result.Status, result.Error), result.Wrote, result.WrittenPaths, result.BackupFolder, result.Refreshed, result.Snapshot, result.Error, []);
    }

    private static bool Edit(SecurityTemplateDocument document, SecurityTemplateChangeSet changes)
    {
        foreach (var change in changes.Changes)
        {
            if (change is SecurityTemplateSetValueChange set)
            {
                document.Set(set.Key, set.Value);
            }
            else if (change is SecurityTemplateRemoveValueChange remove)
            {
                document.Remove(remove.Key);
            }
        }

        return true;
    }

    private static ImmutableArray<SecurityTemplateValidationError> Validate(SecurityTemplateChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityTemplateValidationError>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validator = SecurityTemplateDocument.CreateEmpty();
        foreach (var change in changes.Changes)
        {
            if (change?.Key is not { } key || !SecurityTemplateSettingKey.TryResolveEntryId(key.EntryId, out var captured) ||
                captured.Section != key.Section || !string.Equals(captured.NativeName, key.NativeName, StringComparison.OrdinalIgnoreCase) ||
                captured.RegistryKind != key.RegistryKind)
            {
                errors.Add(new SecurityTemplateValidationError(
                    change?.Key?.EntryId ?? string.Empty,
                    "UnknownSetting",
                    "The setting is outside the captured security-template catalog."));
                continue;
            }

            if (!seen.Add(key.EntryId))
            {
                errors.Add(new SecurityTemplateValidationError(key.EntryId, "DuplicateEdit", "A setting may appear only once in a change set."));
                continue;
            }

            try
            {
                switch (change)
                {
                    case SecurityTemplateSetValueChange set:
                        validator.Set(key, set.Value);
                        break;
                    case SecurityTemplateRemoveValueChange:
                        validator.Remove(key);
                        break;
                    default:
                        errors.Add(new SecurityTemplateValidationError(key.EntryId, "UnsupportedOperation", "The edit operation is not supported."));
                        break;
                }
            }
            catch (Exception error) when (error is ArgumentException or SecurityTemplateFormatException or FormatException or OverflowException)
            {
                errors.Add(new SecurityTemplateValidationError(key.EntryId, "InvalidValue", error.Message));
            }
        }

        return errors.ToImmutable();
    }

    private static SecurityTemplateSnapshot Describe(GpoFilePairContent<SecurityTemplateDocument> content) => new(
        content.Revision,
        content.SettingFile.Exists,
        [.. SecurityTemplateSettingKey.All.Select(key => ReadEntry(content, key))],
        content.SettingError,
        content.GptIniError);

    private static SecurityTemplateEntry ReadEntry(GpoFilePairContent<SecurityTemplateDocument> content, SecurityTemplateSettingKey key)
    {
        if (content.Document is not { } document)
        {
            return new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Failed, false, null, content.SettingError);
        }

        try
        {
            return document.ReadEntry(key);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new SecurityTemplateEntry(key, SecurityTemplateReadStatus.Failed, false, null, error);
        }
    }

    private static SecurityTemplateApplyStatus Status(GpoFilePairSaveStatus status, Exception? error) => status switch
    {
        GpoFilePairSaveStatus.Applied => SecurityTemplateApplyStatus.Applied,
        GpoFilePairSaveStatus.NoOp => SecurityTemplateApplyStatus.NoOp,
        GpoFilePairSaveStatus.Refused => SecurityTemplateApplyStatus.ValidationRefused,
        GpoFilePairSaveStatus.Unreadable => Status(GpoFilePairErrors.Classify(error!), null),
        GpoFilePairSaveStatus.Stale => SecurityTemplateApplyStatus.Stale,
        GpoFilePairSaveStatus.Cancelled => SecurityTemplateApplyStatus.Cancelled,
        GpoFilePairSaveStatus.AccessDenied => SecurityTemplateApplyStatus.AccessDenied,
        GpoFilePairSaveStatus.RolledBack => SecurityTemplateApplyStatus.RolledBack,
        GpoFilePairSaveStatus.PartialFailure => SecurityTemplateApplyStatus.PartialFailure,
        _ => SecurityTemplateApplyStatus.Failed,
    };
}
