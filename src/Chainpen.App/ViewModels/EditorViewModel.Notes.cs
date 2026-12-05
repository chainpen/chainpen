using System.Collections.ObjectModel;
using Chainpen.App.Localization;
using Chainpen.Core.Editing;
using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Chainpen.App.ViewModels;

/// <summary>Which notes the Notes panel lists (N4).</summary>
public enum NotesFilter
{
    Open,
    Resolved,
    All,
}

/// <summary>One note in the Notes panel (N4): its number and what the entry says.</summary>
public sealed record NoteEntry(ItemId Id, int Number, string Author, int PageNumber, string When, string Words, int Replies, bool IsResolved, bool IsFromAnotherApp, bool IsCurrent)
{
    public string Heading => Text.Format(Strings.Notes_EntryHeading, Author, PageNumber);

    public string Detail => When;

    public string RepliesText => Replies == 0 ? string.Empty : Text.Plural(Replies, Strings.Notes_Replies_One, Strings.Notes_Replies_Other);

    public bool HasReplies => Replies > 0;

    /// <summary>The entry's own Resolve or Reopen (N4).</summary>
    public string ResolveLabel => IsResolved ? Strings.Notes_Reopen : Strings.Notes_Resolve;

    public string ResolveName => Text.Format(IsResolved ? Strings.Notes_ReopenNote : Strings.Notes_ResolveNote, Number);

    /// <summary>What a screen reader says for the entry: number, name, page, time, state and words.</summary>
    public string AccessibleName => Text.Format(IsResolved ? Strings.Notes_EntryNameResolved : Strings.Notes_EntryNameOpen,
        Number, Author, PageNumber, When, Words);
}

/// <summary>
/// Notes (N1–N10): the Note tool places a pin and opens it to be written in; an open note shows its words, replies and
/// Resolve; the Notes panel lists them. Every change to a note is one undo step.
/// </summary>
public partial class EditorViewModel
{
    /// <summary>The note open on the page (N2, N3), if any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNoteOpen), nameof(OpenNote), nameof(OpenNoteNumber), nameof(NotePosition))]
    public partial ItemId? OpenNoteId { get; private set; }

    /// <summary>The open note was just placed and is being written (N2); closing it empty takes it away.</summary>
    [ObservableProperty]
    public partial bool IsWritingNewNote { get; private set; }

