using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveCore.Core;
using Microsoft.Win32;

namespace LiveCore.App;

public partial class MainWindow : Window
{
    readonly AppSettings _settings = AppSettings.Load();
    readonly OutputFormat _format;
    readonly Switcher _switcher;
    readonly AudioMixer _mixer = new();
    readonly ObservableCollection<InputItem> _inputs = [];
    readonly ObservableCollection<ChannelStrip> _strips = [];
    readonly WriteableBitmap _preview, _program;
    Encoder? _stream, _record;
    byte[]? _black;

    public MainWindow()
    {
        InitializeComponent();
        _format = _settings.Format; // format changes apply on next start
        _switcher = new Switcher(_format);
        _switcher.FrameRendered += frame => { _stream?.PushVideo(frame); _record?.PushVideo(frame); };
        _mixer.Output += pcm => { _stream?.PushAudio(pcm); _record?.PushAudio(pcm); };

        _preview = NewBitmap();
        _program = NewBitmap();
        PreviewImage.Source = _preview;
        ProgramImage.Source = _program;
        InputList.ItemsSource = _inputs;
        Strips.ItemsSource = _strips;
        _strips.Add(new ChannelStrip(_mixer));
        LoadSettingsIntoForm();
        OnRefreshDevices(this, new RoutedEventArgs());

        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => RefreshUi();
        timer.Start();
    }

    WriteableBitmap NewBitmap() => new(_format.Width, _format.Height, 96, 96, PixelFormats.Bgr32, null);

    void RefreshUi()
    {
        Draw(_preview, _switcher.Preview?.Latest);
        Draw(_program, _switcher.ProgramFrame);
        foreach (var s in _strips) s.Refresh();
        foreach (var i in _inputs) i.Refresh(_switcher);
        StreamStatus.Text = Describe("Stream", _stream);
        RecordStatus.Text = Describe("Record", _record);
    }

    void Draw(WriteableBitmap bitmap, byte[]? frame) =>
        bitmap.WritePixels(new Int32Rect(0, 0, _format.Width, _format.Height), frame ?? (_black ??= new byte[_format.FrameBytes]), _format.Stride, 0);

    static string Describe(string label, Encoder? e) => e is null ? $"{label}: off" :
        $"{label}: {e.Status}  {e.Uptime:hh\\:mm\\:ss}  {e.Kbps:0} kbps  dropped {e.DroppedFrames}" +
        (e.Reconnects > 0 ? $"  reconnects {e.Reconnects}" : "") + (e.LastError is null ? "" : $"\n{e.LastError}");

    // ── Switching ──
    void OnCut(object s, RoutedEventArgs e) => _switcher.Cut();

