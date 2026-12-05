using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Chainpen.App.Localization;
using Chainpen.App.ViewModels;
using Chainpen.Core.Model;

namespace Chainpen.App.Views;

/// <summary>
/// The open note beside its pin (N2, N3, N6): who wrote it and when, its words, its replies, a reply box and Resolve.
/// A new note opens with its words being written; Mod+Enter or Done finishes, Esc closes it back to its pin.
/// </summary>
public partial class NoteBubble : UserControl
{
    private EditorViewModel? _editor;
    private ItemId? _shown;
    private bool _isEditingWords;
    private bool _isUpdating;

    public NoteBubble()
    {
        InitializeComponent();
        WordsBox.TextChanged += (_, _) =>
        {
            if (!_isUpdating && _editor is { IsWritingNewNote: true } editor)
            {
                editor.UpdateNewNote(WordsBox.Text ?? string.Empty);
            }
        };
        NameBox.LostFocus += (_, _) => SaveName();
        // Tunnelling, so Mod+Enter finishes before the text box takes Enter as a new line.
        WordsBox.AddHandler(KeyDownEvent, OnWordsKeyDown, RoutingStrategies.Tunnel);
        ReplyBox.AddHandler(KeyDownEvent, OnReplyKeyDown, RoutingStrategies.Tunnel);
        FinishHint.Text = Controls.KeysExtension.ForThisComputer(Strings.Notes_ModEnterToFinish, OperatingSystem.IsMacOS());
        SendHint.Text = Controls.KeysExtension.ForThisComputer(Strings.Notes_ModEnterToSend, OperatingSystem.IsMacOS());
        ReplyBox.TextChanged += (_, _) => SendRow.IsVisible = !string.IsNullOrWhiteSpace(ReplyBox.Text);
    }

    /// <summary>Whether a note opening takes keyboard focus (not when it's opened from the Notes panel's list).</summary>
    public bool TakesFocus { get; set; } = true;

    /// <summary>The note this bubble shows, or null when none is open.</summary>
    public ItemId? Note => _shown;

