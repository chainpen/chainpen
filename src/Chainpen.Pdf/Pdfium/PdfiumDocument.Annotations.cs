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
public sealed record PdfAnnotation(int Subtype, string Name, PdfBox Rect, int Flags, string Contents)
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
                    GetString(annotation, "Contents")));
            }
            finally
            {
                FPDFPage_CloseAnnot(annotation);
            }
        }

        return (IReadOnlyList<PdfAnnotation>)annotations;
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
