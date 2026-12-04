# iOS reference: `NativeBindingSwiftPackage`

Everything the iOS half does, in one place: the item and its metadata, Objective-C and binary SDKs, properties,
behaviour, error codes, the command-line generator and what the generated C# looks like. For a walk-through from an
empty app, read [`release-draft/getting-started-ios.md`](release-draft/getting-started-ios.md) first; the overview is
the repository's [`README.md`](../README.md). (This text was the iOS part of the README until 2026-11-30.)

NativeBinding generates .NET bindings for **Swift packages**, deterministically and without hand edits: pure Swift ones, and
packages whose products are Objective-C/C source targets or prebuilt binary xcframeworks (Google Maps, AppsFlyer,
OneSignal, Firebase, Google Sign-In, Facebook, Mapbox, Intercom: see "Objective-C and binary SDKs" below).
You declare a Swift package in the app's project file (git URL + exact version + product names, or a local package);
during the build the tool generates a
thin Swift wrapper that exposes the library through `@objc`, builds it into one xcframework together with the
library, and generates the `ApiDefinition.cs` / `StructsAndEnums.cs` binding project that Microsoft's `bgen`
compiles. Every public declaration ends up in `report.json` as emitted, skipped (with the rule that is missing),
dropped by the compile fallback (with the compiler error) or excluded (not part of the callable surface).
No LLM is involved at generation time.

Design: [`design.md`](design.md). Deviations found while implementing it, with evidence:
[`design-notes.md`](design-notes.md). Latest measured results: [`../verification/summary.md`](../verification/summary.md).

## Declare the package in the app's project file

```xml
<ItemGroup>
  <PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
  <NativeBindingSwiftPackage Include="https://github.com/guoyingtao/Mantis" Version="3.1.1" Products="Mantis" />
  <NativeBindingSwiftPackage Include="https://github.com/kishikawakatsumi/KeychainAccess" Version="4.2.2" Products="KeychainAccess" />
</ItemGroup>
```

