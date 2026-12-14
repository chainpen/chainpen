using System.Collections.Immutable;
using Chainpen.App.Localization;
using Chainpen.App.Platform;
using Chainpen.Core.Model;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Ocr;
using Chainpen.Pdf.Pdfium;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Chainpen.App.ViewModels;

/// <summary>
/// Reading the text on scanned pages (FS-953, 🎨 F2–F3). With Settings → "Read text on scanned pages" on, as it is
/// unless turned off, the computer's own recogniser reads each page that has no text in the background once the
/// document has opened, a page at a time; with it off, Find offers to read them. What it reads joins the page's text,
/// so Find searches and highlights it, and is kept in the working copy so pages aren't read again. Nothing leaves the
/// computer.
/// </summary>
public sealed partial class EditorViewModel
{
    // Text read from each source page, found or not, so a page isn't read twice and can be saved with the document.
    private readonly Dictionary<int, ReadTextPage> _readText = [];
    private CancellationTokenSource? _reading;

    // Pages were added, or reading was turned on, while pages were being read: look again when this run ends.
    private bool _readAgain;

    /// <summary>
    /// How often Find looks again while pages are read. Searching a long document takes longer than reading a page, so
    /// looking after every page would never let a search finish.
    /// </summary>
    public static readonly TimeSpan FindRefreshWhileReading = TimeSpan.FromSeconds(2);

    /// <summary>A quiet search (pages read meanwhile) is running, so another isn't started on top of it.</summary>
    private bool IsRefreshingQuietly { get; set; }

    /// <summary>Where editors get their recogniser. Tests read nothing unless a test gives them its own.</summary>
    internal static Func<ITextRecogniser?> Recogniser { get; set; } = () => TextRecognition.ForThisComputer;

