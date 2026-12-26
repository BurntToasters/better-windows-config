namespace Bwc.Oracle.Capture.Services.Session;

// Where an old version of this tool kept its backup manifest. `status` and `restore` only look whether the file is there.
internal static class ServicesPaths
{
    internal static string LegacyManifest(RepoPaths repo) =>
        Path.Combine(repo.Root, "artifacts", "oracle", "services", "backup", "manifest.json");

    // The self test looks at a file of its own below its artifact folder.
    internal static string SelftestManifest(RepoPaths repo) =>
        Path.Combine(repo.Root, "artifacts", "oracle", "services", "selftest", "sandbox", "compatibility", "backup", "manifest.json");
}
