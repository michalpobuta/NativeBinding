# Design: generated Swift wrapper + first-party Objective-C binding

Status 2026-11-26: validated by hand on a toy library and on Mantis (see `reference/`), and by a coverage
measurement on 14 real libraries (`reference/measurement/results/report-2026-11-26.txt`). The generator is in
`src/NativeBinding.Tool`; where it deviates from this document is recorded in `docs/design-notes.md`, and the
latest measured results are in `verification/summary.md`.

## Idea

A pure-Swift library has no Objective-C surface, so .NET cannot bind it. We generate a thin Swift wrapper that
exposes the library through `@objc`, compile it together with the library into one dynamic framework, and let
Microsoft's `bgen` bind that. Our own code is: API reader, wrapper emitter, `ApiDefinition.cs` emitter, orchestration.

## Pipeline (iOS, one library per run for now)

1. Generate a SwiftPM package with one `.dynamic` library product that depends on the declared package
   (`exact:` version). The library is linked statically into the wrapper framework; no library evolution needed.
2. `xcodebuild` the package for `generic/platform=iOS Simulator` (and `generic/platform=iOS` when the slice is `device` or `both`; the RuntimeIdentifier decides)
   with `-derivedDataPath`, `-clonedSourcePackagesDirPath`, `-disablePackageRepositoryCache`.
   Pass 1 builds with an empty wrapper source so the library's `.swiftmodule` files exist.
3. Read the public API of the library's own Swift modules:
   - `swift-api-digester -dump-sdk` gives a structured type tree per declaration, but has NO async flag.
   - `swift-symbolgraph-extract` has `async` in the declaration text and doc comments.
   - Both carry the same USR, so join on it. (Async is also visible in the mangled name.)
   - Objective-C targets of a package need `-Xcc -fmodule-map-file=<GeneratedModuleMaps>/<Module>.modulemap`.
   - Skip: `implicit`, SPI (`spi_group_names`), internal, underscored, overrides, operators, Codable/Hashable boilerplate.
4. Build an intermediate model, apply the rules below, emit `Wrapper.swift`, `ApiDefinition.cs`,
   `StructsAndEnums.cs` and a report of every skipped declaration with its reason.
5. Pass 2 rebuilds (incremental). Copy SwiftPM resource bundles (`<Package>_<Target>.bundle`, found next to the
   framework in the products folder) INTO the framework, ship any dynamically linked binary frameworks alongside,
   then `xcodebuild -create-xcframework`.
6. Generate a binding project (`IsBindingProject`, `ObjcBindingApiDefinition`, `NativeReference`) and build it.

## Mapping rules, phase 1 (all verified at runtime on the toy library)

| Swift | Wrapper | C# |
|---|---|---|
| class | `NSObject` box holding `inner`; identity cache so the same Swift object gives the same box | class |
| struct | box with `var inner`, value copied in and out | class |
| enum without payload | `@objc enum` (Int) | `[Native]` enum |
| enum with payload | box with a `kind` enum plus optional accessors per case, static factories | class |
| protocol (no associated type) | `@objc protocol` + Swift adapter class forwarding to it; adapter retained with an associated object on the owner | `[Protocol, Model]` |
| `async` / `async throws` | method taking a completion block, body in `Task {}` | `[Async]` → `Task`, `NSErrorException` |
| `throws` | `NSError**` | exception |
| closure | block, arguments converted | `Action` / `Func` |
| actor | box, every method async | class with `Task` methods |
| Swift class deriving from an ObjC class (`UIView`, `UIViewController`, `NSObject`) | no box: members added by `extension` with `nb_`-prefixed `@objc` names; bound under the runtime name `_TtC<len><Module><len><Name>` | subclass of the UIKit type |
| global function / variable | static holder class `NB<Module>_Globals` | static members |
| default argument | extra overloads | overloads |
| `Result<T, Error>` in a completion | `(T?, NSError?)` block | `[Async]` |
| Foundation / UIKit / CoreGraphics types, `[T]`, `[K: V]`, `T?` | passed through (bridged) | existing .NET types |

Naming: every generated ObjC class is `NB<Module>_<Type>` and every selector is explicit (`@objc(sel:)`), so
`ApiDefinition.cs` is emitted from the same model and the generated `-Swift.h` is never parsed.
.NET type names for platform classes come from `[Register]` attributes of `Microsoft.iOS.dll` (e.g. `NSURL` → `NSUrl`).

## Not in phase 1 (skip and report)

Phase 2: generic types and methods (explicit instantiation or erasure to an existential), SwiftUI views
(`UIHostingController`), Combine / `AsyncSequence` adapters, tuples, async closures, Swift-only system types.
No rule: protocols with associated types, `Self` in parameter position, metatypes (a narrow rule was added later: `any P.Type`
of a library protocol with static members becomes a box class, see `docs/design-notes.md`, "Objective-C and binary modules"), key paths, result builders,
SwiftUI modifiers, subclassing a Swift class from C#.

## Known traps

- Nested struct properties: `config.appearance.colors.primary = x` must write back through the parent box,
  otherwise C# mutates a copy. A child box obtained from a parent property needs get/set closures, not its own storage.
- Delegates are weak in the library; the adapter must be kept alive by the owner, not by the box
  (built differently: the adapter is an associated object of the .NET object, one per .NET object and protocol; the owner
  holds it weakly; see `docs/design-notes.md`, "Mapping rules").
- ObjC class names are global: always prefix, never emit two classes with the same name.
- Overloads that differ only by Swift types can collide as ObjC selectors: disambiguate deterministically.

## Measured starting point

14 of 15 corpus libraries build in a wrapper-shaped package without library evolution. A rule classifier
(`reference/measurement/tools/classify.py`, an approximation, not an emitter) puts 88.8 % of 13,437 public
callable members under the phase-1 rules, 7.8 % under phase 2, 3.3 % under no rule (the classifier's approximation of
2026-11-26 with its own member definition, not the generator's recorded result: see `verification/summary.md`).
