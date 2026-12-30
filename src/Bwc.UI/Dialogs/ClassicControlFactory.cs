using System.Globalization;
using System.Security;
using Bwc.UI.Hex;
using Bwc.UI.Theme;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Bwc.UI.Dialogs;

/// <summary>A control created for a classic dialog, with the data the dialog needs to route input to it.</summary>
internal sealed class ClassicHostedControl
{
    internal ClassicHostedControl(
        ClassicControlDefinition definition,
        FrameworkElement element,
        ClassicMnemonicText? mnemonic,
        TextBlock? textView)
    {
        Definition = definition;
        Element = element;
        Mnemonic = mnemonic;
        TextView = textView;
    }

    /// <summary>The template row that produced this control.</summary>
    internal ClassicControlDefinition Definition { get; }

    /// <summary>The WinUI control.</summary>
    internal FrameworkElement Element { get; }

    /// <summary>The parsed text for labels, buttons, check boxes, and radio buttons; null otherwise.</summary>
    internal ClassicMnemonicText? Mnemonic { get; private set; }

    /// <summary>The text block that shows <see cref="Mnemonic"/>, or null for controls with no text.</summary>
    internal TextBlock? TextView { get; }

    /// <summary>Position in template order. Tab order and mnemonic fallbacks use it.</summary>
    internal int Index { get; set; }

    /// <summary>
    /// The element that takes keyboard focus for this control. It is <see cref="Element"/> unless the control focuses a
    /// part inside itself (the spin box text, the current grid cell).
    /// </summary>
    internal FrameworkElement FocusTarget => (Element as IClassicFocusHost)?.FocusTarget ?? Element;

    /// <summary>
    /// True when <paramref name="focused"/> is this control or something inside it. In a list box, a tree or a grid a row or
    /// a cell has the focus, and Tab must still know which control it leaves.
    /// </summary>
    internal bool OwnsFocus(object? focused)
    {
        for (DependencyObject? current = focused as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, Element))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Shows or hides the access-key underline. A text without an access key has nothing to underline and is left alone, so
    /// a text that the dialog set later is not replaced by the text of the template.
    /// </summary>
    internal void RenderMnemonic(bool cue)
    {
        if (Mnemonic?.Mnemonic is not null && TextView is not null)
        {
            Mnemonic.Render(TextView.Inlines, cue);
        }
    }

    /// <summary>
    /// Replaces a static text and its UI Automation name. The new text has no access key, and it is the text that is drawn
    /// from now on.
    /// </summary>
    internal void SetStaticText(string text)
    {
        if (Definition.Kind != ClassicControlKind.Label || TextView is null)
        {
            throw new InvalidOperationException($"'{Definition.AutomationId}' is not a static text.");
        }

        Mnemonic = ClassicMnemonicText.Literal(text);
        TextView.Text = text;
        AutomationProperties.SetName(Element, text);
    }
}

/// <summary>
/// Creates the WinUI control for one template row. Each control gets the classic style for its
/// kind, the template font, an automation id, and its name. Radio buttons in one surface share one
/// group, and check and radio buttons carry their mnemonic text.
/// </summary>
internal static class ClassicControlFactory
{
    internal const string DefaultRadioGroupName = "BwcClassicGroup";
    private const string TextControlThemeMinHeight = "TextControlThemeMinHeight";
    private const string TextControlThemeMinWidth = "TextControlThemeMinWidth";
    private const string TextControlBorderThemeThicknessFocused = "TextControlBorderThemeThicknessFocused";

    internal static ClassicHostedControl Create(
        ClassicControlDefinition definition,
        ClassicMnemonicText? mnemonic,
        ResourceDictionary styles,
        ClassicFontSpec font,
        string radioGroup,
        Action<int, string> onCommand)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(styles);
        ArgumentException.ThrowIfNullOrEmpty(radioGroup);
        ArgumentNullException.ThrowIfNull(onCommand);

        FrameworkElement element;
        TextBlock? textView = null;
        string name = definition.AccessibleName ?? mnemonic?.Plain ?? definition.Text;

