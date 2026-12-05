using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Import;
using Chainpen.Pdf.Pdfium;
using SkiaSharp;
using static Chainpen.Pdf.Tests.DocumentWriterTests;

namespace Chainpen.Pdf.Tests;

/// <summary>FS-954 (A11): a working copy Preview saved, found again from the keys Chainpen writes on its annotations.</summary>
public sealed class SavedByPreviewTests
{
    private const string Sample = "saved-by-preview.pdf";

    /// <summary>The input for samples/saved-by-preview.pdf (build/make-preview-sample.swift). Opt-in: it writes a file.</summary>
    [Fact]
    public void Writes_the_input_for_the_Preview_sample()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CHAINPEN_PREVIEW_SAMPLE") == "1", "Set CHAINPEN_PREVIEW_SAMPLE=1 to make the Preview sample's input.");
        (byte[] source, SourcePage[] pages) = Source("sample-form.pdf");
        DocumentState state = DocumentState.ForSourcePages(pages.Length);
        PageId page = state.Pages[0].Id;
        using var bitmap = new SKBitmap(new SKImageInfo(60, 20, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(new SKColor(20, 40, 160));
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Item[] items =
        [
            new TextItem(ItemId.New(), page, 300, 560, "17/11/2026", 12, InkColor.Blue),
            new MarkItem(ItemId.New(), page, 60, 130, MarkKind.Tick, 14, InkColor.Blue),
            new MarkItem(ItemId.New(), page, 60, 170, MarkKind.Cross, 14, InkColor.Blue),
            new ShapeItem(ItemId.New(), page, 300, 120, ShapeKind.Rectangle, 100, 40, InkColor.Black, 2, false, false),
            new SignatureItem(ItemId.New(), page, 300, 640, SignatureKind.Signature, new SignatureImage(Guid.NewGuid(), [.. png.ToArray()], 60, 20), 120, 40),
            new ShapeItem(ItemId.New(), page, 300, 40, ShapeKind.Whiteout, 80, 20, InkColor.Black, 1, false, false),
            new InkItem(ItemId.New(), page, 60, 600, 80, 40, [[new PagePoint(0, 1), new PagePoint(0.5, 0), new PagePoint(1, 1)]], InkColor.Blue, 2),
        ];
        string output = Path.Combine(TestFiles.RepoRoot, "artifacts", "preview-sample-input.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllBytes(output, DocumentWriter.WorkingCopy(source, pages, state.WithItems([.. items])).Pdf);
    }

    [Fact]
    public void Each_annotation_carries_its_item_and_a_hidden_one_carries_the_record()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, Dictionary<string, Item> items) = WorkingCopyAnnotationTests.OneOfEach(DocumentState.ForSourcePages(4));
        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);

        IReadOnlyList<PdfAnnotation> annotations = pdf.GetAnnotations(0);
        foreach (Item item in items.Values.Where(item => item is not ShapeItem { Kind: ShapeKind.Whiteout }))
        {
            PdfAnnotation annotation = Assert.Single(annotations, annotation => annotation.Name == SavedAnnotation.NameFor(item.Id));
            Assert.Equal(item.Id, AnnotationKeys.ItemIdFromKey(annotation.ItemKey));
        }

