# Vendor SDKs at run time (iOS simulator, made-up keys)

Date: 2026-11-27. Measured in an isolated copy of the repository (simulator `NativeBinding-Parallel-3`, iPhone 17,
iOS 26.4; Xcode 26.4; .NET SDK 10.0.303, iOS workload 26.4.10259, Mono, Debug, `iossimulator-arm64`). The changes are
handed back as `vendor-runtime.patch` (whole copy against its baseline) and `vendor-fix-1.patch`, `vendor-fix-2.patch`
(the two tool changes, each with its evidence), next to the copies in the session scratchpad.

Every app declares its SDKs with `NativeBindingSwiftPackage` items only, as `tests/declared/DeclaredApp` does; nothing is
referenced by hand. Apps: `tests/declared/vendor/<Name>App` (shared helper `VendorRun.cs`); runner
`scripts/run_vendor_app.py` (CHECK lines, the whole console of the process, `log stream` of the process at debug level,
findings by category, screenshot, crash reports). All keys and ids are made up and well formed; nobody signed in, no
permission was requested or granted, nothing was typed into an SDK screen. The SDKs contacted their vendors on their own
and every vendor rejected the made-up key; those rejections are recorded as results, not failures.

Owner decisions this rests on: CLAUDE.md, "Third-party code", 2026-11-27 ("1 tak, 2 fikcyjne klucze").

## Result

