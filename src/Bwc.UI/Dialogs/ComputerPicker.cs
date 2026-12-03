namespace Bwc.UI.Dialogs;

/// <summary>
/// The File &gt; Connect Network Registry picker: the system object picker, computers only, single select, owned by the
/// main window. Section 17.1 of docs/failure-modes/remote-registry.md is the spec. Every failure returns Unavailable,
/// so the caller falls back to the text prompt without an error box.
/// </summary>
public static class ComputerPicker
{
    private const uint ScopeTypeWorkgroup = 0x00000080;
    private const uint ScopeTypeUplevelJoinedDomain = 0x00000002;
    private const uint ScopeTypeDownlevelJoinedDomain = 0x00000004;
    private const uint ScopeTypeEnterpriseDomain = 0x00000008;
    private const uint ScopeTypeGlobalCatalog = 0x00000010;
    private const uint ScopeTypeExternalUplevelDomain = 0x00000020;
    private const uint ScopeTypeExternalDownlevelDomain = 0x00000040;
    private const uint ScopeTypeUserEnteredUplevelScope = 0x00000100;
    private const uint ScopeTypeUserEnteredDownlevelScope = 0x00000200;
    private const uint ScopeFlagStartingScope = 0x00000001;
    private const uint FilterComputersUplevel = 0x00000800;
    private const uint FilterComputersDownlevel = 0x80000008;

    /// <summary>The result of showing the computer picker.</summary>
    public enum Outcome
    {
        /// <summary>A computer was chosen. The name is returned.</summary>
        Selected,

        /// <summary>The user cancelled, or the picker returned no selection.</summary>
        Cancelled,

        /// <summary>The picker could not be created, initialized, or shown. The text prompt takes over.</summary>
        Unavailable,
    }

    /// <summary>Shows the picker modally, owned by <paramref name="ownerHwnd"/>. Runs on the UI thread.</summary>
    public static Outcome Show(nint ownerHwnd, out string? computerName)
    {
        DirectoryObjectPickerResult result = DirectoryObjectPicker.Show(ownerHwnd, ScopeSpecs());
        if (result.Outcome != DirectoryObjectPickerOutcome.Selected)
        {
            computerName = null;
            return result.Outcome switch
            {
                DirectoryObjectPickerOutcome.Cancelled => Outcome.Cancelled,
                _ => Outcome.Unavailable,
            };
        }

        computerName = result.Selection?.Name;
        return computerName is null ? Outcome.Cancelled : Outcome.Selected;
    }

    private static DirectoryObjectPickerScope[] ScopeSpecs() =>
    [
        Scope(
            ScopeTypeWorkgroup | ScopeTypeDownlevelJoinedDomain | ScopeTypeUserEnteredDownlevelScope |
                ScopeTypeExternalDownlevelDomain,
            ScopeFlagStartingScope,
            uplevelBoth: 0,
            downlevel: FilterComputersDownlevel),
        Scope(
            ScopeTypeUplevelJoinedDomain | ScopeTypeEnterpriseDomain | ScopeTypeGlobalCatalog |
                ScopeTypeExternalUplevelDomain | ScopeTypeUserEnteredUplevelScope,
            0,
            uplevelBoth: FilterComputersUplevel,
            downlevel: FilterComputersDownlevel),
    ];

    private static DirectoryObjectPickerScope Scope(uint type, uint flags, uint uplevelBoth, uint downlevel) =>
        new(type, flags, uplevelBoth, 0, 0, downlevel);
}
