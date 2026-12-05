using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Chainpen.Core.Editing;
using Chainpen.Core.Model;
using Chainpen.Core.Session;

namespace Chainpen.Core.Tests.Session;

/// <summary>Notes in the working-copy record (version 3), and the edits that change them.</summary>
public sealed class NoteRecordTests
{
    private static readonly DateTimeOffset s_when = new(2026, 12, 5, 14, 3, 0, TimeSpan.FromHours(11));

    private static (SessionRecord Record, NoteItem Own, NoteItem Theirs) Sample()
    {
        DocumentState document = DocumentState.ForSourcePages(2);
        PageId page = document.Pages[1].Id;
        var own = new NoteItem(ItemId.New(), page, 40, 50, "Check the date\nwith Sam", "Jordan Lee", s_when) { Modified = s_when.AddMinutes(5) };
        var theirReply = new NoteReply(Guid.NewGuid(), "Sam Ng", null, "Yes.") { SourceIndex = 4 };
        var comment = new Comment(1, 3, "note-1", CommentKind.StickyNote, new PdfBox(500, 700, 520, 720), "Reception", null, "Initial page 2")
        {
            Thread = new NoteThread([theirReply], new NoteStatus(true, "Sam Ng", null, 5), [4, 5, 6]) { Created = s_when.AddDays(-1) },
        };
        NoteItem theirs = NoteItem.For(comment, page, new Core.Geometry.PageTransform(new SourcePage(new PdfBox(0, 0, 595, 842), Rotation.None), Rotation.None));
        document = (document with { CommentPages = [1] }).WithItems([own, theirs]);
        document = NoteEdits.AddReply(document, own.Id, "", "Done", s_when.AddHours(1));
        document = NoteEdits.AddReply(document, theirs.Id, "Alex Kim", "Thanks", s_when.AddHours(2));
        document = NoteEdits.SetResolved(document, own.Id, resolved: true, "Alex Kim", s_when.AddHours(3));
        var record = new SessionRecord(ByteStamp.Of("original"u8), ByteStamp.Of("original plus edits"u8), 2, document)
        {
            Annotations = ImmutableDictionary<ItemId, SavedAnnotation>.Empty.Add(own.Id, new SavedAnnotation(SavedAnnotation.NameFor(own.Id), new PdfBox(40, 772, 60, 792))),
        };
        return (record, (NoteItem)document.FindItem(own.Id)!, (NoteItem)document.FindItem(theirs.Id)!);
    }

    [Fact]
    public void Notes_round_trip_with_replies_states_and_other_apps_threads()
    {
        (SessionRecord record, NoteItem own, NoteItem theirs) = Sample();
        SessionRecord back = SessionJson.Read(SessionJson.Write(record));
        Assert.Equal(record.Document, back.Document);
        Assert.Equal(own, back.Document.FindItem(own.Id));
        Assert.Equal(theirs, back.Document.FindItem(theirs.Id));
        Assert.Equal(record.Annotations, back.Annotations);
        Assert.Equal(3, back.Version);

        // The item key on an annotation names the note, as for any item (A11).
        Assert.Equal(own.Id, AnnotationKeys.ItemIdFromKey(AnnotationKeys.ItemKey(own)));
    }

