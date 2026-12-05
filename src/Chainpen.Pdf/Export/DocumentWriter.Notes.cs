using System.Globalization;
using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using Chainpen.Pdf.Localization;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.Pdf.Export;

/// <summary>What a final copy does with notes (N8).</summary>
public enum NotesChoice
{
    /// <summary>A small number where each pin was, and their words on pages added at the end. The default.</summary>
    LastPage,

    /// <summary>No notes at all; the working copy keeps them.</summary>
    LeaveOut,
}

/// <summary>How a final copy shows notes (N8). Resolved notes are left out unless asked for.</summary>
/// <param name="FormatTime">Writes a note's time as the person reads times; the current culture's short form by default.</param>
public sealed record NotesInFinalCopy(NotesChoice Choice = NotesChoice.LastPage, bool IncludeResolved = false, Func<DateTimeOffset, string>? FormatTime = null)
{
    public static readonly NotesInFinalCopy Default = new();

    internal string Time(DateTimeOffset when) =>
        FormatTime?.Invoke(when) ?? when.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
}

public static partial class DocumentWriter
{
    // The notes page: margins, sizes and colours, in points.
    private const double NotesMargin = 56, NotesTitleSize = 16, NotesMetaSize = 9.5, NotesWordsSize = 10.5, NotesIndent = 18, NotesLeading = 1.35;
    private static readonly (byte R, byte G, byte B) s_ink = (27, 30, 35), s_quiet = (74, 80, 90);

    // A marker where a pin was: a small yellow box with the note's number.
    private const double MarkerSize = 14, MarkerTextSize = 8;

    /// <summary>One line of text on an added notes page, in PDF user space.</summary>
    private sealed record NotesLine(double X, double Baseline, string Text, double Size, bool IsBold, (byte R, byte G, byte B) Colour);

    /// <summary>The notes a final copy lists, numbered as the editor numbers them among those listed.</summary>
    private static Dictionary<ItemId, int> ListedNotes(DocumentState document, NotesInFinalCopy notes)
    {
        if (notes.Choice == NotesChoice.LeaveOut)
        {
            return [];
        }

        var numbers = new Dictionary<ItemId, int>();
        foreach (NoteItem note in NoteNumbers.InOrder(document).Where(note => notes.IncludeResolved || !note.IsResolved))
        {
            numbers[note.Id] = numbers.Count + 1;
        }

        return numbers;
    }

    /// <summary>
    /// The pages that list notes' words (N8): a title, then for each note its number and page, who wrote it and when,
    /// whether it's resolved, its words, and each reply indented beneath. A note starts a new page rather than leave
    /// its heading alone at the bottom of one.
    /// </summary>
    private static List<List<NotesLine>> NotesPages(DocumentState document, Dictionary<ItemId, int> numbers, NotesInFinalCopy notes, PageSize size)
    {
        var pages = new List<List<NotesLine>>();
        if (numbers.Count == 0)
        {
            return pages;
        }

        double width = Math.Max(120, size.Width - (2 * NotesMargin));
        double y = 0;
        List<NotesLine> page = [];
        void NewPage()
        {
            page = [];
            pages.Add(page);
            y = size.Height - NotesMargin;
        }

        void Emit(string text, double indent, double fontSize, bool bold, (byte R, byte G, byte B) colour)
        {
            double height = fontSize * NotesLeading;
            if (y - height < NotesMargin)
            {
                NewPage();
            }

            page.Add(new NotesLine(NotesMargin + indent, y - fontSize, text, fontSize, bold, colour));
            y -= height;
        }

        void Words(string words, double indent)
        {
            foreach (string line in Wrap(words, NotesWordsSize, width - indent))
            {
                Emit(line, indent, NotesWordsSize, bold: false, s_ink);
            }
        }

        string Meta(params string?[] parts) => string.Join(" · ", parts.Where(part => !string.IsNullOrEmpty(part)));

        // Whoever receives the final copy didn't write these, so a note without a name is by "Unknown author", not "You".
        static string Author(string name) => name.Length > 0 ? name : Strings.NotesPage_UnknownAuthor;

        NewPage();
        Emit(Strings.NotesPage_Title, 0, NotesTitleSize, bold: true, s_ink);
        y -= 8;
        var pageOf = new Dictionary<PageId, int>();
        for (int i = 0; i < document.Pages.Length; i++)
        {
            pageOf[document.Pages[i].Id] = i + 1;
        }

        foreach (NoteItem note in NoteNumbers.InOrder(document).Where(note => numbers.ContainsKey(note.Id)))
        {
            if (y - (NotesLeading * ((NotesMetaSize * 2) + (NotesWordsSize * 2))) < NotesMargin)
            {
                NewPage();
            }

            Emit(Text.Format(Strings.NotesPage_NoteOnPage, numbers[note.Id], pageOf[note.Page]), 0, NotesMetaSize, bold: true, s_ink);
            string meta = Meta(Author(note.Author), note.Created is { } created ? notes.Time(created) : null);
            if (meta.Length > 0)
            {
                Emit(meta, 0, NotesMetaSize, bold: false, s_quiet);
            }

            if (note.Status is { IsResolved: true } status)
            {
                Emit(Meta(Strings.NotesPage_Resolved, Author(status.Author), status.Changed is { } changed ? notes.Time(changed) : null), 0, NotesMetaSize, bold: false, s_quiet);
            }

            Words(note.Text, 0);
            foreach (NoteReply reply in note.Replies)
            {
                y -= 4;
                Emit(Meta(Strings.NotesPage_Reply, Author(reply.Author), reply.Created is { } when ? notes.Time(when) : null), NotesIndent, NotesMetaSize, bold: false, s_quiet);
                Words(reply.Text, NotesIndent);
            }

            y -= 14;
        }

        return pages;
    }

