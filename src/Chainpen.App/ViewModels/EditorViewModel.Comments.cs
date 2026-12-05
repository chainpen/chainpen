using System.Collections.Immutable;
using Chainpen.App.Localization;
using Chainpen.Core.Editing;
using Chainpen.Core.Geometry;
using Chainpen.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Chainpen.App.ViewModels;

/// <summary>
/// Other apps' comments and marks (FS-954). As each page loads, its comments become <see cref="CommentItem"/>s drawn
/// the way their app drew them, so they're selected, moved and deleted like Chainpen's own items, within what each
/// allows (A4–A7).
/// </summary>
public partial class EditorViewModel
{
    /// <summary>
    /// "This PDF has 6 comments and marks from another app" (A4): said once every page has loaded, for a PDF opened
    /// fresh, until dismissed. Zero hides it.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommentsNotice), nameof(CommentsNoticeText), nameof(CommentsNoticeDetail))]
    public partial int CommentsNoticeCount { get; private set; }

    /// <summary>How many of them are notes, counted apart from the comments and marks (as Export counts them).</summary>
    private int _notesNoticeCount;

    /// <summary>"You can change most of them here" when at least half can be changed; otherwise how to find out.</summary>
    public string CommentsNoticeDetail
    {
        get
        {
            var comments = ItemComments().ToList();
            return comments.Count(comment => comment.Access == CommentAccess.CanChange) * 2 >= comments.Count && comments.Count > 0
                ? Strings.Editor_YouCanChangeMostOfThem
                : Strings.Editor_SelectOneToSeeWhatYouCanDo;
        }
    }

    public bool HasCommentsNotice => CommentsNoticeCount > 0;

    /// <summary>
    /// "This PDF has 11 comments and marks and 1 note from another app": notes and marks are counted apart, the same
    /// way the Export dialog counts them.
    /// </summary>
    public string CommentsNoticeText
    {
        get
        {
            int notes = _notesNoticeCount, marks = CommentsNoticeCount - notes;
            return (marks, notes) switch
            {
                (_, 0) => Text.Plural(marks, Strings.Editor_PdfHasCommentsFromAnotherApp_One, Strings.Editor_PdfHasCommentsFromAnotherApp_Other),
                (0, _) => Text.Plural(notes, Strings.Editor_PdfHasNotesFromAnotherApp_One, Strings.Editor_PdfHasNotesFromAnotherApp_Other),
                _ => Text.Format((marks == 1, notes == 1) switch
                {
                    (true, true) => Strings.Editor_PdfHasCommentsAndNotes_OneOne,
                    (true, false) => Strings.Editor_PdfHasCommentsAndNotes_OneOther,
                    (false, true) => Strings.Editor_PdfHasCommentsAndNotes_OtherOne,
                    _ => Strings.Editor_PdfHasCommentsAndNotes_OtherOther,
                }, marks, notes),
            };
        }
    }

    private bool _isRestored;

    /// <summary>A7: every one of the form's fields is read-only, so its answers can't be changed; said once on open.</summary>
    [ObservableProperty]
    public partial bool HasLockedFieldsNotice { get; private set; }

    [RelayCommand]
    private void DismissLockedFieldsNotice() => HasLockedFieldsNotice = false;

    [RelayCommand]
    private void DismissCommentsNotice() => CommentsNoticeCount = 0;

    /// <summary>"What can I change?" (A4): each kind of comment in the document, how many, and what can be done with it.</summary>
    [RelayCommand]
    private Task ShowCommentKindsAsync() =>
        _host.ShowCommentKindsAsync(CommentWords.Summary(ItemComments()));

    /// <summary>
    /// Other apps' comments and marks that are items: comments, and the notes they wrote (N6), which are counted with
    /// them as "comments and marks".
    /// </summary>
    private IEnumerable<Comment> ItemComments() =>
        State.Items.Select(item => item switch
        {
            CommentItem comment => comment.Comment,
            NoteItem { Source: { } source } => source,
            _ => null,
        }).OfType<Comment>();

