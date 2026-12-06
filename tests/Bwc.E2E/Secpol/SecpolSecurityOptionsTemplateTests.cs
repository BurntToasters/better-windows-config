#if BWC_E2E
using System.Collections.Immutable;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.SecurityTemplates;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.SecurityOptions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Provider-path INF serialization checks for Security Options text lists.</summary>
[TestClass]
public sealed class SecpolSecurityOptionsTemplateTests
{
    private const string LegalNoticeText =
        @"MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeText";
    private const string LegalNoticeCaption =
        @"MACHINE\Software\Microsoft\Windows\CurrentVersion\Policies\System\LegalNoticeCaption";
    private const string NeighborLine = LegalNoticeCaption + "=1,\"Adjacent sentinel caption\"";
    private const string CommentSentinel = "; BWC-E2E-LEGAL-NOTICE-COMMENT-SENTINEL";

    [TestMethod]
    [TestCategory("Secpol")]
    [TestCategory("E2EOnly")]
    public async Task SecurityOptionsProvider_LegalNoticeMultilineInfRoundTripsExactlyAndRollsBack()
    {
        E2EGuards.RequireE2EOnlyFlavor(GuiGate.Config);
        int checkStart = E2EResults.CheckCount;
        string entryId = SecurityOptionsPolicyProvider.GetEntryId(SecurityTemplateSection.RegistryValues, LegalNoticeText);
        string runRoot = GuiGate.Config.DataRootFor("secpol-security-options-multiline");
        (SandboxGpoStorePolicy policy, string templatePath, byte[] initialBytes) = CreateSandbox(runRoot);
        var provider = new SecurityOptionsPolicyProvider(policy, effectiveReader: new UnknownEffectiveReader());

        SecurityPolicyFamilySnapshot before = await Read(provider);
        SecurityPolicyEntryReadOutcome seeded = Find(before, entryId);
        bool seededTyped = seeded.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
            seeded.Entry.Configured.Value is SecurityPolicyStringListValue seededList &&
            seededList.Values.SequenceEqual(["Initial notice"], StringComparer.Ordinal);
        E2EResults.Record(
            "secpol.security-options.multiline.seeded-utf16-template-readable",
            seededTyped && HasUtf16LeBom(initialBytes),
            $"Initial entry status={seeded.Status}; typed value={Describe(seeded.Entry?.Configured.Value)}; UTF-16LE BOM={HasUtf16LeBom(initialBytes)}.");

        string[] complexValues =
        [
            "First line; semicolon remains text",
            "Second line",
            " leading edge",
            "trailing edge ",
            "C:\\Local\\Example\\",
        ];
        SecurityPolicyApplyResult complexApply = await Apply(provider, before, entryId, complexValues);
        SecurityPolicyFamilySnapshot complexSnapshot = await Read(provider);
        SecurityPolicyEntryReadOutcome complexOutcome = Find(complexSnapshot, entryId);
        ImmutableArray<string>? complexReadValues = ReadStringList(complexOutcome);
        ParsedMultiStringField complexField = ParseMultiStringField(File.ReadAllText(templatePath, new UnicodeEncoding(false, true, true)), LegalNoticeText);
        bool complexRoundTrip = complexApply.Status == SecurityPolicyApplyStatus.Complete && complexApply.Wrote &&
            complexReadValues is { } complexList && complexList.SequenceEqual(complexValues, StringComparer.Ordinal) &&
            complexField.Values.SequenceEqual(complexValues, StringComparer.Ordinal) &&
            complexField.QuotedTokens[0] && complexField.QuotedTokens[2] && complexField.QuotedTokens[3] &&
            complexField.QuotedTokens[^1] && HasNeighborAndSentinel(complexField.RawLine, templatePath);
        E2EResults.Record(
            "secpol.security-options.multiline-semicolons-spaces-and-trailing-backslash",
            complexRoundTrip,
            $"Apply={complexApply.Status}; configured={complexOutcome.Entry?.Configured.Status}; provider={Format(complexReadValues ?? ImmutableArray<string>.Empty)}; independent INF={Format(complexField.Values)}; quotes={Format(complexField.QuotedTokens)}; next key/comment retained={HasNeighborAndSentinel(complexField.RawLine, templatePath)}.");

        SecurityPolicyApplyResult emptyApply = await Apply(provider, complexSnapshot, entryId, []);
        SecurityPolicyFamilySnapshot emptySnapshot = await Read(provider);
        SecurityPolicyEntryReadOutcome emptyOutcome = Find(emptySnapshot, entryId);
        ImmutableArray<string>? emptyReadValues = ReadStringList(emptyOutcome);
        ParsedMultiStringField emptyField = ParseMultiStringField(File.ReadAllText(templatePath, new UnicodeEncoding(false, true, true)), LegalNoticeText);
        bool emptyCollectionRoundTrip = emptyApply.Status == SecurityPolicyApplyStatus.Complete && emptyApply.Wrote &&
            emptyReadValues.HasValue && emptyReadValues.Value.IsEmpty && emptyField.Values.IsEmpty && emptyField.RawPayload.Length == 0;
        E2EResults.Record(
            "secpol.security-options.multiline-empty-collection-is-distinct",
            emptyCollectionRoundTrip,
            $"Apply={emptyApply.Status}; configured={emptyOutcome.Entry?.Configured.Status}; typed count={emptyReadValues?.Length.ToString() ?? "unavailable"}; raw payload=<{emptyField.RawPayload}>.");

        SecurityPolicyApplyResult blankApply = await Apply(provider, emptySnapshot, entryId, [""]);
        SecurityPolicyFamilySnapshot blankSnapshot = await Read(provider);
        SecurityPolicyEntryReadOutcome blankOutcome = Find(blankSnapshot, entryId);
        ImmutableArray<string>? blankReadValues = ReadStringList(blankOutcome);
        ParsedMultiStringField blankField = ParseMultiStringField(File.ReadAllText(templatePath, new UnicodeEncoding(false, true, true)), LegalNoticeText);
        bool singletonBlankRoundTrip = blankApply.Status == SecurityPolicyApplyStatus.Complete && blankApply.Wrote &&
            blankReadValues is { } oneBlank && oneBlank.SequenceEqual([string.Empty], StringComparer.Ordinal) &&
            blankField.Values.SequenceEqual([string.Empty], StringComparer.Ordinal) &&
            blankField.QuotedTokens.SequenceEqual([true]) && blankField.RawPayload != emptyField.RawPayload;
        E2EResults.Record(
            "secpol.security-options.multiline-singleton-blank-is-distinct",
            singletonBlankRoundTrip,
            $"Apply={blankApply.Status}; configured={blankOutcome.Entry?.Configured.Status}; typed count={blankReadValues?.Length.ToString() ?? "unavailable"}; independent count={blankField.Values.Length}; raw payload=<{blankField.RawPayload}>.");

        string[] ordinaryValues = ["A safe legal notice", "Read the policy carefully"];
        SecurityPolicyApplyResult ordinaryApply = await Apply(provider, blankSnapshot, entryId, ordinaryValues);
        SecurityPolicyFamilySnapshot ordinarySnapshot = await Read(provider);
        SecurityPolicyEntryReadOutcome ordinaryOutcome = Find(ordinarySnapshot, entryId);
        ImmutableArray<string>? ordinaryReadValues = ReadStringList(ordinaryOutcome);
        ParsedMultiStringField ordinaryField = ParseMultiStringField(File.ReadAllText(templatePath, new UnicodeEncoding(false, true, true)), LegalNoticeText);
        bool ordinaryRoundTrip = ordinaryApply.Status == SecurityPolicyApplyStatus.Complete && ordinaryApply.Wrote &&
            ordinaryReadValues is { } ordinaryList && ordinaryList.SequenceEqual(ordinaryValues, StringComparer.Ordinal) &&
            ordinaryField.Values.SequenceEqual(ordinaryValues, StringComparer.Ordinal) &&
            HasNeighborAndSentinel(ordinaryField.RawLine, templatePath);
        E2EResults.Record(
            "secpol.security-options.multiline-ordinary-text-and-unrelated-lines",
            ordinaryRoundTrip,
            $"Apply={ordinaryApply.Status}; configured={ordinaryOutcome.Entry?.Configured.Status}; provider={Format(ordinaryReadValues ?? ImmutableArray<string>.Empty)}; independent INF={Format(ordinaryField.Values)}; neighbor/comment retained={HasNeighborAndSentinel(ordinaryField.RawLine, templatePath)}.");

        byte[] beforeNoOpTemplate = File.ReadAllBytes(templatePath);
        string gptIniPath = GpoFileNames.GptIniPath(policy.GpoRoot);
        byte[] beforeNoOpGptIni = File.ReadAllBytes(gptIniPath);
        ushort beforeNoOpMachineVersion = GptIni.Parse(beforeNoOpGptIni).MachineVersion;
        SecurityPolicyApplyResult noOp = await Apply(provider, ordinarySnapshot, entryId, ordinaryValues);
        byte[] afterNoOpTemplate = File.ReadAllBytes(templatePath);
        byte[] afterNoOpGptIni = File.ReadAllBytes(gptIniPath);
        ushort afterNoOpMachineVersion = GptIni.Parse(afterNoOpGptIni).MachineVersion;
        bool noOpExact = noOp.Status == SecurityPolicyApplyStatus.NoOp && !noOp.Wrote &&
            beforeNoOpTemplate.AsSpan().SequenceEqual(afterNoOpTemplate) &&
            beforeNoOpGptIni.AsSpan().SequenceEqual(afterNoOpGptIni) &&
            beforeNoOpMachineVersion == afterNoOpMachineVersion;
        E2EResults.Record(
            "secpol.security-options.multiline-no-op-preserves-bytes-and-machine-version",
            noOpExact,
            $"Apply={noOp.Status}; wrote={noOp.Wrote}; template/gpt.ini bytes unchanged={beforeNoOpTemplate.AsSpan().SequenceEqual(afterNoOpTemplate)}/{beforeNoOpGptIni.AsSpan().SequenceEqual(afterNoOpGptIni)}; Machine version={beforeNoOpMachineVersion}->{afterNoOpMachineVersion}.");

        string rollbackRoot = GuiGate.Config.DataRootFor("secpol-security-options-multiline-rollback");
        (SandboxGpoStorePolicy rollbackPolicy, string rollbackTemplatePath, byte[] rollbackOriginalBytes) = CreateSandbox(rollbackRoot);
        string rollbackGptIniPath = GpoFileNames.GptIniPath(rollbackPolicy.GpoRoot);
        bool throwAfterTemplateWrite = true;
        var rollbackOptions = new GpoStoreOptions
        {
            WriteObserver = writeEvent =>
            {
                if (writeEvent.Kind == GpoWriteKind.FileWritten &&
                    string.Equals(Path.GetFullPath(writeEvent.Path), Path.GetFullPath(rollbackTemplatePath), StringComparison.OrdinalIgnoreCase) &&
                    throwAfterTemplateWrite)
                {
                    throwAfterTemplateWrite = false;
                    throw new IOException("Injected sandbox write failure after the template replacement.");
                }
            },
        };
        var rollbackProvider = new SecurityOptionsPolicyProvider(
            rollbackPolicy,
            rollbackOptions,
            new UnknownEffectiveReader());
        SecurityPolicyFamilySnapshot rollbackBefore = await Read(rollbackProvider);
        SecurityPolicyApplyResult rolledBack = await Apply(rollbackProvider, rollbackBefore, entryId, complexValues);
        byte[] rollbackRestoredBytes = File.ReadAllBytes(rollbackTemplatePath);
        bool rollbackExact = rolledBack.Status == SecurityPolicyApplyStatus.PartialFailure && rolledBack.Wrote &&
            rollbackOriginalBytes.AsSpan().SequenceEqual(rollbackRestoredBytes) &&
            !File.Exists(rollbackGptIniPath) && !throwAfterTemplateWrite;
        E2EResults.Record(
            "secpol.security-options.multiline-injected-failure-restores-exact-template",
            rollbackExact,
            $"Apply={rolledBack.Status}; wrote={rolledBack.Wrote}; original template bytes restored={rollbackOriginalBytes.AsSpan().SequenceEqual(rollbackRestoredBytes)}; original absent gpt.ini restored={!File.Exists(rollbackGptIniPath)}; injected observer fired={!throwAfterTemplateWrite}.");

        AssertNoFailuresSince(checkStart, "The Security Options LegalNoticeText INF round trip, no-op, or rollback contract failed.");
    }

