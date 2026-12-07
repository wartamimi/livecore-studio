using System.Diagnostics;

namespace LiveCore.Core;

/// <summary>Preview/Program bus. Renders the program frame at the output frame rate, including dissolves.</summary>
public sealed class Switcher : IDisposable
{
    readonly OutputFormat _format;
    readonly byte[] _black;
    readonly byte[][] _program;
    int _current;
    VideoSource? _from;
    long _transitionStart;
    volatile bool _stopped;

    public VideoSource? Preview { get; set; }
    public VideoSource? Program { get; private set; }
    public TimeSpan TransitionDuration { get; set; } = TimeSpan.FromSeconds(1);
    public bool InTransition => _transitionStart != 0;

    /// <summary>Overlays drawn on Program in order; only visible ones render.</summary>
    public Layer[] Layers { get; set; } = [];

    /// <summary>The last completed program frame (safe to read until the next frame after it).</summary>
    public byte[] ProgramFrame => _program[_current];

    /// <summary>Raised on the render thread for every program frame; the buffer is reused, copy it.</summary>
    public event Action<byte[]>? FrameRendered;

    public Switcher(OutputFormat format)
    {
        _format = format;
        _black = new byte[format.FrameBytes];
        _program = [new byte[format.FrameBytes], new byte[format.FrameBytes]];
        new Thread(() => Pacer.Run(format.Fps, () => _stopped, Render)) { IsBackground = true, Name = "Switcher", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>Swaps Preview and Program instantly.</summary>
    public void Cut()
    {
        _transitionStart = 0;
        (Program, Preview) = (Preview, Program);
    }

    /// <summary>Dissolves Preview into Program over <see cref="TransitionDuration"/>.</summary>
    public void Auto()
    {
        if (InTransition) return;
        _from = Program;
        (Program, Preview) = (Preview, Program);
        _transitionStart = Stopwatch.GetTimestamp();
    }

    /// <summary>Forgets a source that is being removed.</summary>
    public void Forget(VideoSource s)
    {
        if (Preview == s) Preview = null;
        if (Program == s) Program = null;
        if (_from == s) _from = null;
    }

    void Render()
    {
        var target = _program[1 - _current];
        var to = Program?.Latest ?? _black;
        var start = _transitionStart;
        var t = start == 0 ? 1 : Stopwatch.GetElapsedTime(start) / TransitionDuration;
        if (t >= 1)
        {
            _transitionStart = 0;
            to.CopyTo(target, 0);
        }
        else Blend(_from?.Latest ?? _black, to, t, target);
        foreach (var layer in Layers)
            if (layer.Visible && layer.Frame() is { } raster) Layer.Composite(target, _format, raster, layer.Dest);
        _current = 1 - _current;
        FrameRendered?.Invoke(target);
    }

    /// <summary>dst = a·(1−t) + b·t per byte, in parallel stripes.</summary>
    public static void Blend(byte[] a, byte[] b, double t, byte[] dst)
    {
        var w = (int)(Math.Clamp(t, 0, 1) * 256);
        const int Stripes = 8;
        var len = dst.Length / Stripes;
        Parallel.For(0, Stripes, s =>
        {
            var end = s == Stripes - 1 ? dst.Length : (s + 1) * len;
            for (var i = s * len; i < end; i++) dst[i] = (byte)((a[i] * (256 - w) + b[i] * w) >> 8);
        });
    }

    public void Dispose() => _stopped = true;
}
