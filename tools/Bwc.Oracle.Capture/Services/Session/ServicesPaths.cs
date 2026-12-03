using Bwc.Oracle.Capture.Gpedit.Session;

namespace Bwc.Oracle.Capture.Services.Session;

internal sealed class ServicesPaths
{
    private ServicesPaths() { }

    internal bool Sandbox { get; private init; }
    internal string RepositoryRoot { get; private init; } = string.Empty;
    internal string OutputDir { get; private init; } = string.Empty;
    internal string BackupDir { get; private init; } = string.Empty;
    internal string ManifestPath { get; private init; } = string.Empty;
    internal string MmcBackupDir => Path.Combine(BackupDir, "MmcState");
    internal string MmcStatePath { get; private init; } = string.Empty;

    internal static ServicesPaths Real(RepoPaths repo)
    {
        string output = Path.Combine(repo.Root, "artifacts", "oracle", "services");
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new ServicesPaths
        {
            Sandbox = false,
            RepositoryRoot = repo.Root,
            OutputDir = output,
            BackupDir = Path.Combine(output, "backup"),
            ManifestPath = Path.Combine(output, "backup", "manifest.json"),
            MmcStatePath = Path.Combine(appData, "Microsoft", "MMC", "Services"),
        };
    }

    // The sandbox path is fixed below the selftest artifact; callers cannot target an arbitrary tree.
    internal static ServicesPaths ForSandbox(RepoPaths repo, string label)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Length > 64
            || label.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
            throw new ArgumentException("sandbox label must be a short identifier", nameof(label));
        string root = Path.Combine(repo.Root, "artifacts", "oracle", "services", "selftest", "sandbox", label);
        return new ServicesPaths
        {
            Sandbox = true,
            RepositoryRoot = repo.Root,
            OutputDir = root,
            BackupDir = Path.Combine(root, "backup"),
            ManifestPath = Path.Combine(root, "backup", "manifest.json"),
            MmcStatePath = Path.Combine(root, "live", "Microsoft", "MMC", "Services"),
        };
    }
}

internal sealed class ServicesManifest
{
    private static readonly System.Text.Json.JsonSerializerOptions Options = new() { WriteIndented = true };

    public int Version { get; set; } = 1;
    public string Command { get; set; } = string.Empty;
    public string CreatedUtc { get; set; } = string.Empty;
    public bool Sandbox { get; set; }
    public TreeSnapshot MmcState { get; set; } = new();
    public List<ServiceConfiguration> Services { get; set; } = new();
    public List<OwnedService> OwnedServices { get; set; } = new();

    internal void WriteNew(ServicesPaths paths)
    {
        if (!paths.Sandbox) throw new InvalidOperationException("live Services manifests are unavailable until protected C5 ownership is integrated");
        Directory.CreateDirectory(Path.GetDirectoryName(paths.ManifestPath)!);
        WriteAtomic(paths.ManifestPath, overwrite: false);
    }

    private void WriteAtomic(string path, bool overwrite)
    {
        string temp = path + ".tmp";
        byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(this, Options);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite);
    }

    internal static ServicesManifest Read(string path)
    {
        ServicesManifest manifest = System.Text.Json.JsonSerializer.Deserialize<ServicesManifest>(File.ReadAllBytes(path), Options)
            ?? throw new InvalidDataException("manifest is empty");
        if (manifest.Version != 1) throw new InvalidDataException($"manifest version {manifest.Version} is not supported");
        if (string.IsNullOrWhiteSpace(manifest.Command) || string.IsNullOrWhiteSpace(manifest.CreatedUtc))
            throw new InvalidDataException("manifest command and creation time are required");
        manifest.MmcState.ValidatePaths();
        if (manifest.Services is null || manifest.OwnedServices is null)
            throw new InvalidDataException("manifest service and ownership lists are required");
        if (manifest.Services.Count == 0) throw new InvalidDataException("manifest has no service configuration baseline");
        var serviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ServiceConfiguration service in manifest.Services)
        {
            if (service is null || string.IsNullOrWhiteSpace(service.Name) || !serviceNames.Add(service.Name)
                || !System.Text.RegularExpressions.Regex.IsMatch(service.BinaryPathSha256, "^[0-9a-fA-F]{64}$"))
                throw new InvalidDataException("manifest contains an invalid or duplicate redacted service configuration");
        }

        var ownedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (OwnedService service in manifest.OwnedServices)
        {
            if (service is null || !service.Name.StartsWith("BwcE2E-", StringComparison.Ordinal)
                || service.Name.Length > 128 || service.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                || !ownedNames.Add(service.Name) || serviceNames.Contains(service.Name)
                || string.IsNullOrWhiteSpace(service.DisplayName)
                || !System.Text.RegularExpressions.Regex.IsMatch(service.BinaryPathSha256, "^[0-9a-fA-F]{64}$"))
                throw new InvalidDataException("manifest contains invalid or overlapping synthetic fixture ownership");
        }
        return manifest;
    }

    internal void ValidateFor(ServicesPaths paths)
    {
        if (Sandbox != paths.Sandbox || !SamePath(MmcState.Root, paths.MmcStatePath))
            throw new InvalidDataException("manifest belongs to another root or user; restore it where it was written");
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
}
