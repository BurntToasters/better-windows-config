using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Bwc.E2E.Print;

/// <summary>
/// Where the text of a PDF from "Microsoft Print to PDF" is on its pages, in the units of its page content (1/96 inch).
/// GDI fills the box of each line before it draws the text, so the boxes give the exact ends of the lines.
/// </summary>
/// <param name="PageWidth">The width of the page.</param>
/// <param name="Left">The left end of the first text box.</param>
/// <param name="Right">The right end of the longest line on any page.</param>
/// <param name="MostRepeatedGlyph">How many times the most frequent glyph that is no space is drawn.</param>
internal sealed record PdfTextArea(double PageWidth, double Left, double Right, int MostRepeatedGlyph)
{
    /// <summary>Null while the file is absent, not complete, or in another form than the one the printer writes.</summary>
    internal static PdfTextArea? TryRead(string path)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        // Latin-1 keeps one character for each byte, so an index in the text is an index in the file.
        string text = Encoding.Latin1.GetString(bytes);
        Match media = Regex.Match(text, @"/MediaBox \[ [\d.]+ [\d.]+ ([\d.]+) ");
        if (!text.Contains("%%EOF", StringComparison.Ordinal) || !media.Success)
        {
            return null;
        }

        double left = double.MaxValue;
        double right = 0;
        var glyphs = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match stream in Regex.Matches(text, @"/Filter /FlateDecode\s+/Length (\d+)\s+>>\s+stream\r?\n"))
        {
            string content = Inflate(bytes, stream.Index + stream.Length, int.Parse(stream.Groups[1].Value, CultureInfo.InvariantCulture));
            foreach (Match corner in Regex.Matches(content, @"^([\d.]+) [\d.]+ [ml]\r?$", RegexOptions.Multiline))
            {
                double x = double.Parse(corner.Groups[1].Value, CultureInfo.InvariantCulture);
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }

            string font = string.Empty;
            foreach (Match token in Regex.Matches(content, @"(/\S+) [\d.]+ Tf|<([0-9A-F]{4})>"))
            {
                if (token.Groups[1].Success)
                {
                    font = token.Groups[1].Value;
                }
                else
                {
                    string glyph = font + token.Groups[2].Value;
                    glyphs[glyph] = glyphs.GetValueOrDefault(glyph) + 1;
                }
            }
        }

        // The dashes and spaces of a one-value report are far fewer than the characters of a long value.
        return right == 0
            ? null
            : new PdfTextArea(
                double.Parse(media.Groups[1].Value, CultureInfo.InvariantCulture) * 96 / 72,
                left,
                right,
                glyphs.Count == 0 ? 0 : glyphs.Values.Max());
    }

    private static string Inflate(byte[] bytes, int start, int length)
    {
        using var source = new MemoryStream(bytes, start, Math.Min(length, bytes.Length - start));
        using var inflate = new ZLibStream(source, CompressionMode.Decompress);
        using var target = new MemoryStream();
        inflate.CopyTo(target);
        return Encoding.Latin1.GetString(target.ToArray());
    }
}
