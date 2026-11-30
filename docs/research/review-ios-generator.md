# Review: iOS generator and MSBuild integration

Scope: `src/NativeBinding.Tool` (without `Android/`), `src/NativeBinding.Build`, generated output under
`.work/libs/<Id>/out` (Rules, Mantis, Alamofire, Kingfisher, Lottie, AppsFlyer, Amplitude, Adyen, KeychainAccess
cache entry), `tests/`, `scripts/verify.py`, `scripts/check_entry_points.py`. Reviewed 2026-11-27, read-only; experiments
ran in a scratch directory outside the repository.

How each finding was established:
- **experiment**: reproduced with a small program or by inspecting a built artifact;
- **generated output**: visible in the generated code or report of a real library;
- **reading**: follows from the code, not reproduced;
- **suspect**: plausible, not confirmed.

Fix size: S (hours), M (a day or two), L (a design change).

## A. Defects that break other people's apps

### A1. A released .NET delegate crashes the app (critical)
`src/NativeBinding.Tool/Generation/Generator.Emit.cs:800, 850, 870, 904`;
`Generator.Members.cs:519-536`.

For a `weak var delegate: P?`, the setter wraps the .NET object in an adapter that holds it weakly. The setter also
keeps the adapter alive with `objc_setAssociatedObject(..., RETAIN)`. The library's weak reference therefore never
becomes nil. Once the .NET object is collected, every non-void requirement hits
`fatalError("NativeBinding: the .NET object implementing this protocol was released")`. That includes requirements
with an optional result, such as Mantis `getClockwiseRotationIcon() -> UIImage?`.

In Swift or Objective-C, the library would see a nil delegate and take its fallback path. In .NET the pattern is
common: `cropVC.Delegate = new MyDelegate();` with `ArgumentSemantic.Weak` and no other managed reference.

Concrete case: Mantis `CropViewController.delegate` (generated with `weak: true`), followed by a call to
`isUndoSupported`.

- **How established**: experiment. A copy of the generated adapter shape crashes with exactly that message, while plain
  Swift returns the library fallback.
- **Fix**: M. Do not retain the adapter beyond the target's lifetime, for example by attaching it to the .NET object
  rather than the owner, or clear the library property when the target is gone. Return nil, or a documented default,
  instead of trapping.

### A2. Every Swift dependency is compiled in the Debug configuration, also for Release and App Store builds (high)
`src/NativeBinding.Tool/Build/Pipeline.cs:310` (`-configuration Debug`), `Pipeline.cs:271` (binding `-c Debug`).

The cache key has no configuration either. A Release app therefore ships `-Onone` Swift code with `DEBUG` defined.
Libraries that branch on `#if DEBUG` (verbose logging, sandbox endpoints, debug-only assertions or UI) behave as in
development in production builds. Code size and speed are those of an unoptimized build: the RevenueCat simulator
xcframework alone is 60 MB.

- **How established**: reading.
- **Fix**: S–M. Build Release, or follow the app's Configuration and add it to the key.

### A3. Transitive package versions float under a key that claims to be exact (high: determinism and cache)
`Pipeline.cs:110-113`, `Integration/CacheKey.cs:35-41`, `Integration/Resolver.cs:158-165`.

Only the root package is pinned (`exact:`). Its dependencies resolve to whatever their ranges allow on the day of the
build, and the resolved `Package.resolved` is neither an input nor part of the key. Examples from the corpus:
- Amplitude 1.20.1 resolved `amplitudecore-swift` 1.6.1;
- Auth0 3.3.1 resolved `jwtdecode.swift` 4.0.0 and `simplekeychain` 1.3.0;
- Firebase resolved 13 packages.

When a dependency publishes a new minor version, two machines (or CI and a laptop) produce different bindings under
the same key. A cached entry also hides the change on one machine while a fresh machine fails or behaves differently.
A moved git tag has the same effect on the root package.

- **How established**: reading, plus the `Package.resolved` files under `out/wrapper`.
- **Fix**: M. Make resolution reproducible, for example with a lock file next to the project that is an input to the
  key. At minimum, record the resolved pins (with revisions) in `report.json` and `key.txt`.

### A4. Two declared packages that share a dependency each embed a private copy of it (high)
`Pipeline.cs:741` (wrapper `type: .dynamic`; the library products are linked statically into it).

