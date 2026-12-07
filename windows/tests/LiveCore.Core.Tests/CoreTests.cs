using LiveCore.Core;
using Xunit;

public class CoreTests
{
    [Fact]
    public void ParsesDshowDeviceList()
    {
        const string log = """
            [dshow @ 0000020] "HD Pro Webcam C920" (video)
            [dshow @ 0000020]   Alternative name "@device_pnp_\\?\usb#vid_046d"
            [dshow @ 0000020] "Microphone (Realtek(R) Audio)" (audio)
            """;
        var devices = Ffmpeg.ParseDevices(log);
        Assert.Equal([new Device("HD Pro Webcam C920", true), new Device("Microphone (Realtek(R) Audio)", false)], devices);
    }

    [Fact]
    public void SampleRingDropsOldestAndPadsWithSilence()
    {
        var ring = new SampleRing(4);
        ring.Write([1, 2, 3, 4, 5, 6]);
        var dst = new short[6];
        ring.Read(dst);
        Assert.Equal(new short[] { 3, 4, 5, 6, 0, 0 }, dst);
        Assert.Equal(0, ring.Count);
    }

    [Fact]
    public void MixerSumsWithGainAndClips()
    {
        var mix = new float[2];
        AudioMixer.Accumulate(mix, [0.5f, -0.5f], 1f);
        var peak = AudioMixer.Accumulate(mix, [0.5f, 0], 0.5f);
        Assert.Equal(0.25f, peak, 3);
        var pcm = new byte[4];
        var master = AudioMixer.ToPcm16(mix, 2f, pcm);
        Assert.Equal(1f, master);                                  // 0.75 × 2 clips to full scale
        Assert.Equal(32767, BitConverter.ToInt16(pcm, 0));
        Assert.Equal(-32767, BitConverter.ToInt16(pcm, 2));
    }

    [Fact]
    public void BlendIsLinear()
    {
        var a = Enumerable.Repeat((byte)0, 64).ToArray();
        var b = Enumerable.Repeat((byte)200, 64).ToArray();
        var dst = new byte[64];
        Switcher.Blend(a, b, 0.5, dst);
        Assert.All(dst, v => Assert.Equal(100, v));
        Switcher.Blend(a, b, 1, dst);
        Assert.All(dst, v => Assert.Equal(200, v));
    }

    [Fact]
    public void BuildsEncoderArguments()
    {
        var args = Encoder.Arguments(new OutputFormat(1280, 720, 30), new EncoderSettings(), @"\\.\pipe\x", "rtmp://host/app/key", "flv");
        Assert.Contains("-s 1280x720 -framerate 30 -i -", args);
        Assert.Contains("-c:v libx264 -preset veryfast", args);
        Assert.Contains("-g 60", args);
        Assert.EndsWith("-f flv \"rtmp://host/app/key\"", args);
        Assert.Equal("rtmp://h/live2/abc", Encoder.StreamTarget("rtmp://h/live2/ ", " abc"));
        Assert.Equal("matroska", Encoder.Muxer("C:\\a\\b.mkv"));
    }
}

public class OverlayTests
{
    [Fact]
    public void CompositeScalesAndBlends()
    {
        var f = new OutputFormat(4, 2, 30);
        var frame = new byte[f.FrameBytes];
        // 1×1 half-transparent white source stretched over the right half.
        Layer.Composite(frame, f, new Raster([255, 255, 255, 128], 1, 1), new Box(2, 0, 2, 2));
        Assert.Equal(0, frame[0]);                    // left half untouched
        Assert.Equal(128, frame[(0 * 4 + 2) * 4]);    // right half blended
        Assert.Equal(128, frame[(1 * 4 + 3) * 4]);
    }

    [Fact]
    public void ProjectRoundTrips()
    {
        var path = Path.GetTempFileName();
        var p = new Project([new InputSpec(InputKind.Camera, "Cam") { Gain = 0.5f }], [new LayerSpec(LayerKind.Title, "Name", new Box(0, 0, 10, 10), "Role")]);
        p.Save(path);
        var back = Project.Load(path);
        Assert.Equal(p.Inputs[0] with { Fx = null }, back.Inputs[0] with { Fx = null });
        Assert.Equal(p.Layers, back.Layers);
    }
}

