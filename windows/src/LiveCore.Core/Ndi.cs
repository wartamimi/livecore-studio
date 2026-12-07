using System.Reflection;
using System.Runtime.InteropServices;

namespace LiveCore.Core;

/// <summary>NDI® through the NDI Runtime the user installs (ndi.video). NDI® is a registered trademark of Vizrt NDI AB.</summary>
public static class Ndi
{
    const string Lib = "Processing.NDI.Lib.x64";
    const int FourCcBgrx = 'B' | 'G' << 8 | 'R' << 16 | 'X' << 24;
    const int Progressive = 1;

    static Ndi() => NativeLibrary.SetDllImportResolver(typeof(Ndi).Assembly, Resolve);

    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;
        foreach (var v in new[] { "NDI_RUNTIME_DIR_V6", "NDI_RUNTIME_DIR_V5", "NDI_RUNTIME_DIR_V4" })
            if (Environment.GetEnvironmentVariable(v) is { } dir && NativeLibrary.TryLoad(Path.Combine(dir, Lib + ".dll"), out var h)) return h;
        return IntPtr.Zero;
    }

    /// <summary>True when the NDI Runtime is installed and starts.</summary>
    public static bool Available
    {
        get
        {
            try { return NDIlib_initialize(); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
        }
    }

    /// <summary>NDI sources seen on the network within <paramref name="waitMs"/>.</summary>
    public static IReadOnlyList<string> Sources(uint waitMs = 2000)
    {
        if (!Available) return [];
        var create = new FindCreate { ShowLocal = true };
        var find = NDIlib_find_create_v2(ref create);
        try
        {
            NDIlib_find_wait_for_sources(find, waitMs);
            var list = NDIlib_find_get_current_sources(find, out var count);
            var size = Marshal.SizeOf<Source>();
            return [.. Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStringUTF8(Marshal.PtrToStructure<Source>(list + i * size).Name) ?? "")];
        }
        finally { NDIlib_find_destroy(find); }
    }

    /// <summary>Receives one NDI source into a video and/or audio source, scaled to the program format.</summary>
    public sealed class Receiver : IDisposable
    {
        readonly CancellationTokenSource _stop = new();

        public Receiver(string sourceName, OutputFormat f, VideoSource? video, AudioSource? audio) =>
            new Thread(() => Run(sourceName, f, video, audio)) { IsBackground = true, Name = "NDI " + sourceName }.Start();

        void Run(string sourceName, OutputFormat f, VideoSource? video, AudioSource? audio)
        {
            if (!Available) { Report("NDI Runtime is not installed (ndi.video/tools)."); return; }
            var name = Marshal.StringToCoTaskMemUTF8(sourceName);
            var create = new RecvCreate { Source = new Source { Name = name }, ColorFormat = 0, Bandwidth = 100, AllowFields = false };
            var recv = NDIlib_recv_create_v3(ref create);
            byte[] staging = [];
            float[] plane = [];
            byte[] pcm = [];
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var v = new VideoFrame();
                    var a = new AudioFrame();
                    switch (NDIlib_recv_capture_v2(recv, ref v, ref a, IntPtr.Zero, 500))
                    {
                        case 1 when video is not null:
                            if (staging.Length != v.XRes * v.YRes * 4) staging = new byte[v.XRes * v.YRes * 4];
                            for (var y = 0; y < v.YRes; y++) Marshal.Copy(v.Data + y * v.LineStride, staging, y * v.XRes * 4, v.XRes * 4);
                            NDIlib_recv_free_video_v2(recv, ref v);
                            var frame = video.NextBuffer(f.FrameBytes);
                            Array.Clear(frame);
                            Layer.Composite(frame, f, new Raster(staging, v.XRes, v.YRes), Fit(v.XRes, v.YRes, f), opaque: true);
                            video.Publish(frame);
                            break;
                        case 1: NDIlib_recv_free_video_v2(recv, ref v); break;
                        case 2:
                            if (audio is not null && a.SampleRate == AudioSource.Rate) audio.Write(ToPcm(a, ref plane, ref pcm));
                            else if (audio is not null) audio.Error = $"NDI audio at {a.SampleRate} Hz is not supported (48000 only).";
                            NDIlib_recv_free_audio_v2(recv, ref a);
                            break;
                    }
                }
            }
            finally
            {
                NDIlib_recv_destroy(recv);
                Marshal.FreeCoTaskMem(name);
            }

            void Report(string e) { if (video is not null) video.Error = e; if (audio is not null) audio.Error = e; }
        }

        /// <summary>Planar float (1+ channels) → interleaved stereo s16le; mono is copied to both sides.</summary>
        static ReadOnlySpan<byte> ToPcm(AudioFrame a, ref float[] plane, ref byte[] pcm)
        {
            if (plane.Length < a.Samples * 2) plane = new float[a.Samples * 2];
            if (pcm.Length < a.Samples * 4) pcm = new byte[a.Samples * 4];
            for (var c = 0; c < 2; c++)
                Marshal.Copy(a.Data + Math.Min(c, a.Channels - 1) * a.ChannelStride, plane, c * a.Samples, a.Samples);
            for (var i = 0; i < a.Samples; i++)
                for (var c = 0; c < 2; c++)
                    BitConverter.TryWriteBytes(pcm.AsSpan((i * 2 + c) * 2), (short)(Math.Clamp(plane[c * a.Samples + i], -1f, 1f) * 32767));
            return pcm.AsSpan(0, a.Samples * 4);
        }

        static Box Fit(int w, int h, OutputFormat f)
        {
            var scale = Math.Min((double)f.Width / w, (double)f.Height / h);
            int bw = (int)(w * scale), bh = (int)(h * scale);
            return new Box((f.Width - bw) / 2, (f.Height - bh) / 2, bw, bh);
        }

        public void Dispose() => _stop.Cancel();
    }

    /// <summary>Publishes Program (video + master audio) as an NDI source.</summary>
    public sealed class Sender : IDisposable
    {
        readonly IntPtr _send, _name;
        readonly OutputFormat _format;
        readonly float[] _planar = new float[AudioSource.Rate / 100 * 2];

        public Sender(string name, OutputFormat format)
        {
            if (!Available) throw new InvalidOperationException("NDI Runtime is not installed (ndi.video/tools).");
            _format = format;
            _name = Marshal.StringToCoTaskMemUTF8(name);
            var create = new SendCreate { Name = _name, ClockVideo = false, ClockAudio = false };
            _send = NDIlib_send_create(ref create);
        }

        public void SendVideo(byte[] frame)
        {
            var handle = GCHandle.Alloc(frame, GCHandleType.Pinned);
            try
            {
                var v = new VideoFrame
                {
                    XRes = _format.Width, YRes = _format.Height, FourCC = FourCcBgrx, FrameRateN = _format.Fps * 1000, FrameRateD = 1000,
                    FrameFormat = Progressive, Timecode = long.MaxValue, Data = handle.AddrOfPinnedObject(), LineStride = _format.Stride,
                };
                NDIlib_send_send_video_v2(_send, ref v);
            }
            finally { handle.Free(); }
        }

        public void SendAudio(byte[] pcm)
        {
            var samples = pcm.Length / 4;
            for (var i = 0; i < samples; i++)
            {
                _planar[i] = BitConverter.ToInt16(pcm, i * 4) / 32768f;
                _planar[samples + i] = BitConverter.ToInt16(pcm, i * 4 + 2) / 32768f;
            }
            var handle = GCHandle.Alloc(_planar, GCHandleType.Pinned);
            try
            {
                var a = new AudioFrame
                {
                    SampleRate = AudioSource.Rate, Channels = 2, Samples = samples, Timecode = long.MaxValue,
                    Data = handle.AddrOfPinnedObject(), ChannelStride = samples * 4,
                };
                NDIlib_send_send_audio_v2(_send, ref a);
            }
            finally { handle.Free(); }
        }

        public void Dispose()
        {
            NDIlib_send_destroy(_send);
            Marshal.FreeCoTaskMem(_name);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct FindCreate { [MarshalAs(UnmanagedType.U1)] public bool ShowLocal; public IntPtr Groups, ExtraIps; }
    [StructLayout(LayoutKind.Sequential)] struct Source { public IntPtr Name, Url; }
    [StructLayout(LayoutKind.Sequential)] struct RecvCreate { public Source Source; public int ColorFormat, Bandwidth; [MarshalAs(UnmanagedType.U1)] public bool AllowFields; public IntPtr RecvName; }
    [StructLayout(LayoutKind.Sequential)] struct SendCreate { public IntPtr Name, Groups; [MarshalAs(UnmanagedType.U1)] public bool ClockVideo, ClockAudio; }

    [StructLayout(LayoutKind.Sequential)]
    struct VideoFrame
    {
        public int XRes, YRes, FourCC, FrameRateN, FrameRateD;
        public float Aspect;
        public int FrameFormat;
        public long Timecode;
        public IntPtr Data;
        public int LineStride;
        public IntPtr Metadata;
        public long Timestamp;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AudioFrame
    {
        public int SampleRate, Channels, Samples;
        public long Timecode;
        public IntPtr Data;
        public int ChannelStride;
        public IntPtr Metadata;
        public long Timestamp;
    }

    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] static extern bool NDIlib_initialize();
    [DllImport(Lib)] static extern IntPtr NDIlib_find_create_v2(ref FindCreate create);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.U1)] static extern bool NDIlib_find_wait_for_sources(IntPtr find, uint timeoutMs);
    [DllImport(Lib)] static extern IntPtr NDIlib_find_get_current_sources(IntPtr find, out uint count);
    [DllImport(Lib)] static extern void NDIlib_find_destroy(IntPtr find);
    [DllImport(Lib)] static extern IntPtr NDIlib_recv_create_v3(ref RecvCreate create);
    [DllImport(Lib)] static extern int NDIlib_recv_capture_v2(IntPtr recv, ref VideoFrame video, ref AudioFrame audio, IntPtr metadata, uint timeoutMs);
    [DllImport(Lib)] static extern void NDIlib_recv_free_video_v2(IntPtr recv, ref VideoFrame video);
    [DllImport(Lib)] static extern void NDIlib_recv_free_audio_v2(IntPtr recv, ref AudioFrame audio);
    [DllImport(Lib)] static extern void NDIlib_recv_destroy(IntPtr recv);
    [DllImport(Lib)] static extern IntPtr NDIlib_send_create(ref SendCreate create);
    [DllImport(Lib)] static extern void NDIlib_send_send_video_v2(IntPtr send, ref VideoFrame video);
    [DllImport(Lib)] static extern void NDIlib_send_send_audio_v2(IntPtr send, ref AudioFrame audio);
    [DllImport(Lib)] static extern void NDIlib_send_destroy(IntPtr send);
}
