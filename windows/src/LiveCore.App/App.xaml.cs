using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using LiveCore.Core;

namespace LiveCore.App;

public partial class App : Application
{
    // 1 ms timer resolution so the render and mixer threads keep their pace.
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    protected override void OnStartup(StartupEventArgs e)
    {
        timeBeginPeriod(1);
        Log.Prune();
        Log.Write($"LiveCore Studio {Updater.Current} started");
        // A UI error is logged and shown, and the show keeps running; anything else is logged before the app closes.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write("UI error: " + args.Exception);
            MessageBox.Show(args.Exception.Message + $"\n\nDetails: {Log.Folder}", "LiveCore Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Write("Crash: " + args.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write("Background error: " + args.Exception); args.SetObserved(); };
        Loc.Indonesian = AppSettings.Load().Language == "id";
        base.OnStartup(e);
    }
}