`NBKingfisher.framework` exports 8,587 Kingfisher symbols (`nm -gU`). If an app declares, for example, FirebaseAuth
and FirebaseMessaging as separate items, or Stripe plus another package that uses one of its dependencies, every
shared module (GoogleUtilities, gtm-session-fetcher, and so on) is present twice. The consequences:
- duplicate Objective-C classes ("implemented in both … one of the two will be used");
- two copies of each singleton;
- casts between objects from the two frameworks fail.

The same happens when the app already links a NuGet binding of the same SDK. Nothing detects or reports it, and the
declared-app tests only combine Mantis and KeychainAccess, which share nothing.

- **How established**: reading, plus `nm` on the built framework. The runtime collision was not run.
- **Fix**: L. Either one wrapper per app covering all declared packages, or the shared packages as separate dynamic
  frameworks, plus a check that fails when two entries contain the same module.

### A5. Collections cross the boundary unchecked, and bad content kills the process (high)
`Generation/Generator.cs:844-852` (arrays), `:877-882` (`[String: T]` becomes untyped `NSDictionary`),
`:1043-1045` (sets as `NSSet`).

The wrapper declares `[String: String]`, `[Int]` and similar types, so Swift force-bridges what Objective-C passes in.
Two results from the experiment:
- an `NSDictionary` holding an `NSNumber` value, passed to an `@objc` method taking `[String: String]`, ends with
  "Could not cast value of type '__NSCFNumber' to 'NSString'" (a crash);
- an `NSNumber[]` holding 2.5, passed as `[Int]`, ends with "Fatal error: Unable to bridge NSNumber to Int".

The C# surface gives no protection: dictionaries are untyped `NSDictionary`, and `NSNumber[]` accepts any number. This
is a crash where a .NET exception is expected, and it contradicts the checked-collection rule used for protocol
element types (`CheckedCollection`).

- **How established**: experiment.
- **Fix**: M. Generic `NSDictionary<NSString, X>` on the C# side, and checked conversion of `[Any]` / `[String: Any]`
  with an NSError for scalar and String elements (the same approach as `nbToSendable`).

### A6. Swift class hierarchies are flattened, so inherited API is unreachable (high, usability)
`Generator.Emit.cs:391-399` (`wrap` uses the static type), `:493` (every box has `NSObject` as its base type).

Alamofire's `DataRequest` box has no relation to the `Request` box in C#, and inherited members are not repeated. The
`DataRequest` that `Session.Request(...)` returns therefore has no `Cancel()`, `Resume()` or `Suspend()`, and it
cannot be passed where `Request` is expected. In the other direction, a `Request` handed out by a callback
(`AlamofireNotifications.RequestDidResume`) cannot be cast to `DataRequest`. `report.json` still counts
`Request.cancel()` as emitted, so the coverage numbers overstate what is usable.

- **How established**: generated output (`Alamofire/out/binding/ApiDefinition.cs`, `interface DataRequest`).
- **Fix**: M. Emit the box hierarchy along the Swift superclass chain (base box first), and make `wrap` return the box
  of the dynamic type.

### A7. A .NET implementation of an async requirement that completes twice crashes the app; one that never completes hangs the library (medium-high)
`Generator.Emit.cs:803-817`.

The adapter resumes a `CheckedContinuation` directly from the .NET completion block. A second call fails with
"SWIFT TASK CONTINUATION MISUSE … tried to resume its continuation more than once". If the block is never called, the
awaiting library task waits forever. `NB<Id>_Completion` (async closures) already guards against both cases: it takes
the body under a lock and completes with an error in `deinit`. Async protocol requirements do not use it.

- **How established**: experiment (double resume).
- **Fix**: S. Route requirement completions through the same take-once wrapper.

### A8. Adapter identity is new on every crossing: remove(listener) fails, and weakly stored listeners vanish (medium-high)
`Generator.Emit.cs:952-955`, `Generator.cs:697` (`nbIn_X(x, weak: false)` creates a new adapter each time).

`lib.add(listener)` followed by `lib.remove(listener)` hands the library two different objects, so the comparison with
`===` fails. The listener stays registered, keeps calling .NET and keeps the .NET object alive.

A library that stores a parameter weakly (observer tables, `NSHashTable.weakObjects`) holds the only reference to a
fresh adapter, which is deallocated immediately, so the listener is silently never called. Only properties get the
associated-object treatment.

- **How established**: reading.
- **Fix**: S–M. Keep one adapter per .NET object, for example in a weak-keyed map or as an associated object on the
  .NET-side NSObject.

### A9. Changes to a struct property are silently lost on main-actor types only (medium-high)
`Generator.Members.cs:538` (`m.StructBox != null && settable && !mainActor`).

