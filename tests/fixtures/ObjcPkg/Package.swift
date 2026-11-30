// swift-tools-version:5.9
// Test fixture: an Objective-C source target (clang module) with the ordinary Objective-C shapes. Read by the
// generator through the clang importer like any Swift package; see tests/apps/ObjcApp for the runtime checks.
import PackageDescription

let package = Package(
    name: "ObjcPkg",
    platforms: [.iOS(.v17)],
    products: [.library(name: "ObjcKit", targets: ["ObjcKit"])],
    targets: [
        .target(name: "ObjcKit", path: "Sources/ObjcKit", publicHeadersPath: "include",
                linkerSettings: [.linkedFramework("UIKit")]),
    ]
)
