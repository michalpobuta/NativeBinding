// swift-tools-version:5.9
// Test fixture for mapping rules that the toy library does not cover.
import PackageDescription
let package = Package(
    name: "Mini",
    platforms: [.iOS(.v17)],
    products: [.library(name: "Mini", targets: ["Mini"])],
    targets: [.target(name: "Mini")]
)
