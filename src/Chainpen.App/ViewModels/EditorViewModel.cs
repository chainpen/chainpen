using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using Chainpen.App.Localization;
using Chainpen.App.Rendering;
using Chainpen.Core.Editing;
using Chainpen.Core.Model;
using Chainpen.Pdf.Import;
using Chainpen.Pdf.Pdfium;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Chainpen.App.ViewModels;

/// <summary>One open document: the source PDF, the editable page list, and the viewer state (Phase 2).</summary>
public sealed partial class EditorViewModel : ObservableObject, IDisposable
{
    public const double MinZoom = 0.5;
    public const double MaxZoom = 3;

    /// <summary>Zoom steps for the buttons and Mod +/−, in the range FR-2.2 allows.</summary>
    public static readonly ImmutableArray<double> ZoomSteps = [0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5, 3];

    private readonly IEditorHost _host;
    private readonly UndoHistory _history = new();
    private readonly CancellationTokenSource _loading = new();
    private readonly HashSet<PageId> _keptDamaged = [];
    // The state last written to the working copy, or as opened; null when the file on disk doesn't match any state
    // (edits restored over another app's changes).
    private DocumentState? _savedState;

    public EditorViewModel(SourceDocument source, IEditorHost host)
    {
        Source = source;
        _host = host;
        Renderer = new PageRenderService(source);
        Renderer.PageFailed += OnPageFailed;
        Platform.RecoveryStore.CopiesDeleted += OnRecoveryCopiesDeleted;
        Platform.AppSettings.Changed += OnSettingsChangedForReading;
        Thumbnails = new ThumbnailRequests(Renderer);
        State = DocumentState.ForSourcePages(source.PageCount);
        _savedState = State;
        RebuildPages();
    }

    public SourceDocument Source { get; }

    public PageRenderService Renderer { get; }

    /// <summary>The thumbnails the Pages panel currently shows, rendered after the main view.</summary>
    public ThumbnailRequests Thumbnails { get; }

    public ObservableCollection<PageViewModel> Pages { get; } = [];

