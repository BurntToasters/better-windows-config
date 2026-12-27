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
    private Dictionary<Control, bool>? _held;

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

    /// <summary>
    /// Holds the controls: each one is disabled, and its state is remembered as the state to restore. A request made
    /// while the controls are held (<see cref="TrySetEnabled"/>) replaces the remembered state.
    /// </summary>
    internal void SetControlsEnabled(bool enabled)
    {
        if (!enabled)
        {
            if (_held is not null)
            {
                return;
            }

            _held = new Dictionary<Control, bool>();
            foreach (ClassicHostedControl hosted in _controls)
            {
                if (hosted.Element is Control control)
                {
                    _held.Add(control, control.IsEnabled);
                    control.IsEnabled = false;
                }
            }

            return;
        }

        if (_held is null)
        {
            return;
        }

        foreach ((Control control, bool requested) in _held)
        {
            // A control that is enabled now was enabled while the surface was held. That change is kept, not overwritten.
            if (!control.IsEnabled)
            {
                control.IsEnabled = requested;
            }
        }

        _held = null;
    }

    /// <summary>
    /// Sets the enabled state of one control. While the surface is held, the request is remembered and applied when the
    /// controls are released, so the restore does not undo it. Returns false when this surface has no such control.
    /// </summary>
    internal bool TrySetEnabled(string automationId, bool enabled)
    {
        if (!_byAutomationId.TryGetValue(automationId, out ClassicHostedControl? hosted))
        {
            return false;
        }

        if (hosted.Element is not Control control)
        {
            throw new InvalidOperationException($"The control '{automationId}' has no enabled state.");
        }

        if (_held is not null && _held.ContainsKey(control))
        {
            _held[control] = enabled;
            return true;
        }

        control.IsEnabled = enabled;
        return true;
    }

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
            definition, mnemonic, _styles, _font, _radioGroup + definition.RadioGroup, _onCommand);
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

    /// <summary>The tab stops in template order: the controls that take part in the tab order.</summary>
    internal List<ClassicHostedControl> TabStops()
    {
        return _controls
            .Where(hosted => IsAutoRadio(hosted) ? ReferenceEquals(hosted, RadioTabStop(hosted)) : hosted.Definition.TabStop && TakesPart(hosted))
            .ToList();
    }

    /// <summary>
    /// The one tab stop of the group of a radio button. Windows gives an automatic radio button WS_TABSTOP when it is
    /// selected and takes it away when it is not, so the flags of the template are only the state at the start. With
    /// nothing selected the first button is the stop.
    /// </summary>
    private ClassicHostedControl? RadioTabStop(ClassicHostedControl member)
    {
        List<ClassicHostedControl> group = RadioGroup(member);
        return group.FirstOrDefault(hosted => hosted.Element is RadioButton { IsChecked: true }) ?? group.FirstOrDefault();
    }

    /// <summary>
    /// The radio button that an arrow key selects, around the ends of the group. Null when the control is not in a group
    /// whose tab stop follows the selection.
    /// </summary>
    internal ClassicHostedControl? NextRadio(ClassicHostedControl current, bool backward)
    {
        List<ClassicHostedControl> group = RadioGroup(current);
        int index = group.IndexOf(current);
        return index < 0 ? null : group[(index + (backward ? -1 : 1) + group.Count) % group.Count];
    }

    private List<ClassicHostedControl> RadioGroup(ClassicHostedControl member) =>
        _controls.Where(hosted => hosted.Definition.RadioGroup == member.Definition.RadioGroup && IsAutoRadio(hosted) && TakesPart(hosted)).ToList();

    /// <summary>
    /// True for a radio button whose tab stop follows the selection. A template that declares each of its radio buttons as a
    /// tab stop keeps that order.
    /// </summary>
    private bool IsAutoRadio(ClassicHostedControl hosted) =>
        hosted.Definition.Kind == ClassicControlKind.RadioButton &&
        _controls.Any(other => other.Definition is { Kind: ClassicControlKind.RadioButton, TabStop: false });

    /// <summary>
    /// True when the control takes part in the tab order and in access keys: the control and this surface are visible,
    /// and the control is enabled. A collapsed control is skipped, so focus cannot stick on one the user cannot see.
    /// </summary>
    internal bool TakesPart(ClassicHostedControl hosted) =>
        Visibility == Visibility.Visible &&
        hosted.Element.Visibility == Visibility.Visible &&
        hosted.Element is not Control { IsEnabled: false };

    /// <summary>Places controls at their template rectangles.</summary>
    /// <param name="metrics">The pixels of a dialog unit.</param>
    /// <param name="extraWidth">The width in DIP that controls with GrowsInWidth get.</param>
    /// <param name="extraHeight">The height in DIP that controls with GrowsInHeight get.</param>
    internal void LayoutTemplate(ClassicDialogMetrics metrics, double extraWidth = 0, double extraHeight = 0)
    {
        double scale = metrics.Scale;
        extraWidth = Math.Floor(extraWidth * scale) / scale;
        extraHeight = Math.Floor(extraHeight * scale) / scale;
        int growthBottom = _controls.Where(hosted => hosted.Definition is { GrowsInHeight: true, Kind: not ClassicControlKind.GroupBox })
            .Select(hosted => hosted.Definition.Y + hosted.Definition.Cy)
            .DefaultIfEmpty(int.MaxValue)
            .Min();
        foreach (ClassicHostedControl hosted in _controls)
        {
            ClassicControlDefinition definition = hosted.Definition;
            int left = metrics.ToPixelsX(definition.X);
            int right = metrics.ToPixelsX(definition.X + definition.Cx);
            int top = metrics.ToPixelsY(definition.Y);
            int bottom = metrics.ToPixelsY(definition.Y + definition.Cy);

            Canvas.SetLeft(hosted.Element, left / scale);
            Canvas.SetTop(hosted.Element, (top / scale) + (definition.Y >= growthBottom ? extraHeight : 0));
            double width = ((right - left) / scale) + (definition.GrowsInWidth ? extraWidth : 0);
            double height = ((bottom - top) / scale) + (definition.GrowsInHeight ? extraHeight : 0);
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
