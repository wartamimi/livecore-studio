using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveCore.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveCore.App;

/// <summary>A web page (scoreboard, clock, social overlay) rendered off screen by WebView2 and captured 10 times a second.</summary>
sealed class BrowserContent : ILayerContent
{
    static readonly string DataFolder = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveCore Studio", "WebView2");

    readonly Window _host;
    readonly WebView2 _view;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    volatile Raster? _frame;
    bool _busy;

    public BrowserContent(string url, OutputFormat f, Visual owner)
    {
        var dpi = VisualTreeHelper.GetDpi(owner);
        _view = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.Transparent,
            CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = DataFolder },
        };
        _host = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize,
            Left = -20000, Top = -20000, Width = f.Width / dpi.DpiScaleX, Height = f.Height / dpi.DpiScaleY, Content = _view,
        };
        _host.Show();
        _view.Source = new Uri(url);
        _timer.Tick += async (_, _) => await Capture();
        _timer.Start();
    }

    async Task Capture()
    {
        if (_busy || _view.CoreWebView2 is null) return;
        _busy = true;
        try
        {
            using var png = new System.IO.MemoryStream();
            await _view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
            png.Position = 0;
            var decoded = BitmapDecoder.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            _frame = Rasterizer.Copy(new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or NotSupportedException) { }
        finally { _busy = false; }
    }

    public Raster? Frame() => _frame;

    public void Dispose() => _host.Dispatcher.Invoke(() =>
    {
        _timer.Stop();
        _view.Dispose();
        _host.Close();
    });
}
