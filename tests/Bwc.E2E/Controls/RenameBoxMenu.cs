using Bwc.E2E.ContextMenus;
using Bwc.E2E.Harness;
using Bwc.E2E.List;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;

namespace Bwc.E2E.Controls;

/// <summary>
/// The check the tree and the value list share for the edit menu of the rename box. Failure modes:
/// docs/failure-modes/tree.md, "Rename box: what counts as a change".
/// </summary>
internal static class RenameBoxMenu
{
    /// <summary>
    /// Right clicks the open rename box, which holds a half typed name. The name must not be written, the box must stay
    /// open, and after the menu closes the edit goes on and Enter writes the final name.
    /// </summary>
    internal static void Check(
        AppSession session,
        string boxId,
        string checkId,
        Func<bool> untouched,
        string finalName,
        Func<bool> renamed)
    {
        using var menus = new ContextMenuDriver(session);
        AutomationElement? box = session.Find(boxId);
        bool clicked = menus.RightClick(box);
        MenuSnapshot? menu = menus.WaitForMenu(TimeSpan.FromSeconds(5));

        // A wrong commit runs off the UI thread, so it needs a moment to arrive.
        Thread.Sleep(1200);
        bool open = session.Find(boxId) is not null;
        bool kept = untouched();
        E2EResults.Record(
            checkId + ".menu-open",
            clicked && menu is not null && open && kept,
            $"Right click sent={clicked}; menu=[{string.Join(", ", menu?.Names ?? [])}]; box still open={open}; the name is not written={kept}.");

        ControlTestSupport.SendKeys(session, "ESCAPE");
        bool closed = menus.WaitForNoMenu();
        Thread.Sleep(500);
        open = session.Find(boxId) is not null;
        E2EResults.Record(
            checkId + ".menu-closed",
            closed && open && untouched(),
            $"Escape closed the menu={closed}; box still open={open}; the name is not written={untouched()}.");
        if (!open)
        {
            return;
        }

        _ = ControlTestSupport.EnsureForeground(session);
        RawKeyboard.WithHeld(RawKeyboard.Control, () => RawKeyboard.Tap(RawKeyboard.A));
        Keyboard.Type(finalName);
        ControlTestSupport.SendKeys(session, "RETURN");
        bool done = ControlTestSupport.WaitUntil(renamed, TimeSpan.FromSeconds(10));
        E2EResults.Record(checkId + ".edit-goes-on", done, $"The text typed after the menu reached the box and Enter wrote '{finalName}'={done}.");
    }
}
