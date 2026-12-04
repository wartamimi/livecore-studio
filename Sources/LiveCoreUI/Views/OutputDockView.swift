#if os(macOS)
import SwiftUI
import LiveCoreCore
import LiveCoreEngine

extension RecordReminderMode {
    /// UserDefaults key of the "NOT RECORDING" reminder setting.
    static let storageKey = "record.reminder"
}

/// vMix-style bottom bar: RECORD, MULTICORDER, STREAM and OUTPUTS, each with its settings (⚙)
/// beside it, and the four outputs. It is always shown (cannot be minimized).
struct OutputDockView: View {
    @EnvironmentObject var model: AppModel
    /// Opens the Settings window on a tab (1 = Stream, 2 = Record, 8 = ISOCorder).
    let openSettings: (Int) -> Void
    @State private var showRecord = false
    @State private var showStream = false
    @State private var showMultiCorder = false

    init(openSettings: @escaping (Int) -> Void) { self.openSettings = openSettings }

    /// RECORD, ISOCORDER, STREAM and EXTERNAL share one width; each ⚙ sits a little apart.
    static let buttonWidth: CGFloat = 140

    var body: some View {
        // Output chips show their source name when the window is wide enough for it.
        GeometryReader { geo in
            content(chipNames: geo.size.width >= 1200, compactStats: geo.size.width < 1150)
                .frame(width: geo.size.width, height: geo.size.height)
        }
        .padding(.horizontal, 8).padding(.vertical, 5)
        .frame(height: 46)
        .panel()
    }

