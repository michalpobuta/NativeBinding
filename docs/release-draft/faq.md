# FAQ

Draft (state of the code on 2026-11-28). Answers come from the repository's own evidence; each names its source. Research figures about other projects are from
`docs/research/adoption.md` (looked up on 2026-11-27) and can be out of date by the time you read this. Package:
`NativeBinding.Build` 0.1.0 on nuget.org; repository: https://github.com/michalpobuta/NativeBinding.

## What is this, in two sentences?

You declare a Swift package (iOS) or a Maven library (Android) in your .NET project file, and `dotnet build` generates a .NET binding
for it: on iOS a generated Swift `@objc` wrapper compiled together with the library and bound with Microsoft's `bgen`, on Android Microsoft's
Java binder over the library's closure plus generated facades for Kotlin shapes. No language model is involved at generation time.

## Is it ready for production?

No claim of that is made. The package is a pre-release (0.1.0 on nuget.org); everything was verified on one Mac (Xcode 27.2, .NET SDK 11.0.100), never on a physical device and never on Windows or Linux. The vendor SDKs (Google Maps, AppsFlyer, OneSignal, Firebase, Google Sign-In, Facebook, Mapbox, Intercom) were
generated and launched on the simulator with made-up keys, and a few Android libraries were launched on an emulator the same way; nothing that needs a real key or account
was exercised (`supported-libraries.md`, `verification/vendor-summary.md`). Try it in a throwaway app first.

## What does error NBxxxx mean?

Every code, with what to do, is in `troubleshooting.md`. In one line each:

| Code | One line |
|---|---|
| NB1000 / NB2000 | internal error or the tool could not start: read the `-v:n` output, report with the log |
| NB1001 | iOS generation failed at a named stage: read the first error and the log; a network failure appears here, build again |
| NB1002 / NB2002 | the declaration is invalid (exact `Version`, `Products`, `Id`, `group:artifact`, https repository): fix the item |
| NB1003 | RuntimeIdentifier is not arm64 (`iossimulator-arm64` or `ios-arm64`): change it |
| NB1004 / NB2004 | another build holds the same cache entry for two hours: stop the stuck process, build again |
| NB1005 / NB2005 | two items have the same `Id`: set `Id` on one |
| NB1006 | two declarations carry the same code but cannot be bound together: one version, one item with several products, or drop one |
| NB1007 | iOS lock file missing, stale or not honoured (mostly in `locked` mode): build once in `update` mode, commit the file |
| NB1008 | no iOS reference assembly, or an unsupported `NativeBindingConfiguration`: check the workload; use `Debug` or `Release` |
| NB1009 (warning) | Mac Catalyst, macOS or tvOS targets get no binding: guard the code with `#if IOS` |
| NB2001 | Android binding build failed (a bare "csc exited with code 1" usually means a too long path): read the log |
| NB2003 | a bundled module is also provided by a NuGet package or another reference: add `Exclude` or remove the other reference |
| NB2006 | the Maven closure cannot be resolved (wrong coordinate, no network, 403, checksum mismatch): read the message |
| NB2008 / NB2009 | the restore did not plan the declaration / packages were restored late: restore, or build again |
| NB2010 | `NativeBinding.Build` is a `PackageReference` on Android: use `<Sdk Name=... />` |
| NB2011 | the lock file or a cached file does not match: if intended, delete the declaration's entry in the lock and restore; if not, investigate |
| NB2012 | a bundled `.aar` needs a newer Android API: raise `SupportedOSPlatformVersion` |
| NB2013 (warning) | a Microsoft package binds an older version than declared or needed: `MicrosoftPackage="false"`, or add a newer package |
| NB2014 (warning) | a module of the closure cannot be resolved and is left out: fix it or `Exclude` it |
| NB2016 (warning / error) | the compile fallback removed public types of the library: read the report; `NativeBindingAndroidRequiredTypes` makes it an error |
| NB2017 (warning) | a download from a repository that publishes no checksum, or only an MD5 one: prefer a repository that publishes SHA checksums |
| NB2018 | a bundled `.aar`'s manifest uses `${name}` placeholders without a value: set `AndroidManifestPlaceholders` (`name=value;...`) in the app project |
| NB2019 | a bundled archive is not a readable zip or its `AndroidManifest.xml` is not well-formed XML: the archive is broken as published |
| NB2020 | a bundled `.aar`'s `proguard.txt` cannot be followed (unbalanced braces, an unknown token or option before an `@`): report it with the line the message names |