    /// <summary>Whether the Notes panel shows (N4).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsNotesPanel))]
    public partial bool IsNotesPanelVisible { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingOpenNotes), nameof(IsShowingResolvedNotes), nameof(IsShowingAllNotes))]
    public partial NotesFilter NotesFilter { get; set; }

    /// <summary>What was said last about a note ("Note 2 resolved"), for screen readers.</summary>
    [ObservableProperty]
    public partial string NoteAnnouncement { get; private set; } = string.Empty;

    private DocumentState? _noteBefore;

    /// <summary>
    /// Whether the note just opened takes keyboard focus: yes from its pin, no when stepping through notes (focus stays
    /// on the page, so Mod+Shift+Down keeps going) or from the Notes panel.
    /// </summary>
    public bool FocusesOpenNote { get; private set; } = true;

    public bool IsNoteTool => Tool == EditorTool.Note;

    /// <summary>The panel shows while editing content; Organise pages has the page grid instead.</summary>
    public bool ShowsNotesPanel => IsNotesPanelVisible && IsEditingContent;

    public bool IsNoteOpen => OpenNote is not null;

    public NoteItem? OpenNote => OpenNoteId is { } id ? State.FindItem(id) as NoteItem : null;

    public int OpenNoteNumber => OpenNote is { } note ? NumberOf(note) : 0;

    public int NoteCount => State.Items.Count(item => item is NoteItem);

    public bool HasNotes => NoteCount > 0;

    public string NotesSummary => Text.Format(Strings.Notes_OpenAndResolved,
        State.Items.OfType<NoteItem>().Count(note => !note.IsResolved), State.Items.OfType<NoteItem>().Count(note => note.IsResolved));

    /// <summary>"Note 1 of 3 · Mod+Shift+Down for the next note" (N5), while a note is open or selected.</summary>
    public string NotePosition => CurrentNote() is { } note
        ? Controls.KeysExtension.ForThisComputer(Text.Format(Strings.Notes_Position, NumberOf(note), NoteCount), OperatingSystem.IsMacOS())
        : string.Empty;

    public bool IsShowingOpenNotes
    {
        get => NotesFilter == NotesFilter.Open;
        set
        {
            if (value)
            {
                NotesFilter = NotesFilter.Open;
            }
        }
    }

    public bool IsShowingResolvedNotes
    {
        get => NotesFilter == NotesFilter.Resolved;
        set
        {
            if (value)
            {
                NotesFilter = NotesFilter.Resolved;
            }
        }
    }

    public bool IsShowingAllNotes
    {
        get => NotesFilter == NotesFilter.All;
        set
        {
            if (value)
            {
                NotesFilter = NotesFilter.All;
            }
        }
    }

    /// <summary>The entries the Notes panel lists, in number order.</summary>
    public ObservableCollection<NoteEntry> NoteEntries { get; } = [];

    public bool HasNoNoteEntries => NoteEntries.Count == 0;

    /// <summary>The name on notes written here (N7): kept on this computer, never taken from the account name.</summary>
    public static string NoteName => Platform.AppSettings.Load().NoteName ?? string.Empty;

    /// <summary>The first note asks for a name, once (N2); after that it's changed in Settings → Notes.</summary>
    public bool AsksNoteName => IsWritingNewNote && Platform.AppSettings.Load().NoteName is null;

    partial void OnNotesFilterChanged(NotesFilter value) => RefreshNotes();

    partial void OnOpenNoteIdChanged(ItemId? value) => RefreshNotes();

    /// <summary>Keeps the Notes panel, counts and the open note up to date after any change.</summary>
    private void RefreshNotes()
    {
        if (OpenNoteId is { } open && State.FindItem(open) is not NoteItem)
        {
            OpenNoteId = null;
            IsWritingNewNote = false;
        }

        IReadOnlyList<NoteItem> ordered = NoteNumbers.InOrder(State);
        ItemId? current = CurrentNote()?.Id;
        var entries = new List<NoteEntry>();
        for (int i = 0; i < ordered.Count; i++)
        {
            NoteItem note = ordered[i];
            // The note you're on is always listed, so the panel never seems to disagree with the page.
            bool listed = note.Id == current || NotesFilter switch
            {
                NotesFilter.Open => !note.IsResolved,
                NotesFilter.Resolved => note.IsResolved,
                _ => true,
            };
            if (listed)
            {
                entries.Add(new NoteEntry(note.Id, i + 1, AuthorOf(note), State.IndexOf(note.Page) + 1, When(note.Created), note.Text,
                    note.Replies.Count, note.IsResolved, note.Source is not null, note.Id == current));
            }
        }

        if (!entries.SequenceEqual(NoteEntries))
        {
            NoteEntries.Clear();
            foreach (NoteEntry entry in entries)
            {
                NoteEntries.Add(entry);
            }
        }

        OnPropertyChanged(nameof(OpenNote));
        OnPropertyChanged(nameof(OpenNoteNumber));
        OnPropertyChanged(nameof(NoteCount));
        OnPropertyChanged(nameof(NotesStatus));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(NotesSummary));
        OnPropertyChanged(nameof(NotePosition));
        OnPropertyChanged(nameof(HasNoNoteEntries));
        OnPropertyChanged(nameof(AsksNoteName));

        // A note's state can change by undo or redo, which doesn't pass through Changed(): keep the bar's words current.
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(SelectionHint));
        OnPropertyChanged(nameof(OptionsTitle));
        OnPropertyChanged(nameof(OptionsHint));
        OnPropertyChanged(nameof(IsNoteSelected));
        OnPropertyChanged(nameof(SelectedNoteResolveLabel));
    }

    /// <summary>A note's time as this computer writes dates, or nothing when another app didn't say.</summary>
    public static string When(DateTimeOffset? when) => when is { } time ? Platform.DateFormats.FormatWithTime(time) : string.Empty;

    /// <summary>The number people see on a note's pin (N5): 1 for the first in page order.</summary>
    public int NumberOf(NoteItem note)
    {
        ArgumentNullException.ThrowIfNull(note);
        IReadOnlyList<NoteItem> ordered = NoteNumbers.InOrder(State);
        for (int i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Id == note.Id)
            {
                return i + 1;
            }
        }

        return 0;
    }

    /// <summary>A pin as screen readers name it: "Note 1, Jordan Lee, open, 1 reply" (N0).</summary>
    public string PinName(NoteItem note)
    {
        ArgumentNullException.ThrowIfNull(note);
        string name = AuthorOf(note);
        string state = note.IsResolved ? Strings.Notes_Resolved : Strings.Notes_Open;
        return note.Replies.Count == 0
            ? Text.Format(Strings.Notes_PinName, NumberOf(note), name, state)
            : Text.Format(Strings.Notes_PinNameWithReplies, NumberOf(note), name, state,
                Text.Plural(note.Replies.Count, Strings.Notes_Replies_One, Strings.Notes_Replies_Other));
    }

    /// <summary>Notes on the page in view and the pages either side, for screen readers (N0).</summary>
    public IEnumerable<NoteItem> NotesNearCurrentPage()
    {
        int from = Math.Max(0, CurrentPageIndex - 1), to = Math.Min(State.Pages.Length - 1, CurrentPageIndex + 1);
        return State.Items.OfType<NoteItem>().Where(note => State.IndexOf(note.Page) is var index && index >= from && index <= to);
    }

    /// <summary>Selects one item and brings it into view, as Tab does (a screen reader focusing a pin).</summary>
    public void SelectOnly(ItemId id)
    {
        if (State.FindItem(id) is not { } item)
        {
            return;
        }

        Selection = new ItemSelection([id]);
        int page = State.IndexOf(item.Page);
        if (page >= 0)
        {
            ScrollToAreaRequested?.Invoke(page, ItemGeometry.Bounds(item, Measurer));
        }

        Changed();
    }

    /// <summary>
    /// Who wrote a note, as people see it: the name, or "You" for a note written here without one, or "Unknown author"
    /// for another app's note that doesn't say.
    /// </summary>
    public static string AuthorOf(NoteItem note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return note.Author.Length > 0 ? note.Author : note.Source is null ? Strings.Notes_You : Strings.Notes_UnknownAuthor;
    }

    /// <summary>Who wrote a reply: the name, "You" for one written here, or "Unknown author".</summary>
    public static string AuthorOf(NoteReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return reply.Author.Length > 0 ? reply.Author : reply.SourceIndex is null ? Strings.Notes_You : Strings.Notes_UnknownAuthor;
    }

    /// <summary>One note is selected: the bar offers Open, Resolve or Reopen, and Delete (not Duplicate).</summary>
    public bool IsNoteSelected => ContextMode == ContextMode.Selection && SelectedItems().ToList() is [NoteItem];

    public string SelectedNoteResolveLabel => CurrentNote() is { IsResolved: true } ? Strings.Notes_Reopen : Strings.Notes_Resolve;

    /// <summary>The bar's Open: the selected note opens with focus in its reply box.</summary>
    [RelayCommand]
    private void OpenSelectedNote()
    {
        if (SelectedItems().ToList() is [NoteItem note])
        {
            OpenNoteItem(note.Id);
        }
    }

    /// <summary>The note open, or else the one note selected.</summary>
    private NoteItem? CurrentNote() => OpenNote ?? (SelectedItems().ToList() is [NoteItem only] ? only : null);

    /// <summary>The Note tool's click (N2): a pin where the click lands, open to be written in.</summary>
    private void PlaceNote(PageId page, PagePoint point)
    {
        CloseNote();
        DocumentState before = State;
        double half = NoteItem.PinSize / 2;
        var note = new NoteItem(ItemId.New(), page, point.X - half, point.Y - half, string.Empty, NoteName, DateTimeOffset.Now);
        note = (NoteItem)ItemGeometry.MoveTo(note, ItemGeometry.ClampToPage(ItemGeometry.Bounds(note, Measurer), PageSizeOf(page)));
        ApplyLive(ItemEdits.Add(State, note));
        _noteBefore = before;
        FocusesOpenNote = true;
        IsWritingNewNote = true;
        OpenNoteId = note.Id;
        Selection = new ItemSelection([note.Id]);
        RefreshNotes();
    }

    /// <summary>The words typed into a note being written (N2), shown as they're typed; closing it records them.</summary>
    public void UpdateNewNote(string text)
    {
        string words = Lines(text);
        if (IsWritingNewNote && OpenNote is { } note && note.Text != words && words.Length <= NoteItem.MaxLength)
        {
            ApplyLive(ItemEdits.Replace(State, note with { Text = words }));
        }
    }

    /// <summary>The name typed into the first note (N2): kept in Settings, and put on the note being written.</summary>
    public void SetNoteName(string name)
    {
        string trimmed = name.Trim();
        Platform.AppSettings.Update(settings => settings with { NoteName = trimmed });
        if (IsWritingNewNote && OpenNote is { } note && note.Author != trimmed)
        {
            ApplyLive(ItemEdits.Replace(State, note with { Author = trimmed }));
        }
    }

    /// <summary>Opens a note to read and answer it (N3), selecting its pin.</summary>
    [RelayCommand]
    public void OpenNoteItem(ItemId id) => OpenNoteItem(id, takesFocus: true);

    /// <summary>Opens a note; <paramref name="takesFocus"/> says whether its reply box gets the keyboard.</summary>
    public void OpenNoteItem(ItemId id, bool takesFocus)
    {
        FocusesOpenNote = takesFocus;
        if (State.FindItem(id) is not NoteItem note)
        {
            return;
        }

        FinishTyping();
        if (OpenNoteId != id)
        {
            CloseNote();
        }

        if (Tool != EditorTool.Select)
        {
            SwitchTool(EditorTool.Select);
        }

        Selection = new ItemSelection([id]);
        OpenNoteId = id;
        int page = State.IndexOf(note.Page);
        if (page >= 0)
        {
            ScrollToAreaRequested?.Invoke(page, ItemGeometry.Bounds(note, Measurer));
        }

        Changed();
    }

    /// <summary>
    /// Closes the open note back to its pin (Esc, a click elsewhere). A note just written becomes one undo step, or
    /// goes if nothing was written. Returns whether a note was open.
    /// </summary>
    public bool CloseNote()
    {
        if (OpenNoteId is not { } id)
        {
            return false;
        }

        if (IsWritingNewNote && _noteBefore is { } before)
        {
            if (State.FindItem(id) is NoteItem { Text: var text } && string.IsNullOrWhiteSpace(text))
            {
                ApplyLive(ItemEdits.Remove(State, new HashSet<ItemId> { id }));
                Selection = Selection.None;
            }
            else
            {
                Record(before);
                NoteAnnouncement = Text.Format(Strings.Notes_Added, NumberOf((NoteItem)State.FindItem(id)!));
            }

            if (Platform.AppSettings.Load().NoteName is null)
            {
                // Asked once (N2): left empty, it isn't asked again; Settings → Notes changes it.
                Platform.AppSettings.Update(settings => settings with { NoteName = string.Empty });
            }
        }

        _noteBefore = null;
        IsWritingNewNote = false;
        OpenNoteId = null;
        Changed();
        return true;
    }

    /// <summary>Adds a reply to the open note (N3).</summary>
    [RelayCommand]
    public void ReplyToNote(string? text)
    {
        if (OpenNote is not { } note || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        Change(NoteEdits.AddReply(State, note.Id, NoteName, Lines(text).Trim(), DateTimeOffset.Now));
        NoteAnnouncement = Text.Format(Strings.Notes_ReplyAdded, NumberOf(note));
        Changed();
    }

    /// <summary>Resolve, or Reopen once resolved (N3).</summary>
    [RelayCommand]
    public void ToggleNoteResolved()
    {
        if (CurrentNote() is not { } note)
        {
            return;
        }

        bool resolve = !note.IsResolved;
        Change(NoteEdits.SetResolved(State, note.Id, resolve, NoteName, DateTimeOffset.Now));
        NoteAnnouncement = Text.Format(resolve ? Strings.Notes_NoteResolved : Strings.Notes_NoteReopened, NumberOf(note));
        Changed();
    }

    /// <summary>Edit words from the note's menu (N3, N6): the words are changed as one undo step.</summary>
    public void SetNoteWords(string text)
    {
        if (OpenNote is not { } note)
        {
            return;
        }

        Change(NoteEdits.SetWords(State, note.Id, Lines(text), DateTimeOffset.Now));
        Changed();
    }

    /// <summary>Deletes the open or selected note with its replies; the toast offers Undo (N0).</summary>
    [RelayCommand]
    public void DeleteNote()
    {
        if (CurrentNote() is not { } note || note.IsFixed)
        {
            return;
        }

        int number = NumberOf(note);
        if (IsWritingNewNote)
        {
            // Never recorded: it just goes.
            OpenNoteId = null;
            IsWritingNewNote = false;
            _noteBefore = null;
            ApplyLive(ItemEdits.Remove(State, new HashSet<ItemId> { note.Id }));
        }
        else
        {
            OpenNoteId = null;
            Change(ItemEdits.Remove(State, new HashSet<ItemId> { note.Id }));
            Notice = Text.Format(Strings.Notes_NoteDeleted, number);
        }

        Selection = Selection.None;
        Changed();
    }

    /// <summary>Mod+Shift+Down: the next note in page order, opened and brought into view (N0, N4).</summary>
    [RelayCommand]
    public void NextNote() => StepNote(+1);

    /// <summary>Mod+Shift+Up: the previous note.</summary>
    [RelayCommand]
    public void PreviousNote() => StepNote(-1);

    private void StepNote(int direction)
    {
        IReadOnlyList<NoteItem> ordered = NoteNumbers.InOrder(State);
        if (ordered.Count == 0)
        {
            Tell(Strings.Notes_NoNotesYet);
            return;
        }

        int current = CurrentNote() is { } note ? NumberOf(note) - 1 : -1;
        int next;
        if (current < 0)
        {
            // From the page in view: the first note on or after it, or the last before it going back.
            int page = CurrentPageIndex;
            next = direction > 0
                ? Math.Max(0, ordered.ToList().FindIndex(each => State.IndexOf(each.Page) >= page))
                : Math.Max(0, ordered.ToList().FindLastIndex(each => State.IndexOf(each.Page) <= page));
        }
        else
        {
            next = current + direction;
        }

        if (next < 0 || next >= ordered.Count)
        {
            Tell(direction > 0 ? Strings.Notes_NoMoreNotesAfter : Strings.Notes_NoMoreNotesBefore);
            return;
        }

        OpenNoteItem(ordered[next].Id, takesFocus: false);
    }

    /// <summary>Mod+Shift+L, View → Notes, the Notes button (N4).</summary>
    [RelayCommand]
    public void ToggleNotesPanel()
    {
        IsNotesPanelVisible = !IsNotesPanelVisible;
        RefreshNotes();
    }

    /// <summary>Brings the open note's pin into view, as when the panel has just taken room from the page.</summary>
    public void ShowOpenNote()
    {
        if (OpenNote is { } note && State.IndexOf(note.Page) is var page and >= 0)
        {
            ScrollToAreaRequested?.Invoke(page, ItemGeometry.Bounds(note, Measurer));
        }
    }

    /// <summary>Resolve or Reopen from an entry in the Notes panel, without opening the note (N4).</summary>
    [RelayCommand]
    public void ToggleNoteResolvedById(ItemId id)
    {
        if (State.FindItem(id) is not NoteItem note)
        {
            return;
        }

        bool resolve = !note.IsResolved;
        Change(NoteEdits.SetResolved(State, id, resolve, NoteName, DateTimeOffset.Now));
        NoteAnnouncement = Text.Format(resolve ? Strings.Notes_NoteResolved : Strings.Notes_NoteReopened, NumberOf(note));
        Changed();
    }

    /// <summary>"2 notes" in the status bar, which opens the panel; empty with none.</summary>
    public string NotesStatus => Text.Plural(NoteCount, Strings.Notes_Count_One, Strings.Notes_Count_Other);

    private static string Lines(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
