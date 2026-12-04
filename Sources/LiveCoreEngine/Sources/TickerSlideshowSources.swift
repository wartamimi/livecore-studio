#if os(macOS)
import AppKit
import CoreImage
import CoreVideo
import ImageIO
import LiveCoreCore

/// Scrolling text band (news ticker). The text is drawn once into a strip image; a 60 Hz timer on
/// its own queue copies the strip at the current offset into a small pooled buffer
/// (output width × band height), so the cost per frame is one image blit.
public final class TickerSource: VideoSource {
    public let id: InputID
    public let kind: InputKind = .ticker
    public var name: String
    public private(set) var status: SourceStatus = .live
    public var onStatusChange: ((SourceStatus) -> Void)?
    /// Current settings (state below is owned by `queue`).
    public var config: TickerConfig { lock.withLock { shownConfig } }
    private var cfg: TickerConfig
    private var shownConfig: TickerConfig
    private let outputSize: PixelSize
    private let queue = DispatchQueue(label: "livecore.ticker", qos: .userInitiated)
    private var timer: DispatchSourceTimer?
    // Queue state.
    /// The text drawn in tiles of at most `tileWidth` pixels (very long text exceeds CoreGraphics / IOSurface limits).
    private var tiles: [CGImage] = []
    private var stripWidth = 0
    /// Extra pixels each tile carries for its 3D extrusion (not part of the advance).
    private var tilePad = 0
    /// 3D motion (0.59.0): start time and direction (true = in, false = out, nil = settled).
    private var motionStart = 0.0
    private var motionIn: Bool?
    private var labelImage: CGImage?
    private static let tileWidth = 4096
    private var canvas = PixelSize(width: 2, height: 2)
    private var pool: CVPixelBufferPool?
    private var startTime = HostClock.now()
    private var pausedAt: Double?
    private let lock = UnfairLock()
    private var frame: CVPixelBuffer?

    public init(id: InputID, config: TickerConfig, outputSize: PixelSize) {
        self.id = id
        cfg = config.clamped
        shownConfig = cfg
        self.outputSize = outputSize
        name = "Ticker"
        queue.sync { _ = reloadTextFile(); rebuild() }
    }

    // Text file (queue): modification date + size of the last read, and a tick counter for polling.
    private var fileStamp: (Date?, Int)?
    private var pollCount = 0

    // Feed (queue): next fetch time and whether a request is running.
    private var nextFeedFetch = 0.0
    private var feedInFlight = false
    private var feedState = ""
    /// Last feed result for the UI ("12 items, 14:05" or the error).
    public var feedStatus: String { lock.withLock { feedState } }

    private var hasFeed: Bool { !(cfg.feedURL ?? "").trimmingCharacters(in: .whitespaces).isEmpty }

    private func setFeedStatus(_ s: String) { lock.withLock { feedState = s } }