A plain `dotnet build` of the iOS target generates each binding (or takes it from the cache), references
`<Id>.Binding.dll` and lets the iOS SDK embed the framework from the sidecar `<Id>.Binding.resources.zip`. C# uses
the namespace `<Id>Binding` (`MantisBinding`, `KeychainAccessBinding`). Working samples: `tests/declared/DeclaredApp`
(plain iOS app), `tests/declared/MauiDeclaredApp` (.NET MAUI, iOS target), `tests/declared/MultiTarget`
(`net11.0;net11.0-ios` library). iOS apps built with the iOS 27 SDK need the UIKit scene lifecycle (a scene
manifest and a scene delegate, MT7199); the samples show the shape (`tests/apps/Scene.cs`, `Scene.plist`; the MAUI sample
uses the MAUI 11 template's `SceneDelegate`).

| Item metadata | Meaning |
|---|---|
| `Include` | git URL of the Swift package, or a local package directory (relative to the project) |
| `Version` | exact version `x.y.z` (git only; ranges and branches are refused) |
| `Products` | product names separated by `;` (required) |
| `Id` | optional: binding id and namespace prefix; default from the last URL/path segment (`Auth0.swift` -> `Auth0Swift`) |
| `Modules` | optional: module names separated by `;` that replace module discovery (by default the modules of the products' targets and the modules they re-export with `@_exported import`) |
| `SwiftAdditions` | optional: a directory (relative to the project) with Swift files of your own, compiled with the package and bound into the same binding; see "When something is not bound" below |

The item is modelled on Microsoft's `AppleSwiftPackageReference` proposal (dotnet/macios#26463) under its own name; the proposal's names are provisional, so this is not compatibility with it.

## Objective-C and binary SDKs

Declared the same way; the vendor's Swift package is the input:

```xml
<NativeBindingSwiftPackage Include="https://github.com/googlemaps/ios-maps-sdk" Version="11.4.0" Products="GoogleMaps" Id="GoogleMaps" />
<NativeBindingSwiftPackage Include="https://github.com/AppsFlyerSDK/AppsFlyerFramework" Version="7.0.4" Products="AppsFlyerLib" Id="AppsFlyer" />
<NativeBindingSwiftPackage Include="https://github.com/OneSignal/OneSignal-XCFramework" Version="5.8.1" Products="OneSignalFramework" Id="OneSignal" />
<NativeBindingSwiftPackage Include="https://github.com/firebase/firebase-ios-sdk" Version="13.2.0" Products="FirebaseCore;FirebaseMessaging;FirebaseAnalytics;FirebaseAuth" Id="Firebase" />
```

Set `Id` when the repository name is not what the C# namespace should be: without it the Google Maps binding is
`IosMapsSdkBinding` (from `ios-maps-sdk`), with `Id="GoogleMaps"` it is `GoogleMapsBinding`.

The tool finds the modules behind the products (Swift, Objective-C/C, binary; an empty forwarding target such as
Google Maps' `GoogleMapsTarget` stands for the binary targets it depends on), reads them through Swift's importer and
wraps them like Swift code. Objective-C classes keep their names (`GMSMapView`, `OKCounterView`); initializers are
static `Create` factories; C functions, `extern` constants and `#define`s are statics of `<Id>Globals`; NS_OPTIONS
are raw integers (`OKFlags.Bold | OKFlags.Italic`); a protocol metatype such as `OneSignal.Notifications` is an object
whose methods are the protocol's static members. Rules and evidence: `docs/design-notes.md`, "Objective-C and binary
modules". The modules found are in `report.json` (`modules`, `moduleKinds`, `moduleNotes`); `nbtool generate
--modules A,B` names them explicitly when needed.

What reaches the app with `<Id>.Binding.dll` and its `.resources.zip`:

| | Carried |
|---|---|
| static libraries / static frameworks of binary targets | linked into the wrapper framework (with `-ObjC`, so categories and classes reached only by name stay) |
| dynamic frameworks of binary targets | separate xcframeworks next to the wrapper, every built slice, embedded by the iOS SDK |
| SwiftPM resource bundles (and their `PrivacyInfo.xcprivacy`) | at the root of the app bundle, where Xcode puts them (`BundleResource` items the package's targets add to the app; Google Maps throws without this) |
| `PrivacyInfo.xcprivacy` and bundles inside a static framework | inside the wrapper framework as `NBResources_<Name>.bundle` |
| system frameworks and libraries from the manifest's `linkerSettings` | linked by the wrapper framework (load commands), nothing to add in the app |

NS_ENUMs are the library's enums with their Objective-C values (`map.MapType = GMSMapViewType.Hybrid`); when a package
re-exports another module (`@_exported import`), that module is bound with it (Mapbox: `MapboxOptions.AccessToken` of
MapboxCommon, `CameraOptions` of MapboxCoreMaps).

Run time: Google Maps, AppsFlyer, OneSignal, Firebase, Google Sign-In, Facebook, Mapbox and Intercom run on the simulator
in the ten apps of `tests/declared/vendor` with made-up keys (`scripts/verify_vendor.py`, results in
`verification/vendor-summary.md`): their getting-started calls through the binding, C# delegates and observers, and
their resources. Anything that needs a valid key or an account is not checked. Not bound: C struct fields, lightweight
generic classes (skipped with a reason).

## When something is not bound (`SwiftAdditions`)

`report.json` lists every public member with the reason when it is not bound (a tuple, a generic method, a nested
collection, …). When you need such a member, write a few lines of Swift that expose it in a shape that has a rule, and
name their directory on the item:

```xml
<NativeBindingSwiftPackage Include="https://github.com/kishikawakatsumi/KeychainAccess" Version="4.2.2" Products="KeychainAccess"
                           SwiftAdditions="Native/KeychainAdditions" />
```

```swift
// Native/KeychainAdditions/KeychainEntries.swift
import Foundation
import KeychainAccess

public struct KeychainEntry {            // Keychain.allKeys(_:) returns [(String, String)]: a tuple has no rule
    public let service: String
    public let key: String
}

public func keychainEntries(_ itemClass: ItemClass) -> [KeychainEntry] {
    Keychain.allKeys(itemClass).map { KeychainEntry(service: $0.0, key: $0.1) }
}

public func keychainItemCount(_ keychain: Keychain) -> Int { keychain.allItems().count }   // [[String: Any]]: no rule
```

```csharp
using KeychainAccessBinding;

KeychainEntry[] entries = KeychainAccessAdditionsGlobals.KeychainEntries(ItemClass.GenericPassword);
nint count = KeychainAccessAdditionsGlobals.KeychainItemCount(Keychain.CreateWithService("my.service"));
```

- **Files.** Every `*.swift` file below the directory, recursively (hidden directories, `.build`, `.swiftpm` and `.git` are
  not searched; a symbolic link is refused), in the ordinal order of their relative paths. A file may `import` the modules
  of the declared products and system frameworks (Foundation, UIKit, …). The directory may be outside the project folder.
- **Build.** The files are compiled as the Swift module `<Id>Additions`, a second target of the generated wrapper package
  `NB<Id>` that depends on the declared products, and linked into the same framework `NB<Id>`. No other package, framework
  or lock record is involved, so it works the same with a git package and with a local one.
- **Binding.** The module's public API is bound by the same generator with the same rules, into the same `<Id>.Binding.dll`
  and namespace `<Id>Binding`. A library type in a signature of the additions is the binding's C# type of the library
  (`Keychain` above is the object `Keychain.CreateWithService` returns). Types keep their names; a type named like a type
  of the library is renamed `<Id>Additions<Name>` (the library's names never change because additions exist). Global
  functions and variables are statics of `<Id>AdditionsGlobals` (the library's are statics of `<Module>Globals`).
- **What to write.** Free functions and types of your own that take and return library types, and extensions of the
  library's classes, structs and enums (since 2026-11-30). The usual rules apply to what you write: no generics, tuples or
  nested collections in the public signatures.
- **Extensions of library types.** A member of `extension Keychain { … }` is bound as a member of the library's C# type,
  by the same rules as the type's own members: an instance method, property or subscript is called on the library
  object, a static member on the type, and an initializer becomes a static factory `Create…` (never a C# constructor, so
  it cannot take the signature of one of the library's):

  ```swift
  public extension Keychain {
      func allEntries() -> [KeychainEntry] { allKeys().map { KeychainEntry(service: service, key: $0) } }
      var entryCount: Int { allKeys().count }
      static func shared(service: String) -> Keychain { Keychain(service: service) }
  }
  ```

  ```csharp
  var keychain = Keychain.Shared("my.service");
  KeychainEntry[] mine = keychain.AllEntries();
  nint n = keychain.EntryCount;
  ```

  The library's members never change because of them: a member of yours whose C# name one of the type's own members (or
  of a bound library superclass) holds is not bound (NB1011, "its C# name … is taken"), and a member Swift cannot tell
  from one of the library's inside the generated wrapper (the same name, argument labels and parameter types, also once
  defaulted arguments are left out, or a property of the same name) stops the build with NB1010 naming both: Swift would
  either reject the library's call or silently call yours in its place. Not bound, each with NB1011 and the reason: an
  extension of a type this binding does not wrap (`extension String`, `extension UIView`), of a library protocol, of a
  generic library type (also a constrained one, `where`), of a library type that is itself not bound, a type declared
  inside an extension, and a conformance an extension adds (`extension Config: MyProtocol`; C# cannot pass the library
  value as that protocol). For these, write a free function that takes the value.
- **Cache.** The relative paths and bytes of the files are part of the cache key: an edit regenerates the binding, an
  unchanged directory is a cache hit that starts no process. Where the directory is is not part of the key.
- **Errors.** A missing or empty directory is NB1002. A compile error in the additions is NB1010 with the file (as you
  named the directory), line, column and the compiler's message; nothing is generated or cached. So is a member of yours
  that Swift cannot tell from one of the library's (above). The additions are your
  code: the compile fallback never drops anything from them. A public declaration of the additions that gets no binding
  (no rule, or rejected by a compiler) is listed in `report.json` and is warning NB1011 with the reason, on every build.
- **Not supported:** additions on a declaration that has to be bound together with another one (shared dependencies,
  below): NB1006.
- **report.json.** The additions' declarations carry `"additions": true`; `members`, `types` and the other counts are the
  library's alone; `additions` holds the module, directory, files, content hash and their own counts
  ([`report-format.md`](report-format.md)).

## Properties

| Property | Default |
|---|---|
| `NativeBindingCacheDir` | `$NATIVEBINDING_CACHE_DIR`, else the host's user cache folder: macOS `~/Library/Caches/NativeBinding`, Windows `%LOCALAPPDATA%\NativeBinding`, Linux `$XDG_CACHE_HOME/NativeBinding` or `~/.cache/NativeBinding` |
| `NativeBindingDotnet` / `NativeBindingToolPath` | the `dotnet` running the build / `tools/net11.0/nbtool.dll` of the package |
| `NativeBindingPackageAuthorization` | `netrc` (SwiftPM credentials are looked up in `.netrc`; no keychain prompt while binary artifacts download); `keychain` uses the macOS keychain. Validation of packages, plugins and macros is not affected |
| `NativeBindingConfiguration` | `Debug` for the app's `Debug` configuration, `Release` for every other one |
| `NativeBindingLockFile` | `NativeBinding.lock.json` next to the project (commit it); one file for both platforms: section `ios` (Swift package pins), section `android` (Maven modules and hashes), each side rewrites only its own. `NativeBindingUseLockFile=false`: no lock file |
| `NativeBindingLockMode` | `update` (write missing or stale records); `locked` (CI: never write, a missing or stale record is NB1007) |

## Behaviour

- Only the iOS target platform is touched; other target frameworks of a multi-targeted project build as before.
- The slice follows the RuntimeIdentifier: `iossimulator-arm64` -> simulator, `ios-arm64` -> device (no RID: both).
- Native configuration: the Swift packages and the wrapper are compiled with `xcodebuild -configuration Debug` only for
  the app's `Debug` configuration; Release, App Store and custom configurations get the optimized build without `DEBUG`.
- Pinned graph: every entry records the revisions of all packages of its graph (`pins.json`); the project's
  `NativeBinding.lock.json` (section `ios`) keeps them per declaration, and builds use exactly those revisions
  (`-onlyUsePackageVersionsFromResolvedFile`). Without a record the graph is resolved (not built) once and the lock
  written. Details: `docs/research/build-layer-hardening.md`.
- Cache key: tool build, URL/version/products (local package: directory name + content hash), Id, minimum iOS
  (`SupportedOSPlatformVersion`), TargetFramework, slice, native configuration, pins, Xcode build and Swift compiler
  version (read from files, no process), .NET SDK and iOS SDK pack version. A hit starts no process at all and requires
  every file of the entry intact (`files.txt`: hash and size); `obj/`/`bin/` wipes and `dotnet clean` keep the cache;
  concurrent builds of one declaration wait on a lock and an entry appears by an atomic rename. The same key gives the
  same bytes (binding assembly without PDB or paths, framework without debug map or ad-hoc signature, normalized zip).
- Design-time builds (`DesignTimeBuild=true`) only look the cache up (in their own state directory): never generation,
  no error on a miss.
- Declarations that would link the same code (two items whose packages depend on one library, or two products of one
  package declared as separate items) are detected from what each generated framework links (`graph.json` in the cache
  entry) and bound together: one SwiftPM graph and one framework `NB<IdA>_<IdB>` for them, and still one
  `<Id>.Binding.dll` with namespace `<Id>Binding` per item, so the app's code does not change. An `@objc` object of the
  shared library obtained through one binding can be passed to the other (C#: `NSObject`, or the owning binding's C#
  class when the shared library is itself declared, e.g. `SharedCoreBinding.Token`), and the library's global state
  and resources exist once; the shared library's pure Swift types stay unbound. Declarations that share
  nothing keep one framework each, as before. Details and measurements: `docs/research/shared-dependencies.md`.
- A local package may depend on other local packages by path (`.package(path: "../Core")`); they are copied with it,
  and a change in them invalidates the cache entry (their content hashes are kept in the entry's `local-deps.txt`).
- Per package one high-importance message with the member counts and the path of its `report.json`, copied to
  `obj/<config>/<tfm>/<rid>/nativebinding/<Id>/`. A failure is one MSBuild error: NB1001 generation failed (with the
  log path), NB1002 invalid declaration, NB1003 unsupported RuntimeIdentifier, NB1004 lock timeout, NB1005 duplicate
  Id, NB1006 declarations that carry the same code but cannot be bound together (the same package declared with two
  versions, no common version for a shared dependency, or a class that two frameworks both contain outside any SwiftPM
  graph, such as two vendor binaries embedding one library), NB1007 lock file missing, stale or not honoured in locked
  mode, NB1008 iOS reference assembly not found or unsupported `NativeBindingConfiguration`, NB1010 the Swift compiler
  rejects the `SwiftAdditions` (file, line, column, message), NB1000 internal error
  (also when nbtool could not start). Failures are not cached. NB1009 (warning): a non-iOS Apple target framework of a
  project with declarations gets no binding. NB1011 (warning): a declaration of the `SwiftAdditions` is not bound (with
  the reason).
- `-v:n` shows one `NativeBinding: start <process>` line for every process nbtool starts.

An app takes the package from nuget.org (`NativeBinding.Build` 0.1.0). This repository's own tests use the package packed
from the tree into a local folder feed instead (`dotnet pack src/NativeBinding.Build` -> `.work/feed`; `docs/development.md`,
"Building the package from source"). `tests/declared/nuget.config` and `tests/declared/Directory.Build.props` are this
Mac's test setup (feed, output under `.work/`, cache under `.work/nbcache`); an app needs neither.

## The generator on its own (`nbtool generate`)

```bash
export DOTNET_ROOT=$HOME/.dotnet DEVELOPER_DIR=/Applications/Xcode_27.2.app/Contents/Developer DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
$DOTNET_ROOT/dotnet build src/NativeBinding.Tool
TOOL=.work/build/NativeBinding.Tool/bin/Debug/net11.0/nbtool.dll

# a package from git, exact version, one or more products
dotnet $TOOL generate --id Mantis --url https://github.com/guoyingtao/Mantis --version 3.1.1 \
    --products Mantis --out .work/libs/Mantis/out --work .work/libs/Mantis/work

# a local package
dotnet $TOOL generate --id ToyLib --path reference/toy/ToyLib --products ToyLib \
    --out .work/libs/ToyLib/out --work .work/libs/ToyLib/work
```

Options: `--min-ios 17.0` (deployment target, default 17.0), `--slice simulator|device|both` (`--device` = both),
`--tfm net11.0-ios` (binding TargetFramework; default: the .NET version nbtool runs on, `net<major>.<minor>-ios`; the
`Microsoft.iOS.dll` for name lookup comes from that TargetFramework's iOS reference pack in `$DOTNET_ROOT/packs` (else the
running runtime's root), and NB1008 stops the run when not exactly one pack matches; `--ios-ref <Microsoft.iOS.dll>` or
`NB_MICROSOFT_IOS_DLL` name it explicitly; `--dotnet <host>` for the nested binding build, default `DOTNET_HOST_PATH`,
else the host running nbtool), `--keep-derived-data` (DerivedData is deleted after the run by default),
`--configuration Release|Debug` (default Release), `--resolved <Package.resolved>` (build with exactly these pins),
`--additions <dir>` (the `SwiftAdditions` of the item: Swift files compiled as the module `<Id>Additions`).
`nbtool resolve` is the MSBuild side (called by the package's targets).
`nbtool pack --entry <cache entry> --package-id <id> --version <x.y.z> --out <dir>` turns a cache entry into a NuGet
package (binding assemblies, framework, licence files of the package graph) for a plain `PackageReference`; a prototype,
nothing is published (`docs/research/build-layer-hardening.md`).

Output (`--out`):

| Path | Content |
|---|---|
| `wrapper/NB<Id>/` | the generated Swift package (`Package.swift`, `Sources/NB<Id>/Wrapper.swift`) |
| `NB<Id>.xcframework` | wrapper + library in one dynamic framework, SwiftPM resource bundles copied inside |
| `binding/` | `<Id>.Binding.csproj`, `ApiDefinition.cs`, `StructsAndEnums.cs` (namespace `<Id>Binding`), already built once |
| `report.json` | counts (including `emittedPartially`), the compile-fallback log, and one entry per public declaration with its status, reason and, for emitted callable members, `fullSignature` (false when only shortened default-argument variants are bound); every field: `docs/report-format.md` |
| `api/` | the `swift-api-digester` and `swift-symbolgraph-extract` dumps the generation was based on, and the library's generated `<Module>-Swift.h` (source of @objc enum values) |
| `logs/` | every xcodebuild / dotnet invocation with its full output |

The runtime test apps in `tests/apps/*/` use the generated project directly with
`<ProjectReference Include=".../binding/<Id>.Binding.csproj" />`.

Pipeline: resolve packages → refuse packages whose requested products need a build plugin or macro (they need the
user's trust decision; `-skipPackagePluginValidation` is never used) → build the library → read the public API of the
product modules (`swift-api-digester` joined with `swift-symbolgraph-extract` on USR) → generate → compile the
wrapper, dropping members the Swift compiler rejects (recorded, retried) → xcframework → compile the binding,
dropping members `bgen`/`csc` reject (recorded, retried) → `report.json`.

`--modules A,B` replaces module discovery with an explicit list.

`generate` without Xcode: `dotnet $TOOL emit --id ToyLib --modules ToyLib --api <dir with dumps> --out <dir>`
regenerates the code from existing API dumps (used by the golden tests) and writes `report.txt` and `report.json`.

## What C# sees

Beyond the table in `docs/design.md` (details and evidence: `docs/design-notes.md`):

- A library `@objc` protocol is bound under its Objective-C name: implement the C# model class directly.
- A Swift protocol that .NET cannot implement (it refines a non-library protocol, uses `Self`, …) is a C# *class*
  holding a library value (`WebAuth` from `Auth0Globals.WebAuth(...)`); only library values can be passed back.
- `[P]` / `[String: P]` of a library protocol is `NSObject[]` / `NSDictionary`; members taking one get an
  `out NSError` and fail before reaching the library when an element does not conform.
- A throwing function with an optional result returns null + `out NSError` (null without an error is a result).
- A Swift `async throws` closure parameter is a C# `Action<..., AsyncCompletion>`: call `Complete(value, error)`
  exactly once.
- A class with a generic ancestor (`UIHostingController<V>`) is created by a static `Create` returning its
  platform ancestor (`UIViewController`).
- A public non-generic SwiftUI view is created by `CreateViewController(…)`, one per initializer, returning a
  `UIHostingController` as `UIViewController` (`WhatsNewView.CreateViewController(whatsNew)`); its other members,
  generic views and `Binding<T>` are not bound.
- `x.kf`-style accessors are extension methods when the library declares the platform class conformant
  (`imageView.Kf().SetImage(url, …)`, Kingfisher).
- C enums and `@objc` Swift enums carry the library's raw values; optional scalars are `nint?`, `bool?`, `double?`.
- An Objective-C class or protocol bound by another declaration of the same group is that binding's C# type.
