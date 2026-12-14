using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Chainpen.App.Controls;
using Chainpen.App.Platform;
using Chainpen.App.ViewModels;
using Chainpen.App.Views;
using Chainpen.Core.Model;
using Chainpen.Pdf.Ocr;
using static Chainpen.App.Tests.UiTest;

namespace Chainpen.App.Tests;

/// <summary>
/// FS-953: scanned pages are read in the background once a document opens (unless Settings says not to), and what's
/// read is kept in the working copy so reopening it doesn't read them again.
/// </summary>
public sealed class ReadTextTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "chainpen-tests", Guid.NewGuid().ToString("N"));
    private readonly CountingRecogniser _recogniser = new([new RecognisedWord(0, "Hello", 0.1, 0.2, 0.2, 0.05, 1), new RecognisedWord(0, "world", 0.35, 0.2, 0.2, 0.05, 1)]);

    public ReadTextTests()
    {
        Directory.CreateDirectory(_folder);
        MainWindow.SavePathOverride = (name, _) => Path.Combine(_folder, name);
        EditorViewModel.Recogniser = () => _recogniser;
        AppSettings.Update(settings => settings with { ReadTextOnScans = true });
    }

    public void Dispose()
    {
        MainWindow.SavePathOverride = null;
        EditorViewModel.Recogniser = () => null;
        AppSettings.Update(settings => settings with { ReadTextOnScans = true });
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task A_scan_is_read_in_the_background_once_it_opens_and_its_words_are_found()
    {
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            await Pump(() => _recogniser.Reads > 0 && !editor.IsReadingText);

            // Nothing to press: Find searches the words read from the page, and reading isn't an unsaved change.
            Assert.False(editor.HasUnsavedChanges);
            editor.OpenFindCommand.Execute(null);
            editor.FindQuery = "hello world";
            await Pump(() => editor.FindHits.Count == 1 && !editor.IsSearching);
            Assert.False(editor.HasFindNote);
            Assert.False(editor.CanReadText);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Text_read_from_a_scan_is_kept_in_the_working_copy_and_not_read_again()
    {
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            await Pump(() => _recogniser.Reads > 0 && !editor.IsReadingText);
            Assert.True(await editor.SaveAsync());
        }
        finally
        {
            window.CloseWithoutAsking();
        }

        string saved = Assert.Single(Directory.GetFiles(_folder, "*.pdf"));
        int readsBefore = _recogniser.Reads;
        MainWindow again = await OpenAsync(saved);
        try
        {
            EditorViewModel editor = Editor(again);
            editor.OpenFindCommand.Execute(null);
            editor.FindQuery = "hello world";
            await Pump(() => editor.FindHits.Count == 1 && !editor.IsSearching);
            Assert.Equal(readsBefore, _recogniser.Reads);
            Assert.False(editor.IsReadingText);
            Assert.False(editor.HasUnsavedChanges);
        }
        finally
        {
            again.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Text_read_from_a_long_scan_is_found_in_the_same_place_after_its_working_copy_reopens()
    {
        // A long document's page sizes are still loading when its working copy opens, and until then a page's size is
        // only a guess, so words read earlier must wait for the real size before they're placed.
        string scan = Path.Combine(_folder, "long-scan.pdf");
        File.WriteAllBytes(scan, BlankPdf(pages: 40, width: 200, height: 300));
        PageRect before;
        MainWindow window = await OpenAsync(scan);
        try
        {
            EditorViewModel editor = Editor(window);
            await Pump(() => _recogniser.Reads >= 40 && !editor.IsReadingText);
            before = await FindLast(editor, "hello world");
            Assert.True(await editor.SaveAsync());
        }
        finally
        {
            window.CloseWithoutAsking();
        }

        MainWindow again = await OpenAsync(Assert.Single(Directory.GetFiles(_folder, "*.pdf")));
        try
        {
            PageRect after = await FindLast(Editor(again), "hello world");
            Assert.Equal(before.X, after.X, 2);
            Assert.Equal(before.Y, after.Y, 2);
            Assert.Equal(before.Width, after.Width, 2);
            Assert.Equal(before.Height, after.Height, 2);
        }
        finally
        {
            again.CloseWithoutAsking();
        }
    }

    private static async Task<PageRect> FindLast(EditorViewModel editor, string query)
    {
        editor.OpenFindCommand.Execute(null);
        editor.FindQuery = query;
        await Pump(() => !editor.IsSearching && editor.FindHits.Count == editor.Pages.Count);
        FindHit last = editor.FindHits[^1];
        Assert.Equal(editor.Pages.Count - 1, last.PageIndex);
        return last.Match.Bounds;
    }

    /// <summary>A PDF of blank pages, which have no text, as a scan's pages have none.</summary>
    private static byte[] BlankPdf(int pages, int width, int height)
    {
        string kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{i + 3} 0 R"));
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{kids}] /Count {pages} >>",
            .. Enumerable.Range(0, pages).Select(_ => $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] >>"),
        ];
        var text = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(text.Length);
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        int xref = text.Length;
        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets)
        {
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        text.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return System.Text.Encoding.Latin1.GetBytes(text.ToString());
    }

    [AvaloniaFact]
    public async Task With_the_setting_off_nothing_is_read_until_Find_is_asked_to()
    {
        AppSettings.Update(settings => settings with { ReadTextOnScans = false });
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            editor.OpenFindCommand.Execute(null);
            editor.FindQuery = "hello world";
            await Pump(() => editor.CanReadText && !editor.IsSearching);
            Assert.Equal(0, _recogniser.Reads);
            Assert.Equal("Page 1 is a scan or picture, so it has no text to search.", editor.FindNote);

            await editor.ReadTextCommand.ExecuteAsync(null);
            await Pump(() => editor.FindHits.Count == 1 && !editor.IsSearching);
            Assert.True(_recogniser.Reads > 0);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Turning_the_setting_on_reads_the_open_document()
    {
        AppSettings.Update(settings => settings with { ReadTextOnScans = false });
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            await Pump(() => true);
            Assert.Equal(0, _recogniser.Reads);

            var settings = new SettingsViewModel(MainWindow.SignatureStore, (_, _, _) => Task.FromResult(false));
            Assert.True(settings.CanReadText);
            settings.ReadTextOnScans = true;
            await Pump(() => _recogniser.Reads > 0 && !editor.IsReadingText);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Find_opened_while_pages_are_read_shows_how_far_it_has_got()
    {
        using var gate = new SemaphoreSlim(0);
        var held = new HeldRecogniser(gate);
        EditorViewModel.Recogniser = () => held;
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            await Pump(() => editor.IsReadingText);
            editor.OpenFindCommand.Execute(null);
            await Pump(() => true);

            Assert.Equal("Reading the text on scanned pages…", editor.FindNote);
            Assert.Equal("0%", Named<TextBlock>(window, "ReadingPercentText").Text);
            Assert.Equal("Reading the text on scanned pages… 0%", editor.ReadingStatus);
            Assert.True(editor.HasFindNote);
            ProgressBar progress = Named<ProgressBar>(window, "ReadingProgress");
            Assert.True(progress.IsEffectivelyVisible);
            Assert.Equal(0, progress.Value);
            Assert.True(Named<Button>(window, "StopReadingButton").IsEffectivelyVisible);
            // The row is as tall as its buttons, and an icon draws from the top of its box, so the info icon's box
            // must be just the icon, level with the note's words, or it sits above them.
            StrokeIcon icon = Named<StrokeIcon>(window, "FindNoteIcon");
            Assert.Equal(icon.Size, icon.Bounds.Height, 1);
            Assert.Equal(MiddleOf(window, Named<Control>(window, "FindNoteText")), MiddleOf(window, icon), 1);
            Save(window, "fs953-reading-progress");

            gate.Release(4);
            await Pump(() => !editor.IsReadingText);
            Assert.Equal(100, editor.ReadingPercent);
            Assert.False(progress.IsEffectivelyVisible);
        }
        finally
        {
            gate.Release(4);
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Matches_appear_while_pages_are_read_without_the_count_giving_way_to_searching()
    {
        // Enough letters that each page is read once, upright; slow enough that reading takes several seconds.
        var slow = new SlowRecogniser([new RecognisedWord(0, "Hello", 0.1, 0.2, 0.2, 0.05, 1), new RecognisedWord(0, "world", 0.35, 0.2, 0.2, 0.05, 1), new RecognisedWord(1, "and plenty more letters on every one of these pages", 0.1, 0.3, 0.8, 0.05, 1)], TimeSpan.FromMilliseconds(700));
        EditorViewModel.Recogniser = () => slow;
        string[] pictures = [.. Enumerable.Range(0, 8).Select(i => WhitePicture($"scan-{i}.png"))];
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
        window.Show();
        try
        {
            await window.OpenPathsAsync(pictures);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            EditorViewModel editor = Editor(window);
            await Pump(() => editor.IsReadingText);
            editor.OpenFindCommand.Execute(null);
            editor.FindQuery = "hello world";

            var statuses = new List<string>();
            int matchesWhileReading = 0;
            var started = DateTime.UtcNow;
            while (editor.IsReadingText && DateTime.UtcNow - started < TimeSpan.FromSeconds(30))
            {
                await Pump(() => true);
                if (editor.IsReadingText)
                {
                    statuses.Add(editor.FindStatus);
                    matchesWhileReading = Math.Max(matchesWhileReading, editor.FindHits.Count);
                }

                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            await Pump(() => editor.FindHits.Count == 8);
            Assert.InRange(matchesWhileReading, 1, 7);

            // Once the first count is shown, it's never replaced by "Searching…" while pages are read.
            int firstCount = statuses.FindIndex(status => status.Contains(" of ", StringComparison.Ordinal));
            Assert.True(firstCount >= 0, string.Join(" | ", statuses));
            Assert.DoesNotContain("Searching…", statuses.Skip(firstCount));

            // While pages are read the count says more may come; once they're all read it doesn't.
            Assert.All(statuses.Skip(firstCount).Where(status => status.Contains(" of ", StringComparison.Ordinal)), status => Assert.EndsWith(" so far", status, StringComparison.Ordinal));
            Assert.Equal("1 of 8", editor.FindStatus);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Settings_shows_the_scanned_pages_choice_by_keyboard_where_text_can_be_read()
    {
        var window = new SettingsWindow { Width = 760, Height = 1400 };
        window.Show();
        try
        {
            await Pump(() => true);
            CheckBox choice = Named<CheckBox>(window, "ReadTextOnScans");
            Assert.True(choice.IsEffectivelyVisible);
            Assert.True(choice.IsChecked);
            Assert.Equal("Read the text on scanned pages, so Find can search them", choice.Content);

            choice.Focus(Avalonia.Input.NavigationMethod.Tab);
            Assert.True(choice.IsFocused);
            window.KeyPress(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, null);
            window.KeyRelease(Avalonia.Input.Key.Space, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Space, null);
            await Pump(() => !AppSettings.Load().ReadTextOnScans);
            choice.BringIntoView();
            await Pump(() => true);
            Save(window, "fs953-settings-scanned-pages");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_no_text_note_and_progress_fit_a_small_window()
    {
        using var gate = new SemaphoreSlim(0);
        var held = new HeldRecogniser(gate);
        EditorViewModel.Recogniser = () => held;
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1024, Height = 720 };
        window.Show();
        try
        {
            await window.OpenPathsAsync([WhitePicture()]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            EditorViewModel editor = Editor(window);
            await Pump(() => editor.IsReadingText);
            editor.OpenFindCommand.Execute(null);
            editor.FindQuery = "anything";
            await Pump(() => true);
            // The percentage stays whole however much of the note is cut off.
            TextBlock percent = Named<TextBlock>(window, "ReadingPercentText");
            Assert.Equal("0%", percent.Text);
            Assert.True(percent.Bounds.Width >= percent.DesiredSize.Width - 0.5);
            Button stop = Named<Button>(window, "StopReadingButton");
            Assert.True(stop.IsEffectivelyVisible);
            Assert.True(stop.Bounds.Width > 0 && stop.TranslatePoint(new Point(stop.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width);
            Save(window, "fs953-reading-small-window");

            gate.Release(4);
            await Pump(() => !editor.IsReadingText && editor.PagesWithNoTextRead.Count == 1);
            Assert.Equal("No text could be read on page 1. It may be blank or handwritten.", editor.FindNote);
            await Pump(() => true);
            Save(window, "fs953-no-text-small-window");
        }
        finally
        {
            gate.Release(4);
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task With_find_closed_the_status_bar_shows_pages_being_read()
    {
        using var gate = new SemaphoreSlim(0);
        var held = new HeldRecogniser(gate);
        EditorViewModel.Recogniser = () => held;
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            await Pump(() => editor.IsReadingText);
            StackPanel status = Named<StackPanel>(window, "ReadingStatusBar");
            Assert.True(status.IsEffectivelyVisible);
            Assert.Contains(status.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Reading the text on scanned pages… 0%");

            // The find bar shows it instead while it's open.
            editor.OpenFindCommand.Execute(null);
            await Pump(() => true);
            Assert.False(status.IsEffectivelyVisible);
            editor.CloseFindCommand.Execute(null);
            await Pump(() => true);
            Assert.True(status.IsEffectivelyVisible);
            Save(window, "fs953-reading-status-bar");

            gate.Release(4);
            await Pump(() => !editor.IsReadingText);
            Assert.False(status.IsEffectivelyVisible);
        }
        finally
        {
            gate.Release(4);
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task In_low_power_mode_pages_wait_until_Find_is_asked_to_read_them()
    {
        EditorViewModel.IsSavingPower = () => true;
        MainWindow window = await OpenAsync(WhitePicture());
        try
        {
            EditorViewModel editor = Editor(window);
            editor.OpenFindCommand.Execute(null);
            editor.FindQuery = "hello world";
            await Pump(() => editor.CanReadText && !editor.IsSearching);
            Assert.Equal(0, _recogniser.Reads);

            await editor.ReadTextCommand.ExecuteAsync(null);
            await Pump(() => editor.FindHits.Count == 1 && !editor.IsSearching);
        }
        finally
        {
            EditorViewModel.IsSavingPower = () => false;
            window.CloseWithoutAsking();
        }
    }

    private static async Task<MainWindow> OpenAsync(string path)
    {
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
        window.Show();
        await window.OpenPathsAsync([path]);
        await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
        return window;
    }

    private string WhitePicture(string name = "scan.png")
    {
        string picture = Path.Combine(_folder, name);
        using var bitmap = new WriteableBitmap(new PixelSize(400, 560), new Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        using (var buffer = bitmap.Lock())
        {
            byte[] white = new byte[buffer.RowBytes * buffer.Size.Height];
            Array.Fill(white, (byte)0xFF);
            System.Runtime.InteropServices.Marshal.Copy(white, 0, buffer.Address, white.Length);
        }

        using FileStream file = File.Create(picture);
        bitmap.Save(file, PngBitmapEncoderOptions.Default);
        return picture;
    }

    /// <summary>Takes a while over each picture, like a real recogniser on a busy page.</summary>
    private sealed class SlowRecogniser(IReadOnlyList<RecognisedWord> words, TimeSpan each) : ITextRecogniser
    {
        public IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
        {
            Thread.Sleep(each);
            return words;
        }
    }

    /// <summary>Waits to be let through for each picture it reads, so a test can look while a page is being read.</summary>
    private sealed class HeldRecogniser(SemaphoreSlim gate) : ITextRecogniser
    {
        public IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
        {
            gate.Wait(TimeSpan.FromSeconds(30));
            return [];
        }
    }

    /// <summary>Reads the same words from any page, upright, and counts how often it's asked.</summary>
    private sealed class CountingRecogniser(IReadOnlyList<RecognisedWord> words) : ITextRecogniser
    {
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public IReadOnlyList<RecognisedWord> Read(ReadOnlySpan<byte> bgra, int width, int height, int stride)
        {
            Interlocked.Increment(ref _reads);
            return words;
        }
    }

    private static T Named<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static double MiddleOf(Visual window, Control control) =>
        control.TranslatePoint(new Point(0, control.Bounds.Height / 2), window)?.Y ?? throw new InvalidOperationException("Not shown.");
}
