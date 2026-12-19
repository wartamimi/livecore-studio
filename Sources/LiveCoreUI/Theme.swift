#if os(macOS)
import SwiftUI

/// Studio palette. Red = on air (Program), green = Preview, amber = warnings.
/// 0.62.0: the colours come from the theme chosen in Settings › Appearance.
enum Theme {
    static private(set) var palette = ThemePalette(AppearanceSettings.load())
    static func apply(_ a: AppearanceSettings) { palette = ThemePalette(a) }

    static var background: Color { palette.background }
    static var panel: Color { palette.panel }
    static var panelRaised: Color { palette.panelRaised }
    static var border: Color { palette.border }
    static var text: Color { palette.text }
    static var textDim: Color { palette.textDim }
    static var program: Color { palette.program }
    static var preview: Color { palette.preview }
    static var accent: Color { palette.accent }
    static let warning = Color(red: 1.0, green: 0.72, blue: 0.15)
    /// Overlay buttons: waiting on Preview (orange) / on Program (green).
    static let overlayPreview = Color(red: 1.0, green: 0.55, blue: 0.10)
    static var overlayProgram: Color { palette.preview }
    static let meterGreen = Color(red: 0.2, green: 0.85, blue: 0.35)
    static let meterYellow = Color(red: 0.95, green: 0.82, blue: 0.2)
    static let meterRed = Color(red: 0.95, green: 0.2, blue: 0.2)
    static var panelHover: Color { palette.panelHover }
    /// "All" filter and inputs without a colour label: a dark light grey (0.55.0).
    static let labelAll = Color(red: 0.44, green: 0.45, blue: 0.48)
    /// Panel corner radius (Appearance › Corners).
    static var corner: CGFloat { palette.corner }
    /// Corner of raised items inside a panel (tiles, mixer strips, buttons).
    static var cardCorner: CGFloat { palette.corner > 4 ? radiusM : 2 }
    /// Shared corner radii (0.78.0): small items (chips, badges), controls, large cards.
    static let radiusS: CGFloat = 4
    static let radiusM: CGFloat = 8
    static let radiusL: CGFloat = 12
    /// Type scale (0.81.0): four sizes for all UI text, 10 pt the smallest so labels stay readable in a
    /// dark venue. `sizeMicro` is only for the dB marks beside the mixer meters.
    static let sizeMicro: CGFloat = 8
    static let sizeXS: CGFloat = 10
    static let sizeS: CGFloat = 11
    static let sizeM: CGFloat = 13
    static let sizeL: CGFloat = 15
    static let fontXS = Font.system(size: sizeXS)
    static let fontS = Font.system(size: sizeS)
    static let fontM = Font.system(size: sizeM)
    static let fontL = Font.system(size: sizeL)
    /// Dialog titles and section headings (0.82.0): one bold heading and one large title size.
    static let sizeXL: CGFloat = 17
    static let fontHeadline = Font.system(size: sizeM, weight: .bold)
    static let fontTitle = Font.system(size: sizeXL, weight: .semibold)
    /// Spacing on a 4 pt grid (0.82.0). 1–2 pt stay literal for hairlines and badges.
    static let spaceXS: CGFloat = 4
    static let spaceS: CGFloat = 8
    static let spaceM: CGFloat = 12
    static let spaceL: CGFloat = 16
    static let spaceXL: CGFloat = 24
    /// Tint strengths for theme colours (0.82.0): soft backgrounds, selected items, strokes, inactive.
    static let alphaSoft = 0.15
    static let alphaSelected = 0.3
    static let alphaLine = 0.4
    static let alphaDim = 0.5
    /// AI Assistant accent (button and chat window share it).
    static let aiGradient = LinearGradient(colors: [Color(red: 0.55, green: 0.36, blue: 1), Color(red: 0.2, green: 0.6, blue: 1),
                                                    Color(red: 1, green: 0.45, blue: 0.6)],
                                           startPoint: .topLeading, endPoint: .bottomTrailing)
    /// One short ease for state changes (tally, selection, hover, docks), so the UI moves the same way everywhere.
    static let motion = Animation.easeOut(duration: 0.18)
    /// The one spring (0.83.0) for things that appear, get chosen or are pressed.
    static let motionSpring = Animation.spring(response: 0.3, dampingFraction: 0.75)
    /// Icon sizes (0.83.0) for headers, empty states and error screens.
    static let iconS: CGFloat = 20
    static let iconM: CGFloat = 28
    static let iconL: CGFloat = 40
    /// Letter spacing of upper-case labels (0.83.0).
    static let trackingCaps: CGFloat = 0.8
}

