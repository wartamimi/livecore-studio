using System.Runtime.InteropServices;
using System.Windows;

namespace LiveCore.App;

public partial class App : Application
{
    // 1 ms timer resolution so the render and mixer threads keep their pace.
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);

    protected override void OnStartup(StartupEventArgs e)
    {
        timeBeginPeriod(1);
        base.OnStartup(e);
    }
}
