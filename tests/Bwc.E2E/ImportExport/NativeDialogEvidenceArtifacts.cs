using System.Text.Json;
using Bwc.E2E.Harness;

namespace Bwc.E2E.ImportExport;

/// <summary>Writes native-dialog evidence only below the current E2E run's fixed artifact folder.</summary>
internal static class NativeDialogEvidenceArtifacts
{
    private const string SubdirectoryName = "secpol-public-key-open-dialogs";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static NativeDialogEvidenceArtifact Capture(
        E2EConfig config,
        string scenario,
        IntPtr dialog,
        Func<string, bool, object> createReport)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(createReport);
        if (!E2EConfig.IsValidRunId(config.RunId))
        {
            return NativeDialogEvidenceArtifact.Failed("The E2E run id is invalid.");
        }

        string safeRunId = SanitizeStemPart(config.RunId);
        string safeScenario = SanitizeStemPart(scenario);
        if (safeRunId.Length == 0 || safeScenario.Length == 0)
        {
            return NativeDialogEvidenceArtifact.Failed("The native-dialog evidence stem is invalid.");
        }

        try
        {
            string repositoryRoot = Path.GetFullPath(config.RepoRoot);
            string artifactsRoot = Path.GetFullPath(config.ArtifactsDir);
            string artifactDirectory = Path.GetFullPath(Path.Combine(artifactsRoot, SubdirectoryName));
            EnsureBelow(repositoryRoot, artifactsRoot, allowEqual: false);
            EnsureBelow(artifactsRoot, artifactDirectory, allowEqual: false);
            EnsureNoReparseAncestors(artifactsRoot, repositoryRoot);
            EnsureNoReparseAncestors(artifactDirectory, artifactsRoot);
            Directory.CreateDirectory(artifactDirectory);
            EnsureNoReparseAncestors(artifactDirectory, artifactsRoot);

            string stamp = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ", System.Globalization.CultureInfo.InvariantCulture);
            string stem = $"{safeRunId}-{safeScenario}-{stamp}-{Guid.NewGuid():N}";
            string screenshotPath = Path.GetFullPath(Path.Combine(artifactDirectory, stem + ".png"));
            string reportPath = Path.GetFullPath(Path.Combine(artifactDirectory, stem + ".json"));
            EnsureBelow(artifactDirectory, screenshotPath, allowEqual: false);
            EnsureBelow(artifactDirectory, reportPath, allowEqual: false);
            EnsureNoReparseAncestors(screenshotPath, artifactsRoot);

            _ = WindowCapture.SaveArtifact("native-dialog." + safeScenario, dialog, screenshotPath);
            bool screenshotSaved = File.Exists(screenshotPath) && new FileInfo(screenshotPath).Length > 0;
            object report = createReport(screenshotPath, screenshotSaved);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(report, JsonOptions);

            EnsureNoReparseAncestors(reportPath, artifactsRoot);
            using (var stream = new FileStream(reportPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(json);
                stream.Flush(flushToDisk: true);
            }

            bool reportSaved = File.Exists(reportPath) && new FileInfo(reportPath).Length > 0;
            return new(
                Path.GetRelativePath(repositoryRoot, screenshotPath),
                Path.GetRelativePath(repositoryRoot, reportPath),
                screenshotSaved,
                reportSaved,
                screenshotSaved && reportSaved,
                string.Empty);
        }
        catch (Exception error)
        {
            return NativeDialogEvidenceArtifact.Failed($"{error.GetType().Name}: {error.Message}");
        }
    }

    private static string SanitizeStemPart(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string safe = string.Concat(value.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'
            ? character
            : '-'));
        return safe.Trim('-')[..Math.Min(safe.Trim('-').Length, 64)];
    }

    private static void EnsureBelow(string root, string candidate, bool allowEqual)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        string relative = Path.GetRelativePath(normalizedRoot, normalizedCandidate);
        bool equal = string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase);
        if ((equal && !allowEqual) || (!equal &&
            (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))))
        {
            throw new IOException("The native-dialog evidence path escaped its fixed artifact directory.");
        }
    }

    private static void EnsureNoReparseAncestors(string path, string allowedRoot)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));
        string current = Path.GetFullPath(path);
        while (IsSameOrBelow(fullRoot, current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The native-dialog evidence path contains a reparse point.");
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(current), fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            current = Directory.GetParent(current)?.FullName ??
                throw new IOException("The native-dialog evidence path did not reach its allowed root.");
        }

        throw new IOException("The native-dialog evidence path is outside its allowed root.");
    }

    private static bool IsSameOrBelow(string root, string candidate)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
        return string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase) ||
            normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed record NativeDialogEvidenceArtifact(
    string ScreenshotPath,
    string ReportPath,
    bool ScreenshotSaved,
    bool ReportSaved,
    bool Saved,
    string Diagnostic)
{
    internal static NativeDialogEvidenceArtifact Failed(string diagnostic) => new(
        string.Empty, string.Empty, false, false, false, diagnostic);
}
