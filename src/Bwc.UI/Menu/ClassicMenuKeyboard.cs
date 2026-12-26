using System.Diagnostics;
using System.Runtime.InteropServices;
using Bwc.UI.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Bwc.UI.Menu;

/// <summary>
/// Win32-style menu-bar keyboard model for a WinUI MenuBar:
///   Alt press and release alone, or F10  -> activate the bar (first item focused)
///   Alt+mnemonic, or a bare mnemonic while the bar is active -> open that top-level flyout
///   Esc (bar active)   -> restore the focus that was active before activation
///   Left/Right (bar active) -> previous/next top-level item through the XAML XYFocus ring
///   Down (bar active)  -> open that item's flyout (HandleKeyFromXaml)
///   Esc (flyout or submenu open) -> passed through so XAML closes it; the bar or the popup stays active
///   Tab or F6 (bar active) -> the bar goes idle and the key does its normal work
///   A popup closes for another reason (a command ran, a click outside) -> the bar goes idle and the focus goes back
///   A mouse button pressed while Alt is down -> the release of Alt does not activate the bar
///   Letter (flyout open) -> the innermost open popup is searched for that access key. An enabled leaf is
///     invoked and the menu closes; a submenu is expanded. A letter with no enabled match does nothing.
///
/// Mnemonic underlines follow the input method: keyboard activation (Alt, F10, or a letter on the
/// bar) sets ClassicMenuState.ShowMnemonics, and a pointer press or the end of menu mode clears it.
///
/// Hook approach: SetWindowSubclass on the top-level HWND and on every descendant HWND. The WinUI
/// keyboard focus lives in a child HWND of the window, so WM_SYSKEYDOWN and WM_KEYDOWN are
/// delivered there. A top-level-only subclass does not see them. Consumed messages are not passed
/// to DefSubclassProc. Arrow keys are the exception: XAML's island input pipeline handles them
/// before the window hook runs, so Down is delivered by the MenuBar PreviewKeyDown handler and
/// Left/Right move through XYFocus.
/// </summary>
public sealed unsafe class ClassicMenuKeyboard : IDisposable
{
    private const nuint HookId = 0x42555755; // 'BWUU'
    private const ushort WaInactive = 0; // The low word of WM_ACTIVATE wParam when the window is deactivated.
    private const nuint SizeMinimized = 1; // The wParam of WM_SIZE when the window is minimized (SIZE_MINIMIZED).
    private const int VkTab = 0x09;
    private const int VkF6 = 0x75;

    private enum Mode
    {
        Idle,
        BarFocused,
        FlyoutOpen,
    }

    private readonly nint _top;
    private readonly IReadOnlyList<MenuBarItem> _items;
    private readonly Action<string>? _onState;
    private readonly List<nint> _hooked = new();
    private readonly List<(MenuBarItem Item, RoutedEventHandler Handler)> _focusHandlers = new();
    private readonly Dictionary<MenuBarItem, FlyoutBase> _popups = new();
    private readonly PointerEventHandler _onRootPointerPressed;
    private readonly GCHandle _self;
    private UIElement? _pointerRoot;
    private bool _altDown;
    private bool _altChord;
    private bool _altButton;
    private bool _suppressSysChar;
    private Mode _mode;
    private int _index;
    private object? _savedFocus;
    private bool _disposed;

    /// <summary>
    /// Creates the router, saves a self handle for the native callback, and hooks the window tree.
    /// </summary>
    /// <param name="topHwnd">Top-level window handle.</param>
    /// <param name="items">Top-level menu bar items, in display order.</param>
    /// <param name="onState">Optional debug callback. It receives Idle, Focused:name, or Open:name.</param>
    public ClassicMenuKeyboard(nint topHwnd, IReadOnlyList<MenuBarItem> items, Action<string>? onState = null)
    {
        _top = topHwnd;
        _items = items;
        _onState = onState;
        _onRootPointerPressed = (_, _) => OnButtonPressed();
        _self = GCHandle.Alloc(this);
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            // Focus can also move between top-level items inside XAML. Keep the state in step.
            RoutedEventHandler handler = (_, _) => OnItemGotFocus(index);
            items[i].GotFocus += handler;
            items[i].LostFocus += OnItemLostFocus;
            items[i].GettingFocus += OnItemGettingFocus;
            _focusHandlers.Add((items[i], handler));

            // The popup is part of the item template, which can be built after this router.
            items[i].Loaded += OnItemLoaded;
            WatchItem(items[i]);
        }

