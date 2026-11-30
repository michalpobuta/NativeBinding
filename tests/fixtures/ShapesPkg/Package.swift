// swift-tools-version:5.9
// Test fixture: reference/shapes/Shapes.swift as a package, so the generator can read its API.
import PackageDescription
let package = Package(
    name: "Shapes",
    platforms: [.iOS(.v17)],
    products: [.library(name: "Shapes", targets: ["Shapes"])],
    targets: [.target(name: "Shapes")]
)
