using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Pdfium;
using static Chainpen.Pdf.Pdfium.PdfiumNative;

namespace Chainpen.Pdf.Import;

/// <summary>Finds the comments and marks other apps added to a PDF (FS-954) and what Chainpen can do with each.</summary>
public static class CommentReader
{
    private const int Hidden = 1 << 1, NoView = 1 << 5, LockedContents = 1 << 9;

    // PDFium's FPDF_ANNOT_* subtypes this needs beyond the ones Chainpen writes.
    private const int Polygon = 7, PolyLine = 8, Underline = 10, Squiggly = 11, StrikeOut = 12, XfaWidget = 27;

    /// <summary>The page's comments in the order the file lists them; hidden ones are left out.</summary>
    public static IReadOnlyList<Comment> Read(PdfiumDocument pdf, int pageIndex)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        IReadOnlyList<PdfAnnotation> annotations = pdf.GetAnnotations(pageIndex);
        var comments = new List<Comment>();
        for (int index = 0; index < annotations.Count; index++)
        {
            PdfAnnotation annotation = annotations[index];
            if (!IsComment(annotation) || (annotation.Flags & (Hidden | NoView)) != 0)
            {
                continue;
            }

            CommentKind kind = KindOf(annotation.Subtype);
            comments.Add(new Comment(
                pageIndex,
                index,
                annotation.Name,
                kind,
                annotation.Rect,
                annotation.Author,
                PdfDate.Parse(annotation.Modified),
                annotation.Contents,
                IsLocked: annotation.IsLocked || annotation.IsReadOnly,
                IsContentsLocked: (annotation.Flags & LockedContents) != 0)
            {
                // What a changeable kind looks like, so it can become one of Chainpen's items when it's changed (A5).
                Style = Comment.AccessFor(kind) == CommentAccess.CanChange ? pdf.GetCommentStyle(pageIndex, index) : null,
            });
        }

        return comments;
    }

    /// <summary>
    /// Whether an annotation is a comment or mark: not a link, a form field or a pop-up window (which only shows
    /// another annotation's words), and not one of Chainpen's own.
    /// </summary>
    public static bool IsComment(PdfAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        return IsCommentSubtype(annotation.Subtype) && !annotation.Name.StartsWith(SavedAnnotation.NamePrefix, StringComparison.Ordinal);
    }

    /// <summary>Whether annotations of this subtype are comments and marks, whoever added them.</summary>
    internal static bool IsCommentSubtype(int subtype) =>
        subtype is not (FPDF_ANNOT_LINK or FPDF_ANNOT_WIDGET or XfaWidget or FPDF_ANNOT_POPUP);

    private static CommentKind KindOf(int subtype) => subtype switch
    {
        FPDF_ANNOT_FREETEXT => CommentKind.TextBox,
        FPDF_ANNOT_INK => CommentKind.Drawing,
        FPDF_ANNOT_SQUARE => CommentKind.Rectangle,
        FPDF_ANNOT_CIRCLE => CommentKind.Ellipse,
        FPDF_ANNOT_LINE => CommentKind.Line,
        FPDF_ANNOT_HIGHLIGHT => CommentKind.Highlight,
        FPDF_ANNOT_STAMP => CommentKind.Stamp,
        FPDF_ANNOT_TEXT => CommentKind.StickyNote,
        Underline or Squiggly or StrikeOut => CommentKind.TextMarkup,
        Polygon or PolyLine => CommentKind.Polygon,
        _ => CommentKind.Other,
    };
}