    void OnAuto(object s, RoutedEventArgs e)
    {
        if (int.TryParse(DurationBox.Text, out var ms)) _switcher.TransitionDuration = TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, 10000));
        _switcher.Auto();
    }

    void OnInputSelected(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is InputItem { Video: { } v }) _switcher.Preview = v;
    }

    void OnInputDoubleClick(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is InputItem { Video: not null }) _switcher.Cut();
    }

    // ── Inputs ──
    async void OnRefreshDevices(object s, RoutedEventArgs e)
    {
        try
        {
            var devices = await Ffmpeg.ListDevicesAsync();
            CameraList.ItemsSource = devices.Where(d => d.IsVideo).ToList();
            MicList.ItemsSource = devices.Where(d => !d.IsVideo).ToList();
            CameraList.SelectedIndex = MicList.SelectedIndex = 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, "ffmpeg.exe was not found. Reinstall LiveCore Studio.", "LiveCore Studio");
        }
    }

    void OnAddCamera(object s, RoutedEventArgs e)
    {
        if (CameraList.SelectedItem is Device d) AddInput(new InputItem(d.Name, VideoSource.Camera(d.Name, _format), null));
    }

    void OnAddMic(object s, RoutedEventArgs e)
    {
        if (MicList.SelectedItem is Device d) AddInput(new InputItem(d.Name, null, AudioSource.Microphone(d.Name)));
    }

    void OnAddMedia(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Media|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.mp3;*.wav;*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*" };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        var isAudioOnly = System.IO.Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".wav";
        AddInput(new InputItem(System.IO.Path.GetFileName(path),
            isAudioOnly ? null : VideoSource.File(path, _format),
            FfmpegSource.IsImage(path) ? null : AudioSource.File(path)));
    }

    void AddInput(InputItem item)
    {
        _inputs.Add(item);
        if (item.Audio is { } a)
        {
            _mixer.Add(a);
            _strips.Insert(_strips.Count - 1, new ChannelStrip(a));
        }
        if (item.Video is not null && _switcher.Preview is null) _switcher.Preview = item.Video;
    }

    void OnRemoveInput(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is not InputItem item) return;
        _inputs.Remove(item);
        if (item.Video is { } v) { _switcher.Forget(v); v.Dispose(); }
        if (item.Audio is { } a)
        {
            _mixer.Remove(a);
            _strips.Remove(_strips.First(x => x.Channel == a));
            a.Dispose();
        }
    }

    // ── Outputs ──
    void OnStream(object s, RoutedEventArgs e)
    {
        ReadForm();
        if (StreamButton.IsChecked == true)
            _stream = Encoder.Stream(_settings.StreamUrl, _settings.StreamKey, _format, _settings.Encoder);
        else Stop(ref _stream);
        StreamButton.Content = _stream is null ? "Start Stream" : "Stop Stream";
    }

    void OnRecord(object s, RoutedEventArgs e)
    {
        ReadForm();
        if (RecordButton.IsChecked == true)
        {
            System.IO.Directory.CreateDirectory(_settings.RecordFolder);
            var file = System.IO.Path.Combine(_settings.RecordFolder, $"LiveCore {DateTime.Now:yyyy-MM-dd HH-mm-ss}.{_settings.RecordFormat}");
            _record = Encoder.Record(file, _format, _settings.Encoder);
        }
        else Stop(ref _record);
        RecordButton.Content = _record is null ? "Start Record" : "Stop Record";
    }

    static void Stop(ref Encoder? encoder)
    {
        encoder?.Dispose();
        encoder = null;
    }

    // ── Settings ──
    static readonly string[] Resolutions = ["1280x720", "1920x1080", "854x480"];

    void LoadSettingsIntoForm()
    {
        ResolutionBox.ItemsSource = Resolutions;
        ResolutionBox.SelectedItem = $"{_settings.Width}x{_settings.Height}";
        FpsBox.ItemsSource = new[] { 25, 30, 50, 60 };
        FpsBox.SelectedItem = _settings.Fps;
        CodecBox.ItemsSource = EncoderSettings.Codecs.Keys;
        CodecBox.SelectedItem = _settings.Codec;
        RecordFormatBox.ItemsSource = new[] { "mp4", "mkv", "mov" };
        RecordFormatBox.SelectedItem = _settings.RecordFormat;
        KbpsBox.Text = _settings.VideoKbps.ToString();
        UrlBox.Text = _settings.StreamUrl;
        KeyBox.Password = _settings.StreamKey;
        FolderBox.Text = _settings.RecordFolder;
    }

    void ReadForm()
    {
        if (ResolutionBox.SelectedItem is string r && r.Split('x') is [var w, var h])
            (_settings.Width, _settings.Height) = (int.Parse(w), int.Parse(h));
        if (FpsBox.SelectedItem is int fps) _settings.Fps = fps;
        if (CodecBox.SelectedItem is string codec) _settings.Codec = codec;
        if (RecordFormatBox.SelectedItem is string fmt) _settings.RecordFormat = fmt;
        if (int.TryParse(KbpsBox.Text, out var kbps)) _settings.VideoKbps = Math.Clamp(kbps, 300, 50000);
        _settings.StreamUrl = UrlBox.Text;
        _settings.StreamKey = KeyBox.Password;
        _settings.RecordFolder = FolderBox.Text;
    }

    void OnSaveSettings(object s, RoutedEventArgs e)
    {
        ReadForm();
        _settings.Save();
        if (_settings.Format != _format)
            MessageBox.Show(this, "Resolution and frame rate apply after LiveCore Studio restarts.", "LiveCore Studio");
    }

    void OnClosing(object? s, System.ComponentModel.CancelEventArgs e)
    {
        _stream?.Dispose();
        _record?.Dispose();
        _switcher.Dispose();
        _mixer.Dispose();
        foreach (var i in _inputs) { i.Video?.Dispose(); i.Audio?.Dispose(); }
        Thread.Sleep(1500); // let a recording finalize its file
    }
}
