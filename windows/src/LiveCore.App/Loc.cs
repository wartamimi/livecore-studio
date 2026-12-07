using System.Windows;
using System.Windows.Controls;

namespace LiveCore.App;

/// <summary>English UI text with an Indonesian translation, chosen in Settings (applies at start).</summary>
static class Loc
{
    public static bool Indonesian { get; set; }

    static readonly Dictionary<string, string> Id = new()
    {
        ["Add Audio"] = "Tambah Audio", ["Add Camera"] = "Tambah Kamera", ["Add Color…"] = "Tambah Warna…", ["Add Image…"] = "Tambah Gambar…",
        ["Add Media…"] = "Tambah Media…", ["Add NDI"] = "Tambah NDI", ["Add Playlist…"] = "Tambah Playlist…", ["Add Stream…"] = "Tambah Stream…",
        ["Add Title"] = "Tambah Title", ["Add Web Page…"] = "Tambah Halaman Web…", ["Add as Key"] = "Jadikan Key", ["Add as PiP"] = "Jadikan PiP",
        ["Apply"] = "Terapkan", ["Destinations…"] = "Tujuan…", ["Edit Macros…"] = "Ubah Macro…", ["Fullscreen"] = "Layar Penuh",
        ["Listen"] = "Dengar", ["Mute"] = "Bisu", ["Open Project…"] = "Buka Project…", ["Refresh Devices"] = "Muat Ulang Perangkat",
        ["Remove Input"] = "Hapus Input", ["Save Project…"] = "Simpan Project…", ["Save Settings"] = "Simpan Pengaturan",
        ["Start Record"] = "Mulai Rekam", ["Stop Record"] = "Stop Rekam", ["Start Stream"] = "Mulai Stream", ["Stop Stream"] = "Stop Stream",
        ["Chroma key…"] = "Chroma key…", ["Remove"] = "Hapus", ["Display"] = "Layar", ["Dissolve (ms)"] = "Durasi (ms)", ["Format"] = "Format",
        ["Monitor"] = "Monitor", ["Overlays"] = "Overlay", ["Record to"] = "Rekam ke", ["Stream URL"] = "URL Stream", ["Stream key"] = "Stream key",
        ["Check for Updates"] = "Cek Pembaruan", ["Language"] = "Bahasa", ["Name"] = "Nama", ["Role"] = "Jabatan", ["INPUTS"] = "INPUT", ["OVERLAYS"] = "OVERLAY", ["MACROS"] = "MACRO",
        ["A web page drawn full frame over Program (transparent background)"] = "Halaman web digambar penuh di atas Program (latar transparan)",
        ["Also record every video input to its own file"] = "Rekam juga tiap input video ke file sendiri",
        ["Chroma key the selected input over Program (green screen)"] = "Chroma key input terpilih di atas Program (green screen)",
        ["Delay, gate, EQ, compressor, follow video"] = "Delay, gate, EQ, compressor, ikut video",
        ["Fade to black (B)"] = "Fade ke hitam (B)",
        ["PNG with transparency, drawn full frame"] = "PNG transparan, digambar penuh",
        ["Program full screen on the chosen display"] = "Program layar penuh di layar terpilih",
        ["Reopens all inputs in the new format"] = "Membuka ulang semua input dalam format baru",
        ["SRT, RTMP, RTSP, HLS or any URL ffmpeg can open"] = "SRT, RTMP, RTSP, HLS atau URL lain yang bisa dibuka ffmpeg",
        ["Send Program as the NDI source 'LiveCore Studio'"] = "Kirim Program sebagai sumber NDI 'LiveCore Studio'",
        ["Show the selected input small on Program"] = "Tampilkan input terpilih kecil di Program",
        ["Stream to more places at once"] = "Stream ke beberapa tujuan sekaligus",
        ["Title, first line (name)"] = "Title, baris pertama (nama)", ["Title, second line (role)"] = "Title, baris kedua (jabatan)",
        ["Video bitrate (kbps)"] = "Bitrate video (kbps)",
        ["Chroma key is set on layers made with Add as Key."] = "Chroma key diatur pada layer yang dibuat dengan Jadikan Key.",
        ["Stop streaming and recording before changing the format."] = "Hentikan stream dan rekaman sebelum mengganti format.",
        ["This image could not be opened."] = "Gambar ini tidak bisa dibuka.",
        ["ffmpeg.exe was not found. Reinstall LiveCore Studio."] = "ffmpeg.exe tidak ditemukan. Instal ulang LiveCore Studio.",
        ["The language changes after LiveCore Studio restarts."] = "Bahasa berganti setelah LiveCore Studio dibuka ulang.",
        ["Stop streaming and recording first."] = "Hentikan stream dan rekaman dulu.",
        ["You have the newest version."] = "Ini versi terbaru.",
        ["Could not check for updates."] = "Gagal memeriksa pembaruan.",
    };

    public static string T(string en) => Indonesian && Id.TryGetValue(en, out var id) ? id : en;

    /// <summary>Translates the literal texts of a window (bound texts are left alone).</summary>
    public static void Apply(DependencyObject root)
    {
        if (!Indonesian) return;
        switch (root)
        {
            case HeaderedItemsControl { Header: string h } hc: hc.Header = T(h); break;
            case ContentControl { Content: string c } cc: cc.Content = T(c); break;
            case TextBlock tb when System.Windows.Data.BindingOperations.GetBinding(tb, TextBlock.TextProperty) is null: tb.Text = T(tb.Text); break;
        }
        if (root is FrameworkElement { ToolTip: string tip } fe) fe.ToolTip = T(tip);
        if (root is FrameworkElement { ContextMenu: { } menu }) Apply(menu);
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) Apply(child);
    }
}