NB2007 and NB2015 are not used.

## What is `NativeBinding.lock.json`? Do I commit it?

Yes, commit it. It is one file next to the project for both platforms. The `ios` section pins the revisions of the whole Swift package graph of each
declaration, so that the same graph builds on every machine (without it, a library's own dependencies would resolve to whatever their version ranges allow on the build day).
The `android` section pins the resolved Maven modules, the Microsoft package versions and the SHA-256 and source repository of every downloaded file. The first build writes it;
on CI build with `-p:NativeBindingLockMode=locked` so that nothing is written and a missing or different record fails the build (`NB1007` on iOS, `NB2011` on Android).
To accept an intended change: iOS, change the declaration or delete its entry under `ios.declarations`; Android, delete its entry under `android`; build or restore in the
default `update` mode, review the diff and commit. `NativeBindingUseLockFile=false` switches it off. The old lower-case name `nativebinding.lock.json` is not read any more.
The first resolution is trust on first use: see `TRUST.md`.

## My Mac went to sleep during the first build. Is the cache broken?

No. A failed download or generation is never cached: an iOS cache entry appears by one atomic rename when it is complete, an Android download is stored only after its checksum
check passed and is used only while its bytes still match the recorded SHA-256. Keep the machine awake and build again (`troubleshooting.md`).

## How is it different from Objective Sharpie?

- Objective Sharpie parses Objective-C headers into `ApiDefinition.cs`; it does not read Swift, and its output usually needs
  hand cleanup (`[Verify]` attributes). It is current: version 27.2.0.39 was published on 2026-11-10 (`adoption.md`, 3.1).
  This tool reads Swift modules (and Objective-C and binary modules through SwiftPM) and regenerates the binding from the declaration on every
  cache miss; you do not edit its output.
- This tool's input is a Swift package. A library that is only distributed through CocoaPods, Carthage or a loose xcframework, with no
  `Package.swift`, is not an input: the declaration item has no way to name it. (ML Kit for iOS is distributed only through CocoaPods, so it is not measured on iOS.)
- Sharpie gives you control over the exact surface. Here the surface is whatever the rules produce; what has no rule is skipped and listed.

## And Native Library Interop (the .NET MAUI Community Toolkit's "slim bindings")?

Native Library Interop has you write a small Swift or Java wrapper by hand, build it in Xcode or Android Studio, run Objective Sharpie and copy
`ApiDefinition.cs` into a binding project (`adoption.md`, 3.4). This tool generates that wrapper layer. The trade-off: a hand-written
slim binding exposes only what you wrote and can use idiomatic .NET shapes; the generated one exposes the whole
bindable API with the shapes the rules give (`NSDictionary`, `out NSError`, factories for some initializers). The research notes the Toolkit
repository's last commit was 2025-03-20 with 22 open issues, some saying it does not work with .NET 10 (as of 2026-11-27); this says nothing
about this tool's own maintenance, which will be visible in this repository.

## And `AndroidMavenLibrary`?

`AndroidMavenLibrary` downloads one artifact and its POM; dependencies are only verified, not added. In this repository's measurement
(`reference/measurement/android/results/summary.json`, 16 libraries, a MAUI app with only the `AndroidMavenLibrary` line, following each error message literally):
5 of the 16 libraries ended with a build, for 2 of those 5 the build bound no member, and 11 stopped at an error.
With a declaration through this tool, 16 of the same 16 libraries built into an APK (Auth0 since 2026-11-29, with made-up values for its manifest placeholders in `AndroidManifestPlaceholders`)
(compile and link; for a few libraries also a run on the emulator with made-up keys).
Both are from this repository's own runs, on the library versions in `supported-libraries.md`; they are not a statement about every library.
For libraries that Microsoft already binds (OkHttp, Retrofit, Glide, Lottie, Google Maps, Firebase in the measurement) the tool references
Microsoft's package and generates nothing; its report only compares. Part of the Kotlin gap this tool fills (suspend to `Task`, default
arguments, value classes) is being worked on in Microsoft's own generator for `net12.0-android` (`adoption.md`, finding 5), so that part of the value can shrink.
Unlike iOS, for a library Microsoft publishes a binding package for, this tool adds little beyond the lock file, the resolver and the report.

