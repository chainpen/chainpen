using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Chainpen.App.Platform;
using Chainpen.App.ViewModels;
using Chainpen.App.Views;
using Chainpen.Core.Model;
using SkiaSharp;

using static Chainpen.App.Tests.UiTest;

namespace Chainpen.App.Tests;

/// <summary>FS-954: working copies whose edits other PDF apps can change, and other apps' comments in Chainpen.</summary>
public sealed class OtherAppsTests : IDisposable
{
    private static readonly RawInputModifiers s_command = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "chainpen-tests", Guid.NewGuid().ToString("N"));

    public OtherAppsTests()
    {
        Directory.CreateDirectory(_folder);
        MainWindow.SavePathOverride = (name, _) => Path.Combine(_folder, name);
    }

    public void Dispose()
    {
        MainWindow.SavePathOverride = null;
        Directory.Delete(_folder, recursive: true);
    }

    [AvaloniaFact]
    public async Task The_first_save_with_edits_says_once_what_other_apps_can_change()
    {
        AppSettings.Update(settings => settings with { HasSeenOtherAppsNotice = false });
        using (var s = await Session.OpenAsync(TestFiles.Sample("sample-form.pdf")))
        {
            // Nothing added yet: nothing to say.
            s.Editor.RotatePagesRightCommand.Execute(s.Editor.Pages[1]);
            Assert.True(await s.Editor.SaveAsync());
            Assert.False(s.Editor.HasOtherAppsNotice);

            s.AddTick();
            s.Key(Key.S, s_command);
            await Pump(() => s.Editor.HasOtherAppsNotice);
            Border notice = s.Window.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "OtherAppsNotice");
            Assert.True(notice.IsEffectivelyVisible);
            Save(s.Window, "fs954-a1-first-save");

            // "Got it" is reached and pressed with the keyboard.
            Button gotIt = notice.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Got it"));
            gotIt.Focus(NavigationMethod.Tab);
            Assert.True(gotIt.IsFocused);
            Assert.True(gotIt.IsKeyboardFocusWithin);
            s.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            s.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
            await Pump(() => !s.Editor.HasOtherAppsNotice);

            s.AddTick(200);
            Assert.True(await s.Editor.SaveAsync());
            Assert.False(s.Editor.HasOtherAppsNotice);
        }

        Assert.True(AppSettings.Load().HasSeenOtherAppsNotice);
        using var again = await Session.OpenAsync(TestFiles.Sample("four-pages.pdf"));
        again.AddTick();
        Assert.True(await again.Editor.SaveAsync());
        Assert.False(again.Editor.HasOtherAppsNotice, "only ever once");
    }

    [AvaloniaFact]
    public async Task A_selected_signature_says_it_is_locked_in_other_apps()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("sample-form.pdf"));
        s.Editor.BeginPlacingSignature(Signature(), SignatureKind.Signature);
        s.Editor.PointerPressed(0, new PagePoint(150, 300), isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
        s.Editor.PointerReleased(new PagePoint(150, 300));
        await Pump(() => s.Editor.State.Items.OfType<SignatureItem>().Any());
        SignatureItem signature = s.Editor.State.Items.OfType<SignatureItem>().Single();
        s.Editor.SelectToolCommand.Execute(EditorTool.Select);
        Select(s, new PagePoint(signature.X + 2, signature.Y + 2));

        Assert.True(s.Editor.IsLockedInOtherApps);
        Assert.StartsWith("In Acrobat, Preview or Edge", s.Editor.OptionsHint, StringComparison.Ordinal);
        await Pump(() => s.Window.GetVisualDescendants().OfType<StackPanel>().Any(panel => panel.Name == "LockedInOtherApps" && panel.IsEffectivelyVisible));
        Save(s.Window, "fs954-a3-signature-locked");

        // A tick isn't locked anywhere.
        s.AddTick(400);
        Select(s, new PagePoint(407, 107));
        Assert.False(s.Editor.IsLockedInOtherApps);
    }

    [AvaloniaFact]
    public async Task Export_says_other_apps_comments_are_drawn_in_and_offers_a_choice_for_notes()
    {
        string path = Path.Combine(_folder, "comments.pdf");
        File.Copy(TestFiles.Sample("comments-from-other-apps.pdf"), path);
        using var s = await Session.OpenAsync(path);
        Assert.Equal(12, s.Editor.OtherAppsComments().Count);

        s.Editor.ExportCommand.Execute(null);
        await Pump(() => s.Dialog<ExportDialog>() is not null);
        ExportDialog dialog = s.Dialog<ExportDialog>()!;
        dialog.UseFolder(_folder);
        await Pump(() => true);
        Control section = dialog.FindControl<Control>("CommentsSection")!;
        Assert.True(section.IsVisible);
        Assert.Contains("11 comments and marks from other apps are drawn into the page, so they can’t be changed.", TextIn(section), StringComparison.Ordinal);

        // "See what they are" opens the list from the keyboard, and closes it again.
        Button toggle = dialog.FindControl<Button>("CommentsToggle")!;
        Control rows = dialog.FindControl<Control>("CommentRows")!;
        toggle.Focus(NavigationMethod.Tab);
        Assert.True(toggle.IsFocused);
        s.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        s.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        await Pump(() => rows.IsVisible);
        string listed = TextIn(rows);
        foreach (string kind in (string[])["Text box", "Drawing", "Rectangle", "Highlight", "Stamp", "Underline or strike-through", "Ellipse", "Line"])
        {
            Assert.Contains(kind, listed, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Sticky note", listed, StringComparison.Ordinal);
        Assert.Equal("Hide the list", toggle.Content);
        s.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        s.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        await Pump(() => !rows.IsVisible);

        // N8: the note's words go on a last page unless they're left out, chosen from the keyboard.
        Control notes = dialog.FindControl<Control>("NotesSection")!;
        Assert.True(notes.IsVisible);
        Assert.Contains("Notes (1, including 1 from another app)", TextIn(notes), StringComparison.Ordinal);
        RadioButton lastPage = dialog.FindControl<RadioButton>("NotesOnLastPage")!;
        RadioButton leaveOut = dialog.FindControl<RadioButton>("NotesLeftOut")!;
        Assert.True(lastPage.IsChecked);
        Assert.False(dialog.FindControl<CheckBox>("IncludeResolved")!.IsVisible, "no note is resolved");
        Assert.Equal("Leave them out", Avalonia.Automation.AutomationProperties.GetName(leaveOut));
        Save(s.Window, "notes-n8-export");
        lastPage.Focus(NavigationMethod.Tab);
        Assert.True(lastPage.IsFocused);
        s.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        s.Window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        await Pump(() => leaveOut.IsChecked == true);
        Assert.True(leaveOut.IsFocused);

        dialog.FindControl<TextBox>("FileName")!.Text = "to-send.pdf";
        dialog.FindControl<Button>("ExportButton")!.Focus(NavigationMethod.Tab);
        s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        s.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Pump(() => s.Editor.HasExportedNotice);
        using Pdf.Pdfium.PdfiumDocument final = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(Path.Combine(_folder, "to-send.pdf")));
        Assert.Equal(2, final.PageCount);
        Assert.DoesNotContain("Please also initial page 2", final.GetText(0), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Export_lists_notes_on_a_last_page_by_default()
    {
        string path = Path.Combine(_folder, "comments.pdf");
        File.Copy(TestFiles.Sample("comments-from-other-apps.pdf"), path);
        using var s = await Session.OpenAsync(path);
        s.Editor.ExportCommand.Execute(null);
        await Pump(() => s.Dialog<ExportDialog>() is not null);
        ExportDialog dialog = s.Dialog<ExportDialog>()!;
        dialog.UseFolder(_folder);
        dialog.FindControl<TextBox>("FileName")!.Text = "to-send.pdf";
        dialog.FindControl<Button>("ExportButton")!.Focus(NavigationMethod.Tab);
        s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        s.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Pump(() => s.Editor.HasExportedNotice);
        using Pdf.Pdfium.PdfiumDocument final = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(Path.Combine(_folder, "to-send.pdf")));
        Assert.Equal(3, final.PageCount);
        Assert.Contains("Please also initial page 2", final.GetText(2), StringComparison.Ordinal);
        Assert.Contains("Note 1", final.GetText(2), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Export_says_nothing_about_comments_when_there_are_none()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("sample-form.pdf"));
        s.Editor.ExportCommand.Execute(null);
        await Pump(() => s.Dialog<ExportDialog>() is not null);
        Assert.False(s.Dialog<ExportDialog>()!.FindControl<Control>("CommentsSection")!.IsVisible);
        Click(s.Dialog<ExportDialog>()!, "Keep editing");
    }

    [AvaloniaFact]
    public async Task Other_apps_comments_open_as_items_with_a_notice_that_lists_what_can_be_changed()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        Assert.Equal(12, OtherAppsItems(s).Count());
        Assert.False(s.Editor.HasUnsavedChanges, "becoming items isn't a change");
        Assert.False(s.Editor.UndoCommand.CanExecute(null), "nor something to undo");

        Assert.True(s.Editor.HasCommentsNotice);
        Assert.Equal("This PDF has 12 comments and marks from another app.", s.Editor.CommentsNoticeText);
        await Pump(() => true);
        Save(s.Window, "fs954-a4-open-with-comments");

        // "What can I change?" from the keyboard: each kind, how many, and what can be done with it.
        Button what = s.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "WhatCanIChange");
        what.Focus(NavigationMethod.Tab);
        Assert.True(what.IsFocused);
        s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        s.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Pump(() => s.Dialog<MessageDialog>() is not null);
        string listed = TextIn(s.Dialog<MessageDialog>()!);
        Assert.Contains("Comments and marks in this PDF", listed, StringComparison.Ordinal);
        Assert.Contains("Text box | 1 | Can change", listed, StringComparison.Ordinal);
        Assert.Contains("Stamp | 1 | Move or delete", listed, StringComparison.Ordinal);
        Assert.Contains("Stamp | 2 | Locked", listed, StringComparison.Ordinal);
        Assert.Contains("Sticky note | 1 | Read and delete", listed, StringComparison.Ordinal);
        Save(s.Window, "fs954-a4-what-can-i-change");
        s.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await Pump(() => s.Dialog<MessageDialog>() is null);

        s.Editor.DismissCommentsNoticeCommand.Execute(null);
        Assert.False(s.Editor.HasCommentsNotice);
    }

    [AvaloniaFact]
    public async Task A_stamp_from_another_app_is_moved_by_keyboard_and_saved_where_it_went()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        CommentItem stamp = Comment(s, "other-app-5");
        Select(s, new PagePoint(stamp.X + 10, stamp.Y + 10));
        Assert.Equal("Stamp", s.Editor.OptionsTitle);
        Assert.StartsWith("From another app · Reception, ", s.Editor.SelectedCommentOrigin, StringComparison.Ordinal);
        Assert.Equal("You can move it or delete it here. To change it, use the app it came from.", s.Editor.OptionsHint);
        Assert.False(s.Editor.CanDuplicateSelection);
        Assert.True(s.Editor.CanDeleteSelection);
        await Pump(() => true);
        Save(s.Window, "fs954-stamp-selected");

        // The page is one Tab stop, and the arrow keys nudge what's selected on it.
        s.Window.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Name == "Scroller").Focus();
        for (int i = 0; i < 3; i++)
        {
            s.Key(Key.Left, RawInputModifiers.Shift);
        }

        Assert.Equal(stamp.X - 30, Comment(s, "other-app-5").X, 3);
        Assert.True(await s.Editor.SaveAsync());
        byte[] saved = File.ReadAllBytes(s.Editor.WorkingCopyPath!);
        using (Pdf.Pdfium.PdfiumDocument pdf = Pdf.Pdfium.PdfiumDocument.Open(saved))
        {
            Assert.Equal(new PdfBox(390, 470, 510, 520), Pdf.Import.CommentReader.Read(pdf, 0).Single(comment => comment.Name == "other-app-5").Rect);
        }

        // Reopened, it's an item where it was left, and nothing was added twice.
        using var again = await Session.OpenAsync(s.Editor.WorkingCopyPath!);
        await Pump(() => !again.Editor.IsLoading);
        Assert.Equal(12, OtherAppsItems(again).Count());
        Assert.Equal(stamp.X - 30, Comment(again, "other-app-5").X, 2);
        Assert.False(again.Editor.HasCommentsNotice, "a working copy reopened says nothing new");
    }

    [AvaloniaFact]
    public async Task Another_apps_note_is_a_note_whose_words_copy_and_which_is_deleted_with_undo()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        NoteItem note = s.Editor.State.Items.OfType<NoteItem>().Single(item => item.Source?.Name == "other-app-6");
        Assert.StartsWith("Please also initial page 2", note.Text, StringComparison.Ordinal);
        Assert.Equal("Reception", note.Author);
        Select(s, new PagePoint(note.X + 5, note.Y + 5));
        Assert.Equal("Note 1, Reception, open", s.Editor.OptionsTitle);
        Assert.StartsWith("Please also initial page 2", s.Editor.CopyToClipboard()!.Text, StringComparison.Ordinal);

        // A click opens it (N3); Esc closes it back to its pin, which Delete then deletes.
        Assert.Equal(note.Id, s.Editor.OpenNoteId);
        s.Key(Key.Escape, RawInputModifiers.None);
        await Pump(() => s.Editor.OpenNoteId is null);
        s.Key(Key.Delete, RawInputModifiers.None);
        Assert.DoesNotContain(s.Editor.State.Items, item => item.Id == note.Id);
        Assert.Equal("Note deleted", s.Editor.Notice);
        s.Key(Key.Z, s_command);
        Assert.Contains(s.Editor.State.Items, item => item.Id == note.Id);
        s.Editor.SelectToolCommand.Execute(EditorTool.Select);
        Select(s, new PagePoint(note.X + 5, note.Y + 5));
        s.Key(Key.Escape, RawInputModifiers.None);
        await Pump(() => s.Editor.OpenNoteId is null);
        s.Key(Key.Delete, RawInputModifiers.None);

        Assert.True(await s.Editor.SaveAsync());
        using Pdf.Pdfium.PdfiumDocument pdf = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(s.Editor.WorkingCopyPath!));
        Assert.DoesNotContain(Pdf.Import.CommentReader.Read(pdf, 0), comment => comment.Name == "other-app-6");
    }

    [AvaloniaFact]
    public async Task A_locked_stamp_says_so_and_cant_be_moved_or_deleted()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        CommentItem locked = Comment(s, "other-app-7");
        s.Editor.SelectToolCommand.Execute(EditorTool.Select);
        s.Editor.PointerPressed(1, new PagePoint(locked.X + 10, locked.Y + 10), isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
        s.Editor.PointerReleased(new PagePoint(locked.X + 10, locked.Y + 10));
        Assert.Equal([locked.Id], s.Editor.SelectedIds);
        Assert.StartsWith("Whoever added this locked it", s.Editor.OptionsHint, StringComparison.Ordinal);
        Assert.False(s.Editor.CanDeleteSelection);

        s.Window.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Name == "Scroller").Focus();
        s.Key(Key.Right, RawInputModifiers.Shift);
        s.Key(Key.Delete, RawInputModifiers.None);
        Assert.Equal(locked, Comment(s, "other-app-7"));
        Assert.False(s.Editor.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task A_form_whose_fields_are_all_locked_says_so()
    {
        string locked = Path.Combine(_folder, "locked-form.pdf");
        using (Pdf.Pdfium.PdfiumDocument original = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(TestFiles.Sample("form-fields.pdf"))))
        {
            File.WriteAllBytes(locked, Pdf.Export.DocumentWriter.WithFormFieldsLocked(original.SaveCopy(removeSecurity: true)));
        }

        using (var s = await Session.OpenAsync(locked))
        {
            await Pump(() => s.Editor.HasLockedFieldsNotice);
            Assert.DoesNotContain("fields to fill", s.Editor.ContextHint, StringComparison.Ordinal);
            await Pump(() => true);
            Save(s.Window, "fs954-a7-locked-fields");
            s.Editor.DismissLockedFieldsNoticeCommand.Execute(null);
            Assert.False(s.Editor.HasLockedFieldsNotice);
        }

        using var open = await Session.OpenAsync(TestFiles.Sample("form-fields.pdf"));
        await Pump(() => !open.Editor.IsLoading);
        Assert.False(open.Editor.HasLockedFieldsNotice);
    }

    [AvaloniaFact]
    public async Task Another_apps_text_box_is_retyped_keeping_its_colour_and_who_added_it()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        CommentItem box = Comment(s, "other-app-1");
        Select(s, new PagePoint(box.X + 100, box.Y + 8));
        Assert.Equal("Text box", s.Editor.OptionsTitle);
        Assert.StartsWith("Double-click to change its words.", s.Editor.OptionsHint, StringComparison.Ordinal);
        Assert.True(s.Editor.HasOwnColour, "its red is a fourth swatch");
        Assert.Equal(new InkColor(255, 0, 0), s.Editor.OwnColour);

        // Enter starts typing in it, as for Chainpen's own text: it's redrawn in Chainpen's font, still red.
        Assert.True(s.Editor.Enter());
        TextItem typing = Assert.IsType<TextItem>(s.Editor.State.FindItem(box.Id));
        Assert.Equal(box.Id, s.Editor.TypingItem);
        Assert.Equal("Please tick this box too", typing.Text);
        Assert.Equal(new InkColor(255, 0, 0), typing.Color);
        Assert.Equal(11, typing.FontSize);
        Assert.Equal("Reception", typing.Origin?.Author);
        Assert.StartsWith("From another app · Reception", s.Editor.SelectedCommentOrigin, StringComparison.Ordinal);
        s.Window.KeyTextInput(", then initial");
        await Pump(() => true);
        Save(s.Window, "fs954-a5-edit-their-text");
        s.Key(Key.Escape, RawInputModifiers.None);
        await Pump(() => s.Editor.TypingItem is null);
        Assert.EndsWith(", then initial", Assert.IsType<TextItem>(s.Editor.State.FindItem(box.Id)).Text, StringComparison.Ordinal);

        // Saved: the other app's text box is replaced by Chainpen's, which keeps its author.
        Assert.True(await s.Editor.SaveAsync());
        using (Pdf.Pdfium.PdfiumDocument pdf = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(s.Editor.WorkingCopyPath!)))
        {
            Assert.DoesNotContain(pdf.GetAnnotations(0), annotation => annotation.Name == "other-app-1");
            Pdf.Pdfium.PdfAnnotation mine = Assert.Single(pdf.GetAnnotations(0), annotation => annotation.Name == Core.Session.SavedAnnotation.NameFor(box.Id));
            Assert.Equal("Reception", mine.Author);
            Assert.EndsWith(", then initial", mine.Contents, StringComparison.Ordinal);
        }

        // Undo brings the other app's text box back as it was.
        s.Key(Key.Z, s_command);
        Assert.IsType<CommentItem>(s.Editor.State.FindItem(box.Id));
    }

    [AvaloniaFact]
    public async Task Recolouring_another_apps_rectangle_makes_it_Chainpens_and_the_final_copy_draws_it()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        CommentItem rectangle = Comment(s, "other-app-3");
        Select(s, new PagePoint(rectangle.X + 1, rectangle.Y + 10));
        Assert.Equal([rectangle.Id], s.Editor.SelectedIds);
        Assert.Equal(new InkColor(0, 128, 0), s.Editor.OwnColour);

        s.Editor.SetColourCommand.Execute(InkColor.Blue);
        ShapeItem shape = Assert.IsType<ShapeItem>(s.Editor.State.FindItem(rectangle.Id));
        Assert.Equal(ShapeKind.Rectangle, shape.Kind);
        Assert.Equal(InkColor.Blue, shape.Color);
        Assert.Equal(1.5, shape.StrokeWidth, 3);
        Assert.Equal(rectangle.X + 0.75, shape.X, 2);
        Assert.Equal("Reception", shape.Origin?.Author);

        (byte[] clean, Core.Model.SourcePage[] pages) = (s.Editor.Source.Pdf.SaveCopy(removeSecurity: true), [s.Editor.Source.GetPage(0), s.Editor.Source.GetPage(1)]);
        // Like every comment, it's drawn into the final copy: in blue now, where the green one isn't any more.
        using Pdf.Pdfium.PdfiumDocument final = Pdf.Pdfium.PdfiumDocument.Open(Pdf.Export.DocumentWriter.FinalCopy(clean, pages, s.Editor.State).Pdf);
        Assert.DoesNotContain(final.GetAnnotations(0), annotation => annotation.Subtype != 2);
        var pixels = new byte[595 * 842 * 4];
        final.RenderPage(0, pixels, 595, 842, 595 * 4);
        int edge = ((int)(842 - 573) * 595 * 4) + (67 * 4); // The rectangle's left edge, at y 573 in user space.
        Assert.True(pixels[edge] > pixels[edge + 2] + 40 && pixels[edge] > pixels[edge + 1] + 20, $"blue: {pixels[edge + 2]},{pixels[edge + 1]},{pixels[edge]}");
    }

    /// <summary>A working copy with a date, a tick, a cross and whiteout, saved, then changed as another app would change it.</summary>
    private static async Task<(string Path, TextItem Date, MarkItem Tick)> SavedThenChangedElsewhereAsync(bool wholeFile)
    {
        TextItem date;
        MarkItem tick;
        string path;
        using (var s = await Session.OpenAsync(TestFiles.Sample("sample-form.pdf")))
        {
            PageId page = s.Editor.State.Pages[0].Id;
            date = new TextItem(ItemId.New(), page, 300, 560, "17/11/2026", 12, InkColor.Blue);
            tick = new MarkItem(ItemId.New(), page, 60, 130, MarkKind.Tick, 14, InkColor.Blue);
            var cross = new MarkItem(ItemId.New(), page, 60, 170, MarkKind.Cross, 14, InkColor.Blue);
            var whiteout = new ShapeItem(ItemId.New(), page, 300, 40, ShapeKind.Whiteout, 80, 20, InkColor.Black, 1, false, false);
            s.Editor.AddItems([date, tick, cross, whiteout]);
            Assert.True(await s.Editor.SaveAsync());
            path = s.Editor.WorkingCopyPath!;
        }

        using Pdf.Pdfium.PdfiumDocument other = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(path));
        var annotations = other.GetAnnotations(0).ToList();
        int Index(string name) => annotations.FindIndex(annotation => annotation.Name == name);
        other.MoveAnnotation(0, Index(Core.Session.SavedAnnotation.NameFor(tick.Id)), 0, -20);
        other.SetAnnotationString(0, Index(Core.Session.SavedAnnotation.NameFor(date.Id)), "Contents", "18/11/2026");
        other.RemoveAnnotations(0, [annotations.FindIndex(annotation => annotation.Subtype == 13 && annotation.Name != Core.Session.SavedAnnotation.NameFor(tick.Id))]);
        other.EditPage(0, editor => editor.AddAnnotation(new Pdf.Pdfium.AnnotationSpec("their-stamp", new PdfBox(400, 700, 500, 740)), inside =>
            inside.AddPath(400, 700, builder => builder.LineTo(500, 740), stroke: (200, 0, 0, 255), strokeWidth: 3)));
        File.WriteAllBytes(path, wholeFile ? other.SaveCopy(removeSecurity: false) : other.SaveIncremental());
        return (path, date, tick);
    }

    [AvaloniaFact]
    public async Task Reopened_after_changes_in_another_app_it_lists_them_and_opens_as_it_is_now()
    {
        (string path, TextItem date, MarkItem tick) = await SavedThenChangedElsewhereAsync(wholeFile: false);
        using var s = await Session.OpenAsync(path);
        await Pump(() => s.Dialog<MessageDialog>() is not null);
        string listed = TextIn(s.Dialog<MessageDialog>()!);
        Assert.Contains("Changed | The text now says “18/11/2026” | Page 1", listed, StringComparison.Ordinal);
        Assert.Contains("Moved | Tick | Page 1", listed, StringComparison.Ordinal);
        Assert.Contains("Deleted | Cross | Page 1", listed, StringComparison.Ordinal);
        Assert.Contains("Added | 1 from another app: Stamp | Page 1", listed, StringComparison.Ordinal);
        Assert.Contains("Your whiteout is now part of the page.", listed, StringComparison.Ordinal);
        Assert.Contains("brings back your", listed, StringComparison.Ordinal);
        Save(s.Window, "fs954-a8-round-trip");

        // "Show changes on the page" from the keyboard selects what changed.
        Button show = s.Dialog<MessageDialog>()!.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Show changes on the page"));
        show.Focus(NavigationMethod.Tab);
        s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        s.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Pump(() => s.Dialog<MessageDialog>() is null);
        Assert.Equal(new HashSet<ItemId> { date.Id, tick.Id }, s.Editor.SelectedIds.ToHashSet());
        Assert.Equal("18/11/2026", Assert.IsType<TextItem>(s.Editor.State.FindItem(date.Id)).Text);
        Assert.Equal(tick.Y + 20, s.Editor.State.FindItem(tick.Id)!.Y, 1);
        await Pump(() => s.Editor.State.Items.OfType<CommentItem>().Any(item => item.Comment.Name == "their-stamp"));

        // Saved again, nothing is doubled: Chainpen's annotations are its items, written once.
        Assert.True(await s.Editor.SaveAsync());
        using Pdf.Pdfium.PdfiumDocument pdf = Pdf.Pdfium.PdfiumDocument.Open(File.ReadAllBytes(path));
        Assert.Equal(1, pdf.GetAnnotations(0).Count(annotation => annotation.Name == Core.Session.SavedAnnotation.NameFor(date.Id)));
        Assert.Equal(1, pdf.GetAnnotations(0).Count(annotation => annotation.Name == "their-stamp"));
        Assert.False(s.Editor.UndoCommand.CanExecute(null), "saved over, the earlier save is gone");
    }

    [AvaloniaFact]
    public async Task Reopened_after_another_app_saved_the_whole_file_it_says_so_and_items_still_change()
    {
        (string path, TextItem date, _) = await SavedThenChangedElsewhereAsync(wholeFile: true);
        using var s = await Session.OpenAsync(path);
        await Pump(() => !s.Editor.IsLoading);
        Assert.Null(s.Dialog<MessageDialog>());
        Assert.True(s.Editor.IsSavedAsNewFile);
        Assert.Equal("Another app saved sample-form.pdf as a new file.", s.Editor.SavedAsNewFileText);
        Assert.Equal("18/11/2026", Assert.IsType<TextItem>(s.Editor.State.FindItem(date.Id)).Text);
        Assert.False(s.Editor.UndoCommand.CanExecute(null), "there's no earlier save to bring back");
        await Pump(() => true);
        Save(s.Window, "fs954-a9-resaved-elsewhere");
        s.Editor.DismissSavedAsNewFileCommand.Execute(null);
        Assert.False(s.Editor.IsSavedAsNewFile);
    }

    [AvaloniaFact]
    public async Task A_working_copy_Preview_saved_brings_its_items_back_with_whiteout_fixed_in_place()
    {
        string path = Path.Combine(_folder, "consent-form.pdf");
        File.Copy(TestFiles.Sample("saved-by-preview.pdf"), path);
        using var s = await Session.OpenAsync(path);
        await Pump(() => !s.Editor.IsLoading);
        Assert.True(s.Editor.IsSavedByPreview);
        Assert.Equal("Preview saved consent-form.pdf without Chainpen’s own details.", s.Editor.SavedByPreviewText);
        Assert.Equal("Working copy · saved by Preview", s.Editor.DocumentStatus);
        Assert.Null(s.Dialog<MessageDialog>());
        Assert.False(s.Editor.UndoCommand.CanExecute(null), "undo can't go back past Preview's save");

        // A signature found again says so, and can be moved as usual.
        SignatureItem signature = s.Editor.State.Items.OfType<SignatureItem>().Single();
        Select(s, new PagePoint(signature.X + 10, signature.Y + 10));
        Assert.Equal("Found again after Preview’s save. Move, resize or delete it as usual.", s.Editor.OptionsHint);
        await Pump(() => true);
        Save(s.Window, "fs954-a11-saved-by-preview");
        Focus(s);
        s.Key(Key.Right, RawInputModifiers.Shift);
        Assert.Equal(signature.X + 10, s.Editor.State.FindItem(signature.Id)!.X, 1);

        // Whiteout is fixed in place: it can't be moved or deleted.
        ShapeItem whiteout = s.Editor.State.Items.OfType<ShapeItem>().Single(shape => shape.Kind == ShapeKind.Whiteout);
        Assert.True(whiteout.IsFixed);
        Select(s, new PagePoint(whiteout.X + 10, whiteout.Y + 10));
        Assert.Equal([whiteout.Id], s.Editor.SelectedIds);
        Assert.StartsWith("Fixed in place", s.Editor.OptionsHint, StringComparison.Ordinal);
        Assert.False(s.Editor.CanDeleteSelection);
        Focus(s);
        s.Key(Key.Right, RawInputModifiers.Shift);
        s.Key(Key.Delete, RawInputModifiers.None);
        Assert.Equal(whiteout, s.Editor.State.FindItem(whiteout.Id));
        Assert.Null(s.Editor.Notice);

        // "What came back?" from the keyboard.
        Button what = s.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "WhatCameBack");
        what.Focus(NavigationMethod.Tab);
        s.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        s.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await Pump(() => s.Dialog<MessageDialog>() is not null);
        string listed = TextIn(s.Dialog<MessageDialog>()!);
        Assert.Contains("Your ticks, text, shapes and drawings | 4 | Can change", listed, StringComparison.Ordinal);
        Assert.Contains("Your signature and initials | 1 | Can change", listed, StringComparison.Ordinal);
        Assert.Contains("Whiteout: fixed in place, still removes what it covers in the final copy | 1 | Locked or part of the page", listed, StringComparison.Ordinal);
        Assert.Contains("Sticky note added in Preview | 1 | Read and delete", listed, StringComparison.Ordinal);
        Assert.Contains("Undo can’t go back past this point", listed, StringComparison.Ordinal);
        Save(s.Window, "fs954-a11-what-came-back");
        s.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await Pump(() => s.Dialog<MessageDialog>() is null);

        // Resized in Preview, the rectangle is still Chainpen's own: its line can be made thicker, and it can be recoloured.
        ShapeItem rectangle = s.Editor.State.Items.OfType<ShapeItem>().Single(shape => shape.Kind == ShapeKind.Rectangle);
        Select(s, new PagePoint(rectangle.X + 0.5, rectangle.Y + (rectangle.Height / 2)));
        Assert.Equal([rectangle.Id], s.Editor.SelectedIds);
        s.Editor.LargerCommand.Execute(null);
        s.Editor.SetColourCommand.Execute(InkColor.Red);
        ShapeItem changed = Assert.IsType<ShapeItem>(s.Editor.State.FindItem(rectangle.Id));
        Assert.True(changed.StrokeWidth > rectangle.StrokeWidth);
        Assert.Equal(InkColor.Red, changed.Color);
        Assert.Equal(rectangle.Width, changed.Width);

        // Saved again, it's an ordinary working copy once more, whiteout still fixed.
        Assert.True(await s.Editor.SaveAsync());
        Assert.False(s.Editor.IsSavedByPreview);
        using var again = await Session.OpenAsync(path);
        await Pump(() => !again.Editor.IsLoading);
        Assert.False(again.Editor.IsSavedByPreview);
        Assert.True(again.Editor.State.Items.OfType<ShapeItem>().Single(shape => shape.Kind == ShapeKind.Whiteout).IsFixed);
    }

    private static void Focus(Session s) =>
        s.Window.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Name == "Scroller").Focus();

    [AvaloniaFact]
    public async Task Tab_reaches_other_apps_comments_like_any_item()
    {
        using var s = await Session.OpenAsync(TestFiles.Sample("comments-from-other-apps.pdf"));
        await Pump(() => s.Editor.State.CommentPages.Count == 2);
        Assert.True(s.Editor.SelectNextItem(backwards: false));
        Assert.Contains(Assert.Single(s.Editor.SelectedItems()), OtherAppsItems(s));
    }

    /// <summary>Other apps' comments and marks, their notes (N6) among them.</summary>
    private static IEnumerable<Item> OtherAppsItems(Session s) =>
        s.Editor.State.Items.Where(item => item is CommentItem or NoteItem { Source: not null });

    private static CommentItem Comment(Session s, string name) =>
        s.Editor.State.Items.OfType<CommentItem>().Single(item => item.Comment.Name == name);

    private static string TextIn(Control root) =>
        string.Join(" | ", root.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));

    private static void Select(Session s, PagePoint point)
    {
        s.Editor.PointerPressed(0, point, isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
        s.Editor.PointerReleased(point);
    }

    private static SignatureImage Signature()
    {
        using var bitmap = new SKBitmap(new SKImageInfo(40, 12, SKColorType.Bgra8888, SKAlphaType.Premul));
        bitmap.Erase(SKColors.Black);
        using SKData png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new SignatureImage(Guid.NewGuid(), ImmutableArray.Create(png.AsSpan()), 40, 12);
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

        public static async Task<Session> OpenAsync(string path)
        {
            var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
            window.Show();
            await window.OpenPathsAsync([path]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            return new Session(window);
        }

        public T? Dialog<T>()
            where T : Control => Window.FindControl<ContentControl>("DialogHost")!.Content as T;

        public void AddTick(double x = 100)
        {
            Editor.SelectToolCommand.Execute(EditorTool.Tick);
            Editor.PointerPressed(0, new PagePoint(x, 100), isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
            Editor.PointerReleased(new PagePoint(x, 100));
            Editor.SelectToolCommand.Execute(EditorTool.Select);
        }

        public void Key(Key key, RawInputModifiers modifiers)
        {
            Window.KeyPress(key, modifiers, PhysicalKey.None, null);
            Window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        }

        public void Dispose() => Window.CloseWithoutAsking();
    }
}
