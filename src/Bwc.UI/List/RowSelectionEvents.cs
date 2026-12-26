using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;

namespace Bwc.UI.List;

/// <summary>
/// Tells UI Automation clients about a changed selection. The keyboard focus stays on the control and only a row number
/// moves, so these events are all a screen reader hears. The control calls <see cref="Before"/>, changes its selection and
/// calls <see cref="Raise"/>; a refresh of the rows or a recycled row element raises nothing. Failure modes:
/// docs/failure-modes/accessibility.md section 2.3.
/// </summary>
/// <typeparam name="TRow">What the control keeps in its selection: a row object or a row number.</typeparam>
internal sealed class RowSelectionEvents<TRow>
    where TRow : notnull
{
    // The InvalidateLimit of the UI Automation guidelines: more changes raise one event of the container.
    private const int InvalidateLimit = 20;

    private readonly FrameworkElement _list;
    private readonly Func<TRow, FrameworkElement?> _realizedRow;

    // Events of rows that have no element yet. End selects a row before the layout makes its element.
    private readonly Dictionary<TRow, AutomationEvents> _waiting = [];

    /// <param name="list">The control. It is the container of the selection.</param>
    /// <param name="realizedRow">Gives the element of a row, or null when the row is not realized.</param>
    public RowSelectionEvents(FrameworkElement list, Func<TRow, FrameworkElement?> realizedRow)
    {
        _list = list;
        _realizedRow = realizedRow;
    }

    /// <summary>The selection before a change. Null when no client listens, and then the change costs nothing more.</summary>
    public HashSet<TRow>? Before(IReadOnlyCollection<TRow> selected) => ClientListens() ? [.. selected] : null;

    /// <summary>Raises the events for the step from <paramref name="before"/> to the selection now.</summary>
    public void Raise(HashSet<TRow>? before, IReadOnlyCollection<TRow> after)
    {
        _waiting.Clear();
        if (before is null)
        {
            return;
        }

        if (after.Count == 1)
        {
            RaiseSingle(before, after.First());
            return;
        }

        HashSet<TRow> now = [.. after];
        List<TRow> removed = before.Where(row => !now.Contains(row)).ToList();
        List<TRow> added = now.Where(row => !before.Contains(row)).ToList();
        if (removed.Count + added.Count > InvalidateLimit)
        {
            RowPeers.For(_list)?.RaiseAutomationEvent(AutomationEvents.SelectionPatternOnInvalidated);
            return;
        }

        foreach (TRow row in removed)
        {
            RaiseRemoved(row, AutomationEvents.SelectionItemPatternOnElementRemovedFromSelection);
        }

        foreach (TRow row in added)
        {
            RaiseNowOrLater(row, AutomationEvents.SelectionItemPatternOnElementAddedToSelection);
        }
    }

    /// <summary>
    /// A row got its element. An event that waited for it is raised after the layout pass, unless the selection changed
    /// again.
    /// </summary>
    public void Prepared(TRow row)
    {
        if (_waiting.Count == 0 || !_waiting.ContainsKey(row))
        {
            return;
        }

        _ = _list.DispatcherQueue.TryEnqueue(() =>
        {
            if (_realizedRow(row) is { } element && _waiting.Remove(row, out AutomationEvents waiting))
            {
                RaiseOn(element, isSelected: true, waiting);
            }
        });
    }

    /// <summary>The rows were replaced. Nothing that waits belongs to the new rows.</summary>
    public void Reset() => _waiting.Clear();

    /// <summary>One selected row, the usual case. The event tells the client that no other row is selected.</summary>
    private void RaiseSingle(HashSet<TRow> before, TRow row)
    {
        if (before.Count == 1 && before.Contains(row))
        {
            return;
        }

        if (before.Count <= InvalidateLimit)
        {
            foreach (TRow old in before.Where(old => !old.Equals(row)))
            {
                RaiseRemoved(old, automationEvent: null);
            }
        }

        RaiseNowOrLater(row, AutomationEvents.SelectionItemPatternOnElementSelected);
    }

    private void RaiseNowOrLater(TRow row, AutomationEvents automationEvent)
    {
        if (_realizedRow(row) is { } element)
        {
            RaiseOn(element, isSelected: true, automationEvent);
        }
        else
        {
            _waiting[row] = automationEvent;
        }
    }

    /// <summary>A row that left the selection while it is scrolled away has nothing on screen to tell about.</summary>
    private void RaiseRemoved(TRow row, AutomationEvents? automationEvent)
    {
        if (_realizedRow(row) is { } element)
        {
            RaiseOn(element, isSelected: false, automationEvent);
        }
    }

    private static void RaiseOn(FrameworkElement element, bool isSelected, AutomationEvents? automationEvent)
    {
        if (RowPeers.For(element) is not { } peer)
        {
            return;
        }

        peer.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, !isSelected, isSelected);
        if (automationEvent is { } raised)
        {
            peer.RaiseAutomationEvent(raised);
        }
    }

    private static bool ClientListens() =>
        AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected) ||
        AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementAddedToSelection) ||
        AutomationPeer.ListenerExists(AutomationEvents.SelectionItemPatternOnElementRemovedFromSelection) ||
        AutomationPeer.ListenerExists(AutomationEvents.SelectionPatternOnInvalidated) ||
        AutomationPeer.ListenerExists(AutomationEvents.PropertyChanged);
}
