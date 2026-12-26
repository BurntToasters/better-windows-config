#if BWC_E2E
namespace Bwc.Registry.Tests;

/// <summary>
/// Follows symbolic links as the shipping policy does, so a write takes the shipping path. Every path is still
/// decided by <see cref="SandboxWritePolicy"/>, so writes stay in the run key.
/// </summary>
internal sealed class FollowLinksSandboxPolicy : IRegistryWritePolicy
{
    private readonly SandboxWritePolicy _inner;

    public FollowLinksSandboxPolicy(RegistryPath sandboxRoot)
    {
        _inner = new SandboxWritePolicy(sandboxRoot);
    }

    public bool AllowsLinkValues => _inner.AllowsLinkValues;

    public bool RejectsSymbolicLinks => false;

    public void EnsureWriteAllowed(string? computerName, RegistryPath path, RegistryWriteOperation operation) =>
        _inner.EnsureWriteAllowed(computerName, path, operation);
}
#endif
