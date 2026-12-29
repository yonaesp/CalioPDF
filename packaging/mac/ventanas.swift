// Fotografía cada ventana por separado, aunque otra la tape, y dice de quién es: swift packaging/mac/ventanas.swift <carpeta>
import CoreGraphics
import Foundation

let folder = CommandLine.arguments[1]
let all = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
for w in all {
    guard let owner = w[kCGWindowOwnerName as String] as? String, let id = w[kCGWindowNumber as String] as? Int,
          let box = w[kCGWindowBounds as String] as? [String: Double], let width = box["Width"], let height = box["Height"], width > 120, height > 80 else { continue }
    if ["Dock", "Window Server", "Control Center", "Notification Center", "Finder"].contains(owner) { continue }
    print("ventana de «\(owner)»: \(Int(width))×\(Int(height))")
    let shot = Process()
    shot.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
    shot.arguments = ["-x", "-o", "-l", String(id), "\(folder)/ventana-\(owner.replacingOccurrences(of: " ", with: "-"))-\(id).png"]
    try? shot.run()
    shot.waitUntilExit()
}
