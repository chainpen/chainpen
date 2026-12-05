using System.Globalization;
using System.Text;
using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Fonts;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.Pdf.Export;

/// <summary>
/// The working copy's items as standard PDF annotations (FS-954), so Acrobat, Preview and Edge can change them. Each
/// keeps the appearance Chainpen draws, built from the same page objects a final copy draws into the page.
/// </summary>
public static partial class DocumentWriter
{
    /// <summary>
    /// Adds an item as an annotation on <paramref name="page"/>; whiteout is never one (it's drawn into the page).
    /// Returns what was saved, or null when there was nothing to draw.
    /// </summary>
    private static SavedAnnotation? Annotate(
        PdfiumDocument pdf,
        PdfiumPageEditor page,
        PageTransform transform,
        EmbeddedFonts fonts,
        Item item,
        List<AnnotationSpec> specs)
    {
        if (item is TextItem && fonts.IsEmpty || item is ShapeItem { Kind: ShapeKind.Whiteout } or CommentItem)
        {
            return null;
        }

        if (item is SignatureItem or PictureItem && !CanDecode(item))
        {
            return null;
        }

        PdfBox rect = SavedAnnotation.Rounded(ToPdf(transform, Padded(item)));
        AnnotationSpec spec = SpecFor(transform, item, rect);

        // FS-954 (A11): the item itself, in a private key that survives apps that drop /NM (Preview).
        spec = spec with { Author = item.Origin?.Author, ExtraKeys = spec.ExtraKeys + $"/{AnnotationKeys.ItemKeyName}({AnnotationKeys.ItemKey(item)})" };
        page.AddAnnotation(spec, inside => DrawItem(pdf, inside, transform, fonts, item));
        specs.Add(spec);
        return new SavedAnnotation(spec.Name, rect);
    }

    /// <summary>
    /// Makes other apps' comments in a working copy match their items (FS-954): one whose item moved is moved, one
    /// whose item was deleted is removed, and the rest are left exactly as they were. Pages whose comments were never
    /// made items (they hadn't loaded) keep theirs untouched.
    /// </summary>
    private static void MatchComments(PdfiumDocument pdf, IReadOnlyList<SourcePage> sourcePages, DocumentState document)
    {
        for (int i = 0; i < document.Pages.Length; i++)
        {
            PageEntry entry = document.Pages[i];
            if (!document.CommentPages.Contains(entry.SourceIndex))
            {
                continue;
            }

            IReadOnlyList<Comment> comments;
            try
            {
                comments = Import.CommentReader.Read(pdf, i);
            }
            catch (PdfPageException)
            {
                continue;
            }

            Dictionary<int, CommentItem> kept = document.ItemsOn(entry.Id).OfType<CommentItem>()
                .GroupBy(item => item.Comment.Index)
                .ToDictionary(group => group.Key, group => group.First());
            var transform = new PageTransform(sourcePages[entry.SourceIndex], entry.Rotation);
            var removed = new List<int>();
            foreach (Comment comment in comments)
            {
                if (!kept.TryGetValue(comment.Index, out CommentItem? item))
                {
                    removed.Add(comment.Index);
                    continue;
                }

                PdfBox now = transform.ToPdf(new PageRect(item.X, item.Y, item.Width, item.Height));
                double dx = now.Left - comment.Rect.Left, dy = now.Bottom - comment.Rect.Bottom;
                if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
                {
                    pdf.MoveAnnotation(i, comment.Index, dx, dy);
                }
            }

            if (removed.Count > 0)
            {
                pdf.RemoveAnnotations(i, removed);
            }
        }
    }

    // Hidden, never printed, and not to be changed: only Chainpen reads it.
    private const int RecordAnnotationFlags = (1 << 1) | (1 << 5) | (1 << 6) | (1 << 7);

    // Records larger than this aren't copied into the hidden annotation; the trailer's record still holds them.
    private const int MaxRecordKeyLength = 48 * 1024 * 1024;