        switch (definition.Kind)
        {
            case ClassicControlKind.Label:
                textView = TextFor(RequireText(mnemonic, definition), font, styles, "BwcClassicLabelStyle");
                textView.TextWrapping = definition.WrapText ? TextWrapping.Wrap : TextWrapping.NoWrap;
                element = definition.Disabled ? new ClassicDisabledText(textView) : textView;
                break;

            case ClassicControlKind.Button:
                textView = TextFor(RequireText(mnemonic, definition), font, styles, null);
                var button = new Button
                {
                    Content = textView,
                    Style = StyleOf(styles, definition.IsDefault ? "BwcClassicDefaultButtonStyle" : "BwcClassicButtonStyle"),
                    FontFamily = new FontFamily(font.Face),
                    FontSize = font.DipSize,
                    IsTabStop = definition.TabStop,
                };
                button.Click += (_, _) => onCommand(definition.Id, definition.AutomationId);
                element = button;
                break;

            case ClassicControlKind.Edit:
                element = CreateEdit(definition, font, styles);
                break;

            case ClassicControlKind.PasswordEdit:
                ArgumentException.ThrowIfNullOrEmpty(definition.Text);
                var password = new PasswordBox();
                RemoveThemeMinimum(password);
                password.Style = StyleOf(styles, "BwcClassicPasswordBoxStyle");
                CenterText(password, definition);
                password.Background = BwcBrushes.Window;
                password.FontFamily = new FontFamily(font.Face);
                password.FontSize = font.DipSize;
                password.PasswordChar = "\u25CF";
                password.PasswordRevealMode = PasswordRevealMode.Hidden;
                password.IsTabStop = definition.TabStop;
                element = password;
                break;

            case ClassicControlKind.CheckBox:
                textView = TextFor(RequireText(mnemonic, definition), font, styles, null);
                var check = new ClassicCheckBox
                {
                    Content = textView,
                    Style = StyleOf(styles, "BwcClassicCheckBoxStyle"),
                    FontFamily = new FontFamily(font.Face),
                    FontSize = font.DipSize,
                    IsChecked = definition.Checked,
                    IsTabStop = definition.TabStop,
                };
                element = check;
                break;

            case ClassicControlKind.RadioButton:
                textView = TextFor(RequireText(mnemonic, definition), font, styles, null);
                var radio = new ClassicRadioButton
                {
                    Content = textView,
                    GroupName = radioGroup,
                    Style = StyleOf(styles, "BwcClassicRadioButtonStyle"),
                    FontFamily = new FontFamily(font.Face),
                    FontSize = font.DipSize,
                    IsChecked = definition.Checked,
                    // WinUI gives focus, and the arrow keys of the group, only to a tab stop. Which button Tab reaches is
                    // decided by ClassicDialogSurface.TabStops.
                    IsTabStop = true,
                };
                element = radio;
                break;

            case ClassicControlKind.GroupBox:
                element = new ClassicFrame(definition.Text, font, styles);
                break;

            case ClassicControlKind.ListBox:
                // A classic list is painted in COLOR_WINDOW, and its rows are one text line high, not a Fluent item.
                element = new ListBox
                {
                    Style = StyleOf(styles, "BwcClassicListBoxStyle"),
                    Background = BwcBrushes.Window,
                    Foreground = BwcBrushes.WindowText,
                    ItemContainerStyle = StyleOf(styles, "BwcClassicListBoxItemStyle"),
                    ItemTemplate = TextRow(font),
                    FontFamily = new FontFamily(font.Face),
                    FontSize = font.DipSize,
                    IsTabStop = definition.TabStop,
                    SelectionMode = definition.MultiSelect ? SelectionMode.Multiple : SelectionMode.Single,
                };
                break;

            case ClassicControlKind.HexEditor:
                // The HEX control is read-only until the dialog that owns it enables editing.
                element = new HexEditor
                {
                    IsReadOnly = true,
                    IsTabStop = definition.TabStop,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                break;

            case ClassicControlKind.ColumnList:
                var columns = new ClassicColumnList(font);
                columns.SetColumns(definition.Columns);
                columns.SetListAutomationId(definition.AutomationId);
                columns.SetListName(name);
                element = columns;
                break;

            case ClassicControlKind.Spinner:
                bool hasUnsignedRange = definition.UnsignedMinimum.HasValue ||
                    definition.UnsignedMaximum.HasValue || definition.UnsignedStep.HasValue;
                ClassicSpinBox spin;
                if (hasUnsignedRange)
                {
                    if (definition.UnsignedMinimum is not ulong unsignedMinimum ||
                        definition.UnsignedMaximum is not ulong unsignedMaximum ||
                        definition.UnsignedStep is not ulong unsignedStep)
                    {
                        throw new ArgumentException("An unsigned spinner needs a minimum, maximum, and step.", nameof(definition));
                    }

                    spin = ClassicSpinBox.CreateUnsigned(unsignedMinimum, unsignedMaximum, unsignedStep, font, styles);
                }
                else
                {
                    spin = new ClassicSpinBox(definition.Minimum, definition.Maximum, definition.Step, font, styles);
                }

                spin.SetIdentity(definition.AutomationId, name);
                spin.SetTabStop(definition.TabStop);
                element = spin;
                break;

            case ClassicControlKind.EditableGrid:
                var grid = new ClassicEditableGrid(definition.Columns, font, styles);
                grid.SetIdentity(definition.AutomationId, name);
                element = grid;
                break;

            case ClassicControlKind.Tree:
                ArgumentException.ThrowIfNullOrEmpty(definition.Text);
                element = ClassicTreeHost.Create(definition, font, styles);
                break;

            case ClassicControlKind.ProgressBar:
                ArgumentException.ThrowIfNullOrEmpty(definition.Text);
                ValidateProgress(definition);
                element = new ProgressBar
                {
                    Style = StyleOf(styles, "BwcClassicProgressBarStyle"),
                    Minimum = definition.ProgressMinimum,
                    Maximum = definition.ProgressMaximum,
                    Value = definition.ProgressValue,
                    IsIndeterminate = definition.ProgressIsIndeterminate,
                    IsTabStop = definition.TabStop,
                };
                break;

            case ClassicControlKind.Icon:
                ArgumentException.ThrowIfNullOrEmpty(definition.Text);
                element = new ClassicIconControl(definition.IconKind, styles, font);
                break;

            case ClassicControlKind.DetailList:
                ArgumentException.ThrowIfNullOrEmpty(definition.Text);
                element = new ClassicDetailList(definition.AutomationId, definition.Text, definition.MultiSelect);
                break;

            case ClassicControlKind.ComboBox:
                element = new ComboBox
                {
                    Style = StyleOf(styles, "BwcClassicComboBoxStyle"),
                    FontFamily = new FontFamily(font.Face),
                    FontSize = font.DipSize,
                    IsTabStop = definition.TabStop,
                };
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(definition), definition.Kind, "Unknown control kind.");
        }

