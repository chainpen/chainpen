using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Chainpen.App.ViewModels;
using Chainpen.App.Views;
using Chainpen.Core.Model;
using static Chainpen.App.Tests.UiTest;

namespace Chainpen.App.Tests;

/// <summary>FS-709 (S5): on a short window, tall dialogs scroll their middle and keep their buttons in reach.</summary>
public sealed class SmallWindowTests
{
    [AvaloniaTheory]
    [InlineData(1024, 600)]
    [InlineData(400, 400)]
    public async Task Export_and_signature_dialogs_keep_their_buttons_inside_a_short_window(int width, int height)
    {
        var window = new MainWindow(isFirstLaunch: false, []) { Width = width, Height = height };
        window.Show();
        try
        {
            await window.OpenPathsAsync([TestFiles.Sample("sample-form.pdf")]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            EditorViewModel editor = Editor(window);
            editor.SelectToolCommand.Execute(EditorTool.Tick);
            editor.PointerPressed(0, new PagePoint(400, 600), isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
            editor.PointerReleased(new PagePoint(400, 600));
            editor.SelectToolCommand.Execute(EditorTool.Select);

            editor.ExportCommand.Execute(null);
            await Pump(() => DialogOf(window) is ExportDialog);
            await Pump(() => true);
            Save(window, $"fs709-export-{width}x{height}");
            AssertInside(window, ButtonIn(DialogOf(window)!, "Export final copy"));

            // The final copy's size shows when there's room beside the buttons and goes, rather than being cut short,
            // when there isn't.
            TextBlock size = DialogOf(window)!.FindControl<TextBlock>("SizeText")!;
            Assert.Equal(width >= 1024, size.IsVisible);
            Click(DialogOf(window)!, "Keep editing");
            await Pump(() => DialogOf(window) is null);

            var choosing = window.ChooseSignatureAsync();
            await Pump(() => DialogOf(window) is SignatureDialog);
            await Pump(() => true);
            Save(window, $"fs709-signature-{width}x{height}");
            AssertInside(window, ButtonIn(DialogOf(window)!, "Cancel"));
            Click(DialogOf(window)!, "Cancel");
            await choosing;
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ja")]
    public async Task Toolbar_buttons_never_overlap_at_any_window_width(string language)
    {
        // German labels are longer than English and Japanese ones shorter, so the toolbar collapses at other widths.
        MainWindow? window = null;
        try
        {
            Localization.Languages.Apply(language);
            await Pump(() => true);
            window = new MainWindow(isFirstLaunch: false, []) { Width = 1024, Height = 720 };
            window.Show();
            await window.OpenPathsAsync([TestFiles.Sample("sample-form.pdf")]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            var problems = new List<string>();
            foreach (bool organising in (bool[])[false, true])
            {
                Editor(window).IsOrganising = organising;
                for (double width = 1024; width <= 1600; width += 16)
                {
                    window.Width = width;
                    await Pump(() => true);
                    if (width <= 1024)
                    {
                        Save(window, $"toolbar-1024-{language}{(organising ? "-organising" : string.Empty)}");

                        // Export, the step people came to take, keeps its label at 1024 in every language.
                        TextBlock export = window.GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "ExportLabel");
                        if (!export.IsEffectivelyVisible)
                        {
                            problems.Add($"{language} 1024px: Export has no label");
                        }
                    }

                    problems.AddRange(ToolbarProblems(window, $"{width}px{(organising ? " organising" : string.Empty)}"));
                }
            }

            Assert.True(problems.Count == 0, string.Join("; ", problems));
        }
        finally
        {
            window?.CloseWithoutAsking();
            Localization.Languages.Apply("en");
        }
    }

    [AvaloniaFact]
    public async Task Selection_hint_trims_inside_the_window_instead_of_running_off_it()
    {
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1024, Height = 720 };
        window.Show();
        try
        {
            await window.OpenPathsAsync([TestFiles.Sample("sample-form.pdf")]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            EditorViewModel editor = Editor(window);
            editor.SelectToolCommand.Execute(EditorTool.Text);
            editor.PointerPressed(0, new PagePoint(400, 600), isShift: false, isCommand: false, clickCount: 1, tolerance: 4);
            editor.PointerReleased(new PagePoint(400, 600));
            await Pump(() => editor.TypingItem is not null);
            window.KeyTextInput("Jordan Lee");
            editor.FinishTyping();
            editor.SelectToolCommand.Execute(EditorTool.Select);
            editor.SelectAllOnCurrentPage();
            await Pump(() => editor.ShowsSelectionActions);

            TextBlock hint = window.GetVisualDescendants().OfType<TextBlock>().First(block => block.Name == "OptionsHintText");
            Assert.StartsWith("Double-click to edit", hint.Text, StringComparison.Ordinal);
            var problems = new List<string>();
            for (double width = 1024; width <= 1600; width += 64)
            {
                window.Width = width;
                await Pump(() => true);
                double right = hint.TranslatePoint(new Point(hint.Bounds.Width, 0), window)!.Value.X;
                if (right > width + 0.5)
                {
                    problems.Add($"{width}px: the hint ends at {right:0}");
                }
            }

            Save(window, "selection-hint-1600");
            Assert.True(problems.Count == 0, string.Join("; ", problems));
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Down_to_the_smallest_window_the_toolbar_fits_by_moving_to_icons_and_the_menus()
    {
        // The window can shrink to 400 × 400. Below 1024 px the toolbar goes to icons only and drops what the menus
        // have; at 400 px it still fits without scrolling (it would scroll sideways rather than overlap).
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1024, Height = 720 };
        try
        {
            window.Show();
            await window.OpenPathsAsync([TestFiles.Sample("sample-form.pdf")]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            // A note puts its count in the status bar, which has to fit too.
            EditorViewModel editor = Editor(window);
            editor.AddItems([new NoteItem(ItemId.New(), editor.State.Pages[0].Id, 100, 100, "Check", "Jordan Lee", DateTimeOffset.Now)]);
            var problems = new List<string>();
            for (double width = 1008; width >= 400; width -= 16)
            {
                window.Width = width;
                await Pump(() => true);
                problems.AddRange(ToolbarProblems(window, $"{width}px"));
                problems.AddRange(StatusBarProblems(window, $"{width}px"));
            }

            window.Width = 400;
            window.Height = 400;
            await Pump(() => true);
            Save(window, "toolbar-400x400");
            Assert.True(problems.Count == 0, string.Join("; ", problems));
            ScrollViewer toolbar = window.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Name == "ToolbarScroll");
            Assert.True(toolbar.Extent.Width <= toolbar.Viewport.Width + 0.5, "At 400 px the icon-only toolbar should fit without scrolling.");

            // The view switch, Undo and Redo have gone to the menus, and Save and Export into More.
            EditorView view = window.GetVisualDescendants().OfType<EditorView>().First();
            Control Named(string name) => view.FindControl<Control>(name)!;
            Assert.False(Named("ViewSwitch").IsVisible);
            Assert.False(Named("UndoButton").IsVisible);
            Assert.False(Named("ExportButton").IsVisible);
            Assert.True(Named("MoreExportItem").IsVisible);
            Assert.True(Named("MoreSaveItem").IsVisible);

            // It goes no smaller.
            window.Width = 300;
            window.Height = 300;
            await Pump(() => true);
            Assert.True(window.Bounds.Width >= 400 - 0.5 && window.Bounds.Height >= 400 - 0.5, $"The window shrank to {window.Bounds.Size}.");
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task A_narrow_window_hides_the_Pages_panel_and_a_wide_one_brings_it_back()
    {
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1024, Height = 720 };
        try
        {
            window.Show();
            await window.OpenPathsAsync([TestFiles.Sample("sample-form.pdf")]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            EditorViewModel editor = Editor(window);
            Assert.True(editor.ShowsPagesPanel);

            window.Width = 600;
            await Pump(() => !editor.ShowsPagesPanel);
            window.Width = 1024;
            await Pump(() => editor.ShowsPagesPanel);

            // Hidden by hand first, it stays hidden when the window widens again.
            editor.TogglePagesPanelCommand.Execute(null);
            window.Width = 600;
            await Pump(() => true);
            window.Width = 1024;
            await Pump(() => true);
            Assert.False(editor.ShowsPagesPanel);

            // Shown by hand while narrow (View → Show or hide pages), it stays shown.
            window.Width = 600;
            await Pump(() => true);
            editor.TogglePagesPanelCommand.Execute(null);
            Assert.True(editor.ShowsPagesPanel);
            window.Width = 640;
            await Pump(() => true);
            Assert.True(editor.ShowsPagesPanel);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    /// <summary>Toolbar buttons that run off the window or overlap another, described with this label.</summary>
    /// <summary>The status bar's visible parts never overlap each other or run off the window.</summary>
    private static IEnumerable<string> StatusBarProblems(Window window, string label)
    {
        Control bar = window.GetVisualDescendants().OfType<DockPanel>().First(panel => panel.Name == "StatusBarContent");
        Rect[] parts = [.. bar.GetVisualDescendants().OfType<Control>()
            .Where(control => control is Button or TextBlock or TextBox && control.IsEffectivelyVisible && control.Bounds.Width > 0
                && !control.GetVisualAncestors().OfType<Button>().Any() && !control.GetVisualAncestors().OfType<TextBox>().Any())
            .Select(control => new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size))];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Right > window.Width + 0.5)
            {
                yield return $"{label}: the status bar runs off the window";
            }

            for (int j = i + 1; j < parts.Length; j++)
            {
                Rect overlap = parts[i].Intersect(parts[j]);
                if (overlap.Width > 0.5 && overlap.Height > 0.5)
                {
                    yield return $"{label}: status bar parts at x {parts[i].X:0} and {parts[j].X:0} overlap";
                }
            }
        }
    }

    private static IEnumerable<string> ToolbarProblems(Window window, string label)
    {
        Control toolbar = window.GetVisualDescendants().OfType<Border>().First(border => border.Name == "ToolbarBar");
        // The scroll bar's own arrow buttons aren't toolbar buttons.
        Rect[] buttons = [.. toolbar.GetVisualDescendants().OfType<Button>()
            .Where(control => control.IsEffectivelyVisible && control.Bounds.Width > 0
                && !control.GetVisualAncestors().OfType<Avalonia.Controls.Primitives.ScrollBar>().Any())
            .Select(control => new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size))];
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i].Right > window.Width + 0.5)
            {
                yield return $"{label}: a button runs off the window";
            }

            for (int j = i + 1; j < buttons.Length; j++)
            {
                Rect overlap = buttons[i].Intersect(buttons[j]);
                if (overlap.Width > 0.5 && overlap.Height > 0.5)
                {
                    yield return $"{label}: buttons at x {buttons[i].X:0} and {buttons[j].X:0} overlap";
                }
            }
        }
    }

    [AvaloniaFact]
    public async Task Toolbar_still_fits_after_switching_to_Organise_pages_and_back()
    {
        // Switching modes refits the toolbar without the window changing size, so it must measure the tools that are
        // about to show, not the ones that are going.
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
        window.Show();
        try
        {
            await window.OpenPathsAsync([TestFiles.Sample("sample-form.pdf")]);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            EditorViewModel editor = Editor(window);
            var problems = new List<string>(ToolbarProblems(window, "before switching"));
            editor.ShowOrganiseCommand.Execute(null);
            await Pump(() => true);
            problems.AddRange(ToolbarProblems(window, "organising"));
            editor.ShowEditContentCommand.Execute(null);
            await Pump(() => true);
            problems.AddRange(ToolbarProblems(window, "back to editing"));
            Save(window, "toolbar-after-organise-and-back");
            Assert.True(problems.Count == 0, string.Join("; ", problems));
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    private static void AssertInside(Window window, Button button)
    {
        Point? topLeft = button.TranslatePoint(default, window);
        Point? bottomRight = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window);
        Assert.NotNull(topLeft);
        Assert.NotNull(bottomRight);
        Assert.True(bottomRight.Value.Y <= window.Bounds.Height, $"button bottom {bottomRight.Value.Y:0} is below the window ({window.Bounds.Height:0})");
        Assert.True(topLeft.Value.X >= 0 && bottomRight.Value.X <= window.Bounds.Width,
            $"button runs from x {topLeft.Value.X:0} to {bottomRight.Value.X:0}, outside the window ({window.Bounds.Width:0})");
    }

    private static Button ButtonIn(Control root, string content) =>
        root.GetVisualDescendants().OfType<Button>().First(button => button.IsEffectivelyVisible && Equals(button.Content, content));

    private static Control? DialogOf(MainWindow window) => window.FindControl<ContentControl>("DialogHost")!.Content as Control;
}