## And swift-dotnet-bindings (SwiftBindings)?

A separate project, by a different author. From `adoption.md` (3.6): its input is a compiled xcframework, not a SwiftPM declaration, and its generated C#
calls into the Swift ABI directly (P/Invoke) rather than through an `@objc` wrapper and `bgen`; it was at 0.20.x with 32 releases and says it was validated against 51 libraries
(a claim not checked here). It is better placed for Swift generics and existentials, which this tool skips (see the skip reasons in `supported-libraries.md`). This
tool declares the package in the project file and resolves it with SwiftPM. Neither project was tried against the other in this repository.

## And Microsoft's .NET 12 proposals?

`dotnet/macios#26463` and `dotnet/android#12495` (opened 2026-08-24, milestone .NET 12) propose declaring and resolving native dependencies. Both list generating
managed binding APIs as a non-goal (`adoption.md`, 3.5), so the generation half would still be needed. The item names in the iOS proposal are marked provisional;
this tool's item names echo them but promise no compatibility. If Microsoft ships first-party resolution, this tool could sit on top of it; nothing is promised.

## What share of an API gets bound, and what does not?

iOS, Swift packages built from source (`supported-libraries.md`, from `verification/summary.json`):
15 libraries, 14306 public callable members: 12398 emitted (86.7 %), 134 of those only as a shortened default-argument variant, 1895 skipped by rule, 13 dropped by the compile fallback; per library between 63.8 % (Alamofire) and 99.4 % (Mixpanel).
Of the entry points (the calls the vendors' getting-started guides need first): 179 of 179 bound, in 21 libraries and vendor SDKs.
What is skipped most: generic types and methods, generic SwiftUI views, Combine and `AsyncSequence` types, metatypes, tuples, members of error types, types of modules the package does not
wrap, `async` closures that cannot report a failure, C struct fields, lightweight generic classes. Android:
50091 of 64117 public members of the 16 corpus libraries are usable from C#, per library between 27.5 % (Firebase, 1000 of 3637, Microsoft's packages) and 99.6 % (Mixpanel, 549 of 551); Kotlin `@Composable` and `inline reified` functions
are not bound; Kotlin default arguments are bound with the full parameter list and, where the rules allow it, with the trailing shortened forms (`docs/release-draft/supported-libraries.md` has the counts per library).
Two cautions from the repository's own notes: "emitted" does not mean "called" (a member counts as emitted even when only a shortened default-argument variant is bound),
and a high share can hide missing first calls; that is what the entry-point list is for.

## Is the generated code safe?

You can read all of it: the generated Swift wrapper and the C# are in the cache entry (`wrapper/`, `binding-src/`). Properties that are established:
fail-closed generation (no rule: skipped and listed with a reason, no guessing); the generator's own output is byte-identical across separate processes, and the binding assembly
and the framework binary are now path-free and reproducible too (two generations in different directories gave identical assemblies and frameworks; the `.resources.zip`
archive differs only in the time stamps of its entries); wrapper code checks values coming from .NET before it calls the library for the collection, enum and `Sendable`
cases listed in `docs/design-notes.md`; collections that cross the boundary are checked, a completion called twice is ignored, and a released delegate answers instead of trapping.
Known hazards, from the same reports: a managed exception thrown in a C# callback that Swift called ends the process; `@MainActor` members can be called from any thread;
one trap is left on purpose (`nbReleased`: a weak delegate whose non-optional, non-throwing requirement is called by the library on another thread in the instant the .NET
object is freed). Those fixes are runtime-proven on this repository's test apps and on the vendor sample apps, not on every library.
Debug-configuration frameworks can still contain the build directory in compiler-generated messages; Release ones were checked and do not.
On Android, a downloaded archive never runs at build time (see `TRUST.md`), and what a bundled archive brings into your app (permissions, components, native libraries, consumer
rules) is listed in `report.json` under `bundledContents`.

## What runs on my machine at build time?

See `TRUST.md` for the full list. In short, on iOS: `nbtool` (a .NET program from the NuGet package), `xcodebuild` and `swift package dump-package`
(which fetch and build the declared package and its dependencies from source, or use their binary artifacts, and evaluate their `Package.swift` manifests),
`swift-api-digester`, `swift-symbolgraph-extract`, `dotnet build` of the generated binding project (`bgen`), and a few read-only utilities (`nm`, `otool`, `file`, `plutil`).
On Android: `nbtool` downloads POMs and artifacts over HTTPS from Google Maven, Maven Central and repositories you name, verifies them against the published checksums and the lock file, then runs
`dotnet build` and the JDK's `javac` (for the facades with `-proc:none`).
It does not run scripts or binaries from the downloaded packages, does not launch the built library, does not pass `-skipPackagePluginValidation` or `-skipMacroValidation`
(a package that needs a plugin or macro is refused), and contains no telemetry or network call of its own besides the Maven downloads. `DOTNET_CLI_TELEMETRY_OPTOUT=1` is set for every process it starts.

## Does it work on Windows? On CI?

- **Windows and Linux.** iOS generation needs a Mac with Xcode; there is no Windows route. With Pair to Mac the project evaluates on Windows, where the tool cannot run `xcodebuild`; this combination was not tried.
  Android generation does not need Xcode and has no macOS assumption in the code (pack folder names, path separators and cache folder are chosen per host), but nothing was built on Windows or Linux:
  only unit tests cover those decisions.
- **CI.** The cache is the directory to cache; the key includes the Xcode build, so cache by it. Commit the lock file and build with `NativeBindingLockMode=locked`. A macOS runner with the right Xcode is needed for iOS.
  `troubleshooting.md` has the details. The repository's own checks on a macOS runner are drafted in `ci/` and have not been run on a hosted runner.

## What about App Store review and privacy manifests?

SwiftPM resource bundles and a vendor's `PrivacyInfo.xcprivacy` are delivered as the app's own bundle resources at the root of the app bundle, where Xcode puts them; a manifest or bundle inside a static
binary framework goes to `NBResources_<Name>.bundle` inside the wrapper framework.
That the files arrive was checked on this repository's own fixtures and on the vendor sample apps (Google Maps throws without its bundle; it runs with it). Not checked: whether Apple's validation accepts a manifest in
a nested bundle, whether the wrapper framework itself needs a manifest, signing of the embedded frameworks (the device build was unsigned), and any App Store submission. Earlier rejections
(ITMS-91061) were traced to old community Firebase bindings that predate manifests (`adoption.md`, 1.6); this tool builds the vendor's current version, but proof needs an archive validated by Apple's tools.

## What happens when the library releases a new version?

Versions are exact. Change `Version`; the cache key changes; the next build generates the binding again (minutes) and rewrites that declaration's record in the lock file. New members appear in C#; a removed or changed Swift API shows up as a C# compile error in your code, where you can see it.
Ranges, branches and "latest" are refused on purpose. Libraries at versions other than those in `supported-libraries.md` are untested until you generate them: read the build summary line and `report.json`.
Overloads that collide in C# are named by their argument labels, so adding an overload in a new library version renames the old member (a compile error in your code) instead of silently moving the old name to the new overload.
The library's own dependencies do not float: their revisions are in the lock file and in the cache key, so two machines resolve the same graph until you update the record. An Xcode or .NET SDK update also regenerates the bindings, because both are part of the key.

## Can I use CocoaPods, Mac Catalyst, tvOS, macOS?

No. iOS target framework and Swift packages only (and Android with Maven libraries). Mac Catalyst, macOS and tvOS target frameworks of a project that declares a Swift package get no binding and a warning, `NB1009`; code that uses one must be iOS-only.

## Can I ship the generated binding as a NuGet package?

Not as a supported flow. `nbtool pack --entry <cache entry> --package-id <id> --version <x.y.z> --out <dir>` turns an iOS cache entry into a NuGet package (a prototype, tried only with the repository's
own samples, not on Windows or Linux, not with a vendor SDK, nothing published), and the key ties an entry to one Xcode build. Reusing bindings on other machines or on Windows is not a supported flow.

## What about the licences of the libraries I bind?

Each declared library keeps its own licence; the tool adds none to it. Users compile or bundle the libraries themselves. The package redistributes only `nbtool`, the MSBuild files and `THIRD-PARTY-NOTICES.txt`
(the snapshot of which Microsoft package binds which Maven artifact, derived from dotnet/android-libraries, MIT).

## Where do I report a bug or a security problem?

Bugs: https://github.com/michalpobuta/NativeBinding/issues, with the `NB` code, the log and the `report.json` lines. Security: `SECURITY.md`.