        // The list in the frame has the id and the name. With them the frame would be an element of its own.
        if (element is not ClassicDetailList)
        {
            AutomationProperties.SetAutomationId(element, definition.AutomationId);
            AutomationProperties.SetName(element, name);
        }

        if (element is Control control)
        {
            control.IsEnabled = !definition.Disabled;
        }

        return new ClassicHostedControl(definition, element, mnemonic, textView);
    }

    /// <summary>
    /// The row of a list box. The template of a WinUI item sets a face and a size of its own on the text, and only an
    /// element inside it can have another font.
    /// </summary>
    private static DataTemplate TextRow(ClassicFontSpec font) => (DataTemplate)XamlReader.Load(string.Create(
        CultureInfo.InvariantCulture,
        $$"""
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <TextBlock Text="{Binding}" FontFamily="{{SecurityElement.Escape(font.Face)}}" FontSize="{{font.DipSize}}" />
        </DataTemplate>
        """));

    private static ClassicMnemonicText RequireText(ClassicMnemonicText? mnemonic, ClassicControlDefinition definition) =>
        mnemonic ?? throw new InvalidOperationException($"Control '{definition.AutomationId}' needs parsed text.");

    private static void ValidateProgress(ClassicControlDefinition definition)
    {
        if (!double.IsFinite(definition.ProgressMinimum) ||
            !double.IsFinite(definition.ProgressMaximum) ||
            !double.IsFinite(definition.ProgressValue) ||
            definition.ProgressMaximum <= definition.ProgressMinimum ||
            definition.ProgressValue < definition.ProgressMinimum ||
            definition.ProgressValue > definition.ProgressMaximum)
        {
            throw new ArgumentOutOfRangeException(nameof(definition), "A progress bar needs a finite value within a positive range.");
        }
    }

    private static TextBlock TextFor(ClassicMnemonicText text, ClassicFontSpec font, ResourceDictionary styles, string? styleKey)
    {
        var view = new TextBlock
        {
            FontFamily = new FontFamily(font.Face),
            FontSize = font.DipSize,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = BwcBrushes.WindowText,
        };
        if (styleKey is not null)
        {
            view.Style = StyleOf(styles, styleKey);
        }

        text.Render(view.Inlines, cue: false);
        return view;
    }

    private static TextBox CreateEdit(ClassicControlDefinition definition, ClassicFontSpec font, ResourceDictionary styles)
    {
        var box = new TextBox();

        if (!definition.Multiline)
        {
            RemoveThemeMinimum(box);
        }

        if (definition.Borderless)
        {
            // A native ES_READONLY edit can omit WS_BORDER; preserve the default text template but suppress its
            // focused frame as well so selection/caret behavior stays native without drawing a frame.
            box.Resources[TextControlBorderThemeThicknessFocused] = new Thickness(0);
            box.BorderThickness = new Thickness(0);
        }

        box.Style = StyleOf(styles, "BwcClassicTextBoxStyle");
        CenterText(box, definition);
        // A classic edit is painted in COLOR_WINDOW (the window color), not in the dialog face.
        box.Background = BwcBrushes.Window;
        box.FontFamily = new FontFamily(font.Face);
        box.FontSize = font.DipSize;
        box.AcceptsReturn = definition.Multiline;
        box.TextWrapping = definition.Multiline ? TextWrapping.Wrap : TextWrapping.NoWrap;
        box.IsReadOnly = definition.ReadOnly;
        box.IsSpellCheckEnabled = false;
        box.IsTextPredictionEnabled = false;
        box.IsTabStop = definition.TabStop;

        if (definition.Multiline)
        {
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        }

        // Every edit of a classic dialog (values, Find what, rename) has the system edit menu.
        Bwc.UI.Menu.TextEditMenu.Attach(box);
        return box;
    }

    /// <summary>
    /// The stock WinUI text templates give their inner border a minimum of 64 by 32 DIP even when the classic dialog has
    /// supplied a smaller DLU rectangle. Override those theme resources on the individual classic control so its native
    /// TextBox or PasswordBox template keeps its editing and accessibility behavior inside the assigned rectangle.
    /// </summary>
    private static void RemoveThemeMinimum(Control control)
    {
        control.Resources[TextControlThemeMinHeight] = 0d;
        control.Resources[TextControlThemeMinWidth] = 0d;
    }

    private static void CenterText(Control box, ClassicControlDefinition definition)
    {
        if (definition.TextTop > 0)
        {
            box.Padding = new Thickness(3, definition.TextTop, 3, 0);
        }
    }

    internal static Style? StyleOf(ResourceDictionary styles, string key) =>
        styles.TryGetValue(key, out object? value) ? value as Style : null;
}

