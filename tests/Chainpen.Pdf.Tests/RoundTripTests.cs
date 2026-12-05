using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Import;
using Chainpen.Pdf.Pdfium;
using static Chainpen.Pdf.Tests.DocumentWriterTests;

namespace Chainpen.Pdf.Tests;

/// <summary>FS-954 (A8, A9): a working copy changed in another app, opened as it is now.</summary>
public sealed class RoundTripTests
{
    /// <summary>A working copy with text, a tick, a cross and whiteout, changed as another app would change it.</summary>
    private static (byte[] Changed, DocumentState Saved, TextItem Text, MarkItem Tick, MarkItem Cross, ShapeItem Whiteout) ChangedElsewhere(bool wholeFile)
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        DocumentState state = DocumentState.ForSourcePages(4);
        PageId page = state.Pages[0].Id;
        var text = new TextItem(ItemId.New(), page, 100, 100, "17/11/2026", 12, InkColor.Blue);
        var tick = new MarkItem(ItemId.New(), page, 100, 200, MarkKind.Tick, 14, InkColor.Blue);
        var cross = new MarkItem(ItemId.New(), page, 200, 200, MarkKind.Cross, 14, InkColor.Blue);
        var whiteout = new ShapeItem(ItemId.New(), page, 300, 300, ShapeKind.Whiteout, 60, 20, InkColor.Black, 1, false, false);
        DocumentState saved = state.WithItems([text, tick, cross, whiteout]);
        byte[] working = DocumentWriter.WorkingCopy(source, pages, saved).Pdf;

        using PdfiumDocument other = PdfiumDocument.Open(working);
        IReadOnlyList<PdfAnnotation> annotations = other.GetAnnotations(0);
        int Index(Item item) => annotations.ToList().FindIndex(annotation => annotation.Name == SavedAnnotation.NameFor(item.Id));
        other.MoveAnnotation(0, Index(tick), 30, -10);
        other.SetAnnotationString(0, Index(text), "Contents", "18/11/2026");
        other.RemoveAnnotations(0, [Index(cross)]);
        other.EditPage(0, editor => editor.AddAnnotation(new AnnotationSpec("their-note", new PdfBox(500, 700, 520, 720)), inside =>
            inside.AddPath(500, 700, path => path.LineTo(520, 720), stroke: (0, 0, 0, 255))));
        return (wholeFile ? other.SaveCopy(removeSecurity: false) : other.SaveIncremental(), saved, text, tick, cross, whiteout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Chainpens_annotations_become_its_items_again_with_the_other_apps_changes(bool wholeFile)
    {
        (byte[] changed, DocumentState saved, TextItem text, MarkItem tick, MarkItem cross, ShapeItem whiteout) = ChangedElsewhere(wholeFile);
        SessionLookup lookup = SessionStore.Find(changed);
        Assert.Equal(SessionStatus.ChangedElsewhere, lookup.Status);
        Assert.Equal(!wholeFile, lookup.IsOriginalAvailable);

        RoundTrip now = RoundTrip.From(changed, lookup.Record!);
        Assert.Equal(saved.Pages.Select(page => page.Id), now.Document.Pages.Select(page => page.Id));
        Assert.Equal("18/11/2026", Assert.IsType<TextItem>(now.Document.FindItem(text.Id)).Text);
        Item moved = now.Document.FindItem(tick.Id)!;
        Assert.Equal(tick.X + 30, moved.X, 1);
        Assert.Equal(tick.Y + 10, moved.Y, 1);
        Assert.Null(now.Document.FindItem(cross.Id));
        Assert.Equal(whiteout with { IsFixed = true }, now.Document.FindItem(whiteout.Id));
        Assert.True(now.HadWhiteout);

        Assert.Equal(
            [
                (RoundTripChangeKind.Changed, (ItemId?)text.Id), (RoundTripChangeKind.Moved, tick.Id), (RoundTripChangeKind.Deleted, cross.Id),
                (RoundTripChangeKind.Added, null),
            ],
            now.Changes.Select(change => (change.Kind, change.Item?.Id)));
        Assert.Equal(CommentKind.Stamp, now.Changes[^1].AddedKind);

        // The file it opens as has none of Chainpen's annotations, only the other app's.
        using PdfiumDocument source = PdfiumDocument.Open(now.Source);
        Assert.Equal(["their-note"], source.GetAnnotations(0).Select(annotation => annotation.Name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saved_again_each_item_is_one_annotation_and_the_record_is_intact(bool wholeFile)
    {
        (byte[] changed, _, TextItem text, _, _, _) = ChangedElsewhere(wholeFile);
        RoundTrip now = RoundTrip.From(changed, SessionStore.Find(changed).Record!);
        using PdfiumDocument source = PdfiumDocument.Open(now.Source);
        SourcePage[] pages = [.. Enumerable.Range(0, source.PageCount).Select(index => source.GetPageInfo(index).ToSourcePage())];
        DocumentState state = now.Document;
        for (int page = 0; page < pages.Length; page++)
        {
            state = state.WithCommentsOf(page, CommentReader.Read(source, page), entry => new Core.Geometry.PageTransform(pages[entry.SourceIndex], entry.Rotation));
        }

        byte[] again = DocumentWriter.WorkingCopy(now.Source, pages, state).Pdf;
        Assert.Equal(SessionStatus.Intact, SessionStore.Find(again).Status);
        using PdfiumDocument pdf = PdfiumDocument.Open(again);
        Assert.Equal(1, pdf.GetAnnotations(0).Count(annotation => annotation.Name == SavedAnnotation.NameFor(text.Id)));
        Assert.Equal(1, pdf.GetAnnotations(0).Count(annotation => annotation.Name == "their-note"));
    }
}
