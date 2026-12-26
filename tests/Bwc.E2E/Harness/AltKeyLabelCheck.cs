using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;

namespace Bwc.E2E.Harness;

/// <summary>
/// Checks that the labels of a window are drawn, and that one press of Alt does not change them. UI Automation gives the
/// name of a label and not what is on the screen, so a label that is drawn empty or with an old text looks right to
/// every other check. The window is photographed before and after Alt, and the text pixels of each label are compared
/// (docs/failure-modes/e2e-harness.md, section 65).
/// </summary>
internal static class AltKeyLabelCheck
{
    /// <summary>One visible label. The rectangle is in pixels of the picture.</summary>
    internal readonly record struct Label(string Id, string Name, Rectangle Bounds)
    {
        internal bool HasName => !string.IsNullOrWhiteSpace(Name);

        public override string ToString() => $"'{Name}'{(Id.Length > 0 ? $" ({Id})" : string.Empty)}";
    }

    // A pixel is text when its brightness differs from the background of the label by more than this part of the scale.
    private const double InkDifference = 0.2;

    // The fewest text pixels of a readable label. A single mark, such as a colon, can have one.
    private const int LeastInk = 12;

    // The part of the text pixels that must still be there after Alt, without the rows of the access key line.
    private const double KeptShare = 0.9;

    // The part that must be there with those rows, so a label of few rows cannot disappear in them.
    private const double KeptShareWithLine = 0.5;

    /// <summary>
    /// Presses and releases Alt in <paramref name="window"/> and records <c>&lt;checkId&gt;.labels-drawn</c> and
    /// <c>&lt;checkId&gt;.alt-keeps-labels</c>. The two pictures are written to <paramref name="folder"/>.
    /// <paramref name="ignore"/> holds the automation ids of labels that change by themselves, such as a clock.
    /// Returns true when both checks passed.
    /// </summary>
    internal static bool Run(
        string checkId,
        AutomationElement window,
        IntPtr hwnd,
        string folder,
        IReadOnlyCollection<string>? ignore = null)
    {
        string drawnId = checkId + ".labels-drawn";
        string keptId = checkId + ".alt-keeps-labels";
        try
        {
            Directory.CreateDirectory(folder);
            using Bitmap before = WindowCapture.CaptureWindow(hwnd);
            Point origin = Origin(hwnd);
            List<Label> labels = VisibleLabels(window, origin, before.Size, ignore);
            string beforePath = Save(before, folder, checkId + "-before-alt.png");
            if (labels.Count == 0)
            {
                return E2EResults.Record(drawnId, false, $"No visible label was found. Picture: {beforePath}");
            }

            IReadOnlyList<string> missing = NotDrawn(before, labels);
            bool drawn = E2EResults.Record(
                drawnId,
                missing.Count == 0,
                $"{labels.Count(label => label.HasName)} named labels of {labels.Count}. " +
                $"{(missing.Count == 0 ? "Each one is drawn." : string.Join("; ", missing))} Picture: {beforePath}");

            // The guard records its own failed check, with the window that had the foreground.
            if (!ForegroundGuard.Ensure(hwnd, checkId + ".foreground"))
            {
                return false;
            }

            PressAlt();
            using Bitmap after = WindowCapture.CaptureWindow(hwnd);
            string afterPath = Save(after, folder, checkId + "-after-alt.png");
            var problems = new List<string>(Renamed(labels, VisibleLabels(window, Origin(hwnd), after.Size, ignore)));
            problems.AddRange(Changed(before, after, labels, Win32.DpiOf(hwnd) / 96.0));
            bool kept = E2EResults.Record(
                keptId,
                problems.Count == 0,
                $"{(problems.Count == 0 ? $"{labels.Count} labels look the same after Alt." : string.Join("; ", problems))} Picture: {afterPath}");
            return drawn && kept;
        }
        catch (WindowCapture.NotJudgedException ex)
        {
            // Without its pixels nothing is known about the labels, and that is what this check is for.
            return E2EResults.Record(keptId, false, $"The window could not be photographed: {ex.Message}");
        }
    }

    /// <summary>The named labels that have no readable text in the picture.</summary>
    internal static IReadOnlyList<string> NotDrawn(Bitmap picture, IReadOnlyList<Label> labels)
    {
        var problems = new List<string>();
        foreach (Label label in labels.Where(label => label.HasName))
        {
            int least = label.Name.Trim().Length == 1 ? 1 : LeastInk;
            int ink = Count(InkOf(picture, label.Bounds));
            if (ink < least)
            {
                problems.Add($"{label} is not drawn ({ink} text pixels in {label.Bounds})");
            }
        }

        return problems;
    }

    /// <summary>The labels whose text looks different in the second picture. An access key line may come or go.</summary>
    internal static IReadOnlyList<string> Changed(Bitmap before, Bitmap after, IReadOnlyList<Label> labels, double dpiScale)
    {
        var problems = new List<string>();
        int lineRows = (int)Math.Ceiling(dpiScale) + 1;
        foreach (Label label in labels)
        {
            bool[,] old = InkOf(before, label.Bounds);
            bool[,] now = InkOf(after, label.Bounds);
            int oldInk = Count(old);
            int nowInk = Count(now);
            if (!label.HasName)
            {
                if (oldInk == 0 && nowInk > 0)
                {
                    problems.Add($"a label without a name{(label.Id.Length > 0 ? $" ({label.Id})" : string.Empty)} shows a text after Alt ({nowInk} text pixels)");
                }

                continue;
            }

            if (oldInk == 0)
            {
                // There is nothing to compare. NotDrawn reports it.
                continue;
            }

            (double withoutLine, double whole) = KeptShares(old, now, lineRows);
            if (withoutLine < KeptShare || whole < KeptShareWithLine)
            {
                problems.Add($"{label} looks different after Alt: {whole:P0} of its {oldInk} text pixels are left, and it has {nowInk} now");
            }
        }

        return problems;
    }

