# Design notes: where the generator deviates from `docs/design.md`, and why

`docs/design.md` is unchanged. Each note below says what the generator does instead and the evidence
(a compiler error, a runtime check, or a measured library). Evidence paths refer to a run of
`scripts/verify.sh`; per-library logs are in `.work/libs/<id>/out/logs/`.

## Reading the API

- **Isolation and async come from the symbol graph, structure from the digester.** The digester has no
  `async` and no `@MainActor`; the symbol graph prints both, including inferred isolation (`@MainActor var count`
  on a `UIView` subclass). The two are joined on USR as designed. Parameter internal names and `@escaping`
  also come from the symbol graph (the digester has labels only).
- **Weak properties:** the digester types a `weak var` as `WeakStorage` without the inner type; the type is
  taken from the getter accessor.
- **Which modules are wrapped:** the targets of the requested products (`swift package dump-package` on the
  checkout; for Objective-C and binary targets see "Objective-C and binary modules"), plus every module that one of
  them re-exports (`@_exported import X`, read from the digester dump), when X is a module of a target of the resolved
  package graph, recursively (`AddReexported` in `Build/Pipeline.Modules.cs`). That is the API `import X` gives a Swift
  developer: `import MapboxMaps` brings MapboxCommon's `MapboxOptions` and MapboxCoreMaps' `CameraOptions`,
  `import StripePaymentSheet` brings StripeCore's `StripeAPI.defaultPublishableKey`. System modules are never targets
  and are not wrapped. The `Modules` item metadata (`nbtool generate --modules A,B`) replaces the whole discovery.
  Types of any other module are not wrapped; members that use them are skipped with "type from unwrapped module …" /
  "Objective-C type … from a module that is not wrapped". Measured (re-exports added → members, emitted, seconds):
  `docs/research/build-layer-hardening.md`, "The re-export rule, measured" (Mapbox entry points 5/9 → 9/9, Stripe 12/12 →
  13/13; Stripe's binding grows fivefold, Amplitude takes 74 % longer). Kept as it is: both narrowings tried lose
  `StripeAPI.defaultPublishableKey`.

## Build

- **Plugin / macro trust.** `-skipPackagePluginValidation` / `-skipMacroValidation` are never passed. On a pass-1
  failure the manifests of all checkouts are read (`swift package dump-package`) and the targets reachable from the
  requested products are walked; only a plugin or macro *needed by them* is reported as "needs the user's trust
  decision (not built)". Plugins elsewhere in the resolved graph are recorded (`pluginsInGraph` in report.json) and
  named as context in a stall message, never as its cause. Superseded: until 2026-11-26 any stall of a graph with a
  plugin anywhere was reported as a trust decision; that was wrong for Adyen 5.27.0, whose only plugin user
  (`PayKitUI` of cash-app-pay-ios-sdk, `SwiftGenPlugin`) is not needed by `Adyen`/`AdyenDropIn`/`AdyenSession`, and which
  built without any plugin running in one run. A separate `xcodebuild -resolvePackageDependencies` step was tried
  earlier and rejected (it stalled for Amplitude too).
- **The stall was the keychain, not Xcode.** Amplitude 1.20.1 stalled in every run after
  `Checking out 1.3.3 of package 'analytics-connector-ios'`, Adyen in 3 of 4. Diagnosis by `sample` of the idle
  xcodebuild (0.67 s CPU in total, no child process, all checkouts and binary artifacts of the first package already
  on disk; `.work/stall/` during this round): the main thread sits in
  `Xcode3CommandLineBuildTool waitForRemoteSourcePackagesToFinishLoading`, and the only busy task is SwiftPM's
  `Workspace.BinaryArtifactsManager.download` -> `HTTPClient.execute` -> `CompositeAuthorizationProvider.authentication(for:)`
  -> `KeychainAuthorizationProvider.get` -> `SecItemCopyMatching` -> `SecKeychainItemCopyContent` -> decryption in
  securityd (`ClientSession::decrypt`, blocked in `mach_msg`). SwiftPM asks the login keychain for credentials of the
  binary-artifact host before every artifact download, and securityd waits for a decision about a stored item that
  nobody can give in an unattended build. Both libraries download binary artifacts (Amplitude: AmplitudeCore,
  AnalyticsConnector; Adyen: Adyen3DS2 and others), which is why the stall depended on the package and, presumably, on
  whether the download happened before or after the keychain was consulted (inferred, not observed: what securityd
  shows on screen, e.g. a keychain access prompt; nothing on the screen was looked at or touched).
  Fix: xcodebuild gets `-packageAuthorizationProvider netrc` (default; `--package-auth keychain` /
  `NativeBindingPackageAuthorization=keychain` restore Xcode's behaviour for packages whose credentials live in the
  keychain). With it Amplitude builds in 23 s and Adyen in 65 s (both generated, wrapper and binding compile). This
  machine has no `~/.netrc`, so the public artifacts are fetched anonymously. Not a retry: a retry would wait for the
  same keychain call. The option does not change the output, so it is not part of the cache key.
- **Stalls are reported as stalls, with what they wait for.** A pass-1 build without output for 5 minutes is sampled
  before it is killed (`sample <pid> 3`, read-only; full sample in `logs/pass1-stall-sample.txt`) and the failure says
  what it waits for: the keychain (`KeychainAuthorizationProvider`/`SecItemCopyMatching` in the sample), a binary
  artifact download, package loading with no known cause, or "unknown wait" with the sample's path. Evidence: Amplitude
  with `--package-auth keychain` stalled again after the same checkout line and nbtool reported "waiting for: SwiftPM is
  waiting for the keychain ..."; the trimmed sample is `verification/stall-amplitude-keychain-sample.txt`.
- **Simulator slice by default.** The xcframework contains the `ios-arm64-simulator` slice; `--device` adds a
  `generic/platform=iOS` build. The simulator slice is the one run; the declared-package step also builds
  `-r ios-arm64` (device slice generated, compiled and linked, unsigned, not installed).
- **Wrapper language mode.** The wrapper package is `swift-tools-version:5.9` (Swift 5 mode), so Sendable and
  isolation-crossing diagnostics of Swift 6 are warnings, not errors.
- **Compile fallback** is per member variant (`usr#n`) or per type (`usr`): each Swift error line is mapped to the
  generated member that owns that line; the owner is dropped and recorded with the compiler message; members that
  use a dropped type are dropped as dependents in the next generation. Link errors (a symbol a header declares but no
  linked binary defines, Mapbox's `…ToString` C functions) are mapped to the members whose lines name the symbol. The
  same applies to the binding (C#) build, where errors in bgen output are mapped back through the nearest
  `[Export ("selector")]`. Errors that belong to no member (header) stop the run instead of being guessed around.
- **The wrapper names itself `NB<Id>/Wrapper.swift`.** Its first line is `#sourceLocation(file: "NB<Id>/Wrapper.swift",
  line: 2)`. A library parameter that defaults to `#filePath` (StreamChat `AudioRecorderError.unknown(file:line:)` and
  similar) is evaluated at the call site, which is the wrapper's shortened default-argument variant, and no compiler
  option remaps `#filePath` (`-file-prefix-map` covers debug info and `#file` only). Without the directive the absolute
  work directory ended up in StreamChat's wrapper binary (path-leak gate of `scripts/verify.sh`) and the bytes depended
  on the work directory. `line: 2` keeps the reported line numbers equal to the physical ones, and the fallback accepts
  errors under either file name. Unit tests `WrapperNamesItselfWithoutTheWorkDirectory`,
  `CompileErrorsAreFoundUnderTheRenamedWrapperFile`; StreamChat's framework no longer contains the path.

## Mapping rules

- **`throws` (synchronous)** maps to the Objective-C error convention (`NSError**`). bgen has no automatic
  exception for that convention, so C# gets `out NSError error` (and `bool` for Void). Throwing functions that
  return a scalar return `NSNumber`, because `@objc` cannot throw and return a non-object value
  (Swift: "throwing method cannot be marked @objc because it returns a value of type 'Int'").
  `async throws` maps to a completion `(T?, NSError?)` with `[Async]`, which bgen turns into `Task<T>` throwing
  `NSErrorException`, as designed (toy check "async throws").
- **Optional value types** (`Int?`, `Bool?`, `CGFloat?`, …) map to `NSNumber?`; optional C structs and
  optional payload-free enums have no rule (`optional X (not an object type)`).
- **Struct boxes always store their value behind get/set closures** (`nbGet`/`nbSet`). An owned box keeps the value
  in a small reference cell; a child box returned by a struct-typed property reads and writes through its parent.
  This is the "nested struct write-back" trap; it is applied when the property is settable and not
  `@MainActor`-isolated (otherwise the getter returns a copy, which is also what Swift does for a `let`).
  Evidence: Stripe runtime checks `config.Appearance.Colors.Primary = red` and
  `config.Appearance.Font.SizeScaleFactor = 1.25` read back correctly; assigning a box copies (value semantics).
- **Class boxes** use `init` (C# constructors) for public initializers and register the new box in the identity
  table; the toy's hand-written `create()` is not needed. **Failable initializers** become static `Create…`
  factories returning `null` on failure (C# constructors cannot return null). Initializers of Swift classes that
  derive from Objective-C classes become `nb_create…` factories, as in the reference.
- **Default arguments** produce n+1 variants (all defaulted parameters present, then dropping them from the
  end), not all 2^n combinations. A reduced variant whose labels equal another overload's is skipped
  ("ambiguous with another overload once default arguments are omitted"): Stripe's two
  `presentPaymentOptions(from:completion:)` overloads made `presentPaymentOptions(from:)` ambiguous in Swift.
- **Generic methods**: phase 2 in the design, except one narrow case needed by the toy check: generic parameters
  constrained only to `Hashable` and used only as parameters are erased to `AnyHashable` (`NSObject` in C#).
- **Protocols.** Requirements become an `@objc` protocol; an adapter (library protocol → .NET object) and a proxy
  (.NET-facing object for a library value) are generated, so values round-trip in both directions.
  - A Void requirement that has a default implementation in a protocol extension becomes `@objc optional`; when
    the .NET class does not implement it the adapter does nothing, i.e. the library's default body is not run.
    Requirements returning a value stay required. (Mantis: the C# handler implements only `DidCrop` and
    `DidCancel`, the other 11 requirements are optional.)
  - Weak delegate properties: the adapter is an associated object of the .NET object (one per .NET object and
    protocol; the owner holds it weakly) and holds the .NET object weakly; a strong property or a parameter gets a strongly
    holding adapter. Only a non-optional, non-throwing result called after the .NET object was released still stops
    (`nbReleased`, there is no value to return); optional results return nil and throwing ones throw (see
    `docs/research/hardening-ios-generator.md`, sections 1 and 2).
  - Adapter bookkeeping is `nonisolated`: an adapter conforming to a `@MainActor` protocol inherits main-actor
    isolation. Evidence: Mantis `CropViewControllerDelegate`, "call to main actor-isolated initializer
    'init(_:weak:)' in a synchronous nonisolated context".
  - No adapter (superseded, see "Rules added after the entry-point review"): protocols whose `Self` must inherit
    from a class (`protocol CropToolbarProtocol: UIView`; the compiler requires the adapter to be a `UIView`),
    protocols refining non-library protocols, static or generic requirements. Such protocols are now protocol
    boxes (library values only) instead of being skipped; throwing and async requirements now have an adapter.
  - Collections of protocol existentials: Objective-C collections are bridged into `[P]` / `[String: P]` with a
    forced cast per element, which cannot check a Swift protocol (Mixpanel's first attempt,
    `[String: NBMixpanel_MixpanelType]`, would trap or mis-wrap). Superseded by the checked collections below.
- **Payload-free enums** convert by `switch` (not `rawValue`, which may be a String or absent). Enums with
  non-public (SPI / underscored) cases are skipped because no exhaustive conversion exists (Stripe
  `IntentConfiguration.SetupFutureUsage`, "'none' is inaccessible due to '@_spi' protection level").
  Static members of such enums go to a holder class `<Enum>Members`; instance members have no rule yet.
  Caseless enums (namespaces) become a class with static members.
- **Enums with payloads:** the box has `Kind`, one optional accessor per payload element (scalars as `NSNumber`)
  and static `Create<Case>` factories. A payload that cannot be built from C# (e.g. a Swift error) keeps its
  accessor and loses only the factory ("no factory: …" in the report).
- **Swift error types** are surfaced as `NSError` (`e as NSError`) where they flow out; they cannot be created from
  C#. Their own members are not bound.
- **Names.** Objective-C classes are `NB<Module>_<Outer>_<Inner>`; the binding namespace is `<Id>Binding`; nested
  Swift types are flattened in C# (`PaymentSheet.Configuration` → `PaymentSheetConfiguration`). Selectors whose
  first piece collides with `NSObject` or an ARC method family (`new…`, `copy…`, `init…`) get an `nb_` prefix.
  A first argument label that is a preposition is appended without `With` (`image(for:)` → `imageFor:`).
  Swift wrapper members are named `nb_…` / `nbs_…` so they cannot collide with the library's own names.
- **Imports.** Modules of Objective-C/C types used in signatures are imported by the wrapper (Stripe needs
  `PassKit` for `PKPaymentButtonType`).

- **Found by the corpus run** (each became a rule or a fix; the static write-through, `init() throws`, `@autoclosure` and generic-overload cases have regression tests on the `Mini` fixture):
  - `DispatchQueue` is `OS_dispatch_queue` in Objective-C and has no `[Register]` in Microsoft.iOS; it maps to
    `CoreFoundation.DispatchQueue` (Alamofire: 128 members were skipped before).
  - Closures with a protocol-typed parameter or result have no rule: bgen's block trampolines cannot convert the
    protocol interface (Nuke: `CS1503` in `Trampolines.g.cs`, outside any member, so the binding failed).
  - `@autoclosure () -> T` parameters take a `T` (Kingfisher, Lottie).
  - Throwing functions that return an optional: `nil` is the Objective-C error signal, so the `throws` convention
    cannot be used (KeychainAccess, Auth0). Superseded: explicit error out-parameter, see below.
  - `init() throws` becomes a `create` factory: it cannot override `NSObject.init()` (StreamChat).
  - Swift classes with a generic ancestor (`UIHostingController<V>`, StreamChat's `NavigationRouter<T>`) have no
    Objective-C name to bind. Superseded: factories returning the nearest platform ancestor, see below.
  - bgen adds `Appearance` to every `UIView` subclass; generated members with that name are renamed
    (FloatingPanel `SurfaceView.appearance`). The C# fallback now attributes `CS0102` to the member with the
    duplicated name instead of the nearest `[Export]`.
  - A generic overload does not make a reduced default-argument variant ambiguous (Swift prefers the non-generic
    one): Mantis `cropViewController(image:)` must stay bound.

## Rules added after the entry-point review

The acceptance list `verification/entry-points.json` (checked by `scripts/check_entry_points.py`) showed libraries
that could not be used although most members were bound. Each rule below is fail-closed: what it cannot do is
skipped with a reason. Unit tests are in `tests/NativeBinding.Tool.Tests/RulesTests.cs` on real dumps of
`tests/fixtures/RulesPkg`; runtime checks in `tests/apps/RulesApp` and the library apps named below.

- **@objc protocols of the library are bound directly** (no wrapper protocol, adapter or proxy). The protocol's
  runtime name is its explicit `@objc(Name)` from the symbol graph (RevenueCat's `PurchasesDelegate` is
  `RCPurchasesDelegate`), otherwise Swift's mangling `_TtP<module><name>_` — the USR carries the source-level name
  (`c:@M@FloatingPanel@objc(pl)FloatingPanelLayout`), which is not what the runtime registers: the generated header
  says `SWIFT_PROTOCOL("_TtP13FloatingPanel19FloatingPanelLayout_")`, and with the USR name a C# class did not
  conform at runtime (RulesApp: `view as? (UIView & Labeled)` failed; FloatingPanel's calls worked anyway because
  they dispatch by selector). Every requirement's selector is the end of its USR (`(im)sel`, `(py)name`);
  `Optional` in the declaration attributes marks optional requirements. A requirement's types must
  have the same Objective-C representation in the library and in the binding (identity mappings, NSArray /
  NSDictionary / NSSet of them, @objc enums with known values); otherwise an optional requirement is left out with
  its reason, and a required one makes the whole protocol skipped (a .NET implementation would miss a selector).
  Static, async and throwing requirements of @objc protocols have no rule. Runtime: FloatingPanelApp
  (C# `FloatingPanelLayout` and `FloatingPanelControllerDelegate` called by Swift), RulesApp (`RLSizing`).
- **@objc enum values from the generated header.** Neither the digester nor the symbol graph has raw values
  (checked: `case left = 5` prints as `case left` in both). The pipeline copies the library's compiler-generated
  `<Module>-Swift.h` into `api/` and reads `typedef SWIFT_ENUM(...) { NameCase = value, ... }`; the case's
  constant name is the end of its USR. With values known, the wrapper enum and the C# enum use the library's
  values, so the same C# enum fits wrapper members and direct Objective-C members. Without the header (the unit
  fixtures except Rules) nothing changes. Runtime: RulesApp (`Edge` = 1, 5, -2), FloatingPanelApp.
- **Protocol lineage and protocol boxes.** An adapter (a .NET implementation) now includes the requirements of the
  library protocols the protocol refines and is generated when every requirement is mappable. When it is not
  (a non-library refinement such as `CustomStringConvertible`, a superclass constraint, `Self` in a requirement,
  an unmappable requirement), the protocol becomes a *protocol box*: a class holding `any P` with the members of
  P and of the library protocols it refines (requirements and protocol extension members; static members,
  initializers and extension members with constraints other than `Self : P` are skipped). C# sees a class, so
  only values the library handed out can be passed back — a .NET object cannot be passed where the library
  expects an implementation. A requirement whose protocol extension repeats it with default arguments is bound
  through the extension member (reported as such). Runtime: Auth0App (`webAuth(clientId:domain:)`, builder
  methods, `CredentialsManager(authentication:)`), RulesApp (`Builder`, `Greeter`).
- **`Self` results.** In a member of a class, struct or box, a result of type `Self` is converted out like the
  type itself (it cannot be converted in). This binds builder APIs (`DataRequest.validate()`, `WebAuth.scope(_:)`)
  and static factories (`ChatChannelListVC.make(with:)`). Runtime: RulesApp (`Counter.bump()` returns the same box).
- **Throwing and async requirements in adapters.** A throwing requirement becomes an `@objc ... throws`
  requirement (`out NSError` in C#; a non-object result goes through `NSNumber`; an optional result has no rule
  because nil is the error signal). An async requirement becomes a requirement with a completion block, awaited by
  the adapter with a checked continuation (a missing value without an error resumes with an error). That block is
  called by .NET, and bgen's trampoline for an `Action<string, NSError>` throws `ArgumentNullException ('arg1')` for
  a null value (RulesApp), so the completion gets its own C# delegate type with `[NullAllowed]` parameters
  (`SourceFetchCompletion`). Runtime:
  RulesApp (`Source.load` error and `Source.fetch` value and error from C#).
- **Checked collections of protocol existentials** (`[P]`, `[String: P]`, P a library protocol). The wrapper takes
  `[Any]` / `[String: Any]` (C# `NSObject[]` / `NSDictionary`) and converts each element with `nbCast_P`: a .NET
  implementation or box of P, a value that conforms directly, or a bridged Foundation value whose Swift type
  conforms (String, Date, URL, Data, UUID — tried explicitly because a bridged `NSString` does not cast to a
  protocol `String` conforms to: verified with a test program, `NSTaggedPointerString -> NO`). Numbers are accepted
  only when `NSNumber` itself conforms (as in Mixpanel); a Swift numeric conformance alone is not used, to avoid
  guessing Int vs Double vs Bool. Any other element makes the wrapper throw before the library is called: the
  member gets `out NSError` in C#. A settable property with such a type is read-only plus a checked setter method
  `SetX(value, out NSError)` (a setter cannot fail visibly).
  Out of the library, elements are handed out as `Any` (a .NET implementation comes back as itself).
  Runtime: MixpanelApp (`registerSuperProperties` read back, `track(event:properties:)`, a `UIView` value rejected
  with nothing registered), RulesApp.
- **Throwing function returning an optional:** an explicit `NSErrorPointer` parameter instead of the `throws`
  convention; `nil` with no error is a legal result. The same form is used when only a checked conversion makes a
  function with an optional result throw. Runtime: KeychainApp (missing key → null, no error; set/get round
  trip), RulesApp.
- **Class with a generic ancestor** (`WhatsNewViewController: UIHostingController<WhatsNewView>`): its
  initializers become static factories returning the nearest platform ancestor (`UIViewController`); instance
  members are skipped (the object cannot be checked when handed back). Runtime: WhatsNewApp, RulesApp.
- **C# constructor collision:** an initializer whose C# parameter types repeat another one's becomes a static
  `Create` factory (Stripe `PaymentSheet.init(setupIntentClientSecret:configuration:)`). Runtime: RulesApp.
- **Async closures the library calls** (`() async throws -> String`). bgen cannot bind a block that takes a block:
  it writes `System.Action`2[...]` into `Trampolines.g.cs` (CS1026/CS1056, outside any member; seen with Nuke and
  Stripe), so the .NET block gets a completion *object* (`NB<Id>_Completion`, C# `AsyncCompletion`) as its last
  argument. The wrapper awaits it, checks the value's type (wrong type → error), ignores a second completion, and
  resumes with an error when the object is released without being completed. Non-throwing async closures have no
  rule (a failure could not be reported). Runtime: RulesApp (value, wrong type, error, released).
- **Closure returning `Result<Void, Error>`** (Alamofire `Validation`): the .NET block returns an `NSError`, null
  for success. Other `Result` results have no rule. Runtime: RulesApp.
- **Class & @objc protocol composition** (Nuke `ImageDisplayingView = UIView & Nuke_ImageDisplaying`, a typealias
  printed without a USR, resolved by name): C# passes the class, the wrapper checks the composition with
  `nbCheckedCast` and throws otherwise. Runtime: RulesApp.
- **@objc classes of other modules of the package** (StripePayments `STPPaymentMethod`, StripeCore `STPAPIClient`):
  passed as `NSObject`, checked by the wrapper when handed back. Binding them by their Objective-C name was tried
  first and abandoned: the app link failed with `Undefined symbols ... _OBJC_CLASS_$_STPAPIClient` (the static
  registrar references the class symbol, which the wrapper framework does not export). Runtime: RulesApp (`RBToken`).
- **Concrete instantiations of generic library types** reachable from non-generic signatures
  (`AFDataResponse<Data>` = `DataResponse<Data, AFError>`, `any Requestable<UserProfile, AuthenticationError>`): a
  box per instantiation (struct/class box, or protocol box for a protocol with primary associated types, whose
  names come from the symbol graph's `protocol Requestable<ResultType, ErrorType>`), with the generic parameters /
  `Self.X` substituted. A member declared under extra requirements is bound only when each one is literally
  satisfied by the arguments. Generic classes with a superclass, generic enums, open generics and nesting deeper
  than one level stay skipped. The generic declaration's members are reported as emitted "bound only for the
  instantiation ...". One box per distinct instantiation: a first naming dropped `?`, so `DataResponse<Data?, AFError>`
  and `DataResponse<Data, AFError>` shared a box and the compiler rejected the calls ("cannot convert value of type
  'AFDataResponse<Data>' ... to 'DataResponse<Data?, AFError>'"); names now keep optionals apart. Members declared
  in constrained extensions whose constraint the digester does not print (vars) are left to the compiler: StreamChat
  shows such drops in the fallback log ("static property 'replyCount' requires the types 'ChatChannel' and
  'ChatThread' be equivalent"). Compile only (no runtime check: every instantiation in the corpus needs a network response
  to be produced).
- **Smaller fixes found on the way:** `Set<Int>` & co. bridge to `NSSet` like `[Int]` to `NSArray`; a
  zero-argument default-argument variant with the name of a property is skipped (Nuke `withDataCache`, "invalid
  redeclaration"); in protocols, a C# method `GetX`/`SetX` and a property `X` clash in bgen's `_GetX` helpers
  (Kingfisher CS0111 in a generated file, which stopped the binding), so one is renamed; Objective-C protocol
  members are named from their selector (`floatingPanel:layoutForTraitCollection:` →
  `FloatingPanelLayoutForTraitCollection`).
- **Metrics.** `report.json` has `fullSignature` for every emitted callable member (false when only shortened
  default-argument variants are bound) and `members.emittedPartially`; `verification/summary.md` shows it as its
  own column and runs the entry-point check at the end of every verify run.

## Declaring a package in the project file (NativeBinding.Build)

The product step: an app declares Swift packages as items and a plain `dotnet build` produces a working app.
Evidence: `scripts/verify.sh` step P4 (`tests/declared`, logs in `.work/declared/logs/`, results in
`verification/summary.md`).

- **Item shape.** `NativeBindingSwiftPackage` with `Include` = git URL, `Version` = exact `x.y.z`, `Products` =
  `;`-separated, optional `Id` (default: last URL/path segment split on non-alphanumerics and capitalised, so
  `Auth0.swift` -> `Auth0Swift`), optional `Modules` (`;`-separated module names that replace module discovery). It mirrors `AppleSwiftPackageReference` (dotnet/macios#26463) so a later move is a
  rename. A local package is an `Include` that is not a URL (a directory with `Package.swift`, relative to the
  project); it must have no `Version`. Ranges, branches, missing `Products` and non-identifier Ids are NB1002.
  Products are sorted before generation and key computation, so their order does not matter.
- **Delivery.** NuGet package `NativeBinding.Build` (`src/NativeBinding.Build`): `build/NativeBinding.Build.props`
  (tool path), `build/NativeBinding.Build.targets` (the target) and nbtool under `tools/net10.0/` (built in Release with
  `DebugType=none`, so the package holds no PDB and no local path; the verify step checks every file of the .nupkg for
  the user name). Author "NativeBinding", no repository URL. Packed into `.work/feed`, consumed through
  `tests/declared/nuget.config`; NuGet extracts it under `.work/declared/packages` (the user's packages folder is only a
  read-only fallback), because the package is re-packed with the same version during development.
  `nbtool` gets `RollForward=Major` because the SDK building the app may be newer than .NET 10.
- **Reference flow.** Target `NativeBindingResolve`, `BeforeTargets="ResolveAssemblyReferences"`, condition
  `TargetPlatformIdentifier == ios` (other TFMs never enter it: P4 multi-target step builds `net10.0;net10.0-ios` and the
  target runs once). It runs `nbtool resolve` with Exec (the `dotnet` running the build, `DOTNET_HOST_PATH`), which writes
  `references.txt`, `messages.txt`, `errors.txt` into `obj/.../nativebinding/`; the target adds each dll as a `Reference`.
  The iOS SDK picks up the sidecar `<Id>.Binding.resources.zip` for any `ReferencePath` (Xamarin.Shared.targets:
  `Exists('%(RelativeDir)%(Filename).resources.zip')`), so the framework reaches the app bundle through the existing
  native-reference pipeline; nothing else was needed (`DeclaredApp.app/Frameworks` holds `NBMantis.framework` and
  `NBKeychainAccess.framework`).
- **Generation inputs from MSBuild.** `TargetFramework` (binding project TFM), `RuntimeIdentifier` (slice),
  `SupportedOSPlatformVersion` (minimum iOS), `NETCoreSdkVersion` (pinned with a `global.json` next to the generated
  binding project so the nested build uses the same SDK), `_PackageVersion` of the iOS SDK and the matching
  `Microsoft.iOS.dll` reference assembly (Objective-C name lookup) instead of the hard-coded pack path.
- **Slices.** `iossimulator-arm64` -> simulator, `ios-arm64` -> device (the API is still read from a simulator build;
  the xcframework then contains only the device framework), no RID -> both. Other RIDs (x64) are NB1003: the generator
  builds `ARCHS=arm64` only.
- **Cache.** Entry `<cache>/v1/<Id>-<20 hex of SHA-256>/` with `lib/<Id>.Binding.dll` + `.resources.zip`,
  `report.json`, `key.txt` (the canonical key text), logs, the generated Swift wrapper and binding sources. Key
  (`Integration/CacheKey.cs`, unit tests in `CacheKeyTests`): format version, SHA-256 of `nbtool.dll`, Id, git URL +
  version or local directory name + content hash (`.build`, `.swiftpm`, `.git`, `.DS_Store` ignored), products, minimum
  iOS (`17` = `17.0`), TFM, slice, Xcode version + build (`Xcode.app/Contents/version.plist`), Swift compiler version
  (the `// swift-compiler-version:` line of the toolchain's own `.swiftinterface` files, plus `TOOLCHAINS`), SDK version,
  iOS pack version. All of it is read from files: a hit starts no process (`xcodebuild -version` / `swift --version`
  would have broken "a second build must not start xcodebuild or swift"). Not in the key: app, obj/bin, configuration,
  cache location, location of a local package. Concurrency: an exclusive `FileStream` lock per key
  (`locks/<entry>.lock`, `flock` on macOS, released when the process dies), re-check after acquiring, generation in
  `tmp/<entry>-<pid>/`, publication by one `Directory.Move` (rename) of a complete directory; leftovers of killed runs
  are deleted under the lock. Failures are not cached. Default location `~/Library/Caches/NativeBinding`
  (`NativeBindingCacheDir`, `$NATIVEBINDING_CACHE_DIR`); on this Mac `tests/declared/Directory.Build.props` sets
  `.work/nbcache`, and every verify build goes through it (the per-user location was never written).
  Observation: an iOS *library* resolves the iOS 26.0 SDK pack and an app the 26.4 pack, so a library and an app with the
  same declaration have different keys (P4 multi-target step: a miss although the app had the entry). That is what
  the key promises (pack version), not a bug.
- **Proof that a hit starts nothing.** Every process nbtool starts goes through `ProcessRunner` (the only
  `Process` use in the tool), which prints `NativeBinding: start <file> <args>` to the build output (normal verbosity).
  P4 counts those lines and every log line mentioning xcodebuild: 18 / 8 in the cold build, 0 / 0 in the warm, wiped
  and C#-edit builds, and the entries' `key.txt` mtimes are unchanged.
- **Design-time builds** pass `--lookup-only`: a hit adds the references, a miss is one low-importance line and no
  error, and nothing is created in the cache (P4 runs `ResolveAssemblyReferences` with `DesignTimeBuild=true` against
  the real cache and against an empty directory). Only `DesignTimeBuild` is recognised; whether Rider sets it for its
  design-time builds was not checked (inferred from MSBuild conventions only).
- **Errors.** One MSBuild error per failed package, code NB1000-NB1008 (list in `docs/reference-ios.md`), from `errors.txt` through
  the `Error` task.
  Tried and abandoned: canonical `error NBxxxx:` lines on nbtool's stdout parsed by Exec. With exit code 1 Exec adds
  MSB3073, with exit code 0 it adds MSB3077, and with `IgnoreExitCode` the build continued into `CoreCompile` and added
  CS0246 for the missing namespace (all three seen in P4 logs during development). A batched `Error` task stops after
  its first batch, so all errors but the last are logged with `ContinueOnError="ErrorAndContinue"` and the last one
  stops the build. NB1001 names the stage, the first compiler error and the path of `nbtool.log` copied to
  `obj/.../nativebinding/<Id>/` together with the per-step logs. Skipped members are one high-importance message per
  package with the counts and the path of `report.json`, which is copied to the same directory on every build.
- **Nested build environment (the known trap).** Measured with `env` inside an Exec task of SDK 10.0.303: MSBuild
  adds `DOTNET_HOST_PATH`, `MSBuildExtensionsPath`, `MSBuildSDKsPath`, `MSBuildLoadMicrosoftTargetsReadOnly`,
  `MSBUILDUSESERVER`, `MSBUILDFAILONDRIVEENUMERATINGWILDCARD`, `_MSBUILDTLENABLED`. A nested `dotnet msbuild` in a
  directory whose `global.json` pins SDK 10.0.201 reported `MSBuildBinPath=.../sdk/10.0.201` but
  `MSBuildExtensionsPath`/`MSBuildSDKsPath=.../sdk/10.0.303` and `NETCoreSdkVersion=10.0.303`: the 10.0.201 engine
  loaded the outer SDK's targets. With those variables removed it reported 10.0.201 throughout. (The build itself
  succeeded either way here; the mix is the failure mode.) Rule in `ProcessRunner`: every variable whose name starts
  with `MSBUILD` or `_MSBUILD` (any case) and `DOTNET_HOST_PATH` is removed for every child process; nothing else.
- **Device build.** `dotnet build -r ios-arm64` stopped at `_DetectSigningIdentity` ("Could not find any available
  provisioning profiles for DeclaredApp on iOS"; the iOS SDK's own detection, which reads the keychain). With
  `-p:EnableCodeSigning=false` (an iOS SDK property; no identity, keychain or profile touched) it compiles and links:
  `DeclaredApp`, `NBMantis`, `NBKeychainAccess` are arm64 with `LC_BUILD_VERSION platform 2` (iOS device), the bundle
  is "not signed at all". It was not installed on a device.
- **.NET MAUI.** SDK 10.0.303 builds MAUI here: `packs/Microsoft.Maui.Sdk/10.0.20` is installed (the 10.0.300
  band's `InstalledWorkloads` lists only `ios` and `wasm-tools`, read from `metadata/workloads/`; no workload command
  was run), `Microsoft.Maui.Controls 10.0.20` resolves from the existing packages folder. `MauiDeclaredApp` (iOS target
  only, same two declarations) builds from the cache and runs on the simulator: keychain round trip and the Mantis
  crop screen presented over the MAUI page.
- **Shared dependencies** (added 2026-11-27; measurement, options and evidence in
  `docs/research/shared-dependencies.md`). Two declarations whose packages depend on the same library used to embed it
  twice, once per framework: measured on `tests/fixtures/SharedDeps`, the app launched with `Class SCToken is implemented
  in both ...`, each framework had its own counter, registry and resource bundle, and an object from A's binding passed
  into B's failed B's cast (`a value of type Token is not SharedCore.Token`). Now every pipeline run writes `graph.json`
  (linked package targets and binaries, dynamic frameworks, resolved packages, exported Objective-C classes and Swift type
  descriptors); `nbtool resolve` groups declarations that link a common target (connected components) and builds one
  framework per group from the members' already compiled wrappers and binding sources (`Pipeline.Group.cs`,
  `Resolver.Groups.cs`, `Integration/SharedDependencies.cs`), cached under a key made of the members' keys. A type still
  exported by two final frameworks is NB1006. P5 of `scripts/verify.sh` (`--only shareddeps`) checks it.
- **Typed references inside a group** (`Pipeline.GroupTypes.cs`). Every generation writes `types.json`: the Objective-C
  classes and protocols its binding declares, with namespace and assembly. In a group, each member is generated again
  from the API dumps in its entry with the other members' `types.json` as input (`nbtool emit --external`), so a class
  another member binds is that member's C# type (`SharedCoreBinding.Token` in FeatureA's and FeatureB's signatures)
  instead of `NSObject` with a checked cast, and the member's binding references the owner's. It falls back to the
  members' own sources when a member's generation cannot be reproduced byte for byte from its entry, when the references
  form a cycle, or when the typed group does not build. Swift-only types of another member (boxes) stay unbound.
  P5: `tests/declared/SharedTypedApp` on the simulator.
- **Not done.** No incremental `Inputs/Outputs` on the target: nbtool runs on
  every build (about 0.3 s for two packages on a hit). iOS libraries without a RuntimeIdentifier get both slices (not
  measured).

## Build and cache layer after the review (2026-11-27)

Details, measurements and what is not done: `docs/research/build-layer-hardening.md`.

- **Native configuration** follows the app's: `Debug` only for the app's `Debug` configuration, `Release` (`-O`, no
  `DEBUG`) for every other one; part of the key. `nbtool generate` defaults to Release. Supersedes "everything is built
  in Debug" (review A2).
- **Pinned graphs**: `pins.json` per entry, pins in the key, `NativeBinding.lock.json` per project,
  `-onlyUsePackageVersionsFromResolvedFile` when building from the lock, resolution without a build when a declaration
  has no record, `NativeBindingLockMode=locked` for CI (NB1007) (review A3).
- **Entries**: `files.txt` (hash and size of every file under `lib/` and `app-resources/`) checked on every hit (B1);
  binding assembly deterministic and without PDB or paths, framework binary without debug map (`strip -S`) or ad-hoc
  signature, source paths prefix-mapped (and `#filePath` through the wrapper's `#sourceLocation`, see "Build"),
  `.resources.zip` normalized, so one key gives one set of bytes (B2); `licenses/` of the graph; the binding's XML
  documentation (`<Id>.Binding.xml`, from the Swift and Objective-C doc comments) next to the assembly, copied into the
  app's output with the reference.
- **Nothing of the repository the cache is in** (2026-11-30). The .NET SDK asks git for the commit of the repository a
  project lies in and appends it to the informational version (`1.0.0+<commit>`), and `dotnet pack` writes it into the
  nuspec (`<repository type="git" commit="…" />`). The binding project is built under the cache directory, so with a
  cache inside a git working tree (ours under `.work/`; a user's when they keep the cache in their repository, on CI
  for example) the binding assembly carried that repository's commit: the same declaration gave other bytes after a
  commit. With the default cache under the home folder there is usually no repository above it and nothing was
  appended. Found when a commit was made in this checkout between the two generations of P6's "regenerated entry"
  step, which failed on it; all 258 binding assemblies the run left (both platforms) named a commit, and the two
  packages of `nbtool pack` named it in their nuspec. The three generated projects (iOS binding, Android binding, the
  pack project) now set `EnableSourceControlManagerQueries=false`, an empty `SourceRevisionId` (an environment
  variable of that name would do the same) and, for the bindings, `IncludeSourceRevisionInInformationalVersion=false`;
  the pack project also clears `RepositoryCommit`. Proven on built files, not on the project text: P6 keeps its cache
  in a git repository of the run's own (`scratch_commit` in `scripts/verify.py`, isolated from the user's git
  configuration and never searching parent directories) and makes a second commit before the entry is generated
  again, so the byte-identity step always compares two commits; a control step builds a plain class library in that
  repository and requires it to carry the commit (otherwise finding none in our files would prove nothing); two more
  steps require that no binding assembly the run wrote and neither package (one packed with its output folder inside
  that repository) names a commit or a repository. The Android determinism step does the same with the first of its
  two cache directories. Assemblies an earlier run left in a kept `.work/` (`--only`) are counted, not gated: another
  build of the tool made them.
- **Resources**: SwiftPM resource bundles of a declared package are listed in `resources.txt` by `nbtool resolve` and
  added by the targets as the app's own `BundleResource` items, so they land at `<App>.app/<X>.bundle` as in an Xcode
  app (vendor SDKs look there; SwiftPM's `Bundle.module` finds them too). The same layout is used by a packed NuGet
  (`nbtool pack`, the package's `build/` targets) and by the generated binding project. P6 checks all three, including
  the first build after one that failed in C# (the iOS SDK's own resource step skips the bundles then; ours does not).
- **MSBuild**: `Microsoft.iOS.dll` from the resolved targeting-pack reference, NB1008 instead of a fallback path (B4);
  design-time builds in `nativebinding/design-time/`, result files renamed into place (B5); result files deleted before
  nbtool runs, arguments through `args.txt` instead of the shell, Swift-literal escaping in manifests, NB1009 (NB2001 until
  the Android side took the NB20xx range) for other
  Apple TFMs (B6).

## Rules added in the hardening and integration rounds

Details, counts and the evidence of each rule: `docs/research/hardening-ios-generator.md` (rounds 1 to 4) and
`docs/research/build-layer-hardening.md` ("Integration round").

- **C enums (NS_ENUM, NS_CLOSED_ENUM) cross as their raw value.** Neither the digester nor the symbol graph has the
  values; the pipeline asks clang (`Build/Pipeline.EnumValues.cs`: a translation unit that imports the module and an
  `-ast-dump=json` of an enum built from the constants) and writes `<Module>.cenums.json`. When every constant of an
  enum has a value, the enum is bound as the library type itself: the C# enum has the Objective-C values and underlying
  type (`OKColor.Red = 1, Green = 2, Blue = 4`), any integer round-trips, properties are plain settable properties and
  methods keep their natural signature (`map.MapType = GMSMapViewType.Hybrid`). Without the values (the step failed for
  that module) the enum keeps the checked case-by-case conversion (`NBUnknown` case, `SetX(value, out NSError)`).
  Runtime: ObjcApp (values read back by native code, an unlisted value 8 round-trips), the Google Maps, Google Sign-In,
  OneSignal and Firebase vendor apps.
- **Resilient Swift enums** (non-frozen, from binary Swift frameworks) get an `NBUnknown` case out of the library and a
  checked conversion into it (`out NSError`, `SetX`): an unknown value has no library value. Two OneSignal members carry
  it; no other library of the corpus has such enums.
- **Typed string enums** (NS_TYPED_ENUM, NS_TYPED_EXTENSIBLE_ENUM, NS_STRING_ENUM) as dictionary keys or values are
  `NSString` in C#; the wrapper rebuilds them with `K(rawValue:)` (Facebook `AppEvents.logEvent(_:parameters:)`,
  `ApplicationDelegate.application(_:open:options:)` with `UIApplication.OpenURLOptionsKey`). An untyped `NSDictionary *`
  cannot fail a check and keeps its natural signature.
- **Optional scalars** are `nint?`, `bool?`, `double?` … through bgen's `[BindAs]` in classes, boxes and globals.
  bgen forbids `[BindAs]` in protocols and blocks: there an optional floating-point number is passed as `NSNumber`
  (no loss), and an optional integer or `Bool` flowing from .NET into the library has no rule (no channel to report a
  non-fitting value; StreamChat `onMaximumVotesValueChanged`).
- **Names** are independent of declaration order (an added overload renames nothing else), parameter names come from
  the symbol graph or the type (no `arg0`), and the C# names follow a few syntactic rules (`width(for size:)` →
  `WidthForSize`, a builder setter `Badge.text(_:)` → `WithText`); the full list of renames is in the hardening report.
- **Doc comments** of the library become `/// <summary>` in the binding and reach the XML documentation file.
- **Overriding initializers of Swift `@objc` classes** (Facebook `FBLoginButton.init(frame:)`) become factories named
  with the class, as for clang classes.
- **Platform wrapper accessors** (`Generator.EmitPlatformWrapperAccessors`, Kingfisher's `imageView.kf`): when a library
  protocol P has an extension property `var x: W<Self>` and the library itself declares a platform class conformant to P
  (`extension UIImageView: KingfisherCompatible`), W is instantiated for that class and the accessor becomes a category
  method, an extension method in C# (`imageView.Kf().SetImage(url, …)`). Only members whose constraint the class meets
  literally (`where Base: UIImageView`) are bound; protocol-constrained ones are not guessed. Kingfisher entry points 6/6.
  Runtime: RulesApp (`label.Deco().Shout("hi")`); Kingfisher itself only by compiling.
- **SwiftUI views as hosting controllers.** A public non-generic struct conforming to `View` gets, per public
  initializer, a static `CreateViewController(…)` that returns `UIHostingController(rootView: View(args))` as a
  `UIViewController`, created on the main actor. Its other members, the view as a value, generic views
  (`@ViewBuilder` content), `Binding<T>`, environment objects and modifiers stay unbound with their reasons; to change
  the view, create a new controller. Runtime: RulesApp (`Card`) and WhatsNewApp, which presents WhatsNewKit's own
  `WhatsNewView` through the factory and finds, in the view hierarchy, the hosting view of `WhatsNewView` in the window
  and the texts passed from C# among its accessibility elements. Other corpus views with factories (RevenueCat
  `PaywallView`, Mantis, Lottie, Stripe, StreamChat) only compile.

- **`any Sendable` and `[String: any Sendable]` / `[any Sendable]`** (Alamofire `Parameters`). Swift cannot cast to
  `any Sendable` dynamically, so the wrapper takes `Any` / `[String: Any]` / `[Any]` (NSObject / NSDictionary /
  NSObject[] in C#) and converts each value in `nbToSendable`: an NSNumber by its stored type (a CFBoolean is `Bool`,
  float/double types are `Double`, integers are `Int` and must round-trip exactly), NSString -> `String`,
  NSDate/NSData/NSURL -> `Date`/`Data`/`URL`, NSNull, and NSArray / NSDictionary with string keys of these,
  recursively. Anything else (a `UIView`, a non-string key) makes the member throw an NSError naming the key path
  before the library is called; a setter with such a type is dropped as for the other checked conversions. Out of the
  library the values are handed out as `Any`. Runtime: RulesApp (`ParamSink`: every value type, nil, shortened
  variant, rejected value with the library's call counter unchanged, nested non-string key, array, single value,
  property read). Alamofire: `request`/`download(_:method:parameters:encoding:headers:interceptor:shouldAutomaticallyResume:)`
  are now bound with 7 arguments; only `requestModifier` (an `inout URLRequest` closure) and `to:` stay unbound.

## Objective-C and binary modules

Measured first in `reference/measurement/binary-objc/` (Google Maps, AppsFlyer, OneSignal, Firebase: the as-is tool
bound nothing from any of them and reported success). Decision (2026-11-27): no second binding path. Swift imports
Objective-C, so the same pipeline reads clang modules with the digester and wraps what Swift sees; the wrapper also
covers what a selector-only path cannot (C functions, `extern` constants, `#define`s, C structs). Every rule below is
in `src/NativeBinding.Tool/Build/Pipeline.Modules.cs` or the generator, has a unit test in `ObjcRulesTests`, and is
exercised at run time by `tests/apps/ObjcApp` on our own fixtures (`tests/fixtures/ObjcPkg`, an Objective-C source
target; `tests/fixtures/BinPkg`, binary targets built from our own Objective-C during the run by `build_binaries.py`).

- **Module discovery** (deterministic, from the manifest and the build products, no names guessed): (1) every target
  of every requested product, in manifest order; (2) a source target is a Swift module when the build left
  `<c99name>.swiftmodule`, a clang module when SwiftPM generated `<c99name>.modulemap`; (3) a binary target contributes
  the top-level `module` / `framework module` entries of the module maps in its xcframework's iOS simulator slice
  (`module X.Swift` extensions are not modules); (4) a source target whose dump declares nothing of its own is a
  forwarding target (Google Maps' `GoogleMapsTarget` with one empty `GMSEmpty.m`, OneSignal's
  `OneSignalFrameworkWrapper`, Firebase's `FirebaseAnalyticsTarget` -> `FirebaseAnalyticsWrapper`) and is replaced by
  the binary targets among its direct same-package dependencies, recursing through further forwarding targets; its
  non-empty source dependencies are not added (`FirebaseCore` is a product of its own). Rule 4 is applied only when a
  clang or binary module is involved, so Swift-only packages resolve exactly as before. (5) Modules re-exported by
  the found Swift modules are added (see "Reading the API"). (6) `nbtool generate --modules A,B` (item metadata
  `Modules`) replaces 1–5 with an explicit list; none of the SDKs or fixtures needed it. Nothing found -> `FAILED at
  api-dump` with the notes.
  Evidence: `report.json` `moduleKinds` / `moduleNotes` (Google Maps: `binary (target GoogleMaps)`, "target
  GoogleMapsTarget declares nothing of its own: it stands for [GoogleMaps]"; OneSignal: 8 binary modules; Firebase:
  2 clang, 1 binary, 1 Swift).
- **The placeholder wrapper imports nothing.** It used to `import <product>`; a product name is not always a module
  (`BinKit`, failing pass 1). The target's product dependencies are what builds the library.
- **Header search paths for the digester**: with clang modules in the set, `-I Products/include` (headers of
  static-library xcframeworks) and, for every source target of every resolved package, its public headers directory
  (`publicHeadersPath`, default `include`) and each `headerSearchPath` setting, relative to the target directory, as
  SwiftPM passes them. Firebase: `FIRAppInternal.h` includes `<FirebaseCore/FIRApp.h>`, found only through
  `headerSearchPath("../../")`.
- **Clang submodules**: a module map with `module * { export * }` puts each header into a submodule, and the dump of
  the top module then holds only `Import` entries. Each submodule named by an `Import`, transitively (AppsFlyer's
  `AppsFlyerLinkGenerator.h` is reachable only through another header), is dumped and merged into `<Module>.api.json`,
  deduplicated by (USR, kind, name, isExternal) (`report.json` `submodules`: Google Maps 62, OneSignalCore 31).
- **Extension symbol graphs**: `swift-symbolgraph-extract` writes a module's extensions of other modules' types into
  `<Module>@<Other>.symbols.json`; with clang modules in the set they are merged into the module's symbols
  (OneSignal `extension OSNotifications { static func addClickListener }`). Swift-only packages: unchanged.
- **Async twins**: Swift imports an Objective-C method with a completion handler twice under one USR (the method and
  an `async` twin). The one whose parameter count matches the selector (a trailing `error:` counted for a throwing
  one) is kept, the twin is dropped; the completion form is bound and gets its `[Async]` C# variant. Before: the twins
  shared a symbol, the wrapper called the completion form with `await` (AppsFlyer, OneSignal, Firebase compile errors).
- **Symbols for clang callables**: when the symbol graph has no entry for an Objective-C/C callable (BinPkg's
  `BKStaticVersion`) or one whose parameters do not match the digester's (AppsFlyer `logAndOpenStore:…`, Firebase
  `Messaging.token(completion:)`), the symbol is built from the digester: labels from the Swift name, block parameters
  escaping (Objective-C blocks are escaping unless `NS_NOESCAPE`; the wrapper's escaping closure is accepted either way).
- **Objective-C protocols of a clang module** are bound under the name in their USR (`c:objc(pl)OKGreeterDelegate`);
  the `_TtP…` mangling applies only to Swift `@objc` protocols. ObjcApp: a C# `OKGreeterDelegate` called by native code.
- **Inherited initializers** of Objective-C classes of a clang module (`UIView`'s `initWithFrame:` on `OKCounterView`,
  `NSObject`'s `init` on `GMSMapViewOptions`) are bound although Swift lists them as implicit overrides: they are the
  only way to create such objects (`[DisableDefaultCtor]`). Their factories carry the class name
  (`nb_OKCounterView_createWithFrame:`, `nbs_create_OKCounterView`): a subclass's factory with the superclass's name
  would override it (Google Maps: 63 compile errors before).
- **NS_OPTIONS** of a clang module (an `OptionSet` struct with the USR `c:@E@Name`) is its raw integer in C# (`nuint`),
  so options combine with `|`; the option constants are static properties returning raw values. NS_ENUM is the library
  enum itself with its Objective-C values (see "C enums" above).
- **Static members through a protocol metatype**: for a library protocol that appears as `any P.Type` in a signature
  and has static members (requirements, or extension members in a wrapped module), a box class `NB<Module>_<P>_Type`
  holds the metatype and exposes them as instance members called on it (`OKRegistry.Service().Twice(21)`; OneSignal
  `OneSignal.Notifications.RequestPermission`, `OneSignal.Debug.SetLogLevel`, `OSNotifications.addClickListener`). Only
  referenced protocols get a box. Optional requirements are not in the box.
- **Classes declared in headers but implemented in no linked binary** are skipped ("declared in a header, implemented
  in no binary the products link"): the pipeline reads `_OBJC_CLASS_$_X` of the source objects, static libraries and
  frameworks in the build products (`out/defined-classes.txt`). OneSignalCore declares `OSInAppMessage*`, implemented
  only in OneSignalInAppMessages, which OneSignalFramework does not link: extending them broke the wrapper link.
  Fixture: `BKGhost`.
- **-ObjC**: with clang or binary modules the wrapper links with `-ObjC` (`linkerSettings: [.unsafeFlags(["-ObjC"])]`
  in the generated `Package.swift`). The linker otherwise keeps only the objects of a static archive that the wrapper's
  code references by symbol; a category in its own object file, or a class only looked up by name at run time, is lost
  (AppsFlyer measured: 3 of 9 public classes without it, 9 with it). `-all_load` would also pull objects without
  Objective-C code. Swift-only libraries do not get the flag, so their `Package.swift` and binaries are unchanged.
  Fixture: BinPkg's `BKTag.o` holds only the category `BKEntry(Tag)`.
- **Resources of static binary frameworks**: a static framework is linked into the wrapper, so its
  `PrivacyInfo.xcprivacy` and resource bundles are copied into the wrapper framework as `NBResources_<Name>.bundle`
  (`report.json` `carriedResources`; AppsFlyer's privacy manifest, BinPkg's privacy manifest and `BKStatic.bundle`).
  Dynamic frameworks travel whole, with every built slice (the device pass used to replace the simulator slice of
  their xcframeworks).
- **Rule gaps closed on the way**: a nested type inherits its parent's `@available` (Firebase Auth's iterators of
  iOS 18 sequences); the generated completion parameter never repeats a library parameter's name (Firebase
  `subscribe(toTopic:completion:)`, CS0100); a closure returning an array of strings is skipped ("no rule in bgen trampolines",
  OneSignal: CS8894 in `Trampolines.g.cs` before, which no fallback could attribute; arrays of objects work and stay
  bound, Lottie `GradientValueProvider(block:)`).
- **SwiftPM resource bundles at the app root** (added after the run-time measurement,
  `docs/research/vendor-sdks-at-runtime.md`): they used to travel inside the wrapper framework, and Google Maps then
  threw `GMSServicesException` ("requires GoogleMaps.bundle to be part of your target under 'Copy Bundle Resources'")
  at its first call. They land at `<App>.app/<X>.bundle` as in an Xcode app (delivery: "Build and cache layer" above);
  SwiftPM's own accessors look in the main bundle first.
- **Not carried / not measured**: C struct
  fields are not in the digester's dump of a clang module, so a C struct is a box with its initializers only
  (`OKPoint(x:y:)`), read back through functions. Lightweight generic classes are skipped ("generic type").

## Vendor SDKs at run time

Ten apps in `tests/declared/vendor` declare Google Maps, AppsFlyer, OneSignal, Firebase (all four products, and split
into separate items), several SDKs at once, Google Sign-In, Facebook, Mapbox and Intercom like any Swift package, and
run on the simulator with made-up keys (`scripts/verify_vendor.py`, results in `verification/vendor-summary.md`;
measurement and the defects it found: `docs/research/vendor-sdks-at-runtime.md`). They check the getting-started calls
of each SDK through the generated binding (Mapbox: token through `MapboxOptions.accessToken`, the full
`MapInitOptions` with an initial camera, `onMapLoaded` with a C# handler, `setCamera(to:)`), C# implementations of the
SDKs' delegates and observers, and that the SDKs find their resources. The SDKs contact their vendors with the invalid
keys by themselves; nothing is accepted in a dialog and no call of our own is made. What a valid key or a signed-in
account would exercise (map tiles, sign-in, push delivery, analytics upload) is not checked. `scripts/verify.sh --sdks`
generates the same SDKs and checks their entry points (compile and link only).

## Not done

- Swift classes deriving from other wrapped pure-Swift classes: the box does not inherit; inherited members are
  reachable only through the base box.
- Objective-C/binary SDKs: C struct fields, lightweight generic classes, Objective-C categories on platform classes
  (extensions on external types other than the wrapper-accessor shape above), static protocol requirements outside a
  metatype box are not covered (see "Objective-C and binary modules").
- Extensions on external types (except the wrapper-accessor shape), generic SwiftUI views and SwiftUI views used as
  values, Combine / AsyncSequence adapters, tuples, metatypes (other than `any P.Type` of a library protocol with
  static members), non-throwing async closures, closures taking a closure: skipped and reported.
- Enum cases newer than the deployment target (Stripe `NavigationBarStyle.glass`, iOS 26) are not guarded by
  `if #available`; the enum is dropped by the compile fallback.
- Whether Apple's tooling reads a privacy manifest that sits in a nested `NBResources_<Name>.bundle` is not checked.
- NativeAOT is checked on the toy library only (P3); no corpus library or vendor SDK was compiled with NativeAOT. Mono
  is not checked any more: the .NET 11 SDK refuses it for iOS (see "Move to .NET 11 and Xcode 27.2").

## Android (phase 1 and 2)

What was built from `docs/design-android.md` §2, and where it deviates. Code: `src/NativeBinding.Tool/Android/`,
`src/NativeBinding.Build/` (targets and `Sdk/`), unit tests `tests/NativeBinding.Tool.Tests/AndroidTests.cs` (resolver and
mapping rules on small metadata fixtures, no network; goldens in `Golden/Android/`), runtime proof
`tests/declared/AndroidDeclaredApp` and `MauiAndroidDeclaredApp` on the read-only emulator (`scripts/run_android_apps.py`),
corpus `scripts/android_corpus.py`. Evidence paths refer to a run of `scripts/verify.sh` (`.work/android/`).

### Resolution and mapping

- **Resolver** (`ClosureResolver`, port of `reference/measurement/android/tools/resolve_closure.py`, same rules): Gradle
  module metadata when the POM says it was published with it, else the POM; variant java-runtime / androidJvm / android;
  `available-at`; platforms and constraints; highest wins, `strictly` wins; exclusions inherited along the path;
  versionless requests take another request's version or are listed as unresolved. Version ranges are resolved against
  the cached `maven-metadata.xml` (first fetch wins; the only input that is not immutable).
- **Snapshot instead of a network lookup.** `microsoft-packages.json` (embedded in nbtool) maps 691 Maven artifacts to
  Microsoft packages at the version *published on nuget.org* (config.json on main names unpublished versions: Play
  services 118.12.0.1 against 118.12.0 published), with the Java version from the nuspec tag and the package's NuGet
  dependencies. Refreshed by `scripts/update_android_packages.py --commit <sha>` (pinned to dotnet/android-libraries
  7adc3ce, 2026-11-16); the file's hash is part of every plan's cache key. No build looks anything up on nuget.org.
- **NuGet coherence rules found by building.** A direct reference lower than what another referenced package depends on
  fails restore with NU1605 (AppCompat 1.8.0 needs Emoji2 1.6.0.3): references are raised to the highest dependency in
  the snapshot. A Microsoft package older in the major version than the module asked for is not referenced directly
  (ListenableFuture 1.0.x vs Guava's `9999.0-empty-to-avoid-conflict-with-guava`). Microsoft binds some Kotlin
  Multiplatform modules twice, as `-android` and `-jvm` packages of the same classes, and its packages depend on either:
  `Square.OkHttp3` → `Square.OkHttp3.Android`, `Square.OkHttp3.LoggingInterceptor` → `Square.OkHttp3.JVM`; an app with
  both fails with XA4215 (measured on Auth0). The variant fewer referenced packages bring loses: a module whose package
  brings it is bundled instead (Auth0, StreamChat: `logging-interceptor`). Not a conflict when one package depends on the
  other: `androidx.window:window-core-android` maps to `Xamarin.AndroidX.Window.WindowCore`, which depends on `.Jvm`
  (a first version of the rule bundled `androidx.window` and `slidingpanelayout` for that, and the build stopped with
  NB2003 because MAUI already references them; measured on Stripe and StreamChat).
- **Android variants mapped by their root name.** A Kotlin Multiplatform module reached through its `-android` variant
  that the snapshot has no entry for takes the root's Microsoft package (`paging-common-android` ->
  `Xamarin.AndroidX.Paging.Common`), and NB2003 compares bundled modules with the app's packages under both names.
  Measured on Intercom: `paging-common-android` was bundled while `Xamarin.AndroidX.Paging.Runtime` brought
  `Xamarin.AndroidX.Paging.Common`: two bindings of the same `androidx.paging` classes in one app.
- **`-ktx` alignment.** A module's Gradle constraints on a `-ktx` companion (fragment 1.9 constrains fragment-ktx to 1.9,
  whose classes moved into fragment) are followed: the companion's Microsoft package is referenced too, otherwise an
  older copy the app gets from MAUI duplicates classes at d8 time (measured on Auth0 and RevenueCat:
  `androidx.fragment.app.FragmentManagerKt is defined multiple times`). Other constrained modules are not pulled in.
- **Dependencies the bound version dropped.** When a module is satisfied by a Microsoft package that binds a newer version,
  a dependency that newer version no longer has, and that nothing else in the closure asks for, is left out: Gradle would
  not bring it with that version either. Found on StreamChat: `kotlin-parcelize-runtime` 2.2.0 depends on
  `kotlin-android-extensions-runtime`; 2.2.21+ carries its `kotlinx.android.parcel` classes itself, so
  `Xamarin.Kotlin.Parcelize.Runtime` (2.4.21) and `Xamarin.Kotlin.Android.Extensions.Runtime.Library` both bind them (XA4215).
  The same rule leaves out `play-services-places-placereport` for RevenueCat (`play-services-location` 21.4.0 dropped it).
- **`-ktx` alignment, Microsoft-package case.** This applies when the declared library is itself a Microsoft package too (Google Maps: `Xamarin.GooglePlayServices.Maps`
  brings Fragment 1.9, MAUI an older Fragment.Ktx, same d8 error); the message lists the packages added for it.
- **Declarations that share bundled modules** (Coil's `coil` and `coil-network-okhttp` both bundle `coil-core`) are
  generated into one binding (`Coil_CoilNetworkOkhttp`), otherwise the app fails with XA1014 (duplicate jars).
- **The declared library has a Microsoft package** (OkHttp, Retrofit, Glide, Lottie, Google Maps, Firebase): only that
  package is referenced; the report compares the library's census with Microsoft's `[Register]` attributes. Glide 5.0.10
  is declared, `Xamarin.Android.Glide` binds 5.0.9: the package is used and the difference is in the message.

### MSBuild: the SDK form is required for Android

The design said "same target shape as iOS, PackageReference". That does not work for Android, measured: NuGet evaluates
a project for restore with `ExcludeRestorePackageImports=true` and, since MSBuild 17.10, without
`obj/<project>.*.props` (`ImportProjectExtensionProps=false` while `MSBuildIsRestoring`; `Microsoft.Common.props` lines
66–74). So a PackageReference'd package can neither add PackageReference items to a restore nor have a props file it
writes imported there; the first attempt (a generated `.g.props`) restored the packages only in a nested restore that
every following normal restore undid. An MSBuild project SDK's files are imported in every evaluation, the restore one
included: `<Sdk Name="NativeBinding.Build" Version="0.1.0" />` (the same package, now also of type MSBuildSdk with
`Sdk/Sdk.props` and `Sdk/Sdk.targets`). Its target `NativeBindingMavenRestorePackages` runs before NuGet's
`CollectPackageReferences` and adds the planned packages, so the first restore already has them. With a PackageReference
alone a Maven declaration is the error NB2010. Kept as safety nets: the generated `.g.props` (for restores that do not
run targets) and `NativeBindingMavenEnsureRestored` (a second restore when packages are missing; NB2009 when a package
restored that late carries MSBuild build files, which only the next build imports — before the SDK form this was the
case for every Google Play services / AndroidX package: the Java classes of their `aar/` folders are added by their
`buildTransitive` targets).

### Binding

- **Binder:** Microsoft's (class-parse, generator, csc) in a generated binding project; bundled modules are
  `AndroidLibrary Bind=true`; Microsoft packages `PackageReference`; `EnableDefaultAndroidItems=false` (every Java input
  is listed; no `**/*.java`, `**/*.jar`, `**/*.aar` globbing). The app references `<Id>.Binding.dll`; next to it are the
  sidecar `<Id>.Binding.aar` (the bound **jars** and the facade jar) and a copy of every bundled **.aar**, which the app
  build takes as Android libraries (`_ResolveAars` picks up every `*.aar` beside a referenced assembly: classes,
  resources, manifest). Correction of an earlier statement: the sidecar never contained the bound `.aar` files; their
  classes reached the APK only because the extracted `aarjars/*.jar` (for the facade's class path) were globbed into
  the binding project as `AndroidLibrary` items, and their resources were lost. Found when globbing was switched off
  (Mixpanel's app then failed in `javac` of the Java callable wrappers: "cannot find symbol
  com.mixpanel.android.util.MixpanelNetworkErrorListener"). With the `.aar` manifests now merged, a library's minimum
  API is enforced like in Gradle: Auth0 4.3.1 declares `minSdkVersion 26` and the corpus app (24) failed in the manifest
  merger (AMM0000; before, the app built and would have run on API 24 without the library's manifest). nbtool now says
  so first (NB2012, with the module and both versions); the corpus entry of Auth0 sets 26. The facade jar is named
  `<Id>.facade.jar`: the SDK names the jars of a binding's sidecar by a hash of the file name, and two bindings with
  `nbfacade.jar` in one app failed with XA1014.
- **Compile fallback** as measured (remove the member, escalate to the type only for errors that survive a previous
  round), with two repairs: CS0738 "does not have the matching return type of 'R'" → `managedReturn` (Parcelable
  `Creator`s of @Parcelize classes, Lottie, Firebase), CS0101 namespace clash → the package's namespace gets `Package`
  appended (Auth0's `com.auth0.android.Auth0` vs package `com.auth0.android.auth0`).
- **Errors inside the Invoker class of an interface or abstract class** remove that type, not the member above the error line
  (Intercom: androidx.paging's `PagedListInvoker` overrides `List.reversed()`, CS0115): the invoker
  also implements members inherited from other interfaces (Adyen's BouncyCastle `X509AttributeCertificate` inherits
  `java.security.cert.X509Extension`, whose `Set` returns the generator converts wrongly: CS1503/CS0266). The first
  rule removed unrelated members for 25 rounds and gave up.
- **Interfaces left incomplete are removed** after a successful compile: an interface whose C# form lacks one of its
  abstract Java methods (a parameter type was removed) compiles in the binding, but if the app build generates a Java
  class implementing it (the binder's listener implementors) that class cannot compile. Added while investigating
  Intercom's app failure; that failure turned out to be in Microsoft's packages (below), so this rule is a guard that
  has not been shown necessary: on Intercom it removed one interface (`blocks.lib.interfaces.LocalAttachmentBlock`).
- **Intercom's app does not build because of Microsoft's `Xamarin.AndroidX.Paging.Runtime` 3.5.3** (measured with a
  probe app that references only `Microsoft.Maui.Controls`, `Xamarin.AndroidX.Paging.Runtime` and `.Common` 3.5.3:
  `javac` "AsyncPagedListDiffer_PagedListListenerImplementor is not abstract and does not override abstract method
  onCurrentListChanged(PagedList,PagedList)"). Not a defect of the generated binding; not worked around.
- **Errors on a property's declaration line** remove its getter: the generator puts the getter's XPath comment inside the
  property body, below the line csc reports (Adyen: CS0234 on BouncyCastle's `MLDSAEngine.Symmetric`, whose type was
  removed earlier); scanning upwards removed the members above it, one per round.
- **Companion facade:** for every public static field of a class whose name equals the nested class it holds (Kotlin's
  companion, or the same shape in Java), a Java class `<Outer>Companion` with static methods; erased types (a generic
  companion member is reachable with raw types). nbtool compiles the facades (and the coroutine helper) itself, see
  "Nothing downloaded runs at build time" below, and binds the jar like the library.
- **Facades for coroutines (phase 2):** see below.

### Review findings (2026-11-27): what was changed and how it is proven

1. **Nothing downloaded runs at build time (annotation processors).** `javac` before JDK 23 (here 17) runs every
   annotation processor registered in a class-path jar (`META-INF/services/javax.annotation.processing.Processor`) unless
   `-proc:none` is given. Measured in .NET for Android 36.1.53: neither the binding project's `_CompileBindingJava` nor
   the app's `_CompileJava` (which compiles the Java callable wrappers against every bound jar and every jar of the
   app's packages, `Xamarin.Android.Javac.targets`) passes `-proc:none`, and the `Javac` task has no parameter for extra
   arguments. Changes: (a) the facades are no longer `AndroidJavaSource`; nbtool compiles them with
   `javac -proc:none -implicit:none` (javac of the build's JDK, `$(JavaSdkDirectory)`; boot class path
   `$(JavaPlatformJarPath)`; class path: the bundled jars, the `classes.jar`/`libs/*.jar` of bundled `.aar` files, the
   jars and `.aar` files of the restored packages from the binding project's `project.assets.json`) into a jar with
   sorted entries and fixed time stamps, bound with `AndroidLibrary Bind="true"`; the effective arguments are in the
   binding's `logs/javac-<round>.log`. (b) The registration files are removed from the bundled copies of downloaded
   artifacts (listed in `report.json`, `annotationProcessorRegistrationsRemoved`), so that the app's `javac` cannot
   discover them either. Jars of Microsoft's NuGet packages are not changed: what the SDK's `javac` does with them is
   the ordinary behaviour of every .NET for Android app build that references those packages (c). Proof (verify, A):
   our fixture `dev.nbexp.fixture:procbait` registers a processor that writes a marker file; the positive control
   (plain `javac` with the jar on the class path) writes it; an app declaring `dev.nbexp.fixture:baited` (companion
   shape, depends on procbait) builds without writing it, nbtool's `javac` log shows `-proc:none`, and the report lists
   one removed registration. Measured before the change: the same app build wrote the marker (the app's `_CompileJava`).
   Every archive downloaded or restored for the corpus libraries is scanned (verify summary, per library).
2. **Downloads are verified and locked.** Every download is checked against the checksum the repository publishes
   (`.sha512`, `.sha256`, `.sha1`, strongest first; an HTML page is not a checksum; a mismatch fails and nothing is
   cached; the result is kept as `<file>.checksum`). The plan records the SHA-256 of every remote file it was made from
   and of the bundled artifacts (downloaded at plan time now), so they are part of `plan.json` and therefore of the
   binding's cache key (the key contains the plan's hash). `NativeBinding.lock.json` (section `android`; the iOS side's
   Swift package pins are the section `ios` of the same file) records per declaration the resolved modules and those hashes;
   NB2011 when a later restore or build resolves other modules or reads other bytes. `maven-metadata.xml` (mutable) and
   local repositories are not recorded. Proof: unit tests (checksum rules, lock rules) and verify A (a tampered hash in
   the lock file stops the build with NB2011).
3. **No macOS assumption in the Android path.** `AndroidHost` holds the host-dependent decisions: pack folder name
   (`Microsoft.Android.Sdk.Windows`/`.Darwin`/`.Linux`), installed pack version (the one the build passes, else the
   newest), tool file names (`javac.exe`), `android.jar` lookup, the default cache directory (`%LOCALAPPDATA%`,
   `~/Library/Caches`, `$XDG_CACHE_HOME` or `~/.cache`), javac argument files with quoted paths, javac error lines with
   drive letters; the MSBuild defaults follow the same rules; nbtool.csproj compiles against the host's pack. Unit
   tests cover every host's decisions. **Not tested:** no build or run on Windows or Linux (no such machine here); the
   MSBuild property functions for Windows (`IsOSPlatform('Windows')`, `$(LOCALAPPDATA)`, `dotnet.exe`) are unexecuted.
4. **Redistribution.** `Xamarin.Android.Tools.Bytecode.dll` and `protobuf-net.dll` are no longer in the package: nbtool
   loads them from the developer's installed .NET for Android pack (`AndroidPackLoader`, the version the build uses).
   What is still redistributed is the Maven-to-NuGet snapshot (from dotnet/android-libraries `config.json`, MIT, and
   nuget.org metadata); `THIRD-PARTY-NOTICES.txt` in the package names it and carries the MIT text. Proof: the package
   listing in the verify log (P4 "pack").
5. **`emittedPartially` has one meaning on both platforms**: emitted, but the form with every parameter is not bound.
   Android always binds the full parameter list, so it is 0 there; the Android-only `emittedWithoutShortenedForms` counts
   members whose Kotlin default-argument forms are missing. All report fields: `docs/report-format.md`.
6. **`docs/design-android.md`** no longer says that running third-party Kotlin libraries is unapproved; it points to
   `CLAUDE.md` for approvals.

### Coroutines (phase 2)

- **Suspend functions** get `NameAsync(…, CancellationToken cancellationToken = default)` returning `Task` (Unit) or
  `Task<T>`, next to the bound Continuation method; interface members get it as an extension method
  (`<IFoo>NBAsyncExtensions`). The Continuation is a generated Java class (`nativebinding.<id>.NBCoroutines.Call`) that
  calls a C# callback; with kotlinx.coroutines in the closure its context is a `Job`, and the token cancels the Task and
  the Job. Kotlin failures arrive as the bound Java exception (`Java.Lang.IllegalStateException`,
  `kotlinx.coroutines.TimeoutCancellationException`); a throw before suspending too. Typed results come from the Kotlin
  metadata (Int, Long, Boolean, Double, Float, String, bound classes; anything else `Java.Lang.Object`); a Java method
  written in the suspend shape has no metadata and gets `Task<Java.Lang.Object>`.
- **Flows:** `flow.AsAsyncEnumerable()` / `AsAsyncEnumerable<T>()` (namespace `<Id>Binding`): the generated Java helper
  collects the Flow with a `FlowCollector` whose `emit` returns at once, items go through an unbounded channel in order,
  leaving the loop or the token cancels the Job. Deviation from Kotlin semantics: the emitter does not wait for the
  consumer (no back-pressure). (Superseded 2026-11-28: rendezvous channel, see "Facade round" below.)
- **Runtime proof** (emulator, our own Java code + kotlin-stdlib + kotlinx-coroutines from Microsoft's packages, approved
  2026-11-27): delayed result with the value computed in Java, synchronous result, resume on
  `kotlinx.coroutines.DefaultExecutor`, exceptions after and before suspending, cancellation seen by Kotlin
  (`JobCancellationException`), `withTimeout` in time and expired, `flowOf` order, `MutableSharedFlow` emitting from
  another Java thread, `MutableStateFlow` current value then update, cancellation of an endless flow. 23/23 in the
  Android app and in the MAUI app.
- **Default arguments:** only the full parameter list is bound; the shortened forms are reported as not available.
  `$default` is not called (no reflection): not proven at run time, so not used. (Superseded on 2026-11-29: the
  trailing shortened forms are generated as JNI overloads, see "Android: shortened forms of Kotlin default arguments".)
- **Switch:** `NativeBindingAndroidFacades` (`companion;suspend;flow` by default, `none` for no facade; an unknown shape
  is NB2002) selects the shapes and is part of the binding's cache key; a shape switched off leaves its members as the
  binder bound them, reported "not usable".
- **Not done:** facades for libraries Microsoft binds (the Microsoft-package case generates nothing, so their suspend
  functions stay "bound, not usable"); `suspend` lambdas passed *to* Kotlin (Flow operators); back-pressure.

### Facade round (2026-11-28): cancellation, dispatcher, Flow back-pressure, @JvmSynthetic, typed results

Supersedes the phase-2 bullets above on cancellation, threads, Flow buffering and typed results. Fixes review findings
F1–F9 and N1 (`docs/research/review-android.md`) and the coordinator's A1/A2; state and evidence:
`docs/research/android-facade-round.md`.

- **When the Task completes (F2).** Only from Kotlin: `Call.resumeWith` (or `complete` for a function that returned
  without suspending). A token cancelled before the call (or while the registration is made) gives a Canceled Task and the
  Kotlin function is not called. Cancelling later queues `Job.cancel()` to a thread-pool thread; the Task becomes Canceled
  only when Kotlin resumes with a `java.util.concurrent.CancellationException` *and* the token was cancelled. Work Kotlin
  does not cancel (non-cancellable sections, a purchase that already went out) completes the Task with its real result or
  exception. A cancellation Kotlin reports on its own (the library cancelled its scope, or `withTimeout`) stays a faulted
  Task with the Java exception (F6, on purpose: it did not come from the caller's token). Without kotlinx.coroutines there
  is no Job: a running call cannot be cancelled and the Task gets Kotlin's result. To stop waiting without stopping
  Kotlin, callers use `Task.WaitAsync(token)`. Any exception of the bound call faults the Task (F5).
- **Dispatcher (F1).** The rule: a call made on the Android main thread runs with `Dispatchers.Main.immediate`
  (kotlinx-coroutines-android's when the app has it, found at run time; otherwise `NativeBinding.MainImmediate`, the same
  rule written in the helper: run at once on the main thread, post to the main looper from any other); a call made on any
  other thread runs with `Dispatchers.Default`. Like `CoroutineStart.UNDISPATCHED`, the code before the first suspension
  runs on the calling thread. Kotlin's cancellation handlers never run on the thread that calls `cts.Cancel()`; code
  after a suspension runs on the call's dispatcher (for a UI-thread call: the main thread, as Kotlin would). No overload
  to choose a dispatcher: wrap the call in `Task.Run` to start it on `Dispatchers.Default`. The C# code after `await`
  returns to the caller's `SynchronizationContext` as usual (the Task uses `RunContinuationsAsynchronously`).
- **Flow (F4).** `AsAsyncEnumerable()` collects with `FlowKt.produceIn(buffer(flow, 0, SUSPEND))` on
  `Dispatchers.Default`: the collector waits in `emit` until the loop has taken the item (rendezvous);
  `AsAsyncEnumerable(bufferCapacity)` lets it run at most N items ahead (overflow policy SUSPEND). The loop reads with
  `ChannelIterator.hasNext`; the end of the flow ends the loop, an exception of the flow is thrown by it, `break`,
  disposal or the token cancel the channel and so the collection; `null` items pass; each enumeration collects anew.
  A `StateFlow`/`SharedFlow` keeps its own fusion rules (a StateFlow is conflated).
- **@JvmSynthetic (A1).** Kotlin marks `@JvmSynthetic` functions (and `@get:JvmSynthetic` accessors) ACC_SYNTHETIC: they
  are public Kotlin API, hidden from Java source and skipped by class-parse. The census now counts every synthetic method
  that Kotlin metadata matches to a public function or property accessor (tag `jvm-synthetic`, disposition needs-facade;
  bridge methods, `$default`/`$annotations` stubs, lambdas, internal and reified functions stay excluded or no-mapping).
  They are called through a Java facade `<Outer_Inner>Synthetic` per declaring class (static methods; an instance member
  takes its receiver first) that looks the member up once with `Class.getDeclaredMethod` (types as class literals) and
  calls it with `Method.invoke`, rethrowing the member's own exception. Choice: reflection inside the Java facade, not JNI
  from C#: it reuses the binder for parameter and result types (the facade is bound like the companion facade), works on
  every API level the apps support (`java.lang.invoke` needs API 26), and a javac error drops exactly one method.
  Deterministic: the facade source is generated from the census, sorted. C# gets the member on its own type:
  `CoroutinesExtensionsCommonKt.AwaitOfferingsAsync(purchases)` for a suspend member, a forwarding method for a non-suspend
  one (`IntentExtensionsKt.AsWebPurchaseRedemption(intent)`). Because the call is by name, the binding carries R8 consumer
  rules (one `-keepclassmembers` per called member) as `ProguardConfiguration`, which the SDK packs into the binding's
  sidecar `<Id>.Binding.aar` as `proguard.txt`. Members of a companion object are not reached this way (the companion
  instance is unreachable from C#, BG8401) and are reported dropped with that reason. RevenueCat 11.5.0: 483 such
  members (37 suspend, 439 property accessors of its paywall data classes, 7 functions), of which 479 bound.
- **Typed results (A2/F3).** `Task<T>` uses every type the binding generates (also types without methods, e.g. Coil's
  `ImageResult`) and every public type registered in the assemblies csc referenced for the binding (read from the csc
  command line in the build log, then `RegisterDump.Types`: Mono.Android's `java.util.Locale` is `Java.Util.Locale`,
  `android.graphics.Bitmap` is `Android.Graphics.Bitmap`). Kotlin built-ins with a Java class (`Any`, `CharSequence`,
  `Throwable`, `Number`) map to it; `Short`, `Byte`, `Char` are added to the primitives. `Java.Lang.Object` stays the
  fallback for Kotlin collections, arrays, functions, `Result`, type parameters and types nothing binds, and the member's
  reason in `report.json` says which (`untypedTaskResults` counts them). The metadata reader gives class names with a
  trailing `;`; the census strips it (before this fix no corpus wrapper got a class type).
- **Report honesty (N1).** A suspend override without its own wrapper (C# `override`) is reported emitted through the
  wrapper of the member it overrides (`Transformation.TransformAsync` for `CircleCropTransformation.transform`; counted
  in `emittedThroughBaseWrapper`), no longer "not usable". A suspend member of an interface says that implementing it in
  C# still needs a raw Continuation (the caller wrapper exists).
- **Other.** F7: the binding namespace is passed explicitly (no `[ThreadStatic]`). F8: helper package segments that are
  Java keywords or start with a digit get the prefix `nb`; a javac error in the helper drops the coroutine facade, not
  the binding. F9: each facade method knows its source line; a javac error drops exactly that method. C4: a property
  accessor's `[Register]` is no longer attributed to the next method.
- **Default arguments: still not done (stretch task 8)** (state of 2026-11-28; done on 2026-11-29 without reflection,
  see "Android: shortened forms of Kotlin default arguments"). The by-name path would reach `name$default` (a synthetic
  static: the receiver first for a member, then every parameter, then one `int` mask per 32 parameters where bit `i` set
  means "use the default of parameter `i`", then an `Object` marker passed as null; constructors take a
  `DefaultConstructorMarker` instead and are not synthetic-static). What is missing is the C# shape, not the call: Kotlin
  defaults are arbitrary expressions, so C# optional parameters cannot carry them; one overload per omitted suffix (what
  dotnet/android#13582 does) needs a rule for overload clashes with existing members and a run-time proof on two
  libraries. Not started in this round; the full parameter list stays the only bound form.
- **Found, not fixed (build layer):** when the nested binding's build path is longer than about 260 characters, csc exits
  with code 1 without printing its error (measured: 272 characters fail, 249 pass, same project), so the compile fallback
  sees no error and the binding fails with NB2001 "csc exited with code 1". Cache paths `…/tmp/<Id>-<20 hex>-<pid>/out/
  binding/obj/Debug/net10.0-android/generated/src/<Type>.cs` reach that in deep checkouts (review H4).

### Aligned with dotnet/android#13581–13583 (read 2026-11-27) and where not

| Topic | First-party (main, net12.0-android) | Here | Aligned? |
|---|---|---|---|
| suspend method name | `NameAsync`, original method kept | same | yes |
| result | `Task` for Unit, `Task<T>` from the metadata, nullable from the metadata, `Task<Java.Lang.Object>` otherwise | same rule (fewer mapped types: no `Int?` boxing differences tested) | yes |
| cancellation | last parameter `CancellationToken cancellationToken = default`; with kotlinx a `Job` is cancelled | same | yes |
| interface members | extension method in the existing `*Extensions` class | extension method in `<IFoo>NBAsyncExtensions` (a class of our own: the generator's class is not partial across assemblies) | no, different class name |
| continuation | `java.lang.reflect.Proxy` with a managed handler, in Mono.Android | a generated Java class in the binding | no (no Mono.Android change possible) |
| default arguments (#13582) | overloads calling `name$default` with a mask | full parameter list only (until 2026-11-29; since then the same overloads, trailing forms, generated by this tool and switched off when `api.xml` carries `kotlin-default-jni-signature`) | no: `$default` not proven here (state of 2026-11-28) |
| value classes (#13581) | struct per value class | underlying type (what 36.1.53 binds) | no |
| switching off | — | `NativeBindingAndroidFacades` per shape | for when the installed binder does it |

Code written against `NameAsync(…, cancellationToken)` should need no change when the first-party generator takes over
for suspend functions, except for interface members (extension class name).


### Supply chain, lock file, determinism (2026-11-28)

Findings of `docs/research/review-android.md` sections 2–6 and 8 and the coordinator's measurements E1–E5; details,
proof and what is not done: `docs/research/android-supply-chain-round.md`.

- **Bytes used = bytes recorded.** plan.json records every file by `group:artifact:version/file` with repository, SHA-256
  and the checksum check. Every archive the binding step uses (bound, bundled, compiled against, read for the census or
  the minSdk check) is copied and the copy compared with the plan (`PlanFiles`); a cached download is used only while it
  has the SHA-256 written next to it at download time (`<file>.nbdownload`). Either mismatch is NB2011 and nothing is
  generated, cached or referenced. A plan is cached only after its lock check (E2: no state made from wrong bytes).
- **Lock (`android` section).** Keyed by Id, files by coordinate/file with their repository; a file from another
  repository, a file without a record, other Microsoft packages or substitutions are NB2011. `NativeBindingLockMode=locked`
  never writes. Entries carry `targetFrameworks` (pruning per target framework no longer removes another one's records);
  writes replay this run's changes on the section as it is on disk, under an Android writers' lock. Groups of declarations
  are planned at restore (network, errors, lock) under the joined Id; the build only looks them up. Records of the first
  format (`artifacts`, URL -> SHA-256) are converted when every pin holds, else NB2011.
- **Downloads.** Only 404 means "not here" (24 h, as Gradle); 403 and other failures stop the resolution. Google Maven and
  Central must publish a checksum; elsewhere "none published" is warning NB2017. A file with an MD5 checksum only is
  checked against it and recorded as "md5 ok" (warning NB2017): Maven Central has such files
  (`com/intercom/twig/1.3.0/twig-1.3.0.pom`, measured 2026-11-28), and refusing them refused the whole closure. maven-metadata.xml expires after 24 h.
- **Metadata as paths.** Group, artifact, version and Gradle `files[].url`/`name` from POM and .module files must match
  strict character rules (no `..`, separators, absolute paths) and every cache/local path is checked to stay under its
  root; a violation is NB2006 naming the module.
- **Resolver vs Gradle.** Exclusions: intersection over all paths (re-walk), `*` wildcards, declaration `Exclude` applied
  during the walk (subtree pruned). `strictly`: per iteration, only from walked edges; two different strict versions are
  an error (Gradle fails). `rejects`: a selected rejected version is an error. Variants: release build type before debug;
  two equally good variants with different attributes are an error (Gradle: ambiguity). Unresolved modules: warning
  NB2014 (Gradle fails; `Exclude` silences it).
- **Determinism.** Binding project with `DebugType=none` and `PathMap`, inputs copied into the project and referenced by
  relative paths, the SDK's `<Id>.Binding.aar` rewritten with fixed time stamps and sorted entries (the only SDK output
  normalised). Proven: two cache directories, identical SHA-256 for every lib/ file, no home/user/cache path inside.
  Since 2026-11-30 the first of the two is inside a git repository of the run's own and no lib/ file may name a commit
  ("Build and cache layer after the review", "Nothing of the repository the cache is in").
- **Versions.** NB2013 when a Microsoft package binds an older version than declared (with `MicrosoftPackage="false"` to
  generate the declared version) or than a dependency needs (the snapshot has one version per package).
- **What bundled archives bring.** report.json `bundledContents` and one build message per binding. Measured on .NET 10:
  the SDK passes an .aar's `proguard.txt` to R8 (Release), and R8 executed `-printconfiguration <path>` from it (control
  app); options that read or write files are removed from the bundled copies (reported). On .NET 11 the SDK skips such
  a file whole (XA4322), keep rules included; see "R8 control" and "Global R8 options the SDK refuses" under "Move to
  .NET 11 and Xcode 27.2" (since 2026-11-29 `-dontobfuscate` and `-dontoptimize` are removed too). Manifest
  placeholders of bundled manifests: NB2018; a bundled manifest that cannot be read: NB2019 (same section).
- **Build integration.** PackVersion of the build's pack is used for the census (H2); removed declarations remove their
  packages from the next restore (H3); NB2003 also sees referenced projects' bindings and AndroidMavenLibrary /
  AndroidLibrary-with-JavaArtifact items (M2); the nested restore gets a generated nuget.config (packages folder of the
  app, then the app's restore sources and fallback folders from project.assets.json) (S8); the cache entry keeps the C#
  additions (E4) and a files.txt of lib/ (a damaged entry is generated again); a removed public type of the declared
  library is warning NB2016, an error for a type in `NativeBindingAndroidRequiredTypes` (C1); javac reads its argfile as
  UTF-8 (`-J-Dfile.encoding=UTF-8`), the fallback classifies errors with either path separator (C2).

## Move to .NET 11 and Xcode 27.2 (2026-11-28)

Owner's instruction that evening: target .NET 11. Toolchain since then: .NET SDK 11.0.100 (`~/.dotnet`; workloads `ios`
27.2.11039, `android` 37.2.31, `maui` 11.0.0), Xcode 27.2 with Swift 6.4.2 and the iOS 27.2 SDK (selected with
`DEVELOPER_DIR`), iPhone 17 simulator on iOS 27.2, Android platform 37, Microsoft OpenJDK 21.0.8. .NET 10 / Xcode 26.4 is
not verified any more; its last verified tree is `.parallel-work/main-final-verified-2026-11-28.tar.gz` and its summaries
are kept in `.parallel-work/dotnet11-toolchain/net10-baseline/`. What changed and why:

- **Target frameworks.** `global.json` pins 11.0.100; the tool, the tests and every sample target `net11.0`,
  `net11.0-ios`, `net11.0-android`; the package carries `tools/net11.0/nbtool.dll`. The MAUI samples reference
  `Microsoft.Maui.Controls` `$(MauiVersion)` (the MAUI workload's version) instead of a fixed 10.0.20.
- **No toolchain path in the generator.** In an app nothing changed: the targets pass the app's TargetFramework, the
  `Microsoft.iOS.dll` that `ResolveTargetingPackAssets` resolved (NB1008 when there is none) and `DOTNET_HOST_PATH`.
  The standalone commands used fixed values: `net10.0-ios` / `net10.0-android` as default `--tfm`,
  `/usr/local/share/dotnet/dotnet` as default dotnet, and `PlatformTypes.DefaultAssemblyPath` read
  `/usr/local/share/dotnet/packs/Microsoft.iOS.Ref.net10.0_26.4`. Now (`Platform/DotnetSdk.cs`): the default
  TargetFramework is the running runtime's (`net<major>.<minor>-ios|android`), the dotnet host is `DOTNET_HOST_PATH`,
  else the host running nbtool, else `DOTNET_ROOT/dotnet`, else `dotnet`; the iOS reference assembly is
  `packs/Microsoft.iOS.Ref.net<v>_<iOS SDK>/<pack>/ref/net<v>/Microsoft.iOS.dll` under `DOTNET_ROOT` (else the running
  runtime's root) for that TargetFramework, and only when exactly one installed pack matches; zero or several matches are
  NB1008 with the candidates (a platform version in `--tfm`, `--ios-ref` or `NB_MICROSOFT_IOS_DLL` picks one). The newest
  pack is never taken by guess. The Android side's dotnet root and host use the same lookup. Unit tests:
  `DotnetSdkTests` (4).
- **Scripts.** `scripts/toolchain.py` is the one place for dotnet (`NB_DOTNET_ROOT`, else `DOTNET_ROOT`, else
  `~/.dotnet`; a run stops at once when that SDK does not satisfy `global.json`), Xcode (`DEVELOPER_DIR`, default
  Xcode 27.2), the simulator (`NB_SIMULATOR_UDID`) and the Android JDK (`NB_JAVA_HOME`, else what the .NET Android build
  resolves: `_JavaSdkDirectory` of an empty `net11.0-android` project after `_ResolveSdks`). Every child process gets the
  telemetry opt-out, `DOTNET_ROOT`, `DEVELOPER_DIR` and `MSBUILDDISABLENODEREUSE=1`; `DOTNET_CLI_HOME` is never set.
  `summary.json` / `vendor-summary.json` record `toolchain`: `xcodebuild -version`, Swift, `dotnet --version`, the
  installed iOS / Android / MAUI packs, the simulator and its runtime, the Android JDK and its version. Our fixture
  Maven repository is compiled by that JDK's `javac` (`--release 11`, unchanged), no longer by the first `javac` on
  `PATH` (Temurin 17 on this Mac). nbtool's facades are compiled by the JDK the app build passes
  (`$(_JavaSdkDirectory)`, now 21.0.8; part of the cache key) at `-source 1.8 -target 1.8`, unchanged: class files
  version 52, which D8 accepts for every API level the samples target (24 and later).
- **Scene lifecycle (iOS 27 SDK).** The SDK refuses an app whose Info.plist has no `UIApplicationSceneManifest` (error
  MT7199: "must use the UIKit scene lifecycle or they will crash at launch on iOS 27"). Every test app (`tests/apps`,
  the iOS apps of `tests/declared`, the vendor apps, the apps `scripts/verify.py` writes) gets `tests/apps/Scene.plist` as
  a `PartialAppManifest` and `tests/apps/Scene.cs` (a `SceneDelegate` that asks the app delegate, `ISceneApp`, to create
  its window for the `UIWindowScene`). What `FinishedLaunching` did (window, root view controller, starting the checks)
  moved unchanged into `SceneConnected`; no check changed. The MAUI sample follows the MAUI 11 template: a
  `SceneDelegate : MauiUISceneDelegate` and the template's scene manifest in `Platforms/iOS/Info.plist`;
  `MauiUIApplicationDelegate` already uses the scene, and the app finds its page through `ConnectedScenes` as before.
- **Runtime and P3.** CoreCLR is the default runtime of `net11.0-ios` (the bundle has `libcoreclr.dylib` and an
  `<App>.r2r.framework`). `Check.Runtime()` printed `mono=` from `Type.GetType("Mono.Runtime")`, a type that .NET 5+ Mono
  does not have either, so it said `False` under .NET 10's Mono too; it now tests `Mono.RuntimeStructs` (Mono's
  CoreLib only, as dotnet/runtime's own tests do). P0 now requires the toy app's bundle to carry `libcoreclr` and the
  app to report `mono=False`: the main run is the CoreCLR proof that P3 used to give with a preview SDK. The other
  runtime cannot be Mono: `UseMonoRuntime=true` stops with NETSDK1242 ("Building iOS projects with the Mono runtime is
  not supported in .NET 11.0 and later"). P3 (`--coreclr`, name kept) is now NativeAOT: `tests/apps/ToyApp` in Release
  with `PublishAot=true` (and `_IsPublishing=true`, which makes `dotnet build` use NativeAOT for the simulator as
  `dotnet publish` does for a device), launched with all 13 checks; P3 fails unless the bundle has neither a managed
  assembly nor `libcoreclr`.
- **Frameworks in the app.** CoreCLR adds `<App>.r2r.framework` (ReadyToRun code of the app's own assemblies) to
  `Frameworks/`. The P5/P6 checks that require an exact list of binding frameworks, and SharedDeps3App's own check, leave
  out exactly that name (`app_frameworks` in `scripts/verify.py`); any other extra framework still fails them.
- **Swift 6.4 links through the swiftc driver.** The wrapper of an Objective-C or binary module linked with
  `linkerSettings: [.unsafeFlags(["-ObjC"])]`; with Xcode 27.2 SwiftPM links the framework with `swiftc`, which stops with
  "error: unknown argument: '-ObjC'" (ObjcKit and BinKit wrappers failed). It is now `["-Xlinker", "-ObjC"]`, which both
  drivers pass to `ld`. Nothing else in the generator changed: the digester and symbol-graph output of Swift 6.4.2 gave the
  same member counts for every library (see the run below).
- **Android on .NET 11.** `RunAOTCompilation=false` (Mono AOT off, used by the R8 checks) is refused under CoreCLR
  (XA1044); those builds now pass `PublishReadyToRun=false`, the switch the message names. The SDK now skips a library's
  ProGuard file that contains a global option (warning XA4322), so the R8 control ("an .aar's consumer rules reach R8")
  no longer writes its file; see "R8 control" below for what replaced its evidence. The read-only emulator instance
  refused the 70 MB Debug APK of the MAUI sample after the plain app had been installed and removed
  (INSTALL_FAILED_INSUFFICIENT_STORAGE), so step A runs one emulator session per app, as the corpus run-time step already
  did; the runner now records the activity manager's lines per app. Those lines then showed why the plain Android sample
  had failed two checks in one of four runs: the window manager relaunched its activity right after the start
  ("finishDrawing of relaunch"), so the checks ran twice at once in one process (two `DONE` lines). A first attempt made
  the sample's activity handle the configuration changes of the MAUI template (`ConfigurationChanges`); three runs then
  passed, but that was chance: the relaunch came back the next day (see "One launch, one run of the checks" below, which
  has the cause and the fix), and the attribute was taken out again.
- **R8 control (2026-11-29).** The control's claim is "an .aar's consumer rules reach R8 in a Release build"; its
  evidence was that `-printconfiguration <path>` in the fixture's `proguard.txt` wrote a file. Android workload 37.2.31
  skips the whole rules file of a library when it has a global option ("Skipping library ProGuard configuration file …
  because it contains the unsupported global option '-printconfiguration'", XA4322), so that evidence cannot appear any
  more, whatever our code does. The claim is now proven with a rule the SDK passes on: a second fixture,
  `dev.nbexp.fixture:r8keep`, whose `proguard.txt` is one `-keep` line, taken as a plain `AndroidLibrary`; after R8 the
  class only that rule names is in `classes.dex` and a class no rule names is not (`dex_types` in `scripts/verify.py`
  reads the type descriptors of the APK's dex). The old experiment stays as a recorded step with what the SDK does now:
  XA4322, no file written, and the bait's own `-keep` rule lost with the file (no class of the .aar in the dex). That
  last part is what a library with a global option in its consumer rules costs an app on .NET 11 without us: its keep
  rules silently stop applying. Through `NativeBindingMavenDependency` only the option is removed from the bundled copy
  (reported, as before), the SDK skips nothing (no XA4322), and the `-keep` rule still reaches R8: a new step requires
  the fixture's non-public class `Hidden` (never bound, referenced by nothing) in the dex. Measured on the fixture only;
  no corpus library was checked for global options in its consumer rules.
- **Global R8 options the SDK refuses (2026-11-29).** The R8 control above showed that the .NET 11 SDK skips a library's
  whole `proguard.txt` when it has a global option from its list (dotnet/android `R8.cs`,
  `DisallowedLibraryProguardOptions`, and Microsoft's XA4322 page: `-dontobfuscate`, `-dontoptimize`, `-dump`,
  `-printconfiguration`, `-printmapping`, `-printseeds`, `-printusage`). nbtool removed the last five (they read or write
  files) and left `-dontobfuscate` and `-dontoptimize` in the bundled copies ("reported, not removed"), so a library with
  one of those two lost all its keep rules in a Release build, through us as without us. Both are now removed as well
  (only the option: the rest of its line and the file stay; `consumerRuleOptionsRemoved` lists each with the reason, and
  the build message names it); the other global options (`-dontshrink`, `-ignorewarnings`, …) are still kept and reported,
  and `consumerRuleGlobalOptions` now ignores options inside comments (the removed ones stay in the copy as comments).
  Measured with a new fixture, `dev.nbexp.fixture:r8global` (`-dontobfuscate` and a `-keep` line for the non-public class
  `Hidden`): as a plain `AndroidLibrary`, Release with R8, XA4322 and `Hidden` not in the dex (recorded SDK behaviour);
  through `NativeBindingMavenDependency`, no XA4322 and `Hidden` in the dex. A comment line that contains the option
  (`# removed by NativeBinding (-dontobfuscate: …)`) does not trigger XA4322 (same build). Bundled bytes change only for
  a library with one of the two options; the binding format is `nativebinding-android-binding-v3` (the tool hash in the
  key already changes with any nbtool build, the bump states the change of the bundled bytes and of report.json).
- **Manifest placeholders, NB2018 (2026-11-29).** Option D of `docs/research/android-manifest-placeholders.md`. Measured
  first: the Auth0 corpus app builds when the app sets Microsoft's `AndroidManifestPlaceholders`
  (`auth0Domain=example.invalid;auth0Scheme=demo`), and the merged manifest has both values and the app's id in
  `pathPrefix`: the SDK's merger applies the property to bundled library manifests, so no value has to pass through
  nbtool. Before generating (next to NB2012, not for design-time builds), nbtool scans the manifests of the bundled
  `.aar` files from verified bytes for `${name}`; `applicationId` is built in (the fixture's merged manifest has
  `dev.nbexp.placeholderapp.nbexp`); every other name needs a non-empty value, else one NB2018 per declaration naming
  each name with its component, element and attribute. Deviation from the design: the targets, not nbtool, read the
  property. They split it as the SDK's `ManifestMerger` task gets it (an array parameter: unescaped `;`; done with
  `RemoveDuplicates`, which takes the property as a task parameter, so nothing is globbed), blank the characters MSBuild
  or the shell would interpret, and pass `--manifest-placeholder-names` with the keys of the pairs that have a non-blank
  value; nbtool never sees a value, and none is written to a file (the design wrote the pairs to the state directory).
  So the lock file, the plan key and the binding cache key cannot depend on a value (step A: a changed value is a cache
  hit). With `%3B` between two pairs on the `-p:` command line the SDK sees one pair (measured with Auth0), and so does
  the check (step A). Not verified: whether the SDK trims keys (MSBuild trims each item; the check compares the trimmed
  key), whether `packageName` is built in (kept as a required name), whether `RemoveDuplicates` dropping a pair that
  differs only in case matters (it would be NB2018, not a silent pass), libraries from Microsoft packages (not checked:
  their bytes are not under our lock), and a placeholder outside an attribute (counted as required, "not in an
  attribute"; whether the merger requires it is not known). report.json: `bundledContents.manifestPlaceholders` and per
  module the names. Auth0 in the corpus: made-up values in `corpus-android.json` (`example.invalid`, `demo`), written
  into the app by `scripts/android_corpus.py`; without them the same app stops with NB2018 after 31 s instead of
  XAAMM0000 after about 60 s.
- **A bundled manifest nbtool cannot read, NB2019 (2026-11-29).** `AndroidHost.BundledContents` caught `XmlException` and
  `InvalidDataException` and reported nothing for that archive, so an `.aar` whose manifest did not parse was bundled
  with no permission, component or placeholder listed. Now, before generating, an `.aar` that is not a readable zip or
  whose `AndroidManifest.xml` is not well-formed XML is NB2019 with the coordinate and the parser's message (a new code:
  NB2011 means "differs from the lock", and these bytes are the locked ones; NB2001 would come only after the binding was
  generated), and `BundledContents` throws instead of skipping (the command-line path). Fixture
  `dev.nbexp.fixture:badmanifest` (an unclosed `<application>`), step A.
- **Includes in consumer rules found by position, NB2020 (2026-11-29).** Since the R8 consumer-rule handling was added
  (`AndroidHost.FileOptionLines`, before the move to .NET 11), every line of a bundled `proguard.txt` with a token
  starting with `@` was removed as an `@file` include. `@name` is also the annotation syntax of class specifications, so
  annotation-based keep rules went: in the corpus run of 2026-11-29, Auth0 (2 lines, gson `SerializedName`), Adyen's
  `app.cash.paykit:core` (4 `-if @kotlinx.serialization.Serializable …` lines), OneSignal (1), Stripe (3 lines of 3
  modules) and Intercom (1). Where the removed line opened a `{` block, its body and `}` stayed behind. Measured before
  the fix, Release with R8 (`-c Release -p:AndroidLinkTool=r8 -p:PublishReadyToRun=false -p:AndroidEnableProfiledAot=false`,
  compile only): Stripe failed, R8 "Expected char '-' at …/lp/289/jl/proguard.txt:3:5" (the orphaned `*; }` of
  `-keep @kotlinx.serialization.Serializable enum com.stripe.android.financialconnections.** {`); Auth0 built, with its
  `-keepclasseswithmembers class <1> { <init>(...); … }` rule silently widened (the annotated member line gone) and
  `-keep,allowobfuscation @interface …SerializedName` silently lost. The rule file is now read as R8's
  `ProguardConfigurationParser` reads it (`ConsumerRules`): a token stream over the whole file, `#` at a token boundary
  starting a comment; `@file` is an include only at option position (`acceptArobaseInclude` before the option's `-`),
  and in a class specification (`-keep*`, `-if`, `-assume*`, `-whyareyoukeeping`, `-checkdiscard`, …) `@name` before the
  class keyword, after `extends`/`implements` and in the member block is an annotation. Includes and file options go
  with exactly their tokens (blanked in place, line breaks kept, a comment at the end of the line), so nothing else of a
  rule goes with them. A file that cannot be followed (a `{` not closed, a `}` without its `{`, a token that is neither an
  option nor an include at option position, an incomplete class specification, an `@` after an option nbtool does not
  know) is NB2020 before generation, and nothing is bundled: removing there could drop a keep rule, keeping could keep an
  include. After the fix the five libraries' `consumerRuleOptionsRemoved` lists are empty, every other report field,
  the entry points and the APK results are unchanged (Intercom still fails on Microsoft's Paging package), and Auth0 and
  Stripe build in Release with R8 with the rules intact. A new fixture, `dev.nbexp.fixture:r8anno` (`-keep @… class *`, a
  `{ @… <fields>; }` member rule, and `@nbexp-missing-rules.pro`), shows both sides in step A: as a plain `AndroidLibrary`
  R8 fails ("Included file '…/nbexp-missing-rules.pro' not found"); through `NativeBindingMavenDependency` only the include
  is removed and listed, the build succeeds, and the non-public classes the annotation rules name are in the dex. The
  analyzer read 109 of 112 rule files extracted by the Release builds of Auth0 and Stripe (Microsoft packages included)
  with nothing to remove; the 3 it could not follow were the copies the old rule had broken. Adyen (54 bundled rule
  files) and OneSignal (4) were built in Release with R8 the same afternoon (`-c Release -p:AndroidLinkTool=r8
  -p:PublishReadyToRun=false -p:AndroidEnableProfiledAot=false` on the corpus apps, compile and link only): both exit 0
  with a signed APK, R8 ran, no XA4322, `consumerRuleOptionsRemoved` empty. That shows the rules are accepted by R8, not
  that the apps work after shrinking (neither is launched). Not measured: Intercom (it does not build) and Release
  builds of the other corpus libraries. The bundled rule files of the other corpus
  libraries were read by the full run that followed (second run of 2026-11-29, below): all 21 corpus bindings were
  generated with no NB2020, in Debug builds, where R8 does not run. Binding format `nativebinding-android-binding-v4`: the bundled
  bytes of those five libraries change (their archives are no longer rewritten).
- **Feed of partial runs (2026-11-29).** Step A packed NativeBinding.Build only when `.work/feed` had no package, so
  `scripts/verify.sh --only android` after an earlier run tested the earlier package (this round's first runs needed
  the feed deleted by hand). Step A, the Android corpus step and the run-time corpus step now pack it from the tree every
  time and remove NuGet's extracted copies of the same version (about two seconds each); a full run packs a few more
  times with the same content.
- **One launch, one run of the checks (2026-11-29).** The relaunch above also hit a corpus run-time app
  (`dev.nbexp.corpus.rcampr8`): two `DONE` lines, 40/40 and 41/41 for 21 checks, and the runner counted it as passed
  because it read the last `DONE` line. `scripts/run_android_apps.py` now fails an app with more than one `DONE` line.
  With that gate the plain sample failed 2 of 3 runs of step A the same afternoon, `ConfigurationChanges` or not. Cause,
  measured on the read-only AVD: `sys.boot_completed` is not the end of the boot. About 2 s later the launcher replaces
  Settings' `FallbackHome`, and about 4 s later the set of enabled resource overlays changes (38 to 35 `[x]` lines of
  `cmd overlay list`; the theme overlay controller runs when the user is unlocked), at which moment the window manager
  logs "finishDrawing of relaunch" for whatever activity is running: the launcher's when no app has been started yet,
  ours when the runner had already installed and started it. An overlay change is an assets change, which no
  `android:configChanges` value covers, so the attribute could not help. The runner now waits (`settle()`): a window
  other than `FallbackHome` has the focus and the enabled overlays have been the same for 10 s (at most 180 s, after
  which the run goes on and records `timedOut`); what it saw is in the result as `settle`. The sample's activity is as
  it was before; the plain corpus app starts its checks once per process (they take the `Application`, not the
  activity). This costs 10 to 20 s per emulator session. The global configuration (`am get-config`) was identical
  before and after a relaunch, and none of this depends on the bindings.
- **Run of 2026-11-29 on this toolchain** (clean `.work/`, the Mac awake throughout; logs and summaries in
  `.parallel-work/dotnet11-toolchain/full-run-2026-11-29/`): `scripts/verify.sh --coreclr --sdks --android-corpus
  --android-runtime` exit 0 in 1 h 34 min and `scripts/verify_vendor.py` exit 0 in 20 min. 341 unit tests; the 15
  Swift libraries with the same counts as the last .NET 10 run for every library (12398 of 14306 members emitted, 134
  partially, 1895 skipped by rule, 13 dropped); iOS entry points 179 of 179; P0 on CoreCLR, P3 on NativeAOT; P4 21 of 21,
  P5 16 of 16, P6 21 of 21, Android step A 35 of 35; Android corpus 15 of 16 APKs (Auth0) with 107 of 116 entry points,
  extension 4 of 5 (Intercom) with 29 of 40; 7 corpus apps on the emulator with one `DONE` line each (74 checks);
  10 vendor apps with 165 of 165 checks. An earlier attempt the night before was cut by the Mac's clamshell sleep and is
  not counted.
- **Second run of 2026-11-29, with the Android changes of that day** (manifest placeholders, consumer rules by
  position, NB2018 to NB2020, the emulator settle; clean `.work/`, no sleep event in the run's time span; logs and
  summaries in `.parallel-work/dotnet11-toolchain/full-run-2026-11-29b/`): the same two commands, exit 0 in 1 h 33 min
  and exit 0 in 21 min. What differs from the first run: 363 unit tests (22 new), Android step A 46 of 46 steps (11 new),
  Android corpus 16 of 16 APKs (Auth0 builds with made-up manifest placeholders; its entry points are still 5 of 8).
  Everything else is the same number for number: the 15 Swift libraries, iOS entry points 179 of 179, P3 to P6, Android
  entry points 107 of 116 and 29 of 40, extension 4 of 5 APKs (Intercom), 7 corpus apps with one `DONE` line each (74
  checks), 10 vendor apps with 165 of 165 checks. Each of the nine emulator sessions waited in `settle` (15 s in eight,
  17 s in one; two or three changes seen, 35 enabled overlays at the end). `scripts/update_android_baseline.py` added nothing (136 patterns).
  Another agent was building in a scratchpad copy during this run, so its timings are not from an idle Mac.
- **Third run of 2026-11-29, with the shortened forms of Kotlin default arguments merged** (the section below; clean
  `.work/`, no sleep event in the run's time span, no other build on the Mac; logs and summaries in
  `.parallel-work/dotnet11-toolchain/full-run-2026-11-29c/`): the same two commands, exit 0 in 1 h 38 min and exit 0
  in 19 min. What differs from the second run: 373 unit tests (10 new); Android corpus entry points 108 of 117 (one new
  StreamChat pattern, which passes only on a shortened form); the RevenueCat + Amplitude app 27 of 27 checks in Debug
  and in Release with R8 (21 before), so the 7 corpus apps have 86 checks, one `DONE` line each; 7,047 shortened-form
  overloads for 1,921 members in 13 libraries, the same number per library as in the table of the section below, no
  overload dropped by the compile fallback, 204 keep rules for `$default` helpers counted in the R8 build. Everything
  else is the same number for number: every count of every Android report other than those of the shortened forms
  (total, emitted, through facades, not usable, skipped, dropped; compared report by report), the 15 Swift libraries, iOS entry points 179 of 179, P3 to P6, Android step A
  46 of 46, 16 of 16 APKs, extension 4 of 5 APKs (Intercom) and 29 of 40, 10 vendor apps with 165 of 165 checks, the
  settle (15 s in eight sessions, 17 s in one). `scripts/update_android_baseline.py` added the new pattern (137
  patterns); the Android gate called again with it reports nothing.
- **Run of 2026-11-30, with the user additions merged and the package under test checked** (the last section of this
  file; clean `.work/`, no sleep event in the run's time span; logs and summaries in
  `.parallel-work/dotnet11-toolchain/full-run-2026-11-30/`): the same two commands, exit 0 in 1 h 45 min (12:06 to
  13:52) and exit 0 in 22 min (to 14:13). What differs from the third run of 2026-11-29: 393 unit tests (20 new); P4 31
  of 31 steps (nine `SwiftAdditions` steps and the package step), P5 17 of 17 and P6 22 of 22 (the package step), Android
  step A 61 of 61 (fourteen `JavaAdditions` steps and the package step); `AdditionsApp` on the simulator `DONE pass=5`
  and `pass=6` after the edit, `AndroidAdditionsApp` on the emulator `NBEXP DONE 5/5` (Debug, after the edit) and `4/4`
  (Release with R8), `MixpanelAdditionsApp` `4/4`. Everything else is the same, compared field by field with the third
  run's summary: for each of the 19 libraries and fixtures and the 8 SDKs the version, stage, member and type counts,
  fallback iterations, skip reasons and run-time checks (12398 of 14306 members for the 15 Swift libraries, iOS entry
  points 179 of 179 with the same result per pattern); every Android report in full (16 of 16 APKs, 108 of 117; extension
  4 of 5 and 29 of 40; 7,047 shortened-form overloads for 1,921 members); the 7 corpus apps with 86 checks and one `DONE`
  line each; the 10 vendor apps with 165 of 165 checks and the same findings. `scripts/update_android_baseline.py` added
  nothing (137 patterns); the gates are empty.
- **Evening run of 2026-11-30, with extensions of library types in `SwiftAdditions` merged and the commit of the cache's
  repository kept out of the bindings** ("Nothing of the repository the cache is in" above; clean `.work/`, no sleep
  event in the run's time span; logs and summaries in `.parallel-work/dotnet11-toolchain/full-run-2026-11-30c/`): the
  same two commands, exit 0 in 1 h 44 min (21:41 to 23:25) and exit 0 in 21 min (to 23:47). The run before it
  (15:31, before the fix, `full-run-2026-11-30b`) had ended with exit 1 on one step: P6's regenerated entry
  differed because a commit was made in the checkout between the two generations. What differs from the run of 12:06
  above: 405 unit tests (12 new); P4 35 of 35 steps (four steps for extensions in additions), P6 25 of 25 and Android
  step A 63 of 63 (the five repository steps). P6: the regenerated entry is byte-identical at two commits of the run's
  own repository (assembly `3e5cc1ff…`, the hash the two partial runs of the afternoon gave as well: six commits, three
  runs, one set of bytes); none of the 34 binding assemblies the run wrote to the caches names a commit; neither
  package of `nbtool pack` names a repository or a commit; the control library built in that repository carries its
  commit. Android: the 14 `lib/` files of the two caches are identical and name no commit. Everything else is the same,
  compared field by field with the summary of the 15:31 run after replacing cache keys, process ids and times: the 19
  libraries and fixtures and the 8 SDKs (12398 of 14306 members for the 15 Swift libraries, iOS entry points 179 of
  179), P3, P5 17 of 17, both Android corpus sections in full, the 7 corpus apps on the emulator, the 10 vendor apps
  with 165 of 165 checks and the same findings. `scripts/update_android_baseline.py` added nothing (137 patterns); the
  gates are empty.
- **What the declared steps of the third run of 2026-11-29 really ran** (found on 2026-11-30 by the agent that built the
  additions, confirmed here). `~/.nuget/packages` held a `NativeBinding.Build 0.1.0` created on 2026-11-29 at 17:01 by an
  ad-hoc `dotnet build` of a corpus app that did not set `NUGET_PACKAGES`; its `nbtool.dll` was the tool as built at
  15:23 that day. `tests/declared/Directory.Build.props` names that folder as a restore fallback folder, and NuGet takes
  a package from the packages folder, then from the fallback folders, and only then from a source, so every build under
  `tests/declared` used that copy instead of the one packed into `.work/feed`: P4, P5, P6 and the vendor apps of the
  third run. The Android steps were not affected (their apps have packages folders of their own without that fallback;
  the shortened forms, which the stale tool did not have, were generated). Between the stale tool and the tree of the
  third run only Android files differ under `src/`, so the iOS code those steps ran was the tree's. The runs before
  17:01 that day cannot have used it (the folder's creation time). Since 2026-11-30 the scripts do not depend on that
  folder: after every pack NuGet extracts the feed's package into the packages folders under `.work/`
  (`toolchain.install_tree_package`), every phase ends with a step that compares the package the builds used with the
  `.nupkg` file for file and reads the resolved path from each `project.assets.json`, the corpus, run-time and vendor
  scripts record the same per build, and the Android gate fails on any difference. The run above was made with the
  stale copy still in place as a control, and every package step passed; in a first attempt, where the extraction step
  itself was wrong (a property that made the restore fail), the same steps failed P4, P5, P6 and A. One line was
  changed after the run: `android_corpus_step` dropped `packageProblem` when it copied the corpus results into the
  summary, so the gate could not see it for the 21 corpus builds (the raw results had it: no problem in any). The fixed
  step was run on the stored results (every record has the key; the gate reports nothing, and reports the library when
  a problem is put in or the key is taken out). The stale copy was deleted after the run.


## Android: shortened forms of Kotlin default arguments (experiment X2, 2026-11-29)

Owner's go-ahead that day ("to lecisz z X2"), from `docs/research/lower-level-approaches.md` (H1, X2). Code:
`src/NativeBinding.Tool/Android/DefaultArgsOverloads.cs` (rules, emission, keep rules) and
`AndroidBinding.Defaults.cs` (the binding's part: `Additions/NBDefaults.g.cs`, compile fallback, report); hooks in
`ApiCensus.cs` (per-parameter default flags `defaults` on a member row, `defaultsSkip` when they cannot be attributed,
class tags `final` and `inner`), `AndroidBinding.cs`, `AndroidCommands.cs` (shape `defaults`, binding cache format `v5`);
superclass chains from class files: `JvmClassPath.cs`. Unit tests: `AndroidDefaultArgsTests` (10).

- **Mechanism.** kotlinc emits for a function with default values a public static synthetic helper
  `name$default(receiver?, p1…pn, int mask…, Object marker)` and for a constructor a synthetic constructor
  `(p1…pn, int mask…, DefaultConstructorMarker)`. Workload 37.2.31 binds only the full method; javac refuses a synthetic
  member, JNI does not look at the flag. Each overload is the generator's own body of the full method (so every parameter
  is marshalled as the generator marshals it) with: the omitted parameters as locals holding zero/null, the helper's
  member id, the receiver as first argument (instance members; Kotlin then calls the method virtually, so overrides
  run), one mask word per 32 value parameters with bit `i` set for each omitted parameter `i`, a null marker, and the
  call through the type's `_members.StaticMethods` (constructors: the same `StartCreateInstance`/`FinishCreateInstance`
  path with the synthetic signature). No reflection, no Java facade, no javac. Instance forms wrap the copied block in
  `try … finally { GC.KeepAlive (this); }`: `InstanceMethods.Invoke…Method (__id, this, …)` keeps the receiver alive
  after the JNI call, the static call the copy makes does not (review 2026-11-29). A full method with
  `[global::System.Obsolete …]` (Kotlin `@Deprecated`) gives each form the same attribute line(s); no other attribute is
  copied.
- **Which forms.** The trailing forms only: with value parameters p1…pn whose last t are defaulted, overloads that keep
  n−1 … n−t of them (positional C# calls can express nothing else; dotnet/android#13582 makes the same choice). A
  defaulted parameter before a required one is passed explicitly in every form (its mask bit stays clear); a member
  whose last parameter is required gets no form. Named-argument subsets (`User(id, image = …)` skipping `name`) are not
  generated.
- **Mask bits, measured.** Bit `i` belongs to Kotlin value parameter `i`; an extension receiver is a JVM parameter
  without a bit (javap of `AnimationConstantsKt.fadeOut$default`, Stripe ui-core, and Amplitude's
  `RemoteConfigClientKt.getInt$default`: bit 0 guards the first parameter after the receiver). Check of every
  member that got forms (`reference/measurement/android/tools/check_default_masks.py`): in javap's code of its helper,
  the block guarded by bit `i` stores into the JVM slot of value parameter `i` (receiver and owner offsets, long/double
  slots counted). After the review rules, every corpus library with forms (standalone `nbtool android-generate`; Coil and
  Facebook per root, the corpus apps bind them grouped): Stripe 391/391, StreamChat 643/643, Adyen 383/383, RevenueCat
  158/158, Auth0 82/82, Coil 22/22 and coil-network-okhttp 27/27, Amplitude 46/46, OneSignal 75/75, AppsFlyer 7/7,
  Mixpanel 13/13, facebook-core 20/20 and facebook-login 21/21, Mapbox 32/32, Intercom 42/42; no member bad.
  Repeated on the merged tree after its full run (2026-11-29, 20:45–21:07, the same fifteen standalone generations from
  a fresh Maven cache, all exit 0; `.parallel-work/dotnet11-toolchain/x2-maskcheck-2026-11-29/`): the same count for
  every one of them, 1,962 members checked, none bad.
- **Fail closed (each listed in `report.json` → `shortenedForms.skippedByReason` and in the member's reason).** No
  per-parameter flags in the metadata; JVM parameters that do not match the value parameters (an inner class's outer
  instance, context receivers); no helper with exactly the expected descriptor in the same class file (a helper only on
  `$DefaultImpls`, or none); suspend functions (the `…Async` wrapper has no shortened forms); `@JvmSynthetic`; value
  classes or hidden JVM names in the signature; interface members (the helper is not on a bound class); companion
  members (the companion instance is not reachable, BG8401; the companion facade has no shortened forms); constructors
  of classes that are not final (a C# subclass is created through its Java callable wrapper, which has no synthetic
  constructor; the same limit as #13582); a C# signature that a member of the type, of a generated supertype or
  `Java.Lang.Object` (by name and arity) already has (`@JvmOverloads` overloads, Java overloads, `ToString()`), or that
  the shortened form of another member already took; a generated body of an unknown shape (one member id, one argument
  array whose size and assignments match the parameters, exactly one invocation of a known kind). A form that does not
  compile is dropped by the compile fallback (errors in `NBDefaults.g.cs`, mapped by line), reported in
  `shortenedForms.compileFallbackDrops`.
- **Rules added after the review (2026-11-29).** (a) *Superclass methods.* C# member lookup drops every candidate of a
  base type once a more derived type declares an applicable method, while Kotlin prefers the inherited method that needs
  no default (with inherited `foo(a: Int)` and declared `foo(a: Int, b: Int = 0)`, `x.foo(1)` calls the inherited one); a
  form could take such calls, also through conversions (int to long, a class to its base), and the binding's NoWarn
  hides CS0108/CS0114. So no form (static ones included) when any class of the superclass chain declares a public or
  protected, non-synthetic method with the same Java name and the same parameter count as the form (kept value
  parameters plus an extension receiver). The chain is read from class files (`JvmClassPath`: the bundled archives, the
  restored packages' archives, the platform's `android.jar`; first archive wins); a superclass that cannot be read
  means no forms for the class, with that reason. Interfaces are not searched (the rule is about inherited methods C#
  hides). Reasons: "a superclass method with the same name and parameter count: <class>.<name>/<n>", "the superclass <x>
  of <class> cannot be read from the class path"; counts in `shortenedForms.superclassRule`. (b) *Inner classes.* An
  inner class's JVM constructors take the outer instance first, a parameter the Kotlin constructor metadata does not
  list, and the census matches constructors by JVM parameter count, so the flags could come from another constructor:
  no constructor forms for an inner class (Kotlin metadata `IsInner`, or an InnerClasses entry without `ACC_STATIC`).
  Other hidden JVM constructor parameters checked: enum constructors (name, ordinal) are private; local and anonymous
  classes (captured values) and the private constructor of a sealed class (reached through a synthetic
  `DefaultConstructorMarker` constructor without a mask) are excluded by the census before this rule; value-class
  constructors are `constructor-impl` statics, excluded as well. (c) *Name/arity fallback.* A JVM method that matches no
  Kotlin function by name and descriptor is matched by name and arity; its flags are used only when no other Kotlin
  function of the class (signature-keyed ones included) has the same JVM name and arity, otherwise the member gets no
  forms with its own reason (`defaultsSkip`; the census tags are unchanged).
  Measured cost of (a)–(c) (corpus apps after the rules, `android_corpus.py`, all 13 libraries with forms): no form left
  out by any of them, no class with an unreadable superclass, members with forms and overloads unchanged in every
  library. Probe with the same lookup on Stripe: 1,106 method forms, none with a superclass method of the same name and
  parameter count (237 of the owners extend `java.lang.Object` directly, the rest extend library classes); the lookup
  itself finds `android.widget.TextView.setText/1` and `java.lang.Object.toString/0`. Stripe has 2 inner classes and
  neither has a constructor with default arguments; no member needed the name/arity fallback with an ambiguous match.
  Forms of deprecated members now carry `[Obsolete]`: 218 of Stripe's 1,277 forms (the generator also marks members
  Google restricts to its library group with `[Obsolete (…, DiagnosticId = "XAOBS001")]`; those forms carry it too).
- **R8.** One `-keepclassmembers` per called helper (`… { static R name$default(…); }`, constructors
  `… { <init>(…, int, kotlin.jvm.internal.DefaultConstructorMarker); }`) in the binding's consumer rules, next to the
  synthetic facade's. Measured on the R8 Release build of the RevenueCat + Amplitude app (`RcAmpR8`, dex read with
  `dexdump` of build-tools 37.0.0): the two bindings carry 204 such rules; all 108 `$default` methods named by a rule are
  in the dex. A/B control, the same app and R8 with the shape `defaults` switched off (no overloads, no rules, the
  checks that call them left out): 107 of those 108 methods are gone while their classes stay, among them every helper
  the run-time checks call (`getString$default`, `getStringList$default`, `Identity.copy$default`, …). R8 does remove an
  unreferenced helper (it cannot see a JNI call), and the rule is what keeps it. Synthetic constructors are kept by
  the SDK's own generated rule for every bound type (`<init>(...);` in `proguard_project_references.cfg`); the
  constructor rules are redundant there and kept for builds without that file.
- **Determinism, forward compatibility.** Sorted by census key; same input and toolchain give the same file (unit test;
  Stripe generated twice into two directories with `nbtool android-generate`: the same `NBDefaults.g.cs`, keep rules and
  binding DLL SHA-256; the existing determinism step of `--only android` passes). The binding cache key format moved to `nativebinding-android-binding-v5` (the bundled bytes do not
  change, the binding assembly and its rules do). The shape `defaults` of `NativeBindingAndroidFacades` (on by default)
  switches the overloads off; a binder whose `api.xml` carries `kotlin-default-jni-signature` (#13582, net12.0-android)
  switches them off by itself, reported as `shortenedForms.off`.
- **Measured** (`scripts/verify.sh --no-unit --only android-corpus --android-runtime`, 2026-11-29 16:37–17:28, exit 0,
  the Mac awake; summaries kept with the hand-back, not in `verification/`; the full run on the merged tree, 18:43–20:21
the same day, gave the same number in every cell of the table below, with the second run as "before"). Members usable before and after are the same in
  every library (emitted, dropped, skipped, not usable unchanged; Stripe and StreamChat also compared member by member:
  no status changed). Members with default arguments, full parameter list only → with shortened forms (overloads):

  | Library | full list only before | after | with shortened forms | overloads |
  |---|---:|---:|---:|---:|
  | Stripe | 631 | 240 | 391 | 1,277 |
  | StreamChat | 787 | 144 | 643 | 2,975 |
  | Adyen | 462 | 79 | 383 | 1,173 |
  | RevenueCat | 228 | 70 | 158 | 589 |
  | Auth0 | 106 | 24 | 82 | 292 |
  | Coil | 44 | 16 | 28 | 131 |
  | Amplitude | 79 | 33 | 46 | 121 |
  | OneSignal | 119 | 44 | 75 | 161 |
  | AppsFlyer | 18 | 11 | 7 | 23 |
  | Mixpanel | 13 | 0 | 13 | 21 |
  | Mapbox (extension) | 83 | 51 | 32 | 141 |
  | Intercom (extension; app does not build, baseline) | 75 | 33 | 42 | 98 |
  | Facebook (extension) | 43 | 22 | 21 | 45 |
  | **Total** | **2,688** | **767** | **1,921** | **7,047** |

  Libraries bound from Microsoft's packages (OkHttp, Retrofit, Glide, Lottie, Google Maps, Firebase, Google Sign-In,
  ML Kit) generate nothing, so they get no forms (OkHttp 11, Credentials 63 members stay "full list only"). The compile
  fallback dropped no overload in any library. Entry points 108/117 (before 107/116: the new StreamChat pattern) and
  29/40 in the extension; the Android gate has no failure. Why the remaining members have no form (Stripe + StreamChat,
  `skippedByReason`): an existing C# member with the same signature, mostly `@JvmOverloads` (284 members, some only for
  part of their forms), companion members 105, a defaulted parameter before a required one 50, interface members 31,
  suspend functions 39, value classes 16, constructors of open classes 7, no matching synthetic constructor 4; plus
  members that are not usable anyway (Compose 62, not in the generated code 90).
- **Run time** (read-only emulator, `scripts/android_runtime_corpus.py --only RcAmp,RcAmpR8`, the RevenueCat + Amplitude
  app with made-up keys; six new checks in `tests/declared/CorpusRuntime/RevenueCatAmplitude.cs`, no network of our
  own). Each compares the shortened call with the full call given the default that the library's bytecode computes
  (read with javap from the pinned artifacts), with defaults chosen not to be zero/null where the library has such,
  so that a wrong mask bit or receiver would show: Amplitude `RemoteConfigClientKt.getString(map, key)` (extension
  function; default `""`, and Kotlin's null check on the parameter would throw if the bit were wrong) and
  `getStringList(map, key)` (default `emptyList()`); `NetworkTrackingOptions(captureRules)` and
  `(captureRules, ignoreHosts)` (constructor; `ignoreAmplitudeRequests` defaults to `true`, equal to the full call by
  the data class's `equals`); `FrustrationInteractionsDetector.ClickInfo(x, y)` (constructor; `long` default
  `System.currentTimeMillis()`, inside the window measured around the call); the data class `Identity.copy()` and
  `copy(userId)` (instance helper; the defaults are read from the receiver: `copy()` equals the original and is
  another object, `copy("w")` keeps the receiver's `deviceId` and properties); RevenueCat `PurchasesError(code)` and
  `VirtualCurrency(balance, name, code)` (null defaults, equal to the full call). Debug: 27/27 (`DONE 27/27`, the 21
  earlier checks unchanged); Release with R8: 27/27.
- **Not done.** Interface members (a default interface method in a `partial interface` could carry them), companion
  members (through the companion facade), suspend functions (a shortened `…Async`), constructors of open classes,
  named-argument subsets, `@JvmSynthetic` members with defaults. The analysis H1 counted members per library; the
  overloads per member and the skip reasons above are the measured version of it.

## User additions: `SwiftAdditions` and `JavaAdditions` (2026-11-30)

The escape hatch for a member that has no rule (iOS) or that the binder leaves out (Android): the developer writes a few
lines in the library's own language next to the app, exposing what they need in a shape that has a rule; the build
compiles them with the library and binds them into the same binding, cached and deterministic like everything else.
Code: `Integration/AdditionsSource.cs` (shared), `Build/Pipeline.cs` and `Integration/Resolver*.cs` (iOS),
`Android/AndroidBinding.Additions.cs` and `Android/AndroidCommands.cs` (Android), the targets
(`NativeBindingResolve`, `NativeBindingMavenAdditionsSources`). Unit tests: `AdditionsTests` (31; 11 of them for the
extension members below).

- **Which files** (both). Every `*.swift` / `*.java` below the directory (relative to the project, or absolute),
  recursively; hidden directories and `.build`, `.swiftpm`, `.git` are not searched; a symbolic link is refused (what is
  compiled must be what is hashed); ordinal order of the relative path with '/'. A missing directory, one without such a
  file, or one that cannot be read is an invalid declaration (NB1002 / NB2002). The content hash (relative path and the
  SHA-256 of the bytes of each file, order-independent) is one more line of the binding's cache key, present only when
  additions are declared, so the key text of every declaration without them is the text it was (only the tool hash
  changes, as with every new tool). The lock files are not touched: the additions are local source, like a local package.
  What is compiled is a copy whose hash is checked against the key's before anything runs.
- **iOS: a target of the wrapper package, not a package of its own.** The files become `Sources/<Id>Additions/` of the
  generated wrapper package `NB<Id>`, a second target that depends on the declared products; the wrapper target depends on
  it. Considered first: a generated local package depending on the declared one, added to the wrapper's graph. A target is
  less: no package identity, no path-dependency copy, no pins (the lock is the same), built by pass 1 like the library
  (its `.swiftmodule` is in the products directory, so the digester and the symbol graph read it exactly like a library
  module), linked into the one dynamic framework (no second framework to embed). The module is appended to the module
  list after discovery (or the explicit `Modules`), so the one generator run has the library's modules and the additions:
  a library type in an addition's signature is the same type entry, hence the same C# type, and the library's types are
  planned first, so their C# names never change because additions exist (a clash renames the additions' type). Globals of
  the module are statics of `<Id>AdditionsGlobals` (the existing per-module rule). A library module called
  `<Id>Additions` fails the generation with a clear text (NB1010 "cannot be used"). `WriteGraph` leaves the additions'
  object out of what the framework "links", so they never make two declarations overlap.
- **iOS errors.** Pass 1 compiles the additions; its output is read for `Sources/<Id>Additions/<file>:<line>:<col>: error:`
  (either spelling of the work directory) and mapped back to `<SwiftAdditions>/<file>`: stage `additions-build`,
  `additionsErrors` in report.json, NB1010 with up to five errors. Pass 1 has no compile fallback, and the wrapper stage's
  fallback maps only lines of `Wrapper.swift`: an error in a user file there would be "outside any droppable member" and
  fail the generation. Nothing of the developer's code is ever dropped. NB1011 (warning, on every build, from the entry's
  report): every declaration of the additions that is skipped or dropped. (Until the extension rule below, members of an
  extension of another module's type were all "excluded" with "extension on external type" and warned about as well.)
- **iOS groups.** A group framework is assembled from the members' compiled wrappers (one wrapper target per member); an
  additions target is not carried into it, so a group with a member that has additions is refused with NB1006 instead of
  bound without them.
- **Android: compiled by nbtool, bound by the binder.** As the facades: the build's `javac` with `-proc:none
  -implicit:none`, Java 8 level, `android.jar` as boot class path, the closure (bundled archives, the restored Microsoft
  packages' archives) as class path; compiled once before the binder runs, into `additionsjar/<Id>.additions.jar`
  (deterministic jar), bound with `AndroidLibrary Bind="true"` in the same binding project. A javac error is NB2021 (file as
  the developer named it, line, message, javac's `symbol:` line); the fallback never sees the sources. A class name that
  is taken (any class of the class path or of `android.jar`, the companion/synthetic facade classes the census would give,
  NativeBinding's coroutine helper package) is NB2022: two classes of one name in an app are a d8 error or, worse, one
  silently shadowing the other. The report is two passes of the same report builder over the library's census with the
  additions' census appended (inheritance between them resolves), so the library's `members` and `reasons` are computed
  exactly as without additions; the additions' rows carry `"additions": true`, their counts are in `additions.members`, and
  NB2016 ignores them. NB2023 warns per class or member of the additions the binder or the fallback leaves out.
- **Android: the app's own javac.** A .NET for Android app takes every `**/*.java` in its folder as `AndroidJavaSource` and
  compiles it into the app (measured: d8 "Type dev.nbexp.extras.GreeterExtras is defined multiple times" for additions
  inside the project folder). The target `NativeBindingMavenAdditionsSources` removes the additions' files from
  `AndroidJavaSource` before the SDK reads the items. `Remove` with absolute paths does not match the glob's relative items
  (tried with a probe project); `MatchOnMetadata="FullPath"` does.
- **Android: R8.** The SDK writes `-keep class X` / `-keepclassmembers class X { *** m(...); }` for every bound member of
  every bound type into `proguard_project_references.cfg`, the additions' included. Measured on `AndroidAdditionsApp` in
  Release with R8: the rules name `GreeterExtras.create`, `version`, `joinedCalculator`; `dexdump` shows the three methods
  in the dex while the library's private field `Greeter.prefix` is renamed (R8 ran); the app passes its checks on the
  emulator. No keep rule of NativeBinding is added.
- **Android: where no binding is generated** (Microsoft publishes the library's binding package; nothing is generated to
  compile into) the additions are refused with NB2024, which names the remedy `MicrosoftPackage="false"`. The "better
  variant" (an additions-only binding compiled against Microsoft's jars and referencing Microsoft's assemblies) is not done.
  Declarations generated together because they bundle a common module are refused with NB2024 too.
- **Determinism.** iOS: MiniPkg with additions generated twice into two work directories: `ApiDefinition.cs`,
  `StructsAndEnums.cs`, `Wrapper.swift`, the framework binary, `Mini.Binding.dll` and report.json identical. Without
  additions, the base tool and this one give identical outputs for MiniPkg (all generated files, the framework binary, the
  binding assembly, report.json, graph.json, types.json) and for the Android greeter (`android-generate`: report, census,
  Metadata.xml, binding assembly). The golden files of the unit tests are unchanged.
- **Measured** (2026-11-30, the Mac awake throughout; `scripts/verify.sh --only declared --no-unit` and `--only android
  --no-unit`, the new steps; summaries kept with the hand-back, not in `verification/`). iOS (P4):
  `tests/declared/AdditionsApp` declares KeychainAccess 4.2.2 from git with `SwiftAdditions`: the library's `members` are
  the same object as those of the same declaration without additions (87 of 96, `Keychain.allKeys(_:)` "tuple" and
  `Keychain.allItems()` "nested collection" still skipped), the additions 4 of 4 bound; on the simulator the additions
  return `KeychainEntry[]` built from the library's tuples, take the library's `Keychain` and `ItemClass` (DONE pass=5
  fail=0); the second build is a cache hit that starts no process; an edited file regenerates (one miss) and the added
  function is called on the simulator; on MiniPkg: a compile error is one NB1010 naming
  `../adds-broken/Sub/Broken.swift:4:12: error: cannot find 'notDefined' in scope`, a generic function and an extension member
  give one NB1011 each (a plain function none), a missing directory NB1002, and FeatureA with additions next to FeatureB
  (shared SharedCore) NB1006. P5 and P6 pass unchanged in the same run. Android (A): `tests/declared/AndroidAdditionsApp`
  (our greeter, companion facade off): library 12 of 16 usable (the 3 callable companion members dropped), additions 3 of
  3, the lock record equal to the greeter record of `AndroidDeclaredApp`; cache hit; an edit regenerates; Release with R8:
  the SDK's keep rules and the dex hold the additions' members; on the emulator Debug after the edit `NBEXP DONE 5/5`,
  Release with R8 `NBEXP DONE 4/4`; NB2021, NB2022 (nothing cached for either), NB2023, NB2002, NB2024 for a group (greeter +
  core) and for OkHttp 5.5.1 (Microsoft's package). Corpus: Mixpanel 8.13.0 (`tests/declared/MixpanelAdditionsApp`, Id
  `MixpanelX`): the library's `members` equal those of the supply-chain app's Mixpanel binding (549 of 551, the two dropped
  are `MixpanelFlagVariant.source` and `Source.Fallback.reason`, fields named like nested types), additions 2 of 2; on the
  emulator, without a Mixpanel instance, token or network, the fields read through the additions are the binding's types
  (`NBEXP DONE 4/4`). The earlier steps of A pass unchanged (AndroidDeclaredApp 40/40, MAUI 35/35). The first A run failed
  one new step because of an error in its own assertion (the companion's private constructor, status "excluded", was counted
  as a companion member); after the fix the run passed.
- **Confirmed on the merged tree** (2026-11-30): 393 unit tests; the two partial runs again (11:40 to 12:06, both exit
  0), then the full run and the vendor apps (12:06 to 14:13, both exit 0; "Run of 2026-11-30" at the end of "Move to .NET 11
  and Xcode 27.2" above). Every step named in the paragraph above passed in each of them, with the package the builds used proven to be
  this tree's. The `-p:RestoreAdditionalProjectFallbackFolders=` that the new iOS steps were written with is gone: the
  scripts now install and check the package for every build of a phase (`docs/development.md`, "The package under test").
- **iOS: members of extensions of library types (2026-11-30, later the same day).** The natural way to write an addition,
  `extension Keychain { public func allEntries() -> [KeychainEntry] … }`, was only NB1011. Now a member of an extension in
  the SwiftAdditions whose extended type is a class, struct or enum bound in this run (a box, a payload-free enum's static
  holder, an Objective-C class, a class with a generic ancestor; not an instantiation) is generated by the type's own
  member rules, after the type's own members, as a member of the type's C# type: `keychain.AllEntries()`,
  `keychain.EntryCount`, `Keychain.Shared(…)` (`[Static]`). One shape differs from a member of the type itself: an
  initializer becomes a static factory `Create…`, never `init` of the box or a C# constructor, because it could take the
  constructor signature of one of the type's own initializers, or an `init` selector a subclass box also declares (Swift
  then wants `override` on the library's subclass member, a compile error that drops it). Code:
  `Generation/Generator.Extensions.cs`; `GenOptions.ExtensionModules` names the modules whose extensions are read, and the
  pipeline puts only `<Id>Additions` there (so the rule is a switch: see below). They are reported with `"additions": true`
  and the path of a member of the type, counted in `additions` only.
  - *The library's part does not change.* Their wrapper names and selectors carry `nbx_` (library members get none,
    `nb_` or `nbs_`): without it an additions selector in a base box's selector set, which subclass boxes inherit, makes
    `Unique` rename a subclass's library selector (unit test with Rules `Shape` / `Square`: `side` would become `side_2`).
    Their C# names are resolved after the type's own names, which are resolved alone exactly as without them; an
    extension member whose resolved name a member of the type itself holds (or of a bound library superclass, or the
    `…Async` twin bgen adds) is not bound: NB1011 "its C# name Run is taken by a member of Engine itself (the library's
    member keeps it); give it another name in the SwiftAdditions". Name-only on purpose: a C# overload with other
    parameter types would compile but can make an existing call (`Foo(null)`) ambiguous. A member whose mapping would
    create a new instantiation box of a generic library type is refused (it would bind library members for that
    instantiation). The metatype boxes, the platform-class accessors and the cast helpers no longer read conformances and
    extensions of the additions (an additions `extension UIView: LibProtocol` could bind library members before).
    Without additions every one of these paths sees what it saw before.
  - *Clashes with the library's Swift members* (measured with the base tool on MiniPkg, 14:38 to 14:45): an extension
    member with the library member's name, labels and parameter types (`run(times:)`), a property of the same name
    (`shade`, `Config.name`), a static of the same signature, and one that differs only in its return type
    (`maybe(_:) -> Int?`) each made the wrapper's call of the LIBRARY's member "ambiguous use of …", and the compile
    fallback dropped the library's member (a silent loss that existed whether or not extension members were bound,
    because the wrapper imports the additions module). Worse, `static func make() -> Engine` next to the library's
    `make(name: String = "engine", retries: Int = 3)` compiled without error, and the library's binding `Engine.Make()`
    (the variant without the defaulted arguments) called the additions' `make()`: the disassembly of the wrapper's
    `nbs_make()` shows `Engine.init()` inlined from the additions, while `nbs_make(name:)` calls the library. Other
    parameter types (`run(times: String)`) compiled and kept calling the library. The rule now
    (`Generator.AdditionsClashes`, before anything is generated): a member of an additions extension of a library type
    (bound or not) clashes with a library member of that type (or of a library extension of it) of the same kind,
    static-ness and name when it can be called with the labels and parameter types of a call the binding makes of the
    library's member: the library's full form or one that leaves out trailing defaulted arguments (the forms the generator
    binds), the additions' member with any of its defaulted parameters left out (a property: by name). The last part
    comes from the review before the merge: the hand-back compared trailing forms on both sides, and Swift lets a call
    leave out any defaulted parameter, so `f(q: Int = 0, a: Int = 0, b: Int)` of the additions next to the library's
    `f(a:b:c:d:)` (two defaults) was not seen, although the binding's call `f(a:b:)` fits both. Measured that day with
    three modules of our own (Swift 6.4.2, a library, an additions module, a caller; sources and output in
    `.parallel-work/dotnet11-toolchain/additions-ext-2026-11-30/swiftrank/`): that call goes to the ADDITIONS' member
    (one default left out against two), without any diagnostic; `f(a:b:c:)` goes to the library; with the same number of
    defaults left out on both sides the call is "ambiguous use of", with the note "found this candidate in module" for
    each (the text the net below looks for); a library member that needs no default wins over an additions member that
    needs one. The rule refuses that last case too, on purpose (it does not count defaults). Globals likewise against a
    library module whose globals the wrapper calls unqualified. Any clash stops the
    generation: NB1010 "cannot be used: the SwiftAdditions declare members the library declares too: Engine.run(times:) of
    the SwiftAdditions and Mini's Engine.run(times:) have the same name, argument labels and parameter types …" (or "can
    both be called as make() once default arguments are left out"). The net behind it: a library member whose wrapper
    error says "ambiguous" while the compiler names a candidate in `<Id>Additions` stops the generation with NB1010
    instead of being dropped (`Pipeline.AmbiguousWithAdditions`).
  - *Refused, each NB1011 with what to write instead:* an extension of a type this binding does not wrap (`extension
    String`, `extension UIView`: "… of module Swift, a type this binding does not wrap (no rule); write a free function that
    takes the value"), of a library protocol ("… write a free function that takes any P"), of a generic library type and a
    constrained one (`where`), of a library type that is skipped (with its reason) or dropped by the fallback, of an error
    type, of a SwiftUI view; a type declared inside an extension ("declare it at the top level of the SwiftAdditions":
    planning it would need the extended type's module in its Swift spelling); a conformance an extension adds (an entry
    of kind `Conformance`, path `Config: Describes`: C# cannot pass the library value as that protocol). The usual member
    rules give their own reasons (a generic member: "generic method"; an instance member of a payload-free enum).
  - *Symbol graph.* `swift-symbolgraph-extract` writes the additions' extension members into
    `<Id>Additions@<Module>.symbols.json`; they are merged into the module's file as for clang module sets (without it every
    such member was "no symbol-graph entry"). Library modules are read as before.
  - *A switch for libraries.* Adding a library module to `ExtensionModules` would bind its extensions of other modules'
    types (NukeUI's of Nuke) the same way. What that would take: a report flag other than the module for "bound through an
    extension"; NB1011's wording (ReportUnboundExtension) is the additions'; the three scans that skip `ExtensionModules`
    must keep reading library modules (split the set into "bind extension members from" and "user code"); the clash check
    is not needed (a library compiles with its own extensions); the identity with today's output changes by design.
  - *Measured* (2026-11-30): `scripts/verify.sh --only declared --no-unit`, 15:06 to 15:23, exit 0, the
    Mac awake throughout: P4 35 steps, P5 17, P6 22, none failed, each phase's "every build used this tree's
    NativeBinding.Build" passed. `tests/declared/AdditionsApp` now also extends `Keychain` (`allEntries()`, `entryCount`,
    `shared(service:)`, `sameService(as:)`): the additions 8 of 8 bound, `notBound` 0; the library's `members` (87 of 96) and
    its declarations, entry for entry, equal those of the same declaration without additions; on the simulator the five
    new checks call them on the C# type `Keychain` (DONE pass=10 fail=0; after the edit pass=11). On MiniPkg: the shapes
    without a rule give exactly the seven NB1011 warnings named above (and none for the bound `Engine.twice()`, which the
    app calls as `e.Twice()`); `Engine.run(times:)` with the library's signature plus `static make()` is one NB1010 naming
    both, nothing cached; `run(count:)` (C# name `Run`) is NB1011 while the library's declarations stay equal to those of
    MiniPkg without additions. The first run of the new steps failed one of them on its own assertion (the resolver writes
    a message's `;` as `,`, and MSBuild prints each warning several times); after the fix the run passed. Identity without
    additions (base tool built from the tree before this change, same paths, 14:55 to 14:58): MiniPkg, KeychainAccess
    4.2.2 and Nuke 13.2.3 give byte-identical generated files, report.json, graph.json, types.json and binding assemblies;
    Nuke's framework binary comes out in one of two builds with either tool (the base tool alone produced both).
    Unit tests: 404.
- **Not done.** Kotlin additions (no Kotlin compiler may be used); additions for a library Microsoft binds (NB2024) and for
  grouped declarations on either platform (NB1006, NB2024); on iOS, of the extensions in the additions: types declared
  inside an extension, extensions of library protocols, of generic library types and of types the binding does not wrap,
  conformances an extension adds (each NB1011 with its reason), and an instantiation of a generic library type used only
  by an extension member; extension members of the library's own modules (a switch, not enabled); resources or
  Objective-C sources in `SwiftAdditions` (Swift files only); a Java language level above 8; `MetadataTransforms` (stretch
  part 3).
