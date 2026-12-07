# LiveCore Studio untuk Windows

Aplikasi Windows terpisah dari versi macOS (Swift). Workflow sama (Preview/Program, CUT/AUTO, mixer, rekam, stream),
kode dan engine berbeda. Tidak berbagi kode dengan `Sources/` dan tidak memengaruhi build Mac.

## Kelayakan & keputusan arsitektur

| Bagian | Pilihan | Alasan |
|---|---|---|
| UI | C# / .NET 8 / WPF | Native Windows, tanpa runtime tambahan (installer self-contained). |
| Capture kamera & mic | FFmpeg `dshow` (DirectShow) | Satu dependensi untuk kamera USB/UVC, capture card yang punya driver DirectShow (Elgato, Magewell, Blackmagic Desktop Video), dan mic. |
| Media file | FFmpeg (loop, real-time) | Semua format yang didukung FFmpeg. |
| Komposisi video | Di proses app, BGRA di CPU | Sederhana dan pasti jalan di semua PC. GPU (Direct3D 11) direncanakan. |
| Mixer audio | Di proses app, 48 kHz stereo, blok 10 ms | Gain dB, mute, meter peak per channel + master. |
| Encode, rekam, RTMP/RTMPS | `ffmpeg.exe` terpisah per output | x264 (CPU) atau NVENC / Quick Sync / AMF (GPU) bila ada. |

Alur: `ffmpeg (sumber) → frame BGRA → Switcher (Preview/Program, dissolve) → ffmpeg (encoder) → file / RTMP`.
Audio master dikirim ke encoder lewat named pipe. Tiap output punya proses ffmpeg sendiri, jadi stream dan rekam
bisa dinyalakan/dimatikan terpisah (biaya: encode dua kali).