    /// <summary>Lines no wider than <paramref name="width"/>, broken between words, or inside a word too long for a line.</summary>
    private static IEnumerable<string> Wrap(string text, double fontSize, double width)
    {
        static double Measure(string line, double size) => TextFontChoice.Runs(line, size).Sum(run => run.Width);
        foreach (string paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = line.Length == 0 ? word : line + " " + word;
                if (Measure(candidate, fontSize) <= width)
                {
                    line = candidate;
                    continue;
                }

                if (line.Length > 0)
                {
                    yield return line;
                }

                line = word;
                while (line.Length > 1 && Measure(line, fontSize) > width)
                {
                    int fits = 1;
                    while (fits < line.Length && Measure(line[..(fits + 1)], fontSize) <= width)
                    {
                        fits++;
                    }

                    // Never between the halves of a surrogate pair.
                    if (char.IsHighSurrogate(line[fits - 1]) && fits < line.Length)
                    {
                        fits++;
                    }

                    yield return line[..fits];
                    line = line[fits..];
                }
            }

            yield return line;
        }
    }

    /// <summary>Adds the notes pages at the end of the document and writes their lines.</summary>
    private static void AddNotesPages(PdfiumDocument pdf, EmbeddedFonts fonts, List<List<NotesLine>> pages, PageSize size)
    {
        foreach (List<NotesLine> lines in pages)
        {
            int index = pdf.PageCount;
            pdf.AddBlankPage(index, size.Width, size.Height);
            pdf.EditPage(index, page =>
            {
                foreach (NotesLine line in lines)
                {
                    DrawLine(page, fonts, line.Text, line.Size, (1, 0, 0, 1, line.X, line.Baseline), line.Colour, line.IsBold);
                }
            });
        }
    }

    /// <summary>A note's number where its pin was (N8), turned with the page.</summary>
    private static void DrawMarker(PdfiumPageEditor page, EmbeddedFonts fonts, PageTransform transform, NoteItem note, int number)
    {
        string digits = number.ToString(CultureInfo.InvariantCulture);
        double textWidth = TextFontChoice.Runs(digits, MarkerTextSize).Sum(run => run.Width);
        double width = Math.Max(MarkerSize, textWidth + 6);
        Affine itemToPdf = transform.ItemToPdf(note.Position);
        PathCommand[] box =
        [
            new MoveTo(new PagePoint(0, 0)), new LineTo(new PagePoint(width, 0)), new LineTo(new PagePoint(width, MarkerSize)),
            new LineTo(new PagePoint(0, MarkerSize)), ClosePath.Instance,
        ];
        DrawPath(page, itemToPdf, box, (s_noteYellow.R, s_noteYellow.G, s_noteYellow.B, 255), (138, 109, 0, 255), 0.75);
        Affine matrix = Affine.Compose(new Affine(1, 0, 0, -1, (width - textWidth) / 2, (MarkerSize / 2) + (MarkerTextSize * 0.36)), itemToPdf);
        DrawLine(page, fonts, digits, MarkerTextSize, (matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F), (61, 48, 0), bold: true);
    }

    /// <summary>One line of text in the embedded fonts, a run per font, placed by a matrix from text space.</summary>
    private static void DrawLine(
        PdfiumPageEditor page,
        EmbeddedFonts fonts,
        string text,
        double fontSize,
        (double A, double B, double C, double D, double E, double F) matrix,
        (byte R, byte G, byte B) colour,
        bool bold)
    {
        var place = new Affine(matrix.A, matrix.B, matrix.C, matrix.D, matrix.E, matrix.F);
        double x = 0;
        foreach (TextRun run in TextFontChoice.Runs(text, fontSize))
        {
            if (fonts.FontFor(run.Source) is { } font)
            {
                Affine at = Affine.Compose(new Affine(1, 0, 0, 1, x, 0), place);
                page.AddText(font, (float)fontSize, run.Text, (at.A, at.B, at.C, at.D, at.E, at.F), colour, bold ? (float)(fontSize * TextItem.BoldStroke) : 0);
            }

            x += run.Width;
        }
    }
}
