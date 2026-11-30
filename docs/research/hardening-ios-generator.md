# Hardening of the iOS generator (generator-level findings of the review)

Date: 2026-11-27. Scope: the generator-level findings of `docs/review-ios-generator.md` (A1, A5–A12, the traps of
section C, the "no test covers the runtime traps" and "emitted counts unreachable members" points of section D, and
section E). The build and cache layer (A2–A4, B1–B6: `src/NativeBinding.Tool/Build/`, `Integration/`,
`src/NativeBinding.Build/`) belongs to other work and was not touched.

The work was done in an isolated copy of the repository; the changes are delivered as a patch
(`hardening.patch`, made with `diff -ruN` against an untouched copy; it leaves out the copy's own simulator settings in
`CLAUDE.md` / `scripts/verify.py` and the `verification/` output of the copy's runs). Nothing was committed.

Every rule below has a unit test (`tests/NativeBinding.Tool.Tests/RulesTests.cs`, `HardeningTests.cs`,
`MappingTests.cs`) and, except where stated, a runtime check in `tests/apps/RulesApp` on the fixture
`tests/fixtures/RulesPkg` (new file `Sources/Rules/Hardening.swift`) that fails on the unchanged generator (a trap, a
wrong value, or a C# name that does not exist). Golden files were regenerated with `UPDATE_GOLDEN=1`; the determinism
test is unchanged and passes. Not checked at run time, only by unit tests and by compiling the corpus: an unknown case
coming *out* of a library (needs a library built with library evolution or a misbehaving Objective-C library), and the
`nbReleased` window (a race).

## Results

| | Before (baseline in the copy, and `verification/summary.md` of 12:38) | After (`scripts/verify.sh --coreclr`, 16:38–16:57) |
|---|---|---|
| Unit tests | 115 passed | 132 passed (17 new; existing assertions on changed output rewritten to the new output, none removed) |
| RulesApp runtime checks | 39 | 73 (all PASS) |
| ObjcApp runtime checks | 21 | 22 (all PASS) |
| Other runtime apps (Toy, Keychain, Mixpanel, Auth0, Mantis, FloatingPanel, WhatsNew, Stripe) | PASS | PASS (apps updated for renamed members, see below) |
| P3 (toy on CoreCLR, .NET 11 preview 4) | PASS | PASS |
| P4 (declared packages) | PASS | PASS |
| Corpus libraries whose binding compiles | 16 | 16 |
| Members / emitted / partially / skipped / dropped | 11688 / 9758 / 167 / 1924 / 6 | 11688 / 9758 / 168 / 1924 / 6 |
| Entry points | 103 / 104 | 103 / 104 (Kingfisher 5/6, unchanged) |

The one change in the counts: Lottie `GradientValueProvider.init(block:locations:)` is now bound only as
`init(block:)` (partially), because its `locations` parameter is a closure returning `[Double]` from .NET, whose result
would need a checked conversion that a closure cannot report (rule "closure returning a checked collection"). Before,
an NSNumber in that array that is not exactly a Double ended the process in Swift's bridging.

The `--sdks` step (Google Maps, AppsFlyer, OneSignal, Firebase) was not run: the changes for Objective-C `NS_ENUM`s
(section 11) and typed dictionaries are therefore verified on the ObjcKit / BinKit fixtures only, not on the SDKs.

A1 was also reproduced before the change on the simulator, with the unchanged generator (section 2).


## 1. Traps in generated code

### Inventory

Every construct the generator could emit that ends the process, before and after:

| Site | Before | After |
|---|---|---|
| Adapter, released .NET target, requirement with an optional result | `fatalError` | returns `nil` (the library sees "no answer", as with a nil delegate) |
| Adapter, released target, throwing requirement (sync or async) | `fatalError` | throws `NSError` (domain NativeBinding, code 5) |
| Adapter, released target, async void requirement | `fatalError` | returns |
| Adapter, released target, void requirement | no-op | no-op (unchanged) |
| Adapter, released target, non-optional result (sync, async non-throwing, property getter) | `fatalError` | `nbReleased(...)`: the one remaining trap, see below |
| `@unknown default` of a non-exhaustive enum (NS_ENUM, resilient Swift enum) | `fatalError("unknown enum case")` | an `Unknown` case (`_nbUnknown` / C# `NBUnknown`) |
| `switch` over a non-exhaustive payload enum (`Kind`) | no `@unknown default`: implicit trap on an unknown case | `@unknown default: return ._nbUnknown` |
| Async requirement completed twice by .NET | `CheckedContinuation` misuse trap | ignored (take-once holder) |
| `[Async]` C# variant of a trailing closure the library calls twice | `InvalidOperationException` in a native callback (process ends) | no `[Async]` unless the closure is a completion handler, which is guarded take-once |
| Swift bridging of `[Int]`, `[String: T]`, `Set<T>`, `[String: Any]` keys from what C# passed | implicit force bridge, traps on 2.5 / NSNumber value / non-string key | checked conversion, NSError (A5) |
| `nbToSendableDict`: `d[k]!` | force unwrap (safe, but a force unwrap) | iterates key/value pairs, no unwrap |

`try!`, `as!` and `unsafeBitCast` are not emitted anywhere (unit test `EveryTrapLeftInTheWrapperIsTheDocumentedOne`
checks all six fixtures for `fatalError(`, `try!`, `as!`, `unsafeBitCast`, `]!`, `)!`).

Constructs that look like traps but cannot fire, kept with the reason in the generated code:
- `nbOnMainGet`: `return r[0]` after `nbOnMain { r.append(body()) }`; `nbOnMain` runs its body synchronously exactly
  once, so the array has one element.
- `MainActor.assumeIsolated` in `nbOnMain`: called only when `Thread.isMainThread`, or inside `DispatchQueue.main.sync`.
- The `wrap` of a subclass box ends with `return Sub(nbInner: v)` after `if let b = Root.wrap(v) as? Sub`; the root's
  `wrap` returns the box of `v`'s class or of a subclass of it, so the fallback is not reached (and it would create a
  correct box, not trap).

### The remaining trap: `nbReleased`

It is reached only when **all** of these hold: the protocol adapter is held weakly by the library (a `weak`/`unowned`
property), the requirement returns a non-optional value without `throws`, and the library calls it in the instant the
.NET object is being deallocated. With the new ownership rule (A1) the adapter is an associated object of the .NET
object, so it is released together with that object; the window is the time between the start of the .NET object's
`dealloc` (from then on its weak references read `nil`) and the removal of its associated objects a few instructions
later in the same `objc_destructInstance` call. A call on the same thread cannot land there; another thread can, if the
library calls its delegate from a background thread at the same instant .NET releases the object. There is no value to
return (a fabricated default would silently differ from Swift), so the generator calls `nbReleased`, which stops with a
message naming the requirement. Every other released-target case answers without a trap.

## 2. A1 — a released .NET delegate crashed on the next non-void callback

**Fixed.**

Ownership rule (generated `nbIn_P`):
- **Weak or unowned library reference** (a `weak var delegate: P?` set from C#): the adapter is an associated object
  of the .NET object (one per .NET object and protocol) and holds the .NET object weakly. It lives exactly as long as
  the .NET object; when that object is released the adapter goes with it and the library's weak reference becomes nil.
  This is Swift's weak-delegate semantics: the library takes its fallback path. No retain cycle: .NET object →
  adapter (strong) → .NET object (weak); the owner holds the adapter weakly.
- **Strong library reference** (parameters, strong properties): the adapter holds the .NET object strongly, as before
  (`new Consumer(new MySource())` must keep working).

Why not the alternatives:
- Keeping the adapter alive from the owner (the old code) is what produced the trap: the library's weak reference
  never became nil.
- Letting the adapter hold the .NET object strongly and tying it to the owner would keep the delegate alive as long as
  the owner, but creates the classic cycle (a view controller that is the delegate of a view it owns: VC → view →
  adapter → VC), which .NET cannot collect because the native retain makes the managed object a strong toggle reference.
- How long the .NET object lives is unchanged from the .NET side: bgen keeps the value of an
  `ArgumentSemantic.Weak` property in a backing field of the owner's C# object (`__mt_Advisor_var` plus `MarkDirty()`,
  seen in the generated `Desk.g.cs`), so a delegate assigned in C# lives at least as long as the owner's C# object, as
  for every Microsoft binding of an Objective-C weak delegate. The trap appeared when that C# object went away (a box
  whose library object is kept by the library) and the .NET delegate was collected.

Proof on the simulator (`NativeBinding-Parallel-2`):
- Before (the unchanged generator on the new fixture, minimal app `A1App` that assigns `Desk.shared.advisor` from a
  method, drops every C# reference, forces six rounds of `GC.Collect` / `WaitForPendingFinalizers` with turns of the
  main loop, and calls `Desk.shared.ask`):
  ```
  CHECK weak delegate implemented in C# answers while alive PASS
  CHECK the .NET delegate was collected (forced GC) PASS
  LOG NBRules/Wrapper.swift:22: Fatal error: NativeBinding: the .NET object implementing this protocol was released
  result: FAIL app exited without NBTEST DONE
  ```
- After (`RulesApp`, same steps): `A1 weak delegate held by .NET answers after a forced GC` PASS,
  `A1 the released .NET delegate was collected (forced GC)` PASS, `A1 released weak delegate: the library sees nil, no
  trap` PASS (`no advisor`).

Generated output change: the `objc_setAssociatedObject(owner, nbKey_x, …)` lines and `nbKey_x` statics of protocol
properties are gone; `nbIn_P` keeps the per-object adapters; `fatalError` lines of adapters are replaced as in the
table above.

## 3. A5 — collections crossing the boundary unchecked

**Fixed**, with one documented boundary.

- `[scalar]` (`[Int]`, `[Bool]`, `[Double]`, …): the wrapper takes `[Any]` and converts every element; integers and
  `Bool` exactly (Swift's NSNumber bridging: 2.5 is not an `Int`), floating point by value. C# type unchanged
  (`NSNumber[]`); the member gains `out NSError` (a throwing member with a scalar result returns `NSNumber`, the
  existing rule for throwing functions).
- `[String: T]` / `[AnyHashable: T]`: the wrapper takes `[AnyHashable: Any]` and checks every key (String) and value.
  C# type is now `NSDictionary<NSString, V>` (or `NSDictionary<NSObject, V>`), with `V` = `NSNumber`, `NSString`, or
  the Foundation / UIKit class; types of the binding itself (boxes, protocol interfaces) cannot be generic arguments in
  an API definition (bgen: CS0311), so their dictionaries use `NSObject` and are checked by the wrapper.
- `Set<T>`: the wrapper takes the `NSSet` and converts every element; C# `NSSet<T>`. (`Set<AnyHashable>` was tried
  first and failed on the simulator: `AnyHashable` turns an NSNumber into `Int64`, which no longer converts to `Int`.)
- Collections of protocol existentials and of `any Sendable` (already checked) now also check dictionary keys (a
  non-string key used to trap in the `[String: Any]` bridge) and are typed `NSDictionary<NSString, NSObject>`.
- A settable property whose conversion can fail used to lose its setter. It is now read-only plus a checked setter
  method `bool SetX (T value, out NSError error)` (also for the existing `any Sendable` properties, e.g. Alamofire
  parameters).
- Failable initializers whose arguments are checked become factories with an explicit `NSError` out-parameter
  (`nil` + no error = the initializer failed; found on Auth0 `ActClaim(json:)`).

Boundary: arrays of objects keep their typed C# arrays (`string[]`, `UIView[]`, `Box[]`) unchecked. C#'s type
system fixes the element class; the remaining hole is a `null` element (bgen turns it into `NSNull`), which is the
same contract as Microsoft's bindings of `NSArray<T>` parameters and is flagged by nullable analysis. Checking them
would put `out NSError` on every array-taking member of the corpus.

Fail closed: a protocol requirement that needs a checked conversion of a value coming from .NET (a returned
dictionary, or a parameter the proxy hands to the library) cannot report a failed check, so the protocol gets no
.NET adapter (it stays usable for library values). This was already the rule for existential and `Sendable`
collections; it now also covers dictionaries, scalar arrays and sets (fixture `Shapes.Plain`). Corpus effect: see
"Coverage" below.

Runtime evidence (`RulesApp`): `[Int]` holding 2.5 → error `element[1]: … is not Int` (was "Unable to bridge
NSNumber to Int"); `[String: String]` holding an NSNumber → error (was "Could not cast value of type
'__NSCFNumber' to 'NSString'"); `Set<String>` holding an NSNumber → error; checked setter rejects 0.5 for `[String:
Int]` and leaves the value; non-string key in a Sendable dictionary → error.

## 4. A7 — async requirement implemented in C#: double completion, no completion

**Fixed** for both throwing and non-throwing requirements; the "never completes" case is fixed for throwing ones.

The adapter hands the continuation to a take-once holder (`NBResume` / `NBResumeThrowing`): a second completion is
ignored. For a throwing requirement, a completion block that .NET releases without calling resumes with an NSError
(code 3) when the holder is deinitialized. A non-throwing async requirement cannot report that; it waits, which is
what Swift does when an implementation never resumes (Swift logs "leaked its continuation"). Runtime:
`A7 async requirement completed twice: the first value wins, no trap` PASS; `A7 completion released without a
call: an error, no hang` PASS (after forced GCs).

## 5. A11 — `[Async]` guessed for any trailing callback

**Fixed.** `[Async]` is emitted only for (a) Swift `async` functions (completed exactly once by construction) and
(b) a trailing `@escaping` closure whose label or parameter name is `completion` or `completionHandler` (the Swift API
guidelines' name for a once-called callback). In case (b) the closure is wrapped in `nbOnce0/1/2`, so a library that
calls it again does not reach bgen's `SetResult` a second time (which threw inside a native callback). Other trailing
closures (`each(_:body:)`, Amplitude `apply(closure:)`, handlers, observers) keep only the callback form.
Runtime: `EachAsync` does not exist; `LoadTwiceAsync` returns the first value, no crash.

Effect on the C# surface: `XAsync` methods disappear for trailing closures not named completion / completionHandler.

## 6. A12 — default implementations of optional requirements bypassed

**Fixed.** When the .NET class does not implement an optional (defaulted) void requirement, the adapter calls the
protocol extension's default through a generated `P_Defaults` class that conforms to the protocol, forwards every
other requirement to the adapter and inherits the defaults. Defaults from constrained extensions (`where Self:
UIView`, Kingfisher `Placeholder`) do not apply to an adapter; such requirements are no longer optional (the .NET class
must implement them), which is what a Swift conforming type that is not a UIView would face.

Limits (documented): inside the default implementation `self` is the `_Defaults` helper, not the adapter, so a default
that compares or stores `self` sees another object; a default that calls another optional requirement gets that
requirement's default even if .NET implements it. Runtime: `A12 the protocol extension's default runs when .NET does
not implement the requirement` PASS.

## 7. A8 — adapter identity

**Partly fixed.**
- Fixed: one adapter per .NET object for strong references (a weak-keyed `NSMapTable` per protocol), so
  `add(x)` / `remove(x)` hand the library the same object while the library holds it. Runtime: `A8 remove(x) after
  add(x) removes it` PASS.
- Fixed with A1: one adapter per .NET object for weak references (associated object), so a .NET object assigned to two
  weak properties is one object for the library.
- **Not fixed (rejected as stated)**: "weakly held listeners survive as long as the .NET object does" for objects passed
  as *parameters* that the library stores weakly (`NSHashTable.weakObjects`). For that, the adapter would have to live
  as long as the .NET object (the .NET object must hold it), while a library that stores the parameter strongly must
  keep the .NET object alive (the adapter must hold it): together that is a reference cycle no runtime can collect. The
  adapter cannot learn which kind of reference the library takes. Strong storage is the common case and the C# idiom
  (`new Consumer(new MySource())`), so parameters keep the strong rule. A library that stores a parameter weakly still
  sees it vanish. The sound fix is a design change: generate, instead of an `@objc` protocol plus adapter, an `@objc`
  base class in the wrapper that conforms to the library protocol and that .NET subclasses; then the .NET object *is*
  the conforming object and every ownership question is the library's own. Also: one .NET object used both as a weak
  delegate and as a strong parameter reaches the library as two adapters.

## 8. A9 — struct property writes lost on main-actor owners

**Fixed.** A settable struct property of a `@MainActor` type now returns a write-back box like on other owners; its
reads and writes run on the main actor (`nbOnMain`: directly on the main thread, otherwise a synchronous
`DispatchQueue.main.sync` hop). Runtime: `panel.Style.Title = "x"` changes the panel; a write from `Task.Run` also
arrives. Caveat (documented in the generated helper): a write from a background thread while the main thread is blocked
waiting for that background thread deadlocks, as any synchronous hop to the main thread would.

## 9. A10 — C# names depending on declaration order

**Fixed.** C# member names are no longer chosen while members are generated; every name is a placeholder resolved per
type once all members are known (`ResolveNames`):
- a property keeps its name (a static property sharing an instance property's name gets `Static`);
- a method keeps its name unless another method of the type has the same name and the same C# parameter types, or a
  property has that name; then **every** member of that group is named with its argument labels (`route(_:didStart:)`
  → `RouteDidStart`, `request(_:didResumeTask:)` → `RequestDidResumeTask`; unlabeled: the parameter names; still equal:
  the Swift parameter types, `SetPropertyValueArrayOfInt`); a numeric suffix ordered by USR is the last resort;
- initializers that share C# parameter types: none of them is the C# constructor; all become factories named by their
  labels (`Ticket.CreateWithToken`, `Ticket.CreateWithSecret`).

Properties: deterministic (unit test with every member list reversed gives the same names and signatures);
collision-free; and when a library adds an overload that collides, the existing member is renamed (a compile error in
the app) instead of the old name silently moving to the new overload (unit test `AnAddedCollidingOverloadRenames…`).
Changed names: see "Changes in C# names".

## 10. A6 — flattened class hierarchies

**Fixed.** The box of a Swift class derives from the box of its nearest library superclass that has a box (Swift
`public class NBX_Sub: NBX_Base`, C# `[BaseType (typeof (Base))]`); the root box's `wrap` returns the box of the
object's dynamic type (deepest subclass first), shared box table at the root. A subclass box takes over its base's
Objective-C selectors (so its own members do not collide) except initializers, which keep their selector when they
override the base's. Runtime: inherited `Describe()` / `Area()` on a `Square`; a `Square` passed where `Shape` is
expected; `MakeShape(true)` arrives as `Square`; subclass default initializer.
Report: inherited members of a library class are now reachable from every box below it, so counting them as emitted is
correct; members of skipped ancestors were and remain "parent type skipped".

## 11. Non-exhaustive enums (section C) — superseded in round 2 (see below)

**Fixed** (see the trap table). A value the binding does not know arrives as `NBUnknown`
(`-9223372036854775808`). It has no library value, so handing a value of such an enum back to the library is checked:
methods taking it get `out NSError`, settable properties become read-only plus `SetX(value, out NSError)`.
Cost: this applies to every Objective-C `NS_ENUM` (they are always non-exhaustive in Swift), i.e. to the ObjcKit fixture
and to the four vendor SDKs, whose enum parameters and properties change shape (not compiled in this run: `--sdks`
was not run). Swift packages built from source have only exhaustive enums and are unaffected. A cheaper form for
`NS_ENUM`s would pass raw values (lossless, no check), but needs the case values from the headers, which the API dumps
do not carry.

## 12. Not done

- E (C# surface): parameter names (`arg0` appears only without symbol-graph parameters), XML documentation from Swift
  doc comments, nullability: not done (time). XML documentation also needs checking whether bgen copies comments from
  the API definition into its output at all.
- Section C, nullable scalars (`Int?` through `NSNumber.intValue`, 2.5 → 2): not changed; making them checked adds
  `out NSError` to every member with an optional scalar parameter.
- A8 weakly stored parameters: rejected as stated above.

## Coverage

Member counts per library are unchanged against the baseline run (`verification/summary.md` of 12:38, which also
contained the SDKs): every corpus library has the same number of emitted, skipped and dropped members (table in the
results section). Entry points stay at 103 of 104 (Kingfisher 5/6, as before). Rules grows because the fixture grew.

What changed without changing the counts:
- Two protocols lose their .NET implementation (they stay usable for library values), because a requirement now
  needs a checked conversion of a value coming from .NET that a non-throwing requirement cannot report:
  Mixpanel `MixpanelFlags` (`getAllVariantsSync()` returns `[String: MixpanelFlagVariant]`) and StreamChat
  `VoiceRecordingDelegate` (`voiceRecording(_:addAttachmentFromLocation:duration:waveformData:)` takes `[Float]`; the
  proxy that hands a library object to .NET would have to convert it). Before, the adapter direction was safe and the
  proxy direction trapped on bad content. Alternative if the owner prefers implementability: keep the adapter and
  let the proxy skip a call whose arguments fail the check (silent) — not done.
- Shapes fixture `Plain` (unit tests only) likewise.
- Members whose parameters became checked keep their status but gain `out NSError` (and an `:error:` selector piece).

How the counts were compared: per library from the verify summaries; per member by emitting the same API dumps
with the unchanged tool (`nbtool emit`) and comparing `report.json` (the only differences were the same compile-fallback
drops the baseline also had, and members that `emit` cannot know are skipped because their classes are not linked).


## Changes in C# names and signatures (corpus, against the unchanged generator on the same API dumps)

355 member names changed in the 15 corpus libraries, 47 signatures changed without a rename, and 22 selectors gained
`:error:` (counted as "selector not found" in the comparison; their C# methods gained `out NSError`). Full list:
`name-diff.txt` next to the patch. Kinds of change:

1. **Order-dependent suffixes replaced by labels (A10)**, e.g.
   - Alamofire `AlamofireNotifications.Request / Request2 / Request3` → `RequestDidResumeTask / RequestDidSuspendTask /
     RequestDidCancelTask`; `HTTPHeader.Authorization / Authorization2` → `AuthorizationBearerToken / AuthorizationValue`;
   - Lottie `LottieAnimationView.Play(…)` (progress) / `Play2(…)` (frames), both `(NFloat, NFloat)` →
     `PlayFromProgressToProgress…` / `PlayFromFrameToFrame…`; `Create(string)` (name) / `Create2(string)` (file path) →
     `CreateWithName…` / `CreateWithFilePath`;
   - Mantis `Angle.Create / Create2` → `CreateWithRadians / CreateWithDegrees`;
   - FloatingPanel `FloatingPanelLayoutAnchor.Create / Create2` → `CreateWithAbsoluteInsetEdgeReferenceGuide /
     CreateWithFractionalInsetEdgeReferenceGuide`;
   - WhatsNewKit `WhatsNewFeatureImage.Create(string)` → `CreateWithName` and `CreateWithSystemName`. The test app
     passed the SF Symbol name `"star.fill"` to `Create`, which was `init(name:)` (an asset name), not
     `init(systemName:)`: the kind of silent mismatch this rule removes.
2. **Constructors shared by two initializers become label-named factories**: KeychainAccess `new Keychain(service)` →
   `Keychain.CreateWithService(service)` (and `CreateWithAccessGroup`); Rules `Ticket`. Updated: `tests/apps/KeychainApp`,
   `tests/declared/DeclaredApp`, `MauiDeclaredApp`, `MultiTarget`.
3. **Dictionaries and sets typed** (`NSDictionary<NSString, V>`, `NSSet<T>`), scalar arrays and dictionaries/sets
   checked (`out NSError`), checked setters `SetX(value, out NSError)`. Updated: `tests/apps/MixpanelApp`
   (`NSDictionary<NSString, NSObject>.FromObjectsAndKeys`), `RulesApp`.
4. **`XAsync` removed** for trailing closures that are not completion handlers (A11).
5. **NS_ENUM parameters / properties** (ObjcKit, vendor SDKs): `out NSError` / `SetX` (section 11). Updated: `ObjcApp`.
6. **Box hierarchy**: subclass boxes derive from their base box in C# (more members reachable, nothing renamed).

Entry-point patterns (`verification/entry-points.json`) are Swift declaration paths; none was changed and all that
passed still pass.


## Changed and added files

Added: `tests/NativeBinding.Tool.Tests/HardeningTests.cs`, `tests/fixtures/RulesPkg/Sources/Rules/Hardening.swift`.
Changed:

- `src/NativeBinding.Tool/Generation/GenModel.cs`
- `src/NativeBinding.Tool/Generation/Generator.Emit.cs`
- `src/NativeBinding.Tool/Generation/Generator.Members.cs`
- `src/NativeBinding.Tool/Generation/Generator.ObjcProtocols.cs`
- `src/NativeBinding.Tool/Generation/Generator.cs`
- `tests/NativeBinding.Tool.Tests/Fixtures/Rules/Rules.api.json`
- `tests/NativeBinding.Tool.Tests/Fixtures/Rules/Rules.symbols.json`
- `tests/NativeBinding.Tool.Tests/Golden/Mini/Wrapper.swift`
- `tests/NativeBinding.Tool.Tests/Golden/ObjcKit/ApiDefinition.cs`
- `tests/NativeBinding.Tool.Tests/Golden/ObjcKit/StructsAndEnums.cs`
- `tests/NativeBinding.Tool.Tests/Golden/ObjcKit/Wrapper.swift`
- `tests/NativeBinding.Tool.Tests/Golden/Rules/ApiDefinition.cs`
- `tests/NativeBinding.Tool.Tests/Golden/Rules/Wrapper.swift`
- `tests/NativeBinding.Tool.Tests/Golden/Rules/report.txt`
- `tests/NativeBinding.Tool.Tests/Golden/Shapes/ApiDefinition.cs`
- `tests/NativeBinding.Tool.Tests/Golden/Shapes/Wrapper.swift`
- `tests/NativeBinding.Tool.Tests/Golden/Shapes/report.txt`
- `tests/NativeBinding.Tool.Tests/Golden/ToyLib/Wrapper.swift`
- `tests/NativeBinding.Tool.Tests/MappingTests.cs`
- `tests/NativeBinding.Tool.Tests/RulesTests.cs`
- `tests/apps/FloatingPanelApp/Main.cs`
- `tests/apps/KeychainApp/Main.cs`
- `tests/apps/MixpanelApp/Main.cs`
- `tests/apps/ObjcApp/Main.cs`
- `tests/apps/RulesApp/Main.cs`
- `tests/apps/WhatsNewApp/Main.cs`
- `tests/declared/DeclaredApp/Main.cs`
- `tests/declared/MauiDeclaredApp/Platforms/iOS/AppDelegate.cs`
- `tests/declared/MultiTarget/SecretStore.cs`

Evidence kept outside the repository (scratchpad of the session): the A1 before-run log, the verify logs of every pass, `name-diff.txt`, `hardening.patch`.

# Round 2 (2026-11-27, same copy)

Asked: undo the API cost of non-exhaustive enums, make the C# surface first-class (parameter names, XML documentation,
nullability, checked optional numbers), polish the naming rules, re-run `scripts/verify.sh --coreclr --sdks`.

## Results of round 2 (`scripts/verify.sh --coreclr --sdks`, 17:53–18:20, exit code 0)

| | Round 1 | Round 2 |
|---|---|---|
| Unit tests | 132 | 137, all pass |
| RulesApp runtime checks | 73 | 77, all pass |
| Other runtime apps (Toy, ObjcApp 22, Keychain, Mixpanel, Auth0, Mantis, FloatingPanel, WhatsNew, Stripe) | PASS | PASS |
| P3 (CoreCLR) / P4 | PASS / PASS | PASS / PASS |
| Corpus: libraries, members / emitted / partially / skipped / dropped | 16, 11688 / 9758 / 168 / 1924 / 6 | 16, 11688 / 9757 / 168 / 1925 / 6 |
| Vendor SDKs: members / emitted / dropped (Google Maps, AppsFlyer, OneSignal, Firebase) | 470/457/0, 244/242/0, 1047/942/0, 487/459/2 | the same |
| Entry points | 141/142 in the coordinator's `--sdks` run | 141/142; the vendor SDKs 38 of 38 (9 + 8 + 11 + 10); Kingfisher 5/6 as before |

The one emitted member less: StreamChat `PollCreationMultipleVotesFeatureCell.onMaximumVotesValueChanged`, a settable
property holding `((Int?) -> Void)?`. Handing that library closure to .NET would let .NET call it with an NSNumber
(2.5 for the `Int?`), and a block type cannot carry `[BindAs]`, so it is skipped (rule "closure taking an optional
number from .NET"). Also without a count change: Lottie `TextContentsScaleProvider` loses its .NET adapter
(`contentsScale(for:)` returns `CGFloat?` from .NET inside a protocol, where bgen allows no `[BindAs]`).

Changed files of the cumulative patch: `hardening-files.txt` next to it (39 files; nothing under `Build/`,
`Integration/` or `NativeBinding.Build`).


## R2.1 Non-exhaustive enums without the API cost

### C enums (NS_ENUM / NS_CLOSED_ENUM): raw values — generator done, producer blocked

Rule (generator, `Generator.CEnumValues`): when every constant of a C enum (USR `c:@E@Name`) has a value in
`<Module>.cenums.json`, the enum is bound as the library type itself. There is no wrapper enum and no conversion: the
`@objc` wrapper signature uses `ObjcKit.OKColor`, Objective-C passes the integer through, and the C# enum carries the
real values (`Red = 1, Green = 2, Blue = 4`; before: indices 0, 1, 2) with the underlying type of the C enum (`[Native]
long` for NSInteger, `int` for int32_t, and so on). Any integer round-trips and nothing is "unknown", so properties stay
settable and methods keep their natural signature. When a value is missing for an enum, that enum keeps the round-1
case-by-case conversion (Unknown case + checked conversion back). Unit tests: `CEnumCrossesAsItsRawValueWithTheObjectiveCValues`,
`CEnumWithoutValuesFallsBackToTheUnknownCase`.

Where the values come from: neither swift-api-digester nor the symbol graph has them. The deterministic toolchain
source is clang: a translation unit `@import Module; enum nb_enum_values : long long { nb_0 = (long long)(OKColorRed),
… };` and `clang -fsyntax-only -Xclang -ast-dump=json -Xclang -ast-dump-filter=nb_enum_values`, whose JSON has every
enumerator's `ConstantExpr` value as computed by the compiler (implicit values included). I verified this on ObjcKit's
headers (`OKColorRed 1, Green 2, Blue 4`); the checked-in fixture `ObjcKit.cenums.json` was produced that way.

**Not wired in, needs a decision:** the step that writes `<Module>.cenums.json` belongs in the pipeline
(`src/NativeBinding.Tool/Build/`, after the digester dump of a clang module, with the digester's search paths turned
into clang options and `-fmodules-cache-path` under the work directory). My brief excludes the Build layer, and my
attempt to add it as a new file `Build/Pipeline.EnumValues.cs` plus two lines in `Pipeline.cs` was refused by the
session's permission check, so I did not add it. The readers already take the file (`ApiReader.Read(…, cEnumValuesJson)`,
`nbtool emit`, the unit-test fixtures, `scripts/update_fixtures.py`). The code I had written for the pipeline is kept
next to the patch as `pipeline-cenums-proposal.cs` for whoever owns `Build/`.

Consequence: in a real generation (the verify run below) no library has the file yet, so every C enum still takes the
fallback, and the SDK numbers below are the fallback numbers.

### Resilient Swift enums (non-frozen, from binary Swift frameworks)

Out of the library: the trap-free `NBUnknown` stays. Into the library: an `NBUnknown` value has no library value, and
neither a property setter nor a non-throwing method has a channel to say so, so the checked conversion (`out NSError`,
`SetX`) stays; nothing else is sound (a fabricated case would silently differ). Count over the 15 corpus libraries and
the four SDKs: 4 such enums, all in OneSignal's binary `OneSignalOSCore`; **2 members** carry `out NSError` because of
them (`AddOnJwtConfigHydratedHandler`, `RemoveOnJwtConfigHydratedHandler`).

### Members whose C# signature differs from the natural one

Counted with the same API dumps and three generators (pristine, round 1, round 2), on members that gained an `out
NSError` (selector `…:error:`) or a checked setter `SetX`; "enum" = an enum parameter or value, "other" = checked
collections:

| Library | Pristine | Round 1 | Round 2 (no C enum values yet) | Round 2 with C enum values |
|---|---|---|---|---|
| ObjcKit | 0 | enum 2, other 1 | enum 2, other 1 | enum 0, other 1 (fixture with clang values) |
| Google Maps | 0 | enum 15, other 3 | enum 15, other 3 | not measured (needs the pipeline step) |
| AppsFlyer | 0 | enum 2, other 15 | enum 0, other 4 | not measured |
| OneSignal | 0 | enum 15, other 40 | enum 15 (2 of them resilient Swift enums), other 19 | not measured |
| Firebase | 0 | enum 2, other 12 | enum 2, other 8 | not measured |

The drop in "other" comes from a second change: an untyped Objective-C `NSDictionary *` (`[AnyHashable: Any]` in Swift)
cannot fail any check (every key and value fits), so it is no longer checked and keeps its natural signature
(`NSDictionary<NSObject, NSObject>`). Dictionaries with `String` keys and typed values stay checked (OneSignal
`addTags`, `trackEvent(name:properties:)`, …).

## R2.2 C# surface (section E)

- **Parameter names.** Objective-C methods whose symbol-graph entry did not match the digester's lost their names
  (`string arg0`). The digester-built symbol now takes each name from the symbol-graph entry with the same label or the
  same unlabeled position, else from the label, else from the type (`GMSMarker` → `marker`, a block → `handler`). Swift
  parameters declared without a name (`_ _: T`) also get a type-derived name. `arg0`-style names: pristine 79 (OneSignal
  49, Google Maps 15, Firebase 9, AppsFlyer 3, ObjcKit 2, Mixpanel 1) → 0.
- **XML documentation.** The symbol graph's doc comment of a declaration (only when written in the module itself; it
  also carries inherited comments) becomes `/// <summary>` on the C# type, member, protocol requirement, enum and enum
  case. I checked with a test binding that bgen copies these comments into its generated sources and the compiler then
  puts them into the assembly's XML file. **For IntelliSense the binding project must set
  `<GenerateDocumentationFile>true</GenerateDocumentationFile>` (plus `NoWarn CS1591`) and the cache must carry the
  `.xml` next to the `.dll`**: both are in the Build / Integration layers, so not done. Swift markup
  (`- Parameter x:`) stays text inside the summary: the C# parameter list differs from the Swift one, so mapping it to
  `<param>` mechanically could name the wrong parameter.
- **Nullability.** Swift optionals already became `[NullAllowed]` (bgen turns that into `?`), and non-optional
  references get bgen's null checks; nothing to change.
- **Optional numbers.** `Int?` (and every optional scalar) was an `NSNumber` in C#, so C# could pass 2.5 and the wrapper
  read `intValue` (2). Now members of classes, boxes and globals use bgen's `[BindAs (typeof (nint?))]`: C# sees `nint?`,
  `bool?`, `double?`, `NFloat?`, … and cannot express a non-fitting value. bgen forbids `[BindAs]` in protocols (BI1050)
  and blocks have no attribute: where such a value flows from .NET into the library there, the generator fails closed
  (no .NET adapter for that protocol, no closure). A throwing protocol requirement returning `Int` from .NET now converts
  exactly and throws instead of truncating. Runtime: `R2 Int? is nint? in C#` PASS; `R2 Int? property` PASS.

## R2.3 Naming polish

Rules added to the round-1 scheme, all syntactic and order-independent (the reversed-declaration unit test still passes):
- a preposition label is followed by the parameter name: `maximumLength(for value:)` → `MaximumLengthForValue`,
  `width(for size:)` → `WidthForSize`;
- … unless that name only repeats the base name, then the piece is left out:
  `overrideDisplayInformation(ofStoredPaymentMethod:with displayInformation:)` → `OverrideDisplayInformationOfStoredPaymentMethod`
  (a label set that would become empty keeps its bare labels: `UpdateEmailTo`);
- a qualifier that repeats the base name is dropped; when nothing is left and a property has the name, the method is
  the builder-style setter and gets `With`: `Request.InterceptorInterceptor` → `WithInterceptor`,
  `EventMonitorEventMonitor` → `WithEventMonitor`, `Keychain.CommentComment` → `WithComment`, `Badge.text(_:)` → `WithText`;
- unlabeled parameter names that the base name already ends with are not repeated: `ApplyActionCodeCode` →
  `ApplyActionCodeMethod`, `ExpirationDateDate` → `WithExpirationDate`.

96 names changed between round 1 and round 2 over the 19 libraries (measured with `nbtool emit` on the same API dumps) (full list `name-polish.txt` next to the patch);
`name-diff.txt` (pristine → round 2) now lists 523 renamed members.

## R2.4 Also fixed

- The round-1 patch contained the session's scratch path (with the user name) inside `Rules.symbols.json`: the symbol
  graph's doc-comment `uri` uses the `/tmp` spelling of `/private/tmp`, which `scripts/update_fixtures.py` did not scrub.
  The script now scrubs both spellings, and the fixture is clean.

# Round 3 (2026-11-27, same copy): defects found by running the vendor SDKs

Input: `docs/research/vendor-sdks-at-runtime.md` (defects 2, 3 and the generator part of 4) and the corpus extension's
entry points (`reference/measurement/extra/entry-points.json` in the vendor agent's copy).

## Results of round 3 (`scripts/verify.sh --coreclr --sdks`, 19:04–19:28, exit code 0)

| | Round 2 | Round 3 |
|---|---|---|
| Unit tests | 137 | 142, all pass |
| RulesApp / ObjcApp runtime checks | 77 / 22 | 79 / 25, all pass |
| Other runtime apps, P3 (CoreCLR), P4 | PASS | PASS |
| Corpus (16 libraries): members / emitted / partially / skipped / dropped | 11688 / 9757 / 168 / 1925 / 6 | 11712 / 9783 / 168 / 1923 / 6 |
| Vendor SDKs: Google Maps, AppsFlyer, OneSignal, Firebase (members / emitted / dropped) | 470/457/0, 244/242/0, 1047/942/0, 487/459/2 | 470/457/0, 244/242/0, 1057/951/0, 488/462/2 |
| Entry points | 141/142 (SDKs 38/38) | 141/142 (SDKs 38/38, Kingfisher 5/6 as before) |

What the count changes are:
- Overriding initializers of Swift Objective-C classes, now factories. Members appear because they were "excluded"
  before and are now counted.
  - Corpus: Lottie +7 (among them `LottieAnimationView.init(frame:)`), FloatingPanel +2, RevenueCat +2, Nuke +1,
    Mantis +1, Amplitude +5, StreamChat +6.
  - OneSignal: +10 members, of which 9 are emitted.
- Typed-string-key dictionaries:
  - Firebase: `Analytics.setConsent(_:)` and `Auth.application(_:open:options:)` are now emitted.
  - Adyen: one member moved from skipped to emitted.
- StreamChat: also +1 emitted against round 2 from the same rules.
- No library has more members dropped by the compile fallback than before.

The cumulative patch has 52 changed or added files (`hardening-files.txt`); none is under `Build/`, `Integration/` or
`NativeBinding.Build`.


## R3.1 Dictionaries keyed by an Objective-C typed string enum

Rule: a dictionary key or value whose type is an Objective-C typed string enum (NS_TYPED_ENUM, NS_TYPED_EXTENSIBLE_ENUM,
NS_STRING_ENUM: a C typedef that Swift imports as a struct over its raw value, USR `c:@T@Name` or `c:Header.h@T@Name`) is
an `NSString` in C# (`NSDictionary<NSString, V>`). The wrapper rebuilds the key with `K(rawValue:)` and checks every
entry, as it does for other string-keyed dictionaries (an NSError from C# before the library is called). Out of the
library it writes `key.rawValue`. A typed string enum as the value works the same way (Firebase
`[ConsentType: ConsentStatus]` → `NSDictionary<NSString, NSString>`).
- Library-owned key types must have a `String` raw value in the dump.
- Platform key types (`UIApplication.OpenURLOptionsKey`, `UIApplication.LaunchOptionsKey`) have no declaration in the
  dumps. A raw type other than String would make the wrapper fail to compile, and the compile fallback then drops that
  member (fail closed).

Proof:
- Unit test `DictionariesKeyedByTypedStringEnumsAreBound`.
- New ObjcKit fixture API: `OKParam` (NS_TYPED_EXTENSIBLE_ENUM), `OKStatus` (NS_TYPED_ENUM), `describeParams:`,
  `echoStatuses:`, `openURL:options:` with `UIApplicationOpenURLOptionsKey`.
- ObjcApp on the simulator, 3 new checks: into native code, keys and values both ways, and the UIKit key. All PASS.

## R3.2 Swift `@objc` class whose only initializer overrides its superclass's

`ExclusionReason` used to allow overriding and implicit (inherited) initializers only for classes with a `c:objc(cs)`
USR. It now allows **overriding** initializers for every Objective-C class, which here means a Swift class whose
superclass is an Objective-C class (Facebook `FBLoginButton`, USR `c:@M@FBSDKLoginKit@objc(cs)FBSDKLoginButton`, or a
Swift `UIView` subclass with an `s:` USR).

Implicit (inherited) initializers of a Swift class stay excluded. Swift inherits them only when the class has no
designated initializer of its own, and internal ones are not in the dump. A first version that allowed them made
Amplitude's wrapper fail on 6 such `init()`s ("missing argument", "initializer is inaccessible due to 'internal'
protection level"), which the compile fallback then dropped. So I took that rule out.

Such initializers become factories named with the class, as in the clang case:
- the Swift side is `nbs_create_<Class>`, selector `nb_<Class>_create…`;
- for every factory of an Objective-C class, so that a subclass's factory never collides with its superclass's in an
  extension. This changes the Objective-C selectors of existing factories, not their C# names.

Proof:
- Unit test `OverridingInitializerOfASwiftObjectiveCClassIsAFactory`.
- RulesApp check `R3 overriding initializer …`: `Pill.Create(frame).Label` is `pill 40`. PASS.

Golden change: ToyLib `BadgeView.init(coder:)` is now excluded as boilerplate instead of as an override (still
excluded).

## R3.3 Types owned by another binding: the input format

New generator input `GenOptions.External` (type `ExternalBindings`). It is given to `nbtool emit --external
a.json[,b.json]` and is meant to be filled by the pipeline. The format is the same one that every generation now
writes as `types.json` (`GenResult.Exports`), so the output of one member's generation is the input of the next:

```json
{
  "modules": {
    "FirebaseCore": {
      "namespace": "FirebaseCoreBinding",
      "assembly": "FirebaseCore.Binding",
      "classes":   { "FIRApp": "FIRApp", "FIROptions": "FIROptions" },
      "protocols": { "FIRLibrary": "IFIRLibrary" }
    }
  }
}
```

- `classes` and `protocols` map the **Objective-C runtime name** to the C# type name inside `namespace` (for a protocol,
  its interface).
- `assembly` is for the build layer, which must add the reference to that assembly.

What the generator does with it:
- An Objective-C class or protocol of such a module (USR `c:objc(cs)Name` / `c:objc(pl)Name`, or
  `c:@M@Module@objc(cs)Name` for an `@objc` Swift class of a module that is not wrapped) is referenced as
  `global::<namespace>.<name>`, passed through unchanged. Before, it was skipped ("not in Microsoft.iOS") or passed as
  `NSObject` with a checked cast.
- It is also used as a base class: a class of this binding that derives from such a class gets it as its C# base.
- Nothing is declared a second time (no `interface` for it in this binding), so there is one managed type per
  Objective-C class.

Not covered: Swift-only types of another module (boxes). They need that module's wrapper code, so they stay skipped
with their reason.

Proof:
- Unit tests `TypesOfAModuleBoundByAnotherAssemblyAreReferenced` and `ExternalBindingsFormatRoundTrips`, on two modules
  of our own fixture. `RulesBase` is generated alone (new fixture dumps `Fixtures/RulesBase`) and its `types.json` goes
  through the file format into the generation of `Rules`. Result: `global::RulesBaseBinding.Token MakeToken (string
  value)` and `TokenValue (global::RulesBaseBinding.Token token)` without an error parameter, and no `Token` declaration
  in Rules.
- Not run: two binding assemblies in one app (the registrar side). That needs the build layer's map and references.

## R3.4 Optional numbers inside protocols and blocks (round-2 fail-closed cases)

- **Floating point (Lottie `TextContentsScaleProvider`): bound again.** Any NSNumber converts to a `Double`, `Float` or
  `CGFloat` without loss (2.5 stays 2.5; an integer becomes the same value), so the "no `[BindAs]` here" rule now applies
  only to optional integers and `Bool`. Protocol parameters never carry `[BindAs]` (bgen BI1050).
  Proof: unit test `OptionalFloatingPointInAProtocolKeepsItsAdapter`; RulesApp check `R3 optional Double returned by a
  .NET protocol implementation` (`Scaler`, a C# class returning 2.5 × value). PASS.
- **Integer / Bool (StreamChat `onMaximumVotesValueChanged: ((Int?) -> Void)?`): still unbound, and I found no sound
  alternative.** The value would come from .NET as an `NSNumber`, and there is no error channel for a failed exact check
  (the closure returns `Void`; a protocol requirement or a block call cannot throw). Accepting the value would truncate
  2.5 to 2 (silent). Dropping the call would be silent too. A trap is excluded. The sound alternatives all need a
  different C# shape: a nullable value type in a block, which bgen does not support, or a two-part `(bool hasValue, nint
  value)` signature, which is unnatural and not standard for bindings. So the member stays skipped with its reason.

## R3.5 Entry points of the corpus extension (no SDK built here)

The vendor copy has the reports but no API dumps, so the following is read off its `report.json` reasons, not
regenerated. The new rules apply to the four Facebook gaps (6/10):

| Facebook entry point | Before | After this round (reasoned, not regenerated) |
|---|---|---|
| `ApplicationDelegate.application(_:didFinishLaunchingWithOptions:)` (full) | only without the options (`[UIApplication.LaunchOptionsKey: Any]?`) | full signature (R3.1) |
| `ApplicationDelegate.application(_:open:options:)` | skipped: dictionary key `UIApplication.OpenURLOptionsKey` | bound (R3.1) |
| `AppEvents.logEvent(_:parameters:)` | skipped: dictionary key `AppEvents.ParameterName` | bound (R3.1) |
| `FBLoginButton.init(frame:)` | excluded: override (USR `c:@M@FBSDKLoginKit@objc(cs)FBSDKLoginButton`) | factory `FBLoginButton.Create(CGRect)` (R3.2) |

Expected Facebook 10/10, to be confirmed by the vendor agent's run with this generator.

Mapbox (5/9) is not mine: `MapboxOptions.accessToken`, `MapboxMap.setCamera(to:)`, `MapInitOptions.init(…cameraOptions:…)`
(full) and `MapboxMap.onMapLoaded` need types of the dependency modules `MapboxCommon` / `MapboxCoreMaps` (`CameraOptions`,
`MBMMapLoaded`), which are not wrapped. The R3.3 input covers their Objective-C classes once the build layer binds those
modules (in the item, or as a separate assembly whose `types.json` is passed in). `CameraOptions` as a Swift struct of
MapboxMaps over `MBMCameraOptions` may still need the module wrapped in the same item.

# Round 4 (2026-11-27, merged tree `nb-integration-gen`): vendor apps on the hardened generator

Tree: the merge of the three hardening rounds, the build layer (Release, lock file, cache manifest, deterministic
assemblies, shared-dependency grouping, packing) and the vendor run-time work. Patch: `integration-gen.patch` against
`nb-integration-gen-base`.

## Results at a glance

| | Before this round | After |
|---|---|---|
| Vendor apps, compile against the current surface unchanged | 2 of the 7 tried built unchanged (FacebookApp, AppsFlyerApp); 5 failed to compile when built unchanged; FirebaseSplitApp and MultiSdkApp contain the same `LogEvent(name, null)` call and were changed without a separate failing build; MapboxApp needs no change | 10/10 after the app updates |
| Vendor app checks (`scripts/verify_vendor.py`, simulator, made-up keys) | 154 checks in the apps as they were (Facebook had 13, Firebase 21, Intercom 13) | **161/161**, 10/10 apps (7 new checks: Facebook +4, Firebase +2, Intercom +1) |
| Corpus-extension entry points (`reference/measurement/extra/entry-points.json`) | Facebook 6/10 (earlier measurement) | **32/36**: GoogleSignIn 9/9, Facebook 10/10, Intercom 8/8, Mapbox 5/9 |
| Corpus entry points (`verification/entry-points.json`) | Kingfisher 5/6 (`setImage(with:…)` missing) | **142/142**, 17/17 libraries (with `--sdks`) |
| Corpus emitted members (15 third-party libraries) | 9715 of 11641 (83.5 %) in the base summary | **9853 of 11664 (84.5 %)**; dropped by the compile fallback 6, unchanged |
| Unit tests | – | 186 pass (4 new in `Round4Tests`; the `Screen` case of a MappingTests theory moved from "skipped" to a positive test) |
| RulesApp runtime checks | – | all pass, 3 new R4 checks (`Deco()` extension method, NSNumber-keyed dictionary, hosting controller) |

The member denominator grew by 23 because the initializers of SwiftUI views are no longer excluded with their type.
Full corpus verify of this tree (`scripts/verify.sh --coreclr --sdks`): unit tests, P0, P1, P2, P4, P5 PASS;
**P6 FAIL** and **P3 FAIL**, both caused by `scripts/verify.py`, the build layer's file (see "Requests to the build
layer"). P3 passes 13/13 when its missing step is done by hand.

## R4.1 The ten vendor apps against the current C# surface

The apps were written against the generator as it was before the hardening rounds. Built through the declared path
(`NativeBindingSwiftPackage`, `NativeBinding.Build` packed from this tree) without changing them, 5 of the 7 apps
built did not compile (FacebookApp and AppsFlyerApp did); FirebaseSplitApp and MultiSdkApp use the same changed call and
were updated with them; MapboxApp needed no change. Every compile error is a deliberate surface change; no check was removed or loosened.

| App | Error | Cause (round) | Change in the app |
|---|---|---|---|
| FirebaseApp | `SetLoggerLevel(FirebaseLoggerLevel)` needs `out NSError` | NS_ENUM parameter checked (R1 non-exhaustive enums; until the C enum values step) | `SetLoggerLevel(..., out var err)`, check asserts no error — **C-ENUM line** |
| FirebaseApp | `Analytics.LogEvent(string, NSDictionary)` | `[String: Any]` checked and typed (R1 A5) | `NSDictionary<NSString, NSObject>` + `out var err`, asserts no error |
| GoogleMapsApp | `MapType` is read-only | NS_ENUM property: read-only + `SetMapType` (R1) | `SetMapType(Hybrid, out err)` then reads `MapType` — **C-ENUM line** |
| OneSignalApp | `Debug.SetLogLevel(ONESLOGLEVEL)` needs `out NSError` | NS_ENUM parameter (R1) | `out var err`, asserts no error — **C-ENUM line** |
| IntercomApp | `ICMUserAttributes.CustomAttributes` is read-only | `[String: Any]` property: read-only + checked `SetCustomAttributes` (R1 A5) | `SetCustomAttributes(typed dict, out err)`, then reads it back as before |
| GoogleSignInApp | `GIDSignInButton.Style` is read-only | NS_ENUM property (R1) | `SetStyle(Wide, out err)` then reads `Style` — **C-ENUM line** |
| FirebaseSplitApp, MultiSdkApp | `Analytics.LogEvent(name, null)` needs `out NSError` | `[String: Any]?` checked (R1 A5) | `out var err`, asserts no error |

The **C-ENUM lines** (marked `// C-ENUM:` in the apps) change back to the natural form once the build layer supplies
`<Module>.cenums.json` (R2.1): `map.MapType = GMSMapViewType.Hybrid`, `button.Style = …`, `SetLoggerLevel(level)`,
`SetLogLevel(level)`.

New checks for what the rounds made possible:
- Facebook: `ApplicationDelegate.application(_:didFinishLaunchingWithOptions:)` with launch options,
  `application(_:open:options:)` with a URL that is not Facebook's, `AppEvents.logEvent(_:parameters:)`, and
  `FBLoginButton.Create(frame)` through the binding (the button on screen is now the binding-created one; the native
  `alloc/initWithFrame:` creation is still checked).
- Firebase: `Analytics.setConsent` (`[ConsentType: ConsentStatus]`), `Auth.application(_:open:options:)`.
- Intercom: `ICMUserAttributes.registrationAttributes()` (`[NSNumber: Any]`, bound by a round-4 rule, R4.6).

Run (`scripts/verify_vendor.py`, all ten apps from a cold binding cache, simulator `NativeBinding-Parallel-2`):

| App | Checks | Device-log findings (category: distinct messages) |
|---|---:|---|
| GoogleMapsApp | 25/25 | objcException: 3 |
| AppsFlyerApp | 17/17 | keyOrConfig: 1 |
| OneSignalApp | 16/16 | keyOrConfig: 9 |
| FirebaseApp | 23/23 | keyOrConfig: 9 |
| FirebaseSplitApp | 8/8 | keyOrConfig: 6 |
| MultiSdkApp | 15/15 | keyOrConfig: 6, objcException: 3 |
| GoogleSignInApp | 17/17 | keyOrConfig: 6 |
| FacebookApp | 17/17 | – |
| MapboxApp | 9/9 | keyOrConfig: 2 |
| IntercomApp | 14/14 | missingResource: 1 |

The findings are the SDKs complaining about the made-up keys and the Google Maps key check; they are the same
categories as before the rounds. No check that passed before fails now. One new check of mine was wrong in the first
run: Facebook's `didFinishLaunchingWithOptions` returns `false` without a configured app id; the check now asserts that
the call answered without an error, the value is printed.

## R4.2 Corpus-extension entry points, measured

`scripts/check_entry_points.py --spec reference/measurement/extra/entry-points.json` against the `report.json` of the
cache entries the vendor apps generated with this tree: **32/36**, 3/4 libraries complete.

| Library | Entry points | Missing |
|---|---:|---|
| GoogleSignIn | 9/9 | – |
| Facebook | 10/10 (was 6/10) | – |
| Intercom | 8/8 | – |
| Mapbox | 5/9 | `MapboxOptions.accessToken` (no declaration matches: lives in MapboxCommon), `MapboxMap.setCamera(to:)` (`MapboxCoreMaps.CameraOptions`, module not wrapped), `MapboxMap.onMapLoaded` (`Signal<MBMMapLoaded>`, class of MapboxCoreMaps), `MapInitOptions.init(…)` only without some parameters (`cameraOptions`) |

All four Mapbox gaps are types of dependency modules that the build layer does not wrap yet; R3.3's `ExternalBindings`
input covers their Objective-C classes once those modules are bound.

## R4.3 `scripts/verify_vendor.py`

One command builds every app of `tests/declared/vendor` through the declared path (packing `NativeBinding.Build` into
`.work/feed` first), runs each on the simulator with `scripts/run_vendor_app.py` (made-up keys, nothing accepted in a
dialog, uninstalled afterwards), and writes `verification/vendor-summary.md` and `.json`. The summary has, per app:
- built, launched, and checks passed / total;
- every failed check with its detail;
- the device-log findings by category (duplicate classes, missing resources, Objective-C exceptions, crashes,
  key/configuration complaints) with sample messages;
- build and run time.

Exit code 1 when an app does not build or a check fails. Options: `--only`, `--no-run`, `--timeout`.
`scripts/verify.py` is not touched.

## R4.4 Kingfisher `KingfisherWrapper.setImage(with:…)` through `UIImageView.kf`

Rule (`Generator.EmitPlatformWrapperAccessors`), deterministic and declaration-driven, applied when all of these hold:
- a library protocol P has an extension property `var x: W<Self>`, where W is a generic type of the library with one
  parameter;
- the library itself declares a platform Objective-C class conformant (`extension UIImageView: KingfisherCompatible`).

Then:
- W is instantiated for that class (`KingfisherWrapper<UIImageView>`) with the existing instantiation rules. Only the
  members of W whose extension constraint the class satisfies literally are bound (`where Base: UIImageView`; not
  `where Base: KingfisherImageSettable`, not other classes' extensions).
- The accessor becomes an Objective-C category method on the class, named `nb_<Module>_<name>`. In C# it is an
  extension method: `imageView.Kf().SetImage(url, …)`.
- Classes come only from the library's own conformance declarations, never from guesses. A class whose instance does
  not map is left out.

A second, related fix in `Api/`: a property of a constrained extension carries its generic signature only on its
accessors in the digester dump. Without it the constraint was invisible and Kingfisher's `targetSize`
(`where Base: PHLivePhotoView`) was bound for every instance, which caused 40 wrapper compile errors that the fallback
removed. The reader now takes the getter's signature.

Proof:
- Kingfisher regenerated with this tree: entry points **6/6** (was 5/6), 610 emitted members (was 544), no member
  dropped by the compile fallback.
- Fixture `Decorator<Base>` / `Decoratable` / `extension UILabel: Decoratable` in RulesPkg; unit tests in
  `Round4Tests`; RulesApp check `label.Deco().Shout("hi")`.

The same shape covers `.rx` / `.snp`-style wrappers as long as the library declares the conformance of concrete
platform classes. Wrappers whose members are constrained by protocols only (`where Base: SomeProtocol`) stay unbound:
proving that a platform class satisfies a library protocol needs the conformance declared, and the literal rule does
not guess it.

## R4.5 SwiftUI views as hosting controllers (prototype, in the generator)

Rule: a public, non-generic struct conforming to `View` is no longer skipped as "SwiftUI type (View)":
- Each public initializer (and its default-argument variants) becomes a static factory
  `CreateViewController(…) -> UIViewController`. The wrapper creates `UIHostingController(rootView: Lib(args))` on the
  main actor.
- C# presents or embeds the result like any view controller. The view as a value (a parameter or a result elsewhere)
  stays unbound, with the reason "SwiftUI view X as a value".
- Its other members are reported as "member of a SwiftUI view (no rule)".

Covers: views configured by plain values, objects, closures and anything else the generator already maps in an
initializer (RevenueCat-style `PaywallView(offering:)`, WhatsNewKit-style screens).

Does not cover:
- generic views (`View<Content>`, `@ViewBuilder` content);
- `Binding<T>`, `@ObservedObject` / `@EnvironmentObject` / environment values;
- view modifiers and the view's own members;
- updating the view after creation: a new controller per configuration; to update in place, C# would need a holder
  object, not done;
- views that are only reachable through a modifier or a function returning `some View`.

Proof:
- Fixtures `Rules.Card` and `Shapes.Screen` (Screen moved from MappingTests' "skipped" list to a positive test in
  `Round4Tests`).
- RulesApp check `Card.CreateViewController("Hosted")` is a `UIHostingController` with a view.
- Corpus effect: hosting-controller factories in Mantis (+4, `ImageCropper`), RevenueCat (+4, `PaywallView`,
`CustomerCenterView`), Lottie (+2, `LottieButton`, `LottieSwitch`), Stripe (+1, `EmbeddedPaymentElementView`),
WhatsNewKit (+1, `WhatsNewView`), StreamChat (+1); every one compiles in the real wrapper and binding (fallback drops
unchanged). Kingfisher's `KFImage` and the other SwiftUI views with generic content or `Binding` stay skipped with
their reasons. A runtime check exists only for the fixture (`Rules.Card`); none of the corpus views was presented on
the simulator.

## R4.6 Also in this round

- Dictionaries keyed by an Objective-C object class (`[NSNumber: Any]`, Intercom `registrationAttributes()`): checked
  like the values, typed `NSDictionary<NSNumber, V>`. Unit test and RulesApp check `describeCodes`.
- The unused `usesTypedKeys` warning removed.

## Requests to the build layer (not edited here)

- The C enum values step (`pipeline-cenums-proposal.cs`), already handed over.
- `GenerateDocumentationFile` in the generated binding project and the `.xml` in the cache.
- **P6 (`scripts/verify.py`, around line 867):** the P6 app writes `new KeychainAccessBinding.Keychain("dev.nbexp.p6")`.
  Since round 1 (A10, order-independent naming) the overriding initializer `Keychain(service:)` of an Objective-C Swift
  class is the factory `Keychain.CreateWithService(...)`, so every P6 step fails with
  `Main.cs(17,25): error CS1729: 'Keychain' does not contain a constructor that takes 1 arguments`. Fix:
  `var k = KeychainAccessBinding.Keychain.CreateWithService("dev.nbexp.p6");`.
- **P3 (`coreclr_toy` in `scripts/verify.py`):** it copies the generated `ToyLib.Binding.csproj` into `.work/p3/Binding`
  and rewrites only the xcframework path. The project also has `<BundleResource Include="../app-resources/**/*" …>`
  (resources, added by the build layer), which then points at a directory that does not exist. The app has no
  `ToyLib_ToyLib.bundle`, the first resource access stops with `Fatal error: unable to find bundle named ToyLib_ToyLib`,
  and the run times out after 1 of 13 checks. Fix: also rewrite `Include="../app-resources/` to the generation's
  `out/app-resources/` (or copy that directory next to `Binding`). Proof: with `app-resources` copied into `.work/p3` by
  hand, the same app built with .NET 11 preview 4 runs on CoreCLR with `DONE pass=13 fail=0`.


# Correction (2026-11-27, final iOS state; see `ios-final-state.md`)

Statements above that the merged and verified tree no longer bears out:

- **R2.1, "Not wired in, needs a decision" / "no library has the file yet".** The C enum value step is in the pipeline
  (`Build/Pipeline.EnumValues.cs`, clang AST dump, `<Module>.cenums.json`). Every C enum of the four SDKs and ObjcKit
  crosses by raw value (counts in `build-layer-hardening.md`, "Members whose C# signature still differs"), and the
  Google Maps, Google Sign-In, OneSignal and Firebase vendor apps now use the natural shape (`map.MapType = …`,
  `button.Style = …`, `SetLogLevel(level)`, `SetLoggerLevel(level)`) and pass on the simulator. The table's "not
  measured" cells are measured there.
- **R2.2, XML documentation "not done".** The generated binding project sets `GenerateDocumentationFile`, the cache
  entry carries `<Id>.Binding.xml` next to the assembly, and P6 checks that it reaches the app's output.
- **R3.3, "Not run: two binding assemblies in one app".** Run: typed references between the members of a group
  (`Pipeline.GroupTypes.cs`), P5 `tests/declared/SharedTypedApp` on the simulator.
- **R3.5 and R4.2, Mapbox 5/9 and "types of dependency modules that the build layer does not wrap yet".** The
  re-export rule (`AddReexported` in `Pipeline.Modules.cs`) wraps MapboxCommon, MapboxCoreMaps and Turf with
  MapboxMaps: Mapbox is 9/9, and the corpus-extension patterns are now part of `verification/entry-points.json` (optional
  group, generated by `verify.sh --sdks`). MapboxApp sets the token through `MapboxOptions.AccessToken` (no Info.plist
  key), creates the map with the full `MapInitOptions` and an initial camera, observes `onMapLoaded` from C# and calls
  `setCamera(to:)`; 13/13 checks on the simulator.
- **R4.5, "none of the corpus views was presented on the simulator".** WhatsNewApp presents WhatsNewKit's own SwiftUI
  `WhatsNewView` through `WhatsNewView.CreateViewController(whatsNew)` and checks from the view hierarchy that the
  hosting view of `WhatsNewView` is in the window and that the C# texts are among its accessibility elements.
- **"Requests to the build layer".** Both were applied in the integration round: the P6 app uses
  `Keychain.CreateWithService`, and P3 rewrites the `../app-resources/` include (P3 passes).