public class TransitionTests
{
    [Fact]
    public void WipeSplitsAtTheEdge()
    {
        var f = new OutputFormat(4, 1, 30);
        byte[] a = new byte[16], b = Enumerable.Repeat((byte)9, 16).ToArray(), dst = new byte[16];
        Switcher.Wipe(a, b, 0.5, dst, f);
        Assert.Equal(new byte[] { 9, 9, 9, 9, 9, 9, 9, 9, 0, 0, 0, 0, 0, 0, 0, 0 }, dst);
    }
}

public class AudioFxTests
{
    static float[] Sine(double hz, double amp, int n)
    {
        var s = new float[n * 2];
        for (var i = 0; i < n; i++) s[2 * i] = s[2 * i + 1] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / 48000));
        return s;
    }

    static double Peak(float[] s, int from) => s.Skip(from).Max(Math.Abs);

    [Fact]
    public void DelayShiftsSamples()
    {
        var chain = new FxChain(new AudioFx { DelayMs = 1 });  // 48 samples
        var buf = new float[200];
        buf[0] = 1;
        chain.Process(buf);
        Assert.Equal(0, buf[0]);
        Assert.Equal(1, buf[96]);
    }

    [Fact]
    public void GateSilencesQuietSignal()
    {
        var buf = Sine(440, 0.001, 48000);  // -60 dBFS, gate at -50
        new FxChain(new AudioFx { GateOn = true }).Process(buf);
        Assert.True(Peak(buf, 90000) < 1e-6);
    }

    [Fact]
    public void CompressorReducesLoudSignal()
    {
        var buf = Sine(440, 1, 9600);  // 0 dBFS, threshold -18, ratio 3 → about -12 dB
        new FxChain(new AudioFx { CompOn = true }).Process(buf);
        Assert.InRange(20 * Math.Log10(Peak(buf, 9000)), -14, -10);
    }

    [Fact]
    public void LowShelfCutsBass()
    {
        var buf = Sine(50, 0.5, 9600);
        new FxChain(new AudioFx { LowDb = -12 }).Process(buf);
        Assert.InRange(20 * Math.Log10(Peak(buf, 9000) / 0.5), -13, -10);
    }

    [Fact]
    public void LimiterHoldsCeiling()
    {
        var buf = Sine(440, 2, 4800);
        new Limiter().Process(buf);
        Assert.InRange(Peak(buf, 0), 0.85, 0.8913);
    }

    [Fact]
    public void LoudnessOfFullScaleStereoSineIsAboutZeroLufs()
    {
        var meter = new LoudnessMeter();
        meter.Process(Sine(1000, 1, 48000));
        Assert.InRange(meter.Momentary, -1, 0.5);  // BS.1770: 0 dBFS 1 kHz sine in both channels ≈ 0 LUFS (−3 LUFS per channel)
    }
}

public class MacroAndKeyTests
{
    [Fact]
    public void ParsesMacroAndRejectsBadLines()
    {
        var steps = Macro.Parse("preview 2  # camera 2\nauto\n\ntransition wipe 500\noverlay 1 toggle\nwait 1000");
        Assert.Equal(["preview", "auto", "transition", "overlay", "wait"], steps.Select(s => s.Command));
        var e = Assert.Throws<FormatException>(() => Macro.Parse("cut\njump 3"));
        Assert.StartsWith("Line 2", e.Message);
    }

    [Fact]
    public void ChromaKeyRemovesGreenKeepsSkin()
    {
        byte[] src = [0x40, 0xB1, 0x00, 255, 0x80, 0xA0, 0xE0, 255]; // green screen, skin tone (BGRA)
        var dst = new byte[8];
        new ChromaKey().Apply(src, dst);
        Assert.Equal(0, dst[3]);
        Assert.Equal(255, dst[7]);
    }
}

public class MacroBookTests
{
    [Fact]
    public void MacroTextRoundTrips()
    {
        List<MacroSpec> macros = [new("Opening", "Ctrl+1", "preview 1\nauto"), new("Bye", "", "ftb on")];
        Assert.Equal(macros, Macro.ParseAll(Macro.Format(macros)));
        Assert.Throws<FormatException>(() => Macro.ParseAll("[Bad]\nfly away"));
    }

    [Fact]
    public void DestinationsIncludeExtras()
    {
        var s = new AppSettings { StreamUrl = "rtmp://a/live", StreamKey = "k1", ExtraDestinations = ["rtmp://b/live k2", "srt://c:9000", " "] };
        Assert.Equal([("rtmp://a/live", "k1"), ("rtmp://b/live", "k2"), ("srt://c:9000", "")], s.Destinations);
    }
}
