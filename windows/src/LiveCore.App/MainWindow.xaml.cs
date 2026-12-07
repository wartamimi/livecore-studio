using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveCore.Core;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace LiveCore.App;

public partial class MainWindow : Window
{
    readonly AppSettings _settings = AppSettings.Load();
    readonly ObservableCollection<InputItem> _inputs = [];
    readonly ObservableCollection<ChannelStrip> _strips = [];
    readonly AudioMonitor _monitor = new();
    Production _show = null!;
    WriteableBitmap _preview = null!, _program = null!;
    byte[]? _black;
    Window? _output, _multiview;

    public MainWindow()
    {
        InitializeComponent();
        Loc.Apply(this);
        Title = $"LiveCore Studio {Updater.Current.ToString(3)}";
        Ffmpeg.Started += ChildProcessJob.Add;
        InputList.ItemsSource = _inputs;
        Strips.ItemsSource = _strips;
        LoadSettingsIntoForm();
        TransitionBox.ItemsSource = Enum.GetValues<Transition>();
        TransitionBox.SelectedIndex = 0;
        // LiveCoreStudio.exe [show.lcproj] [--screenshot file.png]
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        var projectFile = args.FirstOrDefault(a => a.EndsWith(".lcproj", StringComparison.OrdinalIgnoreCase));
        Open(_settings.Format, projectFile is not null && System.IO.File.Exists(projectFile) ? Project.Load(projectFile) : new Project([], []));
        OnRefreshDevices(this, new RoutedEventArgs());
        if (args.IndexOf("--screenshot") is var i and >= 0 && i + 1 < args.Count) _ = Screenshot(args[i + 1]);

        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += (_, _) => RefreshUi();
        timer.Start();
    }

    /// <summary>Builds the show for a format and opens a project into it.</summary>
    void Open(OutputFormat format, Project project)
    {
        _show = new Production(format, spec => spec.Kind == LayerKind.Browser
            ? new BrowserContent(spec.Source, format, this)
            : Rasterizer.Draw(spec, format) is { } r ? new StillContent(r) : null);
        _show.Mixer.Output += _monitor.Push;
        if (TransitionBox.SelectedItem is Transition t) _show.Switcher.Kind = t;
        _preview = NewBitmap(format);
        _program = NewBitmap(format);
        _black = null;
        PreviewImage.Source = _preview;
        ProgramImage.Source = _program;
        OverlayList.ItemsSource = _show.Layers;
        MacroList.ItemsSource = _show.Macros;
        _show.Load(project);
        _inputs.Clear();
        _strips.Clear();
        _strips.Add(new ChannelStrip(_show.Mixer));
        foreach (var input in _show.Inputs) Show(input);
    }

    void Show(Input input)
    {
        _inputs.Add(new InputItem(input, _inputs.Count + 1, _show.Format));
        if (input.Audio is { } a) _strips.Insert(_strips.Count - 1, new ChannelStrip(a));
    }