| SDK (version) | Builds (declared) | Launches | Checks | What failed, and whose fault |
|---|---|---|---|---|
| Google Maps 11.4.0 | yes | yes | 25/25 (with vendor-fix-1); 3/12 before | **ours, packaging**: resource bundle inside the wrapper framework, SDK throws `GMSServicesException` at its first call (vendor-fix-1). Map stays grey: made-up key (SDK, expected) |
| AppsFlyer 7.0.4 | yes | yes | 17/17 | nothing; server: `Status code failure: 404`, conversion delegate `App ID is incorrect` (SDK, expected) |
| OneSignal 5.8.1 | yes | yes | 16/16 | nothing; server `403 Forbidden` / `Access denied ... valid API key` (SDK, expected) |
| Firebase 13.2.0 (Core, Messaging, Analytics, Auth) | yes | yes | 21/21 | nothing; Installations `400 API_KEY_INVALID` (SDK, expected) |
| Firebase as 4 separate items | **no** before vendor-fix-2, yes after | yes | 8/8 | **ours, generation**: `FirebaseAuth` alone fails at api-dump (vendor-fix-2); **ours, binding**: `Auth.app`, `Auth.auth(app:)` skipped when FirebaseCore is another item |
| Firebase + Google Maps + AppsFlyer (3 items) | yes | yes | 15/15 | nothing (see the incremental-build note below: 3/15 Maps checks failed once after a failed C# compile) |
| Google Sign-In 10.1.0 + Firebase (2 items, grouped) | yes | yes | 17/17 | nothing; restorePreviousSignIn: `com.google.GIDSignIn -4` (no previous sign-in, expected) |
| Facebook 19.0.1 (FacebookCore, FacebookLogin) | yes | yes | 12/13 | **ours, binding**: `FBLoginButton` cannot be created from C# (`init(frame:)` excluded as an override); server `OAuthException 190` (SDK, expected) |
| Mapbox Maps 11.26.0 | yes | yes | 9/9 | renders a local style offline; `mapbox://` style `401 Invalid Token` (SDK, expected). **ours, binding**: token setter, camera, map-loaded events not bound (types of MapboxCommon / MapboxCoreMaps, which are not wrapped) |
| Intercom 19.13.0 | yes | yes | 13/13 | nothing; server `HTTP Error: 404`, session rejected (SDK, expected) |
| ML Kit | not measured | | | no official Swift package (CocoaPods only, `pod 'GoogleMLKit/BarcodeScanning', '8.0.0'` in Google's guide); repackagings excluded |

Entry points of the extension (`reference/measurement/extra/entry-points.json`, checked with
`scripts/check_entry_points.py --spec ...`): **28/36**; Google Sign-In 9/9, Intercom 8/8, Facebook 6/10, Mapbox 5/9.

Across all runs: no `Class X is implemented in both` warning, no uncaught Objective-C exception, no crash (except the
iOS SDK incremental-build cases below, which are not ours). Every SDK found its own resources once vendor-fix-1 was in.

## Defects of ours, by how many SDKs they affect

1. **SwiftPM resource bundles inside the wrapper framework** (packaging; every SDK whose package has resources:
   Google Maps broken, Firebase 18 bundles, Google Sign-In 8, Facebook 3, Mapbox 1 relocated). Xcode puts these bundles at
   the root of the app bundle; vendor binaries look only there. Reproduced: baseline Google Maps app, 9 of 12 checks throw
   `GMSServicesException: Google Maps SDK for iOS requires GoogleMaps.bundle to be part of your target under 'Copy Bundle
   Resources'`; the same `.app` with `GoogleMaps_GoogleMapsTarget.bundle` copied to the root (ad hoc re-signed) works.
   **Fixed locally (vendor-fix-1)**: the bundles are `BundleResource` items of the generated binding project
   (`LogicalName` = path inside `app-resources/`), so they land at `<App>.app/<X>.bundle`. SwiftPM's accessors (Swift
   `Bundle.module`, Objective-C `SWIFTPM_MODULE_BUNDLE`) look in the main bundle first: Mapbox and Firebase, which use
   them, run. Caveat in the next section.
2. **Dictionary keyed by an Objective-C typed string enum is skipped** (binding; Facebook, Firebase, Intercom).
   `[UIApplication.OpenURLOptionsKey: Any]`, `[UIApplication.LaunchOptionsKey: Any]`, `[AppEvents.ParameterName: Any]`,
   `[ConsentType: ConsentStatus]` are skipped ("dictionary key ..."). Lost getting-started calls:
   Facebook `ApplicationDelegate.application(_:open:options:)` (finishing Facebook Login),
   `application(_:didFinishLaunchingWithOptions:)` (bound only without the options), `AppEvents.logEvent(_:parameters:)`;
   Firebase `Auth.application(_:open:options:)`, `Analytics.setConsent(_:)` (EU consent mode); Intercom
   `ICMUserAttributes.registrationAttributes()`. Proposed rule: such a key type is an `NSString` in Objective-C
   (NS_TYPED_ENUM / NS_TYPED_EXTENSIBLE_ENUM / UIKit string keys), so the dictionary can be an `NSDictionary` with string
   keys, converted with `.init(rawValue:)` in the wrapper. Not changed (generator, other agent).
3. **Swift class whose only initializer overrides a superclass initializer gets no factory** (binding; Facebook
   `FBLoginButton`; any Swift `UIView`/`UIViewController` subclass written that way). `ExclusionReason` excludes
   `override` constructors except for Objective-C classes of clang modules (`c:objc(cs)` USR); `FBSDKLoginKit` is a
   Swift-built binary, so `FBLoginButton.init(frame:)` is "excluded: override" and the class has `DisableDefaultCtor`
   and no `Create`. Narrow reproduction: a local package with `public final class BadgeView: UIView { public override
   init(frame:) }` -> report `excluded BadgeView.init(frame:) override`, no factory; a sibling with `init(text:)` gets
   `Create(string)`. The class itself works: created through `objc_msgSend(alloc/initWithFrame:)` the button shows
   "Log in" (FacebookSDKStrings.bundle found), and permissions/delegate set through the binding work. Proposed fix:
   bind overriding designated initializers of `@objc` Swift classes like the clang case (factory named with the class,
   `nb_<Class>_createWithFrame:`). Not changed (generator).
4. **Types of dependency packages are not wrapped** (binding; Mapbox, and Firebase when declared per product).
   Mapbox: `MapboxOptions.accessToken` (MapboxCommon), `MapboxMap.setCamera(to:)` / `cameraState` / the camera in
   `MapInitOptions` (MapboxCoreMaps `CameraOptions`), `onMapLoaded` / `onStyleLoaded` (`Signal<MBMMapLoaded>`) are
   skipped; 85 members "type from unwrapped module", 80 "Objective-C class ... not in Microsoft.iOS". The app works around
   the token with Info.plist `MBXAccessToken`; there is no workaround for the initial camera. Firebase split per product:
   `Auth.app` and `Auth.auth(app:)` are skipped ("Objective-C class FIRApp not in Microsoft.iOS") because `FIRApp` is
   bound by the FirebaseCore item. Proposed: for grouped declarations, map an Objective-C class bound by another member
   of the group to that member's C# type (or `NSObject`); for Mapbox, wrap the `@objc` surface of the dependency
   products the declared product re-exports, or let the item name extra modules (`--modules` exists, no item metadata).
5. **`FirebaseAuth` declared on its own fails to generate** (generation; Firebase). `NB1001 ... swift-api-digester could
   not load module FirebaseAuth: FIRAppInternal.h:20:9: error: 'FirebaseCore/FIRApp.h' file not found (stage
   api-dump)`. The header search paths of the graph's Objective-C targets are given to the digester only when a wrapped
   module is a clang module; FirebaseAuth is Swift but imports FirebaseCoreExtension. Declared together with
   FirebaseCore it worked, which is why `--sdks` never saw it. **Fixed locally (vendor-fix-2)**: when the digester cannot
   load a Swift module because a header is missing, it runs once more with those paths; modules that loaded before get
   exactly the same arguments (the Firebase binding generated before and after the change is byte-identical:
   `ApiDefinition.cs` and `Wrapper.swift` have the same MD5). Unit tests: 131/131.

## Not ours, but in the way (iOS SDK incremental builds)

- **Stale AOT after the first build that uses a binding.** Build an app whose code does not use the binding yet, then
  use it and build again incrementally: the app dies at launch, `Failed to load AOT module 'Intercom.Binding' while
  running in aot-only mode because a dependency cannot be found or it is out of date` (SIGABRT). `Microsoft.iOS` and the
  app are re-AOT-compiled, the unchanged binding is not. Reproduced without NativeBinding: `ToyLib.Binding` through a
  plain `ProjectReference`, same two builds, same crash. A clean build fixes it. Seen once more after a cache entry
  changed (Google Maps, died 1.2 s after launch); not narrowed further.
- **Library resources lost after a failed compile.** A build that fails in C# compilation after
  `_UnpackLibraryResources` ran leaves its stamp; the next successful incremental build skips the target and the
  library's `BundleResource`s never reach the `.app`. Reproduced without NativeBinding (class library with one
  `BundleResource`, `ProjectReference`). With vendor-fix-1 this hits the SwiftPM bundles: the multi-SDK app lost all 19
  bundles and Google Maps threw again until a clean build. A sturdier delivery would add the bundles to the *app* from
  `NativeBindingResolve` (cache entry -> `BundleResource` items of the app, processed by the app's own pipeline on every
  build); that touches Integration/ and NativeBinding.Build, so it is proposed, not made.