    /// Starts a feed request when one is due (queue).
    private func pollFeed() {
        guard hasFeed, !feedInFlight, HostClock.now() >= nextFeedFetch else { return }
        let raw = (cfg.feedURL ?? "").trimmingCharacters(in: .whitespaces)
        guard let url = URL(string: raw), let scheme = url.scheme?.lowercased(), scheme == "https" || scheme == "http",
              url.host != nil else {
            setFeedStatus("Invalid feed address (use https://…)")
            nextFeedFetch = HostClock.now() + cfg.feedRefreshSeconds
            return
        }
        feedInFlight = true
        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 20)
        req.setValue("LiveCore Studio", forHTTPHeaderField: "User-Agent")
        URLSession.shared.dataTask(with: req) { [weak self] data, response, error in
            guard let self else { return }
            let code = (response as? HTTPURLResponse)?.statusCode ?? 0
            self.queue.async { self.feedArrived(url: raw, data: data, code: code, error: error) }
        }.resume()
    }

    private func feedArrived(url: String, data: Data?, code: Int, error: Error?) {
        feedInFlight = false
        guard url == (cfg.feedURL ?? "").trimmingCharacters(in: .whitespaces) else { nextFeedFetch = 0; return }   // changed meanwhile
        let f = DateFormatter(); f.dateFormat = "HH:mm"
        if let error {
            setFeedStatus("Feed error: \(error.localizedDescription)")
            nextFeedFetch = HostClock.now() + 60   // retry sooner than the normal refresh
            return
        }
        guard (200..<300).contains(code), let data else {
            setFeedStatus("Feed error: HTTP \(code)")
            nextFeedFetch = HostClock.now() + 60
            return
        }
        nextFeedFetch = HostClock.now() + cfg.feedRefreshSeconds
        guard data.count <= 5_000_000 else { setFeedStatus("Feed error: larger than 5 MB"); return }
        let xml = String(decoding: data, as: UTF8.self)
        let titles = FeedTitles.parse(xml)
        guard !titles.isEmpty else { setFeedStatus("Feed has no items (\(f.string(from: Date())))"); return }
        setFeedStatus("\(titles.count) items, \(f.string(from: Date()))")
        let text = titles.joined(separator: "\n")
        guard text != cfg.text else { return }
        cfg.text = text
        lock.withLock { shownConfig.text = text }
        rebuild()
    }

    /// Re-reads `textFilePath` when it changed. Returns true when the text changed.
    private func reloadTextFile() -> Bool {
        guard !hasFeed, let path = cfg.textFilePath, !path.isEmpty else { fileStamp = nil; return false }
        let attrs = try? FileManager.default.attributesOfItem(atPath: path)
        let stamp = (attrs?[.modificationDate] as? Date, (attrs?[.size] as? NSNumber)?.intValue ?? -1)
        if let f = fileStamp, f.0 == stamp.0, f.1 == stamp.1 { return false }
        fileStamp = stamp
        guard let data = FileManager.default.contents(atPath: path) else { return false }
        let raw = String(data: data, encoding: .utf8) ?? String(data: data, encoding: .isoLatin1) ?? ""
        let text = raw.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }.joined(separator: "\n")
        guard text != cfg.text else { return false }
        cfg.text = text
        lock.withLock { shownConfig.text = text }
        return true
    }

    public func start() {
        guard timer == nil else { return }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: .milliseconds(16), leeway: .milliseconds(2))
        t.setEventHandler { [weak self] in self?.tick() }
        t.resume()
        timer = t
    }
    public func stop() { timer?.cancel(); timer = nil }
    deinit { timer?.cancel() }

    public func update(_ c: TickerConfig) {
        let c = c.clamped
        lock.withLock { shownConfig = c }
        queue.async { [weak self] in
            guard let self else { return }
            let restart = c.text != self.cfg.text || c.textFilePath != self.cfg.textFilePath || c.feedURL != self.cfg.feedURL
            if c.feedURL != self.cfg.feedURL || c.feedRefreshMinutes != self.cfg.feedRefreshMinutes {
                self.nextFeedFetch = 0
                self.setFeedStatus("")
            }
            self.cfg = c
            self.fileStamp = nil
            _ = self.reloadTextFile()
            self.rebuild()
            if restart { self.startTime = HostClock.now(); self.pausedAt = nil; self.lock.withLock { self.paused = false } }
        }
    }

    /// Read from the UI (context menus) without waiting on the render queue.
    public var isPaused: Bool { lock.withLock { paused } }
    private var paused = false
    public func setPaused(_ paused: Bool) {
        lock.withLock { self.paused = paused }
        queue.async { [weak self] in
            guard let self else { return }
            let now = HostClock.now()
            if paused, self.pausedAt == nil { self.pausedAt = now }
            if !paused, let p = self.pausedAt { self.startTime += now - p; self.pausedAt = nil }
        }
    }
    /// Plays the 3D motion in (true) or out (false); nil shows the band settled.
    public func playMotion(in on: Bool?) {
        queue.async { [weak self] in
            guard let self else { return }
            self.motionStart = HostClock.now()
            self.motionIn = on
        }
    }

    /// Starts the text again from the right edge.
    public func restart() {
        lock.withLock { paused = false }
        queue.async { [weak self] in self?.startTime = HostClock.now(); self?.pausedAt = nil }
    }

    private var scale: Double { Double(outputSize.height) / 1080 }

    private func rebuild() {
        let config = cfg
        if config.isCredits {
            canvas = PixelSize(width: max(16, outputSize.width), height: max(16, outputSize.height))
            pool = PixelBufferFactory.makePool(width: canvas.width, height: canvas.height, minimumCount: 6)
            tiles = TickerRenderer.creditsImage(config, scale: scale, width: canvas.width).map { [$0] } ?? []
            labelImage = nil
            tilePad = 0
            return
        }
        let h = max(8, Int((Double(outputSize.height) * config.bandHeight).rounded()))
        canvas = PixelSize(width: max(16, outputSize.width), height: h)
        pool = PixelBufferFactory.makePool(width: canvas.width, height: canvas.height, minimumCount: 6)
        let s = TickerRenderer.attributedText(config, scale: scale)
        let size = s.size()
        let w = max(2, Int(size.width.rounded(.up)) + 2), sh = max(2, Int(size.height.rounded(.up)) + 2)
        var made: [CGImage] = []
        var x0 = 0
        while x0 < w {
            let tw = min(Self.tileWidth, w - x0)
            guard let ctx = CGContext(data: nil, width: tw, height: sh, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
            else { break }
            NSGraphicsContext.saveGraphicsState()
            NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: false)
            s.draw(at: NSPoint(x: 1 - x0, y: 1))
            NSGraphicsContext.restoreGraphicsState()
            if let img = ctx.makeImage() { made.append(img) }
            x0 += tw
        }
        tilePad = 0
        if config.is3D {
            let depth = TickerRenderer.depth3D
            made = made.compactMap { Title3DRenderer.extrudedImage($0, depth: depth, unit: scale) }
            tilePad = Int((depth * scale).rounded(.up)) + 2
        }
        tiles = made
        stripWidth = w
        labelImage = TickerRenderer.labelImage(config, scale: scale, bandHeight: h)
    }

    private func tick() {
        pollCount += 1
        if pollCount >= 120 {   // every ~2 s
            pollCount = 0
            if reloadTextFile() { rebuild() }
        }
        pollFeed()
        guard let pool else { return }
        var pbOut: CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &pbOut) == kCVReturnSuccess, let pb = pbOut else { return }
        let elapsed = (pausedAt ?? HostClock.now()) - startTime
        let w = canvas.width, h = canvas.height
        CVPixelBufferLockBaseAddress(pb, [])
        if let ctx = CGContext(data: CVPixelBufferGetBaseAddress(pb), width: w, height: h, bitsPerComponent: 8,
                               bytesPerRow: CVPixelBufferGetBytesPerRow(pb), space: CGColorSpace(name: CGColorSpace.sRGB)!,
                               bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue) {
            ctx.clear(CGRect(x: 0, y: 0, width: w, height: h))
            var shade = 0.0
            if let on = motionIn, cfg.hasMotion3D {
                let dur = cfg.animationDuration ?? 0.5
                let since = HostClock.now() - motionStart
                let t = min(since / max(dur, 0.05), 1)
                let pose = (cfg.motion3D ?? .off).pose(progress: on ? t : 1 - t)
                // Settled after "in"; after "out", hidden until the overlay is gone, then shown again.
                if (t >= 1 && on) || (!on && since > dur + 0.5) { motionIn = nil }
                shade = TickerRenderer.applyPose(pose, ctx, width: w, height: h)
            }
            if cfg.isCredits {
                TickerRenderer.drawCredits(ctx, cfg, image: tiles.first, height: h, scale: scale, elapsed: elapsed)
            } else if shade >= 0 {
                TickerRenderer.drawBand(ctx, cfg, width: w, height: h, scale: scale, tiles: tiles, stripWidth: stripWidth,
                                        label: labelImage, elapsed: elapsed, tilePad: tilePad)
                if shade > 0.01 {
                    ctx.setBlendMode(.sourceAtop)
                    ctx.setFillColor(CGColor(gray: 0, alpha: shade))
                    ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
                }
            }
        }
        CVPixelBufferUnlockBaseAddress(pb, [])
        lock.withLock { frame = pb }
    }

    public func currentFrame() -> CVPixelBuffer? { lock.withLock { frame } }
}

