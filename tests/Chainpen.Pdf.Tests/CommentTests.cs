using Chainpen.Core.Model;
using Chainpen.Core.Session;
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
    public void How_other_apps_drew_their_changeable_comments_is_read_from_the_file()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample(Sample)));
        Dictionary<string, Comment> comments = CommentReader.Read(pdf, 0).Concat(CommentReader.Read(pdf, 1)).ToDictionary(comment => comment.Name);

        CommentStyle text = comments["other-app-1"].Style!;
        Assert.Equal(new InkColor(255, 0, 0), text.Color);
        Assert.Equal(11, text.FontSize);

        CommentStyle rectangle = comments["other-app-3"].Style!;
        Assert.Equal(new InkColor(0, 128, 0), rectangle.Color);
        Assert.Equal(1.5, rectangle.StrokeWidth, 3);
        Assert.False(rectangle.IsFilled);

        CommentStyle ink = comments["other-app-2"].Style!;
        Assert.Equal([new PdfPoint(70, 606), new PdfPoint(76, 598), new PdfPoint(88, 616)], Assert.Single(ink.Points));
        Assert.Equal(new InkColor(0, 0, 255), ink.Color);

        CommentStyle highlight = comments["other-app-4"].Style!;
        Assert.Equal(new InkColor(255, 255, 0), highlight.Color);
        Assert.Equal(4, Assert.Single(highlight.Points).Count);

        CommentStyle line = comments["other-app-11"].Style!;
        Assert.Equal([new PdfPoint(70, 490), new PdfPoint(320, 530)], Assert.Single(line.Points));
        Assert.True(line.HasArrow);

        // Kinds Chainpen keeps as they look have no style to read.
        Assert.Null(comments["other-app-5"].Style);
        Assert.Null(comments["other-app-6"].Style);
    }

    [Theory]
    [InlineData("1 0 0 rg /Helv 11 Tf", 255, 0, 0, 11.0)]
    [InlineData("/Helv 9.5 Tf 0 g", 0, 0, 0, 9.5)]
    [InlineData("0.5 g", 128, 128, 128, null)]
    public void A_text_boxs_colour_and_size_are_read_from_its_default_appearance(string appearance, int r, int g, int b, double? size)
    {
        (InkColor? colour, double? read) = PdfiumDocument.ParseDefaultAppearance(appearance)!.Value;
        Assert.Equal(new InkColor((byte)r, (byte)g, (byte)b), colour);
        Assert.Equal(size, read);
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
    public void A_final_copy_draws_other_apps_comments_into_the_page_where_their_items_are()
    {
        (byte[] source, SourcePage[] pages, DocumentState state) = Adopted();
        CommentItem stamp = state.Items.OfType<CommentItem>().Single(item => item.Comment.Name == "other-app-5");
        CommentItem textBox = state.Items.OfType<CommentItem>().Single(item => item.Comment.Name == "other-app-1");
        var tick = new MarkItem(ItemId.New(), state.Pages[0].Id, 74, 180, MarkKind.Tick, 12, InkColor.Blue);
        DocumentState document = state.WithItems(state.Items.Replace(stamp, stamp with { X = stamp.X - 300, Y = stamp.Y + 100 }).Remove(textBox).Add(tick));

        using (PdfiumDocument final = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document).Pdf))
        {
            // Drawn in, so they can't be changed: only the link is still an annotation.
            Assert.Equal([2], final.GetAnnotations(0).Select(annotation => annotation.Subtype));
            Assert.Empty(final.GetAnnotations(1));
            Assert.Contains("RECEIVED", final.GetText(0), StringComparison.Ordinal);
            Assert.Contains("APPROVED", final.GetText(1), StringComparison.Ordinal);
            Assert.DoesNotContain("Please tick", final.GetText(0), StringComparison.Ordinal);

            // Where its item was moved to.
            Bitmap image = Render(final, 0, new Core.Geometry.PageTransform(pages[0], Rotation.None).DisplaySize);
            Assert.True(CountRed(image, 130, 430, 100, 40) > 50, "the stamp in its new place");
            Assert.Equal(0, CountRed(image, 430, 330, 100, 40));
        }

        using PdfiumDocument working = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);
        Assert.Equal(5, CommentReader.Read(working, 0).Count);
        Assert.Equal(6, CommentReader.Read(working, 1).Count);
    }

    [Fact]
    public void A_final_copy_of_a_working_copy_opened_as_others_see_it_draws_Chainpens_annotations_in()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, _) = WorkingCopyAnnotationTests.OneOfEach(DocumentState.ForSourcePages(4), withWhiteout: false);
        byte[] working = PdfCompactor.Compact(PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf).SaveCopy(removeSecurity: true));

        using PdfiumDocument final = PdfiumDocument.Open(DocumentWriter.FinalCopy(working, pages, DocumentState.ForSourcePages(4)).Pdf);
        Assert.Empty(final.GetAnnotations(0));
        Assert.Contains("Jordan Lee", final.GetText(0), StringComparison.Ordinal);
    }

    [Fact]
    public void Drawing_comments_into_a_final_copy_leaves_the_forms_fields_working()
    {
        // form-fields.pdf with a stamp another app added over it.
        byte[] withStamp;
        using (PdfiumDocument form = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("form-fields.pdf"))))
        {
            form.EditPage(0, page => page.AddAnnotation(new AnnotationSpec("other-app-stamp", new PdfBox(300, 700, 400, 740)), inside =>
                inside.AddPath(300, 700, path => path.LineTo(400, 740), stroke: (200, 0, 0, 255), strokeWidth: 3)));
            withStamp = PdfCompactor.Compact(form.SaveCopy(removeSecurity: true));
        }

        using PdfiumDocument before = PdfiumDocument.Open(withStamp);
        SourcePage[] pages = [before.GetPageInfo(0).ToSourcePage()];
        int fields = before.GetFormFields(0).Count;
        using PdfiumDocument final = PdfiumDocument.Open(DocumentWriter.FinalCopy(withStamp, pages, DocumentState.ForSourcePages(1)).Pdf);
        Assert.Equal(fields, final.GetFormFields(0).Count);
        Assert.DoesNotContain(final.GetAnnotations(0), annotation => annotation.Name == "other-app-stamp");
        Assert.True(final.GetObjectCount(0) > PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("form-fields.pdf"))).GetObjectCount(0), "the stamp is drawn into the page");
    }

    /// <summary>The sample's comments made items, as the editor does once its pages load.</summary>
    private static (byte[] Source, SourcePage[] Pages, DocumentState State) Adopted()
    {
        (byte[] source, SourcePage[] pages) = Source(Sample);
        using PdfiumDocument pdf = PdfiumDocument.Open(source);
        DocumentState state = DocumentState.ForSourcePages(2);
        for (int page = 0; page < 2; page++)
        {
            state = state.WithCommentsOf(page, CommentReader.Read(pdf, page), entry => new Core.Geometry.PageTransform(pages[entry.SourceIndex], entry.Rotation));
        }

        return (source, pages, state);
    }

    [Fact]
    public void A_working_copy_moves_and_removes_other_apps_comments_to_match_their_items()
    {
        (byte[] source, SourcePage[] pages, DocumentState state) = Adopted();
        CommentItem[] items = [.. state.Items.OfType<CommentItem>()];
        Assert.Equal(11, items.Length);
        CommentItem stamp = items.Single(item => item.Comment.Name == "other-app-5");
        // The sticky note is a note now (N6).
        NoteItem sticky = state.Items.OfType<NoteItem>().Single(item => item.Source?.Name == "other-app-6");
        CommentItem ink = items.Single(item => item.Comment.Name == "other-app-2");
        CommentItem highlight = items.Single(item => item.Comment.Name == "other-app-4");
        DocumentState changed = state.WithItems(state.Items
            .Remove(sticky)
            .Replace(stamp, stamp with { X = stamp.X - 300, Y = stamp.Y + 100 })
            .Replace(ink, ink with { X = ink.X + 200 })
            .Replace(highlight, highlight with { Y = highlight.Y + 200 }));

        byte[] working = DocumentWriter.WorkingCopy(source, pages, changed).Pdf;

        using PdfiumDocument pdf = PdfiumDocument.Open(working);
        IReadOnlyList<Comment> comments = CommentReader.Read(pdf, 0);
        Assert.DoesNotContain(comments, comment => comment.Name == "other-app-6");
        Assert.Equal(new PdfBox(120, 370, 240, 420), comments.Single(comment => comment.Name == "other-app-5").Rect);
        Assert.Equal(new PdfBox(266, 594, 292, 620), comments.Single(comment => comment.Name == "other-app-2").Rect);
        Assert.Equal(new PdfBox(90, 458, 330, 474), comments.Single(comment => comment.Name == "other-app-4").Rect);

        // The sticky note's pop-up went with it; the link stays.
        Assert.Equal([3, 15, 5, 9, 13, 2], pdf.ItemAnnotations(0).Select(annotation => annotation.Subtype));
        Assert.Equal(6, CommentReader.Read(pdf, 1).Count);

        // The moved stamp draws where it went, not where it was.
        PageSize size = new Core.Geometry.PageTransform(pages[0], Rotation.None).DisplaySize;
        Bitmap image = Render(pdf, 0, size);
        Assert.True(image.CountDark(130, 430, 100, 40) + CountRed(image, 130, 430, 100, 40) > 50, "the stamp in its new place");
        Assert.Equal(0, CountRed(image, 430, 330, 100, 40));

        // Moved again from the restored record, it isn't moved twice.
        Assert.Equal(SessionStatus.Intact, SessionStore.Find(working).Status);
    }

    [Fact]
    public void Comments_on_pages_that_never_became_items_are_left_alone()
    {
        (byte[] source, SourcePage[] pages) = Source(Sample);
        DocumentState state = DocumentState.ForSourcePages(2);
        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, state).Pdf);
        Assert.Equal(6, CommentReader.Read(pdf, 0).Count);
        Assert.Equal(6, CommentReader.Read(pdf, 1).Count);
    }

    [Fact]
    public void Unmoved_comments_are_saved_exactly_as_they_were()
    {
        (byte[] source, SourcePage[] pages, DocumentState state) = Adopted();
        using PdfiumDocument before = PdfiumDocument.Open(source);
        using PdfiumDocument after = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, state).Pdf);
        for (int page = 0; page < 2; page++)
        {
            Assert.Equal(before.GetAnnotations(page), after.ItemAnnotations(page));
        }
    }

    [Fact]
    public async Task The_editor_draws_pages_without_their_comments_and_each_comment_by_itself()
    {
        OpenResult opened = await DocumentLoader.OpenAsync(
            [await InputFile.ReadAsync(TestFiles.Sample(Sample), CancellationToken.None)], (_, _) => Task.FromResult<string?>(null), CancellationToken.None);
        using SourceDocument document = opened.Source;
        document.LoadPages(null, CancellationToken.None);
        SourcePage page = document.GetPage(0);
        int width = (int)page.CropBox.Width * 2, height = (int)page.CropBox.Height * 2;
        var pixels = new byte[width * height * 4];

        document.RenderPage(0, pixels, width, height, width * 4, 0);
        var withComments = new Bitmap(pixels, width, height);
        Assert.True(CountRed(withComments, 430, 330, 100, 40) > 50, "the stamp is on the page as the file has it");

        document.HideComments(0);
        document.RenderPage(0, pixels, width, height, width * 4, 0);
        var without = new Bitmap(pixels, width, height);
        Assert.Equal(0, CountRed(without, 430, 330, 100, 40));
        Assert.True(without.CountDark(72, 100, 200, 30) > 50, "the page's own text is still drawn");

        Comment stamp = document.Comments(0).Single(comment => comment.Name == "other-app-5");
        CommentLook look = document.RenderCommentLook(stamp, Rotation.None, 2)!;
        Assert.Equal((240, 100), (look.Width, look.Height));
        int opaque = 0, red = 0;
        for (int i = 0; i < look.Bgra.Length; i += 4)
        {
            opaque += look.Bgra[i + 3] > 128 ? 1 : 0;
            red += look.Bgra[i + 3] > 128 && look.Bgra[i + 2] > 120 && look.Bgra[i + 1] < 60 ? 1 : 0;
        }

        Assert.True(red > 200, "the stamp's red border and words");
        Assert.True(opaque < look.Width * look.Height / 2, "the paper behind it isn't drawn");

        // Turned with the page, its box turns too.
        CommentLook turned = document.RenderCommentLook(stamp, Rotation.FromQuarterTurns(1), 2)!;
        Assert.Equal((100, 240), (turned.Width, turned.Height));
    }

    private static int CountRed(Bitmap image, double x, double y, double w, double h)
    {
        int count = 0;
        for (double px = x; px < x + w; px += 0.5)
        {
            for (double py = y; py < y + h; py += 0.5)
            {
                (byte r, byte g, byte b) = image.At(px, py);
                count += r > 120 && g < 60 && b < 60 ? 1 : 0;
            }
        }

        return count;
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
