# Getting started on iOS: declare a Swift package, call it from C#

Draft (state of the code on 2026-11-28). Placeholders: `<package-id>` and `<version>` stand for the NuGet package id and version once it is published
(in this repository the package is `NativeBinding.Build` 0.1.0 in a local folder feed and is not on nuget.org);
`<repository-url>` stands for the project's public repository.

This page takes an empty .NET MAUI app to a call into a Swift package. The example is Mantis 3.1.1 (an image-cropping
screen). The same declaration was built and run on the iOS simulator in a .NET MAUI app in this repository's
verification (`tests/declared/MauiDeclaredApp`, step "MAUI app on the simulator" in `verification/summary.md`).

## 1. Requirements

What the verification used, on one Mac (`verification/summary.json`, `toolchain`):

| | Verified |
|---|---|
| Mac | Apple silicon, macOS 27.2.1 |
| Xcode | 27.2, Swift 6.4.2, iOS 27.2 SDK |
| .NET SDK | 11.0.100 with the `ios` workload (27.2.11039) and `maui` 11.0.0; the apps run on CoreCLR, the .NET 11 default |
| Target framework | `net11.0-ios`, minimum iOS 17.0 |
| Simulator | iPhone 17, iOS 27.2, arm64 |
| Network | the first build clones the declared package (and its dependencies) with SwiftPM, so it needs access to the package's git host |

You need a Mac with Xcode for the generation step: the tool runs `xcodebuild` and Swift's own tools. There is no way to
generate a binding without them. A Windows host cannot generate (see `faq.md`).

Not verified in this repository:

- a physical iPhone or iPad (a device build was compiled and linked, unsigned, and never installed);
- any Xcode other than 27.2 and any .NET SDK other than 11.0.100; .NET 10 (`net10.0-ios`, Xcode 26.4) was verified until
  2026-11-28 and is not verified any more; Mono (the .NET 11 SDK refuses it for iOS, NETSDK1242); NativeAOT only for the
  toy library (P3 of the verification);
- x64 simulators: the tool builds arm64 only and stops with NB1003 for another RuntimeIdentifier;
- a .NET MAUI app that targets more than iOS (see step 2);
- Windows and Linux hosts (iOS generation needs a Mac with Xcode; nothing was built elsewhere);
- the vendor back ends: the vendor SDKs were launched on the simulator with made-up keys only, so anything that needs a valid
  key or an account (sign-in, push, payments, analytics upload, map tiles) was never exercised;
- App Store submission and validation.

## 2. Create the app

```bash
dotnet new maui -n MyApp
cd MyApp
```

The verified MAUI sample has `net11.0-ios` as its only target framework and references `Microsoft.Maui.Controls` `$(MauiVersion)`
(11.0.0 with the `maui` workload 11.0.0). Like the MAUI 11 template, it has a `SceneDelegate` (`MauiUISceneDelegate`) and the
scene manifest in `Platforms/iOS/Info.plist`: the iOS 27 SDK refuses an app without them (MT7199).
The default `dotnet new maui` template targets several platforms; a multi-target MAUI app was not built in this
repository's verification (a multi-targeted class library, `net11.0;net11.0-ios`, was). The tool only touches the iOS
target framework: the other target frameworks build as before, but the generated namespace (`MantisBinding`) does not
exist there, so code that uses it must sit in `#if IOS` or in a file compiled for iOS only. Mac Catalyst gets no binding.

For a first try, set only the iOS target framework in `MyApp.csproj`:

```xml
<TargetFrameworks>net11.0-ios</TargetFrameworks>
```

## 3. Declare the package

Add to `MyApp.csproj`:

```xml
<PropertyGroup>
  <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
</PropertyGroup>

<ItemGroup>
  <PackageReference Include="<package-id>" Version="<version>" PrivateAssets="all" />
  <NativeBindingSwiftPackage Include="https://github.com/guoyingtao/Mantis" Version="3.1.1" Products="Mantis" />
</ItemGroup>
```

| Metadata | Meaning |
|---|---|
| `Include` | git URL of the Swift package, or a local package directory relative to the project |
| `Version` | exact `x.y.z` (git only). Ranges, branches and a missing version are refused with NB1002 |
| `Products` | the package's product names, separated by `;` (required) |
| `Id` | optional: binding id and namespace prefix. Default: the last URL segment, so `Mantis` gives the namespace `MantisBinding` (`Auth0.swift` gives `Auth0Swift`) |
| `Modules` | optional: module names separated by `;` that replace module discovery. By default the modules of the products' targets and the modules they re-export with `@_exported import` are wrapped |

