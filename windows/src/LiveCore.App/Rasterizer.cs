using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveCore.Core;

namespace LiveCore.App;

/// <summary>Draws image and title overlays to full-frame BGRA rasters with WPF.</summary>
static class Rasterizer
{
    public static Raster? Draw(LayerSpec spec, OutputFormat f) => spec.Kind switch
    {
        LayerKind.Image => Image(spec.Source),
        LayerKind.Title => Title(spec.Source, spec.Line2, f),
        _ => null,
    };

    static Raster? Image(string path)
    {
        try
        {
            var bitmap = new FormatConvertedBitmap(new BitmapImage(new Uri(path)), PixelFormats.Bgra32, null, 0);
            return Copy(bitmap);
        }
        catch (Exception e) when (e is System.IO.IOException or NotSupportedException or UriFormatException) { return null; }
    }

    /// <summary>Lower third: an accent bar and two lines, bottom left.</summary>
    static Raster Title(string line1, string line2, OutputFormat f)
    {
        double h = f.Height;
        var text = new StackPanel { Margin = new Thickness(h * 0.025, h * 0.015, h * 0.04, h * 0.015) };
        text.Children.Add(new TextBlock { Text = line1, FontSize = h * 0.05, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        if (!string.IsNullOrWhiteSpace(line2))
            text.Children.Add(new TextBlock { Text = line2, FontSize = h * 0.032, Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)) });
        var panel = new Border
        {
            Child = text,
            Background = new SolidColorBrush(Color.FromArgb(0xD9, 0x12, 0x14, 0x18)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD9, 0x3A, 0x3A)),
            BorderThickness = new Thickness(h * 0.01, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(f.Width * 0.06, 0, 0, h * 0.1),
        };
        var root = new Grid { Width = f.Width, Height = h, Children = { panel } };
        root.Measure(new Size(f.Width, h));
        root.Arrange(new Rect(0, 0, f.Width, h));
        var target = new RenderTargetBitmap(f.Width, f.Height, 96, 96, PixelFormats.Pbgra32);
        target.Render(root);
        var raster = Copy(target);
        Unpremultiply(raster.Pixels);
        return raster;
    }

    internal static Raster Copy(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return new Raster(pixels, bitmap.PixelWidth, bitmap.PixelHeight);
    }

    static void Unpremultiply(byte[] p)
    {
        for (var i = 0; i < p.Length; i += 4)
        {
            int a = p[i + 3];
            if (a is 0 or 255) continue;
            for (var k = 0; k < 3; k++) p[i + k] = (byte)Math.Min(255, p[i + k] * 255 / a);
        }
    }
}
