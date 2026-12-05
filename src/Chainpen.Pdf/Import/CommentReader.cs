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

    /// <summary>
    /// The page's comments in the order the file lists them; hidden ones are left out. A note (Text) comes with its
    /// thread (N6); its replies and review states are part of it, not comments of their own.
    /// </summary>
    public static IReadOnlyList<Comment> Read(PdfiumDocument pdf, int pageIndex)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        IReadOnlyList<PdfAnnotation> annotations = pdf.GetAnnotations(pageIndex);
        Dictionary<int, List<int>> threads = Threads(annotations);
        var comments = new List<Comment>();
        for (int index = 0; index < annotations.Count; index++)
        {
            PdfAnnotation annotation = annotations[index];
            if (!IsComment(annotation) || (annotation.Flags & (Hidden | NoView)) != 0 || IsReply(annotation))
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
                Thread = kind == CommentKind.StickyNote
                    ? ThreadOf(annotation, annotations, threads.TryGetValue(index, out List<int>? members) ? members : [], pageIndex)
                    : null,
            });
        }

        return comments;
    }

    /// <summary>A Text annotation that answers another annotation (/IRT): a reply or a review state, not a note.</summary>
    internal static bool IsReply(PdfAnnotation annotation) => annotation.Subtype == FPDF_ANNOT_TEXT && annotation.InReplyTo >= 0;

    /// <summary>
    /// The replies and states of each note on a page, by the note's index: every Text annotation whose /IRT leads,
    /// perhaps through other replies, to a Text annotation that answers nothing.
    /// </summary>
    internal static Dictionary<int, List<int>> Threads(IReadOnlyList<PdfAnnotation> annotations)
    {
        var threads = new Dictionary<int, List<int>>();
        for (int index = 0; index < annotations.Count; index++)
        {
            if (!IsReply(annotations[index]))
            {
                continue;
            }

            int root = index;
            // A file could point replies at each other in a circle; a real thread is never this deep.
            for (int step = 0; step < 64 && root >= 0 && root < annotations.Count && IsReply(annotations[root]); step++)
            {
                root = annotations[root].InReplyTo;
            }

            if (root >= 0 && root < annotations.Count && root != index && annotations[root].Subtype == FPDF_ANNOT_TEXT && !IsReply(annotations[root]))
            {
                if (!threads.TryGetValue(root, out List<int>? members))
                {
                    threads[root] = members = [];
                }

                members.Add(index);
            }
        }

        return threads;
    }

    /// <summary>
    /// A note's thread as the file has it: replies in the order they were written, and the latest review state
    /// (Acrobat's /StateModel /Review; "Completed" is resolved). Marked states and grouped annotations are only members.
    /// </summary>
    private static NoteThread ThreadOf(PdfAnnotation note, IReadOnlyList<PdfAnnotation> annotations, List<int> members, int pageIndex)
    {
        var replies = members
            .Where(index => annotations[index].StateModel.Length == 0 && annotations[index].ReplyType != "Group")
            .Select(index => (Index: index, Annotation: annotations[index], When: PdfDate.Parse(annotations[index].Created) ?? PdfDate.Parse(annotations[index].Modified)))
            .OrderBy(reply => reply.When ?? DateTimeOffset.MinValue)
            .ThenBy(reply => reply.Index)
            .Select(reply => new NoteReply(StableId(pageIndex, reply.Index), reply.Annotation.Author, reply.When, reply.Annotation.Contents) { SourceIndex = reply.Index });
        NoteStatus? status = members
            .Where(index => annotations[index].StateModel == "Review")
            .Select(index => (Index: index, Annotation: annotations[index], When: PdfDate.Parse(annotations[index].Modified) ?? PdfDate.Parse(annotations[index].Created)))
            .OrderBy(state => state.When ?? DateTimeOffset.MinValue)
            .ThenBy(state => state.Index)
            .Select(state => new NoteStatus(state.Annotation.State == "Completed", state.Annotation.Author, state.When, state.Index))
            .LastOrDefault();
        return new NoteThread([.. replies], status, [.. members]) { Created = PdfDate.Parse(note.Created) };
    }

    /// <summary>The same id every time for one reply in the file, so reading it twice gives an equal note.</summary>
    private static Guid StableId(int pageIndex, int index)
    {
        Span<byte> key = stackalloc byte[12];
        "rply"u8.CopyTo(key);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(key[4..], pageIndex);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(key[8..], index);
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(key, hash);
        return new Guid(hash[..16]);
    }

    /// <summary>
    /// Whether an annotation is a comment or mark: not a link, a form field or a pop-up window (which only shows
    /// another annotation's words), and not one of Chainpen's own.
    /// </summary>
    public static bool IsComment(PdfAnnotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        return IsCommentSubtype(annotation.Subtype) && !annotation.Name.StartsWith(SavedAnnotation.NamePrefix, StringComparison.Ordinal)
            && annotation.PartKey.Length == 0;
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
