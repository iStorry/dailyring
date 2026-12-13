using Microsoft.UI.Xaml;

namespace Dailyring;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => Log.Write("Crash: " + e.Exception);
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        Notifier.Init();

        // "--auto" is what the hourly task passes: check in on whatever is due, with no window, then exit.
        bool auto = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--auto", StringComparison.OrdinalIgnoreCase));

        if (auto)
        {
            try { await HeadlessHost.RunAsync(); }
            catch (Exception ex) { Log.Write("Background run crashed: " + ex); }
            Exit();
            return;
        }

        _window = new MainWindow();
        _window.Activate();
    }
}
