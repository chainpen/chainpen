using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Chainpen.App.Platform;
using Chainpen.App.ViewModels;
using Chainpen.App.Views;
using Chainpen.Core.Model;

using static Chainpen.App.Tests.UiTest;

namespace Chainpen.App.Tests;

/// <summary>Notes (N1–N10): the Note tool, an open note, the Notes panel, and their keyboard and screen-reader rules.</summary>
public sealed class NotesTests : IDisposable
{
    private static readonly RawInputModifiers s_command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "chainpen-tests", Guid.NewGuid().ToString("N"));

    public NotesTests()
    {
        Directory.CreateDirectory(_folder);
        MainWindow.SavePathOverride = (name, _) => Path.Combine(_folder, name);
        AppSettings.Update(settings => settings with { NoteName = null });
    }

    public void Dispose()
    {
        MainWindow.SavePathOverride = null;
        AppSettings.Update(settings => settings with { NoteName = null });
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task The_note_tool_places_a_pin_asks_for_a_name_once_and_keeps_the_note_as_one_step()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        s.Key(Key.N, s_command | RawInputModifiers.Shift);
        Assert.Equal(EditorTool.Note, s.Editor.Tool);
        Assert.Equal("Click where the note should go, then write it", s.Editor.ToolHint);

        s.Press(new PagePoint(300, 200));
        NoteBubble bubble = s.Bubble;
        await Pump(() => bubble.IsVisible && bubble.FindControl<TextBox>("WordsBox")!.IsFocused);
        Assert.True(s.Editor.IsWritingNewNote);
        Assert.Equal("New note", Avalonia.Automation.AutomationProperties.GetName(bubble));
        Assert.True(bubble.FindControl<Control>("NameSection")!.IsVisible, "the first note asks for a name");
        Assert.False(bubble.FindControl<Control>("ReplyRow")!.IsVisible);
        s.Window.KeyTextInput("Ask reception about landlines.");
        TextBox name = bubble.FindControl<TextBox>("NameBox")!;
        name.Focus(NavigationMethod.Tab);
        s.Window.KeyTextInput("Jordan Lee");
        await Pump(() => true);
        Save(s.Window, "notes-n2-new-note");

        // Mod+Enter finishes it: one undo step, the name kept on this computer, focus back on the page.
        bubble.FindControl<TextBox>("WordsBox")!.Focus(NavigationMethod.Tab);
        s.Key(Key.Enter, s_command);
        await Pump(() => !bubble.IsVisible);
        NoteItem note = Assert.Single(s.Editor.State.Items.OfType<NoteItem>());
        Assert.Equal("Ask reception about landlines.", note.Text);
        Assert.Equal("Jordan Lee", note.Author);
        Assert.Equal("Jordan Lee", AppSettings.Load().NoteName);
        Assert.Equal("Note 1 added", s.Editor.NoteAnnouncement);
        Assert.True(s.Scroller.IsKeyboardFocusWithin);
        s.Editor.UndoCommand.Execute(null);
        Assert.Empty(s.Editor.State.Items.OfType<NoteItem>());
        s.Editor.RedoCommand.Execute(null);
        Assert.Single(s.Editor.State.Items.OfType<NoteItem>());

        // The next note doesn't ask again; one left empty goes away when it's closed with Esc.
        s.Press(new PagePoint(100, 400));
        await Pump(() => bubble.IsVisible);
        Assert.False(bubble.FindControl<Control>("NameSection")!.IsVisible);
        s.Key(Key.Escape, RawInputModifiers.None);
        await Pump(() => !bubble.IsVisible);
        Assert.Single(s.Editor.State.Items.OfType<NoteItem>());
    }

    [AvaloniaFact]
    public async Task A_note_opens_from_its_pin_by_keyboard_takes_a_reply_and_is_resolved()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        AppSettings.Update(settings => settings with { NoteName = "Sam Ng" });
        NoteItem note = s.AddNote(new PagePoint(300, 200), "Check the date.", "Jordan Lee");

        // Tab reaches the pin, named as a screen reader says it; Enter opens it with focus in the reply box.
        s.Scroller.Focus(NavigationMethod.Tab);
        Assert.True(s.Editor.SelectNextItem(backwards: false));
        Assert.Equal("Note 1, Jordan Lee, open", s.Editor.SelectionLabel);
        Assert.StartsWith("Note 1 of 1", s.Editor.NotePosition, StringComparison.Ordinal);

        // N5: the selected pin previews its words; screen readers find the pin as a button that opens the note.
        Control canvas = s.Window.GetVisualDescendants().OfType<Control>().First(control => control.Name == "Canvas");
        await Pump(() => canvas.GetVisualChildren().OfType<Border>().Any(border => border.IsVisible && border.Child is StackPanel panel
            && panel.Children.OfType<TextBlock>().Any(text => text.Text == "Check the date.")));
        Save(s.Window, "notes-n5-preview");
        var pin = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(canvas).GetChildren()
            .Single(peer => peer.GetName() == "Note 1, Jordan Lee, open");
        Assert.Equal(Avalonia.Automation.Peers.AutomationControlType.Button, pin.GetAutomationControlType());
        s.Key(Key.Enter, RawInputModifiers.None);
        NoteBubble bubble = s.Bubble;
        TextBox reply = bubble.FindControl<TextBox>("ReplyBox")!;
        await Pump(() => bubble.IsVisible && reply.IsFocused);
        Assert.Equal("Note 1 from Jordan Lee", Avalonia.Automation.AutomationProperties.GetName(bubble));
        Assert.Equal("Reply to this note", Avalonia.Automation.AutomationProperties.GetName(reply));

        Button send = bubble.FindControl<Button>("SendReplyButton")!;
        Assert.False(send.IsEffectivelyVisible, "nothing to send yet");
        s.Window.KeyTextInput("Done today.");
        await Pump(() => send.IsEffectivelyVisible);
        Assert.Contains("Enter to send", bubble.FindControl<TextBlock>("SendHint")!.Text, StringComparison.Ordinal);
        s.Key(Key.Enter, s_command);
        await Pump(() => ((NoteItem)s.Editor.State.FindItem(note.Id)!).Replies.Count == 1);
        NoteReply added = ((NoteItem)s.Editor.State.FindItem(note.Id)!).Replies[0];
        Assert.Equal(("Sam Ng", "Done today."), (added.Author, added.Text));
        Assert.Equal("Reply added to note 1", s.Editor.NoteAnnouncement);
        Assert.Equal("Note 1, Jordan Lee, open, 1 reply", s.Editor.PinName((NoteItem)s.Editor.State.FindItem(note.Id)!));

        // The Reply button sends too, from the keyboard; Return on its own only adds a line.
        s.Window.KeyTextInput("And signed.");
        s.Key(Key.Enter, RawInputModifiers.None);
        Assert.Single(((NoteItem)s.Editor.State.FindItem(note.Id)!).Replies);
        await Pump(() => send.IsEffectivelyVisible);
        send.Focus(NavigationMethod.Tab);
        s.Key(Key.Space, RawInputModifiers.None);
        await Pump(() => ((NoteItem)s.Editor.State.FindItem(note.Id)!).Replies.Count == 2);
        Assert.Equal("And signed.", ((NoteItem)s.Editor.State.FindItem(note.Id)!).Replies[1].Text);
        Assert.False(send.IsEffectivelyVisible);

        // Resolve is in the note's ⋯ menu, not beside the reply box; the pin then says so, and the menu offers Reopen.
        Assert.Equal("Resolve", bubble.FindControl<MenuItem>("ResolveItem")!.Header);
        bubble.FindControl<MenuItem>("ResolveItem")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        await Pump(() => ((NoteItem)s.Editor.State.FindItem(note.Id)!).IsResolved);
        Assert.Equal("Note 1 resolved", s.Editor.NoteAnnouncement);
        Assert.Equal("Reopen", bubble.FindControl<MenuItem>("ResolveItem")!.Header);
        Assert.True(bubble.FindControl<Button>("ReopenButton")!.IsEffectivelyVisible, "Reopen sits beside the Resolved label");
        await Pump(() => true);
        Save(s.Window, "notes-n3-open-note");

        // Esc closes it back to its pin, still selected.
        s.Key(Key.Escape, RawInputModifiers.None);
        await Pump(() => !bubble.IsVisible);
        Assert.True(s.Scroller.IsKeyboardFocusWithin);
        Assert.Equal([note.Id], s.Editor.SelectedIds);
        Assert.Equal("Note 1, Jordan Lee, resolved, 2 replies", s.Editor.SelectionLabel);

        // Deleting offers Undo.
        s.Key(Key.Delete, RawInputModifiers.None);
        Assert.Empty(s.Editor.State.Items.OfType<NoteItem>());
        Assert.True(s.Editor.NoticeOffersUndo);
        s.Editor.UndoCommand.Execute(null);
        Assert.Single(s.Editor.State.Items.OfType<NoteItem>());
    }

    [AvaloniaFact]
    public async Task Edit_words_changes_another_apps_note_from_its_menu()
    {
        using var s = await Session.OpenAsync(Copy("notes-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 1);
        NoteItem note = s.Editor.State.Items.OfType<NoteItem>().Single(item => item.Source?.Name == "other-note-1");
        s.Editor.OpenNoteItem(note.Id);
        NoteBubble bubble = s.Bubble;
        await Pump(() => bubble.IsVisible);
        Assert.True(bubble.FindControl<Control>("FromAnotherApp")!.IsVisible);
        Assert.Equal(2, bubble.FindControl<StackPanel>("Replies")!.Children.Count);
        Assert.Equal("Reopen", bubble.FindControl<MenuItem>("ResolveItem")!.Header);

        bubble.FindControl<MenuItem>("EditWordsItem")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        TextBox words = bubble.FindControl<TextBox>("WordsBox")!;
        await Pump(() => words.IsVisible && words.IsFocused);
        words.Text = "Can reminders go to a landline?";
        s.Key(Key.Enter, s_command);
        await Pump(() => ((NoteItem)s.Editor.State.FindItem(note.Id)!).Text == "Can reminders go to a landline?");
        Assert.False(words.IsVisible);
    }

    [AvaloniaFact]
    public async Task The_notes_panel_lists_notes_and_steps_through_them_with_the_keyboard()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        NoteItem first = s.AddNote(new PagePoint(300, 100), "First", "Jordan Lee");
        NoteItem second = s.AddNote(new PagePoint(100, 300), "Second", "");
        s.Editor.OpenNoteItem(second.Id);
        s.Editor.ToggleNoteResolved();
        s.Editor.CloseNote();
        s.Editor.BackOut();

        s.Key(Key.L, s_command | RawInputModifiers.Shift);
        Border panel = s.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NotesPanel");
        await Pump(() => panel.IsVisible);
        Assert.Equal("1 open · 1 resolved", s.Editor.NotesSummary);
        Assert.Equal([first.Id], s.Editor.NoteEntries.Select(entry => entry.Id));
        Assert.Equal("Note 1, Jordan Lee, page 1, " + EditorViewModel.When(first.Created) + ", open: First", s.Editor.NoteEntries[0].AccessibleName);
        // The status bar says how many there are, and opens and closes the panel.
        Button status = s.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NotesStatusButton");
        Assert.True(status.IsEffectivelyVisible);
        Assert.Equal("2 notes", s.Editor.NotesStatus);

        // The note you're on is listed whatever the filter, so the panel and the page agree.
        s.Editor.OpenNoteItem(second.Id);
        Assert.Equal([first.Id, second.Id], s.Editor.NoteEntries.Select(entry => entry.Id));
        s.Editor.CloseNote();
        s.Editor.SelectOnly(first.Id);
        Assert.Equal([first.Id], s.Editor.NoteEntries.Select(entry => entry.Id));

        // Each entry resolves or reopens its note without opening it.
        Assert.Equal("Resolve", s.Editor.NoteEntries[0].ResolveLabel);
        s.Editor.ToggleNoteResolvedByIdCommand.Execute(first.Id);
        Assert.True(((NoteItem)s.Editor.State.FindItem(first.Id)!).IsResolved);
        Assert.Equal("Note 1 resolved", s.Editor.NoteAnnouncement);
        s.Editor.UndoCommand.Execute(null);

        s.Editor.NotesFilter = NotesFilter.All;
        Assert.Equal([first.Id, second.Id], s.Editor.NoteEntries.Select(entry => entry.Id));
        await Pump(() => true);
        Save(s.Window, "notes-n4-panel");

        // F6 reaches the panel's list; Enter opens the entry there.
        s.Scroller.Focus(NavigationMethod.Tab);
        s.Key(Key.F6, RawInputModifiers.None);
        ListBox list = s.Window.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "NotesList");
        await Pump(() => list.IsKeyboardFocusWithin);
        list.SelectedIndex = 1;
        s.Key(Key.Enter, RawInputModifiers.None);
        Assert.Equal(second.Id, s.Editor.OpenNoteId);
        await Pump(() => list.IsKeyboardFocusWithin);

        // Mod+Shift+Up and Down step through notes in page order, and say when there are no more.
        s.Scroller.Focus(NavigationMethod.Tab);
        s.Key(Key.Up, s_command | RawInputModifiers.Shift);
        Assert.Equal(first.Id, s.Editor.OpenNoteId);
        s.Key(Key.Up, s_command | RawInputModifiers.Shift);
        Assert.Equal("That was the first note", s.Editor.Notice);
        s.Key(Key.Down, s_command | RawInputModifiers.Shift);
        Assert.Equal(second.Id, s.Editor.OpenNoteId);

        s.Key(Key.L, s_command | RawInputModifiers.Shift);
        await Pump(() => !panel.IsVisible);
    }

    [AvaloniaFact]
    public async Task Opening_the_notes_panel_keeps_an_open_note_in_view_beside_it()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        // Near the right edge of the page, where the panel will land.
        NoteItem note = s.AddNote(new PagePoint(560, 200), "Near the edge", "Jordan Lee");
        s.Editor.OpenNoteItem(note.Id);
        NoteBubble bubble = s.Bubble;
        await Pump(() => bubble.IsVisible);
        s.Key(Key.L, s_command | RawInputModifiers.Shift);
        Border panel = s.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NotesPanel");
        await Pump(() => panel.IsVisible && panel.Bounds.Width > 0);
        await Pump(() => true);
        Rect shown = new(bubble.TranslatePoint(default, s.Window)!.Value, bubble.Bounds.Size);
        Rect side = new(panel.TranslatePoint(default, s.Window)!.Value, panel.Bounds.Size);
        Assert.False(shown.Intersects(side), $"the note {shown} is under the panel {side}");
        var canvas = s.Window.GetVisualDescendants().OfType<Chainpen.App.Controls.PagesCanvas>().Single();
        await Pump(() => true);
        Rect pin = canvas.CanvasRectOf(note) is { } at
            ? new Rect(canvas.TranslatePoint(at.TopLeft, s.Window)!.Value, at.Size)
            : default;
        Assert.True(pin.Right <= side.X, $"the pin {pin} is under the panel {side}");
        Assert.False(bubble.FindControl<Button>("ReopenButton")!.IsVisible, "only a resolved note offers Reopen");
        Save(s.Window, "notes-panel-beside-open-note");
    }

    [AvaloniaFact]
    public async Task A_selected_note_offers_open_resolve_and_delete_and_its_words_stay_current_through_undo()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        NoteItem note = s.AddNote(new PagePoint(300, 100), "Mine", "");
        s.Editor.SelectOnly(note.Id);
        Assert.True(s.Editor.IsNoteSelected);
        Assert.False(s.Editor.CanDuplicateSelection, "copying a note with its replies has no use");
        Assert.True(s.Editor.CanDeleteSelection);
        Assert.Equal("Resolve", s.Editor.SelectedNoteResolveLabel);

        // A note written here without a name is "You"; another app's without one is "Unknown author".
        Assert.Equal("Note 1, You, open", s.Editor.SelectionLabel);
        var theirs = new NoteItem(ItemId.New(), s.Editor.State.Pages[0].Id, 300, 300, "Theirs", "", null)
        {
            Source = new Comment(0, 9, "", CommentKind.StickyNote, new PdfBox(0, 0, 20, 20), "", null, "Theirs"),
        };
        Assert.Equal("Unknown author", EditorViewModel.AuthorOf(theirs));

        s.Editor.ToggleNoteResolvedCommand.Execute(null);
        Assert.Equal("Note 1, You, resolved", s.Editor.SelectionLabel);
        Assert.Equal("Reopen", s.Editor.SelectedNoteResolveLabel);
        s.Editor.UndoCommand.Execute(null);
        Assert.Equal("Note 1, You, open", s.Editor.SelectionLabel);
        Assert.Equal("Note 1, You, open", s.Editor.OptionsTitle);
        await Pump(() => s.Window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "Note 1, You, open"));
        Assert.Equal("Resolve", s.Editor.SelectedNoteResolveLabel);

        Button open = s.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "OpenNoteChip");
        await Pump(() => open.IsEffectivelyVisible);
        open.Command!.Execute(null);
        Assert.Equal(note.Id, s.Editor.OpenNoteId);
    }

    [AvaloniaFact]
    public async Task At_400_by_400_a_whole_notes_entry_and_its_resolve_button_show()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        s.AddNote(new PagePoint(300, 100), "First", "Jordan Lee");
        s.AddNote(new PagePoint(100, 300), "Second", "Sam Ng");
        s.AddNote(new PagePoint(200, 500), "Third", "Pat");
        s.Window.Width = 400;
        s.Window.Height = 400;
        s.Editor.ToggleNotesPanelCommand.Execute(null);
        Border panel = s.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "NotesPanel");
        await Pump(() => panel.IsVisible && panel.Bounds.Width > 0);
        await Pump(() => true);
        Rect Where(Visual control) => new(control.TranslatePoint(default, s.Window)!.Value, control.Bounds.Size);
        Rect area = Where(panel);
        Border entry = panel.GetVisualDescendants().OfType<Border>().First(border => border.Classes.Contains("noteEntry"));
        Button resolve = entry.GetVisualDescendants().OfType<Button>().Single();
        Assert.True(area.Contains(Where(entry)), $"the entry {Where(entry)} isn't wholly in the panel {area}");
        Assert.True(area.Contains(Where(resolve)) && resolve.IsEffectivelyVisible, "its Resolve button shows");
        Assert.False(panel.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NextNoteButton").IsEffectivelyVisible,
            "the sheet has its own ‹ and ›, so the panel's go");

        // The entries line up with the tabs above them.
        Control tabs = panel.GetVisualDescendants().OfType<RadioButton>().First().GetVisualParent<Control>()!.GetVisualParent<Control>()!;
        Assert.Equal(Where(tabs).X, Where(entry).X, 1);
        Save(s.Window, "notes-n10-small-list");
    }

    [AvaloniaFact]
    public async Task At_400_by_400_the_note_tool_stays_and_the_panel_covers_the_page()
    {
        using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
        s.AddNote(new PagePoint(300, 100), "First", "Jordan Lee");
        s.Window.Width = 400;
        s.Window.Height = 400;
        await Pump(() => true);
        Control Named(string name) => s.Window.GetVisualDescendants().OfType<Control>().First(control => control.Name == name);
        Assert.True(Named("NoteButton").IsEffectivelyVisible);


        // N9: an open note is a sheet along the bottom, with Previous and Next.
        s.Editor.OpenNoteItem(s.Editor.State.Items.OfType<NoteItem>().Single().Id);
        NoteBubble bubble = s.Bubble;
        await Pump(() => bubble.IsVisible && bubble.Classes.Contains("sheet"));
        Assert.True(bubble.FindControl<Button>("SheetNext")!.IsEffectivelyVisible);
        Assert.True(bubble.Bounds.Width > 300);
        Save(s.Window, "notes-n9-small-note");
        s.Key(Key.Escape, RawInputModifiers.None);
        await Pump(() => !bubble.IsVisible);

        s.Editor.ToggleNotesPanelCommand.Execute(null);
        await Pump(() => Named("NotesPanel").IsVisible);
        Assert.Equal(3, Grid.GetColumnSpan(Named("NotesPanel")));

        s.Window.Width = 1280;
        await Pump(() => Grid.GetColumnSpan(Named("NotesPanel")) == 1);
        Assert.Null(s.Window.GetVisualDescendants().OfType<EditorView>().Single().FindControl<Control>("NotesButton"));
    }

    [AvaloniaFact]
    public async Task Notes_are_saved_in_the_working_copy_and_come_back()
    {
        string path = Copy("four-pages.pdf");
        using (var s = await Session.OpenAsync(path))
        {
            NoteItem note = s.AddNote(new PagePoint(300, 100), "Keep me", "Jordan Lee");
            s.Editor.OpenNoteItem(note.Id);
            s.Editor.ReplyToNote("A reply");
            s.Editor.CloseNote();
            Assert.True(await s.Editor.SaveAsync());
        }

        using var again = await Session.OpenAsync(Path.Combine(_folder, "four-pages.pdf"));
        NoteItem back = Assert.Single(again.Editor.State.Items.OfType<NoteItem>());
        Assert.Equal("Keep me", back.Text);
        Assert.Equal("A reply", Assert.Single(back.Replies).Text);
    }

    [AvaloniaFact]
    public void The_shortcuts_list_and_settings_have_notes()
    {
        Assert.NotNull(MainWindow.SignatureStore);
        string[] actions = [.. ShortcutsPanel.Shortcuts.Select(row => row.Action)];
        Assert.Contains("Note tool (N too, when single letters are on)", actions);
        Assert.Contains("Show or hide the Notes panel", actions);
        Assert.Contains("Next / previous note, when not typing", actions);
        Assert.Contains(ShortcutsPanel.Shortcuts, row => row.Keys.SequenceEqual(["Mod Shift N"]));
        Assert.Equal(EditorTool.Note, ToolKeys.ToolFor(Key.N, KeyModifiers.None));

        var settings = new SettingsViewModel(MainWindow.SignatureStore, (_, _, _) => Task.FromResult(true)) { NoteName = "  Pat  " };
        Assert.Equal("Pat", AppSettings.Load().NoteName);
        Assert.Equal("Pat", settings.NoteName);
    }

    /// <summary>
    /// The reply box's placeholder stays readable (4.5:1) once focused, in both appearances. The theme's own placeholder
    /// colour on its black focused background was about 2:1 in dark mode.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(AppearanceChoice.Light)]
    [InlineData(AppearanceChoice.Dark)]
    public async Task The_reply_placeholder_is_readable_when_focused(AppearanceChoice appearance)
    {
        AppSettings.Update(settings => settings with { Appearance = appearance });
        try
        {
            using var s = await Session.OpenAsync(Copy("four-pages.pdf"));
            s.AddNote(new PagePoint(300, 200), "Check the date.", "Jordan Lee");
            s.Scroller.Focus(NavigationMethod.Tab);
            Assert.True(s.Editor.SelectNextItem(backwards: false));
            s.Key(Key.Enter, RawInputModifiers.None);
            TextBox reply = s.Bubble.FindControl<TextBox>("ReplyBox")!;
            await Pump(() => reply.IsFocused);
            Save(s.Window, $"notes-reply-placeholder-{appearance.ToString().ToLowerInvariant()}");

            Border box = reply.GetVisualDescendants().OfType<Border>().First(border => border.Name == "PART_BorderElement");
            // The theme fades the placeholder with Opacity, so measure the colour it's drawn in, not the brush.
            TextBlock placeholder = reply.GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "PART_Placeholder");
            Avalonia.Media.Color text = ((Avalonia.Media.ISolidColorBrush)placeholder.Foreground!).Color;
            Avalonia.Media.Color back = ((Avalonia.Media.ISolidColorBrush)box.Background!).Color;
            double alpha = placeholder.Opacity;
            static byte Mix(byte front, byte behind, double alpha) => (byte)Math.Round((front * alpha) + (behind * (1 - alpha)));
            double ratio = Contrast((Mix(text.R, back.R, alpha), Mix(text.G, back.G, alpha), Mix(text.B, back.B, alpha)), (back.R, back.G, back.B));
            Assert.True(ratio >= 4.5, $"placeholder contrast {ratio:F2}:1 in {appearance}");
        }
        finally
        {
            AppSettings.Update(settings => settings with { Appearance = AppearanceChoice.MatchSystem });
        }
    }

    private string Copy(string sample)
    {
        string path = Path.Combine(_folder, sample);
        File.Copy(TestFiles.Sample(sample), path, overwrite: true);
        return path;
    }

    private sealed class Session : IDisposable
    {
        private Session(MainWindow window)
        {
            Window = window;
            Editor = UiTest.Editor(window);
        }

        public MainWindow Window { get; }

        public EditorViewModel Editor { get; }

        public NoteBubble Bubble => Window.GetVisualDescendants().OfType<NoteBubble>().Single();

        public ScrollViewer Scroller => Window.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Name == "Scroller");

        public static async Task<Session> OpenAsync(string path)
        {
            var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
            window.Show();
            await window.OpenPathsAsync([path]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            return new Session(window);
        }

        public void Press(PagePoint point)
        {
            Editor.PointerPressed(0, point, isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
            Editor.PointerReleased(point);
        }

        public NoteItem AddNote(PagePoint at, string words, string author)
        {
            var note = new NoteItem(ItemId.New(), Editor.State.Pages[0].Id, at.X, at.Y, words, author, DateTimeOffset.Now);
            Editor.AddItems([note]);
            return note;
        }

        public void Key(Key key, RawInputModifiers modifiers)
        {
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        }

        public void Dispose() => Window.CloseWithoutAsking();
    }
}
