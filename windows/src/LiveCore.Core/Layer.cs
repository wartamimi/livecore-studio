using System.ComponentModel;

namespace LiveCore.Core;

/// <summary>A rectangle in output pixels.</summary>
public readonly record struct Box(int X, int Y, int W, int H)
{
    public static Box Full(OutputFormat f) => new(0, 0, f.Width, f.Height);
}

/// <summary>BGRA pixels with straight alpha.</summary>
public sealed record Raster(byte[] Pixels, int Width, int Height);

/// <summary>What a layer draws: a fixed picture, another input, or a live page.</summary>
public interface ILayerContent : IDisposable
{
    Raster? Frame();
}

/// <summary>A picture that never changes (image file, title).</summary>
public sealed class StillContent(Raster raster) : ILayerContent
{
    public Raster? Frame() => raster;
    public void Dispose() { }
}

/// <summary>An overlay on Program: an image, a title, a web page, or another input as picture-in-picture.</summary>
public sealed class Layer(LayerSpec spec, ILayerContent content) : INotifyPropertyChanged, IDisposable
{
    bool _visible;

    public LayerSpec Spec { get; } = spec;
    public string Name => Spec.Kind switch
    {
        LayerKind.Image => Path.GetFileName(Spec.Source),
        LayerKind.Browser => Uri.TryCreate(Spec.Source, UriKind.Absolute, out var u) ? u.Host : Spec.Source,
        _ => Spec.Source,
    };
    public Box Dest => Spec.Dest;
    public Raster? Frame() => content.Frame();
    public void Dispose() => content.Dispose();

    public bool Visible
    {
        get => _visible;
        set { _visible = value; PropertyChanged?.Invoke(this, new(nameof(Visible))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Draws <paramref name="src"/> scaled (nearest) into <paramref name="dest"/> of the frame, alpha-blended.</summary>
    public static void Composite(byte[] dst, OutputFormat f, Raster src, Box dest, bool opaque = false)
    {
        int x0 = Math.Max(0, dest.X), y0 = Math.Max(0, dest.Y);
        int x1 = Math.Min(f.Width, dest.X + dest.W), y1 = Math.Min(f.Height, dest.Y + dest.H);
        if (x0 >= x1 || y0 >= y1) return;
        var columns = new int[x1 - x0];
        for (var x = x0; x < x1; x++) columns[x - x0] = (x - dest.X) * src.Width / dest.W * 4;
        Parallel.For(y0, y1, y =>
        {
            var row = (y - dest.Y) * src.Height / dest.H * src.Width * 4;
            var d = (y * f.Width + x0) * 4;
            foreach (var c in columns)
            {
                var s = row + c;
                int a = opaque ? 255 : src.Pixels[s + 3];
                if (a == 255) { dst[d] = src.Pixels[s]; dst[d + 1] = src.Pixels[s + 1]; dst[d + 2] = src.Pixels[s + 2]; }
                else if (a != 0)
                    for (var k = 0; k < 3; k++) dst[d + k] = (byte)((src.Pixels[s + k] * a + dst[d + k] * (255 - a)) / 255);
                d += 4;
            }
        });
    }
}
