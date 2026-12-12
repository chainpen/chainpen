using System.Collections.Immutable;
using System.Globalization;
using Chainpen.App.Localization;
using Chainpen.App.Platform;
using Chainpen.Core.Model;
using Chainpen.Pdf.Export;
using Chainpen.Pdf.Import;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Chainpen.App.ViewModels;

/// <summary>
/// What the export dialog offers (FS-608, 🎨 6): a suggested name and folder, the final copy's size, and possible gaps
/// to look at first (FS-609).
/// </summary>
public sealed record ExportRequest(string SuggestedName, string Folder, long Size, bool ContainsSignature, bool CanSaveWorkingCopy)
{
    public Chainpen.Core.Gaps.GapReport Gaps { get; init; } = Chainpen.Core.Gaps.GapReport.None;

    /// <summary>Pages in the document, so the dialog can say when only some were checked.</summary>
    public int PageCount { get; init; }

    /// <summary>The document has fields to fill (FS-950), so the dialog offers to lock them.</summary>
    public bool HasFormFields { get; init; }

    /// <summary>Other apps' comments and marks on the document's pages, which the final copy draws in (FS-954, A10).</summary>
    public IReadOnlyList<Chainpen.Core.Model.Comment> CommentsDrawnIn { get; init; } = [];

    /// <summary>Notes in the document (N8): all of them, those other apps wrote, and those resolved.</summary>
    public int NoteCount { get; init; }

    public int NotesFromOtherApps { get; init; }

    public int ResolvedNoteCount { get; init; }

    /// <summary>
    /// The document's own files: the one it was opened from and its working copy. The final copy can't take either
    /// name, or exporting would replace the copy that can still be edited with one that can't.
    /// </summary>
    public IReadOnlyList<string> OwnFiles { get; init; } = [];

    /// <summary>Whether a path is one of <see cref="OwnFiles"/>, by the rules of this computer's file names.</summary>
    public bool IsOwnFile(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        StringComparison comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string full = Path.GetFullPath(path);
        return OwnFiles.Any(own => string.Equals(Path.GetFullPath(own), full, comparison));
    }
}

/// <summary>What the person chose in the export dialog.</summary>
public abstract record ExportDecision;

/// <summary>Where the person chose to put the final copy, and whether to save the working copy too.</summary>
/// <param name="LockFormFields">Make the form's fields read-only in the final copy, so the answers can't be changed.</param>
public sealed record ExportChoice(string Path, bool AlsoSaveWorkingCopy, bool LockFormFields = false) : ExportDecision
{
    /// <summary>What to do with notes (N8); null when there are none.</summary>
    public Pdf.Export.NotesInFinalCopy? Notes { get; init; }
}

/// <summary>Show me: look at this possible gap before exporting.</summary>
public sealed record CheckGapChoice(int GapIndex) : ExportDecision;


/// <summary>The green notice after exporting (🎨 8).</summary>
public sealed record ExportedNotice(string FileName, string Folder, string Path, long Size)
{
    /// <summary>Names the folder, not its whole path, so the notice stays on one line; the path is in its tooltip.</summary>
    public string Text => Localization.Text.Format(Strings.Editor_ExportedNotice, FileName, SaveSizes.Describe(Size), FolderName);

    public string FolderName => System.IO.Path.GetFileName(Folder.TrimEnd(System.IO.Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : Folder;

    public string Where => System.IO.Path.Combine(SaveSizes.ShortFolder(Folder), FileName);
}

/// <summary>Sizes in words people use: "640 KB", "1.1 MB".</summary>
public static class SaveSizes
{
    /// <summary>"~/Documents/Clinic" rather than the full home path.</summary>
    public static string ShortFolder(string folder)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !OperatingSystem.IsWindows() && home.Length > 0 && folder.StartsWith(home, StringComparison.Ordinal) ? "~" + folder[home.Length..] : folder;
    }

    public static string Describe(long bytes) => bytes < 1024 * 1024
        ? Text.Format(Strings.Editor_SizeKilobytes, Math.Max(1, (int)Math.Round(bytes / 1024.0)))
        : Text.Format(Strings.Editor_SizeMegabytes, (bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.CurrentCulture));
}

/// <summary>
/// Phase 6: Save keeps the working copy, Export final copy makes the file to send (FR-8, FR-9, INTERACTION-PATTERNS
/// §1). The file on disk is only ever written where the person chose (NFR-8).
/// </summary>
public sealed partial class EditorViewModel
{
    private const string FinalSuffix = "-final";

