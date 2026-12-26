using System.Collections.Immutable;

namespace Bwc.SecurityPolicy.Firewall;

/// <summary>
/// The values of a new local firewall rule as the user typed them. <see cref="FirewallRuleValidator.CheckDraft"/> says
/// whether Windows can take them.
/// </summary>
public sealed record FirewallRuleDraft
{
    public string DisplayName { get; }
    public string Description { get; }
    public string Direction { get; }
    public string Action { get; }
    public string Protocol { get; }
    public ImmutableArray<string> LocalPorts { get; }
    public ImmutableArray<string> RemotePorts { get; }
    public ImmutableArray<string> LocalAddresses { get; }
    public ImmutableArray<string> RemoteAddresses { get; }
    public string Program { get; }
    public string Service { get; }
    public ImmutableArray<string> Profiles { get; }

    public FirewallRuleDraft(
        string displayName,
        string description,
        string direction,
        string action,
        string protocol,
        IEnumerable<string> localPorts,
        IEnumerable<string> remotePorts,
        IEnumerable<string> localAddresses,
        IEnumerable<string> remoteAddresses,
        string program,
        string service,
        IEnumerable<string> profiles)
    {
        DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
        Description = description ?? throw new ArgumentNullException(nameof(description));
        Direction = direction ?? throw new ArgumentNullException(nameof(direction));
        Action = action ?? throw new ArgumentNullException(nameof(action));
        Protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        LocalPorts = Copy(localPorts, nameof(localPorts));
        RemotePorts = Copy(remotePorts, nameof(remotePorts));
        LocalAddresses = Copy(localAddresses, nameof(localAddresses));
        RemoteAddresses = Copy(remoteAddresses, nameof(remoteAddresses));
        Program = program ?? throw new ArgumentNullException(nameof(program));
        Service = service ?? throw new ArgumentNullException(nameof(service));
        Profiles = Copy(profiles, nameof(profiles));
    }

    private static ImmutableArray<string> Copy(IEnumerable<string> values, string parameter)
    {
        ArgumentNullException.ThrowIfNull(values, parameter);
        ImmutableArray<string> result = values.ToImmutableArray();
        if (result.Any(value => value is null))
        {
            throw new ArgumentException("Firewall rule lists cannot contain null values.", parameter);
        }

        return result;
    }
}

/// <summary>
/// A request to create one firewall rule. The provider assigns its native identity. The refreshed snapshot of the result
/// contains the new rule, and the result does not name its identity.
/// </summary>
public sealed record FirewallRuleCreateChange : SecurityPolicyEntryChange
{
    public FirewallRuleDraft Draft { get; }

    public FirewallRuleCreateChange(string requestId, FirewallRuleDraft draft)
        : base(CreateEntryId(requestId))
    {
        Draft = draft ?? throw new ArgumentNullException(nameof(draft));
    }

    private static string CreateEntryId(string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        if (!Guid.TryParseExact(requestId, "N", out Guid parsed) ||
            !string.Equals(parsed.ToString("N"), requestId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("A rule-create request id must be a canonical GUID in N format.", nameof(requestId));
        }

        return "firewall.rule.create." + requestId.ToLowerInvariant();
    }
}