On ordinary owners a struct property returns a write-back box: `x.Config.Title = "a"` updates `x`. On `@MainActor`
owners the same expression returns a copy, and the assignment is lost. Examples:
- Mantis `CropViewController.config` (`NBMantis_Config(nbValue: self.config)`);
- Lottie `LottieAnimationView.configuration`;
- Stripe `AddressViewController.configuration`.

These are the typical UI configuration objects. The C# code compiles and reads naturally. Neither the report nor a
doc comment mentions the difference.

- **How established**: generated output.
- **Fix**: S–M. Provide write-back with `@MainActor` closures, or skip the property with a reason. At minimum, report
  it.

### A10. C# member names depend on declaration order, so a library update can silently rebind code (medium)
`Generator.Members.cs:156-168` (`CsMethodName` appends 2, 3, …), with argument labels ignored for non-protocol
owners.

Alamofire's `AlamofireNotifications` gets `Request(...)`, `Request2(...)` and `Request3(...)` for
`request(_:didResumeTask:)`, `request(_:didSuspendTask:)` and `request(_:didCancelTask:)`, all with the same C#
signature. `HTTPHeader.Authorization2(string)` is a second example. If a library version inserts an overload earlier
in the file, existing C# code still compiles but calls a different Swift method.

- **How established**: generated output.
- **Fix**: S–M. Derive the name from the argument labels (`RequestDidSuspendTask`), as `ProtocolMethodName` already
  does for protocols.

### A11. `[Async]` is guessed for any trailing single-argument callback, and a second callback crashes (medium)
`Generator.Members.cs:373-374, 381-388`.

`IsAsyncableBlock` accepts any `Action` or `Action<T>` as the last parameter of a void method. bgen implements the
`…Async` variant with `tcs.SetResult` (seen in `Adyen/out/binding/obj/.../AddressLookupProvider.g.cs`). When the
library calls the closure a second time, `SetResult` throws `InvalidOperationException` inside a native callback.
Examples:
- Amplitude `Apply(Action<Plugin>)`: `apply(closure:)` calls the closure once per plugin, so `ApplyAsync()` crashes
  when there is more than one plugin;
- AppsFlyer `RegisterSessionReadyListener(Action)`.

- **How established**: reading, plus the bgen output.
- **Fix**: S. Restrict `[Async]` to closures that look like completions (named completion/handler with an NSError, or
  `@escaping` only once per call), or drop the guess.

### A12. Default implementations of optional requirements are bypassed (medium, behaves differently from Swift)
`Generator.Emit.cs:763-764, 864-867`.

A void requirement with a default in a protocol extension becomes `optional` in the `@objc` protocol. The adapter
then implements it as `nbTarget?.nb_x?(...)`. When the .NET class does not override it, the library's default
implementation is never called, because the adapter's no-op replaces it. The report counts it as emitted without
comment.

- **How established**: reading.
- **Fix**: M. Forward to the extension default when the selector is not implemented (for example via a helper type that
  only inherits the default). Otherwise mark these members in the report.

## B. Cache, determinism and build integration

### B1. A cache entry with a missing framework counts as complete, so the app builds and then fails at launch (medium)
`Integration/Resolver.cs:223-227`.

`IsComplete` checks only `lib/<Id>.Binding.dll` and `key.txt`. The default location `~/Library/Caches/NativeBinding` is
purgeable by the system and by cleaner tools. If `<Id>.Binding.resources.zip` or an extra xcframework disappears, the
build succeeds and dyld fails at launch (`Library not loaded: @rpath/NB<Id>.framework`).

- **How established**: reading.
- **Fix**: S. Write a manifest of the entry's files with their hashes, and verify it before reporting a hit.

### B2. Cached binding assemblies contain an absolute path with the user name and a process id (medium)
`Pipeline.cs:629-647`: the binding csproj sets no `DebugType`, `PathMap` or `Deterministic` settings.

`strings` on `nbcache/v1/KeychainAccess-…/lib/KeychainAccess.Binding.dll` shows
`<home>/…/nbcache/v1/tmp/KeychainAccess-<hash>-64338/out/binding/obj/…/KeychainAccess.Binding.pdb`. The
consequences:
- the same key gives different bytes on every generation (the pid changes);
- the developer's home path ends up in the assembly shipped inside the app;
- the PDB it names is deleted.

The Swift framework slice was clean.

- **How established**: experiment (`strings` on the cache entry).
- **Fix**: S. Add `DebugType=none` (or embedded) and `PathMap`/`Deterministic` to the generated csproj.

