using System.Collections.ObjectModel;

namespace LiveCore.Core;

/// <summary>An opened input: a camera, a microphone, or a media file (video and/or audio).</summary>
public sealed class Input : IDisposable
{
    public InputSpec Spec { get; }
    public string Name { get; }
    public VideoSource? Video { get; }
    public AudioSource? Audio { get; }

    Input(InputSpec spec, string name, VideoSource? video, AudioSource? audio)
    {
        (Spec, Name, Video, Audio) = (spec, name, video, audio);
        if (audio is null) return;
        audio.Gain = spec.Gain;
        audio.Muted = spec.Muted;
        audio.Fx = new FxChain(spec.Fx ?? new AudioFx());
        audio.Partner = video;
    }

    public static Input Open(InputSpec spec, OutputFormat f) => spec.Kind switch
    {
        InputKind.Camera => new(spec, spec.Source, VideoSource.Camera(spec.Source, f), null),
        InputKind.Microphone => new(spec, spec.Source, null, AudioSource.Microphone(spec.Source)),
        _ => new(spec, Path.GetFileName(spec.Source),
            IsAudioFile(spec.Source) ? null : VideoSource.File(spec.Source, f),
            FfmpegSource.IsImage(spec.Source) ? null : AudioSource.File(spec.Source)),
    };

    static bool IsAudioFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav" or ".m4a" or ".aac" or ".flac";

    public InputSpec Snapshot() => Spec with { Gain = Audio?.Gain ?? 1, Muted = Audio?.Muted ?? false, Fx = Audio?.Fx.Settings };

    public void Dispose()
    {
        Video?.Dispose();
        Audio?.Dispose();
    }
}

/// <summary>The whole show for one output format: inputs, overlays, switcher, mixer and outputs.</summary>
public sealed class Production : IDisposable
{
    readonly Func<LayerSpec, Raster?> _rasterize;

    public OutputFormat Format { get; }
    public Switcher Switcher { get; }
    public AudioMixer Mixer { get; } = new();
    public ObservableCollection<Input> Inputs { get; } = [];
    public ObservableCollection<Layer> Layers { get; } = [];
    public Encoder? Stream { get; private set; }
    public Encoder? Record { get; private set; }
    public bool IsOutputting => Stream is not null || Record is not null;

    /// <param name="rasterize">Draws image and title layers (UI-specific); not called for PiP.</param>
    public Production(OutputFormat format, Func<LayerSpec, Raster?> rasterize)
    {
        (Format, _rasterize) = (format, rasterize);
        Switcher = new Switcher(format);
        Switcher.FrameRendered += frame => { Stream?.PushVideo(frame); Record?.PushVideo(frame); };
        Mixer.Output += pcm => { Stream?.PushAudio(pcm); Record?.PushAudio(pcm); };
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
        Func<Raster?> frame;
        if (spec.Kind == LayerKind.Pip)
        {
            if (Inputs.FirstOrDefault(i => i.Name == spec.Source)?.Video is not { } video) return null;
            frame = () => video.Latest is { } px ? new Raster(px, Format.Width, Format.Height) : null;
        }
        else
        {
            if (_rasterize(spec) is not { } raster) return null;
            frame = () => raster;
        }
        var layer = new Layer(spec, frame);
        Layers.Add(layer);
        Switcher.Layers = [.. Layers];
        return layer;
    }

    public void RemoveLayer(Layer layer)
    {
        Layers.Remove(layer);
        Switcher.Layers = [.. Layers];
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

    public void Dispose()
    {
        StopStream();
        StopRecord();
        Switcher.Dispose();
        Mixer.Dispose();
        foreach (var i in Inputs) i.Dispose();
    }
}
