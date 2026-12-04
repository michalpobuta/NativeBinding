# Release checklist: what must be true before the first public release

Draft (state of the code on 2026-11-30). Each item says where it comes from, its state today, and how to check it. A box is ticked only when the
check has been done on the code that will be released; "State" is what the repository's own reports say today, so a merged fix still needs its check on the release code.
Numbers that come from a verification run are those of the run of 2026-11-30 on .NET 11 / Xcode 27.2 (`scripts/verify.sh --coreclr --sdks --android-corpus --android-runtime`,
finished 23:25, and `scripts/verify_vendor.py`, finished 23:47; `verification/summary.json`, `verification/vendor-summary.json`). They describe that tree on that
Mac and must be refreshed from a run on the code that will be released.

Order: blockers first (A to C), then what makes the release credible (D to H), then housekeeping.

## A. Correctness findings fixed and merged

Source: `docs/research/review-ios-generator.md` (findings A1 to A12, B1 to B6, C, D, E) and `docs/research/review-android.md`. The fixes are merged since the
reports below (`hardening-ios-generator.md`, `build-layer-hardening.md`, `shared-dependencies.md`, `ios-final-state.md`, `android-supply-chain-round.md`, `android-facade-round.md`).

- [ ] **iOS generator hardening merged** (A1, A5 to A12, the traps of section C, E). State: merged. Covers released weak delegates (A1), checked collections (A5), box hierarchy (A6),
  take-once completions (A7), adapter identity (A8, partly), `@MainActor` struct write-back (A9), label-based names (A10), `[Async]` only for completion handlers (A11), protocol defaults (A12), C enums by raw value, optional scalars as `nint?`/`bool?`/`double?`, XML documentation and parameter names.
  *Check:* `dotnet test tests/NativeBinding.Tool.Tests` passes (405 passed, 0 failed); the run-time apps pass; the unit test `EveryTrapLeftInTheWrapperIsTheDocumentedOne` exists and passes.
- [ ] **Known limits of the hardening are in the user docs.** The one documented trap left (`nbReleased`), a managed exception thrown from a C# callback ending the process, `@MainActor` members callable from any thread, A8 for weakly stored parameters.
  *Check:* each appears in `getting-started-ios.md` section 9 or `faq.md`.
- [ ] **Shared dependencies merged** (A4). State: merged: grouping into one framework, typed references between group members, `NB1006`, local-package path dependencies.
  *Check:* `scripts/verify.sh --only shareddeps` all PASS (17 of 17 steps); Nuke plus NukeUI declared as two items launches with no "implemented in both" line; `NB1006` text in `troubleshooting.md` matches `Resolver.Groups.cs`.
- [ ] **Not proven, documented or to be proven:** device slice of a group; a group with binary vendor code at run time beyond `MultiSdkApp` and `GoogleSignInApp`; a real pair of members that disagree on a pin (unit tests only); a remote dependency of a local package.
  *Check:* a run, or a sentence in the docs that the case is unverified.
- [ ] **Native configuration (A2).** State: fixed. Debug only for the app's `Debug` configuration, Release for every other; the configuration is part of the key; `NativeBindingConfiguration` overrides; proven by the strings of the framework binary.
  *Check:* `scripts/verify.sh --only buildlayer` / `--only shareddeps` Release steps pass; `getting-started-ios.md` section 9 and `troubleshooting.md` match.
- [ ] **Pinned package graph and lock file (A3, iOS) and the Android lock.** State: fixed. One `NativeBinding.lock.json`, sections `ios` and `android`, `NativeBindingLockMode=update|locked` on both platforms (NB1007 / NB2011), `NativeBindingUseLockFile=false`.
  *Check:* P6 lock steps (iOS) and the Android supply-chain steps pass (P6: 25 of 25 steps; Android: 63 of 63 steps, 11 of them supply-chain steps); the docs describe how to accept a change on each platform (`troubleshooting.md`, "The lock file"); the old lower-case name is gone (`grep -rn "nativebinding.lock" src docs README.md` finds only the sentence that says it is not read).
