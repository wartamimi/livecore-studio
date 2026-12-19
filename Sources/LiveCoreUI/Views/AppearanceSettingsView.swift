#if os(macOS)
import SwiftUI
import LiveCoreCore

/// Settings › Appearance (0.62.0): themes, accent colour, tally colours, panel corners and
/// ready-made dock layouts. Changes apply at once (no Apply needed) so they can be previewed.
struct AppearanceSettingsView: View {
    @EnvironmentObject var model: AppModel

    private var a: Binding<AppearanceSettings> { $model.appearance }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: Theme.spaceL) {
                section(L10n.t("appearance.theme")) {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 120), spacing: Theme.spaceS)], spacing: Theme.spaceS) {
                        ForEach(AppearanceSettings.ThemeChoice.allCases, id: \.self) { t in themeCard(t) }
                    }
                }
                section(L10n.t("appearance.accent")) {
                    HStack(spacing: Theme.spaceM) {
                        ForEach(AppearanceSettings.AccentChoice.allCases, id: \.self) { c in accentDot(c) }
                    }
                    .padding(.horizontal, Theme.spaceXS).padding(.vertical, Theme.spaceXS)
                }
                section(L10n.t("appearance.layout")) {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 150), spacing: Theme.spaceS)], spacing: Theme.spaceS) {
                        ForEach(AppearanceSettings.DockLayout.allCases, id: \.self) { l in layoutCard(l) }
                    }
                }
                section(L10n.t("appearance.more")) {
                    Toggle(L10n.t("appearance.tally_safe"), isOn: Binding(get: { a.wrappedValue.tally == .colorSafe },
                                                                         set: { a.wrappedValue.tally = $0 ? .colorSafe : .classic }))
                    Text(L10n.t("appearance.tally_safe_help")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
                    Toggle(L10n.t("appearance.rounded"), isOn: a.roundedPanels)
                    Toggle(L10n.t("appearance.splash"), isOn: a.splash)
                }
                HStack {
                    Spacer()
                    Button(L10n.t("appearance.reset")) { model.appearance = AppearanceSettings() }
                        .disabled(model.appearance == AppearanceSettings())
                }
            }
            .padding(.top, 2)
            .padding(.trailing, Theme.spaceS)
        }
    }

    private func section<C: View>(_ title: String, @ViewBuilder _ c: () -> C) -> some View {
        VStack(alignment: .leading, spacing: Theme.spaceS) {
            Text(title).font(Theme.fontHeadline)
            c()
        }
    }

    private func themeCard(_ t: AppearanceSettings.ThemeChoice) -> some View {
        var probe = model.appearance
        probe.theme = t
        probe.accent = .theme
        let p = ThemePalette(probe)
        let on = model.appearance.theme == t
        return Button { a.wrappedValue.theme = t } label: {
            VStack(alignment: .leading, spacing: Theme.spaceS) {
                ZStack(alignment: .topLeading) {
                    p.background
                    HStack(spacing: Theme.spaceXS) {
                        p.panel.frame(width: 18)
                        VStack(spacing: Theme.spaceXS) {
                            HStack(spacing: Theme.spaceXS) {
                                p.panelRaised.overlay(Rectangle().stroke(p.preview, lineWidth: 1.5))
                                p.panelRaised.overlay(Rectangle().stroke(p.program, lineWidth: 1.5))
                            }
                            p.panel.overlay(alignment: .leading) { p.accent.frame(width: 22, height: 4).padding(Theme.spaceXS) }
                        }
                    }
                    .padding(Theme.spaceXS)
                }
                .frame(height: 64)
                .clipShape(RoundedRectangle(cornerRadius: Theme.radiusM, style: .continuous))
                Text(L10n.t("appearance.theme.\(t.rawValue)")).font(Theme.fontXS).lineLimit(1)
            }
            .padding(Theme.spaceS)
            .background(on ? Theme.accent.opacity(Theme.alphaSelected) : Color.clear)
            .overlay(RoundedRectangle(cornerRadius: Theme.radiusM).stroke(on ? Theme.accent : Theme.border, lineWidth: on ? 2 : 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }

    private func accentDot(_ c: AppearanceSettings.AccentChoice) -> some View {
        var probe = model.appearance
        probe.accent = c
        let col = ThemePalette(probe).accent
        let on = model.appearance.accent == c
        return Button { a.wrappedValue.accent = c } label: {
            Circle().fill(col).frame(width: 24, height: 24)
                .padding(Theme.spaceXS)
                .overlay(Circle().stroke(Color.white.opacity(on ? 0.95 : 0), lineWidth: 2))
                .contentShape(Circle())
                .overlay { if c == .theme { Image(systemName: "wand.and.stars").font(.system(size: Theme.sizeXS, weight: .bold)).foregroundStyle(.white) } }
        }
        .buttonStyle(.plain)
        .help(L10n.t("appearance.accent.\(c.rawValue)"))
    }

    private func layoutCard(_ l: AppearanceSettings.DockLayout) -> some View {
        let on = model.appearance.layout == l
        return Button { a.wrappedValue.layout = l } label: {
            VStack(alignment: .leading, spacing: Theme.spaceS) {
                LayoutSketch(layout: l).frame(height: 70)
                Text(L10n.t("appearance.layout.\(l.rawValue)")).font(Theme.fontXS.weight(.semibold)).lineLimit(1)
                Text(L10n.t("appearance.layout.\(l.rawValue).help")).font(Theme.fontXS).foregroundStyle(Theme.textDim)
                    .lineLimit(2).fixedSize(horizontal: false, vertical: true)
            }
            .padding(Theme.spaceS)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(on ? Theme.accent.opacity(Theme.alphaSelected) : Color.clear)
            .overlay(RoundedRectangle(cornerRadius: Theme.radiusM).stroke(on ? Theme.accent : Theme.border, lineWidth: on ? 2 : 1))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

/// A small drawing of where the docks go in a layout.
private struct LayoutSketch: View {
    let layout: AppearanceSettings.DockLayout

    var body: some View {
        let inputs = Theme.accent.opacity(0.55), mon = Theme.panelRaised, mixer = Theme.preview.opacity(0.5)
        let m = HStack(spacing: 2) { mon; mon }
        return Group {
            switch layout {
            case .classic, .compact:
                HStack(spacing: 2) {
                    inputs.frame(width: layout == .compact ? 16 : 22)
                    VStack(spacing: 2) { m; mixer.frame(height: layout == .compact ? 12 : 18) }
                }
            case .stage:
                HStack(spacing: 2) {
                    inputs.frame(width: 14)
                    VStack(spacing: 2) { m; mixer.frame(height: 8) }
                }
            case .inputsRight:
                HStack(spacing: 2) {
                    VStack(spacing: 2) { m; mixer.frame(height: 18) }
                    inputs.frame(width: 22)
                }
            case .inputsBottom:
                VStack(spacing: 2) {
                    HStack(spacing: 2) { m; mixer.frame(width: 26) }
                    inputs.frame(height: 16)
                }
            case .mixerRight:
                HStack(spacing: 2) {
                    inputs.frame(width: 22)
                    m
                    mixer.frame(width: 26)
                }
            }
        }
        .padding(Theme.spaceXS)
        .background(Theme.background)
        .clipShape(RoundedRectangle(cornerRadius: Theme.radiusM, style: .continuous))
    }
}
#endif
