using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// Owns the controls in one classic dialog surface: their template order, automation lookup,
/// mnemonics, layout, and radio-button group. A property sheet can give each page its own surface.
/// </summary>
internal sealed class ClassicDialogSurface : Canvas
{
    /// <summary>The glyph (13 DIP) and its 4 DIP gap, the space a check or radio label does not get.</summary>
    private const double GlyphAdvanceDip = 17;

    private readonly List<ClassicHostedControl> _controls = [];
    private readonly Dictionary<string, ClassicHostedControl> _byAutomationId = new(StringComparer.Ordinal);
    private readonly Dictionary<char, string> _mnemonics = [];
    private readonly ResourceDictionary _styles;
    private readonly ClassicFontSpec _font;
    private readonly string _radioGroup;
    private readonly Action<int, string> _onCommand;
    private Dictionary<Control, bool>? _enabledStates;

    internal ClassicDialogSurface(
        ResourceDictionary styles,
        ClassicFontSpec font,
        Action<int, string> onCommand,
        string radioGroup = ClassicControlFactory.DefaultRadioGroupName)
    {
        ArgumentNullException.ThrowIfNull(styles);
        ArgumentException.ThrowIfNullOrEmpty(radioGroup);
        ArgumentNullException.ThrowIfNull(onCommand);

        _styles = styles;
        _font = font;
        _onCommand = onCommand;
        _radioGroup = radioGroup;
        Background = BwcBrushes.Face;
    }

    /// <summary>Controls in their template order.</summary>
    internal IReadOnlyList<ClassicHostedControl> Controls => _controls;

    internal void SetControlsEnabled(bool enabled)
    {
        if (!enabled)
        {
            if (_enabledStates is not null)
            {
                return;
            }

            _enabledStates = new Dictionary<Control, bool>();
            foreach (ClassicHostedControl hosted in _controls)
            {
                if (hosted.Element is Control control)
                {
                    _enabledStates.Add(control, control.IsEnabled);
                    control.IsEnabled = false;
                }
            }

            return;
        }

        if (_enabledStates is null)
        {
            return;
        }

        foreach ((Control control, bool wasEnabled) in _enabledStates)
        {
            control.IsEnabled = wasEnabled;
        }

        _enabledStates = null;
    }

    internal bool ContainsAutomationId(string automationId) => _byAutomationId.ContainsKey(automationId);

    internal bool ContainsMnemonic(char letter) => _mnemonics.ContainsKey(letter);

    /// <summary>Creates and registers a control; the caller chooses where to place its element.</summary>
    internal ClassicHostedControl AddHosted(ClassicControlDefinition definition)
    {
        ValidateDefinition(definition);

        // A literal control (text from an ADML template) keeps its ampersands, has no access key, and is not checked
        // against the other controls' mnemonics.
        ClassicMnemonicText? mnemonic = !IsMnemonicKind(definition.Kind)
            ? null
            : definition.LiteralText ? ClassicMnemonicText.Literal(definition.Text) : new ClassicMnemonicText(definition.Text);
        if (mnemonic?.Mnemonic is char letter)
        {
            if (_mnemonics.TryGetValue(letter, out string? existing))
            {
                throw new InvalidOperationException(
                    $"The mnemonic '{letter}' is used by both '{existing}' and '{definition.AutomationId}'.");
            }

            _mnemonics[letter] = definition.AutomationId;
        }

        ClassicHostedControl hosted = ClassicControlFactory.Create(
            definition, mnemonic, _styles, _font, _radioGroup, _onCommand);
        hosted.Index = _controls.Count;
        _controls.Add(hosted);
        _byAutomationId[definition.AutomationId] = hosted;
        return hosted;
    }

    /// <summary>Returns the control with this automation id, or null when this surface has none.</summary>
    internal T? FindControl<T>(string automationId)
        where T : class =>
        _byAutomationId.TryGetValue(automationId, out ClassicHostedControl? hosted) ? hosted.Element as T : null;

    /// <summary>Looks up an access key only in this surface.</summary>
    internal bool TryGetMnemonic(char letter, out ClassicHostedControl? hosted)
    {
        if (_mnemonics.TryGetValue(letter, out string? automationId) &&
            _byAutomationId.TryGetValue(automationId, out hosted))
        {
            return true;
        }

        hosted = null;
        return false;
    }

    /// <summary>Returns the hosted control that contains the focused element, if any.</summary>
    internal ClassicHostedControl? FindFocused(object? focused) =>
        _controls.FirstOrDefault(hosted => hosted.OwnsFocus(focused));

    /// <summary>The enabled tab stops in template order.</summary>
    internal List<ClassicHostedControl> TabStops() =>
        _controls.Where(hosted => hosted.Definition.TabStop && hosted.Element is not Control { IsEnabled: false }).ToList();

    /// <summary>Places controls at their template rectangles.</summary>
    internal void LayoutTemplate(ClassicDialogMetrics metrics)
    {
        double scale = metrics.Scale;
        foreach (ClassicHostedControl hosted in _controls)
        {
            ClassicControlDefinition definition = hosted.Definition;
            int left = metrics.ToPixelsX(definition.X);
            int right = metrics.ToPixelsX(definition.X + definition.Cx);
            int top = metrics.ToPixelsY(definition.Y);
            int bottom = metrics.ToPixelsY(definition.Y + definition.Cy);

            Canvas.SetLeft(hosted.Element, left / scale);
            Canvas.SetTop(hosted.Element, top / scale);
            double width = (right - left) / scale;
            double height = (bottom - top) / scale;
            if (hosted.Element is ClassicFrame frame)
            {
                frame.Arrange(width, height, metrics.BaseY / scale, metrics.ToDipX(6), 1.0 / scale);
            }
            else if (hosted.Element is FrameworkElement element)
            {
                element.Width = width;
                element.Height = height;
            }

            // A check box or radio label stays inside the control: the glyph and its 4 DIP gap take the left part.
            if (hosted.TextView is { } view &&
                (hosted.Element is ClassicCheckBox || hosted.Element is ClassicRadioButton))
            {
                view.Width = Math.Max(0, width - GlyphAdvanceDip);
                view.TextTrimming = TextTrimming.CharacterEllipsis;
            }
        }
    }

    /// <summary>Shows or hides every access-key underline in this surface.</summary>
    internal void RenderMnemonics(bool cue)
    {
        foreach (ClassicHostedControl hosted in _controls)
        {
            hosted.RenderMnemonic(cue);
        }
    }

    private static void ValidateDefinition(ClassicControlDefinition definition)
    {
        ArgumentException.ThrowIfNullOrEmpty(definition.AutomationId);
        ArgumentNullException.ThrowIfNull(definition.Text);

        if (definition.Cx < 0 || definition.Cy < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(definition), "A control needs a non-negative size.");
        }
    }

    private static bool IsMnemonicKind(ClassicControlKind kind) =>
        kind is ClassicControlKind.Label or ClassicControlKind.Button or ClassicControlKind.CheckBox or
            ClassicControlKind.RadioButton;
}