    /// <summary>
    /// Makes the comments of every loaded page items, once per source page. It isn't an edit: every undo step gets
    /// them too, and so does the saved state, so nothing counts as changed and undo never takes them away.
    /// </summary>
    private void AdoptLoadedComments()
    {
        var redraw = new List<int>();
        for (int source = 0; source < Source.PageCount; source++)
        {
            if (!Source.IsPageLoaded(source) || Source.DamagedPages.Contains(source))
            {
                continue;
            }

            if (!State.CommentPages.Contains(source))
            {
                int page = source;
                IReadOnlyList<Comment> comments = Source.Comments(page);
                DocumentState Adopt(DocumentState state) => state.WithCommentsOf(page, comments, TransformFor);
                _history.Map(Adopt);
                _savedState = _savedState is { } saved ? Adopt(saved) : null;
                ApplyState(Adopt(State));
            }

            if (Source.Comments(source).Count > 0 && !_commentsHidden.Contains(source))
            {
                // Drawn as items from now on, so the page is drawn without them.
                Source.HideComments(source);
                _commentsHidden.Add(source);
                redraw.Add(source);
            }
        }

        if (redraw.Count > 0)
        {
            Renderer.MarkStale([.. redraw]);
            ItemsChanged?.Invoke();
        }
    }

    private readonly HashSet<int> _commentsHidden = [];

    private PageTransform TransformFor(PageEntry entry) => new(Source.GetPage(entry.SourceIndex), entry.Rotation);

    /// <summary>Once every page has loaded: says how many comments a freshly opened PDF has (A4).</summary>
    private void NoteCommentsOnOpen()
    {
        AdoptLoadedComments();
        if (!_isRestored)
        {
            _notesNoticeCount = State.Items.Count(item => item is NoteItem { Source: not null });
            CommentsNoticeCount = ItemComments().Count();
        }

        var fields = State.Pages.Select(entry => entry.SourceIndex).Distinct()
            .SelectMany(Source.FormFields)
            .Where(field => field.Kind != Pdf.Pdfium.FormFieldKind.PushButton)
            .ToList();
        HasLockedFieldsNotice = fields.Count > 0 && fields.TrueForAll(field => field.IsReadOnly);
    }

    private PageTransform? TransformForPage(PageId page) => State.FindPage(page) is { } entry ? TransformFor(entry) : null;

    /// <summary>The state with the selected comments that can be changed made Chainpen's items (A5), before a change.</summary>
    private DocumentState CommentsAsItems(DocumentState state) => CommentChanges.MakeItems(state, SelectedIds, TransformForPage);

    /// <summary>Double-click or Enter on another app's text box (A5): it becomes text, and typing starts.</summary>
    private bool TypeIntoComment(CommentItem comment)
    {
        if (comment.Comment.Kind != CommentKind.TextBox || TransformForPage(comment.Page) is not { } transform
            || CommentChanges.ToItem(comment, transform) is not TextItem text)
        {
            return false;
        }

        DocumentState before = State;
        ApplyLive(ItemEdits.Replace(State, text));
        BeginTyping(text, before);
        return true;
    }

    /// <summary>Selects an item and brings it into view ("Show me").</summary>
    private void ShowItem(ItemId id)
    {
        if (State.FindItem(id) is not { } item)
        {
            return;
        }

        SwitchTool(EditorTool.Select);
        Selection = new Core.Editing.ItemSelection([id]);
        int pageIndex = State.IndexOf(item.Page);
        if (pageIndex >= 0)
        {
            ScrollToAreaRequested?.Invoke(pageIndex, ItemGeometry.Bounds(item, Measurer));
        }

        Changed();
    }

    // ----- Changed in another app (A8, A9) -----

    /// <summary>A9: another app saved the whole file anew, so the earlier save can't come back. Until dismissed.</summary>
    [ObservableProperty]
    public partial bool IsSavedAsNewFile { get; private set; }

    public string SavedAsNewFileText => Text.Format(Strings.RoundTrip_SavedAsNewFile, Source.Name);

    [RelayCommand]
    private void DismissSavedAsNewFile() => IsSavedAsNewFile = false;

    /// <summary>A11: Preview saved the working copy; Chainpen found its items again. Until dismissed or saved over.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectionHint), nameof(OptionsHint))]
    public partial bool IsSavedByPreview { get; private set; }

    public string SavedByPreviewText => Text.Format(Strings.Editor_SavedByPreview, Source.Name);

    [RelayCommand]
    private void DismissSavedByPreview() => IsSavedByPreview = false;

