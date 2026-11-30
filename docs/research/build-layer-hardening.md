# Build and cache layer: hardening after the review

Round of 2026-11-27, done in the isolated copy that also holds the shared-dependency prototype
(`docs/research/shared-dependencies.md`). It answers sections A2, A3, B1–B6 and D of
`docs/research/review-ios-generator.md` for the build and cache layer (`src/NativeBinding.Tool/Build/`,
`src/NativeBinding.Tool/Integration/`, `src/NativeBinding.Build/`, `scripts/`), the stale-AOT crash found in the previous
round, the open points of the group prototype, and packing a binding as a NuGet package. The generator
(`src/NativeBinding.Tool/Generation/`) was not touched. The code is in `build-layer.patch`, next to the copy, against the
pristine twin (file list at the end). Numbers come from runs in that copy.

## Summary

| Item | Outcome | Proof |
|---|---|---|
| A2 Debug configuration everywhere | Native configuration follows the app (Debug only for `Debug`, Release otherwise), in the key | `strings` of the app's framework: `NB_SWIFT_DEBUG_BUILD` / `NB_SWIFT_RELEASE_BUILD` only; Release app on the simulator; `-Onone`/`-O` in the entries' logs |
| A3 floating transitive versions | Pins per entry and in the key; `NativeBinding.lock.json` per project; `-onlyUsePackageVersionsFromResolvedFile`; resolve-only when a record is missing; locked mode for CI (NB1007) | P6 lock steps (written, hit, bad revision locked/update, stale, missing); unit tests |
| B1 partial entry is a hit | `files.txt` (hash, size) verified on every hit, single and group entries | unit tests; P6 deletes the `.resources.zip`, the next build regenerates |
| B2 paths and pid in assemblies | Deterministic, PDB-less, path-mapped binding build; framework binary without debug map or ad-hoc signature, source paths prefix-mapped; zip normalized | P6 `strings` on every assembly and payload; two generations of KeychainAccess byte-identical (assembly, framework, zip); `pathLeaks` gate on every corpus framework |
| B4 silent fallback for Microsoft.iOS.dll | Taken from the resolved targeting-pack reference; NB1008 otherwise | unit test; every build's `args.txt` |
| B5 shared state directory | Confirmed by reading; design-time builds get their own directory, files renamed into place | P6 design-time next to a real build |
| B6 smaller items | Stale results, shell and manifest escaping, NB2001 done; negative cache, incremental target, eviction not done | P6 (missing dotnet, odd path); NB2001 not verifiable here |
| D verification | Exit code covers corpus generation, runtime apps, P3, SDKs, path leaks, entry-point baseline; `is_full` fails closed | the full run below |
| Stale AOT crash | Not ours: the iOS SDK's incremental AOT; a plain `<Reference>` crashes the same way | P6 runs both and compares |
| Groups: device, concurrency, three members | All three done | P5 steps |
| Full `verify.sh --coreclr` with MAUI | PASS, exit code 0, after three earlier full runs found defects that were fixed (see "The full run") | `verification/summary.md` of the copy |
| Packing (prototype) | `nbtool pack`: entry to `.nupkg` with licences; consumed by a plain `PackageReference` | P6 pack and consumer steps |


## A2. Native configuration

**Decision: the native build follows the app's configuration, two values only.** The app's `Debug` configuration builds the
Swift packages and the wrapper with `xcodebuild -configuration Debug` (`-Onone`, `DEBUG` defined), every other
configuration (Release, App Store, any custom name) with `-configuration Release` (`-O`, `DEBUG` not defined).
`NativeBindingConfiguration=Debug|Release` overrides the mapping; any other value is NB1008. The configuration is part of
the cache key (`configuration=`), so the two builds are two entries and switching configurations never rebuilds anything
that was built once. The binding assembly itself is always built in Release (it holds no logic; see B2).

Why not one optimized build for every configuration:

- **What a developer loses with Release native code in a Debug app**: `#if DEBUG` code paths of the library (verbose
  logging, sandbox endpoints, debug-only checks), `assert` (removed at `-O`), and readable stepping when lldb is attached
  to the Swift side. This is what Xcode gives a Swift package dependency in a Debug build, and what a developer comparing
  with a native app expects.
- **First-build time**: measured with `nbtool generate` on this Mac, Debug vs Release wall time: Alamofire 28.1 / 27.8 s,
  Kingfisher 26.9 / 45.3 s, Stripe 65.1 / 128.8 s (the library build alone 42.5 / 105.6 s). An optimized first build
  costs up to twice as long, and the everyday Debug builds of a developer keep the faster one; Release is paid once,
  usually on CI. Framework sizes Debug / Release: 5.5 / 3.9 MB, 5.7 / 4.1 MB, 33.3 / 20.8 MB.
- **Cost of two entries**: only a developer who builds both configurations pays twice, once each; CI that builds Release
  only pays once. The disk cost is one more entry per configuration actually built.
- **The safety property holds either way**: Release, App Store and custom configurations can never pick up a Debug build,
  because only the configuration literally named `Debug` maps to it.

