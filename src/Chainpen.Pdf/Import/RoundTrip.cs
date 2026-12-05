using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.Pdf.Import;

/// <summary>What another app did to the working copy's items, for the list shown on opening it (FS-954, A8).</summary>
public enum RoundTripChangeKind
{
    /// <summary>A text item says something else now.</summary>
    Changed,

    Moved,

    /// <summary>Made bigger or smaller (and maybe moved) in the other app.</summary>
    Resized,

    Deleted,

    /// <summary>The other app added comments or marks of its own.</summary>
    Added,
}

/// <summary>One line of the list: an item as it was saved (or a kind of comment added), and on which page.</summary>
/// <param name="Item">The item as Chainpen saved it; null for <see cref="RoundTripChangeKind.Added"/>.</param>
/// <param name="NewText">For a changed text item, what it says now.</param>
/// <param name="AddedKind">For added comments, their kind; <paramref name="Count"/> says how many.</param>
public sealed record RoundTripChange(RoundTripChangeKind Kind, int PageIndex, Item? Item, string? NewText = null, CommentKind? AddedKind = null, int Count = 1);

/// <summary>
/// A working copy another app changed, opened as it is now (FS-954, A8, A9): the file without Chainpen's own
/// annotations, and the items they were, matched by /NM with the other app's changes applied. Whiteout is part of the
/// page now; its items are kept over it, so a final copy still removes what it covers.
/// </summary>
/// <param name="Source">The file as it is now, without Chainpen's annotations: what the editor shows and saves from.</param>
/// <param name="Document">The items as they are now; other apps' comments become items again as pages load.</param>
/// <param name="HadWhiteout">The saved edits had whiteout, now part of the page.</param>
public sealed record RoundTrip(byte[] Source, DocumentState Document, IReadOnlyList<RoundTripChange> Changes, bool HadWhiteout)
{
    /// <summary>Matches the record's items to the file's annotations as they are now.</summary>
    public static RoundTrip From(byte[] file, SessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(record);
        using PdfiumDocument pdf = PdfiumDocument.Open(file);
        int pageCount = pdf.PageCount;
        DocumentState saved = record.Document;

        // The working copy's pages are the record's pages in order; pages the other app added get entries of their own.
        PageEntry[] pages =
        [
            .. Enumerable.Range(0, pageCount).Select(index => index < saved.Pages.Length
                ? new PageEntry(saved.Pages[index].Id, index, Rotation.None)
                : PageEntry.ForSource(index)),
        ];
        var pageOf = new Dictionary<PageId, int>();
        for (int index = 0; index < Math.Min(pageCount, saved.Pages.Length); index++)
        {
            pageOf[saved.Pages[index].Id] = index;
        }

        var annotations = new Dictionary<string, (int Page, PdfAnnotation Annotation)>(StringComparer.Ordinal);
        var byItem = new Dictionary<ItemId, (int Page, PdfAnnotation Annotation)>();
        var transforms = new PageTransform[pageCount];
        var onPage = new IReadOnlyList<PdfAnnotation>[pageCount];
        for (int index = 0; index < pageCount; index++)
        {
            transforms[index] = new PageTransform(pdf.GetPageInfo(index).ToSourcePage(), Rotation.None);
            onPage[index] = pdf.GetAnnotations(index);
            foreach (PdfAnnotation annotation in onPage[index])
            {
                if (annotation.Name.StartsWith(SavedAnnotation.NamePrefix, StringComparison.Ordinal))
                {
                    annotations.TryAdd(annotation.Name, (index, annotation));
                }

                // A11: apps that drop /NM (Preview) keep the item key, which names the item.
                if (AnnotationKeys.ItemIdFromKey(annotation.ItemKey) is { } id)
                {
                    byItem.TryAdd(id, (index, annotation));
                }
            }
        }

        var items = new List<Item>();
        var changes = new List<RoundTripChange>();
        // Other apps' replies and states on Chainpen's notes: they become part of the note, so they leave the file.
        var folded = new HashSet<(int Page, int Index)>();
        bool hadWhiteout = false;
        foreach (Item item in saved.Items)
        {
            if (!pageOf.TryGetValue(item.Page, out int page))
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Deleted, saved.IndexOf(item.Page), item));
                continue;
            }

            switch (item)
            {
                case CommentItem or NoteItem { Source: not null }:
                    // Other apps' comments and notes are read again from the file as it is now.
                    continue;

                case ShapeItem { Kind: ShapeKind.Whiteout }:
                    // Drawn into the page now, so fixed in place; kept as an item so a final copy still removes what
                    // it covers.
                    hadWhiteout = true;
                    items.Add(item with { IsFixed = true });
                    continue;
            }

            if (!record.Annotations.TryGetValue(item.Id, out SavedAnnotation savedAnnotation))
            {
                // Under a whiteout: drawn into the page, under it, when it was saved.
                continue;
            }

            if (!annotations.TryGetValue(savedAnnotation.Name, out var found) && !byItem.TryGetValue(item.Id, out found))
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Deleted, page, item));
                continue;
            }

            Item now = item;
            if (found.Page != page)
            {
                now = now with { Page = pages[found.Page].Id };
            }

            PageRect before = transforms[found.Page].ToDisplay(savedAnnotation.Rect);
            PageRect after = transforms[found.Page].ToDisplay(found.Annotation.Rect);
            double dx = after.X - before.X, dy = after.Y - before.Y;
            bool moved = Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5 || found.Page != page;
            bool resized = Math.Abs(after.Width - before.Width) > 0.5 || Math.Abs(after.Height - before.Height) > 0.5;
            if (resized)
            {
                now = Fit(now, before, after);
            }
            else if (moved)
            {
                now = ItemGeometry.MoveBy(now, dx, dy);
            }

            string? newText = null;
            bool restyled = false;
            if (now is TextItem text)
            {
                string contents = found.Annotation.Contents.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                if (contents.Length > 0 && contents.Length <= TextItem.MaxLength && contents != text.Text)
                {
                    now = text with { Text = contents };
                    newText = contents;
                }

                // A size or colour chosen in the other app (Preview's font panel) is in /DA.
                if (PdfiumDocument.ParseDefaultAppearance(found.Annotation.DefaultAppearance) is { } appearance && now is TextItem styled)
                {
                    double size = appearance.Size is { } points ? Math.Clamp(Math.Round(points, 1), TextItem.MinFontSize, TextItem.MaxFontSize) : styled.FontSize;
                    InkColor colour = appearance.Colour is { } read && !Near(read, styled.Color) ? read : styled.Color;
                    if (Math.Abs(size - styled.FontSize) > 0.05 || colour != styled.Color)
                    {
                        now = styled with { FontSize = size, Color = colour };
                        restyled = true;
                    }
                }
            }

            if (now is NoteItem note)
            {
                int at = IndexOf(onPage[found.Page], found.Annotation);
                string contents = Lines(found.Annotation.Contents);
                if (contents != note.Text && contents.Length <= NoteItem.MaxLength)
                {
                    note = note with { Text = contents, Modified = PdfDate.Parse(found.Annotation.Modified) ?? note.Modified };
                    newText = contents;
                }

                NoteItem threaded = Thread(note, onPage[found.Page], at, found.Page, folded);
                restyled = !threaded.Replies.SequenceEqual(note.Replies) || threaded.Status != note.Status;
                now = threaded;
            }

            if (newText is not null)
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Changed, found.Page, item, newText));
            }
            else if (restyled)
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Changed, found.Page, item));
            }
            else if (resized)
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Resized, found.Page, item));
            }
            else if (moved)
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Moved, found.Page, item));
            }

            items.Add(now);
        }

        // Chainpen's annotations become its items again, so they're taken out of the file it shows and saves from.
        for (int index = 0; index < pageCount; index++)
        {
            int[] own = [.. pdf.GetAnnotations(index)
                .Select((annotation, at) => (annotation, at))
                .Where(pair => pair.annotation.Name.StartsWith(SavedAnnotation.NamePrefix, StringComparison.Ordinal)
                    || pair.annotation.HasRecordKey
                    || pair.annotation.PartKey.Length > 0
                    || folded.Contains((index, pair.at))
                    || AnnotationKeys.ItemIdFromKey(pair.annotation.ItemKey) is not null)
                .Select(pair => pair.at)];
            if (own.Length > 0)
            {
                pdf.RemoveAnnotations(index, own);
            }
        }

        byte[] source = PdfCompactor.Compact(pdf.SaveCopy(removeSecurity: true));
        changes.AddRange(Added(source, saved));
        var document = new DocumentState([.. pages], [.. items]);
        return new RoundTrip(source, document, changes, hadWhiteout);
    }

    /// <summary>
    /// An item resized in another app (A8, A11): its annotation's box went from <paramref name="before"/> to
    /// <paramref name="after"/>, so the item is stretched the same way and stays one of Chainpen's own items. Boxes
    /// (shapes, highlights, drawings, signatures, pictures) take the new size as it is, and a tick or cross stays square,
    /// the size of its smaller side. Text only moves with its box's top-left: resizing a text box in another app changes
    /// the box, not its words' size (a new size or colour comes from /DA instead).
    /// </summary>
    internal static Item Fit(Item item, PageRect before, PageRect after)
    {
        if (before.Width <= 0 || before.Height <= 0 || after.Width <= 0 || after.Height <= 0)
        {
            return ItemGeometry.MoveBy(item, after.X - before.X, after.Y - before.Y);
        }

        double sx = after.Width / before.Width, sy = after.Height / before.Height;
        double x = after.X + ((item.X - before.X) * sx), y = after.Y + ((item.Y - before.Y) * sy);
        return item switch
        {
            TextItem or NoteItem => ItemGeometry.MoveBy(item, after.X - before.X, after.Y - before.Y),
            MarkItem mark => mark with { X = x, Y = y, Size = Math.Clamp(Math.Round(mark.Size * Math.Min(sx, sy), 1), MarkItem.MinSize, MarkItem.MaxSize) },
            ShapeItem shape => shape with { X = x, Y = y, Width = shape.Width * sx, Height = shape.Height * sy },
            InkItem ink => ink with { X = x, Y = y, Width = ink.Width * sx, Height = ink.Height * sy },
            SignatureItem signature => signature with { X = x, Y = y, Width = signature.Width * sx, Height = signature.Height * sy },
            PictureItem picture => picture with { X = x, Y = y, Width = picture.Width * sx, Height = picture.Height * sy },
            _ => item with { X = x, Y = y },
        };
    }

    /// <summary>
    /// A note of Chainpen's as its thread is in the file now (A8, N3): its own replies with any new words, without the
    /// ones deleted elsewhere; replies another app added, at the end; and a review state another app set since.
    /// Those other apps' annotations are added to <paramref name="folded"/>: they're part of the note now.
    /// </summary>
    private static NoteItem Thread(NoteItem note, IReadOnlyList<PdfAnnotation> annotations, int rootIndex, int page, HashSet<(int Page, int Index)> folded)
    {
        if (rootIndex < 0 || !CommentReader.Threads(annotations).TryGetValue(rootIndex, out List<int>? members))
        {
            members = [];
        }

        string prefix = SavedAnnotation.NameFor(note.Id) + "-r";
        var ours = members.Select(index => annotations[index]).Where(annotation => annotation.NameOrPart.StartsWith(prefix, StringComparison.Ordinal))
            .GroupBy(annotation => annotation.NameOrPart, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var replies = new List<NoteReply>();
        foreach (NoteReply reply in note.Replies)
        {
            if (ours.TryGetValue(prefix + reply.Id.ToString("N", System.Globalization.CultureInfo.InvariantCulture), out PdfAnnotation? annotation))
            {
                string words = Lines(annotation.Contents);
                replies.Add(words != reply.Text && words.Length <= NoteItem.MaxLength ? reply with { Text = words } : reply);
            }
        }

        NoteStatus? status = note.Status;
        foreach (int index in members.Where(index => !annotations[index].NameOrPart.StartsWith(SavedAnnotation.NamePrefix, StringComparison.Ordinal)))
        {
            PdfAnnotation other = annotations[index];
            folded.Add((page, index));
            DateTimeOffset? when = PdfDate.Parse(other.Modified) ?? PdfDate.Parse(other.Created);
            if (other.StateModel == "Review")
            {
                if (status?.Changed is not { } last || when is { } changed && changed > last)
                {
                    status = new NoteStatus(other.State == "Completed", other.Author, when);
                }
            }
            else if (other.StateModel.Length == 0 && other.ReplyType != "Group" && replies.Count < NoteItem.MaxReplies)
            {
                replies.Add(new NoteReply(Guid.NewGuid(), other.Author, PdfDate.Parse(other.Created) ?? when, Lines(other.Contents)));
            }
        }

        return note with { Replies = [.. replies], Status = status };
    }

    private static int IndexOf(IReadOnlyList<PdfAnnotation> annotations, PdfAnnotation annotation)
    {
        for (int index = 0; index < annotations.Count; index++)
        {
            if (ReferenceEquals(annotations[index], annotation))
            {
                return index;
            }
        }

        return -1;
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    // /DA holds colours to three decimals, so Chainpen's own colour reads back a shade off.
    private static bool Near(InkColor a, InkColor b) => Math.Abs(a.R - b.R) <= 2 && Math.Abs(a.G - b.G) <= 2 && Math.Abs(a.B - b.B) <= 2;

    /// <summary>Comments in the file now that weren't there when Chainpen saved it, by page and kind.</summary>
    private static List<RoundTripChange> Added(byte[] source, DocumentState saved)
    {
        Comment[] before = [.. saved.Items.OfType<CommentItem>().Select(item => item.Comment), .. saved.Items.OfType<NoteItem>().Select(note => note.Source).OfType<Comment>()];
        bool WasThere(Comment comment) => before.Any(old => comment.Name.Length > 0
            ? old.Name == comment.Name
            : old.Kind == comment.Kind && Math.Abs(old.Rect.Left - comment.Rect.Left) < 1 && Math.Abs(old.Rect.Bottom - comment.Rect.Bottom) < 1);

        using PdfiumDocument pdf = PdfiumDocument.Open(source);
        var added = new List<RoundTripChange>();
        for (int index = 0; index < pdf.PageCount; index++)
        {
            IReadOnlyList<Comment> comments;
            try
            {
                comments = CommentReader.Read(pdf, index);
            }
            catch (PdfPageException)
            {
                continue;
            }

            added.AddRange(comments.Where(comment => !WasThere(comment))
                .GroupBy(comment => comment.Kind)
                .Select(group => new RoundTripChange(RoundTripChangeKind.Added, index, null, AddedKind: group.Key, Count: group.Count())));
        }

        return added;
    }
}