NDI® adalah merek dagang terdaftar Vizrt NDI AB. LiveCore memakai NDI Runtime yang dipasang pengguna (https://ndi.video/tools), tidak membundelnya.

Lisensi: installer menyertakan `ffmpeg.exe` build GPL dari BtbN/FFmpeg-Builds sebagai program terpisah
(`ffmpeg\LICENSE.txt`, sumber di https://github.com/BtbN/FFmpeg-Builds). Kode LiveCore tidak me-link FFmpeg.

## Struktur

```
windows/
  src/LiveCore.Core/   engine tanpa UI (Ffmpeg, Sources, Switcher, Audio, Encoder, AppSettings)
  src/LiveCore.App/    UI WPF (MainWindow)
  tests/               unit test (jalan juga di Linux)
  installer/           skrip Inno Setup
```

## Status fitur (0.9.0, kandidat rilis 1.0)

Verifikasi: **L** = unit test lulus (Linux), **W** = perlu diuji di PC Windows (belum).

| Fitur | Status | Verifikasi |
|---|---|---|
| Daftar kamera & mic (DirectShow) | Implemented | W |
| Input kamera (diskala/letterbox ke format output) | Implemented | W |
| Input media file video/gambar (loop) + audionya, satu proses (A/V sinkron) | Implemented | W |
| Input stream: SRT (caller/listener), RTMP, RTSP, HLS, URL lain | Implemented | W |
| Input NDI® (pilih sumber dari jaringan, video + audio 48 kHz) | Implemented (butuh NDI Runtime terpasang) | W |
| Input warna (#RRGGBB) dan color bars | Implemented | W |
| Playlist video (berurutan, loop) | Partial (file harus berformat sama: codec, resolusi) | W |
| Input otomatis tersambung lagi 2 detik setelah putus (kamera dicabut, stream drop) | Implemented | W |
| Capture card Blackmagic DeckLink/UltraStudio, Elgato, Magewell (lewat driver DirectShow) | Implemented (lewat driver vendor) | W |
| Preview / Program, tally merah/hijau | Implemented | W |
| CUT, AUTO dengan Dissolve / Dip (lewat hitam) / Wipe, durasi ms | Implemented | L (blend, wipe), W |
| Fade to black (FTB, tombol B) | Implemented | W |
| Klik input = Preview, double-click = CUT | Implemented | W |
| Mixer audio: fader dB, mute, meter, master | Implemented | L (mix), W |
| Per input: delay (0–1000 ms), noise gate, EQ 3 band, compressor (tombol FX) | Implemented | L (DSP), W |
| Audio follow video (input hanya terdengar saat di Program, fade 250 ms) | Implemented | W |
| Limiter master −1 dBFS | Implemented | L, W |
| Meter loudness master LUFS (momentary 400 ms, short-term 3 s, BS.1770 pendekatan) | Implemented | L, W |
| Rekam lokal mp4 (aman crash) / mkv / mov, pilih folder | Implemented | W |
| Stream RTMP/RTMPS custom (URL + key), atau SRT (srt://, MPEG-TS) | Implemented | L (argumen), W |
| Stream ke beberapa tujuan sekaligus (Destinations…, satu encoder per tujuan) | Implemented | L, W |
| Rekam ISO: tiap input video ke file sendiri + audio master | Implemented (satu encoder per input; pakai encoder GPU) | W |
| Output NDI® Program + audio master ("LiveCore Studio") | Implemented (butuh NDI Runtime) | W |
| Reconnect otomatis (2 s → 30 s backoff) | Implemented | W |
| Indikator bitrate, durasi, dropped frames, reconnect | Implemented | W |
| Encoder x264 / NVENC / Quick Sync / AMF | Implemented (GPU hanya bila driver & hardware ada) | W |
| Resolusi 480p/720p/1080p, 25/30/50/60 fps, ganti lewat Apply (input dibuka ulang) | Implemented | W |
| Pengaturan tersimpan (%AppData%), stream key terenkripsi DPAPI | Implemented | W |
| Audio monitoring master ke perangkat output pilihan (WASAPI) | Implemented | W |
| Overlay gambar (PNG transparan), title lower third 2 baris, PiP (input lain di kanan bawah) | Implemented (skala nearest-neighbor) | L (komposit), W |
| Overlay halaman web (WebView2, latar transparan, ~10 fps) | Implemented | W |
| Overlay on/off: tombol atau F1–F8 | Implemented | W |
| Simpan/buka project (.lcproj: input, gain, mute, overlay) | Implemented | L, W |
| Shortcut: Enter = CUT, Space = AUTO, 1–9 = Preview | Implemented | W |
| Proses ffmpeg ikut berhenti bila app crash (Job Object) | Implemented | W |
| Chroma key input di atas Program (warna kunci, similarity, smoothness, spill) | Implemented | L, W |
| Macro: daftar perintah + hotkey, disimpan di project | Implemented | L (parser), W |
| Multiview (Preview, Program, semua input, tally) | Implemented | W |
| Program layar penuh ke monitor/proyektor lain | Implemented | W |
| Decode media file (software, hardware decode setelah 1.0) | Implemented | W |
| Komposisi GPU (Direct3D 11) | Planned (setelah 1.0; komposisi CPU paralel cukup untuk 1080p30) | — |
| Satu encode untuk stream + rekam | Planned (setelah 1.0) | — |
| DeckLink SDK langsung (tanpa DirectShow) | Planned (setelah 1.0) | — |
| Log harian + log crash (%LocalAppData%\LiveCore Studio\logs, 14 hari; stream key tidak ditulis) | Implemented | W |
| Error UI ditampilkan tanpa menutup app | Implemented | W |
| Cek pembaruan dari GitHub Releases + pasang installer baru | Implemented (manual, tombol Check for Updates) | W |
| UI Bahasa Indonesia (pilihan en/id, berlaku setelah buka ulang) | Implemented (teks tombol, label, pesan) | W |
| Indikator mesin: waktu render per frame, frame terlambat | Implemented | W |
| Installer bertanda tangan (code signing) | Blocked (butuh sertifikat) | — |

## Batasan yang diketahui

- Installer belum ditandatangani: Windows SmartScreen akan memperingatkan ("More info → Run anyway").
- Satu kamera DirectShow hanya bisa dibuka satu kali (oleh satu input).
- Bila encoder kewalahan, frame dibuang (terlihat di "dropped"); setiap frame dibuang menggeser sinkron A/V ~1 frame.
  Turunkan resolusi/bitrate atau pakai encoder GPU.
- Komposisi di CPU: 1080p60 butuh CPU kuat; 720p30 disarankan untuk tes pertama.

## Roadmap

1. **0.1 MVP** — kamera, media, Preview/Program, CUT/AUTO, mixer, rekam, RTMP.
2. **0.2** — audio monitoring, overlay gambar/teks (lower third), PiP, ganti format tanpa restart, project, shortcut, stream key terenkripsi (DPAPI).
3. **0.3** — transisi Dip/Wipe, fade to black, multiview, output fullscreen ke monitor kedua, decode hardware.
4. **0.4** — efek audio per input, delay A/V, audio follow video, limiter, LUFS.
5. **0.5** — SRT/URL in dan out, NDI in dan out, color/bars, playlist, overlay web page, input tersambung ulang otomatis.
6. **0.6** — chroma key, macro + hotkey, multi-destinasi stream, rekam ISO. Preset = file project (.lcproj).
7. **0.9 (ini)** — log + crash log, cek pembaruan, UI Bahasa Indonesia, indikator render. **1.0** dinyatakan setelah langkah uji di bawah lolos di PC Windows dan uji live 4 jam tanpa crash.

## Uji manual di PC Windows (W)

1. Install `LiveCoreStudio-x.y.z-Setup.exe` dari release `win-build-N`.
2. Pilih kamera → **Add Camera**; gambar muncul di Preview. Tambah input kedua (kamera/media).
3. Klik input → Preview; **CUT** dan **AUTO** memindahkan ke Program (tally merah/hijau benar).
4. **Add Audio** (mic) → meter bergerak; fader dan Mute berfungsi; meter Master ikut.
5. **Start Record** 1 menit → file di folder rekam bisa diputar, ada suara.
6. Isi URL + key (mis. YouTube) → **Start Stream**; status "Live", bitrate terisi; cabut internet 10 detik → "Reconnecting" lalu "Live" lagi.
7. Pilih headphone di **Monitor** → **Listen**: suara master terdengar.
8. Isi dua baris title → **Add Title**, tekan F1: lower third muncul di Program dan rekaman. **Add Image…** (PNG transparan) dan **Add as PiP** juga muncul saat di-toggle.
9. **Save Project…**, tutup app, buka lagi → **Open Project…**: input, fader, dan overlay kembali.
10. Pilih transisi Wipe/Dip → **AUTO**; tekan **B** untuk fade to black dan kembali.
11. **Multiview** menampilkan semua input dengan tally; pilih display → **Fullscreen** menampilkan Program di monitor lain.
12. **FX** di strip mic: gate memotong noise saat diam, EQ dan compressor terdengar, delay menggeser suara; centang follow video lalu CUT ke/dari input itu; meter LUFS master bergerak.
13. **Add Stream…** dengan URL SRT/RTMP dari perangkat lain → gambar + suara muncul; matikan pengirim 10 detik → input kembali sendiri.
14. Dengan NDI Runtime terpasang: pilih sumber NDI → **Add NDI**; **NDI Out** → Program terlihat di NDI Studio Monitor.
15. **Add Color…** (bars), **Add Playlist…** (2 file mp4 sejenis), **Add Web Page…** (halaman transparan) tampil benar.
16. Pilih input green screen → **Add as Key**; atur slider sampai latar hilang bersih.
17. **Edit Macros…**: `[Buka] Ctrl+1` lalu `preview 2`, `auto`, `wait 2000`, `overlay 1 on`; tekan Ctrl+1 → urutan berjalan.
18. **Destinations…** tambah tujuan kedua → **Start Stream** tampil dua baris status Live; **ISO** + **Start Record** membuat satu file per kamera.
19. Pilih bahasa **id**, buka ulang: tombol berbahasa Indonesia. **Check for Updates** menjawab versi terbaru.
20. Uji 4 jam: 2 kamera + mic, overlay, stream + rekam bersamaan; catat "late frames" dan dropped; kirim file log bila ada masalah.
21. Ganti resolusi → **Apply**: gambar kembali dalam format baru tanpa restart.

## Build

- CI: workflow `windows` (manual, atau commit dengan `[win-build]` di pesannya) → pre-release `win-build-N` berisi installer.
- Lokal (Windows, .NET 8 SDK): `dotnet run --project src/LiveCore.App` (butuh `ffmpeg.exe` di PATH).
- Baris perintah: `LiveCoreStudio.exe show.lcproj` membuka project; `--screenshot file.png` menyimpan tampilan demo (dipakai CI).
