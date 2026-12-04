#if os(macOS)
import AVFoundation
import AppKit
import CoreMedia
import Foundation
import LiveCoreCore

/// Facade that owns every engine and wires the real-time pipeline:
///
///   VideoSources --(latest CVPixelBuffer)--> render tick (DispatchSourceTimer @ fps)
///      --> FramePlanner (switcher + overlays) --> MetalCompositor (GPU)
///      --> Program buffer --> H264Encoder --> StreamingEngine (RTMP/RTMPS)
///                         --> RecordingEngine (AVAssetWriter)
///                         --> Program monitor (main thread)
///   AudioCaptureInputs --> AudioMixerEngine (Core Audio IO thread) --> ProgramAudioPump
///      --> AACEncoder --> StreamingEngine ; --> RecordingEngine
///
/// Threading:
///   * Public API: main thread only.
///   * Control state (switcher, overlays, scene layers, source table) lives in `control`,
///     a lock-protected struct that the render queue snapshots once per frame.
///   * Render queue: one serial queue; GPU completion handlers fan out to encoders.
public final class ProductionEngine {
    public struct InputInfo: Identifiable, Equatable {
        public var id: InputID
        public var name: String
        public var kind: InputKind
        public var status: SourceStatus
        public var number: Int
        /// Locked inputs cannot be closed, renamed or edited from the UI (protection on air).
        public var locked: Bool = false
        /// Presentation inputs: slide on air (1-based) and slide count; 0 slides while converting.
        public var slide: (index: Int, count: Int, converting: Bool)? = nil

        public static func == (l: InputInfo, r: InputInfo) -> Bool {
            l.id == r.id && l.name == r.name && l.kind == r.kind && l.status == r.status && l.number == r.number
                && l.locked == r.locked && l.slide?.index == r.slide?.index && l.slide?.count == r.slide?.count
                && l.slide?.converting == r.slide?.converting
        }
    }

    // MARK: Callbacks (main thread)
    public var onProgramFrame: ((CVPixelBuffer) -> Void)?
    /// LCS Live (0.52.0): the app wires each new call input to its signaling server before it starts.
    public var liveCallConnector: ((LiveCallSource) -> Void)?
    public var onPreviewFrame: ((CVPixelBuffer) -> Void)?
    /// Program and Preview pictures for the monitors, called on a display queue of their own, NOT
    /// the main thread (0.58.1): when the main thread is busy opening a window or a sheet the
    /// monitors and the fullscreen output keep moving. Only touch thread-safe state here.
    public var onDisplayFrames: ((DisplayFrames) -> Void)?
    public struct DisplayFrames {
        public var program: CVPixelBuffer
        public var preview: CVPixelBuffer?
        /// Input thumbnails (inputs panel, Multiview), newest per input.
        public var thumbs: [InputID: CVPixelBuffer]
    }
    public var onThumbnails: (([InputID: CVPixelBuffer]) -> Void)?
    /// Full-size picture of `detailInput` (per-input viewer). Main thread.
    public var onDetailFrame: ((InputID, CVPixelBuffer) -> Void)?
    /// Every rendered frame for the extra outputs, called on the GPU completion thread (not the
    /// main thread) so NDI and the output windows get frames without a main-thread hop.
    /// Set it before `start()`.
    public var outputFrameHandler: ((OutputFrames) -> Void)?
    public struct OutputFrames {
        public var program: CVPixelBuffer
        /// Preview at full output size; nil unless `setOutputRendering(fullPreview: true)`.
        public var preview: CVPixelBuffer?
        public var inputs: [InputID: CVPixelBuffer]
        public var pts: CMTime
    }
    public var onSwitcherChange: ((SwitcherSnapshot) -> Void)?
    /// Main thread: a Mix input's Preview, Program or fade changed.
    public var onMixChange: (([InputID: SwitcherSnapshot]) -> Void)?
    public var onInputsChange: (([InputInfo]) -> Void)?
    /// Statistics of one stream destination (destination id, stats). Main thread.
    public var onStreamStats: ((String, StreamingEngine.Stats) -> Void)?
    public var onRecordStats: ((RecordingEngine.Stats) -> Void)?
    /// MultiCorder file states, per ISO input (main thread).
    public var onISOStats: (([InputID: RecordingEngine.Stats]) -> Void)?
    /// Inputs the MultiCorder records to their own files (main thread; applies at the next start).
    public var multiCorder = MultiCorderConfig()
    public var isMultiCorderRunning: Bool { !outputs.read { $0.iso.isEmpty } }
    public internal(set) var isoStats: [InputID: RecordingEngine.Stats] = [:]
    public var onError: ((String) -> Void)?
    /// Mixer channels were added or removed by the engine itself (e.g. a video file's audio).
    public var onAudioChannelsChange: (() -> Void)?

