// swift-tools-version:5.9
import PackageDescription
let package = Package(
    name: "ToyLib",
    platforms: [.iOS(.v15)],
    products: [.library(name: "ToyLib", targets: ["ToyLib"])],
    targets: [.target(name: "ToyLib", resources: [.process("Resources")])]
)
