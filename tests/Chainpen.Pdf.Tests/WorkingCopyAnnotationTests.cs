using System.Collections.Immutable;
using System.Text;
using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using Chainpen.Core.Session;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Pdfium;
using static Chainpen.Pdf.Tests.DocumentWriterTests;

namespace Chainpen.Pdf.Tests;

/// <summary>FS-954: a working copy saves Chainpen's items as standard annotations other apps can change.</summary>
public sealed class WorkingCopyAnnotationTests
{
    private const int Stamp = 13, FreeText = 3, Line = 4, Square = 5, Circle = 6, Highlight = 9, Ink = 15;

    [Fact]
    public void Each_kind_of_item_is_saved_as_its_annotation_and_whiteout_as_page_content()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, Dictionary<string, Item> items) = OneOfEach(DocumentState.ForSourcePages(4));

        byte[] working = DocumentWriter.WorkingCopy(source, pages, document).Pdf;

        using PdfiumDocument pdf = PdfiumDocument.Open(working);
        IReadOnlyList<PdfAnnotation> annotations = pdf.ItemAnnotations(0);
        PdfAnnotation For(string key) => Assert.Single(annotations, annotation => annotation.Name == SavedAnnotation.NameFor(items[key].Id));

        Assert.Equal(FreeText, For("text").Subtype);
        Assert.Equal("Jordan Lee\n12/03/2026", For("text").Contents.Replace("\r", "\n", StringComparison.Ordinal));
        Assert.Equal(Stamp, For("tick").Subtype);
        Assert.Equal(Stamp, For("cross").Subtype);
        Assert.Equal(Square, For("rectangle").Subtype);
        Assert.Equal(Circle, For("ellipse").Subtype);
        Assert.Equal(Line, For("line").Subtype);
        Assert.Equal(Line, For("arrow").Subtype);
        Assert.Equal(Highlight, For("highlight").Subtype);
        Assert.Equal(Ink, For("ink").Subtype);
        Assert.Equal(Stamp, For("picture").Subtype);
        Assert.False(For("picture").IsLocked);
        Assert.Equal(Stamp, For("signature").Subtype);
        Assert.True(For("signature").IsLocked, "a signature can't be moved or changed in other apps");
        Assert.Equal(Stamp, For("initials").Subtype);
        Assert.True(For("initials").IsLocked);
        Assert.DoesNotContain(annotations, annotation => annotation.Name == SavedAnnotation.NameFor(items["whiteout"].Id));
        Assert.Equal(items.Count - 1, annotations.Count);

        // In the order they were added, so they stack as they do in Chainpen.
        Assert.Equal(
            [.. document.Items.Where(item => item is not ShapeItem { Kind: ShapeKind.Whiteout }).Select(item => SavedAnnotation.NameFor(item.Id))],
            annotations.Select(annotation => annotation.Name));
    }

    [Fact]
    public void An_item_a_whiteout_covers_stays_in_the_page_under_it_so_other_apps_hide_it_too()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        DocumentState state = DocumentState.ForSourcePages(4);
        PageId page = state.Pages[0].Id;
        var secret = new TextItem(ItemId.New(), page, 100, 400, "SECRET 4417", 20, InkColor.Black);
        var tick = new MarkItem(ItemId.New(), page, 400, 400, MarkKind.Tick, 20, InkColor.Black);
        var whiteout = new ShapeItem(ItemId.New(), page, 90, 390, ShapeKind.Whiteout, 200, 50, InkColor.Black, 1, false, false);
        var onTop = new TextItem(ItemId.New(), page, 100, 405, "Visible", 12, InkColor.Black);

        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, state.WithItems([secret, tick, whiteout, onTop])).Pdf);
        Assert.Equal([SavedAnnotation.NameFor(tick.Id), SavedAnnotation.NameFor(onTop.Id)], pdf.ItemAnnotations(0).Select(annotation => annotation.Name));
        Bitmap image = Render(pdf, 0, new PageTransform(pages[0], Rotation.None).DisplaySize);
        Assert.Equal(0, image.CountDark(170, 400, 110, 30));
    }

    [Fact]
    public void A_text_box_has_no_background_colour_so_apps_that_redraw_it_keep_its_words_readable()
    {
        // To other apps a text box's /C is its background: Preview, redrawing a retyped one, filled it in the text's
        // colour and drew the words on top in the same colour. Its colour is in /DA.
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, Dictionary<string, Item> items) = OneOfEach(DocumentState.ForSourcePages(4));
        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);
        var annotations = pdf.ItemAnnotations(0).ToList();
        int Index(string key) => annotations.FindIndex(annotation => annotation.Name == SavedAnnotation.NameFor(items[key].Id));

        Assert.False(pdf.AnnotationHasKey(0, Index("text"), "C"));
        Assert.True(pdf.AnnotationHasKey(0, Index("text"), "DA"));
        Assert.True(pdf.AnnotationHasKey(0, Index("tick"), "C"), "other kinds keep their colour in /C");
    }

    [Fact]
    public void Annotations_carry_the_entries_other_apps_need_to_change_them()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, _) = OneOfEach(DocumentState.ForSourcePages(4));

        string update = Update(source, DocumentWriter.WorkingCopy(source, pages, document).Pdf);

        Assert.DoesNotContain(AnnotationSpec.PendingKey, update, StringComparison.Ordinal);
        Assert.Matches(@"/DA\s*\(0\.114 0\.247 0\.62 rg /Helv 18 Tf\)", update);
        Assert.Matches(@"/IT\s*/FreeTextTypeWriter", update);
        Assert.Matches(@"/LE\s*\[\s*/None\s*/OpenArrow\s*\]", update);
        Assert.Matches(@"/LE\s*\[\s*/None\s*/None\s*\]", update);
        Assert.Matches(@"/L\s*\[[0-9. ]+\]", update);
        Assert.Matches(@"/QuadPoints\s*\[[0-9. ]+\]", update);
        Assert.Matches(@"/InkList\s*\[", update);
        Assert.Matches(@"/RD\s*\[[0-9. ]+\]", update);
        Assert.Matches(@"/BS\s*<<\s*/W 3\s*>>", update);
        Assert.Matches(@"/BM\s*/Multiply", update);
    }

    [Fact]
    public void Other_readers_see_the_annotations_as_the_final_copy_draws_the_items()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, _) = OneOfEach(DocumentState.ForSourcePages(4), withWhiteout: false);

        using PdfiumDocument working = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);
        using PdfiumDocument final = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document).Pdf);
        PageSize size = new PageTransform(pages[0], Rotation.None).DisplaySize;
        Bitmap a = Render(working, 0, size), b = Render(final, 0, size);

        int differing = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
        {
            int delta = Math.Abs(a.Pixels[i] - b.Pixels[i]) + Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) + Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]);
            differing += delta > 60 ? 1 : 0;
        }

        Assert.True(differing < a.Pixels.Length / 4 / 500, $"{differing} pixels differ");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void On_a_turned_page_an_annotation_covers_its_item(int quarterTurns)
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        DocumentState state = DocumentState.ForSourcePages(4);
        PageEntry page = state.Pages[0] with { Rotation = Rotation.FromQuarterTurns(quarterTurns) };
        var box = new ShapeItem(ItemId.New(), page.Id, 50, 80, ShapeKind.Rectangle, 120, 40, InkColor.Black, 2, false, false);
        DocumentState document = state.WithPages([page]).WithItems([box]);

        using PdfiumDocument pdf = PdfiumDocument.Open(DocumentWriter.WorkingCopy(source, pages, document).Pdf);
        PdfAnnotation annotation = Assert.Single(pdf.ItemAnnotations(0));
        var transform = new PageTransform(pages[0], page.Rotation);
        (double x, double y) = transform.ToPdf(new PagePoint(110, 100)); // The box's centre.
        Assert.InRange(x, annotation.Rect.Left, annotation.Rect.Right);
        Assert.InRange(y, annotation.Rect.Bottom, annotation.Rect.Top);
        Assert.Equal(quarterTurns % 2 == 1 ? 124 : 44, annotation.Rect.Height, 0.5);
    }

    [Fact]
    public void A_working_copy_with_annotations_still_restores_exactly_and_does_not_grow()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, _) = OneOfEach(DocumentState.ForSourcePages(4));

        byte[] working = DocumentWriter.WorkingCopy(source, pages, document).Pdf;
        SessionLookup lookup = SessionStore.Find(working);
        Assert.Equal(SessionStatus.Intact, lookup.Status);
        Assert.Equal(document.Items, lookup.Record!.Document.Items);

        // The record names each item's annotation and where it was (FS-954), so changes made elsewhere can be matched.
        using (PdfiumDocument asSaved = PdfiumDocument.Open(working))
        {
            IReadOnlyList<PdfAnnotation> annotations = asSaved.ItemAnnotations(0);
            Assert.Equal(annotations.Count, lookup.Record.Annotations.Count);
            foreach (PdfAnnotation annotation in annotations)
            {
                SavedAnnotation saved = Assert.Single(lookup.Record.Annotations.Values, saved => saved.Name == annotation.Name);
                Assert.Equal(saved.Rect.Left, annotation.Rect.Left, 0.01);
                Assert.Equal(saved.Rect.Bottom, annotation.Rect.Bottom, 0.01);
                Assert.Equal(saved.Rect.Right, annotation.Rect.Right, 0.01);
                Assert.Equal(saved.Rect.Top, annotation.Rect.Top, 0.01);
            }
        }

        // The clean original has none of them: Chainpen restores from it, so nothing is drawn twice.
        using (PdfiumDocument clean = PdfiumDocument.Open(working.AsSpan(0, (int)lookup.Record.Base.Length)))
        {
            Assert.Empty(clean.ItemAnnotations(0));
        }

        byte[] again = DocumentWriter.WorkingCopy(working[..(int)lookup.Record.Base.Length], pages, lookup.Record.Document).Pdf;
        Assert.InRange(again.Length, working.Length - 64, working.Length + 64);
    }

    [Fact]
    public void A_final_copy_draws_the_items_into_the_page_with_no_annotations()
    {
        (byte[] source, SourcePage[] pages) = Source("four-pages.pdf");
        (DocumentState document, _) = OneOfEach(DocumentState.ForSourcePages(4));

        using PdfiumDocument final = PdfiumDocument.Open(DocumentWriter.FinalCopy(source, pages, document).Pdf);
        Assert.Empty(final.ItemAnnotations(0));
    }

    /// <summary>
    /// Every corpus file (classic tables, xref streams, forms, other apps' annotations, damaged files) saved with one of
    /// each item: it opens, keeps the annotations it had, gains Chainpen's with their subtypes, and restores exactly.
    /// </summary>
    [Theory]
    [MemberData(nameof(CoreIntegrationTests.AllFiles), MemberType = typeof(CoreIntegrationTests))]
    public void Every_corpus_file_takes_the_annotations_and_restores(string name)
    {
        (byte[] source, SourcePage[] pages) clean;
        try
        {
            clean = Source(name);
        }
        catch (Exception ex) when (ex is PdfOpenException { Error: PdfOpenError.Password } or PdfPageException)
        {
            return; // Needs a password, or a page is too damaged to describe: the app doesn't get this far either.
        }

        (byte[] source, SourcePage[] pages) = clean;
        DocumentState state = DocumentState.ForSourcePages(pages.Length);
        state = state.WithPages([state.Pages[0] with { Rotation = Rotation.FromQuarterTurns(1) }, .. state.Pages.Skip(1)]);
        (DocumentState document, _) = OneOfEach(state);
        int before;
        using (PdfiumDocument original = PdfiumDocument.Open(source))
        {
            before = original.ItemAnnotations(0).Count;
        }

        byte[] working = DocumentWriter.WorkingCopy(source, pages, document).Pdf;

        using (PdfiumDocument pdf = PdfiumDocument.Open(working))
        {
            Assert.Equal(pages.Length, pdf.PageCount);
            IReadOnlyList<PdfAnnotation> annotations = pdf.ItemAnnotations(0);
            PdfAnnotation[] ours = [.. annotations.Where(annotation => annotation.Name.StartsWith(SavedAnnotation.NamePrefix, StringComparison.Ordinal))];
            Assert.Equal(document.Items.Count - 1, ours.Length);
            Assert.Equal([FreeText, Stamp, Stamp, Square, Circle, Line, Line, Highlight, Ink, Stamp, Stamp, Stamp], ours.Select(annotation => annotation.Subtype));
            Assert.Equal(before, annotations.Count - ours.Length);
        }

        SessionLookup lookup = SessionStore.Find(working);
        Assert.Equal(SessionStatus.Intact, lookup.Status);
        Assert.Equal(document.Items, lookup.Record!.Document.Items);
    }

    internal static (DocumentState Document, Dictionary<string, Item> Items) OneOfEach(DocumentState state, bool withWhiteout = true)
    {
        PageId page = state.Pages[0].Id;
        ImmutableArray<PagePoint> stroke = [new(0, 0), new(0.3, 0.8), new(0.6, 0.2), new(1, 1)];
        var items = new Dictionary<string, Item>
        {
            ["text"] = new TextItem(ItemId.New(), page, 60, 60, "Jordan Lee\n12/03/2026", 18, InkColor.Blue, IsBold: true),
            ["tick"] = new MarkItem(ItemId.New(), page, 60, 140, MarkKind.Tick, 20, InkColor.Blue),
            ["cross"] = new MarkItem(ItemId.New(), page, 100, 140, MarkKind.Cross, 20, InkColor.Black),
            ["rectangle"] = new ShapeItem(ItemId.New(), page, 60, 200, ShapeKind.Rectangle, 100, 40, InkColor.Black, 3, false, false),
            ["ellipse"] = new ShapeItem(ItemId.New(), page, 200, 200, ShapeKind.Ellipse, 100, 40, InkColor.Blue, 2, false, false),
            ["line"] = new ShapeItem(ItemId.New(), page, 60, 280, ShapeKind.Line, 100, 30, InkColor.Black, 2, false, true),
            ["arrow"] = new ShapeItem(ItemId.New(), page, 200, 280, ShapeKind.Arrow, 100, 30, InkColor.Blue, 2, false, false),
            ["highlight"] = new ShapeItem(ItemId.New(), page, 60, 340, ShapeKind.Highlight, 200, 16, InkColor.Black, 1, false, false),
            ["ink"] = new InkItem(ItemId.New(), page, 60, 380, 120, 50, [stroke], InkColor.Blue, 2),
            ["picture"] = new PictureItem(ItemId.New(), page, 60, 460, HalfTransparentImage(), 80, 40),
            ["signature"] = new SignatureItem(ItemId.New(), page, 200, 460, SignatureKind.Signature, HalfTransparentImage(), 100, 50),
            ["initials"] = new SignatureItem(ItemId.New(), page, 340, 460, SignatureKind.Initials, HalfTransparentImage(), 40, 20),
        };
        if (withWhiteout)
        {
            items["whiteout"] = new ShapeItem(ItemId.New(), page, 400, 60, ShapeKind.Whiteout, 80, 30, InkColor.Black, 1, false, false);
        }

        return (state.WithItems([.. items.Values]), items);
    }

    /// <summary>The working copy's updates (after the clean original), unpacked so dictionaries can be read.</summary>
    private static string Update(byte[] source, byte[] working)
    {
        string all = TestFiles.ReadableText(working);
        string original = Encoding.Latin1.GetString(source);
        return all[original.Length..];
    }
}
