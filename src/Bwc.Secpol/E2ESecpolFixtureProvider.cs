#if BWC_E2E
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bwc.Core;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.Firewall;

namespace Bwc.Secpol;

/// <summary>
/// E2E-only provider backed by one explicit JSON fixture below the current run's data root.
/// This type and its environment hook are not compiled into shipping builds.
/// </summary>
internal sealed class E2ESecpolFixtureProvider : ISecurityPolicyProvider
{
    internal const string FixturePathEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_PATH";
    internal const string FailReadbackAfterWriteEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_FAIL_READBACK_AFTER_WRITE";
    internal const string FailApplyAccessDeniedEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_FAIL_APPLY_ACCESS_DENIED";
    internal const string PartialUncertainResultEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_PARTIAL_UNCERTAIN";
    internal const string OmitChangedEntryAfterWriteEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_OMIT_CHANGED_ENTRY_AFTER_WRITE";

    /// <summary>
    /// The result of a saved firewall change: <c>refresh-failed</c>, <c>verify-mismatch</c>, or <c>write-not-reported</c>.
    /// The last one saves and says that nothing was written, as an engine that lost the answer of Windows.
    /// </summary>
    internal const string FirewallResultEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_FIREWALL_RESULT";

    /// <summary>Waits this many milliseconds before each write, so that a test can act while a write runs.</summary>
    internal const string ApplyDelayEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_APPLY_DELAY_MS";

    /// <summary>Waits this many milliseconds before each read, so that a test can act while a page is read.</summary>
    internal const string ReadDelayEnvironmentVariable = "BWC_E2E_SECPOL_FIXTURE_READ_DELAY_MS";
    private const int MaximumDelay = 20000;
    private const int SchemaVersion = 1;
    private const int MaximumFixtureBytes = 64 * 1024;
    private const int MaximumOperationJournalEntries = 128;

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly string _path;
    private readonly SemaphoreSlim _fileLock;
    private readonly bool _injectReadbackFailure;
    private readonly bool _injectApplyAccessDenied;
    private readonly bool _injectPartialUncertainResult;
    private readonly bool _omitChangedEntryAfterWrite;
    private readonly string? _firewallResult;
    private readonly int _applyDelay;
    private readonly int _readDelay;
    private bool _readbackFailedAfterWrite;

    public SecurityPolicyFamily Family { get; }

