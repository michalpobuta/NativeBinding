# iOS half: final verified state (2026-11-28)

Tree: the copy `nb-integration` (all merged work: build and cache layer, four generator hardening rounds, vendor SDK
apps, C enum values, typed references in groups, re-exported modules, resource delivery, platform wrapper accessors,
SwiftUI hosting) plus this round. Patch: `ios-final.patch` next to the copies, against `nb-integration-base2`.
Usage and rules: `README.md` and `docs/design-notes.md` of the copy, rewritten in this round as one set.

## What the iOS half does

An app lists Swift packages in its project file (`NativeBindingSwiftPackage`: git URL + exact version + products, or a
local package; optional `Id`, `Modules`). A plain `dotnet build` of the iOS target resolves the package graph (pinned in
`NativeBinding.lock.json`), builds the library, reads its public API (Swift, Objective-C/C source and binary modules,
plus the modules the products re-export), generates an `@objc` Swift wrapper and an `ApiDefinition.cs` binding, compiles
both (members the compilers reject are dropped and listed), and references `<Id>.Binding.dll` with its framework and
resource bundles. Results are cached by a key of every input; a hit starts no process. Declarations that share a library
are built into one framework, and Objective-C classes one member binds are typed in the others. Every public
declaration is in `report.json` as emitted, skipped (with the missing rule), dropped (with the compiler error) or excluded.

## Changes in this round

- **`#filePath` leak fixed.** Every generated `Wrapper.swift` starts with `#sourceLocation(file: "NB<Id>/Wrapper.swift",
  line: 2)`; the compile fallback accepts errors under that name (line numbers unchanged). StreamChat's framework no
  longer contains the work directory; the path-leak gate passes. Unit tests: `WrapperNamesItselfWithoutTheWorkDirectory`,
  `CompileErrorsAreFoundUnderTheRenamedWrapperFile` (golden `Wrapper.swift` files updated).
- **Vendor apps:** the four `// C-ENUM:` lines use the natural shape (`map.MapType = …`, `button.Style = …`,
  `SetLogLevel(level)`, `SetLoggerLevel(level)`). MapboxApp has no Info.plist token: `MapboxOptions.AccessToken`
  (made-up), full `MapInitOptions.Create(mapOptions, camera, null, localStyleJSON, 1, null)` with an initial camera,
  `OnMapLoaded.Observe` from C#, `SetCamera` read back (bearing compared to 0.001: the engine returns 29.999999999999996).
- **SwiftUI at run time:** WhatsNewApp presents WhatsNewKit's `WhatsNewView` through the generated
  `WhatsNewView.CreateViewController(whatsNew)`. Checked: the controller is
  `UIHostingController<WhatsNewView>`, its view (`_UIHostingView<WhatsNewView>`) is in the window with a non-zero frame,
  and the texts passed from C# ("NativeBinding", "Generated, Presented from C#", "Continue") are among its accessibility
  elements (UI-test accessibility automation switched on for that check only, simulator). 8/8 checks.
- **Acceptance list:** the patterns of `reference/measurement/extra/entry-points.json` (Google Sign-In, Facebook,
  Mapbox, Intercom) are in `verification/entry-points.json` as part of the optional group; `verify.sh --sdks` now also
  generates the SDKs of `corpus-extra.json`. `entry-points-baseline.json` grew from 141 to 179 patterns (everything that
  passes). Nothing removed or loosened.

## Final runs

`scripts/verify.sh --coreclr --sdks` (23:19–23:59), **exit 0**: unit tests 199/199; P0 PASS; P3 (toy on CoreCLR, .NET
11 preview 4) PASS; 8 SDKs (Google Maps, AppsFlyer, OneSignal, Firebase, Google Sign-In, Facebook, Mapbox, Intercom),
15 corpus libraries and 4 fixtures generated, every one builds, wraps and binds; 10 runtime apps PASS; P4 21/21, P5
16/16, P6 21/21; corpus totals 14,306 members, 12,398 emitted (86.7 %, 134 partially), 1,895 skipped by rule, 13
dropped by the fallback; **entry points 179/179, 21/21 libraries complete** (Kingfisher 6/6 and Mapbox 9/9 included),
0 regressions; no path leak, no publishable file with the user name.

`scripts/verify_vendor.py` (00:00–00:19), **exit 0**: 10/10 apps built and launched, **165/165 checks** (Google Maps
25, AppsFlyer 17, OneSignal 16, Firebase 23, Firebase split 8, multi-SDK 15, Google Sign-In 17, Facebook 17, Mapbox 13,
Intercom 14). Made-up keys only; the SDKs' own calls to their servers fail as expected (Mapbox: 401 for the
`mapbox://` style, recorded, not checked).

## Verified at run time vs only by compiling

At run time (simulator, iOS 26.4, Mono; CoreCLR only for the toy): the toy library, the Rules/ObjcKit/BinKit fixtures
(one check per rule), KeychainAccess, Mixpanel, Auth0, Mantis, FloatingPanel, WhatsNewKit (UIKit screen and SwiftUI
view), Stripe (configuration only), the declared-package apps (P4–P6, incl. MAUI, groups, typed group references,
resources, packed NuGet), and the eight vendor SDKs through their getting-started calls without valid keys.

Only by compiling and linking: Alamofire, Nuke, Kingfisher (incl. `imageView.Kf()`), Lottie, RevenueCat (incl.
`PaywallView` factory), Adyen, Amplitude, StreamChat; every generic instantiation box (each needs a network response);
the other SwiftUI factories; Stripe's payment flows; device builds (compiled with code signing off, never installed).

## Open limits

- Nothing built with Xcode 27.2 / `net11.0-ios` GA (not installed); CoreCLR checked on the toy library only.
- Not bound (skipped with reasons): generic SwiftUI views and views as values, `Binding<T>`, Combine/AsyncSequence,
  tuples, most metatypes, non-throwing async closures, closures taking closures, optional integers flowing from .NET into
  protocols or blocks, protocol-constrained wrapper members, C struct fields, lightweight generic classes, Swift-only
  types of another group member, inheritance between pure-Swift class boxes.
- Enum cases newer than the deployment target are not guarded by `#available` (dropped by the fallback).
- Anything that needs a valid vendor key or account is unverified; whether Apple reads a privacy manifest inside a
  nested `NBResources_<Name>.bundle` is unchecked.
- An incremental rebuild can leave a stale AOT image of a binding assembly (seen once in this round: MapboxApp built
  with `--no-run`, then rebuilt after `Main.cs` changed, aborted at start with "Failed to load AOT module
  'Mapbox.Binding' ... out of date"; cause not investigated further; P6's `aotSequence` records that a plain
  `Reference` to the same assembly behaves the same). A clean build fixed it; `verify_vendor.py` builds clean.
- Run times vary by about ±20 % between runs on this machine.