/// Settings › Appearance (0.62.0), kept in user preferences (not in projects).
public struct AppearanceSettings: Codable, Equatable, Hashable {
    public enum ThemeChoice: String, Codable, CaseIterable { case studio, slate, midnight, oled, graphite, ember, forest, contrast }
    public enum AccentChoice: String, Codable, CaseIterable { case theme, blue, purple, pink, orange, teal, green }
    public enum TallyChoice: String, Codable, CaseIterable { case classic, colorSafe }
    public enum DockLayout: String, Codable, CaseIterable { case classic, inputsRight, inputsBottom, mixerRight, stage, compact }

    public var theme: ThemeChoice = .graphite
    public var accent: AccentChoice = .theme
    public var tally: TallyChoice = .classic
    public var layout: DockLayout = .inputsBottom
    public var roundedPanels = true
    /// Animated logo when the app opens (0.72.0).
    public var splash = true

    public init() {}

    static let key = "appearance.v1"

    public static func load() -> AppearanceSettings {
        guard let d = UserDefaults.standard.data(forKey: key),
              var a = try? JSONDecoder().decode(AppearanceSettings.self, from: d) else { return AppearanceSettings() }
        // 0.84.0 redesign: the old defaults (Studio Black, classic docks) move once to Graphite
        // with inputs at the bottom; a theme or layout the operator picked stays.
        if !UserDefaults.standard.bool(forKey: redesignKey) {
            UserDefaults.standard.set(true, forKey: redesignKey)
            if a.theme == .studio { a.theme = .graphite }
            if a.layout == .classic { a.layout = .inputsBottom }
            a.save()
        }
        return a
    }

    private static let redesignKey = "appearance.redesign084"

    public func save() {
        if let d = try? JSONEncoder().encode(self) { UserDefaults.standard.set(d, forKey: Self.key) }
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        theme = (try? c.decode(ThemeChoice.self, forKey: .theme)) ?? .graphite
        accent = (try? c.decode(AccentChoice.self, forKey: .accent)) ?? .theme
        tally = (try? c.decode(TallyChoice.self, forKey: .tally)) ?? .classic
        layout = (try? c.decode(DockLayout.self, forKey: .layout)) ?? .inputsBottom
        roundedPanels = (try? c.decode(Bool.self, forKey: .roundedPanels)) ?? true
        splash = (try? c.decode(Bool.self, forKey: .splash)) ?? true
    }
}

/// The colours of one theme.
struct ThemePalette {
    var background, panel, panelRaised, panelHover, border, text, textDim, program, preview, accent: Color
    var corner: CGFloat