    public internal(set) var settings: ProductionSettings
    public let compositor: MetalCompositor
    public let mixer = AudioMixerEngine()
    /// Audio Unit / VST 3 plug-in hosting for mixer inserts (0.60.0).
    public let plugins = AudioPluginHost()
    public let devices = DeviceManager()
    public internal(set) lazy var audioPump = ProgramAudioPump(mixer: mixer)
    /// One RTMP/RTMPS publisher per destination, all fed by the same encoders. Main thread.
    public internal(set) var streamers: [String: StreamOutput] = [:]
    var streamTerminal: [String: Bool] = [:]
    public let recorder = RecordingEngine()
    /// Multitrack audio recording (0.71.0), runs with `recorder` when the setting is on.
    public internal(set) lazy var multitrack = MultitrackRecorder(mixer: mixer)
    /// Instant replay buffer and its input (nil while replay is off).
    public let replay = ReplayRecorder()
    public internal(set) var replaySource: ReplaySource?
    public var onReplayChange: (() -> Void)?
    /// Music inputs (audio-file playlists), each with its own mixer channel. Main thread.
    public internal(set) var musicPlayers: [MusicInput] = []
    public internal(set) var tones: [TestTone] = []
    public static let toneChannelPrefix = "tone:"
    public var onMusicChange: (() -> Void)?
    public static let musicChannelPrefix = "music:"
    public static let radioChannelPrefix = "radio:"
    /// Online radio stations (0.38.0), each in its own mixer channel.
    public internal(set) var radios: [RadioInput] = []
    /// Main thread: a station started, stopped, failed or changed song.
    public var onRadioChange: (() -> Void)?
    public let performance = PerformanceMonitor()

    struct ControlState {
        var switcher = Switcher()
        var overlays: [OverlayChannel] = (1...4).map { OverlayChannel(index: $0) }
        var sources: [InputID: VideoSource] = [:]
        var order: [InputID] = []
        var layers: [InputID: [Layer]] = [:]
        var keys: [InputID: ChromaKey] = [:]
        var locked: Set<InputID> = []
        /// Colour correction / flips per input (identity entries are not stored).
        var adjusts: [InputID: InputAdjust] = [:]
        /// Input shown in the per-input viewer window, rendered at full size every frame.
        var detail: InputID?
        /// Inputs rendered at full size for the extra outputs, and whether Preview is too.
        var extraInputs: [InputID] = []
        var fullPreview = false
        /// Inputs being recorded to their own files (MultiCorder), also rendered at full size.
        var isoInputs: [InputID] = []
        var stinger = StingerConfig()
        /// Layer Designer edits not yet on air, per input: Preview shows the draft of its input;
        /// everything else (Program, overlays, other inputs) keeps the committed layers.
        var drafts: [InputID: [Layer]] = [:]
        /// Mix inputs and their own switchers (0.79.0).
        var mixes: [InputID: MixBus] = [:]

        /// The input about to go on air (the one on Preview / being transitioned in) takes its
        /// draft with it: Layer Designer edits reach Program only through a transition.
        mutating func commitDraftOfIncoming() {
            guard let id = switcher.state.transition?.to ?? switcher.state.preview else { return }
            commitDraft(of: id)
        }

        mutating func commitDraft(of id: InputID) {
            guard let d = drafts.removeValue(forKey: id), sources[id] != nil else { return }
            layers[id] = d
        }

        /// Layer 0 stays the input itself; layers of unknown inputs are dropped.
        func sanitized(_ list: [Layer], of id: InputID) -> [Layer] {
            var l = list.filter { $0.source != id && sources[$0.source] != nil }
            l.insert(list.first(where: { $0.source == id }) ?? Layer(source: id), at: 0)
            return l
        }
    }
    let control = Locked(ControlState())

