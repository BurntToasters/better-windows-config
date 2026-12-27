using Bwc.UI.Theme;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace Bwc.UI.Dialogs;

/// <summary>
/// A compact, owned, modal dialog that follows a classic Win32 template. The client area is the
/// template size in DLU converted for the window DPI. Controls sit at their template rectangles
/// in template order, have Win32 mnemonics and tab order, and use the dense styles in
/// <c>ClassicDialogStyles.xaml</c>. There is no heading and no title-bar icon.
/// </summary>
/// <remarks>
/// Owner handling is the one in <see cref="ModalDialogWindow"/>: the owner is disabled while the
/// dialog is open and restored on close, including when the dialog fails before it is shown.
/// Enter presses the focused button or the default button (BS_DEFPUSHBUTTON), Escape presses the button
/// with id 2 (IDCANCEL), Tab and Shift+Tab follow the template order, and Alt+letter follows the mnemonics.
/// </remarks>
public class ClassicDialog : ModalDialogWindow
{
    internal const string StylesSource = "ms-appx:///Bwc.UI/Dialogs/ClassicDialogStyles.xaml";
    private const int TabStripHeightDlu = 18;

    private readonly ResourceDictionary _styles;
    private readonly ClassicDialogSurface _surface;
    private readonly DialogRootControl _root;
    private readonly ClassicDialogSurface? _canvas;
    private readonly ClassicDialogDefinition? _template;
    private readonly List<ClassicDialogPage> _pages = [];
    private ClassicTabStrip? _tabStrip;
    private int _activePageIndex = -1;
    private ClassicFontSpec _font;
    private ClassicDialogMetrics _metrics;
    private bool _metricsReady;
    private ClassicDialogMetrics? _minimumMetrics;
    private FrameworkElement? _initialFocus;
    private ClassicHostedControl? _chosenDefault;
    private bool _windowActive;
    private bool _cueVisible;

    private ClassicDialogSurface? ActivePageSurface =>
        _activePageIndex >= 0 && _activePageIndex < _pages.Count ? _pages[_activePageIndex].Surface : null;

    /// <summary>Template mode: the controls are placed at the template rectangles.</summary>
    protected ClassicDialog(ClassicDialogDefinition template)
        : this(template?.Caption ?? throw new ArgumentNullException(nameof(template)), new ClassicFontSpec(template.FontFace, template.FontPointSize), template)
    {
    }

    /// <summary>
    /// Flow mode: the caller lays out the content (used by message boxes, whose size follows the
    /// text). Controls are created with <see cref="CreateControl"/> and placed by the caller.
    /// </summary>
    protected ClassicDialog(string caption, ClassicFontSpec font)
        : this(caption, font, template: null)
    {
    }