    private static (SandboxGpoStorePolicy Policy, string TemplatePath, byte[] InitialBytes) CreateSandbox(string runRoot)
    {
        string gpoRoot = Path.Combine(runRoot, "sandbox-gpo");
        var policy = new SandboxGpoStorePolicy(gpoRoot, runRoot, Path.Combine(runRoot, "sandbox-backups"));
        string templatePath = GpoFileNames.SecurityTemplatePath(gpoRoot);
        string seed = string.Join("\r\n",
            "[Unicode]",
            "Unicode=yes",
            string.Empty,
            "[Version]",
            "signature=\"$CHICAGO$\"",
            "Revision=1",
            string.Empty,
            "[Registry Values]",
            LegalNoticeText + "=7,\"Initial notice\"",
            NeighborLine,
            CommentSentinel,
            string.Empty);
        var encoding = new UnicodeEncoding(false, true, true);
        byte[] initialBytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(seed)];
        policy.EnsureWriteAllowed(templatePath);
        new GpoFileWriter(policy).WriteAtomic(templatePath, initialBytes);
        return (policy, templatePath, initialBytes);
    }

    private static Task<SecurityPolicyFamilySnapshot> Read(SecurityOptionsPolicyProvider provider) =>
        provider.ReadAsync(new SecurityPolicyReadRequest(SecurityPolicyFamily.SecurityOptions), CancellationToken.None);

    private static Task<SecurityPolicyApplyResult> Apply(
        SecurityOptionsPolicyProvider provider,
        SecurityPolicyFamilySnapshot current,
        string entryId,
        IEnumerable<string> values) =>
        provider.ApplyAsync(
            new SecurityPolicyChangeSet(
                SecurityPolicyFamily.SecurityOptions,
                SecurityPolicyTarget.LocalMachine,
                current.Revision,
                ImmutableArray.Create<SecurityPolicyEntryChange>(
                    new SecurityPolicySetValueChange(entryId, new SecurityPolicyStringListValue(values)))),
            CancellationToken.None);

    private static SecurityPolicyEntryReadOutcome Find(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))
        ?? throw new AssertFailedException($"The Security Options snapshot omitted '{entryId}'.");

    private static ImmutableArray<string>? ReadStringList(SecurityPolicyEntryReadOutcome outcome) =>
        outcome.Entry?.Configured.Status == SecurityPolicyConfiguredValueStatus.Configured &&
        outcome.Entry.Configured.Value is SecurityPolicyStringListValue value
            ? value.Values
            : null;

    private static ParsedMultiStringField ParseMultiStringField(string templateText, string nativeKey)
    {
        string? line = templateText.Split(["\r\n", "\n", "\r"], StringSplitOptions.None)
            .FirstOrDefault(candidate =>
            {
                int equals = candidate.IndexOf('=');
                return equals > 0 && string.Equals(candidate[..equals].Trim(), nativeKey, StringComparison.OrdinalIgnoreCase);
            });
        if (line is null)
        {
            throw new AssertFailedException($"The independent INF scan did not find '{nativeKey}'.");
        }

        int equalsIndex = line.IndexOf('=');
        string rawValue = line[(equalsIndex + 1)..].TrimStart();
        int comment = FindUnquotedSemicolon(rawValue);
        if (comment >= 0)
        {
            rawValue = rawValue[..comment].TrimEnd();
        }

        int typeComma = rawValue.IndexOf(',');
        if (typeComma < 0 || !string.Equals(rawValue[..typeComma].Trim(), "7", StringComparison.Ordinal))
        {
            throw new AssertFailedException($"The independent INF scan found a non-type-7 LegalNoticeText field: <{rawValue}>.");
        }

        string payload = rawValue[(typeComma + 1)..].TrimEnd();
        if (payload.Length == 0)
        {
            return new ParsedMultiStringField(line, payload, ImmutableArray<string>.Empty, ImmutableArray<bool>.Empty);
        }

        var tokens = new List<string>();
        bool quoted = false;
        int start = 0;
        for (int index = 0; index < payload.Length; index++)
        {
            if (payload[index] == '"')
            {
                quoted = !quoted;
            }
            else if (payload[index] == ',' && !quoted)
            {
                tokens.Add(payload[start..index]);
                start = index + 1;
            }
        }

        if (quoted)
        {
            throw new AssertFailedException($"The independent INF scan found unbalanced quotes: <{payload}>.");
        }

        tokens.Add(payload[start..]);
        var values = ImmutableArray.CreateBuilder<string>(tokens.Count);
        var quoteFlags = ImmutableArray.CreateBuilder<bool>(tokens.Count);
        foreach (string token in tokens)
        {
            string trimmed = token.Trim();
            bool wasQuoted = trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"';
            if (wasQuoted)
            {
                string value = trimmed[1..^1];
                if (value.Contains('"'))
                {
                    throw new AssertFailedException($"The independent INF token contains an unsupported embedded quote: <{trimmed}>.");
                }

                values.Add(value);
                quoteFlags.Add(true);
            }
            else
            {
                if (trimmed.Contains('"'))
                {
                    throw new AssertFailedException($"The independent INF token has unmatched quotes: <{trimmed}>.");
                }

                values.Add(trimmed);
                quoteFlags.Add(false);
            }
        }

        return new ParsedMultiStringField(line, payload, values.ToImmutable(), quoteFlags.ToImmutable());
    }

    private static int FindUnquotedSemicolon(string value)
    {
        bool quoted = false;
        for (int index = 0; index < value.Length; index++)
        {
            if (value[index] == '"')
            {
                quoted = !quoted;
            }
            else if (value[index] == ';' && !quoted)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool HasNeighborAndSentinel(string rawLegalNoticeLine, string templatePath)
    {
        string text = File.ReadAllText(templatePath, new UnicodeEncoding(false, true, true));
        string[] lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        int index = Array.IndexOf(lines, rawLegalNoticeLine);
        return index >= 0 && index + 1 < lines.Length &&
            string.Equals(lines[index + 1], NeighborLine, StringComparison.Ordinal) &&
            lines.Contains(CommentSentinel, StringComparer.Ordinal);
    }

    private static string Describe(SecurityPolicyValue? value) => value is SecurityPolicyStringListValue list
        ? Format(list.Values)
        : value?.GetType().Name ?? "none";

    private static bool HasUtf16LeBom(byte[] bytes) =>
        bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE;

    private static string Format(IEnumerable<string> values) =>
        "[" + string.Join(" | ", values.Select(value => $"<{value}>")) + "]";

    private static string Format(IEnumerable<bool> values) =>
        "[" + string.Join(",", values.Select(value => value ? "quoted" : "bare")) + "]";

    private static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private sealed record ParsedMultiStringField(
        string RawLine,
        string RawPayload,
        ImmutableArray<string> Values,
        ImmutableArray<bool> QuotedTokens);

    private sealed class UnknownEffectiveReader : ISecurityOptionsEffectiveReaderForE2E
    {
        public SecurityOptionsEffectiveObservation Read(SecurityOptionsSetting setting, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new SecurityOptionsEffectiveObservation(SecurityPolicyEffectiveValue.Unknown);
        }
    }
}
#endif
