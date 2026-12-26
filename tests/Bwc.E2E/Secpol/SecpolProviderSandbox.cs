#if BWC_E2E
using System.Collections.Immutable;
using System.Text;
using Bwc.E2E.Harness;
using Bwc.Gpo.Pol;
using Bwc.Gpo.Store;
using Bwc.SecurityPolicy;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bwc.E2E.Secpol;

/// <summary>Sandbox files and short calls for checks that run a Security Policy provider without a window.</summary>
internal static class SecpolProviderSandbox
{
    private static readonly UnicodeEncoding TemplateEncoding = new(false, true, true);

    public static SandboxGpoStorePolicy Create(string name)
    {
        string runRoot = GuiGate.Config.DataRootFor(name);
        return new SandboxGpoStorePolicy(Path.Combine(runRoot, "sandbox-gpo"), runRoot, Path.Combine(runRoot, "sandbox-backups"));
    }

    /// <summary>Writes the security template with the given lines below its fixed header.</summary>
    public static void SeedTemplate(SandboxGpoStorePolicy policy, params string[] lines)
    {
        string text = string.Join("\r\n",
            ["[Unicode]", "Unicode=yes", "[Version]", "signature=\"$CHICAGO$\"", "Revision=1", .. lines, string.Empty]);
        Write(policy, GpoFileNames.SecurityTemplatePath(policy.GpoRoot), [.. TemplateEncoding.GetPreamble(), .. TemplateEncoding.GetBytes(text)]);
    }

    public static string TemplateText(SandboxGpoStorePolicy policy) =>
        File.ReadAllText(GpoFileNames.SecurityTemplatePath(policy.GpoRoot), TemplateEncoding);

    public static void SeedPol(SandboxGpoStorePolicy policy, PolDocument document) =>
        Write(policy, GpoFileNames.PolPath(policy.GpoRoot, GpoSide.Machine), document.ToBytes());

    public static PolDocument ReadPol(SandboxGpoStorePolicy policy) =>
        PolDocument.Parse(File.ReadAllBytes(GpoFileNames.PolPath(policy.GpoRoot, GpoSide.Machine)));

    public static void Write(SandboxGpoStorePolicy policy, string path, byte[] bytes)
    {
        policy.EnsureWriteAllowed(path);
        new GpoFileWriter(policy).WriteAtomic(path, bytes);
    }

    public static Task<SecurityPolicyFamilySnapshot> ReadAsync(ISecurityPolicyProvider provider) =>
        provider.ReadAsync(new SecurityPolicyReadRequest(provider.Family), CancellationToken.None);

    public static Task<SecurityPolicyApplyResult> ApplyAsync(
        ISecurityPolicyProvider provider,
        string revision,
        params SecurityPolicyEntryChange[] changes) =>
        provider.ApplyAsync(
            new SecurityPolicyChangeSet(provider.Family, SecurityPolicyTarget.LocalMachine, revision, [.. changes]),
            CancellationToken.None);

    public static SecurityPolicyEntryReadOutcome Find(SecurityPolicyFamilySnapshot snapshot, string entryId) =>
        snapshot.Entries.FirstOrDefault(item => string.Equals(item.EntryId, entryId, StringComparison.Ordinal))
        ?? throw new AssertFailedException($"The snapshot has no entry '{entryId}'.");

    public static string Describe(SecurityPolicyApplyResult result) =>
        $"status={result.Status}; wrote={result.Wrote}; refused={string.Join(",", result.Validation?.Errors.Select(error => $"{error.Code}/{error.EntryId}") ?? [])}; error={result.Error?.NativeErrorCode?.Code ?? "none"}";

    public static string Describe(SecurityPolicyEntryReadOutcome outcome) =>
        $"status={outcome.Status}; configured={outcome.Entry?.Configured.Status} {outcome.Entry?.Configured.Value}; effective={outcome.Entry?.Effective.Availability} {outcome.Entry?.Effective.Value}; error={outcome.Error?.NativeErrorCode?.Code ?? "none"}";

    public static void AssertNoFailuresSince(int start, string message)
    {
        IReadOnlyList<string> failures = E2EResults.FailedChecksSince(start);
        Assert.AreEqual(0, failures.Count, $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }
}
#endif
