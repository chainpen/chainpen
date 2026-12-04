using System.Runtime.InteropServices;
using Chainpen.Core.Model;
using static Chainpen.Pdf.Pdfium.PdfiumNative;

namespace Chainpen.Pdf.Pdfium;

/// <summary>An annotation on a page as PDFium reads it (FS-954).</summary>
/// <param name="Subtype">The FPDF_ANNOT_* subtype.</param>
/// <param name="Name">Its /NM, or empty.</param>
/// <param name="Rect">Where it is, in PDF user space.</param>
/// <param name="Flags">Its /F flags.</param>
/// <param name="Contents">Its /Contents, or empty.</param>
/// <param name="Author">Its /T, or empty.</param>
/// <param name="Modified">Its /M as written, or empty.</param>
public sealed record PdfAnnotation(int Subtype, string Name, PdfBox Rect, int Flags, string Contents, string Author = "", string Modified = "")
{
    public bool IsLocked => (Flags & FPDF_ANNOT_FLAG_LOCKED) != 0;

    public bool IsReadOnly => (Flags & FPDF_ANNOT_FLAG_READONLY) != 0;
}

public sealed partial class PdfiumDocument
{
    /// <summary>Every annotation on a page, in the order it lists them (the order they're drawn).</summary>
    public IReadOnlyList<PdfAnnotation> GetAnnotations(int pageIndex) => WithPage(pageIndex, page =>
    {
        int count = FPDFPage_GetAnnotCount(page);
        var annotations = new List<PdfAnnotation>(count);
        for (int index = 0; index < count; index++)
        {
            nint annotation = FPDFPage_GetAnnot(page, index);
            if (annotation == 0)
            {
                continue;
            }

            try
            {
                FPDFAnnot_GetRect(annotation, out FsRectF rect);
                annotations.Add(new PdfAnnotation(
                    FPDFAnnot_GetSubtype(annotation),
                    GetString(annotation, "NM"),
                    new PdfBox(Math.Min(rect.Left, rect.Right), Math.Min(rect.Bottom, rect.Top), Math.Max(rect.Left, rect.Right), Math.Max(rect.Bottom, rect.Top)),
                    FPDFAnnot_GetFlags(annotation),
                    GetString(annotation, "Contents"),
                    GetString(annotation, "T"),
                    GetString(annotation, "M")));
            }
            finally
            {
                FPDFPage_CloseAnnot(annotation);
            }
        }

        return (IReadOnlyList<PdfAnnotation>)annotations;
    });

    /// <summary>
    /// Removes every comment and mark from a page (FS-954, A10): all annotations but links and form fields, and the
    /// pop-up windows that showed the comments' words. Returns how many comments went, pop-ups not counted.
    /// </summary>
    public int RemoveComments(int pageIndex) => WithPage(pageIndex, page =>
    {
        int removed = 0;
        for (int index = FPDFPage_GetAnnotCount(page) - 1; index >= 0; index--)
        {
            nint annotation = FPDFPage_GetAnnot(page, index);
            if (annotation == 0)
            {
                continue;
            }

            int subtype;
            try
            {
                subtype = FPDFAnnot_GetSubtype(annotation);
            }
            finally
            {
                FPDFPage_CloseAnnot(annotation);
            }

            bool isPopup = subtype == FPDF_ANNOT_POPUP;
            if (!isPopup && !Import.CommentReader.IsCommentSubtype(subtype))
            {
                continue;
            }

            if (!FPDFPage_RemoveAnnot(page, index))
            {
                throw new InvalidOperationException("PDFium could not remove a comment from the final copy.");
            }

            removed += isPopup ? 0 : 1;
        }

        return removed;
    });

    private static unsafe string GetString(nint annotation, string key)
    {
        ulong bytes = FPDFAnnot_GetStringValue(annotation, key, null, new CULong(0)).Value;
        if (bytes <= 2 || bytes > int.MaxValue)
        {
            return "";
        }

        var buffer = new char[bytes / 2];
        fixed (char* chars = buffer)
        {
            FPDFAnnot_GetStringValue(annotation, key, chars, new CULong((nuint)bytes));
        }

        return new string(buffer, 0, buffer.Length - 1);
    }
}
