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
