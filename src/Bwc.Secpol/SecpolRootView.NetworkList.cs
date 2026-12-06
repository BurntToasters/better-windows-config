using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.NetworkList;
using Bwc.UI.Console.List;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.Secpol;

public sealed partial class SecpolRootView
{
    private readonly ConsoleList _networkListPolicyList = new();
    private readonly Grid _networkListPolicyPanel = new();
    private readonly RowDefinition _networkListPolicyRow = new() { Height = new GridLength(0) };
    private readonly TextBlock _networkListPolicyTitle = new()
    {
        Margin = new Thickness(12, 8, 12, 2),
        FontSize = 14,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly TextBlock _networkListPolicyStatus = new()
    {
        Margin = new Thickness(12, 0, 12, 6),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
    };

    private void InitializeNetworkListPolicyView()
    {
        _networkListPolicyList.ListName = NetworkListStrings.Get("LocalPolicySectionTitle");
        _networkListPolicyList.MultiSelect = false;
        _networkListPolicyList.ItemNameFormatter = row => row.Tag is NetworkListLocalPolicyRecord record
            ? record.Key + "\\" + record.ValueName
            : row.Text;
        AutomationProperties.SetAutomationId(_networkListPolicyList, "SecpolNetworkListPolicy");
        _networkListPolicyList.GotFocus += (_, _) => _lastFocusedExportList = _networkListPolicyList;

        _networkListPolicyTitle.Text = NetworkListStrings.Get("LocalPolicySectionTitle");
        AutomationProperties.SetAutomationId(_networkListPolicyTitle, "SecpolNetworkListPolicyTitle");
        AutomationProperties.SetAutomationId(_networkListPolicyStatus, "SecpolNetworkListPolicyStatus");

        _networkListPolicyPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _networkListPolicyPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _networkListPolicyPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_networkListPolicyTitle, 0);
        Grid.SetRow(_networkListPolicyStatus, 1);
        Grid.SetRow(_networkListPolicyList, 2);
        _networkListPolicyPanel.Children.Add(_networkListPolicyTitle);
        _networkListPolicyPanel.Children.Add(_networkListPolicyStatus);
        _networkListPolicyPanel.Children.Add(_networkListPolicyList);
        _networkListPolicyPanel.Visibility = Visibility.Collapsed;
    }

    private void RenderNetworkListPolicy(SecurityPolicyFamilySnapshot snapshot)
    {
        NetworkListLocalPolicyInventory? inventory = NetworkListPolicyProvider.GetLocalPolicyInventory(snapshot);
        _networkListPolicyTitle.Text = NetworkListStrings.Get("LocalPolicySectionTitle");
        _networkListPolicyStatus.Text = NetworkListStrings.FormatLocalPolicyStatus(inventory);
        _networkListPolicyList.SetColumns(
        [
            new ConsoleListColumn("localPolicySource", NetworkListStrings.Get("LocalPolicySourceColumn"), 160),
            new ConsoleListColumn("localPolicyKey", NetworkListStrings.Get("LocalPolicyKeyColumn"), 420),
            new ConsoleListColumn("localPolicyValueName", NetworkListStrings.Get("LocalPolicyValueNameColumn"), 220),
            new ConsoleListColumn("localPolicyClassification", NetworkListStrings.Get("LocalPolicyClassificationColumn"), 130),
            new ConsoleListColumn("localPolicyRegistryType", NetworkListStrings.Get("LocalPolicyRegistryTypeColumn"), 150),
            new ConsoleListColumn("localPolicyStoredData", NetworkListStrings.Get("LocalPolicyStoredDataColumn"), 400),
        ]);

        IEnumerable<NetworkListLocalPolicyRecord> records = inventory is null
            ? []
            : inventory.DisplayedRecords;
        _networkListPolicyList.SetRows(records.Select(record => new ConsoleListRow(
            record.Source,
            record.Key,
            record.ValueName,
            Classification(record.Classification),
            record.RegistryTypeName + " (" + record.RegistryType.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
            record.StoredData)
        {
            Tag = record,
        }));

        _networkListPolicyRow.Height = new GridLength(1, GridUnitType.Star);
        _childListRow.Height = new GridLength(1, GridUnitType.Star);
        _networkListPolicyPanel.Visibility = Visibility.Visible;
        UpdatePropertiesCommandState();
    }

    private void HideNetworkListPolicy()
    {
        _networkListPolicyPanel.Visibility = Visibility.Collapsed;
        _networkListPolicyRow.Height = new GridLength(0);
        _childListRow.Height = new GridLength(1, GridUnitType.Star);
    }

    private static string Classification(NetworkListLocalPolicyRecordClassification value) => value switch
    {
        NetworkListLocalPolicyRecordClassification.Value => NetworkListStrings.Get("LocalPolicyValue"),
        NetworkListLocalPolicyRecordClassification.Directive => NetworkListStrings.Get("LocalPolicyDirective"),
        NetworkListLocalPolicyRecordClassification.Opaque => NetworkListStrings.Get("LocalPolicyOpaque"),
        _ => NetworkListStrings.Get("Unknown"),
    };
}
