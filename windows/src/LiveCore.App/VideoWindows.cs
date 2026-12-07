using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveCore.Core;

namespace LiveCore.App;

/// <summary>An Image that repaints itself from a frame source on a timer.</summary>
sealed class FrameView : Image
{
    /// <summary>Raised after every timer tick (for tally and other light UI refresh).</summary>
    public event Action? Painted;

    public FrameView(OutputFormat f, Func<byte[]?> frame, int fps)
    {
        var bitmap = new WriteableBitmap(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null);
        Source = bitmap;
        Stretch = Stretch.Uniform;
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / fps) };
        timer.Tick += (_, _) =>
        {
            if (frame() is { } px) bitmap.WritePixels(new Int32Rect(0, 0, f.Width, f.Height), px, f.Stride, 0);
            Painted?.Invoke();
        };
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
    }
}

/// <summary>Preview, Program and every video input in one grid, with tally borders.</summary>
sealed class MultiviewWindow : Window
{
    public MultiviewWindow(Production show)
    {
        Title = "LiveCore Studio — Multiview";
        Background = Brushes.Black;
        Width = 1280;
        Height = 760;
        var grid = new UniformGrid();
        var sw = show.Switcher;
        grid.Children.Add(Tile(show.Format, "PREVIEW", () => sw.Preview?.Latest, () => Tally.Preview));
        grid.Children.Add(Tile(show.Format, "PROGRAM", () => sw.ProgramFrame, () => Tally.Program));
        var n = 0;
        foreach (var input in show.Inputs)
        {
            n++;
            if (input.Video is not { } v) continue;
            grid.Children.Add(Tile(show.Format, $"{n}  {input.Name}", () => v.Latest,
                () => sw.Program == v ? Tally.Program : sw.Preview == v ? Tally.Preview : Brushes.Transparent));
        }
        Content = grid;
    }

    static Border Tile(OutputFormat f, string label, Func<byte[]?> frame, Func<Brush> tally)
    {
        var border = new Border { BorderThickness = new Thickness(3), Margin = new Thickness(2) };
        var name = new TextBlock { Text = label, Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left };
        var view = new FrameView(f, frame, 15);
        view.Painted += () => border.BorderBrush = tally();
        border.Child = new Grid { Children = { view, name } };
        return border;
    }
}

static class Tally
{
    public static readonly Brush Program = new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3A));
    public static readonly Brush Preview = new SolidColorBrush(Color.FromRgb(0x2F, 0xA8, 0x4F));
}

/// <summary>Program full screen on another display (projector, LED wall, confidence monitor).</summary>
sealed class OutputWindow : Window
{
    public static IReadOnlyList<string> Displays() =>
        [.. System.Windows.Forms.Screen.AllScreens.Select((s, i) => $"Display {i + 1}  {s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? " (main)" : "")}")];

    public OutputWindow(Production show, int display, Visual owner)
    {
        var bounds = System.Windows.Forms.Screen.AllScreens[display].Bounds;
        var dpi = VisualTreeHelper.GetDpi(owner);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = Brushes.Black;
        Left = bounds.Left / dpi.DpiScaleX;
        Top = bounds.Top / dpi.DpiScaleY;
        Width = bounds.Width / dpi.DpiScaleX;
        Height = bounds.Height / dpi.DpiScaleY;
        Content = new FrameView(show.Format, () => show.Switcher.ProgramFrame, show.Format.Fps);
        Loaded += (_, _) => WindowState = WindowState.Maximized;
    }
}
