using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Ember.Core;
using Ember.Services;
using Ember.UI;

namespace Ember;

public partial class App : Application
{
    private readonly List<MainWindow> _windows = new();
    private SingleInstance? _instance;

    // Crash-loop guard: if errors keep coming, continuing is worse than closing.
    private readonly Queue<DateTime> _recentErrors = new();
    private const int MaxErrorsPerMinute = 5;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Fatal unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Warn("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);

        // From Apps & features. Runs before the single-instance handoff so it isn't forwarded to a running Ember.
        if (e.Args.Contains(InstallInfo.UninstallFlag, StringComparer.OrdinalIgnoreCase))
        {
            Uninstaller.Run();
            Shutdown();
            return;
        }

        // A second launch (e.g. a link clicked in another app) is handed to the running Ember.
        _instance = SingleInstance.TryAcquire(e.Args);
        if (_instance == null)
        {
            Shutdown();
            return;
        }

        Log.Info($"Ember {typeof(App).Assembly.GetName().Version} starting (pid {Environment.ProcessId})");
        BrowserCore.Initialize();
        try
        {
            DefaultBrowser.RefreshRegistrationIfMoved();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Log.Warn("Default browser registration refresh failed", ex);
        }

        // Logoff/shutdown closes windows one by one; save them all first so every window comes back.
        SessionEnding += (_, _) => SessionStore.Freeze();

        if (!e.Args.Contains(SingleInstance.PrivateFlag, StringComparer.OrdinalIgnoreCase) && EmberSettings.Current.RestoreTabsOnStartup)
            RestoreSession(e.Args);
        else
            HandleArgs(e.Args);
        // Daily update check, after startup has settled; silent unless an update is ready.
        var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Stop();
            await Updater.RunCheckAsync(EmberSettings.Current, manual: false);
        };
        updateTimer.Start();

        _instance.Listen(args => Dispatcher.BeginInvoke(() => HandleArgs(args)));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_instance != null)
        {
            BrowserCore.Shutdown();
            _instance.Dispose();
            Log.Info($"Ember exiting (code {e.ApplicationExitCode})");
        }
        base.OnExit(e);
    }

    /// <summary>Command line: optional URL/search text and "--private". Also used for forwarded launches.</summary>
    private void HandleArgs(string[] args)
    {
        var isPrivate = args.Contains(SingleInstance.PrivateFlag, StringComparer.OrdinalIgnoreCase);
        var url = args.FirstOrDefault(a => !a.StartsWith('-') && a.Length > 0);

        var target = isPrivate ? null : _windows.FirstOrDefault(w => !w.IsPrivate);
        if (target == null)
        {
            OpenWindow(isPrivate, url);
            return;
        }
        if (url != null) _ = target.OpenTabAsync(url);
        BringToFront(target);
    }

    /// <summary>Reopens every window from the last session; a URL from the command line goes into the first.</summary>
    private void RestoreSession(string[] args)
    {
        var url = args.FirstOrDefault(a => !a.StartsWith('-') && a.Length > 0);
        var saved = SessionStore.Load(EmberSettings.Current);
        if (saved.Count == 0)
        {
            OpenWindow(isPrivate: false, url);
            return;
        }
        OpenWindow(isPrivate: false, url, saved[0]);
        foreach (var window in saved.Skip(1)) OpenWindow(isPrivate: false, restore: window);
    }

    public MainWindow OpenWindow(bool isPrivate, string? url = null, SavedWindow? restore = null)
    {
        var window = new MainWindow(isPrivate, url, restore);
        _windows.Add(window);
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            if (_windows.Count == 0) Shutdown();
            else if (MainWindow == window) MainWindow = _windows[0];
        };
        MainWindow ??= window;
        window.Show();
        return window;
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        // Windows blocks focus stealing from background processes; a Topmost toggle reliably raises the window.
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    /// <summary>
    /// UI-thread errors: log, tell the user once, and keep the browser running so open tabs aren't
    /// lost. Repeated errors in a short window mean state is broken, so we shut down cleanly instead.
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        e.Handled = true;

        var now = DateTime.UtcNow;
        _recentErrors.Enqueue(now);
        while (_recentErrors.Peek() < now.AddMinutes(-1)) _recentErrors.Dequeue();
        var crashLoop = _recentErrors.Count >= MaxErrorsPerMinute;

        var text = crashLoop
            ? "Ember keeps running into errors and needs to close. Your tabs will be restored next time."
            : "Something went wrong in Ember. You can keep browsing; the details were saved to a log file.";
        var choice = MessageBox.Show(text + "\n\nOpen the log folder?", "Ember",
            MessageBoxButton.YesNo, crashLoop ? MessageBoxImage.Error : MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(Paths.Logs) { UseShellExecute = true });
        if (crashLoop)
        {
            SessionStore.Freeze(); // keep every window, not just the last one standing
            Shutdown();
        }
    }
}
