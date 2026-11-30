// swift-tools-version:5.9
// Test fixture: binary targets whose xcframeworks are built from our own Objective-C sources during the test run
// (build_binaries.py writes Binaries/), behind an empty forwarding target as Google Maps and OneSignal ship theirs.
//   BKStatic   static framework, several objects (a class reached only by name, a category in its own object),
//              submodule per header, PrivacyInfo.xcprivacy and a resource bundle inside, a class declared but not built
//   BKDynamic  dynamic framework with its own PrivacyInfo.xcprivacy, device and simulator slices
import PackageDescription

let package = Package(
    name: "BinPkg",
    platforms: [.iOS(.v17)],
    products: [.library(name: "BinKit", targets: ["BinKitWrapper"])],
    targets: [
        .binaryTarget(name: "BKStatic", path: "Binaries/BKStatic.xcframework"),
        .binaryTarget(name: "BKDynamic", path: "Binaries/BKDynamic.xcframework"),
        .target(name: "BinKitWrapper", dependencies: ["BKStatic", "BKDynamic"], path: "Sources/BinKitWrapper",
                linkerSettings: [.linkedFramework("UIKit")]),
    ]
)
