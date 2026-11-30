// swift-tools-version:5.9
// Test fixture: a feature package that depends on SharedCore and takes SharedCore objects in.
import PackageDescription
let package = Package(
    name: "FeatureB",
    platforms: [.iOS(.v17)],
    products: [.library(name: "FeatureB", targets: ["FeatureB"])],
    dependencies: [.package(path: "../SharedCore")],
    targets: [.target(name: "FeatureB", dependencies: [.product(name: "SharedCore", package: "SharedCore")])]
)