/// Running-text drawing shared by `TickerSource` (every frame) and the Title Designer preview.
public enum TickerRenderer {
    /// The scrolled text: items joined with the (coloured) separator, in the chosen font.
    public static func attributedText(_ c: TickerConfig, scale: Double) -> NSAttributedString {
        let font = TitleRenderer.font(family: c.fontFamily, size: c.fontSize * scale, weight: c.textWeight, italic: c.italic ?? false)
        var attrs: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: c.textColor.nsColor]
        if c.shadow == true {
            let sh = NSShadow()
            sh.shadowColor = NSColor.black.withAlphaComponent(0.8)
            sh.shadowBlurRadius = 6 * scale
            sh.shadowOffset = NSSize(width: 2 * scale, height: -2 * scale)
            attrs[.shadow] = sh
        }
        let text = c.scrollText
        let out = NSMutableAttributedString(string: text.isEmpty ? " " : text, attributes: attrs)
        if let sc = c.separatorColor, !c.separatorText.isEmpty {
            let ns = out.string as NSString
            var r = ns.range(of: c.separatorText)
            while r.location != NSNotFound {
                out.addAttribute(.foregroundColor, value: sc.nsColor, range: r)
                let next = r.location + r.length
                r = ns.range(of: c.separatorText, options: [], range: NSRange(location: next, length: ns.length - next))
            }
        }
        return out
    }

    /// Label box (BREAKING, NEWS…) as tall as the band, or nil.
    public static func labelImage(_ c: TickerConfig, scale: Double, bandHeight h: Int) -> CGImage? {
        let text = c.labelText
        guard !text.isEmpty, h > 0 else { return nil }
        let font = TitleRenderer.font(family: c.fontFamily, size: c.fontSize * scale * 0.8, weight: .heavy, italic: false)
        let s = NSAttributedString(string: text.uppercased(), attributes: [
            .font: font, .foregroundColor: (c.labelTextColor ?? ProjectColor(r: 1, g: 1, b: 1)).nsColor, .kern: 1.5 * scale])
        let size = s.size()
        let pad = 22 * scale
        let w = max(2, Int((size.width + 2 * pad).rounded(.up)))
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return nil }
        ctx.setFillColor((c.labelColor ?? ProjectColor(r: 1, g: 1, b: 1)).nsColor.cgColor)
        ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: false)
        s.draw(at: NSPoint(x: pad, y: (CGFloat(h) - size.height) / 2))
        NSGraphicsContext.restoreGraphicsState()
        return ctx.makeImage()
    }

    /// One frame of the band (`width` × `height` pixels, CoreGraphics y-up): bar, scrolling text
    /// in the area right of the label, then the label.
    /// Extrusion of 3D running text (points at 1080p).
    static let depth3D = 5.0

    /// Turns the band for a 3D motion pose (orthographic: the band is squeezed around its pivot
    /// and faded). Returns how much to darken it, or −1 when nothing is to be drawn.
    static func applyPose(_ pose: Pose3D, _ ctx: CGContext, width w: Int, height h: Int) -> Double {
        guard pose.opacity > 0.001 else { return -1 }
        let r = Double.pi / 180
        let sy = cos(pose.rotX * r), sx = cos(pose.rotY * r)
        guard abs(sy) > 0.01, abs(sx) > 0.01 else { return -1 }
        let px = Double(w) * pose.pivotX, py = Double(h) * (1 - pose.pivotY)
        let far = 1 / (1 + pose.depth * 0.5)
        ctx.translateBy(x: px, y: py)
        ctx.scaleBy(x: sx * far, y: sy * far)
        ctx.translateBy(x: -px, y: -py)
        ctx.setAlpha(pose.opacity)
        return pose.turn * 0.55
    }

    public static func drawBand(_ ctx: CGContext, _ c: TickerConfig, width w: Int, height h: Int, scale: Double,
                                tiles: [CGImage], stripWidth: Int, label: CGImage?, elapsed: Double, tilePad: Int = 0) {
        if c.showBar && c.is3D {
            // Thick bevelled bar: lit top edge, shaded body, dark lower lip.
            let base = c.barColor.nsColor
            let top = base.blended(withFraction: 0.35, of: .white) ?? base, low = base.blended(withFraction: 0.45, of: .black) ?? base
            if let g = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB),
                                  colors: [low.cgColor, base.cgColor, top.cgColor] as CFArray, locations: [0, 0.55, 1]) {
                ctx.saveGState()
                ctx.clip(to: CGRect(x: 0, y: 0, width: w, height: h))
                ctx.drawLinearGradient(g, start: .zero, end: CGPoint(x: 0, y: h), options: [])
                ctx.restoreGState()
            }
            let lip = max(2, Double(h) * 0.1)
            ctx.setFillColor(CGColor(gray: 0, alpha: 0.35)); ctx.fill(CGRect(x: 0, y: 0, width: Double(w), height: lip))
            ctx.setFillColor(CGColor(gray: 1, alpha: 0.45)); ctx.fill(CGRect(x: 0, y: Double(h) - max(1, Double(h) * 0.04), width: Double(w), height: max(1, Double(h) * 0.04)))
        } else if c.showBar {
            ctx.setFillColor(c.barColor.nsColor.cgColor)
            ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        }
        let lw = label.map { Double($0.width) } ?? 0
        let view = max(Double(w) - lw, 1)
        if !tiles.isEmpty {
            ctx.saveGState()
            ctx.clip(to: CGRect(x: lw, y: 0, width: view, height: Double(h)))
            var x = lw + TickerMath.offset(elapsed: elapsed, speed: c.speed * scale, stripWidth: Double(stripWidth),
                                           viewWidth: view, direction: c.scrollDirection)
            ctx.interpolationQuality = .medium
            let pad = Double(tilePad)
            for tile in tiles {
                let tw = Double(tile.width)
                if x < Double(w), x + tw > lw {
                    // The face (without the extrusion pad) is centred in the band.
                    let y = (Double(h) - (Double(tile.height) - pad)) / 2 - pad
                    ctx.draw(tile, in: CGRect(x: x, y: y, width: tw, height: Double(tile.height)))
                }
                x += tw - pad
            }
            ctx.restoreGState()
        }
        if let label {
            ctx.draw(label, in: CGRect(x: 0, y: 0, width: label.width, height: h))
            if c.is3D, let g = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB),
                                          colors: [CGColor(gray: 0, alpha: 0.25), CGColor(gray: 1, alpha: 0), CGColor(gray: 1, alpha: 0.4)] as CFArray,
                                          locations: [0, 0.5, 1]) {
                ctx.saveGState()
                ctx.clip(to: CGRect(x: 0, y: 0, width: label.width, height: h))
                ctx.drawLinearGradient(g, start: .zero, end: CGPoint(x: 0, y: h), options: [])
                ctx.restoreGState()
                ctx.setFillColor(CGColor(gray: 0, alpha: 0.4))
                ctx.fill(CGRect(x: Double(label.width), y: 0, width: max(2, 4 * scale), height: Double(h)))
            }
        }
    }

    /// End credits (0.74.0): every line centred, empty lines kept as gaps, at most 16 384 px tall.
    public static func creditsImage(_ c: TickerConfig, scale: Double, width: Int) -> CGImage? {
        let font = TitleRenderer.font(family: c.fontFamily, size: c.fontSize * scale, weight: c.textWeight, italic: c.italic ?? false)
        let para = NSMutableParagraphStyle()
        para.alignment = .center
        para.lineSpacing = c.fontSize * scale * 0.3
        var attrs: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: c.textColor.nsColor, .paragraphStyle: para]
        if c.shadow == true {
            let sh = NSShadow()
            sh.shadowColor = NSColor.black.withAlphaComponent(0.8)
            sh.shadowBlurRadius = 6 * scale
            sh.shadowOffset = NSSize(width: 2 * scale, height: -2 * scale)
            attrs[.shadow] = sh
        }
        let s = NSAttributedString(string: c.creditLines.joined(separator: "\n"), attributes: attrs)
        let box = s.boundingRect(with: NSSize(width: Double(width) * 0.9, height: 100_000), options: [.usesLineFragmentOrigin])
        let h = min(16_384, max(2, Int(box.height.rounded(.up)) + 4))
        guard let ctx = CGContext(data: nil, width: width, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return nil }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: false)
        s.draw(with: NSRect(x: Double(width) * 0.05, y: 2, width: Double(width) * 0.9, height: Double(h) - 4), options: [.usesLineFragmentOrigin])
        NSGraphicsContext.restoreGraphicsState()
        return ctx.makeImage()
    }

    /// One frame of end credits: optional backdrop, then the text block rolled up.
    public static func drawCredits(_ ctx: CGContext, _ c: TickerConfig, image: CGImage?, height h: Int, scale: Double, elapsed: Double) {
        if c.showBar {
            ctx.setFillColor(c.barColor.nsColor.cgColor)
            ctx.fill(CGRect(x: 0, y: 0, width: ctx.width, height: h))
        }
        guard let image else { return }
        let y = TickerMath.creditsY(elapsed: elapsed, speed: c.speed * scale, textHeight: Double(image.height), viewHeight: Double(h))
        ctx.draw(image, in: CGRect(x: 0, y: y, width: Double(image.width), height: Double(image.height)))
    }

    /// Whole-picture preview (transparent, band at its position) for the Title Designer.
    public static func preview(_ c0: TickerConfig, width W: Int, height H: Int, elapsed: Double? = nil) -> CGImage? {
        let c = c0.clamped
        if c.isCredits {
            guard let ctx = CGContext(data: nil, width: W, height: H, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
            else { return nil }
            ctx.clear(CGRect(x: 0, y: 0, width: W, height: H))
            let scale = Double(H) / 1080
            let img = creditsImage(c, scale: scale, width: W)
            // Default: the first lines are in the middle of the picture.
            let t = elapsed ?? (Double(H) * 0.55 / max(c.speed * scale, 1))
            drawCredits(ctx, c, image: img, height: H, scale: scale, elapsed: t)
            return ctx.makeImage()
        }
        let scale = Double(H) / 1080
        let bandH = max(4, Int((Double(H) * c.bandHeight).rounded()))
        guard let ctx = CGContext(data: nil, width: W, height: H, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return nil }
        ctx.clear(CGRect(x: 0, y: 0, width: W, height: H))
        let s = attributedText(c, scale: scale)
        let size = s.size()
        let sw = max(2, Int(size.width.rounded(.up)) + 2), sh = max(2, Int(size.height.rounded(.up)) + 2)
        guard let tctx = CGContext(data: nil, width: min(sw, 16_384), height: sh, bitsPerComponent: 8, bytesPerRow: 0,
                                   space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                   bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return nil }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: tctx, flipped: false)
        s.draw(at: NSPoint(x: 1, y: 1))
        NSGraphicsContext.restoreGraphicsState()
        var tiles = tctx.makeImage().map { [$0] } ?? []
        var pad = 0
        if c.is3D {
            tiles = tiles.compactMap { Title3DRenderer.extrudedImage($0, depth: depth3D, unit: scale) }
            pad = Int((depth3D * scale).rounded(.up)) + 2
        }
        let label = labelImage(c, scale: scale, bandHeight: bandH)
        // Default: the text has just come in from the edge, so the start of it is readable.
        let lw = Double(label?.width ?? 0)
        let t = elapsed ?? (Double(W) - lw) * 0.8 / max(c.speed * scale, 1)
        let rect = c.layerRect
        ctx.saveGState()
        ctx.translateBy(x: 0, y: Double(H) * (1 - rect.y - rect.height))
        drawBand(ctx, c, width: W, height: bandH, scale: scale, tiles: tiles, stripWidth: sw, label: label, elapsed: t, tilePad: pad)
        ctx.restoreGState()
        return ctx.makeImage()
    }
}