## Per SDK

### Google Maps 11.4.0 (`GoogleMapsApp`)

Checks (25/25 with vendor-fix-1): `sdkVersion` 11.4.0, `sdkLongVersion` "11.4.0 (276.1)", `provideAPIKey` true,
`sharedServices`, `openSourceLicenseInfo` 712559 characters (read from the bundle), `kGMSMinZoomLevel/kGMSMaxZoomLevel`
2/21, `kGMSEarthRadius` 6371009, `GMSGeometryDistance` Warsaw-Krakow 252 km, camera target/zoom read back,
`GMSMapView(options:)` in the window, delegate implemented in C# read back and called by the SDK (`idleAtCameraPosition`
1, `didChangeCameraPosition` 1, last latitude 50.0647 after `moveCamera`), `mapType` Hybrid, compass setting, min/max zoom
5/15, marker title/snippet/map, default marker image {26, 37}.
Before vendor-fix-1: 3/12 (only `provideAPIKey`, earth radius, distance), every other call threw the
`GMSServicesException` above. Log: `Google Maps SDK for iOS version: 11.4.0.0`; the SDK loads
`GoogleMaps_GoogleMapsTarget.bundle/GoogleMaps.bundle/{GMSCoreResources.bundle, GMSCacheStorage.momd, GMSShadersSim.metallib,
sprites}`. Two `*** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray` CoreFoundation log lines
and `+[GMSx_CCTClearcutUploader crashIfNecessary] Multiple instances of CCTClearcutUploader` come from inside the SDK at
start (no exception raised). Tiles: `tilesFinished=0`, grey map with the Google logo (made-up key). No API-key message
appeared within 10 s.
Bundle: `Frameworks/NBGoogleMaps.framework` (static binary linked in); `GoogleMaps_GoogleMapsTarget.bundle` at the app
root with `GoogleMaps.bundle/PrivacyInfo.xcprivacy` (289 files, identical to the package's).

### AppsFlyer 7.0.4 (`AppsFlyerApp`)

17/17: `shared`, `getSdkVersion` "version: 7.0.4 (build 2)", `AFEventPurchase` = af_purchase, dev key / app id / customer
user id / isDebug / minTimeBetweenSessions read back, C# `AppsFlyerLibDelegate` and deep-link delegate attached,
`AppsFlyerConsent` (GDPR) read back, classes reached only by name present (`-ObjC`), `start(completionHandler:)`
completion called by the SDK: `com.appsflyer.sdk.network 40 Status code failure: 404`; conversion delegate
`onConversionDataFail`: `App ID is incorrect`; AppsFlyer UID generated. `[AppsFlyerSDK]: No configuration file found`
refers to the remote configuration (made-up app id), not to a file of the package.
Bundle: `NBAppsFlyer.framework/NBResources_AppsFlyerLib.bundle/PrivacyInfo.xcprivacy` (static framework's privacy
manifest, carried as before; whether App Store processing reads it there is not verified).

### OneSignal 5.8.1 (`OneSignalApp`)

16/16: `ONESIGNAL_VERSION` 050801, C# log listener (95 events), log level, consent, `initialize`, push subscription
`optedIn` false, C# subscription and permission observers attached, `permission` false, `canRequestPermission` true,
tag set and read back through `getTags`, language, `InAppMessages.paused`, `Location.isShared`, outcome.
Server: `FeatureFlagsBackendService: non-success status=403 body={"errors":["Forbidden"]}`, `Access denied. Please
include an 'Authorization: ...' header with a valid API key`. `OneSignalInAppMessages not found` / `OneSignalLocation not
found` are the declaration (those are separate products, not part of `OneSignalFramework`), not a packaging problem.
Bundle: 8 dynamic frameworks embedded, each with its `PrivacyInfo.xcprivacy`, plus `NBOneSignal.framework`.

### Firebase 13.2.0 (`FirebaseApp`, options built in code)

21/21: `FirebaseVersion()` 13.2.0, logger level, `FirebaseOptions(googleAppID:gcmSenderID:)` + apiKey/projectID/bundleID
read back, `configure(options:)`, `app()` name `__FIRAPP_DEFAULT`, `allApps` 1, Messaging C# delegate read back,
`isAutoInitEnabled`, `apnsToken` null, `MessagingErrorDomain` com.google.fcm, Analytics collection/event/user property,
`sessionID` (completion: `Analytics uninitialized`, it is asynchronous), `Auth.auth()`, `currentUser` null,
`languageCode` set/get, state listener (C# block) called once with no user, `isSignIn(withEmailLink:)`.
Log: `[FirebaseCore][I-COR000001] Configuring the default app.`, `[FirebaseMessaging][I-FCM002000] FIRMessaging library
version 13.2.0`, Analytics logs the event and user property, `[FirebaseInstallations][I-FIS002003] Firebase Installation
registration failed ... 400 ... API key not valid ... reason API_KEY_INVALID`. `GoogleService-Info.plist` is looked up
and not needed (options in code).
Bundle: `NBFirebase.framework` + 18 resource bundles at the root (Firebase_*, GoogleUtilities_*, GTMSessionFetcher,
GoogleDataTransport, Promises, nanopb), 18 privacy manifests. The FirebaseAnalytics / GoogleAppMeasurement /
GoogleAdsOnDeviceConversion xcframeworks ship no privacy manifest of their own (checked in a kept DerivedData), so nothing
of theirs is lost.

### Several SDKs in one app (`MultiSdkApp`: Firebase + Google Maps + AppsFlyer)

Three items, three cache hits, three frameworks (`NBFirebase`, `NBGoogleMaps`, `NBAppsFlyer`; they share no package, so
no group). 15/15 in a clean build: each SDK starts as in its own app, the map view gets its C# delegate called, AppsFlyer's
completion arrives. No duplicate-class warning. After a build that failed in C# compilation the incremental rebuild
produced an app with no resource bundles and Google Maps threw (iOS SDK issue above).

### Firebase products as separate items (`FirebaseSplitApp`)

`FirebaseCore`, `FirebaseMessaging`, `FirebaseAnalytics`, `FirebaseAuth` as four items. Before vendor-fix-2 the build
stopped with NB1001 for FirebaseAuth. With it: four member entries, then
`group FirebaseAnalytics + FirebaseAuth + FirebaseCore + FirebaseMessaging: they link the same code (FBLPromises,
Firebase, FirebaseCore, FirebaseCoreInternal, FirebaseInstallations, GoogleUtilities-...)` and one framework
`NBFirebaseAnalytics_and3_623f4e47.framework`, four `<Id>.Binding.dll`. The grouping works on a real vendor graph.
8/8: `configure` through the FirebaseCore item, then `Auth.auth()` from the FirebaseAuth item finds that default app
(language code set/get), its state listener is called, Messaging and Analytics work, the bundles are at the root.
Lost against the single item: `Auth.app` and `Auth.auth(app:)` (defect 4).

### Google Sign-In 10.1.0 with Firebase (`GoogleSignInApp`)

Two items; `group Firebase + GoogleSignIn: they link the same code (GTMSessionFetcherCore, GoogleUtilities-Environment,
GoogleUtilities-Logger, GoogleUtilities-UserDefaults, third-party-IsAppEncrypted)`, one framework
`NBFirebase_GoogleSignIn.framework`. 17/17: Firebase configured with a made-up client id, `GIDConfiguration(clientID:)`
and `GIDSignIn.sharedInstance.configuration` read back, `currentUser` null, `hasPreviousSignIn` false, `handle(url)`
false, `restorePreviousSignIn` completion called (`com.google.GIDSignIn -4`), `kGIDSignInErrorDomain`,
`GIDSignInButton(frame:)` in the view (screenshot: Google "G" logo and "Sign in with Google", i.e. images and strings
from `GoogleSignIn_GoogleSignIn.bundle` at the root), style set/get, Firebase `GoogleAuthProvider.credential(withIDToken:
accessToken:)` with made-up tokens has provider `google.com`. (One check, the button's intrinsic size, is uninformative:
it passed with {-1, -1}.) Sign-in itself was not started.

### Facebook 19.0.1 (`FacebookApp`, FacebookCore + FacebookLogin)

Modules found: FBAEMKit, FBSDKCoreKit_Basics, FBSDKCoreKit, FBSDKLoginKit (all binary; the Swift targets FacebookCore /
FacebookLogin forward to them). 12/13: `sdkVersion` 19.0.1, app id / client token / display name read back,
advertiser-id collection off, `initializeSDK()`, `AccessToken.current` null, anonymous id, `logEvent(.completedRegistration)`,
`LoginManager()`. FAIL: no C# way to create `FBLoginButton` (defect 3); created natively it shows "Log in", permissions and
C# delegate set through the binding. Server: `Failed to send AppEvents ... OAuthException code 190 "Error validating
application"`. Bundle: 4 dynamic frameworks with their privacy manifests (`FBSDKCoreKit.framework/FacebookSDKStrings.bundle`
found by the SDK), 3 SwiftPM bundles at the root. The embedded frameworks keep `Headers/` and `Modules/` (Xcode strips
them when embedding; size only).

### Mapbox Maps 11.26.0 (`MapboxApp`)

Token through Info.plist `MBXAccessToken` (made-up `pk.` value), because `MapboxOptions.accessToken` is not bound.
9/9: `MapView(frame:mapInitOptions:)` in the window, `mapboxMap`, ornaments (logo {85, 21} drawn from
`MapboxMaps_MapboxMaps.bundle`, compass), `loadStyleJSON` of a local style without network: completion `ok`, the map
draws it (screenshot: blue background, scale bar, Mapbox logo, attribution button), point annotation manager holds the
annotation. `mapbox://styles/mapbox/streets-v12`: `HTTP status code 401. Not Authorized - Invalid Token`.
Bundle: `MapboxCommon`, `MapboxCoreMaps`, `Turf` (dynamic) + `NBMapbox`; privacy manifests in both Mapbox frameworks and
in `MapboxMaps_MapboxMaps.bundle` at the root.

### Intercom 19.13.0 (`IntercomApp`)

13/13: framework version 19.13.0, `Intercom.bundle` inside `Intercom.framework`, logging, `setApiKey(_:forAppId:)`,
`isUserLoggedIn` false, unread count 0, launcher / in-app messages hidden, `ICMUserAttributes` and `ICMCompany` read back,
`IntercomContent.article(id:)`, `loginUnidentifiedUser` completion called (`io.intercom.ios.error.network 404 HTTP Error:
404 not found`), `present()` (no messenger appears: the session was rejected). Log: `Camera input has been disabled
because NSCameraUsageDescription is missing from your Info.plist` (an app setting, expected in a test app).
Bundle: `Intercom.framework` (dynamic) with `Intercom.bundle`, `IntercomTranslations.bundle`, `PrivacyInfo.xcprivacy`.

## Corpus extension

`reference/measurement/tools/corpus-extra.json`: GoogleSignIn-iOS 10.1.0 (`GoogleSignIn`), facebook-ios-sdk 19.0.1
(`FacebookCore`, `FacebookLogin`), mapbox-maps-ios 11.26.0 (`MapboxMaps`), intercom-ios-sp 19.13.0 (`Intercom`), ML Kit not
measured. Latest release tags read with `git ls-remote --tags`; manifests read as data. No download needed a token
(Mapbox's binaries at api.mapbox.com answered 200 without credentials). No package needed a build plugin or macro.
Generation: Google Sign-In 63/79 members, Facebook 785/1061, Mapbox 2467/3307 (23 shortened), Intercom 98/119.

## What is verified only by compiling, or not at all

- Device slices, Release builds, the CoreCLR runtime: not built or run here.
- Messaging token, push, Analytics upload, sign-in flows, Intercom messenger UI, App Store privacy-manifest processing:
  need real keys, accounts or the store; not exercised.
- Most of each binding's surface beyond the checks above is verified only by compiling (as before).
- The apps have no launch storyboard, so iOS runs them letterboxed (visible in the screenshots); it does not affect the
  checks.

## Reproduce

```bash
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet pack src/NativeBinding.Build                      # -> .work/feed
dotnet build tests/declared/vendor/GoogleMapsApp         # clean build (see the incremental-build notes)
python3 -I scripts/run_vendor_app.py <udid> .work/declared/GoogleMapsApp/bin/Debug/net10.0-ios/iossimulator-arm64/GoogleMapsApp.app \
    dev.nbexp.vendor.googlemaps .work/vendor/runs/GoogleMaps 120
python3 -I scripts/check_entry_points.py --spec reference/measurement/extra/entry-points.json --libs <dir with <Id>/out/report.json>
```