    private ClassicDialog(string caption, ClassicFontSpec font, ClassicDialogDefinition? template)
    {
        try
        {
            ArgumentException.ThrowIfNullOrEmpty(caption);

            Title = caption;

            // XAML does not read FontSubstitutes. With the template name it draws in its own fallback font, which is taller
            // than the font that the dialog units are measured with.
            _font = font with { Face = ClassicDialogMetrics.ResolveFaceName(font.Face) };
            _template = template;
            _styles = new ResourceDictionary { Source = new Uri(StylesSource) };
            _surface = new ClassicDialogSurface(_styles, _font, OnCommand);

            _root = new DialogRootControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                IsTabStop = false,
                FontFamily = new FontFamily(_font.Face),
                FontSize = _font.DipSize,
            };
            // The Fluent parts of the controls read theme keys. Those keys map to the palette here, so the dialog paints from
            // the palette under high contrast too (see BwcDialogResources).
            _root.Resources = BwcDialogResources.Create();
            AutomationProperties.SetAutomationId(_root, "DialogRoot");
            _root.Style = StyleFor("BwcClassicRootStyle") ?? _root.Style;
            ApplyPalette();
            BwcTheme.Changed += OnPaletteChanged;
            _root.PreviewKeyDown += OnRootPreviewKeyDown;
            // Handled events too: a dialog key such as Ctrl+Page Down works also when the focused control took it.
            _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), handledEventsToo: true);
            _root.KeyUp += OnRootKeyUp;
            _root.Loaded += OnRootLoaded;
            Activated += OnActivated;

            if (template is not null)
            {
                ValidateTemplate(template);
                // The surface paints the face itself. A ContentControl background is not painted on this root,
                // so the window backing (black) showed through and the palette text was drawn on it.
                _canvas = _surface;
                _canvas.Background = BwcBrushes.Face;
                _root.Content = _canvas;
                foreach (ClassicControlDefinition definition in template.Controls)
                {
                    ClassicHostedControl hosted = _surface.AddHosted(definition);
                    _canvas.Children.Add(hosted.Element);
                }

                if (template.Resizable)
                {
                    _root.SizeChanged += OnRootSizeChanged;
                }
            }

            Content = _root;
        }
        catch
        {
            ReleaseAfterConstructorFailure();
            throw;
        }
    }

    /// <summary>True when the template is <see cref="ClassicDialogDefinition.Resizable"/>. Flow dialogs override.</summary>
    protected override bool IsResizableDialog => _template?.Resizable == true;

    /// <summary>
    /// The smallest client size of a resizable template dialog: <see cref="ClassicDialogDefinition.MinWidthDlu"/> and
    /// <see cref="ClassicDialogDefinition.MinHeightDlu"/> (the template size when 0) converted at this DPI. The metrics are
    /// cached for the last DPI and text scale, because the system asks for the minimum on every step of a drag.
    /// </summary>
    protected override (int Width, int Height) MinimumClientSize(uint dpi)
    {
        if (_template is null)
        {
            return base.MinimumClientSize(dpi);
        }

        // The cache is keyed by DPI and by the text scale, so a change of the Windows text size is picked up on the next drag.
        if (_minimumMetrics is not { } metrics
            || metrics.Dpi != (dpi == 0 ? 96u : dpi)
            || metrics.TextScale != BwcTextScale.Factor)
        {
            metrics = ClassicDialogMetrics.Create(_font.Face, _font.PointSize, dpi);
            _minimumMetrics = metrics;
        }

        int widthDlu = _template.MinWidthDlu > 0 ? _template.MinWidthDlu : _template.WidthDlu;
        int heightDlu = _template.MinHeightDlu > 0 ? _template.MinHeightDlu : _template.HeightDlu;
        return (metrics.ToPixelsX(widthDlu), metrics.ToPixelsY(heightDlu));
    }

    /// <summary>
    /// Runs when the client area of a resizable dialog changes size, with the new size in DIP. The canvas already has that
    /// size. A dialog moves and sizes its controls here (anchoring the buttons, stretching a list); one that does not
    /// override it keeps the template layout and still paints the whole client area.
    /// </summary>
    protected virtual void OnClientResized(double widthDip, double heightDip)
    {
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_canvas is null || !_metricsReady)
        {
            return;
        }

        _canvas.Width = e.NewSize.Width;
        _canvas.Height = e.NewSize.Height;
        OnClientResized(e.NewSize.Width, e.NewSize.Height);
    }

    /// <summary>The metrics for the window DPI. Valid after the dialog has been sized, before it is shown.</summary>
    protected ClassicDialogMetrics Metrics => _metricsReady
        ? _metrics
        : throw new InvalidOperationException("The dialog metrics are not known until the dialog is sized.");

    /// <summary>The DIP size of one DLU horizontally at the window DPI.</summary>
    protected double DluX(int dlu) => Metrics.ToDipX(dlu);

    /// <summary>The DIP size of one DLU vertically at the window DPI.</summary>
    protected double DluY(int dlu) => Metrics.ToDipY(dlu);

    /// <summary>The active property-sheet page index, or -1 before a page has been added.</summary>
    protected int ActivePageIndex
    {
        get => _activePageIndex;
        set => SetActivePage(value);
    }

    /// <summary>
    /// The number of frame controls that come before the page in the tab order. The others follow it, as in a property
    /// sheet, where this is 0.
    /// </summary>
    protected int FrameControlsBeforePage { get; init; }

    /// <summary>Runs after a property-sheet page becomes active.</summary>
    protected virtual void OnActivePageChanged(int pageIndex)
    {
    }

    /// <summary>Adds a page with its own control, mnemonic, order, and radio-button scope.</summary>
    protected void AddPage(ClassicDialogDefinition template, int xDlu, int yDlu, string title)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentException.ThrowIfNullOrEmpty(title);
        if (_template is null || _canvas is null)
        {
            throw new InvalidOperationException("A flow dialog cannot host property-sheet pages.");
        }

        if (xDlu < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(xDlu), "A page needs a non-negative left edge.");
        }

        if (yDlu < TabStripHeightDlu)
        {
            throw new ArgumentOutOfRangeException(nameof(yDlu), "A page needs room for its tab strip.");
        }

        ValidateTemplate(template);
        ValidatePageAutomationIds(template);

        string radioGroup = $"BwcClassicGroup_P{_pages.Count + 1}";
        var pageSurface = new ClassicDialogSurface(_styles, _font, OnCommand, radioGroup)
        {
            Visibility = _pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed,
        };
        foreach (ClassicControlDefinition definition in template.Controls)
        {
            ClassicHostedControl hosted = pageSurface.AddHosted(definition);
            if (hosted.Mnemonic?.Mnemonic is char letter && _surface.ContainsMnemonic(letter))
            {
                throw new InvalidOperationException(
                    $"The page mnemonic '{letter}' for '{definition.AutomationId}' collides with a frame control.");
            }

            pageSurface.Children.Add(hosted.Element);
        }

        _pages.Add(new ClassicDialogPage(template, xDlu, yDlu, pageSurface));
        if (_tabStrip is null)
        {
            _tabStrip = new ClassicTabStrip();
            _tabStrip.SelectedIndexChanged += OnTabStripSelectionChanged;
            _canvas.Children.Add(_tabStrip);
        }

        _tabStrip.AddPage(title);
        _canvas.Children.Add(pageSurface);
        if (_activePageIndex < 0)
        {
            _activePageIndex = 0;
        }
    }

    /// <summary>
    /// Takes the tab strip away. The dialog then changes the page itself, as a wizard does, or a dialog whose settings
    /// follow from a choice.
    /// </summary>
    protected void HideTabStrip()
    {
        if (_tabStrip is not null)
        {
            _tabStrip.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Enables or disables every page and the tab strip while a sheet applies changes.</summary>
    protected void SetPagesEnabled(bool enabled)
    {
        if (_tabStrip is not null)
        {
            _tabStrip.IsEnabled = enabled;
        }

        foreach (ClassicDialogPage page in _pages)
        {
            page.Surface.SetControlsEnabled(enabled);
        }
    }

    /// <summary>
    /// Enables or disables one control by its automation id. While a property sheet applies, the request is kept and
    /// applied when the pages are released, so the release does not undo it.
    /// </summary>
    protected void SetControlEnabled(string automationId, bool enabled)
    {
        ArgumentException.ThrowIfNullOrEmpty(automationId);
        if (_surface.TrySetEnabled(automationId, enabled))
        {
            return;
        }

        foreach (ClassicDialogPage page in _pages)
        {
            if (page.Surface.TrySetEnabled(automationId, enabled))
            {
                return;
            }
        }

        throw new InvalidOperationException($"The dialog has no '{automationId}' control.");
    }

    /// <summary>
    /// Creates a control from a definition and registers it for tab order, mnemonics, and automation.
    /// In template mode the control is placed by the constructor. In flow mode the caller places it.
    /// </summary>
    protected FrameworkElement CreateControl(ClassicControlDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (_pages.Count > 0)
        {
            ValidateFrameAutomationId(definition.AutomationId);
        }

        ClassicHostedControl hosted = _surface.AddHosted(definition);
        if (_pages.Count > 0 && hosted.Mnemonic?.Mnemonic is char letter &&
            _pages.Any(page => page.Surface.ContainsMnemonic(letter)))
        {
            throw new InvalidOperationException($"The frame mnemonic '{letter}' collides with a page control.");
        }

        return hosted.Element;
    }

    /// <summary>Sets the content of the dialog in flow mode. Template mode sets it in the constructor.</summary>
    protected void SetFlowContent(UIElement content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_template is not null)
        {
            throw new InvalidOperationException("A template dialog places its own controls.");
        }

        var surface = new Grid { Background = BwcBrushes.Face };
        surface.Children.Add(content);
        _root.Content = surface;
    }

    /// <summary>
    /// Paints the dialog from the BWC palette rather than from the app's Fluent theme keys. The face and text are
    /// the palette brushes, which are live, so a palette change repaints them. The element theme follows the palette
    /// so the Fluent buttons, links, and text boxes match it, whatever the Windows app mode is.
    /// </summary>
    private void ApplyPalette()
    {
        _root.RequestedTheme = BwcTheme.ElementThemeFor(BwcTheme.Current);
        _root.Background = BwcBrushes.Face;
        _root.Foreground = BwcBrushes.WindowText;
    }

    private void OnPaletteChanged(object? sender, EventArgs e) => ApplyPalette();

    /// <summary>A dialog that could not be shown never raises Closed, so its palette subscription is dropped here.</summary>
    protected override void OnShowAbandoned()
    {
        BwcTheme.Changed -= OnPaletteChanged;
        base.OnShowAbandoned();
    }

    protected override void OnDialogWindowClosed()
    {
        BwcTheme.Changed -= OnPaletteChanged;
        base.OnDialogWindowClosed();
    }

    /// <summary>
    /// Releases what a constructor that failed allocated. No ShowAsync has run, so ModalDialogWindow has no cached
    /// dialog HWND and its Close would only complete the result task; the WinUI window must be closed directly.
    /// No virtual hook runs here, because the dialog is only partly initialized. The caller rethrows the original
    /// exception.
    /// </summary>
    private protected void ReleaseAfterConstructorFailure()
    {
        BwcTheme.Changed -= OnPaletteChanged;
        try
        {
            // Call Window.Close, not ModalDialogWindow.Close: without a cached HWND the latter never closes the window.
            ((Window)this).Close();
        }
        catch (Exception)
        {
            // A window that was never shown may refuse the close. The constructor failure is the error to report.
        }
    }

    /// <summary>
    /// Windows resets keyboard focus when the window is activated. When focus is not inside the dialog, the
    /// control that had it after load (or the first tab stop) takes it back, so Enter and Escape reach the root.
    /// </summary>
    protected override void OnDialogActivated()
    {
        // Activation can come before the content is loaded. The XAML root does not exist yet, so the
        // Loaded handler restores focus once it does.
        if (_root.XamlRoot is null)
        {
            return;
        }

        RestoreFocusInsideDialog();
    }

    private void RestoreFocusInsideDialog()
    {
        if (FocusIsInsideRoot())
        {
            return;
        }

        if (_initialFocus is { } initial && initial.IsTabStop)
        {
            _ = initial.Focus(FocusState.Programmatic);
            return;
        }

        FocusFirstTabStop();
    }

    private bool FocusIsInsideRoot()
    {
        if (_root.XamlRoot is null)
        {
            return false;
        }

        DependencyObject? node = FocusManager.GetFocusedElement(_root.XamlRoot) as DependencyObject;
        while (node is not null)
        {
            if (ReferenceEquals(node, _root))
            {
                return true;
            }

            node = VisualTreeHelper.GetParent(node);
        }

        return false;
    }

    /// <summary>Returns the control with this automation id, or null when the dialog has none.</summary>
    protected T? FindControl<T>(string automationId)
        where T : class
    {
        T? control = _surface.FindControl<T>(automationId);
        if (control is not null)
        {
            return control;
        }

        foreach (ClassicDialogPage page in _pages)
        {
            control = page.Surface.FindControl<T>(automationId);
            if (control is not null)
            {
                return control;
            }
        }

        return null;
    }

    /// <summary>Returns the control with this automation id, or throws when the dialog has none.</summary>
    protected T RequireControl<T>(string automationId)
        where T : class =>
        FindControl<T>(automationId) ?? throw new InvalidOperationException($"The dialog has no '{automationId}' control.");

    /// <summary>
    /// Updates static text and its matching UI Automation name. The text is shown as it is given: an ampersand is part of
    /// it. Use this and not the Text property of a label with an access key, because the label is drawn again on Alt.
    /// </summary>
    protected void SetStaticText(FrameworkElement element, string text)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(text);
        ClassicHostedControl label = AllHostedControls().FirstOrDefault(hosted => ReferenceEquals(hosted.Element, element))
            ?? throw new InvalidOperationException("The control is not a static text of this dialog.");
        label.SetStaticText(text);
    }

    /// <summary>
    /// Makes another button the default one, as DM_SETDEFID does: Enter presses it, and it gets the frame of the default
    /// button. A wizard uses it when it hides Next on its last page.
    /// </summary>
    protected void SetDefaultButton(string automationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(automationId);
        ClassicHostedControl chosen = AllHostedControls().FirstOrDefault(hosted =>
            hosted.Definition.Kind == ClassicControlKind.Button &&
            string.Equals(hosted.Definition.AutomationId, automationId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"The dialog has no '{automationId}' button.");
        ClassicHostedControl? previous = _chosenDefault ?? AllHostedControls().FirstOrDefault(hosted => hosted.Definition.IsDefault);
        if (previous is not null)
        {
            previous.Element.Style = StyleFor("BwcClassicButtonStyle");
        }

        _chosenDefault = chosen;
        chosen.Element.Style = StyleFor("BwcClassicDefaultButtonStyle");
    }

    /// <summary>
    /// Runs a button command. Ids follow Win32: 1 is IDOK and 2 is IDCANCEL. Subclasses map their
    /// other ids here and set their result before calling Accept or Cancel.
    /// </summary>
    protected virtual void OnCommand(int id, string automationId)
    {
        if (id == 1)
        {
            Accept();
        }
        else if (id == 2)
        {
            Cancel();
        }
    }

    /// <summary>Runs once when the content has loaded. Focuses the first tab stop; a dialog can focus its input.</summary>
    protected virtual void OnDialogLoaded()
    {
        FocusFirstTabStop();
    }

    /// <summary>
    /// Hook for flow mode. Runs after the dialog knows its DPI and work area and before the content
    /// is measured. Message boxes use it to bound the text width.
    /// </summary>
    protected virtual void PrepareFlowLayout(ClassicFlowContext context)
    {
    }

    /// <summary>
    /// Sizes the client area from the template, or from the measured content in flow mode, and
    /// centers the window on the owner.
    /// </summary>
    protected override void ApplySizeAndPosition(nint ownerHwnd)
    {
        nint hwnd = WindowNative.GetWindowHandle(this);
        uint dpi = Win32Dialog.GetDpiForWindow(hwnd);
        if (dpi == 0)
        {
            dpi = Win32Dialog.GetDpiForWindow(ownerHwnd);
        }

        ApplyModalFrameStyle(hwnd);

        _metrics = ClassicDialogMetrics.Create(_font.Face, _font.PointSize, dpi);
        _metricsReady = true;
        double scale = _metrics.Scale;
        RectInt32 workArea = WorkAreaFor(ownerHwnd);

        int clientWidth;
        int clientHeight;
        if (_template is not null && _canvas is not null)
        {
            clientWidth = _metrics.ToPixelsX(_template.WidthDlu);
            clientHeight = _metrics.ToPixelsY(_template.HeightDlu);
            _surface.LayoutTemplate(_metrics);
            LayoutPages(_metrics);
            _canvas.Width = clientWidth / scale;
            _canvas.Height = clientHeight / scale;
        }
        else
        {
            SizeInt32 limit = LargestClientSize(hwnd, workArea);
            PrepareFlowLayout(new ClassicFlowContext(_metrics, scale, workArea, limit));
            _root.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Windows.Foundation.Size desired = _root.DesiredSize;
            clientWidth = Math.Clamp((int)Math.Ceiling(desired.Width * scale), 1, limit.Width);
            clientHeight = Math.Clamp((int)Math.Ceiling(desired.Height * scale), 1, limit.Height);
        }

        AppWindow.ResizeClient(new SizeInt32(Math.Max(1, clientWidth), Math.Max(1, clientHeight)));
        PlaceOnOwner(ownerHwnd, workArea);
    }

    /// <summary>The largest client area whose window, with its caption and frame, still fits in the work area.</summary>
    private static SizeInt32 LargestClientSize(nint hwnd, RectInt32 workArea)
    {
        int frameWidth = 0;
        int frameHeight = 0;
        if (Win32Dialog.TryGetWindowRect(hwnd, out Win32Dialog.WindowRect window) &&
            Win32Dialog.TryGetClientRect(hwnd, out Win32Dialog.WindowRect client))
        {
            frameWidth = Math.Max(0, window.Width - client.Width);
            frameHeight = Math.Max(0, window.Height - client.Height);
        }

        return new SizeInt32(Math.Max(1, workArea.Width - frameWidth), Math.Max(1, workArea.Height - frameHeight));
    }

    /// <summary>Hook for dialog-specific keys before the shared Enter, Escape, Tab, and mnemonic handling.</summary>
    protected virtual bool OnDialogKey(VirtualKey key, bool control, bool shift) => false;

    /// <summary>
    /// Enter on a focused button. The dialog presses the button here, on key down, before the button sees the key. A
    /// button that sees it waits for the key up and then raises Click, which would be a second press. Enter on a grid cell
    /// that is not being edited, or in a list box, is for the default button, and it is answered here too: a cell with line
    /// breaks and a list box would take it.
    /// An arrow key on a radio button is also answered here, because WinUI moves only the focus and not the selection.
    /// </summary>
    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Up or VirtualKey.Left or VirtualKey.Down or VirtualKey.Right)
        {
            e.Handled |= !IsControlDown() && !IsAltDown() && SelectNextRadio(backward: e.Key is VirtualKey.Up or VirtualKey.Left);
            return;
        }

        if (e.Key != VirtualKey.Enter || FocusedHosted() is not { } focused)
        {
            return;
        }

        bool isButton = focused.Definition.Kind == ClassicControlKind.Button;
        bool isCellAtRest = focused.Definition.Kind == ClassicControlKind.EditableGrid &&
            FocusManager.GetFocusedElement(_root.XamlRoot) is TextBox { IsReadOnly: true };
        if (!isButton && !isCellAtRest && focused.Definition.Kind != ClassicControlKind.ListBox)
        {
            return;
        }

        e.Handled = true;

        // The repeat of a held key, for example of the Enter that opened this dialog, presses nothing.
        if (OnDialogKey(e.Key, IsControlDown(), IsShiftDown()) || e.KeyStatus.WasKeyDown)
        {
            return;
        }

        if (isButton)
        {
            PressButton(focused);
        }
        else
        {
            PressDefaultButton();
        }
    }

    /// <summary>Selects the next radio button of the focused group. False when no such group has the focus.</summary>
    private bool SelectNextRadio(bool backward)
    {
        if (FocusedHosted() is not { Definition.Kind: ClassicControlKind.RadioButton } focused ||
            (ActivePageSurface?.NextRadio(focused, backward) ?? _surface.NextRadio(focused, backward)) is not { Element: RadioButton next })
        {
            return false;
        }

        _ = next.Focus(FocusState.Keyboard);
        next.IsChecked = true;
        return true;
    }

    /// <summary>Enter, Escape, Tab, and Alt+letter. Other keys reach the focused control.</summary>
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter was answered by a focused button or by the focused control. It must not reach the dialog a second time,
        // because the first answer can have moved the focus.
        if (e.Handled && e.Key == VirtualKey.Enter)
        {
            return;
        }

        if (OnDialogKey(e.Key, IsControlDown(), IsShiftDown()))
        {
            e.Handled = true;
            return;
        }

        // A repeat of Enter or Escape, or a key that was already down when the dialog opened, never acts. A new press does.
        if (e.KeyStatus.WasKeyDown && (e.Key == VirtualKey.Enter || e.Key == VirtualKey.Escape))
        {
            return;
        }

        // A control that handled the key owns it.
        if (e.Handled)
        {
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Menu:
                SetCueVisible(true);
                return;

            case VirtualKey.Tab:
                e.Handled = true;
                MoveFocus(IsShiftDown());
                return;

            case VirtualKey.Enter:
                if (FocusedIsMultilineEdit())
                {
                    return;
                }

                e.Handled = true;
                PressDefaultButton();
                return;

            case VirtualKey.Escape:
                e.Handled = true;
                InvokeEscapeButton();
                return;
        }

        // AltGr is reported as Ctrl and Alt together, and a character typed with it is not an access key.
        if (IsAltDown() && !IsControlDown() && TryMnemonic(e.Key))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// A caption close (the title-bar box, Alt+F4, or the system menu) follows Escape. A Yes/No box with no Cancel refuses
    /// it, as the Win32 message box does. Any other dialog closes as before.
    /// </summary>
    protected override bool IsCloseAllowed() => !EscapeIsRefused;

    /// <summary>
    /// True for a dialog that ignores Escape and the close box, because the user must choose one of its buttons. Only a
    /// message box with Yes and No and without Cancel is one (<see cref="ClassicMessageBox"/>).
    /// </summary>
    protected virtual bool EscapeIsRefused => false;

    private void OnRootKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Menu)
        {
            SetCueVisible(false);
        }
    }

    private void OnActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        if (!_windowActive)
        {
            SetCueVisible(false);
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        _root.Loaded -= OnRootLoaded;
        try
        {
            OnDialogLoaded();
            _initialFocus = FocusManager.GetFocusedElement(_root.XamlRoot) as FrameworkElement;
            if (_windowActive)
            {
                RestoreFocusInsideDialog();
            }
        }
        catch (Exception ex)
        {
            // A dialog that cannot finish loading closes and gives the owner back. It never
            // stays open with the owner disabled.
            UiDiagnostics.Warn?.Invoke("A classic dialog could not finish loading: " + ex.Message);
            Cancel();
        }

#if BWC_E2E
        PublishGlyphGeometry();
#endif
    }

