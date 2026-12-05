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
        for (int index = 0; index < pageCount; index++)
        {
            transforms[index] = new PageTransform(pdf.GetPageInfo(index).ToSourcePage(), Rotation.None);
            foreach (PdfAnnotation annotation in pdf.GetAnnotations(index))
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
                case CommentItem:
                    // Other apps' comments are read again from the file as it is now.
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
            if (moved)
            {
                now = ItemGeometry.MoveBy(now, dx, dy);
            }

            string? newText = null;
            if (now is TextItem text)
            {
                string contents = found.Annotation.Contents.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                if (contents.Length > 0 && contents.Length <= TextItem.MaxLength && contents != text.Text)
                {
                    now = text with { Text = contents };
                    newText = contents;
                }
            }

            if (newText is not null)
            {
                changes.Add(new RoundTripChange(RoundTripChangeKind.Changed, found.Page, item, newText));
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

    /// <summary>Comments in the file now that weren't there when Chainpen saved it, by page and kind.</summary>
    private static List<RoundTripChange> Added(byte[] source, DocumentState saved)
    {
        Comment[] before = [.. saved.Items.OfType<CommentItem>().Select(item => item.Comment)];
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
