# Declarations that share a dependency

Research round of 2026-11-27, done in an isolated copy of the repository (simulator `NativeBinding-Parallel`). The
prototype is not in this checkout: it is the patch `shared-deps.patch` produced next to that copy (file list at the end).
Numbers are from runs in that copy; logs lived in its `.work/` and are not kept.

## Summary

- **Today two declarations that depend on the same library each embed their own copy of it.** On our fixture
  (`FeatureA` and `FeatureB`, both depending on `SharedCore`) the build succeeds without a warning, the app launches with
  `objc: Class SCToken is implemented in both ...`, every piece of `SharedCore` global state exists twice, an object
  obtained through A's binding is rejected by B's binding (`a value of type Token is not SharedCore.Token`), and the
  resource bundle is copied twice. Nothing crashes; the app is silently wrong. 8 of 13 checks fail.
- **In the approved corpus no two packages share a dependency** (19 packages resolved, 0 common pins). The overlap that
  real apps hit with this corpus is two products of one package declared as two items: Nuke + NukeUI, RevenueCat +
  RevenueCatUI, StreamChat + StreamChatUI, Adyen's three products, and every pair of the four Firebase products. Nuke +
  NukeUI declared as two items launch with 21 duplicate classes.
- **Recommended: bind overlapping declarations together.** Every declaration is generated (or found in the cache) on its
  own as before and records what its framework links. Declarations whose frameworks link a common package target are
  grouped (connected components); each group gets one SwiftPM graph and one framework, built from the members' already
  compiled wrappers, with one `<Id>.Binding.dll` per declaration on top (unchanged names and namespaces). A type that two
  final frameworks still both export fails the build (NB1006). Apps with one declaration, or with declarations that share
  nothing, are unchanged.
- **The prototype proves it on the fixture and on Nuke + NukeUI**: 13 of 13 run-time checks pass, no duplicate class,
  the warm build starts no process, the design-time build references the group entry, an embedded duplicate class is
  NB1006, Mantis + KeychainAccess stay two frameworks, and the generated sources of Mantis and KeychainAccess are
  byte-identical to the snapshot. FirebaseCore + FirebaseMessaging as two items group into one framework and link
  (not launched). Not proven: device slice of a group, a group with binary vendor code at run time, version conflicts
  beyond unit tests, typed C# access to the shared library's own types.

## 1. What happens today

### Fixture

`tests/fixtures/SharedDeps` (our own code):

| Package | Content |
|---|---|
| `SharedCore` | `@objc(SCToken) final class Token: NSObject` with a static creation counter; pure Swift `final class Counter` with `static let shared`; `enum Registry` (static array); Swift `protocol Describer`; resource `shared-core.txt` read through `Bundle.module`; helpers that report the image, bundle path and class-metadata identity of *this copy* |
| `FeatureA` (depends on SharedCore by path) | `AlphaService`: `makeToken(name:) -> Token` (hands a SharedCore object out), `tokenSerial(_ token: Token)` (takes it in), `bump()`/`counterValue()`, registry count, resource text, `sharedCounter() -> Counter`, `describe(_: Describer)` |
| `FeatureB` (depends on SharedCore by path) | `BetaService`: `accept(_ token: Token) -> String`, `register(_ token: Token)`, `isToken(_ object: AnyObject) -> Bool` (a Swift `is Token` cast inside B), the same state/resource probes |
| `FeatureC` (no dependency) | its own `@objc(SCToken)` class: an embedded copy outside any SwiftPM graph, as a vendor binary that bundles a library would have |