/// <summary>
/// A hosted control that focuses a part inside itself. The dialog focuses <see cref="FocusTarget"/> for Tab and mnemonics.
/// </summary>
internal interface IClassicFocusHost
{
    /// <summary>The element to focus: the text box of a spin box, the current cell of a grid.</summary>
    FrameworkElement FocusTarget { get; }
}

/// <summary>A check box. In the E2E flavor it publishes the position of its glyph for the geometry checks.</summary>
internal sealed class ClassicCheckBox : CheckBox
{
#if BWC_E2E
    /// <summary>The glyph rectangle relative to this control in DIP, or null before the template is applied.</summary>
    internal Windows.Foundation.Rect? GlyphBoundsInControl() => ClassicGlyph.BoundsIn(this, GetTemplateChild("Glyph"));
#endif
}

/// <summary>A radio button. In the E2E flavor it publishes the position of its glyph for the geometry checks.</summary>
internal sealed class ClassicRadioButton : RadioButton
{
#if BWC_E2E
    /// <summary>The glyph rectangle relative to this control in DIP, or null before the template is applied.</summary>
    internal Windows.Foundation.Rect? GlyphBoundsInControl() => ClassicGlyph.BoundsIn(this, GetTemplateChild("Glyph"));
#endif
}

#if BWC_E2E
/// <summary>Measures a template glyph relative to its control. Compiled only in the E2E flavor.</summary>
internal static class ClassicGlyph
{
    internal static Windows.Foundation.Rect? BoundsIn(UIElement control, object? glyph)
    {
        if (glyph is not FrameworkElement element || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            return null;
        }

        GeneralTransform transform = element.TransformToVisual(control);
        return transform.TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }
}
#endif