### B3. Local packages with relative path dependencies fail to build, and those dependencies are not in the key (medium)
`Pipeline.cs:101-108`, `Integration/CacheKey.cs:58-88`.

The package is copied to `work/src/<name>`, so `.package(path: "../Shared")` no longer resolves. `OfDirectory` hashes
only the declared directory, so edits to a sibling package never invalidate the entry. Remote dependencies of a local
package float as in A3.

- **How established**: reading.
- **Fix**: M. Build in place (DerivedData elsewhere) or copy the closure of path dependencies, and hash all of them.

### B4. When the iOS reference assembly is not found, a hardcoded path on this Mac is used without notice (medium)
- `NativeBinding.Build.targets:24` builds the reference-assembly path from private SDK properties (`_XamarinPackSuffix`,
  `_PackageVersion`, `_XamarinDotNetVersion`).
- `Program.cs:109` silently drops the path when the file does not exist.
- `Platform/PlatformTypes.cs:124` then falls back to `/usr/local/share/dotnet/packs/Microsoft.iOS.Ref.net10.0_26.4`.

Effects:
- on another machine or SDK layout (for example `~/.dotnet`, or a renamed private property), generation fails with
  "set NB_MICROSOFT_IOS_DLL";
- where the fallback path exists with a different version, name lookups use other metadata than the key's `iosPack`
  says;
- `OrderBy(...).First()` picks the lexicographically smallest version.

- **How established**: reading.
- **Fix**: S. Make a missing `--ios-ref` an error (NB1000 with the expected path), and remove the developer-machine
  fallback from the shipped tool.

### B5. Design-time and real builds share one state directory (low-medium, suspect)
`Integration/Resolver.cs:120-125, 166-168`.

Each run truncates `references.txt`, `messages.txt` and `errors.txt` and deletes `state/<Id>`. IDEs run design-time
builds while a real build is still generating, which can take minutes. A design-time run that finishes between the
real run writing `references.txt` and MSBuild reading it leaves the real build without the reference. It can also
delete the failure log path the NB1001 message points to.

- **How established**: suspect, not reproduced.
- **Fix**: S. Use a separate state subdirectory for `--lookup-only`, or write the files atomically.

### B6. Smaller integration issues
All established by reading.

- **Stale results** (`NativeBinding.Build.targets:36-51`): when `nbtool` cannot start (wrong `NativeBindingDotnet`),
  `errors.txt` and `references.txt` from the previous run are read. The user then sees old errors. Fix: S.
- **Unescaped values in the shell command and the manifest** (`targets:27`, `Pipeline.cs:110-113`): Exec runs through
  `/bin/sh` inside double quotes, so a project directory or local path containing `$`, a backtick or `"` is expanded or
  breaks. Item values (URL, products) are pasted into `Package.swift` unescaped. The developer controls these values,
  so this is robustness, not security. Fix: S.
- **No incremental check or negative cache**: the target has no Inputs/Outputs, so every build and design-time build
  starts `dotnet nbtool.dll` and re-hashes local packages. A package that fails deterministically, such as one that
  needs a plugin trust decision, reruns minutes of xcodebuild on every build. Fix: M.
- **No warning for other Apple platforms**: Mac Catalyst and other Apple target frameworks of a MAUI app silently get
  no binding. A warning would explain the CS0246 errors in shared `#if IOS || MACCATALYST` code. Fix: S.
- **Unbounded cache growth**: every Xcode, SDK or tool update adds new entries (StreamChat and RevenueCat are about
  50–60 MB each, plus copies of `wrapper/` and `logs/`). Nothing is ever evicted. Fix: M.

## C. Design limitations users must be told about

These are documented nowhere a C# user would look, and the generated C# has no XML documentation at all (0 `///`
lines in every ApiDefinition).

- **Managed exceptions thrown from C# callbacks** (closures, adapter methods) unwind through Swift frames and end the
  process. Swift has no unwinding.
- **Completions of async methods arrive on a Swift cooperative-pool thread** (`Generator.Members.cs:436`,
  `Task { … }`). Cancellation is not possible: there is no `CancellationToken` and no `Task` handle.
- **`@MainActor` members can be called from any thread.** The wrapper is compiled in Swift 5 mode, so there is no
  runtime isolation check, and the C# surface does not mark them.
- **Error values lose their detail.** `(Result<T, AFError>)` and typed errors are converted with `as NSError`. A
  non-`CustomNSError` error becomes "Alamofire.AFError error 9" with an empty userInfo.
