using System.Drawing;
using System.Runtime.InteropServices;
using FlaUI.Core.Input;

namespace Bwc.E2E.Harness;

/// <summary>
/// Mouse input as a mouse sends it, with movements (docs/failure-modes/e2e-harness.md, section 63). FlaUI places the cursor
/// with SetCursorPos. That sends no movement while a button is down, so a drag is a press and a release in one place, and a
/// press that comes without a movement before it is ignored by the first item of a WinUI menu it hits.
/// </summary>
internal static class RealMouse
{
    private const int Steps = 12;
    private static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan PressTime = TimeSpan.FromMilliseconds(150);

    /// <summary>Moves the cursor to a screen point with one input event.</summary>
    public static void MoveTo(Point target)
    {
        int left = GetSystemMetrics(SmXVirtualScreen);
        int top = GetSystemMetrics(SmYVirtualScreen);
        int width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen) - 1);
        int height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen) - 1);
        double x = Math.Clamp((target.X - left) * 65535.0 / width, 0, 65535);
        double y = Math.Clamp((target.Y - top) * 65535.0 / height, 0, 65535);
        mouse_event(
            MouseEventfMove | MouseEventfAbsolute | MouseEventfVirtualDesk,
            (uint)Math.Round(x),
            (uint)Math.Round(y),
            0,
            UIntPtr.Zero);
    }

    /// <summary>Moves the cursor from one point to another in steps. The state of the buttons does not change.</summary>
    public static void Glide(Point from, Point to)
    {
        for (int step = 1; step <= Steps; step++)
        {
            MoveTo(new Point(from.X + ((to.X - from.X) * step / Steps), from.Y + ((to.Y - from.Y) * step / Steps)));
            Thread.Sleep(StepTime);
        }
    }

    /// <summary>Moves onto a point, with a last short movement on it, and clicks it once.</summary>
    public static void Click(Point target)
    {
        MoveTo(new Point(target.X - 2, target.Y));
        Thread.Sleep(StepTime);
        MoveTo(target);
        Thread.Sleep(PressTime);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(StepTime);
        Mouse.Up(MouseButton.Left);
    }

    /// <summary>Presses the left button on one point, moves to the other, waits, and releases it there.</summary>
    public static void Drag(Point from, Point to, TimeSpan hold = default)
    {
        Press(from);
        try
        {
            Glide(from, to);
            Thread.Sleep(PressTime + hold);
        }
        finally
        {
            Mouse.Up(MouseButton.Left);
        }
    }

    /// <summary>Moves onto a point and presses the left button there. The caller releases it.</summary>
    public static void Press(Point at)
    {
        MoveTo(at);
        Thread.Sleep(PressTime);
        Mouse.Down(MouseButton.Left);
        Thread.Sleep(PressTime);
    }

    private const uint MouseEventfMove = 0x0001;
    private const uint MouseEventfAbsolute = 0x8000;
    private const uint MouseEventfVirtualDesk = 0x4000;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
