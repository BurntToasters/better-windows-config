using Bwc.SecurityPolicy;
using Bwc.SecurityPolicy.PublicKey;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;

namespace Bwc.Secpol;

/// <summary>Shows every captured auto-enrollment value from one Public Key Policies row.</summary>
internal sealed class SecpolPublicKeyAutoEnrollmentPropertiesSheet : ClassicDialog
{
    private const string ValuesAutomationId = "SecpolPublicKeyAutoEnrollmentValues";

    private static readonly AutoEnrollmentField[] FieldOrder =
    [
        new(PublicKeyPolicyProvider.AutoEnrollmentPolicyStateEntryId, "AutoEnrollmentPropertiesPolicyState", "policy-state"),
        new(PublicKeyPolicyProvider.AutoEnrollmentManageMyStoreEntryId, "AutoEnrollmentPropertiesManageMyStore", "my-store-management"),
        new(PublicKeyPolicyProvider.AutoEnrollmentTemplateCheckEntryId, "AutoEnrollmentPropertiesTemplateCheck", "template-check"),
        new(PublicKeyPolicyProvider.AutoEnrollmentExpirationPercentageEntryId, "AutoEnrollmentPropertiesExpirationPercentage", "expiry-percentage"),
        new(PublicKeyPolicyProvider.AutoEnrollmentStoreNamesEntryId, "AutoEnrollmentPropertiesStoreNames", "store-names"),
        new(PublicKeyPolicyProvider.AutoEnrollmentBalloonNotificationsEntryId, "AutoEnrollmentPropertiesBalloonNotifications", "balloon-notifications"),
    ];

    private readonly ListBox _values;

