using Bwc.E2E.Controls;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace Bwc.E2E.Secpol;

internal sealed partial class SecpolRun
{
    internal bool OpenSecurityOptions()
    {
        return SelectTreeItem("Local Policies")
            && WaitForRows(["Audit Policy", "User Rights Assignment", "Security Options"], TimeSpan.FromSeconds(5))
            && ActivateListRow("Security Options")
            && WaitForPageTitle("Security Options", TimeSpan.FromSeconds(10))
            && ControlTestSupport.WaitUntil(() => SecurityOptionsGridRowCount() == 106, TimeSpan.FromSeconds(15));
    }

    internal IReadOnlyList<string> ReadAllSecurityOptionRows()
    {
        AutomationElement? list = Session.Find(ListId);
        if (list?.Patterns.Grid.IsSupported != true || list.Patterns.Scroll.IsSupported != true)
        {
            return [];
        }

        var grid = list.Patterns.Grid.Pattern;
        var scroll = list.Patterns.Scroll.Pattern;
        int rowCount = grid.RowCount.Value;
        if (rowCount <= 0 || rowCount > 106)
        {
            return [];
        }

        var namesByIndex = new SortedDictionary<int, string>();
        void CaptureRealizedRows()
        {
            foreach (AutomationElement row in list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)))
            {
                if (!row.Patterns.GridItem.IsSupported)
                {
                    continue;
                }

                int rowIndex;
                try
                {
                    rowIndex = row.Patterns.GridItem.Pattern.Row.Value;
                }
                catch (Exception)
                {
                    continue;
                }

                if (rowIndex < 0 || rowIndex >= rowCount)
                {
                    continue;
                }

                try
                {
                    AutomationElement? cell = grid.GetItem(rowIndex, 0);
                    if (cell?.ControlType == ControlType.DataItem && cell.Patterns.GridItem.IsSupported &&
                        cell.Patterns.GridItem.Pattern.Row.Value == rowIndex && !string.IsNullOrWhiteSpace(cell.Name))
                    {
                        namesByIndex[rowIndex] = cell.Name;
                    }
                }
                catch (Exception)
                {
                    // The repeater can recycle a row between the row and cell reads. A later viewport pass retries it.
                }
            }
        }

        try
        {
            scroll.SetScrollPercent(-1, 0);
            CaptureRealizedRows();
            for (int attempt = 0; attempt < rowCount * 2 && namesByIndex.Count < rowCount; attempt++)
            {
                double before = scroll.VerticalScrollPercent.ValueOrDefault;
                if (!double.IsFinite(before) || before < 0) before = 0;
                if (before >= 99.99) break;

                int beforeCount = namesByIndex.Count;
                scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                _ = ControlTestSupport.WaitUntil(() =>
                {
                    CaptureRealizedRows();
                    double current = scroll.VerticalScrollPercent.ValueOrDefault;
                    return namesByIndex.Count > beforeCount || (double.IsFinite(current) && current > before + 0.001);
                }, TimeSpan.FromMilliseconds(500));
                CaptureRealizedRows();
            }
        }
        catch (Exception)
        {
            return namesByIndex.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
        }

        return namesByIndex.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToArray();
    }

    internal bool ScrollSecurityOptionsToRow(string caption)
    {
        if (!string.Equals(PageTitle, "Security Options", StringComparison.Ordinal))
        {
            return false;
        }

        AutomationElement? list = Session.Find(ListId);
        if (list?.Patterns.Scroll.IsSupported != true)
        {
            return false;
        }

        var scroll = list.Patterns.Scroll.Pattern;
        try
        {
            scroll.SetScrollPercent(-1, 0);
            for (int attempt = 0; attempt < 220; attempt++)
            {
                AutomationElement? row = FindSecurityOptionRow(list, caption);
                if (row is not null)
                {
                    return true;
                }

                double before = scroll.VerticalScrollPercent.ValueOrDefault;
                if (double.IsFinite(before) && before >= 99.99)
                {
                    return false;
                }

                string visibleBefore = VisibleSecurityOptionRows(list);
                scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                if (!ControlTestSupport.WaitUntil(() =>
                {
                    AutomationElement? realized = FindSecurityOptionRow(list, caption);
                    double current = scroll.VerticalScrollPercent.ValueOrDefault;
                    return realized is not null ||
                        VisibleSecurityOptionRows(list) != visibleBefore ||
                        (double.IsFinite(current) && current > before + 0.001);
                }, TimeSpan.FromMilliseconds(500)))
                {
                    return false;
                }
            }
        }
        catch (Exception)
        {
            return false;
        }

        return false;
    }

    private static AutomationElement? FindSecurityOptionRow(AutomationElement list, string caption)
    {
        if (list.Patterns.Grid.IsSupported != true)
        {
            return null;
        }

        var grid = list.Patterns.Grid.Pattern;
        foreach (AutomationElement row in list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)))
        {
            try
            {
                if (row.Patterns.GridItem.IsSupported != true)
                {
                    continue;
                }

                int rowIndex = row.Patterns.GridItem.Pattern.Row.Value;
                AutomationElement? label = grid.GetItem(rowIndex, 0);
                if (label?.Patterns.GridItem.IsSupported == true &&
                    label.Patterns.GridItem.Pattern.Row.Value == rowIndex &&
                    string.Equals(label.Name, caption, StringComparison.Ordinal))
                {
                    return row;
                }
            }
            catch (Exception)
            {
                // ItemsRepeater can recycle a row between its GridItem and first-cell reads.
            }
        }

        return null;
    }

    private static string VisibleSecurityOptionRows(AutomationElement list)
    {
        if (list.Patterns.Grid.IsSupported != true)
        {
            return string.Empty;
        }

        var grid = list.Patterns.Grid.Pattern;
        var visible = new SortedDictionary<int, string>();
        foreach (AutomationElement row in list.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem)))
        {
            try
            {
                if (row.Patterns.GridItem.IsSupported != true)
                {
                    continue;
                }

                int rowIndex = row.Patterns.GridItem.Pattern.Row.Value;
                AutomationElement? label = grid.GetItem(rowIndex, 0);
                if (label is not null && label.Patterns.GridItem.IsSupported &&
                    label.Patterns.GridItem.Pattern.Row.Value == rowIndex)
                {
                    visible[rowIndex] = label.Name ?? string.Empty;
                }
            }
            catch (Exception)
            {
                // Recycled rows are sampled again after the viewport has moved.
            }
        }

        return string.Join("\u001F", visible.Select(pair => $"{pair.Key}:{pair.Value}"));
    }

    private int SecurityOptionsGridRowCount()
    {
        AutomationElement? list = Session.Find(ListId);
        return list?.Patterns.Grid.PatternOrDefault?.RowCount.ValueOrDefault ?? -1;
    }

    internal IReadOnlyList<string> DialogComboNames(string automationId)
    {
        AutomationElement? combo = FindDialog(automationId, TimeSpan.FromSeconds(3));
        if (combo is null)
        {
            return [];
        }

        try
        {
            if (combo.Patterns.ExpandCollapse.IsSupported)
            {
                combo.Patterns.ExpandCollapse.Pattern.Expand();
            }

            return combo.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .Select(item => item.Name ?? string.Empty)
                .Where(name => name.Length > 0)
                .ToArray();
        }
        catch (Exception)
        {
            return [];
        }
    }

    internal IReadOnlyList<string> DialogListItems(string automationId)
    {
        AutomationElement? list = FindDialog(automationId, TimeSpan.FromSeconds(3));
        return list?.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .Select(item => item.Name ?? string.Empty)
            .Where(name => name.Length > 0)
            .ToArray() ?? [];
    }
}
