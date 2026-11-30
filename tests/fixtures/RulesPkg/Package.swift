// swift-tools-version:5.9
// Test fixture for the rules added after the first corpus run (unit tests use its API dumps, tests/apps/RulesApp runs it).
// RulesBase is a second module of the package that is not wrapped.
import PackageDescription
let package = Package(
    name: "Rules",
    platforms: [.iOS(.v17)],
    products: [.library(name: "Rules", targets: ["Rules"])],
    targets: [.target(name: "RulesBase"), .target(name: "Rules", dependencies: ["RulesBase"])]
)
