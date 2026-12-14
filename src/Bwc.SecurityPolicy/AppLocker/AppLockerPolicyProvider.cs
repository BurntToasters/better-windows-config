using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Bwc.Gpo.AppLocker;
using Bwc.Gpo.Store;

namespace Bwc.SecurityPolicy.AppLocker;

/// <summary>
/// Reads source-specific XML for E2E so effective policy remains independent from sandboxed local XML.
/// </summary>
#if BWC_E2E
public interface IAppLockerEffectivePolicyReaderForE2E
{
    string Read(CancellationToken cancellationToken);
}
#endif

/// <summary>Reads local/effective AppLocker policy separately and applies only explicit supported rule edits.</summary>
public sealed class AppLockerPolicyProvider : ISecurityPolicyProvider
{
    private static readonly ImmutableArray<AppLockerCollectionKind> Collections =
    [
        AppLockerCollectionKind.Executable,
        AppLockerCollectionKind.WindowsInstaller,
        AppLockerCollectionKind.Script,
        AppLockerCollectionKind.PackagedApp,
        AppLockerCollectionKind.Dll,
    ];

    private static readonly ImmutableDictionary<string, AppLockerCollectionKind> CollectionByToken =
        Collections.ToImmutableDictionary(GetCollectionToken, collection => collection, StringComparer.OrdinalIgnoreCase);