    init(_ a: AppearanceSettings) {
        func rgb(_ r: Double, _ g: Double, _ b: Double) -> Color { Color(red: r, green: g, blue: b) }
        // background, panel, raised, hover, theme accent
        let base: (Color, Color, Color, Color, Color)
        switch a.theme {
        // Studio Black (0.76.0): black, neutral greys, LiveCore orange accent.
        case .studio: base = (rgb(0.02, 0.02, 0.022), rgb(0.065, 0.065, 0.07), rgb(0.105, 0.105, 0.11), rgb(0.155, 0.155, 0.165), rgb(0.96, 0.42, 0.08))
        // Slate: the blue-grey Studio theme up to 0.75.0.
        case .slate: base = (rgb(0.07, 0.075, 0.085), rgb(0.11, 0.115, 0.13), rgb(0.15, 0.155, 0.175), rgb(0.21, 0.215, 0.24), rgb(0.25, 0.55, 1.0))
        case .midnight: base = (rgb(0.04, 0.06, 0.11), rgb(0.07, 0.10, 0.17), rgb(0.10, 0.14, 0.23), rgb(0.15, 0.20, 0.31), rgb(0.35, 0.62, 1.0))
        case .oled: base = (rgb(0, 0, 0), rgb(0.05, 0.05, 0.055), rgb(0.10, 0.10, 0.11), rgb(0.16, 0.16, 0.17), rgb(0.30, 0.58, 1.0))
        // Graphite (0.84.0, the default): grey like a broadcast control panel, warm white text,
        // LiveCore orange accent.
        case .graphite: base = (rgb(0.133, 0.141, 0.153), rgb(0.173, 0.184, 0.2), rgb(0.231, 0.247, 0.267), rgb(0.298, 0.318, 0.341), rgb(0.96, 0.42, 0.08))
        case .ember: base = (rgb(0.09, 0.065, 0.06), rgb(0.14, 0.10, 0.09), rgb(0.19, 0.14, 0.12), rgb(0.26, 0.19, 0.16), rgb(1.0, 0.55, 0.25))
        case .forest: base = (rgb(0.05, 0.08, 0.07), rgb(0.08, 0.12, 0.10), rgb(0.11, 0.17, 0.14), rgb(0.16, 0.23, 0.19), rgb(0.30, 0.80, 0.55))
        case .contrast: base = (rgb(0, 0, 0), rgb(0.08, 0.08, 0.08), rgb(0.16, 0.16, 0.16), rgb(0.26, 0.26, 0.26), rgb(1.0, 0.85, 0.0))
        }
        background = base.0; panel = base.1; panelRaised = base.2; panelHover = base.3
        border = Color.white.opacity(a.theme == .contrast ? 0.35 : (a.theme == .oled || a.theme == .studio ? 0.10 : 0.08))
        let warm = a.theme == .graphite
        text = warm ? rgb(0.933, 0.918, 0.89) : Color.white.opacity(a.theme == .contrast ? 1 : 0.93)
        // 0.66 since 0.81.0 (was 0.58): readable in a dark venue.
        textDim = warm ? rgb(0.663, 0.643, 0.608) : Color.white.opacity(a.theme == .contrast ? 0.78 : 0.66)
        switch a.accent {
        case .theme: accent = base.4
        case .blue: accent = rgb(0.25, 0.55, 1.0)
        case .purple: accent = rgb(0.62, 0.45, 1.0)
        case .pink: accent = rgb(1.0, 0.40, 0.70)
        case .orange: accent = rgb(1.0, 0.55, 0.20)
        case .teal: accent = rgb(0.20, 0.78, 0.80)
        case .green: accent = rgb(0.30, 0.80, 0.45)
        }
        // Colour-safe tally: Program stays red-orange, Preview becomes blue (red/green look alike
        // to many people with colour-vision deficiency).
        program = a.tally == .colorSafe ? rgb(0.95, 0.35, 0.10) : rgb(0.88, 0.27, 0.23)
        preview = a.tally == .colorSafe ? rgb(0.20, 0.55, 1.0) : rgb(0.24, 0.67, 0.36)
        corner = a.roundedPanels ? 8 : 2
    }
}

/// Docked panel: flat fill with a hairline border (0.73.1: flat again, the glass look is gone).
struct PanelStyle: ViewModifier {
    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: Theme.corner, style: .continuous)
        content
            .background(Theme.panel)
            .clipShape(shape)
            .overlay(shape.strokeBorder(Theme.border, lineWidth: 1))
    }
}

/// Raised item inside a panel (input tile, mixer strip): flat fill, one border that carries the
/// state (tally colour, hover).
struct CardStyle: ViewModifier {
    var stroke: Color
    var lineWidth: CGFloat

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: Theme.cardCorner, style: .continuous)
        content
            .background(Theme.panelRaised)
            .clipShape(shape)
            .overlay(shape.strokeBorder(stroke, lineWidth: lineWidth).animation(Theme.motion, value: stroke))
    }
}

