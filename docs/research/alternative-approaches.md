# Alternative approaches to native libraries in .NET / MAUI (research, 2026-11-29)

Question: can native libraries be used from .NET / MAUI better than this repository does it, or than Microsoft
does it? This is research only. Nothing was built or run for it, and no repo script was started (a verification run
was in progress on the machine). The evidence grades are:

- **measured**: from a file in this repo, which is named;
- **documented**: an upstream page, with its URL. "opened" means I read the page on 2026-11-29. "search result"
  means I saw only a search-engine summary that day and did not open the page;
- **inferred**: my own reasoning, with nothing checked behind it.

Every external claim below was read on 2026-11-29.

## 1. Our own data: what a "better" approach would have to fix

### 1.1 iOS, 15 corpus libraries (third-party, binding compiles)

Source: the `report.json` of every library, copied on 2026-11-29 from `.work/libs/<Id>/out/report.json`. These files
were written at 10:55 by the run that `verification/summary.md` describes (start 10:40, Xcode 27.2, .NET 11.0.100). A
member is a declaration of kind Constructor, Func, Var or Subscript, the same definition the summary uses. Totals
match `verification/summary.md`: 14,306 members, 12,398 emitted (86.7 %), 134 of them only in a shortened
default-argument form, 1,895 skipped by rule and 13 dropped by the compile fallback. I grouped the skip reasons
myself, by regular expressions over the `reason` strings. The grouping is mine, but the counts are exact.

