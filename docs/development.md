# Working on NativeBinding: requirements, verification, layout

What this repository's own test run needs and does. Users of the package do not need this page; see the
[`README.md`](../README.md). (This text was part of the README until 2026-11-30.)

## Requirements (this repository's Mac)

Verified on 2026-11-30 (full run from a clean `.work/`, exit 0, and the vendor apps) on (`verification/summary.json`, `toolchain`, records what a run used):

- Xcode 27.2 (Swift 6.4.2, iOS 27.2 SDK) at `/Applications/Xcode_27.2.app`, selected per process with `DEVELOPER_DIR`
  (`xcode-select` may point elsewhere); iPhone 17 simulator on iOS 27.2
- .NET SDK 11.0.100 with the workloads `ios` 27.2.11039, `android` 37.2.31, `maui` 11.0.0 (`global.json` pins the SDK;
  on this Mac in `~/.dotnet`, so every call needs `DOTNET_ROOT=$HOME/.dotnet`). The apps run on CoreCLR, the .NET 11
  default for iOS and Android; Mono cannot build an iOS app on .NET 11 (NETSDK1242); NativeAOT is checked by P3
- Python 3 (only for the verification scripts)
- Android: Android SDK in `~/Library/Android/sdk` with the platform `android-37.0`, a JDK 21 (the .NET 11 Android
  workload's minimum; the build finds Microsoft's OpenJDK 21 by itself, and the scripts use the JDK the build resolves,
  not the first `javac` on `PATH`); for the runtime checks the AVD `e2e_Pixel_Phone` (API 35, started headless and
  read-only on port 5580, killed afterwards)

The .NET 10 / Xcode 26.4 state verified before is `.parallel-work/main-final-verified-2026-11-28.tar.gz`; .NET 10 is not
verified any more. The generator itself is not tied to a .NET version: in an app it uses the app's TargetFramework, the
`Microsoft.iOS.dll` the build resolved and the build's `dotnet`; standalone (`nbtool generate`, `docs/reference-ios.md`) it uses the running
SDK.

## Verify

```bash
scripts/verify.sh                      # unit tests + P0 (toy, Rules fixture) + P1 (15 corpus libraries) + P2 (runtime apps) + P4 (declared packages) + entry points
scripts/verify.sh --only declared      # P4 only: pack NativeBinding.Build, build/run the apps in tests/declared (cache, design-time, device, MAUI)
scripts/verify.sh --only shareddeps    # P5 only: two declared packages sharing a dependency (tests/fixtures/SharedDeps), NB1006
scripts/verify.sh --only buildlayer    # P6 only: lock file, damaged entry, deterministic outputs, design-time state, odd paths, pack
scripts/verify.sh --only toy,Mantis    # a subset (ids from reference/measurement/tools/corpus.json; toy = ToyLib)
scripts/verify.sh --no-runtime         # compile checks only
scripts/verify.sh --only toy --coreclr # P3: the toy app also compiled with NativeAOT (Release, PublishAot=true); the other apps run on CoreCLR, the default
scripts/verify.sh --sdks               # also the eight binary / Objective-C / vendor SDKs of corpus-binary.json and corpus-extra.json (generates, compiles and links the vendor SDKs; launches nothing)
scripts/verify.sh --only sdks          # the SDK step alone
python3 -I scripts/verify_vendor.py    # the script that LAUNCHES the ten vendor SDK apps of tests/declared/vendor on the simulator (made-up keys)
scripts/verify.sh --only android       # A: our own Maven library declared in Android / MAUI apps + read-only emulator run
scripts/verify.sh --android-corpus     # also the 16 Android corpus libraries + the corpus extension (Google Sign-In, ML Kit,
                                       #   Facebook, Mapbox, Intercom) declared in MAUI apps (compile only)
scripts/verify.sh --android-runtime    # also corpus libraries at run time on the read-only emulator, made-up keys
```

