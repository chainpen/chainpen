using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(Chainpen.App.Tests.TestAppBuilder))]

// One test class at a time: they share the app's settings file, recovery folder and theme, so one class resetting the
// appearance could undo another's dark mode mid-test. The UI tests queue on one UI thread anyway.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Chainpen.App.Tests;

/// <summary>Runs the real app with Skia rendering but no window system, so frames can be captured.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        // Settings, recent files and recovery copies go to a folder of the test run's own, never the person's.
        Platform.AppSettings.FolderOverride = Path.Combine(Path.GetTempPath(), "chainpen-tests", "app-data-" + Environment.ProcessId);

        // Scanned pages are read only in tests that give the editor a recogniser of their own.
        ViewModels.EditorViewModel.Recogniser = () => null;
        ViewModels.EditorViewModel.IsSavingPower = () => false;

        // Tests check English wording, whatever language the computer running them uses.
        Localization.Languages.Apply("en");
        return AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }
}