| Reason class | Members | % of all members | % of skipped | Two examples (library: member, reason) |
|---|---:|---:|---:|---|
| Generic types, generic methods, protocols with associated types (PAT) | 637 | 4.5 | 33.6 | KeychainAccess: `Keychain.get(_:ignoringAttributeSynchronizable:handler:)` (generic method); Amplitude: `Logger.logLevel` (parent is a PAT) |
| Protocol-level: protocol-extension members, static/async/init requirements | 294 | 2.1 | 15.5 | Auth0: `Trackable.tracking(enabled:)` (protocol extension member); RevenueCat: `PurchasesType.appUserID` (parent has an async requirement) |
| Metatypes and key paths | 184 | 1.3 | 9.7 | Lottie: `ColorValueProvider.valueType` (metatype); Alamofire: `URLEncodedFormEncoder.keyPathEncoding` (key path) |
| Value types inside optionals and collections (optional Swift enum/struct, `Set`/array/dictionary keys of value types, nested optionals/collections) | 168 | 1.2 | 8.9 | Auth0: `MyAccountAuthenticationMethods.getAuthenticationMethods(type:)` (optional enum); KeychainAccess: `Keychain.allItems()` (nested collection) |
| Members of Swift error types, or error-typed parameters | 165 | 1.2 | 8.7 | KeychainAccess: `Status.errorCode`; Auth0: `AuthenticationError.info` |
| Types from modules that are not projected (C typedefs such as `SecTrust`, C enums/structs missing from Microsoft.iOS, Foundation/Network Swift-only types) | 131 | 0.9 | 6.9 | KeychainAccess: `Attributes.accessControl` (`SecAccessControl`); Amplitude: `NetworkPath.status` (`NWPath.Status`) |
| Combine / AsyncSequence | 79 | 0.6 | 4.2 | Auth0: `CredentialsManager.renew(parameters:headers:)`; Auth0: `PARAuth.start(requestUri:)` |
| SwiftUI types and view members | 73 | 0.5 | 3.9 | Nuke: `FetchImage.image`; Kingfisher: `KFAnimatedImage.context` |
| Other (inout, variadic, async property, composition, payload-free enum members, members nested in skipped types) | 47 | 0.3 | 2.5 | Auth0: `DPoP.addHeaders(to:…)` (inout); Alamofire: `AuthenticationInterceptor.RefreshWindow.interval` (nested in a skipped type) |
| Closure shapes (closure taking a closure, non-throwing async closure, throwing closure, closure payload) | 45 | 0.3 | 2.4 | Auth0: `WebAuth.provider(_:)`; Alamofire: `DataRequest.onHTTPResponse(perform:)` |
| Tuples | 39 | 0.3 | 2.1 | Nuke: `ImagePipeline.data(for:)`; Alamofire: `Request.uploadProgressHandler` |
| `Result` outside a completion handler | 33 | 0.2 | 1.7 | Amplitude: `ResponseHandler.handle(result:)`; Alamofire: `EventMonitor.request(_:didValidateRequest:response:withResult:)` |
| **Skipped total** | **1,895** | **13.2** | 100 | |
| Emitted only in a shortened form (full default-argument signature not bound) | 134 | 0.9 | – | Amplitude: `Configuration.init(apiKey:flushQueueSize:…)` (27 parameters); KeychainAccess: `Keychain.requestSharedWebCredential(domain:account:completion:)` |
| Dropped by the compile fallback | 13 | 0.1 | – | StreamChat: `RawJSON.numberValue` (Swift wrapper); RevenueCat: `Purchases.redeemWebPurchase(_:)` (C# binding) |

The generic class splits into: parent is a generic type, 332 (Amplitude `Atomic.init(wrappedValue:)`); generic method,
102; generic enum, 67 (Lottie `ColorValueProvider.storage`); parent is a PAT or the member uses one, 102; instance
member of a class with a generic ancestor, 30 (StreamChat `AlertsRouter…`); generic subscript, 4. The protocol-level
class splits into: protocol-extension members, 147; members whose parent protocol has an async requirement, 83 (all in
RevenueCat); static members of protocols, 41; the rest, 23.

Vendor SDKs (8 SDKs, same run, same grouping): 7,713 members and 1,189 skipped. Generics and PATs account for 621 of
them (52 %); 558 of those are in Mapbox (generic types 262, generic enums 250, generic methods 46). Protocol-level
skips are 211 (Facebook: requirements whose types have "a different representation"). Error types are 94, value types
in containers 90, and SwiftUI 48. Dropped by the fallback: 48, of which 35 are in Mapbox (drag handlers of annotation
types).

What an app needs first is a separate measure: the acceptance list `verification/entry-points.json` passes 179/179
(`verification/summary.json`, `entryPoints`). The coverage gaps above are therefore mostly in the long tail, not in the
getting-started calls the list contains.

### 1.2 Android, 16 corpus libraries

Source: `.parallel-work/dotnet11-toolchain/net10-baseline/summary.json` (`androidCorpus`), from the .NET 10 run of
2026-11-28. The .NET 11 run of 2026-11-29 had not yet written its Android corpus section when I read it; the
headline numbers in the brief (15/16 APKs, 107/116 entry points) are the same as this baseline. The `reasons` field
keeps only the top five reasons per library. Those top-five lists cover 13,518 of the 14,026 members that are not
usable; the remaining 508 are not attributed. Grouping is mine; counts are exact.

| Reason class | Mode | Members | % of all 64,117 | Two examples |
|---|---|---:|---:|---|
| Not in the generated code, no reason recorded by Microsoft's binder (usually depends on a removed type) | generate | 3,468 | 5.4 | Stripe (1,799), RevenueCat (798) |
| Obfuscated classes (`zza…`; class-parse skips them; nobody calls these) | Microsoft package | 3,381 | 5.3 | Firebase Auth (2,594), Google Maps (787) |
| Type removed by the C# compile fallback (CS0738 / CS0535 / CS0534 interface or abstract mismatch, CS0101 name clash) | generate | 2,623 | 4.1 | StreamChat (943, CS0738), Adyen (508 CS0738 + 276 CS0534) |
| Type removed by the binder: Java base or interface type not found | generate | 1,783 | 2.8 | Stripe (1,731), OneSignal (27) |
| Not bound in Microsoft's package (we use the package as it is) | Microsoft package | 1,639 | 2.6 | OkHttp (1,135), Google Maps (275) |
| Kotlin companion member without a facade (BG8401 on the `Companion` field) | generate | 384 | 0.6 | Stripe (304), RevenueCat (41) |
| BG8401 duplicate nested type or method name | generate | 212 | 0.3 | Adyen (150), Amplitude (21) |
| Kotlin specifics: value-class mangled names, reified inline functions, suspend without a Kotlin runtime | both | 28 | 0.0 | RevenueCat (21 value-class names), Retrofit (4 suspend) |
| Usable only with the full parameter list (Kotlin default-argument forms missing) | generate | 2,487 | 3.9 | Stripe (631), StreamChat (787) |

By mode: the "generate" libraries have 52,984 members and 43,985 usable (83.0 %). Of the rest, 8,924 were dropped by
Microsoft's binder or by the compile fallback, 74 skipped by our rules, and 1 is bound but not usable. The
Microsoft-package libraries have 11,133 members and 6,106 usable. Our facades already supply 1,050 companion members,
1,301 suspend/Flow members and 485 `@JvmSynthetic` members (same file).

So the Android losses are mostly not Kotlin constructs. They are Microsoft's binder producing C# that does not compile,
or not producing it at all. The rows that our Java facades target (companions, suspend, synthetic, value classes) are
already small. `docs/design-android.md` ("C# compile errors in the binder's output") measured the same thing before
our tool existed.

One analysis I added (no build): `.work/android/corpus/Adyen/**/report.json` comes from the run in progress, Adyen
only. It has 1,078 dropped members, and each has a JVM descriptor. I checked whether each member's owner type is bound
(has at least one emitted member) and whether every reference type in its descriptor is a platform type (`java.`,
`android.`, `androidx.`, `kotlin.`) or a bound type:

- 128: owner bound, every signature type bound;
- 504: owner not bound, every signature type bound;
- 184: owner bound, some signature type not bound;
- 262: neither.

The script is in the session scratchpad and is not part of the repo. It treats "has an emitted member" as "bound",
which is an approximation.

### 1.3 Costs that are not coverage

| Cost | Measured value | Source |
|---|---|---|
| Cold generation per iOS library (library build + wrapper + binding, seconds) | Mantis 11.5 + 2.9 + 1.0; Alamofire 11.5 + 5.9 + 1.5; Stripe 59.8 + 12.4 + 2.9; StreamChat 104.7 + 44.0 + 8.4; RevenueCat 106.7 + 8.7 + 3.3 | `.work/libs/<Id>/out/timing.json` (2026-11-29 run) |
| Same, end to end with `nbtool generate` | Mantis 19.4 s; Stripe / Adyen / StreamChat / RevenueCat 87.8 / 77.9 / 145.1 / 135.7 s; Firebase 92.4 s. First app build with two declarations: 40.3 s; warm build 0.9 s; MAUI app from the cache 4.7 s | `docs/release-draft/getting-started-ios.md` |
| Release build of the native code | up to 2× the Debug first build (Stripe 65.1 → 128.8 s) | `docs/research/build-layer-hardening.md` |
| Cold Android generation per corpus app | 30–225 s (Retrofit 30, Stripe 224, Adyen 225; Mapbox 296) | `net10-baseline/summary.md`, Android corpus table |
| Wrapper framework (library linked statically into it), simulator Debug | Alamofire 2.3 MB, Stripe 12.7 MB, RevenueCat 16.2 MB, StreamChat 18.8 MB; Release is about 30–40 % smaller (Stripe 33.3 → 20.8 MB for the measured group) | `du` of `.work/libs/*/out/NB*.xcframework`; `build-layer-hardening.md` |
| Share of that code that is the wrapper itself | rough: Alamofire about 0.27 of 1.35 MB of text (20 %), Stripe about 0.28 of 7.8 MB (4 %). Estimated by me from `nm -n` symbol spacing, by symbols naming the `NB<Id>` module. Not a measurement of an optimized app | inferred from the binaries |
| Generated source | wrapper Swift / `ApiDefinition.cs` lines: Alamofire 4,692 / 8,815; StreamChat 36,812 / 52,465 | `wc` of `.work/libs/*/out/{wrapper,binding}` |
| NativeAOT | toy library only (P3 PASS, 13/13 checks); no corpus library or SDK compiled with NativeAOT | `verification/summary.md`, `docs/design-notes.md` "Not done" |
| Trimming / R8 for our Java reflection facade (`@JvmSynthetic`) | not checked: I found no keep rule for it in the docs | `docs/design-notes.md` (searched) |
| Call overhead of the `@objc` box path | not measured anywhere in the repo | – |
| Errors developers hit | one MSBuild error per failure: NB1000–NB1009 (iOS), NB2002–NB2017 (Android), each with a log path; a skipped member appears only in `report.json` and in the per-package summary line | `README.md`, `docs/release-draft/getting-started-ios.md` |
| Known run-time or build traps | stale AOT image after an incremental rebuild (seen once); Auth0 Android needs manifest placeholders; Intercom blocked by Microsoft's paging package | `docs/research/ios-final-state.md`, `verification/android-baseline.json` |

## 2. Approaches

Each entry gives the mechanism, who uses it, which rows of §1 it would fix, its costs, its feasibility on .NET 11, its
fit with the project rules, and the evidence. Row names: iOS rows are the table rows of §1.1 (G = generics/PAT,
P = protocol-level, M = metatypes, V = value types in containers, E = error types, T = unprojected modules,
C = Combine, S = SwiftUI, K = closures, U = tuples, R = Result, D = shortened defaults). Android rows are those of §1.2
(N = no reason, F = compile fallback, B = binder missing base, MS = Microsoft package, OB = obfuscated,
CO = companion, BG = duplicate names, KD = defaults).

### A0. Current route (baseline)

The iOS route generates an `@objc` Swift wrapper and an `ApiDefinition.cs`, and Microsoft's `bgen` binds the wrapper.
The Android route uses Microsoft's binder plus Java facades compiled with javac. Coverage is in §1.

Dart's experimental `swiftgen` uses the same shape on iOS: it generates an Objective-C-compatible Swift wrapper
automatically when the Swift API is not `@objc`, and binds the wrapper with ffigen (documented, search result:
https://docs.flutter.dev/interop/ffigen, and the swiftgen config source
https://dart.googlesource.com/native/+/HEAD/pkgs/swiftgen/lib/src/config.dart). So a second team arrived at the same
design independently; this approach is not unique to us.

### A1. Calling the Swift ABI directly from C# (no wrapper)

**How it works.** Read the Swift ABI from the compiled module (ABI JSON / `.swiftinterface` / symbols). Emit C#
P/Invokes to the mangled Swift entry points, using `CallConvSwift` with `SwiftSelf`, `SwiftError` and
`SwiftIndirectResult` for the special registers. Value witness tables and type metadata handle generics and
non-frozen value types.

**Who does it.** dotnet/runtimelab `feature/swift-bindings`, a proof of concept described as inactive (repo:
`docs/research/adoption.md` §3.7). Its fork `justinwojo/swift-dotnet-bindings` (opened:
https://github.com/justinwojo/swift-dotnet-bindings) claims bound generics, protocols with witness-table dispatch,
async with `CancellationToken`, frozen and non-frozen structs, payload enums, tuples, inout, and class hierarchies with
ARC through `SafeHandle`. It states that 94–98 % of its P/Invokes use the plain C convention and the rest
`CallConvSwift`. It requires .NET 10 and `net10.0-*` targets, its runtime matrix lists Mono full-AOT for device apps,
and its input is an xcframework.

The runtime types are documented and marked for interop tooling
(https://learn.microsoft.com/dotnet/api/system.runtime.interopservices.swift, search result).

**Would fix.** In principle G (most of the 637; PATs only partly), V, U, R, E, P, K, D. Not C or S: Combine and
SwiftUI still need adapters, so SwiftBindings also generates Swift for async.

**Costs.**

- The binding depends on the exact compiled layout. Without library evolution, every library or Xcode change needs
  regeneration. We already rebuild per version and toolchain, so this costs us little.
- UIKit subclassing from C#, C# objects implementing library delegates, and handing views to MAUI all still need the
  Objective-C runtime.
- Two lifetime systems (ARC through handles plus the GC) without the registrar's help.
- Debugging across `CallConvSwift` frames.

**Feasibility on .NET 11.** Low today:

- .NET 11 refuses Mono for iOS (NETSDK1242; repo `docs/research/upstream-status-2026-11-29.md`).
- On CoreCLR, Debug code runs in the interpreter. dotnet/runtime#136521 (opened:
  https://github.com/dotnet/runtime/issues/136521) is open: the interpreter's arm64 `CallConvSwift` stubs do not
  preserve x20/x21 and corrupt the Swift receiver. It is reproduced on the iOS Simulator, and the same code is correct
  under ReadyToRun.
- #136522 (argument-order constraint, likely by design) is open; #136523 was fixed 2026-11-19 for 12.0.0 (repo,
  upstream-status file).
- SwiftBindings has no published .NET 11 support (same file).

**Fit with the rules.** Deterministic and fail-closed generation is possible, but it would be a second binder of ours,
resting on a runtime feature with open bugs. **Evidence.** Documented (URLs above) plus inferred; nothing measured here.

### A2. Generated Swift thunks with a C ABI (`@_cdecl` / `@c`), consumed with `LibraryImport`, opaque handles

**How it works.** For each member, generate a Swift function with a C signature (pointers, integers, handles, C
structs). The function retains or releases Swift objects through `Unmanaged`, converts strings and arrays, and reports
errors through an out-parameter. C# calls it with source-generated `LibraryImport` and wraps handles in `SafeHandle`.
Callbacks become C function pointers plus a context pointer. No Objective-C and no `bgen` are involved.

**Who does it.**

- Apple's `swift-java` jextract generates Swift thunks plus Java (FFM or JNI mode). It is "under active development",
  with no API stability before 1.0 (opened: https://github.com/swiftlang/swift-java). The GSoC 2025 write-up says
  JNI mode supports generic parameters, existentials, enums and protocols (search result:
  https://swift.org/blog/gsoc-2025-showcase-swift-java/). Async support: not confirmed (not checked).
- Mozilla UniFFI (Rust → Kotlin/Swift/Python/Ruby; C# from a third party, NordSecurity `uniffi-bindgen-cs`; search
  result: https://github.com/mozilla/uniffi-rs).
- `swift-bridge` (Rust ↔ Swift through generated C headers; search result:
  https://chinedufn.github.io/swift-bridge/bridge-module/index.html).
- `@_cdecl` is being formalized as `@c` by SE-0495, "C-compatible functions and enums" (search result; the forum review
  ran until 2025-10-09: https://forums.swift.org/t/se-0495-c-compatible-functions-and-enums/82365). Whether it is
  accepted and in Swift 6.4.2: not checked; the proposal page returned HTTP 503.

**Would fix.**

- V, U and R, because value types, tuples and `Result` need no Objective-C class.
- E and P in part, because protocol-extension members are callable on an existential in a thunk.
- D: plain overloads.

Together that is about 240–400 of the 1,895 skipped (1.7–2.8 % of members). It would not fix G, because a C thunk needs
concrete types exactly as `@objc` does. M, C and S stay unfixed. Most of V/U/R/E is also reachable inside A0 with new
`@objc` rules (a tuple or optional enum can be a box), so the technology is not what blocks those rows.

**Costs.** Everything the registrar gives today must be rebuilt:

- C# classes implementing Swift protocols (delegates) need generated vtables of function pointers;
- UIView/UIViewController subclasses must still be Objective-C classes for UIKit and MAUI;
- identity caching, weak delegate retention and async completion all have to be rebuilt.

All 12,398 emitted members and 179 entry points would need re-proving. Call overhead would fall: a direct C call
instead of `objc_msgSend` plus a box (inferred, not measured, and not a bottleneck anyone has reported). NativeAOT and
trimming are fine with `LibraryImport` (inferred).

**Feasibility on .NET 11.** Yes as technology, since `@_cdecl` exists in Swift 6.4.2 (inferred from its long use).
It would be a rewrite of a working half. **Fit with the rules.** Deterministic, fail closed; no new installs. **Evidence.** Documented (prior art) plus inferred.

**Variant A2-h (hybrid).** Keep A0 and add C thunks only for members A0 skips for V/U/R. That is possible, but since
new `@objc` box rules reach the same rows with the existing machinery, I see no reason for a second ABI.

### A3. Usage-driven binding (generate only what the app's C# references)

**How it works.** Scan the app's compiled IL (or a Roslyn pass) for referenced binding members, then generate the
Swift wrapper and binding for only those members.

**Who does it.** I found no tool that does this for Swift or Kotlin. The closest is config-driven selection in Dart's
`auto_interop_generator` (an "imports" list; search result: https://pub.dev/packages/auto_interop_generator). On the
managed side, ILLink already trims unused binding members, and R8 trims Java. I searched the web once for
"usage-driven" bindings and found nothing else; that is not proof that nobody has done it.

**Would fix.** No coverage row: a member without a rule stays without one. It would reduce:

- the wrapper and binding compile time, which is at most the wrapper + binding share of a cold generation (StreamChat
  52.4 of 157 s; Mantis 3.9 of 15.4 s; the library build dominates, §1.3);
- the wrapper's share of app size (rough 4–20 %, §1.3);
- the blast radius of the compile fallback (13 dropped).

**Costs.** It is circular: the C# compiler needs the binding to see the names. The cache key would depend on app
code, so a C# edit that touches a new member would regenerate. That breaks the 0.9 s warm build and the design-time
build, and IntelliSense would show nothing before first use. **Fit with the rules.** It weakens "declaration only". **Verdict.** Not worth it as the main path. At most a Release-only shrink step, and even that is not shown to matter
(size is not a measured user complaint: `docs/research/adoption.md` §1.8). **Evidence.** Inferred.

### A4. Native source in the app project: an automated slim binding and an escape hatch

**How it works.** The developer writes a few Swift files (Android: Java) against the library's idiomatic API and
exposes a small surface. The build compiles and binds them through the same route, so the developer never writes an
`ApiDefinition.cs`, an Xcode project or a Gradle file. This covers what Microsoft's Native Library Interop asks
developers to do by hand (search result:
https://learn.microsoft.com/dotnet/communitytoolkit/maui/native-library-interop).

**Who does it.** Expo Modules (a Swift/Kotlin DSL; `AsyncFunction` with Kotlin suspend bodies; search result:
https://docs.expo.dev/modules/module-api/) and Nitro Modules (TypeScript spec, generated Swift protocol, direct Swift
↔ C++ interop; search result: https://github.com/mrousavy/nitro) both make "write a little native code" the normal
case. `NativeChannels.Maui` 0.3.0-preview.1 has hand-written Kotlin/Swift adapters behind a typed C# bridge, with 402
downloads (opened: https://www.nuget.org/packages/NativeChannels.Maui).

**What already exists here.**

- A local Swift package is a valid `NativeBindingSwiftPackage` (`README.md`). Local packages may depend on other local
  packages.
- Declarations that share a library are built into one framework with one copy of the library (`README.md`,
  `docs/research/shared-dependencies.md`).
- On Android, `AndroidJavaSource` compiles and binds project Java (`docs/design-android.md`, table in §1).

Whether a local package may depend on a remote, lock-pinned package and form a group with the declared library: not
checked in the code.

**Would fix.** Any row, but only for the members the developer writes, because it is manual. This is what answers
"the calls an app needs first are missing" (`CLAUDE.md`), whatever row they fall into. Kotlin source is excluded:
there is no Kotlin compiler without the owner's decision, so the Android hatch is Java only and cannot call suspend
functions without our facade.

**Costs.** The developer writes Swift, while MAUI developers asked for no native code (`adoption.md` §1.1). There is
an extra framework per app; it takes the same build time as a local package.

**Feasibility on .NET 11.** High; the pieces exist. **Fit with the rules.** Deterministic. Fail closed: compile errors are the developer's own and reported. Declaration
stays one item. **Evidence.** Measured for the parts that exist; inferred for the combination.

### A5. Declared generic instantiations (my addition)

**How it works.** The project lists concrete instantiations, for example `Atomic<Int>`, `ForEvery<…>`, or a concrete
conformer for a PAT. The wrapper emits one box per instantiation, as A0 already does for existentials ("generic via
existential" is a P0 check).

**Who does it.** SWIG's `%template` is the classic case (https://www.swig.org/Doc4.0/SWIGPlus.html, not checked).
Dart's swift2objc and Kotlin/Native's ObjC export have the same concrete-type limits (not checked).

**Would fix.** Part of G: 332 parent-generic + 102 generic methods + 67 generic enums + 4 subscripts, up to 505
members (3.5 %) in the corpus, and 558 of Mapbox's 752 skipped. PAT members (102) only with a declared conformer.

**Costs.** The developer must know the type arguments. There is one box per instantiation (code size), and the cache
key grows by the list.

**Feasibility on .NET 11.** Inside the current route. **Fit with the rules.** Deterministic; a bad instantiation fails the Swift compile and is dropped and listed. **Evidence.** Inferred.

### A6. Dynamic invocation driven by build-time metadata (no static bindings)

**How it works.** At build time, extract metadata (headers → binary metadata) and ship it. At run time, a generic
marshaller calls `objc_msgSend` through libffi (iOS) or JNI by name and signature (Android).

**Who does it.** NativeScript: a Clang-based metadata generator, the metadata read at startup, and libffi linked into
the runtime (search result: https://github.com/NativeScript/ios). Unity on Android: `AndroidJavaObject.Call<T>("name",
…)` and the low-level `AndroidJNI` (search result: https://docs.unity3d.com/Manual/android-jni-apis-unity.html).
Apple's guideline 2.5.2 forbids downloading code that changes functionality, not interpreting code in the bundle
(opened: https://developer.apple.com/app-store/review/guidelines/).

**iOS.** This fixes no row: Swift-only API has no Objective-C runtime entry, so we would be back to A0/A1. For
Objective-C SDKs it gives what `bgen` already gives, minus static types. A typed C# surface would have to be
generated anyway. NativeAOT needs a stub per signature, which makes it static again (inferred). Not worth it.

**Android (narrow variant A6-a).** Generate typed C# stubs only for the members Microsoft's binder drops. Each stub
calls JNI by descriptor through Java.Interop and needs no C# class hierarchy, so the CS0738/CS0535/missing-base
failures do not arise. It would fix part of N, F and B.

- Adyen, §1.2: 128 of 1,078 dropped members are reachable with member-level stubs alone.
- Another 504 become reachable if each removed owner type is re-emitted as a bare peer class without its interface
  and base list, about 59 % in all.
- The rest depend on types that are themselves unbound.

Costs: there is no C# subclassing of, or implementing, those types, and results are typed as the nearest bound type.
How the generated code calls JNI (`JniPeerMembers`) was not checked. Evidence: measured (the upper bound, by
analysis) plus inferred.

### A7. Interface-definition-first: generate both sides from one spec

**How it works.** One interface definition (Dart for Pigeon, TypeScript for TurboModules and Nitro, Rust attributes
for UniFFI) generates the caller side and native protocol stubs for the developer to implement.

**Who does it.**

- Pigeon generates Swift/ObjC/Kotlin/Java/C++, with `@async` mapped to Swift `async` and Kotlin `suspend`, and calls
  in both directions (opened: https://pub.dev/packages/pigeon).
- React Native Codegen (search result: https://reactnative.dev/docs/turbo-native-modules-introduction).
- Nitro (above).

I found no C#-first equivalent for MAUI: searched "Pigeon-like generator C# interface Swift Kotlin" on 2026-11-29; the
nearest is NativeChannels.Maui, which has hand-written adapters.

**Would fix.** The same as A4, plus one C# interface for both platforms. Third-party libraries have no spec, so the
spec is the developer's slim API, and this is A4 with a C# interface as the source.

**Costs.** It generates Kotlin stubs, which need the owner's decision; Java stubs work without one. **Verdict.** A possible later shape of A4, not a separate route. **Evidence.** Documented plus inferred.

### A8. Android: wrapper-first, a full Java facade (as on iOS) instead of binder-first

**How it works.** Generate a Java facade for each declared library, made of final classes with only Java-bindable
signatures: handles for library objects, overloads for Kotlin defaults, static methods for companions, callbacks for
suspend. Microsoft's binder then binds only the facade, so its failure modes on the library's real type graph
(interfaces, covariant returns, missing bases) are avoided.

**Who does it.** Our iOS half. On Android, jnigen generates C bindings that call Java through JNI plus Dart over FFI,
and maps suspend to async from Kotlin metadata (search result: https://docs.flutter.dev/interop/jnigen). The slim
bindings of Native Library Interop are the hand-written version.

**Would fix.** N, F, B, BG, CO and KD: up to about 8,491 attributed members plus 2,487 shortened forms in the generate
mode. Not MS or OB (Microsoft's packages are used as they are).

**Costs.**

- Twice the API surface and javac time for large libraries (Stripe 16,864 members).
- Object identity across the facade (an identity map, as on iOS).
- Library objects passed into Microsoft-package APIs must be unwrapped.
- C# implementing library interfaces needs generated adapters.

**Feasibility on .NET 11.** Yes, javac is present. **Fit with the rules.** Deterministic; no Gradle or Kotlin compiler. **Evidence.** Measured for the size of the slice; inferred for the rest.

### A9. Android: our own C# emitter from class files and Kotlin metadata (replace Microsoft's generator)

This fixes the same rows as A8 but duplicates Microsoft's binder. Microsoft's Kotlin work for value classes, suspend
and defaults is on `main` for .NET 12 (repo: upstream-status file), so ours would compete with it. Not worth it.
Evidence: inferred.

### A10. Waiting for Microsoft

dotnet/android#13581 and #13582 (merged to `main`) and #13583 (open) address value classes, defaults and suspend for
.NET 12. That covers KD and the 28 "Kotlin specifics", not N, F or B (repo: upstream-status file).
dotnet/macios#26463 and dotnet/android#12495 exclude binding generation (same file).

### A11. Pre-generated binding packages (publish the cache)

Run the generator in CI and publish NuGet packages per library version: the old Xamarin model and SwiftBindings'
prebuilt packages (repo: adoption.md §3.6). It changes no coverage. It removes the cold cost of 15–157 s per iOS
library and 30–296 s per Android app. It brings back version lag, the main pain point (`adoption.md` §1.4), and makes
us a distributor. Possible as an opt-in cache, not a route.

### Looked at, not transferable

- Kotlin Multiplatform's cinterop and Swift export run in the other direction: Kotlin consumes C/ObjC, or exports to
  Swift. Swift export is Alpha with breaking changes expected (search result:
  https://kotlinlang.org/docs/native-swift-export.html).
- Dart build hooks (formerly native assets) are now stable. They are a build-time hook that compiles or downloads
  native code and declares "code assets" (search result: https://dart.dev/tools/hooks). Our MSBuild target plus cache
  is the same idea.
- CsWinRT projects WinMD metadata into C# interop assemblies (search result:
  https://learn.microsoft.com/windows/apps/develop/platform/csharp-winrt/). The transferable idea, a shared metadata
  format between reader and emitter, is what our model plus `report.json` already is.
- Uno and Avalonia consume Microsoft's platform bindings; I found no own approach (not checked further).
- Beyond.NET (https://github.com/royalapplications/beyondnet, search result) exports .NET to Swift: the wrong
  direction.

## 3. Which rows each approach reaches

| Approach | iOS rows | iOS members (of 1,895 skipped + 134 partial) | Android rows | Android members (generate mode) | New risk |
|---|---|---:|---|---:|---|
| A1 direct Swift ABI | G (partly), P, V, U, R, E, K, D | up to about 1,400 (inferred) | – | – | .NET 11 interpreter bug (#136521); UIKit still needs ObjC |
| A2 C thunks | V, U, R, E/P (part), D | about 240–400 | – | – | rewrite of all delegate/subclass/identity machinery |
| A3 usage-driven | none | 0 | none | 0 | breaks warm build, design time |
| A4 native source in the app | any, manual | per app | any, Java only | per app | developer writes Swift/Java |
| A5 declared instantiations | G | up to 505 (+102 PAT with conformers) | – | – | developer names type arguments |
| A6-a JNI stubs for dropped members | – | – | N, F, B (part) | Adyen: 128 direct, 632 with bare owner types, of 1,078 | untyped results, no subclassing |
| A8 full Java facade | – | – | N, F, B, BG, CO, KD | up to about 8,491 + 2,487 | identity map, double surface, javac time |
| A10 Microsoft .NET 12 | – | – | KD, Kotlin specifics | about 2,515 | timing not ours |

## 4. Judgement

Nothing I found is materially better than the current route as a whole. On iOS, A1 is the only approach that reaches
generics broadly. On .NET 11 its runtime support is buggy in the interpreter that Debug builds use, Mono is gone, and
it still needs Objective-C for the UIKit and delegate cases that A0 already proves (179/179 entry points). The two
Swift ecosystems' own answers (Dart swiftgen, Apple's swift-java) use generated Swift wrappers, as we do. The skipped
iOS rows are mostly missing rules (generics, protocol-level, error types, value types in containers), not limits of
the `@objc` bridge.

Ranking:

1. **A6-a / A8 on Android: replace or bypass the binder's failures for the members it drops.** This is the largest
   measured slice in either half: 8,491 attributed members, 16 % of generate-mode members. Our facades address a much
   smaller part of it today. A6-a is cheaper; the Adyen analysis says it alone reaches 12–59 % of dropped members,
   depending on whether removed owner types are re-emitted bare. A8 reaches more but costs an identity layer. The
   experiment below decides between them.
2. **A4: native source in the app project, as the escape hatch.** It does not raise the numbers, but it is the only
   approach that guarantees "the call my app needs" for any row on both platforms. Most pieces exist (local packages,
   groups, `AndroidJavaSource`).
3. **A5: declared generic instantiations.** It is the largest iOS class (up to 505 corpus members, 558 in Mapbox), sits
   inside the current route, and costs one new item type.
4. **A2 only as rules inside A0** (box rules for tuples, optional value enums, `Result`, error-type members): about
   400 members, no new ABI.
5. Not worth it now: A1 on .NET 11 (re-check when #136521 is fixed and a .NET 11 build of SwiftBindings exists), A3,
   A6 on iOS, A7 as its own product, A9, A11 as a route.

So the result is: better only for slices. The largest is on Android (binder output failures, about 8.5k members), not
in the Kotlin constructs; the second is iOS generics (about 0.5k members).

## 5. Experiments (not run; each about a day on this Mac, no new installs, after the verification run)

**E1. JNI stubs vs bare owner types for Android dropped members.**

Inputs: the Adyen and Stripe `report.json` (JVM descriptors). Generate C# stubs for a seeded random sample of 100
dropped members per library: member-level JNI calls for bound owners, plus bare peer classes for removed owners. Add
them to the existing corpus apps and build.

- **Pass:** at least 80 % of the sample compiles and the APK builds unchanged. In addition, five such stubs called on
  our own fixture (`dev.nbexp.fixture`, read-only emulator) return the values computed in Java.
- **Fail:** below 50 %, or the APK build breaks because of the bare types (for example, duplicate Java callable
  wrappers).

Pass makes A6-a the next Android work. Fail moves the decision to A8 or to leaving the slice.

**E2. Escape hatch on iOS with zero generator changes.**

Build a local Swift package next to a test app that depends on Alamofire 5.12.2 (corpus, pinned) by URL. It exposes
one function with the full `Session.request(_:method:parameters:headers:)` signature (today bound only in shortened
form). The function builds the `URLRequest` without sending it and returns its URL, method and headers. Declare it
together with Alamofire.

- **Pass:** it generates; `NativeBinding.lock.json` pins Alamofire once; `nm` shows Alamofire's code in exactly one
  framework of the app; the simulator app reads the values back in C#.
- **Fail:** any of these needs a code change. Count the changes; more than one day of work makes A4 a design item
  rather than a documentation item.

**E3. Declared instantiations on Mapbox.**

Pick the five generic types behind the most skipped Mapbox members in its `report.json`. Hand-write the boxes the
generator would emit for one instantiation each, in a local package against Mapbox 11.26.0 (corpus-extra, pinned).
Generate and compile them.

- **Pass:** all five compile, and the members they unlock are at least 40 % of Mapbox's 558 generic skips.
- **Fail:** fewer than three compile, or under 15 % is unlocked.

Pass makes A5 worth a generator rule.

## 6. Limits of this analysis

- **Android numbers.** The Android reason table uses top-five reasons per library (508 members unattributed) from the
  .NET 10 run of 2026-11-28. The A6-a analysis uses one library from a run in progress and approximates "bound" as
  "has an emitted member".
- **Grouping.** The reason classes are my regular-expression grouping. A different grouping moves members between
  rows but not the totals.
- **External sources.** Most external facts come from search summaries, not opened pages (marked). Not checked: the
  SE-0495 status, swift-java's async support, SwiftBindings' exact calling mechanism and Known Limitations page,
  SWIG's docs, and whether NativeScript iOS apps pass App Store review today.
- **Not measured.** Call overhead of any route, an app's size without the wrapper, and NativeAOT on any real library.
