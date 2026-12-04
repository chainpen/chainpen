using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Chainpen.App.ViewModels;
using Chainpen.App.Views;
using static Chainpen.App.Tests.UiTest;

namespace Chainpen.App.Tests;

/// <summary>
/// File › Open recent in the menu bar inside the window, as on Windows and Linux. Its submenu was only filled when the
/// macOS menu bar raised Opening, so there it stayed empty and couldn't be opened.
/// </summary>
public sealed class RecentMenuTests
{
    [AvaloniaFact]
    public async Task Open_recent_in_the_window_menu_lists_recent_files_and_opens_one_by_keyboard()
    {
        string older = TestFiles.Sample("sample-form.pdf"), newer = TestFiles.Sample("four-pages.pdf"), added = TestFiles.Sample("form-fields.pdf");
        Platform.AppSettings.Update(settings => (settings with { RecentFiles = [] }).WithRecent(newer, DateTimeOffset.Now));

        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
        try
        {
            // The in-window menu bar is how Windows and Linux show the menus; macOS hides it for the system one.
            window.FindControl<NativeMenuBar>("MenuBar")!.IsVisible = true;
            window.Show();
            await Pump(() => window.GetVisualDescendants().OfType<MenuItem>().Any());

            // A file opened after the window was, here or in another window, joins the list straight away.
            NativeMenu recentFiles = NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().First(item => item.Header == "File")
                .Menu!.Items.OfType<NativeMenuItem>().First(item => item.Header == "Open recent").Menu!;
            Assert.Equal(["four-pages.pdf"], recentFiles.Items.OfType<NativeMenuItem>().Select(item => item.Header));
            Platform.AppSettings.Update(settings => settings.WithRecent(added, DateTimeOffset.Now));
            await Pump(() => recentFiles.Items.Count == 2);
            Platform.AppSettings.Update(settings => (settings with { RecentFiles = [] }).WithRecent(older, DateTimeOffset.Now.AddMinutes(-5)).WithRecent(newer, DateTimeOffset.Now));
            await Pump(() => recentFiles.Items.OfType<NativeMenuItem>().Select(item => item.Header).SequenceEqual(["four-pages.pdf", "sample-form.pdf"]));

            // Alt, then Down: File opens with its first item, Open…, highlighted.
            Press(window, Key.LeftAlt);
            Press(window, Key.Down);
            MenuItem file = window.GetVisualDescendants().OfType<MenuItem>().First(item => Equals(item.Header, "File"));
            await Pump(() => file.IsSubMenuOpen);

            MenuItem recent = file.GetLogicalDescendants().OfType<MenuItem>().First(item => Equals(item.Header, "Open recent"));
            Assert.True(recent.HasSubMenu);
            Assert.Equal(["four-pages.pdf", "sample-form.pdf"], RecentHeaders(recent));
            Assert.Equal("Open recent", Name(recent));

            // Down to Open recent, Right into it: the newest file is highlighted, with its name as its accessible name.
            Press(window, Key.Down);
            await Pump(() => recent.IsSelected);
            Press(window, Key.Right);
            await Pump(() => recent.IsSubMenuOpen);
            await Pump(() => Shown(recent).Count == 2);
            MenuItem first = Shown(recent)[0];
            await Pump(() => first.IsSelected);
            Assert.Equal("four-pages.pdf", Name(first));
            Assert.Equal(newer, ToolTip.GetTip(first));

            // Enter opens it.
            Press(window, Key.Enter);
            await Pump(() => window.DataContext is MainWindowViewModel { Editor: { IsLoading: false } });
            Assert.Equal("four-pages.pdf", Editor(window).Title);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    [AvaloniaFact]
    public async Task Open_recent_says_when_there_is_nothing_yet()
    {
        Platform.AppSettings.Update(settings => settings with { RecentFiles = [] });
        var window = new MainWindow(isFirstLaunch: false, []) { Width = 1280, Height = 860 };
        try
        {
            window.FindControl<NativeMenuBar>("MenuBar")!.IsVisible = true;
            window.Show();
            await Pump(() => window.GetVisualDescendants().OfType<MenuItem>().Any());
            MenuItem file = window.GetVisualDescendants().OfType<MenuItem>().First(item => Equals(item.Header, "File"));
            file.Open();
            await Pump(() => file.IsSubMenuOpen);
            MenuItem recent = file.GetLogicalDescendants().OfType<MenuItem>().First(item => Equals(item.Header, "Open recent"));
            Assert.True(recent.HasSubMenu);
            NativeMenuItem none = Assert.Single(recent.Items.OfType<NativeMenuItem>());
            Assert.Equal("No recent documents", none.Header);
            Assert.False(none.IsEnabled);
        }
        finally
        {
            window.CloseWithoutAsking();
        }
    }

    // The in-window menu shows the NativeMenu's items, and makes their MenuItems only while the submenu is open.
    private static List<object?> RecentHeaders(MenuItem recent) =>
        [.. recent.Items.OfType<NativeMenuItem>().Select(item => (object?)item.Header)];

    private static List<MenuItem> Shown(MenuItem recent) => [.. recent.GetRealizedContainers().OfType<MenuItem>()];

    private static string? Name(Control control) => ControlAutomationPeer.CreatePeerForElement(control).GetName();

    private static void Press(Window window, Key key)
    {
        window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
    }
}
