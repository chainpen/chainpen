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
        if (item is TextItem && fonts.IsEmpty || item is ShapeItem { Kind: ShapeKind.Whiteout } or CommentItem or NoteItem)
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
    /// whose item was deleted is removed, and the rest are left exactly as they were. Notes are matched by
    /// <see cref="MatchNote"/>; <paramref name="targets"/> collects the ones marked for Chainpen's replies. Pages whose comments were never
    /// made items (they hadn't loaded) keep theirs untouched.
    /// </summary>
    private static void MatchComments(PdfiumDocument pdf, IReadOnlyList<SourcePage> sourcePages, DocumentState document, List<string>? targets = null)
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
            Dictionary<int, NoteItem> notes = document.ItemsOn(entry.Id).OfType<NoteItem>()
                .Where(note => note.Source is not null)
                .GroupBy(note => note.Source!.Index)
                .ToDictionary(group => group.Key, group => group.First());
            var transform = new PageTransform(sourcePages[entry.SourceIndex], entry.Rotation);
            var removed = new List<int>();
            foreach (Comment comment in comments)
            {
                if (comment.Kind == CommentKind.StickyNote)
                {
                    MatchNote(pdf, i, transform, comment, notes.GetValueOrDefault(comment.Index), removed, targets);
                    continue;
                }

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

    /// <summary>
    /// Makes another app's note match its item (N6): moved, reworded, and without the replies deleted here; or, with
    /// no item, removed with its whole thread. When Chainpen adds replies or a state to it, the note is marked so they
    /// can point at it.
    /// </summary>
    private static void MatchNote(PdfiumDocument pdf, int pageIndex, PageTransform transform, Comment comment, NoteItem? note, List<int> removed, List<string>? targets)
    {
        NoteThread thread = comment.Thread ?? NoteThread.Empty;
        if (note is null)
        {
            removed.Add(comment.Index);
            removed.AddRange(thread.Members);
            return;
        }

        PageRect box = transform.ToDisplay(comment.Rect);
        PdfBox now = transform.ToPdf(new PageRect(note.X, note.Y, box.Width, box.Height));
        double dx = now.Left - comment.Rect.Left, dy = now.Bottom - comment.Rect.Bottom;
        if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
        {
            pdf.MoveAnnotation(pageIndex, comment.Index, dx, dy);
        }

        if (note.Text != comment.Contents)
        {
            pdf.SetAnnotationString(pageIndex, comment.Index, "Contents", note.Text);
            if (note.Modified is { } modified)
            {
                pdf.SetAnnotationString(pageIndex, comment.Index, "M", PdfDate.Format(modified));
            }
        }

        Dictionary<int, NoteReply> replies = note.Replies.Where(reply => reply.SourceIndex is not null).ToDictionary(reply => reply.SourceIndex!.Value);
        foreach (NoteReply reply in thread.Replies)
        {
            if (reply.SourceIndex is not { } index)
            {
                continue;
            }

            if (!replies.TryGetValue(index, out NoteReply? kept))
            {
                removed.Add(index);
            }
            else if (kept.Text != reply.Text)
            {
                pdf.SetAnnotationString(pageIndex, index, "Contents", kept.Text);
            }
        }

        // Only a working copy writes replies; a final copy has no use for the mark.
        if (targets is not null && (note.Replies.Any(reply => reply.SourceIndex is null) || note.Status is { SourceIndex: null }))
        {
            string target = TargetName(note);
            pdf.SetAnnotationString(pageIndex, comment.Index, AnnotationKeys.TargetKeyName, target);
            targets.Add(target);
        }
    }

    private static string TargetName(NoteItem note) => SavedAnnotation.NameFor(note.Id) + "-target";

    // A note's yellow, as on its pin (N5).
    private static readonly (byte R, byte G, byte B) s_noteYellow = (255, 214, 10);

    // Print, NoZoom, NoRotate: an icon that stays its size, as PDF apps draw notes. A review state is also Hidden.
    private const int NoteFlags = (1 << 2) | (1 << 3) | (1 << 4);
    private const int StateFlags = NoteFlags | (1 << 1);

    // The note's words open in a window this size beside its pin.
    private const double PopupWidth = 200, PopupHeight = 120;

    /// <summary>
    /// A note as standard annotations (N0): a Text annotation with a Popup for its words; each reply written here a Text
    /// annotation with /IRT and /RT /R; a review state set here a Text annotation with /IRT and /StateModel /Review.
    /// For another app's note only the replies and state added here are written, pointing at its own annotation.
    /// </summary>
    private static void AnnotateNote(PdfiumPageEditor page, PageTransform transform, PdfBox cropBox, NoteItem note, WorkingAnnotations annotations)
    {
        PdfBox rect = SavedAnnotation.Rounded(ToPdf(transform, new PageRect(note.X, note.Y, NoteItem.PinSize, NoteItem.PinSize)));
        string name = SavedAnnotation.NameFor(note.Id);
        string root;
        if (note.Source is null)
        {
            string popup = name + "-popup";
            var spec = new AnnotationSpec(name, rect, Contents: note.Text, Color: s_noteYellow, Subtype: "Text", Author: note.Author, Flags: NoteFlags,
                ExtraKeys: "/Name/Comment/Open false" + Dates(note.Modified ?? note.Created, note.Created) + "/Popup " + AnnotationSpec.Ref(popup)
                    + $"/{AnnotationKeys.ItemKeyName}({AnnotationKeys.ItemKey(note)})");
            page.AddAnnotation(spec, inside => DrawPin(inside, transform, note));
            annotations.Specs.Add(spec);
            annotations.Saved[note.Id] = new SavedAnnotation(name, rect);

            // Beside the pin, on the side with room.
            double left = rect.Right + PopupWidth <= cropBox.Right ? rect.Right : Math.Max(cropBox.Left, rect.Left - PopupWidth);
            double top = Math.Clamp(rect.Top, cropBox.Bottom + PopupHeight, cropBox.Top);
            var window = new AnnotationSpec(popup, SavedAnnotation.Rounded(new PdfBox(left, top - PopupHeight, left + PopupWidth, top)), Subtype: "Popup",
                Flags: NoteFlags, ExtraKeys: "/Parent " + AnnotationSpec.Ref(name) + "/Open false");
            page.AddAnnotation(window, _ => { });
            annotations.Specs.Add(window);
            root = AnnotationSpec.Ref(name);
        }
        else
        {
            root = AnnotationSpec.Ref(TargetName(note));
        }

        foreach (NoteReply reply in note.Replies.Where(reply => reply.SourceIndex is null))
        {
            string replyName = name + "-r" + reply.Id.ToString("N", CultureInfo.InvariantCulture);
            var spec = new AnnotationSpec(replyName, rect, Contents: reply.Text, Subtype: "Text", Author: reply.Author, Flags: NoteFlags,
                ExtraKeys: "/IRT " + root + "/RT/R/Name/Comment/Open false" + Dates(reply.Created, reply.Created) + $"/{AnnotationKeys.PartKeyName}({replyName})");
            page.AddAnnotation(spec, _ => { });
            annotations.Specs.Add(spec);
        }

        if (note.Status is { SourceIndex: null } status)
        {
            string stateName = name + "-state";
            var spec = new AnnotationSpec(stateName, rect, Subtype: "Text", Author: status.Author, Flags: StateFlags,
                ExtraKeys: "/IRT " + root + "/StateModel/Review/State/" + (status.IsResolved ? "Completed" : "None") + "/Name/Comment"
                    + Dates(status.Changed, status.Changed) + $"/{AnnotationKeys.PartKeyName}({stateName})");
            page.AddAnnotation(spec, _ => { });
            annotations.Specs.Add(spec);
        }
    }

    private static string Dates(DateTimeOffset? modified, DateTimeOffset? created) =>
        (modified is { } m ? $"/M({PdfDate.Format(m)})" : "") + (created is { } c ? $"/CreationDate({PdfDate.Format(c)})" : "");

    /// <summary>A note's pin, as Chainpen shows it closed (N5) without its number: numbers change as notes are added.</summary>
    private static void DrawPin(PdfiumPageEditor page, PageTransform transform, NoteItem note)
    {
        Affine itemToPdf = transform.ItemToPdf(note.Position);
        const double S = NoteItem.PinSize, R = 4, Inset = 1;
        PathCommand[] body =
        [
            new MoveTo(new PagePoint(Inset, S - Inset)),
            new LineTo(new PagePoint(Inset, Inset + R)),
            new QuadTo(new PagePoint(Inset, Inset), new PagePoint(Inset + R, Inset)),
            new LineTo(new PagePoint(S - Inset - R, Inset)),
            new QuadTo(new PagePoint(S - Inset, Inset), new PagePoint(S - Inset, Inset + R)),
            new LineTo(new PagePoint(S - Inset, S - Inset - R)),
            new QuadTo(new PagePoint(S - Inset, S - Inset), new PagePoint(S - Inset - R, S - Inset)),
            ClosePath.Instance,
        ];
        DrawPath(page, itemToPdf, body, (s_noteYellow.R, s_noteYellow.G, s_noteYellow.B, 255), (138, 109, 0, 255), 1);
        PathCommand[] lines =
        [
            new MoveTo(new PagePoint(5, 7)), new LineTo(new PagePoint(15, 7)),
            new MoveTo(new PagePoint(5, 10.5)), new LineTo(new PagePoint(15, 10.5)),
            new MoveTo(new PagePoint(5, 14)), new LineTo(new PagePoint(11, 14)),
        ];
        DrawPath(page, itemToPdf, lines, fill: null, (61, 48, 0, 255), 1.2);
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

    /// <summary>Other apps' notes marked so Chainpen's replies can point at them.</summary>
    public List<string> Targets { get; } = [];
}
