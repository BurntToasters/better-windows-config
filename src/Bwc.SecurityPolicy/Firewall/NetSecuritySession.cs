using System.Collections.Immutable;
using Microsoft.Management.Infrastructure;

namespace Bwc.SecurityPolicy.Firewall;

/// <summary>
/// The native firewall operations that the provider uses. <see cref="LocalNetSecurityCimSession"/> is the only product
/// implementation. The engine tests put an in-memory store here, because a real write needs administrator rights and
/// changes the machine. This is an abstract class and no interface, so that the members stay internal: the check scripts
/// prove by reflection that the E2E build has no non-public write method.
/// </summary>
internal abstract class NetSecuritySession : IDisposable
{
    /// <summary>Ends a running read. Writes do not look at it, because an abandoned write has an unknown result.</summary>
    internal CancellationToken ReadCancellation { get; set; }

    internal abstract ImmutableArray<CimInstance> ReadProfiles();

    internal abstract ImmutableArray<CimInstance> ReadActiveProfiles();

    internal abstract ImmutableArray<CimInstance> ReadFirewallRules();

    internal abstract ImmutableArray<CimInstance> ReadConnectionSecurityRules();

    internal abstract ImmutableArray<CimInstance> ReadActiveConnectionSecurityRules();

    internal abstract ImmutableArray<CimInstance> ReadAssociatedInstances(
        CimInstance source,
        string associationClass,
        string resultClass);

#if !BWC_E2E
    internal abstract void ModifyFirewallProfile(CimInstance profile, IReadOnlyCollection<ProfilePropertyChange> changes);

    internal abstract void ModifyFirewallRule(
        CimInstance rule,
        IReadOnlyCollection<FirewallNativeValue> ruleChanges,
        IReadOnlyCollection<FirewallNativeValue> filterChanges);

    internal abstract void ModifyConnectionSecurityRuleDescription(CimInstance rule, string description);

    internal abstract CimInstance CreateFirewallRule(
        string nativeName,
        IReadOnlyCollection<FirewallNativeValue> ruleValues,
        IReadOnlyCollection<FirewallNativeValue> filterValues);

    internal abstract void DeleteRule(CimInstance rule);

    internal abstract uint? InvokeRuleMethod(CimInstance rule, string methodName);
#endif

    /// <summary>
    /// Never throws. The result of an apply exists before the session closes, and an error of the cleanup must not
    /// replace it.
    /// </summary>
    public void Dispose()
    {
        try
        {
            CloseNative();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
        }
    }

    /// <summary>Releases the native objects.</summary>
    protected abstract void CloseNative();
}
