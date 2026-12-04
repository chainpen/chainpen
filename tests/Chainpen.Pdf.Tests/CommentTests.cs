using Chainpen.Core.Model;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Import;
using Chainpen.Pdf.Pdfium;
using static Chainpen.Pdf.Tests.DocumentWriterTests;

namespace Chainpen.Pdf.Tests;

/// <summary>FS-954: comments and marks other apps added, as Chainpen reads them and leaves them out of a final copy.</summary>
public sealed class CommentTests
{
    private const string Sample = "comments-from-other-apps.pdf";

    [Fact]
    public void Other_apps_comments_are_read_with_what_Chainpen_can_do_with_each()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample(Sample)));

        // Page 1 is screen A4's set; the link and the sticky note's pop-up window aren't comments.
        IReadOnlyList<Comment> first = CommentReader.Read(pdf, 0);
        Assert.Equal(
            [
                (CommentKind.TextBox, CommentAccess.CanChange), (CommentKind.Drawing, CommentAccess.CanChange),
                (CommentKind.Rectangle, CommentAccess.CanChange), (CommentKind.Highlight, CommentAccess.CanChange),
                (CommentKind.Stamp, CommentAccess.MoveOrDelete), (CommentKind.StickyNote, CommentAccess.ReadAndDelete),
            ],
            first.Select(comment => (comment.Kind, comment.Access)));
        Comment textBox = first[0];
        Assert.Equal("other-app-1", textBox.Name);
        Assert.Equal("Please tick this box too", textBox.Contents);
        Assert.Equal("Reception", textBox.Author);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.FromHours(10)), textBox.Modified);
        Assert.Equal(new PdfBox(300, 640, 520, 662), textBox.Rect);
        Assert.StartsWith("Please also initial page 2", first[5].Contents, StringComparison.Ordinal);

        // Page 2: locked stamps (Locked and ReadOnly), a text box whose words are locked, and kinds Chainpen only shows.
        Assert.Equal(
            [
                (CommentKind.Stamp, CommentAccess.Locked), (CommentKind.Stamp, CommentAccess.Locked),
                (CommentKind.TextMarkup, CommentAccess.ReadAndDelete), (CommentKind.Ellipse, CommentAccess.CanChange),
                (CommentKind.Line, CommentAccess.CanChange), (CommentKind.TextBox, CommentAccess.MoveOrDelete),
            ],
            CommentReader.Read(pdf, 1).Select(comment => (comment.Kind, comment.Access)));
    }

    [Fact]
    public void Chainpens_own_annotations_are_not_other_apps_comments()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, _) = WorkingCopyAnnotationTests.OneOfEach(DocumentState.ForSourcePages(4));
        using PdfiumDocument working = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);
        Assert.NotEmpty(working.GetAnnotations(0));
        Assert.Empty(CommentReader.Read(working, 0));
    }

    [Fact]
    public void A_final_copy_leaves_other_apps_comments_out_and_the_working_copy_keeps_them()
    {
        (byte[] source, SourcePage[] pages) = Source(Sample);
        DocumentState state = DocumentState.ForSourcePages(2);
        var tick = new MarkItem(ItemId.New(), state.Pages[0].Id, 74, 180, MarkKind.Tick, 12, InkColor.Blue);
        DocumentState document = state.WithItems([tick]);

        using (PdfiumDocument final = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document).Pdf))
        {
            // Only the link is left, and nothing of the comments' looks is drawn into the page.
            Assert.Equal([2], final.GetAnnotations(0).Select(annotation => annotation.Subtype));
            Assert.Empty(final.GetAnnotations(1));
            Assert.DoesNotContain("RECEIVED", final.GetText(0), StringComparison.Ordinal);
            Assert.DoesNotContain("Please tick", final.GetText(0), StringComparison.Ordinal);
        }

        using PdfiumDocument working = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);
        Assert.Equal(6, CommentReader.Read(working, 0).Count);
        Assert.Equal(6, CommentReader.Read(working, 1).Count);
    }

    [Theory]
    [InlineData("D:20261202093000+10'00'", "2026-12-02T09:30:00+10:00")]
    [InlineData("D:20261202093000Z", "2026-12-02T09:30:00+00:00")]
    [InlineData("D:20261202093000-05'30", "2026-12-02T09:30:00-05:30")]
    [InlineData("D:2026", "2026-01-01T00:00:00+00:00")]
    [InlineData("20261231", "2026-12-31T00:00:00+00:00")]
    [InlineData("D:20260231", "2026-02-28T00:00:00+00:00")]
    public void Pdf_dates_are_read_as_written(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), PdfDate.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("yesterday")]
    [InlineData("D:26")]
    public void Unreadable_pdf_dates_are_left_out(string? text) => Assert.Null(PdfDate.Parse(text));
}