- **Nullable scalars truncate silently.** `Int?`, `UInt8?` and similar types go through `NSNumber.intValue` /
  `uint8Value` (`Generator.cs:815-824`): 2.5 becomes 2 and 300 becomes 44 without an error. Arrays of the same type
  crash instead (A5).
- **arm64 only.** NB1003 for x64 simulators, and universal or multi-RID simulator builds, fails closed.
- **Generated enums trap on unknown cases.** A non-exhaustive (resilient) enum maps unknown cases with
  `@unknown default: fatalError` (`Generator.Emit.cs:522`). This is only reachable with library evolution, but it is a
  trap rather than an error value.
- **Class libraries that declare a package.** The reference is added inside the library's build only. The behaviour for
  an app that references such a library through `ProjectReference`, or consumes it as a NuGet package, is untested
  (the MultiTarget check stops at the library's own output). This is suspect, not reproduced.

## D. Tests and verification that prove less than they claim

- **The `scripts/verify.py` exit code ignores most of the run** (`verify.py:842-852`). It fails only on unit tests, the
  ToyLib P0 and the declared-app step. Not counted:
  - a corpus library that no longer generates;
  - a runtime app that fails (Mantis, Nuke and others);
  - a drop in entry points (`check_entry_points.py` always exits 0, "a measurement, not a gate").

  So "verify passed" says nothing about the corpus. Fix: S.
- **`is_full` can count a shortened signature as full** (`check_entry_points.py:23-29`). When `fullSignature` is
  absent, the selector colon count includes the added `error:` or `completion:` piece, so a shortened variant of a
  throwing or async member can pass a `"full": true` pattern. Fix: S.
- **The determinism test** (`tests/NativeBinding.Tool.Tests/GoldenTests.cs:44-64`) runs in one process and hashes only
  WrapperSwift and ApiDefinition, not StructsAndEnums. I re-ran `emit` in separate processes for StreamChat, Stripe and
  Rules: the outputs were byte-identical, so the generator itself is deterministic. The non-determinism is in the
  pipeline: floating dependencies (A3) and the binding assembly (B2). No test covers either.
- **No test covers the runtime traps above**: a released weak delegate, double or missing completion, wrong collection
  content, listener add/remove identity, main-actor struct write-back, two declared packages with a shared dependency,
  a partial cache entry, design-time and real builds concurrently, or a library project consumed by an app.
- **The "emitted" coverage counts members that a C# user cannot reach**: inherited members (A6), and defaults that are
  bypassed (A12).

## E. Style and C# surface (low)

- No XML documentation, although the symbol graphs carry the doc comments.
- `CS0108` and `CS0114` are suppressed in the binding csproj (`Pipeline.cs:639`). Hidden members are never surfaced to
  the generator.
- Default namespaces derived from URLs are awkward (`stripe-ios-spm` becomes `StripeIosSpmBinding`).
- Untyped `NSDictionary`, `NSSet` and `NSObject[]` appear in many signatures (RevenueCat has 51 `NSDictionary`), and
  scalars inside throwing calls become `NSNumber`. This compiles, but the intent is not visible.

## What I found sound

- **Generator determinism**: repeated `emit` in separate processes gives byte-identical output on three large API sets.
  No unordered collections reach the output.
- **ProcessRunner**: uses `ArgumentList` (no shell inside the tool), removes `MSBUILD*` and `DOTNET_HOST_PATH` from the
  environment, and kills the process tree on timeout or stall.
- **Cache publishing**: an exclusive `flock` per key, staging in `tmp/<key>-<pid>`, a single `Directory.Move`, and a
  re-check after acquiring the lock. Failures are not cached. The key canonicalizes product order and the
  deployment-target spelling.
- **Fail-closed checks that work**: no modules found, the digester failing to load a module, plugin or macro trust,
  enums with non-public cases, the C# fallback refusing to change the Swift wrapper.
- **Object handling**: class-box identity through a weak NSMapTable under a lock. `NB<Id>_Completion` (take-once,
  `deinit` error). `nbToSendable` and `nbCheckedCast`, which check values before the library is called.
- **Unit tests**: all 115 pass on a scratch copy.

## Not covered by this review

- `Generator.ObjcProtocols.cs` and `Pipeline.Modules.cs` (clang and binary module discovery, `-ObjC`, resource
  carrying) were only skimmed.
- `ApiReader` declaration-fragment parsing edge cases and `PlatformTypes` were not reviewed in depth.
- bgen-level behaviour beyond the async wrapper was not examined.
- Nothing was run on a simulator, and no app was built.
- The Android code was out of scope.