    // The part of the old text pixels that is still there: without the few neighboring rows that lost the most, which
    // may hold the access key line, and in all rows.
    private static (double WithoutLine, double Whole) KeptShares(bool[,] old, bool[,] now, int lineRows)
    {
        int rows = old.GetLength(0);
        var inkInRow = new int[rows];
        var lostInRow = new int[rows];
        for (int y = 0; y < rows; y++)
        {
            for (int x = 0; x < old.GetLength(1); x++)
            {
                if (old[y, x])
                {
                    inkInRow[y]++;
                    lostInRow[y] += now[y, x] ? 0 : 1;
                }
            }
        }

        int ink = inkInRow.Sum();
        int lost = lostInRow.Sum();
        int worst = Enumerable.Range(0, rows).MaxBy(y => lostInRow.Skip(y).Take(lineRows).Sum());
        int inkOutside = ink - inkInRow.Skip(worst).Take(lineRows).Sum();
        int lostOutside = lost - lostInRow.Skip(worst).Take(lineRows).Sum();
        double whole = 1 - ((double)lost / ink);
        return (inkOutside == 0 ? whole : 1 - ((double)lostOutside / inkOutside), whole);
    }

    private static int Count(bool[,] ink) => ink.Cast<bool>().Count(isInk => isInk);

    // Which pixels of the area are text. The most common color is the background.
    private static bool[,] InkOf(Bitmap picture, Rectangle area)
    {
        area.Intersect(new Rectangle(Point.Empty, picture.Size));
        if (area.Width <= 0 || area.Height <= 0)
        {
            return new bool[0, 0];
        }

        BitmapData data = picture.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pixels = new int[area.Height, area.Width];
        try
        {
            var row = new int[area.Width];
            for (int y = 0; y < area.Height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), row, 0, area.Width);
                for (int x = 0; x < area.Width; x++)
                {
                    pixels[y, x] = row[x] & 0xFFFFFF;
                }
            }
        }
        finally
        {
            picture.UnlockBits(data);
        }

        double background = Brightness(pixels.Cast<int>().GroupBy(pixel => pixel).MaxBy(group => group.Count())!.Key);
        var ink = new bool[area.Height, area.Width];
        for (int y = 0; y < area.Height; y++)
        {
            for (int x = 0; x < area.Width; x++)
            {
                ink[y, x] = Math.Abs(Brightness(pixels[y, x]) - background) > InkDifference;
            }
        }

        return ink;
    }

    // From 0 (black) to 1 (white).
    private static double Brightness(int rgb) =>
        ((0.299 * ((rgb >> 16) & 0xFF)) + (0.587 * ((rgb >> 8) & 0xFF)) + (0.114 * (rgb & 0xFF))) / 255.0;

    private static void PressAlt()
    {
        try
        {
            Keyboard.Press(VirtualKeyShort.ALT);
            Thread.Sleep(150);
        }
        finally
        {
            Keyboard.Release(VirtualKeyShort.ALT);
        }

        Thread.Sleep(150);
    }

    private static Point Origin(IntPtr hwnd) =>
        Win32.GetWindowRect(hwnd, out Win32.NativeRect rect)
            ? new Point(rect.Left, rect.Top)
            : throw new InvalidOperationException("GetWindowRect failed.");

    private static string Save(Bitmap picture, string folder, string name)
    {
        string path = Path.Combine(folder, name);
        picture.Save(path, ImageFormat.Png);
        return path;
    }

    private static List<Label> VisibleLabels(AutomationElement window, Point origin, Size picture, IReadOnlyCollection<string>? ignore)
    {
        var labels = new List<Label>();
        foreach (AutomationElement element in window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)))
        {
            try
            {
                string id = element.Properties.AutomationId.ValueOrDefault ?? string.Empty;
                if (element.Properties.IsOffscreen.ValueOrDefault || (id.Length > 0 && ignore?.Contains(id) == true))
                {
                    continue;
                }

                Rectangle bounds = element.BoundingRectangle;
                bounds.Offset(-origin.X, -origin.Y);
                bounds.Intersect(new Rectangle(Point.Empty, picture));
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    labels.Add(new Label(id, element.Properties.Name.ValueOrDefault ?? string.Empty, bounds));
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                // The label left the window while it was read. The second list then says that it is gone.
            }
        }

        return labels;
    }

    // The labels that are gone or have another name after Alt. The pictures are of no use for them.
    private static IEnumerable<string> Renamed(List<Label> before, List<Label> after)
    {
        ILookup<(string, Rectangle), string> now = after.ToLookup(label => (label.Id, label.Bounds), label => label.Name);
        foreach (Label label in before)
        {
            string[] names = now[(label.Id, label.Bounds)].ToArray();
            if (names.Length == 0)
            {
                yield return $"{label} is gone or has moved after Alt";
            }
            else if (!names.Contains(label.Name, StringComparer.Ordinal))
            {
                yield return $"{label} has the name '{names[0]}' after Alt";
            }
        }
    }
}
