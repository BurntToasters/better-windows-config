using Bwc.E2E.Controls;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool OpenNetworkList() =>
        SelectTreeItem("Network List Manager Policies") &&
        WaitForPageTitle("Network List Manager Policies", TimeSpan.FromSeconds(10)) &&
        ControlTestSupport.WaitUntil(() => NetworkListHeaderNames().SequenceEqual(
            ["Network Name", "Description"], StringComparer.Ordinal), TimeSpan.FromSeconds(10)) &&
        ControlTestSupport.WaitUntil(
            () => PageStatus.Contains("Networks on this computer:", StringComparison.Ordinal) ||
                PageStatus.Contains("networks of this computer could not be read", StringComparison.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(10));

    internal IReadOnlyList<string> NetworkListHeaderNames() => new[]
    {
        Session.Find("ConsoleListHeader_networkName")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_description")?.Name ?? string.Empty,
    }.Where(name => name.Length > 0).ToArray();

    internal string NetworkListPolicyStatus =>
        Session.Find("SecpolNetworkListPolicyStatus")?.Name ?? string.Empty;

    internal IReadOnlyList<string> NetworkListPolicyHeaderNames() => new[]
    {
        Session.Find("ConsoleListHeader_localPolicySource")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_localPolicyKey")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_localPolicyValueName")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_localPolicyClassification")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_localPolicyRegistryType")?.Name ?? string.Empty,
        Session.Find("ConsoleListHeader_localPolicyStoredData")?.Name ?? string.Empty,
    }.Where(name => name.Length > 0).ToArray();

    internal IReadOnlyList<string> NetworkListPolicyRows()
    {
        AutomationElement? list = Session.Find("SecpolNetworkListPolicy");
        if (list?.Patterns.Grid.IsSupported != true) return [];

        int count;
        try { count = list.Patterns.Grid.Pattern.RowCount.Value; }
        catch (Exception) { return []; }

        var values = new List<string>(count);
        for (int row = 0; row < count; row++)
        {
            values.Add(NetworkListPolicyCellAt(row, 2));
        }

        return values;
    }

    internal int NetworkListPolicyRowCount()
    {
        AutomationElement? list = Session.Find("SecpolNetworkListPolicy");
        try
        {
            return list?.Patterns.Grid.IsSupported == true
                ? list.Patterns.Grid.Pattern.RowCount.Value
                : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    internal string NetworkListPolicyCellValue(string valueName, int column)
    {
        int count = NetworkListPolicyRowCount();
        for (int row = 0; row < count; row++)
        {
            if (string.Equals(NetworkListPolicyCellAt(row, 2), valueName, StringComparison.Ordinal))
            {
                return NetworkListPolicyCellAt(row, column);
            }
        }

        return string.Empty;
    }

    internal string NetworkListPolicyCellAt(int row, int column)
    {
        AutomationElement? list = Session.Find("SecpolNetworkListPolicy");
        if (list?.Patterns.Grid.IsSupported != true) return string.Empty;
        try
        {
            AutomationElement? cell = list.Patterns.Grid.Pattern.GetItem(row, column);
            for (int attempt = 0; attempt < 3 && cell is not null && cell.Name == list.Name; attempt++)
            {
                if (list.Patterns.Scroll.IsSupported)
                {
                    int count = list.Patterns.Grid.Pattern.RowCount.Value;
                    double vertical = count <= 1 ? 0 : 100d * row / (count - 1);
                    list.Patterns.Scroll.Pattern.SetScrollPercent(-1, vertical);
                    Thread.Sleep(40);
                    cell = list.Patterns.Grid.Pattern.GetItem(row, column);
                }
            }

            return cell?.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault ?? cell?.Name ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    internal int NetworkListRowCount()
    {
        AutomationElement? list = Session.Find(ListId);
        try
        {
            return list?.Patterns.Grid.IsSupported == true
                ? list.Patterns.Grid.Pattern.RowCount.Value
                : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    internal bool RefreshNetworkList(Func<bool> previousOutcome, Func<bool> expectedFreshOutcome)
    {
        if (!previousOutcome()) return false;

        AutomationElement? refresh = Session.Find("ConsoleToolbar_Refresh");
        if (refresh is null || !refresh.IsEnabled) return false;

        try { refresh.Click(); }
        catch (Exception) { return false; }

        return ControlTestSupport.WaitUntil(
            () => !previousOutcome() && expectedFreshOutcome(),
            TimeSpan.FromSeconds(10));
    }
}