    /// <summary>Raised when the view should scroll a page into view (go to page, Page Up/Down).</summary>
    public event Action<int>? ScrollToPageRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentStatus), nameof(HasUnsavedChanges), nameof(ShowsSignatureReminder))]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand), nameof(RedoCommand))]
    public partial DocumentState State { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    public partial double Zoom { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageStatus), nameof(CurrentPageNumber))]
    public partial int CurrentPageIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPagesPanel))]
    public partial bool IsPagesPanelVisible { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentStatus), nameof(LoadingText), nameof(ContextHint))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingText), nameof(LoadingFraction))]
    public partial int LoadedPageCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageStatus), nameof(DamagedStatus), nameof(HasDamagedPages))]
    public partial int DamagedPageCount { get; private set; }

    public string Title => WorkingCopyPath is { } path ? Path.GetFileName(path) : Source.Name;

    public string ZoomText => Zoom.ToString("P0", CultureInfo.InvariantCulture).Replace(" ", string.Empty, StringComparison.Ordinal);

    public int CurrentPageNumber => CurrentPageIndex + 1;

    /// <summary>The interface language changed: every bound text, here and on each page, is read again.</summary>
    public void RefreshText()
    {
        OnPropertyChanged(string.Empty);
        foreach (PageViewModel page in Pages)
        {
            page.RefreshText();
        }

        ItemsChanged?.Invoke();
    }

    public string PageStatus => Text.Format(Strings.Editor_PageOfPages, CurrentPageNumber, Pages.Count);

    public bool HasDamagedPages => DamagedPageCount > 0;

    public string DamagedStatus => Text.Plural(DamagedPageCount, Strings.Editor_PagesCantBeShown_One, Strings.Editor_PagesCantBeShown_Other);

    public string LoadingText => Text.Format(Strings.Editor_LoadingPages, LoadedPageCount, Source.PageCount);

    public double LoadingFraction => Source.PageCount == 0 ? 1 : (double)LoadedPageCount / Source.PageCount;

    public bool HasUnsavedChanges => !State.Equals(_savedState);

    /// <summary>
    /// The line under the file name (INTERACTION-PATTERNS §1, FR-2.6). "Saved" only ever means saved to the file;
    /// "contains your signature" reminds the person to send the final copy (FR-8.4).
    /// </summary>
    public string DocumentStatus
    {
        get
        {
            if (IsLoading)
            {
                return Text.Format(Strings.Editor_OpeningPages, Source.PageCount);
            }

            if (ChangedElsewhere is { Kind: Pdf.Import.RestoreKind.SavedByPreview } && !HasUnsavedChanges)
            {
                return Strings.Editor_WorkingCopySavedByPreview;
            }

            if (ChangedElsewhere is { Now: not null } && !HasUnsavedChanges)
            {
                return Strings.Editor_WorkingCopyChangedElsewhere;
            }

            if (ChangedElsewhere is { Now: null })
            {
                return Strings.Editor_OpenedAsItIsNow;
            }

            // Each state is a whole sentence, with and without the signature reminder, so translations can order them.
            bool signed = State.ContainsSignature;
            if (HasUnsavedChanges)
            {
                return signed ? Strings.Editor_WorkingCopyNotSaved_Signed : Strings.Editor_WorkingCopyNotSaved;
            }

            if (LastSavedAt is { } saved)
            {
                string time = saved.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
                return Text.Format(signed ? Strings.Editor_WorkingCopySaved_Signed : Strings.Editor_WorkingCopySaved, time);
            }

            return signed ? Strings.Editor_WorkingCopyNoChanges_Signed : Strings.Editor_WorkingCopyNoChanges;
        }
    }

    public string ContextHint => IsLoading
        ? Strings.Editor_YouCanStartOnPage1
        : FieldHint ?? ToolHint;

    /// <summary>Loads page sizes in the background so page 1 is usable straight away (FR-1.9).</summary>
    public async Task LoadAsync()
    {
        IsLoading = !Source.IsFullyLoaded;
        LoadedPageCount = Source.LoadedPageCount;
        try
        {
            await Task.Run(
                () => Source.LoadPages(
                    loaded => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        LoadedPageCount = loaded;
                        RebuildPages();
                        AdoptLoadedComments();
                    }),
                    _loading.Token),
                _loading.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        IsLoading = false;
        LoadedPageCount = Source.PageCount;
        RebuildPages();
        NoteCommentsOnOpen();
        OnPropertyChanged(nameof(ContextHint));

        // Pages that were still loading weren't searched.
        RefreshFind();
        ReadTextInBackground();
    }

    /// <summary>Pages the view should show as damaged (FS-209): unreadable and not yet kept as they are.</summary>
    public bool ShowsDamagedCard(PageViewModel page) => page.IsDamaged && !_keptDamaged.Contains(page.Id);

    public PageSize DisplaySizeOf(PageEntry entry) => Source.GetPage(entry.SourceIndex).DisplaySize.Turned(entry.Rotation);

    [RelayCommand]
    private void TogglePagesPanel()
    {
        // Shown or hidden by hand in a narrow window, it stays that way when the window widens again.
        _pagesPanelBeforeNarrow = null;
        IsPagesPanelVisible = !IsPagesPanelVisible;
    }

    private bool _isWindowNarrow;

    // Whether the Pages panel was showing when the window became narrow, to put back when it widens.
    private bool? _pagesPanelBeforeNarrow;

    /// <summary>
    /// A narrow window hides the Pages panel to leave room for the page, and a wide one shows it again if it was showing.
    /// View → Show or hide pages still shows it in a narrow window.
    /// </summary>
    /// <summary>The bar's action chips keep their words except in narrow windows, where they're icons with names.</summary>
    public bool ShowsChipLabels => !_isWindowNarrow;

    public void SetWindowNarrow(bool isNarrow)
    {
        if (isNarrow == _isWindowNarrow)
        {
            return;
        }

        _isWindowNarrow = isNarrow;
        OnPropertyChanged(nameof(ShowsChipLabels));
        OnPropertyChanged(nameof(ToolHint));
        OnPropertyChanged(nameof(ContextHint));
        if (isNarrow)
        {
            _pagesPanelBeforeNarrow = IsPagesPanelVisible;
            IsPagesPanelVisible = false;
        }
        else if (_pagesPanelBeforeNarrow is { } before)
        {
            _pagesPanelBeforeNarrow = null;
            IsPagesPanelVisible = before;
        }
    }

    [RelayCommand]
    private void GoToPage(int number)
    {
        if (Pages.Count == 0)
        {
            return;
        }

        int index = Math.Clamp(number - 1, 0, Pages.Count - 1);
        ScrollToPageRequested?.Invoke(index);
    }

    [RelayCommand]
    private void NextPage() => GoToPage(CurrentPageNumber + 1);

    [RelayCommand]
    private void PreviousPage() => GoToPage(CurrentPageNumber - 1);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        FinishTyping();
        CancelGesture();
        if (_history.Undo(State) is { } previous)
        {
            ApplyState(previous);
        }
        else if (CanGoBackToSave)
        {
            // FS-954 (A8): past the first change, undo brings back the save from before the other app changed it.
            _ = GoBackToSaveAsync();
        }
    }

    private bool CanUndo() => _history.CanUndo || CanGoBackToSave;

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        FinishTyping();
        CancelGesture();
        if (_history.Redo(State) is { } next)
        {
            ApplyState(next);
        }
    }

    private bool CanRedo() => _history.CanRedo;

    /// <summary>D13 "Keep page as it is": the page goes into copies unchanged; the card goes away.</summary>
    [RelayCommand]
    private void KeepDamagedPage(PageViewModel page)
    {
        _keptDamaged.Add(page.Id);
        RebuildPages();
    }

    /// <summary>D13 "Remove page N". Undoable; refused with an explanation for the last page (D9).</summary>
    [RelayCommand]
    private async Task RemovePageAsync(PageViewModel page)
    {
        if (!PageEdits.TryDelete(State, new HashSet<PageId> { page.Id }, out DocumentState result))
        {
            await _host.ShowMessageAsync(
                Strings.Editor_CantDeleteEveryPage,
                Strings.Editor_ADocumentNeedsAtLeastOnePage).ConfigureAwait(true);
            return;
        }

        Change(result);
    }

    /// <summary>Adds pages from files at a position in the page list (FR-6.8), or at the end.</summary>
    public async Task AddFilesAsync(IReadOnlyList<string> paths, int? at = null)
    {
        var files = await Task.WhenAll(paths.Select(path => InputFile.ReadAsync(path, CancellationToken.None))).ConfigureAwait(true);
        PdfiumDocument pages;
        ImmutableArray<OpenProblem> skipped;
        ImmutableArray<string> restricted;
        try
        {
            (pages, skipped, restricted) = await DocumentLoader.OpenForAddingAsync(files, _host.AskPasswordAsync, CancellationToken.None).ConfigureAwait(true);
        }
        catch (DocumentOpenException ex)
        {
            await _host.ShowProblemsAsync(ex.Problems, 0).ConfigureAwait(true);
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!restricted.IsEmpty && !await _host.ConfirmAddRestrictedAsync(restricted).ConfigureAwait(true))
        {
            pages.Dispose();
            return;
        }

        ImmutableArray<int> added;
        using (pages)
        {
            added = await Task.Run(() => Source.AppendFrom(pages)).ConfigureAwait(true);
        }

        Change(PageEdits.InsertSourcePages(State, added, at ?? State.Pages.Length));
        ReadTextInBackground();
        if (!skipped.IsEmpty)
        {
            await _host.ShowProblemsAsync(skipped, files.Length - skipped.Length).ConfigureAwait(true);
        }
    }

    public void Dispose()
    {
        _recoveryGeneration++;
        Platform.RecoveryStore.CopiesDeleted -= OnRecoveryCopiesDeleted;
        Platform.AppSettings.Changed -= OnSettingsChangedForReading;

        // A copy still there (kept for an update) is no longer an open document's.
        Platform.RecoveryStore.Release(RecoveryId);
        _loading.Cancel();
        _search?.Cancel();
        _search?.Dispose();
        _reading?.Cancel();
        Renderer.PageFailed -= OnPageFailed;
        Renderer.Dispose();
        Source.Dispose();
        _loading.Dispose();
    }

    /// <summary>
    /// FS-214: the person chose View only for a file its owner protected against changes. Nothing can be added, moved
    /// or saved until they choose Edit anyway.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsViewOnly { get; set; }

    public bool CanEdit => !IsViewOnly;

    /// <summary>Edit anyway, from the view-only bar: the person decides, having been told about the restriction.</summary>
    [RelayCommand]
    private void EditAnyway() => IsViewOnly = false;

    private void Change(DocumentState next)
    {
        if (IsViewOnly)
        {
            return;
        }

        _history.Record(State, next);
        ApplyState(next);
    }

    private void ApplyState(DocumentState next)
    {
        bool havePagesChanged = !next.Pages.SequenceEqual(State.Pages);
        PageId? currentPage = CurrentPageIndex < State.Pages.Length ? State.Pages[CurrentPageIndex].Id : null;
        State = next;
        Selection = Selections.Prune(Selection, next);
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        if (havePagesChanged)
        {
            // The current page stays current wherever it moved to (FR-6.10); if it went, its neighbour takes over.
            int moved = State.Pages.ToList().FindIndex(entry => entry.Id == currentPage);
            bool hasCurrentMoved = moved >= 0 && moved != CurrentPageIndex;
            if (moved >= 0)
            {
                CurrentPageIndex = moved;
            }

            SelectedPages = [.. SelectedPages.Where(id => State.Pages.Any(entry => entry.Id == id))];
            RebuildPages();
            if (hasCurrentMoved)
            {
                // Keep the page you were on in view rather than whichever page now sits at that scroll position.
                ScrollToPageRequested?.Invoke(moved);
            }
        }
        else
        {
            // Items only: refresh the edit markers without re-laying out the pages.
            foreach (PageViewModel page in Pages)
            {
                page.HasEdits = State.HasItems(page.Id);
            }

            OnPropertyChanged(nameof(DocumentStatus));
        }

        ItemsChanged?.Invoke();
        RefreshFind();
    }

    private void OnPageFailed(int sourceIndex)
    {
        Source.MarkDamaged(sourceIndex);
        RebuildPages();
    }

    /// <summary>Brings the page list in line with the state and the loaded page facts, replacing only what changed.</summary>
    private void RebuildPages()
    {
        var damaged = Source.DamagedPages;
        for (int i = 0; i < State.Pages.Length; i++)
        {
            PageEntry entry = State.Pages[i];
            bool isLoaded = Source.IsPageLoaded(entry.SourceIndex);
            PageSize size = DisplaySizeOf(entry);
            PageViewModel? existing = i < Pages.Count ? Pages[i] : null;
            bool isSame = existing is not null
                && existing.Entry == entry
                && existing.Number == i + 1
                && existing.IsLoaded == isLoaded
                && existing.DisplaySize == size;
            PageViewModel page = isSame ? existing! : new PageViewModel(entry, i + 1, size, isLoaded);
            page.IsDamaged = damaged.Contains(entry.SourceIndex);
            page.HasEdits = State.HasItems(entry.Id);
            page.IsCurrent = i == CurrentPageIndex;
            page.IsSelected = SelectedPages.Contains(entry.Id);
            page.FindMatchCount = FindHits.Count(hit => hit.Page == entry.Id);
            if (existing is null)
            {
                Pages.Add(page);
            }
            else if (!isSame)
            {
                Pages[i] = page;
            }
        }

        while (Pages.Count > State.Pages.Length)
        {
            Pages.RemoveAt(Pages.Count - 1);
        }

        CurrentPageIndex = Math.Clamp(CurrentPageIndex, 0, Math.Max(0, Pages.Count - 1));
        DamagedPageCount = Pages.Count(page => page.IsDamaged);
        OnPropertyChanged(nameof(PageStatus));
        OnPropertyChanged(nameof(DocumentStatus));
        OnPropertyChanged(nameof(OrganiseHint));
        OnPropertyChanged(nameof(PageSelectionLabel));
        PagesChanged?.Invoke();
    }

    /// <summary>Raised after the page list or page sizes change, so the page view re-lays out.</summary>
    public event Action? PagesChanged;

    partial void OnCurrentPageIndexChanged(int value)
    {
        for (int i = 0; i < Pages.Count; i++)
        {
            Pages[i].IsCurrent = i == value;
        }
    }
}
