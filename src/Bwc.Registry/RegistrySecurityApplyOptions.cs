namespace Bwc.Registry;

/// <summary>
/// What <see cref="RegistryWriter.ApplyKeySecurity"/> does with the subkeys beyond the entries they inherit.
/// </summary>
[Flags]
public enum RegistrySecurityApplyOptions
{
    None = 0,

    /// <summary>Drop the own permission entries of every subkey, so that it holds only what it inherits.</summary>
    ReplaceSubkeyPermissions = 1,

    /// <summary>Give the new owner to every subkey as well. Needs the owner in the security information.</summary>
    ReplaceSubkeyOwner = 2,
}