extension View {
    func panel() -> some View { modifier(PanelStyle()) }
    func card(stroke: Color = Theme.border, lineWidth: CGFloat = 1) -> some View {
        modifier(CardStyle(stroke: stroke, lineWidth: lineWidth))
    }
}

/// Window background: the theme's flat background colour.
struct Backdrop: View {
    var body: some View { Theme.background.ignoresSafeArea() }
}

struct SectionHeader: View {
    let title: String
    var body: some View {
        Text(title)
            .font(.system(size: Theme.sizeS, weight: .semibold))
            .foregroundStyle(Theme.textDim)
    }
}

/// Big console-style button.
struct StudioButtonStyle: ButtonStyle {
    var color: Color = Theme.panelRaised
    var active = false
    func makeBody(configuration: Configuration) -> some View {
        StudioButtonBody(configuration: configuration, color: color, active: active)
    }
}

/// Body of `StudioButtonStyle`: flat key with clear states (hover lighter, pressed dips a
/// little, active filled with its colour).
private struct StudioButtonBody: View {
    let configuration: ButtonStyleConfiguration
    let color: Color
    let active: Bool
    @State private var hovering = false
    @Environment(\.isEnabled) private var enabled

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: Theme.cardCorner, style: .continuous)
        let pressed = configuration.isPressed
        let lit = hovering && enabled
        let fill: Color = active ? color : (pressed ? color.opacity(0.7) : (lit ? Theme.panelHover : Theme.panelRaised))
        let edge: Color = active ? color : (lit ? Color.white.opacity(0.25) : Theme.border)
        configuration.label
            .font(.system(size: Theme.sizeM, weight: .bold))
            // Always one line ("FULLSCREEN" must not wrap); shrinks a little instead.
            .lineLimit(1)
            .minimumScaleFactor(0.75)
            .foregroundStyle(Theme.text)
            .padding(.vertical, Theme.spaceS).padding(.horizontal, Theme.spaceM)
            .frame(maxWidth: .infinity)
            .background(fill)
            .clipShape(shape)
            .overlay(shape.strokeBorder(edge, lineWidth: active ? 2 : 1))
            .scaleEffect(pressed ? 0.98 : 1)
            .animation(Theme.motion, value: pressed)
            .animation(Theme.motion, value: hovering)
            .contentShape(Rectangle())
            .onHover { hovering = $0 }
    }
}
/// Icon or chip button that only dips when pressed (AI Assistant chips and send button).
struct ChipStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .scaleEffect(configuration.isPressed ? 0.92 : 1)
            .animation(Theme.motionSpring, value: configuration.isPressed)
    }
}

/// One warning look everywhere (0.81.0): amber icon and text on a light amber card.
struct WarningNote<Trailing: View>: View {
    let text: String
    @ViewBuilder var trailing: Trailing

    var body: some View {
        HStack(alignment: .top, spacing: Theme.spaceS) {
            Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(Theme.warning)
            Text(text).font(Theme.fontS).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            trailing
        }
        .padding(Theme.spaceS)
        .background(RoundedRectangle(cornerRadius: Theme.radiusM, style: .continuous).fill(Theme.warning.opacity(Theme.alphaSoft)))
    }
}

extension WarningNote where Trailing == EmptyView {
    init(text: String) { self.init(text: text) { EmptyView() } }
}

/// Divider line in the theme's border colour (0.83.0); keeps the orientation of its stack.
struct Separator: View {
    var body: some View { Divider().overlay(Theme.border) }
}

/// Empty panel (0.78.0): an icon, one line on what goes here and the action that fills it.
struct EmptyState<Actions: View>: View {
    let symbol: String
    let text: String
    @ViewBuilder var actions: Actions

    var body: some View {
        VStack(spacing: Theme.spaceS) {
            Image(systemName: symbol).font(.system(size: Theme.iconM, weight: .light)).foregroundStyle(Theme.textDim)
            Text(text).font(Theme.fontM).foregroundStyle(Theme.textDim).multilineTextAlignment(.center)
            actions
        }
        .padding(Theme.spaceL)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
#endif
