using Bwc.Core;
using Bwc.UI.Dialogs;

namespace Bwc.Services.Properties;

/// <summary>Account-specific scopes and identity validation for the shared Windows directory-object picker.</summary>
internal static class ServiceAccountPicker
{
    // Values from the Windows SDK ObjSel.h.
    private const uint ScopeTypeTargetComputer = 0x00000001;
    private const uint ScopeTypeUplevelJoinedDomain = 0x00000002;
    private const uint ScopeTypeDownlevelJoinedDomain = 0x00000004;
    private const uint ScopeFlagStartingScope = 0x00000001;
    private const uint ScopeFlagWantProviderWinNt = 0x00000002;
    private const uint ScopeFlagDefaultFilterUsers = 0x00000040;
    private const uint FilterUsers = 0x00000002;
    private const uint DownlevelFilterUsers = 0x80000001;

    internal enum Outcome
    {
        /// <summary>A single user was selected and its account name was unambiguously qualified.</summary>
        Selected,

        /// <summary>The user canceled the picker or it returned no selected user.</summary>
        Cancelled,

        /// <summary>The picker could not run or the returned identity was ambiguous; use manual entry.</summary>
        Unavailable,
    }

    /// <summary>Shows a single-user picker for the local computer and joined domains.</summary>
    internal static Outcome Show(nint ownerHwnd, out string? accountName)
    {
        accountName = null;

#if BWC_E2E
        // These internal E2E-only outcomes keep fake GUI coverage independent of the host's domain membership.
        // The variable is not present in ship builds and cannot select or enumerate an identity.
        string? testMode = Environment.GetEnvironmentVariable("BWC_E2E_SERVICE_ACCOUNT_PICKER_MODE");
        if (string.Equals(testMode, "cancel", StringComparison.Ordinal))
        {
            return Outcome.Cancelled;
        }

        if (string.Equals(testMode, "unavailable", StringComparison.Ordinal))
        {
            return Outcome.Unavailable;
        }

        if (testMode is not null)
        {
            return Outcome.Unavailable;
        }
#endif

        DirectoryObjectPickerResult result = DirectoryObjectPicker.Show(ownerHwnd, ScopeSpecifications());
        if (result.Outcome == DirectoryObjectPickerOutcome.Cancelled)
        {
            return Outcome.Cancelled;
        }

        if (result.Outcome != DirectoryObjectPickerOutcome.Selected
            || result.SelectionCount != 1
            || result.Selection is null)
        {
            Log.Warn("Services received an unsupported or ambiguous user-picker selection.");
            return Outcome.Unavailable;
        }

        Outcome selectionOutcome = ReadSelectedAccount(result.Selection, out accountName);
        if (selectionOutcome == Outcome.Unavailable)
        {
            Log.Warn("Services received an unsupported or ambiguous user-picker selection.");
        }

        return selectionOutcome;
    }

    private static Outcome ReadSelectedAccount(DirectoryObjectPickerSelection selection, out string? accountName)
    {
        accountName = null;
        if (!string.Equals(selection.ClassName, "user", StringComparison.OrdinalIgnoreCase))
        {
            return Outcome.Unavailable;
        }

        if (selection.ScopeType == ScopeTypeTargetComputer)
        {
            return TryBuildWinNtAccount(selection.AdsPath, allowCurrentComputer: true, out accountName)
                ? Outcome.Selected
                : Outcome.Unavailable;
        }

        if (selection.ScopeType is ScopeTypeUplevelJoinedDomain or ScopeTypeDownlevelJoinedDomain)
        {
            if (TryValidateUpn(selection.Upn, out accountName))
            {
                return Outcome.Selected;
            }

            return TryBuildWinNtAccount(selection.AdsPath, allowCurrentComputer: false, out accountName)
                ? Outcome.Selected
                : Outcome.Unavailable;
        }

        return Outcome.Unavailable;
    }

    private static bool TryValidateUpn(string? value, out string? accountName)
    {
        accountName = null;
        if (string.IsNullOrWhiteSpace(value)
            || value.Any(char.IsControl)
            || value.Any(char.IsWhiteSpace)
            || value.Contains('\\')
            || value.Count(character => character == '@') != 1)
        {
            return false;
        }

        int separator = value.IndexOf('@');
        if (separator <= 0 || separator == value.Length - 1)
        {
            return false;
        }

        accountName = value;
        return true;
    }

    private static bool TryBuildWinNtAccount(string? adsiPath, bool allowCurrentComputer, out string? accountName)
    {
        accountName = null;
        const string WinNtPrefix = "WinNT://";
        if (string.IsNullOrWhiteSpace(adsiPath)
            || !adsiPath.StartsWith(WinNtPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] parts = adsiPath[WinNtPrefix.Length..].Split('/');
        bool authorityValid = parts.Length == 2
            && (parts[0] == "." ? allowCurrentComputer : IsAuthoritySegment(parts[0]));
        if (!authorityValid || !IsAccountSegment(parts[1]))
        {
            return false;
        }

        accountName = parts[0] + "\\" + parts[1];
        return true;
    }

    private static bool IsAuthoritySegment(string value) =>
        IsUnambiguousSegment(value)
        && !value.Any(char.IsWhiteSpace);

    private static bool IsAccountSegment(string value) =>
        IsUnambiguousSegment(value)
        && value[0] != ' '
        && value[^1] != ' '
        && !value.Any(character => char.IsWhiteSpace(character) && character != ' ');

    private static bool IsUnambiguousSegment(string value) =>
        value.Length > 0
        && value is not "." and not ".."
        && !value.Any(char.IsControl)
        && !value.Contains('\\')
        && !value.Contains(',')
        && !value.Contains(':')
        && !value.Contains('%');

    private static DirectoryObjectPickerScope[] ScopeSpecifications() =>
    [
        Scope(
            ScopeTypeTargetComputer,
            ScopeFlagStartingScope | ScopeFlagWantProviderWinNt | ScopeFlagDefaultFilterUsers,
            FilterUsers,
            DownlevelFilterUsers),
        Scope(
            ScopeTypeUplevelJoinedDomain,
            ScopeFlagWantProviderWinNt | ScopeFlagDefaultFilterUsers,
            FilterUsers,
            DownlevelFilterUsers),
        Scope(
            ScopeTypeDownlevelJoinedDomain,
            ScopeFlagWantProviderWinNt | ScopeFlagDefaultFilterUsers,
            FilterUsers,
            DownlevelFilterUsers),
    ];

    private static DirectoryObjectPickerScope Scope(uint type, uint flags, uint uplevelUsers, uint downlevelUsers) =>
        new(type, flags, uplevelUsers, 0, 0, downlevelUsers);
}
