// swift-tools-version:5.9
// Test fixture: a dependency shared by FeatureA and FeatureB (docs/research/shared-dependencies.md).
// It holds process-wide state, an @objc class, a Swift class, a protocol and a bundled resource.
import PackageDescription
let package = Package(
    name: "SharedCore",
    platforms: [.iOS(.v17)],
    products: [.library(name: "SharedCore", targets: ["SharedCore"])],
    targets: [.target(name: "SharedCore", resources: [.process("Resources")])]
)
