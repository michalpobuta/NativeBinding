// swift-tools-version:5.9
// Test fixture: a feature package that depends on SharedCore and reads SharedCore state (third member of a group).
import PackageDescription
let package = Package(
    name: "FeatureD",
    platforms: [.iOS(.v17)],
    products: [.library(name: "FeatureD", targets: ["FeatureD"])],
    dependencies: [.package(path: "../SharedCore")],
    targets: [.target(name: "FeatureD", dependencies: [.product(name: "SharedCore", package: "SharedCore")])]
)
