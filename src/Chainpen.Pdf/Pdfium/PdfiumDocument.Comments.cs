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