        PdfAnnotation record = Assert.Single(annotations, annotation => annotation.HasRecordKey);
        Assert.Equal(AnnotationKeys.RecordAnnotationName, record.Name);
        Assert.Equal((1 << 1) | (1 << 5) | (1 << 6) | (1 << 7), record.Flags); // Hidden, NoView, ReadOnly, Locked; not printed.
        Assert.Empty(CommentReader.Read(pdf, 0));
        Assert.Equal(document, AnnotationKeys.RecordFromKey(pdf.FindRecordKey()!).Document);
    }

    [Fact]
    public async Task A_working_copy_Preview_saved_opens_with_its_items_found_again()
    {
        Assert.SkipUnless(File.Exists(TestFiles.Sample(Sample)), "samples/saved-by-preview.pdf is made by build/make-preview-sample.swift");
        byte[] bytes = File.ReadAllBytes(TestFiles.Sample(Sample));
        Assert.Equal(SessionStatus.None, SessionStore.Find(bytes).Status);

        OpenResult opened = await DocumentLoader.OpenAsync([new InputFile(Sample, null, bytes)], (_, _) => Task.FromResult<string?>(null), CancellationToken.None);
        using SourceDocument document = opened.Source;
        WorkingCopyRestore restore = Assert.IsType<WorkingCopyRestore>(opened.Restore);
        Assert.Equal(RestoreKind.SavedByPreview, restore.Kind);
        Assert.False(restore.CanGoBack);
        DocumentState now = restore.Now!.Document;
        DocumentState saved = restore.Document;

        // Every item came back but the cross deleted in Preview; the tick moved and the date was retyped there.
        Assert.Equal(6, now.Items.Count);
        MarkItem savedTick = saved.Items.OfType<MarkItem>().Single(mark => mark.Kind == MarkKind.Tick);
        Assert.Equal(savedTick.X + 20, now.FindItem(savedTick.Id)!.X, 1);
        TextItem date = now.Items.OfType<TextItem>().Single();
        Assert.Equal("18/11/2026", date.Text);

        // Its new size and colour, chosen in Preview's font panel, come from /DA.
        Assert.Equal(24, date.FontSize);
        Assert.True(date.Color.R > 240 && date.Color.G < 20 && date.Color.B < 20, $"red: {date.Color.ToHex()}");

        // Resized in Preview: the rectangle half as wide again and twice as tall, the signature and the drawing half as
        // big again, each keeping its top-left corner.
        ShapeItem savedRectangle = saved.Items.OfType<ShapeItem>().Single(shape => shape.Kind == ShapeKind.Rectangle);
        ShapeItem rectangle = Assert.IsType<ShapeItem>(now.FindItem(savedRectangle.Id));
        Assert.Equal(savedRectangle.Width * 1.5, rectangle.Width, 0.5);
        Assert.Equal(savedRectangle.Height * 2, rectangle.Height, 1);
        Assert.Equal(savedRectangle.StrokeWidth, rectangle.StrokeWidth);
        SignatureItem savedSignature = saved.Items.OfType<SignatureItem>().Single();
        SignatureItem signature = Assert.IsType<SignatureItem>(now.FindItem(savedSignature.Id));
        Assert.Equal(savedSignature.Width * 1.5, signature.Width, 0.5);
        Assert.Equal(savedSignature.Height * 1.5, signature.Height, 0.5);
        Assert.Equal(savedSignature.Y, signature.Y, 0.5);
        InkItem savedInk = saved.Items.OfType<InkItem>().Single();
        InkItem ink = Assert.IsType<InkItem>(now.FindItem(savedInk.Id));
        Assert.Equal(savedInk.Width * 1.5, ink.Width, 1);
        Assert.Equal(savedInk.Height * 1.5, ink.Height, 1);
        Assert.Equal(
            [RoundTripChangeKind.Changed, RoundTripChangeKind.Moved, RoundTripChangeKind.Resized, RoundTripChangeKind.Resized, RoundTripChangeKind.Resized, RoundTripChangeKind.Deleted],
            restore.Now.Changes.Where(change => change.Kind != RoundTripChangeKind.Added).Select(change => change.Kind).Order());
        Assert.DoesNotContain(now.Items, item => item is MarkItem { Kind: MarkKind.Cross });
        Assert.Single(now.Items.OfType<SignatureItem>());
        Assert.Single(now.Items.OfType<ShapeItem>(), shape => shape.Kind == ShapeKind.Rectangle && !shape.IsFixed);
        Assert.True(Assert.Single(now.Items.OfType<ShapeItem>(), shape => shape.Kind == ShapeKind.Whiteout).IsFixed, "whiteout is fixed in place");

        // The file it opens as has none of Chainpen's annotations; Preview's sticky note is an ordinary comment.
        Assert.Equal([CommentKind.StickyNote], document.Comments(0).Select(comment => comment.Kind));
        Assert.DoesNotContain(document.Pdf.GetAnnotations(0), annotation => annotation.HasRecordKey || annotation.ItemKey.Length > 0);

        // Saved again, each item is written once, with a record of its own.
        SourcePage[] pages = [.. Enumerable.Range(0, document.PageCount).Select(document.GetPage)];
        byte[] again = DocumentWriter.WorkingCopy(document.Pdf.SaveCopy(removeSecurity: true), pages, now).Pdf;
        Assert.Equal(SessionStatus.Intact, SessionStore.Find(again).Status);
    }

    [Fact]
    public void A_resized_annotation_stretches_its_item_the_same_way()
    {
        var page = PageId.New();
        var before = new PageRect(100, 100, 100, 50);
        var after = new PageRect(120, 90, 150, 100); // Moved, half as wide again, twice as tall.
        var shape = new ShapeItem(ItemId.New(), page, 110, 110, ShapeKind.Ellipse, 80, 30, InkColor.Blue, 2, false, false);
        ShapeItem fitted = Assert.IsType<ShapeItem>(RoundTrip.Fit(shape, before, after));
        Assert.Equal((135, 110, 120, 60), (fitted.X, fitted.Y, fitted.Width, fitted.Height));

        var mark = new MarkItem(ItemId.New(), page, 110, 110, MarkKind.Tick, 20, InkColor.Blue);
        Assert.Equal(30, Assert.IsType<MarkItem>(RoundTrip.Fit(mark, before, after)).Size); // Square: the smaller stretch.

        var picture = new PictureItem(ItemId.New(), page, 100, 100, new SignatureImage(Guid.NewGuid(), [], 1, 1), 100, 50);
        PictureItem stretched = Assert.IsType<PictureItem>(RoundTrip.Fit(picture, before, after));
        Assert.Equal((120, 90, 150, 100), (stretched.X, stretched.Y, stretched.Width, stretched.Height));

        // A text box's words keep their size; the text moves with the box's top-left.
        var text = new TextItem(ItemId.New(), page, 102, 102, "Hello", 12, InkColor.Blue);
        TextItem moved = Assert.IsType<TextItem>(RoundTrip.Fit(text, before, after));
        Assert.Equal((122, 92, 12), (moved.X, moved.Y, moved.FontSize));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    [InlineData("eyJpZCI6Im5vdC1hLWd1aWQifQ==")]
    public void Item_keys_Chainpen_didnt_write_name_no_item(string key) => Assert.Null(AnnotationKeys.ItemIdFromKey(key));

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AAAA")]
    [InlineData("eNqrVkrLz1eyUkrKL8pJUaoFAC1DBUE=")]
    public void Record_keys_Chainpen_didnt_write_are_refused(string key) => Assert.Throws<SessionFormatException>(() => AnnotationKeys.RecordFromKey(key));
}
