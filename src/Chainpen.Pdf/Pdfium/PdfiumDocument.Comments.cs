using System.Runtime.InteropServices;
using static Chainpen.Pdf.Pdfium.PdfiumNative;

namespace Chainpen.Pdf.Pdfium;

/// <summary>Other apps' comments (FS-954): shown apart from the page, moved and removed in a working copy.</summary>
public sealed partial class PdfiumDocument
{
    private const int FlagHidden = 1 << 1;

    /// <summary>Hides or shows annotations by their index on the page. Only for a private copy that's shown, never saved.</summary>
    public void SetAnnotationsHidden(int pageIndex, IReadOnlyCollection<int> indexes, bool hidden)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        WithPage(pageIndex, page =>
        {
            foreach (int index in indexes)
            {
                WithAnnotation(page, index, annotation =>
                {
                    int flags = FPDFAnnot_GetFlags(annotation);
                    FPDFAnnot_SetFlags(annotation, hidden ? flags | FlagHidden : flags & ~FlagHidden);
                });
            }
        });
    }

    /// <summary>Takes everything off a page but its annotations, so one can be drawn by itself (a private copy only).</summary>
    public void RemovePageContent(int pageIndex) => WithPage(pageIndex, page =>
    {
        for (int index = FPDFPage_CountObjects(page) - 1; index >= 0; index--)
        {
            nint obj = FPDFPage_GetObject(page, index);
            if (obj != 0 && FPDFPage_RemoveObject(page, obj))
            {
                FPDFPageObj_Destroy(obj);
            }
        }

        if (!FPDFPage_GenerateContent(page))
        {
            throw new InvalidOperationException("PDFium could not regenerate the page content.");
        }
    });

    /// <summary>
    /// Draws one annotation by itself into a transparent BGRA buffer (straight alpha): the page is drawn
    /// <paramref name="pageWidth"/> × <paramref name="pageHeight"/> pixels, turned <paramref name="quarterTurns"/>,
    /// with its top-left at (<paramref name="left"/>, <paramref name="top"/>), so only the annotation's area lands in
    /// the buffer. Every other annotation is hidden while it's drawn.
    /// </summary>
    public void RenderAnnotationAlone(
        int pageIndex,
        int annotationIndex,
        Span<byte> bgra,
        int pixelWidth,
        int pixelHeight,
        int left,
        int top,
        int pageWidth,
        int pageHeight,
        int quarterTurns)
    {
        if (bgra.Length < pixelWidth * pixelHeight * 4)
        {
            throw new ArgumentException("Buffer is smaller than width × height.", nameof(bgra));
        }

        unsafe
        {
            fixed (byte* pixels = bgra)
            {
                nint buffer = (nint)pixels;
                WithPage(pageIndex, page =>
                {
                    int count = FPDFPage_GetAnnotCount(page);
                    var flags = new int[count];
                    for (int index = 0; index < count; index++)
                    {
                        WithAnnotation(page, index, annotation =>
                        {
                            flags[index] = FPDFAnnot_GetFlags(annotation);
                            FPDFAnnot_SetFlags(annotation, index == annotationIndex ? flags[index] & ~FlagHidden : flags[index] | FlagHidden);
                        });
                    }

                    nint bitmap = FPDFBitmap_CreateEx(pixelWidth, pixelHeight, FPDFBitmap_BGRA, buffer, pixelWidth * 4);
                    try
                    {
                        if (bitmap == 0)
                        {
                            throw new InvalidOperationException("PDFium could not create a bitmap.");
                        }

                        FPDFBitmap_FillRect(bitmap, 0, 0, pixelWidth, pixelHeight, 0x00000000);
                        FPDF_RenderPageBitmap(bitmap, page, left, top, pageWidth, pageHeight, ((quarterTurns % 4) + 4) % 4, FPDF_ANNOT);
                    }
                    finally
                    {
                        if (bitmap != 0)
                        {
                            FPDFBitmap_Destroy(bitmap);
                        }

                        for (int index = 0; index < count; index++)
                        {
                            int original = flags[index];
                            WithAnnotation(page, index, annotation => FPDFAnnot_SetFlags(annotation, original));
                        }
                    }
                });
            }
        }
    }

    /// <summary>
    /// For drawing comments into a final copy (FS-954, A10), on a private copy: leaves a page with nothing but its
    /// comments, drawn into its content as they print. Links, form fields and pop-up windows go. Returns whether any
    /// comment was drawn.
    /// </summary>
    public bool KeepOnlyCommentsDrawn(int pageIndex)
    {
        RemovePageContent(pageIndex);
        bool any = false;
        WithPage(pageIndex, page =>
        {
            for (int index = FPDFPage_GetAnnotCount(page) - 1; index >= 0; index--)
            {
                int subtype = 0;
                WithAnnotation(page, index, annotation => subtype = FPDFAnnot_GetSubtype(annotation));
                if (Import.CommentReader.IsCommentSubtype(subtype))
                {
                    any = true;
                }
                else if (!FPDFPage_RemoveAnnot(page, index))
                {
                    throw new InvalidOperationException("PDFium could not clear a page to draw its comments.");
                }
            }

            if (any && FPDFPage_Flatten(page, FLAT_PRINT) == FLATTEN_FAIL)
            {
                throw new InvalidOperationException("PDFium could not draw a page's comments.");
            }
        });
        return any;
    }

    /// <summary>
    /// Draws page <paramref name="sourcePage"/> of <paramref name="source"/> on top of this page's content, in the
    /// same place: the source must be a copy of this document, so the pages have the same boxes.
    /// </summary>
    public void DrawPageOver(int pageIndex, PdfiumDocument source, int sourcePage)
    {
        ArgumentNullException.ThrowIfNull(source);
        WithPage(pageIndex, page =>
        {
            nint xobject = FPDF_NewXObjectFromPage(_document, source._document, sourcePage);
            if (xobject == 0)
            {
                throw new InvalidOperationException("PDFium could not draw a page's comments into it.");
            }

            try
            {
                nint form = FPDF_NewFormObjectFromXObject(xobject);
                if (form == 0 || !FPDFPage_InsertObject(page, form))
                {
                    throw new InvalidOperationException("PDFium could not draw a page's comments into it.");
                }
            }
            finally
            {
                FPDF_CloseXObject(xobject);
            }

            if (!FPDFPage_GenerateContent(page))
            {
                throw new InvalidOperationException("PDFium could not regenerate the page content.");
            }
        });
    }

    /// <summary>
    /// Moves an annotation by (<paramref name="dx"/>, <paramref name="dy"/>) in user space: its rectangle, and with it
    /// its appearance, plus the areas and pen strokes other apps redraw it from, and its pop-up window.
    /// </summary>
    public void MoveAnnotation(int pageIndex, int annotationIndex, double dx, double dy) => WithPage(pageIndex, page =>
        WithAnnotation(page, annotationIndex, annotation =>
        {
            Shift(annotation, dx, dy);
            unsafe
            {
                // Quad points first: setting them can widen the appearance's box, which the rectangle then follows.
                nuint quads = FPDFAnnot_CountAttachmentPoints(annotation);
                for (nuint quad = 0; quad < quads; quad++)
                {
                    if (FPDFAnnot_GetAttachmentPoints(annotation, quad, out FsQuadPointsF points))
                    {
                        float x = (float)dx, y = (float)dy;
                        var moved = new FsQuadPointsF
                        {
                            X1 = points.X1 + x, Y1 = points.Y1 + y, X2 = points.X2 + x, Y2 = points.Y2 + y,
                            X3 = points.X3 + x, Y3 = points.Y3 + y, X4 = points.X4 + x, Y4 = points.Y4 + y,
                        };
                        if (!FPDFAnnot_SetAttachmentPoints(annotation, quad, moved))
                        {
                            throw new InvalidOperationException("PDFium could not move a comment's areas.");
                        }
                    }
                }

                if (FPDFAnnot_GetSubtype(annotation) == FPDF_ANNOT_INK)
                {
                    MoveInk(annotation, dx, dy);
                }
            }

            nint popup = FPDFAnnot_GetLinkedAnnot(annotation, "Popup");
            if (popup != 0)
            {
                try
                {
                    Shift(popup, dx, dy);
                }
                finally
                {
                    FPDFPage_CloseAnnot(popup);
                }
            }
        }));

    /// <summary>Whether an annotation's dictionary has an entry, such as /C.</summary>
    public bool AnnotationHasKey(int pageIndex, int annotationIndex, string key)
    {
        bool has = false;
        WithPage(pageIndex, page => WithAnnotation(page, annotationIndex, annotation => has = FPDFAnnot_HasKey(annotation, key)));
        return has;
    }

    /// <summary>Sets a string entry of an annotation, such as its /Contents.</summary>
    public void SetAnnotationString(int pageIndex, int annotationIndex, string key, string value) =>
        WithPage(pageIndex, page => WithAnnotation(page, annotationIndex, annotation => PdfiumPageEditor.SetString(annotation, key, value)));

    /// <summary>
    /// Removes every note from a page (N8): each Text annotation (notes, their replies and review states) with its
    /// pop-up window. Returns how many went.
    /// </summary>
    public int RemoveNotes(int pageIndex)
    {
        int[] notes;
        try
        {
            notes = [.. GetAnnotations(pageIndex).Select((annotation, index) => (annotation, index))
                .Where(pair => pair.annotation.Subtype == FPDF_ANNOT_TEXT)
                .Select(pair => pair.index)];
        }
        catch (PdfPageException)
        {
            return 0;
        }

        if (notes.Length > 0)
        {
            RemoveAnnotations(pageIndex, notes);
        }

        return notes.Length;
    }

    /// <summary>Removes annotations by index, with the pop-up windows that showed their words.</summary>
    public void RemoveAnnotations(int pageIndex, IReadOnlyCollection<int> indexes)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        WithPage(pageIndex, page =>
        {
            var removing = new HashSet<int>(indexes);
            foreach (int index in indexes)
            {
                WithAnnotation(page, index, annotation =>
                {
                    nint popup = FPDFAnnot_GetLinkedAnnot(annotation, "Popup");
                    if (popup != 0)
                    {
                        int popupIndex = FPDFPage_GetAnnotIndex(page, popup);
                        FPDFPage_CloseAnnot(popup);
                        if (popupIndex >= 0)
                        {
                            removing.Add(popupIndex);
                        }
                    }
                });
            }

            foreach (int index in removing.OrderDescending())
            {
                if (!FPDFPage_RemoveAnnot(page, index))
                {
                    throw new InvalidOperationException("PDFium could not remove a comment.");
                }
            }
        });
    }

    private static void Shift(nint annotation, double dx, double dy)
    {
        if (!FPDFAnnot_GetRect(annotation, out FsRectF rect))
        {
            return;
        }

        var moved = new FsRectF
        {
            Left = (float)(rect.Left + dx),
            Right = (float)(rect.Right + dx),
            Top = (float)(rect.Top + dy),
            Bottom = (float)(rect.Bottom + dy),
        };
        if (!FPDFAnnot_SetRect(annotation, moved))
        {
            throw new InvalidOperationException("PDFium could not move a comment.");
        }
    }

    private static unsafe void MoveInk(nint annotation, double dx, double dy)
    {
        int count = (int)FPDFAnnot_GetInkListCount(annotation).Value;
        var strokes = new List<FsPointF[]>(count);
        for (int stroke = 0; stroke < count; stroke++)
        {
            int length = (int)FPDFAnnot_GetInkListPath(annotation, new CULong((uint)stroke), null, new CULong(0)).Value;
            var points = new FsPointF[length];
            fixed (FsPointF* first = points)
            {
                FPDFAnnot_GetInkListPath(annotation, new CULong((uint)stroke), first, new CULong((uint)length));
            }

            strokes.Add([.. points.Select(point => new FsPointF { X = (float)(point.X + dx), Y = (float)(point.Y + dy) })]);
        }

        // The appearance was moved with the rectangle; adding strokes doesn't touch it.
        if (!FPDFAnnot_RemoveInkList(annotation))
        {
            throw new InvalidOperationException("PDFium could not move a drawing's strokes.");
        }

        foreach (FsPointF[] points in strokes.Where(points => points.Length > 0))
        {
            fixed (FsPointF* first = points)
            {
                if (FPDFAnnot_AddInkStroke(annotation, first, (nuint)points.Length) < 0)
                {
                    throw new InvalidOperationException("PDFium could not move a drawing's strokes.");
                }
            }
        }
    }

    /// <summary>
    /// How another app drew an annotation (FS-954, A5): the first stroked path's colour and width in its appearance
    /// (a highlight's fill), whether a shape is filled, a text box's size and colour from /DA, and its points: a line's
    /// ends, a drawing's strokes or a highlight's areas. Null when there's nothing to read.
    /// </summary>
    public Core.Model.CommentStyle? GetCommentStyle(int pageIndex, int annotationIndex) => WithPage(pageIndex, page =>
    {
        Core.Model.CommentStyle? style = null;
        WithAnnotation(page, annotationIndex, annotation =>
        {
            int subtype = FPDFAnnot_GetSubtype(annotation);
            Core.Model.InkColor? colour = null, fill = null;
            double width = 1;
            bool isFilled = false;
            int figures = 0;
            int count = FPDFAnnot_GetObjectCount(annotation);
            for (int index = 0; index < count; index++)
            {
                nint obj = FPDFAnnot_GetObject(annotation, index);
                if (obj == 0 || FPDFPageObj_GetType(obj) != FPDF_PAGEOBJ_PATH || !FPDFPath_GetDrawMode(obj, out int fillMode, out bool stroke))
                {
                    continue;
                }

                figures += Enumerable.Range(0, FPDFPath_CountSegments(obj))
                    .Count(segment => FPDFPathSegment_GetType(FPDFPath_GetPathSegment(obj, segment)) == FPDF_SEGMENT_MOVETO);
                if (stroke && colour is null && FPDFPageObj_GetStrokeColor(obj, out uint r, out uint g, out uint b, out _))
                {
                    colour = new Core.Model.InkColor((byte)r, (byte)g, (byte)b);
                    width = FPDFPageObj_GetStrokeWidth(obj, out float w) && w > 0 ? w : 1;
                }

                if (fillMode != 0)
                {
                    isFilled = true;
                    if (fill is null && FPDFPageObj_GetFillColor(obj, out uint fr, out uint fg, out uint fb, out _))
                    {
                        fill = new Core.Model.InkColor((byte)fr, (byte)fg, (byte)fb);
                    }
                }
            }

            double fontSize = 12;
            if (subtype == FPDF_ANNOT_FREETEXT && ParseDefaultAppearance(GetString(annotation, "DA")) is { } appearance)
            {
                (colour, fontSize) = (appearance.Colour ?? colour, appearance.Size ?? fontSize);
            }

            IReadOnlyList<IReadOnlyList<Core.Model.PdfPoint>> points = subtype switch
            {
                FPDF_ANNOT_INK => InkStrokes(annotation),
                FPDF_ANNOT_LINE when FPDFAnnot_GetLine(annotation, out FsPointF start, out FsPointF end) =>
                    [[new(start.X, start.Y), new(end.X, end.Y)]],
                FPDF_ANNOT_HIGHLIGHT => Quads(annotation),
                _ => [],
            };
            style = new Core.Model.CommentStyle(
                subtype == FPDF_ANNOT_HIGHLIGHT ? fill ?? colour : colour,
                width,
                isFilled && subtype is FPDF_ANNOT_SQUARE or FPDF_ANNOT_CIRCLE,
                fontSize,
                points,
                HasArrow: subtype == FPDF_ANNOT_LINE && figures > 1);
        });
        return style;
    });

    /// <summary>The colour ("r g b rg", or "g g") and size ("/Font size Tf") in a /DA string.</summary>
    internal static (Core.Model.InkColor? Colour, double? Size)? ParseDefaultAppearance(string appearance)
    {
        if (string.IsNullOrWhiteSpace(appearance))
        {
            return null;
        }

        string[] tokens = appearance.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Core.Model.InkColor? colour = null;
        double? size = null;
        static bool Number(string token, out double value) =>
            double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
        static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
        for (int i = 0; i < tokens.Length; i++)
        {
            switch (tokens[i])
            {
                case "rg" when i >= 3 && Number(tokens[i - 3], out double r) && Number(tokens[i - 2], out double g) && Number(tokens[i - 1], out double b):
                    colour = new Core.Model.InkColor(Channel(r), Channel(g), Channel(b));
                    break;
                case "g" when i >= 1 && Number(tokens[i - 1], out double grey):
                    colour = new Core.Model.InkColor(Channel(grey), Channel(grey), Channel(grey));
                    break;
                case "Tf" when i >= 1 && Number(tokens[i - 1], out double points) && points > 0:
                    size = points;
                    break;
            }
        }

        return (colour, size);
    }

    private static unsafe List<IReadOnlyList<Core.Model.PdfPoint>> InkStrokes(nint annotation)
    {
        int count = (int)FPDFAnnot_GetInkListCount(annotation).Value;
        var strokes = new List<IReadOnlyList<Core.Model.PdfPoint>>(count);
        for (int stroke = 0; stroke < count; stroke++)
        {
            int length = (int)FPDFAnnot_GetInkListPath(annotation, new CULong((uint)stroke), null, new CULong(0)).Value;
            var points = new FsPointF[length];
            fixed (FsPointF* first = points)
            {
                FPDFAnnot_GetInkListPath(annotation, new CULong((uint)stroke), first, new CULong((uint)length));
            }

            if (length > 0)
            {
                strokes.Add([.. points.Select(point => new Core.Model.PdfPoint(point.X, point.Y))]);
            }
        }

        return strokes;
    }

    private static List<IReadOnlyList<Core.Model.PdfPoint>> Quads(nint annotation)
    {
        var quads = new List<IReadOnlyList<Core.Model.PdfPoint>>();
        nuint count = FPDFAnnot_CountAttachmentPoints(annotation);
        for (nuint quad = 0; quad < count; quad++)
        {
            if (FPDFAnnot_GetAttachmentPoints(annotation, quad, out FsQuadPointsF q))
            {
                quads.Add([new(q.X1, q.Y1), new(q.X2, q.Y2), new(q.X3, q.Y3), new(q.X4, q.Y4)]);
            }
        }

        return quads;
    }

    private static void WithAnnotation(nint page, int index, Action<nint> action)
    {
        nint annotation = FPDFPage_GetAnnot(page, index);
        if (annotation == 0)
        {
            return;
        }

        try
        {
            action(annotation);
        }
        finally
        {
            FPDFPage_CloseAnnot(annotation);
        }
    }
}