/// <summary>
/// A static text that the template disables. It hosts the text block, which is sealed and has no IsEnabled, so
/// UI Automation reports the template state through this control. The text is drawn as usual.
/// </summary>
internal sealed class ClassicDisabledText : ContentControl
{
    internal ClassicDisabledText(TextBlock view)
    {
        View = view;
        Content = view;
        IsEnabled = false;
        IsTabStop = false;
        Padding = new Thickness(0);
        HorizontalContentAlignment = HorizontalAlignment.Left;
        VerticalContentAlignment = VerticalAlignment.Top;
    }

    /// <summary>The text block that shows the text.</summary>
    internal TextBlock View { get; }
}

/// <summary>
/// The etched frame of a classic group box. The frame is five line segments and the caption. The top
/// line stops 2 DIP before and after the caption, so the caption sits over the etched line with no
/// background box. The control is named by its automation id, so the frame has a UIA rectangle that
/// the E2E checks compare with the template.
/// </summary>
internal sealed class ClassicFrame : ContentControl
{
    private const double CaptionGapDip = 2;
    private readonly Canvas _layer = new();
    private readonly Rectangle _topLeft = new();
    private readonly Rectangle _topRight = new();
    private readonly Rectangle _left = new();
    private readonly Rectangle _right = new();
    private readonly Rectangle _bottom = new();
    private readonly TextBlock _caption;

    internal ClassicFrame(string caption, ClassicFontSpec font, ResourceDictionary styles)
    {
        ArgumentNullException.ThrowIfNull(caption);

        // The classic group box is drawn in COLOR_3DSHADOW, and its caption in the window text color.
        foreach (Rectangle line in new[] { _topLeft, _topRight, _left, _right, _bottom })
        {
            line.Fill = BwcBrushes.Shadow;
            _layer.Children.Add(line);
        }

        _caption = new TextBlock
        {
            Text = caption,
            Style = ClassicControlFactory.StyleOf(styles, "BwcClassicCaptionTextStyle"),
            FontFamily = new FontFamily(font.Face),
            FontSize = font.DipSize,
            TextWrapping = TextWrapping.NoWrap,
            Foreground = BwcBrushes.WindowText,
        };
        _layer.Children.Add(_caption);
        Content = _layer;
        IsTabStop = false;
        Padding = new Thickness(0);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    /// <summary>Sizes the frame and places the caption and the line segments. All values are in DIP.</summary>
    internal void Arrange(double width, double height, double captionHeight, double captionLeft, double borderThickness)
    {
        Width = width;
        Height = height;
        _layer.Width = width;
        _layer.Height = height;

        double lineTop = captionHeight / 2;
        double thickness = Math.Max(borderThickness, 0.5);
        double captionWidth = MeasuredCaptionWidth();
        double rightStart = captionLeft + captionWidth + CaptionGapDip;
        double sideHeight = Math.Max(0, height - lineTop);

        Place(_topLeft, 0, lineTop, Math.Max(0, captionLeft - CaptionGapDip), thickness);
        Place(_topRight, rightStart, lineTop, Math.Max(0, width - rightStart), thickness);
        Place(_left, 0, lineTop, thickness, sideHeight);
        Place(_right, Math.Max(0, width - thickness), lineTop, thickness, sideHeight);
        Place(_bottom, 0, Math.Max(0, height - thickness), width, thickness);

        _caption.Height = captionHeight;
        Canvas.SetLeft(_caption, captionLeft);
        Canvas.SetTop(_caption, 0);
    }

    private double MeasuredCaptionWidth()
    {
        _caption.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return _caption.DesiredSize.Width;
    }

    private static void Place(Rectangle line, double left, double top, double width, double height)
    {
        line.Width = width;
        line.Height = height;
        Canvas.SetLeft(line, left);
        Canvas.SetTop(line, top);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
