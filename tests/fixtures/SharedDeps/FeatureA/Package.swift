// swift-tools-version:5.9
// Test fixture: a feature package that depends on SharedCore and hands SharedCore objects out.
import PackageDescription
let package = Package(
    name: "FeatureA",
    platforms: [.iOS(.v17)],
    products: [.library(name: "FeatureA", targets: ["FeatureA"])],
    dependencies: [.package(path: "../SharedCore")],
    targets: [.target(name: "FeatureA", dependencies: [.product(name: "SharedCore", package: "SharedCore")])]
)