/// Photo slideshow: images (aspect-fit on black at the output size) shown in turn with a
/// cross-fade. Images are decoded downscaled on the source's own queue, one ahead of the show.
public final class SlideshowSource: VideoSource {
    public let id: InputID
    public let kind: InputKind = .slideshow
    public var name: String
    public var status: SourceStatus { lock.withLock { st } }
    private var st: SourceStatus = .starting
    public var onStatusChange: ((SourceStatus) -> Void)?
    /// Current settings (owned by `queue`).
    public var urls: [URL] { queue.sync { list } }
    public var interval: Double { queue.sync { iv } }
    public var fade: Double { queue.sync { fd } }
    public var loop: Bool { queue.sync { lp } }
    public var kenBurns: Bool { queue.sync { kb } }
    /// Folder watched for added / removed photos (nil when photos were picked one by one).
    public var folder: URL? { queue.sync { dir } }
    private var list: [URL], iv: Double, fd: Double, lp: Bool, kb: Bool, dir: URL?
    private var lk = SlideshowLook()
    private var blurCache: [Int: CGImage] = [:]
    /// Fit, transition and frame (0.45.0).
    public var look: SlideshowLook {
        get { queue.sync { lk } }
        set { queue.async { self.lk = newValue; self.lastDrawn = nil } }
    }
    private var pollCount = 0
    private let outputSize: PixelSize
    private let queue = DispatchQueue(label: "livecore.slideshow", qos: .userInitiated)
    private var timer: DispatchSourceTimer?
    // Queue state.
    private var cache: [Int: CGImage] = [:]
    private var failed = Set<Int>()
    private var pool: CVPixelBufferPool?
    private var startTime = HostClock.now()
    private var pausedAt: Double?
    private var lastDrawn: (Int, Int?, Int, Int)?
    private let lock = UnfairLock()
    private var frame: CVPixelBuffer?
    private var shownIndex = 0