Proof (binaries, not settings): the SharedCore fixture compiles `BuildMode.name()` to `"NB_SWIFT_DEBUG_BUILD"` under
`#if DEBUG` and to `"NB_SWIFT_RELEASE_BUILD"` otherwise; only the compiled branch's string is in the binary.
`strings -a` of `NBFeatureA_FeatureB.framework/NBFeatureA_FeatureB` in the app bundle gives `NB_SWIFT_DEBUG_BUILD` only for
`dotnet build` and `NB_SWIFT_RELEASE_BUILD` only for `dotnet build -c Release` (P5 steps), and the Release app, run on the
simulator, reports `NB_SWIFT_RELEASE_BUILD` from Swift (14 of 14 checks). The cache entries' pass-1 logs show 9 `-Onone`
and 9 `-DDEBUG` compiler invocations for the Debug entry and 0 / 0 (9 `-O`) for the Release entry of FeatureA.

Found by the first full run: the Swift optimizer crashes on StreamChat's generated wrapper at `-O`
(`Found ownership error?!`, "Please submit a bug report"), which no compile fallback can map to a member. When
swift-frontend crashes on `Wrapper.swift` in a Release build, the wrapper target alone is rebuilt with
`swiftSettings: [.unsafeFlags(["-Onone"])]` (recorded as `wrapperOptimization` in `report.json`); the library stays
optimized. StreamChat then generates (4,413 of 5,112 members, as before) and its entry points pass. A group carries the
flag over for that member.

Intended differences for a single declaration: generated sources unchanged (Mantis and KeychainAccess byte-identical, see
"Unchanged"); the framework binary differs (Release by default for `nbtool generate`, which the corpus run uses); the
binding project gains the determinism properties of B2 and is built in Release.

## A3. Pinning the package graph

The root package is declared with an exact version; its dependencies resolve to whatever their ranges allow on the day
(Amplitude's `amplitudecore-swift`, Mixpanel's `mixpanel-swift-common` range 2.0.0..<3.0.0 resolved to 2.1.0, Firebase's
13 packages). Design:

- **Every entry records its pins** (`pins.json`: identity, location, revision, version of every remote package of the
  graph, the root included, so a moved tag is a different pin) and **the pins are part of its key** (`pins=<sha256>`).
- **The project's lock file** `NativeBinding.lock.json` (next to the project; `NativeBindingLockFile` moves it) holds, per
  declaration Id, what was declared (`git <url> <version> products=...` or `path <dir> products=...`) and its pins.
  It is deterministic (sorted, no time), written only when its content changes, atomically, never by design-time
  builds. A team commits it.