    /// <summary>Shows the editor's open note as it is now.</summary>
    public void Show(EditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        _editor = editor;
        if (editor.OpenNote is not { } note)
        {
            _shown = null;
            _isEditingWords = false;
            IsVisible = false;
            return;
        }

        bool isNew = _shown != note.Id;
        _shown = note.Id;
        IsVisible = true;
        _isUpdating = true;
        try
        {
            int number = editor.OpenNoteNumber;
            string author = note.Author.Length > 0 ? note.Author : Strings.Notes_NoName;
            AutomationProperties.SetName(this, editor.IsWritingNewNote
                ? Strings.Notes_NewNote
                : Text.Format(Strings.Notes_NoteFrom, number, author));
            AuthorText.Text = editor.IsWritingNewNote ? Strings.Notes_You : author;
            WhenText.Text = editor.IsWritingNewNote ? Strings.Notes_Now : EditorViewModel.When(note.Modified ?? note.Created);
            WhenText.IsVisible = WhenText.Text.Length > 0;
            FromAnotherApp.IsVisible = note.Source is not null;
            ResolvedPill.IsVisible = note.IsResolved;

            if (isNew)
            {
                _isEditingWords = editor.IsWritingNewNote;
                ReplyBox.Text = string.Empty;
            }

            bool writing = _isEditingWords || editor.IsWritingNewNote;
            WordsText.IsVisible = !writing;
            WordsText.Text = note.Text;
            WordsBox.IsVisible = writing;
            EditingButtons.IsVisible = writing;
            if (writing && (isNew || WordsBox.Text is null))
            {
                WordsBox.Text = note.Text;
            }

            ReplyRow.IsVisible = !editor.IsWritingNewNote;
            ResolveLabel.Text = note.IsResolved ? Strings.Notes_Reopen : Strings.Notes_Resolve;
            ResolveIcon.IsVisible = !note.IsResolved;
            ResolveItem.Header = note.IsResolved ? Strings.Notes_Reopen : Strings.Notes_Resolve;
            ResolveItem.IsVisible = !editor.IsWritingNewNote;
            EditWordsItem.IsVisible = !writing;
            DeleteItem.IsEnabled = !note.IsFixed;
            NameSection.IsVisible = editor.AsksNoteName;
            if (isNew && editor.AsksNoteName)
            {
                NameBox.Text = note.Author;
            }

            ShowReplies(note);
        }
        finally
        {
            _isUpdating = false;
        }

        if (isNew && TakesFocus)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => (WordsBox.IsVisible ? WordsBox : (Control)ReplyBox).Focus(NavigationMethod.Tab),
                Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void ShowReplies(NoteItem note)
    {
        Replies.Children.Clear();
        foreach (NoteReply reply in note.Replies)
        {
            string author = reply.Author.Length > 0 ? reply.Author : Strings.Notes_NoName;
            string when = EditorViewModel.When(reply.Created);
            var heading = new WrapPanel { ItemSpacing = 6 };
            heading.Children.Add(new TextBlock { Text = author, FontSize = 12, FontWeight = FontWeight.SemiBold });
            if (when.Length > 0)
            {
                heading.Children.Add(new TextBlock { Text = when, FontSize = 12, Classes = { "muted" } });
            }

            var words = new SelectableTextBlock { Text = reply.Text, FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 19, Margin = new Thickness(0, 3, 0, 0) };
            var panel = new StackPanel { Children = { heading, words } };
            var row = new Border
            {
                Padding = new Thickness(12, 8),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = panel,
            };
            row.Bind(Border.BorderBrushProperty, row.GetResourceObservable("BorderSubtle"));
            AutomationProperties.SetName(row, Text.Format(Strings.Notes_ReplyFrom, author, when, reply.Text));
            Replies.Children.Add(row);
        }
    }

    private void OnWordsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            FinishWords();
            e.Handled = true;
        }
    }

    private void OnReplyKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            SendReply();
            e.Handled = true;
        }
    }

    private void OnFinishWords(object? sender, RoutedEventArgs e) => FinishWords();

    private void OnSendReply(object? sender, RoutedEventArgs e) => SendReply();

    /// <summary>Done or Mod+Enter: a new note is kept and closed; changed words are saved.</summary>
    private void FinishWords()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        SaveName();
        if (editor.IsWritingNewNote)
        {
            editor.UpdateNewNote(WordsBox.Text ?? string.Empty);
            editor.CloseNote();
            FinishedWriting?.Invoke();
            return;
        }

        _isEditingWords = false;
        editor.SetNoteWords(WordsBox.Text ?? string.Empty);
        Show(editor);
        ReplyBox.Focus(NavigationMethod.Tab);
    }

    private void SendReply()
    {
        if (_editor is not { } editor || string.IsNullOrWhiteSpace(ReplyBox.Text))
        {
            return;
        }

        editor.ReplyToNote(ReplyBox.Text);
        ReplyBox.Text = string.Empty;
        ReplyBox.Focus(NavigationMethod.Tab);
    }

    private void SaveName()
    {
        if (_editor is { AsksNoteName: true } editor && NameSection.IsVisible)
        {
            editor.SetNoteName(NameBox.Text ?? string.Empty);
        }
    }

    private void OnEditWords(object? sender, RoutedEventArgs e)
    {
        if (_editor is not { OpenNote: { } note } editor)
        {
            return;
        }

        _isEditingWords = true;
        WordsBox.Text = note.Text;
        Show(editor);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => WordsBox.Focus(NavigationMethod.Tab), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void OnToggleResolved(object? sender, RoutedEventArgs e) => _editor?.ToggleNoteResolved();

    private void OnPrevious(object? sender, RoutedEventArgs e) => _editor?.PreviousNote();

    private void OnNext(object? sender, RoutedEventArgs e) => _editor?.NextNote();

    private void OnClose(object? sender, RoutedEventArgs e)
    {
        _editor?.CloseNote();
        FinishedWriting?.Invoke();
    }

    private void OnDelete(object? sender, RoutedEventArgs e)
    {
        _editor?.DeleteNote();
        FinishedWriting?.Invoke();
    }

    /// <summary>The note closed from inside the bubble: focus goes back to the page, its pin selected.</summary>
    public event Action? FinishedWriting;
}
