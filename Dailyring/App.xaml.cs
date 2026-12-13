using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Dailyring;

public partial class App : Application
{
    private MainWindow? _window;
    private TrayIcon? _tray;
    private SingleInstance? _instance;
    private DispatcherQueue? _ui;
    private bool _quitting;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log.Write("Crash: " + e.Exception);
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var argv = Environment.GetCommandLineArgs();

        // "--auto" is what the hourly task passes: check in on whatever is due, with no window, then exit.
        if (argv.Any(a => a.Equals("--auto", StringComparison.OrdinalIgnoreCase)))
        {
            Notifier.Init();
            try { await HeadlessHost.RunAsync(); }
            catch (Exception ex) { Log.Write("Background run crashed: " + ex); }
            Exit();
            return;
        }

        _ui = DispatcherQueue.GetForCurrentThread();

        // Already running (maybe in the tray)? Bring that one up instead.
        _instance = SingleInstance.TryClaim(() => _ui.TryEnqueue(ShowWindow));
        if (_instance is null)
        {
            SingleInstance.ShowRunning();
            Exit();
            return;
        }

        Notifier.Init();
        Notifier.Invoked += () => _ui.TryEnqueue(ShowWindow);

        // The app lives on in the tray with no window; closing the window or Quit in the tray menu ends it.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        _tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "Dailyring", ShowWindow, Quit);
        StartupEntry.RepairPath();

        // "--tray" is what "Start with Windows" passes: just the tray icon until you click it.
        if (!argv.Any(a => a.Equals(StartupEntry.TrayArg, StringComparison.OrdinalIgnoreCase)))
            ShowWindow();
    }

    /// <summary>Opens the window, or brings it back from the tray or the taskbar.</summary>
    void ShowWindow()
    {
        if (_quitting) return;
        if (_window is null)
        {
            _window = new MainWindow();
            _window.Closed += (_, _) => Quit();
            _window.Activate();
        }
        else
        {
            _window.BringBack();
        }
    }

    void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        _tray?.Dispose();
        _instance?.Dispose();
        Exit();
    }
}
