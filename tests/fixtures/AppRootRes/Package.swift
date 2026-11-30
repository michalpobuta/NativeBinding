// swift-tools-version:5.9
// Test fixture: a package with a SwiftPM resource bundle that is read in the two ways found in real SDKs: through
// Bundle.module (SwiftPM's accessor) and, as vendor binaries do, only at the root of the app bundle
// (docs/research/build-layer-hardening.md, "Resource bundles").
import PackageDescription
let package = Package(
    name: "AppRootRes",
    platforms: [.iOS(.v17)],
    products: [.library(name: "AppRootRes", targets: ["AppRootRes"])],
    targets: [.target(name: "AppRootRes", resources: [.process("Resources")])]
)