The app `tests/declared/SharedDepsApp` declares `FeatureA` and `FeatureB` as two `NativeBindingSwiftPackage` items. Its
checks state what a correct app needs (one copy of SharedCore's code, state and resources; a token from A accepted by B),
so the same app measures today's behaviour (fails) and the fix (passes).

### A local package with a path dependency did not build at all

The first finding came before any duplication: `FeatureA` failed in pass 1 with `the package at
'.../work/src/SharedCore' cannot be accessed`. The pipeline copies a local package into `work/src/<name>`, and a
`.package(path: "../SharedCore")` in its manifest then points next to the copy, where nothing is. Fixed in the copy
(`Pipeline.CopyPathDependencies`): every path dependency, read from `swift package dump-package`, is copied to the same
relative place, recursively, and must stay inside `work/src` (fail closed otherwise). The cache key covers only the
declared package's directory, so the entry records `local-deps.txt` (relative path + content hash of each dependency)
and the MSBuild side re-hashes them on lookup; a change makes the entry stale without starting a process
(`Resolver.LocalDepsUnchanged`, unit-tested). The measurements below were taken with this fix and nothing else.

### Build

`dotnet build` of SharedDepsApp: exit 0, **0 errors, no warning about duplicate symbols** (the only warnings are the
orientation and `UIWindow` warnings every sample app has). Each declaration is its own dynamic framework; static
linking happens inside each one, so the linker never sees both copies.

The app bundle: `Frameworks/NBFeatureA.framework` and `Frameworks/NBFeatureB.framework`, **each with its own
`SharedCore_SharedCore.bundle`**. `nm -gU` of both binaries exports the same SharedCore symbols, among them
`_OBJC_CLASS_$_SCToken`, `_$s10SharedCore5TokenCN` and `_$s10SharedCore7CounterCN`.

What the bindings expose of SharedCore (FeatureA: 11 of 13 members bound): the `@objc` class `Token` crosses as
`NSObject` (the existing rule for `@objc` classes of unwrapped modules; handing it back is checked by `nbCheckedCast` in
the wrapper); the pure Swift `Counter` and the protocol `Describer` are skipped, "type from unwrapped module SharedCore".

### Launch and behaviour (simulator, iOS 26.4)

The Objective-C runtime prints, once per duplicated class:

```
objc[…]: Class _TtC10SharedCoreP33_F94A52AEC3934D29F631B179DFC19DA812BundleFinder is implemented in both …/NBFeatureB.framework/NBFeatureB (0x…) and …/NBFeatureA.framework/NBFeatureA (0x…). One of the two will be used. Which one is undefined.
objc[…]: Class SCToken is implemented in both …
objc[…]: Class _TtC10SharedCore7Counter is implemented in both …
```

Pure Swift classes are duplicated too (`Counter`, the private `BundleFinder` SwiftPM generates for `Bundle.module`).

| Check (expected for a correct app) | Today |
|---|---|
| SharedCore code in one image | FAIL: A uses `NBFeatureA.framework`, B uses `NBFeatureB.framework` |
| `Counter.shared` after `A.bump()` + `B.bump()` is 2 for both | FAIL: `1 1` (two counters) |
| tokens created, seen by A and B | FAIL: `1 0` (B's copy of the static never changed) |
| same `Token` class metadata in A and B | FAIL: two different metadata addresses |
| B's Swift cast `object is Token` accepts A's token | FAIL: `false` |
| A's token passed into B's API (`accept`) | FAIL: B's wrapper throws, C# gets `NSError` "a value of type Token is not SharedCore.Token" |
| registry: B registers A's token | FAIL: same error; nothing registered |
| one resource bundle | FAIL: two bundles, one per framework |
| token from A is an `SCToken`; C# type `Foundation.NSObject`; A takes its own token back; resource readable through A and through B | PASS |

No crash: the wrapper's checked cast turns the type mismatch into an `NSError`. Without that check (a hand-written
binding, or a Swift API that takes `AnyObject` and force-casts) the same object would crash or be ignored. In C# the
token is a `Foundation.NSObject` in both bindings, so C# type identity does not notice anything; the split is entirely
native. Which copy `NSClassFromString("SCToken")` returns is "undefined" per the runtime message.

### The corpus

Every package of `corpus.json` and `corpus-binary.json` (19) was resolved on its own with `xcodebuild
-resolvePackageDependencies` and its `Package.resolved` pins compared: **no two packages share a pinned package**. The
graphs: Adyen 7 pins (adyen-3ds2-ios, adyen-authentication-ios, adyen-networking-ios, adyen-wechatpay-ios,
cash-app-pay-ios-sdk, swiftgenplugin), Amplitude 3, Auth0 3 (JWTDecode, SimpleKeychain), Mixpanel 2, StreamChat 3,
Firebase 13 (GoogleUtilities, GoogleAppMeasurement, nanopb, Promises, abseil, gRPC, leveldb, GTMSessionFetcher, app-check,
interop, GoogleDataTransport, google-ads-on-device-conversion), all others only themselves (Google Maps, AppsFlyer and
OneSignal included). Google's utilities appear only under Firebase here; Google Maps 11.4.0 has no dependency.

The overlap this corpus does produce is **two products of one package declared as two items**. Target closures from
`swift package dump-package` of every checkout (transitive, across packages):

| Package | Products declared separately | Common targets |
|---|---|---|
| Nuke 13.2.3 | Nuke / NukeUI / NukeExtensions | `Nuke` in every pair |
| RevenueCat 5.104.0 | RevenueCat / RevenueCatUI | `RevenueCat` |
| StreamChat 5.18.0 | StreamChat / StreamChatUI | `StreamChat`, `StreamCore` (another package) |
| Adyen 5.27.0 | Adyen / AdyenDropIn / AdyenSession | `Adyen`, `AdyenNetworking` in every pair; DropIn + Session also `AdyenActions` and the binary `Adyen3DS2` |
| Firebase 13.2.0 | FirebaseCore / Messaging / Analytics / Auth | 7 to 14 targets per pair: `FirebaseCore`, `FirebaseCoreInternal`, GoogleUtilities targets, Messaging + Analytics also `FirebaseInstallations`, `FBLPromises`, `nanopb` |

For these the user has a way out today: one item with several products (`Products="Nuke;NukeUI"`, one framework, one
namespace `NukeBinding`; the README's Firebase example is written that way). Nothing stops two items, though, and for
two *different* vendors that share a library there is no way out.

**Nuke + NukeUI as two items (built and launched; Nuke is in `corpus.json`)**: the per-item frameworks link `Nuke`
(`graph.json`: Nuke links `[Nuke]`, NukeUI links `[Nuke, NukeUI]`; 93 Swift type descriptors exported by both). An app
referencing exactly those two cache entries (what the tool produced before grouping) launched with **21
`is implemented in both` lines** (`_TtC4Nuke13ImagePipeline`, `_TtC4Nuke10ImageCache`, `_TtC4Nuke9DataCache`,
`_TtC4Nuke9ImageTask`, `_TtC4Nuke10DataLoader`, …). Consequence in practice: `ImagePipeline.shared`, configured through the
Nuke binding, is not the pipeline NukeUI's `LazyImageView` uses by default (inferred from the duplication; not exercised,
it needs a network or a C# `ImagePipelineDelegate` with seven abstract members). Frameworks: 2968 KB + 2340 KB separately,
3416 KB grouped.

**FirebaseCore + FirebaseMessaging as two items (compile and link only; vendor SDK, never installed or launched)**:
generated alone in 74 s and 77 s. Their `graph.json` records show 7 common linked targets (`Firebase`, `FirebaseCore`,
`FirebaseCoreInternal`, `GoogleUtilities-Environment`, `GoogleUtilities-Logger`, `GoogleUtilities-NSData`,
`third-party-IsAppEncrypted`: the same set as the manifest closure above) and 44 types exported by both frameworks, 25 of
them Objective-C classes (`FIRApp`, `FIRConfiguration`, `FIRComponentContainer`, `FIRHeartbeatController`, …). As two
frameworks, `FirebaseApp.configure()` through one binding would configure one copy of `FIRApp` while Messaging reads the
other (inferred from the binaries; nothing was run). With the prototype the two items became one framework
`NBFirebaseCore_FirebaseMessaging` (group generation 53 s, the members' resource bundles inside it once) and the app
compiled and linked (0 errors; cold build 3 min 32 s including both member generations).

## 2. Options

| | A. One graph and one framework per app | B. Shared dependencies as their own dynamic frameworks | C. Detect and fail (NB1006) | D. Group only overlapping declarations (recommended) |
|---|---|---|---|---|
| Correct app | yes | yes, if it can be built | no app; clear error | yes |
| Can it be built with SwiftPM/xcodebuild as they are | yes (one wrapper package, one target per declaration) | no: a transitive `.product(name: "SharedCore")` of automatic type is linked statically into every dependent; making it dynamic means rewriting third-party manifests or relinking static archives (vendor ones included) into dylibs | yes | yes (as A, per group) |
| Version conflicts | SwiftPM resolves one graph: one version per package or a resolution error | same graph needed anyway, plus every member framework must be built against the shared framework's exact build | none to solve | as A within a group; groups are independent |
| Cache key / rebuild when one declaration changes | key = all declarations; any change rebuilds every library of the app (Firebase alone 108 s); no reuse across apps with different sets | per shared framework + per member, chained | per declaration (unchanged) | members keep their own entries; the group key is made of the members' keys; a change regenerates that member alone and then the group (one xcodebuild of the group's libraries + one `bgen` per member); other declarations untouched |
| Binding assemblies, type identity of shared types | one class per type at run time; `@objc` shared classes are `NSObject` in every binding; Swift shared types still unbound unless bound once in an assembly of their own | same | n/a | same as A |
| Design-time builds | one lookup | several lookups | unchanged | member lookups + one group lookup; a miss gives no reference and no error, as today |
| App with one declaration | unchanged if a group of one is today's generation | unchanged | unchanged | unchanged (no group step) |
| App whose declarations share nothing | changes: one framework instead of N, joint rebuilds | unchanged | unchanged | unchanged |
| Cost to implement | medium | high, fragile | small | medium (prototyped) |

Why not A for every app: it makes every app pay the joint rebuild and loses cache reuse even when nothing is shared,
which is the common case in the corpus. Why not B: SwiftPM decides static vs dynamic linking per product type, and the
product type of a dependency is declared in the dependency's own manifest; Xcode has no switch to link a transitive
automatic product dynamically. Why not C alone: it leaves users with two different vendors that share a library (the
Google case this round started from) with no way to build; it is kept as the fallback for what grouping cannot fix.

## 3. Recommended design (D)

1. **Per declaration, as today**, plus a record. Every generation writes `graph.json` into its cache entry:
   `linkedTargets` (object files, static archives and static frameworks in the build products, without the wrapper),
   `dynamicFrameworks` (non-system dynamic frameworks shipped next to the wrapper), `packages` (`identity@version` from
   `Package.resolved`, `name@local` for local packages) and `types` (`_OBJC_CLASS_$_X` and Swift `…Mn` type descriptors
   exported by the framework binary, read with `nm -gU`). It costs one `nm` per generation and nothing on a cache hit.
2. **Overlap = a common linked target or dynamic framework.** A common package without a common target is not an
   overlap (two products with disjoint targets carry no common code). Target names are unique within a SwiftPM graph,
   so the same name in two graphs is the same target, or a clash that one graph would refuse anyway (then SwiftPM's
   error becomes NB1006).
3. **Groups = connected components** of the overlap relation (A–B and B–C share different things: one group A+B+C).
   Name `NB<IdA>_<IdB>…` (shortened with a hash past 48 characters).
4. **Group generation from the members' outputs.** One wrapper package `NB<group>` with one target per member
   (`NB<Id>`, the member's compiled `Wrapper.swift`, `-ObjC` when the member had it) and one dynamic product with all of
   them; one `xcodebuild`; resources and dynamic frameworks carried as for one package; one binding project per member
   from the member's own `ApiDefinition.cs` / `StructsAndEnums.cs`, only the first (by Id) carrying the framework as
   `NativeReference` (two carriers would embed the same framework twice). No compile fallback in the group: every
   wrapper compiled alone; a failure is NB1001 for the group.
5. **Conflicts are NB1006**: the same git package declared with two versions, two different local packages with the same
   directory name, SwiftPM unable to resolve one graph for the members (its message is quoted), and, after grouping, any
   type exported by two final frameworks (code duplicated outside the SwiftPM graph, e.g. two vendor binaries embedding
   one library: grouping cannot fix that, linking both into one image would be a duplicate-symbol error or worse).
   Versions that differ only when members resolve alone are reported in the group message, not an error: the group's one
   graph picks one version or fails.
6. **Cache**: group entry `group-<name>-<20 hex>` with `lib/<Id>.Binding.dll` per member (+ the carrier's
   `.resources.zip`), `graph.json`, `report.json`, the group wrapper and binding sources, `key.txt`. Key: format, tool
   hash, and for each member its full key hash plus its local dependencies' hashes. Same lock / temp directory / atomic
   rename as member entries.
7. **Unchanged**: one declaration (no group step at all), declarations that share nothing (they reference their own
   entries), item shape, assembly names, namespaces (`<Id>Binding`), messages per declaration.

Costs: the first build of overlapping declarations generates each alone and then the group (fixture: 13 s + 12 s + 12–27 s;
Nuke + NukeUI: 16 s + 15 s + 17 s). A pass-1-only "graph" mode for detection would avoid the full per-member generation,
but members' generated wrappers are what the group reuses, so the saving is the per-member binding builds and the
second library build only. Disk: a group entry next to the member entries (fixture: small; Nuke: one 3.4 MB framework more).

Type identity of the shared library's own types (not prototyped): today a shared `@objc` class is `NSObject` in every
binding (proven to work across bindings once there is one class), and shared pure Swift types are not bound. Binding them
typed needs one owner: the group would also bind the shared modules once (an extra `<group>.Shared.Binding.dll` or the
first member's assembly) and the member bindings would reference that assembly instead of redeclaring the types. Two
assemblies each declaring a C# class for the same Objective-C name is the trap to avoid: passing A's C# object to B's API
would not type-check, and the registrar would see one Objective-C name claimed by two managed types (inferred, not tried).

## 4. The prototype

In the copy (patch `shared-deps.patch`):

- `src/NativeBinding.Tool/Integration/SharedDependencies.cs`: graph record, overlaps, groups, version differences,
  duplicate types, group name, group key.
- `src/NativeBinding.Tool/Integration/Resolver.Groups.cs`: grouping after the per-declaration step, group cache entry,
  NB1006. `Resolver.cs`: collects resolved declarations, `local-deps.txt` check, entry gets `graph.json` and `local-deps.txt`.
- `src/NativeBinding.Tool/Build/Pipeline.Group.cs`: `graph.json`, group manifest, conflicts, group generation.
  `Pipeline.cs`: path dependencies of local packages, `graph.json` call, binding project writer shared by both paths.
- `tests/NativeBinding.Tool.Tests/SharedDependenciesTests.cs`: 16 tests (overlap or not, components, versions, duplicate
  types, group name and key, record round trip, conflicts, manifest, stale local dependency, `/private` paths).
- `tests/fixtures/SharedDeps/*`, `tests/declared/SharedDepsApp`, `scripts/verify.py` step P5 (`--only shareddeps`),
  `scripts/run_app.py` also keeps `is implemented in both` lines.

What it proves:

- Unit tests: 131 passed, 0 failed (115 before + 16 new).
- `scripts/verify.sh --only shareddeps` (P5), all PASS: cold build 2 misses, overlap detected, one framework
  `NBFeatureA_FeatureB.framework` in the app (31 nbtool processes, 42.6 s / 69.2 s in two runs); SharedDepsApp on the
  simulator 13 of 13 and no duplicate-class line; second build 0 misses / 3 hits / 0 processes / no xcodebuild in the
  log; design-time build references `group-FeatureA_FeatureB-…/lib/FeatureA.Binding.dll` and `…/FeatureB.Binding.dll`;
  FeatureA + FeatureC fails with `error NB1006: FeatureA (framework NBFeatureA) and FeatureC (framework NBFeatureC) both
  contain 1 type(s) (objc:SCToken) …` before C# compilation; Mantis + KeychainAccess build two frameworks, no group, and
  DeclaredApp passes 9 of 9 on the simulator.
- SharedDepsApp check lines with the group:

```
INFO SharedCore image seen by A: /Frameworks/NBFeatureA_FeatureB.framework, by B: /Frameworks/NBFeatureA_FeatureB.framework
CHECK SharedCore code in one image PASS
CHECK global state shared: Counter.shared after A.bump + B.bump (A B) PASS expected=2 2 actual=2 2
CHECK token from A is an SCToken PASS expected=SCToken actual=SCToken
CHECK C# type of the token from A PASS expected=Foundation.NSObject actual=Foundation.NSObject
CHECK A takes its own token back PASS expected=1 actual=1
CHECK tokens created seen by A and B PASS expected=1 1 actual=1 1
CHECK same Token class metadata in A and B PASS
CHECK B's Swift cast (object is Token) accepts A's token PASS
CHECK A's token passed into B's API PASS expected=t1#1 actual=t1#1
CHECK registry: B registers A's token, A and B count it PASS expected=1 1 actual=1 1
CHECK resource read through A PASS expected=shared-core-resource-v1 actual=shared-core-resource-v1
CHECK resource read through B PASS expected=shared-core-resource-v1 actual=shared-core-resource-v1
CHECK one resource bundle for A and B PASS (…/NBFeatureA_FeatureB.framework/SharedCore_SharedCore.bundle)
DONE pass=13 fail=0
```

- Nuke + NukeUI declared as two items: grouped into `NBNuke_NukeUI` (message "Nuke, NukeUI link the same code (Nuke):
  bound together in one framework NBNuke_NukeUI"), launched on the simulator with 0 duplicate-class lines (21 without
  grouping), both bindings usable (`ImagePipeline.Shared`, `LazyImageView` registered).
- FirebaseCore + FirebaseMessaging declared as two items: detected (7 common targets, the manifest closure's set),
  grouped into `NBFirebaseCore_FirebaseMessaging`, the app compiles and links (compile and link only).
- Single declaration unchanged: Mantis and KeychainAccess generated by `nbtool generate` with the final tool;
  `report.json`, `Package.swift`, `Wrapper.swift`, `ApiDefinition.cs`, `StructsAndEnums.cs` of both are byte-identical to
  the snapshot `baseline-before-binary` (10 of 10 files). Entries gain `graph.json` (and `local-deps.txt` for local
  packages with path dependencies); `report.json` gains `localDependencies` only for those.

What it does not prove:

- Device slice of a group (`ios-arm64`, or `both`): not run in this round. Done since: compiled and linked for
  `ios-arm64` (platform IOS, arm64), see `build-layer-hardening.md`.
- A group with binary or Objective-C vendor code at run time: FirebaseCore + FirebaseMessaging grouped was compiled and
  linked only (vendor SDK, never launched); our Objective-C/binary fixtures were not put in a group. Static framework resources and dynamic
  vendor frameworks in a group go through the same code as for one package, not separately checked.
- Version conflicts: same-URL/different-version and same-name local packages are unit tests only; a SwiftPM resolution
  failure in a group (mapped to NB1006) was not produced; no corpus pair resolves a shared package to different versions.
- Concurrent builds generating the same group: not exercised in this round. Done since: two builds at once, one
  generates, the other takes the entry (`build-layer-hardening.md`).
- Typed C# access to shared Swift types (design only, above). A group of three at run time was a unit test only in this
  round; done since on the simulator (`build-layer-hardening.md`).
- The `.NET MAUI` sample, CoreCLR, and the full `scripts/verify.sh` run were not executed in this round (they were in the
  next one, `build-layer-hardening.md`).
- Detection reads the build products directory of the member's own DerivedData; a library that ships its code in a
  form that leaves no object file, archive or framework there would not be seen by `linkedTargets` (the `types` check
  still sees exported classes).

Found on the way, not caused by this change and not investigated further: an app built once with a `Main` that does not
use a declared binding, then edited to use it, crashes at launch with `Failed to load AOT module 'Nuke.Binding' while
running in aot-only mode because a dependency cannot be found or it is out of date` (reproduced with a single declared
package, `Nuke` alone; a clean rebuild runs). The P4 step "rebuild after a C# edit" does not cover it because DeclaredApp
uses its bindings from the first build.

## Files of the patch

Changed: `README.md`, `docs/design-notes.md`, `scripts/run_app.py`, `scripts/verify.py`,
`src/NativeBinding.Tool/Build/Pipeline.cs`, `src/NativeBinding.Tool/Build/Pipeline.Modules.cs`,
`src/NativeBinding.Tool/Integration/Resolver.cs`, `src/NativeBinding.Tool/Program.cs`.

Added: `src/NativeBinding.Tool/Build/Pipeline.Group.cs`, `src/NativeBinding.Tool/Integration/Resolver.Groups.cs`,
`src/NativeBinding.Tool/Integration/SharedDependencies.cs`, `tests/NativeBinding.Tool.Tests/SharedDependenciesTests.cs`,
`tests/declared/SharedDepsApp/{SharedDepsApp.csproj,Main.cs}`, `tests/fixtures/SharedDeps/{SharedCore,FeatureA,FeatureB,FeatureC}/…`
(Package.swift and sources; SharedCore also `Resources/shared-core.txt`).

`verification/summary.*` are left as they were: the P5 run was a partial one (`--only shareddeps`).
