using System.Security.Cryptography;
using System.Text;

namespace Bwc.Oracle.Capture.Services.Session;

// This interface is intentionally implemented only by the sandbox fake. Live SCM writes require the protected C5 fixture adapter.
internal interface IServicesSelfTestBackend
{
    IReadOnlyList<ServiceConfiguration> ReadAll();
    void DeleteOwned(OwnedService service);
}

internal sealed class FakeServicesBackend : IServicesSelfTestBackend
{
    private readonly Dictionary<string, ServiceConfiguration> services = new(StringComparer.OrdinalIgnoreCase);

    private FakeServicesBackend() { }

    internal static FakeServicesBackend With(params string[] names)
    {
        var backend = new FakeServicesBackend();
        foreach (string name in names) backend.Add(name, $"synthetic:{name.ToLowerInvariant()}");
        return backend;
    }

    internal bool Contains(string name) => services.ContainsKey(name);

    internal void Add(string name, string syntheticPath) => services.Add(name, Config(name, syntheticPath));

    internal void AddOwned(OwnedService service) => services.Add(service.Name, Config(service.Name, service.BinaryPathSha256, service.DisplayName));

    internal void Change(string name, string syntheticPath)
    {
        ServiceConfiguration old = services[name];
        services[name] = old with { BinaryPathSha256 = Hash(syntheticPath) };
    }

    public IReadOnlyList<ServiceConfiguration> ReadAll() => services.Values.OrderBy(service => service.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public void DeleteOwned(OwnedService service)
    {
        if (!services.TryGetValue(service.Name, out ServiceConfiguration? current)) return;
        if (!Matches(current, service))
            throw new InvalidOperationException($"sandbox refused to delete changed service record {service.Name}");
        services.Remove(service.Name);
    }

    internal static bool Matches(ServiceConfiguration current, OwnedService expected) =>
        string.Equals(current.Name, expected.Name, StringComparison.OrdinalIgnoreCase)
        && string.Equals(current.DisplayName, expected.DisplayName, StringComparison.Ordinal)
        && string.Equals(current.BinaryPathSha256, expected.BinaryPathSha256, StringComparison.OrdinalIgnoreCase);

    private static ServiceConfiguration Config(string name, string syntheticPath, string? displayName = null) => new(
        name, displayName ?? "BWC Oracle " + name, syntheticPath.Length == 64 && syntheticPath.All(Uri.IsHexDigit) ? syntheticPath : Hash(syntheticPath),
        "Manual", "LocalSystem", "Own Process", string.Empty, "false", "Normal", string.Empty, "[]");

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