    /// <summary>"What came back?" (A11): what was found again, what's fixed, and what Preview added.</summary>
    [RelayCommand]
    private async Task ShowWhatCameBackAsync()
    {
        List<Item> items = [.. State.Items.Where(item => item is not (CommentItem or NoteItem { Source: not null }))];
        int signatures = items.Count(item => item is SignatureItem);
        int whiteouts = items.Count(item => item.IsFixed);
        int others = items.Count - signatures - whiteouts;
        var rows = new List<(string, string, string)>();
        string count(int n) => n.ToString(System.Globalization.CultureInfo.CurrentCulture);
        if (others > 0)
        {
            rows.Add((Strings.CameBack_YourItems, count(others), Strings.Comment_CanChange));
        }

        if (signatures > 0)
        {
            rows.Add((Strings.CameBack_YourSignatures, count(signatures), Strings.Comment_CanChange));
        }

        if (whiteouts > 0)
        {
            rows.Add((Strings.CameBack_Whiteout, count(whiteouts), Strings.CameBack_LockedOrPartOfPage));
        }

        foreach (Pdf.Import.RoundTripChange added in ChangedElsewhere?.Now?.Changes.Where(change => change.Kind == Pdf.Import.RoundTripChangeKind.Added) ?? [])
        {
            rows.Add((Text.Format(Strings.CameBack_AddedInPreview, CommentWords.KindName(added.AddedKind!.Value)), count(added.Count),
                CommentWords.AccessName(added.AddedKind.Value, Comment.AccessFor(added.AddedKind.Value))));
        }

        await _host.ShowTableAsync(Strings.CameBack_Title, rows, Strings.CameBack_Footer).ConfigureAwait(true);
    }

    /// <summary>Whether undo can bring back the save from before another app changed the file (A8).</summary>
    private bool CanGoBackToSave => ChangedElsewhere is { CanGoBack: true, Now: not null } && !IsViewOnly;