    /// <summary>Demo capture for docs and CI: first input to Program, second to Preview, then the window as PNG.</summary>
    async Task Screenshot(string path)
    {
        await Task.Delay(4000);
        _show.Switcher.Cut();
        if (_inputs.Count > 1) InputList.SelectedIndex = 1;
        await Task.Delay(4000);
        var root = (FrameworkElement)Content;
        var area = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
        var canvas = new DrawingVisual();
        using (var dc = canvas.RenderOpen())
        {
            dc.DrawRectangle((Brush)FindResource("Window"), null, area);
            dc.DrawRectangle(new VisualBrush(root), null, area);
        }
        var image = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        image.Render(canvas);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } };
        using (var file = System.IO.File.Create(path)) png.Save(file);
        Close();
    }

    static WriteableBitmap NewBitmap(OutputFormat f) => new(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null);

    void RefreshUi()
    {
        Draw(_preview, _show.Switcher.Preview?.Latest);
        Draw(_program, _show.Switcher.ProgramFrame);
        foreach (var s in _strips) s.Refresh();
        foreach (var i in _inputs) i.Refresh(_show.Switcher);
        StreamStatus.Text = _show.Streams.Length == 0 ? "Stream: off" : string.Join("\n", _show.Streams.Select((e, i) => Describe($"Stream {i + 1}", e)));
        RecordStatus.Text = Describe("Record", _show.Record) + (_show.Isos.Length > 0 ? $"  + {_show.Isos.Length} ISO" : "");
        EngineStatus.Text = $"Render {_show.Switcher.RenderMs:0.0} ms · late frames {_show.Switcher.LateFrames} · {_show.Format.Width}x{_show.Format.Height} {_show.Format.Fps} fps";
    }

    void Draw(WriteableBitmap bitmap, byte[]? frame)
    {
        var f = _show.Format;
        bitmap.WritePixels(new Int32Rect(0, 0, f.Width, f.Height), frame ?? (_black ??= new byte[f.FrameBytes]), f.Stride, 0);
    }

    static string Describe(string label, Encoder? e) => e is null ? $"{label}: off" :
        $"{label}: {e.Status}  {e.Uptime:hh\\:mm\\:ss}  {e.Kbps:0} kbps  dropped {e.DroppedFrames}" +
        (e.Reconnects > 0 ? $"  reconnects {e.Reconnects}" : "") + (e.LastError is null ? "" : $"\n{e.LastError}");

    // ── Switching ──
    void OnCut(object s, RoutedEventArgs e) => _show.Switcher.Cut();

    void OnAuto(object s, RoutedEventArgs e)
    {
        if (int.TryParse(DurationBox.Text, out var ms)) _show.Switcher.TransitionDuration = TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, 10000));
        _show.Switcher.Auto();
    }

    void OnTransitionKind(object s, RoutedEventArgs e)
    {
        if (TransitionBox.SelectedItem is Transition t && _show is not null) _show.Switcher.Kind = t;
    }

    void OnFadeToBlack(object s, RoutedEventArgs e)
    {
        if (int.TryParse(DurationBox.Text, out var ms)) _show.Switcher.TransitionDuration = TimeSpan.FromMilliseconds(Math.Clamp(ms, 0, 10000));
        _show.Switcher.FadeToBlack = FtbButton.IsChecked == true;
    }

    void OnInputSelected(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is InputItem { Input.Video: { } v }) _show.Switcher.Preview = v;
    }

    void OnInputDoubleClick(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is InputItem { Input.Video: not null }) _show.Switcher.Cut();
    }

    /// <summary>Enter = CUT, Space = AUTO, B = fade to black, 1–9 = Preview input, F1–F8 = overlay on/off. Ignored while typing.</summary>
    void OnShortcut(object s, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or PasswordBox) return;
        foreach (var m in _show.Macros)
            if (m.Hotkey.Length > 0 && Gesture(m.Hotkey) is { } g && g.Matches(null, e)) { e.Handled = true; Run(m); return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Enter) OnCut(s, e);
        else if (key == Key.Space) OnAuto(s, e);
        else if (key == Key.B) { FtbButton.IsChecked ^= true; OnFadeToBlack(s, e); }
        else if (key is >= Key.D1 and <= Key.D9) InputList.SelectedIndex = Math.Min(key - Key.D1, _inputs.Count - 1);
        else if (key is >= Key.F1 and <= Key.F8 && key - Key.F1 < _show.Layers.Count) _show.Layers[key - Key.F1].Visible ^= true;
        else return;
        e.Handled = true;
    }

    static KeyGesture? Gesture(string text)
    {
        try { return new KeyGestureConverter().ConvertFromInvariantString(text) as KeyGesture; }
        catch (Exception e) when (e is NotSupportedException or ArgumentException) { return null; }
    }

    // ── Macros ──
    void OnRunMacro(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement { DataContext: MacroSpec m }) Run(m);
    }

    async void Run(MacroSpec macro)
    {
        try
        {
            await Macro.Run(macro.Script, _show, (what, start) =>
            {
                var button = what == "stream" ? StreamButton : RecordButton;
                if (button.IsChecked == start) return;
                button.IsChecked = start;
                if (what == "stream") OnStream(button, new RoutedEventArgs()); else OnRecord(button, new RoutedEventArgs());
            });
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { MessageBox.Show(this, $"{macro.Name}: {ex.Message}", "LiveCore Studio"); }
    }

    void OnEditMacros(object s, RoutedEventArgs e)
    {
        const string help = "One macro per block: a line \"[Name] Hotkey\" (hotkey optional, e.g. Ctrl+1 or F9), then one command per line: " +
            "preview N, program N, cut, auto, transition dissolve|dip|wipe [ms], ftb on|off|toggle, overlay O on|off|toggle, " +
            "mute N, unmute N, volume N dB, wait ms, stream start|stop, record start|stop. N = input number, O = overlay number. Saved with the project.";
        var text = TextEditor.Edit(this, "Macros", help, Macro.Format(_show.Macros), t =>
        {
            try { Macro.ParseAll(t); return null; }
            catch (FormatException ex) { return ex.Message; }
        });
        if (text is null) return;
        _show.Macros.Clear();
        foreach (var m in Macro.ParseAll(text)) _show.Macros.Add(m);
    }

    // ── Inputs ──
    async void OnRefreshDevices(object s, RoutedEventArgs e)
    {
        MonitorList.ItemsSource = AudioMonitor.Devices();
        MonitorList.SelectedIndex = 0;
        DisplayList.ItemsSource = OutputWindow.Displays();
        DisplayList.SelectedIndex = DisplayList.Items.Count - 1;
        _ = Task.Run(() => Ndi.Sources()).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            NdiList.ItemsSource = t.Result;
            NdiList.SelectedIndex = 0;
        }));
        try
        {
            var devices = await Ffmpeg.ListDevicesAsync();
            CameraList.ItemsSource = devices.Where(d => d.IsVideo).ToList();
            MicList.ItemsSource = devices.Where(d => !d.IsVideo).ToList();
            CameraList.SelectedIndex = MicList.SelectedIndex = 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, Loc.T("ffmpeg.exe was not found. Reinstall LiveCore Studio."), "LiveCore Studio");
        }
    }

    void OnAddCamera(object s, RoutedEventArgs e)
    {
        if (CameraList.SelectedItem is Device d) Show(_show.Add(new InputSpec(InputKind.Camera, d.Name)));
    }

    void OnAddMic(object s, RoutedEventArgs e)
    {
        if (MicList.SelectedItem is Device d) Show(_show.Add(new InputSpec(InputKind.Microphone, d.Name)));
    }

    void OnAddMedia(object s, RoutedEventArgs e)
    {
        if (PickFile("Media|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.mp3;*.wav;*.m4a;*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*") is { } path)
            Show(_show.Add(new InputSpec(InputKind.File, path)));
    }

    void OnAddPlaylist(object s, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Video|*.mp4;*.mov;*.mkv;*.avi;*.webm|All files|*.*", Multiselect = true };
        if (dialog.ShowDialog(this) == true) Show(_show.Add(new InputSpec(InputKind.Playlist, string.Join('|', dialog.FileNames))));
    }

    void OnAddStream(object s, RoutedEventArgs e)
    {
        if (Prompt.Ask(this, "Stream URL (srt://host:port?mode=caller, srt://:9000?mode=listener, rtmp://, rtsp://, https://…m3u8)", "srt://") is { } url)
            Show(_show.Add(new InputSpec(InputKind.Stream, url)));
    }

    void OnAddNdi(object s, RoutedEventArgs e)
    {
        if (NdiList.SelectedItem is string name) Show(_show.Add(new InputSpec(InputKind.Ndi, name)));
    }

    void OnAddColor(object s, RoutedEventArgs e)
    {
        if (Prompt.Ask(this, "Colour as #RRGGBB, or bars for colour bars", "bars") is { } color)
            Show(_show.Add(new InputSpec(InputKind.Color, color)));
    }

    void OnRemoveInput(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is not InputItem item) return;
        if (item.Input.Audio is { } a) _strips.Remove(_strips.First(x => x.Channel == a));
        _inputs.Remove(item);
        _show.Remove(item.Input);
    }

    // ── Overlays ──
    void OnAddPip(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is not InputItem { Input.Video: not null } item) return;
        var f = _show.Format;
        int w = f.Width / 3, h = f.Height / 3, m = f.Height / 25;
        _show.AddLayer(new LayerSpec(LayerKind.Pip, item.Input.Name, new Box(f.Width - w - m, f.Height - h - m, w, h)));
    }

    void OnAddKey(object s, RoutedEventArgs e)
    {
        if (InputList.SelectedItem is not InputItem { Input.Video: not null } item) return;
        var layer = _show.AddLayer(new LayerSpec(LayerKind.Pip, item.Input.Name, Box.Full(_show.Format)) { Key = new ChromaKey() });
        if (layer?.Spec.Key is { } key) SettingsWindow.ForKey(item.Input.Name, key).ShowFor(this);
    }

    void OnKeySettings(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement { DataContext: Layer { Spec.Key: { } key } layer }) SettingsWindow.ForKey(layer.Name, key).ShowFor(this);
        else MessageBox.Show(this, Loc.T("Chroma key is set on layers made with Add as Key."), "LiveCore Studio");
    }

    void OnAddTitle(object s, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TitleLine1.Text)) return;
        _show.AddLayer(new LayerSpec(LayerKind.Title, TitleLine1.Text.Trim(), Box.Full(_show.Format), TitleLine2.Text.Trim()));
    }

    void OnAddImage(object s, RoutedEventArgs e)
    {
        if (PickFile("Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif") is { } path &&
            _show.AddLayer(new LayerSpec(LayerKind.Image, path, Box.Full(_show.Format))) is null)
            MessageBox.Show(this, Loc.T("This image could not be opened."), "LiveCore Studio");
    }

    void OnAddWebPage(object s, RoutedEventArgs e)
    {
        if (Prompt.Ask(this, "Web page URL (drawn full frame; use a transparent background)", "https://") is { } url)
            _show.AddLayer(new LayerSpec(LayerKind.Browser, url, Box.Full(_show.Format)));
    }

    void OnRemoveOverlay(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement { DataContext: Layer layer }) _show.RemoveLayer(layer);
    }

    // ── Outputs ──
    void OnStream(object s, RoutedEventArgs e)
    {
        ReadForm();
        if (StreamButton.IsChecked == true) _show.StartStreams(_settings.Destinations, _settings.Encoder);
        else _show.StopStreams();
        StreamButton.Content = Loc.T(_show.Streams.Length == 0 ? "Start Stream" : "Stop Stream");
    }

    void OnRecord(object s, RoutedEventArgs e)
    {
        ReadForm();
        if (RecordButton.IsChecked == true)
        {
            System.IO.Directory.CreateDirectory(_settings.RecordFolder);
            _show.StartRecord(System.IO.Path.Combine(_settings.RecordFolder, $"LiveCore {DateTime.Now:yyyy-MM-dd HH-mm-ss}.{_settings.RecordFormat}"), _settings.Encoder, IsoBox.IsChecked == true);
        }
        else _show.StopRecord();
        RecordButton.Content = Loc.T(_show.Record is null ? "Start Record" : "Stop Record");
    }

    void OnDestinations(object s, RoutedEventArgs e)
    {
        var text = TextEditor.Edit(this, "Extra stream destinations",
            "One per line: URL, a space, then the stream key (srt:// needs no key). The main URL and key above are always used too.",
            string.Join("\n", _settings.ExtraDestinations), _ => null);
        if (text is null) return;
        _settings.ExtraDestinations = [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        _settings.Save();
    }

    void OnAudioFx(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement { DataContext: ChannelStrip { Source: { } source } })
            SettingsWindow.ForAudio(source.Name, source.Fx.Settings).ShowFor(this);
    }

    void OnMonitor(object s, RoutedEventArgs e)
    {
        if (MonitorButton.IsChecked == true && MonitorList.SelectedItem is MMDevice device) _monitor.Start(device);
        else { _monitor.Stop(); MonitorButton.IsChecked = false; }
    }

    void OnOutputWindow(object s, RoutedEventArgs e)
    {
        _output?.Close();
        _output = null;
        if (OutputButton.IsChecked != true || DisplayList.SelectedIndex < 0) { OutputButton.IsChecked = false; return; }
        _output = new OutputWindow(_show, DisplayList.SelectedIndex, this) { Owner = this };
        _output.Closed += (_, _) => { _output = null; OutputButton.IsChecked = false; };
        _output.Show();
    }

    void OnNdiOut(object s, RoutedEventArgs e)
    {
        if (NdiOutButton.IsChecked != true) { _show.StopNdi(); return; }
        try { _show.StartNdi("LiveCore Studio"); }
        catch (InvalidOperationException ex)
        {
            NdiOutButton.IsChecked = false;
            MessageBox.Show(this, ex.Message, "LiveCore Studio");
        }
    }

    void OnMultiview(object s, RoutedEventArgs e)
    {
        _multiview?.Close();
        _multiview = new MultiviewWindow(_show) { Owner = this };
        _multiview.Show();
    }

    // ── Settings and projects ──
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
        IsoBox.IsChecked = _settings.IsoRecording;
        LanguageBox.ItemsSource = new[] { "en", "id" };
        LanguageBox.SelectedItem = _settings.Language;
    }

    void OnLanguage(object s, RoutedEventArgs e)
    {
        if (LanguageBox.SelectedItem is not string lang || lang == _settings.Language) return;
        _settings.Language = lang;
        _settings.Save();
        MessageBox.Show(this, Loc.T("The language changes after LiveCore Studio restarts."), "LiveCore Studio");
    }

    async void OnCheckUpdates(object s, RoutedEventArgs e)
    {
        try
        {
            if (await Updater.FindNewerAsync() is not { } update) { MessageBox.Show(this, Loc.T("You have the newest version."), "LiveCore Studio"); return; }
            if (_show.IsOutputting) { MessageBox.Show(this, Loc.T("Stop streaming and recording first."), "LiveCore Studio"); return; }
            if (MessageBox.Show(this, $"LiveCore Studio {update.Version} — install now?", "LiveCore Studio", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                await Updater.InstallAsync(update.Url);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or System.IO.IOException or TaskCanceledException)
        {
            MessageBox.Show(this, Loc.T("Could not check for updates.") + "\n" + ex.Message, "LiveCore Studio");
        }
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
        _settings.IsoRecording = IsoBox.IsChecked == true;
    }

    void OnSaveSettings(object s, RoutedEventArgs e)
    {
        ReadForm();
        _settings.Save();
    }

    void OnApplyFormat(object s, RoutedEventArgs e)
    {
        ReadForm();
        if (_settings.Format == _show.Format) return;
        if (_show.IsOutputting)
        {
            MessageBox.Show(this, Loc.T("Stop streaming and recording before changing the format."), "LiveCore Studio");
            return;
        }
        _settings.Save();
        Reopen(_settings.Format, _show.Snapshot());
    }

    void OnOpenProject(object s, RoutedEventArgs e)
    {
        if (_show.IsOutputting || PickFile("LiveCore project|*.lcproj") is not { } path) return;
        Reopen(_show.Format, Project.Load(path));
    }

    void Reopen(OutputFormat format, Project project)
    {
        _output?.Close();
        _multiview?.Close();
        FtbButton.IsChecked = NdiOutButton.IsChecked = false;
        _show.Mixer.Output -= _monitor.Push;
        _show.Dispose();
        Open(format, project);
    }

    void OnSaveProject(object s, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "LiveCore project|*.lcproj", FileName = "Show.lcproj" };
        if (dialog.ShowDialog(this) == true) _show.Snapshot().Save(dialog.FileName);
    }

    string? PickFile(string filter)
    {
        var dialog = new OpenFileDialog { Filter = filter };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    void OnClosing(object? s, System.ComponentModel.CancelEventArgs e)
    {
        _monitor.Dispose();
        _show.Dispose();
        Thread.Sleep(1500); // let a recording finalize its file
    }
}
