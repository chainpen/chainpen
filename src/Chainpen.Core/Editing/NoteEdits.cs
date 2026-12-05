using Chainpen.Core.Model;

namespace Chainpen.Core.Editing;

/// <summary>Changes to a note's words, replies and review state (N2, N3, N6), each one step for undo.</summary>
public static class NoteEdits
{
    /// <summary>Changes a note's words; nothing happens if they're the same or too long.</summary>
    public static DocumentState SetWords(DocumentState document, ItemId note, string text, DateTimeOffset now) =>
        Change(document, note, found => found.Text == text || text.Length > NoteItem.MaxLength
            ? found
            : found with { Text = text, Modified = now });

    /// <summary>Adds a reply at the end of a note's thread. Empty or overlong words add nothing.</summary>
    public static DocumentState AddReply(DocumentState document, ItemId note, string author, string text, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(text);
        return string.IsNullOrWhiteSpace(text) || text.Length > NoteItem.MaxLength
            ? document
            : Change(document, note, found => found.Replies.Count >= NoteItem.MaxReplies
                ? found
                : found with { Replies = found.Replies.Add(new NoteReply(Guid.NewGuid(), author, now, text)) });
    }

    /// <summary>Changes one reply's words.</summary>
    public static DocumentState SetReplyWords(DocumentState document, ItemId note, Guid reply, string text) =>
        text.Length > NoteItem.MaxLength
            ? document
            : Change(document, note, found => found with
            {
                Replies = found.Replies.ConvertAll(each => each.Id == reply ? each with { Text = text } : each),
            });

    public static DocumentState DeleteReply(DocumentState document, ItemId note, Guid reply) =>
        Change(document, note, found => found with { Replies = found.Replies.RemoveAll(each => each.Id == reply) });

    /// <summary>Resolves a note, or reopens it (N3). Nothing happens if it's already in that state.</summary>
    public static DocumentState SetResolved(DocumentState document, ItemId note, bool resolved, string author, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(author);
        return Change(document, note, found => found.IsResolved == resolved
            ? found
            : found with { Status = new NoteStatus(resolved, author, now) });
    }

    private static DocumentState Change(DocumentState document, ItemId id, Func<NoteItem, NoteItem> change)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.FindItem(id) is not NoteItem note)
        {
            return document;
        }

        NoteItem changed = change(note);
        return changed.Equals(note) ? document : document.WithItems(document.Items.Replace(note, changed));
    }
}