#if BWC_E2E
    /// <summary>
    /// Publishes each check and radio glyph as the control's help text, in pixels relative to the control:
    /// "glyph-px=L,T,R,B;control-px=W,H". The E2E checks read it to test that the glyph lies inside the box.
    /// A failure here only leaves the help text unset. It never closes the dialog. Compiled only in the E2E
    /// flavor, so screen readers never announce this debug text in a ship build.
    /// </summary>
    private void PublishGlyphGeometry()
    {
        double scale = _metricsReady ? _metrics.Scale : 1.0;
        foreach (ClassicHostedControl hosted in AllHostedControls())
        {
            try
            {
                Windows.Foundation.Rect? glyph = hosted.Element switch
                {
                    ClassicCheckBox check => check.GlyphBoundsInControl(),
                    ClassicRadioButton radio => radio.GlyphBoundsInControl(),
                    _ => null,
                };
                if (glyph is not { } bounds || hosted.Element is not Control control)
                {
                    continue;
                }

                AutomationProperties.SetHelpText(
                    control,
                    $"glyph-px={Px(bounds.Left * scale)},{Px(bounds.Top * scale)},{Px(bounds.Right * scale)},{Px(bounds.Bottom * scale)};" +
                    $"control-px={Px(control.ActualWidth * scale)},{Px(control.ActualHeight * scale)}");
            }
            catch (Exception)
            {
                // The glyph is not in the template yet. The control keeps no help text.
            }
        }
    }

    private static int Px(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
#endif

    private void ValidateTemplate(ClassicDialogDefinition template)
    {
        if (template.WidthDlu <= 0 || template.HeightDlu <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(template), "A dialog template needs a positive size.");
        }

        int defaults = template.Controls.Count(control => control.IsDefault);
        if (defaults > 1)
        {
            throw new InvalidOperationException($"'{template.SourceTemplate}' declares {defaults} default buttons.");
        }
    }

    private void ValidatePageAutomationIds(ClassicDialogDefinition template)
    {
        HashSet<string> ids = ExistingAutomationIds(reservePageTabs: _pages.Count + 1);
        foreach (ClassicControlDefinition definition in template.Controls)
        {
            ArgumentException.ThrowIfNullOrEmpty(definition.AutomationId);
            if (!ids.Add(definition.AutomationId))
            {
                throw DuplicateAutomationId(definition.AutomationId);
            }

            if (MnemonicFor(definition) is char letter && _surface.ContainsMnemonic(letter))
            {
                throw new InvalidOperationException(
                    $"The page mnemonic '{letter}' for '{definition.AutomationId}' collides with a frame control.");
            }
        }
    }

    private void ValidateFrameAutomationId(string automationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(automationId);
        HashSet<string> ids = ExistingAutomationIds(reservePageTabs: _pages.Count);
        if (!ids.Add(automationId))
        {
            throw DuplicateAutomationId(automationId);
        }
    }

    private HashSet<string> ExistingAutomationIds(int reservePageTabs)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (ClassicHostedControl hosted in AllHostedControls())
        {
            if (!ids.Add(hosted.Definition.AutomationId))
            {
                throw DuplicateAutomationId(hosted.Definition.AutomationId);
            }
        }

        if (reservePageTabs > 0)
        {
            if (!ids.Add(ClassicTabStrip.AutomationId))
            {
                throw DuplicateAutomationId(ClassicTabStrip.AutomationId);
            }

            for (int index = 0; index < reservePageTabs; index++)
            {
                string automationId = ClassicTabStrip.TabAutomationId(index);
                if (!ids.Add(automationId))
                {
                    throw DuplicateAutomationId(automationId);
                }
            }
        }

        return ids;
    }

    private static InvalidOperationException DuplicateAutomationId(string automationId) =>
        new($"Duplicate automation id '{automationId}' in the classic property sheet.");

    private static char? MnemonicFor(ClassicControlDefinition definition)
    {
        if (definition.LiteralText || definition.Kind is not (
                ClassicControlKind.Label or ClassicControlKind.Button or ClassicControlKind.CheckBox or ClassicControlKind.RadioButton))
        {
            return null;
        }

        return new ClassicMnemonicText(definition.Text).Mnemonic;
    }

    private IEnumerable<ClassicHostedControl> AllHostedControls() =>
        _surface.Controls.Concat(_pages.SelectMany(page => page.Surface.Controls));

    private void LayoutPages(ClassicDialogMetrics metrics)
    {
        if (_pages.Count == 0 || _tabStrip is null)
        {
            return;
        }

        ClassicDialogPage stripPlacement = _pages[0];
        double tabHeightDip = metrics.ToDipY(TabStripHeightDlu);
        double stripWidthDip = metrics.ToDipX(_pages.Max(page => page.Template.WidthDlu));
        _tabStrip.SetGeometry(stripWidthDip, tabHeightDip, _font, metrics.Scale);
        Canvas.SetLeft(_tabStrip, metrics.ToDipX(stripPlacement.XDlu));
        Canvas.SetTop(_tabStrip, metrics.ToDipY(stripPlacement.YDlu - TabStripHeightDlu));

        foreach (ClassicDialogPage page in _pages)
        {
            page.Surface.Width = metrics.ToDipX(page.Template.WidthDlu);
            page.Surface.Height = metrics.ToDipY(page.Template.HeightDlu);
            Canvas.SetLeft(page.Surface, metrics.ToDipX(page.XDlu));
            Canvas.SetTop(page.Surface, metrics.ToDipY(page.YDlu));
            page.Surface.LayoutTemplate(metrics);
        }
    }

    private void OnTabStripSelectionChanged(object? sender, EventArgs e)
    {
        if (_tabStrip is not null)
        {
            SetActivePage(_tabStrip.SelectedIndex, updateTabStrip: false);
        }
    }

    private void SetActivePage(int index, bool updateTabStrip = true)
    {
        if (index < 0 || index >= _pages.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (_activePageIndex == index)
        {
            return;
        }

        if (ActivePageSurface is { } previous)
        {
            previous.Visibility = Visibility.Collapsed;
        }

        _activePageIndex = index;
        ClassicDialogSurface active = _pages[index].Surface;
        active.Visibility = Visibility.Visible;
        if (_cueVisible)
        {
            active.RenderMnemonics(true);
        }

        if (updateTabStrip && _tabStrip is not null && _tabStrip.SelectedIndex != index)
        {
            _tabStrip.SelectedIndex = index;
        }

        OnActivePageChanged(index);

        if (_root.XamlRoot is not null)
        {
            _ = _root.DispatcherQueue.TryEnqueue(() => FocusFirstTabStop());
        }
    }

    private void ApplyModalFrameStyle(nint hwnd)
    {
        // WS_EX_DLGMODALFRAME removes the title-bar icon and keeps the classic caption and system menu.
        nint extended = Win32Dialog.GetWindowLongPtr(hwnd, Win32Dialog.GWL_EXSTYLE);
        _ = Win32Dialog.SetWindowLongPtr(hwnd, Win32Dialog.GWL_EXSTYLE, extended | Win32Dialog.WS_EX_DLGMODALFRAME);
        _ = Win32Dialog.SetWindowPos(
            hwnd,
            0,
            0,
            0,
            0,
            0,
            Win32Dialog.SWP_NOMOVE | Win32Dialog.SWP_NOSIZE | Win32Dialog.SWP_NOZORDER |
                Win32Dialog.SWP_NOACTIVATE | Win32Dialog.SWP_FRAMECHANGED);
    }

    private static RectInt32 WorkAreaFor(nint ownerHwnd)
    {
        if (ownerHwnd != 0)
        {
            DisplayArea? owner = DisplayArea.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(ownerHwnd), DisplayAreaFallback.Nearest);
            if (owner is not null)
            {
                return owner.WorkArea;
            }
        }

        DisplayArea? primary = DisplayArea.Primary;
        return primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
    }

    /// <summary>
    /// Centers the window on the owner and clamps it to the work area. The owner is the center
    /// reference, so a dialog that is larger than the work area is pinned to its top-left corner.
    /// </summary>
    private void PlaceOnOwner(nint ownerHwnd, RectInt32 workArea)
    {
        SizeInt32 outer = AppWindow.Size;
        int left;
        int top;
        if (Win32Dialog.TryGetWindowRect(ownerHwnd, out Win32Dialog.WindowRect owner) && owner.Width > 0 && owner.Height > 0)
        {
            left = owner.Left + (owner.Width - outer.Width) / 2;
            top = owner.Top + (owner.Height - outer.Height) / 2;
        }
        else
        {
            left = workArea.X + (workArea.Width - outer.Width) / 2;
            top = workArea.Y + (workArea.Height - outer.Height) / 2;
        }

        left = Math.Clamp(left, workArea.X, Math.Max(workArea.X, workArea.X + workArea.Width - outer.Width));
        top = Math.Clamp(top, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - outer.Height));
        AppWindow.Move(new PointInt32(left, top));
    }

    private bool TryMnemonic(VirtualKey key)
    {
        if (key < VirtualKey.A || key > VirtualKey.Z)
        {
            return false;
        }

        char letter = (char)('A' + ((int)key - (int)VirtualKey.A));
        ClassicDialogSurface scope = _surface;
        if (ActivePageSurface is { } page && page.TryGetMnemonic(letter, out ClassicHostedControl? hosted))
        {
            scope = page;
        }
        else if (!_surface.TryGetMnemonic(letter, out hosted))
        {
            return false;
        }

        // A collapsed or disabled control takes no access key. The key is consumed with no action, as for a disabled
        // button, so it does not fall through to the owner's menu.
        if (scope.TakesPart(hosted!))
        {
            ActivateMnemonic(hosted!);
        }

        return true;
    }

    private void ActivateMnemonic(ClassicHostedControl hosted)
    {
        switch (hosted.Definition.Kind)
        {
            case ClassicControlKind.Label:
                // Win32 gives a static label's mnemonic to the next tab stop after the label.
                ClassicDialogSurface scope = ActivePageSurface is { } activePage && activePage.Controls.Contains(hosted)
                    ? activePage
                    : _surface;
                FocusNextTabStopAfter(scope, hosted.Index);
                return;

            case ClassicControlKind.Button:
                // A disabled button does not take its mnemonic (Find Next while the search text is empty).
                if (hosted.Element is Control { IsEnabled: false })
                {
                    return;
                }

                _ = hosted.Element.Focus(FocusState.Keyboard);
                PressButton(hosted);
                return;

            case ClassicControlKind.CheckBox when hosted.Element is CheckBox check:
                // A disabled control takes no access key (read-only policy dialog, placeholder Customize View options).
                if (!check.IsEnabled)
                {
                    return;
                }

                _ = check.Focus(FocusState.Keyboard);
                check.IsChecked = check.IsChecked != true;
                return;

            case ClassicControlKind.RadioButton when hosted.Element is RadioButton radio:
                if (!radio.IsEnabled)
                {
                    return;
                }

                _ = radio.Focus(FocusState.Keyboard);
                radio.IsChecked = true;
                return;
        }
    }

    /// <summary>
    /// Presses a button for the keyboard the way a click does. The automation peer raises Click, and Click runs
    /// <see cref="OnCommand"/>, so a button whose work is in a Click handler answers the keyboard too. A disabled button
    /// is not pressed.
    /// </summary>
    private static void PressButton(ClassicHostedControl hosted)
    {
        if (hosted.Element is Button { IsEnabled: true } button &&
            FrameworkElementAutomationPeer.CreatePeerForElement(button) is ButtonAutomationPeer peer)
        {
            peer.Invoke();
        }
    }

    /// <summary>
    /// The button that Enter presses when no button has the focus: the one the dialog chose, or the default of the
    /// template, the active page first. A hidden button is never the default, so a page cannot run a command it does not show.
    /// </summary>
    private ClassicHostedControl? DefaultButton =>
        _chosenDefault is { } chosen && IsShown(chosen)
            ? chosen
            : ActivePageSurface?.Controls.FirstOrDefault(IsShownDefault) ?? _surface.Controls.FirstOrDefault(IsShownDefault);

    private static bool IsShownDefault(ClassicHostedControl hosted) => hosted.Definition.IsDefault && IsShown(hosted);

    private static bool IsShown(ClassicHostedControl hosted) => hosted.Element.Visibility == Visibility.Visible;

    private void PressDefaultButton()
    {
        if (DefaultButton is not { } button)
        {
            return;
        }

        if (button.Element is Control { IsEnabled: false })
        {
            // The command decides what a disabled default means. Find tells the user that the search text is empty.
            OnCommand(button.Definition.Id, button.Definition.AutomationId);
            return;
        }

        PressButton(button);
    }

    private void InvokeEscapeButton()
    {
        if (FindButton(2) is { } cancel)
        {
            PressButton(cancel);
            return;
        }

        // It must not fall through to the default button, which is Yes in a box that refuses Escape.
        if (EscapeIsRefused)
        {
            return;
        }

        // A dialog without a cancel button, such as an OK-only message, treats Escape as OK.
        if (DefaultButton is not null)
        {
            PressDefaultButton();
            return;
        }

        // No cancel and no default button (the Resource Lists and Requirements List viewers have only OK). Classic
        // DefDlgProc ends the dialog on IDCANCEL, so Escape closes it with no result. Without this the key did nothing.
        if ((ActivePageSurface?.Controls.Any(hosted => hosted.Definition.Kind == ClassicControlKind.Button) ?? false) ||
            _surface.Controls.Any(hosted => hosted.Definition.Kind == ClassicControlKind.Button))
        {
            Cancel();
        }
    }

    /// <summary>The button with this Win32 id: the active page first, then the frame. Null when there is none.</summary>
    private ClassicHostedControl? FindButton(int id) =>
        ActivePageSurface?.Controls.FirstOrDefault(hosted => IsButtonWithId(hosted, id))
        ?? _surface.Controls.FirstOrDefault(hosted => IsButtonWithId(hosted, id));

    private static bool IsButtonWithId(ClassicHostedControl hosted, int id) =>
        hosted.Definition.Kind == ClassicControlKind.Button && hosted.Definition.Id == id;

    private bool FocusedIsMultilineEdit() =>
        FocusManager.GetFocusedElement(_root.XamlRoot) is TextBox { AcceptsReturn: true };

    /// <summary>Gives a control the focus. False when it is hidden or disabled, or its page is not shown.</summary>
    private protected bool TryFocus(ClassicHostedControl hosted) =>
        _pages.Select(page => page.Surface).Append(_surface).Any(surface => surface.Controls.Contains(hosted) && surface.TakesPart(hosted)) &&
        hosted.FocusTarget.Focus(FocusState.Programmatic);

    private protected ClassicHostedControl? FocusedHosted()
    {
        object? focused = FocusManager.GetFocusedElement(_root.XamlRoot);
        return ActivePageSurface?.FindFocused(focused) ?? _surface.FindFocused(focused);
    }

    private void MoveFocus(bool backward)
    {
        List<ClassicHostedControl> stops = TabStops();
        if (stops.Count == 0)
        {
            return;
        }

        object? focused = FocusManager.GetFocusedElement(_root.XamlRoot);
        int current = stops.FindIndex(hosted => hosted.OwnsFocus(focused));
        int next = current < 0
            ? (backward ? stops.Count - 1 : 0)
            : (current + (backward ? -1 : 1) + stops.Count) % stops.Count;
        _ = stops[next].FocusTarget.Focus(FocusState.Keyboard);
    }

    private void FocusNextTabStopAfter(ClassicDialogSurface scope, int index)
    {
        List<ClassicHostedControl> stops = scope.TabStops();
        if (stops.Count == 0 && !ReferenceEquals(scope, _surface))
        {
            stops = _surface.TabStops();
        }

        if (stops.Count == 0)
        {
            return;
        }

        ClassicHostedControl next = stops.FirstOrDefault(hosted => hosted.Index > index) ?? stops[0];
        _ = next.FocusTarget.Focus(FocusState.Keyboard);
    }

    private void FocusFirstTabStop()
    {
        List<ClassicHostedControl> stops = TabStops();
        if (stops.Count > 0)
        {
            _ = stops[0].FocusTarget.Focus(FocusState.Programmatic);
        }
    }

    private List<ClassicHostedControl> TabStops()
    {
        List<ClassicHostedControl> frame = _surface.TabStops();
        List<ClassicHostedControl> page = ActivePageSurface?.TabStops() ?? [];
        return
        [
            .. frame.Where(hosted => hosted.Index < FrameControlsBeforePage),
            .. page,
            .. frame.Where(hosted => hosted.Index >= FrameControlsBeforePage),
        ];
    }

    private void SetCueVisible(bool visible)
    {
        if (_cueVisible == visible)
        {
            return;
        }

        _cueVisible = visible;
        _surface.RenderMnemonics(visible);
        ActivePageSurface?.RenderMnemonics(visible);
    }

    private static bool IsShiftDown() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool IsAltDown() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static bool IsControlDown() =>
        InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private sealed record ClassicDialogPage(
        ClassicDialogDefinition Template,
        int XDlu,
        int YDlu,
        ClassicDialogSurface Surface);

    private Style? StyleFor(string key) =>
        _styles.TryGetValue(key, out object? value) ? value as Style : null;
}

/// <summary>The information a flow layout needs before it measures: metrics, scale, and the owner's work area.</summary>
/// <param name="Metrics">Base units at the window DPI.</param>
/// <param name="Scale">Window DPI divided by 96.</param>
/// <param name="WorkArea">The work area of the owner's display, in pixels.</param>
/// <param name="LargestClient">The largest client area whose window fits in the work area, in pixels.</param>
public readonly record struct ClassicFlowContext(
    ClassicDialogMetrics Metrics,
    double Scale,
    RectInt32 WorkArea,
    SizeInt32 LargestClient);

/// <summary>A font for a classic dialog: a face name and a size in points.</summary>
/// <param name="Face">The face name. "MS Shell Dlg" is resolved through FontSubstitutes.</param>
/// <param name="PointSize">The size in points.</param>
public readonly record struct ClassicFontSpec(string Face, int PointSize)
{
    /// <summary>The message box font: Segoe UI 9 pt, as the Win32 MessageBox uses.</summary>
    public static ClassicFontSpec MessageFont { get; } = new("Segoe UI", 9);

    /// <summary>The size in device independent pixels (96 DPI points).</summary>
    public double DipSize => PointSize * 96.0 / 72.0;
}

