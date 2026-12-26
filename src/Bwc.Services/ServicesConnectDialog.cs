using Bwc.Core;
using Bwc.UI.Dialogs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Bwc.Services;

/// <summary>Chooses local SCM or a named computer, with the system computer picker as a typed-name aid.</summary>
internal sealed class ServicesConnectDialog : ClassicDialog
{
    private const int BrowseCommand = 3;
    private readonly RadioButton _local;
    private readonly RadioButton _another;
    private readonly TextBox _computerName;
    private readonly TextBlock _validationError;

    internal ServicesConnectDialog()
        : base(CreateTemplate())
    {
        _local = RequireControl<RadioButton>("ServicesConnectLocal");
        _another = RequireControl<RadioButton>("ServicesConnectAnother");
        _computerName = RequireControl<TextBox>("ServicesConnectComputer");
        _validationError = RequireControl<TextBlock>("ServicesConnectValidationError");

#if BWC_E2E
        if (SeededTarget is { } target)
        {
            _another.IsChecked = true;
            _computerName.Text = target;
        }
#endif

        _local.Checked += OnChoiceChanged;
        _another.Checked += OnChoiceChanged;
        UpdateInputAvailability();
        ComputerName = null;
    }

#if BWC_E2E
    /// <summary>The computer of a test. The box starts with it, and Browse gives it instead of the system picker.</summary>
    private static string? SeededTarget =>
        Environment.GetEnvironmentVariable("BWC_E2E_CONNECT_TARGET") is { } name && !string.IsNullOrWhiteSpace(name) ? name.Trim() : null;
#endif

    /// <summary>Null selects Local; otherwise this is the explicit target accepted by the user.</summary>
    internal string? ComputerName { get; private set; }

    protected override void OnDialogLoaded()
    {
        _validationError.Visibility = Visibility.Collapsed;
        if (_another.IsChecked == true)
        {
            _ = _computerName.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            _computerName.SelectAll();
        }
        else
        {
            _ = _local.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        }
    }

    protected override void OnCommand(int id, string automationId)
    {
        if (id == BrowseCommand)
        {
            BrowseForComputer();
            return;
        }

        base.OnCommand(id, automationId);
    }

    protected override bool TryAccept()
    {
        _validationError.Visibility = Visibility.Collapsed;
        if (_local.IsChecked == true)
        {
            ComputerName = null;
            return true;
        }

        string candidate = (_computerName.Text ?? string.Empty).Trim();
        string? error = ValidateComputerName(candidate);
        if (error is not null)
        {
            _validationError.Text = error;
            AutomationProperties.SetName(_validationError, error);
            _validationError.Visibility = Visibility.Visible;
            _ = _computerName.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            _computerName.SelectAll();
            return false;
        }

        ComputerName = candidate;
        return true;
    }

    private void OnChoiceChanged(object sender, RoutedEventArgs args)
    {
        _validationError.Visibility = Visibility.Collapsed;
        UpdateInputAvailability();
    }

    private void UpdateInputAvailability()
    {
        bool enabled = _another.IsChecked == true;
        _computerName.IsEnabled = enabled;
        RequireControl<Button>("ServicesConnectBrowse").IsEnabled = enabled;
    }

    private void BrowseForComputer()
    {
        if (_another.IsChecked != true)
        {
            return;
        }

#if BWC_E2E
        if (SeededTarget is { } target)
        {
            _computerName.Text = target;
            return;
        }
#endif

        ComputerPicker.Outcome outcome = ComputerPicker.Show(WindowNative.GetWindowHandle(this), out string? computerName);
        if (outcome == ComputerPicker.Outcome.Selected && !string.IsNullOrWhiteSpace(computerName))
        {
            _computerName.Text = computerName;
            _validationError.Visibility = Visibility.Collapsed;
        }
        // Cancelled leaves the typed value intact. Unavailable leaves it editable as a manual fallback.
    }

    private static string? ValidateComputerName(string name)
    {
        if (name.Length == 0)
        {
            return ServicesConnectStrings.Get("ServicesConnectNameRequired");
        }

        if (name.Length > 255 || name.Any(char.IsControl))
        {
            return ServicesConnectStrings.Get("ServicesConnectNameInvalid");
        }

        string host = name.StartsWith(@"\\", StringComparison.Ordinal) ? name[2..] : name;
        if (host.Length == 0
            || host.Contains('\\')
            || host.Contains('/')
            || !host.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '.' or '-' or '_' or ':' or '[' or ']'))
        {
            return ServicesConnectStrings.Get("ServicesConnectNameInvalid");
        }

        return null;
    }

    private static ClassicDialogDefinition CreateTemplate() => new(
        ServicesConnectStrings.Get("ServicesConnectDialogTitle"),
        "Services Connect dialog",
        300,
        116,
        [
            new ClassicControlDefinition(ClassicControlKind.Label, 0, "ServicesConnectPrompt", ServicesConnectStrings.Get("ServicesConnectPrompt"), 8, 8, 284, 10),
            new ClassicControlDefinition(ClassicControlKind.RadioButton, 101, "ServicesConnectLocal", ServicesConnectStrings.Get("ServicesConnectLocal"), 12, 28, 110, 12)
            {
                TabStop = true,
                Checked = true,
            },
            new ClassicControlDefinition(ClassicControlKind.RadioButton, 102, "ServicesConnectAnother", ServicesConnectStrings.Get("ServicesConnectAnother"), 12, 45, 160, 12)
            {
                TabStop = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Label, 0, "ServicesConnectComputerLabel", ServicesConnectStrings.Get("ServicesConnectComputerLabel"), 22, 64, 86, 10),
            new ClassicControlDefinition(
                ClassicControlKind.Edit,
                103,
                "ServicesConnectComputer",
                ServicesConnectStrings.Get("ServicesConnectComputerLabel"),
                110,
                61,
                132,
                15)
            {
                TabStop = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Button, BrowseCommand, "ServicesConnectBrowse", ServicesConnectStrings.Get("ServicesConnectBrowse"), 248, 61, 46, 16)
            {
                TabStop = true,
                Disabled = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Label, 0, "ServicesConnectValidationError", " ", 12, 82, 282, 10),
            new ClassicControlDefinition(ClassicControlKind.Button, 1, "DialogPrimary", ServicesConnectStrings.Get("ServicesConnectAccept"), 188, 96, 50, 14)
            {
                TabStop = true,
                IsDefault = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Button, 2, "DialogSecondary", ServicesConnectStrings.Get("ServicesConnectCancel"), 244, 96, 50, 14)
            {
                TabStop = true,
            },
        ])
    {
        FontFace = ClassicDialogMetrics.TemplateFontFace,
        FontPointSize = 8,
    };
}

internal static class ServicesConnectStrings
{
    private const string ResourceMap = ServicesStrings.ResourceMap;

    internal static string Get(string key) =>
        Bwc.UI.ResourceStrings.GetOrKey(ResourceMap, key, "Services connect", Log.Warn);
}
