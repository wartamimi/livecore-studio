#if os(macOS)
import AppKit
import SwiftUI
import LiveCoreCore
import LiveCoreEngine

/// Large view of one input (its whole scene, at output resolution) opened from the fullscreen
/// button on an input tile. Transparent areas show a checkerboard.
struct SourceViewerWindow: View {
    @EnvironmentObject var model: AppModel

    var body: some View {
        VStack(spacing: 0) {
            ZStack {
                Checkerboard(cell: 12)
                PixelBufferView(feed: model.viewerFeed, transparent: true)
            }
            .aspectRatio(CGFloat(model.outputFormat.size.width) / CGFloat(max(1, model.outputFormat.size.height)), contentMode: .fit)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Color.black)
            HStack(spacing: Theme.spaceS) {
                if let id = model.viewerInput, let info = model.inputs.first(where: { $0.id == id }) {
                    Text("\(info.number)  \(info.name)").font(.system(size: Theme.sizeM, weight: .semibold))
                    Spacer()
                    Button(L10n.t("inputs.preview")) { model.preview(id) }
                    Button(L10n.t("inputs.cutdirect")) { model.cutDirect(id) }
                } else {
                    Text(L10n.t("viewer.none")).foregroundStyle(Theme.textDim)
                    Spacer()
                }
                Button { NSApp.keyWindow?.toggleFullScreen(nil) } label: {
                    Label(L10n.t("fullscreen.button"), systemImage: "arrow.up.left.and.arrow.down.right")
                }
                .help(L10n.t("viewer.fullscreen_help"))
            }
            .padding(Theme.spaceS)
        }
        .background(Backdrop())
        .onDisappear { model.closeViewer() }
    }
}

