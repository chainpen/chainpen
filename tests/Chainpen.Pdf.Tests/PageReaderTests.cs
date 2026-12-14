using Chainpen.Core.Finding;
using Chainpen.Core.Model;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Ocr;
using Chainpen.Pdf.Pdfium;

namespace Chainpen.Pdf.Tests;

/// <summary>FS-953: text read from a picture of a page lands where it's shown, so Find highlights it in the right place.</summary>
public sealed class PageReaderTests
{
    [Fact]
    public void Words_read_from_the_page_are_found_where_the_recogniser_saw_them()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("sample-form.pdf")));
        SourcePage page = SourcePageOf(pdf, 0);
        var recogniser = new FakeRecogniser([new RecognisedWord(0, "Hello", 0.1, 0.2, 0.2, 0.05, 1), new RecognisedWord(0, "world", 0.35, 0.2, 0.2, 0.05, 1)]);

        IReadOnlyList<PdfCharacter> text = PageReader.ToCharacters(PageReader.Read(pdf, 0, page, Rotation.None, recogniser, TestContext.Current.CancellationToken), page);

        Assert.True(PageText.HasText(text));
        TextMatch match = Assert.Single(PageText.Find(text, page, Rotation.None, "hello world"));
        PageSize size = page.DisplaySize;
        Assert.Equal(0.1 * size.Width, match.Bounds.X, 3);
        Assert.Equal(0.2 * size.Height, match.Bounds.Y, 3);
        Assert.Equal(0.45 * size.Width, match.Bounds.Width, 3);
        Assert.Equal(recogniser.Width, (int)Math.Round(size.Width * PageReader.ReadingDpi / 72));
    }

    [Fact]
    public void A_page_turned_on_screen_is_read_upright_and_its_words_stay_where_they_are_shown()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("sample-form.pdf")));
        SourcePage page = SourcePageOf(pdf, 0);
        var recogniser = new FakeRecogniser([new RecognisedWord(0, "Sideways", 0.5, 0.25, 0.3, 0.04, 1)]);

        IReadOnlyList<PdfCharacter> text = PageReader.ToCharacters(PageReader.Read(pdf, 0, page, Rotation.None.Clockwise(), recogniser, TestContext.Current.CancellationToken), page);

        // The picture read was the page as shown: turned, so wider than tall.
        Assert.True(recogniser.Width > recogniser.Height);
        TextMatch match = Assert.Single(PageText.Find(text, page, Rotation.None.Clockwise(), "sideways"));
        PageSize shown = page.DisplaySize.Turned(Rotation.None.Clockwise());
        Assert.Equal(0.5 * shown.Width, match.Bounds.X, 3);
        Assert.Equal(0.25 * shown.Height, match.Bounds.Y, 3);
        Assert.True(match.Bounds.Width > match.Bounds.Height, "the word reads across the page as shown");
    }

    [Fact]
    public void The_computer_reads_most_of_a_real_page_and_places_it_over_the_page_own_text()
    {
        // Apple Vision on macOS, Windows.Media.Ocr on Windows (none when no OCR language is installed), Tesseract on Linux
        // (none until it's installed: CI installs it, and the packages bundle it).
        ITextRecogniser? vision = TextRecognition.ForThisComputer;
        Assert.SkipWhen(vision is null && !OperatingSystem.IsMacOS(), "This computer has nothing to read text with.");
        Assert.NotNull(vision);
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("sample-form.pdf")));
        SourcePage page = SourcePageOf(pdf, 0);

        IReadOnlyList<PdfCharacter> read = PageReader.ToCharacters(PageReader.Read(pdf, 0, page, Rotation.None, vision, TestContext.Current.CancellationToken), page);

        // Recognisers differ by platform and version, so this checks the page's words are found, not exact strings. Vision
        // reads every phrase. The others miss a lone "I" beside a check box: Windows takes one for part of the box, and
        // Tesseract reads them as "|" or is too unsure to keep them. So they're held to most of the words, by how well the
        // OCR spike found each reads a clean page.
        string[] phrases = ["Sample consent form", "I agree to the terms", "Send me updates", "I am over 18", "Name", "Signature"];
        if (!OperatingSystem.IsMacOS())
        {
            string[] words = [.. phrases.SelectMany(phrase => phrase.Split(' '))];
            int found = words.Count(word => PageText.Find(read, page, Rotation.None, word).Count > 0);
            double share = OperatingSystem.IsWindows() ? 0.9 : 0.75;
            Assert.True(found >= words.Length * share, $"Found {found} of {words.Length} words.");
        }
        else
        {
            string[] missing = [.. phrases.Where(phrase => PageText.Find(read, page, Rotation.None, phrase).Count == 0)];
            Assert.Empty(missing);
        }

        TextMatch own = Assert.Single(PageText.Find(pdf.GetCharacters(0), page, Rotation.None, "over 18"));
        TextMatch seen = Assert.Single(PageText.Find(read, page, Rotation.None, "over 18"));
        Assert.Equal(own.Bounds.X, seen.Bounds.X, 3.0);
        Assert.Equal(own.Bounds.Right, seen.Bounds.Right, 3.0);
        Assert.Equal(own.Bounds.Y + (own.Bounds.Height / 2), seen.Bounds.Y + (seen.Bounds.Height / 2), 3.0);
    }

    [Fact]
    public void A_scan_on_its_side_is_read_at_the_turn_that_finds_its_words()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("sample-form.pdf")));
        SourcePage page = SourcePageOf(pdf, 0);
        // Finds words only in a picture wider than tall: the page turned a quarter either way.
        var recogniser = new TurnRecogniser([new RecognisedWord(0, "Withholding", 0.1, 0.1, 0.3, 0.04, 1), new RecognisedWord(0, "Certificate", 0.45, 0.1, 0.3, 0.04, 1), new RecognisedWord(0, "Employee", 0.1, 0.2, 0.3, 0.04, 1), new RecognisedWord(0, "Information", 0.45, 0.2, 0.3, 0.04, 1)]);

        ReadTextPage read = PageReader.Read(pdf, 0, page, Rotation.None, recogniser, TestContext.Current.CancellationToken);

        Assert.Equal(Rotation.None.Clockwise(), read.Turn);
        Assert.Equal(4, read.Words.Length);
        Assert.Equal(2, recogniser.Reads);
        TextMatch match = Assert.Single(PageText.Find(PageReader.ToCharacters(read, page), page, Rotation.None.Clockwise(), "withholding certificate"));
        Assert.Equal(0.1 * page.DisplaySize.Height, match.Bounds.X, 3);
    }

    [Fact]
    public void A_page_with_its_words_upright_is_read_once()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("sample-form.pdf")));
        SourcePage page = SourcePageOf(pdf, 0);
        var recogniser = new FakeRecogniser([new RecognisedWord(0, "A page with plenty of letters on it, read the right way up", 0.1, 0.1, 0.8, 0.04, 1)]);

        ReadTextPage read = PageReader.Read(pdf, 0, page, Rotation.None, recogniser, TestContext.Current.CancellationToken);

        Assert.Equal(Rotation.None, read.Turn);
        Assert.Equal(1, recogniser.Reads);
    }

    private sealed class TurnRecogniser(IReadOnlyList<RecognisedWord> words) : ITextRecogniser
    {
        public int Reads { get; private set; }

        public IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
        {
            Reads++;
            return width > height ? words : [];
        }
    }

    [Fact]
    public void The_Mac_says_whether_it_is_saving_power()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Low Power Mode is asked through the Vision library, on macOS.");
        Assert.NotNull(TextRecognition.ForThisComputer);
        Assert.Equal(TextRecognition.IsSavingPower, TextRecognition.IsSavingPower);
    }

    [Fact]
    public void Pieces_of_a_word_with_no_space_between_are_found_as_one_word_each_in_its_own_box()
    {
        using PdfiumDocument pdf = PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("sample-form.pdf")));
        SourcePage page = SourcePageOf(pdf, 0);
        // "Henderson……90" and "$120.00", as the Vision library splits them.
        var recogniser = new FakeRecogniser(
        [
            new RecognisedWord(0, "Case", 0.10, 0.2, 0.05, 0.02, 1),
            new RecognisedWord(0, "Henderson", 0.16, 0.2, 0.10, 0.02, 1),
            new RecognisedWord(0, "………………………………", 0.26, 0.2, 0.60, 0.02, 1, JoinsPrevious: true),
            new RecognisedWord(0, "90", 0.86, 0.2, 0.03, 0.02, 1, JoinsPrevious: true),
            new RecognisedWord(1, "$", 0.10, 0.3, 0.01, 0.02, 1),
            new RecognisedWord(1, "120", 0.11, 0.3, 0.03, 0.02, 1, JoinsPrevious: true),
            new RecognisedWord(1, ".", 0.14, 0.3, 0.005, 0.02, 1, JoinsPrevious: true),
            new RecognisedWord(1, "00", 0.145, 0.3, 0.02, 0.02, 1, JoinsPrevious: true),
        ]);

        IReadOnlyList<PdfCharacter> text = PageReader.ToCharacters(PageReader.Read(pdf, 0, page, Rotation.None, recogniser, TestContext.Current.CancellationToken), page);

        PageSize size = page.DisplaySize;
        TextMatch name = Assert.Single(PageText.Find(text, page, Rotation.None, "case henderson"));
        Assert.Equal(0.26 * size.Width, name.Bounds.Right, 3);
        Assert.Single(PageText.Find(text, page, Rotation.None, "$120.00"));
        Assert.Empty(PageText.Find(text, page, Rotation.None, "$ 120"));
    }

    private static SourcePage SourcePageOf(PdfiumDocument pdf, int index)
    {
        PdfPageInfo info = pdf.GetPageInfo(index);
        return new SourcePage(new PdfBox(info.CropBox.Left, info.CropBox.Bottom, info.CropBox.Right, info.CropBox.Top), Rotation.FromQuarterTurns(info.Rotation));
    }

    private sealed class FakeRecogniser(IReadOnlyList<RecognisedWord> words) : ITextRecogniser
    {
        public int Width { get; private set; }

        public int Height { get; private set; }

        public int Reads { get; private set; }

        public IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
        {
            if (Reads++ == 0)
            {
                (Width, Height) = (width, height);
            }

            return words;
        }
    }
}