    /// <summary>
    /// FS-954 (A11): a hidden annotation on the first page carrying the whole record, so Chainpen can bring its items
    /// back, whiteout included, after an app that keeps only annotations (Preview) has saved the file.
    /// </summary>
    private static void AddRecordAnnotation(PdfiumDocument pdf, byte[] cleanSource, IReadOnlyList<SourcePage> sourcePages, DocumentState document, WorkingAnnotations annotations)
    {
        if (pdf.PageCount == 0)
        {
            return;
        }

        string key = AnnotationKeys.RecordKey(ByteStamp.Of(cleanSource), sourcePages.Count, document, annotations.Saved);
        if (key.Length > MaxRecordKeyLength)
        {
            return;
        }

        var spec = new AnnotationSpec(AnnotationKeys.RecordAnnotationName, new PdfBox(0, 0, 1, 1), Subtype: "Square",
            ExtraKeys: $"/{AnnotationKeys.RecordKeyName}({key})", Flags: RecordAnnotationFlags);
        pdf.EditPage(0, page => page.AddAnnotation(spec, _ => { }));
        annotations.Specs.Add(spec);
    }

    private static bool CanDecode(Item item)
    {
        SignatureImage image = item switch
        {
            SignatureItem signature => signature.Image,
            PictureItem picture => picture.Image,
            _ => throw new ArgumentOutOfRangeException(nameof(item)),
        };
        using var decoded = SkiaSharp.SKBitmap.Decode(image.Png.AsSpan());
        return decoded is not null;
    }

    /// <summary>
    /// The item's box on the page with room for what's drawn outside it: half the stroke, an arrowhead, bold's outline.
    /// The annotation's appearance is clipped to its rectangle, so anything left out would be cut off.
    /// </summary>
    private static PageRect Padded(Item item)
    {
        PageRect box = ItemGeometry.Bounds(item, NotoTextMeasurer.Instance);
        double pad = item switch
        {
            TextItem text => (text.FontSize * TextItem.BoldStroke) + 1,
            MarkItem mark => (ItemPaths.MarkStrokeWidth(mark) / 2) + 1,
            ShapeItem { Kind: ShapeKind.Arrow } arrow => Math.Max(8, arrow.StrokeWidth * 4) + arrow.StrokeWidth + 1,
            ShapeItem { Kind: ShapeKind.Highlight } => 0,
            ShapeItem shape => (shape.StrokeWidth / 2) + 1,
            InkItem ink => (ink.StrokeWidth / 2) + 1,
            _ => 0,
        };
        return new PageRect(box.X - pad, box.Y - pad, box.Width + (2 * pad), box.Height + (2 * pad));
    }