    let renderQueue = DispatchQueue(label: "livecore.render", qos: .userInteractive)
    var renderTimer: DispatchSourceTimer?
    /// Keeps macOS from App-Napping the render loop (timer coalescing caused sudden FPS drops
    /// when the window was in the background or covered, 0.45.0).
    var renderActivity: NSObjectProtocol?
    var clockStart: Double = 0
    var lastFrameIndex: Int64 = -1
    let inFlight = Locked(0)
    var frameCounter: Int64 = 0
    public let droppedRenderFrames = AtomicCounter()
    /// Why frames were dropped (diagnostics): the render tick came late (CPU), the GPU still had
    /// frames in flight, or the compositor could not encode the frame.
    public let droppedLate = AtomicCounter()
    public let droppedGPUBusy = AtomicCounter()
    public let droppedFailed = AtomicCounter()
    /// Frames missed while the render loop warms up (app launch, format change: first Metal
    /// frames, window creation, device scans). Kept apart from the live drop counter (0.49.0) so
    /// the Drop reading only shows drops that can reach Program; logged once after warm-up.
    public let droppedWarmup = AtomicCounter()
    public static let warmupSeconds = 5.0
    var warmupUntil: Double = 0
    var warmupLogged = true
    /// Called once, on the render queue, when warm-up ends with the frames it missed.
    public var onWarmupDrops: ((UInt64) -> Void)?
    /// Warnings for the file log only (main thread), e.g. a removed input still in memory.
    public var onDiagnostic: ((String) -> Void)?

    /// Sets the Drop reading (and its causes) back to 0.
    public func resetDropCounters() {
        droppedRenderFrames.reset(); droppedLate.reset(); droppedGPUBusy.reset(); droppedFailed.reset()
    }

    /// True while the Mac's displays sleep (0.76.5). macOS then stalls the whole app for about a
    /// second every 15 minutes or so; with nothing streamed or recorded those frames reach nobody,
    /// so they are not counted as Drop.
    let displayAsleep = AtomicBool()
    var displayObservers: [NSObjectProtocol] = []
    /// Keeps the displays awake while streaming or recording, see `keepDisplayAwake`.
    var displayActivity: NSObjectProtocol?

    private func countDrop(_ cause: AtomicCounter, _ n: UInt64 = 1, now: Double) {
        if now < warmupUntil || (displayAsleep.value && !outputsLive) { droppedWarmup.add(n); return }
        droppedRenderFrames.add(n); cause.add(n)
    }
    let gpuMsAverage = AtomicFloat(0)
    let renderCPUMsAverage = AtomicFloat(0)
    let renderedFrames = AtomicCounter()
    var lastFPSSample: (time: Double, frames: UInt64) = (0, 0)

    struct Outputs {
        var streamEncoder: H264Encoder?
        /// Set while RECORD takes the stream's H.264 (0.81.0); stays alive if the stream ends first.
        var recordEncoder: H264Encoder?
        var recording = false
        var replay = false
        /// MultiCorder: one recorder per ISO input while it runs.
        var iso: [(InputID, RecordingEngine)] = []
    }
    let outputs = Locked(Outputs())
    /// When the current / last RECORD started (client package chapters, 0.43.0).
    public internal(set) var recordingStartDate: Date?
    /// Timed QR overlays (0.58.0).
    let overlayAutoHide = OverlayAutoHide()
    /// On-device AI per input (0.43.0), only on Apple Silicon.
    let aiProcessors = Locked([InputID: AIProcessor]())
    var aacEncoders: [AACEncoder] = []
    var audioInputs: [String: AudioCaptureInput] = [:]
    var lastSwitcher = SwitcherSnapshot()
    var lastMixes: [InputID: SwitcherSnapshot] = [:]

    /// Frames waiting for the main thread (monitors, thumbnails). One slot, newest wins (0.49.0):
    /// before, every frame was queued with its own main-queue block, so while the main thread was
    /// busy (app launch, menus, sheets) the queued blocks held all pool buffers and the compositor
    /// could not get a new one ("render drops … failed" in the log, Drop 366 right after launch).
    /// Now the UI simply skips frames it had no time to show; Program output keeps rendering.
    struct UIMailbox {
        var program: CVPixelBuffer?
        var preview: CVPixelBuffer?
        var thumbs: [InputID: CVPixelBuffer] = [:]
        var detail: (InputID, CVPixelBuffer)?
        var scheduled = false
    }
    let uiMailbox = Locked(UIMailbox())
    /// Program/Preview monitor pictures go through their own queue (0.58.1), see `onDisplayFrames`.
    let displayMailbox = LatestOnQueue<DisplayFrames>(label: "livecore.display")