/// Camera / capture card settings: device, format (size and frame rate), mirroring and the
/// device's own audio. Used when adding the input and afterwards from its menu.
struct CaptureCardSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    /// Input being edited, nil when adding a new one.
    let editing: InputID?
    @State private var deviceID: String = ""
    @State private var formats: [CaptureFormatCandidate] = []
    @State private var size: String = "auto"        // "auto" or "WxH"
    @State private var fps: Double = 0               // 0 = automatic
    @State private var mirror = false
    @State private var audioUID: String = ""
    // Advanced
    @State private var showAdvanced = false
    @State private var codec = ""                    // "" = automatic
    @State private var bufferFrames = false
    @State private var range: InputAdjust.RangeFix = .none
    @State private var deinterlace = false

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.spaceS) {
            DialogTitle("video", editing == nil ? L10n.t("capturecard.add_title") : L10n.t("capturecard.edit_title"))
            Form {
                Picker(L10n.t("capturecard.device"), selection: $deviceID) {
                    if model.videoDevices.isEmpty { Text(L10n.t("inputs.no_cameras")).tag("") }
                    ForEach(model.videoDevices) { d in
                        if editing == nil, let used = model.cameraInUse(d.id) {
                            Text(L10n.f("inputs.in_use_item", d.name, used)).tag(d.id)
                        } else {
                            Text(d.name).tag(d.id)
                        }
                    }
                }
                .disabled(editing != nil)
                if editing == nil {
                    HStack {
                        Button { model.refreshDevices() } label: { Label(L10n.t("capturecard.refresh"), systemImage: "arrow.clockwise") }
                            .controlSize(.small)
                        Text(L10n.t("capturecard.kinds")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
                    }
                }
                if editing == nil, let used = model.cameraInUse(deviceID) {
                    Text(L10n.f("inputs.already_used", used)).font(Theme.fontS).foregroundStyle(Theme.warning)
                }
                Picker(L10n.t("capturecard.resolution"), selection: $size) {
                    Text(L10n.f("capturecard.auto", model.outputFormat.size.width, model.outputFormat.size.height)).tag("auto")
                    ForEach(sizes, id: \.self) { s in Text(s.replacingOccurrences(of: "x", with: " × ")).tag(s) }
                }
                Picker(L10n.t("capturecard.framerate"), selection: $fps) {
                    Text(L10n.f("capturecard.auto_fps", model.outputFormat.frameRate)).tag(0.0)
                    ForEach(rates, id: \.self) { r in Text(r.truncatingRemainder(dividingBy: 1) == 0 ? "\(Int(r)) fps" : String(format: "%.2f fps", r)).tag(r) }
                }
                Toggle(L10n.t("capturecard.mirror"), isOn: $mirror)
                if editing == nil {
                    Picker(L10n.t("capturecard.audio"), selection: $audioUID) {
                        Text(L10n.t("capturecard.no_audio")).tag("")
                        ForEach(model.audioDevices) { d in Text(d.name).tag(d.id) }
                    }
                }
                if let id = editing, let cam = model.cameraSource(id) {
                    LabeledContent(L10n.t("capturecard.status")) { Text(cam.status.label).foregroundStyle(Theme.textDim) }
                }
                DisclosureGroup(L10n.t("capturecard.advanced"), isExpanded: $showAdvanced) { advanced }
            }
            .formStyle(.grouped)
            Text(L10n.t("capturecard.note")).font(Theme.fontS).foregroundStyle(Theme.textDim)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button(L10n.t("settings.cancel")) { dismiss() }
                Button(editing == nil ? L10n.t("common.add") : L10n.t("settings.apply")) {
                    let id = editing ?? model.addCamera(uniqueID: deviceID, config: config, audioUID: audioUID.isEmpty ? nil : audioUID)
                    if editing != nil, let id { model.updateCamera(id, config: config) }
                    if let id { model.setSignalFixes(id, range: range, deinterlace: deinterlace) }
                    dismiss()
                }
                .disabled(deviceID.isEmpty || (editing == nil && model.cameraInUse(deviceID) != nil))
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(Theme.spaceL)
        .frame(width: 500)
        .onAppear(perform: load)
        .onChange(of: size) { _ in if !codecs.contains(codec) { codec = "" } }
        .onChange(of: deviceID) { _ in
            formats = model.captureFormats(uniqueID: deviceID)
            if !codecs.contains(codec) { codec = "" }
            if !sizes.contains(size) { size = "auto" }
            // Capture cards usually expose their audio as a device with a similar name.
            if editing == nil, let name = model.videoDevices.first(where: { $0.id == deviceID })?.name {
                let audio = model.audioDevices
                audioUID = CaptureAudioMatch.partner(videoName: name, audioNames: audio.map(\.name)).map { audio[$0].id } ?? ""
            }
        }
    }

    // MARK: Advanced

    @ViewBuilder private var advanced: some View {
        Picker(L10n.t("capturecard.codec"), selection: $codec) {
            Text(L10n.t("capturecard.codec_auto")).tag("")
            ForEach(codecs, id: \.self) { c in Text(CaptureCodec.label(c)).tag(c) }
        }
        .help(L10n.t("capturecard.codec_help"))
        if !codec.isEmpty {
            Text(L10n.t(CaptureCodec.isUncompressed(codec) ? "capturecard.codec_uncompressed_note" : "capturecard.codec_compressed_note"))
                .font(Theme.fontXS).foregroundStyle(Theme.textDim).fixedSize(horizontal: false, vertical: true)
        }
        Picker(L10n.t("capturecard.range"), selection: $range) {
            Text(L10n.t("capturecard.range_none")).tag(InputAdjust.RangeFix.none)
            Text(L10n.t("capturecard.range_expand")).tag(InputAdjust.RangeFix.limitedToFull)
            Text(L10n.t("capturecard.range_compress")).tag(InputAdjust.RangeFix.fullToLimited)
        }
        .help(L10n.t("capturecard.range_help"))
        Toggle(L10n.t("capturecard.deinterlace"), isOn: $deinterlace).help(L10n.t("capturecard.deinterlace_help"))
        Toggle(L10n.t("capturecard.buffer"), isOn: $bufferFrames).help(L10n.t("capturecard.buffer_help"))
        if let id = editing, let cam = model.cameraSource(id) {
            TimelineView(.periodic(from: .now, by: 1)) { _ in
                let s = cam.signalStats
                LabeledContent(L10n.t("capturecard.signal")) {
                    Text(L10n.f("capturecard.signal_value", s.size, CaptureCodec.label(s.codec), s.fps, s.dropped as Int))
                        .font(.system(size: Theme.sizeS).monospacedDigit()).foregroundStyle(Theme.textDim)
                        .multilineTextAlignment(.trailing)
                }
            }
            Button(L10n.t("capturecard.restart")) { cam.restartDevice() }.help(L10n.t("capturecard.restart_help"))
        }
    }

    /// Device formats offered at the chosen size (all sizes when automatic).
    private var codecs: [String] {
        let chosen = parsedSize
        var out: [String] = []
        for f in formats where !f.codec.isEmpty && (chosen == nil || (f.width == chosen!.0 && f.height == chosen!.1)) {
            if !out.contains(f.codec) { out.append(f.codec) }
        }
        return out.sorted { (CaptureCodec.isUncompressed($0) ? 0 : 1, $0) < (CaptureCodec.isUncompressed($1) ? 0 : 1, $1) }
    }

    private var sizes: [String] {
        var seen = Set<String>(), out: [(Int, Int)] = []
        for f in formats where seen.insert("\(f.width)x\(f.height)").inserted { out.append((f.width, f.height)) }
        return out.sorted { $0.0 * $0.1 > $1.0 * $1.1 }.map { "\($0.0)x\($0.1)" }
    }

    private var rates: [Double] {
        let chosen = parsedSize
        let list = formats.filter { chosen == nil || ($0.width == chosen!.0 && $0.height == chosen!.1) }
        var out: [Double] = []
        for f in list { for r in f.offeredFrameRates where !out.contains(where: { abs($0 - r) < 0.05 }) { out.append(r) } }
        // 24 / 25 fps always available (0.63.4); devices without them drop frames from a faster rate.
        for r in CaptureFormatPicker.alwaysOfferedRates where !out.contains(where: { abs($0 - r) < 0.05 }) { out.append(r) }
        return out.sorted()
    }

    private var parsedSize: (Int, Int)? {
        let p = size.split(separator: "x")
        guard p.count == 2, let w = Int(p[0]), let h = Int(p[1]) else { return nil }
        return (w, h)
    }

    private var config: CaptureConfig {
        CaptureConfig(width: parsedSize?.0, height: parsedSize?.1, frameRate: fps > 0 ? fps : nil, mirror: mirror,
                      codec: codec.isEmpty ? nil : codec, bufferFrames: bufferFrames ? true : nil)
    }

    private func load() {
        model.refreshDevices()
        if let id = editing, let cam = model.cameraSource(id) {
            deviceID = cam.deviceUniqueID
            let c = cam.config
            if let w = c.width, let h = c.height { size = "\(w)x\(h)" }
            fps = c.frameRate ?? 0
            mirror = c.mirror
            codec = c.codec ?? ""
            bufferFrames = c.bufferFrames == true
            let a = model.adjust(of: id)
            range = a.range
            deinterlace = a.deinterlace
            showAdvanced = !codec.isEmpty || bufferFrames || range != .none || deinterlace
        } else if deviceID.isEmpty {
            // The first device not used by another input.
            deviceID = model.videoDevices.first { model.cameraInUse($0.id) == nil }?.id ?? model.videoDevices.first?.id ?? ""
        }
        formats = model.captureFormats(uniqueID: deviceID)
    }
}
/// Colour correction and orientation of one input, applied live (vMix input colour correction).
/// `embedded` (Properties › Colour): no title and OK button, and the width follows the window.
/// LUT, mask and wave moved to Properties › Animation in 0.62.0.
struct InputAdjustSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let input: InputID
    var embedded = false
    @State private var a = InputAdjust()

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.spaceS) {
            if !embedded {
                Text("\(L10n.t("adjust.title")) — \(model.inputs.first { $0.id == input }?.name ?? "")").font(Theme.fontHeadline)
            }
            Form {
                row(L10n.t("adjust.brightness"), \.brightness, -0.5...0.5, "%+.2f")
                row(L10n.t("adjust.contrast"), \.contrast, 0...2, "%.2f")
                row(L10n.t("adjust.saturation"), \.saturation, 0...2, "%.2f")
                row(L10n.t("adjust.gamma"), \.gamma, 0.5...2, "%.2f")
                Toggle(L10n.t("adjust.flip_h"), isOn: binding(\.flipHorizontal))
                Toggle(L10n.t("adjust.flip_v"), isOn: binding(\.flipVertical))
                Picker(L10n.t("adjust.rotation"), selection: binding(\.rotation)) {
                    Text("0°").tag(0); Text("90°").tag(90); Text("180°").tag(180); Text("270°").tag(270)
                }
                .pickerStyle(.segmented)
                Text(L10n.t("adjust.rotate_hint")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
                if !embedded {
                    MotionSection(adjust: Binding(get: { a }, set: { a = $0; model.setAdjust(input, $0) }))
                    MaskWaveSection(adjust: Binding(get: { a }, set: { a = $0; model.setAdjust(input, $0) }))
                    LUTSection(input: input, adjust: $a)
                }
            }
            .formStyle(.grouped)
            .frame(minHeight: embedded ? 0 : 420)
            HStack {
                Button(L10n.t("adjust.reset")) {
                    // Reset keeps the Animation page (LUT, mask, wave, motion) as it is.
                    var r = a.resetKeepingSignalFixes
                    r.lut = a.lut; r.lutStrength = a.lutStrength; r.mask = a.mask; r.wave = a.wave; r.motion = a.motion
                    a = r; model.setAdjust(input, a)
                }
                Spacer()
                if !embedded { Button(L10n.t("common.ok")) { dismiss() }.keyboardShortcut(.defaultAction) }
            }
        }
        .padding(embedded ? 12 : 16)
        .frame(minWidth: embedded ? 360 : 420, idealWidth: embedded ? nil : 460, maxWidth: embedded ? .infinity : 520)
        .onAppear {
            a = model.adjust(of: input)
            model.preview(input)
        }
    }

    private func binding<T>(_ path: WritableKeyPath<InputAdjust, T>) -> Binding<T> {
        Binding(get: { a[keyPath: path] }, set: { v in a[keyPath: path] = v; model.setAdjust(input, a) })
    }

    private func row(_ label: String, _ path: WritableKeyPath<InputAdjust, Double>, _ range: ClosedRange<Double>, _ fmt: String) -> some View {
        LabeledContent(label) {
            SoftSlider(value: binding(path), in: range)
            Text(String(format: fmt, a[keyPath: path])).monospacedDigit().frame(width: 50, alignment: .trailing)
        }
    }
}

