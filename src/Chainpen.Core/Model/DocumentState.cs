using System.Collections.Immutable;

namespace Chainpen.Core.Model;

/// <summary>
/// Everything the user can change and undo: the page list, the items, and values typed into the PDF's own form
/// fields. Immutable, so an undo snapshot is just a reference (FR-7.10). The source PDF itself never changes while
/// editing.
/// </summary>
public sealed record DocumentState(ImmutableArray<PageEntry> Pages, ImmutableList<Item> Items)
{
    /// <summary>The longest field name and value kept (FS-950); the working copy's reader refuses longer.</summary>
    public const int MaxFieldNameLength = 1_000;
    public const int MaxFieldValueLength = TextItem.MaxLength;

    private static readonly ImmutableSortedDictionary<string, string> s_noFields = ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Values filled into the PDF's own form fields, by field name (FS-950). Only fields the person changed are here;
    /// the rest keep the value the PDF came with. Check boxes and radio buttons hold their on-value, or "Off".
    /// </summary>
    public ImmutableSortedDictionary<string, string> Fields { get; init; } = s_noFields;

    /// <summary>
    /// Source pages whose comments from other apps are items here (FS-954): each kept one is a
    /// <see cref="CommentItem"/> (a note is a <see cref="NoteItem"/> with a source), and a working copy removes the
    /// ones that aren't. Pages not listed keep their comments as the file has them; they're added as their pages load.
    /// </summary>
    public ImmutableSortedSet<int> CommentPages { get; init; } = [];

    /// <summary>
    /// Text read from scanned pages, by source page (FS-953), kept in the working copy so pages aren't read again.
    /// It isn't something the person changed, so it doesn't count as a change and isn't compared in <see cref="Equals(DocumentState?)"/>.
    /// </summary>
    public ImmutableSortedDictionary<int, ReadTextPage> ReadText { get; init; } = ImmutableSortedDictionary<int, ReadTextPage>.Empty;

    public static DocumentState ForSourcePages(int count) =>
        new([.. Enumerable.Range(0, count).Select(PageEntry.ForSource)], []);

    public int IndexOf(PageId page)
    {
        for (int i = 0; i < Pages.Length; i++)
        {
            if (Pages[i].Id == page)
            {
                return i;
            }
        }

        return -1;
    }

    public PageEntry? FindPage(PageId page)
    {
        int index = IndexOf(page);
        return index < 0 ? null : Pages[index];
    }

    public IEnumerable<Item> ItemsOn(PageId page) => Items.Where(item => item.Page == page);

    public Item? FindItem(ItemId id) => Items.Find(item => item.Id == id);

    /// <summary>Whether a page has edits (shown in the pages overview, FR-6.1).</summary>
    public bool HasItems(PageId page) => Items.Exists(item => item.Page == page);

    public bool ContainsSignature => Items.Exists(item => item is SignatureItem);

    public DocumentState WithItems(ImmutableList<Item> items) => this with { Items = items };

    public DocumentState WithPages(ImmutableArray<PageEntry> pages) => this with { Pages = pages };

    /// <summary>
    /// Adds a source page's comments from other apps as items (FS-954), on every page made from it, below everything
    /// else. Does nothing for a page already added.
    /// </summary>
    public DocumentState WithCommentsOf(int sourceIndex, IReadOnlyList<Comment> comments, Func<PageEntry, Geometry.PageTransform> transform)
    {
        ArgumentNullException.ThrowIfNull(comments);
        ArgumentNullException.ThrowIfNull(transform);
        if (CommentPages.Contains(sourceIndex))
        {
            return this;
        }

        var added = new List<Item>();
        foreach (PageEntry entry in Pages.Where(entry => entry.SourceIndex == sourceIndex))
        {
            Geometry.PageTransform toDisplay = transform(entry);
            // Other apps' notes join the notes (N6); every other comment or mark is shown as that app drew it.
            added.AddRange(comments.Select(comment => comment.Kind == CommentKind.StickyNote
                ? (Item)NoteItem.For(comment, entry.Id, toDisplay)
                : CommentItem.For(comment, entry.Id, toDisplay)));
        }

        // After the comments already items, before Chainpen's own: in file order, and drawn under everything added here.
        int at = Items.FindIndex(item => item is not (CommentItem or NoteItem { Source: not null }));
        return this with { Items = Items.InsertRange(at < 0 ? Items.Count : at, added), CommentPages = CommentPages.Add(sourceIndex) };
    }

    /// <summary>Sets one form field's value (FS-950).</summary>
    public DocumentState WithField(string name, string value) => this with { Fields = Fields.SetItem(name, value) };

    public DocumentState WithFields(ImmutableSortedDictionary<string, string> fields) =>
        this with { Fields = fields.WithComparers(StringComparer.Ordinal) };

    // ImmutableArray/ImmutableList compare by reference; compare contents so "did anything change?" works. Read text
    // is left out: reading a scan isn't an edit.
    public bool Equals(DocumentState? other) =>
        other is not null && Pages.SequenceEqual(other.Pages) && Items.SequenceEqual(other.Items) && Fields.SequenceEqual(other.Fields)
        && CommentPages.SetEquals(other.CommentPages);

    public override int GetHashCode() => HashCode.Combine(Pages.Length, Items.Count);
}
