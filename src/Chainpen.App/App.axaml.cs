using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Chainpen.App.Localization;
using Chainpen.App.Platform;
using Chainpen.App.Views;

namespace Chainpen.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        // Avalonia reads the app menu once, straight after Initialize, and puts in "About Avalonia" if there's none,
        // so it has to be set here rather than when the first window opens.
        if (OperatingSystem.IsMacOS())
        {
            NativeMenu.SetMenu(this, MacAppMenu(FrontWindow));
        }

        // A language chosen in Settings applies straight away: every window is rebuilt in it.
        Languages.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(ShowInNewLanguage);
    }

    private void ShowInNewLanguage()
    {
        if (NativeMenu.GetMenu(this) is { } appMenu)
        {
            MenuText.Rename(appMenu);
        }

        foreach (MainWindow window in MainWindow.OpenWindows.ToList())
        {
            window.ShowInNewLanguage();
        }

        MainWindow.ShowSettingsInNewLanguage();
    }

    /// <summary>
    /// The window in front, which About, messages and opened files go to: the active one, else any still open. The
    /// lifetime's MainWindow is the first window ever shown and may have closed.
    /// </summary>
    private MainWindow? FrontWindow()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return null;
        }

        MainWindow[] open = [.. desktop.Windows.OfType<MainWindow>()];
        return open.FirstOrDefault(window => window.IsActive) ?? open.FirstOrDefault();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        CatchUnexpectedErrors();
        KeepPlaceholdersReadable();

        // The appearance follows Settings in every window, straight away (FR-10.1).
        ApplyAppearance(AppSettings.Load().Appearance);
        AppSettings.Changed += changed => Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyAppearance(changed.Appearance));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            // The date format starts as the system's, chosen once so it doesn't change under the person later.
            AppSettings settings = AppSettings.Update(current => current with
            {
                LaunchCount = current.LaunchCount + 1,
                DateFormat = current.DateFormat ?? DateFormats.FromCulture(Languages.SystemRegion),
            });
            bool isFirstLaunch = settings.LaunchCount == 1;

            // Files passed on the command line open straight away (FS-200).
            string[] paths = [.. (desktop.Args ?? []).Where(File.Exists)];
            desktop.MainWindow = new MainWindow(isFirstLaunch, paths);
            _ = ClearOldCopiesAsync(settings.RecoveryDays);

            // Updates: check quietly once the first window is up; before restarting, keep every window's unsaved work.
            AppUpdates.Instance.KeepUnsavedWork = async () =>
            {
                MainWindow[] windows = [.. desktop.Windows.OfType<MainWindow>()];
                bool[] kept = await Task.WhenAll(windows.Select(window => window.KeepForUpdateAsync())).ConfigureAwait(true);
                if (!kept.All(isKept => isKept))
                {
                    return false;
                }

                foreach (MainWindow window in windows)
                {
                    window.MarkKeptForUpdate();
                }

                return true;
            };
            Avalonia.Threading.DispatcherTimer.RunOnce(() => _ = AppUpdates.Instance.CheckAsync(), TimeSpan.FromSeconds(10));

            // Files opened from Finder or Explorer while Chainpen is running ("Open with", FS-705).
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            {
                activatable.Activated += (_, e) =>
                {
                    if (e is not FileActivatedEventArgs files)
                    {
                        return;
                    }

                    string[] opened = [.. files.Files.Select(file => file.TryGetLocalPath()).OfType<string>()];
                    if (FrontWindow() is { } window)
                    {
                        _ = window.OpenPathsAsync(opened);
                    }
                    else
                    {
                        new MainWindow(isFirstLaunch: false, opened).Show();
                    }
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The theme draws a text box's placeholder at half opacity from inside its template, where no style can reach,
    /// which put the muted placeholder colour at about 2.4:1 in light and 3.1:1 in dark. A local value outranks it.
    /// </summary>
    private static void KeepPlaceholdersReadable() =>
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<TextBox>((box, args) =>
        {
            if (args.NameScope.Find<TextBlock>("PART_Placeholder") is { } placeholder)
            {
                placeholder.Opacity = 1;
            }
        });

    /// <summary>
    /// Recovery copies past the kept period (FR-8.12) and print copies from earlier days are removed in the background:
    /// each is a walk through a folder, and the first window shouldn't wait on the disk (or on Windows Defender) for it.
    /// </summary>
    private static async Task ClearOldCopiesAsync(int recoveryDays)
    {
        try
        {
            bool removedRecoveryCopies = await Task.Run(() =>
            {
                Printing.ClearOldCopies(DateTime.UtcNow);
                return RecoveryStore.DeleteOlderThanAtStartUp(TimeSpan.FromDays(recoveryDays), DateTimeOffset.Now);
            }).ConfigureAwait(false);

            if (removedRecoveryCopies)
            {
                // The first window's start screen was filled before the clean-up, and may offer a copy that's gone.
                Avalonia.Threading.Dispatcher.UIThread.Post(MainWindow.RefreshStartScreens);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"Old copies couldn't be cleared. {ex.Message}");
        }
    }

    /// <summary>
    /// The last line of defence: an error nothing else expected is logged and explained instead of closing Chainpen,
    /// so the person can still save. Recovery copies keep running either way. Errors from tasks nobody awaited are
    /// logged too, rather than vanishing.
    /// </summary>
    private void CatchUnexpectedErrors()
    {
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            System.Diagnostics.Trace.TraceError($"Unexpected error: {e.Exception}");
            CrashReports.Record(e.Exception);
            e.Handled = true;
            if (!_isShowingUnexpectedError && FrontWindow() is { } window)
            {
                _isShowingUnexpectedError = true;
                _ = ShowUnexpectedErrorAsync(window);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            System.Diagnostics.Trace.TraceError($"Unexpected error in background work: {e.Exception}");
            CrashReports.Record(e.Exception);
            e.SetObserved();
        };

        // Errors that end the app can't be caught, but they can still be written down first (FS-902).
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception)
            {
                CrashReports.Record(exception);
            }
        };
    }

    private bool _isShowingUnexpectedError;

    private async Task ShowUnexpectedErrorAsync(MainWindow window)
    {
        try
        {
            await window.ShowMessageAsync(
                Strings.Main_SomethingWentWrong,
                Strings.Main_UnexpectedErrorBody).ConfigureAwait(true);
        }
        finally
        {
            _isShowingUnexpectedError = false;
        }
    }

    /// <summary>
    /// The macOS app menu (the one named Chainpen): About, Settings and Check for Updates sit there, as on every Mac app, rather than
    /// Avalonia's default "About Avalonia". macOS adds Services, Hide and Quit itself.
    /// </summary>
    /// <param name="frontWindow">The window About opens over.</param>
    internal static NativeMenu MacAppMenu(Func<MainWindow?> frontWindow)
    {
        var menu = new NativeMenu();
        NativeMenuItem about = MenuText.Item(() => Strings.Menu_AboutChainpen);
        about.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => frontWindow()?.ShowAbout());
        menu.Items.Add(about);
        menu.Items.Add(new NativeMenuItemSeparator());
        NativeMenuItem settings = MenuText.Item(() => Strings.Menu_Settings);
        settings.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(MainWindow.ShowSettings);
        settings.Gesture = new Avalonia.Input.KeyGesture(Avalonia.Input.Key.OemComma, Avalonia.Input.KeyModifiers.Meta);
        menu.Items.Add(settings);
        NativeMenuItem updates = MenuText.Item(() => Strings.Menu_CheckForUpdates);
        updates.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => _ = frontWindow()?.CheckForUpdatesAsync());
        menu.Items.Add(updates);
        return menu;
    }

    /// <summary>The version people see: the release number, without build details.</summary>
    public static string DisplayVersion
    {
        get
        {
            string? version = typeof(App).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion;
            return version?.Split('+')[0] ?? Strings.Main_UnknownVersion;
        }
    }

    /// <summary>Match system, light or dark (FR-10.1). The page is never recoloured (NFR-10).</summary>
    public void ApplyAppearance(AppearanceChoice choice) => RequestedThemeVariant = choice switch
    {
        AppearanceChoice.Light => Avalonia.Styling.ThemeVariant.Light,
        AppearanceChoice.Dark => Avalonia.Styling.ThemeVariant.Dark,
        _ => Avalonia.Styling.ThemeVariant.Default,
    };
}
