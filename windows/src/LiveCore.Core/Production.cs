using System.Collections.ObjectModel;

namespace LiveCore.Core;

/// <summary>An opened input: one decoder feeding its video and/or audio.</summary>
public sealed class Input : IDisposable
{
    readonly IDisposable _feeder;

    public InputSpec Spec { get; }
    public string Name { get; }
    public VideoSource? Video { get; }
    public AudioSource? Audio { get; }

    Input(InputSpec spec, OutputFormat f)
    {
        Spec = spec;
        var (name, args, video, audio) = Describe(spec, f);
        Name = name;
        Video = video ? new VideoSource(name) : null;
        Audio = audio ? new AudioSource(name) { Gain = spec.Gain, Muted = spec.Muted, Fx = new FxChain(spec.Fx ?? new AudioFx()), Partner = Video } : null;
        _feeder = spec.Kind == InputKind.Ndi ? new Ndi.Receiver(spec.Source, f, Video, Audio) : new Decoder(args, f, Video, Audio);
    }

    public static Input Open(InputSpec spec, OutputFormat f) => new(spec, f);

    /// <summary>Display name, ffmpeg input arguments, and which streams to take.</summary>
    static (string Name, string Args, bool Video, bool Audio) Describe(InputSpec spec, OutputFormat f)
    {
        var src = spec.Source;
        switch (spec.Kind)
        {
            case InputKind.Camera: return (src, $"-f dshow -rtbufsize 256M -i video={Ffmpeg.Quote(src)}", true, false);
            case InputKind.Microphone: return (src, $"-f dshow -audio_buffer_size 20 -i audio={Ffmpeg.Quote(src)}", false, true);
            case InputKind.Ndi: return (src, "", true, true);
            case InputKind.Color:
                var pattern = src == "bars" ? "smptehdbars" : $"color=c={src}";
                return (src == "bars" ? "Bars" : $"Color {src}", $"-re -f lavfi -i {pattern}:s={f.Width}x{f.Height}:r={f.Fps}", true, false);
            case InputKind.Stream:
                var url = $"-fflags nobuffer -rw_timeout 5000000 -i {Ffmpeg.Quote(src)}";
                return (Uri.TryCreate(src, UriKind.Absolute, out var u) ? $"{u.Scheme.ToUpperInvariant()} {u.Host}:{u.Port}" : src, url, true, Ffmpeg.HasAudio(url));
            case InputKind.Playlist:
                var files = src.Split('|');
                var list = Path.Combine(Path.GetTempPath(), $"livecore-{Guid.NewGuid():N}.txt");
                File.WriteAllLines(list, files.Select(x => $"file '{x.Replace("'", "'\\''")}'"));
                return ($"Playlist ({files.Length})", $"-re -stream_loop -1 -f concat -safe 0 -i {Ffmpeg.Quote(list)}", true, Ffmpeg.HasAudio($"-i {Ffmpeg.Quote(files[0])}"));
            default:
                var image = IsImage(src);
                var args = image ? $"-re -loop 1 -framerate {f.Fps} -i {Ffmpeg.Quote(src)}" : $"-re -hwaccel auto -stream_loop -1 -i {Ffmpeg.Quote(src)}";
                return (Path.GetFileName(src), args, !IsAudioFile(src), !image && Ffmpeg.HasAudio($"-i {Ffmpeg.Quote(src)}"));
        }
    }

    public static bool IsImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";

    static bool IsAudioFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac";

    public InputSpec Snapshot() => Spec with { Gain = Audio?.Gain ?? 1, Muted = Audio?.Muted ?? false, Fx = Audio?.Fx.Settings };

    public void Dispose() => _feeder.Dispose();
}

/// <summary>The whole show for one output format: inputs, overlays, switcher, mixer and outputs.</summary>
public sealed class Production : IDisposable
{
    readonly Func<LayerSpec, ILayerContent?> _content;

