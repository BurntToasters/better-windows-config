using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinRT.Interop;

namespace Bwc.UI.Dialogs;

/// <summary>The texts of a <see cref="ComputerChooserDialog"/>. The labels can have access keys.</summary>
public sealed record ComputerChooserTexts(
    string Title,
    string Prompt,
    string Local,
    string Another,
    string Computer,
    string Browse,
    string Accept,
    string Cancel,
    string NameRequired,
    string NameInvalid);

/// <summary>Chooses this computer or a named one, with the system computer picker as an aid for the name.</summary>
public sealed class ComputerChooserDialog : ClassicDialog
{
    private const int BrowseCommand = 3;
    private readonly string _prefix;
    private readonly ComputerChooserTexts _texts;
    private readonly RadioButton _local;
    private readonly RadioButton _another;
    private readonly TextBox _computerName;
    private readonly TextBlock _validationError;

    /// <summary>The prefix starts the automation id of every control, for example "ServicesConnect".</summary>
    public ComputerChooserDialog(string prefix, ComputerChooserTexts texts)
        : base(CreateTemplate(prefix, texts))
    {
        _prefix = prefix;
        _texts = texts;
        _local = RequireControl<RadioButton>(prefix + "Local");
        _another = RequireControl<RadioButton>(prefix + "Another");
        _computerName = RequireControl<TextBox>(prefix + "Computer");
        _validationError = RequireControl<TextBlock>(prefix + "ValidationError");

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

    /// <summary>Null means this computer. Otherwise it is the name that the user accepted.</summary>
    public string? ComputerName { get; private set; }

    protected override void OnDialogLoaded()
    {
        _validationError.Visibility = Visibility.Collapsed;
        if (_another.IsChecked == true)
        {
            _ = _computerName.Focus(FocusState.Programmatic);
            _computerName.SelectAll();
        }
        else
        {
            _ = _local.Focus(FocusState.Programmatic);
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
            _ = _computerName.Focus(FocusState.Programmatic);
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
        RequireControl<Button>(_prefix + "Browse").IsEnabled = enabled;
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

    private string? ValidateComputerName(string name)
    {
        if (name.Length == 0)
        {
            return _texts.NameRequired;
        }

        if (name.Length > 255 || name.Any(char.IsControl))
        {
            return _texts.NameInvalid;
        }

        string host = name.StartsWith(@"\\", StringComparison.Ordinal) ? name[2..] : name;
        if (host.Length == 0
            || host.Contains('\\')
            || host.Contains('/')
            || !host.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '.' or '-' or '_' or ':' or '[' or ']'))
        {
            return _texts.NameInvalid;
        }

        return null;
    }

    private static ClassicDialogDefinition CreateTemplate(string prefix, ComputerChooserTexts texts) => new(
        texts.Title,
        prefix + " dialog",
        300,
        116,
        [
            new ClassicControlDefinition(ClassicControlKind.Label, 0, prefix + "Prompt", texts.Prompt, 8, 8, 284, 10),
            new ClassicControlDefinition(ClassicControlKind.RadioButton, 101, prefix + "Local", texts.Local, 12, 28, 110, 12)
            {
                TabStop = true,
                Checked = true,
            },
            new ClassicControlDefinition(ClassicControlKind.RadioButton, 102, prefix + "Another", texts.Another, 12, 45, 160, 12)
            {
                TabStop = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Label, 0, prefix + "ComputerLabel", texts.Computer, 22, 64, 86, 10),
            new ClassicControlDefinition(
                ClassicControlKind.Edit,
                103,
                prefix + "Computer",
                texts.Computer,
                110,
                61,
                132,
                15)
            {
                TabStop = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Button, BrowseCommand, prefix + "Browse", texts.Browse, 248, 61, 46, 16)
            {
                TabStop = true,
                Disabled = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Label, 0, prefix + "ValidationError", " ", 12, 82, 282, 10),
            new ClassicControlDefinition(ClassicControlKind.Button, 1, "DialogPrimary", texts.Accept, 188, 96, 50, 14)
            {
                TabStop = true,
                IsDefault = true,
            },
            new ClassicControlDefinition(ClassicControlKind.Button, 2, "DialogSecondary", texts.Cancel, 244, 96, 50, 14)
            {
                TabStop = true,
            },
        ])
    {
        FontFace = ClassicDialogMetrics.TemplateFontFace,
        FontPointSize = 8,
    };
}
