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
        AudioMixer.Accumulate(mix, [16384, -16384], 1f);
        var peak = AudioMixer.Accumulate(mix, [16384, 0], 0.5f);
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
        Assert.Equal(p.Inputs, back.Inputs);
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