    private static readonly Regex HashData = new("^0x[0-9A-Fa-f]+$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private readonly AppLockerPolicyStore _store;
#if BWC_E2E
    private readonly IAppLockerEffectivePolicyReaderForE2E? _effectiveReader;

    /// <summary>Creates a native reader with the E2E flavor's no-live-write policy.</summary>
    public AppLockerPolicyProvider()
    {
        _store = new AppLockerPolicyStore(new SystemGpoStorePolicy());
    }

    /// <summary>Creates a provider whose local AppLocker XML is confined to an explicit sandbox GPO.</summary>
    public AppLockerPolicyProvider(
        SandboxGpoStorePolicy sandboxPolicy,
        GpoStoreOptions? options = null,
        IAppLockerEffectivePolicyReaderForE2E? effectiveReader = null)
    {
        ArgumentNullException.ThrowIfNull(sandboxPolicy);
        _store = new AppLockerPolicyStore(sandboxPolicy, options);
        _effectiveReader = effectiveReader;
    }
#else
    /// <summary>Creates a provider for local AppLocker GPO and the independent effective Windows policy source.</summary>
    public AppLockerPolicyProvider()
    {
        _store = new AppLockerPolicyStore(new SystemGpoStorePolicy());
    }
#endif

    /// <inheritdoc />
    public SecurityPolicyFamily Family => SecurityPolicyFamily.AppLocker;

    /// <summary>Stable IDs of the five native RuleCollection enforcement entries.</summary>
    public static ImmutableArray<string> EnforcementEntryIds => Collections.Select(GetEnforcementEntryId).ToImmutableArray();

    /// <summary>Tests whether an ID maps to a captured AppLocker collection or rule entry.</summary>
    public static bool IsPolicyEntry(string entryId) =>
        TryGetEntry(entryId, out _, out _) || TryGetUnsupportedCollection(entryId, out _);

    /// <summary>Returns the collection represented by a supported or unsupported collection row.</summary>
    public static bool TryGetCollection(string entryId, out AppLockerCollectionKind collection)
    {
        if (TryGetEntry(entryId, out collection, out _))
        {
            return true;
        }

        return TryGetUnsupportedCollection(entryId, out collection);
    }

    /// <summary>Returns whether an entry identifies a supported rule row.</summary>
    public static bool IsRuleEntry(string entryId) => TryGetEntry(entryId, out _, out string? ruleId) && ruleId is not null;

    /// <summary>Tests whether an ID represents a collection enforcement entry.</summary>
    public static bool IsEnforcementEntry(string entryId) =>
        TryGetEntry(entryId, out _, out string? ruleId) && ruleId is null;

    /// <summary>Gets one collection's enforcement stable ID.</summary>
    public static string GetEnforcementEntryId(AppLockerCollectionKind collection) =>
        $"applocker.collection.{GetCollectionToken(collection)}.enforcement";

    /// <summary>Gets one rule's stable ID.</summary>
    public static string GetRuleEntryId(AppLockerCollectionKind collection, Guid ruleId)
    {
        if (ruleId == Guid.Empty)
        {
            throw new ArgumentException("An AppLocker rule ID cannot be empty.", nameof(ruleId));
        }

        return $"applocker.rule.{GetCollectionToken(collection)}.{ruleId:D}".ToLowerInvariant();
    }

    /// <summary>Gets the English fallback row caption for a stable ID.</summary>
    public static string GetDisplayName(string entryId) => TryGetEntry(entryId, out _, out string? rule)
        ? rule is null ? "Enforcement mode" : $"AppLocker rule {rule[..Math.Min(8, rule.Length)]}"
        : TryGetUnsupportedCollection(entryId, out _)
            ? "Unsupported AppLocker rule"
            : throw new KeyNotFoundException($"No AppLocker row maps entry ID '{entryId}'.");

    /// <inheritdoc />
    public async Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => BuildSnapshot(ReadSources(cancellationToken)), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(changes.Target, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        ImmutableArray<SecurityPolicyValidationError> validation = ValidateChangeSet(changes);
        if (!validation.IsEmpty)
        {
            return Result(changes.Target, SecurityPolicyApplyStatus.ValidationRefused, wrote: false,
                validation: SecurityPolicyValidationResult.Invalid(validation));
        }

        if (changes.Changes.IsEmpty)
        {
            return Result(changes.Target, SecurityPolicyApplyStatus.NoOp, wrote: false);
        }

        PolicySources sources;
        SecurityPolicyFamilySnapshot current;
        try
        {
            (sources, current) = await Task.Run(() =>
            {
                PolicySources observed = ReadSources(cancellationToken);
                return (observed, BuildSnapshot(observed));
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes.Target, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (SecurityPolicyException readException)
        {
            return Result(changes.Target, readException.NativeErrorCode?.Code == "5"
                ? SecurityPolicyApplyStatus.AccessDenied
                : SecurityPolicyApplyStatus.PartialFailure,
                wrote: false,
                error: readException);
        }

        if (sources.Local is null || sources.LocalError is not null)
        {
            AppLockerPolicyStoreException localReadError = sources.LocalError ??
                new AppLockerPolicyStoreException("ReadLocal", "MissingLocalSnapshot", "The local AppLocker source returned no snapshot.");
            return Result(changes.Target,
                localReadError.AccessDenied ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                wrote: false,
                error: Translate(localReadError, "ReadLocal", changes.Changes.FirstOrDefault()?.EntryId));
        }

        // The write target is the local GPO store, so only the local part of the revision decides staleness.
        // A refresh that changes the effective policy alone must not refuse the next local edit.
        string? expectedLocalPart = LocalRevisionPart(changes.ExpectedRevision);
        if (expectedLocalPart is null ||
            !string.Equals(expectedLocalPart, LocalRevisionPart(current.Revision), StringComparison.Ordinal))
        {
            return Result(changes.Target, SecurityPolicyApplyStatus.StaleRevision, wrote: false,
                error: PolicyError("Apply", null, "StaleRevision", "The AppLocker local policy changed after the view was read."));
        }

        var nativeChanges = ImmutableArray.CreateBuilder<AppLockerPolicyChange>();
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (!TryGetEntry(change.EntryId, out AppLockerCollectionKind collection, out string? ruleIdText))
            {
                return Refused(changes, SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId);
            }

            if (ruleIdText is null)
            {
                if (change is SecurityPolicyRemoveValueChange)
                {
                    nativeChanges.Add(new AppLockerSetEnforcementChange(collection.ToStoreCollection(), AppLockerEnforcementMode.NotConfigured));
                    continue;
                }

                if (change is not SecurityPolicySetValueChange { Value: SecurityPolicyEnumValue mode })
                {
                    return Refused(changes, SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId);
                }

                nativeChanges.Add(new AppLockerSetEnforcementChange(collection.ToStoreCollection(), ToStoreMode(mode.ValueId)));
                continue;
            }

            Guid ruleId = Guid.Parse(ruleIdText);
            if (change is SecurityPolicyRemoveValueChange)
            {
                nativeChanges.Add(new AppLockerRemoveRuleChange(collection.ToStoreCollection(), ruleId));
                continue;
            }

            if (change is not SecurityPolicySetValueChange { Value: AppLockerRulePolicyValue rule } ||
                rule.RuleId != ruleId || rule.Collection != collection)
            {
                return Refused(changes, SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId);
            }

            SecurityPolicyValidationError? ruleError = ValidateRule(rule);
            if (ruleError is not null)
            {
                return Result(changes.Target, SecurityPolicyApplyStatus.ValidationRefused, wrote: false,
                    validation: SecurityPolicyValidationResult.Invalid(ImmutableArray.Create(ruleError)));
            }

            XElement nativeRule = SerializeRule(rule);
            nativeChanges.Add(new AppLockerSetRuleChange(collection.ToStoreCollection(), ruleId, nativeRule.ToString(SaveOptions.DisableFormatting)));
        }

        AppLockerPolicyApplyResult applied;
        try
        {
            applied = await Task.Run(
                () => _store.Apply(new AppLockerPolicyChangeSet(sources.Local.Revision, nativeChanges), cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Result(changes.Target, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (AppLockerPolicyStoreException storeException)
        {
            SecurityPolicyException translated = Translate(storeException, "Apply", changes.Changes.FirstOrDefault()?.EntryId);
            return Result(changes.Target,
                storeException.AccessDenied ? SecurityPolicyApplyStatus.AccessDenied : SecurityPolicyApplyStatus.PartialFailure,
                wrote: false,
                error: translated);
        }

        SecurityPolicyApplyStatus status = applied.Status switch
        {
            AppLockerPolicyApplyStatus.Applied when applied.LocalReadbackVerified => SecurityPolicyApplyStatus.Complete,
            AppLockerPolicyApplyStatus.NoOp => SecurityPolicyApplyStatus.NoOp,
            AppLockerPolicyApplyStatus.ValidationRefused => SecurityPolicyApplyStatus.ValidationRefused,
            AppLockerPolicyApplyStatus.Stale => SecurityPolicyApplyStatus.StaleRevision,
            AppLockerPolicyApplyStatus.Cancelled => SecurityPolicyApplyStatus.Cancelled,
            AppLockerPolicyApplyStatus.AccessDenied => SecurityPolicyApplyStatus.AccessDenied,
            AppLockerPolicyApplyStatus.RolledBack or AppLockerPolicyApplyStatus.PartialFailure or AppLockerPolicyApplyStatus.Failed =>
                SecurityPolicyApplyStatus.PartialFailure,
            _ => SecurityPolicyApplyStatus.PartialFailure,
        };

        ImmutableArray<SecurityPolicyFamilySnapshot> refreshed = ImmutableArray<SecurityPolicyFamilySnapshot>.Empty;
        SecurityPolicyException? error = applied.Error is null ? null : Translate(applied.Error, "Apply", changes.Changes.FirstOrDefault()?.EntryId);
        if (status is SecurityPolicyApplyStatus.Complete or SecurityPolicyApplyStatus.NoOp || applied.Wrote)
        {
            try
            {
                SecurityPolicyFamilySnapshot reread = await Task.Run(
                    () => BuildSnapshot(ReadSources(cancellationToken)),
                    cancellationToken).ConfigureAwait(false);
                refreshed = ImmutableArray.Create(reread);
            }
            catch (Exception readError) when (readError is SecurityPolicyException or AppLockerPolicyStoreException)
            {
                status = SecurityPolicyApplyStatus.PartialFailure;
                error = readError is SecurityPolicyException policyError
                    ? policyError
                    : Translate((AppLockerPolicyStoreException)readError, "Readback", changes.Changes.FirstOrDefault()?.EntryId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                status = SecurityPolicyApplyStatus.PartialFailure;
                error = PolicyError("Readback", changes.Changes.FirstOrDefault()?.EntryId, "ReadbackCancelled",
                    "The AppLocker change completed, but the follow-up read was cancelled.");
            }
        }

        var completed = (applied.CompletedOperations.IsDefault
                ? ImmutableArray<AppLockerPolicyCompletedOperation>.Empty
                : applied.CompletedOperations)
            .Where(operation => operation.Collection.HasValue)
            .Select(operation => (operation.Collection!.Value, operation.RuleId))
            .ToHashSet();
        ImmutableArray<SecurityPolicyApplyOperation> operations = changes.Changes.Select(change =>
        {
            TryGetEntry(change.EntryId, out AppLockerCollectionKind collection, out string? ruleIdText);
            Guid? ruleId = ruleIdText is null ? null : Guid.Parse(ruleIdText);
            bool operationCompleted = completed.Contains((collection.ToStoreCollection(), ruleId));
            SecurityPolicyOperationStatus operationStatus = applied.Status == AppLockerPolicyApplyStatus.RolledBack
                ? SecurityPolicyOperationStatus.Completed
                : operationCompleted
                    ? SecurityPolicyOperationStatus.Completed
                    : applied.Wrote ? SecurityPolicyOperationStatus.Failed : SecurityPolicyOperationStatus.NotStarted;
            return new SecurityPolicyApplyOperation(
                applied.Status == AppLockerPolicyApplyStatus.RolledBack ? "AppLockerPolicyChangeRolledBack" : "AppLockerPolicyChange",
                ImmutableArray.Create(change.EntryId),
                operationStatus,
                error?.NativeErrorCode);
        }).ToImmutableArray();
        SecurityPolicyValidationResult? validationResult = applied.ValidationErrors.IsEmpty
            ? validation.IsEmpty ? SecurityPolicyValidationResult.Valid : SecurityPolicyValidationResult.Invalid(validation)
            : SecurityPolicyValidationResult.Invalid(applied.ValidationErrors.Select(_ =>
                new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue)).ToImmutableArray());
        return new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            status,
            applied.Wrote,
            validationResult,
            operations,
            refreshed,
            error);
    }

    private PolicySources ReadSources(CancellationToken cancellationToken)
    {
        AppLockerPolicySnapshot? local = null;
        AppLockerPolicyStoreException? localError = null;
        try
        {
            local = _store.ReadLocal(cancellationToken);
        }
        catch (AppLockerPolicyStoreException error)
        {
            localError = error;
        }

        string? effectiveXml = null;
        AppLockerPolicyStoreException? effectiveError = null;
        try
        {
#if BWC_E2E
            effectiveXml = _effectiveReader?.Read(cancellationToken) ?? _store.ReadEffective(cancellationToken).XmlPolicy;
#else
            effectiveXml = _store.ReadEffective(cancellationToken).XmlPolicy;
#endif
        }
        catch (AppLockerPolicyStoreException error)
        {
            effectiveError = error;
        }

        ParsedPolicy? parsedLocal = null;
        if (local is not null)
        {
            parsedLocal = ParsePolicy(local.XmlPolicy, "ReadLocal", out AppLockerPolicyStoreException? parseLocalError);
            if (parsedLocal is null)
            {
                localError = parseLocalError;
            }
        }

        ParsedPolicy? parsedEffective = null;
        if (effectiveXml is not null)
        {
            parsedEffective = ParsePolicy(effectiveXml, "ReadEffective", out AppLockerPolicyStoreException? parseEffectiveError);
            if (parsedEffective is null)
            {
                effectiveError = parseEffectiveError;
            }
        }

        return new PolicySources(local, parsedLocal, localError, effectiveXml, parsedEffective, effectiveError);
    }

    private SecurityPolicyFamilySnapshot BuildSnapshot(PolicySources sources)
    {
        string revision = ComputeCombinedRevision(sources);
        var outcomes = ImmutableArray.CreateBuilder<SecurityPolicyEntryReadOutcome>();
        AddSourceOutcome(outcomes, "applocker.source.local", "Local AppLocker policy", sources.LocalError);
        AddSourceOutcome(outcomes, "applocker.source.effective", "Effective AppLocker policy", sources.EffectiveError);

        var localRules = sources.LocalPolicy?.Rules ?? ImmutableDictionary<(AppLockerCollectionKind, Guid), AppLockerRulePolicyValue>.Empty;
        var effectiveRules = sources.EffectivePolicy?.Rules ?? ImmutableDictionary<(AppLockerCollectionKind, Guid), AppLockerRulePolicyValue>.Empty;
        var unsupportedRules = sources.LocalPolicy?.UnsupportedRules ?? ImmutableArray<UnsupportedRule>.Empty;

        foreach (AppLockerCollectionKind collection in Collections)
        {
            string entryId = GetEnforcementEntryId(collection);
            SecurityPolicyEntryDefinition definition = new(
                entryId,
                SecurityPolicyValueKind.Enum,
                new SecurityPolicyEnumConstraint(["not-configured", "enforced", "audit-only"]));
            SecurityPolicyConfiguredValue configured;
            SecurityPolicyEffectiveValue effective;
            SecurityPolicyEntryReadStatus status = SecurityPolicyEntryReadStatus.Read;
            SecurityPolicyException? rowError = null;

            if (sources.LocalError is not null)
            {
                configured = sources.LocalError.AccessDenied ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown;
                status = sources.LocalError.AccessDenied ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed;
                rowError = Translate(sources.LocalError, "ReadLocal", entryId);
            }
            else
            {
                AppLockerCollectionObservation? local = sources.LocalPolicy?.Collections.GetValueOrDefault(collection);
                configured = local is null
                    ? SecurityPolicyConfiguredValue.NotConfigured
                    : SecurityPolicyConfiguredValue.Configured(new SecurityPolicyEnumValue(local.EnforcementId));
            }

            if (sources.EffectiveError is not null)
            {
                effective = sources.EffectiveError.AccessDenied ? SecurityPolicyEffectiveValue.Denied : SecurityPolicyEffectiveValue.Unknown;
                rowError ??= Translate(sources.EffectiveError, "ReadEffective", entryId);
                if (status == SecurityPolicyEntryReadStatus.Read)
                {
                    status = sources.EffectiveError.AccessDenied ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Unknown;
                }
            }
            else
            {
                AppLockerCollectionObservation? actual = sources.EffectivePolicy?.Collections.GetValueOrDefault(collection);
                effective = SecurityPolicyEffectiveValue.Available(new SecurityPolicyEnumValue(actual?.EnforcementId ?? "not-configured"));
            }

            var entry = new SecurityPolicyEntrySnapshot(definition, configured, effective);
            outcomes.Add(new SecurityPolicyEntryReadOutcome(entryId, status, entry, rowError));
        }

        foreach ((AppLockerCollectionKind collection, Guid ruleId) in sources.LocalPolicy?.RuleOrder ?? ImmutableArray<(AppLockerCollectionKind, Guid)>.Empty)
        {
            if (!localRules.TryGetValue((collection, ruleId), out AppLockerRulePolicyValue? rule))
            {
                continue;
            }

            string entryId = GetRuleEntryId(collection, ruleId);
            var definition = new SecurityPolicyEntryDefinition(
                entryId,
                SecurityPolicyValueKind.RuleReference,
                new AppLockerRuleValueConstraint(collection, ImmutableArray.Create(AllowedConditionId(collection))));
            bool effectivePresent = effectiveRules.TryGetValue((collection, ruleId), out AppLockerRulePolicyValue? effectiveRule);
            SecurityPolicyEffectiveValue effective = sources.EffectiveError is not null
                ? sources.EffectiveError.AccessDenied ? SecurityPolicyEffectiveValue.Denied : SecurityPolicyEffectiveValue.Unknown
                : SecurityPolicyEffectiveValue.Available(new AppLockerRulePresenceValue(
                    ruleId,
                    effectivePresent,
                    effectiveRule?.Name));
            SecurityPolicyException? rowError = sources.EffectiveError is null
                ? null
                : Translate(sources.EffectiveError, "ReadEffective", entryId);
            outcomes.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                effective.Availability == SecurityPolicyEffectiveValueAvailability.Denied
                    ? SecurityPolicyEntryReadStatus.Denied
                    : effective.Availability == SecurityPolicyEffectiveValueAvailability.Unknown
                        ? SecurityPolicyEntryReadStatus.Unknown
                        : SecurityPolicyEntryReadStatus.Read,
                new SecurityPolicyEntrySnapshot(definition, SecurityPolicyConfiguredValue.Configured(rule), effective),
                rowError));
        }

        foreach ((AppLockerCollectionKind collection, Guid ruleId) in sources.EffectivePolicy?.RuleOrder ?? ImmutableArray<(AppLockerCollectionKind, Guid)>.Empty)
        {
            if (localRules.ContainsKey((collection, ruleId)) ||
                !effectiveRules.TryGetValue((collection, ruleId), out AppLockerRulePolicyValue? rule))
            {
                continue;
            }

            string entryId = GetRuleEntryId(collection, ruleId);
            var definition = new SecurityPolicyEntryDefinition(
                entryId,
                SecurityPolicyValueKind.RuleReference,
                SecurityPolicyUnknownValueConstraint.Instance);
            outcomes.Add(new SecurityPolicyEntryReadOutcome(
                entryId,
                sources.LocalError is null
                    ? SecurityPolicyEntryReadStatus.Unsupported
                    : sources.LocalError.AccessDenied ? SecurityPolicyEntryReadStatus.Denied : SecurityPolicyEntryReadStatus.Failed,
                new SecurityPolicyEntrySnapshot(
                    definition,
                    sources.LocalError is null
                        ? SecurityPolicyConfiguredValue.NotConfigured
                        : sources.LocalError.AccessDenied ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
                    SecurityPolicyEffectiveValue.Available(new AppLockerRulePresenceValue(ruleId, Present: true, Name: rule.Name))),
                sources.LocalError is null
                    ? PolicyError("ReadEffective", entryId, "EffectiveOnlyRule", "This rule is supplied by effective policy and is read-only in the local AppLocker editor.")
                    : Translate(sources.LocalError, "ReadLocal", entryId)));
        }

        foreach (UnsupportedRule unsupported in unsupportedRules)
        {
            outcomes.Add(new SecurityPolicyEntryReadOutcome(
                unsupported.EntryId,
                SecurityPolicyEntryReadStatus.Unsupported,
                Error: PolicyError("ParseRule", unsupported.EntryId, unsupported.Code, "This AppLocker rule contains an unsupported XML shape and remains read-only.")));
        }

        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            revision,
            DateTimeOffset.UtcNow,
            outcomes.ToImmutable());
    }

    private static ParsedPolicy? ParsePolicy(string xml, string operation, out AppLockerPolicyStoreException? error)
    {
        error = null;
        try
        {
            using var text = new StringReader(xml);
            using XmlReader reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 16 * 1024 * 1024,
                MaxCharactersFromEntities = 0,
            });
            XDocument document = XDocument.Load(reader, LoadOptions.None);
            if (document.Root?.Name != XName.Get("AppLockerPolicy") ||
                !string.Equals((string?)document.Root.Attribute("Version"), "1", StringComparison.Ordinal))
            {
                throw new AppLockerPolicyStoreException(operation, "UnsupportedPolicySchema", "The AppLocker policy root or XML schema version is unsupported.");
            }

            var collections = ImmutableDictionary.CreateBuilder<AppLockerCollectionKind, AppLockerCollectionObservation>();
            var rules = ImmutableDictionary.CreateBuilder<(AppLockerCollectionKind, Guid), AppLockerRulePolicyValue>();
            var ruleOrder = ImmutableArray.CreateBuilder<(AppLockerCollectionKind, Guid)>();
            var unsupportedRules = ImmutableArray.CreateBuilder<UnsupportedRule>();
            var duplicateRuleIds = new HashSet<(AppLockerCollectionKind, Guid)>();
            foreach (XElement collectionNode in document.Root.Elements().Where(element => element.Name.LocalName == "RuleCollection"))
            {
                if (collectionNode.Name != XName.Get("RuleCollection"))
                {
                    throw new AppLockerPolicyStoreException(operation, "UnsupportedPolicyNamespace", "A RuleCollection element uses an unsupported XML namespace.");
                }

                if (!TryParseCollection((string?)collectionNode.Attribute("Type"), out AppLockerCollectionKind collection))
                {
                    continue;
                }

                if (collections.ContainsKey(collection))
                {
                    throw new AppLockerPolicyStoreException(operation, "DuplicateCollection", $"The XML contains duplicate '{collection}' collections.");
                }

                string? nativeMode = (string?)collectionNode.Attribute("EnforcementMode");
                if (!TryParseEnforcement(nativeMode, out string enforcementId))
                {
                    throw new AppLockerPolicyStoreException(operation, "UnsupportedEnforcementMode", $"The '{collection}' collection has an unknown enforcement mode.");
                }

                collections.Add(collection, new AppLockerCollectionObservation(enforcementId));
                foreach (XElement ruleNode in collectionNode.Elements())
                {
                    if (!TryParseRule(ruleNode, collection, out AppLockerRulePolicyValue? rule, out string? failure))
                    {
                        string stableId = TryGetRuleId(ruleNode, out Guid unsupportedId)
                            ? GetRuleEntryId(collection, unsupportedId)
                            : UnsupportedEntryId(collection, ruleNode);
                        unsupportedRules.Add(new UnsupportedRule(stableId, failure ?? "UnsupportedRuleXml"));
                        continue;
                    }

                    if (duplicateRuleIds.Contains((collection, rule!.RuleId)))
                    {
                        continue;
                    }

                    if (rules.ContainsKey((collection, rule.RuleId)))
                    {
                        string duplicateEntryId = GetRuleEntryId(collection, rule.RuleId);
                        if (!unsupportedRules.Any(item => string.Equals(item.EntryId, duplicateEntryId, StringComparison.Ordinal)))
                        {
                            unsupportedRules.Add(new UnsupportedRule(duplicateEntryId, "DuplicateRuleId"));
                        }

                        rules.Remove((collection, rule.RuleId));
                        for (int index = ruleOrder.Count - 1; index >= 0; index--)
                        {
                            if (ruleOrder[index] == (collection, rule.RuleId))
                            {
                                ruleOrder.RemoveAt(index);
                            }
                        }
                        duplicateRuleIds.Add((collection, rule.RuleId));
                        continue;
                    }

                    rules.Add((collection, rule!.RuleId), rule);
                    ruleOrder.Add((collection, rule.RuleId));
                }
            }

            return new ParsedPolicy(collections.ToImmutable(), rules.ToImmutable(), ruleOrder.ToImmutable(), unsupportedRules.ToImmutable());
        }
        catch (AppLockerPolicyStoreException caught)
        {
            error = caught;
            return null;
        }
        catch (Exception caught) when (caught is XmlException or InvalidOperationException or ArgumentException)
        {
            error = new AppLockerPolicyStoreException(operation, "MalformedPolicyXml", "The AppLocker policy XML is malformed or could not be parsed safely.", innerException: caught);
            return null;
        }
    }

    private static bool TryParseRule(
        XElement node,
        AppLockerCollectionKind collection,
        out AppLockerRulePolicyValue? rule,
        out string? failure)
    {
        rule = null;
        failure = null;
        string[] allowedRuleAttributes = ["Id", "Name", "Description", "UserOrGroupSid", "Action"];
        if (node.Name.Namespace != XNamespace.None || !AttributesAreKnown(node, allowedRuleAttributes) ||
            node.Elements().Any(element => element.Name.Namespace != XNamespace.None || element.Name.LocalName is not ("Conditions" or "Exceptions")) ||
            node.Elements().Count(element => element.Name.LocalName == "Conditions") != 1 ||
            node.Elements().Count(element => element.Name.LocalName == "Exceptions") > 1)
        {
            failure = "UnsupportedRuleExtensions";
            return false;
        }

        if (!TryGetRuleId(node, out Guid ruleId))
        {
            failure = "InvalidRuleId";
            return false;
        }

        string name = (string?)node.Attribute("Name") ?? string.Empty;
        string description = (string?)node.Attribute("Description") ?? string.Empty;
        string sid = (string?)node.Attribute("UserOrGroupSid") ?? string.Empty;
        string? actionText = (string?)node.Attribute("Action");
        if (name.Length is 0 or > 256 || description.Length > 2048 || !IsValidXmlText(name) || !IsValidXmlText(description) ||
            !TryAction(actionText, out AppLockerRuleAction action) || !IsSid(sid))
        {
            failure = "InvalidRuleAttributes";
            return false;
        }

        XElement conditionsElement = node.Elements().Single(element => element.Name.LocalName == "Conditions");
        if (conditionsElement.Elements().Count() != 1 ||
            !TryParseCondition(conditionsElement.Elements().Single(), collection, out AppLockerRuleCondition? condition))
        {
            failure = "UnsupportedCondition";
            return false;
        }

        XElement? exceptionsElement = node.Elements().FirstOrDefault(element => element.Name.LocalName == "Exceptions");
        var exceptions = ImmutableArray.CreateBuilder<AppLockerRuleCondition>();
        if (exceptionsElement is not null && exceptionsElement.Elements().Count() > 128)
        {
            failure = "TooManyExceptions";
            return false;
        }

        if (exceptionsElement is not null)
        {
            foreach (XElement exception in exceptionsElement.Elements())
            {
                if (!TryParseCondition(exception, collection, out AppLockerRuleCondition? exceptionCondition))
                {
                    failure = "UnsupportedException";
                    return false;
                }

                exceptions.Add(exceptionCondition!);
            }
        }

        string expectedRuleElement = condition switch
        {
            AppLockerPathCondition => "FilePathRule",
            AppLockerPublisherCondition => "FilePublisherRule",
            AppLockerHashCondition => "FileHashRule",
            _ => string.Empty,
        };
        if (!string.Equals(node.Name.LocalName, expectedRuleElement, StringComparison.Ordinal) ||
            (collection == AppLockerCollectionKind.PackagedApp && condition is not AppLockerPublisherCondition) ||
            (collection != AppLockerCollectionKind.PackagedApp && collection != AppLockerCollectionKind.Dll &&
                condition is not (AppLockerPathCondition or AppLockerPublisherCondition or AppLockerHashCondition)))
        {
            failure = "CollectionConditionMismatch";
            return false;
        }

        rule = new AppLockerRulePolicyValue(
            ruleId,
            collection,
            name,
            description,
            sid,
            action,
            [condition!],
            exceptions.ToImmutable());
        return true;
    }

    private static bool TryParseCondition(XElement node, AppLockerCollectionKind collection, out AppLockerRuleCondition? condition)
    {
        condition = null;
        if (node.Name.Namespace != XNamespace.None)
        {
            return false;
        }

        switch (node.Name.LocalName)
        {
            case "FilePathCondition":
                if (collection == AppLockerCollectionKind.PackagedApp || !AttributesAreKnown(node, ["Path"]) || node.Elements().Any())
                {
                    return false;
                }

                string path = (string?)node.Attribute("Path") ?? string.Empty;
                if (path.Length is 0 or > 4096 || !IsValidXmlText(path))
                {
                    return false;
                }

                condition = new AppLockerPathCondition(path);
                return true;
            case "FilePublisherCondition":
                if (!AttributesAreKnown(node, ["PublisherName", "ProductName", "BinaryName"]))
                {
                    return false;
                }

                string publisher = (string?)node.Attribute("PublisherName") ?? string.Empty;
                string product = (string?)node.Attribute("ProductName") ?? string.Empty;
                string binary = (string?)node.Attribute("BinaryName") ?? string.Empty;
                XElement[] ranges = node.Elements().Where(element => element.Name.LocalName == "BinaryVersionRange").ToArray();
                if (publisher.Length is 0 or > 1024 || product.Length is 0 or > 1024 || binary.Length is 0 or > 1024 ||
                    !IsValidXmlText(publisher) || !IsValidXmlText(product) || !IsValidXmlText(binary) ||
                    node.Elements().Any(element => element.Name.LocalName != "BinaryVersionRange") || ranges.Length > 1)
                {
                    return false;
                }

                string? low = null;
                string? high = null;
                if (ranges.Length == 1)
                {
                    XElement range = ranges[0];
                    if (range.Name.Namespace != XNamespace.None || !AttributesAreKnown(range, ["LowSection", "HighSection"]) || range.Elements().Any())
                    {
                        return false;
                    }

                    low = (string?)range.Attribute("LowSection");
                    high = (string?)range.Attribute("HighSection");
                    if (low is null || high is null || low.Length > 64 || high.Length > 64 ||
                        !IsValidXmlText(low) || !IsValidXmlText(high))
                    {
                        return false;
                    }
                }

                condition = new AppLockerPublisherCondition(publisher, product, binary, low, high);
                return true;
            case "FileHashCondition":
                if (collection == AppLockerCollectionKind.PackagedApp || node.HasAttributes || node.Elements().Count() != 1 ||
                    node.Elements().Single().Name.LocalName != "FileHash")
                {
                    return false;
                }

                XElement hash = node.Elements().Single();
                if (hash.Name.Namespace != XNamespace.None || !AttributesAreKnown(hash, ["Type", "Data", "SourceFileName", "SourceFileLength"]) || hash.Elements().Any() ||
                    !long.TryParse((string?)hash.Attribute("SourceFileLength"), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out long length) || length < 0)
                {
                    return false;
                }

                string algorithm = (string?)hash.Attribute("Type") ?? string.Empty;
                string data = (string?)hash.Attribute("Data") ?? string.Empty;
                string sourceFile = (string?)hash.Attribute("SourceFileName") ?? string.Empty;
                int expectedHashLength = algorithm == "SHA1" ? 42 : algorithm == "SHA256" ? 66 : 0;
                if (expectedHashLength == 0 || data.Length != expectedHashLength || !HashData.IsMatch(data) ||
                    sourceFile.Length is 0 or > 1024 || !IsValidXmlText(sourceFile))
                {
                    return false;
                }

                condition = new AppLockerHashCondition(algorithm, data, sourceFile, length);
                return true;
            default:
                return false;
        }
    }

    private static XElement SerializeRule(AppLockerRulePolicyValue rule)
    {
        AppLockerRuleCondition condition = rule.Conditions.Single();
        string nodeName = condition switch
        {
            AppLockerPathCondition => "FilePathRule",
            AppLockerPublisherCondition => "FilePublisherRule",
            AppLockerHashCondition => "FileHashRule",
            _ => throw new InvalidOperationException("Unsupported AppLocker condition.")
        };
        var node = new XElement(nodeName,
            new XAttribute("Id", rule.RuleId.ToString("D")),
            new XAttribute("Name", rule.Name),
            new XAttribute("Description", rule.Description),
            new XAttribute("UserOrGroupSid", rule.UserOrGroupSid),
            new XAttribute("Action", rule.Action.ToString()));
        node.Add(new XElement("Conditions", SerializeCondition(condition)));
        if (!rule.Exceptions.IsDefaultOrEmpty)
        {
            node.Add(new XElement("Exceptions", rule.Exceptions.Select(SerializeCondition)));
        }

        return node;
    }

    private static XElement SerializeCondition(AppLockerRuleCondition condition) => condition switch
    {
        AppLockerPathCondition path => new XElement("FilePathCondition", new XAttribute("Path", path.Path)),
        AppLockerPublisherCondition publisher => new XElement("FilePublisherCondition",
            new XAttribute("PublisherName", publisher.PublisherName),
            new XAttribute("ProductName", publisher.ProductName),
            new XAttribute("BinaryName", publisher.BinaryName),
            publisher.LowVersion is not null && publisher.HighVersion is not null
                ? new XElement("BinaryVersionRange",
                    new XAttribute("LowSection", publisher.LowVersion),
                    new XAttribute("HighSection", publisher.HighVersion))
                : null),
        AppLockerHashCondition hash => new XElement("FileHashCondition",
            new XElement("FileHash",
                new XAttribute("Type", hash.Algorithm),
                new XAttribute("Data", hash.Data),
                new XAttribute("SourceFileName", hash.SourceFileName),
                new XAttribute("SourceFileLength", hash.SourceFileLength.ToString(System.Globalization.CultureInfo.InvariantCulture)))),
        _ => throw new InvalidOperationException("Unsupported AppLocker condition.")
    };

    private static ImmutableArray<SecurityPolicyValidationError> ValidateChangeSet(SecurityPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        if (changes.Family != SecurityPolicyFamily.AppLocker)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId));
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidTarget));
        }

        if (string.IsNullOrWhiteSpace(changes.ExpectedRevision))
        {
            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidRevision));
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (!TryGetEntry(change.EntryId, out AppLockerCollectionKind collection, out string? ruleIdText))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (!ids.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
            }

            if (ruleIdText is null && change is SecurityPolicySetValueChange { Value: not SecurityPolicyEnumValue })
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
            }
            else if (ruleIdText is not null && change is SecurityPolicySetValueChange { Value: not AppLockerRulePolicyValue })
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
            }
            else if (ruleIdText is null && change is SecurityPolicySetValueChange { Value: SecurityPolicyEnumValue mode } &&
                mode.ValueId is not ("not-configured" or "enforced" or "audit-only"))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
            }
            else if (ruleIdText is not null && change is SecurityPolicySetValueChange { Value: AppLockerRulePolicyValue rule } &&
                (!Guid.TryParse(ruleIdText, out Guid expectedRuleId) || rule.RuleId != expectedRuleId || rule.Collection != collection))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
            }
        }

        return errors.ToImmutable();
    }

    private static SecurityPolicyValidationError? ValidateRule(AppLockerRulePolicyValue rule)
    {
        if (rule.RuleId == Guid.Empty || !Enum.IsDefined(rule.Collection) || !Enum.IsDefined(rule.Action) ||
            rule.Name.Length is 0 or > 256 || rule.Description.Length > 2048 ||
            !IsValidXmlText(rule.Name) || !IsValidXmlText(rule.Description) ||
            !IsSid(rule.UserOrGroupSid) || rule.Conditions.Length != 1 || rule.Exceptions.Length > 128)
        {
            return new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation,
                rule.RuleId == Guid.Empty ? null : GetRuleEntryId(rule.Collection, rule.RuleId));
        }

        AppLockerRuleCondition condition = rule.Conditions[0];
        if (rule.Collection == AppLockerCollectionKind.PackagedApp && condition is not AppLockerPublisherCondition ||
            rule.Collection != AppLockerCollectionKind.PackagedApp && condition is not (AppLockerPathCondition or AppLockerPublisherCondition or AppLockerHashCondition))
        {
            return new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, GetRuleEntryId(rule.Collection, rule.RuleId));
        }

        if (!IsValidCondition(condition, rule.Collection) || rule.Exceptions.Any(exception => !IsValidCondition(exception, rule.Collection)))
        {
            return new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, GetRuleEntryId(rule.Collection, rule.RuleId));
        }

        return null;
    }

    private static bool IsValidCondition(AppLockerRuleCondition condition, AppLockerCollectionKind collection) => condition switch
    {
        AppLockerPathCondition path => collection != AppLockerCollectionKind.PackagedApp &&
            path.Path.Length is > 0 and <= 4096 && IsValidXmlText(path.Path),
        AppLockerPublisherCondition publisher => publisher.PublisherName.Length is > 0 and <= 1024 &&
            publisher.ProductName.Length is > 0 and <= 1024 && publisher.BinaryName.Length is > 0 and <= 1024 &&
            IsValidXmlText(publisher.PublisherName) && IsValidXmlText(publisher.ProductName) && IsValidXmlText(publisher.BinaryName) &&
            ((publisher.LowVersion is null && publisher.HighVersion is null) ||
             (publisher.LowVersion is { Length: <= 64 } low && publisher.HighVersion is { Length: <= 64 } high &&
              IsValidXmlText(low) && IsValidXmlText(high) && IsVersionBound(low) && IsVersionBound(high))),
        AppLockerHashCondition hash => collection != AppLockerCollectionKind.PackagedApp &&
            hash.Algorithm is "SHA1" or "SHA256" && HashData.IsMatch(hash.Data) &&
            hash.Data.Length == (hash.Algorithm == "SHA1" ? 42 : 66) &&
            hash.SourceFileName.Length is > 0 and <= 1024 && IsValidXmlText(hash.SourceFileName) && hash.SourceFileLength >= 0,
        _ => false,
    };

    private static bool IsValidXmlText(string value)
    {
        try
        {
            XmlConvert.VerifyXmlChars(value);
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static bool IsVersionBound(string value) => value == "*" || Version.TryParse(value, out _);

    private static void AddSourceOutcome(
        ImmutableArray<SecurityPolicyEntryReadOutcome>.Builder outcomes,
        string entryId,
        string display,
        AppLockerPolicyStoreException? error)
    {
        if (error is null)
        {
            return;
        }

        SecurityPolicyEntryReadStatus status = error.AccessDenied
            ? SecurityPolicyEntryReadStatus.Denied
            : SecurityPolicyEntryReadStatus.Failed;
        var definition = new SecurityPolicyEntryDefinition(entryId, SecurityPolicyValueKind.String, SecurityPolicyUnknownValueConstraint.Instance);
        var entry = new SecurityPolicyEntrySnapshot(
            definition,
            error.AccessDenied ? SecurityPolicyConfiguredValue.Denied : SecurityPolicyConfiguredValue.Unknown,
            SecurityPolicyEffectiveValue.Unknown);
        outcomes.Add(new SecurityPolicyEntryReadOutcome(entryId, status, entry, Translate(error, "Read", entryId)));
    }

    private static bool TryParseCollection(string? nativeType, out AppLockerCollectionKind collection)
    {
        collection = nativeType switch
        {
            "Exe" => AppLockerCollectionKind.Executable,
            "Msi" => AppLockerCollectionKind.WindowsInstaller,
            "Script" => AppLockerCollectionKind.Script,
            "Appx" => AppLockerCollectionKind.PackagedApp,
            "Dll" => AppLockerCollectionKind.Dll,
            _ => default,
        };
        return nativeType is "Exe" or "Msi" or "Script" or "Appx" or "Dll";
    }

    private static bool TryParseEnforcement(string? nativeMode, out string valueId)
    {
        valueId = nativeMode switch
        {
            "NotConfigured" => "not-configured",
            "Enabled" => "enforced",
            "AuditOnly" => "audit-only",
            _ => string.Empty,
        };
        return valueId.Length > 0;
    }

    private static bool TryAction(string? nativeAction, out AppLockerRuleAction action)
    {
        action = nativeAction switch
        {
            "Allow" => AppLockerRuleAction.Allow,
            "Deny" => AppLockerRuleAction.Deny,
            _ => default,
        };
        return nativeAction is "Allow" or "Deny";
    }

    private static bool TryGetRuleId(XElement node, out Guid id) =>
        Guid.TryParse((string?)node.Attribute("Id"), out id) && id != Guid.Empty;

    private static bool AttributesAreKnown(XElement element, IReadOnlyCollection<string> allowed) =>
        !element.Attributes().Any(attribute => !attribute.IsNamespaceDeclaration &&
            (attribute.Name.Namespace != XNamespace.None || !allowed.Contains(attribute.Name.LocalName, StringComparer.Ordinal)));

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
        catch (SecurityException)
        {
            return false;
        }
    }

    private static string UnsupportedEntryId(AppLockerCollectionKind collection, XElement node)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(node.ToString(SaveOptions.DisableFormatting));
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..16];
        return $"applocker.unsupported.{GetCollectionToken(collection)}.{hash}";
    }

    private static string GetCollectionToken(AppLockerCollectionKind collection) => collection switch
    {
        AppLockerCollectionKind.Executable => "exe",
        AppLockerCollectionKind.WindowsInstaller => "msi",
        AppLockerCollectionKind.Script => "script",
        AppLockerCollectionKind.PackagedApp => "appx",
        AppLockerCollectionKind.Dll => "dll",
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, "Unknown AppLocker collection."),
    };

    private static string AllowedConditionId(AppLockerCollectionKind collection) => collection switch
    {
        AppLockerCollectionKind.PackagedApp => "publisher",
        _ => "path-or-publisher-or-hash",
    };

    private const string RevisionSeparator = ".";

    // The revision is "<local hash>.<effective hash>", both uppercase hex, so '.' cannot appear inside a part.
    // It changes when either source changes, but only the local part decides whether a local edit is stale.
    private static string ComputeCombinedRevision(PolicySources sources)
    {
        string local = sources.Local?.Revision ?? "local:" + sources.LocalError?.Code;
        string effective = sources.EffectiveXml is null ? "effective:" + sources.EffectiveError?.Code : sources.EffectiveXml;
        return HashText(local) + RevisionSeparator + HashText(effective);
    }

    private static string? LocalRevisionPart(string revision)
    {
        int separator = revision.IndexOf(RevisionSeparator, StringComparison.Ordinal);
        return separator <= 0 ? null : revision[..separator];
    }

    private static string HashText(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool TryGetEntry(string entryId, out AppLockerCollectionKind collection, out string? ruleId)
    {
        collection = default;
        ruleId = null;
        if (string.IsNullOrWhiteSpace(entryId))
        {
            return false;
        }

        const string prefix = "applocker.collection.";
        const string enforcementSuffix = ".enforcement";
        if (entryId.StartsWith(prefix, StringComparison.Ordinal) && entryId.EndsWith(enforcementSuffix, StringComparison.Ordinal))
        {
            string token = entryId[prefix.Length..^enforcementSuffix.Length];
            return CollectionByToken.TryGetValue(token, out collection);
        }

        const string rulePrefix = "applocker.rule.";
        if (!entryId.StartsWith(rulePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string rest = entryId[rulePrefix.Length..];
        int separator = rest.IndexOf('.');
        if (separator <= 0 || !CollectionByToken.TryGetValue(rest[..separator], out collection))
        {
            return false;
        }

        string candidate = rest[(separator + 1)..];
        if (!Guid.TryParse(candidate, out Guid parsed) || parsed == Guid.Empty || !string.Equals(candidate, parsed.ToString("D"), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ruleId = parsed.ToString("D").ToLowerInvariant();
        return true;
    }

    private static bool TryGetUnsupportedCollection(string entryId, out AppLockerCollectionKind collection)
    {
        collection = default;
        const string prefix = "applocker.unsupported.";
        if (string.IsNullOrWhiteSpace(entryId) || !entryId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        string rest = entryId[prefix.Length..];
        int separator = rest.IndexOf('.');
        if (separator <= 0 || !CollectionByToken.TryGetValue(rest[..separator], out collection))
        {
            return false;
        }

        string digest = rest[(separator + 1)..];
        if (digest.Length != 16 || digest.Any(character => !Uri.IsHexDigit(character)) ||
            !string.Equals(digest, digest.ToLowerInvariant(), StringComparison.Ordinal))
        {
            collection = default;
            return false;
        }

        return true;
    }

    private static AppLockerEnforcementMode ToStoreMode(string mode) => mode switch
    {
        "not-configured" => AppLockerEnforcementMode.NotConfigured,
        "enforced" => AppLockerEnforcementMode.Enforced,
        "audit-only" => AppLockerEnforcementMode.AuditOnly,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported AppLocker mode."),
    };

    private void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != Family || request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw PolicyError("Read", null, "InvalidTarget", "AppLocker only supports the local machine target.");
        }
    }

    private SecurityPolicyApplyResult Refused(SecurityPolicyChangeSet changes, SecurityPolicyValidationErrorCode code, string entryId) =>
        new(
            SecurityPolicyFamily.AppLocker,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: SecurityPolicyValidationResult.Invalid(ImmutableArray.Create(new SecurityPolicyValidationError(code, entryId))));

    private SecurityPolicyApplyResult Result(
        SecurityPolicyTarget target,
        SecurityPolicyApplyStatus status,
        bool wrote,
        SecurityPolicyValidationResult? validation = null,
        ImmutableArray<SecurityPolicyApplyOperation> operations = default,
        ImmutableArray<SecurityPolicyFamilySnapshot> refreshed = default,
        SecurityPolicyException? error = null) => new(
            Family,
            target,
            status,
            wrote,
            validation,
            operations.IsDefault ? ImmutableArray<SecurityPolicyApplyOperation>.Empty : operations,
            refreshed.IsDefault ? ImmutableArray<SecurityPolicyFamilySnapshot>.Empty : refreshed,
            error);

    private static SecurityPolicyException Translate(AppLockerPolicyStoreException error, string operation, string? entryId) =>
        PolicyError(operation, entryId, error.NativeErrorCode?.ToString() ?? error.Code, error.Message, error);

    private static SecurityPolicyException PolicyError(string operation, string? entryId, string code, string message, Exception? inner = null) =>
        new(
            SecurityPolicyFamily.AppLocker,
            operation,
            entryId,
            int.TryParse(code, out _) ? new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, code) :
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            message,
            inner);

    private SecurityPolicyApplyResult Refused(SecurityPolicyChangeSet changes, SecurityPolicyValidationErrorCode code) =>
        Result(changes.Target, SecurityPolicyApplyStatus.ValidationRefused, wrote: false,
            validation: SecurityPolicyValidationResult.Invalid(ImmutableArray.Create(new SecurityPolicyValidationError(code))));

    private sealed record AppLockerCollectionObservation(string EnforcementId);

    private sealed record ParsedPolicy(
        ImmutableDictionary<AppLockerCollectionKind, AppLockerCollectionObservation> Collections,
        ImmutableDictionary<(AppLockerCollectionKind, Guid), AppLockerRulePolicyValue> Rules,
        ImmutableArray<(AppLockerCollectionKind, Guid)> RuleOrder,
        ImmutableArray<UnsupportedRule> UnsupportedRules);

    private sealed record UnsupportedRule(string EntryId, string Code);

    private sealed record PolicySources(
        AppLockerPolicySnapshot? Local,
        ParsedPolicy? LocalPolicy,
        AppLockerPolicyStoreException? LocalError,
        string? EffectiveXml,
        ParsedPolicy? EffectivePolicy,
        AppLockerPolicyStoreException? EffectiveError);
}

internal static class AppLockerCollectionMapping
{
    public static Bwc.Gpo.AppLocker.AppLockerCollectionType ToStoreCollection(this AppLockerCollectionKind collection) => collection switch
    {
        AppLockerCollectionKind.Executable => Bwc.Gpo.AppLocker.AppLockerCollectionType.Executable,
        AppLockerCollectionKind.WindowsInstaller => Bwc.Gpo.AppLocker.AppLockerCollectionType.WindowsInstaller,
        AppLockerCollectionKind.Script => Bwc.Gpo.AppLocker.AppLockerCollectionType.Script,
        AppLockerCollectionKind.PackagedApp => Bwc.Gpo.AppLocker.AppLockerCollectionType.PackagedApp,
        AppLockerCollectionKind.Dll => Bwc.Gpo.AppLocker.AppLockerCollectionType.Dll,
        _ => throw new ArgumentOutOfRangeException(nameof(collection), collection, "Unknown AppLocker collection."),
    };
}
