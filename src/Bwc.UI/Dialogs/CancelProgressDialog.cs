using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// A classic progress dialog that is modal to the owner while the work runs elsewhere. Cancel is the default button.
/// The button, Escape, Enter, and the close box all close the dialog and ask the work to stop, once. The host closes the
/// dialog when the work ends (<see cref="CompleteFromHost"/>).
/// </summary>
public abstract class CancelProgressDialog : ClassicDialog
{
    private readonly int _widthDlu;
    private readonly int _heightDlu;
    private readonly Canvas _canvas = new();
    private readonly List<(FrameworkElement Element, int X, int Y, int Cx, int Cy)> _placed = [];
    private readonly Action? _onCancel;
    private Button? _cancel;
    private bool _closed;
    private bool _completedByHost;

    private protected CancelProgressDialog(string caption, int widthDlu, int heightDlu, Action? onCancel)
        : base(caption, new ClassicFontSpec(ClassicDialogMetrics.TemplateFontFace, 8))
    {
        _widthDlu = widthDlu;
        _heightDlu = heightDlu;
        _onCancel = onCancel;
        SetFlowContent(_canvas);
        Closed += OnProgressClosed;
    }

    /// <summary>True when the user cancelled or closed the dialog.</summary>
    public bool Cancelled { get; private set; }

    /// <summary>False after the dialog closed. Progress that arrives later is dropped.</summary>
    private protected bool IsOpen => !_closed;

    /// <summary>Closes the dialog after completed work. The cancel callback is not invoked.</summary>
    public void CompleteFromHost()
    {
        if (_closed)
        {
            return;
        }

        _completedByHost = true;
        try
        {
            Close();
        }
        catch (Exception)
        {
            // The dialog was already gone. The Closed handler did not run, so mark it closed here.
            _closed = true;
        }
    }

    protected override void OnDialogLoaded()
    {
        _ = _cancel?.Focus(FocusState.Programmatic);
    }

    protected override void PrepareFlowLayout(ClassicFlowContext context)
    {
        _canvas.Width = DluX(_widthDlu);
        _canvas.Height = DluY(_heightDlu);
        foreach ((FrameworkElement element, int x, int y, int cx, int cy) in _placed)
        {
            Canvas.SetLeft(element, DluX(x));
            Canvas.SetTop(element, DluY(y));

            // An element without a size in dialog units has a fixed size of its own.
            if (cx > 0)
            {
                element.Width = DluX(cx);
                element.Height = DluY(cy);
            }
        }
    }

    /// <summary>Creates a template control and puts it at its place. The one button is Cancel.</summary>
    private protected FrameworkElement AddControl(ClassicControlDefinition definition)
    {
        FrameworkElement element = CreateControl(definition);
        _cancel = element as Button ?? _cancel;
        AddElement(element, definition.X, definition.Y, definition.Cx, definition.Cy);
        return element;
    }

    /// <summary>Puts an element that is not a template control at a place in dialog units.</summary>
    private protected void AddElement(FrameworkElement element, int x, int y, int cx = 0, int cy = 0)
    {
        _placed.Add((element, x, y, cx, cy));
        _canvas.Children.Add(element);
    }

    private void OnProgressClosed(object? sender, WindowEventArgs args)
    {
        Closed -= OnProgressClosed;
        _closed = true;
        if (!_completedByHost)
        {
            Cancelled = true;
            _onCancel?.Invoke();
        }
    }
}