        HookTree(topHwnd);
        Publish();
    }

    /// <summary>
    /// Arrow keys are routed by XAML's island input pipeline before window messages are dispatched,
    /// so the window-procedure hook never sees them. This opens the flyout for Down. Returns true
    /// when the key was consumed.
    /// </summary>
    public bool HandleKeyFromXaml(VirtualKey key)
    {
        if (_mode != Mode.BarFocused || key != VirtualKey.Down || _items.Count == 0)
        {
            return false;
        }

        OpenFlyout(_index);
        return true;
    }

    /// <summary>Hooks a window and all of its descendants. Safe to call repeatedly.</summary>
    public void HookTree(nint hwnd)
    {
        if (hwnd == 0 || _disposed)
        {
            return;
        }

        Hook(hwnd);
        for (var child = Win32.GetWindow(hwnd, Win32.GW_CHILD); child != 0; child = Win32.GetWindow(child, Win32.GW_HWNDNEXT))
        {
            HookTree(child);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var (item, handler) in _focusHandlers)
        {
            item.GotFocus -= handler;
            item.LostFocus -= OnItemLostFocus;
            item.GettingFocus -= OnItemGettingFocus;
            item.Loaded -= OnItemLoaded;
        }

        _focusHandlers.Clear();
        foreach (FlyoutBase popup in _popups.Values)
        {
            popup.Opening -= OnPopupOpening;
            popup.Closed -= OnPopupClosed;
        }

        _popups.Clear();
        _pointerRoot?.RemoveHandler(UIElement.PointerPressedEvent, _onRootPointerPressed);
        _pointerRoot = null;
        foreach (var hwnd in _hooked)
        {
            Win32.RemoveWindowSubclass(hwnd, &SubclassProc, HookId);
        }

        _hooked.Clear();
        _self.Free();
    }

    [UnmanagedCallersOnly]
    private static nint SubclassProc(nint hWnd, uint msg, nuint wParam, nint lParam, nuint id, nuint refData)
    {
        try
        {
            var target = GCHandle.FromIntPtr((nint)refData).Target;
            if (target is ClassicMenuKeyboard self && !self._disposed)
            {
                if (self.Handle(hWnd, msg, wParam, lParam, out var result))
                {
                    return result;
                }
            }
        }
        catch (Exception ex)
        {
            // Exceptions must never unwind into native code.
            Trace.WriteLine("ClassicMenuKeyboard: " + ex);
        }

        return Win32.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>Returns true when the message is consumed; the LRESULT is written to result.</summary>
    private bool Handle(nint hWnd, uint msg, nuint wParam, nint lParam, out nint result)
    {
        result = 0;
        var vk = (int)wParam;
        switch (msg)
        {
            case Win32.WM_SYSKEYDOWN:
            case Win32.WM_KEYDOWN:
            {
                var autoRepeat = (lParam & (1 << 30)) != 0;
                if (vk == Win32.VK_MENU)
                {
                    // Alt itself still goes to DefWindowProc so Alt+Space and Alt+Tab keep working. AltGr arrives as
                    // Ctrl+Alt, so an Alt key-down with Ctrl held does not start an Alt chord.
                    if (!autoRepeat && !IsCtrlDown())
                    {
                        _altDown = true;
                        _altChord = false;
                        _altButton = false;
                    }

                    return false;
                }

                if (vk == Win32.VK_F10 && !IsCtrlOrShiftDown())
                {
                    if (!autoRepeat)
                    {
                        Toggle();
                    }

                    return true;
                }

                if (_altDown && !IsAltDown())
                {
                    // The Alt key-up can go to another window (focus moved during the chord). The flag is only
                    // trusted while Alt is really down.
                    ClearAltState();
                }

                if (_altDown)
                {
                    _altChord = true;
                    if (!IsCtrlDown() && TryMnemonic(vk))
                    {
                        // Only a WM_SYSKEYDOWN is followed by a WM_SYSCHAR for the same key.
                        if (msg == Win32.WM_SYSKEYDOWN)
                        {
                            _suppressSysChar = true;
                        }

                        return true;
                    }

                    return false;
                }

                switch (_mode)
                {
                    case Mode.BarFocused:
                        if (vk == Win32.VK_ESCAPE)
                        {
                            Deactivate();
                            return true;
                        }

                        if (vk == VkTab || vk == VkF6)
                        {
                            // Tab and F6 move the focus out of the bar. The bar goes idle and the key
                            // does its normal work.
                            GoIdle();
                            return false;
                        }

                        if (vk == Win32.VK_DOWN || vk == Win32.VK_RETURN || vk == Win32.VK_SPACE)
                        {
                            OpenFlyout(_index);
                            return true;
                        }

                        return TryMnemonic(vk);
                    case Mode.FlyoutOpen:
                        // XAML closes the open popup on Esc. A submenu closes first, as in a Win32 menu, and then the
                        // popup and the bar stay active.
                        if (vk == Win32.VK_ESCAPE)
                        {
                            MenuBarItem? open = OpenTopLevelItem();
                            if (open is null)
                            {
                                // The popup has just closed and the queued check has not run yet.
                                EndMenuAfterPopup();
                                return false;
                            }

                            if (FindExpandedSubItem(open.Items) is not null)
                            {
                                return false;
                            }

                            _mode = Mode.BarFocused;
                            Publish();
                            return false;
                        }

                        return TryPopupMnemonic(vk);
                    default:
                        // A popup can be open without menu mode (a pointer opened it). A letter then
                        // works in that popup, as it does in a Win32 menu. With no popup open this
                        // returns false, so ordinary typing in the tree is not taken.
                        return TryPopupMnemonic(vk);
                }
            }

            case Win32.WM_KEYUP:
            case Win32.WM_SYSKEYUP:
                if (vk == Win32.VK_MENU)
                {
                    // An Alt key-up with no key-down in this window leaves _altDown false, so it is ignored.
                    var alone = _altDown && !_altChord;
                    var withButton = _altDown && _altButton;
                    _altDown = false;
                    if (alone)
                    {
                        Toggle();
                        return true;
                    }

                    // XAML does not count the button press. It would show its own access keys, and the next letter would
                    // run one of them.
                    return withButton;
                }

                return false;

            case Win32.WM_SYSCHAR:
                if (_suppressSysChar)
                {
                    _suppressSysChar = false;
                    return true;
                }

                return false;

            case Win32.WM_LBUTTONDOWN:
            case Win32.WM_RBUTTONDOWN:
            case Win32.WM_MBUTTONDOWN:
                OnButtonPressed();
                return false;

            case Win32.WM_ACTIVATE:
                // Losing activation ends menu mode and the Alt state. The low word is WA_INACTIVE; the high word is set
                // when the window is minimized, so the whole value is not compared. Only the top-level window reports
                // it, so a descendant WM_ACTIVATE does not clear the state.
                if ((ushort)wParam == WaInactive && hWnd == _top)
                {
                    EndMenuOnDeactivation();
                }

                return false;

            case Win32.WM_SIZE:
                // A minimize that is restored at once can send no WM_ACTIVATE with WA_INACTIVE. The top-level window
                // then gets WM_SIZE with SIZE_MINIMIZED, which ends the Alt state and menu mode the same way. The
                // message is not consumed.
                if (wParam == SizeMinimized && hWnd == _top)
                {
                    EndMenuOnDeactivation();
                }

                return false;

            default:
                return false;
        }
    }

    private void Hook(nint hwnd)
    {
        if (_hooked.Contains(hwnd))
        {
            return;
        }

        if (Win32.SetWindowSubclass(hwnd, &SubclassProc, HookId, (nuint)GCHandle.ToIntPtr(_self)) != 0)
        {
            _hooked.Add(hwnd);
        }
    }

    private static bool IsCtrlOrShiftDown()
    {
        return (Win32.GetKeyState(Win32.VK_CONTROL) & 0x8000) != 0
            || (Win32.GetKeyState(Win32.VK_SHIFT) & 0x8000) != 0;
    }

    private static bool IsCtrlDown() => (Win32.GetKeyState(Win32.VK_CONTROL) & 0x8000) != 0;

    private static bool IsAltDown() => (Win32.GetKeyState(Win32.VK_MENU) & 0x8000) != 0;

    /// <summary>Clears the Alt flag, the Alt chord flag and the flag that suppresses the next system character.</summary>
    private void ClearAltState()
    {
        _altDown = false;
        _altChord = false;
        _altButton = false;
        _suppressSysChar = false;
    }

    /// <summary>
    /// Clears the Alt state, and leaves menu mode when it is on. Shared by a deactivation (WM_ACTIVATE, WA_INACTIVE)
    /// and a minimize (WM_SIZE, SIZE_MINIMIZED), which both take the focus away from the bar.
    /// </summary>
    private void EndMenuOnDeactivation()
    {
        ClearAltState();
        if (_mode != Mode.Idle)
        {
            Deactivate();
        }
    }

    private void Toggle()
    {
        if (_items.Count == 0)
        {
            return;
        }

        if (_mode == Mode.Idle)
        {
            ActivateBar(0);
        }
        else
        {
            Deactivate();
        }
    }

    private void ActivateBar(int index)
    {
        if (_items.Count == 0)
        {
            return;
        }

        var root = _items[0].XamlRoot;
        if (root is null)
        {
            return;
        }

        _savedFocus = FocusManager.GetFocusedElement(root);
        _mode = Mode.BarFocused;
        ClassicMenuState.ShowMnemonics = true;
        FocusItem(index);
        Publish();
    }

    /// <summary>
    /// WinUI moves the focus onto the bar item when its popup opens, also for a press of the mouse. The element that had
    /// the focus gets it back when the menu ends, as after the keyboard. Tab onto the bar opens nothing and saves nothing.
    /// </summary>
    private void OnItemGettingFocus(UIElement sender, GettingFocusEventArgs e)
    {
        if (_mode == Mode.Idle && _savedFocus is null && e.FocusState != FocusState.Keyboard &&
            e.OldFocusedElement is Control old and not (MenuBarItem or MenuFlyoutItemBase or MenuFlyoutPresenter))
        {
            _savedFocus = old;
        }
    }

    /// <summary>
    /// XAML handles Tab before the window message exists, so the hook does not see it. When the focus has left the
    /// top-level items in bar mode and no popup is open, the bar goes idle, or the next letter would open a menu.
    /// </summary>
    private void OnItemLostFocus(object sender, RoutedEventArgs e)
    {
        if (_mode != Mode.BarFocused || sender is not MenuBarItem item)
        {
            return;
        }

        // Left and Right move the focus from one item to the next, so the check waits until the focus has settled.
        _ = item.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed && _mode == Mode.BarFocused && !_items.Any(IsFocused) && OpenTopLevelItem() is null)
            {
                GoIdle();
            }
        });
    }

    private void OnItemLoaded(object sender, RoutedEventArgs e)
    {
        if (!_disposed && sender is MenuBarItem item)
        {
            WatchItem(item);
        }
    }

    /// <summary>Follows the popup of a top-level item, and the button presses in the window that shows it.</summary>
    private void WatchItem(MenuBarItem item)
    {
        if (ClassicMenuMetrics.PopupOf(item) is { } popup)
        {
            if (_popups.Remove(item, out FlyoutBase? old))
            {
                old.Opening -= OnPopupOpening;
                old.Closed -= OnPopupClosed;
            }

            popup.Opening += OnPopupOpening;
            popup.Closed += OnPopupClosed;
            _popups[item] = popup;
        }

        if (_pointerRoot is null && item.XamlRoot?.Content is { } root)
        {
            // XAML takes most button presses before a window message exists, and a control can mark them as handled.
            root.AddHandler(UIElement.PointerPressedEvent, _onRootPointerPressed, handledEventsToo: true);
            _pointerRoot = root;
        }
    }

    /// <summary>
    /// A button press leaves keyboard menu mode and hides the mnemonic underlines. During Alt it makes the key press a
    /// chord, as in a Win32 window, so the release of Alt does not activate the bar.
    /// </summary>
    private void OnButtonPressed()
    {
        _altChord |= _altDown;
        _altButton |= _altDown;
        ClassicMenuState.ShowMnemonics = false;
        if (_mode != Mode.Idle)
        {
            _mode = Mode.Idle;
            Publish();
            QueueEndMenuAfterPopup();
        }
    }

    /// <summary>XAML can open the popup of the active bar without this router (Enter on an item, a pointer).</summary>
    private void OnPopupOpening(object? sender, object e)
    {
        if (_mode == Mode.BarFocused)
        {
            _mode = Mode.FlyoutOpen;
            Publish();
        }
    }

    private void OnPopupClosed(object? sender, object e) => QueueEndMenuAfterPopup();

    /// <summary>
    /// Left, Right and a hover close one popup and open the next, and a command can set the focus itself. Low priority
    /// runs after that work.
    /// </summary>
    private void QueueEndMenuAfterPopup()
    {
        if (_items.Count > 0)
        {
            _ = _items[0].DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, EndMenuAfterPopup);
        }
    }

    /// <summary>
    /// Ends menu mode when no popup is open any more. The focus goes back to the element that had it before the bar,
    /// unless a command has already moved it off the bar. Escape sets bar mode before the popup closes, so the bar
    /// stays active then.
    /// </summary>
    private void EndMenuAfterPopup()
    {
        if (_disposed || _mode == Mode.BarFocused || OpenTopLevelItem() is not null)
        {
            return;
        }

        object? saved = _savedFocus;
        GoIdle();
        if (saved is Control control && IsFocusOnBarOrNowhere())
        {
            _ = control.Focus(FocusState.Programmatic);
        }
    }

    private bool IsFocusOnBarOrNowhere() =>
        _items[0].XamlRoot is { } root
            && (FocusManager.GetFocusedElement(root) is null || _items.Any(IsFocused));

    /// <summary>Leaves menu mode without moving the focus. The key that asked for it keeps its normal work.</summary>
    private void GoIdle()
    {
        _mode = Mode.Idle;
        _savedFocus = null;
        ClassicMenuState.ShowMnemonics = false;
        Publish();
    }

    private void Deactivate()
    {
        if (_mode == Mode.FlyoutOpen)
        {
            MenuBarItem? open = OpenTopLevelItem();
            if (open is not null && PeerOf(open) is IExpandCollapseProvider provider)
            {
                provider.Collapse();
            }
        }

        _mode = Mode.Idle;
        ClassicMenuState.ShowMnemonics = false;
        if (_savedFocus is Control control)
        {
            control.Focus(FocusState.Programmatic);
        }

        _savedFocus = null;
        Publish();
    }

    /// <summary>
    /// Handles a letter typed while a popup is open. The innermost open popup is the only one searched,
    /// as in a Win32 menu. Returns true when the key was consumed.
    /// </summary>
    private bool TryPopupMnemonic(int vk)
    {
        if (vk < 'A' || vk > 'Z')
        {
            return false;
        }

        MenuBarItem? top = OpenTopLevelItem();
        if (top is null)
        {
            return false;
        }

        var letter = (char)vk;
        MenuFlyoutSubItem? open = FindExpandedSubItem(top.Items);
        IList<MenuFlyoutItemBase> scope = open is not null ? open.Items : top.Items;

        // Only enabled, visible items in the open popup with this access key. Separators have no key and are skipped.
        // A collapsed item (a command hidden for this node) is not in the menu, so it takes no key.
        var matches = new List<Control>();
        foreach (MenuFlyoutItemBase entry in scope)
        {
            if (entry is MenuFlyoutItem or MenuFlyoutSubItem)
            {
                var control = (Control)entry;
                if (control.IsEnabled && control.Visibility == Visibility.Visible && MatchesAccessKey(control.AccessKey, letter))
                {
                    matches.Add(control);
                }
            }
        }

        if (matches.Count == 0)
        {
            return false;
        }

        // A single match runs at once, as in a Win32 menu. With several, the first press focuses the first
        // match and each further press focuses the next one; Enter then runs the focused item.
        if (matches.Count == 1)
        {
            Activate(matches[0]);
            return true;
        }

        int current = matches.FindIndex(IsFocused);
        matches[(current + 1) % matches.Count].Focus(FocusState.Keyboard);
        return true;
    }

    private void Activate(Control control)
    {
        if (control is MenuFlyoutSubItem sub)
        {
            ExpandSubItem(sub);
            return;
        }

        InvokeLeaf((MenuFlyoutItem)control);
    }

    private static bool IsFocused(Control control)
    {
        return control.XamlRoot is { } root && ReferenceEquals(FocusManager.GetFocusedElement(root), control);
    }

    /// <summary>
    /// The top-level item whose popup is open. The UI Automation expand state of each top-level item is read
    /// every time. The stored index is not used, because Left, Right and a pointer hover can open another
    /// popup without this router being told, so the index can name a menu that is closed.
    /// </summary>
    private MenuBarItem? OpenTopLevelItem()
    {
        foreach (MenuBarItem item in _items)
        {
            if (PeerOf(item) is IExpandCollapseProvider provider
                && provider.ExpandCollapseState == ExpandCollapseState.Expanded)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// Entry point for a letter that reaches the shell through XAML instead of the window hook. Returns
    /// true when the key was consumed by an open popup.
    /// </summary>
    public bool HandlePopupKey(VirtualKey key)
    {
        return TryPopupMnemonic((int)key);
    }

    private static bool MatchesAccessKey(string? accessKey, char letter)
    {
        return !string.IsNullOrEmpty(accessKey)
            && char.ToUpperInvariant(accessKey[0]) == letter;
    }

    /// <summary>The submenu of this popup that UIA reports as expanded, or null when none is open.</summary>
    private static MenuFlyoutSubItem? FindExpandedSubItem(IList<MenuFlyoutItemBase> items)
    {
        foreach (MenuFlyoutItemBase entry in items)
        {
            if (entry is not MenuFlyoutSubItem sub)
            {
                continue;
            }

            if (PeerOf(sub) is IExpandCollapseProvider provider
                && provider.ExpandCollapseState == ExpandCollapseState.Expanded)
            {
                return sub;
            }
        }

        return null;
    }

    private void ExpandSubItem(MenuFlyoutSubItem sub)
    {
        if (PeerOf(sub) is IExpandCollapseProvider provider)
        {
            provider.Expand();
        }
    }

    /// <summary>
    /// Invokes a leaf through its automation peer, which runs the same path as a click and closes the
    /// popup. Menu mode ends after the command, so the mnemonic underlines are hidden.
    /// </summary>
    private void InvokeLeaf(MenuFlyoutItem item)
    {
        // The menu closes first, as it does after a click. The command then runs with the same action a click
        // would run, queued so it starts after this key message has returned rather than inside the window hook.
        // The open top-level item is found before the state changes; _index is stale when a pointer or
        // automation opened the popup, so it cannot name the popup that must close.
        MenuBarItem? open = OpenTopLevelItem();
        _mode = Mode.Idle;
        Control? returnFocus = _savedFocus as Control;
        _savedFocus = null;
        ClassicMenuState.ShowMnemonics = false;
        if (open is not null && PeerOf(open) is IExpandCollapseProvider provider)
        {
            provider.Collapse();
        }

        Publish();
        if (MenuItemActions.TryGet(item, out Action action))
        {
            // The focus goes back to the element that had it before the bar was entered, as Win32 does after a command and
            // as Deactivate does for Escape. It is set in the queued task, after the popup has closed (closing puts the
            // focus on the menu bar item), and before the action, so a command that sets its own focus still wins.
            _ = item.DispatcherQueue.TryEnqueue(() =>
            {
                _ = returnFocus?.Focus(FocusState.Programmatic);
                action();
            });
        }
    }

    private static AutomationPeer? PeerOf(FrameworkElement element)
    {
        return FrameworkElementAutomationPeer.FromElement(element)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
    }

    private void FocusItem(int index)
    {
        _index = index;
        _items[index].Focus(FocusState.Keyboard);
    }

    private void OpenFlyout(int index)
    {
        FocusItem(index);
        PeerFor(index)?.Expand();
        _mode = Mode.FlyoutOpen;
        Publish();
    }

    /// <summary>
    /// Keeps the focus index in step when XAML moves the focus between top-level items, in bar mode or while a
    /// popup is open (Left and Right), so Down and Escape from a popup use the item that is current.
    /// </summary>
    private void OnItemGotFocus(int index)
    {
        if (_mode == Mode.Idle || index == _index)
        {
            return;
        }

        _index = index;
        Publish();
    }

    private bool TryMnemonic(int vk)
    {
        if (vk < 'A' || vk > 'Z')
        {
            return false;
        }

        var letter = ((char)vk).ToString();
        for (var i = 0; i < _items.Count; i++)
        {
            if (string.Equals(_items[i].AccessKey, letter, StringComparison.OrdinalIgnoreCase))
            {
                if (_mode == Mode.Idle)
                {
                    ActivateBar(i);
                }

                OpenFlyout(i);
                return true;
            }
        }

        return false;
    }

    /// <summary>The top-level item's UIA ExpandCollapse peer.</summary>
    private MenuBarItemAutomationPeer? PeerFor(int index)
    {
        if (index < 0 || index >= _items.Count)
        {
            return null;
        }

        var item = _items[index];
        var peer = FrameworkElementAutomationPeer.FromElement(item) ?? FrameworkElementAutomationPeer.CreatePeerForElement(item);
        return peer as MenuBarItemAutomationPeer;
    }

    private void Publish()
    {
        if (_onState is null)
        {
            return;
        }

        if (_items.Count == 0 || _index < 0 || _index >= _items.Count)
        {
            _onState("Idle");
            return;
        }

        var text = _mode switch
        {
            Mode.BarFocused => "Focused:" + _items[_index].Title,
            Mode.FlyoutOpen => "Open:" + _items[_index].Title,
            _ => "Idle",
        };
        _onState(text);
    }
}