/// Add or edit a photo slideshow: a folder (or picked images), time per photo, cross-fade, loop.
struct SlideshowSheet: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    let editing: InputID?
    @State private var urls: [URL] = []
    @State private var interval = 5.0
    @State private var fade = 1.0
    @State private var loop = true
    @State private var kenBurns = false
    @State private var folder: URL?
    @State private var look = SlideshowLook()
    @State private var templateID = ""

    var body: some View {
        VStack(alignment: .leading, spacing: Theme.spaceS) {
            DialogTitle("photo.stack", L10n.t("slideshow.title"))
            HStack {
                Button(L10n.t("slideshow.pick_folder")) { if let f = model.pickFolder() { folder = f; urls = SlideshowSource.images(inFolder: f) } }
                Button(L10n.t("slideshow.pick_images")) { let u = model.pickImages(); if !u.isEmpty { urls = u; folder = nil } }
                Spacer()
                Text(L10n.f("slideshow.count", "\(urls.count)")).foregroundStyle(Theme.textDim)
            }
            if !urls.isEmpty {
                Text(urls.prefix(6).map(\.lastPathComponent).joined(separator: ", ") + (urls.count > 6 ? ", …" : ""))
                    .font(Theme.fontXS).foregroundStyle(Theme.textDim).lineLimit(2)
            }
            Text(L10n.t("slideshow.templates")).font(.system(size: Theme.sizeS, weight: .semibold))
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 96), spacing: Theme.spaceS)], spacing: Theme.spaceS) {
                ForEach(SlideshowTemplate.all, id: \.id) { t in
                    Button {
                        templateID = t.id; look = t.look; interval = t.interval; fade = t.fade; kenBurns = t.kenBurns; loop = t.loop
                    } label: {
                        Text(L10n.t("slideshow.tpl.\(t.id)")).font(.system(size: Theme.sizeS, weight: .medium))
                            .frame(maxWidth: .infinity).padding(.vertical, Theme.spaceS)
                            .background(templateID == t.id ? Theme.accent.opacity(Theme.alphaSelected) : Theme.panelRaised)
                            .clipShape(RoundedRectangle(cornerRadius: Theme.radiusM, style: .continuous))
                    }
                    .buttonStyle(.plain)
                }
            }
            Form {
                Picker(L10n.t("slideshow.fit"), selection: $look.fit) {
                    ForEach(SlideshowLook.Fit.allCases, id: \.self) { Text(L10n.t("slideshow.fit.\($0.rawValue)")).tag($0) }
                }
                Picker(L10n.t("slideshow.transition"), selection: $look.transition) {
                    ForEach(SlideshowLook.Transition.allCases, id: \.self) { Text(L10n.t("slideshow.tr.\($0.rawValue)")).tag($0) }
                }
                Picker(L10n.t("slideshow.frame"), selection: $look.frame) {
                    ForEach(SlideshowLook.Frame.allCases, id: \.self) { Text(L10n.t("slideshow.frame.\($0.rawValue)")).tag($0) }
                }
                ColorPicker(L10n.t("slideshow.background"), selection: Binding(
                    get: { let c = ProjectColor(hex: look.backgroundHex) ?? ProjectColor(r: 0, g: 0, b: 0)
                           return Color(.sRGB, red: c.r, green: c.g, blue: c.b) },
                    set: { c in let n = NSColor(c).usingColorSpace(.sRGB) ?? .black
                           look.backgroundHex = ProjectColor(r: Double(n.redComponent), g: Double(n.greenComponent), b: Double(n.blueComponent)).hex }),
                    supportsOpacity: false)
                LabeledContent(L10n.t("slideshow.interval")) {
                    SoftSlider(value: $interval, in: 1...60, step: 0.5)
                    Text(String(format: "%.1f s", interval)).monospacedDigit().frame(width: 60, alignment: .trailing)
                }
                LabeledContent(L10n.t("slideshow.fade")) {
                    SoftSlider(value: $fade, in: 0...5, step: 0.25)
                    Text(String(format: "%.2f s", fade)).monospacedDigit().frame(width: 60, alignment: .trailing)
                }
                Toggle(L10n.t("slideshow.loop"), isOn: $loop)
                Toggle(L10n.t("slideshow.kenburns"), isOn: $kenBurns)
            }
            .formStyle(.grouped)
            if folder != nil {
                Text(L10n.t("slideshow.watch_hint")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
            }
            HStack {
                Spacer()
                Button(L10n.t("settings.cancel")) { dismiss() }
                Button(editing == nil ? L10n.t("common.add") : L10n.t("settings.apply")) {
                    if let id = editing {
                        model.slideshowSource(id)?.update(urls: urls, interval: interval, fade: fade, loop: loop,
                                                          kenBurns: kenBurns, folder: folder)
                        model.slideshowSource(id)?.look = look
                    } else {
                        model.addSlideshow(urls: urls, interval: interval, fade: fade, loop: loop, kenBurns: kenBurns, folder: folder, look: look)
                    }
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
                .disabled(urls.isEmpty)
            }
        }
        .padding(Theme.spaceL)
        .frame(width: 540)
        .onAppear {
            if let id = editing, let s = model.slideshowSource(id) {
                urls = s.urls; interval = s.interval; fade = s.fade; loop = s.loop; kenBurns = s.kenBurns; folder = s.folder; look = s.look
            }
        }
    }
}
#endif
