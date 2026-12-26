using Bwc.E2E.Controls;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.EventHandlers;

namespace Bwc.E2E.Hub;

/// <summary>
/// Listens for the event that tells a screen reader to read a changed text, below one window. An entry is the text of the
/// element at that moment. The handler runs on a thread of UI Automation, so the entries are kept under a lock.
/// </summary>
internal sealed class LiveRegionRecorder : IDisposable
{
    // An event that should not be there arrives a moment after the expected one, so the reader waits this long for it.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly List<string> _entries = [];
    private readonly AutomationEventHandlerBase _handler;

    internal LiveRegionRecorder(AutomationElement root)
    {
        _handler = root.RegisterAutomationEvent(root.Automation.EventLibrary.Element.LiveRegionChangedEvent, TreeScope.Subtree, (element, _) =>
        {
            string text = ControlTestSupport.SafeName(element);
            lock (_gate)
            {
                _entries.Add(text);
            }
        });
    }

    /// <summary>The texts since the last call. Waits for the given number, and then a moment longer.</summary>
    internal string[] Take(int atLeast)
    {
        _ = ControlTestSupport.WaitUntil(() => Count >= atLeast, Timeout);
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
        try
        {
            _handler.Dispose();
        }
        catch (Exception)
        {
            // The window can be gone already. Its handlers go with it.
        }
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
}