    /// What the UI shows right now (0.56.0): thumbnails only for input tiles that are on screen
    /// (nil = all), Preview only while a Preview monitor is visible or a remote page needs it.
    /// Program is always rendered (outputs, stream, recording need it).
    struct UIDemand { var thumbnails: Set<InputID>?; var preview = true }
    let uiDemand = Locked(UIDemand(thumbnails: nil))
    public func setUIDemand(thumbnails: Set<InputID>?, preview: Bool) {
        uiDemand.mutate { $0 = UIDemand(thumbnails: thumbnails, preview: preview) }
    }

    /// Last rendered thumbnail per input (render queue only, 0.56.0). A thumbnail whose sources still
    /// show the same picture (same pixel buffer, same layers, keys and adjustments) is not drawn
    /// again: logos, titles, colours, paused clips and frozen cameras cost nothing. Holding the
    /// buffers keeps a pool from handing the same object back with a new picture in it.
    struct ThumbSignature {
        var commands: [DrawCommand]
        var flatten: [FlattenPass]
        var sources: [InputID]
        var frames: [CVPixelBuffer?]
        var adjusts: [InputAdjust?]
        var time: Double
    }
    var thumbSignatures: [InputID: ThumbSignature] = [:]

    /// Removes thumbnails that would look exactly like the last ones delivered (each is still
    /// refreshed at least once a second, in case a frame failed on the GPU).
    func dropUnchangedThumbnails(_ plan: inout FramePlan, sources: [InputID: VideoSource],
                                 adjusts: [InputID: InputAdjust], ai: [InputID: AIProcessor], now: Double) {
        thumbSignatures = thumbSignatures.filter { plan.thumbnails[$0.key] != nil }
        var passes: [InputID: FlattenPass] = [:]
        for p in plan.flatten where passes[p.input] == nil { passes[p.input] = p }
        for (id, commands) in plan.thumbnails {
            var srcs: [InputID] = [], flat: [FlattenPass] = [], seen = Set<InputID>()
            var stack = commands.map(\.source)
            while let s = stack.popLast() {
                guard seen.insert(s).inserted else { continue }
                srcs.append(s)
                if let p = passes[s] { flat.append(p); stack += p.layers.map(\.source) }
            }
            if srcs.contains(where: { ai[$0] != nil }) { thumbSignatures[id] = nil; continue }
            let frames = srcs.map { sources[$0]?.currentFrame() }
            let adj = srcs.map { adjusts[$0] }
            if let old = thumbSignatures[id], now - old.time < 1, old.sources == srcs, old.commands == commands,
               old.flatten == flat, old.adjusts == adj, zip(old.frames, frames).allSatisfy({ $0 === $1 }) {
                plan.thumbnails[id] = nil
                continue
            }
            thumbSignatures[id] = ThumbSignature(commands: commands, flatten: flat, sources: srcs, frames: frames,
                                                 adjusts: adj, time: now)
        }
    }

