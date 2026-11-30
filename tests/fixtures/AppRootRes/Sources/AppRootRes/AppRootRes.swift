import Foundation

public enum ResourceProbe {
    /// The resource as a vendor binary finds it: only in the app's main bundle, at its root
    /// (Google Maps: "requires GoogleMaps.bundle to be part of your target under 'Copy Bundle Resources'").
    public static func fromAppRoot() -> String {
        guard let b = Bundle.main.url(forResource: "AppRootRes_AppRootRes", withExtension: "bundle"),
              let bundle = Bundle(url: b),
              let u = bundle.url(forResource: "approot", withExtension: "txt"),
              let s = try? String(contentsOf: u, encoding: .utf8) else { return "missing" }
        return s.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// The resource through SwiftPM's accessor (main bundle first, then next to the code).
    public static func fromModule() -> String {
        guard let u = Bundle.module.url(forResource: "approot", withExtension: "txt"),
              let s = try? String(contentsOf: u, encoding: .utf8) else { return "missing" }
        return s.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// Where Bundle.module is, relative to the main bundle's path (for the check output).
    public static func moduleBundlePath() -> String { Bundle.module.bundlePath }
}