    /// <summary>Where the working copy is saved, once it has been; Save writes there without asking.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(DocumentStatus))]
    public partial string? WorkingCopyPath { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DocumentStatus))]
    public partial DateTimeOffset? LastSavedAt { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportedNotice))]
    public partial ExportedNotice? Exported { get; private set; }

    public bool HasExportedNotice => Exported is not null;

    /// <summary>"Your edits from 17/11/2026, 21:43 were restored…" (🎨 5).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRestoredNotice))]
    public partial string? RestoredNotice { get; private set; }

    public bool HasRestoredNotice => RestoredNotice is not null;

    /// <summary>"Open final copy instead" is offered after restoring a working copy, not after recovering work.</summary>
    [ObservableProperty]
    public partial bool CanOpenAsFinalCopy { get; private set; }

    /// <summary>The working copy was changed in another app (D8): what restoring would bring back, until dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChangedElsewhere), nameof(ChangedElsewhereDetail), nameof(DocumentStatus), nameof(ShowsChangedElsewhereBar))]
    public partial WorkingCopyRestore? ChangedElsewhere { get; private set; }

    public bool IsChangedElsewhere => ChangedElsewhere is not null;

    /// <summary>
    /// The older "restore or keep" bar, for a record that couldn't be matched to the file as it is now. FS-954 opens
    /// such files as they are now instead (A8, A9), so it shows only when that couldn't be done.
    /// </summary>
    public bool ShowsChangedElsewhereBar => ChangedElsewhere is { Now: null };

    public string ChangedElsewhereDetail => ChangedElsewhere?.SavedAt is { } saved
        ? Text.Format(Strings.Editor_RestoringBringsBackFrom, FormatWhen(saved))
        : Strings.Editor_RestoringBringsBack;

    [ObservableProperty]
    public partial bool IsSaving { get; private set; }

    /// <summary>
    /// FS-954 (A1): shown once, after the first save with something in it, to say what other PDF apps can change now
    /// that edits are saved as annotations.
    /// </summary>
    [ObservableProperty]
    public partial bool HasOtherAppsNotice { get; private set; }

    [RelayCommand]
    private void DismissOtherAppsNotice() => HasOtherAppsNotice = false;

    /// <summary>The Save menu's reminder (FS-610, 🎨 5): the working copy can be edited by anyone with Chainpen.</summary>
    public bool ShowsSignatureReminder => State.ContainsSignature;

    /// <summary>
    /// Other apps' comments and marks in the document (FS-954): those that are items, and those on pages still
    /// loading, each source page once.
    /// </summary>
    public IReadOnlyList<Chainpen.Core.Model.Comment> OtherAppsComments() =>
    [
        .. ItemComments(),
        .. State.Pages.Select(page => page.SourceIndex).Distinct().Order()
            .Where(source => !State.CommentPages.Contains(source))
            .SelectMany(Source.Comments),
    ];

    /// <summary>A final copy's notes as the Export dialog starts (N8), with times as this computer writes them.</summary>
    private static NotesInFinalCopy s_notesByDefault => NotesInFinalCopy.Default with { FormatTime = Platform.DateFormats.FormatWithTime };

    /// <summary>Applies a working copy's record once the editor exists (FR-9.2, 9.3, 9.6).</summary>
    public void ApplyRestore(WorkingCopyRestore? restore)
    {
        if (restore is null)
        {
            return;
        }

        if (restore.Kind is RestoreKind.ChangedElsewhere or RestoreKind.SavedByPreview)
        {
            ChangedElsewhere = restore;
            if (restore.Now is { } now)
            {
                // FS-954 (A8, A9): as it is now, with Chainpen's annotations its items again.
                State = now.Document;
                _savedState = State;
                _isRestored = true;
                WorkingCopyPath = Source.Path;
                LastSavedAt = restore.SavedAt;
                IsSavedByPreview = restore.Kind == RestoreKind.SavedByPreview;
                IsSavedAsNewFile = !restore.CanGoBack && !IsSavedByPreview;
                RebuildPages();
                ItemsChanged?.Invoke();
                OnPropertyChanged(nameof(HasUnsavedChanges));
                OnPropertyChanged(nameof(DocumentStatus));
                UndoCommand.NotifyCanExecuteChanged();
            }

            return;
        }

        // Text read from its scanned pages (FS-953) is kept beside the document rather than in it: it isn't an edit.
        RememberReadText(restore.Document.ReadText);
        State = restore.Document with { ReadText = ImmutableSortedDictionary<int, ReadTextPage>.Empty };
        _savedState = State;
        _isRestored = true;
        WorkingCopyPath = Source.Path;
        LastSavedAt = restore.SavedAt;
        CanOpenAsFinalCopy = Source.Path is not null;
        RestoredNotice = restore.SavedAt is { } saved
            ? Text.Format(Strings.Editor_YourEditsFromWereRestored, FormatWhen(saved))
            : Strings.Editor_YourEditsWereRestored;
        RebuildPages();
        ItemsChanged?.Invoke();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(DocumentStatus));
    }

    /// <summary>
    /// Brings back the Chainpen edits after the file was changed elsewhere, discarding the other app's changes (FR-9.6).
    /// The edits count as unsaved, since the file on disk still holds the other app's version.
    /// </summary>
    public void RestoreEditsOver(WorkingCopyRestore restore)
    {
        ArgumentNullException.ThrowIfNull(restore);
        State = restore.Document;
        _savedState = null;
        _isRestored = true;
        WorkingCopyPath = Source.Path;
        AdoptLoadedComments();
        RebuildPages();
        ItemsChanged?.Invoke();
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(DocumentStatus));
    }

    /// <summary>
    /// Print… (Mod+P, FS-808): prints the document as its final copy would look, through the system. The copy goes in
    /// a private folder and is cleared after a day.
    /// </summary>
    [RelayCommand]
    private async Task PrintAsync()
    {
        FinishTyping();
        CancelGesture();
        if (IsLoading)
        {
            await _host.ShowMessageAsync(Strings.Common_Print, Text.Format(Strings.Editor_AvailableWhenPagesHaveLoaded, Source.PageCount, LoadingText)).ConfigureAwait(true);
            return;
        }

        WrittenDocument final;
        IsSaving = true;
        try
        {
            DocumentState state = State;
            final = await Task.Run(() => DocumentWriter.FinalCopy(CleanSource(), SourcePages(), state, s_notesByDefault)).ConfigureAwait(true);
        }
        catch (InvalidOperationException ex)
        {
            await ShowSaveProblemAsync(Strings.Editor_DocumentCouldntBePrinted, ex).ConfigureAwait(true);
            return;
        }
        finally
        {
            IsSaving = false;
        }

        string path;
        try
        {
            Printing.ClearOldCopies(DateTime.UtcNow);
            byte[] toPrint = DocumentWriter.ForPrinting(final.Pdf);
            path = await Task.Run(() => Printing.WriteCopy(Title, DateTime.Now, toPrint)).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceError($"The print copy couldn't be written: {ex}");
            await _host.ShowMessageAsync(Strings.Editor_DocumentCouldntBePrinted, Strings.Editor_CouldntMakeACopyToPrint).ConfigureAwait(true);
            return;
        }

        switch (_host.PrintFile(path))
        {
            case PrintOutcome.OpenedInViewer:
                await _host.ShowInformationAsync(Strings.Editor_PrintFromYourPdfViewer, Strings.Editor_OpenedInYourPdfViewer).ConfigureAwait(true);
                break;
            case PrintOutcome.Failed:
                await _host.ShowMessageAsync(Strings.Editor_PrintingCouldntStart, Strings.Editor_ExportAndPrintFromViewer).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>
    /// View only (FS-214): saving or exporting would make a copy without the owner's restriction, so it waits until
    /// the person chooses Edit anyway. Returns true when it refused.
    /// </summary>
    private async Task<bool> RefuseWhileViewOnlyAsync()
    {
        if (!IsViewOnly)
        {
            return false;
        }

        await _host.ShowMessageAsync(Strings.Editor_OpenToViewOnly, Strings.Editor_OwnerSetItSoItShouldntBeChanged).ConfigureAwait(true);
        return true;
    }

    /// <summary>Save (Mod+S): writes the working copy where it was saved before, or asks where the first time (FR-8.1).</summary>
    [RelayCommand]
    public async Task<bool> SaveAsync() => WorkingCopyPath is { } path ? await SaveWorkingCopyToAsync(path).ConfigureAwait(true) : await SaveAsAsync().ConfigureAwait(true);

    /// <summary>Save as… (Mod+Shift+S): a working copy with a new name or in another folder.</summary>
    [RelayCommand]
    public async Task<bool> SaveAsAsync()
    {
        if (await RefuseWhileViewOnlyAsync().ConfigureAwait(true))
        {
            return false;
        }

        FinishTyping();
        string? path = await _host.AskWorkingCopyPathAsync(WorkingCopyName(), SuggestedFolder()).ConfigureAwait(true);
        return path is not null && await SaveWorkingCopyToAsync(path).ConfigureAwait(true);
    }

    /// <summary>
    /// Export final copy… (Mod+E, FR-8.2): makes the file to send, never containing the editable record (FR-9.4), and
    /// optionally saves the working copy too.
    /// </summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        FinishTyping();
        CancelGesture();
        if (await RefuseWhileViewOnlyAsync().ConfigureAwait(true))
        {
            return;
        }

        if (IsLoading)
        {
            // INTERACTION-PATTERNS §6: say why rather than disabling the button.
            await _host.ShowMessageAsync(Strings.Common_ExportFinalCopy, Text.Format(Strings.Editor_AvailableWhenPagesHaveLoaded, Source.PageCount, LoadingText)).ConfigureAwait(true);
            return;
        }

        NoteGuideExport();
        StopChecking();
        WrittenDocument final;
        Chainpen.Core.Gaps.GapReport gaps;
        IsSaving = true;
        try
        {
            DocumentState state = State;
            (final, gaps) = await Task.Run(() => (DocumentWriter.FinalCopy(CleanSource(), SourcePages(), state, s_notesByDefault), FindGaps(state))).ConfigureAwait(true);
        }
        catch (InvalidOperationException ex)
        {
            await ShowSaveProblemAsync(Strings.Editor_FinalCopyCouldntBeMade, ex).ConfigureAwait(true);
            return;
        }
        finally
        {
            IsSaving = false;
        }

        var request = new ExportRequest(FinalName(), SuggestedFolder(), final.Pdf.Length, State.ContainsSignature, CanSaveWorkingCopy: true)
        {
            Gaps = gaps,
            PageCount = State.Pages.Length,
            HasFormFields = HasFormFields(),
            // Notes aren't drawn in (N8): they have their own choice.
            CommentsDrawnIn = [.. OtherAppsComments().Where(comment => comment.Kind != Chainpen.Core.Model.CommentKind.StickyNote)],
            NoteCount = State.Items.OfType<Chainpen.Core.Model.NoteItem>().Count(),
            NotesFromOtherApps = State.Items.OfType<Chainpen.Core.Model.NoteItem>().Count(note => note.Source is not null),
            ResolvedNoteCount = State.Items.OfType<Chainpen.Core.Model.NoteItem>().Count(note => note.IsResolved),
            OwnFiles = [.. new[] { Source.Path, WorkingCopyPath }.OfType<string>()],
        };
        ExportDecision? decision = await _host.AskExportAsync(request).ConfigureAwait(true);
        if (decision is CheckGapChoice check)
        {
            StartChecking(gaps, check.GapIndex);
            return;
        }

        if (decision is not ExportChoice choice)
        {
            return;
        }

        // The dialog doesn't take these names; this is for any other way a choice arrives.
        if (request.IsOwnFile(choice.Path))
        {
            await _host.ShowMessageAsync(Strings.Editor_FinalCopyCouldntBeMade, Strings.Export_ThatNameIsThisDocumentsOwnFile).ConfigureAwait(true);
            return;
        }

        // The copy shown in the dialog has notes as they are by default; another choice needs one made that way.
        if (choice.Notes is { } notes && (notes.Choice, notes.IncludeResolved) != (NotesInFinalCopy.Default.Choice, NotesInFinalCopy.Default.IncludeResolved))
        {
            DocumentState state = State;
            NotesInFinalCopy chosen = notes with { FormatTime = Platform.DateFormats.FormatWithTime };
            final = await Task.Run(() => DocumentWriter.FinalCopy(CleanSource(), SourcePages(), state, chosen)).ConfigureAwait(true);
        }

        byte[] finalPdf = final.Pdf;
        if (choice.LockFormFields)
        {
            finalPdf = await Task.Run(() => DocumentWriter.WithFormFieldsLocked(final.Pdf)).ConfigureAwait(true);
        }

        if (!await WriteFileAsync(choice.Path, finalPdf).ConfigureAwait(true))
        {
            return;
        }

        if (choice.AlsoSaveWorkingCopy && HasUnsavedChanges)
        {
            await SaveAsync().ConfigureAwait(true);
        }

        AppSettings.Update(settings => settings.WithRecent(choice.Path, DateTimeOffset.Now, isFinalCopy: true));
        Exported = new ExportedNotice(Path.GetFileName(choice.Path), Path.GetDirectoryName(choice.Path) ?? string.Empty, choice.Path, finalPdf.Length);
        if (final.HaveFormsMoved)
        {
            await _host.ShowMessageAsync(Strings.Editor_FillableFieldsMayNotWork, Strings.Editor_FormsMovedMessage).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void ShowExportedInFolder()
    {
        if (Exported is { } exported)
        {
            _host.ShowInFolder(exported.Path);
        }
    }

    [RelayCommand]
    private void DismissExported() => Exported = null;

    [RelayCommand]
    private void DismissRestored() => RestoredNotice = null;

    /// <summary>"Open final copy instead" (🎨 5): shows the pages as recipients see them; the file is unchanged.</summary>
    [RelayCommand]
    private async Task OpenAsFinalCopyAsync()
    {
        if (Source.Path is { } path)
        {
            await _host.OpenAsFinalCopyAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>"Restore my Chainpen edits…" (D8): asks first, because it removes the other app's changes.</summary>
    [RelayCommand]
    private async Task RestoreChangedEditsAsync()
    {
        if (ChangedElsewhere is not { } restore || !await _host.ConfirmRestoreAsync(restore.SavedAt).ConfigureAwait(true))
        {
            return;
        }

        // The offer stays if the person backs out when asked about changes made since opening.
        if (await _host.RestoreEditsAsync(restore).ConfigureAwait(true))
        {
            ChangedElsewhere = null;
        }
    }

    [RelayCommand]
    private void KeepAsItIs() => ChangedElsewhere = null;

    private async Task<bool> SaveWorkingCopyToAsync(string path)
    {
        if (await RefuseWhileViewOnlyAsync().ConfigureAwait(true))
        {
            return false;
        }

        FinishTyping();
        DocumentState saving = State;
        WrittenDocument written;
        IsSaving = true;
        try
        {
            DocumentState withReadText = WithReadText(saving);
            written = await Task.Run(() => DocumentWriter.WorkingCopy(CleanSource(), SourcePages(), withReadText)).ConfigureAwait(true);
        }
        catch (InvalidOperationException ex)
        {
            await ShowSaveProblemAsync(Strings.Editor_WorkingCopyCouldntBeSaved, ex).ConfigureAwait(true);
            return false;
        }
        finally
        {
            IsSaving = false;
        }

        if (!await WriteFileAsync(path, written.Pdf).ConfigureAwait(true))
        {
            return false;
        }

        _savedState = saving;
        WorkingCopyPath = path;
        LastSavedAt = DateTimeOffset.Now;

        // FS-954 (A8): saved over, the earlier save is gone, so undo no longer brings it back.
        if (ChangedElsewhere is { Now: not null })
        {
            ChangedElsewhere = null;
            IsSavedAsNewFile = false;
            IsSavedByPreview = false;
            UndoCommand.NotifyCanExecuteChanged();
        }
        if (!HasUnsavedChanges)
        {
            // Saved to the file, so there's nothing left to recover.
            DiscardRecoveryCopy();
        }

        bool firstWithEdits = !saving.Items.IsEmpty && !AppSettings.Load().HasSeenOtherAppsNotice;
        AppSettings.Update(settings => settings.WithRecent(path, DateTimeOffset.Now) with
        {
            HasSeenOtherAppsNotice = settings.HasSeenOtherAppsNotice || firstWithEdits,
        });
        HasOtherAppsNotice |= firstWithEdits;
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(DocumentStatus));
        if (written.HaveFormsMoved)
        {
            await _host.ShowMessageAsync(Strings.Editor_FillableFieldsMayNotWork, Strings.Editor_FormsMovedMessage).ConfigureAwait(true);
        }

        return true;
    }

    /// <summary>Writes next to the target and swaps it in, so a failed save never leaves half a file (NFR-8).</summary>
    private async Task<bool> WriteFileAsync(string path, byte[] contents)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path) ?? ".", $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, contents).ConfigureAwait(true);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            await _host.ShowMessageAsync(
                Text.Format(Strings.Editor_FileCouldntBeSaved, Path.GetFileName(path)),
                Text.Format(Strings.Editor_NoPermissionToWriteThere, ex.Message)).ConfigureAwait(true);
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"A temporary file could not be removed. {ex.Message}");
        }
    }

    private Task ShowSaveProblemAsync(string title, InvalidOperationException ex)
    {
        System.Diagnostics.Trace.TraceError($"{title}: {ex}");
        return _host.ShowMessageAsync(title, Strings.Editor_CouldntWriteThisDocument);
    }


    /// <summary>The clean source: every opened and added page, unencrypted, with nothing drawn in.</summary>
    /// <summary>
    /// The document as Chainpen holds it, compacted (FS-967): the working copy is this plus an update, so it starts as
    /// small as the original rather than as PDFium writes it.
    /// </summary>
    private byte[] CleanSource() => PdfCompactor.Compact(Source.Pdf.SaveCopy(removeSecurity: true));

    private SourcePage[] SourcePages()
    {
        Source.LoadPages(null, CancellationToken.None);
        return [.. Enumerable.Range(0, Source.PageCount).Select(Source.GetPage)];
    }

    /// <summary>The working copy keeps the document's name (🎨 6: "Keeps your edits changeable in consent-form.pdf").</summary>
    private string WorkingCopyName() => Path.GetFileName(WorkingCopyPath) ?? PdfName(Source.Name);

    private string FinalName() => Path.GetFileNameWithoutExtension(WorkingCopyName()) + FinalSuffix + ".pdf";

    private string SuggestedFolder() =>
        Path.GetDirectoryName(WorkingCopyPath ?? Source.Path) is { Length: > 0 } folder
            ? folder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>"photo.jpg" becomes "photo.pdf"; a PDF keeps its name.</summary>
    private static string PdfName(string name) =>
        string.Equals(Path.GetExtension(name), ".pdf", StringComparison.OrdinalIgnoreCase) ? name : Path.GetFileNameWithoutExtension(name) + ".pdf";

    private static string FormatWhen(DateTimeOffset when) => Platform.DateFormats.FormatWithTime(when);
}