User additions (`SwiftAdditions`, `JavaAdditions`; `docs/design-notes.md`, "User additions"): P4 builds and runs
`tests/declared/AdditionsApp` (KeychainAccess from git with Swift additions, among them an extension of `Keychain` whose
members are called on the C# type `Keychain`; the library's declarations compared with those of the same declaration without
additions; cache hit, an edit regenerates) and checks NB1010, NB1011, NB1002 and the NB1006 refusal on the MiniPkg and
SharedDeps fixtures (MiniPkg also without additions as the reference; extension members bound and called from C#, each shape
without a rule warned with its reason; an extension member Swift cannot tell from the library's is NB1010; one whose C# name
the library holds is NB1011 and leaves the library's declarations as they are); A builds and runs
`tests/declared/AndroidAdditionsApp` (our greeter with Java additions; Debug after an edit, Release with R8) and
`tests/declared/MixpanelAdditionsApp` (Mixpanel 8.13.0, no token, no network), and checks NB2021, NB2022, NB2023, NB2002 and
NB2024 (a group, and OkHttp, which Microsoft binds).

Git repositories of the run's own. P6 and the Android determinism step keep a cache directory inside a git repository
they create under `.work/` (`scratch_commit` in `scripts/verify.py`: `git init` and empty commits, with the user's and the
system's git configuration switched off and the repository's own `.git` named in every call, so git never looks at the
checkout). What is generated must not depend on the repository it is generated in, and with a repository of its own the
check does not depend on the tree being a git checkout or on a commit somebody makes during a run
(`docs/design-notes.md`, "Nothing of the repository the cache is in").

The package under test. `tests/declared/Directory.Build.props` lists `~/.nuget/packages` as a restore fallback folder (so
that the workload's packages are not downloaded again), and NuGet looks in the packages folder first, then in the fallback
folders, and only then in the sources. A `NativeBinding.Build` of the same version left in `~/.nuget/packages` therefore
wins over the one just packed into `.work/feed` (this happened; `docs/design-notes.md`, "Run of 2026-11-30"). The scripts
no longer depend on that folder being clean: after every `dotnet pack`, `toolchain.install_tree_package` has NuGet extract
the feed's package into the packages folders under `.work/`, and each phase (P4, P5, P6, A) ends with the step "every build
of this phase used this tree's NativeBinding.Build", which compares the extracted package with the `.nupkg` file for file
and reads from every `project.assets.json` where the package was resolved from. The corpus and run-time scripts record the
same comparison per build (`packageProblem`), and the Android gate fails on any; `scripts/verify_vendor.py` does it per
app. An ad-hoc `dotnet build` or `dotnet restore` outside the scripts must set `NUGET_PACKAGES` to a folder under `.work/`,
or it leaves such a copy in `~/.nuget/packages`.

Android run-time apps (`scripts/android_runtime_corpus.py`, checks in `tests/declared/CorpusRuntime/`, one emulator
session per app, approved 2026-11-27 with made-up keys only): Mixpanel (generated binding), OkHttp (Microsoft's
package), Firebase (Microsoft's packages, options built in code), Coil (Kotlin first; `ExecuteAsync` through the
suspend facade, cancellation), Facebook and Intercom (generated bindings of libraries Microsoft does not bind; Intercom's
app does not build because of Microsoft's `Xamarin.AndroidX.Paging.Runtime` 3.5.3, see `docs/design-notes.md`). A check
line is `NBEXP CHECK <name> PASS|FAIL|REFUSED`; REFUSED means the SDK rejected the made-up key and the rejection reached
C# (an exception or a callback), which is not a defect of the binding.

The toolchain comes from the environment (`scripts/toolchain.py`): `NB_DOTNET_ROOT` or `DOTNET_ROOT` (default `~/.dotnet`;
the SDK must satisfy `global.json`, otherwise the run stops at once), `DEVELOPER_DIR` (default
`/Applications/Xcode_27.2.app/Contents/Developer`), `NB_SIMULATOR_UDID` (default the iPhone 17 on iOS 27.2 of this Mac),
`NB_JAVA_HOME` (default the JDK the .NET Android build resolves). `summary.json` records what was used: `xcodebuild
-version`, Swift, `dotnet --version`, the iOS / Android / MAUI packs, the simulator and its runtime, the Android JDK.

The script starts from a clean `.work/` (or, with `--only`, clean directories for the selected libraries), builds
one library at a time and deletes its DerivedData, boots the iPhone 17 simulator only for the runtime apps,
uninstalls them and shuts the simulator down at the end. It writes `verification/summary.json` and
`verification/summary.md` (per library: wrapper compiles, binding compiles, members total / emitted / of which
partially / skipped by rule / dropped by fallback / entry points; per runtime app: pass/fail and the app's log
lines; the entry-point check of `verification/entry-points.json` by `scripts/check_entry_points.py`, whose optional
group, the eight SDKs, counts only when `--sdks` generated them; the Android entry points of
`reference/measurement/android/entry-points*.json` by `scripts/check_android_entry_points.py`). The Rules
fixture is generated and run like a library but is not counted in the corpus totals. It exits non-zero if the unit
tests, P0, P4, P5 or P6 fail (`--no-declared` skips P4 to P6), a library generated in the run does not build, wrap
or bind, a wrapper framework carries the user name or this checkout's path, a runtime app fails, P3 fails when
requested, an SDK of `--sdks` fails or is not run, or an entry point that passes in
`verification/entry-points-baseline.json` no longer passes, or a file under `verification`, `scripts`, `src`, `tests`
or `docs` contains the home-folder root or the user name (`publishable_leaks`). The user name may appear in those files and in
the packed `NativeBinding.Build` only inside the repository's public address, read from `<RepositoryUrl>` of
`src/NativeBinding.Build/NativeBinding.Build.csproj` (`toolchain.publishable_leak`; the address, with or without
`https://`, optionally followed by `.git`, and only where it ends, so a longer repository or owner name still fails). The
step `leak_gate_control` proves on every run that the gate still bites (`leakGateControl` in `summary.json`: the address
alone passes; the user name elsewhere, a longer name and the home-folder root fail) and fails the run otherwise. The checks
of generated output (wrapper frameworks, binding assemblies, Android binding files) allow nothing. The Android corpus and run-time results gate the exit code
too (`android_gate` in `scripts/verify.py`): a corpus app that does not build unless `verification/android-baseline.json` names it
with the reason, an Android entry point that passed in that baseline and does not now, a built run-time app that fails a check,
an emulator that did not run. Entries are added to that baseline by `scripts/update_android_baseline.py`, never removed or
loosened by a run. A build that prints nothing for 5 minutes is sampled (`sample`, read-only),
killed and reported as a stall with what it was waiting for (`logs/pass1-stall-sample.txt`).

Runtime apps (`tests/apps/`, generated bindings only, each check prints `NBTEST CHECK <name> PASS|FAIL`):

- `ToyApp`: every check of `reference/toy/dotnet/App/Main.cs` (globals, SwiftPM resource, struct box, enum,
  async/throws, closure + payload enum, delegate, actor, `UIView` subclass, default-argument overload, generic
  erasure, identity).
- `MantisApp`: presents the Mantis crop screen from C#, calls crop, receives the Swift delegate callback.
- `MixpanelApp`: dummy token, offline calls only (instance identity, track, identify → distinct id, reset).
- `StripeApp`: `PaymentSheet.Configuration` and nested appearance structs written and read back
  (nested-struct write-back); the sheet is never presented and no Stripe API is called.
- `MixpanelApp` also: `registerSuperProperties` with string/number/bool read back, `track(event:properties:)`,
  a non-conforming value rejected before reaching the SDK (no flush is requested).
- `RulesApp` (`tests/fixtures/RulesPkg`): one check per rule without a convenient real library (@objc protocol and
  enum values, protocol boxes, throwing/async requirements implemented in C#, checked collections, explicit error,
  factories, `Self` results, composition check, Result-returning and async closures, other-module classes, `Set<Int>`).
- `ObjcApp` (`tests/fixtures/ObjcPkg` + `tests/fixtures/BinPkg`, whose xcframeworks `build_binaries.py` builds from our
  own Objective-C during the run): UIView subclass shown in a window, protocol implemented in C#, category, NS_ENUM,
  NS_OPTIONS, blocks both ways, `NSError**`, nullability, C function, `extern` and `#define` constants, C struct,
  completion handler and its async twin, static protocol members through a metatype, static archive with a category
  in its own object (-ObjC), dynamic framework, privacy manifests and resource bundle carried, unimplemented class skipped.
  `tests/declared/ObjcDeclaredApp` declares `ObjcPkg` through NativeBinding.Build (P4).
- `FloatingPanelApp`: a panel shown from C# with a C# `FloatingPanelLayout` and `FloatingPanelControllerDelegate`.
- `Auth0App`: `webAuth(clientId:domain:)` and builder methods (`scope`, `audience`, …); `start` is never called.
- `KeychainApp`: missing key → null without error; set/get/remove round trip.
- `WhatsNewApp`: the WhatsNewKit screen built and presented from C#, then WhatsNewKit's SwiftUI `WhatsNewView` through
  its hosting-controller factory, checked from the view hierarchy (hosting view of `WhatsNewView` in the window, the
  C# texts among its accessibility elements).

Vendor apps (`tests/declared/vendor/`, `scripts/verify_vendor.py`, one at a time through `scripts/run_vendor_app.py`):
GoogleMapsApp, AppsFlyerApp, OneSignalApp, FirebaseApp, FirebaseSplitApp (the four Firebase products as separate
items, grouped), MultiSdkApp, GoogleSignInApp, FacebookApp, MapboxApp, IntercomApp. Made-up keys only; exit code 1
when an app does not build or a check fails.

Unit tests (`tests/NativeBinding.Tool.Tests`, xUnit): API reader, mapping rules, golden files of the generated Swift
and C# for the toy library, `reference/shapes/Shapes.swift` and the `Mini`, `Rules`, `ObjcKit` and `BinKit` fixtures
(`RulesTests`: one test per rule added after the entry-point review; `ObjcRulesTests`: one per rule for Objective-C and
binary modules; `PipelineTests`), and a determinism test over the same fixtures.
Fixtures are real `swift-api-digester` / symbol-graph dumps checked in under `Fixtures/`; to refresh them run the
tool on `tests/fixtures/*Pkg` and `scripts/update_fixtures.py`; to accept intended changes of generated code run
`UPDATE_GOLDEN=1 dotnet test tests/NativeBinding.Tool.Tests`.

## Building the package from source

Users take `NativeBinding.Build` 0.1.0 from nuget.org. To try the tree's own code in an app instead, pack it into a local
folder feed and put that feed in front of nuget.org:

```bash
NUGET_PACKAGES="$PWD/.work/nuget-packages" dotnet pack src/NativeBinding.Build   # writes .work/feed/NativeBinding.Build.0.1.0.nupkg
```

```xml
<!-- nuget.config next to the app -->
<add key="nativebinding-local" value="/path/to/this/repository/.work/feed" />
```

The package from the tree has the same id and version as the published one, so NuGet takes whichever copy it finds first
(packages folder, then fallback folders, then sources; see "The package under test" above): build such an app with its own
`NUGET_PACKAGES` folder, or a copy in `~/.nuget/packages` wins. The samples in `tests/declared/` always use the feed packed
from the tree (`tests/declared/nuget.config`); the scripts pack it before every phase.

## Layout

```
src/NativeBinding.Tool/     the generator (net11.0 console app `nbtool`)
  Api/                      digester + symbol graph reader
  Generation/               mapping rules, Swift and C# emitters
  Platform/                 Objective-C name -> .NET type lookup from Microsoft.iOS.dll [Register] attributes
  Build/                    xcodebuild / dotnet orchestration, compile fallback, report
tests/NativeBinding.Tool.Tests/  unit, golden and determinism tests
tests/apps/                 runtime test apps (ToyApp, RulesApp, ObjcApp, MantisApp, MixpanelApp, StripeApp,
                            FloatingPanelApp, Auth0App, KeychainApp, WhatsNewApp)
tests/declared/             apps that only declare packages (NativeBinding.Build): iOS, incl. vendor/ (the ten vendor SDK apps);
                            Android*, MauiAndroidDeclaredApp, BothPlatforms and CorpusRuntime/ declare Maven libraries (A step)
src/NativeBinding.Tool/Android/  Maven/Gradle metadata resolver, plan (Microsoft packages vs bundled), census (Kotlin metadata),
                            binding project + compile fallback, companion and coroutine facades, android-* commands,
                            microsoft-packages.json (pinned snapshot)
tests/fixtures/MavenRepo/   our own Maven repository (core, greeter, coroutines, procbait, baited), built with javac by build_repo.py
tests/fixtures/             packages used to produce test fixtures (MiniPkg, ShapesPkg, RulesPkg; ObjcPkg: Objective-C
                            source target; BinPkg: binary targets built from our own Objective-C by build_binaries.py;
                            SharedDeps: FeatureA and FeatureB sharing SharedCore, FeatureC with an embedded duplicate class)
scripts/                    verify.sh, verify.py, run_app.py, verify_vendor.py, run_vendor_app.py, update_fixtures.py,
                            check_entry_points.py, android_corpus.py, android_runtime_corpus.py,
                            check_android_entry_points.py, run_android_apps.py, update_android_packages.py,
                            update_android_baseline.py
reference/                  what the verification reads: the corpus definitions (measurement/tools/corpus*.json), the
                            Android entry-point lists (measurement/android/entry-points*.json) and the toy package
                            (toy/ToyLib). The measurement results and hand-written reference apps that the docs cite
                            from this folder are kept by the maintainer and are not in the published tree
verification/               latest summaries of scripts/verify.sh and scripts/verify_vendor.py, the entry-point lists
```
