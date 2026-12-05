using System.Text;
using Chainpen.Core.Editing;
using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Import;
using Chainpen.Pdf.Pdfium;
using static Chainpen.Pdf.Tests.DocumentWriterTests;

namespace Chainpen.Pdf.Tests;

/// <summary>Notes (N0–N6): saved as Text annotations with their threads, and read back, other apps' included.</summary>
public sealed class NoteTests
{
    private const string Sample = "notes-from-other-apps.pdf";
    private const int Text = 1, Popup = 16;
    private static readonly DateTimeOffset s_when = new(2026, 12, 5, 14, 3, 0, TimeSpan.FromHours(11));

    [Fact]
    public void Other_apps_notes_are_read_with_their_replies_and_review_state()
    {
        (byte[] source, _) = Source(Sample);
        using PdfiumDocument pdf = PdfiumDocument.Open(source);
        IReadOnlyList<Comment> comments = CommentReader.Read(pdf, 0);

        // Replies and states are part of their note, not comments of their own; a reply to a text box is neither.
        Assert.Equal(["other-note-1", "other-note-5", "other-note-6"], comments.Select(comment => comment.Name));
        Comment note = comments[0];
        Assert.Equal(CommentKind.StickyNote, note.Kind);
        Assert.Equal("Can the SMS reminders go to a landline?", note.Contents);
        NoteThread thread = Assert.IsType<NoteThread>(note.Thread);
        Assert.Equal([("Sam Ng", "Yes, they can."), ("Jordan Lee", "Thanks, Sam.")], thread.Replies.Select(reply => (reply.Author, reply.Text)));
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.FromHours(10)), thread.Replies[0].Created);
        Assert.All(thread.Replies, reply => Assert.NotNull(reply.SourceIndex));
        Assert.True(thread.Status!.IsResolved);
        Assert.Equal("Sam Ng", thread.Status.Author);
        Assert.Equal(3, thread.Members.Length);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(10)), thread.Created);
        Assert.Equal(NoteThread.Empty with { Created = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.FromHours(10)) }, comments[1].Thread);
        Assert.Null(comments[2].Thread);

        // Read twice, they're equal: the editor adds them to each undo step.
        Assert.Equal(comments, CommentReader.Read(pdf, 0));
    }

    [Fact]
    public void Other_apps_notes_become_notes_with_their_threads()
    {
        (_, _, DocumentState state) = Adopted();
        NoteItem note = state.Items.OfType<NoteItem>().Single(item => item.Source?.Name == "other-note-1");
        Assert.Equal("Jordan Lee", note.Author);
        Assert.Equal(2, note.Replies.Count);
        Assert.True(note.IsResolved);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(10)), note.Created);
        Assert.Equal(400, note.X, 3);
        Assert.Equal(842 - 710, note.Y, 3);
        Assert.Single(state.Items.OfType<CommentItem>());
        Assert.Equal(["other-note-1", "other-note-5"], NoteNumbers.InOrder(state).Select(item => item.Source!.Name));
    }

    [Fact]
    public void Chainpens_note_is_a_Text_annotation_with_a_popup_replies_and_a_review_state()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, NoteItem note) = WithNote(DocumentState.ForSourcePages(4));

        byte[] working = DocumentWriter.WorkingCopy(source, pages, document).Pdf;

        using PdfiumDocument pdf = PdfiumDocument.Open(working);
        List<PdfAnnotation> annotations = [.. pdf.GetAnnotations(0).Where(annotation => !annotation.HasRecordKey)];
        string name = SavedAnnotation.NameFor(note.Id);
        Assert.Equal([Text, Popup, Text, Text], annotations.Select(annotation => annotation.Subtype));
        PdfAnnotation root = annotations[0];
        Assert.Equal(name, root.Name);
        Assert.Equal("Can the SMS reminders\ngo to a landline?", root.Contents.Replace("\r", "\n", StringComparison.Ordinal));
        Assert.Equal("Jordan Lee", root.Author);
        Assert.Equal(PdfDate.Format(s_when), root.Created);
        Assert.Equal(-1, root.InReplyTo);
        Assert.Equal(NoteItem.PinSize, root.Rect.Right - root.Rect.Left, 2);
        Assert.Equal(name + "-popup", annotations[1].Name);

        PdfAnnotation reply = annotations[2];
        Assert.Equal(0, reply.InReplyTo);
        Assert.Equal("R", reply.ReplyType);
        Assert.Equal("Sam Ng", reply.Author);
        Assert.Equal("Yes, they can.", reply.Contents);
        Assert.Equal(reply.Name, reply.PartKey);

        PdfAnnotation state = annotations[3];
        Assert.Equal(0, state.InReplyTo);
        Assert.Equal("Review", state.StateModel);
        Assert.Equal("Completed", state.State);
        Assert.NotEqual(0, state.Flags & 2);

        // The whole note is in its item key too, for apps that drop /NM (A11).
        Assert.Equal(note.Id, AnnotationKeys.ItemIdFromKey(root.ItemKey));
        Assert.DoesNotContain("{ref:", Encoding.Latin1.GetString(working), StringComparison.Ordinal);
        Assert.DoesNotContain(AnnotationSpec.PendingKey, Encoding.Latin1.GetString(working), StringComparison.Ordinal);

        // Read as another app would, it's one note with its reply and state.
        Dictionary<int, List<int>> threads = CommentReader.Threads(annotations);
        Assert.Equal([2, 3], threads[0]);

        // Reopened, the record brings the note back exactly.
        SessionLookup lookup = SessionStore.Find(working);
        Assert.Equal(SessionStatus.Intact, lookup.Status);
        Assert.Equal(note, lookup.Record!.Document.FindItem(note.Id));
    }

    [Fact]
    public void Another_apps_note_is_moved_reworded_and_answered_in_place()
    {
        (byte[] source, SourcePage[] pages, DocumentState state) = Adopted();
        NoteItem note = state.Items.OfType<NoteItem>().Single(item => item.Source?.Name == "other-note-1");
        NoteReply theirs = note.Replies.Single(reply => reply.Text == "Thanks, Sam.");
        DocumentState changed = state.WithItems(state.Items.Replace(note, note with { X = note.X - 100, Y = note.Y + 50 }));
        changed = NoteEdits.SetWords(changed, note.Id, "Can reminders go to a landline?", s_when);
        changed = NoteEdits.DeleteReply(changed, note.Id, theirs.Id);
        changed = NoteEdits.AddReply(changed, note.Id, "Alex Kim", "I'll ask the clinic.", s_when);
        changed = NoteEdits.SetResolved(changed, note.Id, resolved: false, "Alex Kim", s_when.AddMinutes(1));

        byte[] working = DocumentWriter.WorkingCopy(source, pages, changed).Pdf;

        Assert.DoesNotContain(AnnotationKeys.TargetKeyName, Encoding.Latin1.GetString(working), StringComparison.Ordinal);
        using PdfiumDocument pdf = PdfiumDocument.Open(working);
        Comment read = CommentReader.Read(pdf, 0).Single(comment => comment.Name == "other-note-1");
        Assert.Equal("Can reminders go to a landline?", read.Contents);
        Assert.Equal(new PdfBox(300, 640, 320, 660), read.Rect);
        Assert.Equal([("Sam Ng", "Yes, they can."), ("Alex Kim", "I'll ask the clinic.")], read.Thread!.Replies.Select(reply => (reply.Author, reply.Text)));
        Assert.False(read.Thread.Status!.IsResolved, "reopened here, later than their resolve");
        Assert.Equal("Alex Kim", read.Thread.Status.Author);

        // Chainpen's reply is its own; the restored record still has the note as it was left.
        Assert.Equal(SessionStatus.Intact, SessionStore.Find(working).Status);
        NoteItem restored = Assert.IsType<NoteItem>(SessionStore.Find(working).Record!.Document.FindItem(note.Id));
        Assert.Equal(changed.FindItem(note.Id), restored);
    }

    [Fact]
    public void Deleting_another_apps_note_takes_its_whole_thread_and_leaves_other_replies()
    {
        (byte[] source, SourcePage[] pages, DocumentState state) = Adopted();
        NoteItem note = state.Items.OfType<NoteItem>().Single(item => item.Source?.Name == "other-note-1");
        byte[] working = DocumentWriter.WorkingCopy(source, pages, state.WithItems(state.Items.Remove(note))).Pdf;

        using PdfiumDocument pdf = PdfiumDocument.Open(working);
        string[] names = [.. pdf.GetAnnotations(0).Select(annotation => annotation.Name)];
        Assert.DoesNotContain(names, name => name is "other-note-1" or "other-note-2" or "other-note-3" or "other-note-4");
        Assert.Contains("other-note-5", names);
        Assert.Contains("other-note-7", names);
        Assert.Equal(1, pdf.GetAnnotations(0).Count(annotation => annotation.Subtype == Popup));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_note_changed_in_another_app_comes_back_with_its_new_words_and_replies(bool wholeFile)
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, NoteItem note) = WithNote(DocumentState.ForSourcePages(4));
        byte[] working = DocumentWriter.WorkingCopy(source, pages, document).Pdf;

        // Another app rewords the note, deletes Chainpen's reply, answers it and marks it reopened.
        using PdfiumDocument other = PdfiumDocument.Open(working);
        List<PdfAnnotation> annotations = [.. other.GetAnnotations(0)];
        int root = annotations.FindIndex(annotation => annotation.Name == SavedAnnotation.NameFor(note.Id));
        other.SetAnnotationString(0, root, "Contents", "Can reminders go to a mobile?");
        other.SetAnnotationString(0, root, AnnotationKeys.TargetKeyName, "their-target");
        other.RemoveAnnotations(0, [annotations.FindIndex(annotation => annotation.ReplyType == "R")]);
        var answer = new AnnotationSpec("their-answer", annotations[root].Rect, Contents: "Only mobiles.", Subtype: "Text", Author: "Pat",
            ExtraKeys: "/IRT " + AnnotationSpec.Ref("their-target") + "/RT/R/CreationDate(D:20261206090000+11'00')");
        var reopened = new AnnotationSpec("their-state", annotations[root].Rect, Subtype: "Text", Author: "Pat",
            ExtraKeys: "/IRT " + AnnotationSpec.Ref("their-target") + "/StateModel/Review/State/None/M(D:20261206090500+11'00')");
        other.EditPage(0, page =>
        {
            page.AddAnnotation(answer, _ => { });
            page.AddAnnotation(reopened, _ => { });
        });
        byte[] saved = wholeFile ? other.SaveCopy(removeSecurity: false) : other.SaveIncremental();
        byte[] changed = AnnotationFinisher.Finish(saved, wholeFile ? 0 : working.Length, [answer, reopened], ["their-target"]);

        SessionLookup lookup = SessionStore.Find(changed);
        Assert.Equal(SessionStatus.ChangedElsewhere, lookup.Status);
        RoundTrip now = RoundTrip.From(changed, lookup.Record!);
        NoteItem back = Assert.IsType<NoteItem>(now.Document.FindItem(note.Id));
        Assert.Equal("Can reminders go to a mobile?", back.Text);
        Assert.Equal([("Pat", "Only mobiles.")], back.Replies.Select(reply => (reply.Author, reply.Text)));
        Assert.All(back.Replies, reply => Assert.Null(reply.SourceIndex));
        Assert.False(back.IsResolved);
        Assert.Equal("Pat", back.Status!.Author);
        Assert.Contains(now.Changes, change => change.Kind == RoundTripChangeKind.Changed && change.Item?.Id == note.Id);

        // Their reply and state are part of the note now, so they've left the file it opens as.
        using PdfiumDocument opened = PdfiumDocument.Open(now.Source);
        Assert.Empty(opened.GetAnnotations(0));
    }

    [Fact]
    public void A_final_copy_lists_notes_on_a_last_page_with_numbers_where_the_pins_were()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, NoteItem resolved) = WithNote(DocumentState.ForSourcePages(4));
        var open = new NoteItem(ItemId.New(), document.Pages[2].Id, 100, 300, "Sign here, not above.", "", s_when);
        document = document.WithItems(document.Items.Add(open));

        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document, new NotesInFinalCopy(FormatTime: Time)).Pdf);
        Assert.Equal(5, pdf.PageCount);
        Assert.All(Enumerable.Range(0, 5), page => Assert.Empty(pdf.GetAnnotations(page)));

        // Resolved notes are left out by default, so the open one is note 1.
        string last = Words(pdf, 4);
        Assert.Contains("Notes", last, StringComparison.Ordinal);
        Assert.Contains("Note 1 · page 3", last, StringComparison.Ordinal);
        Assert.Contains("Sign here, not above.", last, StringComparison.Ordinal);
        Assert.Contains("05/12 14:03", last, StringComparison.Ordinal);
        Assert.Contains("Unknown author", last, StringComparison.Ordinal);
        Assert.DoesNotContain("landline", last, StringComparison.Ordinal);
        Assert.Equal("1", Words(pdf, 2).Trim().Split('\n')[^1].Trim());
        Assert.DoesNotContain("1", Words(pdf, 0), StringComparison.Ordinal);

        // Asked for, the resolved note comes first with its reply and who resolved it.
        using PdfiumDocument all = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document, new NotesInFinalCopy(IncludeResolved: true, FormatTime: Time)).Pdf);
        string listed = Words(all, 4);
        Assert.Contains("Note 1 · page 1", listed, StringComparison.Ordinal);
        Assert.Contains("Jordan Lee · 05/12 14:03", listed, StringComparison.Ordinal);
        Assert.Contains("Resolved · Sam Ng · 05/12 16:03", listed, StringComparison.Ordinal);
        Assert.Contains("Reply · Sam Ng · 05/12 15:03", listed, StringComparison.Ordinal);
        Assert.Contains("Yes, they can.", listed, StringComparison.Ordinal);
        Assert.Contains("Note 2 · page 3", listed, StringComparison.Ordinal);
        Assert.True(listed.IndexOf("landline", StringComparison.Ordinal) < listed.IndexOf("Sign here", StringComparison.Ordinal));
        Assert.Contains("1", Words(all, 0), StringComparison.Ordinal);
        Assert.Equal(resolved.Id, NoteNumbers.InOrder(document)[0].Id);
    }

    [Fact]
    public void Left_out_a_final_copy_has_no_trace_of_notes()
    {
        (byte[] source, SourcePage[] pages) = Source(Sample);
        (_, _, DocumentState state) = Adopted();
        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, state, new NotesInFinalCopy(NotesChoice.LeaveOut)).Pdf);
        Assert.Equal(1, pdf.PageCount);
        Assert.Empty(pdf.GetAnnotations(0));
        Assert.DoesNotContain("landline", Words(pdf, 0), StringComparison.Ordinal);
        Assert.Contains("Office copy", Words(pdf, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void Other_apps_notes_are_listed_too_even_on_pages_that_never_loaded()
    {
        (byte[] source, SourcePage[] pages) = Source(Sample);
        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, DocumentState.ForSourcePages(1), new NotesInFinalCopy(IncludeResolved: true, FormatTime: Time)).Pdf);
        Assert.Equal(2, pdf.PageCount);
        string listed = Words(pdf, 1);
        Assert.Contains("Can the SMS reminders go to a landline?", listed, StringComparison.Ordinal);
        Assert.Contains("Reply · Jordan Lee", listed, StringComparison.Ordinal);
        Assert.Contains("Please initial page 2.", listed, StringComparison.Ordinal);

        // The text box's reply is a note's word too far: it's removed with the rest; the text box is drawn in.
        Assert.DoesNotContain("Is this needed?", listed, StringComparison.Ordinal);
        Assert.Contains("Office copy", Words(pdf, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void Long_notes_run_on_to_more_pages_and_long_words_are_broken()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        DocumentState document = DocumentState.ForSourcePages(4);
        string longWords = string.Join(' ', Enumerable.Repeat("The applicant should confirm the reminder number.", 40));
        NoteItem[] notes =
        [
            .. Enumerable.Range(0, 6).Select(i => new NoteItem(ItemId.New(), document.Pages[0].Id, 50, 50 + (i * 30), longWords, "Jordan Lee", s_when)),
            new NoteItem(ItemId.New(), document.Pages[1].Id, 50, 50, new string('x', 400), "Sam Ng", s_when),
        ];
        document = document.WithItems([.. notes]);

        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document).Pdf);
        Assert.True(pdf.PageCount > 5, "the notes need more than one page");
        string all = string.Concat(Enumerable.Range(4, pdf.PageCount - 4).Select(page => Words(pdf, page)));
        Assert.Contains("Note 7 · page 2", all, StringComparison.Ordinal);
        Assert.Equal(400, all.Count(character => character == 'x'));
    }

    private static string Time(DateTimeOffset when) => when.ToOffset(TimeSpan.FromHours(11)).ToString("dd/MM HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static string Words(PdfiumDocument pdf, int page) => pdf.GetText(page).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static (DocumentState Document, NoteItem Note) WithNote(DocumentState state)
    {
        var note = new NoteItem(ItemId.New(), state.Pages[0].Id, 400, 120, "Can the SMS reminders\ngo to a landline?", "Jordan Lee", s_when);
        DocumentState document = state.WithItems([note]);
        document = NoteEdits.AddReply(document, note.Id, "Sam Ng", "Yes, they can.", s_when.AddHours(1));
        document = NoteEdits.SetResolved(document, note.Id, resolved: true, "Sam Ng", s_when.AddHours(2));
        return (document, (NoteItem)document.FindItem(note.Id)!);
    }

    private static (byte[] Source, SourcePage[] Pages, DocumentState State) Adopted()
    {
        (byte[] source, SourcePage[] pages) = Source(Sample);
        using PdfiumDocument pdf = PdfiumDocument.Open(source);
        DocumentState state = DocumentState.ForSourcePages(1)
            .WithCommentsOf(0, CommentReader.Read(pdf, 0), entry => new Core.Geometry.PageTransform(pages[entry.SourceIndex], entry.Rotation));
        return (source, pages, state);
    }
}