    private static PdfBox ToPdf(PageTransform transform, PageRect box)
    {
        (double X, double Y)[] corners =
        [
            transform.ToPdf(new PagePoint(box.X, box.Y)), transform.ToPdf(new PagePoint(box.Right, box.Y)),
            transform.ToPdf(new PagePoint(box.X, box.Bottom)), transform.ToPdf(new PagePoint(box.Right, box.Bottom)),
        ];
        return new PdfBox(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
    }

    /// <summary>The annotation for each kind of item: the mapping in FS-954's design (A0).</summary>
    private static AnnotationSpec SpecFor(PageTransform transform, Item item, PdfBox rect)
    {
        string name = SavedAnnotation.NameFor(item.Id);
        switch (item)
        {
            case TextItem text:
                // Other apps redraw the text with /DA when it's changed there; until then it keeps Chainpen's look. No /C:
                // on a text box that's its background, so apps that redraw it (Preview) would fill it in the text's colour.
                return new AnnotationSpec(name, rect, Contents: text.Text, Subtype: "FreeText", ExtraKeys: Invariant(
                    $"/DA({Colour(text.Color)} rg /Helv {Number(text.FontSize)} Tf)/IT/FreeTextTypeWriter/BS<</W 0>>/Q {Quadding(text.Align)}"));

            case MarkItem mark:
                return new AnnotationSpec(name, rect, Contents: null, Color: Rgb(mark.Color));

            case SignatureItem:
                return new AnnotationSpec(name, rect, IsLocked: true);

            case PictureItem:
                return new AnnotationSpec(name, rect);

            case ShapeItem { Kind: ShapeKind.Highlight } highlight:
            {
                PdfBox area = ToPdf(transform, ItemGeometry.Bounds(highlight, NotoTextMeasurer.Instance));
                // Upper left, upper right, lower left, lower right: the order Acrobat writes and expects.
                return new AnnotationSpec(name, rect, Color: Rgb(ItemPaths.HighlightColor), Subtype: "Highlight", ExtraKeys: Invariant(
                    $"/QuadPoints[{Number(area.Left)} {Number(area.Top)} {Number(area.Right)} {Number(area.Top)} {Number(area.Left)} {Number(area.Bottom)} {Number(area.Right)} {Number(area.Bottom)}]"));
            }

            case ShapeItem { IsLine: true } line:
            {
                (PagePoint start, PagePoint end) = ItemPaths.LineEnds(line.Width, line.Height, line.FlipX, line.FlipY);
                (double x1, double y1) = transform.ItemToPdf(line.Position).Apply(start.X, start.Y);
                (double x2, double y2) = transform.ItemToPdf(line.Position).Apply(end.X, end.Y);
                string ending = line.Kind == ShapeKind.Arrow ? "/OpenArrow" : "/None";
                return new AnnotationSpec(name, rect, Color: Rgb(line.Color), Subtype: "Line", ExtraKeys: Invariant(
                    $"/L[{Number(x1)} {Number(y1)} {Number(x2)} {Number(y2)}]/LE[/None {ending}]{Border(line.StrokeWidth)}"));
            }

            case ShapeItem shape:
            {
                // /RD says how far inside the rectangle the shape itself is drawn.
                PdfBox drawn = ToPdf(transform, ItemGeometry.Bounds(shape, NotoTextMeasurer.Instance));
                string inset = Invariant(
                    $"/RD[{Number(drawn.Left - rect.Left)} {Number(drawn.Bottom - rect.Bottom)} {Number(rect.Right - drawn.Right)} {Number(rect.Top - drawn.Top)}]");
                return new AnnotationSpec(name, rect, Color: Rgb(shape.Color), Subtype: shape.Kind == ShapeKind.Ellipse ? "Circle" : "Square",
                    ExtraKeys: Border(shape.StrokeWidth) + inset);
            }

            case InkItem ink:
            {
                Affine itemToPdf = transform.ItemToPdf(ink.Position);
                IReadOnlyList<(float X, float Y)>[] strokes =
                [
                    .. ink.Strokes.Select(stroke => (IReadOnlyList<(float X, float Y)>)[.. stroke.Select(point =>
                    {
                        (double x, double y) = itemToPdf.Apply(point.X * ink.Width, point.Y * ink.Height);
                        return ((float)x, (float)y);
                    })]),
                ];
                return new AnnotationSpec(name, rect, IsInk: true, Color: Rgb(ink.Color), InkList: strokes, ExtraKeys: Border(ink.StrokeWidth));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(item), item, "Unknown item.");
        }
    }

    private static (byte R, byte G, byte B) Rgb(InkColor color) => (color.R, color.G, color.B);

    private static string Border(double width) => Invariant($"/BS<</W {Number(width)}>>");

    private static int Quadding(TextAlign align) => align switch
    {
        TextAlign.Centre => 1,
        TextAlign.Right => 2,
        _ => 0,
    };

    private static string Colour(InkColor color) =>
        Invariant($"{Number(color.R / 255.0)} {Number(color.G / 255.0)} {Number(color.B / 255.0)}");

    /// <summary>A PDF number: up to three decimals, no exponent, no trailing zeros.</summary>
    private static string Number(double value) =>
        Math.Round(value, 3, MidpointRounding.AwayFromZero).ToString("0.###", CultureInfo.InvariantCulture);

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The annotations a working copy is saved with: what to finish, and what the record refers to.</summary>
internal sealed class WorkingAnnotations
{
    public List<AnnotationSpec> Specs { get; } = [];

    public Dictionary<ItemId, SavedAnnotation> Saved { get; } = [];
}