Take the exact version and the product names from the library's `Package.swift` and its release page.
`NativeBinding.Build` itself is a normal `PackageReference` on iOS (on Android it is an MSBuild SDK, see the Android page).
Only the `net*-ios` target framework is touched; on Mac Catalyst, macOS and tvOS target frameworks of the same project the
build warns with `NB1009` and gives no binding.

The first build also writes `NativeBinding.lock.json` next to the project: commit it (section 6a).

## 4. Build

```bash
dotnet build -f net11.0-ios -v:n
```

`-v:n` (normal verbosity) shows one line for every process the tool starts. On an Apple silicon Mac the iOS SDK builds the
simulator slice by default (the verification's app folders are `iossimulator-arm64`); the tool generates the slice that
matches the RuntimeIdentifier: `iossimulator-arm64` simulator, `ios-arm64` device, no RuntimeIdentifier both.

### What the first build does

For each declared package the tool computes a cache key and looks for an entry. On a miss it:

1. builds the package with `xcodebuild` (SwiftPM fetches the package and its dependencies here);
2. reads the public API of the package's modules with `swift-api-digester` and `swift-symbolgraph-extract`;
3. generates a small Swift wrapper that exposes the API through `@objc`, and compiles it; members the Swift compiler
   rejects are dropped and recorded;
4. builds one xcframework containing the wrapper and the library;
5. generates `ApiDefinition.cs` and `StructsAndEnums.cs` and builds them with Microsoft's `bgen` into `Mantis.Binding.dll`;
6. publishes the result into the cache with one rename and references the dll from your project.

The app build then embeds the framework from the sidecar `Mantis.Binding.resources.zip`.

If the Mac goes to sleep or the network drops during the first build, the build fails (usually as `NB1001`, stage `library-build`,
with SwiftPM's error in the log). A failed generation is never cached and an entry appears only by one atomic rename when it is
complete, so nothing half-written is reused: keep the Mac awake and build again.

### How long it takes

Times come from one run on one Mac (2026-11-29, Xcode 27.2, .NET SDK 11.0.100) and vary by about 20 % between runs. They include fetching the packages on that run's network.

| What | Seconds |
|---|---:|
| `nbtool generate` for Mantis 3.1.1 alone | 17.5 |
| First build of an app that declares Mantis and KeychainAccess, cold cache | 35.2 |
| Second build, nothing changed (no process started by nbtool, no xcodebuild) | 1.4 |
| Build after deleting `obj/` and `bin/` (binding taken from the cache) | 6.3 |
| Build after a C# edit | 2.3 |
| .NET MAUI app with the same two declarations, bindings from the cache | 12.9 |
| `nbtool generate` for Stripe / Adyen / StreamChat / RevenueCat | 83.5 / 74.5 / 156.7 / 129.4 |
| `nbtool generate` for Firebase (four products) | 90.4 |

Disk: while a large library builds, `xcodebuild` needs gigabytes of temporary space (`scripts/verify.py` does not start the Firebase build with less than 4.0 GB free, or any other SDK with less than 2.0 GB)
and its DerivedData is deleted afterwards. The cache itself after the declared-package step: 34.5 MB.

A Release build (any configuration other than `Debug`) compiles the native code optimized, which can take up to about twice as long
for the first build as a Debug one (`docs/research/build-layer-hardening.md`, A2); the two are separate cache entries.

### What the build prints

At normal verbosity, in this order (text from `Resolver.cs` in `src/NativeBinding.Tool/Integration`; the counts of your library will differ):

```text
NativeBinding: Mantis (https://github.com/guoyingtao/Mantis 3.1.1): cache miss, generating the binding (simulator); this runs xcodebuild and takes minutes. Log: <cache>/v1/tmp/.../nbtool.log
NativeBinding: start xcodebuild ...
NativeBinding: Mantis (https://github.com/guoyingtao/Mantis 3.1.1): generation finished with exit code 0 after 19 s
NativeBinding: Mantis (https://github.com/guoyingtao/Mantis 3.1.1): cached <cache>/v1/Mantis-<20 hex digits>
NativeBinding: Mantis: <n> of <n> members bound (<n> only with shortened default arguments), <n> not bound (<n> without a rule, <n> rejected by a compiler). Report with the reason for each: <report.json>
```

The last line is printed at high importance on every build, also on cache hits (a hit prints `cache hit <entry>` instead of
the first four lines and starts no process). A failure is one MSBuild error with a code (`NB1000` to `NB1008`; `NB1009` is a warning; see
`troubleshooting.md`) and, for generation failures, the path of the log.

## 5. Use it from C#

The generated code is in the namespace `MantisBinding`. This is the shape verified in `tests/declared/MauiDeclaredApp/Platforms/iOS/AppDelegate.cs`
(it presents Mantis's crop screen over the MAUI page, crops, and receives the Swift delegate callback in C#):

```csharp
using MantisBinding;
using UIKit;

class CropHandler : CropViewControllerDelegate
{
    public override void CropViewControllerDidCrop(CropViewController controller, UIImage cropped,
        Transformation transformation, CropInfo cropInfo)
    {
        // cropped is a UIImage; cropInfo.CropSize is a struct handed over from Swift
    }

    public override void CropViewControllerDidCancel(CropViewController controller, UIImage original) { }
}

// keep the handler in a field: the library holds its delegate weakly
var crop = MantisGlobals.CropViewController(image);   // a global Swift function is a static of <Id>Globals
crop.Delegate = handler;
crop.ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
rootViewController.PresentViewController(crop, false, null);
```

What C# sees (details: `docs/design-notes.md`):

- Swift classes keep their names; a Swift `UIViewController` subclass is returned as a `UIViewController` subclass you can present.
  Objective-C classes keep their Objective-C names; initializers are static `Create` factories.
- A library protocol that can be implemented from C# is a class to derive from (`CropViewControllerDelegate`); optional
  methods with a default in Swift are optional in C#.
- `throws` becomes `out NSError`; `async` becomes a `Task`; closures become `Action` / `Func`.
- Swift structs are classes in C#; assigning one copies it. Nested struct properties write through to their owner.
- C enums (`NS_ENUM`) and `@objc` Swift enums carry the library's own raw values (`map.MapType = GMSMapViewType.Hybrid`); `NS_OPTIONS`
  are raw integers you combine with `|`; optional numbers are `nint?`, `bool?`, `double?`.
- A public, non-generic SwiftUI view is created by `CreateViewController(...)`, one per initializer, and returns a
  `UIHostingController` as a `UIViewController` (`WhatsNewView.CreateViewController(whatsNew)`). Its other members, generic views
  and `Binding<T>` are not bound.
- Nothing is bound without a rule: a member without a rule is skipped and listed (next section).

**C# names depend on the library's overloads, not on the order of declarations.** Members that would collide in C# are named by their
argument labels (`Request` / `Request2` no longer exist), and initializers whose C# parameter types repeat another initializer's become
label-named factories: KeychainAccess `new Keychain(service)` is `Keychain.CreateWithService(service)`. Builder-style setters get
`With...` (`Badge.WithText`). If a later library version adds an overload that collides, the existing member is renamed (a compile
error in your code) instead of the old name silently moving to the new overload. Read the generated names in `report.json` or in the
cache entry's `binding-src/ApiDefinition.cs`, not from older samples.

Vendor SDKs (Objective-C and binary) are declared the same way. Google Maps, AppsFlyer, OneSignal, Firebase, Google Sign-In,
Facebook, Mapbox and Intercom were generated and then launched on the iOS simulator in sample apps with made-up keys; their
getting-started calls, C# delegates and observers, and resources worked (`verification/vendor-summary.md`:
10 of 10 apps, 165 of 165 checks).
That says nothing about what the SDKs do with real keys.

## 6. Where things are

| What | Where |
|---|---|
| Cache | `~/Library/Caches/NativeBinding/v1/<Id>-<20 hex digits>/` (the default). Override with the MSBuild property `NativeBindingCacheDir` or the environment variable `NATIVEBINDING_CACHE_DIR` |
| In an entry | `lib/<Id>.Binding.dll` and `.resources.zip`, `report.json`, `key.txt` (the exact inputs of the key), `nbtool.log`, `logs/` (every xcodebuild and dotnet invocation with its output), `wrapper/` (the generated Swift package), `binding-src/` (`ApiDefinition.cs`, `StructsAndEnums.cs`, the binding project) |
| Report next to your project | `obj/<configuration>/<tfm>/<rid>/nativebinding/<Id>/report.json` (copied on every build) |
| Failure logs | `obj/.../nativebinding/<Id>/nbtool.log` and `logs/` (copied there on a failed generation) |

The key changes with: the tool build, the package URL and version (or a local package's content), the products, the `Id`,
the minimum iOS version, the target framework, the slice, the native configuration (Debug or Release), the resolved revisions of the
whole package graph (the pins, see below), the Xcode build, the Swift compiler version, the .NET SDK and the
iOS SDK pack version. An Xcode or SDK update therefore generates the binding again.
A hit requires every file of the entry to be intact (`files.txt` holds the SHA-256 and size of each); an entry that lost a file
(for example because the system cleaned the cache folder) is reported as "not usable" and generated again. `obj/`, `bin/` and `dotnet clean` do not
touch the cache. Failures are never cached. To start over, delete the cache directory.

Design-time builds (what an IDE runs in the background) only look the cache up: they never generate, and a miss is not an
error. The first IDE load after adding a declaration therefore shows no binding until the first real build has run.

### 6a. The lock file

`NativeBinding.lock.json` is written next to your project by the first build (set `NativeBindingLockFile` to move it,
`NativeBindingUseLockFile=false` to switch it off). Its `ios` section records, per declaration `Id`, what was declared and the
resolved revision of every Swift package in the declaration's graph, including the packages the library depends on, so that the
same graph builds on every machine and not "whatever the dependency ranges allow today". **Commit it.** Later builds use exactly
those revisions (`xcodebuild -onlyUsePackageVersionsFromResolvedFile`). Without a record the graph is resolved once, not built,
and the record written.

- On a CI machine set `NativeBindingLockMode=locked`: the build never writes the file, and a missing file, a missing or stale record
  or pins that SwiftPM refuses are `NB1007`.
- A record made for another version or products of the declaration is replaced automatically in `update` mode (the default).
  To take newer revisions of the dependencies of an unchanged declaration, delete that declaration's entry under
  `ios.declarations` in the file and build once in `update` mode; commit the result.
- The same file also holds the `android` section of an Android declaration; each side rewrites only its own.
- Design-time builds (an IDE's background builds) never write it.

## 7. Reading `report.json`

Every public declaration of the wrapped modules is in `declarations` with one of four statuses:

| `status` | Meaning |
|---|---|
| `emitted` | in the generated binding. If `fullSignature` is `false`, only shortened variants (default arguments omitted) are bound |
| `skipped` | no rule maps it; `reason` says which |
| `dropped` | the Swift or C# compiler rejected it; `error` has the compiler message |
| `excluded` | not part of the callable surface (implicit, SPI, internal, underscored, overrides, operators, Codable/Hashable boilerplate) |

The counts are under `members` (`total`, `emitted`, `emittedPartially`, `skippedByRule`, `droppedByFallback`, `excluded`),
`types` and `enumCases`; `skipReasons` is the top 25 skip reasons with counts, `dropErrors` the same for dropped members.

```bash
jq '.members' report.json
jq -r '.declarations[] | select(.status=="skipped") | "\(.path)\t\(.reason)"' report.json
jq -r '.declarations[] | select(.status=="emitted" and .fullSignature==false) | .path' report.json
```

Two cautions that the repository's own notes make: a member counts as emitted even when only a shortened variant is
bound, and a library can have a high emitted share while the first calls an app needs are missing. For the libraries in
`supported-libraries.md` the calls the vendors' getting-started guides need first are listed in `verification/entry-points.json`.

### When a member you need is not bound

1. Find it in `report.json` (`path` is the Swift declaration, for example `Type.method(label:)`) and read `reason`.
2. Reasons you will meet often (from `supported-libraries.md`): generic types and methods; SwiftUI types; Combine and
   `AsyncSequence` types; metatypes; tuples; members of error types; a type from a module of the package that is not wrapped
   (only the modules of the products you declared are wrapped; adding the product that holds the type to `Products` can help,
   which is why the Firebase sample declares several products in one item); `async` closures that cannot report a failure.
   The rules and what is not done are in `docs/design-notes.md`, "Not done".
3. If another bound member does the same job, use it.
4. Otherwise write the few lines of Swift that expose it in a shape that has a rule, next to your app, and name their
   directory with `SwiftAdditions` on the item:

   ```xml
   <NativeBindingSwiftPackage Include="https://github.com/kishikawakatsumi/KeychainAccess" Version="4.2.2"
                              Products="KeychainAccess" SwiftAdditions="Native/KeychainAdditions" />
   ```

   ```swift
   // Native/KeychainAdditions/KeychainEntries.swift: Keychain.allKeys(_:) returns tuples, which have no rule
   import KeychainAccess

   public struct KeychainEntry { public let service: String; public let key: String }

   public func keychainEntries(_ itemClass: ItemClass) -> [KeychainEntry] {
       Keychain.allKeys(itemClass).map { KeychainEntry(service: $0.0, key: $0.1) }
   }
   ```

   The next build compiles them with the package (as the module `KeychainAccessAdditions`) and binds them into the same
   binding: `KeychainAccessAdditionsGlobals.KeychainEntries(ItemClass.GenericPassword)` returns `KeychainEntry[]`, and
   `ItemClass` is the library's own C# enum. Write free functions and types of your own, or extend a library type: the
   members of `extension Keychain { public func allEntries() -> [KeychainEntry] … }` become members of the C# type
   `Keychain` (`keychain.AllEntries()`; a static member as `Keychain.Shared(…)`). A compile error in them stops the build
   with NB1010 (file, line, message), and so does a member Swift cannot tell from one of the library's; a declaration of
   yours that gets no binding is warning NB1011. Details: [`docs/reference-ios.md`](../reference-ios.md), "When something
   is not bound". Sample: `tests/declared/AdditionsApp`. (The other way is a local Swift package of your own that depends
   on the library, declared as its own item: `Include` is a directory, no `Version`; a local package that depends on a remote
   one is not covered by the verification, and its types are not the library binding's types.)
5. If the member should be bound by the tool itself, open an issue with the `report.json` line (`<repository-url>/issues`):
   the tool skips what it has no rule for instead of guessing, so a missing member means a missing rule.

## 8. Run it

Start the app the way you normally start an iOS app on a simulator (command line, Visual Studio Code, Rider, Visual Studio with Pair to Mac).
The repository's own runner is `scripts/run_app.py`, which reads the app's console output; it is a test tool, not part of
the package.

A device build was verified only as `dotnet build -r ios-arm64 -p:EnableCodeSigning=false`: the framework was generated for the
device slice, compiled and linked, and the bundle was left unsigned. Signing and installing were not tried.

## 9. Before you ship

- **Privacy manifests and resources.** SwiftPM resource bundles (and their `PrivacyInfo.xcprivacy`) reach the root of the app bundle,
  where Xcode puts them for a native app (the build adds them as `BundleResource` items; Google Maps throws without this).
  A `PrivacyInfo.xcprivacy` or a bundle inside a static binary framework is carried inside the wrapper framework as
  `NBResources_<Name>.bundle`. That they arrive in the app is proven on the vendor sample apps and this repository's fixtures; whether
  Apple's validation reads a manifest that sits in such a nested bundle was not checked.
- **Build configuration.** The native library and the wrapper are compiled with `xcodebuild -configuration Debug` only for your app's
  `Debug` configuration. Release, App Store and any custom configuration get the optimized build (`-O`, `DEBUG` not defined); a
  Release build can never pick up a Debug build because only the configuration literally named `Debug` maps to it. Set
  `NativeBindingConfiguration` to `Debug` or `Release` to override (anything else is `NB1008`). The two are separate cache
  entries. If the Swift optimizer crashes on a generated wrapper in a Release build, the wrapper alone is rebuilt unoptimized
  (`wrapperOptimization` in `report.json`).
- **Several declarations that share a dependency.** Declarations whose packages depend on the same Swift package (for example `Nuke` and
  `NukeUI` declared as two items, or several Firebase products) are detected from what each framework links and built together into
  one framework (`NB<IdA>_<IdB>`) with one SwiftPM graph; each item still gives its own `<Id>.Binding.dll` and namespace, so your code
  does not change. An object of the shared library obtained through one binding can be passed to the other (typed as `NSObject`, or as
  the owning binding's class when that library is itself declared). The shared library's pure Swift types stay unbound. Declarations that
  cannot be put in one graph (the same package declared with two versions, no common version, or a class that two frameworks both
  contain outside any SwiftPM graph, such as two vendor binaries that embed one library) fail with `NB1006`. Declaring several products
  of one package in one item (`Products="Nuke;NukeUI"`) always gives one framework.
- **A managed exception thrown from a C# callback** that Swift called ends the process: Swift has no unwinding
  (`docs/research/review-ios-generator.md`, section C). Likewise `@MainActor` members can be called from any thread, and a weak delegate
  called by the library in the instant its .NET object is freed, on another thread, can still stop the process
  (`nbReleased`, `docs/research/hardening-ios-generator.md`).
- **After an incremental rebuild an app can fail to start** with `Failed to load AOT module '<Id>.Binding' ... out of date`; a clean
  build (delete `obj/` and `bin/`) fixes it. The cause was not investigated.
- **Not bound**, skipped with a reason in `report.json`: generic SwiftUI views and views as values, `Binding<T>`, Combine and
  `AsyncSequence`, tuples, most metatypes, non-throwing `async` closures, closures that take closures, C struct fields, lightweight
  generic classes. Enum cases newer than your deployment target are not guarded by `#available` (the compiler fallback drops them).
