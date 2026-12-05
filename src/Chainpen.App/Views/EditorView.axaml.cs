using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Chainpen.App.Localization;
using Chainpen.App.ViewModels;

namespace Chainpen.App.Views;

public partial class EditorView : UserControl
{
    private EditorViewModel? _editor;
    private int? _insertGap;

    /// <summary>How long the undo toast stays at least (FS-707); it waits longer while it has the pointer or focus.</summary>
    public static readonly TimeSpan ToastTime = TimeSpan.FromSeconds(10);

    private readonly Avalonia.Threading.DispatcherTimer _toastTimer = new() { Interval = ToastTime };

    public EditorView()
    {
        InitializeComponent();
        TitleBar.ActsAsTitleBar(TitleStrip);
        TitleBar.KeepClearOfMenus(TitleStrip.Child!);
        AttachPagesPanelResizer();
        ShareButton.IsVisible = Platform.ShareSheet.IsAvailable;
        ShowToolLetters(ToolKeys.IsOn);
        AttachedToVisualTree += (_, _) => Platform.AppSettings.Changed += OnSettingsChanged;
        DetachedFromVisualTree += (_, _) => Platform.AppSettings.Changed -= OnSettingsChanged;
        _toastTimer.Tick += (_, _) =>
        {
            // Someone reaching for Undo, or tabbed onto it, keeps it open; it goes once they've moved on.
            if (Toast.IsPointerOver || Toast.IsKeyboardFocusWithin)
            {
                return;
            }

            _toastTimer.Stop();
            _editor?.DismissNoticeCommand.Execute(null);
        };
        AttachPageList(PageList);
        AttachPageList(OrganiseList);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        DragDrop.SetAllowDrop(this, true);

        // In a window too narrow for the whole toolbar it scrolls, so a button reached by Tab is scrolled into view.
        ToolbarScroll.AddHandler(GotFocusEvent, (_, args) => (args.Source as Control)?.BringIntoView());
        SizeChanged += (_, args) =>
        {
            CollapseToolbar(args.NewSize.Width);
            _editor?.SetWindowNarrow(args.NewSize.Width < NarrowWidth);
            PlaceNotesPanel(args.NewSize.Width, args.NewSize.Height);
            CollapseStatusBar(args.NewSize.Width);
            PlaceGuideArrow();
        };
    }

    private Button? _guideArrowTarget;

