// Fills a window 60 times a second and counts the ticks at which the system had no picture buffer free (see control.sh): OUT upload|plain
import AppKit
import Metal
import QuartzCore
final class Pulse: NSObject {
    let layer: CAMetalLayer, device: MTLDevice, queue: MTLCommandQueue, upload: Bool, out: String
    var ticks = 0, missed = 0, late = 0, last = 0.0, link: CADisplayLink?
    let film: [MTLTexture]; let bytes: UnsafeMutableRawPointer
    init(_ l: CAMetalLayer, _ d: MTLDevice, _ up: Bool, _ o: String) {
        layer = l; device = d; queue = d.makeCommandQueue()!; upload = up; out = o
        let t = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: 1920, height: 1080, mipmapped: false)
        film = (0..<3).map { _ in d.makeTexture(descriptor: t)! }
        bytes = UnsafeMutableRawPointer.allocate(byteCount: 1920 * 1080 * 4, alignment: 64); bytes.initializeMemory(as: UInt8.self, repeating: 90, count: 1920 * 1080 * 4)
    }
    @objc func tick(_ l: CADisplayLink) {
        let now = CACurrentMediaTime(); if last > 0 && now - last > 0.025 { late += 1 }; last = now; ticks += 1
        if ticks > 720 { try? "ticks=\(ticks - 1) noBuffer=\(missed) late=\(late)\n".write(toFile: out, atomically: true, encoding: .utf8); exit(0) }
        if let free = layer.value(forKey: "drawableAvailable") as? Bool, !free { missed += 1; return }
        guard let d = layer.nextDrawable(), let b = queue.makeCommandBuffer() else { missed += 1; return }
        if upload { film[ticks % 3].replace(region: MTLRegionMake2D(0, 0, 1920, 1080), mipmapLevel: 0, withBytes: bytes, bytesPerRow: 1920 * 4) }
        let p = MTLRenderPassDescriptor(); p.colorAttachments[0].texture = d.texture; p.colorAttachments[0].loadAction = .clear; p.colorAttachments[0].storeAction = .store
        p.colorAttachments[0].clearColor = MTLClearColor(red: Double(ticks % 2), green: 0.3, blue: 0.3, alpha: 1)
        b.makeRenderCommandEncoder(descriptor: p)!.endEncoding(); b.present(d); b.commit()
    }
}
let a = CommandLine.arguments, app = NSApplication.shared; app.setActivationPolicy(.regular)
let w = NSWindow(contentRect: NSRect(x: 0, y: 40, width: 1024, height: 677), styleMask: [.titled], backing: .buffered, defer: false)
let v = NSView(frame: w.contentView!.bounds), l = CAMetalLayer(), d = MTLCreateSystemDefaultDevice()!
l.device = d; l.pixelFormat = .bgra8Unorm; l.drawableSize = v.bounds.size; v.layer = l; v.wantsLayer = true; w.contentView = v
w.makeKeyAndOrderFront(nil); app.activate(ignoringOtherApps: true)
let pulse = Pulse(l, d, a.count > 2 && a[2] == "upload", a.count > 1 ? a[1] : "/tmp/control.txt")
pulse.link = v.displayLink(target: pulse, selector: #selector(Pulse.tick(_:))); pulse.link!.add(to: .main, forMode: .common)
app.run()
