// Cambia el tamaño de la pantalla de una máquina de pruebas: swift packaging/mac/pantalla.swift <ancho> <alto>    Coge el tamaño más cercano que llegue a ese.
import CoreGraphics
import Foundation
let want = (w: Int(CommandLine.arguments[1])!, h: Int(CommandLine.arguments[2])!)
let screen = CGMainDisplayID()
let modes = (CGDisplayCopyAllDisplayModes(screen, nil) as? [CGDisplayMode] ?? []).filter { $0.width >= want.w && $0.height >= want.h }.sorted { $0.width * $0.height < $1.width * $1.height }
guard let mode = modes.first else { print("no hay ningún tamaño así"); exit(1) }
print("pantalla: \(mode.width)×\(mode.height), rc \(CGDisplaySetDisplayMode(screen, mode, nil).rawValue)")
var setup: CGDisplayConfigRef?
CGBeginDisplayConfiguration(&setup); CGConfigureDisplayWithDisplayMode(setup, screen, mode, nil)
print("fijada: \(CGCompleteDisplayConfiguration(setup, .permanently).rawValue)")