    [Fact]
    public void A_version_2_record_still_opens_but_cant_hold_a_note()
    {
        (SessionRecord record, _, _) = Sample();
        JsonObject json = JsonNode.Parse(SessionJson.Write(record with { Document = record.Document.WithItems([]) }))!.AsObject();
        json["version"] = 2;
        Assert.Empty(SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString())).Document.Items);

        JsonObject withNote = JsonNode.Parse(SessionJson.Write(record))!.AsObject();
        withNote["version"] = 2;
        Assert.Throws<SessionFormatException>(() => SessionJson.Read(Encoding.UTF8.GetBytes(withNote.ToJsonString())));
    }

    public static TheoryData<string, Action<JsonObject>> BadNotes() => new()
    {
        { "no words", note => note.Remove("text") },
        { "words too long", note => note["text"] = new string('w', NoteItem.MaxLength + 1) },
        { "a bad time", note => note["created"] = "yesterday" },
        { "two replies with one id", note => note["replies"]!.AsArray().Add(note["replies"]![0]!.DeepClone()) },
        { "a reply with an extra property", note => note["replies"]![0]!["colour"] = "red" },
        { "a status without its state", note => note["status"]!.AsObject().Remove("resolved") },
        { "an unknown property", note => note["pinned"] = true },
        { "a source that isn't a note", note => note["source"] = JsonNode.Parse("""{"sourcePage":1,"index":3,"name":"","kind":"stamp","rect":[0,0,1,1],"author":"","contents":""}""") },
    };

    [Theory]
    [MemberData(nameof(BadNotes))]
    public void Rejects_damaged_notes(string why, Action<JsonObject> damage)
    {
        ArgumentNullException.ThrowIfNull(damage);
        (SessionRecord record, NoteItem own, _) = Sample();
        JsonObject json = JsonNode.Parse(SessionJson.Write(record))!.AsObject();
        JsonObject note = json["items"]!.AsArray().Select(item => item!.AsObject()).Single(item => (string?)item["id"] == own.Id.ToString());
        damage(note);
        Assert.True(Throws(json), why);
    }

    [Fact]
    public void Another_apps_note_on_a_page_whose_comments_arent_listed_is_refused()
    {
        (SessionRecord record, _, _) = Sample();
        JsonObject json = JsonNode.Parse(SessionJson.Write(record))!.AsObject();
        json.Remove("commentPages");
        Assert.True(Throws(json));
    }

    [Fact]
    public void Edits_change_words_replies_and_state_and_do_nothing_when_nothing_changes()
    {
        (SessionRecord record, NoteItem own, _) = Sample();
        DocumentState document = record.Document;
        Assert.Same(document, NoteEdits.SetWords(document, own.Id, own.Text, s_when));
        Assert.Same(document, NoteEdits.AddReply(document, own.Id, "Pat", "   ", s_when));
        Assert.Same(document, NoteEdits.SetResolved(document, own.Id, resolved: true, "Pat", s_when));

        DocumentState reopened = NoteEdits.SetResolved(document, own.Id, resolved: false, "Pat", s_when.AddDays(1));
        NoteItem note = (NoteItem)reopened.FindItem(own.Id)!;
        Assert.False(note.IsResolved);
        Assert.Equal(new NoteStatus(false, "Pat", s_when.AddDays(1)), note.Status);

        NoteReply reply = note.Replies[0];
        note = (NoteItem)NoteEdits.SetReplyWords(reopened, own.Id, reply.Id, "Done today").FindItem(own.Id)!;
        Assert.Equal("Done today", note.Replies[0].Text);
        Assert.Empty(((NoteItem)NoteEdits.DeleteReply(reopened, own.Id, reply.Id).FindItem(own.Id)!).Replies);

        DocumentState reworded = NoteEdits.SetWords(document, own.Id, "New words", s_when.AddDays(2));
        Assert.Equal(s_when.AddDays(2), ((NoteItem)reworded.FindItem(own.Id)!).Modified);
    }

    [Fact]
    public void Notes_are_numbered_by_page_then_top_to_bottom_then_left_to_right()
    {
        DocumentState document = DocumentState.ForSourcePages(2);
        NoteItem Note(int page, double x, double y) => new(ItemId.New(), document.Pages[page].Id, x, y, "", "", s_when);
        NoteItem[] notes = [Note(1, 10, 10), Note(0, 300, 100), Note(0, 50, 100), Note(0, 400, 20)];
        document = document.WithItems([.. notes]);
        Assert.Equal([notes[3], notes[2], notes[1], notes[0]], NoteNumbers.InOrder(document));

        // A moved page moves its notes' numbers.
        document = document.WithPages([document.Pages[1], document.Pages[0]]);
        Assert.Equal(notes[0], NoteNumbers.InOrder(document)[0]);
    }

    private static bool Throws(JsonObject json)
    {
        try
        {
            SessionJson.Read(Encoding.UTF8.GetBytes(json.ToJsonString()));
            return false;
        }
        catch (SessionFormatException)
        {
            return true;
        }
    }
}
