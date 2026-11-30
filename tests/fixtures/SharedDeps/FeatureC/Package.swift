// swift-tools-version:5.9
// Test fixture: a package that does not depend on SharedCore but carries its own copy of SharedCore's Objective-C class
// SCToken (as a vendor binary that embeds a library would). Declared together with FeatureA, the app would contain two
// classes SCToken that no SwiftPM graph can unify: NativeBinding fails the build with NB1006.
import PackageDescription
let package = Package(
    name: "FeatureC",
    platforms: [.iOS(.v17)],
    products: [.library(name: "FeatureC", targets: ["FeatureC"])],
    targets: [.target(name: "FeatureC")]
)