    private func content(chipNames: Bool, compactStats: Bool) -> some View {
        HStack(spacing: 12) {
            // ADD INPUT in the bottom-left corner, then a divider like the output groups (0.55.0).
            group {
                Menu { AddInputMenuItems() } label: {
                    // Icon only on narrow windows, like the top bar.
                    Label(L10n.t("dock.add_input"), systemImage: "plus.circle.fill")
                        .labelStyle(AdaptiveLabelStyle(iconOnly: compactStats))
                        .font(.system(size: Theme.sizeM, weight: .bold))
                        .lineLimit(1)
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .padding(.vertical, 6).padding(.horizontal, 12)
                .background(Theme.panelRaised)
                .clipShape(RoundedRectangle(cornerRadius: Theme.radiusM, style: .continuous))
                .overlay(RoundedRectangle(cornerRadius: Theme.radiusM, style: .continuous).stroke(Theme.border, lineWidth: 1))
                .help(L10n.t("inputs.add"))
                .onAppear { model.refreshDevices() }
            }
            // One padlock for the whole dock: while locked RECORD and STREAM cannot start or stop.
            LockButton(locked: Binding(get: { model.recordLocked && model.streamLocked },
                                       set: { model.recordLocked = $0; model.streamLocked = $0 }),
                       help: L10n.t("lock.dock_help"))
            group {
                Live(model.live) {
                    mainButton(L10n.t("dock.record"), compact: compactStats, icon: model.isRecording ? "stop.circle.fill" : "record.circle",
                               status: recordStatus, color: Theme.program, active: model.isRecording) {
                        model.requestToggleRecord()
                    }
                }
                .disabled(model.recordLocked)
                gear($showRecord, help: L10n.t("dock.record_settings")) {
                    VStack(alignment: .leading, spacing: 10) {
                        RecordDetails()
                        Button(L10n.t("dock.more_settings")) { showRecord = false; openSettings(2) }
                    }
                    .padding(12).frame(width: 340)
                }
            }
            group {
                mainButton(L10n.t("dock.multicorder"), compact: compactStats, icon: model.isMultiCorderRunning ? "stop.circle.fill" : "square.grid.2x2",
                           status: L10n.t("multicorder.button_help") + "\n" + multiCorderStatus,
                           color: Theme.program, active: model.isMultiCorderRunning) {
                    model.requestToggleMultiCorder()
                }
                .disabled(model.recordLocked)
                gear($showMultiCorder, help: L10n.t("multicorder.settings")) {
                    VStack(alignment: .leading, spacing: 10) {
                        MultiCorderDetails()
                        Button(L10n.t("dock.more_settings")) { showMultiCorder = false; openSettings(8) }
                    }
                    .padding(12).frame(width: 440)
                }
            }
            group {
                mainButton(L10n.t("dock.stream"), compact: compactStats, icon: "dot.radiowaves.left.and.right",
                           status: streamStatus, color: Theme.program, active: model.isStreamingActive) {
                    if !model.isStreamingActive && model.readyDestinationCount == 0 { openSettings(1) } else { model.requestToggleStream() }
                }
                .disabled(model.streamLocked)
                // Pre-flight beside STREAM (0.81.0): a pre-show step, no longer a Settings page.
                Button { model.showPreflight = true } label: { Image(systemName: "checklist") }
                    .buttonStyle(StudioButtonStyle())
                    .frame(width: 36)
                    .help(L10n.t("preflight.menu"))
                gear($showStream, help: L10n.t("dock.stream_settings")) {
                    VStack(alignment: .leading, spacing: 10) {
                        StreamDetails()
                        Button(L10n.t("dock.more_settings")) { showStream = false; openSettings(1) }
                    }
                    .padding(12).frame(width: 360)
                }
            }
            // OUTPUTS (fullscreen / external) moved here from the top bar where PHOTO was (0.49.0);
            // Screenshot / Grab as Still are on the Program monitor's right-click menu.
            mainButton(L10n.t("outputs.button"), compact: compactStats, icon: "square.stack.3d.up", status: L10n.t("outputs.help"),
                       color: Theme.accent, active: false) { model.showOutputsPanel = true }
                .padding(.leading, 4)
            Spacer(minLength: 0)
            // Machine readings and stream / record status, bottom right (0.50.0).
            PerformanceReadouts(live: model.live, compact: compactStats)
        }
    }

    /// RECORD / ISOCORDER / STREAM / EXTERNAL. The status (time, size, destinations) is in the
    /// tooltip and in the ⚙ panel, so the dock itself stays uncluttered.
    /// Narrow windows (0.81.0): icon only, so nothing is pushed off the dock; the name stays in the tooltip.
    private func mainButton(_ title: String, compact: Bool, icon: String, status: String, color: Color, active: Bool,
                            action: @escaping () -> Void) -> some View {
        Button(action: action) { Label(title, systemImage: icon).labelStyle(AdaptiveLabelStyle(iconOnly: compact)) }
            .buttonStyle(StudioButtonStyle(color: color, active: active))
            .frame(width: compact ? 48 : Self.buttonWidth)
            .help(compact ? title + "\n" + status : status)
    }

    /// Button and ⚙ with room between them, then a divider before the next group.
    private func group<C: View>(@ViewBuilder _ content: () -> C) -> some View {
        HStack(spacing: 8) { content() }
            .padding(.trailing, 12)
            .overlay(alignment: .trailing) { Rectangle().fill(Theme.border).frame(width: 1, height: 26) }
    }

    private func gear<P: View>(_ shown: Binding<Bool>, help: String, @ViewBuilder content: @escaping () -> P) -> some View {
        Button { shown.wrappedValue.toggle() } label: { Image(systemName: "gearshape.fill") }
            .buttonStyle(StudioButtonStyle())
            .frame(width: 36)
            .help(help)
            .popover(isPresented: shown, arrowEdge: .top) { content().environmentObject(model) }
    }

    private var recordStatus: String {
        guard model.isRecording else { return L10n.t("dock.record_off") }
        return "\(formatDuration(model.recordStats.duration)) · \(ByteCountFormatter.string(fromByteCount: model.recordStats.fileBytes, countStyle: .file))"
    }

    private var multiCorderStatus: String {
        guard model.isMultiCorderRunning else {
            return model.multiCorder.inputs.isEmpty ? L10n.t("multicorder.none") : L10n.f("multicorder.ready", model.multiCorder.inputs.count)
        }
        let files = model.isoFiles
        let recording = files.filter { if case .recording = $0.stats.state { return true }; return false }
        let longest = recording.map(\.stats.duration).max() ?? 0
        let bytes = recording.reduce(Int64(0)) { $0 + $1.stats.fileBytes }
        let dropped = recording.reduce(0) { $0 + $1.stats.droppedVideoFrames }
        var s = "\(formatDuration(longest)) · \(recording.count) ISO · \(ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file))"
        if dropped > 0 { s += " · \(dropped) drop" }
        return s
    }

    private var streamStatus: String {
        let s = model.streamStats
        switch s.state {
        case .live: return "\(formatDuration(s.uptime)) · \(Int(s.bitrateKbps)) kbps"
        case .connecting: return L10n.t("stream.connecting")
        case let .reconnecting(a, _): return L10n.f("stream.reconnecting", a)
        case .failed: return L10n.t("stream.failed")
        case .stopping: return L10n.t("stream.stopping")
        case .idle: return L10n.f("dock.stream_ready", model.readyDestinationCount)
        }
    }

}

/// EXTERNAL ⚙: the four outputs (picture, window, full screen, NDI).
struct ExternalSettingsView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            SectionHeader(title: L10n.t("output.section"))
            Grid(alignment: .leading, horizontalSpacing: 8, verticalSpacing: 6) {
                ForEach(1...OutputRouting.count, id: \.self) { i in
                    GridRow {
                        Text(L10n.f("output.title", i)).font(.system(size: Theme.sizeS, weight: .bold))
                        Picker("", selection: Binding(get: { model.outputRouting.slot(i).source },
                                                      set: { model.setOutputSource(i, $0) })) {
                            Text(L10n.t("monitor.program")).tag(OutputSource.program)
                            Text(L10n.t("monitor.preview")).tag(OutputSource.preview)
                            Divider()
                            ForEach(model.inputs) { inp in Text("\(inp.number) \(inp.name)").tag(OutputSource.input(inp.id)) }
                        }
                        .labelsHidden()
                        .frame(width: 180)
                        Button { openWindow(id: "output", value: i) } label: { Image(systemName: "macwindow") }
                            .buttonStyle(.borderless)
                            .help(L10n.t("output.window"))
                        if let fs = model.outputFullscreens[i] { FullscreenButton(output: fs, compact: true) }
                        Toggle(L10n.t("output.ndi"), isOn: Binding(get: { model.outputRouting.slot(i).ndi },
                                                                   set: { model.setOutputNDI(i, $0) }))
                            .toggleStyle(.checkbox).font(Theme.fontS)
                            .disabled(!model.ndiAvailable && !model.outputRouting.slot(i).ndi)
                            .help(L10n.f("output.ndi_help", OutputRouting.ndiName(i)))
                        VStack(alignment: .leading, spacing: 1) {
                            ndiState(i)
                        }
                    }
                }
            }
            if !model.externalActive {
                Label(L10n.t("output.external_off_hint"), systemImage: "exclamationmark.triangle.fill")
                    .font(Theme.fontS).foregroundStyle(Theme.warning)
                    .fixedSize(horizontal: false, vertical: true)
            }
            ndiSection
            Text(L10n.t("output.obs_hint")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
                .fixedSize(horizontal: false, vertical: true)
        }
        .onAppear { model.refreshExternalStatus() }
    }

    /// How to reach Zoom / Meet without OBS, or where to get the NDI runtime.
    @ViewBuilder private var ndiSection: some View {
        if model.ndiAvailable {
            Label(L10n.t("output.ndi_zoom_hint"), systemImage: "video.fill")
                .font(Theme.fontS).foregroundStyle(Theme.text)
                .fixedSize(horizontal: false, vertical: true)
            if let v = NDIRuntime.version {
                Text(L10n.f("output.ndi_runtime", v)).font(Theme.fontXS).foregroundStyle(Theme.textDim).lineLimit(1)
            }
        } else {
            VStack(alignment: .leading, spacing: 4) {
                Label(L10n.t("output.ndi_missing"), systemImage: "exclamationmark.triangle.fill")
                    .font(Theme.fontS).foregroundStyle(Theme.warning)
                    .fixedSize(horizontal: false, vertical: true)
                Link(L10n.t("output.ndi_download"), destination: NDIRuntime.downloadURL).font(Theme.fontS)
            }
        }
        Text(L10n.t("output.ndi_trademark")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
    }

    /// Whether this output's NDI source is offered, and how many receivers take it.
    @ViewBuilder private func ndiState(_ i: Int) -> some View {
        if let n = model.ndiStatus[i] {
            Text(n > 0 ? L10n.f("output.ndi_connected", n) : L10n.t("output.ndi_waiting"))
                .font(Theme.fontXS).foregroundStyle(n > 0 ? Theme.preview : Theme.textDim)
        } else if model.outputRouting.slot(i).ndi {
            Text(model.ndiAvailable ? L10n.t("output.ndi_off_external") : L10n.t("output.ndi_no_runtime"))
                .font(Theme.fontXS).foregroundStyle(model.ndiAvailable ? Theme.textDim : Theme.warning)
        }
    }

}

