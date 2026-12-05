using System.Collections.Immutable;

namespace Chainpen.Core.Model;

/// <summary>One reply in a note's thread (N3).</summary>
/// <param name="Id">Stable across saves, so a working copy can name the reply's annotation.</param>
/// <param name="Author">The name it was written under; empty when none was given.</param>
/// <param name="Created">When it was written; null when another app didn't say.</param>
/// <param name="Text">Its words, lines separated by '\n'.</param>
public sealed record NoteReply(Guid Id, string Author, DateTimeOffset? Created, string Text)
{
    /// <summary>
    /// Another app's reply (N6): its index in its page's /Annots in the clean original, so a working copy keeps that
    /// annotation rather than writing its own. Null for replies written in Chainpen.
    /// </summary>
    public int? SourceIndex { get; init; }
}

/// <summary>Whether a note is resolved, who last changed that and when (N3: Resolve and Reopen).</summary>
/// <param name="Changed">When; null when another app didn't say.</param>
/// <param name="SourceIndex">Another app's review-state annotation it was read from, or null when set in Chainpen.</param>
public sealed record NoteStatus(bool IsResolved, string Author, DateTimeOffset? Changed, int? SourceIndex = null);

/// <summary>
/// How another app's note was threaded in the clean original (N6): its replies and review state, and every
/// annotation that belongs to it besides itself (replies, states, replies to replies), so deleting it takes them too.
/// </summary>
public sealed record NoteThread(ImmutableList<NoteReply> Replies, NoteStatus? Status, ImmutableArray<int> Members)
{
    /// <summary>The note's own /CreationDate, when it has one.</summary>
    public DateTimeOffset? Created { get; init; }

    public static readonly NoteThread Empty = new([], null, []);

    // ImmutableList and ImmutableArray compare by reference; compare contents so records read twice are equal.
    public bool Equals(NoteThread? other) =>
        other is not null && Created == other.Created && Replies.SequenceEqual(other.Replies) && Status == other.Status && Members.SequenceEqual(other.Members);

    public override int GetHashCode() => HashCode.Combine(Replies.Count, Status, Members.Length);
}

/// <summary>
/// A note (N2–N6): a pin on the page that opens to its words, with replies and a review state. Saved in a working copy
/// as a standard Text annotation with a Popup, so Acrobat, Preview and Edge show it; replies and states are Text
/// annotations pointing at it with /IRT. <see cref="X"/>, <see cref="Y"/> is the pin's top-left. <see cref="Created"/>
/// is null only for another app's note that doesn't say when it was written.
/// </summary>
public sealed record NoteItem(ItemId Id, PageId Page, double X, double Y, string Text, string Author, DateTimeOffset? Created)
    : Item(Id, Page, X, Y)
{
    /// <summary>The pin's side on the page, in points: the size PDF apps give a note's icon.</summary>
    public const double PinSize = 20;

    /// <summary>The longest words a note or a reply holds, as for text items.</summary>
    public const int MaxLength = TextItem.MaxLength;

    /// <summary>The most replies one note keeps; the working copy's reader refuses more.</summary>
    public const int MaxReplies = 1_000;

    public ImmutableList<NoteReply> Replies { get; init; } = [];

    /// <summary>Null until someone resolves it; reopening keeps a status that isn't resolved.</summary>
    public NoteStatus? Status { get; init; }

    /// <summary>When its words were last changed, if they were after it was written.</summary>
    public DateTimeOffset? Modified { get; init; }

    /// <summary>
    /// Another app's note this is (N6), as the clean original has it: a working copy keeps that annotation, moved and
    /// reworded to match, and threads Chainpen's replies onto it. Null for notes written in Chainpen.
    /// </summary>
    public Comment? Source { get; init; }

    public bool IsResolved => Status?.IsResolved == true;

    /// <summary>The note another app wrote (N6), where the file has it, on a page shown through <paramref name="transform"/>.</summary>
    public static NoteItem For(Comment comment, PageId page, Geometry.PageTransform transform)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(transform);
        PageRect box = transform.ToDisplay(comment.Rect);
        NoteThread thread = comment.Thread ?? NoteThread.Empty;
        return new NoteItem(CommentItem.IdFor(comment, page), page, box.X, box.Y, comment.Contents, comment.Author, thread.Created ?? comment.Modified)
        {
            Replies = thread.Replies,
            Status = thread.Status,
            Source = comment,
            IsFixed = comment.IsLocked,
        };
    }

    // ImmutableList compares by reference; compare the replies so undo snapshots and tests behave.
    public bool Equals(NoteItem? other) =>
        other is not null
        && base.Equals(other)
        && Text == other.Text
        && Author == other.Author
        && Created == other.Created
        && Modified == other.Modified
        && Status == other.Status
        && Source == other.Source
        && Replies.SequenceEqual(other.Replies);

    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Text, Replies.Count);
}

/// <summary>Numbers notes as people see them: in page order, then top to bottom, then left to right.</summary>
public static class NoteNumbers
{
    /// <summary>Every note in the document in number order; the first is note 1.</summary>
    public static IReadOnlyList<NoteItem> InOrder(DocumentState document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var pageOrder = new Dictionary<PageId, int>();
        for (int i = 0; i < document.Pages.Length; i++)
        {
            pageOrder[document.Pages[i].Id] = i;
        }

        return [.. document.Items.OfType<NoteItem>()
            .Where(note => pageOrder.ContainsKey(note.Page))
            .OrderBy(note => pageOrder[note.Page])
            .ThenBy(note => Math.Round(note.Y, 1))
            .ThenBy(note => note.X)];
    }
}
