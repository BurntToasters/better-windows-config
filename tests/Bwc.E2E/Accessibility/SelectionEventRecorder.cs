using Bwc.E2E.Controls;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;
using FlaUI.Core.Identifiers;

namespace Bwc.E2E.Accessibility;

/// <summary>
/// Listens for the UI Automation selection events below a list or a tree, as a screen reader does. An entry is the kind
/// of the event and the name of the element it came from, for example "Selected:Alpha". The handlers run on threads of
/// UI Automation, so the name is read there and the entries are kept under a lock.
/// </summary>
internal sealed class SelectionEventRecorder : IDisposable
{
    internal const string Selected = "Selected";
    internal const string Added = "Added";
    internal const string Removed = "Removed";
    internal const string Invalidated = "Invalidated";

    // Events that should not be there arrive a moment after the expected ones, so the reader waits this long for them.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly List<string> _entries = [];
    private readonly List<AutomationEventHandlerBase> _handlers = [];

    internal SelectionEventRecorder(AutomationElement root)
    {
        var library = root.Automation.EventLibrary;
        Listen(root, library.SelectionItem.ElementSelectedEvent, Selected);
        Listen(root, library.SelectionItem.ElementAddedToSelectionEvent, Added);
        Listen(root, library.SelectionItem.ElementRemovedFromSelectionEvent, Removed);
        Listen(root, library.Selection.InvalidatedEvent, Invalidated);
    }

    private int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// The events since the last call, in the order they arrived. Waits until the expected number is there, and then a
    /// moment longer, so one event too many is returned too.
    /// </summary>
    internal string[] Take(int expected)
    {
        _ = ControlTestSupport.WaitUntil(() => Count >= expected, Timeout);
        Thread.Sleep(Settle);
        lock (_gate)
        {
            string[] taken = [.. _entries];
            _entries.Clear();
            return taken;
        }
    }

    public void Dispose()
    {
        foreach (AutomationEventHandlerBase handler in _handlers)
        {
            try
            {
                handler.Dispose();
            }
            catch (Exception)
            {
                // The app can be gone already. Its handlers go with it.
            }
        }
    }

    private void Listen(AutomationElement root, EventId id, string kind) =>
        _handlers.Add(root.RegisterAutomationEvent(id, TreeScope.Subtree, (element, _) =>
        {
            string entry = kind + ":" + ControlTestSupport.SafeName(element);
            lock (_gate)
            {
                _entries.Add(entry);
            }
        }));
}
