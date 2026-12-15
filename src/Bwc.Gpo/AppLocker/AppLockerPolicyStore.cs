using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Security;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Bwc.Gpo.Store;

namespace Bwc.Gpo.AppLocker;

/// <summary>
/// Reads AppLocker local/effective XML through the inbox Windows cmdlets in Ship, and confines E2E saves to one XML
/// file under an explicit sandbox GPO root. It never edits Registry.pol itself.
/// </summary>
public sealed class AppLockerPolicyStore
{
    public const string SandboxPolicyRelativePath = "Machine\\Microsoft\\Windows NT\\AppLocker\\Bwc.AppLockerPolicy.xml";

    private const int MaximumPolicyBytes = 16 * 1024 * 1024;
    private const int MaximumRuleBytes = 1024 * 1024;
    private readonly IGpoStorePolicy _policy;
    private readonly GpoStoreOptions _options;
    private readonly GpoFileWriter _writer;
    private readonly bool _isSandbox;
    private readonly IAppLockerNativeLocal _native;

    public AppLockerPolicyStore(IGpoStorePolicy policy, GpoStoreOptions? options = null)
        : this(policy, options, AppLockerNativeLocalProcess.Instance)
    {
    }

    internal AppLockerPolicyStore(IGpoStorePolicy policy, GpoStoreOptions? options, IAppLockerNativeLocal native)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _options = options ?? new GpoStoreOptions();
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _writer = new GpoFileWriter(_policy, _options.WriteObserver)
        {
            RetryCount = _options.WriteRetryCount,
            RetryDelay = _options.WriteRetryDelay,
        };
        _isSandbox = policy is SandboxGpoStorePolicy;
        if (!_isSandbox && policy is not SystemGpoStorePolicy)
        {
            throw new ArgumentException("AppLocker requires the fixed system GPO or an explicit sandbox GPO policy.", nameof(policy));
        }
    }

    /// <summary>Reads the local GPO AppLocker XML and computes a revision from the exact observation.</summary>
    public AppLockerPolicySnapshot ReadLocal(CancellationToken cancellationToken = default) =>
        _isSandbox ? ReadSandbox(cancellationToken) : ReadNativeLocal(cancellationToken);

    /// <summary>Reads effective AppLocker policy independently through Get-AppLockerPolicy -Effective.</summary>
    /// <exception cref="AppLockerPolicyStoreException">The policy is a sandbox or the native reader failed.</exception>
    public AppLockerPolicySnapshot ReadEffective(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_isSandbox)
        {
            throw new AppLockerPolicyStoreException("ReadEffective", "SandboxEffectiveUnavailable", "A sandbox local GPO has no native effective policy source.");
        }

        string xml = AppLockerNativePolicyProcess.ReadEffective(cancellationToken);
        return Snapshot(xml, exists: true, DateTimeOffset.UtcNow);
    }

    /// <summary>Applies sparse collection/rule edits with stale checks, backup, safe rollback and local readback.</summary>
    public AppLockerPolicyApplyResult Apply(AppLockerPolicyChangeSet changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(AppLockerPolicyApplyStatus.Cancelled, false, false);
        }

#if BWC_E2E
        if (!_isSandbox)
        {
            return Refused("E2E live AppLocker policy writes are disabled; use an explicit sandbox GPO policy.");
        }