/// Window showing one output; drag it to another display or use full screen.
struct OutputWindowView: View {
    @EnvironmentObject var model: AppModel
    let index: Int

    var body: some View {
        PixelBufferView(feed: model.outputFeeds[index] ?? model.programOutputFeed)
            .background(Color.black)
            .frame(minWidth: 320, minHeight: 180)
            .ignoresSafeArea()
            .navigationTitle(L10n.f("output.title", index) + " · " + model.outputSourceName(model.outputRouting.slot(index).source))
            .onAppear { model.setOutputWindow(index, open: true) }
            .onDisappear { model.setOutputWindow(index, open: false) }
    }
}

/// vMix "NOT RECORDING" warning, blinking over the Program monitor (never on the real output).
struct NotRecordingBadge: View {
    var body: some View {
        // 4 updates a second are enough for a 2 s blink (was 10, 0.48.0).
        TimelineView(.periodic(from: .now, by: 0.25)) { ctx in
            Text(L10n.t("record.not_recording"))
                .font(.system(size: Theme.sizeM, weight: .heavy)).tracking(1)
                .foregroundStyle(.white)
                .padding(.horizontal, 10).padding(.vertical, 3)
                .background(Theme.program)
                .clipShape(RoundedRectangle(cornerRadius: Theme.radiusS))
                .opacity(RecordReminder.visible(elapsed: ctx.date.timeIntervalSinceReferenceDate) ? 1 : 0.12)
        }
        .allowsHitTesting(false)
        .accessibilityLabel(L10n.t("record.not_recording"))
    }
}
#endif