    func deliverToUI(program: CVPixelBuffer, preview: CVPixelBuffer?, thumbs: [InputID: CVPixelBuffer],
                     detail: (InputID, CVPixelBuffer)?) {
        if let display = onDisplayFrames {
            displayMailbox.post(DisplayFrames(program: program, preview: preview, thumbs: thumbs), merge: { old, new in
                old.program = new.program
                if let p = new.preview { old.preview = p }
                old.thumbs.merge(new.thumbs) { _, n in n }
            }, display)
        }
        let schedule = uiMailbox.mutate { m -> Bool in
            m.program = program
            if let preview { m.preview = preview }
            if onDisplayFrames == nil { m.thumbs.merge(thumbs) { _, new in new } }
            if let detail { m.detail = detail }
            if m.scheduled { return false }
            m.scheduled = true
            return true
        }
        guard schedule else { return }
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            let m = self.uiMailbox.mutate { m -> UIMailbox in
                let out = m
                m = UIMailbox()
                return out
            }
            if let d = m.detail { self.onDetailFrame?(d.0, d.1) }
            if let p = m.program { self.onProgramFrame?(p) }
            if let p = m.preview { self.onPreviewFrame?(p) }
            if !m.thumbs.isEmpty, self.onDisplayFrames == nil { self.onThumbnails?(m.thumbs) }
        }
    }
    /// Mixer settings from a loaded project for video-file channels that appear once the file's
    /// audio track has loaded.
    var pendingFileChannelSettings: [InputID: ProjectAudioChannel] = [:]
    /// Sound of the web inputs (macOS 14.2+; a `WebAudioCapture`) and its saved mixer settings.
    var webAudio: AnyObject?
    var pendingWebAudioSettings: ProjectAudioChannel?
    /// The one mixer channel all web inputs play into.
    public static let webAudioChannelID = "webaudio"

    public init(settings: ProductionSettings = ProductionSettings()) throws {
        self.settings = settings
        compositor = try MetalCompositor(outputSize: settings.output.size)
        mixer.onError = { [weak self] msg in DispatchQueue.main.async { self?.onError?(msg) } }
        plugins.onNotice = { [weak self] msg in self?.onError?(msg) }
        recorder.onStats = { [weak self] s in
            if case .recording = s.state {} else { self?.recordingEnded(s) }
            self?.onRecordStats?(s)
        }
    }

    // MARK: Lifecycle

    public func start() {
        if let id = settings.customTransition, let err = setCustomTransition(id) {
            onError?("Custom transition: \(err)")
        }
        mixer.start()
        startRenderLoop()
        // Crash-guard notices from the last launch, once the UI listens.
        DispatchQueue.main.async { [weak self] in self?.plugins.deliverStartupNotices() }
    }

    /// First step of quitting (0.61.0): pauses every player and stops the audio outputs at once,
    /// so nothing is heard while the rest is torn down.
    public func silenceForQuit() {
        mixer.stop()
        control.read { st in st.sources.values.forEach { ($0 as? VideoFileSource)?.pause() } }
        musicPlayers.forEach { $0.pause() }
    }

    public func shutdown() {
        renderTimer?.cancel()
        renderTimer = nil
        replay.stop()
        plugins.shutdown()
        stopStreaming()
        stopRecording()
        renderTimer?.cancel()
        renderTimer = nil
        if let a = renderActivity { ProcessInfo.processInfo.endActivity(a); renderActivity = nil }
        keepDisplayAwake(false)
        displayObservers.forEach { NSWorkspace.shared.notificationCenter.removeObserver($0) }
        displayObservers = []
        control.read { $0.sources.values.forEach { $0.stop() } }
        musicPlayers.forEach { $0.stop() }
        radios.forEach { $0.stop() }
        tones.forEach { $0.stop() }
        audioInputs.values.forEach { $0.stop() }
        mixer.stop()
    }

    func startRenderLoop() {
        renderTimer?.cancel()
        if renderActivity == nil {
            renderActivity = ProcessInfo.processInfo.beginActivity(
                options: [.userInitiated, .latencyCritical, .idleSystemSleepDisabled],
                reason: "Live video rendering")
        }
        if displayObservers.isEmpty {
            let nc = NSWorkspace.shared.notificationCenter
            displayObservers = [(NSWorkspace.screensDidSleepNotification, true), (NSWorkspace.screensDidWakeNotification, false)].map { name, asleep in
                nc.addObserver(forName: name, object: nil, queue: nil) { [weak self] _ in self?.displayAsleep.value = asleep }
            }
        }
        let fps = Double(settings.output.frameRate)
        clockStart = HostClock.now()
        warmupUntil = clockStart + Self.warmupSeconds
        warmupLogged = false
        droppedWarmup.reset()
        lastFrameIndex = -1
        let t = DispatchSource.makeTimerSource(flags: .strict, queue: renderQueue)
        // One tick per frame, in the middle of each frame period (0.81.0; was 2x the frame rate):
        // half the wake-ups, and a tick may come up to half a frame late without losing its frame.
        // The frame index comes from the host clock, so timer jitter never shifts time stamps and
        // late ticks are still counted as dropped frames.
        t.schedule(deadline: .now() + 0.5 / fps, repeating: 1.0 / fps, leeway: .microseconds(500))
        t.setEventHandler { [weak self] in self?.renderTick(fps: fps) }
        t.resume()
        renderTimer = t
    }

    // MARK: Render (render queue)

    func renderTick(fps: Double) {
        let now = HostClock.now()
        let index = Int64(((now - clockStart) * fps).rounded(.down))
        guard index > lastFrameIndex else { return }
        if lastFrameIndex >= 0 && index > lastFrameIndex + 1 {
            countDrop(droppedLate, UInt64(index - lastFrameIndex - 1), now: now)
        }
        if !warmupLogged && now >= warmupUntil {
            warmupLogged = true
            let n = droppedWarmup.value
            if n > 0 { onWarmupDrops?(n) }
        }
        lastFrameIndex = index
        let frameHost = clockStart + Double(index) / fps
        // CPU time of this tick (0.81.0), shown next to the GPU time so tuning starts from numbers.
        defer {
            let ms = Float((HostClock.now() - now) * 1000)
            let avg = renderCPUMsAverage.value
            renderCPUMsAverage.value = avg == 0 ? ms : avg * 0.95 + ms * 0.05
        }

        // Snapshot control state and advance transitions.
        var events: [SwitcherEvent] = []
        var mixStates: [InputID: SwitcherSnapshot] = [:]
        frameCounter += 1
        // Input thumbnails (inputs panel + multiview) at 25–30 fps (0.55.0; was ~10 fps, which
        // made the small previews of cameras and videos look jerky).
        let thumbTick = frameCounter % Int64(max(1, Int((fps / 25).rounded()))) == 0
        let demand = uiDemand.current
        let (plannedFrame, sources, snapshot, adjusts) = control.mutate { st -> (FramePlan, [InputID: VideoSource], SwitcherSnapshot, [InputID: InputAdjust]) in
            events = st.switcher.update(now: now)
            for m in st.mixes.values { m.switcher.update(now: now) }
            mixStates = st.mixes.mapValues(\.switcher.state)
            let layers = st.layers
            let keys = st.keys.filter { $0.value.enabled }.mapValues { $0.clamped }
            let draft = st.drafts
            let plan = FramePlanner.plan(snapshot: st.switcher.state, overlays: st.overlays, now: now,
                                         layersFor: { layers[$0] }, keyFor: { keys[$0] },
                                         thumbnailsFor: thumbTick ? (demand.thumbnails.map { v in st.order.filter { v.contains($0) } } ?? st.order) : [],
                                         composedThumbnails: thumbTick ? Set(st.sources.filter { $0.value is SceneSource || $0.value is VirtualSetSource }.keys) : [],
                                         detailInput: st.detail,
                                         extraInputs: st.extraInputs + st.isoInputs.filter { !st.extraInputs.contains($0) },
                                         fullPreview: st.fullPreview,
                                         previewLayers: draft,
                                         mixes: mixStates)
            return (plan, st.sources, st.switcher.state, st.adjusts)
        }
        if !events.isEmpty || snapshot != lastSwitcher {
            lastSwitcher = snapshot
            DispatchQueue.main.async { [weak self] in
                self?.applyAutoPlay()
                self?.onSwitcherChange?(snapshot)
            }
        }
        if mixStates != lastMixes {
            lastMixes = mixStates
            DispatchQueue.main.async { [weak self] in self?.onMixChange?(mixStates) }
        }

        // Up to three frames queued on the GPU: rides out short GPU stalls (window animations,
        // other apps) at the cost of at most one more frame of latency.
        guard inFlight.mutate({ n -> Bool in if n >= 3 { return false }; n += 1; return true }) else {
            countDrop(droppedGPUBusy, now: now)
            return
        }

        var plan = plannedFrame
        let ai = aiProcessors.current
        if thumbTick { dropUnchangedThumbnails(&plan, sources: sources, adjusts: adjusts, ai: ai, now: now) }
        var needed = Set<InputID>()
        for list in plan.allCommandLists { for c in list { needed.insert(c.source) } }
        var frames: [InputID: CVPixelBuffer] = [:]
        for id in needed {
            guard let pb = sources[id]?.currentFrame() else { continue }
            frames[id] = ai[id]?.process(pb) ?? pb
        }

        let pts = CMTime(seconds: frameHost, preferredTimescale: 90_000)
        let detailID = plan.detail == nil ? nil : control.read { $0.detail }
        let ok = compositor.render(plan: plan, frames: frames, adjusts: adjusts, drawPreview: demand.preview) { [weak self] result in
            guard let self else { return }
            self.inFlight.mutate { $0 -= 1 }
            self.renderedFrames.add()
            let avg = self.gpuMsAverage.value
            self.gpuMsAverage.value = avg == 0 ? Float(result.gpuMs) : avg * 0.95 + Float(result.gpuMs) * 0.05
            guard let program = result.program else { self.countDrop(self.droppedFailed, now: now); return }
            let outs = self.outputs.current
            outs.streamEncoder?.encode(program, pts: pts)
            if let r = outs.recordEncoder, r !== outs.streamEncoder { r.encode(program, pts: pts) }
            if outs.recording && outs.recordEncoder == nil { self.recorder.append(video: program, pts: pts) }
            for (id, r) in outs.iso { if let pb = result.extra[id] { r.append(video: pb, pts: pts) } }
            if outs.replay { self.replay.append(program, hostTime: pts.seconds) }
            self.outputFrameHandler?(OutputFrames(program: program, preview: result.fullPreview, inputs: result.extra, pts: pts))
            let preview = result.preview
            let thumbs = result.thumbnails
            let detail = result.detail
            self.deliverToUI(program: program, preview: preview, thumbs: thumbs, detail: detailID.flatMap { id in detail.map { (id, $0) } })
        }
        if !ok {
            inFlight.mutate { $0 -= 1 }
            countDrop(droppedFailed, now: now)
        }
        if frameCounter % Int64(fps) == 0 { compositor.flushCache() }
    }

    // MARK: State used by the extension files

    /// Auto play (vMix-style): inputs whose media plays while on air, and the inputs on air now.
    var autoPlayOnAir = Set<InputID>()
    var onAirInputs = Set<InputID>()
    /// Audio follow video (vMix AFV): mixer channel id -> the input it follows. Main thread.
    public internal(set) var afvLinks: [String: InputID] = [:]
    /// PTZ camera control per input (saved in projects) and the open connections. Main thread.
    public internal(set) var ptzConfigs: [InputID: PTZConfig] = [:] {
        didSet { for id in ptzControllers.keys where ptzConfigs[id] == nil { ptzControllers.removeValue(forKey: id)?.stop() } }
    }
    var ptzControllers: [InputID: PTZController] = [:]

    // MARK: Stats

    public func samplePerformance() -> PerformanceSnapshot {
        let now = HostClock.now()
        let frames = renderedFrames.value
        let fps = lastFPSSample.time > 0 ? Double(frames - lastFPSSample.frames) / max(now - lastFPSSample.time, 0.001) : 0
        lastFPSSample = (now, frames)
        return performance.sample(gpuFrameMs: Double(gpuMsAverage.value), renderCPUMs: Double(renderCPUMsAverage.value), renderFPS: fps, dropped: droppedRenderFrames.value)
    }
}