#endif

        ImmutableArray<string> validationErrors = ValidateChanges(changes);
        if (!validationErrors.IsEmpty)
        {
            return new AppLockerPolicyApplyResult(
                AppLockerPolicyApplyStatus.ValidationRefused,
                Wrote: false,
                LocalReadbackVerified: false,
                ImmutableArray<AppLockerPolicyCompletedOperation>.Empty,
                ImmutableArray<string>.Empty,
                BackupFolder: null,
                Snapshot: null,
                Error: null,
                validationErrors);
        }

        if (changes.Changes.IsEmpty)
        {
            return Result(AppLockerPolicyApplyStatus.NoOp, false, false, ReadLocal(cancellationToken));
        }

        try
        {
            using (WriteLock.Acquire(_policy, _options.LockTimeout))
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppLockerPolicySnapshot current = ReadLocal(cancellationToken);
                if (!string.Equals(changes.ExpectedRevision, current.Revision, StringComparison.Ordinal))
                {
                    return Result(AppLockerPolicyApplyStatus.Stale, false, false, current);
                }

                XDocument source = ParsePolicy(current.XmlPolicy, "Validate");
                ImmutableArray<string> documentErrors = ValidateDocumentForEdit(source);
                if (!documentErrors.IsEmpty)
                {
                    return new AppLockerPolicyApplyResult(
                        AppLockerPolicyApplyStatus.ValidationRefused,
                        Wrote: false,
                        LocalReadbackVerified: false,
                        ImmutableArray<AppLockerPolicyCompletedOperation>.Empty,
                        ImmutableArray<string>.Empty,
                        BackupFolder: null,
                        Snapshot: current,
                        Error: null,
                        documentErrors);
                }

                XDocument desired = ApplyChanges(source, changes.Changes, out ImmutableArray<AppLockerPolicyCompletedOperation> operations);
                string desiredXml = Serialize(desired);
                if (XmlEquivalent(current.XmlPolicy, desiredXml))
                {
                    return Result(AppLockerPolicyApplyStatus.NoOp, false, true, current, operations);
                }

                cancellationToken.ThrowIfCancellationRequested();
                return _isSandbox
                    ? ApplySandbox(current, desiredXml, operations, cancellationToken)
                    : ApplySystem(current, desiredXml, operations, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(AppLockerPolicyApplyStatus.Cancelled, false, false);
        }
        catch (AppLockerPolicyStoreException error)
        {
            return Failure(error.AccessDenied ? AppLockerPolicyApplyStatus.AccessDenied : AppLockerPolicyApplyStatus.Failed, error);
        }
        catch (GpoStoreException error)
        {
            var wrapped = FromGpo("Apply", error);
            return Failure(error.Win32Error == 5 ? AppLockerPolicyApplyStatus.AccessDenied : AppLockerPolicyApplyStatus.Failed, wrapped);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or SecurityException)
        {
            return Failure(AppLockerPolicyApplyStatus.Failed, new AppLockerPolicyStoreException("Apply", "StoreFailure", error.Message, innerException: error));
        }
    }

    private AppLockerPolicySnapshot ReadSandbox(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = SandboxPolicyPath;
        VerifySandboxReadPath(path);
        if (!File.Exists(path))
        {
            return Snapshot("<AppLockerPolicy Version=\"1\" />", exists: false, DateTimeOffset.UtcNow);
        }

        byte[] bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumPolicyBytes)
            {
                throw new AppLockerPolicyStoreException("ReadLocal", "PolicyTooLarge", "The sandbox AppLocker XML exceeds the store size limit.");
            }

            bytes = new byte[checked((int)stream.Length)];
            stream.ReadExactly(bytes);
        }
        catch (AppLockerPolicyStoreException)
        {
            throw;
        }
        catch (UnauthorizedAccessException error)
        {
            throw new AppLockerPolicyStoreException("ReadLocal", "SandboxReadDenied", error.Message, 5, accessDenied: true, innerException: error);
        }
        catch (IOException error)
        {
            throw new AppLockerPolicyStoreException("ReadLocal", "SandboxReadFailed", error.Message, innerException: error);
        }

        string xml = new UTF8Encoding(false, true).GetString(bytes);
        _ = ParsePolicy(xml, "ReadLocal");
        return Snapshot(xml, exists: true, DateTimeOffset.UtcNow);
    }

    private AppLockerPolicySnapshot ReadNativeLocal(CancellationToken cancellationToken)
    {
        string xml = _native.ReadLocal(cancellationToken);
        _ = ParsePolicy(xml, "ReadLocal");
        return Snapshot(xml, exists: true, DateTimeOffset.UtcNow);
    }

    private AppLockerPolicyApplyResult ApplySandbox(
        AppLockerPolicySnapshot current,
        string desiredXml,
        ImmutableArray<AppLockerPolicyCompletedOperation> operations,
        CancellationToken cancellationToken)
    {
        string path = SandboxPolicyPath;
        _policy.EnsureWriteAllowed(path);
        string? backupFolder = null;
        var written = ImmutableArray.CreateBuilder<string>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppLockerPolicySnapshot beforeWrite = ReadSandbox(cancellationToken);
            if (!string.Equals(beforeWrite.Revision, current.Revision, StringComparison.Ordinal))
            {
                return Result(AppLockerPolicyApplyStatus.Stale, false, false, beforeWrite, operations);
            }

            backupFolder = _writer.BackupFiles([path]);
            _writer.WriteAtomic(path, new UTF8Encoding(false).GetBytes(desiredXml));
            written.Add(path);
            AppLockerPolicySnapshot readback = ReadSandbox(CancellationToken.None);
            if (XmlEquivalent(readback.XmlPolicy, desiredXml))
            {
                return Result(AppLockerPolicyApplyStatus.Applied, true, true, readback, operations, written.ToImmutable(), backupFolder);
            }

            return Result(AppLockerPolicyApplyStatus.PartialFailure, true, false, readback, operations, written.ToImmutable(), backupFolder,
                new AppLockerPolicyStoreException("Readback", "SandboxReadbackMismatch", "The sandbox XML differs from the requested policy after the save."));
        }
        catch (Exception error) when (error is GpoStoreException or IOException or UnauthorizedAccessException or XmlException)
        {
            AppLockerPolicySnapshot? after = TryReadSandboxAfterFailure();
            if (after is not null && XmlEquivalent(after.XmlPolicy, desiredXml))
            {
                if (current.Exists)
                {
                    _writer.WriteAtomic(path, new UTF8Encoding(false).GetBytes(current.XmlPolicy));
                }
                else
                {
                    _writer.DeleteFile(path);
                }

                AppLockerPolicySnapshot restored = ReadSandbox(CancellationToken.None);
                bool rolledBack = restored.Exists == current.Exists && XmlEquivalent(restored.XmlPolicy, current.XmlPolicy);
                return Result(
                    rolledBack ? AppLockerPolicyApplyStatus.RolledBack : AppLockerPolicyApplyStatus.PartialFailure,
                    true,
                    rolledBack,
                    restored,
                    operations,
                    written.ToImmutable(),
                    backupFolder,
                    FromException("Apply", error));
            }

            return Result(
                after is null || XmlEquivalent(after.XmlPolicy, current.XmlPolicy)
                    ? AppLockerPolicyApplyStatus.Failed
                    : AppLockerPolicyApplyStatus.PartialFailure,
                after is not null && !XmlEquivalent(after.XmlPolicy, current.XmlPolicy),
                false,
                after,
                operations,
                written.ToImmutable(),
                backupFolder,
                FromException("Apply", error));
        }
    }

    private AppLockerPolicyApplyResult ApplySystem(
        AppLockerPolicySnapshot current,
        string desiredXml,
        ImmutableArray<AppLockerPolicyCompletedOperation> operations,
        CancellationToken cancellationToken)
    {
        string polPath = GpoFileNames.PolPath(_policy.GpoRoot, GpoSide.Machine);
        string gptPath = GpoFileNames.GptIniPath(_policy.GpoRoot);
        string? backupFolder = null;
        string stagePath = Path.Combine(
            _policy.GpoRoot,
            "Machine",
            "Microsoft",
            "Windows NT",
            "AppLocker",
            "bwc-stage-" + Guid.NewGuid().ToString("N") + ".xml");
        AppLockerPolicyStoreException? nativeError = null;
        bool setReturned = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            AppLockerPolicySnapshot beforeWrite = ReadNativeLocal(cancellationToken);
            if (!string.Equals(beforeWrite.Revision, current.Revision, StringComparison.Ordinal))
            {
                return Result(AppLockerPolicyApplyStatus.Stale, false, false, beforeWrite, operations);
            }

            backupFolder = _writer.BackupFiles([polPath, gptPath]);
            _writer.WriteAtomic(stagePath, new UTF8Encoding(false).GetBytes(desiredXml));
            cancellationToken.ThrowIfCancellationRequested();
            _native.SetLocal(stagePath, CancellationToken.None);
            setReturned = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(AppLockerPolicyApplyStatus.Cancelled, false, false, ReadNativeLocal(CancellationToken.None), operations, backupFolder: backupFolder);
        }
        catch (AppLockerPolicyStoreException error)
        {
            nativeError = error;
        }
        catch (GpoStoreException error)
        {
            nativeError = FromGpo("StagePolicy", error);
        }
        finally
        {
            try
            {
                _writer.DeleteFile(stagePath);
            }
            catch (GpoStoreException cleanupError)
            {
                nativeError ??= FromGpo("RemoveStage", cleanupError);
            }
        }

        AppLockerPolicySnapshot? afterApply = TryReadNativeAfterFailure();
        if (afterApply is not null && XmlEquivalent(afterApply.XmlPolicy, desiredXml))
        {
            if (nativeError is null || setReturned)
            {
                return Result(
                nativeError is null ? AppLockerPolicyApplyStatus.Applied : AppLockerPolicyApplyStatus.PartialFailure,
                wrote: true,
                readbackVerified: true,
                afterApply,
                operations,
                writtenPaths: [],
                backupFolder,
                nativeError);
            }

            // The native setter reported failure, but the requested XML appeared. Re-read once more and
            // restore only if the exact requested document is still present; this avoids overwriting an
            // external edit that raced the failed cmdlet.
            AppLockerPolicySnapshot? beforeRollback = TryReadNativeAfterFailure();
            if (beforeRollback is null)
            {
                return Result(
                    AppLockerPolicyApplyStatus.PartialFailure,
                    wrote: true,
                    readbackVerified: false,
                    snapshot: null,
                    operations,
                    backupFolder: backupFolder,
                    error: nativeError);
            }

            if (!XmlEquivalent(beforeRollback.XmlPolicy, desiredXml))
            {
                bool unchanged = XmlEquivalent(beforeRollback.XmlPolicy, current.XmlPolicy);
                return Result(
                    unchanged ? AppLockerPolicyApplyStatus.Failed : AppLockerPolicyApplyStatus.PartialFailure,
                    wrote: false,
                    readbackVerified: unchanged,
                    beforeRollback,
                    operations,
                    backupFolder: backupFolder,
                    error: nativeError ?? new AppLockerPolicyStoreException(
                        "Rollback",
                        "RollbackRefused",
                        "The local AppLocker policy changed before rollback; no overwrite was attempted."));
            }

            try
            {
                SetNativePolicy(current.XmlPolicy);
                AppLockerPolicySnapshot restored = ReadNativeLocal(CancellationToken.None);
                bool rolledBack = XmlEquivalent(restored.XmlPolicy, current.XmlPolicy);
                return Result(
                    rolledBack ? AppLockerPolicyApplyStatus.RolledBack : AppLockerPolicyApplyStatus.PartialFailure,
                    wrote: true,
                    readbackVerified: rolledBack,
                    restored,
                    operations,
                    backupFolder: backupFolder,
                    error: rolledBack
                        ? nativeError
                        : new AppLockerPolicyStoreException("Rollback", "RollbackReadbackMismatch", "The previous AppLocker policy could not be verified after rollback."));
            }
            catch (AppLockerPolicyStoreException rollbackError)
            {
                return Result(
                    AppLockerPolicyApplyStatus.PartialFailure,
                    wrote: true,
                    readbackVerified: false,
                    TryReadNativeAfterFailure(),
                    operations,
                    backupFolder: backupFolder,
                    error: rollbackError);
            }
            catch (GpoStoreException rollbackError)
            {
                return Result(
                    AppLockerPolicyApplyStatus.PartialFailure,
                    wrote: true,
                    readbackVerified: false,
                    TryReadNativeAfterFailure(),
                    operations,
                    backupFolder: backupFolder,
                    error: FromGpo("Rollback", rollbackError));
            }
        }

        if (afterApply is null)
        {
            return Result(
                AppLockerPolicyApplyStatus.PartialFailure,
                wrote: setReturned || nativeError is not null,
                readbackVerified: false,
                snapshot: null,
                operations,
                writtenPaths: [],
                backupFolder,
                nativeError ?? new AppLockerPolicyStoreException("Readback", "NativeReadbackUnavailable", "The local AppLocker policy could not be reread after a native save."));
        }

        if (XmlEquivalent(afterApply.XmlPolicy, current.XmlPolicy))
        {
            return Result(
                nativeError?.AccessDenied == true ? AppLockerPolicyApplyStatus.AccessDenied : AppLockerPolicyApplyStatus.Failed,
                wrote: false,
                readbackVerified: true,
                afterApply,
                operations,
                writtenPaths: [],
                backupFolder,
                nativeError);
        }

        return Result(
            AppLockerPolicyApplyStatus.PartialFailure,
            wrote: setReturned,
            readbackVerified: false,
            afterApply,
            operations,
            writtenPaths: [],
            backupFolder,
            nativeError ?? new AppLockerPolicyStoreException("Readback", "ExternalDivergence", "The local AppLocker policy diverged from both the original and requested policy; rollback was refused."));
    }

    private void SetNativePolicy(string xml)
    {
        string stagePath = Path.Combine(
            _policy.GpoRoot,
            "Machine",
            "Microsoft",
            "Windows NT",
            "AppLocker",
            "bwc-rollback-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            _writer.WriteAtomic(stagePath, new UTF8Encoding(false).GetBytes(xml));
            _native.SetLocal(stagePath, CancellationToken.None);
        }
        finally
        {
            _writer.DeleteFile(stagePath);
        }
    }

    private AppLockerPolicySnapshot? TryReadSandboxAfterFailure()
    {
        try
        {
            return ReadSandbox(CancellationToken.None);
        }
        catch (Exception error) when (error is AppLockerPolicyStoreException or XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private AppLockerPolicySnapshot? TryReadNativeAfterFailure()
    {
        try
        {
            return ReadNativeLocal(CancellationToken.None);
        }
        catch (AppLockerPolicyStoreException)
        {
            return null;
        }
    }

    private string SandboxPolicyPath => Path.GetFullPath(Path.Combine(_policy.GpoRoot, SandboxPolicyRelativePath));

    private void VerifySandboxReadPath(string path)
    {
        string root = Path.GetFullPath(_policy.GpoRoot);
        if (!IsUnder(root, path) || GpoPathChecks.HasReparsePoint(root, path, includePath: true, includeBoundary: true))
        {
            throw new AppLockerPolicyStoreException("ReadLocal", "SandboxPathRefused", "The AppLocker sandbox path is outside its GPO root or crosses a reparse point.");
        }
    }

    private static ImmutableArray<string> ValidateChanges(AppLockerPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<string>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (AppLockerPolicyChange change in changes.Changes)
        {
            string key = change switch
            {
                AppLockerSetEnforcementChange mode => $"collection:{mode.Collection}",
                AppLockerSetRuleChange rule => $"rule:{rule.RuleId:D}",
                AppLockerRemoveRuleChange rule => $"rule:{rule.RuleId:D}",
                _ => "unknown",
            };
            if (!keys.Add(key))
            {
                errors.Add($"Duplicate edit target '{key}'.");
            }

            if (change is AppLockerSetRuleChange setRule)
            {
                try
                {
                    XElement node = ParseRule(setRule.NativeRuleXml, setRule.Collection, setRule.RuleId);
                    ValidateRuleNode(node, setRule.Collection, setRule.RuleId);
                }
                catch (AppLockerPolicyStoreException error)
                {
                    errors.Add(error.Message);
                }
            }

            AppLockerCollectionType collection = change switch
            {
                AppLockerSetEnforcementChange mode => mode.Collection,
                AppLockerSetRuleChange rule => rule.Collection,
                AppLockerRemoveRuleChange rule => rule.Collection,
                _ => AppLockerCollectionType.Executable,
            };
            if (change is AppLockerSetEnforcementChange or AppLockerSetRuleChange or AppLockerRemoveRuleChange &&
                !Enum.IsDefined(collection))
            {
                errors.Add("The AppLocker collection kind is unknown.");
            }

            if (change is AppLockerSetEnforcementChange setModeValue &&
                !Enum.IsDefined(setModeValue.Mode))
            {
                errors.Add("The AppLocker enforcement mode is unknown.");
            }
        }

        return errors.ToImmutable();
    }

    private static ImmutableArray<string> ValidateDocumentForEdit(XDocument document)
    {
        XElement root = document.Root!;
        var errors = ImmutableArray.CreateBuilder<string>();
        var collections = root.Elements().Where(element => element.Name.LocalName == "RuleCollection")
            .GroupBy(element => (string?)element.Attribute("Type") ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        foreach (var duplicate in collections.Where(group => group.Count() > 1))
        {
            errors.Add($"Policy has duplicate RuleCollection Type '{duplicate.Key}'.");
        }

        var rules = root.Descendants().Where(element => element.Attribute("Id") is not null)
            .Select(element => (Node: element, Text: (string?)element.Attribute("Id")))
            .Where(item => Guid.TryParse(item.Text, out _))
            .GroupBy(item => Guid.Parse(item.Text!), EqualityComparer<Guid>.Default);
        foreach (var duplicate in rules.Where(group => group.Count() > 1))
        {
            errors.Add($"Policy has duplicate rule ID '{duplicate.Key:D}'.");
        }

        return errors.ToImmutable();
    }

    private static XDocument ApplyChanges(
        XDocument source,
        ImmutableArray<AppLockerPolicyChange> changes,
        out ImmutableArray<AppLockerPolicyCompletedOperation> completed)
    {
        XDocument document = new(source);
        XElement root = document.Root!;
        var operations = ImmutableArray.CreateBuilder<AppLockerPolicyCompletedOperation>();
        foreach (AppLockerPolicyChange change in changes)
        {
            switch (change)
            {
                case AppLockerSetEnforcementChange setMode:
                {
                    string nativeType = NativeCollectionName(setMode.Collection);
                    XElement? collection = FindCollection(root, nativeType);
                    if (collection is null)
                    {
                        collection = new XElement("RuleCollection", new XAttribute("Type", nativeType));
                        root.Add(collection);
                    }

                    collection.SetAttributeValue("EnforcementMode", NativeModeName(setMode.Mode));
                    operations.Add(new AppLockerPolicyCompletedOperation("SetCollectionEnforcement", setMode.Collection, null));
                    break;
                }
                case AppLockerSetRuleChange setRule:
                {
                    string nativeType = NativeCollectionName(setRule.Collection);
                    XElement? collection = FindCollection(root, nativeType);
                    if (collection is null)
                    {
                        collection = new XElement("RuleCollection", new XAttribute("Type", nativeType), new XAttribute("EnforcementMode", "NotConfigured"));
                        root.Add(collection);
                    }

                    XElement[] existing = root.Descendants()
                        .Where(element => string.Equals((string?)element.Attribute("Id"), setRule.RuleId.ToString("D"), StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    XElement replacement = ParseRule(setRule.NativeRuleXml, setRule.Collection, setRule.RuleId);
                    if (existing.Length == 1)
                    {
                        XElement old = existing[0];
                        if (!ReferenceEquals(old.Parent, collection))
                        {
                            throw StoreError("Apply", "RuleCollectionMismatch", $"Rule '{setRule.RuleId:D}' is stored in another collection.");
                        }

                        ValidateRuleNode(old, setRule.Collection, setRule.RuleId);
                        MergeRuleNode(old, replacement);
                    }
                    else
                    {
                        collection.Add(replacement);
                    }

                    operations.Add(new AppLockerPolicyCompletedOperation("SetRule", setRule.Collection, setRule.RuleId));
                    break;
                }
                case AppLockerRemoveRuleChange remove:
                {
                    XElement[] existing = root.Descendants()
                        .Where(element => string.Equals((string?)element.Attribute("Id"), remove.RuleId.ToString("D"), StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (existing.Length == 1)
                    {
                        XElement? parent = existing[0].Parent;
                        if (parent is null || parent.Name.LocalName != "RuleCollection")
                        {
                            throw StoreError("Apply", "RuleCollectionMissing", $"Rule '{remove.RuleId:D}' is not a direct RuleCollection child.");
                        }

                        XElement collection = parent;
                        if (!string.Equals((string?)collection.Attribute("Type"), NativeCollectionName(remove.Collection), StringComparison.OrdinalIgnoreCase))
                        {
                            throw StoreError("Apply", "RuleCollectionMismatch", $"Rule '{remove.RuleId:D}' is stored in another collection.");
                        }

                        ValidateRuleNode(existing[0], remove.Collection, remove.RuleId);
                        existing[0].Remove();
                    }

                    operations.Add(new AppLockerPolicyCompletedOperation("RemoveRule", remove.Collection, remove.RuleId));
                    break;
                }
                default:
                    throw StoreError("Validate", "UnsupportedChange", "The AppLocker change type is not supported.");
            }
        }

        completed = operations.ToImmutable();
        return document;
    }

    private static void MergeRuleNode(XElement existing, XElement replacement)
    {
        string[] knownAttributes = ["Id", "Name", "Description", "UserOrGroupSid", "Action"];
        foreach (string name in knownAttributes)
        {
            XAttribute? attribute = replacement.Attribute(name);
            if (attribute is not null)
            {
                existing.SetAttributeValue(name, attribute.Value);
            }
        }

        foreach (string childName in new[] { "Conditions", "Exceptions" })
        {
            existing.Elements().Where(element => element.Name.LocalName == childName).Remove();
            XElement? replacementChild = replacement.Elements().FirstOrDefault(element => element.Name.LocalName == childName);
            if (replacementChild is not null)
            {
                existing.Add(new XElement(replacementChild));
            }
        }
    }

    private static XElement ParseRule(string xml, AppLockerCollectionType collection, Guid ruleId)
    {
        if (Encoding.UTF8.GetByteCount(xml) > MaximumRuleBytes)
        {
            throw StoreError("ValidateRule", "RuleTooLarge", "The AppLocker rule exceeds the size limit.");
        }

        try
        {
            using var stringReader = new StringReader(xml);
            using XmlReader reader = XmlReader.Create(stringReader, SafeXmlSettings(MaximumRuleBytes));
            XElement node = XElement.Load(reader, LoadOptions.PreserveWhitespace);
            ValidateRuleNode(node, collection, ruleId);
            return node;
        }
        catch (AppLockerPolicyStoreException)
        {
            throw;
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException)
        {
            throw StoreError("ValidateRule", "MalformedRuleXml", "The AppLocker rule XML is malformed or contains multiple elements.", error);
        }
    }

    private static void ValidateRuleNode(XElement node, AppLockerCollectionType collection, Guid expectedId)
    {
        string element = node.Name.LocalName;
        bool packagedCollection = collection == AppLockerCollectionType.PackagedApp;
        bool typeMatches = element is "FilePathRule" or "FilePublisherRule" or "FileHashRule";
        if (!typeMatches)
        {
            throw StoreError("ValidateRule", "CollectionConditionMismatch", "The rule element is not supported by its AppLocker collection.");
        }

        if (!Guid.TryParse((string?)node.Attribute("Id"), out Guid actualId) || actualId != expectedId)
        {
            throw StoreError("ValidateRule", "RuleIdMismatch", "The AppLocker rule ID is missing or differs from the requested stable ID.");
        }

        string name = (string?)node.Attribute("Name") ?? string.Empty;
        string description = (string?)node.Attribute("Description") ?? string.Empty;
        string sid = (string?)node.Attribute("UserOrGroupSid") ?? string.Empty;
        string action = (string?)node.Attribute("Action") ?? string.Empty;
        if (name.Length is 0 or > 256 || description.Length > 2048 ||
            action is not ("Allow" or "Deny") || !IsSid(sid))
        {
            throw StoreError("ValidateRule", "InvalidRuleAttributes", "The AppLocker rule requires a bounded name/description, valid SID, and Allow or Deny action.");
        }

        XElement[] conditionsContainers = node.Elements().Where(child => child.Name.LocalName == "Conditions").ToArray();
        XElement? conditions = conditionsContainers.Length == 1 ? conditionsContainers[0] : null;
        if (conditions is null || conditions.Elements().Count() != 1 ||
            node.Elements().Count(child => child.Name.LocalName == "Exceptions") > 1)
        {
            throw StoreError("ValidateRule", "InvalidRuleConditions", "The AppLocker rule must contain one condition and at most one exception list.");
        }

        string conditionType = conditions.Elements().Single().Name.LocalName;
        if (packagedCollection
                ? element != "FilePublisherRule" || conditionType != "FilePublisherCondition"
                : (collection == AppLockerCollectionType.Executable || collection == AppLockerCollectionType.WindowsInstaller ||
                    collection == AppLockerCollectionType.Script || collection == AppLockerCollectionType.Dll) &&
                    !((element, conditionType) is ("FilePathRule", "FilePathCondition") or
                        ("FilePublisherRule", "FilePublisherCondition") or
                        ("FileHashRule", "FileHashCondition")))
        {
            throw StoreError("ValidateRule", "CollectionConditionMismatch", "The AppLocker condition is not supported by its collection.");
        }

        XElement? exceptions = node.Elements().FirstOrDefault(child => child.Name.LocalName == "Exceptions");
        if (exceptions is not null && exceptions.Elements().Any(exception =>
            exception.Name.LocalName is not ("FilePathCondition" or "FilePublisherCondition" or "FileHashCondition")))
        {
            throw StoreError("ValidateRule", "UnsupportedException", "The AppLocker rule contains an unsupported exception condition.");
        }
    }

    private static bool IsSid(string value)
    {
        try
        {
            _ = new SecurityIdentifier(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static XDocument ParsePolicy(string xml, string operation)
    {
        if (Encoding.UTF8.GetByteCount(xml) > MaximumPolicyBytes)
        {
            throw StoreError(operation, "PolicyTooLarge", "The AppLocker XML policy exceeds the store size limit.");
        }

        try
        {
            using var stringReader = new StringReader(xml);
            using XmlReader reader = XmlReader.Create(stringReader, SafeXmlSettings(MaximumPolicyBytes));
            XDocument document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            if (document.Root?.Name.LocalName != "AppLockerPolicy" ||
                !string.Equals((string?)document.Root.Attribute("Version"), "1", StringComparison.Ordinal))
            {
                throw StoreError(operation, "UnsupportedPolicySchema", "The AppLocker policy root or schema version is unsupported.");
            }

            return document;
        }
        catch (AppLockerPolicyStoreException)
        {
            throw;
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException)
        {
            throw StoreError(operation, "MalformedPolicyXml", "The AppLocker XML policy is malformed or contains a prohibited DTD.", error);
        }
    }

    private static XmlReaderSettings SafeXmlSettings(int maximumBytes) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = maximumBytes,
        MaxCharactersFromEntities = 0,
        IgnoreComments = false,
        IgnoreWhitespace = false,
    };

    private static AppLockerPolicySnapshot Snapshot(string xml, bool exists, DateTimeOffset observedAt)
    {
        string revisionInput = exists ? "present\n" + xml : "absent";
        string revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(revisionInput)));
        return new AppLockerPolicySnapshot(revision, exists, xml, observedAt);
    }

    private static string Serialize(XDocument document)
    {
        using var writer = new StringWriter();
        document.Save(writer, SaveOptions.DisableFormatting);
        string value = writer.ToString();
        return value.StartsWith("<?xml", StringComparison.Ordinal) && value.Contains("?>", StringComparison.Ordinal)
            ? value[(value.IndexOf("?>", StringComparison.Ordinal) + 2)..].TrimStart()
            : value;
    }

    private static bool XmlEquivalent(string left, string right)
    {
        try
        {
            XDocument leftDocument = ParsePolicy(left, "Compare");
            XDocument rightDocument = ParsePolicy(right, "Compare");
            return string.Equals(Canonical(leftDocument.Root!), Canonical(rightDocument.Root!), StringComparison.Ordinal);
        }
        catch (AppLockerPolicyStoreException)
        {
            return false;
        }
    }

    private static string Canonical(XElement element)
    {
        var result = new StringBuilder();
        result.Append('<').Append(element.Name);
        foreach (XAttribute attribute in element.Attributes().OrderBy(item => item.Name.ToString(), StringComparer.Ordinal))
        {
            result.Append(' ').Append(attribute.Name).Append("=\"").Append(Escape(attribute.Value)).Append('"');
        }

        result.Append('>');
        foreach (XNode child in element.Nodes())
        {
            switch (child)
            {
                case XElement childElement:
                    result.Append(Canonical(childElement));
                    break;
                case XText text when !string.IsNullOrWhiteSpace(text.Value):
                    result.Append(Escape(text.Value));
                    break;
                case XComment comment:
                    result.Append("<!--").Append(comment.Value).Append("-->");
                    break;
                case XCData cdata:
                    result.Append("<![CDATA[").Append(cdata.Value).Append("]]>");
                    break;
            }
        }

        result.Append("</").Append(element.Name).Append('>');
        return result.ToString();
    }

    private static string Escape(string value) => value.Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace("\"", "&quot;", StringComparison.Ordinal);

    private static XElement? FindCollection(XElement root, string nativeType) => root.Elements()
        .SingleOrDefault(element => element.Name.LocalName == "RuleCollection" &&
            string.Equals((string?)element.Attribute("Type"), nativeType, StringComparison.OrdinalIgnoreCase));

    private static string NativeCollectionName(AppLockerCollectionType collection) => collection switch
    {
        AppLockerCollectionType.Executable => "Exe",
        AppLockerCollectionType.WindowsInstaller => "Msi",
        AppLockerCollectionType.Script => "Script",
        AppLockerCollectionType.PackagedApp => "Appx",
        AppLockerCollectionType.Dll => "Dll",
        _ => throw StoreError("Validate", "UnsupportedCollection", "The AppLocker collection is unsupported."),
    };

    private static string NativeModeName(AppLockerEnforcementMode mode) => mode switch
    {
        AppLockerEnforcementMode.NotConfigured => "NotConfigured",
        AppLockerEnforcementMode.Enforced => "Enabled",
        AppLockerEnforcementMode.AuditOnly => "AuditOnly",
        _ => throw StoreError("Validate", "UnsupportedEnforcementMode", "The AppLocker enforcement mode is unsupported."),
    };

    private static AppLockerPolicyStoreException StoreError(string operation, string code, string message, Exception? inner = null) =>
        new(operation, code, message, innerException: inner);

    private static AppLockerPolicyStoreException FromGpo(string operation, GpoStoreException error) =>
        new(operation, error.Reason.ToString(), error.Message, error.Win32Error == 0 ? null : error.Win32Error, error.Win32Error == 5, error);

    private static AppLockerPolicyStoreException FromException(string operation, Exception error) => error switch
    {
        AppLockerPolicyStoreException storeError => storeError,
        GpoStoreException gpoError => FromGpo(operation, gpoError),
        _ => new AppLockerPolicyStoreException(operation, error.GetType().Name, error.Message, innerException: error),
    };

    private static bool IsUnder(string root, string path)
    {
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static AppLockerPolicyApplyResult Result(
        AppLockerPolicyApplyStatus status,
        bool wrote,
        bool readbackVerified,
        AppLockerPolicySnapshot? snapshot = null,
        ImmutableArray<AppLockerPolicyCompletedOperation> operations = default,
        ImmutableArray<string> writtenPaths = default,
        string? backupFolder = null,
        AppLockerPolicyStoreException? error = null,
        ImmutableArray<string> validationErrors = default) => new(
            status,
            wrote,
            readbackVerified,
            operations.IsDefault ? ImmutableArray<AppLockerPolicyCompletedOperation>.Empty : operations,
            writtenPaths.IsDefault ? ImmutableArray<string>.Empty : writtenPaths,
            backupFolder,
            snapshot,
            error,
            validationErrors.IsDefault ? ImmutableArray<string>.Empty : validationErrors);

    private static AppLockerPolicyApplyResult Failure(AppLockerPolicyApplyStatus status, AppLockerPolicyStoreException error) =>
        Result(status, false, false, error: error);

    private AppLockerPolicyApplyResult Refused(string message) =>
        Result(AppLockerPolicyApplyStatus.ValidationRefused, false, false,
            error: new AppLockerPolicyStoreException("Validate", "PolicyBoundaryRefused", message),
            validationErrors: [message]);

}