    /// Image file types offered when a folder is picked.
    public static var imageExtensions: Set<String> { ImageFormats.extensions }

    /// Image files directly inside `folder`, sorted by name the way Finder sorts them.
    public static func images(inFolder folder: URL) -> [URL] {
        let files = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil,
                                                                  options: [.skipsHiddenFiles])) ?? []
        return files.filter { imageExtensions.contains($0.pathExtension.lowercased()) }
            .sorted { $0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedAscending }
    }

    public init(id: InputID, urls: [URL], interval: Double, fade: Double, loop: Bool, kenBurns: Bool = false,
                folder: URL? = nil, outputSize: PixelSize) {
        self.id = id; list = urls; iv = interval; fd = fade; lp = loop; kb = kenBurns; dir = folder
        self.outputSize = outputSize
        name = urls.first?.deletingLastPathComponent().lastPathComponent ?? "Slideshow"
        pool = PixelBufferFactory.makePool(width: outputSize.width, height: outputSize.height, minimumCount: 4)
    }

    public func start() {
        guard timer == nil else { return }
        let t = DispatchSource.makeTimerSource(queue: queue)
        t.schedule(deadline: .now(), repeating: .milliseconds(33), leeway: .milliseconds(4))
        t.setEventHandler { [weak self] in self?.tick() }
        t.resume()
        timer = t
    }
    public func stop() {
        timer?.cancel(); timer = nil
        // Decoded pictures are freed on removal (0.56.0).
        queue.async { [weak self] in self?.cache = [:]; self?.blurCache = [:]; self?.lastDrawn = nil }
    }
    deinit { timer?.cancel() }

    public func update(urls: [URL], interval: Double, fade: Double, loop: Bool, kenBurns: Bool, folder: URL?) {
        queue.async { [weak self] in
            guard let self else { return }
            let changed = urls != self.list
            self.list = urls; self.iv = interval; self.fd = fade; self.lp = loop; self.kb = kenBurns; self.dir = folder
            if changed { self.cache = [:]; self.blurCache = [:]; self.failed = []; self.startTime = HostClock.now(); self.pausedAt = nil; self.lock.withLock { self.paused = false } }
            self.lastDrawn = nil
        }
    }

    public var index: Int { lock.withLock { shownIndex } }
    /// Read from the UI (context menus) without waiting on the render queue.
    public var isPaused: Bool { lock.withLock { paused } }
    private var paused = false
    public func setPaused(_ paused: Bool) {
        lock.withLock { self.paused = paused }
        queue.async { [weak self] in
            guard let self else { return }
            let now = HostClock.now()
            if paused, self.pausedAt == nil { self.pausedAt = now }
            if !paused, let p = self.pausedAt { self.startTime += now - p; self.pausedAt = nil }
        }
    }
    /// Jumps to the start of image `index` (wrapped).
    public func go(to index: Int) {
        queue.async { [weak self] in
            guard let self, !self.list.isEmpty else { return }
            let n = self.list.count
            let i = ((index % n) + n) % n
            let now = HostClock.now()
            self.startTime = (self.pausedAt ?? now) - Double(i) * max(self.iv, 0.5) - 0.001
            self.lastDrawn = nil
        }
    }
    public func next() { go(to: index + 1) }
    public func previous() { go(to: index - 1) }

    private func image(_ i: Int) -> CGImage? {
        if let c = cache[i] { return c }
        guard !failed.contains(i), list.indices.contains(i),
              let img = ImageFormats.decode(list[i], maxSide: max(outputSize.width, outputSize.height))
        else { failed.insert(i); return nil }
        cache[i] = img
        return img
    }

    /// Picks up photos added to or removed from the watched folder, staying on the photo shown.
    /// Small blurred copy of a photo for the blurred background (made once per photo).
    private func blurredImage(_ i: Int, _ img: CGImage) -> CGImage? {
        if let b = blurCache[i] { return b }
        let small = CIImage(cgImage: img).transformed(by: CGAffineTransform(scaleX: 320 / CGFloat(max(img.width, 1)),
                                                                             y: 320 / CGFloat(max(img.width, 1))))
        let blurred = small.clampedToExtent().applyingGaussianBlur(sigma: 12).cropped(to: small.extent)
        guard let cg = Self.ci.createCGImage(blurred, from: small.extent) else { return nil }
        blurCache[i] = cg
        return cg
    }
    private static var ci: CIContext { SharedCI.standard }

    private func rescanFolder() {
        guard let dir else { return }
        let found = Self.images(inFolder: dir)
        guard !found.isEmpty, found != list else { return }
        let shown = list.indices.contains(index) ? list[index] : nil
        let oldIndex = index
        list = found
        cache = [:]; failed = []; lastDrawn = nil
        if let shown, let ni = found.firstIndex(of: shown) {
            startTime -= Double(ni - oldIndex) * max(iv, 0.5)
        }
    }

    private func tick() {
        pollCount += 1
        if pollCount >= 150 { pollCount = 0; rescanFolder() }   // every ~5 s
        guard !list.isEmpty else { setStatus(.noSignal("No images")); return }
        let elapsed = (pausedAt ?? HostClock.now()) - startTime
        let pos = SlideshowMath.position(elapsed: elapsed, count: list.count, interval: iv, fade: fd, loop: lp)
        let mixStep = Int((pos.mix * 30).rounded())
        // Ken Burns moves every frame (a paused or finished show stands still).
        let motion = kb && pausedAt == nil && !pos.finished
        let timeStep = motion ? Int(elapsed * 30) : 0
        if let l = lastDrawn, l.0 == pos.index, l.1 == pos.next, l.2 == mixStep, l.3 == timeStep { return }
        let ivc = max(iv, 0.5)
        let within = max(elapsed, 0) - (max(elapsed, 0) / ivc).rounded(.down) * ivc
        var prog = SlideshowMath.motionProgress(within: within, interval: iv, fade: fd)
        if pos.finished { prog = (1, 0) }
        // Keep the shown, fading-in and following image decoded; drop the rest.
        let n = list.count
        let wanted: Set<Int> = [pos.index, (pos.index + 1) % n, pos.next ?? pos.index]
        for k in cache.keys where !wanted.contains(k) { cache[k] = nil }
        for k in blurCache.keys where !wanted.contains(k) { blurCache[k] = nil }
        let a = image(pos.index)
        let b = pos.next.flatMap { image($0) }
        if pos.next == nil, n > 1 { _ = image((pos.index + 1) % n) }   // decode ahead while idle
        guard let pool else { return }
        var pbOut: CVPixelBuffer?
        guard CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &pbOut) == kCVReturnSuccess, let pb = pbOut else { return }
        // What to draw this frame (shared by the GPU and CPU paths).
        let look = lk
        let bg = NSColor(hex: look.backgroundHex) ?? .black
        let m = pos.mix
        let e = m < 0.5 ? 4 * m * m * m : 1 - pow(-2 * m + 2, 3) / 2
        let W = Double(outputSize.width)
        var draws: [PhotoDraw] = []
        switch (look.transition, b, pos.next) {
        case (.slide, let b?, let ni?):
            if let a { draws.append(PhotoDraw(img: a, alpha: 1, index: pos.index, progress: prog.current, dx: -W * e)) }
            draws.append(PhotoDraw(img: b, alpha: 1, index: ni, progress: prog.next, dx: W * (1 - e)))
        case (.zoomFade, let b?, let ni?):
            if let a { draws.append(PhotoDraw(img: a, alpha: 1, index: pos.index, progress: prog.current)) }
            draws.append(PhotoDraw(img: b, alpha: m, index: ni, progress: prog.next, scale: 0.92 + 0.08 * e))
        case (.dipToColor, let b?, let ni?):
            if m < 0.5 { if let a { draws.append(PhotoDraw(img: a, alpha: 1 - m * 2, index: pos.index, progress: prog.current)) } }
            else { draws.append(PhotoDraw(img: b, alpha: m * 2 - 1, index: ni, progress: prog.next)) }
        default:
            if let a { draws.append(PhotoDraw(img: a, alpha: 1, index: pos.index, progress: prog.current)) }
            if let b, let ni = pos.next { draws.append(PhotoDraw(img: b, alpha: m, index: ni, progress: prog.next)) }
        }
        // Plain photos (no Polaroid / rounded frame) are composed on the GPU (0.81.0); the frames
        // with shadows and tilt keep the Core Graphics path.
        if look.frame == .none { renderGPU(draws, into: pb, look: look, background: bg) } else { renderCPU(draws, into: pb, look: look, background: bg) }
        lastDrawn = (pos.index, pos.next, mixStep, timeStep)
        lock.withLock { frame = pb; shownIndex = pos.index }
        setStatus(failed.count == n ? .error("Cannot decode the images") : .live)
    }

    /// One photo of this frame: `dx` shifts it (slide), `scale` grows it about the centre (zoom-fade).
    private struct PhotoDraw {
        let img: CGImage, alpha: Double, index: Int, progress: Double
        var dx = 0.0, scale = 1.0
    }

    /// Core Image on the Metal device: transforms, fades and crops, no CPU pixel work.
    private func renderGPU(_ draws: [PhotoDraw], into pb: CVPixelBuffer, look: SlideshowLook, background bg: NSColor) {
        let W = Double(outputSize.width), H = Double(outputSize.height)
        let canvas = CGRect(x: 0, y: 0, width: W, height: H)
        func faded(_ i: CIImage, _ a: Double) -> CIImage {
            a >= 0.999 ? i : i.applyingFilter("CIColorMatrix", parameters: ["inputAVector": CIVector(x: 0, y: 0, z: 0, w: CGFloat(a))])
        }
        var out = CIImage(color: CIColor(cgColor: bg.cgColor)).cropped(to: canvas)
        for d in draws where d.alpha > 0.001 {
            let t = d.dx != 0 || d.scale != 1
                ? CGAffineTransform(translationX: W / 2 + d.dx, y: H / 2).scaledBy(x: d.scale, y: d.scale).translatedBy(x: -W / 2, y: -H / 2)
                : .identity
            if look.fit == .blurFill, let blurred = blurredImage(d.index, d.img) {
                let s = max(W / Double(blurred.width), H / Double(blurred.height))
                let bw = Double(blurred.width) * s, bh = Double(blurred.height) * s
                let back = CIImage(cgImage: blurred)
                    .transformed(by: CGAffineTransform(scaleX: s, y: s).concatenating(CGAffineTransform(translationX: (W - bw) / 2, y: (H - bh) / 2)))
                out = faded(back.transformed(by: t), d.alpha).composited(over: out)
                let dim = CIImage(color: CIColor(red: 0, green: 0, blue: 0, alpha: 0.25)).cropped(to: canvas)
                out = faded(dim.transformed(by: t), d.alpha).composited(over: out)
            }
            let iw = Double(d.img.width), ih = Double(d.img.height)
            let s = look.fit == .fill ? max(W / iw, H / ih) : min(W / iw, H / ih)
            let dw = iw * s, dh = ih * s
            let fit = CGRect(x: (W - dw) / 2, y: (H - dh) / 2, width: dw, height: dh)
            var dest = fit
            if kb {
                let r = SlideshowMath.kenBurnsRect(progress: d.progress, index: d.index)
                let fw = dw / r.width, fh = dh / r.height
                dest = CGRect(x: fit.minX - r.x * fw, y: fit.minY - (1 - r.y - r.height) * fh, width: fw, height: fh)
            }
            let photo = CIImage(cgImage: d.img)
                .transformed(by: CGAffineTransform(scaleX: dest.width / iw, y: dest.height / ih)
                    .concatenating(CGAffineTransform(translationX: dest.minX, y: dest.minY)))
                .cropped(to: fit.intersection(canvas))
            out = faded(photo.transformed(by: t), d.alpha).composited(over: out)
        }
        Self.ci.render(out.cropped(to: canvas), to: pb, bounds: canvas, colorSpace: CGColorSpace(name: CGColorSpace.sRGB))
    }

    /// Core Graphics path for the Polaroid and rounded frames (shadows, tilt, rounded clip).
    private func renderCPU(_ draws: [PhotoDraw], into pb: CVPixelBuffer, look: SlideshowLook, background bg: NSColor) {
        let w = outputSize.width, h = outputSize.height
        CVPixelBufferLockBaseAddress(pb, [])
        defer { CVPixelBufferUnlockBaseAddress(pb, []) }
        guard let ctx = CGContext(data: CVPixelBufferGetBaseAddress(pb), width: w, height: h, bitsPerComponent: 8,
                                  bytesPerRow: CVPixelBufferGetBytesPerRow(pb), space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                  bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return }
        ctx.setFillColor(bg.cgColor)
        ctx.fill(CGRect(x: 0, y: 0, width: w, height: h))
        ctx.interpolationQuality = kb ? .medium : .high
        let W = Double(w), H = Double(h)
        /// Draws one photo with the look's fit and frame; `dx` shifts it (slide), `scale`
        /// grows it about the centre (zoom-fade).
        func drawPhoto(_ img: CGImage, alpha: Double, index: Int, progress: Double, dx: Double = 0, scale: Double = 1) {
            guard alpha > 0.001 else { return }
            ctx.saveGState()
            ctx.setAlpha(CGFloat(alpha))
            if dx != 0 || scale != 1 {
                ctx.translateBy(x: CGFloat(W / 2 + dx), y: CGFloat(H / 2))
                ctx.scaleBy(x: CGFloat(scale), y: CGFloat(scale))
                ctx.translateBy(x: CGFloat(-W / 2), y: CGFloat(-H / 2))
            }
            // Area the photo may use.
            var area = CGRect(x: 0, y: 0, width: W, height: H)
            switch look.frame {
            case .none: break
            case .polaroid: area = area.insetBy(dx: W * 0.16, dy: H * 0.14)
            case .rounded: area = area.insetBy(dx: W * 0.06, dy: H * 0.06)
            }
            // A framed photo always fits inside its frame (fill and blurred fill only apply without a frame).
            let iw = Double(img.width), ih = Double(img.height)
            let s = min(area.width / iw, area.height / ih)
            let dw = iw * s, dh = ih * s
            let fit = CGRect(x: area.midX - dw / 2, y: area.midY - dh / 2, width: dw, height: dh)
            let visible = fit.intersection(area)
            switch look.frame {
            case .polaroid:
                // Slight tilt per photo, white border with a deeper bottom edge.
                let tilt = (index % 2 == 0 ? 1.0 : -1.0) * (1.2 + Double(index % 3) * 0.6) * .pi / 180
                ctx.translateBy(x: visible.midX, y: visible.midY)
                ctx.rotate(by: CGFloat(tilt))
                ctx.translateBy(x: -visible.midX, y: -visible.midY)
                let b = min(dw, dh) * 0.04
                let card = CGRect(x: visible.minX - b, y: visible.minY - b * 4, width: visible.width + 2 * b, height: visible.height + b * 5)
                ctx.setShadow(offset: CGSize(width: 0, height: -H * 0.01), blur: CGFloat(H * 0.03),
                              color: NSColor.black.withAlphaComponent(0.6).cgColor)
                ctx.setFillColor(NSColor(white: 0.97, alpha: 1).cgColor)
                ctx.fill(card)
                ctx.setShadow(offset: .zero, blur: 0, color: nil)
            case .rounded:
                let r = min(visible.width, visible.height) * 0.04
                ctx.setShadow(offset: CGSize(width: 0, height: -H * 0.008), blur: CGFloat(H * 0.03),
                              color: NSColor.black.withAlphaComponent(0.55).cgColor)
                ctx.setFillColor(bg.cgColor)
                ctx.addPath(CGPath(roundedRect: visible, cornerWidth: r, cornerHeight: r, transform: nil)); ctx.fillPath()
                ctx.setShadow(offset: .zero, blur: 0, color: nil)
                ctx.addPath(CGPath(roundedRect: visible, cornerWidth: r, cornerHeight: r, transform: nil)); ctx.clip()
            case .none:
                break
            }
            ctx.clip(to: visible)
            if kb {
                // Draw the whole photo enlarged so that the Ken Burns crop fills the photo area.
                let r = SlideshowMath.kenBurnsRect(progress: progress, index: index)
                let fw = dw / r.width, fh = dh / r.height
                ctx.draw(img, in: CGRect(x: fit.minX - r.x * fw, y: fit.minY - (1 - r.y - r.height) * fh, width: fw, height: fh))
            } else {
                ctx.draw(img, in: fit)
            }
            ctx.restoreGState()
        }
        for d in draws { drawPhoto(d.img, alpha: d.alpha, index: d.index, progress: d.progress, dx: d.dx, scale: d.scale) }
    }

    private func setStatus(_ s: SourceStatus) {
        let changed: Bool = lock.withLock { let c = st != s; st = s; return c }
        if changed { DispatchQueue.main.async { [weak self] in self?.onStatusChange?(s) } }
    }

    public func currentFrame() -> CVPixelBuffer? { lock.withLock { frame } }
}
#endif