    private async Task GoBackToSaveAsync()
    {
        if (ChangedElsewhere is { } restore)
        {
            await _host.RestoreEditsAsync(restore).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// A8: once the window shows the document, the list of what another app changed, opened as it is now. "Show changes
    /// on the page" selects the items it changed or moved.
    /// </summary>
    public async Task ShowRoundTripAsync()
    {
        if (ChangedElsewhere is not { Now: { } now, CanGoBack: true } restore)
        {
            return;
        }

        string? when = restore.SavedAt is { } saved ? FormatWhen(saved) : null;
        string time = restore.SavedAt is { } at ? at.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        var rows = now.Changes.Select(change => (Label(change.Kind), What(change), Text.Format(Strings.RoundTrip_Page, change.PageIndex + 1))).ToList();
        List<string> after = [];
        if (now.HadWhiteout)
        {
            after.Add(Strings.RoundTrip_WhiteoutPartOfPage);
        }

        after.Add(Controls.KeysExtension.ForThisComputer(
            when is null ? Strings.RoundTrip_UndoBringsBackNoTime : Text.Format(Strings.RoundTrip_UndoBringsBack, time),
            OperatingSystem.IsMacOS()));
        bool show = await _host.ShowRoundTripAsync(
            Text.Format(Strings.RoundTrip_Title, Source.Name),
            [when is null ? Strings.RoundTrip_IntroNoTime : Text.Format(Strings.RoundTrip_Intro, when)],
            rows,
            after).ConfigureAwait(true);
        if (show)
        {
            ImmutableHashSet<ItemId> changed = [.. now.Changes
                .Where(change => change.Kind is Pdf.Import.RoundTripChangeKind.Changed or Pdf.Import.RoundTripChangeKind.Moved or Pdf.Import.RoundTripChangeKind.Resized && change.Item is not null)
                .Select(change => change.Item!.Id)
                .Where(id => State.FindItem(id) is not null)];
            if (!changed.IsEmpty)
            {
                SwitchTool(EditorTool.Select);
                Selection = new Core.Editing.ItemSelection(changed);
                Item first = State.FindItem(changed.First())!;
                ScrollToAreaRequested?.Invoke(State.IndexOf(first.Page), ItemGeometry.Bounds(first, Measurer));
                Changed();
            }
        }

        static string Label(Pdf.Import.RoundTripChangeKind kind) => kind switch
        {
            Pdf.Import.RoundTripChangeKind.Changed => Strings.RoundTrip_Changed,
            Pdf.Import.RoundTripChangeKind.Moved => Strings.RoundTrip_Moved,
            Pdf.Import.RoundTripChangeKind.Resized => Strings.RoundTrip_Resized,
            Pdf.Import.RoundTripChangeKind.Deleted => Strings.RoundTrip_Deleted,
            _ => Strings.RoundTrip_Added,
        };
    }

    private static string What(Pdf.Import.RoundTripChange change) => change switch
    {
        { NewText: { } text } => Text.Format(Strings.RoundTrip_TextNowSays, Shorten(text)),
        { Item: TextItem text } => Text.Format(Strings.RoundTrip_TextThatSaid, Shorten(text.Text)),
        { Item: { } item } => ItemName(item),
        { AddedKind: { } kind } => Text.Format(Strings.RoundTrip_FromAnotherApp, change.Count, CommentWords.KindName(kind)),
        _ => string.Empty,
    };

    private static string Shorten(string text)
    {
        string line = text.Replace('\n', ' ');
        return line.Length <= 40 ? line : string.Concat(line.AsSpan(0, 39), "…");
    }

    private static string ItemName(Item item) => item switch
    {
        TextItem => Strings.Editor_Text,
        MarkItem { Kind: MarkKind.Tick } => Strings.Editor_Tick,
        MarkItem => Strings.Editor_Cross,
        SignatureItem { Kind: SignatureKind.Initials } => Strings.Editor_Initials,
        SignatureItem => Strings.Item_Signature,
        PictureItem => Strings.Item_Picture,
        ShapeItem shape => ShapeName(shape.Kind),
        InkItem => Strings.Comment_Drawing,
        CommentItem comment => CommentWords.KindName(comment.Comment.Kind),
        NoteItem => Strings.Item_Note,
    };

    /// <summary>Adds items as one change that undo takes back; tests use it to set a document up.</summary>
    internal void AddItems(IEnumerable<Item> items) => Change(State.WithItems(State.Items.AddRange(items)));

    /// <summary>The one comment selected, if that's all that is.</summary>
    public CommentItem? SelectedComment => SelectedItems().ToList() is [CommentItem only] ? only : null;

    /// <summary>"From another app · Reception, 02/12/2026" (A5–A7).</summary>
    public static string CommentOrigin(Comment comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        string? date = comment.Modified is { } modified ? Platform.DateFormats.Format(modified.LocalDateTime) : null;
        return (comment.Author.Length > 0, date) switch
        {
            (true, { } when) => Text.Format(Strings.Comment_FromAnotherAppByOn, comment.Author, when),
            (true, null) => Text.Format(Strings.Comment_FromAnotherAppBy, comment.Author),
            (false, { } when) => Text.Format(Strings.Comment_FromAnotherAppOn, when),
            _ => Strings.Comment_FromAnotherApp,
        };
    }

    /// <summary>What can be done with one comment, for the bar's hint (A5–A7).</summary>
    private static string CommentHint(CommentItem comment) => comment.Comment.Access switch
    {
        CommentAccess.Locked => Strings.Comment_LockedDetail,
        CommentAccess.CanChange when comment.Comment.Kind == CommentKind.TextBox => Strings.Comment_TextBoxDetail,
        CommentAccess.CanChange => Strings.Comment_CanChangeDetail,
        _ when comment.Comment.Kind == CommentKind.StickyNote => Strings.Comment_StickyNoteDetail,
        _ when comment.CanMove => Strings.Comment_MoveOrDeleteDetail,
        _ => Strings.Comment_DeleteOnlyDetail,
    };

    /// <summary>The selected comment's words, for "Copy its words" (A6).</summary>
    public string SelectedCommentWords => SelectedComment?.Comment is { Kind: CommentKind.StickyNote or CommentKind.TextBox } comment ? comment.Contents : string.Empty;

    public bool CanCopyCommentWords => SelectedCommentWords.Length > 0;

    /// <summary>Duplicating makes copies; another app's comment can't be copied into the file, so it isn't offered.</summary>
    public bool CanDuplicateSelection => ContextMode == ContextMode.Selection && !SelectedItems().Any(item => item is CommentItem or NoteItem || item.IsFixed);

    /// <summary>Delete is offered unless everything selected is locked (A7).</summary>
    public bool CanDeleteSelection => ContextMode == ContextMode.Selection && SelectedItems().Any(item => item is not CommentItem { CanDelete: false } && !item.IsFixed);
}
