using System.Text;
using Microsoft.UI.Xaml.Controls;

namespace Bwc.UI.Dialogs;

/// <summary>
/// The text of an edit together with the stored text it was filled from. A WinUI box does not keep every text: with one
/// line it cuts the text at the first line break, and with more lines it returns CR for each line end. So the text of a
/// box alone cannot say what was stored, or whether the user changed it. This class can: it lets a box with a line break
/// hold all its lines, it knows an edit of the user from what the box did, and it gives back the stored line ends of the
/// text that was not edited.
/// </summary>
public sealed class ClassicEditText
{
    /// <summary>The characters at which a one-line box can end the text: LF, VT, FF, CR, NEL, LS, and PS.</summary>
    private const string LineBreaks = "\n\v\f\r\u0085\u2028\u2029";

    private readonly TextBox _box;
    private readonly bool _acceptsReturn;
    private string _stored = string.Empty;
    private string _shown = string.Empty;

    /// <summary>Takes the box as its template made it. Fill it with <see cref="Load"/>.</summary>
    public ClassicEditText(TextBox box)
    {
        ArgumentNullException.ThrowIfNull(box);
        _box = box;
        _acceptsReturn = box.AcceptsReturn;
    }

    /// <summary>True when the user changed the text since <see cref="Load"/>.</summary>
    public bool IsChanged
    {
        get
        {
            // The box can turn a line break into another one at any time after the load, so the kind of a line break is
            // not compared.
            string text = Fold(_box.Text ?? string.Empty);
            return !string.Equals(text, _shown, StringComparison.Ordinal) &&
                !string.Equals(text, Fold(_stored), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The text to save: the stored text while the user changed nothing, else the edited text. The line ends the user did
    /// not touch stay as they were stored, and a new one is like the first line end of the stored text, or CR LF.
    /// </summary>
    public string Text => IsChanged ? Merge(Fold(_box.Text ?? string.Empty)) : _stored;

    /// <summary>
    /// Shows a stored text. A box for one line takes line breaks only while its text has one, so Enter stays the key of
    /// the dialog for any other text.
    /// </summary>
    public void Load(string? text)
    {
        _stored = text ?? string.Empty;
        _box.AcceptsReturn = _acceptsReturn || HasLineBreak(_stored);
        _box.Text = _stored;
        _shown = Fold(_box.Text ?? string.Empty);
    }

    /// <summary>True when a one-line box would not show the whole text.</summary>
    public static bool HasLineBreak(string? text) => text.AsSpan().IndexOfAny(LineBreaks) >= 0;

    /// <summary>The text with CR LF for each line end. A box with more lines returns CR only.</summary>
    public static string WithCrLf(string? text) => WithLineEnd(text ?? string.Empty, "\r\n", "\r\n");

    /// <summary>The text with CR for each line break of any kind, so it has one character for each line break.</summary>
    private static string Fold(string text) => WithLineEnd(text, "\r", LineBreaks);

    private static string WithLineEnd(string text, string lineEnd, string lineBreaks)
    {
        if (text.AsSpan().IndexOfAny(lineBreaks) < 0)
        {
            return text;
        }

        var result = new StringBuilder(text.Length + 16);
        for (int i = 0; i < text.Length; i++)
        {
            if (!lineBreaks.Contains(text[i]))
            {
                _ = result.Append(text[i]);
                continue;
            }

            _ = result.Append(lineEnd);
            i += IsPair(text, i) ? 1 : 0;
        }

        return result.ToString();
    }

    private static bool IsPair(string text, int index) =>
        text[index] == '\r' && index + 1 < text.Length && text[index + 1] == '\n';

    /// <summary>
    /// The stored text with the edit in it. The start and the end that the box still shows as before come from the stored
    /// text, and only the part between them comes from the box.
    /// </summary>
    private string Merge(string edited)
    {
        string lineEnd = FirstLineEnd(_stored);
        if (StoredPositions() is not { } positions)
        {
            return WithLineEnd(edited, lineEnd, "\r");
        }

        int shorter = Math.Min(_shown.Length, edited.Length);
        int start = 0;
        while (start < shorter && _shown[start] == edited[start])
        {
            start++;
        }

        int end = 0;
        while (end < shorter - start && _shown[_shown.Length - 1 - end] == edited[edited.Length - 1 - end])
        {
            end++;
        }

        return string.Concat(
            _stored.AsSpan(0, positions[start]),
            WithLineEnd(edited[start..(edited.Length - end)], lineEnd, "\r"),
            _stored.AsSpan(positions[_shown.Length - end]));
    }

    /// <summary>
    /// For each position in the shown text the position in the stored text. A stored CR LF is one character there, and any
    /// other character is one for one. Null when the box shows the text in another way, for example cut.
    /// </summary>
    private int[]? StoredPositions()
    {
        var positions = new int[_shown.Length + 1];
        int stored = 0;
        for (int shown = 0; shown < _shown.Length; shown++)
        {
            if (stored >= _stored.Length)
            {
                return null;
            }

            positions[shown] = stored;
            stored += IsPair(_stored, stored) ? 2 : 1;
        }

        positions[_shown.Length] = stored;
        return stored == _stored.Length ? positions : null;
    }

    private static string FirstLineEnd(string text)
    {
        int index = text.AsSpan().IndexOfAny('\r', '\n');
        return index < 0 || IsPair(text, index) ? "\r\n" : text[index].ToString();
    }
}