- [ ] **Cache entry integrity (B1).** State: fixed (`files.txt`; an entry that lost a file is regenerated). *Check:* P6 step "damaged entry".
- [ ] **Deterministic, path-free binding assembly and framework (B2; Android H1).** State: fixed for assemblies and Release frameworks; the `.resources.zip` archive differs in entry time stamps (contents identical); Debug frameworks can still name the build directory in compiler-synthesized messages (recorded by P6, gated only for Release). Since 2026-11-30 nothing of the git repository the cache directory is in reaches a binding assembly or a package of `nbtool pack` (the SDK used to append that repository's commit to the informational version and to the nuspec; `docs/design-notes.md`, "Nothing of the repository the cache is in").
  *Check:* P6 determinism step (the two generations are made at two commits of a git repository of the run's own) and the three steps after it and after `nbtool pack` that name "commit"; Android `determinism` step: identical SHA-256 of the `lib/` files in two cache directories, the first inside a git repository of the run's own, and the two "commit" steps after it; `strings` of each `*.Binding.dll` has no user name or home-folder path.
- [ ] **No developer-machine fallback in the build path (B4).** State: fixed (`NB1008` with the path). The developer commands `nbtool generate`/`emit` still default to `PlatformTypes.DefaultAssemblyPath()` (a path under `/usr/local/share/dotnet/packs`) and `Pipeline.Dotnet` to `/usr/local/share/dotnet/dotnet`.
  *Check:* `grep -rn "usr/local/share/dotnet" src/` finds only those two; decide whether they stay (the MSBuild path never reaches them).
- [ ] **Design-time and real builds do not share state (B5), smaller items of B6.** State: fixed except cache eviction and a negative cache (not done: the cache grows). `NB1009` is the Mac Catalyst / macOS / tvOS warning.
  *Check:* each B6 item is fixed (test or verify step) or listed in the user docs.
- [ ] **`emittedPartially` means the same on both platforms.** State: defined in `docs/report-format.md`: iOS counts members bound *only as shortened variants* (`fullSignature: false`); Android's is always 0 and `emittedWithoutShortenedForms` counts members bound with the full parameter list only.
  *Check:* the column headers in `supported-libraries.md` match; `docs/reference-ios.md` says the same.
- [ ] **Verification gates (D).** State: `scripts/verify.py` now exits non-zero for unit tests, P0, P4, P5, P6, A, a library or SDK that does not generate or compile, a failing runtime app, a path leak in a wrapper framework, published files containing the home-folder root or user name, an entry-point regression against `verification/entry-points-baseline.json`, and the Android gate (`verification/android-baseline.json`). Since 2026-11-30 every phase that builds declared apps (P4, P5, P6, A) also fails when a build did not use the `NativeBinding.Build` packed from the tree (a copy of the same version in `~/.nuget/packages` used to win over the feed; `docs/development.md`, "The package under test"), and the Android gate and `scripts/verify_vendor.py` check the same per build.
  *Check:* re-read `main()` in `scripts/verify.py` on the release code; known gaps (for example `is_full` when `fullSignature` is absent, the determinism test) are fixed or written into `CONTRIBUTING.md`.
- [ ] **Android: supply chain and facades (the review's high findings).** State: fixed in the supply-chain and facade rounds: lock keyed by file and repository (NB2011), bytes checked at every use, grouped declarations locked, path traversal refused, only 404 means "missing", Google/Central must publish checksums (NB2017 elsewhere), consumer R8 rules that touch files stripped, `bundledContents` reported, deterministic binding, dispatcher and cancellation rules of `suspend` wrappers, back-pressure for `Flow`, `@JvmSynthetic` through a reflection facade, typed `Task<T>` results.
  *Check:* `scripts/verify.sh --only android` all PASS (63 of 63 steps) and the emulator checks (plain app 40 of 40, MAUI app 35 of 35). **Source-breaking change for earlier drafts and early users:** results are `Task<Offerings>`, not `Task<Java.Lang.Object>`; say so in the release notes.
- [ ] **User additions (`SwiftAdditions`, `JavaAdditions`).** State: merged 2026-11-30: native files written next to the app are compiled with the declared library and bound by the same rules (NB1010, NB1011, NB2021 to NB2024). Not done: Kotlin additions, additions for a library Microsoft binds or for grouped declarations, members of an extension of a library type on iOS, `MetadataTransforms`.
  *Check:* the `SwiftAdditions` steps of `scripts/verify.sh --only declared` and the `JavaAdditions` steps of `--only android` pass (nine and fourteen steps); README "When something is not bound", `getting-started-ios.md`, `getting-started-android.md` and `troubleshooting.md` describe the item metadata, the codes and what is not bound.
- [ ] **Android: not done (low findings of the review).** Total time limit (C3), concurrent nested restore (H5), incremental `Inputs/Outputs` (H6), staleness of the Microsoft package snapshot (M3), classifier/type (R5), licence notices of bundled archives, `MAX_PATH` (only shortened). Kotlin default arguments: the trailing shortened forms are generated since 2026-11-29; not done there: forms for companion, interface and suspend members, constructors of open classes, a defaulted parameter before a required one.
  *Check:* each is a "Known limits" sentence in `getting-started-android.md` or an issue.

## B. Paths, names and personal data

- [ ] **Scrub the scripts.** State (2026-11-28, .NET 11 move): dotnet, Xcode, the simulator and the Android JDK come from the environment with documented defaults (`scripts/toolchain.py`); `nbtool generate` takes the TargetFramework, the iOS reference pack and the `dotnet` host from the running SDK (`src/NativeBinding.Tool/Platform/DotnetSdk.cs`, NB1008 when not exactly one pack matches). The defaults name this Mac's Xcode path and simulator UDID. Still hard-coded: the emulator name and port in `scripts/run_android_apps.py`. This is the item "verify.py settings" that `CONTRIBUTING.md` and `.github/workflows/verify-macos.yml` refer to.
  *Check:* `grep -rn "usr/local/share/dotnet\|e2e_Pixel_Phone\|05093055" scripts/ src/` finds nothing, or the values come from environment variables or arguments with documented defaults.
- [ ] **Scrub `verification/` and the docs.** State: `scripts/verify.py` writes repository-relative paths (`scrub`) and fails the run when a published folder (`verification`, `scripts`, `src`, `tests`, `docs`) contains the home-folder root or the user name (`publishable_leaks`); the package is scanned for the user name and the home-folder root. Since 2026-12-04 both checks allow the user name only inside the repository's public address, read from `<RepositoryUrl>` of the package project (`toolchain.publishable_leak`), and the step `leak_gate_control` proves on every run that the gate still fails on the user name elsewhere and on the home-folder root (`leakGateControl` in `summary.json`).
  *Check:* the run exits 0 with `publishableLeaks` empty; `grep -rIn "/[U]sers/" verification/ docs/ README.md scripts/ src/ tests/` finds nothing (the bracket keeps this file from matching itself).
- [ ] **Decide about `CLAUDE.md`.** It holds local paths, the repository owner's namespace, instructions in Polish, Mac-specific rules and the approvals of the owner. Do not publish it as it is.
  *Check:* removed from the public tree, or rewritten for contributors (`CONTRIBUTING.md` carries the parts that apply).
- [ ] **`LICENSE` names a person as copyright holder.** That may be intended; confirm. *Check:* read the first lines of `LICENSE`.
- [ ] **Git history.** Commit authors and e-mail addresses in the history become public with the repository. Decide whether to publish the history or start a fresh one. *Check:* `git log --format='%an %ae' | sort -u`.
- [ ] **Package metadata.** State (2026-12-04, owner's decision to publish on nuget.org): `src/NativeBinding.Build/NativeBinding.Build.csproj` has `RepositoryUrl` and `PackageProjectUrl` https://github.com/michalpobuta/NativeBinding, `RepositoryType` git, `PackageReadmeFile` (`docs/release-draft/nuget-readme.md` packed as `README.md`) and `PackageIcon` (`assets/icon.png`, 128x128). No commit or local path: `EnableSourceLink`, `EnableSourceControlManagerQueries` and `PublishRepositoryUrl` stay false, so the nuspec's `<repository>` names the address without a commit; author "NativeBinding". *Check:* `dotnet pack src/NativeBinding.Build`, then read the nuspec and the file list of the `.nupkg`.
  *Check:* `PackageReadmeFile` is not set in `NativeBinding.Build.csproj`: add `nuget-readme.md`; `unzip -l` of the nupkg and grep for the user name (the P4 step "pack NativeBinding.Build" already does the second).
- [ ] **Replace the "this repository's Mac" sections.** `docs/development.md` "Requirements (this repository's Mac)" (moved out of `README.md` on 2026-11-30) and `tests/declared/Directory.Build.props` are local setup. State: `README.md` now names the requirements once, in "Try it", as the versions the run used.
  *Check:* the requirements in `README.md` match `getting-started-ios.md` and `getting-started-android.md`.

## C. Licence of what is redistributed

- [ ] **The package contents.** State: `nbtool.dll`, `nbtool.deps.json`, `nbtool.runtimeconfig.json`, `Sdk/*`, `build/*` and `THIRD-PARTY-NOTICES.txt`. `Xamarin.Android.Tools.Bytecode.dll` and `protobuf-net.dll` are **not** redistributed any more: `nbtool` loads them from the developer's installed .NET for Android pack (`AndroidPackLoader`).
  *Check:* `unzip -l` of the nupkg lists neither DLL; the notices file matches the nuspec licence.
- [ ] **`Android/microsoft-packages.json`** is a snapshot derived from dotnet/android-libraries `config.json` (commit recorded in the notices file) and NuGet metadata, embedded in `nbtool`. State: attribution is in `THIRD-PARTY-NOTICES.txt` with the MIT text. *Check:* the commit and licence text in the notices file are the ones in `scripts/update_android_packages.py`'s last run.
- [ ] **Checked-in third-party derived data.** `reference/measurement/binary-objc/results/*/api` holds API dumps of Google Maps, AppsFlyer, OneSignal and Firebase; `reference/measurement/android/results` and `reference/measurement/extra` hold closure and census data from Maven artifacts and vendor SDKs; `tests/NativeBinding.Tool.Tests/Fixtures` holds dumps of our own fixtures. No binaries are checked in.
  *Check:* decide per folder whether it is published or reduced to the summaries; vendor SDK API dumps are the questionable ones.
- [ ] **Generated bindings and the libraries' licences.** State: `faq.md` says each declared library keeps its own licence and the tool adds none. *Check:* the sentence is still there.

## D. Version and compatibility policy

- [ ] **Version numbers.** `0.1.0` appears in `NativeBinding.Build.csproj`, `build/NativeBinding.Build.props` (`NativeBindingVersion`), the comments in `Sdk/Sdk.props` and `build/NativeBinding.Build.props`, `README.md` and the sample projects. A release changes all of them or derives them from one value.
  *Check:* `grep -rn "0\.1\.0" src README.md tests/declared`.
- [ ] **Policy written down:** semantic versioning of item names, metadata and properties (`NativeBindingSwiftPackage`, `NativeBindingMavenDependency`, `NativeBindingCacheDir`, `NativeBindingLockMode`, ...) and of the lock file format; what a tool release does to existing cache entries (the nbtool hash is part of every key, so each release regenerates); how a release announces changed C# names (the hardening changed hundreds of member names; Android results became typed `Task<T>`); the supported matrix (Xcode, .NET SDK, minimum iOS, Android packs, JDK); how soon a new Xcode or .NET SDK is supported.
  *Check:* a `docs/compatibility.md` exists, is linked from the README, and every row has a verified or "not verified" label.
- [ ] **Xcode 27.2 and .NET 11.** State (2026-11-29): the repository moved to .NET 11 GA (SDK 11.0.100, `ios` 27.2.11039, `android` 37.2.31, `maui` 11.0.0) and Xcode 27.2 (Swift 6.4.2); the full verification and the vendor apps passed on that toolchain on 2026-11-29 from a clean `.work/` (`verification/summary.md`, `toolchain`), with the same member counts and entry points as the last .NET 10 run; .NET 10 / Xcode 26.4 is dropped (owner's decision of 2026-11-29). CoreCLR is the runtime of every app; P3 checks NativeAOT on the toy library; Mono cannot build iOS apps on .NET 11 (NETSDK1242).
  *Check:* `verification/summary.json` `toolchain` names Xcode 27.2 and SDK 11.0.100 and the run passed; the docs name the same toolchain.
- [ ] **Item names.** `NativeBindingSwiftPackage` echoes the provisional `AppleSwiftPackageReference` of dotnet/macios#26463; `NativeBindingMavenDependency` differs from `AndroidMavenDependency` of dotnet/android#12495. Do not describe them as compatible (`adoption.md`, section 6). Check the proposals again at release.
- [ ] **The Android overlap with the first-party generator.** Kotlin default arguments, value classes and suspend-to-Task are landing in `net12.0-android` (`adoption.md`, finding 5; this tool's own default-argument overloads switch themselves off when the binder's `api.xml` carries `kotlin-default-jni-signature`, a path that exists but has not been exercised against such a binder); for libraries Microsoft publishes a binding package for, this tool adds little beyond the lock file, resolver and report.
  *Check:* re-measure against the newest .NET 12 preview before claiming the Kotlin facades as a differentiator.

## E. What must be proven publicly

`adoption.md` section 5.4 names the libraries that convince people. State from the repository's own runs (`verification/vendor-summary.md`, `verification/summary.json`); all runs used made-up keys and accounts, so none proves a vendor back end.

| Library (platform) | State in the repository | What a public claim needs | How to check |
|---|---|---|---|
| Firebase, Google Maps, AppsFlyer, OneSignal, Google Sign-In, Facebook, Mapbox, Intercom (iOS) | generated and launched on the simulator with made-up keys; getting-started calls, delegates and resources checked (10 of 10 apps, 165 of 165 checks) | a run with a real key or project: init, push token, one analytics event, a map with a marker, a sign-in. That needs keys: **an owner decision** (the repository's rule is made-up keys only) | a recorded run |
| Lottie, RevenueCat, Alamofire, Nuke, Kingfisher, Adyen, Amplitude, StreamChat (iOS) | generated, entry points bound, compile and link only | a runtime app that exercises the first calls | a `...App` in `tests/apps`, listed in `verify.py` APPS |
| Stripe PaymentSheet (iOS) | configuration structs written and read back; the sheet is never presented | the sheet presented in test mode | run recorded |
| ML Kit (iOS) | not measured: no official Swift package (CocoaPods only) | a decision to support a CocoaPods route, or a statement that it is out of scope | docs |
| Mixpanel, OkHttp, Firebase, Coil, Facebook, RevenueCat + Amplitude (Android) | built and launched on the read-only emulator with made-up keys (`scripts/android_runtime_corpus.py`; 7 of 7 apps, 86 of 86 checks) | runs with real keys | run results in the summary |
| Auth0 (Android) | the app builds (APK) with made-up values in `AndroidManifestPlaceholders` (`example.invalid`, `demo`); without them NB2018 names both placeholders; compile and link only | a runtime app (made-up values; no sign-in) | a built and run app |
| Intercom (Android) | the app does not build because of Microsoft's `Xamarin.AndroidX.Paging.Runtime` 3.5.3 | a fixed Microsoft package or a documented workaround | a built and run app |
| Other Android corpus libraries | compile and APK only (16 of 16 corpus libraries built since 2026-11-29, Auth0 with made-up manifest placeholders; 4 of 5 of the extension) | a runtime app | as above |

*Check for every row:* the row of `supported-libraries.md` for that library says "PASS (n checks, app X)" in its runtime column, and the sample it refers to is in the public tree (see G).

## F. Trust and supply chain

- [ ] **Android: Maven artifact integrity.** State: checksums are verified at download (Google and Central must publish one, `NB2017` elsewhere and for MD5-only files), recorded in the lock, and compared again at every use.
  *Check:* the Android supply-chain steps pass; `TRUST.md` and `SECURITY.md` state trust on first use.
- [ ] **Android: `javac` and annotation processors.** State: facades are compiled with `-proc:none`; processor registrations are removed from bundled copies; measured with a bait archive. Jars from Microsoft's packages are not changed.
  *Check:* the bait steps of the Android verify (`procbait`, `baited`) pass.
- [ ] **Android: R8 consumer rules.** State: file-reading and file-writing options are removed from bundled copies and listed, and so are `-dontobfuscate` and `-dontoptimize` (with them the .NET 11 SDK skips the whole file, XA4322, keep rules included; measured on a fixture); rules inside jars are listed, not changed (whether the SDK feeds them to R8 is not measured).
  *Check:* the `r8` steps of the Android verify pass; decide whether to measure the jar case.
- [ ] **Package signing and provenance.** State (2026-12-04): no author signature and no provenance attestation. `.github/workflows/publish-nuget.yml` builds the package on a hosted runner from a version tag, checks it and publishes it with nuget.org trusted publishing (GitHub OIDC, no stored API key); not run yet. *Check:* the first tag's run is green and the package on nuget.org has the SHA-256 the run's `SHA256SUMS.txt` records; `TRUST.md` says plainly that the package is unsigned.
- [ ] **Reproducible package.** `Deterministic` is on and PDB/source link are off; whether two builds of the same tag give identical `nbtool.dll` bytes was not checked. *Check:* build twice on clean checkouts, compare hashes.
- [ ] **No accidental `-skip*Validation`.** `grep -rn "skipPackagePluginValidation\|skipMacroValidation" src/ scripts/` finds only comments and the docs that say it is never passed.
- [ ] **Logs hold local paths.** `nbtool.log` and `logs/` include absolute paths. Documented in `TRUST.md`; consider scrubbing paths in what the tool copies next to the project.
- [ ] **Corporate NuGet configuration (Android).** The nested restore uses a generated config; package source mapping is not carried over and a corporate-mirror setup was not built. *Check:* build an app with a `nuget.config` that has `<clear/>` and a local feed.

## G. Docs, samples, maintenance signals

(`adoption.md`, section 4: install friction, documentation, samples, visible maintenance, trust.)

- [ ] **`README.md` rewritten for users.** State: rewritten on 2026-11-30 (what it is, quick start for both platforms, requirements, tested libraries, limits, links to getting-started, reference, troubleshooting, FAQ, supported libraries, trust); the reference text it held is unchanged in `docs/reference-ios.md`, `docs/reference-android.md` and `docs/development.md`. Since 2026-12-04 its "Try it" step references the package from nuget.org (no local feed; building from the tree is in `docs/development.md`, "Building the package from source"), and the placeholders `<package-id>`, `<repository-url>` and `<version>` of `docs/` are filled. Left: its links point into `docs/release-draft/`.
  *Check:* every number in it matches `verification/summary.json` of the release run; every link resolves; no local-feed step is left.
- [ ] **Stale statements fixed** (`stale-statements.md`) and no open marker left in this folder.
  *Check:* `grep -rn "<!-- [p]ending" docs/ README.md` prints nothing (every number placeholder is filled from the finished run: `grep -rn "<!-- [n]umber" docs/release-draft` prints nothing; the brackets keep this file from matching itself).
- [ ] **`supported-libraries.md` regenerated** from a full verification run on the release code and committed: `python3 -I -B docs/release-draft/tools/make_catalog.py` (reads `verification/summary.json`, `vendor-summary.json`, `entry-points-result.json` and `reference/measurement/tools/corpus*.json`, whose `corpus-extra.json` has the sections `ios.libraries` and `android.libraries`; add `--out <file>` to write elsewhere). Move the script out of the draft folder.
- [ ] **A clean sample per library** that users can copy. `tests/declared` apps are test apps full of check output.
  *Check:* a `samples/` folder, each sample builds with the published package from nuget.org on a clean machine in the time the getting-started page states.
- [ ] **The getting-started pages are executed from an empty app** on a clean machine with the published package, with a stopwatch, and the numbers in the pages replaced with the ones measured there.
- [ ] **CI on a hosted macOS runner** (`.github/workflows/verify-macos.yml`, moved out of this folder on 2026-11-30; it runs on pull requests, on pushes to `main` and by hand, on the hosted image `xcode-27`; not run yet) runs green, including the Xcode selection, the Android pack and the hard-coded paths in `verify.py` (open items in that file). Which `scripts/verify.sh` flags run where is listed in the header of that file.
- [ ] **Android baseline.** `verification/android-baseline.json` (`knownBuildFailures`: Intercom; entry points per library, filled by `python3 -I scripts/update_android_baseline.py` after a run, never removed or loosened) is current for the release run.
- [ ] **Issue templates, labels, code of conduct, support policy, the security contact** in `SECURITY.md`, a changelog and release notes for the first version.
- [ ] **The package id is free on nuget.org.** State: checked on 2026-12-04, the flat-container index of `NativeBinding.Build` answered HTTP 404 (no package of that id). Not ticked: the id is taken only by the first push, so check again right before it.
- [ ] **A maintenance promise the owner can keep:** the response to a new Xcode (the research says breakage comes every September) and to a new library version.

## H. Product decisions that only the owner can make

- Whether vendor SDKs and corpus libraries may be launched with real test keys for public proof (E). Today: made-up keys only, approved on 2026-11-27.
- Whether to publish the git history, the `reference/` measurement data and `CLAUDE.md`.
- Whether the generated bindings may be offered as NuGet packages for Windows and CI consumers (the research ranks this a must-have; `nbtool pack` is a prototype, not designed further).
- Whether ranges are accepted for Swift package versions (the research expects requests for them); the lock file now pins the graph.
- Whether a CocoaPods route for libraries without a Swift package (ML Kit) is in scope.