    internal SecpolPublicKeyAutoEnrollmentPropertiesSheet(SecurityPolicyFamilySnapshot snapshot)
        : base(CreateDefinition())
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Family != SecurityPolicyFamily.PublicKey)
        {
            throw new ArgumentException("Auto-enrollment Properties requires a Public Key snapshot.", nameof(snapshot));
        }

        _values = RequireControl<ListBox>(ValuesAutomationId);
        _values.SelectionMode = SelectionMode.Single;
        Populate(snapshot);
    }

    private void Populate(SecurityPolicyFamilySnapshot snapshot)
    {
        _values.Items.Clear();
        foreach (AutoEnrollmentField field in FieldOrder)
        {
            SecurityPolicyEntryReadOutcome? outcome = snapshot.Entries.FirstOrDefault(item =>
                string.Equals(item.EntryId, field.EntryId, StringComparison.Ordinal));
            string caption = PublicKeyStrings.Get(field.ResourceKey);
            string configured = FormatConfigured(outcome);
            string effective = FormatEffective(outcome);
            _values.Items.Add(CreateFieldItem(field, caption, configured, effective));
        }
    }

    private ListBoxItem CreateFieldItem(
        AutoEnrollmentField field,
        string caption,
        string configured,
        string effective)
    {
        var content = new StackPanel
        {
            Spacing = 3,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        TextBlock captionText = ClassicListRow.Cell(_values, caption);
        captionText.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(captionText, "SecpolPublicKeyAutoEnrollmentCaption_" + field.Suffix);
        AutomationProperties.SetName(captionText, caption);
        content.Children.Add(captionText);

        var values = new Grid
        {
            ColumnSpacing = 12,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TextBlock configuredValue = CreateValueText(
            "SecpolPublicKeyAutoEnrollmentConfigured_" + field.Suffix,
            PublicKeyStrings.Format("AutoEnrollmentConfiguredValueFormat", configured));
        TextBlock effectiveValue = CreateValueText(
            "SecpolPublicKeyAutoEnrollmentEffective_" + field.Suffix,
            PublicKeyStrings.Format("AutoEnrollmentEffectiveValueFormat", effective));
        Grid.SetColumn(configuredValue, 0);
        Grid.SetColumn(effectiveValue, 1);
        values.Children.Add(configuredValue);
        values.Children.Add(effectiveValue);
        content.Children.Add(values);

        var item = new ListBoxItem
        {
            Content = content,
            Padding = new Thickness(5, 4, 5, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = true,
        };
        AutomationProperties.SetAutomationId(item, "SecpolPublicKeyAutoEnrollmentField_" + field.Suffix);
        AutomationProperties.SetName(item, PublicKeyStrings.Format(
            "AutoEnrollmentFieldAccessibilityFormat",
            caption,
            PublicKeyStrings.Format("AutoEnrollmentConfiguredValueFormat", configured),
            PublicKeyStrings.Format("AutoEnrollmentEffectiveValueFormat", effective)));
        return item;
    }

    private TextBlock CreateValueText(string automationId, string text)
    {
        TextBlock value = ClassicListRow.Cell(_values, text);
        value.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetAutomationId(value, automationId);
        AutomationProperties.SetName(value, text);
        return value;
    }

    private static string FormatConfigured(SecurityPolicyEntryReadOutcome? outcome)
    {
        if (outcome is null)
        {
            return SecpolStrings.Get("Unknown");
        }

        if (outcome.Entry is null)
        {
            return SecpolValueFormatter.EntryStatus(outcome.Status);
        }

        SecurityPolicyConfiguredValue configured = outcome.Entry.Configured;
        if (outcome.EntryId == PublicKeyPolicyProvider.AutoEnrollmentPolicyStateEntryId &&
            configured.Status == SecurityPolicyConfiguredValueStatus.Configured && configured.Value is SecurityPolicyEnumValue choice)
        {
            return FormatPolicyState(choice.ValueId);
        }

        string formatted = SecpolValueFormatter.Configured(configured, SecurityPolicyFamily.PublicKey, outcome.EntryId);
        return outcome.EntryId == PublicKeyPolicyProvider.AutoEnrollmentExpirationPercentageEntryId &&
            configured.Status == SecurityPolicyConfiguredValueStatus.Configured && configured.Value is SecurityPolicyIntegerValue
            ? formatted + "%"
            : formatted;
    }

    private static string FormatEffective(SecurityPolicyEntryReadOutcome? outcome)
    {
        if (outcome is null)
        {
            return SecpolStrings.Get("Unknown");
        }

        if (outcome.Entry is null)
        {
            return SecpolValueFormatter.EntryStatus(outcome.Status);
        }

        SecurityPolicyEffectiveValue effective = outcome.Entry.Effective;
        if (outcome.EntryId == PublicKeyPolicyProvider.AutoEnrollmentPolicyStateEntryId &&
            effective.Availability == SecurityPolicyEffectiveValueAvailability.Available && effective.Value is SecurityPolicyEnumValue choice)
        {
            return FormatPolicyState(choice.ValueId);
        }

        string formatted = SecpolValueFormatter.Effective(effective, SecurityPolicyFamily.PublicKey, outcome.EntryId);
        return outcome.EntryId == PublicKeyPolicyProvider.AutoEnrollmentExpirationPercentageEntryId &&
            effective.Availability == SecurityPolicyEffectiveValueAvailability.Available && effective.Value is SecurityPolicyIntegerValue
            ? formatted + "%"
            : formatted;
    }

    private static string FormatPolicyState(string valueId) => valueId switch
    {
        "not-configured" => SecpolStrings.Get("NotConfigured"),
        "enabled" => PublicKeyStrings.Get("AutoEnrollmentStateEnabled"),
        "disabled" => PublicKeyStrings.Get("AutoEnrollmentStateDisabled"),
        _ => valueId,
    };

    private static ClassicDialogDefinition CreateDefinition()
    {
        var controls = new List<ClassicControlDefinition>
        {
            Label(6601, "SecpolPublicKeyAutoEnrollmentConfiguredHeader", PublicKeyStrings.Get("AutoEnrollmentConfigured"), 14, 8, 228, 14),
            Label(6602, "SecpolPublicKeyAutoEnrollmentEffectiveHeader", PublicKeyStrings.Get("AutoEnrollmentEffective"), 267, 8, 228, 14),
            new(ClassicControlKind.ListBox, 6603, ValuesAutomationId, PublicKeyStrings.Get("AutoEnrollmentPropertiesListName"), 7, 25, 506, 318)
            {
                MultiSelect = false,
                TabStop = true,
            },
            Button(1, "SecpolPublicKeyAutoEnrollmentOk", PublicKeyStrings.Get("AutoEnrollmentPropertiesOk"), 399, 355, 52, isDefault: true),
            Button(2, "SecpolPublicKeyAutoEnrollmentCancel", PublicKeyStrings.Get("AutoEnrollmentPropertiesCancel"), 455, 355, 58),
        };

        return new ClassicDialogDefinition(
            PublicKeyStrings.Get("AutoEnrollmentPropertiesCaption"),
            "BWC Public Key auto-enrollment Properties",
            520,
            382,
            controls)
        {
            FontFace = ClassicDialogMetrics.TemplateFontFace,
            FontPointSize = 8,
        };
    }

    private static ClassicControlDefinition Label(int id, string automationId, string text, int x, int y, int width, int height) =>
        new(ClassicControlKind.Label, id, automationId, text, x, y, width, height);

    private static ClassicControlDefinition Button(
        int id, string automationId, string text, int x, int y, int width, bool isDefault = false) =>
        new(ClassicControlKind.Button, id, automationId, text, x, y, width, 14)
        {
            IsDefault = isDefault,
            TabStop = true,
        };

    private sealed record AutoEnrollmentField(string EntryId, string ResourceKey, string Suffix);
}