extension ProjectColor {
    public init(_ color: NSColor) {
        let c = color.usingColorSpace(.sRGB) ?? color
        self.init(r: Double(c.redComponent), g: Double(c.greenComponent), b: Double(c.blueComponent), a: Double(c.alphaComponent))
    }
    public var nsColor: NSColor { NSColor(srgbRed: CGFloat(r), green: CGFloat(g), blue: CGFloat(b), alpha: CGFloat(a)) }
}

extension ProjectTitleStyle {
    public init(_ s: TextSource.Style) {
        self.init(title: s.title, subtitle: s.subtitle, showBar: s.showBar,
                  textColor: ProjectColor(s.textColor), barColor: ProjectColor(s.barColor))
        titleSize = Double(s.titleSize)
        subtitleSize = Double(s.subtitleSize)
        layout = s.layout.rawValue
        design = s.design
        dataSource = s.dataSource
    }
    public var textStyle: TextSource.Style {
        var s = TextSource.Style(title: title, subtitle: subtitle)
        s.showBar = showBar
        s.textColor = textColor.nsColor
        s.barColor = barColor.nsColor
        if let titleSize { s.titleSize = CGFloat(titleSize) }
        if let subtitleSize { s.subtitleSize = CGFloat(subtitleSize) }
        if let layout, let l = TextSource.Layout(rawValue: layout) { s.layout = l }
        s.design = design
        s.dataSource = dataSource
        return s
    }
}

extension AACEncoder {
    /// Encoder delay of Apple's AAC-LC encoder (samples), see Apple TN2258.
    public static let primingFrames = 2112
}
#endif
