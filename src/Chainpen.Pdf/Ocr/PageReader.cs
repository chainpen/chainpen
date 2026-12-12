using System.Buffers;
using System.Text;
using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.Pdf.Ocr;

/// <summary>
/// Reads the text on a scanned page (FS-953): renders the page, has the computer's recogniser read it, and returns
/// the words as characters with boxes in PDF space, the same shape as a page's own text, so Find searches and
/// highlights them like any other text.
/// </summary>
public static class PageReader
{
    /// <summary>The resolution pages are read at: what the spike measured, and plenty for any scan's own detail.</summary>
    public const double ReadingDpi = 300;

    /// <summary>The longest side read, in pixels, so a poster-sized page doesn't take gigabytes.</summary>
    public const int MaxPixels = 5000;

    /// <summary>
    /// A page with at least this many letters read upright is taken as upright. Fewer, and the other turns are tried
    /// too, since a scan lying on its side or upside down reads as little or nothing.
    /// </summary>
    public const int UprightLetters = 40;

    /// <summary>
    /// The text on page <paramref name="pageIndex"/>. It's read turned the way it's shown (its own /Rotate plus
    /// <paramref name="shown"/>), since recognisers read upright text; if that finds little, a quarter turn either way
    /// and a half turn are tried, and the turn that finds the most letters is kept. No words when none were found.
    /// </summary>
    public static ReadTextPage Read(PdfiumDocument pdf, int pageIndex, SourcePage source, Rotation shown, ITextRecogniser recogniser, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(recogniser);
        ReadTextPage best = ReadTurned(pdf, pageIndex, source, shown, recogniser);
        foreach (int quarters in (int[])[1, 3, 2])
        {
            if (Letters(best) >= UprightLetters || cancel.IsCancellationRequested)
            {
                break;
            }

            ReadTextPage turned = ReadTurned(pdf, pageIndex, source, shown + Rotation.FromQuarterTurns(quarters), recogniser);
            if (Letters(turned) > Letters(best))
            {
                best = turned;
            }
        }

        return best;
    }

    private static int Letters(ReadTextPage page) => page.Words.Sum(word => word.Text.Count(char.IsLetterOrDigit));

    private static ReadTextPage ReadTurned(PdfiumDocument pdf, int pageIndex, SourcePage source, Rotation turn, ITextRecogniser recogniser)
    {
        var transform = new PageTransform(source, turn);
        PageSize size = transform.DisplaySize;
        double scale = Math.Min(ReadingDpi / 72, MaxPixels / Math.Max(size.Width, size.Height));
        int width = Math.Max(1, (int)Math.Round(size.Width * scale));
        int height = Math.Max(1, (int)Math.Round(size.Height * scale));
        int stride = width * 4;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(stride * height);
        try
        {
            pdf.RenderPage(pageIndex, pixels, width, height, stride, turn.QuarterTurns);
            IReadOnlyList<RecognisedWord> read = recogniser.Read(pixels.AsSpan(0, stride * height), width, height, stride);
            return new ReadTextPage(turn, [.. read.Select(Kept).OfType<ReadWord>().Take(ReadTextPage.MaxWords)]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    /// <summary>A word as it's kept, inside the page; null for one with no box or too long to be a word.</summary>
    private static ReadWord? Kept(RecognisedWord word)
    {
        double left = Math.Clamp(word.Left, 0, 1), top = Math.Clamp(word.Top, 0, 1);
        double width = Math.Min(word.Width, 1 - left), height = Math.Min(word.Height, 1 - top);
        return word.Text.Length is > 0 and <= ReadWord.MaxLength && width > 0 && height > 0
            ? new ReadWord(word.Text, left, top, width, height, word.JoinsPrevious)
            : null;
    }

    /// <summary>A page's read text as characters in PDF space, like the page's own text.</summary>
    public static IReadOnlyList<PdfCharacter> ToCharacters(ReadTextPage page, SourcePage source)
    {
        ArgumentNullException.ThrowIfNull(page);
        return ToCharacters(page.Words, new PageTransform(source, page.Turn));
    }

    /// <summary>
    /// Words read from the page as shown, as characters in PDF space. A piece's box is shared evenly among its letters,
    /// which is close enough to highlight a match since pieces are only letters and digits, or only punctuation. Words
    /// and lines are separated by spaces with no box, as PDFium separates the words it infers; joined pieces aren't.
    /// </summary>
    public static IReadOnlyList<PdfCharacter> ToCharacters(IReadOnlyList<ReadWord> words, PageTransform transform)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(transform);
        PageSize size = transform.DisplaySize;
        var characters = new List<PdfCharacter>();
        foreach (ReadWord word in words)
        {
            Rune[] letters = [.. word.Text.EnumerateRunes()];
            if (letters.Length == 0 || word.Width <= 0 || word.Height <= 0)
            {
                continue;
            }

            if (characters.Count > 0 && !word.JoinsPrevious)
            {
                characters.Add(new PdfCharacter(' ', 0, 0, 0, 0));
            }

            double left = word.Left * size.Width, top = word.Top * size.Height;
            double each = word.Width * size.Width / letters.Length, height = word.Height * size.Height;
            for (int i = 0; i < letters.Length; i++)
            {
                PdfBox box = transform.ToPdf(new PageRect(left + (i * each), top, each, height));
                characters.Add(new PdfCharacter(letters[i].Value, box.Left, box.Bottom, box.Right, box.Top));
            }
        }

        return characters;
    }
}