    /// <summary>Restarts the arrow's bounce (a style animation on the <c>bouncing</c> class) as it arrives at a button.</summary>
    private void BounceGuideArrow()
    {
        GuideArrow.Classes.Remove("bouncing");
        if (Platform.ReducedMotion.IsOn)
        {
            // The arrow still points, it just doesn't move.
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() => GuideArrow.Classes.Add("bouncing"), Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// Points the practice guide's arrow up at the button it wants next, once that button's been laid out. Hidden when
    /// there's no guide, or several buttons are lit (the nudge).
    /// </summary>
    private void PlaceGuideArrow() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                Button[] lit = _editor is { IsGuiding: true }
                    ? [.. ToolbarBar.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("guided") && button.IsEffectivelyVisible)]
                    : [];
                if (lit is [Button target] && target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height), GuideArrowLayer) is { } tip)
                {
                    Avalonia.Controls.Canvas.SetLeft(GuideArrow, tip.X - 11);
                    Avalonia.Controls.Canvas.SetTop(GuideArrow, tip.Y + 3);
                    GuideArrow.IsVisible = true;
                    if (!ReferenceEquals(target, _guideArrowTarget))
                    {
                        _guideArrowTarget = target;
                        BounceGuideArrow();
                    }
                }
                else
                {
                    GuideArrow.IsVisible = false;
                    _guideArrowTarget = null;
                    GuideArrow.Classes.Remove("bouncing");
                }
            },
            Avalonia.Threading.DispatcherPriority.Background);

    /// <summary>The last stage of <see cref="ApplyCollapse"/>, with everything collapsed for the smallest window.</summary>
    private const int MostCollapsed = 10;

    /// <summary>Below this width the Pages panel hides, so the page keeps at least about 500 px beside a default panel.</summary>
    private const double NarrowWidth = 720;

    /// <summary>Room kept free at the end of the toolbar, so it never looks crammed just before the next stage.</summary>
    private const double ToolbarSlack = 8;

    /// <summary>Files dropped on "Add to this document" or between pages: (paths, insert position or null for the end).</summary>
    public event Action<IReadOnlyList<string>, int?>? AddFilesRequested;

    /// <summary>Files dropped on "Open in a new window".</summary>
    public event Action<IReadOnlyList<string>>? NewWindowRequested;

    /// <summary>The Pages panel's Add button.</summary>
    public event EventHandler? AddPagesRequested;

    /// <summary>For a view rebuilt over an open document: keep its zoom rather than fitting the width.</summary>
    public void KeepZoom() => Canvas.KeepZoom();

    /// <summary>Scrolls the page with this index into view.</summary>
    public void ShowPage(int index) => Canvas.ScrollToPage(index);

    public void ZoomIn() => Canvas.ZoomStep(+1);

    public void ZoomOut() => Canvas.ZoomStep(-1);

    public void FitWidth() => Canvas.FitWidth();

    /// <summary>
    /// Narrower windows collapse the toolbar in the stages of <see cref="ApplyCollapse"/> (S3), as far as it takes to fit
    /// the labels in the interface's language. Nothing may overlap at any width down to the smallest window.
    /// Tick, Text and Sign always keep their labels (NFR-11).
    /// </summary>
    private void CollapseToolbar(double width)
    {
        // Measured rather than at fixed widths, so it suits every language: German labels collapse sooner, Japanese
        // ones later. Each stage collapses a little more until the toolbar fits.
        if (width <= 0 || ToolbarContent is not { } content)
        {
            return;
        }

        for (int stage = 0; stage <= MostCollapsed; stage++)
        {
            ApplyCollapse(stage);

            // Showing or hiding a label only marks the label itself for measuring; the panels around it would answer
            // from their last measurement, so they're all measured afresh.
            foreach (Layoutable layoutable in content.GetVisualDescendants().OfType<Layoutable>().Prepend(content))
            {
                layoutable.InvalidateMeasure();
            }

            content.Measure(Size.Infinity);
            if (content.DesiredSize.Width + ToolbarBar.Padding.Left + ToolbarBar.Padding.Right + ToolbarSlack <= width)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Stage 1: the Edit content / Organise pages switch shows icons and Export is shortened. 2: Select, Rotate left and
    /// Rotate right become icons and Keyboard shortcuts goes (it's in the Help menu). 3: Cross and Date become icons
    /// and Shapes and Draw move into More. 4: Date joins them in More, so Sign's arrow fits. 5: Initials, More and Save
    /// become icons (they keep their accessible names), and Undo and Redo go (Edit menu, Mod+Z). 6: Text, Tick, Sign
    /// and Note lose their labels; Export keeps its. 7: the Edit content / Organise pages switch goes (View menu).
    /// 8: Export's label goes last. 9: Save, Save as and Export final copy move into More. 10: Cross moves into More
    /// too, so the Note tool still fits (N1). Narrower, it scrolls.
    /// </summary>
    private void ApplyCollapse(int stage)
    {
        bool isCompact = stage >= 1;
        ExportLabel.Text = isCompact ? Strings.Editor_Export : Strings.Editor_ExportFinalCopy;
        EditContentLabel.IsVisible = !isCompact;
        OrganiseLabel.IsVisible = !isCompact;

        // A style hides every "collapsible" label, including ones in bars that haven't been shown yet. The toolbar's own
        // are also set here, so measuring sees them straight away.
        Classes.Set("iconsOnly", stage >= 2);
        Classes.Set("iconsOnlyLate", stage >= 3);
        foreach (TextBlock label in ToolbarBar.GetLogicalDescendants().OfType<TextBlock>())
        {
            if (label.Classes.Contains("collapsible"))
            {
                label.IsVisible = stage < 2;
            }
            else if (label.Classes.Contains("collapsibleLate"))
            {
                label.IsVisible = stage < 3;
            }
            else if (label.Classes.Contains("collapsibleLast"))
            {
                label.IsVisible = stage < 6;
            }
        }

        ShortcutsButton.IsVisible = stage < 2;

        bool usesMoreMenu = stage >= 3;
        ShapesButton.IsVisible = !usesMoreMenu;
        DrawButton.IsVisible = !usesMoreMenu;
        MoreButton.IsVisible = usesMoreMenu;

        bool isLeastRoom = stage >= 5;
        InitialsLabel.IsVisible = !isLeastRoom;
        MoreLabel.IsVisible = !isLeastRoom;
        SaveLabel.IsVisible = !isLeastRoom;

        // Undo and Redo go early (Edit menu, Mod+Z): Export, the step people came to take, keeps its label longest.
        UndoButton.IsVisible = stage < 5;
        RedoButton.IsVisible = stage < 5;

        // Then every label goes, Text, Tick, Sign and Note too; Export's goes last of all, at stage 8.
        ExportLabel.IsVisible = stage < 8;

        bool isDateInMore = stage >= 4;
        DateButton.IsVisible = !isDateInMore;
        MoreDateItem.IsVisible = isDateInMore;

        // Find goes there too, so More doesn't run into Undo; Mod+F and Edit → Find… work at every width.
        FindButton.IsVisible = !isDateInMore;
        MoreFindItem.IsVisible = isDateInMore;

        // Below that, controls the menus already have go before the toolbar has to scroll: View → Edit content and
        // Organise pages, then Edit → Undo and Redo (and their shortcuts).
        ViewSwitch.IsVisible = stage < 7;

        // Last, Save and Export move into More (they're in the File menu too, with Mod+S and Mod+E).
        bool isFileInMore = stage >= 9;
        SaveGroup.IsVisible = !isFileInMore;
        FileSeparator.IsVisible = !isFileInMore;
        ExportButton.IsVisible = !isFileInMore;
        MoreFileSeparator.IsVisible = isFileInMore;
        MoreSaveItem.IsVisible = isFileInMore;
        MoreSaveAsItem.IsVisible = isFileInMore;
        MoreExportItem.IsVisible = isFileInMore;

        // N1: at the very narrowest, Cross joins More so the Note tool keeps its place beside Text, Tick and Sign.
        bool isCrossInMore = stage >= 10;
        CrossButton.IsVisible = !isCrossInMore;
        MoreCrossItem.IsVisible = isCrossInMore;
        MoreCrossSeparator.IsVisible = isCrossInMore;
    }

    private readonly Dictionary<Control, (string Plain, string Letter)> _toolTips = [];

    private void OnSettingsChanged(Platform.AppSettings settings) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowToolLetters(settings.UseSingleKeyTools));

    /// <summary>
    /// Tool tooltips name the tool's letter, "(X)", only while single-letter tools are on (UX review 9): off, as they
    /// are by default, the letter would do nothing.
    /// </summary>
    private void ShowToolLetters(bool isOn)
    {
        if (_toolTips.Count == 0)
        {
            foreach (Control control in Tools.GetLogicalDescendants().OfType<Button>())
            {
                if (ToolTip.GetTip(control) is string tip && System.Text.RegularExpressions.Regex.Match(tip, @" \([A-Z]\)$") is { Success: true } letter)
                {
                    _toolTips[control] = (tip[..letter.Index], letter.Value);
                }
            }
        }

        foreach ((Control control, (string plain, string letter)) in _toolTips)
        {
            ToolTip.SetTip(control, isOn ? plain + letter : plain);
        }
    }

    /// <summary>
    /// F6 (FS-708): moves focus to the next area — toolbar, page list, page, status bar — skipping hidden ones.
    /// </summary>
    public void FocusNextArea(bool backwards)
    {
        Control?[] areas =
        [
            Tools.IsEffectivelyVisible ? Tools.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsEffectivelyVisible) : EditContentSwitch,
            OrganiseList.IsEffectivelyVisible ? OrganiseList : PagesPanel.IsEffectivelyVisible ? PageList : null,
            Scroller.IsEffectivelyVisible ? Scroller : null,
            NotesPanel.IsEffectivelyVisible ? (NotesList.ItemCount > 0 ? NotesList : ShowOpenNotes) : null,
            PageBox.IsEffectivelyVisible ? PageBox : null,
        ];
        Control[] visible = [.. areas.OfType<Control>()];
        if (visible.Length == 0)
        {
            return;
        }

        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        int current = Array.FindIndex(visible, area => focused is Visual visual && (ReferenceEquals(area, visual) || area.IsVisualAncestorOf(visual)));
        int next = current < 0 ? 0 : (current + (backwards ? visible.Length - 1 : 1)) % visible.Length;
        Control target = visible[next];
        if (target is ListBox list)
        {
            // Land on the selected or current page, as arrow keys then move from there.
            int index = list.SelectedIndex >= 0 ? list.SelectedIndex : ReferenceEquals(list, NotesList) ? 0 : _editor?.CurrentPageIndex ?? 0;
            if (list.ContainerFromIndex(index) is Control container)
            {
                container.Focus(NavigationMethod.Tab);
                return;
            }
        }

        target.Focus(NavigationMethod.Tab);
    }

    /// <summary>Whether keyboard focus is on the page view (not the toolbar, bar or page list).</summary>
    public bool IsPageFocused(IInputElement? focused) =>
        focused is Visual visual && (ReferenceEquals(visual, Scroller) || Scroller.IsVisualAncestorOf(visual));

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not EditorViewModel editor || ReferenceEquals(editor, _editor))
        {
            return;
        }

        _editor = editor;
        Canvas.DamagedCardFactory = page => new DamagedPageCard(editor) { DataContext = page };
        Canvas.Attach(editor, Scroller);
        AttachNotes(editor);
        editor.PropertyChanged += OnEditorPropertyChanged;
        editor.FindFocusRequested += OnFindFocusRequested;
        editor.FindClosed += OnFindClosed;
        editor.PageSelectionChanged += SyncListSelection;
        editor.PagesChanged += SyncListSelection;
        if (Bounds.Width > 0)
        {
            editor.SetWindowNarrow(Bounds.Width < NarrowWidth);
        }
    }

    /// <summary>
    /// Stops following the document, for a view that's being replaced while the document stays open (a new document,
    /// or the interface rebuilt in another language). Otherwise the old view would keep handling its events, and its
    /// toast timer would close a toast the new view is showing.
    /// </summary>
    public void Detach()
    {
        if (_editor is not { } editor)
        {
            return;
        }

        editor.PropertyChanged -= OnEditorPropertyChanged;
        editor.FindFocusRequested -= OnFindFocusRequested;
        editor.FindClosed -= OnFindClosed;
        editor.PageSelectionChanged -= SyncListSelection;
        editor.PagesChanged -= SyncListSelection;
        Canvas.NoteBubbleChanged -= OnNoteBubbleChanged;
        Canvas.Detach();
        _toastTimer.Stop();
        _editor = null;
    }

    private void OnFindFocusRequested()
    {
        FindBox.Focus(NavigationMethod.Tab);
        FindBox.SelectAll();
    }

    private void OnFindClosed()
    {
        // Focus was in the find bar, which has gone: back to the page, where it was before.
        if (FindBar.IsKeyboardFocusWithin || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null)
        {
            Scroller.Focus(NavigationMethod.Tab);
        }
    }

    private void OnEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_editor is not { } editor)
        {
            return;
        }

        // The Notes panel takes room from the page: once the page has its new width, the open note's pin is brought back
        // into view so the panel never covers it.
        // The status bar gains or loses the notes count, or the loading bar: fit it again.
        if (args.PropertyName is nameof(EditorViewModel.HasNotes) or nameof(EditorViewModel.IsLoading) or nameof(EditorViewModel.ZoomText))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => CollapseStatusBar(Bounds.Width), Avalonia.Threading.DispatcherPriority.Loaded);
        }

        if (args.PropertyName == nameof(EditorViewModel.ShowsNotesPanel) && editor.IsNoteOpen)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(editor.ShowOpenNote, Avalonia.Threading.DispatcherPriority.Background);
        }

        if (args.PropertyName == nameof(EditorViewModel.CurrentPageIndex) && editor.CurrentPageIndex < editor.Pages.Count)
        {
            PageList.ScrollIntoView(editor.CurrentPageIndex);
        }

        // Organise pages has a different toolbar, so it's fitted again. Going in, it's fitted while the editing tools are
        // still showing, so it collapses as far as they need and the mode switch keeps its shape either way. Coming
        // back, it waits until they show again: measured now, it would see Organise's shorter toolbar and leave every
        // label showing, overlapping.
        if (args.PropertyName == nameof(EditorViewModel.IsOrganising))
        {
            if (editor.IsOrganising)
            {
                CollapseToolbar(Bounds.Width);
            }
            else
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => CollapseToolbar(Bounds.Width), Avalonia.Threading.DispatcherPriority.Loaded);
            }
        }

        // Switching to Organise pages hides the tools, so the arrow moves or goes with them.
        if (args.PropertyName is nameof(EditorViewModel.IsGuiding) or nameof(EditorViewModel.IsOrganising) or nameof(EditorViewModel.GuideLightsTick)
            or nameof(EditorViewModel.GuideLightsText) or nameof(EditorViewModel.GuideLightsSign) or nameof(EditorViewModel.GuideLightsExport))
        {
            PlaceGuideArrow();
        }

        if (args.PropertyName == nameof(EditorViewModel.Notice))
        {
            _toastTimer.Stop();
            if (editor.HasToast)
            {
                _toastTimer.Start();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Scroller.Focus();
    }


    /// <summary>Share… on the export notice (FS-613): the system's share sheet, next to the button.</summary>
    private void OnShare(object? sender, RoutedEventArgs e)
    {
        if (_editor?.Exported is { } exported && sender is Control button)
        {
            Platform.ShareSheet.Show(exported.Path, button);
        }
    }

    private void OnCloseSaveMenu(object? sender, RoutedEventArgs e) => SaveMenuButton.Flyout?.Hide();

    private void OnAddPages(object? sender, RoutedEventArgs e) => AddPagesRequested?.Invoke(this, EventArgs.Empty);

    private void OnZoomIn(object? sender, RoutedEventArgs e) => ZoomIn();

    private void OnZoomOut(object? sender, RoutedEventArgs e) => ZoomOut();

    private void OnFitWidth(object? sender, RoutedEventArgs e) => FitWidth();

    private void OnPageBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            GoToTypedPage();
            Scroller.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PageBox.Text = _editor?.CurrentPageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Scroller.Focus();
            e.Handled = true;
        }
    }

    /// <summary>In the find box: Return for the next match, Shift+Return for the previous one, Esc to close (F1).</summary>
    private void OnFindBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (_editor is null)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? _editor.PreviousMatchCommand : _editor.NextMatchCommand).Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _editor.CloseFindCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPageBoxLostFocus(object? sender, RoutedEventArgs e) =>
        PageBox.Text = _editor?.CurrentPageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void GoToTypedPage()
    {
        if (_editor is not null && int.TryParse(PageBox.Text, out int number))
        {
            _editor.GoToPageCommand.Execute(number);
        }
    }

    // ----- Dropping files (E9) -----

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Copy;
        if (_editor is { IsOrganising: true })
        {
            // Organise pages: files go between the pages where they're dropped (🎨 4).
            _insertGap = GridGapAt(e.GetPosition(OrganiseList));
            ShowGridMarker(_insertGap);
            AddTarget.Classes.Set("active", true);
            NewWindowTarget.Classes.Set("active", false);
            return;
        }

        DropOverlay.IsVisible = true;
        DropCaption.Text = Strings.Editor_WhereYouLetGoDecides;
        Canvas.Opacity = 0.5;

        bool isOverPages = PagesPanel.IsVisible && PagesPanel.Bounds.Contains(e.GetPosition(PagesPanel.Parent as Visual ?? this));
        _insertGap = isOverPages ? GapAt(e.GetPosition(PageList)) : null;
        ShowInsertMarker(_insertGap);

        bool isOverAdd = !isOverPages && e.GetPosition(DropOverlay).X < DropOverlay.Bounds.Width / 2;
        AddTarget.Classes.Set("active", isOverAdd || isOverPages);
        NewWindowTarget.Classes.Set("active", !isOverAdd && !isOverPages);
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => EndDrag();

    private void OnDrop(object? sender, DragEventArgs e)
    {
        bool addsHere = AddTarget.Classes.Contains("active");
        int? gap = _insertGap;
        EndDrag();
        string[] paths = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(item => item.TryGetLocalPath()).OfType<string>()];
        if (paths.Length == 0)
        {
            return;
        }

        if (addsHere)
        {
            AddFilesRequested?.Invoke(paths, gap);
        }
        else
        {
            NewWindowRequested?.Invoke(paths);
        }
    }

    private void EndDrag()
    {
        ShowGridMarker(null);
        DropOverlay.IsVisible = false;
        Canvas.Opacity = 1;
        ShowInsertMarker(null);
        _insertGap = null;
    }

    /// <summary>The gap between thumbnails nearest the pointer: 0 is before page 1.</summary>
    private int GapAt(Point inList)
    {
        if (_editor is null)
        {
            return 0;
        }

        int gap = _editor.Pages.Count;
        for (int i = 0; i < _editor.Pages.Count; i++)
        {
            if (PageList.ContainerFromIndex(i) is not Control container)
            {
                continue;
            }

            Point? topLeft = container.TranslatePoint(default, PageList);
            if (topLeft is { } top && inList.Y < top.Y + (container.Bounds.Height / 2))
            {
                gap = i;
                break;
            }
        }

        return gap;
    }

    private void ShowInsertMarker(int? gap)
    {
        if (gap is not int index || _editor is null)
        {
            InsertMarker.IsVisible = false;
            return;
        }

        double y = 0;
        Control? container = index < _editor.Pages.Count
            ? PageList.ContainerFromIndex(index) as Control
            : PageList.ContainerFromIndex(_editor.Pages.Count - 1) as Control;
        if (container?.TranslatePoint(default, PageList) is { } point)
        {
            y = index < _editor.Pages.Count ? point.Y - 9 : point.Y + container.Bounds.Height - 9;
        }

        Avalonia.Controls.Canvas.SetLeft(InsertMarker, (PageList.Bounds.Width - InsertMarker.Width) / 2);
        Avalonia.Controls.Canvas.SetTop(InsertMarker, Math.Max(0, y));
        InsertMarker.IsVisible = true;
    }

    // ----- Pages panel width -----

    // The space beside a thumbnail in the panel (its default 196 less the 116 thumbnail), and a page's proportions.
    private const double PanelAroundThumb = 80;
    private const double ThumbRatio = 150.0 / 116;
    private const double ResizeStep = 16;

    private bool _isResizingPanel;

    /// <summary>
    /// The pages panel can be made wider or narrower from its right edge, by dragging or with the arrow keys once the
    /// edge has focus; a double-click goes back to the standard width. The width is remembered, and thumbnails follow it.
    /// </summary>
    private void AttachPagesPanelResizer()
    {
        SetPagesPanelWidth(Platform.AppSettings.Load().PagesPanelWidth);
        PagesPanelResizer.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(PagesPanelResizer).Properties.IsLeftButtonPressed)
            {
                return;
            }

            if (e.ClickCount == 2)
            {
                SetPagesPanelWidth(Platform.AppSettings.DefaultPagesPanelWidth);
                RememberPagesPanelWidth();
            }
            else
            {
                _isResizingPanel = true;
                e.Pointer.Capture(PagesPanelResizer);
            }

            e.Handled = true;
        };
        PagesPanelResizer.PointerMoved += (_, e) =>
        {
            if (_isResizingPanel && PagesPanel.Parent is Visual row)
            {
                SetPagesPanelWidth(e.GetPosition(row).X);
            }
        };
        PagesPanelResizer.PointerReleased += (_, e) =>
        {
            if (_isResizingPanel)
            {
                _isResizingPanel = false;
                e.Pointer.Capture(null);
                RememberPagesPanelWidth();
            }
        };
        PagesPanelResizer.KeyDown += (_, e) =>
        {
            double step = e.Key switch { Key.Left => -ResizeStep, Key.Right => ResizeStep, _ => 0 };
            if (step != 0)
            {
                SetPagesPanelWidth(PagesPanel.Width + step);
                RememberPagesPanelWidth();
                e.Handled = true;
            }
        };
    }

    private void SetPagesPanelWidth(double width)
    {
        width = Math.Clamp(Math.Round(width), Platform.AppSettings.MinPagesPanelWidth, Platform.AppSettings.MaxPagesPanelWidth);
        PagesPanel.Width = width;
        double thumb = width - PanelAroundThumb;
        Resources["PagesThumbWidth"] = thumb;
        Resources["PagesThumbHeight"] = Math.Round(thumb * ThumbRatio);
        InsertMarker.Width = thumb + 16;
        Avalonia.Automation.AutomationProperties.SetHelpText(PagesPanelResizer, Text.Format(Strings.Editor_PagesPanelWidthHelp, width));
    }

    /// <summary>View → Reset layout: the pages panel back at its standard width and shown, and the page fitted to the width.</summary>
    public void ResetLayout()
    {
        SetPagesPanelWidth(Platform.AppSettings.DefaultPagesPanelWidth);
        RememberPagesPanelWidth();
        if (DataContext is EditorViewModel { IsPagesPanelVisible: false } editor)
        {
            editor.IsPagesPanelVisible = true;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(FitWidth, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void RememberPagesPanelWidth()
    {
        double width = PagesPanel.Width;
        Platform.AppSettings.Update(settings => settings with { PagesPanelWidth = width });
    }

    /// <summary>"Copy its words" (FS-954, A6): another app's sticky note or text box, as plain text.</summary>
    private async void OnCopyCommentWords(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not EditorViewModel { SelectedCommentWords: { Length: > 0 } words } || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        var item = new Avalonia.Input.DataTransferItem();
        item.SetText(words);
        var transfer = new Avalonia.Input.DataTransfer();
        transfer.Add(item);
        await clipboard.SetDataAsync(transfer).ConfigureAwait(true);
    }

    // ----- Notes (N2–N10) -----

    private NoteBubble? _bubble;

    private void AttachNotes(EditorViewModel editor)
    {
        _bubble ??= new NoteBubble { IsVisible = false };
        _bubble.FinishedWriting -= OnNoteFinished;
        _bubble.FinishedWriting += OnNoteFinished;
        Canvas.NoteBubble = _bubble;
        Canvas.NoteBubbleChanged -= OnNoteBubbleChanged;
        Canvas.NoteBubbleChanged += OnNoteBubbleChanged;
        NotesList.RemoveHandler(KeyDownEvent, OnNotesListKey);
        NotesList.AddHandler(KeyDownEvent, OnNotesListKey, RoutingStrategies.Tunnel);
        NotesList.Tapped -= OnNotesListTapped;
        NotesList.Tapped += OnNotesListTapped;
        OnNoteBubbleChanged();
    }

    private void OnNoteBubbleChanged()
    {
        if (_editor is not { } editor || _bubble is null)
        {
            return;
        }

        bool hadFocus = _bubble.IsKeyboardFocusWithin;
        bool wasOpen = _bubble.Note is not null;
        // Opened from the Notes panel, focus stays in the list, so the arrow keys keep moving through it.
        _bubble.TakesFocus = editor.FocusesOpenNote && !NotesPanel.IsKeyboardFocusWithin;
        _bubble.Show(editor);
        Canvas.InvalidateMeasure();
        if (wasOpen && editor.OpenNote is null && hadFocus)
        {
            // Esc or a click elsewhere: back to the page, the pin selected (N0).
            Scroller.Focus(NavigationMethod.Tab);
        }
    }

    private void OnNoteFinished() => Scroller.Focus(NavigationMethod.Tab);

    /// <summary>Enter or Space on an entry opens its note; the page scrolls to it (N4).</summary>
    private void OnNotesListKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space && NotesList.SelectedItem is NoteEntry entry)
        {
            OpenFromList(entry);
            e.Handled = true;
        }
    }

    /// <summary>Opens an entry's note; the list is rebuilt to mark it, so focus goes back to that entry.</summary>
    private void OpenFromList(NoteEntry entry)
    {
        _editor?.OpenNoteItem(entry.Id);
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                int index = _editor?.NoteEntries.ToList().FindIndex(each => each.Id == entry.Id) ?? -1;
                if (index >= 0)
                {
                    NotesList.SelectedIndex = index;
                    (NotesList.ContainerFromIndex(index) as Control)?.Focus(NavigationMethod.Tab);
                }
            },
            Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void OnNotesListTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (NotesList.SelectedItem is NoteEntry entry)
        {
            OpenFromList(entry);
        }
    }

    /// <summary>
    /// N10: when the window is too narrow for the page and the panel side by side, the panel covers the page.
    /// </summary>
    private void PlaceNotesPanel(double width, double height)
    {
        bool covers = width < NarrowWidth;

        // N10: in a short window the open note's sheet has ‹ and ›, so the panel's own Previous and Next go and the
        // list gets the room.
        NotesPanelFooter.IsVisible = height >= ShortHeight && !covers;
        Grid.SetColumn(NotesPanel, covers ? 0 : 2);
        Grid.SetColumnSpan(NotesPanel, covers ? 3 : 1);
        NotesPanel.Width = covers ? double.NaN : 320;
        NotesPanel.BorderThickness = covers ? new Thickness(0) : new Thickness(1, 0, 0, 0);
    }

    /// <summary>Shorter than this, the Notes panel drops its Previous and Next (N10).</summary>
    private const double ShortHeight = 560;

    /// <summary>
    /// Narrow windows collapse the status bar before anything in it overlaps: the zoom percentage goes first, then
    /// "of N" pages, then Fit width, then the notes count keeps only its icon (it keeps its accessible name).
    /// </summary>
    private void CollapseStatusBar(double width)
    {
        if (width <= 0)
        {
            return;
        }

        for (int stage = 0; stage <= 4; stage++)
        {
            ZoomPercent.IsVisible = stage < 1;
            PageCountText.IsVisible = stage < 2;
            FitWidthButton.IsVisible = stage < 3;
            NotesStatusText.IsVisible = stage < 4;
            foreach (Layoutable layoutable in StatusBarContent.GetVisualDescendants().OfType<Layoutable>().Prepend(StatusBarContent))
            {
                layoutable.InvalidateMeasure();
            }

            StatusBarContent.Measure(Size.Infinity);
            if (StatusBarContent.DesiredSize.Width + StatusBar.Padding.Left + StatusBar.Padding.Right <= width)
            {
                return;
            }
        }
    }
}