    private E2ESecpolFixtureProvider(SecurityPolicyFamily family, string path)
    {
        Family = family;
        _path = path;
        _fileLock = FileLocks.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));
        _injectReadbackFailure = string.Equals(
            Environment.GetEnvironmentVariable(FailReadbackAfterWriteEnvironmentVariable),
            "1",
            StringComparison.Ordinal);
        _injectApplyAccessDenied = string.Equals(
            Environment.GetEnvironmentVariable(FailApplyAccessDeniedEnvironmentVariable),
            "1",
            StringComparison.Ordinal);
        _injectPartialUncertainResult = string.Equals(
            Environment.GetEnvironmentVariable(PartialUncertainResultEnvironmentVariable),
            "1",
            StringComparison.Ordinal);
        _omitChangedEntryAfterWrite = string.Equals(
            Environment.GetEnvironmentVariable(OmitChangedEntryAfterWriteEnvironmentVariable),
            "1",
            StringComparison.Ordinal);
        _firewallResult = family == SecurityPolicyFamily.Firewall
            ? Environment.GetEnvironmentVariable(FirewallResultEnvironmentVariable)
            : null;
        _applyDelay = Delay(ApplyDelayEnvironmentVariable);
        _readDelay = Delay(ReadDelayEnvironmentVariable);
    }

    private static int Delay(string environmentVariable) =>
        int.TryParse(Environment.GetEnvironmentVariable(environmentVariable), NumberStyles.None, CultureInfo.InvariantCulture, out int delay)
            ? Math.Min(delay, MaximumDelay)
            : 0;

    public static ISecurityPolicyProvider? CreateIfRequested(SecurityPolicyFamily family)
    {
        string? configuredPath = Environment.GetEnvironmentVariable(FixturePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return null;
        }

        return new E2ESecpolFixtureProvider(family, ValidateFixturePath(family, configuredPath));
    }

    public async Task<SecurityPolicyFamilySnapshot> ReadAsync(
        SecurityPolicyReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        if (_readDelay > 0)
        {
            await Task.Delay(_readDelay, cancellationToken).ConfigureAwait(false);
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_readbackFailedAfterWrite)
            {
                throw FixtureError("Read", "FixtureReadbackFailed");
            }

            FixtureDocument document = ReadDocument();
            return ToSnapshot(document, DateTimeOffset.UtcNow);
        }
        finally
        {
            _fileLock.Release();
        }
    }

    public async Task<SecurityPolicyApplyResult> ApplyAsync(
        SecurityPolicyChangeSet changes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (cancellationToken.IsCancellationRequested)
        {
            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }

        if (changes.Family != Family)
        {
            return Refused(changes, SecurityPolicyValidationErrorCode.InvalidEntryId);
        }

        if (changes.Target != SecurityPolicyTarget.LocalMachine)
        {
            return Refused(changes, SecurityPolicyValidationErrorCode.InvalidTarget);
        }

        if (changes.Changes.IsDefaultOrEmpty)
        {
            return Result(changes, SecurityPolicyApplyStatus.NoOp, wrote: false);
        }

        if (_injectApplyAccessDenied)
        {
            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.AccessDenied,
                Wrote: false,
                Error: FixtureError("Apply", "AccessDenied"));
        }

        if (_applyDelay > 0)
        {
            await Task.Delay(_applyDelay, cancellationToken).ConfigureAwait(false);
        }

        await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        bool mutationCommitted = false;
        ImmutableArray<SecurityPolicyApplyOperation> operations = ImmutableArray<SecurityPolicyApplyOperation>.Empty;
        try
        {
            FixtureDocument document = ReadDocument();
            string currentRevision = document.Revision.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(changes.ExpectedRevision, currentRevision, StringComparison.Ordinal) ||
                changes.StartedFromOtherValue(ToSnapshot(document, DateTimeOffset.UtcNow)))
            {
                return new SecurityPolicyApplyResult(
                    Family,
                    changes.Target,
                    SecurityPolicyApplyStatus.StaleRevision,
                    Wrote: false,
                    RefreshedSnapshots: Family is SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity
                        ? [ToSnapshot(document, DateTimeOffset.UtcNow)]
                        : [],
                    Error: FixtureError("Apply", "StaleRevision"));
            }

            SecurityPolicyValidationResult validation = ValidateChanges(document, changes);
            if (!validation.IsValid)
            {
                return new SecurityPolicyApplyResult(
                    Family,
                    changes.Target,
                    SecurityPolicyApplyStatus.ValidationRefused,
                    Wrote: false,
                    Validation: validation,
                    Error: FixtureError("Validate", validation.Errors[0].Code.ToString()));
            }

            foreach (SecurityPolicyEntryChange change in changes.Changes)
            {
                if (change is FirewallRuleCreateChange createRule)
                {
                    AddFirewallRule(document, E2ESecpolFirewallForms.AsReturned(createRule.Draft));
                    continue;
                }

                if (change is SecurityPolicyRemoveValueChange &&
                    Family == SecurityPolicyFamily.Firewall &&
                    change.EntryId.StartsWith("firewall.rule.", StringComparison.Ordinal) &&
                    change.EntryId.EndsWith(".identity", StringComparison.Ordinal))
                {
                    DeleteFirewallRule(document, change.EntryId);
                    continue;
                }

                FixtureEntry entry = document.Entries.First(item =>
                    string.Equals(item.Id, change.EntryId, StringComparison.Ordinal));
                if (change is SecurityPolicySetValueChange setValue)
                {
                    bool isConnectionSecurityDescription = Family == SecurityPolicyFamily.ConnectionSecurity &&
                        entry.Kind == SecurityPolicyValueKind.String &&
                        change.EntryId.StartsWith("connection-security.rule.", StringComparison.Ordinal) &&
                        change.EntryId.EndsWith(".description", StringComparison.Ordinal);
                    if (isConnectionSecurityDescription && setValue.Value is SecurityPolicyStringValue description)
                    {
                        entry.Configured = entry.Configured with { Text = description.Value };
                    }
                    else
                    {
                        SecurityPolicyValue stored = Family == SecurityPolicyFamily.Firewall
                            ? E2ESecpolFirewallForms.AsReturned(RuleField(change.EntryId), setValue.Value)
                            : setValue.Value;
                        FixtureValue updated = FixtureValue.FromValue(stored, entry.Kind);
                        entry.Configured = updated with { Status = SecurityPolicyConfiguredValueStatus.Configured };
                        if (Family is not (SecurityPolicyFamily.Firewall or SecurityPolicyFamily.ConnectionSecurity or
                            SecurityPolicyFamily.BasicAudit or SecurityPolicyFamily.AdvancedAudit or
                            SecurityPolicyFamily.GlobalObjectAccessAudit or SecurityPolicyFamily.UserRights))
                        {
                            entry.Effective = updated with { Availability = SecurityPolicyEffectiveValueAvailability.Available };
                        }
                    }
                }
                else if (change is SecurityPolicyRemoveValueChange)
                {
                    entry.Configured = new FixtureValue
                    {
                        Kind = entry.Kind,
                        Status = SecurityPolicyConfiguredValueStatus.NotConfigured,
                    };
                }
            }

            string[] entryIds = changes.Changes
                .Select(change => change.EntryId)
                .ToArray();
            if (document.Operations.Count >= MaximumOperationJournalEntries)
            {
                document.Operations.RemoveRange(
                    0,
                    document.Operations.Count - MaximumOperationJournalEntries + 1);
            }

            document.Operations.Add(new FixtureOperationJournalEntry
            {
                OperationId = Guid.NewGuid().ToString("N"),
                ObservedAt = DateTimeOffset.UtcNow,
                Status = "Completed",
                EntryIds = entryIds.ToList(),
            });
            operations = ImmutableArray.Create(new SecurityPolicyApplyOperation(
                "ApplyE2EPolicyFixture",
                entryIds.ToImmutableArray(),
                SecurityPolicyOperationStatus.Completed));
            document.Revision = checked(document.Revision + 1);
            WriteDocument(document);
            mutationCommitted = true;
            if (_injectPartialUncertainResult)
            {
                SecurityPolicyException uncertain = FixtureError("Apply", "IndeterminateWrite");
                ImmutableArray<SecurityPolicyApplyOperation> uncertainOperations =
                [
                    new SecurityPolicyApplyOperation(
                        "ApplyE2EPolicyFixture",
                        entryIds.ToImmutableArray(),
                        SecurityPolicyOperationStatus.Failed,
                        uncertain.NativeErrorCode),
                ];
                return new SecurityPolicyApplyResult(
                    Family,
                    changes.Target,
                    SecurityPolicyApplyStatus.PartialFailure,
                    Wrote: false,
                    Validation: SecurityPolicyValidationResult.Valid,
                    Operations: uncertainOperations,
                    Error: uncertain);
            }

            if (_injectReadbackFailure)
            {
                _readbackFailedAfterWrite = true;
                throw FixtureError("Readback", "FixtureReadbackFailed");
            }

            FixtureDocument persisted = ReadDocument();
            SecurityPolicyFamilySnapshot snapshot = ToSnapshot(persisted, DateTimeOffset.UtcNow);
            if (_omitChangedEntryAfterWrite)
            {
                snapshot = snapshot with
                {
                    Entries = snapshot.Entries
                        .Where(item => !entryIds.Contains(item.EntryId, StringComparer.Ordinal))
                        .ToImmutableArray(),
                };
            }

            if (FirewallPartialResult(changes, entryIds, operations, snapshot) is { } partial)
            {
                return partial;
            }

            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.Complete,
                Wrote: true,
                Validation: SecurityPolicyValidationResult.Valid,
                Operations: operations,
                RefreshedSnapshots: ImmutableArray.Create(snapshot));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (mutationCommitted)
            {
                return PartialReadbackFailure(changes, operations, FixtureError("Readback", "FixtureReadbackCancelled"));
            }

            return Result(changes, SecurityPolicyApplyStatus.Cancelled, wrote: false);
        }
        catch (SecurityPolicyException error)
        {
            if (mutationCommitted)
            {
                return PartialReadbackFailure(changes, operations, error);
            }

            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.ValidationRefused,
                Wrote: false,
                Validation: SecurityPolicyValidationResult.Invalid(
                    ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue))),
                Error: error);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (mutationCommitted)
            {
                return PartialReadbackFailure(
                    changes,
                    operations,
                    FixtureError("Readback", "FixtureReadbackFailed", error));
            }

            return new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.ValidationRefused,
                Wrote: false,
                Validation: SecurityPolicyValidationResult.Invalid(
                    ImmutableArray.Create(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue))),
                Error: FixtureError("Apply", "FixtureApplyFailed", error));
        }
        finally
        {
            _fileLock.Release();
        }
    }

    private void ValidateRequest(SecurityPolicyReadRequest request)
    {
        if (request.Family != Family)
        {
            throw FixtureError("ValidateRequest", "FamilyMismatch");
        }

        if (request.Target != SecurityPolicyTarget.LocalMachine)
        {
            throw FixtureError("ValidateRequest", "TargetNotSupported");
        }
    }

    private FixtureDocument ReadDocument()
    {
        try
        {
            var info = new FileInfo(_path);
            if (!info.Exists || info.Length is <= 0 or > MaximumFixtureBytes ||
                (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw FixtureError("Read", "FixtureUnavailable");
            }

            byte[] bytes = File.ReadAllBytes(_path);
            FixtureDocument? document = JsonSerializer.Deserialize<FixtureDocument>(bytes, JsonOptions);
            if (document is null || document.SchemaVersion != SchemaVersion || document.Family != Family ||
                document.Revision < 1 || document.Entries is null || document.Entries.Count == 0 || document.Operations is null ||
                document.Entries.Any(entry => string.IsNullOrWhiteSpace(entry.Id)))
            {
                throw FixtureError("Read", "FixtureInvalid");
            }

            if (document.Entries.GroupBy(entry => entry.Id, StringComparer.Ordinal).Any(group => group.Count() > 1))
            {
                throw FixtureError("Read", "FixtureDuplicateEntry");
            }

            return document;
        }
        catch (SecurityPolicyException)
        {
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw FixtureError("Read", "FixtureUnavailable", error);
        }
    }

    private void WriteDocument(FixtureDocument document)
    {
        string temporary = _path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
            if (bytes.Length is 0 or > MaximumFixtureBytes)
            {
                throw FixtureError("Apply", "FixtureTooLarge");
            }

            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw FixtureError("Apply", "FixtureWriteFailed", error);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>The field name of a rule entry ID, which is its last part.</summary>
    private static string RuleField(string entryId) => entryId[(entryId.LastIndexOf('.') + 1)..];

    /// <summary>The check that the engine makes for a changed field of a rule. An unknown field is refused there too.</summary>
    private static bool IsValidFirewallRuleValue(string entryId, SecurityPolicyValue value)
    {
        try
        {
            return FirewallRuleValidator.CheckField(RuleField(entryId), value) is null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>The partial result that a test asked for, in the shape of the engine, or null for a complete save.</summary>
    private SecurityPolicyApplyResult? FirewallPartialResult(
        SecurityPolicyChangeSet changes,
        string[] entryIds,
        ImmutableArray<SecurityPolicyApplyOperation> operations,
        SecurityPolicyFamilySnapshot snapshot)
    {
        SecurityPolicyException? error = _firewallResult switch
        {
            "refresh-failed" => new SecurityPolicyException(
                Family,
                "RefreshLocalPolicy",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Win32, "1460"),
                "The local firewall policy is saved, but Windows did not refresh its policy (1460)."),
            "verify-mismatch" => FixtureError("VerifyLocalFirewallRuleEdit", "ReadbackMismatch"),
            "write-not-reported" => FixtureError("ApplyLocalFirewallRule", "RpcCallFailed"),
            _ => null,
        };
        return error is null
            ? null
            : new SecurityPolicyApplyResult(
                Family,
                changes.Target,
                SecurityPolicyApplyStatus.PartialFailure,
                Wrote: _firewallResult != "write-not-reported",
                Validation: _firewallResult == "refresh-failed" ? SecurityPolicyValidationResult.Valid : null,
                Operations: operations.Add(new SecurityPolicyApplyOperation(
                    error.Operation, [.. entryIds], SecurityPolicyOperationStatus.Failed, error.NativeErrorCode)),
                RefreshedSnapshots: [snapshot],
                Error: error);
    }

    private static void AddFirewallRule(FixtureDocument document, FirewallRuleDraft draft)
    {
        // Windows gives every rule its own internal name, so two rules may share a display name.
        string nativeId = "key:localhost|MSFT_NetFirewallRule|MSFT_NetFirewallRule|" + Guid.NewGuid().ToString("N");
        string prefix = FirewallPolicyProvider.GetRuleIdentityEntryId(SecurityPolicyFamily.Firewall, nativeId)[..^".identity".Length];
        Add(prefix + ".identity", SecurityPolicyValueKind.RuleReference, "Unknown",
            new SecurityPolicyRuleReferenceValue(nativeId), null);
        Add(prefix + ".display-name", SecurityPolicyValueKind.String, "String",
            new SecurityPolicyStringValue(draft.DisplayName), null, maximumLength: 256);
        Add(prefix + ".description", SecurityPolicyValueKind.String, "String",
            new SecurityPolicyStringValue(draft.Description), null, maximumLength: 32768);
        Add(prefix + ".direction", SecurityPolicyValueKind.Enum, "Enum",
            new SecurityPolicyEnumValue(draft.Direction), null, allowed: ["inbound", "outbound"]);
        Add(prefix + ".action", SecurityPolicyValueKind.Enum, "Enum",
            new SecurityPolicyEnumValue(draft.Action), null, allowed: ["allow", "block", "allow-bypass"]);
        Add(prefix + ".enabled", SecurityPolicyValueKind.Boolean, "Unconstrained",
            new SecurityPolicyBooleanValue(true), null);
        Add(prefix + ".profiles", SecurityPolicyValueKind.StringList, "StringList",
            new SecurityPolicyStringListValue(draft.Profiles), null, minimumCount: 1, maximumCount: 3);
        Add(prefix + ".protocol", SecurityPolicyValueKind.String, "String",
            new SecurityPolicyStringValue(draft.Protocol), null, maximumLength: 64);
        Add(prefix + ".local-ports", SecurityPolicyValueKind.StringList, "StringList",
            new SecurityPolicyStringListValue(draft.LocalPorts), null, maximumCount: 256);
        Add(prefix + ".remote-ports", SecurityPolicyValueKind.StringList, "StringList",
            new SecurityPolicyStringListValue(draft.RemotePorts), null, maximumCount: 256);
        Add(prefix + ".local-addresses", SecurityPolicyValueKind.StringList, "StringList",
            new SecurityPolicyStringListValue(draft.LocalAddresses), null, maximumCount: 256);
        Add(prefix + ".remote-addresses", SecurityPolicyValueKind.StringList, "StringList",
            new SecurityPolicyStringListValue(draft.RemoteAddresses), null, maximumCount: 256);
        Add(prefix + ".program", SecurityPolicyValueKind.String, "String",
            new SecurityPolicyStringValue(draft.Program), null, maximumLength: 32768);
        Add(prefix + ".service", SecurityPolicyValueKind.String, "String",
            new SecurityPolicyStringValue(draft.Service), null, maximumLength: 256);
        FixtureEntry? countEntry = document.Entries.FirstOrDefault(entry => entry.Id == "firewall.rules.enumeration");
        if (countEntry is not null)
        {
            countEntry.Configured = FixtureValue.FromValue(
                new SecurityPolicyIntegerValue(GetFirewallRuleCount(document) + 1),
                SecurityPolicyValueKind.Integer);
        }

        void Add(
            string id,
            SecurityPolicyValueKind kind,
            string constraintKind,
            SecurityPolicyValue value,
            object? unused,
            int? minimumLength = null,
            int? maximumLength = null,
            int? minimumCount = null,
            int? maximumCount = null,
            string[]? allowed = null)
        {
            document.Entries.Add(new FixtureEntry
            {
                Id = id,
                Kind = kind,
                Constraint = new FixtureConstraint
                {
                    Kind = constraintKind,
                    MinimumLength = minimumLength,
                    MaximumLength = maximumLength,
                    MinimumCount = minimumCount,
                    MaximumCount = maximumCount,
                    AllowedValueIds = allowed?.ToList(),
                },
                Configured = FixtureValue.FromValue(value, kind),
                Effective = new FixtureValue { Kind = kind, Availability = SecurityPolicyEffectiveValueAvailability.Unknown },
            });
        }
    }

    private static int GetFirewallRuleCount(FixtureDocument document) =>
        document.Entries.FirstOrDefault(entry => entry.Id == "firewall.rules.enumeration")?.Configured.Integer is { } count
            ? checked((int)count)
            : 0;

    private static void DeleteFirewallRule(FixtureDocument document, string identityEntryId)
    {
        string prefix = identityEntryId[..^".identity".Length];
        int removed = document.Entries.RemoveAll(entry => entry.Id.StartsWith(prefix + ".", StringComparison.Ordinal));
        if (removed == 0)
        {
            throw new InvalidDataException("The firewall rule fixture identity was not present.");
        }

        FixtureEntry? count = document.Entries.FirstOrDefault(entry => entry.Id == "firewall.rules.enumeration");
        if (count?.Configured.Integer is { } current)
        {
            count.Configured = FixtureValue.FromValue(new SecurityPolicyIntegerValue(Math.Max(0, current - 1)), SecurityPolicyValueKind.Integer);
        }
    }

    private SecurityPolicyFamilySnapshot ToSnapshot(FixtureDocument document, DateTimeOffset observedAt)
    {
        ImmutableArray<SecurityPolicyEntryReadOutcome> outcomes = document.Entries
            .Select(entry =>
            {
                SecurityPolicyEntryDefinition definition = new(
                    entry.Id,
                    entry.Kind,
                    entry.Constraint.ToModelConstraint());
                SecurityPolicyEntrySnapshot snapshot = new(
                    definition,
                    entry.Configured.ToConfigured(),
                    entry.Effective.ToEffective());
                return new SecurityPolicyEntryReadOutcome(entry.Id, entry.ReadStatus ?? SecurityPolicyEntryReadStatus.Read, snapshot);
            })
            .ToImmutableArray();

        return new SecurityPolicyFamilySnapshot(
            Family,
            SecurityPolicyTarget.LocalMachine,
            document.Revision.ToString(CultureInfo.InvariantCulture),
            observedAt,
            outcomes);
    }

    private SecurityPolicyValidationResult ValidateChanges(
        FixtureDocument document,
        SecurityPolicyChangeSet changes)
    {
        var errors = ImmutableArray.CreateBuilder<SecurityPolicyValidationError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (SecurityPolicyEntryChange change in changes.Changes)
        {
            if (!seen.Add(change.EntryId))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.DuplicateEntry, change.EntryId));
                continue;
            }

            if (change is FirewallRuleCreateChange createRule)
            {
                if (Family != SecurityPolicyFamily.Firewall || !FirewallRuleValidator.CheckDraft(createRule.Draft).IsEmpty ||
                    document.Entries.Any(entry => string.Equals(entry.Id, createRule.EntryId, StringComparison.Ordinal)))
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
                }

                continue;
            }

            FixtureEntry? entry = document.Entries.FirstOrDefault(item =>
                string.Equals(item.Id, change.EntryId, StringComparison.Ordinal));
            if (entry is null)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.InvalidEntryId, change.EntryId));
                continue;
            }

            if (change is SecurityPolicyRemoveValueChange)
            {
                if (Family == SecurityPolicyFamily.Firewall &&
                    change.EntryId.StartsWith("firewall.rule.", StringComparison.Ordinal) &&
                    change.EntryId.EndsWith(".identity", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!CanRemoveOverride(Family, change.EntryId) ||
                    entry.Configured.Status != SecurityPolicyConfiguredValueStatus.Configured)
                {
                    errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                }

                continue;
            }

            if (change is not SecurityPolicySetValueChange setValue)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                continue;
            }

            if ((Family == SecurityPolicyFamily.ConnectionSecurity &&
                    !IsSupportedConnectionSecurityDescriptionChange(document, change.EntryId, setValue.Value)) ||
                (Family == SecurityPolicyFamily.Firewall &&
                    !IsSupportedFirewallProfileEntry(change.EntryId) &&
                    !IsSupportedFirewallRuleField(change.EntryId)))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.UnsupportedValue, change.EntryId));
                continue;
            }

            if (!IsCompatibleValue(entry, setValue.Value))
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ValueTypeMismatch, change.EntryId));
                continue;
            }

            bool allowed = Family == SecurityPolicyFamily.Firewall && !IsSupportedFirewallProfileEntry(change.EntryId)
                ? IsValidFirewallRuleValue(change.EntryId, setValue.Value)
                : WithinConstraint(entry, setValue.Value);
            if (!allowed)
            {
                errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
            }

            if (setValue.Value is SecurityPolicyPrincipalListValue principals)
            {
                var seenSids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (SecurityPolicyPrincipal principal in principals.Principals)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(principal.Sid) || !string.IsNullOrEmpty(principal.UnresolvedName) ||
                            !seenSids.Add(new SecurityIdentifier(principal.Sid).Value))
                        {
                            errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
                            break;
                        }
                    }
                    catch (ArgumentException)
                    {
                        errors.Add(new SecurityPolicyValidationError(SecurityPolicyValidationErrorCode.ConstraintViolation, change.EntryId));
                        break;
                    }
                }
            }
        }

        return errors.Count == 0
            ? SecurityPolicyValidationResult.Valid
            : SecurityPolicyValidationResult.Invalid(errors.ToImmutable());
    }

    private static bool IsSupportedConnectionSecurityDescriptionChange(
        FixtureDocument document,
        string entryId,
        SecurityPolicyValue value)
    {
        const string prefix = "connection-security.rule.";
        const string suffix = ".description";
        if (value is not SecurityPolicyStringValue ||
            !entryId.StartsWith(prefix, StringComparison.Ordinal) ||
            !entryId.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        string rulePrefix = entryId[..^suffix.Length];
        FixtureEntry[] descriptions = document.Entries
            .Where(entry => string.Equals(entry.Id, entryId, StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        FixtureEntry[] identities = document.Entries
            .Where(entry => string.Equals(entry.Id, rulePrefix + ".identity", StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        if (descriptions.Length != 1 || identities.Length != 1 ||
            descriptions[0].Kind != SecurityPolicyValueKind.String ||
            descriptions[0].Configured is not { Status: SecurityPolicyConfiguredValueStatus.Configured, Text: not null } ||
            identities[0].Kind != SecurityPolicyValueKind.RuleReference ||
            identities[0].Configured is not
                { Status: SecurityPolicyConfiguredValueStatus.Configured, RuleId: { Length: > 0 } nativeId } ||
            !nativeId.StartsWith("key:", StringComparison.Ordinal))
        {
            return false;
        }

        return document.Entries.Count(entry =>
            entry.Kind == SecurityPolicyValueKind.RuleReference &&
            entry.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
            string.Equals(entry.Configured.RuleId, nativeId, StringComparison.Ordinal)) == 1;
    }

    private static bool IsSupportedFirewallProfileEntry(string entryId) =>
        new[] { "domain", "private", "public" }.Any(profile =>
            new[] { "enabled", "default-inbound-action", "default-outbound-action" }.Any(field =>
                string.Equals(FirewallPolicyProvider.GetProfileEntryId(profile, field), entryId, StringComparison.Ordinal)));

    private static bool IsSupportedFirewallRuleField(string entryId) =>
        entryId.StartsWith("firewall.rule.b64-", StringComparison.Ordinal) &&
        !entryId.EndsWith(".identity", StringComparison.Ordinal);

    private static bool CanRemoveOverride(SecurityPolicyFamily family, string entryId) => family switch
    {
        SecurityPolicyFamily.Firewall => IsSupportedFirewallProfileEntry(entryId),
        SecurityPolicyFamily.AccountPassword => entryId.StartsWith("password.", StringComparison.Ordinal),
        SecurityPolicyFamily.AccountLockout => entryId.StartsWith("lockout.", StringComparison.Ordinal),
        SecurityPolicyFamily.BasicAudit => entryId.StartsWith("basic-audit.", StringComparison.Ordinal) &&
            !entryId.StartsWith("basic-audit.status.", StringComparison.Ordinal),
        SecurityPolicyFamily.AdvancedAudit => entryId.StartsWith("advanced-audit.", StringComparison.Ordinal),
        SecurityPolicyFamily.GlobalObjectAccessAudit => entryId is
            "global-object-access-audit.file" or "global-object-access-audit.registry",
        SecurityPolicyFamily.UserRights => entryId.StartsWith("user-rights:", StringComparison.Ordinal),
        _ => false,
    };

    private static bool IsCompatibleValue(FixtureEntry entry, SecurityPolicyValue value) => value switch
    {
        SecurityPolicyBooleanValue => entry.Kind == SecurityPolicyValueKind.Boolean,
        SecurityPolicyIntegerValue => entry.Kind == SecurityPolicyValueKind.Integer,
        SecurityPolicyDurationValue or SecurityPolicyIndefiniteDurationValue => entry.Kind == SecurityPolicyValueKind.Duration,
        SecurityPolicyEnumValue => entry.Kind == SecurityPolicyValueKind.Enum,
        SecurityPolicyStringValue => entry.Kind == SecurityPolicyValueKind.String,
        SecurityPolicyStringListValue => entry.Kind == SecurityPolicyValueKind.StringList,
        SecurityPolicyPrincipalListValue => entry.Kind == SecurityPolicyValueKind.PrincipalList,
        _ => false,
    };

    private static bool WithinConstraint(FixtureEntry entry, SecurityPolicyValue value) => entry.Constraint.Kind switch
    {
        "Unconstrained" => entry.Kind == SecurityPolicyValueKind.Boolean && value is SecurityPolicyBooleanValue,
        "Integer" when value is SecurityPolicyIntegerValue integer =>
            (!entry.Constraint.Minimum.HasValue || integer.Value >= entry.Constraint.Minimum.Value) &&
            (!entry.Constraint.Maximum.HasValue || integer.Value <= entry.Constraint.Maximum.Value),
        "Duration" when value is SecurityPolicyDurationValue duration =>
            (!entry.Constraint.MinimumSeconds.HasValue || duration.Value >= TimeSpan.FromSeconds(entry.Constraint.MinimumSeconds.Value)) &&
            (!entry.Constraint.MaximumSeconds.HasValue || duration.Value <= TimeSpan.FromSeconds(entry.Constraint.MaximumSeconds.Value)),
        "Duration" when value is SecurityPolicyIndefiniteDurationValue => !entry.Constraint.MaximumSeconds.HasValue,
        "Enum" when value is SecurityPolicyEnumValue enumValue =>
            entry.Constraint.AllowedValueIds?.Contains(enumValue.ValueId, StringComparer.Ordinal) == true,
        "String" when value is SecurityPolicyStringValue text =>
            (!entry.Constraint.MinimumLength.HasValue || text.Value.Length >= entry.Constraint.MinimumLength.Value) &&
            (!entry.Constraint.MaximumLength.HasValue || text.Value.Length <= entry.Constraint.MaximumLength.Value),
        "StringList" when value is SecurityPolicyStringListValue strings =>
            (!entry.Constraint.MinimumCount.HasValue || strings.Values.Length >= entry.Constraint.MinimumCount.Value) &&
            (!entry.Constraint.MaximumCount.HasValue || strings.Values.Length <= entry.Constraint.MaximumCount.Value),
        "PrincipalList" when value is SecurityPolicyPrincipalListValue principals =>
            (!entry.Constraint.MinimumCount.HasValue || principals.Principals.Length >= entry.Constraint.MinimumCount.Value) &&
            (!entry.Constraint.MaximumCount.HasValue || principals.Principals.Length <= entry.Constraint.MaximumCount.Value),
        _ => false,
    };

    private SecurityPolicyApplyResult Refused(
        SecurityPolicyChangeSet changes,
        SecurityPolicyValidationErrorCode code)
    {
        ImmutableArray<SecurityPolicyValidationError> errors = changes.Changes.IsDefaultOrEmpty
            ? ImmutableArray.Create(new SecurityPolicyValidationError(code))
            : changes.Changes.Select(change => new SecurityPolicyValidationError(code, change.EntryId)).ToImmutableArray();
        return new SecurityPolicyApplyResult(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.ValidationRefused,
            Wrote: false,
            Validation: SecurityPolicyValidationResult.Invalid(errors),
            Error: FixtureError("Apply", code.ToString()));
    }

    private SecurityPolicyApplyResult PartialReadbackFailure(
        SecurityPolicyChangeSet changes,
        ImmutableArray<SecurityPolicyApplyOperation> operations,
        SecurityPolicyException error) =>
        new(
            Family,
            changes.Target,
            SecurityPolicyApplyStatus.PartialFailure,
            Wrote: true,
            Validation: SecurityPolicyValidationResult.Valid,
            Operations: operations,
            RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty,
            Error: error);

    private SecurityPolicyApplyResult Result(
        SecurityPolicyChangeSet changes,
        SecurityPolicyApplyStatus status,
        bool wrote) =>
        new(Family, changes.Target, status, wrote, RefreshedSnapshots: ImmutableArray<SecurityPolicyFamilySnapshot>.Empty);

    private SecurityPolicyException FixtureError(string operation, string code, Exception? inner = null) =>
        new(
            Family,
            operation,
            null,
            new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, code),
            $"{operation} could not access the scoped E2E policy fixture ({code}).",
            inner);

    private static string ValidateFixturePath(SecurityPolicyFamily family, string configuredPath)
    {
        string fullPath;
        try
        {
            if (!Path.IsPathFullyQualified(configuredPath))
            {
                throw new ArgumentException("The E2E fixture path must be absolute.");
            }

            fullPath = Path.GetFullPath(configuredPath);
            string dataRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.BaseDirectory));
            string prefix = dataRoot + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullPath, dataRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("The E2E fixture path is outside the run data root.");
            }

            string? directory = Path.GetDirectoryName(fullPath);
            if (directory is null || !Directory.Exists(directory))
            {
                throw new DirectoryNotFoundException("The E2E fixture data directory is missing.");
            }

            return fullPath;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new SecurityPolicyException(
                family,
                "ValidateFixturePath",
                null,
                new SecurityPolicyNativeErrorCode(SecurityPolicyNativeErrorKind.Provider, "FixturePathRefused"),
                "The scoped E2E policy fixture path is invalid.",
                error);
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class FixtureDocument
    {
        public int SchemaVersion { get; set; }
        public SecurityPolicyFamily Family { get; set; }
        public long Revision { get; set; }
        public List<FixtureEntry> Entries { get; set; } = [];
        public List<FixtureOperationJournalEntry> Operations { get; set; } = [];
    }

    private sealed class FixtureOperationJournalEntry
    {
        public string OperationId { get; set; } = string.Empty;
        public DateTimeOffset ObservedAt { get; set; }
        public string Status { get; set; } = string.Empty;
        public List<string> EntryIds { get; set; } = [];
    }

    private sealed class FixtureEntry
    {
        public string Id { get; set; } = string.Empty;
        public SecurityPolicyValueKind Kind { get; set; }
        public FixtureConstraint Constraint { get; set; } = new();
        public FixtureValue Configured { get; set; } = new();
        public FixtureValue Effective { get; set; } = new();

        /// <summary>Read without it. A real provider says Denied when Windows refused one of the two values.</summary>
        public SecurityPolicyEntryReadStatus? ReadStatus { get; set; }
    }

    private sealed class FixtureConstraint
    {
        public string Kind { get; set; } = string.Empty;
        public long? Minimum { get; set; }
        public long? Maximum { get; set; }
        public long? MinimumSeconds { get; set; }
        public long? MaximumSeconds { get; set; }
        public int? MinimumLength { get; set; }
        public int? MaximumLength { get; set; }
        public int? MinimumCount { get; set; }
        public int? MaximumCount { get; set; }
        public List<string>? AllowedValueIds { get; set; }

        public SecurityPolicyValueConstraint ToModelConstraint() => Kind switch
        {
            "Integer" => new SecurityPolicyIntegerConstraint(Minimum, Maximum),
            "Duration" => new SecurityPolicyDurationConstraint(
                MinimumSeconds is { } minimum ? TimeSpan.FromSeconds(minimum) : null,
                MaximumSeconds is { } maximum ? TimeSpan.FromSeconds(maximum) : null),
            "Enum" => new SecurityPolicyEnumConstraint((AllowedValueIds ?? []).ToImmutableArray()),
            "String" => new SecurityPolicyStringConstraint(MinimumLength, MaximumLength),
            "StringList" => new SecurityPolicyStringListConstraint(MinimumCount, MaximumCount),
            "PrincipalList" => new SecurityPolicyPrincipalListConstraint(MinimumCount, MaximumCount),
            "Unconstrained" => SecurityPolicyUnconstrainedValue.Instance,
            "Unknown" => SecurityPolicyUnknownValueConstraint.Instance,
            _ => SecurityPolicyUnknownValueConstraint.Instance,
        };
    }

    private sealed record FixtureValue
    {
        public SecurityPolicyConfiguredValueStatus? Status { get; init; }
        public SecurityPolicyEffectiveValueAvailability? Availability { get; init; }
        public SecurityPolicyValueKind Kind { get; init; }
        public bool? Boolean { get; init; }
        public long? Integer { get; init; }
        public long? DurationSeconds { get; init; }
        public bool Indefinite { get; init; }
        public List<string>? Strings { get; init; }
        public List<FixturePrincipal>? Principals { get; init; }

        public SecurityPolicyConfiguredValue ToConfigured()
        {
            if (Status != SecurityPolicyConfiguredValueStatus.Configured)
            {
                return Status switch
                {
                    SecurityPolicyConfiguredValueStatus.NotConfigured => SecurityPolicyConfiguredValue.NotConfigured,
                    SecurityPolicyConfiguredValueStatus.Denied => SecurityPolicyConfiguredValue.Denied,
                    SecurityPolicyConfiguredValueStatus.NotApplicable => SecurityPolicyConfiguredValue.NotApplicable,
                    _ => SecurityPolicyConfiguredValue.Unknown,
                };
            }

            return SecurityPolicyConfiguredValue.Configured(ToValue());
        }

        public SecurityPolicyEffectiveValue ToEffective() => Availability switch
        {
            SecurityPolicyEffectiveValueAvailability.Denied => SecurityPolicyEffectiveValue.Denied,
            SecurityPolicyEffectiveValueAvailability.NotApplicable => SecurityPolicyEffectiveValue.NotApplicable,
            SecurityPolicyEffectiveValueAvailability.Unknown => SecurityPolicyEffectiveValue.Unknown,
            _ => SecurityPolicyEffectiveValue.Available(ToValue()),
        };

        public SecurityPolicyValue ToValue()
        {
            if (Indefinite && Kind == SecurityPolicyValueKind.Duration)
            {
                return new SecurityPolicyIndefiniteDurationValue();
            }

            return Kind switch
            {
                SecurityPolicyValueKind.Boolean when Boolean is { } boolean => new SecurityPolicyBooleanValue(boolean),
                SecurityPolicyValueKind.Integer when Integer is { } integer => new SecurityPolicyIntegerValue(integer),
                SecurityPolicyValueKind.Duration when DurationSeconds is { } seconds => new SecurityPolicyDurationValue(TimeSpan.FromSeconds(seconds)),
                SecurityPolicyValueKind.String when Text is not null => new SecurityPolicyStringValue(Text),
                SecurityPolicyValueKind.StringList when Strings is not null => new SecurityPolicyStringListValue(Strings),
                SecurityPolicyValueKind.Enum when !string.IsNullOrWhiteSpace(EnumValue) => new SecurityPolicyEnumValue(EnumValue),
                SecurityPolicyValueKind.RuleReference when !string.IsNullOrWhiteSpace(RuleId) => new SecurityPolicyRuleReferenceValue(RuleId),
                SecurityPolicyValueKind.PrincipalList when Principals is not null =>
                    new SecurityPolicyPrincipalListValue(Principals.Select(principal => new SecurityPolicyPrincipal(principal.Sid)
                    {
                        DisplayName = principal.DisplayName,
                        UnresolvedName = principal.UnresolvedName,
                    }).ToImmutableArray()),
                _ => throw new InvalidDataException("The E2E policy fixture has no typed value."),
            };
        }

        public static FixtureValue FromValue(SecurityPolicyValue value, SecurityPolicyValueKind kind) => value switch
        {
            SecurityPolicyBooleanValue boolean when kind == SecurityPolicyValueKind.Boolean =>
                new FixtureValue { Kind = kind, Boolean = boolean.Value, Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyIntegerValue integer when kind == SecurityPolicyValueKind.Integer =>
                new FixtureValue { Kind = kind, Integer = integer.Value, Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyDurationValue duration when kind == SecurityPolicyValueKind.Duration =>
                new FixtureValue { Kind = kind, DurationSeconds = checked((long)duration.Value.TotalSeconds), Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyIndefiniteDurationValue when kind == SecurityPolicyValueKind.Duration =>
                new FixtureValue { Kind = kind, Indefinite = true, Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyEnumValue enumValue when kind == SecurityPolicyValueKind.Enum =>
                new FixtureValue { Kind = kind, Integer = null, Boolean = null, DurationSeconds = null, EnumValue = enumValue.ValueId, Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyStringValue text when kind == SecurityPolicyValueKind.String =>
                new FixtureValue { Kind = kind, Text = text.Value, Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyStringListValue strings when kind == SecurityPolicyValueKind.StringList =>
                new FixtureValue { Kind = kind, Strings = strings.Values.ToList(), Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            SecurityPolicyPrincipalListValue principals when kind == SecurityPolicyValueKind.PrincipalList =>
                new FixtureValue
                {
                    Kind = kind,
                    Principals = principals.Principals.Select(principal => new FixturePrincipal
                    {
                        Sid = principal.Sid,
                        DisplayName = principal.DisplayName,
                        UnresolvedName = principal.UnresolvedName,
                    }).ToList(),
                    Status = SecurityPolicyConfiguredValueStatus.Configured,
                    Availability = SecurityPolicyEffectiveValueAvailability.Available,
                },
            SecurityPolicyRuleReferenceValue rule when kind == SecurityPolicyValueKind.RuleReference =>
                new FixtureValue { Kind = kind, RuleId = rule.RuleId, Status = SecurityPolicyConfiguredValueStatus.Configured, Availability = SecurityPolicyEffectiveValueAvailability.Available },
            _ => throw new InvalidDataException("The E2E policy fixture cannot store this typed value."),
        };

        public string? EnumValue { get; init; }
        public string? Text { get; init; }
        public string? RuleId { get; init; }
    }

    private sealed class FixturePrincipal
    {
        public string Sid { get; set; } = string.Empty;
        public string? DisplayName { get; set; }
        public string? UnresolvedName { get; set; }
    }
}
#endif