- **Lock present and matching**: the key is known before anything runs (a hit starts no process). A generation writes
  the pins as the wrapper's `Package.resolved` and runs every xcodebuild with `-onlyUsePackageVersionsFromResolvedFile`:
  SwiftPM may use no other version (measured: a pin to a revision that does not exist fails with "Couldn't check out
  revision", a missing pin with "an out-of-date resolved file was detected"); a generation that resolved anything else
  is refused (NB1007).
- **Lock absent, or no record for a declaration** (new project, new item): the graph is *resolved, not built*
  (`xcodebuild -resolvePackageDependencies` on the same wrapper manifest); its pins make the key, so an entry built for the
  same graph by another project is a hit; the lock is written. This costs one resolution per new declaration and project
  (a few seconds for a local package without remote dependencies; for a remote one, the time of fetching its graph).
- **Stale record** (made for another version or products of the declaration): treated as absent and replaced. **Record
  whose pins xcodebuild refuses** (revision gone, manifest changed): re-resolved and replaced, with a message.
- **`NativeBindingLockMode=locked`** (CI): never writes the lock; a missing lock, a missing or stale record, or pins that
  xcodebuild refuses are NB1007. That is the "same graph on another machine next month" guarantee.
- **Groups** (shared dependencies): a group is one graph. When its members' pins agree, the group's pins are their
  union (known before the build, hit without a process). When they disagree on a package (each resolved alone to another
  version), the lock's record for the group is used (`groups` in the lock), and without one the group's graph is resolved
  once and recorded; in locked mode a missing group record is NB1007.
- **Local packages**: their own content stays in the key (content hash, unchanged); the record names only the
  directory and products, so an edit does not invalidate the lock; their remote dependencies are pinned like any other.

Proof: P6 (`scripts/verify.sh --only buildlayer`, own cache): the first build of an app declaring KeychainAccess writes the
lock with the 40-hex revision; the second is a hit with no process; a lock pinning a nonexistent revision in locked mode
is NB1007 and leaves the lock untouched; the same lock in update mode re-resolves and rewrites the lock to the original
content; a record made for 4.2.1 in locked mode is NB1007 ("made for"); locked mode without a lock is NB1007. Unit tests:
pins read and written (format 2, no `originHash`), a new revision or a moved tag changes the hash, order does not, union
and conflict, lock round trip and staleness, write only on change, NB1007 without a lock.
Not exercised: a real corpus pair whose members disagree on a pin (none exists in the approved list); a remote
dependency of a local package.

## B1. Damaged cache entries

Every entry (single and group) gets `files.txt`: SHA-256, size and path of every file under `lib/`. A hit requires all of
them intact and the binding assemblies listed; otherwise the entry is reported as "not usable (missing …)" and generated
again. Hashing is cheap next to a build (SHA-256 of the largest entry, about 60 MB, takes tens of milliseconds).
Proof: unit tests (deleted, truncated, altered file, no manifest, assembly not listed); P6: the `.resources.zip` of the
KeychainAccess entry deleted, the next build says `is not usable (missing lib/KeychainAccess.Binding.resources.zip)`,
regenerates, the app has `NBKeychainAccess.framework` and passes on the simulator.

## B2. Deterministic, path-free binding assemblies

The generated binding project now sets `Deterministic`, `DebugType=none`, `DebugSymbols=false`,
`ContinuousIntegrationBuild` and `PathMap=$(MSBuildProjectDirectory)=/_/<Id>.Binding`, and is built in Release.
Proof: `strings -a` of every `*.Binding.dll` in both caches of the P6 run: no user name, no home-folder path, no `/private/` or `/tmp/` path
or `.pdb`; the KeychainAccess assembly regenerated in another temporary directory by another process is byte-identical to
the first one (P6). Debug-native and Release-native entries of FeatureA carry byte-identical assemblies.
The framework binary was not path-free either, contrary to the review's note that the slice was clean: it held the
work directory (with the user name) in three ways, all removed now. (1) The debug map (N_OSO/N_SO stabs naming object
files in the deleted DerivedData) - removed with `strip -S`, which loses nothing a debugger could still use. (2) In Debug
builds an LC_RPATH to the DerivedData products folder - deleted with `install_name_tool -delete_rpath`. (3) `#file`
literals of the libraries (Mixpanel 16, Stripe 77 occurrences, Mantis too) - `-file-prefix-map` does not reach them
(measured with swiftc 6.3: `#file` and `#filePath` stay absolute), so the build passes
`-enable-upcoming-feature ConciseMagicFile` (`#file` becomes `Module/File.swift`, Swift 6's default) and prefix maps for
debug info. The ad-hoc signature differed between two builds of identical code and is removed (the iOS SDK signs every
embedded framework when it builds the app). Two generations of KeychainAccess in different directories now give a
byte-identical framework binary, assembly and set of files in `.resources.zip`; the zip archive itself still differs in
its entries' times (an attempt to fix them to one date was reverted: the iOS SDK then kept an old framework in an
incremental app build and the app failed to link, caught by P4). Remaining limit: a library that uses `#filePath`
explicitly would still carry the path; `verify.py` now fails when a corpus wrapper framework contains the user name or
the checkout path. Debug-configuration frameworks (only ever built for an app's Debug configuration) still name the
build directory in messages the compiler synthesizes at `-Onone` (Mantis: the unimplemented-initializer traps of its
`NSObject` subclasses); P6 records those and gates only Release entries. Generations now run in a work directory
without a process id (`tmp/<declaration lock name>`, exclusive under the lock), so two Debug generations of one key also
give the same bytes.

## B4. iOS reference assembly

The targets take `Microsoft.iOS.dll` and its version from the `Reference` item that the SDK's
`ResolveTargetingPackAssets` resolved (`FrameworkReferenceName=Microsoft.iOS`, `FrameworkReferenceVersion`) instead of
private SDK properties (`_XamarinPackSuffix`, `_PackageVersion`, `_XamarinDotNetVersion`). `nbtool resolve` refuses a
missing or nonexistent path (NB1008 with the path) before reading the toolchain; nothing falls back to a path on this Mac.
Proof: unit test (NB1008 names the path, no cache directory created); every P4/P5/P6 build passes the resolved path
(`args.txt`). Left as it was: the developer commands `nbtool generate` / `emit` still default to
`PlatformTypes.DefaultAssemblyPath()` when `--ios-ref` is not given; that code is in `src/NativeBinding.Tool/Platform/`,
outside this round's files, and the MSBuild path never reaches it.

## B5. Design-time and real builds

Confirmed by reading and by the nbtool-level sequence: both modes used `obj/.../nativebinding/` and every run replaced
`references.txt`, `messages.txt` and `errors.txt` there (the targets set one `_NBStateDir` for both, and `Resolver.Run` wrote the three files on every run). The window in which a design-time run could replace a
real run's files between its write and MSBuild's read was not reproduced (milliseconds wide). Fix: design-time builds use
`nativebinding/design-time/`, and every result file is written to a temporary name and renamed. Proof: P6 runs a real
build, then a design-time build against an empty cache: the real build's three files are unchanged (content and mtime),
the design-time `references.txt` is empty.

## B6. Smaller items

- **Stale results**: the targets delete the three result files before running nbtool, and a run that leaves no
  `references.txt` is NB1000 naming `NativeBindingDotnet`. Proof: P6 with `NativeBindingDotnet=nonexistent-dotnet`.
- **Shell and manifest escaping**: the arguments go to nbtool in `args.txt`, one `name=value` per line (MSBuild-escaped
  so a `;` in a path does not split it); the Exec command line contains only the dotnet, nbtool and args-file paths,
  with `\ " $ \`` escaped. Item values in the generated `Package.swift` are escaped for Swift string literals; control
  characters in an item are NB1002. Proof: P6 builds an app in `odd $HOME \`id\` dir` declaring a local package in
  `Mini Pkg`; `args.txt` holds the literal path. Unit tests for the escaping, the refusal and an empty `rid=`.
- **Other Apple platforms**: a `NativeBindingOtherPlatforms` target warns NB2001 for a non-iOS Apple TFM of a project
  with declarations. Not verified: this Mac has only the `ios` workload, so no Mac Catalyst project can be evaluated.
- **Judged real, not done**: a negative cache for deterministic failures (a package that needs a plugin trust decision
  is re-attempted on every build), incremental `Inputs`/`Outputs` on the target (nbtool runs on every build, about 0.3 s
  on hits), and cache eviction (entries accumulate per toolchain, configuration and pins; the second configuration of A2
  adds to it).

## D. Verification that proves what it claims

`scripts/verify.py` now exits non-zero when, in addition to the unit tests, P0, P4 (and the new P5 and P6): a library
generated in the run fails to build, wrap or bind; a runtime app (P2) fails; P3 (CoreCLR) fails when requested; an SDK of
`--sdks` fails or is not run; an entry point that passed in `verification/entry-points-baseline.json` (141 patterns of the
last full run before this round) no longer passes for a library that has a report. `check_entry_points.py --baseline`
returns 1 on such a regression; the `is_full` fallback no longer counts selector colons (a member without
`fullSignature` and with parameters does not count as full). Nothing was loosened.

Text-log fragility (reported by the coordinator from another copy: the multi-target step counted lines equal to
`NativeBindingResolve:` and failed under CPU load because MSBuild wrote `1>NativeBindingResolve:` four times for one
run). `nbtool resolve` now appends one JSON record per run to `runs.jsonl` in its state directory (target framework,
RID, configuration, design-time or not, member and group hits and misses, resolutions, lock waits, every process it
started, error codes), and `verify.py` takes every count from those records: hits, misses, processes started, waits,
group generations, which target frameworks ran the target (the multi-target step now requires exactly one run, for
`net10.0-ios`), design-time mode; whether C# was compiled comes from the intermediate assembly's time stamp, not from a
`CoreCompile:` line. What still reads the text log: presence of an `error NBxxxx` message and of a specific message
text (substring tests, which a prefix or a repeated line cannot break), and "no line mentions xcodebuild" (a zero
count). Unit test: the run record of a run that fails with NB1008.

Publishing hygiene (coordinator): the optional .NET 11 preview SDK for P3 comes from `NB_DOTNET11_PREVIEW_ROOT` (unset
or missing: P3 "not run", not a failure); every string written to `verification/summary.*` is made repository-relative
(checkout `.`, home `~`, any other occurrence of the user name `<user>`); a final check fails the run when a file under
`verification/`, `scripts/`, `src/`, `tests/` or `docs/` contains the home-folder root or the user name. The third-party
totals exclude every package of our own (ToyLib, Rules, ObjcKit, BinKit) and say how many libraries they cover.

Default cache folder: the targets choose the host's user cache folder: macOS `~/Library/Caches/NativeBinding`
(unchanged), Windows `%LOCALAPPDATA%\NativeBinding\Cache`, Linux `$XDG_CACHE_HOME/NativeBinding` or
`~/.cache/NativeBinding`; `NativeBindingCacheDir` / `$NATIVEBINDING_CACHE_DIR` still override. Verified on macOS only
(evaluation gives the old path, also with `XDG_CACHE_HOME` set); the Windows and Linux branches are not evaluated here.

## The stale-AOT crash

Sequence: build an app whose `Main` does not use a binding, change `Main` to use it, build, launch:
`Failed to load AOT module 'Nuke.Binding' while running in aot-only mode because a dependency cannot be found or it is out
of date`. **Not ours.** The same sequence with a plain `<Reference>` to the same assembly, without NativeBinding.Build,
crashes the same way; without any third-party assembly it does not. In the failing second build the iOS SDK recompiled
`Microsoft.iOS.dll` and the BCL assemblies with mono-aot-cross but not `Nuke.Binding.dll`, whose own input had not
changed, so its AOT image still refers to the previous `Microsoft.iOS.dll` (inferred from which assemblies were
recompiled; the AOT image's dependency record was not read). In a variant whose second `Main` used only the binding and
no UIKit type, `Nuke.Binding.dll` was recompiled too and the app ran. A clean build runs. Another agent reproduced it with a plain `ProjectReference` and no NativeBinding at all, so it is
the iOS SDK's incremental build. Workaround: a clean build (delete the app's `obj/`) after the first build that starts
using a referenced assembly. Whether a dotnet/macios issue exists was not checked. P6 runs the sequence for the declared package and for the plain reference and
passes when both behave the same (both crashed in every run, recorded in the summary).

## Groups: what was missing

- Device slice of a group: `dotnet build -p:RuntimeIdentifier=ios-arm64 -p:EnableCodeSigning=false` of SharedDepsApp:
  one `NBFeatureA_FeatureB.framework`, `vtool`: platform IOS, `lipo`: arm64 (compile and link; never installed on a device).
- Two concurrent builds of the same group (two app copies, fresh cache): both succeed, exactly one generates the group,
  one group entry.
- A group of three on the simulator: FeatureA + FeatureB + FeatureD in `NBFeatureA_FeatureB_FeatureD.framework`; the
  counter bumped by all three reads 3 in each, a token from A registered by B is counted and described by D (5 of 5).
- Release configuration of a group: as in A2.

## Packing a binding as a NuGet package (prototype)

`nbtool pack --entry <cache entry> --package-id <id> --version <x.y.z> --out <dir>` turns an entry (one declaration or a
group) into a `.nupkg`: `lib/<tfm>/<Id>.Binding.dll` with its `.resources.zip` (the iOS SDK picks up the framework the
same way as for a cache reference), `licenses/<package>/LICENSE…` of every package of the graph (collected at generation
time from the checkouts and local packages; `licenses/MISSING.txt` lists packages without such a file), and a README with
the cache key and the pins. It refuses an entry that does not verify, and an entry with a package without a licence file
unless `--allow-missing-license`. Proof (P6): the KeychainAccess entry packs to a `.nupkg` with `lib/net10.0-ios26.4/` (NuGet requires the platform
version; it is the iOS SDK pack the binding was compiled against), `licenses/KeychainAccess/LICENSE` and the README; an
app with only `<PackageReference Include="NativeBindingSample.KeychainAccess" Version="4.2.2" />` from a local folder
feed builds with no NativeBinding target run and no xcodebuild in its log, embeds `NBKeychainAccess.framework`, and passes
its check on the simulator.

What must be true before such a package leaves the machine (nothing was published):

- Every package in the graph allows redistribution of compiled code and its notices travel with it: MIT/BSD/Apache
  (most of the Swift corpus) require the licence text and copyright notices in copies; Apache 2.0 also any NOTICE file.
- Vendor binaries (Google Maps, Firebase's binary parts, AppsFlyer, OneSignal) come with their own terms of service,
  which were not reviewed here; until they are, a package of such an entry stays inside the team that accepted those
  terms and never goes to a public feed.
- The package is tied to its key: Xcode and Swift version, iOS SDK pack, minimum iOS, configuration, slice. A consumer on
  another SDK gets a binding built for the producer's; the README states the key.
- Consumers still need a Mac with Xcode to build and sign an iOS app; what they no longer need is the Swift toolchain
  step (SwiftPM resolution, the library build, nbtool), so Windows/CI machines that build through a remote Mac or only
  restore and compile C# avoid it. Not verified on Windows.

## The full run

`NB_DOTNET11_PREVIEW_ROOT=<preview SDK> scripts/verify.sh --coreclr` in the copy, 2026-11-27 18:40–19:09, exit code 0
(its `verification/summary.md` is in the patch):

- unit tests 156 passed, 0 failed (115 before the shared-dependency round);
- P0 (toy) PASS; P3 (toy on CoreCLR, .NET 11 preview 4) PASS;
- 19 libraries generated (15 corpus libraries + ToyLib, Rules, ObjcKit, BinKit); every one builds, wraps and binds; no
  wrapper framework carries the user name or the checkout path; 10 runtime apps PASS (ToyApp, RulesApp, ObjcApp,
  KeychainApp, MixpanelApp, Auth0App, MantisApp, FloatingPanelApp, WhatsNewApp, StripeApp);
- third-party totals: 15 libraries, 11,641 members, 9,715 emitted (83.5 %; 167 partially), 1,920 skipped by rule, 6
  dropped by the compile fallback. The last full run before this round had 11,688 over 16 libraries including ToyLib
  (11,664 for the 15 third-party ones); the remaining difference is RevenueCat 982 -> 961 and Stripe 331 -> 329 members:
  the API is now read from the Release build, so public declarations under `#if DEBUG` drop out (inferred from the
  configuration change; the declarations were not listed one by one);
- P4 21 of 21 steps (the MAUI sample on the simulator included), P5 14 of 14, P6 17 of 17;
- entry points 103 of 104 (Kingfisher's `KingfisherWrapper.setImage(with:` as before), 0 regressions against the
  baseline of 141 (the four SDKs were not run: no `--sdks`);
- no file under `verification/`, `scripts/`, `src/`, `tests/`, `docs/` of the copy contains the home-folder root or the
  user name.

What the three earlier full runs caught (each fixed before the next): StreamChat's optimizer crash at `-O`; the Debug
LC_RPATH and the `#file` path leaks; fixed zip and file times breaking the iOS SDK's incremental copy (P4 "changed
source" and "concurrent builds" failed: the app linked an old framework); a generation's clean-up deleting another
process's resolve directory (P4 concurrency, NB1000); `nbtool pack` without a platform version in the TFM folder.

## Unchanged, and intended differences

- Generated sources of a single declaration: Mantis and KeychainAccess `report.json`, `Package.swift`, `Wrapper.swift`,
  `ApiDefinition.cs`, `StructsAndEnums.cs` byte-identical to the snapshot `baseline-before-binary` (10 of 10, generated
  with the final tool, Release).
- Intended: the binaries (Release by default; no debug map, absolute rpaths or ad-hoc signature; `#file` literals as
  `Module/File.swift`); the binding project (Release, deterministic settings); a library with `#if DEBUG` public API gets
  a different binding per configuration (RevenueCat, Stripe); a wrapper on which the Swift optimizer crashes gets
  `-Onone` in its `Package.swift` (StreamChat); cache entries gain `files.txt`, `pins.json`, `licenses/`, and their
  keys `configuration` and `pins`, so existing caches regenerate once; a project gains `NativeBinding.lock.json`;
  `obj/.../nativebinding/` gains `args.txt`, `runs.jsonl` and `design-time/`.

## Not done

- The four items the coordinator added at the end of this round: SwiftPM resource bundles at the app root for vendor
  SDKs (`vendor-fix-1.patch`), header search paths for a Swift module that imports clang modules (`vendor-fix-2.patch`),
  the C-enum value step (`pipeline-cenums-proposal.cs`), XML documentation next to the binding assembly. Not started
  in this round; done and run end to end in the integration round below.
- B6: negative cache, incremental target, cache eviction. NB2001 not evaluated (no Mac Catalyst workload here).
- Pins: no real case of members that disagree on a pin (the group-record path is tested by unit tests only); a remote
  dependency of a local package not exercised; two concurrent first builds of a group whose pins are not known both
  resolve.
- Debug-configuration frameworks can still carry the build directory (compiler-synthesized messages), recorded by P6.
- `.resources.zip` archives differ between two generations in their entries' times (contents identical).
- `nbtool generate` / `emit` (developer commands) keep the `PlatformTypes` fallback path (outside this round's files).
- Packing: not tried on Windows or Linux, nor with a group entry or a vendor SDK; nothing published; vendor terms not read.
- The default cache folder's Windows and Linux branches are not evaluated (macOS host only).

## Files

Changed against the pristine twin: `README.md`, `docs/design-notes.md`, `scripts/check_entry_points.py`,
`scripts/run_app.py`, `scripts/verify.py`, `src/NativeBinding.Build/build/NativeBinding.Build.targets`,
`src/NativeBinding.Tool/Build/{Pipeline.cs,Pipeline.Modules.cs,ProcessRunner.cs}`,
`src/NativeBinding.Tool/Integration/{CacheKey.cs,Resolver.cs}`, `src/NativeBinding.Tool/Program.cs`,
`tests/NativeBinding.Tool.Tests/CacheKeyTests.cs`, `verification/{summary.json,summary.md,entry-points-result.json}`.
Added: `src/NativeBinding.Tool/Integration/{EntryManifest.cs,LockFile.cs,Packer.cs}`,
`tests/NativeBinding.Tool.Tests/BuildLayerTests.cs`, `verification/entry-points-baseline.json`,
`tests/declared/*/NativeBinding.lock.json` (DeclaredApp, MauiDeclaredApp, MultiTarget, ObjcDeclaredApp, SharedDepsApp,
SharedDeps3App), `tests/declared/SharedDeps3App/`, `tests/fixtures/SharedDeps/FeatureD/`, plus the files of the
shared-dependency round (`tests/fixtures/SharedDeps/`, `tests/declared/SharedDepsApp/`, `Build/Pipeline.Group.cs`,
`Integration/Resolver.Groups.cs`, `Integration/SharedDependencies.cs`, `SharedDependenciesTests.cs`), which this round
also changed.


## Integration round (2026-11-27, evening)

The copy `nb-integration` merges this round's build and cache layer, the three generator hardening rounds and the
vendor-SDK run-time apps, plus additions made there and unit-tested but never run end to end: resource bundles as the
app's own `BundleResource` items (`resources.txt`, and `build/` targets of a packed NuGet), C enum values from a clang AST
dump (`Build/Pipeline.EnumValues.cs`), XML documentation next to the binding assembly, typed references between the
bindings of a group (`Pipeline.GroupTypes.cs`, `types.json`, `--external`), and a rule that also wraps the modules the
declared product re-exports (`@_exported import`, `AddReexported` / `GraphModules` in `Pipeline.Modules.cs`, item
metadata `Modules` as an explicit override), with a link-error fallback for members whose symbols no linked binary
defines. The patch is `integration-build.patch` next to the copies, against the baseline twin `nb-integration-base`.

### The full run

`NB_DOTNET11_PREVIEW_ROOT=<preview SDK> scripts/verify.sh --coreclr --sdks` in the copy:

21:22–21:59, exit code 1, for one reason only (the StreamChat path leak below):

- unit tests 192 passed, 0 failed; P0 PASS; P3 (toy on CoreCLR, .NET 11 preview 4) PASS;
- 19 libraries plus the four SDKs generated; every one builds, wraps and binds; 10 runtime apps PASS (ToyApp, RulesApp,
  ObjcApp, KeychainApp, MixpanelApp, Auth0App, MantisApp, FloatingPanelApp, WhatsNewApp, StripeApp);
- third-party totals: 15 libraries, 14,306 members, 12,284 emitted (85.9 %; 131 partially), 2,009 skipped by rule, 13
  dropped by the compile fallback (before the re-export rule: 11,664 / 9,739 / 83.5 %);
- P4 21 of 21 steps (MAUI and ObjcDeclaredApp with the three C enum value checks on the simulator), P5 16 of 16 (typed
  shared class across two bindings, SharedTypedApp), P6 21 of 21 (resource bundle in the three delivery modes, XML
  documentation, packed NuGet consumer);
- entry points 142 of 143 (Kingfisher's `KingfisherWrapper.setImage(with:` as before), 0 regressions against the baseline;
- path-leak gate: StreamChat's wrapper framework carries the work directory (below). Nothing else failed.

What the first full run of this round (20:37–21:17) caught, and what changed before the final one:

- **ObjcApp did not compile** (P2, BinKit): `tests/apps/ObjcApp/Main.cs` still used the round-1 shape of an NS_ENUM
  (`SetColor(value, out NSError)`, `OKColor.NBUnknown`). With C enum values from the pipeline, `OKColor` is the library
  type itself (`Red = 1, Green = 2, Blue = 4`), the property is settable and `DescribeColor` has no `out NSError`.
  The app now checks the natural shape, that the C# values are the Objective-C ones, and that a value the header does
  not list (8) round-trips through a property and a method unchanged. The former check ("Unknown cannot be handed to
  native code: an error, not a trap") has no subject any more: there is no Unknown case. Passed on the simulator.
- **StreamChat's wrapper framework carries the work-directory path** (path-leak gate). Not new: the run before the
  re-export rule (`sd-measure/before-reexport/summary.json`) has the same leak, so it came with the hardening rounds.
  Cause, verified with `swiftc` 6.3 on a two-line file: a library parameter whose default is `#filePath`
  (StreamChat `AudioRecorderError.unknown(file:line:)` and similar) is evaluated at the call site, which is the
  wrapper's shortened default-argument variant; `-file-prefix-map` remaps debug info and `#file`, **not** `#filePath`
  (no frontend option does). Only StreamChat has such members among the bound ones. **Not fixed** (the fix belongs to
  the generator, outside this round): emit `#sourceLocation(file: "NB<Id>/Wrapper.swift", line: 2)` as the first line
  of every generated `Wrapper.swift`. Checked with `swiftc`: both `#filePath` and `#file` then give
  `NB<Id>/Wrapper.swift`. `line: 2` keeps every following line number unchanged; the Swift compile fallback must then
  match errors by that file name instead of the absolute path (to be checked in `Generation/`). The leak also breaks
  byte-identical output across work directories for this one library. The gate stays failing until then.
- Added entry point `^StripeAPI\.defaultPublishableKey$` (Stripe's first getting-started call) to
  `verification/entry-points.json`: it exists only because of the re-export rule (below).

### The re-export rule, measured

Before: the full run of the same copy without the rule (`sd-measure/before-reexport/`, 19:30). After: the full runs of
this round (members are identical in both; seconds from the final run; Mapbox generated alone with `nbtool generate`,
before = the vendor copy's report). Seconds are wall time of `nbtool generate` and vary by about ±20 % between runs on
this machine (Firebase 103.8 s before, 132.9 s and 96.1 s in the two runs after).

| Library | Modules added | Members before → after | Emitted before → after | Seconds before → after | Entry points before → after |
|---|---|---|---|---|---|
| Amplitude | AmplitudeCore (binary, other package) | 675 → 745 | 648 → 715 | 32.4 → 56.3 | none defined |
| Firebase (`--sdks`) | FirebaseAuthInternal (clang, same package) | 488 → 510 | 462 → 484 | 103.8 → 96.1 | 10/10 → 10/10 |
| Stripe | StripeCore, StripePayments (Swift source, same package) | 329 → 1,657 | 299 → 1,611 | 101.8 → 101.2 | 12/12 → 13/13 with the added `StripeAPI.defaultPublishableKey` (not bound before) |
| StreamChat | StreamCore (other package), StreamChatCommonUI (same package) | 5,118 → 6,362 | 4,419 → 5,585 (partially 80 → 36) | 155.5 → 183.0 | 11/11 → 11/11 |
| Mapbox (corpus extension) | MapboxCommon, MapboxCoreMaps, Turf (all binary, other packages) | 3,307 → 4,158 | 2,467 → 3,353 | pass 1 89.8 → 65.3; whole run 201.5 (3 wrapper iterations) | **5/9 → 9/9** |

Mapbox: `MapboxOptions.accessToken` (was: no declaration), `MapboxMap.setCamera(to:)` with every parameter (was: type
from the unwrapped module MapboxCoreMaps), `MapboxMap.onMapLoaded` (was: Objective-C class `MBMMapLoaded` not wrapped)
and `MapInitOptions.init(mapOptions:cameraOptions:…)` with its camera argument are now bound. Cost: 46 members dropped by
the compile fallback (12 inout conversions, 2 ambiguous uses, 21 `…ToString` C functions that no linked binary defines,
caught by the new link-error fallback, 11 dependents). StreamChat: 5 members of StreamCore dropped (invalid
redeclaration). Amplitude: 2 of AmplitudeCore (actor isolation). No entry point of
`verification/entry-points-baseline.json` is lost (0 regressions).

Verdict: **kept as it is, not narrowed.** The two narrowings proposed earlier both lose what the rule is for:
"only into other packages" drops StripeCore, and with it `StripeAPI.defaultPublishableKey`, without which no Stripe app
can set its key; "only into binary or Objective-C modules" drops StripeCore and StreamCore as well. Mapbox's modules are
all binary and in other packages, so neither narrowing would change Mapbox. The cost is time and size proportional to
what the re-exported modules declare: Stripe's binding grows fivefold (StripePayments is the card and payment-method
API that Stripe's own guides use next to PaymentSheet) at the same seconds (101.8 → 101.2); StreamChat takes 18 % longer
(wrapper and binding builds of the two added modules); Amplitude 74 % longer (32.4 → 56.3 s, mostly pass 1: 18.6 → 35.4 s),
for which it gets `ServerZone` and `LogLevel` (before, 12 members were skipped as "type from unwrapped module AmplitudeCore"
or "ServerZone / LogLevel from a module that is not wrapped", now 0). Members nobody asked
for are the price of binding what `import X` gives a Swift developer; an app that wants less names its modules with
the `Modules` item metadata, which stays.

### Members whose C# signature still differs from the natural one

Same definition as `hardening-ios-generator.md` ("Members whose C# signature differs"), now with C enum values in the
pipeline: emitted members whose wrapper method throws only because of a checked conversion (an `out NSError` the Swift
declaration does not have), or a checked setter `SetX`. "enum" = the check is an enum conversion (`.nbChecked()`),
"other" = a checked collection. Counted on the final run's wrappers (one count per bound selector, so a shortened
default-argument variant counts on its own):

| Library | Round 2, no C enum values | Now |
|---|---|---|
| ObjcKit | enum 2, other 1 | enum 0, other 3 (the three typed-string-key dictionaries added in round 3: `describeParams`, `echoStatuses`, `open:options:`) |
| Google Maps | enum 15, other 3 | enum 0, other 1 (`DatasetFeature(datasetID:datasetAttributes:)`) |
| AppsFlyer | enum 0, other 4 | enum 0, other 4 (`[String: Any]` parameters) |
| OneSignal | enum 15, other 19 | enum 2 (the resilient Swift enum of `OneSignalOSCore`, no raw value to use), other 16 |
| Firebase | enum 2, other 8 | enum 0, other 7 (FirebaseAuthInternal now wrapped too) |

Every C enum of the four SDKs and ObjcKit now crosses by raw value (no `NBUnknown` case left except OneSignal's Swift
enums). The remaining "other" members take `String`-keyed dictionaries or typed-key dictionaries whose keys are checked.
Counting script: `int3-signatures.py` next to the copies.

### Not done in this round

- The `#filePath` leak above (generator change described, not made).
- The vendor run-time apps (`tests/declared/vendor/`) were not run here; they are updated in a sibling copy.
- Mapbox is measured by generation and entry points only; no Mapbox app was built or launched.
- Run-to-run time spread was not reduced (single runs, a shared machine).

### Files of this round

`integration-build.patch` (against `nb-integration-base`) holds 28 files: `scripts/verify.py`,
`src/NativeBinding.Build/build/NativeBinding.Build.targets`,
`src/NativeBinding.Tool/Build/{Pipeline.cs,Pipeline.EnumValues.cs,Pipeline.Group.cs,Pipeline.GroupTypes.cs,Pipeline.Modules.cs}`,
`src/NativeBinding.Tool/Integration/{CacheKey.cs,EntryManifest.cs,Packer.cs,Resolver.cs,Resolver.Groups.cs}`,
`tests/NativeBinding.Tool.Tests/BuildLayerTests.cs`, `tests/apps/ObjcApp/Main.cs`, `tests/declared/AppResApp/`,
`tests/declared/ObjcDeclaredApp/Main.cs`, `tests/declared/SharedTypedApp/`, `tests/fixtures/AppRootRes/`,
`verification/{entry-points.json,entry-points-result.json,summary.json,summary.md}`. Changed in the last step of the
round (after the additions above): `tests/apps/ObjcApp/Main.cs`, `verification/entry-points.json` (one pattern added),
and the `verification/` outputs of the final run. Measurements outside the copy: `sd-measure/before-reexport/`,
`sd-measure/after-reexport/` (Mapbox report and log, the first run's reports of the four changed libraries),
`verify-int3-run1.log`, `verify-int3-run2.log`.