    /// <summary>What reads text on this computer: Apple Vision on macOS, Windows.Media.Ocr on Windows, nothing on Linux yet.</summary>
    public ITextRecogniser? TextRecogniser { get; set; } = Recogniser();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FindNote), nameof(HasFindNote), nameof(CanReadText), nameof(ShowsReadingInStatusBar), nameof(FindStatus))]
    public partial bool IsReadingText { get; private set; }

    /// <summary>How many of the pages being read are done.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingFraction), nameof(ReadingPercent), nameof(ReadingPercentText), nameof(ReadingStatus))]
    public partial int ReadingPagesDone { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadingFraction), nameof(ReadingPercent), nameof(ReadingPercentText), nameof(ReadingStatus))]
    public partial int ReadingPageCount { get; private set; }

    /// <summary>How far reading has got, 0 to 1, for the find bar's progress bar.</summary>
    public double ReadingFraction => ReadingPageCount == 0 ? 0 : (double)ReadingPagesDone / ReadingPageCount;

    /// <summary>How far reading has got, as a whole percentage.</summary>
    public int ReadingPercent => (int)Math.Floor(ReadingFraction * 100);

    /// <summary>"34%", beside the progress bar, where it isn't cut off however narrow the window.</summary>
    public string ReadingPercentText => Text.Format(Strings.Find_Percent, ReadingPercent);

    /// <summary>"Reading the text on scanned pages… 34%": the status bar's words, and the progress bar's name.</summary>
    public string ReadingStatus => Text.Format(Strings.Find_ReadingPercent, ReadingPercent);

    /// <summary>
    /// Reading shows in the status bar while the find bar is closed, so it's clear the document is still being read,
    /// and when it's done. The find bar shows it itself.
    /// </summary>
    public bool ShowsReadingInStatusBar => IsReadingText && !IsFinding;

    /// <summary>Whether "Read text on scanned pages" is offered: there are pages without text and a way to read them.</summary>
    public bool CanReadText => TextRecogniser is not null && PagesWithoutText.Count > 0 && !IsReadingText;

    /// <summary>Whether the computer is saving power (macOS Low Power Mode). Tests set their own.</summary>
    internal static Func<bool> IsSavingPower { get; set; } = () => TextRecognition.IsSavingPower;

    /// <summary>
    /// Whether pages are read without being asked: the setting, and something to read them with. Not while the Mac is
    /// in Low Power Mode, since a long scan keeps the processor busy for a minute or more; Find still offers to read them.
    /// </summary>
    private bool ReadsTextByItself => TextRecogniser is not null && !IsViewOnly && AppSettings.Load().ReadTextOnScans && !IsSavingPower();

    /// <summary>Find's "Read text on scanned pages": reads every page Find couldn't search, then searches again.</summary>
    [RelayCommand]
    private Task ReadText()
    {
        if (!CanReadText)
        {
            return Task.CompletedTask;
        }

        DocumentState state = State;
        List<PageEntry> pages = Unread([.. PagesWithoutText.Where(number => number <= state.Pages.Length).Select(number => state.Pages[number - 1])]);
        return ReadPagesAsync(pages);
    }

    /// <summary>Stops after the page being read; what was read so far is kept.</summary>
    [RelayCommand]
    private void StopReadingText()
    {
        _readAgain = false;
        _reading?.Cancel();
    }

    /// <summary>
    /// Once the document has opened or pages were added: reads the pages with no text in the background, if the
    /// setting is on. Pages are checked off the UI thread, since reading a page's text takes a moment.
    /// </summary>
    private void ReadTextInBackground()
    {
        if (!ReadsTextByItself || _loading.IsCancellationRequested)
        {
            return;
        }

        if (IsReadingText)
        {
            _readAgain = true;
            return;
        }

        _ = ReadUnreadPagesAsync();
    }

    private async Task ReadUnreadPagesAsync()
    {
        DocumentState state = State;
        List<PageEntry> candidates = Unread(state.Pages);
        List<PageEntry> pages = await Task.Run(() => candidates.FindAll(page => !PageText.HasText(TextOf(page.SourceIndex)))).ConfigureAwait(true);
        if (pages.Count > 0 && !IsReadingText && !_loading.IsCancellationRequested)
        {
            await ReadPagesAsync(pages).ConfigureAwait(true);
        }
    }

    /// <summary>Each source page once that's loaded, readable and not read yet, as it's shown first.</summary>
    private List<PageEntry> Unread(IEnumerable<PageEntry> entries)
    {
        var pages = new List<PageEntry>();
        foreach (PageEntry entry in entries)
        {
            if (entry.SourceIndex < Source.PageCount && Source.IsPageLoaded(entry.SourceIndex) && !Source.DamagedPages.Contains(entry.SourceIndex)
                && !WasRead(entry.SourceIndex) && pages.TrueForAll(page => page.SourceIndex != entry.SourceIndex))
            {
                pages.Add(entry);
            }
        }

        return pages;
    }

    private bool WasRead(int sourceIndex)
    {
        lock (_textLock)
        {
            return _readText.ContainsKey(sourceIndex);
        }
    }

    private async Task ReadPagesAsync(List<PageEntry> pages)
    {
        if (pages.Count == 0 || IsReadingText || TextRecogniser is not { } recogniser)
        {
            return;
        }

        using var reading = new CancellationTokenSource();
        _reading = reading;
        _readAgain = false;
        ReadingPagesDone = 0;
        ReadingPageCount = pages.Count;
        IsReadingText = true;
        bool hadMatches = FindHits.Count > 0;
        var sinceRefresh = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (int i = 0; i < pages.Count && !reading.IsCancellationRequested && !_loading.IsCancellationRequested; i++)
            {
                PageEntry page = pages[i];
                ReadTextPage? read = await Task.Run(() => ReadPage(page, recogniser, reading.Token), CancellationToken.None).ConfigureAwait(true);
                ReadingPagesDone = i + 1;
                if (read is null || _loading.IsCancellationRequested)
                {
                    continue;
                }

                Remember(page.SourceIndex, read);

                // Matches show as pages are read, every couple of seconds, without moving away from where you are or
                // interrupting a search for new words.
                if (IsFinding && !IsSearching && !IsRefreshingQuietly && sinceRefresh.Elapsed >= FindRefreshWhileReading)
                {
                    sinceRefresh.Restart();
                    Search(keepPlace: true, delay: TimeSpan.Zero, quietly: true);
                }
            }
        }
        finally
        {
            _reading = null;
            IsReadingText = false;
        }

        if (_loading.IsCancellationRequested)
        {
            // The window closed, and the document with it.
            return;
        }

        if (IsFinding)
        {
            // If nothing had been found before, take you to the first match the read text gave.
            Search(keepPlace: hadMatches, delay: TimeSpan.Zero, quietly: true);
        }

        if (_readAgain && !reading.IsCancellationRequested)
        {
            ReadTextInBackground();
        }
    }

    /// <summary>
    /// Keeps what was read; its words are placed on the page when Find next asks for them (<see cref="TextOf"/>), since
    /// a large document's page sizes are still loading when its working copy opens.
    /// </summary>
    private void Remember(int sourceIndex, ReadTextPage read)
    {
        lock (_textLock)
        {
            _readText[sourceIndex] = read;
            _textBySourcePage.Remove(sourceIndex);
        }
    }

    private ReadTextPage? ReadPage(PageEntry page, ITextRecogniser recogniser, CancellationToken cancel)
    {
        try
        {
            return PageReader.Read(Source.Pdf, page.SourceIndex, Source.GetPage(page.SourceIndex), page.Rotation, recogniser, cancel);
        }
        catch (Exception exception) when (exception is InvalidOperationException or PdfPageException)
        {
            // A page that can't be rendered or read counts as read with nothing found, rather than stopping the rest.
            return new ReadTextPage(page.Rotation, []);
        }
        catch (ObjectDisposedException)
        {
            // The window was closed, closing the document, while the page was being read.
            return null;
        }
    }

    /// <summary>Text read from a working copy when it opened, so its pages aren't read again.</summary>
    private void RememberReadText(ImmutableSortedDictionary<int, ReadTextPage> readText)
    {
        foreach ((int sourceIndex, ReadTextPage read) in readText)
        {
            if (sourceIndex < Source.PageCount)
            {
                Remember(sourceIndex, read);
            }
        }
    }

    /// <summary>The document as it's saved: with the text read from the pages still in it.</summary>
    private DocumentState WithReadText(DocumentState state)
    {
        lock (_textLock)
        {
            if (_readText.Count == 0)
            {
                return state;
            }

            HashSet<int> shown = [.. state.Pages.Select(page => page.SourceIndex)];
            return state with { ReadText = ImmutableSortedDictionary.CreateRange(_readText.Where(read => shown.Contains(read.Key))) };
        }
    }

    /// <summary>Settings → "Read text on scanned pages" turned on reads this document's pages; off stops.</summary>
    private void OnSettingsChangedForReading(AppSettings settings)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (settings.ReadTextOnScans)
            {
                if (!IsLoading)
                {
                    ReadTextInBackground();
                }
            }
            else
            {
                StopReadingText();
            }
        });
    }
}