    public OutputFormat Format { get; }
    public Switcher Switcher { get; }
    public AudioMixer Mixer { get; } = new();
    public ObservableCollection<Input> Inputs { get; } = [];
    public ObservableCollection<Layer> Layers { get; } = [];
    public Encoder? Stream { get; private set; }
    public Encoder? Record { get; private set; }
    public Ndi.Sender? NdiOut { get; private set; }
    public bool IsOutputting => Stream is not null || Record is not null || NdiOut is not null;

    /// <param name="content">Makes image, title and browser layers (UI-specific); not called for PiP.</param>
    public Production(OutputFormat format, Func<LayerSpec, ILayerContent?> content)
    {
        (Format, _content) = (format, content);
        Switcher = new Switcher(format);
        Switcher.FrameRendered += frame => { Stream?.PushVideo(frame); Record?.PushVideo(frame); NdiOut?.SendVideo(frame); };
        Mixer.Output += pcm => { Stream?.PushAudio(pcm); Record?.PushAudio(pcm); NdiOut?.SendAudio(pcm); };
        Mixer.OnProgram = v => Switcher.Program == v;
    }

    public Input Add(InputSpec spec)
    {
        var input = Input.Open(spec, Format);
        Inputs.Add(input);
        if (input.Audio is { } a) Mixer.Add(a);
        if (input.Video is { } v) Switcher.Preview ??= v;
        return input;
    }

    public void Remove(Input input)
    {
        foreach (var l in Layers.Where(l => l.Spec.Kind == LayerKind.Pip && l.Spec.Source == input.Name).ToList()) RemoveLayer(l);
        Inputs.Remove(input);
        if (input.Video is { } v) Switcher.Forget(v);
        if (input.Audio is { } a) Mixer.Remove(a);
        input.Dispose();
    }

    public Layer? AddLayer(LayerSpec spec)
    {
        var content = spec.Kind == LayerKind.Pip
            ? Inputs.FirstOrDefault(i => i.Name == spec.Source)?.Video is { } video ? new PipContent(video, Format) : null
            : _content(spec);
        if (content is null) return null;
        var layer = new Layer(spec, content);
        Layers.Add(layer);
        Switcher.Layers = [.. Layers];
        return layer;
    }

    public void RemoveLayer(Layer layer)
    {
        Layers.Remove(layer);
        Switcher.Layers = [.. Layers];
        layer.Dispose();
    }

    sealed class PipContent(VideoSource video, OutputFormat f) : ILayerContent
    {
        public Raster? Frame() => video.Latest is { } px ? new Raster(px, f.Width, f.Height) : null;
        public void Dispose() { }
    }

    public Project Snapshot() => new([.. Inputs.Select(i => i.Snapshot())], [.. Layers.Select(l => l.Spec)]);

    /// <summary>Opens a saved show; inputs that fail to open still appear with their error.</summary>
    public void Load(Project project)
    {
        foreach (var i in Inputs.ToList()) Remove(i);
        foreach (var spec in project.Inputs) Add(spec);
        foreach (var spec in project.Layers) AddLayer(spec);
    }

    public void StartStream(string url, string key, EncoderSettings s) => Stream ??= Encoder.Stream(url, key, Format, s);
    public void StartRecord(string path, EncoderSettings s) => Record ??= Encoder.Record(path, Format, s);
    public void StopStream() { Stream?.Dispose(); Stream = null; }
    public void StopRecord() { Record?.Dispose(); Record = null; }

    public void StartNdi(string name) => NdiOut ??= new Ndi.Sender(name, Format);
    public void StopNdi() { var n = NdiOut; NdiOut = null; Thread.Sleep(50); n?.Dispose(); }

    public void Dispose()
    {
        foreach (var l in Layers) l.Dispose();
        StopNdi();
        StopStream();
        StopRecord();
        Switcher.Dispose();
        Mixer.Dispose();
        foreach (var i in Inputs) i.Dispose();
    }
}
