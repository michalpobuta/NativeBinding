# Verification summary

Run: 2026-11-30T21:41:59 → 2026-11-30T23:25:47 on Xcode 27.2 Build version 27B52 (Apple Swift version 6.4.2 (swiftlang-6.4.2.1.9 clang-2100.4.1.1)), dotnet 11.0.100, iOS packs Microsoft.iOS.Ref.net11.0_27.2/27.2.11039, simulator FA8FF5FF-7ECF-4CC6-89B2-C00D32140FEC (iPhone 17, com.apple.CoreSimulator.SimRuntime.iOS-27-2). Command: `scripts/verify.sh --coreclr --sdks --android-corpus --android-runtime`

Unit tests: **PASS** (405 passed, 0 failed)

P0 (toy end to end on the simulator): **PASS**

P3 (toy compiled with NativeAOT, Release + PublishAot; every other app runs on CoreCLR, the .NET 11 default): **PASS**

```
runtime=.NET 11.0.0 mono=False
CHECK global func PASS expected=1.2.3 actual=1.2.3
CHECK SPM resource PASS expected=hello from an SPM resource bundle actual=hello from an SPM resource bundle
CHECK struct box + sync method PASS expected=https://example.com/cat.png [high] actual=https://example.com/cat.png [high]
CHECK struct mutation PASS expected=Low actual=Low
CHECK async PASS image=8x8 completed=1
CHECK delegate callback PASS expected=file=cat.png bytes=1234 samePipeline=True actual=file=cat.png bytes=1234 samePipeline=True
CHECK async throws PASS NSErrorException domain=ToyLib.PipelineError code=0
CHECK closure + payload enum PASS kind=Success fromCache=0 hasImage=True
CHECK actor PASS expected=2 actual=2
CHECK Swift UIView subclass PASS count=7 inHierarchy=True class=ToyLib.BadgeView
CHECK default argument overload PASS expected=8 actual=8
CHECK generic via existential PASS expected=False actual=False
CHECK identity PASS
DONE pass=13 fail=0
```

P4 (apps that only declare packages, NativeBinding.Build from a local feed): **PASS** — details in the P4 section below

## Libraries

| Library | Version | Library builds | Wrapper compiles | Binding compiles | Members | Emitted | of which partially | Skipped by rule | Dropped by fallback | Entry points | Runtime |
|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|
| ToyLib | local | yes | yes | yes | 24 | 21 | 0 | 3 | 0 | – | PASS |
| Rules | local | yes | yes | yes | 112 | 109 | 1 | 3 | 0 | – | PASS |
| ObjcKit | local | yes | yes | yes | 54 | 49 | 0 | 5 | 0 | – | – |
| BinKit | local | yes | yes | yes | 11 | 9 | 0 | 2 | 0 | – | PASS |
| KeychainAccess | 4.2.2 | yes | yes | yes | 96 | 87 | 3 | 9 | 0 | 6/6 | PASS |
| Mixpanel | 7.1.1 | yes | yes | yes | 172 | 171 | 1 | 1 | 0 | 7/7 | PASS |
| Amplitude | 1.20.1 | yes | yes | yes | 745 | 715 | 2 | 28 | 2 | – | – |
| Auth0 | 3.3.1 | yes | yes | yes | 551 | 401 | 8 | 148 | 2 | 13/13 | PASS |
| Alamofire | 5.12.2 | yes | yes | yes | 915 | 584 | 39 | 331 | 0 | 8/8 | – |
| Nuke | 13.2.3 | yes | yes | yes | 430 | 357 | 7 | 73 | 0 | 6/6 | – |
| Kingfisher | 8.16.0 | yes | yes | yes | 736 | 610 | 3 | 126 | 0 | 6/6 | – |
| Mantis | 3.1.1 | yes | yes | yes | 331 | 282 | 0 | 49 | 0 | 5/5 | PASS |
| FloatingPanel | 3.2.4 | yes | yes | yes | 136 | 123 | 2 | 13 | 0 | 9/9 | PASS |
| WhatsNewKit | 2.2.1 | yes | yes | yes | 99 | 75 | 8 | 24 | 0 | 3/3 | PASS |
| Lottie | 4.6.1 | yes | yes | yes | 451 | 348 | 9 | 103 | 0 | 6/6 | – |
| RevenueCat | 5.104.0 | yes | yes | yes | 962 | 813 | 5 | 146 | 3 | 12/12 | – |
| Stripe | 26.16.1 | yes | yes | yes | 1657 | 1612 | 8 | 44 | 1 | 13/13 | PASS |
| Adyen | 5.27.0 | yes | yes | yes | 663 | 605 | 3 | 58 | 0 | – | – |
| StreamChat | 5.18.0 | yes | yes | yes | 6362 | 5615 | 36 | 742 | 5 | 11/11 | – |

Totals over the third-party libraries whose binding compiled (15 libraries; our own packages ToyLib, Rules, ObjcKit, BinKit excluded): 14306 members, 12398 emitted (86.7 %; 134 of them partially), 1895 skipped by rule, 13 dropped by the compile fallback.

Members = public callable members (functions, initializers, properties, subscripts) after excluding implicit, SPI, internal, underscored, override, operator and Codable/Hashable boilerplate declarations, and members of extensions on external types. "Partially" = emitted, but only as shortened default-argument variants: the variant with every parameter is not bound (`fullSignature: false` in report.json). Per-declaration detail: `.work/libs/<id>/out/report.json`.

## Binary / Objective-C and vendor SDKs (`--sdks`; compiled and linked here; run time: `scripts/verify_vendor.py`)

| SDK | Version | Modules | Library builds | Wrapper compiles | Binding compiles | Members | Emitted | Skipped by rule | Dropped by fallback (Swift / C#) | C# fallback iterations | Entry points | Seconds | Lowest free disk |
|---|---|---|---|---|---|---:|---:|---:|---|---:|---:|---:|---:|
| GoogleMaps | 11.4.0 | GoogleMaps (binary) | yes | yes | yes | 470 | 457 | 13 | 0 / 0 | 0 | 9/9 | 39.9 | 34.39 GB |
| AppsFlyer | 7.0.4 | AppsFlyerLib (binary) | yes | yes | yes | 244 | 242 | 2 | 0 / 0 | 0 | 8/8 | 41.9 | 33.86 GB |
| OneSignal | 5.8.1 | OneSignalFramework (binary), OneSignalUser (binary), OneSignalNotifications (binary), OneSignalLiveActivities (binary), OneSignalExtension (binary), OneSignalOutcomes (binary), OneSignalOSCore (binary), OneSignalCore (binary) | yes | yes | yes | 1057 | 952 | 105 | 0 / 0 | 0 | 11/11 | 47.8 | 34.32 GB |
| Firebase | 13.2.0 | FirebaseCore (clang), FirebaseMessaging (clang), FirebaseAnalytics (binary), FirebaseAuth (swift), FirebaseAuthInternal (clang) | yes | yes | yes | 510 | 484 | 24 | 2 / 0 | 0 | 10/10 | 104.5 | 32.63 GB |
| GoogleSignIn | 10.1.0 | GoogleSignIn (clang) | yes | yes | yes | 79 | 63 | 16 | 0 / 0 | 0 | 9/9 | 23.8 | 34.32 GB |
| Facebook | 19.0.1 | FBAEMKit (binary), FBSDKCoreKit_Basics (binary), FBSDKCoreKit (binary), FBSDKLoginKit (binary) | yes | yes | yes | 1076 | 812 | 264 | 0 / 0 | 0 | 10/10 | 93.4 | 33.99 GB |
| Mapbox | 11.26.0 | MapboxMaps (swift), MapboxCommon (binary), MapboxCoreMaps (binary), Turf (binary) | yes | yes | yes | 4158 | 3360 | 752 | 35 / 0 | 0 | 9/9 | 184.3 | 33.41 GB |
| Intercom | 19.13.0 | Intercom (binary) | yes | yes | yes | 119 | 106 | 13 | 0 / 0 | 0 | 8/8 | 17.8 | 34.46 GB |
- **AppsFlyer** carried: resources ['AppsFlyerLib.framework/PrivacyInfo.xcprivacy'], dynamic frameworks []
- **OneSignal** carried: resources [], dynamic frameworks ['OneSignalFramework.xcframework', 'OneSignalUser.xcframework', 'OneSignalNotifications.xcframework', 'OneSignalLiveActivities.xcframework', 'OneSignalExtension.xcframework', 'OneSignalOutcomes.xcframework', 'OneSignalOSCore.xcframework', 'OneSignalCore.xcframework']
- **Facebook** carried: resources [], dynamic frameworks ['FBSDKCoreKit.xcframework', 'FBAEMKit.xcframework', 'FBSDKCoreKit_Basics.xcframework', 'FBSDKLoginKit.xcframework']
- **Mapbox** carried: resources [], dynamic frameworks ['Turf.xcframework', 'MapboxCommon.xcframework', 'MapboxCoreMaps.xcframework']
- **Intercom** carried: resources [], dynamic frameworks ['Intercom.xcframework']

## Entry points

`scripts/check_entry_points.py` against `verification/entry-points.json`: **179/179** entry points, **21/21** libraries with every entry point bound.


## Runtime checks (simulator, generated code only)

### ToyLib (ToyApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK global func PASS expected=1.2.3 actual=1.2.3
CHECK SPM resource PASS expected=hello from an SPM resource bundle actual=hello from an SPM resource bundle
CHECK struct box + sync method PASS expected=https://example.com/cat.png [high] actual=https://example.com/cat.png [high]
CHECK struct mutation PASS expected=Low actual=Low
CHECK async PASS image=8x8 completed=1
CHECK delegate callback PASS expected=file=cat.png bytes=1234 samePipeline=True actual=file=cat.png bytes=1234 samePipeline=True
CHECK async throws PASS NSErrorException domain=ToyLib.PipelineError code=0
CHECK closure + payload enum PASS kind=Success fromCache=0 hasImage=True
CHECK actor PASS expected=2 actual=2
CHECK Swift UIView subclass PASS count=7 inHierarchy=True class=ToyLib.BadgeView
CHECK default argument overload PASS expected=8 actual=8
CHECK generic via existential PASS expected=False actual=False
CHECK identity PASS
DONE pass=13 fail=0
```
### Rules (RulesApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK @objc enum keeps the library's raw values PASS expected=1,5,-2 actual=1,5,-2
CHECK @objc protocol implemented in C# (required property + optional method) PASS expected=edge=5 scale=20.0 actual=edge=5 scale=20.0
CHECK @objc protocol property round-trips the .NET object PASS
CHECK protocol box: Self result + inherited requirement PASS expected=built:x name=x actual=built:x name=x
CHECK protocol box: requirement with default arguments from the extension PASS expected=hello bob|HELLO BOB actual=hello bob|HELLO BOB
CHECK throwing requirement implemented in C# (error out-parameter becomes a Swift throw) PASS expected=A,!bad actual=A,!bad
CHECK async requirement implemented in C# (completion block) PASS expected=fetched:k actual=fetched:k
CHECK async requirement error reaches the caller PASS expected=MySource/8 actual=MySource/8
CHECK checked dictionary: conforming values pass PASS expected=True d=date,n=n:3,s=s:x actual=True d=date,n=n:3,s=s:x
CHECK checked dictionary: value read back PASS expected=3 actual=3
CHECK checked dictionary: a non-conforming value fails visibly before the library is called PASS value for key 'bad': a value of type NSObject does not conform to Rules.Value
CHECK checked array: conforming elements PASS expected=2 actual=2
CHECK checked array: a non-conforming element fails visibly PASS element 1: a value of type UIView does not conform to Rules.Value
CHECK throwing optional: value PASS expected=found/no error actual=found/no error
CHECK throwing optional: nil without an error PASS
CHECK throwing optional: error PASS Rules.LookupError
CHECK colliding initializers become factories named by their labels PASS expected=token:t|secret:s actual=token:t|secret:s
CHECK Self result returns the same box PASS count=2
CHECK generic-ancestor class created as UIViewController PASS UIViewController
CHECK generic-ancestor class presented PASS Rules.CardController
CHECK composition: conforming view PASS expected=lbl actual=lbl
CHECK composition: a view without the protocol fails visibly PASS a value of type UIView is not UIKit.UIView & Rules.Labeled
CHECK closure returning Result: success PASS expected=ok actual=ok
CHECK closure returning Result: failure PASS expected=failed: Checker actual=failed: Checker
CHECK async closure: value PASS expected=resolved:v actual=resolved:v
CHECK async closure: wrong value type fails visibly PASS completed with __NSCFNumber, expected String
CHECK async closure: error PASS expected=Provider/3 actual=Provider/3
CHECK async closure: released without completing fails visibly PASS the completion was released without being completed
CHECK class of an unwrapped module passes through as NSObject PASS expected=z RBToken actual=z RBToken
CHECK class of an unwrapped module: a wrong object fails visibly PASS a value of type NSObject is not RulesBase.Token
CHECK Set<Int> from NSSet PASS expected=6 actual=6
CHECK Sendable dictionary: every known value type converted PASS expected=/p {a:String(x),b:Int(5),c:Double(2.5),d:Bool(true),e:[Int(1),String(y)],f:{g:Bool(false)},h:null,i:Date(86400),j:Data(3),k:URL(https://example.com/a)} #t actual=/p {a:String(x),b:Int(5),c:Double(2.5),d:Bool(true),e:[Int(1),String(y)],f:{g:Bool(false)},h:null,i:Date(86400),j:Data(3),k:URL(https://example.com/a)} #t
CHECK Sendable dictionary: nil parameters PASS expected=/p nil actual=/p nil
CHECK Sendable dictionary: shortened variant PASS expected=/q nil actual=/q nil
CHECK Sendable dictionary: an unsupported value fails visibly before the library is called PASS value['v']: a value of type UIView cannot be passed as 'any Sendable': supported are NSNumber, NSString, NSDate, NSData, NSURL, NSNull and NSArray / NSDictionary of these
CHECK Sendable dictionary: a nested non-string key fails visibly PASS value['n']: a value of type __NSCFNumber cannot be passed as 'any Sendable': dictionary keys must be strings
CHECK Sendable array PASS expected=[Int(7),String(s)] actual=[Int(7),String(s)]
CHECK Sendable value PASS expected=Double(1.5) actual=Double(1.5)
CHECK Sendable dictionary out of the library PASS {
CHECK Sendable dictionary: a non-string key fails visibly (was a Swift bridging trap) PASS value: a value of type Int64 cannot be passed as 'any Sendable': dictionary keys must be strings
CHECK checked setter of a Sendable dictionary PASS
CHECK A1 weak delegate held by .NET answers after a forced GC PASS expected=advice:x/5 actual=advice:x/5
CHECK A1 the released .NET delegate was collected (forced GC) PASS
CHECK A1 released weak delegate: the library sees nil, no trap PASS expected=no advisor actual=no advisor
CHECK A5 [Int] from NSNumber[] PASS expected=6 actual=6
CHECK A5 [Int] holding 2.5 fails visibly (was 'Unable to bridge NSNumber to Int') PASS element[1]: a value of type __NSCFNumber is not Int
CHECK A5 [String: String] from NSDictionary<NSString, NSString> PASS expected=a=1,b=2 actual=a=1,b=2
CHECK A5 [String: String] holding an NSNumber fails visibly (was 'Could not cast __NSCFNumber to NSString') PASS value['a']: a value of type __NSCFNumber is not String
CHECK A5 Set<String> from NSSet<NSString> PASS expected=2 actual=2
CHECK A5 Set<String> holding an NSNumber fails visibly PASS element: a value of type __NSCFNumber is not String
CHECK A5 [String: Int] property read PASS expected=1 actual=1
CHECK A5 checked setter of a [String: Int] property PASS b=2
CHECK A5 checked setter rejects 0.5 for Int and leaves the value PASS value['c']: a value of type __NSCFNumber is not Int
CHECK A7 async requirement completed twice: the first value wins, no trap PASS expected=fetched:first actual=fetched:first
CHECK A7 completion released without a call: an error, no hang PASS Rules.Source.fetch(_:): the .NET implementation released its completion without calling it
CHECK A11 a closure called many times: every call arrives PASS expected=3 actual=3
CHECK A11 no [Async] variant for a closure that is not a completion PASS
CHECK A11 completion handler has an [Async] variant PASS expected=v:k actual=v:k
CHECK A11 completion called twice by the library: the first wins, no crash PASS expected=1:k actual=1:k
CHECK A12 the protocol extension's default runs when .NET does not implement the requirement PASS expected=start:a,default-finish:a,start:a,finish:a actual=start:a,default-finish:a,start:a,finish:a
CHECK A8 remove(x) after add(x) removes it (the same adapter) PASS expected=1 actual=1
CHECK A8 remove of the second listener PASS expected=0 actual=0
CHECK A9 struct property of a main-actor class writes back PASS expected=x@1.0 actual=x@1.0
CHECK A9 write-back from a background thread (hops to the main actor) PASS expected=x@2.0 actual=x@2.0
CHECK A10 overloads named by their labels PASS expected=start:p:true|stop:p:false actual=start:p:true|stop:p:false
CHECK A6 inherited members through the base box PASS expected=shape:square 9 actual=shape:square 9
CHECK A6 a subclass passed where its base class is expected PASS expected=square actual=square
CHECK A6 a value typed as the base class arrives as the box of its dynamic type PASS Square
CHECK A6 a base instance stays a base box PASS Shape
CHECK A6 subclass default initializer PASS expected=circle actual=circle
CHECK R2 builder method named With + property; preposition labels with the parameter name PASS expected=ab 6 1.5 actual=ab 6 1.5
CHECK R2 Int? is nint? in C# (2.5 cannot be passed) PASS expected=2|null actual=2|null
CHECK R2 Int? property round-trips PASS 3
CHECK R2 Int? property set to null PASS
CHECK R3 overriding initializer of a Swift Objective-C class is a factory PASS expected=pill 40 actual=pill 40
CHECK R3 optional Double returned by a .NET protocol implementation (2.5 stays 2.5) PASS expected=5 actual=5
CHECK R4 extension method on a platform class returning the library's wrapper PASS expected=HI HI actual=HI HI
CHECK R4 dictionary keyed by NSNumber PASS expected=1=a,2=b actual=1=a,2=b
CHECK R4 a SwiftUI view created as a UIHostingController PASS _TtGC7SwiftUI19UIHostingControllerV5Rules4Card_
CHECK failable + checked: value PASS expected=7 actual=7
CHECK failable + checked: nil without an error PASS
CHECK failable + checked: a bad argument is an error PASS value['n']: a value of type __NSCFNumber is not Int
DONE pass=82 fail=0
```
### BinKit (ObjcApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK UIView subclass PASS expected=2 inHierarchy=True label=2 actual=2 inHierarchy=True label=2
CHECK delegate in C# PASS expected=Hi name3-of-Hi finished=1/1 actual=Hi name3-of-Hi finished=1/1
CHECK category PASS expected=HEY! actual=HEY!
CHECK NS_ENUM + NS_OPTIONS PASS expected=color=2 flags=3 back=Green/3 actual=color=2 flags=3 back=Green/3
CHECK NS_ENUM C# values are the Objective-C values PASS expected=1 2 4 actual=1 2 4
CHECK NS_ENUM value without a case round-trips PASS expected=8 color=8 flags=3 actual=8 color=8 flags=3
CHECK typed string key dictionary into native code PASS expected=level=3,name=x actual=level=3,name=x
CHECK typed string keys and values both ways PASS expected=granted actual=granted
CHECK UIApplication.OpenURLOptionsKey dictionary PASS expected=https://example.com source=com.example actual=https://example.com source=com.example
CHECK block into native PASS expected=[ABC!] actual=[ABC!]
CHECK block out of native PASS expected=Hi:XYZ actual=Hi:XYZ
CHECK NSError** PASS expected=loaded:ann null | null OKErrorDomain 7 bad name actual=loaded:ann null | null OKErrorDomain 7 bad name
CHECK nullability PASS expected=A|null actual=A|null
CHECK C function + C struct PASS expected=5 7 5 actual=5 7 5
CHECK extern constant PASS expected=1.0-objckit OKErrorDomain actual=1.0-objckit OKErrorDomain
CHECK #define constants PASS expected=42 objckit actual=42 objckit
CHECK static requirement via metatype PASS expected=default-service 42 actual=default-service 42
CHECK generic collection PASS expected=a,b,c actual=a,b,c
CHECK completion handler + async twin PASS expected=value-of-tw value-of-tw actual=value-of-tw value-of-tw
CHECK static binary class + category in its own object (-ObjC) PASS expected=e1 tag:e1 actual=e1 tag:e1
CHECK second class of the static archive PASS expected=plugin-by-name actual=plugin-by-name
CHECK C function of a binary module PASS expected=bkstatic-1 actual=bkstatic-1
CHECK dynamic binary framework PASS expected=hello from BKDynamic actual=hello from BKDynamic
CHECK dynamic framework privacy manifest PASS expected=True actual=True
CHECK static framework resources PASS expected=NBBinKit.framework privacy=True hello from BKStatic.bundle actual=NBBinKit.framework privacy=True hello from BKStatic.bundle
CHECK unimplemented class skipped PASS expected=False actual=False
DONE pass=26 fail=0
```
### KeychainAccess (KeychainApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK missing key gives null without an error PASS
CHECK missing data gives null without an error PASS
CHECK set/get round trip PASS expected=secret-value actual=secret-value
CHECK remove PASS
CHECK removed key gives null without an error PASS
CHECK set reported success or an error PASS stored
DONE pass=6 fail=0
```
### Mixpanel (MixpanelApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK initialize returns an instance PASS
CHECK instance property read PASS expected=00000000000000000000000000000000 actual=00000000000000000000000000000000
CHECK class box identity (mainInstance is the same object) PASS
CHECK bool property read PASS expected=False actual=False
CHECK property write-back PASS expected=0 actual=0
CHECK track(event:) returns PASS
CHECK identify completion block called PASS
CHECK distinct id read back PASS expected=nbtest-user-42 actual=nbtest-user-42
CHECK getDistinctId() PASS expected=nbtest-user-42 actual=nbtest-user-42
CHECK registerSuperProperties with string/number/bool PASS
CHECK super properties read back PASS expected=blue/42/1 actual=blue/42/1
CHECK track(event:properties:) returns PASS
CHECK a non-conforming value fails visibly and nothing reaches the library PASS value for key 'nb_view': a value of type UIView does not conform to Mixpanel.MixpanelType
CHECK reset completion block called PASS
CHECK reset gives a new distinct id PASS distinctId=$device:153FFA14-56DA-4AF1-81E6-76679C024E9D
DONE pass=15 fail=0
```
### Auth0 (Auth0App): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK webAuth(clientId:domain:) returns a value PASS expected=nbtest-client actual=nbtest-client
CHECK inherited/own property url PASS expected=https://nbtest.example.com/ actual=https://nbtest.example.com/
CHECK builder methods return a new box (Self result) PASS
CHECK builder result keeps the client id PASS expected=nbtest-client actual=nbtest-client
CHECK authentication(clientId:domain:) returns a value PASS expected=nbtest-client actual=nbtest-client
CHECK CredentialsManager.init(authentication:) takes the protocol box PASS
DONE pass=6 fail=0
```
### Mantis (MantisApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK global factory returns the Swift UIViewController subclass PASS class=Mantis.CropViewController
CHECK delegate property round-trips to the .NET object PASS
CHECK crop screen presented PASS
READY
screenshot ok
calling Crop() from C#
CHECK delegate DidCrop from Swift PASS cropped=900x600 rotation=0
CHECK struct box argument in callback PASS cropSize=374x249,33333333333334
DONE pass=5 fail=0
```
### FloatingPanel (FloatingPanelApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK @objc enum values from the generated header PASS expected=0,2 actual=0,2
CHECK init(delegate:) takes the C# delegate PASS
CHECK layout property holds the C# layout PASS
CHECK panel added to the parent PASS
CHECK C# layout read by Swift (anchors) PASS anchorReads=33
CHECK initial state comes from the C# layout PASS state order=500
CHECK C# delegate callback floatingPanelDidChangeState PASS changes=half,full
CHECK panel moved to full PASS
CHECK C# layout backdropAlpha(for:) called by Swift PASS calls=2
CHECK surface laid out PASS surface={{0, 78}, {402, 796}}
DONE pass=10 fail=0
```
### WhatsNewKit (WhatsNewApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK factory returns the screen as a UIViewController PASS class=WhatsNewKit.WhatsNewViewController
CHECK screen presented PASS
CHECK SwiftUI content laid out PASS subviews=3
CHECK SwiftUI factory returns a UIHostingController of WhatsNewView PASS class=_TtGC7SwiftUI19UIHostingControllerV11WhatsNewKit12WhatsNewView_
CHECK SwiftUI screen presented PASS
LOG objc[67273]: Class UIAccessibilityLoaderWebShared is implemented in both /private/var/run/com.apple.security.cryptexd/mnt/com.apple.iPhoneOS.SimulatorRuntime-v24.2.8117.0.DIxLpo/Library/Developer/CoreSimulator/Profiles/Runtimes/iOS 27.2.simruntime/Contents/Resources/RuntimeRoot/System/Library/AccessibilityBundles/WebKit.axbundle/WebKit (0x15b24c398) and /private/var/run/com.apple.security.cryptexd
CHECK hosting view on screen renders WhatsNewView PASS class=_TtGC7SwiftUI14_UIHostingViewV11WhatsNewKit12WhatsNewView_ window=True
CHECK hosting view laid out PASS frame={{0, 0}, {402, 812}}
INFO accessibility labels: Continue | NativeBinding | Generated, Presented from C#
CHECK the library's view shows the C# texts (title and feature) PASS labels=3
READY
screenshot ok
DONE pass=8 fail=0
```
### Stripe (StripeApp): PASS
```
runtime=.NET 11.0.0 mono=False
CHECK struct box property PASS expected=NB Test Shop actual=NB Test Shop
CHECK enum property PASS expected=AlwaysDark actual=AlwaysDark
CHECK nested write-back, 2 levels (appearance.colors.primary) PASS primary=UIColor [A=255, R=255, G=0, B=0]
CHECK nested write-back, optional CGFloat PASS expected=12,5 actual=12,5
CHECK nested write-back, 2 levels scalar (appearance.font.sizeScaleFactor) PASS expected=1,25 actual=1,25
CHECK child box writes through to the parent PASS
CHECK assignment copies the struct (value semantics) PASS config=3 local=7
CHECK assignment replaced the nested value PASS
CHECK string array property PASS expected=card,klarna actual=card,klarna
CHECK separate instances do not share state PASS other=StripeApp
DONE pass=10 fail=0
```

## P4: declared packages (tests/declared, `NativeBindingSwiftPackage` items)

Every build below is a plain `dotnet build -v:n` of a project in `tests/declared` (logs in `.work/declared/logs/`). "nbtool processes" counts the `NativeBinding: start <process>` lines nbtool prints for every process it starts; "xcodebuild in log" counts every log line that mentions xcodebuild.

| Step | Result | Seconds | Cache miss / hit | nbtool processes | xcodebuild in log | Errors |
|---|---|---:|---|---:|---:|---|
| pack NativeBinding.Build into .work/feed | PASS | 1.9 | – / – | – | – | – |
| first build, cold cache (Mantis + KeychainAccess generated) | PASS | 40.8 | 2 / 0 | 32 | 8 | – |
| second build, nothing changed (no process started by nbtool, no xcodebuild in the log) | PASS | 1.6 | 0 / 2 | 0 | 0 | – |
| rebuild after deleting the app's obj/ and bin/ | PASS | 7.4 | 0 / 2 | 0 | 0 | – |
| rebuild after a C# edit (C# recompiled, binding from the cache) | PASS | 2.7 | 0 / 2 | 0 | 0 | – |
| DeclaredApp on the simulator (crop screen + keychain round trip) | PASS | – | – / – | – | – | – |
| dotnet clean keeps the cache | PASS | 0.4 | – / – | – | – | – |
| design-time build with a cache entry gets the references | PASS | 0.4 | – / – | 0 | – | – |
| design-time build without a cache entry: no reference, no error, nothing generated | PASS | 0.4 | – / – | 0 | – | – |
| multi-targeted net11.0;net11.0-ios library: only the iOS build resolves the package | PASS | 1.0 | 0 / 1 | 0 | 0 | – |
| local package: first build generates | PASS | 21.3 | 1 / 0 | 18 | 5 | – |
| local package: unchanged source is a cache hit | PASS | 1.6 | 0 / 1 | 0 | 0 | – |
| local package: changed source regenerates and the new Swift API is callable from C# | PASS | 14.5 | 1 / 0 | 16 | 4 | – |
| two concurrent builds of the same key: one generates, the other waits for the lock and uses the entry | PASS | 19.4 | – / – | – | – | – |
| failed generation: one MSBuild error NB1001 with the log path | PASS | 5.8 | 1 / 0 | 5 | 3 | error NB1001: Mini (local ./.work/declared/fixture/BrokenPkg): generating the binding failed: library build failed (stage library-build). First error: ./.work/n |
| invalid declaration: one MSBuild error NB1002 | PASS | 0.7 | 0 / 0 | 0 | 0 | error NB1002: 'https://github.com/guoyingtao/Mantis': Version '3.1' is not an exact version, ranges and branches are not supported (use x.y.z) [./.work/declared |
| device build -r ios-arm64 (device slice generated; compiled and linked, not signed) | PASS | 66.4 | 2 / 0 | 44 | 10 | – |
| .NET MAUI app with the same declarations builds (bindings from the cache) | PASS | 12.3 | 0 / 2 | 0 | 0 | – |
| MAUI app on the simulator | PASS | – | – / – | – | – | – |
| Objective-C package declared in the project (tests/fixtures/ObjcPkg): generated and built | PASS | 21.0 | 1 / 0 | 19 | 4 | – |
| ObjcDeclaredApp on the simulator (UIView subclass, C# delegate, NSError, metatype, C function) | PASS | – | – / – | – | – | – |
| SwiftAdditions: KeychainAccess (git) with Native/KeychainAdditions: generated as one binding; the additions' members bound and flagged in report.json (the four members of the extension of Keychain on Keychain), the library's numbers and declarations the same as without additions, its tuple / nested-collection members still skipped | PASS | 21.3 | 1 / 0 | 19 | 4 | – |
| AdditionsApp on the simulator: the additions called with the library's own C# types (Keychain, ItemClass), structs instead of tuples | PASS | – | – / – | – | – | – |
| AdditionsApp on the simulator: the members of the additions' extension of Keychain called on the library's C# type (Keychain.Shared, keychain.AllEntries(), keychain.EntryCount, keychain.SameService(other)): five checks pass | PASS | – | – / – | – | – | – |
| SwiftAdditions: second build is a cache hit and starts no process | PASS | 1.6 | 0 / 1 | 0 | 0 | – |
| SwiftAdditions: an edited file regenerates the binding and the new Swift function is callable from C# | PASS | 16.5 | 1 / 0 | 19 | 4 | – |
| AdditionsApp after the edit on the simulator: the new function returns its value | PASS | – | – / – | – | – | – |
| SwiftAdditions with a compile error: one MSBuild error NB1010 naming the file as declared, its line and column and the compiler's message; nothing cached | PASS | 7.8 | 1 / 0 | 5 | 3 | error NB1010: Mini (local ./.work/declared/fixture-additions/MiniPkg): the SwiftAdditions (../adds-broken) do not compile: ../adds-broken/Sub/Broken.swift:4:12: |
| MiniPkg without additions (the reference of the next steps): built | PASS | 9.9 | 0 / 1 | 2 | 1 | – |
| SwiftAdditions with extensions of library types: their members bound as members of the library's C# types (Engine.twice(), Config.describe(); the app calls e.Twice() and c.Describe()); warning NB1011 for each shape without a rule (generic function, generic member, type inside an extension, extension of an SDK type, of a library protocol, an added conformance), naming the declaration and the reason; the library's declarations the same as without additions | PASS | 21.8 | 1 / 0 | 21 | 5 | – |
| SwiftAdditions whose extension members Swift cannot tell from the library's inside the binding (Engine.run(times:) with the library's signature; static make(), which the binding's call of the library's make(name:retries:) without its defaulted arguments would silently reach): one MSBuild error NB1010 naming both declarations; nothing cached, no library member dropped | PASS | 10.7 | 1 / 0 | 12 | 3 | error NB1010: Mini (local ./.work/declared/fixture-additions/MiniPkg): the SwiftAdditions (../adds-clash) cannot be used: the SwiftAdditions declare members the |
| SwiftAdditions with an extension member whose C# name (Run) the library's Engine.run(times:) holds: built; the library's member keeps its name and stays bound, the additions' member is not bound with NB1011 naming the reason; the library's declarations the same as without additions | PASS | 21.8 | 1 / 0 | 21 | 5 | – |
| SwiftAdditions naming a directory that does not exist: one MSBuild error NB1002 | PASS | 0.7 | 0 / 0 | 0 | 0 | error NB1002: '../MiniPkg': SwiftAdditions '../adds-missing': the directory ./.work/declared/fixture-additions/adds-missing does not exist [./.work/declared/fix |
| SwiftAdditions on a declaration that must be bound together with another (FeatureA + FeatureB share SharedCore): refused with NB1006 | PASS | 33.0 | 2 / 0 | 43 | 10 | error NB1006: FeatureA + FeatureB link the same code (SharedCore) and must be bound together in one framework, but FeatureA declares SwiftAdditions (../adds-gro |
| every build of this phase used this tree's NativeBinding.Build (extracted under .work/, file for file the package in .work/feed) | PASS | – | – / – | – | – | – |
- pack NativeBinding.Build into .work/feed: `{"userNameInPackage": []}`
- DeclaredApp on the simulator (crop screen + keychain round trip): `{"reason": ""}`
- design-time build with a cache entry gets the references: `{"bindingReferences": ["KeychainAccess.Binding.dll", "Mantis.Binding.dll"]}`
- design-time build without a cache entry: no reference, no error, nothing generated: `{"bindingReferences": []}`
- multi-targeted net11.0;net11.0-ios library: only the iOS build resolves the package: `{"nativeBindingTargetRuns": [{"tfm": "net11.0-ios", "rid": "iossimulator-arm64", "configuration": "Debug", "lookupOnly": false}]}`
- two concurrent builds of the same key: one generates, the other waits for the lock and uses the entry: `{"newEntries": ["Mini-dc778787dbd40ec7073b"], "builds": [{"exitCode": 0, "misses": 1, "hits": 0, "waited": 0, "log": ".work/declared/logs/12-concurrent-a.log"}, {"exitCode": 0, "misses": 0, "hits": 1, "waited": 1, "log": ".work/declared/logs/12-concurrent-b.log"}]}`
- device build -r ios-arm64 (device slice generated; compiled and linked, not signed): `{"binaries": {"DeclaredApp": "arm64 platform=2", "Frameworks/NBMantis.framework/NBMantis": "arm64 platform=2", "Frameworks/NBKeychainAccess.framework/NBKeychainAccess": "arm64 platform=2", "codesign": ["./.work/declared/DeclaredApp/bin/Debug/net11.0-ios/ios-arm64/DeclaredApp.app: code object is not signed at all"]}}`
- MAUI app on the simulator: `{"reason": ""}`
- ObjcDeclaredApp on the simulator (UIView subclass, C# delegate, NSError, metatype, C function): `{"reason": ""}`
- AdditionsApp on the simulator: the additions called with the library's own C# types (Keychain, ItemClass), structs instead of tuples: `{"reason": ""}`
- AdditionsApp after the edit on the simulator: the new function returns its value: `{"reason": ""}`

DeclaredApp on the simulator: **PASS**
```
runtime=.NET 11.0.0 mono=False
CHECK KeychainAccess: missing key gives null without an error PASS
CHECK KeychainAccess: set succeeds PASS
CHECK KeychainAccess: set/get round trip PASS expected=secret-value actual=secret-value
CHECK KeychainAccess: remove PASS
CHECK KeychainAccess: removed key gives null without an error PASS
CHECK Mantis: global factory returns the Swift view controller PASS class=Mantis.CropViewController
CHECK Mantis: crop screen presented PASS
READY
screenshot ok
calling Crop() from C#
CHECK Mantis: delegate DidCrop from Swift PASS cropped=900x600
CHECK Mantis: struct box argument in callback PASS cropSize=374x249,33333333333334
DONE pass=9 fail=0
```

MauiDeclaredApp on the simulator: **PASS**
```
runtime=.NET 11.0.0 mono=False
CHECK KeychainAccess: set succeeds PASS
CHECK KeychainAccess: set/get round trip PASS expected=maui-secret actual=maui-secret
CHECK KeychainAccess: remove PASS
CHECK MAUI root view controller found PASS PageViewController
CHECK Mantis: crop screen presented over the MAUI page PASS
READY
screenshot ok
CHECK Mantis: delegate DidCrop from Swift PASS cropped=600x400
DONE pass=6 fail=0
```

ObjcDeclaredApp on the simulator: **PASS**
```
CHECK declared: UIView subclass PASS expected=1 actual=1
CHECK declared: delegate in C# PASS expected=Yo declared5 actual=Yo declared5
CHECK declared: NSError** PASS expected=OKErrorDomain 7 actual=OKErrorDomain 7
CHECK declared: static requirement via metatype PASS expected=default-service actual=default-service
CHECK declared: C function + #define PASS expected=9 42 actual=9 42
CHECK declared: C enum value set by Objective-C init (OKColorRed = 1) PASS expected=Red 1 actual=Red 1
CHECK declared: C enum C# value reaches Objective-C as is PASS expected=color=4 flags=0 actual=color=4 flags=0
CHECK declared: C enum value without a case round-trips PASS expected=8 color=8 flags=0 actual=8 color=8 flags=0
DONE pass=8 fail=0
```

Package content: `NativeBinding.Build.nuspec`, `Sdk/Sdk.props`, `Sdk/Sdk.targets`, `THIRD-PARTY-NOTICES.txt`, `build/NativeBinding.Build.props`, `build/NativeBinding.Build.targets`, `tools/net11.0/nbtool.deps.json`, `tools/net11.0/nbtool.dll`, `tools/net11.0/nbtool.runtimeconfig.json`. Cache size after the step: 41.2 MB.

## A: Android, declared Maven libraries of our own code (`NativeBindingMavenDependency`)

| Step | Result | Seconds | Cache miss / hit | nbtool processes | Errors |
|---|---|---:|---|---:|---|
| our own Maven repository built with javac (dev.nbexp.fixture:core, :greeter, :coroutines, :procbait, :baited) | PASS | 3.8 | – / – | – | – |
| control: javac without -proc:none runs the annotation processor registered in dev.nbexp.fixture:procbait | PASS | – | – / – | – | – |
| pack NativeBinding.Build into .work/feed | PASS | 0.8 | – / – | – | – |
| Android app, two NativeBindingMavenDependency items: the build generates the bindings | PASS | 27.6 | 3 / 3 | 9 | – |
| Android app: second build is a cache hit and starts no process | PASS | 1.3 | 0 / 3 | 0 | – |
| Android lock file written at the first restore (resolved modules and SHA-256 of every downloaded file) | PASS | – | – / – | – | – |
| Android lock file: a recorded SHA-256 that does not match the bytes is NB2011 (fail closed) | PASS | 0.4 | 0 / 0 | 0 | error NB2011: Coroutines (dev.nbexp.fixture:coroutines:1.0.0): org.jetbrains.kotlin:kotlin-stdlib:2.1.0/kotlin-stdlib-2.1.0.module from https://repo1.maven.org/ |
| supply chain: Mixpanel 8.13.0 (Maven Central, bundled) declared in an app; binding generated, lock written | PASS | 43.6 | 1 / 1 | 3 | – |
| supply chain: the lock records the .aar by coordinate/file with its repository and SHA-256 | PASS | – | – / – | – | – |
| supply chain: a valid modified cached .aar, plan cache kept, binding cache removed -> NB2011, nothing generated, cached, referenced or packaged | PASS | 1.1 | 0 / 0 | 0 | error NB2011: Mixpanel (com.mixpanel.android:mixpanel-android:8.13.0): the cached file ./.work/nbcache/android/v1/maven/central/com/mixpanel/android/mixpanel-an |
| supply chain: a valid modified cached .aar with its download record rewritten to match, plan cache kept, binding cache removed -> NB2011, nothing generated, cached, referenced or packaged | PASS | 1.1 | 0 / 0 | 0 | error NB2011: Mixpanel (com.mixpanel.android:mixpanel-android:8.13.0): com.mixpanel.android:mixpanel-android:8.13.0/mixpanel-android-8.13.0.aar from https://rep |
| supply chain: the right bytes back, the next build succeeds without manual cleaning | PASS | 19.6 | 1 / 1 | 3 | – |
| supply chain: modified .aar with the plan cache removed -> NB2011 at restore, no plan cached from the wrong bytes | PASS | 0.5 | 0 / 0 | 0 | error NB2011: Mixpanel (com.mixpanel.android:mixpanel-android:8.13.0): the cached file ./.work/nbcache/android/v1/maven/central/com/mixpanel/android/mixpanel-an |
| supply chain: the right bytes back after that, the next build succeeds without manual cleaning | PASS | 10.9 | 0 / 1 | 0 | – |
| supply chain: a file the lock records from another repository -> NB2011 | PASS | 0.4 | 0 / 0 | 0 | error NB2011: Mixpanel (com.mixpanel.android:mixpanel-android:8.13.0): com.mixpanel.android:mixpanel-android:8.13.0/mixpanel-android-8.13.0.aar comes from https |
| supply chain: a file the lock has no record of -> NB2011 (not silently added) | PASS | 0.4 | 0 / 0 | 0 | error NB2011: Mixpanel (com.mixpanel.android:mixpanel-android:8.13.0): com.mixpanel.android:mixpanel-android:8.13.0/mixpanel-android-8.13.0.aar is read from htt |
| supply chain: NativeBindingLockMode=locked with no record -> NB2011 and the lock file is not written | PASS | 0.4 | 0 / 0 | 0 | error NB2011: Mixpanel (com.mixpanel.android:mixpanel-android:8.13.0): the lock file has no record of Mixpanel (NativeBindingLockMode=locked records nothing), l |
| supply chain: update mode (the default) records the entry again and builds | PASS | 1.3 | 0 / 1 | 0 | – |
| determinism: the same plans generated in two cache directories give byte-identical lib/ files (DLL, .aar) without local paths | PASS | – | – / – | – | – |
| recorded: the first of the two cache directories is inside a git repository of the run's own, and a plain class library built there names its commit (the SDK's default) | PASS | 0.6 | – / – | – | – |
| no lib/ file of either cache names a commit (of the cache's repository or of this checkout) | PASS | – | – / – | – | – |
| control: an .aar's consumer rules reach R8 in a Release build (plain AndroidLibrary item): the class only its -keep rule names is in the dex, a class no rule names is not | PASS | 11.9 | 0 / 0 | 0 | – |
| recorded: the .NET for Android SDK skips the whole ProGuard file of an .aar that has the global option -printconfiguration (XA4322): no file written, and the file's -keep rule is lost (no class of the .aar in the dex) | PASS | 11.2 | 0 / 0 | 0 | – |
| the same .aar declared with NativeBindingMavenDependency, Release build with R8: no file written; report.json and the build list the removed option, the permission, the provider, the service and the native library | PASS | 12.7 | 1 / 1 | 1 | – |
| the same build: the .aar's -keep rule still reaches R8 (the non-public class only that rule names is in the dex), and the SDK skips no ProGuard file (no XA4322) | PASS | – | – / – | – | – |
| recorded: the SDK skips the whole ProGuard file of an .aar that has -dontobfuscate (XA4322, plain AndroidLibrary item, Release with R8), and the file's -keep rule is lost (the non-public class it names is not in the dex) | PASS | 11.4 | 0 / 0 | 0 | – |
| the same .aar through NativeBindingMavenDependency: -dontobfuscate is removed from the bundled copy (report.json lists it with the reason, the build message names it), the SDK skips no ProGuard file (no XA4322) and the -keep rule reaches R8 (Hidden is in the dex) | PASS | 13.2 | 1 / 1 | 1 | – |
| recorded: the same .aar as a plain AndroidLibrary item, Release with R8: the include of a file that does not exist reaches R8 and the build fails on it | PASS | 6.0 | 0 / 0 | 0 | – |
| the same .aar through NativeBindingMavenDependency: exactly the include is removed and listed, the annotation-based keep rules stay (both non-public classes they name are in the dex) and the build succeeds | PASS | 12.7 | 1 / 1 | 1 | – |
| NB2018: a bundled .aar's manifest uses ${nbexpHost} and the app gives no value: one error naming it (not the built-in applicationId), the build stops before the SDK's manifest merger (no XAAMM0000, no merged manifest), nothing generated | PASS | 1.0 | 0 / 0 | 0 | error NB2018: Placeholder: dev.nbexp.fixture:placeholder:1.0.0 uses manifest placeholders that the app does not give a value for: nbexpHost (application, meta-d |
| NB2018 follows the SDK's split: two pairs passed with -p: and %3B are one pair (key nbexpOther), so nbexpHost has no value | PASS | 0.9 | 0 / 0 | 0 | error NB2018: Placeholder: dev.nbexp.fixture:placeholder:1.0.0 uses manifest placeholders that the app does not give a value for: nbexpHost (application, meta-d |
| the value given in AndroidManifestPlaceholders (made up): the app builds, the merged manifest has it and the app's ApplicationId for ${applicationId}; report.json lists both placeholders; the build says which names it checked (no value in nbtool's output) | PASS | 5.6 | 1 / 1 | 1 | – |
| the value changed: the app builds, the binding is a cache hit (the values are in no key), the merged manifest has the new value | PASS | 4.1 | 0 / 1 | 0 | – |
| recorded: the same .aar as a plain AndroidLibrary item without the property: the SDK's manifest merger fails (XAAMM0000, no value for <nbexpHost>) | PASS | 1.8 | 0 / 0 | 0 | – |
| NB2019: a bundled .aar whose AndroidManifest.xml is not well-formed XML stops the build with its coordinate (it used to be bundled with nothing reported); nothing generated | PASS | 1.0 | 0 / 0 | 0 | error NB2019: Badmanifest: the bundled dev.nbexp.fixture:badmanifest:1.0.0 (badmanifest-1.0.0.aar) cannot be read: its AndroidManifest.xml is not well-formed XM |
| NB2003: a referenced project's binding bundles the same Maven module as the app's own declaration (both declare greeter) | PASS | 1.4 | 0 / 1 | 0 | error NB2003: Greeter: dev.nbexp.fixture:core:1.0.0, dev.nbexp.fixture:greeter:1.0.0 would be bundled but the app already gets the binding Greeter.Binding of a  |
| every declaration removed: the next restore no longer references the Microsoft packages they added (generated props removed) | PASS | – | – / – | – | – |
| the cache entry keeps what was compiled: binding-src has the C# additions (Async wrappers, coroutine runtime) next to the facades and Metadata.xml | PASS | – | – / – | – | – |
| Android app: obj/ and bin/ wiped, the binding comes from the cache | PASS | 9.5 | 0 / 3 | 0 | – |
| Android design-time build against an empty cache: nothing is resolved or generated, no error | PASS | 0.4 | – / – | – | – |
| .NET MAUI Android app with the same declarations (bindings from the cache) | PASS | 27.0 | 0 / 3 | 0 | – |
| one project declaring a Swift package and a Maven library, multi-targeting net11.0;net11.0-ios;net11.0-android | PASS | 3.7 | 0 / 2 | 1 | – |
| a version range is refused with NB2002 | PASS | 0.4 | 0 / 0 | 0 | error NB2002: 'com.squareup.okhttp3:okhttp': Version '[5.0,6.0)' is not an exact release version, ranges and snapshots are not supported [./.work/android/baddec |
| a Maven declaration with NativeBinding.Build as a PackageReference is NB2010 (the SDK form is required) | PASS | 0.6 | 0 / 0 | 0 | error NB2010: NativeBindingMavenDependency needs NativeBinding.Build as an MSBuild SDK: replace the PackageReference with <Sdk Name="NativeBinding.Build" Versio |
| a declared library whose dependency registers an annotation processor: app built, the processor did not run (nbtool's javac has -proc:none; the registration is removed from the bundled copy) | PASS | 6.5 | 1 / 1 | 3 | – |
| JavaAdditions: greeter with Native/GreeterAdditions (companion facade off): one binding; the additions' members usable and flagged, Greeter's companion members still dropped in the library's part, the sources not compiled a second time by the app's own javac, the lock record the same as without additions | PASS | 8.0 | 1 / 1 | 3 | – |
| JavaAdditions: second build is a cache hit and starts no process | PASS | 1.3 | 0 / 1 | 0 | – |
| JavaAdditions: an edited file regenerates the binding and the new Java method is callable from C# | PASS | 6.6 | 1 / 1 | 3 | – |
| JavaAdditions, Release with R8: the SDK's own keep rules name the additions' bound members, and they are in the dex (R8 ran: the library's private field is renamed) | PASS | 11.3 | 0 / 1 | 0 | – |
| JavaAdditions with a javac error: NB2021 with the file as declared, its line, javac's message and the missing symbol; nothing cached | PASS | 1.5 | 1 / 0 | 2 | error NB2021: Greeter (dev.nbexp.fixture:greeter:1.0.0): javac rejected the JavaAdditions (Adds): Adds/dev/nbexp/extras/Bad.java:3: error: cannot find symbol (s |
| JavaAdditions declaring a class of the closure (dev.nbexp.core.Calc): NB2022 naming the class and the module that has it; nothing cached | PASS | 1.5 | 1 / 0 | 2 | error NB2022: Greeter (dev.nbexp.fixture:greeter:1.0.0): the JavaAdditions (Adds) declare classes that already exist: dev.nbexp.core.Calc (also in dev.nbexp.fix |
| JavaAdditions with a public method whose return type is not public: built, the method reported not bound and warning NB2023 names it | PASS | 6.8 | 1 / 1 | 4 | – |
| JavaAdditions naming a directory that does not exist: NB2002 | PASS | 0.4 | 0 / 0 | 0 | error NB2002: 'dev.nbexp.fixture:greeter': JavaAdditions 'Missing': the directory ./.work/android/addmissingjapp/Missing does not exist [./.work/android/addmiss |
| JavaAdditions on a declaration generated together with another one (greeter and core share the bundled core module): NB2024 | PASS | 0.4 | 0 / 0 | 0 | error NB2024: Greeter (dev.nbexp.fixture:greeter:1.0.0): JavaAdditions (Adds) cannot be used here: Core, Greeter share bundled modules and are generated into on |
| JavaAdditions on a library Microsoft binds (OkHttp 5.5.1, nothing is generated): NB2024 naming the remedy MicrosoftPackage="false" | PASS | 9.2 | 0 / 0 | 0 | error NB2024: Okhttp (com.squareup.okhttp3:okhttp:5.5.1): JavaAdditions (Adds) cannot be used here: Microsoft publishes a binding package for this library, so N |
| corpus: Mixpanel 8.13.0 with JavaAdditions reading MixpanelFlagVariant.source and Source.Fallback.reason (dropped by the binding): built; the library's numbers equal the binding without additions (supply-chain app), the additions' members usable | PASS | 21.0 | 1 / 1 | 4 | – |
| dev.nbexp.androiddeclared on the read-only emulator: checks compare values computed in Java | PASS | – | – / – | – | – |
| dev.nbexp.mauiandroiddeclared on the read-only emulator: checks compare values computed in Java | PASS | – | – / – | – | – |
| read-only emulator shut down | PASS | – | – / – | – | – |
| AndroidAdditionsApp (Debug, after the edit) on the read-only emulator: companion members, a library type as result and the added method, through the additions | PASS | – | – / – | – | – |
| AndroidAdditionsApp (Release, R8) on the read-only emulator: the additions' members survive R8 | PASS | – | – / – | – | – |
| MixpanelAdditionsApp on the read-only emulator (no Mixpanel instance, no token, no network): the dropped fields through the additions | PASS | – | – / – | – | – |
| every build of this phase used this tree's NativeBinding.Build (extracted under .work/, file for file the package in .work/feed) | PASS | – | – / – | – | – |

Greeter binding: `{"members": {"total": 16, "emitted": 16, "emittedPartially": 0, "emittedWithoutShortenedForms": 0, "emittedWithShortenedForms": 0, "shortenedFormOverloads": 0, "emittedThroughFacade": 4, "emittedThroughCoroutineFacade": 0, "emittedThroughSyntheticFacade": 0, "emittedThroughBaseWrapper": 0, "untypedTaskResults": 0, "notUsable": 0, "skippedByRule": 0, "dropped": 0}, "facades": ["dev/nbexp/greeter/GreeterCompanion.java"], "asyncWrappers": 0, "flowExtensions": false, "status": "compiled"}`

Coroutines binding: `{"members": {"total": 24, "emitted": 24, "emittedPartially": 0, "emittedWithoutShortenedForms": 0, "emittedWithShortenedForms": 0, "shortenedFormOverloads": 0, "emittedThroughFacade": 0, "emittedThroughCoroutineFacade": 18, "emittedThroughSyntheticFacade": 0, "emittedThroughBaseWrapper": 0, "untypedTaskResults": 11, "notUsable": 0, "skippedByRule": 0, "dropped": 0}, "facades": [], "asyncWrappers": 11, "flowExtensions": true, "status": "compiled"}`

dev.nbexp.androiddeclared on the read-only emulator (15 / arm64-v8a): **PASS**
```
NBEXP CHECK class (core module) PASS base=40 add(2)=42
NBEXP CHECK static PASS sum=13;product=42
NBEXP CHECK static-long PASS java=-2204572284079904119 csharp=-2204572284079904119
NBEXP CHECK class (greeter module) PASS Hello, Maven!
NBEXP CHECK cross-module type PASS calculator().base=5
NBEXP CHECK static (greeter) PASS ABC
NBEXP CHECK companion facade: create PASS Hi, there!
NBEXP CHECK companion facade: version PASS version=7
NBEXP CHECK companion facade: join PASS a+b
NBEXP CHECK listener-java-thread PASS signalled=True value=82 thread=nbexp-worker
NBEXP CHECK exception PASS divide by zero
NBEXP CHECK suspend: delayed result PASS sum=5 after 217 ms
NBEXP CHECK suspend: returns without suspending PASS now!
NBEXP CHECK suspend from a pool thread: Kotlin resumes on Dispatchers.Default PASS DefaultDispatcher-worker-1
NBEXP CHECK suspend: exception after suspending PASS IllegalStateException: nbexp: later
NBEXP CHECK suspend: exception before suspending PASS IllegalArgumentException: nbexp: now
NBEXP CHECK suspend: cancellation PASS canceled after 367 ms; Kotlin saw JobCancellationException
NBEXP CHECK suspend: a token cancelled before the call: Canceled, Kotlin not started PASS canceled=True started 0 -> 0
NBEXP CHECK suspend: work Kotlin does not cancel: the Task gets its result, not Canceled PASS result=done error=none after 307 ms, token cancelled at 50 ms
NBEXP CHECK suspend: Canceled only after Kotlin's cleanup ran; Cancel() does not run it PASS canceled=True Cancel() took 0 ms, Task canceled 402 ms after it; cleanup on DefaultDispatcher-worker-1, ended 1 ms before
NBEXP CHECK suspend without kotlinx.coroutines: a cancelled token does not stop Kotlin, the Task gets the result PASS result=x! error=none after 207 ms; resumed on nbexp-plain
NBEXP CHECK suspend without kotlinx.coroutines: Task.WaitAsync(token) stops waiting PASS abandoned=True after 30 ms
NBEXP CHECK suspend: withTimeout, work in time PASS in time
NBEXP CHECK suspend: withTimeout expires PASS kotlinx.coroutines.TimeoutCancellationException
NBEXP CHECK flow: flowOf items in order PASS 10,20,30,40,50
NBEXP CHECK flow: MutableSharedFlow from another thread, in order PASS 1,2,3,4,5
NBEXP CHECK flow: MutableStateFlow current value then update PASS first,second
NBEXP CHECK flow: cancellation ends the iteration PASS ended=True after 151 ms
NBEXP CHECK flow: back-pressure (the collector waits for the consumer) PASS items 1,2,3; produced 4 of 1000 while the consumer took 3 slowly
NBEXP CHECK flow: collected on Dispatchers.Default, not on the consumer's thread PASS producer thread DefaultDispatcher-worker-1
NBEXP CHECK flow: bounded buffer of 4 PASS produced 6 while the consumer held item 1 for 300 ms
NBEXP CHECK flow: leaving the loop stops the producer PASS produced 6, then 6 300 ms later
NBEXP CHECK flow: an exception of the flow ends the loop after the items before it PASS items 1,2,3; nbexp: item 4
NBEXP CHECK flow: null items PASS a,null,b
NBEXP CHECK flow: each enumeration collects anew PASS 1,2,3|1,2,3
NBEXP CHECK control: Kotlin touching the view from a Dispatchers.Default thread fails PASS attached=True android.view.ViewRootImpl$CalledFromWrongThreadException
NBEXP CHECK suspend from the UI thread: Kotlin touches a view after a suspension (Main.immediate) PASS Kotlin resumed on main; text=from Kotlin; dispatcher NativeBinding.MainImmediate
NBEXP CHECK suspend from the UI thread: the C# code after await is back on the UI thread PASS on main looper=True, SynchronizationContext=SyncContext
NBEXP CHECK cts.Cancel() on the UI thread returns at once; the Task is Canceled after Kotlin's cleanup PASS Cancel() took 0 ms; canceled=True; cleanup ran on main (Kotlin's dispatcher for this call); back on main=True
NBEXP CHECK flow from the UI thread: items arrive on the UI thread, collected on Dispatchers.Default PASS items 10,20,30; loop body on main=True
NBEXP DONE 40/40 (android)
```

dev.nbexp.mauiandroiddeclared on the read-only emulator (15 / arm64-v8a): **PASS**
```
NBEXP CHECK class (core module) PASS base=40 add(2)=42
NBEXP CHECK static PASS sum=13;product=42
NBEXP CHECK static-long PASS java=-2204572284079904119 csharp=-2204572284079904119
NBEXP CHECK class (greeter module) PASS Hello, Maven!
NBEXP CHECK cross-module type PASS calculator().base=5
NBEXP CHECK static (greeter) PASS ABC
NBEXP CHECK companion facade: create PASS Hi, there!
NBEXP CHECK companion facade: version PASS version=7
NBEXP CHECK companion facade: join PASS a+b
NBEXP CHECK listener-java-thread PASS signalled=True value=82 thread=nbexp-worker
NBEXP CHECK exception PASS divide by zero
NBEXP CHECK suspend: delayed result PASS sum=5 after 194 ms
NBEXP CHECK suspend: returns without suspending PASS now!
NBEXP CHECK suspend from a pool thread: Kotlin resumes on Dispatchers.Default PASS DefaultDispatcher-worker-1
NBEXP CHECK suspend: exception after suspending PASS IllegalStateException: nbexp: later
NBEXP CHECK suspend: exception before suspending PASS IllegalArgumentException: nbexp: now
NBEXP CHECK suspend: cancellation PASS canceled after 130 ms; Kotlin saw JobCancellationException
NBEXP CHECK suspend: a token cancelled before the call: Canceled, Kotlin not started PASS canceled=True started 0 -> 0
NBEXP CHECK suspend: work Kotlin does not cancel: the Task gets its result, not Canceled PASS result=done error=none after 305 ms, token cancelled at 50 ms
NBEXP CHECK suspend: Canceled only after Kotlin's cleanup ran; Cancel() does not run it PASS canceled=True Cancel() took 0 ms, Task canceled 447 ms after it; cleanup on DefaultDispatcher-worker-1, ended 6 ms before
NBEXP CHECK suspend without kotlinx.coroutines: a cancelled token does not stop Kotlin, the Task gets the result PASS result=x! error=none after 229 ms; resumed on nbexp-plain
NBEXP CHECK suspend without kotlinx.coroutines: Task.WaitAsync(token) stops waiting PASS abandoned=True after 30 ms
NBEXP CHECK suspend: withTimeout, work in time PASS in time
NBEXP CHECK suspend: withTimeout expires PASS kotlinx.coroutines.TimeoutCancellationException
NBEXP CHECK flow: flowOf items in order PASS 10,20,30,40,50
NBEXP CHECK flow: MutableSharedFlow from another thread, in order PASS 1,2,3,4,5
NBEXP CHECK flow: MutableStateFlow current value then update PASS first,second
NBEXP CHECK flow: cancellation ends the iteration PASS ended=True after 153 ms
NBEXP CHECK flow: back-pressure (the collector waits for the consumer) PASS items 1,2,3; produced 4 of 1000 while the consumer took 3 slowly
NBEXP CHECK flow: collected on Dispatchers.Default, not on the consumer's thread PASS producer thread DefaultDispatcher-worker-2
NBEXP CHECK flow: bounded buffer of 4 PASS produced 6 while the consumer held item 1 for 300 ms
NBEXP CHECK flow: leaving the loop stops the producer PASS produced 6, then 6 300 ms later
NBEXP CHECK flow: an exception of the flow ends the loop after the items before it PASS items 1,2,3; nbexp: item 4
NBEXP CHECK flow: null items PASS a,null,b
NBEXP CHECK flow: each enumeration collects anew PASS 1,2,3|1,2,3
NBEXP DONE 35/35 (maui)
```

## A: the 16 Android corpus libraries, each declared in a .NET MAUI Android app (`--android-corpus`, compile and link only)

| Library | Build | APK | Seconds | Declaration | Mode | Members | Usable | of which through the companion facade | of which full parameter list only | of which with shortened forms (overloads) | Bound, not usable | Not bound | Entry points |
|---|---|---|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| OkHttp | PASS | yes | 29 | Okhttp | microsoft-package | 2124 | 987 | 0 | 11 | 0 (0) | 0 | 1137 | 10/10 |
| Retrofit | PASS | yes | 34 | Retrofit | microsoft-package | 109 | 103 | 0 | 0 | 0 (0) | 4 | 2 | 7/7 |
| Coil | PASS | yes | 68 | Coil_CoilNetworkOkhttp | generate | 925 | 836 | 0 | 16 | 28 (131) | 0 | 89 | 8/8 |
| Glide | PASS | yes | 54 | Glide | microsoft-package | 1865 | 1725 | 0 | 0 | 0 (0) | 0 | 140 | 5/5 |
| Mixpanel | PASS | yes | 43 | MixpanelAndroid | generate | 551 | 549 | 0 | 0 | 13 (21) | 0 | 2 | 8/8 |
| Amplitude | PASS | yes | 49 | AnalyticsAndroid | generate | 1926 | 1831 | 25 | 33 | 46 (121) | 0 | 95 | 6/6 |
| Auth0 | PASS | yes | 71 | Auth0 | generate | 1619 | 1515 | 52 | 24 | 82 (292) | 0 | 104 | 5/8 |
| Lottie | PASS | yes | 52 | Lottie | microsoft-package | 1336 | 1291 | 0 | 0 | 0 (0) | 0 | 45 | 6/6 |
| Stripe | PASS | yes | 207 | Paymentsheet | generate | 16864 | 12295 | 346 | 240 | 391 (1277) | 1 | 4568 | 6/6 |
| RevenueCat | PASS | yes | 75 | Purchases | generate | 5193 | 4227 | 439 | 70 | 158 (589) | 0 | 966 | 8/8 |
| StreamChat | PASS | yes | 207 | StreamChatAndroidUiComponents | generate | 13852 | 12196 | 127 | 144 | 643 (2975) | 0 | 1656 | 8/8 |
| Adyen | PASS | yes | 202 | DropIn | generate | 7846 | 6763 | 30 | 79 | 383 (1173) | 0 | 1083 | 4/5 |
| GoogleMaps | PASS | yes | 35 | PlayServicesMaps | microsoft-package | 2062 | 1000 | 0 | 0 | 0 (0) | 0 | 1062 | 8/8 |
| AppsFlyer | PASS | yes | 51 | AfAndroidSdk | generate | 1977 | 1730 | 2 | 11 | 7 (23) | 0 | 247 | 6/9 |
| OneSignal | PASS | yes | 83 | OneSignal | generate | 2231 | 2043 | 29 | 44 | 75 (161) | 0 | 188 | 7/7 |
| Firebase | PASS | yes | 77 | FirebaseAnalytics | microsoft-package | 0 | 0 | 0 | 0 | 0 (0) | 0 | 0 | 6/8 |
|  |  |  |  | FirebaseAuth | microsoft-package | 3292 | 663 | 0 | 0 | 0 (0) | 0 | 2629 |  |
|  |  |  |  | FirebaseMessaging | microsoft-package | 345 | 337 | 0 | 0 | 0 (0) | 0 | 8 |  |
- **OkHttp** annotation processor registrations in the 141 downloaded/restored archives: none
- **OkHttp** (Okhttp) top reasons for members that are not usable: not bound in Microsoft's package (Square.OkHttp3.dll, Square.OkHttp3.Android.dll) (1135); no rule: inline function with a reified type parameter (synthetic in bytecode) (2)
- **Retrofit** annotation processor registrations in the 145 downloaded/restored archives: none
- **Retrofit** (Retrofit) top reasons for members that are not usable: suspend function: bound as is, no Kotlin runtime in the closure (4); no rule: inline function with a reified type parameter (synthetic in bytecode) (1); not bound in Microsoft's package (Square.Retrofit2.dll) (1)
- **Coil** annotation processor registrations in the 149 downloaded/restored archives: none
- **Coil** (Coil_CoilNetworkOkhttp) top reasons for members that are not usable: type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (39); not in the generated code (no reason recorded by the binder; often a member whose type was removed) (23); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (7); type removed by the compile fallback: CS0737: '…' does not implement interface member '…'. '…' cannot implement an interface member because  (6); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (5)
- **Glide** annotation processor registrations in the 151 downloaded/restored archives: none
- **Glide** (Glide) top reasons for members that are not usable: not bound in Microsoft's package (Xamarin.Android.Glide.dll) (140)
- **Mixpanel** annotation processor registrations in the 148 downloaded/restored archives: none
- **Mixpanel** (MixpanelAndroid) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (2)
- **Amplitude** annotation processor registrations in the 144 downloaded/restored archives: none
- **Amplitude** (AnalyticsAndroid) top reasons for members that are not usable: type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (31); not in the generated code (no reason recorded by the binder; often a member whose type was removed) (23); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (21); type removed by the binder: the Java implemented interface type '…' could not be found (9); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (4)
- **Auth0** annotation processor registrations in the 146 downloaded/restored archives: none
- **Auth0** (Auth0) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (49); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (25); type removed by the compile fallback: CS0101: The namespace '…' already contains a definition for '…' (16); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (8); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (5)
- **Lottie** annotation processor registrations in the 151 downloaded/restored archives: none
- **Lottie** (Lottie) top reasons for members that are not usable: not bound in Microsoft's package (Xamarin.AirBnB.Android.Lottie.dll) (45)
- **Stripe** annotation processor registrations in the 230 downloaded/restored archives: none
- **Stripe** (Paymentsheet) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (1799); type removed by the binder: the Java implemented interface type '…' could not be found (1731); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (322); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (304); type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (96)
- **RevenueCat** annotation processor registrations in the 146 downloaded/restored archives: none
- **RevenueCat** (Purchases) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (798); type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (51); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (41); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (35); not generated (value-class mangled name) (21)
- **StreamChat** annotation processor registrations in the 224 downloaded/restored archives: none
- **StreamChat** (StreamChatAndroidUiComponents) top reasons for members that are not usable: type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (943); not in the generated code (no reason recorded by the binder; often a member whose type was removed) (514); type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (62); type removed by the compile fallback: CS0534: '…' does not implement inherited abstract member '…' (30); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (27)
- **Adyen** annotation processor registrations in the 260 downloaded/restored archives: none
- **Adyen** (DropIn) top reasons for members that are not usable: type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (508); type removed by the compile fallback: CS0534: '…' does not implement inherited abstract member '…' (276); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (150); not in the generated code (no reason recorded by the binder; often a member whose type was removed) (82); type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (44)
- **GoogleMaps** annotation processor registrations in the 147 downloaded/restored archives: none
- **GoogleMaps** (PlayServicesMaps) top reasons for members that are not usable: obfuscated class name (class-parse skips it) (787); not bound in Microsoft's package (Xamarin.GooglePlayServices.Maps.dll) (275)
- **AppsFlyer** annotation processor registrations in the 146 downloaded/restored archives: none
- **AppsFlyer** (AfAndroidSdk) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (125); type removed by the compile fallback: CS0534: '…' does not implement inherited abstract member '…' (48); type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (24); skipped by the generator: BG8401: Skipping '…' due to a duplicate method name. (Java type: '…') (17); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (12)
- **OneSignal** annotation processor registrations in the 199 downloaded/restored archives: none
- **OneSignal** (OneSignal) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (53); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (36); type removed by the binder: the Java implemented interface type '…' could not be found (27); type removed by the compile fallback: CS0535: '…' does not implement interface member '…' (26); type removed by the binder: the Java base type '…' could not be found (16)
- **Firebase** annotation processor registrations in the 217 downloaded/restored archives: none
- **Firebase** (FirebaseAuth) top reasons for members that are not usable: obfuscated class name (class-parse skips it) (2594); not bound in Microsoft's package (Xamarin.Firebase.Auth.dll) (35)
- **Firebase** (FirebaseMessaging) top reasons for members that are not usable: not bound in Microsoft's package (Xamarin.Firebase.Messaging.dll) (8)

Android entry points (`scripts/check_android_entry_points.py`, `reference/measurement/android/entry-points.json`): **108/117**, **12/16** libraries complete.

- **Auth0** 5/8: `com.auth0.android.Auth0.getInstance(java.lang.String,java.lang.String)` (dropped: type removed by the compile fallback: CS0101: The namespace 'Com.Auth0.Android' already contains a definition for 'Auth0'); `com.auth0.android.provider.WebAuthProvider.login(com.auth0.android.Auth0)` (dropped: not in the generated code (no reason recorded by the binder; often a member whose type was removed)); `com.auth0.android.authentication.AuthenticationAPIClient.<init>(com.auth0.android.Auth0)` (dropped: not in the generated code (no reason recorded by the binder; often a member whose type was removed))
- **Adyen** 4/5: `^com\.adyen\.checkout\.dropin\.DropIn\.registerForDropInResult\(androidx\.activity\.ComponentActivity,com\.adyen\.checkout\.dropin\.SessionDropInCallback\)$` (no public declaration matches the pattern)
- **AppsFlyer** 6/9: `^com\.appsflyer\.AppsFlyerLib\.init\(java\.lang\.String,com\.appsflyer\.AppsFlyerConversionListener,android\.content\.Context\)$` (no public declaration matches the pattern); `^com\.appsflyer\.AppsFlyerLib\.start\(android\.content\.Context\)$` (no public declaration matches the pattern); `^com\.appsflyer\.AppsFlyerConversionListener\.onConversionDataSuccess\(java\.util\.Map\)$` (no public declaration matches the pattern)
- **Firebase** 6/8: `^com\.google\.firebase\.analytics\.FirebaseAnalytics\.getInstance\(android\.content\.Context\)$` (no public declaration matches the pattern); `^com\.google\.firebase\.analytics\.FirebaseAnalytics\.logEvent\(java\.lang\.String,android\.os\.Bundle\)$` (no public declaration matches the pattern)

## A: the Android corpus extension (reference/measurement/tools/corpus-extra.json), each declared in a .NET MAUI Android app (`--android-corpus`, compile and link only)

| Library | Build | APK | Seconds | Declaration | Mode | Members | Usable | of which through the companion facade | of which full parameter list only | of which with shortened forms (overloads) | Bound, not usable | Not bound | Entry points |
|---|---|---|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| GoogleSignIn | PASS | yes | 47 | Credentials | microsoft-package | 1133 | 886 | 0 | 63 | 0 (0) | 6 | 241 | 8/8 |
|  |  |  |  | CredentialsPlayServicesAuth | microsoft-package | 29 | 20 | 0 | 0 | 0 (0) | 0 | 9 |  |
|  |  |  |  | Googleid | microsoft-package | 123 | 53 | 0 | 1 | 0 (0) | 0 | 70 |  |
| MLKit | PASS | yes | 58 | BarcodeScanning | microsoft-package | 1386 | 99 | 0 | 0 | 0 (0) | 0 | 1287 | 0/8 |
|  |  |  |  | FaceDetection | microsoft-package | 1000 | 103 | 0 | 0 | 0 (0) | 0 | 897 |  |
|  |  |  |  | TextRecognition | microsoft-package | 3 | 3 | 0 | 0 | 0 (0) | 0 | 0 |  |
| Facebook | PASS | yes | 64 | FacebookCore_FacebookLogin | generate | 4161 | 3483 | 53 | 22 | 21 (45) | 0 | 678 | 8/8 |
| Mapbox | PASS | yes | 258 | Android | generate | 4781 | 4360 | 31 | 51 | 32 (141) | 0 | 421 | 5/8 |
| Intercom | FAIL | no | 201 | IntercomSdk | generate | 2777 | 2301 | 18 | 33 | 42 (98) | 0 | 476 | 8/8 |
- **GoogleSignIn** annotation processor registrations in the 158 downloaded/restored archives: none
- **GoogleSignIn** (Credentials) top reasons for members that are not usable: not bound in Microsoft's package (Xamarin.AndroidX.Credentials.dll) (151); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (90); suspend function: bound as is, no Kotlin runtime in the closure (6)
- **GoogleSignIn** (CredentialsPlayServicesAuth) top reasons for members that are not usable: not bound in Microsoft's package (Xamarin.AndroidX.Credentials.PlayServicesAuth.dll) (9)
- **GoogleSignIn** (Googleid) top reasons for members that are not usable: not bound in Microsoft's package (Xamarin.Google.Android.Libraries.Identity.GoogleId.dll) (35); obfuscated class name (class-parse skips it) (32); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (3)
- **MLKit** annotation processor registrations in the 191 downloaded/restored archives: none
- **MLKit** (BarcodeScanning) top reasons for members that are not usable: obfuscated class name (class-parse skips it) (1274); not bound in Microsoft's package (Xamarin.Google.MLKit.BarcodeScanning.dll) (13)
- **MLKit** (FaceDetection) top reasons for members that are not usable: obfuscated class name (class-parse skips it) (888); not bound in Microsoft's package (Xamarin.Google.MLKit.FaceDetection.dll) (9)
- **Facebook** annotation processor registrations in the 154 downloaded/restored archives: none
- **Facebook** (FacebookCore_FacebookLogin) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (317); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (148); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (85); type removed by the compile fallback: CS0534: '…' does not implement inherited abstract member '…' (76); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (36)
- **Mapbox** annotation processor registrations in the 200 downloaded/restored archives: none
- **Mapbox** (Android) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (323); type removed by the compile fallback: CS0534: '…' does not implement inherited abstract member '…' (35); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (34); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (20); removed by the compile fallback: CS0506: '…': cannot override inherited member '…' because it is not marked virtual, abstract, or override (3)
- **Intercom** build errors: `~/.dotnet/packs/Microsoft.Android.Sdk.Darwin/37.2.31/tools/Xamarin.Android.Javac.targets(161,5): error XAJVC0000:        ^`; `~/.dotnet/packs/Microsoft.Android.Sdk.Darwin/37.2.31/tools/Xamarin.Android.Javac.targets(161,5): error XAJVC0000: ./.work/android/corpus-extra/Intercom/work/obj/Debug/net11.0-android/android-arm64/android/src/mono/androidx/paging/AsyncPagedListDiffer_PagedList`; `~/.dotnet/packs/Microsoft.Android.Sdk.Darwin/37.2.31/tools/Xamarin.Android.Javac.targets(161,5): error XAJVC0000: 1 error`
- **Intercom** annotation processor registrations in the 286 downloaded/restored archives: none
- **Intercom** (IntercomSdk) top reasons for members that are not usable: not in the generated code (no reason recorded by the binder; often a member whose type was removed) (244); type removed by the compile fallback: CS0738: '…' does not implement interface member '…'. '…' cannot implement '…' because it does not have (210); companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated (7); type removed by the compile fallback: CS0534: '…' does not implement inherited abstract member '…' (4); skipped by the generator: BG8401: Skipping '…' due to a duplicate nested type name. (Java type: '…') (3)

Android entry points (`scripts/check_android_entry_points.py`, `reference/measurement/android/entry-points-extra.json`): **29/40**, **3/5** libraries complete.

- **MLKit** 0/8: `^com\.google\.mlkit\.vision\.barcode\.BarcodeScanning\.getClient\(` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.barcode\.BarcodeScannerOptions\.Builder\.setBarcodeFormats\(int,int\[\]\)$` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.barcode\.BarcodeScanner\.process\(com\.google\.mlkit\.vision\.common\.InputImage\)$` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.barcode\.common\.Barcode\.getRawValue\(\)$` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.text\.TextRecognition\.getClient\(com\.google\.mlkit\.vision\.text\.TextRecognizerOptionsInterface\)$` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.text\.latin\.TextRecognizerOptions\.DEFAULT_OPTIONS$` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.face\.FaceDetection\.getClient\(com\.google\.mlkit\.vision\.face\.FaceDetectorOptions\)$` (no public declaration matches the pattern); `^com\.google\.mlkit\.vision\.face\.FaceDetectorOptions\.Builder\.setPerformanceMode\(int\)$` (no public declaration matches the pattern)
- **Mapbox** 5/8: `^com\.mapbox\.common\.MapboxOptions\.setAccessToken\(java\.lang\.String\)$` (no public declaration matches the pattern); `com.mapbox.maps.CameraOptions.Builder.center(com.mapbox.geojson.Point)` (dropped: not in the generated code (no reason recorded by the binder; often a member whose type was removed)); `^com\.mapbox\.geojson\.Point\.fromLngLat\(double,double\)$` (no public declaration matches the pattern)

## A: corpus libraries at run time, read-only emulator, made-up keys (`--android-runtime`)

Builds: Mixpanel apk, OkHttp apk, Firebase apk, Coil apk, Facebook apk, Intercom FAILED, RcAmp apk, RcAmpR8 apk.

dev.nbexp.corpus.mixpanel: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK getInstance with a made-up token PASS Com.Mixpanel.Android.Mpmetrics.MixpanelAPI
NBEXP CHECK same instance for the same token PASS 
NBEXP CHECK identify read back PASS distinctId=nbexp-test-user
NBEXP CHECK super properties read back (JSONObject through the binding) PASS {"nbexp_answer":42,"nbexp_name":"binding"}
NBEXP CHECK track an event PASS no exception
NBEXP CHECK timed event: elapsed time computed in Java PASS elapsed=2 s after 2.2 s
NBEXP CHECK Flow of the library: MixpanelEventBridge.events() delivers a tracked event (typed items, loop left early) PASS nbexp_flow_event n=1 after 1 track call(s)
NBEXP CHECK opt out read back PASS hasOptedOutTracking=True
NBEXP DONE 8/8
```

dev.nbexp.corpus.okhttp: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK client builder timeouts read back PASS connect=3000 read=7000
NBEXP CHECK request url parsed in Java PASS host=example.invalid id=7
NBEXP CHECK request header read back PASS X-NbExp=1
NBEXP CHECK media type parsed in Java PASS application/json
NBEXP CHECK request body length computed in Java PASS contentLength=7
NBEXP CHECK OkHttp version PASS VERSION=5.5.1
NBEXP DONE 6/6
```

dev.nbexp.corpus.firebase: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK options read back PASS appId=1:123456789012:android:0123456789abcdef012345 project=nbexp-fake-project
NBEXP CHECK default app initialized from code PASS name=[DEFAULT] project=nbexp-fake-project
NBEXP CHECK named app PASS name=nbexp
NBEXP CHECK analytics instance and event PASS logEvent returned
NBEXP CHECK auth: no signed-in user PASS currentUser=null
NBEXP CHECK auth: language code read back PASS languageCode=pl
NBEXP CHECK messaging: auto-init read back PASS autoInitEnabled=False
NBEXP DONE 7/7
```

dev.nbexp.corpus.coil: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK image loader built PASS Coil3.IImageLoaderInvoker
NBEXP CHECK request data read back PASS Java.Nio.ByteBufferInvoker
NBEXP CHECK suspend execute: decoded image size (Kotlin decoded it) PASS 37x23
NBEXP CHECK suspend execute: cancelled token PASS OperationCanceledException
NBEXP DONE 4/4
```

dev.nbexp.corpus.facebook: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK SDK version (from the library) PASS sdkVersion=19.0.1
NBEXP CHECK initialize with a made-up app id PASS isInitialized=True
NBEXP CHECK application id read back PASS applicationId=1234567890123456
NBEXP CHECK auto log app events read back PASS autoLogAppEventsEnabled=False
NBEXP CHECK app events logger for the app id PASS applicationId=1234567890123456
NBEXP CHECK login manager default audience read back PASS defaultAudience=ONLY_ME
NBEXP CHECK callback manager PASS Com.Facebook.Internal.CallbackManagerImpl
NBEXP DONE 7/7
```

dev.nbexp.corpus.rcamp: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK rc static property PASS frameworkVersion=11.5.0
NBEXP CHECK rc configure (made-up key) PASS isConfigured=True
NBEXP CHECK rc shared instance identity PASS same Java object
NBEXP CHECK rc instance property PASS appUserID prefix=$RCAnonymousID:
NBEXP CHECK rc callback into C# PASS onError code=InvalidCredentialsError message=There was a credentials issue. Check the underlying error for more details.
NBEXP CHECK rc awaitOfferings (@JvmSynthetic suspend) -> Task<Offerings> PASS RevenueCat's error through the Task: PurchasesException code=InvalidCredentialsError (There was a credentials issue. Check the underlying error for more details.)
NBEXP CHECK rc awaitCustomerInfo (@JvmSynthetic suspend) -> Task<CustomerInfo> PASS fetchPolicy=CACHE_ONLY; RevenueCat's error through the Task: PurchasesException code=CustomerInfoError (There was a problem related to the customer info.)
NBEXP CHECK rc awaitStorefrontLocale -> Task<Java.Util.Locale> PASS RevenueCat's error through the Task: PurchasesException code=PurchaseNotAllowedError (The device or user is not allowed to make the purchase.)
NBEXP CHECK rc suspend facade (not synthetic) -> Task<string> PASS RevenueCat's error through the Task: PurchasesException code=PurchaseNotAllowedError (The device or user is not allowed to make the purchase.)
NBEXP CHECK rc @JvmSynthetic suspend, token cancelled before the call PASS TaskCanceledException
NBEXP CHECK rc @JvmSynthetic non-suspend function through the facade PASS asWebPurchaseRedemption(intent)=null
NBEXP CHECK amp configuration PASS apiKey round-trips
NBEXP CHECK amp track + setUserId + flush PASS returned Com.Amplitude.Android.Amplitude
NBEXP CHECK amp suspend Unit: write then read PASS read=42
NBEXP CHECK amp suspend with an object argument PASS contents=1
NBEXP CHECK amp suspend returning String PASS length=112
NBEXP CHECK amp suspend through the interface extension PASS completed
NBEXP CHECK amp suspend returning a library class -> Task<BaseEvent?> PASS nothing intercepted: null
NBEXP CHECK amp 200 suspend calls in parallel PASS last=199
NBEXP CHECK amp user id set through the SDK's own coroutine PASS userId=nb-user-1
NBEXP CHECK defaults: extension function, String default "" (RemoteConfigClientKt.getString(map, key)) PASS missing='' full='' present='v'
NBEXP CHECK defaults: extension function, List default emptyList() PASS list=count 0
NBEXP CHECK defaults: constructor, Boolean default true (NetworkTrackingOptions(captureRules)) PASS ignoreAmplitudeRequests=True ignoreHosts=0 equalsFull=True twoArgs=True/1
NBEXP CHECK defaults: constructor, long default currentTimeMillis() (ClickInfo(x, y)) PASS timestamp within [1796077496772,1796077496772]: True; x=1.5 y=2.5
NBEXP CHECK defaults: instance method, defaults read from the receiver (data class copy) PASS copy()==original: True; copy("w"): userId=w deviceId=d props=1
NBEXP CHECK defaults: constructor with a null default (RevenueCat PurchasesError(code), VirtualCurrency(balance, name, code)) PASS error=UnknownError message=Unknown error. Check the underlying error for more details.; currency=Gems balance=5
NBEXP CHECK suspend after GC PASS read=9
NBEXP DONE 27/27
```

dev.nbexp.corpus.rcampr8: **PASS** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)
```
NBEXP CHECK rc static property PASS frameworkVersion=11.5.0
NBEXP CHECK rc configure (made-up key) PASS isConfigured=True
NBEXP CHECK rc shared instance identity PASS same Java object
NBEXP CHECK rc instance property PASS appUserID prefix=$RCAnonymousID:
NBEXP CHECK rc callback into C# PASS onError code=InvalidCredentialsError message=There was a credentials issue. Check the underlying error for more details.
NBEXP CHECK rc awaitOfferings (@JvmSynthetic suspend) -> Task<Offerings> PASS RevenueCat's error through the Task: PurchasesException code=InvalidCredentialsError (There was a credentials issue. Check the underlying error for more details.)
NBEXP CHECK rc awaitCustomerInfo (@JvmSynthetic suspend) -> Task<CustomerInfo> PASS fetchPolicy=CACHE_ONLY; RevenueCat's error through the Task: PurchasesException code=CustomerInfoError (There was a problem related to the customer info.)
NBEXP CHECK rc awaitStorefrontLocale -> Task<Java.Util.Locale> PASS RevenueCat's error through the Task: PurchasesException code=PurchaseNotAllowedError (The device or user is not allowed to make the purchase.)
NBEXP CHECK rc suspend facade (not synthetic) -> Task<string> PASS RevenueCat's error through the Task: PurchasesException code=PurchaseNotAllowedError (The device or user is not allowed to make the purchase.)
NBEXP CHECK rc @JvmSynthetic suspend, token cancelled before the call PASS TaskCanceledException
NBEXP CHECK rc @JvmSynthetic non-suspend function through the facade PASS asWebPurchaseRedemption(intent)=null
NBEXP CHECK amp configuration PASS apiKey round-trips
NBEXP CHECK amp track + setUserId + flush PASS returned Com.Amplitude.Android.Amplitude
NBEXP CHECK amp suspend Unit: write then read PASS read=42
NBEXP CHECK amp suspend with an object argument PASS contents=1
NBEXP CHECK amp suspend returning String PASS length=112
NBEXP CHECK amp suspend through the interface extension PASS completed
NBEXP CHECK amp suspend returning a library class -> Task<BaseEvent?> PASS nothing intercepted: null
NBEXP CHECK amp 200 suspend calls in parallel PASS last=199
NBEXP CHECK amp user id set through the SDK's own coroutine PASS userId=nb-user-1
NBEXP CHECK defaults: extension function, String default "" (RemoteConfigClientKt.getString(map, key)) PASS missing='' full='' present='v'
NBEXP CHECK defaults: extension function, List default emptyList() PASS list=count 0
NBEXP CHECK defaults: constructor, Boolean default true (NetworkTrackingOptions(captureRules)) PASS ignoreAmplitudeRequests=True ignoreHosts=0 equalsFull=True twoArgs=True/1
NBEXP CHECK defaults: constructor, long default currentTimeMillis() (ClickInfo(x, y)) PASS timestamp within [1796077536659,1796077536660]: True; x=1.5 y=2.5
NBEXP CHECK defaults: instance method, defaults read from the receiver (data class copy) PASS copy()==original: True; copy("w"): userId=w deviceId=d props=1
NBEXP CHECK defaults: constructor with a null default (RevenueCat PurchasesError(code), VirtualCurrency(balance, name, code)) PASS error=UnknownError message=Unknown error. Check the underlying error for more details.; currency=Gems balance=5
NBEXP CHECK suspend after GC PASS read=9
NBEXP DONE 27/27
```

## P5: declared packages that share a dependency (tests/fixtures/SharedDeps)

docs/research/shared-dependencies.md. Logs in `.work/declared/logs/p5-*`.

| Step | Result | Seconds | Cache miss / hit | nbtool processes | Errors |
|---|---|---:|---|---:|---|
| FeatureA + FeatureB (both depend on SharedCore): generated alone, overlap detected, bound in one framework | PASS | 44.3 | 2 / 0 | 47 | – |
| Debug app: the native code is the Debug build (strings of the framework binary) | PASS | – | – / – | – | – |
| SharedDepsApp on the simulator (one SharedCore: state, casts, resource; no duplicate class) | PASS | – | – / – | – | – |
| second build: members and group from the cache, no process started | PASS | 1.6 | 0 / 3 | 0 | – |
| design-time build: references come from the group entry, nothing generated | PASS | 0.4 | – / – | – | – |
| Release app: generated under another key, the framework binary holds only the Release marker | PASS | 64.7 | 2 / 0 | 44 | – |
| Release SharedDepsApp on the simulator (13 checks + native configuration = Release) | PASS | – | – / – | – | – |
| device build (ios-arm64) of the group: one framework, platform IOS, arm64 | PASS | 72.4 | 2 / 0 | 65 | – |
| FeatureA + FeatureB + FeatureD: one group of three | PASS | 35.2 | 1 / 2 | 32 | – |
| SharedDeps3App on the simulator (state and a token shared by three members) | PASS | – | – / – | – | – |
| SharedCore + FeatureA + FeatureB: one group, FeatureA's and FeatureB's bindings reference SharedCore's binding for SCToken | PASS | 32.7 | 1 / 2 | 30 | – |
| SharedTypedApp on the simulator (a SharedCoreBinding.Token from A's binding into B's, one managed type) | PASS | – | – / – | – | – |
| two builds of the same group at once: one generates it, the other takes the entry (waiting on the lock if it was still being built) | PASS | 49.1 | – / – | – | – |
| FeatureA + FeatureC (an embedded copy of SCToken outside the graph): NB1006, build stops before C# compile | PASS | 16.6 | 1 / 1 | 21 | error NB1006: FeatureA (framework NBFeatureA) and FeatureC (framework NBFeatureC) both contain 1 type(s) (objc:SCToken) that are not shared through the SwiftPM graph (for example a vendor binary that embeds the same libr |
| Mantis + KeychainAccess (no shared code): one framework each, no group | PASS | 8.0 | 0 / 2 | 0 | – |
| DeclaredApp on the simulator (no duplicate class) | PASS | – | – / – | – | – |
| every build of this phase used this tree's NativeBinding.Build (extracted under .work/, file for file the package in .work/feed) | PASS | – | – / – | – | – |
- FeatureA + FeatureB (both depend on SharedCore): generated alone, overlap detected, bound in one framework: `{"frameworks": ["NBFeatureA_FeatureB.framework"], "groupMessage": ["NativeBinding: FeatureA, FeatureB link the same code (SharedCore): bound together in one framework NBFeatureA_FeatureB. Report: ./.work/declared/SharedDepsApp/obj/Debug/net11.0-ios/iossimulator-arm64/nativebinding/group-FeatureA_FeatureB/report.json"]}`
- SharedDepsApp on the simulator (one SharedCore: state, casts, resource; no duplicate class): `{"reason": ""}`
- design-time build: references come from the group entry, nothing generated: `{"bindingReferences": ["group-FeatureA_FeatureB-b712e4536bfb4ba65691/lib/FeatureA.Binding.dll", "group-FeatureA_FeatureB-b712e4536bfb4ba65691/lib/FeatureB.Binding.dll"]}`
- Release SharedDepsApp on the simulator (13 checks + native configuration = Release): `{"reason": ""}`
- SharedDeps3App on the simulator (state and a token shared by three members): `{"reason": ""}`
- SharedTypedApp on the simulator (a SharedCoreBinding.Token from A's binding into B's, one managed type): `{"reason": ""}`
- Mantis + KeychainAccess (no shared code): one framework each, no group: `{"frameworks": ["NBKeychainAccess.framework", "NBMantis.framework"]}`
- DeclaredApp on the simulator (no duplicate class): `{"reason": ""}`

SharedDepsApp on the simulator: **PASS**
```
INFO SharedCore image seen by A: /Frameworks/NBFeatureA_FeatureB.framework, by B: /Frameworks/NBFeatureA_FeatureB.framework
INFO resource bundle seen by A: /SharedCore_SharedCore.bundle, by B: /SharedCore_SharedCore.bundle
INFO Token class metadata seen by A: 914b64716efab997, by B: 914b64716efab997
CHECK native code compiled in the configuration that matches the app's PASS expected=NB_SWIFT_DEBUG_BUILD actual=NB_SWIFT_DEBUG_BUILD
CHECK SharedCore code in one image PASS expected=/Frameworks/NBFeatureA_FeatureB.framework actual=/Frameworks/NBFeatureA_FeatureB.framework
CHECK global state shared: Counter.shared after A.bump + B.bump (A B) PASS expected=2 2 actual=2 2
CHECK token from A is an SCToken PASS expected=SCToken actual=SCToken
CHECK C# type of the token from A PASS expected=Foundation.NSObject actual=Foundation.NSObject
CHECK A takes its own token back PASS expected=1 actual=1
CHECK tokens created seen by A and B PASS expected=1 1 actual=1 1
CHECK same Token class metadata in A and B PASS expected=914b64716efab997 actual=914b64716efab997
CHECK B's Swift cast (object is Token) accepts A's token PASS
CHECK A's token passed into B's API PASS expected=t1#1 actual=t1#1
CHECK registry: B registers A's token, A and B count it PASS expected=1 1 actual=1 1
CHECK resource read through A PASS expected=shared-core-resource-v1 actual=shared-core-resource-v1
CHECK resource read through B PASS expected=shared-core-resource-v1 actual=shared-core-resource-v1
CHECK one resource bundle for A and B PASS expected=/SharedCore_SharedCore.bundle actual=/SharedCore_SharedCore.bundle
DONE pass=14 fail=0
```

DeclaredApp on the simulator: **PASS**
```
runtime=.NET 11.0.0 mono=False
CHECK KeychainAccess: missing key gives null without an error PASS
CHECK KeychainAccess: set succeeds PASS
CHECK KeychainAccess: set/get round trip PASS expected=secret-value actual=secret-value
CHECK KeychainAccess: remove PASS
CHECK KeychainAccess: removed key gives null without an error PASS
CHECK Mantis: global factory returns the Swift view controller PASS class=Mantis.CropViewController
CHECK Mantis: crop screen presented PASS
READY
calling Crop() from C#
CHECK Mantis: delegate DidCrop from Swift PASS cropped=900x600
CHECK Mantis: struct box argument in callback PASS cropSize=374x249,33333333333334
DONE pass=9 fail=0
```

## Top skip reasons per library

- **ToyLib**: parent type skipped: generic type (2); parent type skipped: protocol with associated type (1)
- **Rules**: optional requirement: unsafe pointer (1); parent type skipped: generic type (1); protocol extension member (no rule) (1)
- **ObjcKit**: parent type skipped: generic type (3); closure returning an array of strings (no rule in bgen trampolines) (1); instantiation OKBox<Foundation.NSString>: generic class with a superclass (no rule) (1)
- **BinKit**: parent type skipped: declared in a header, implemented in no binary the products link (2)
- **KeychainAccess**: member of an error type (no rule) (4); nested collection (2); C typedef Security.SecAccessControl (1); generic method (1); tuple (1)
- **Mixpanel**: type from unwrapped module Foundation (1)
- **Amplitude**: generic method (8); parent type skipped: protocol with associated type (5); uses skipped type (protocol with associated type) (5); Result outside a completion handler (3); parent type skipped: generic type (2); type from unwrapped module Network (2); C enum NSURLSessionTaskState not in Microsoft.iOS (1); checked collection parameter of a non-throwing async function (no rule) (1)
- **Auth0**: member of an error type (no rule) (84); parent type skipped: generic type (15); generic type (12); Combine / AsyncSequence type (11); parent type skipped: protocol with associated type (8); protocol extension member (no rule) (6); closure taking a closure (4); optional AuthenticationMethodType (not an object type) (2)
- **Alamofire**: parent type skipped: generic type (78); generic method (47); static member of a protocol (no rule) (33); member of an error type (no rule) (28); Result outside a completion handler (20); parameter type AFError cannot be converted into the library type (18); parent type skipped: protocol with associated type (17); protocol extension member (no rule) (10)
- **Nuke**: protocol extension member (no rule) (31); parent type skipped: generic type (10); Combine / AsyncSequence type (5); SwiftUI type (3); closure with a protocol-typed parameter or result (no rule in bgen trampolines) (3); tuple (3); Result outside a completion handler (2); async property (2)
- **Kingfisher**: parent type skipped: protocol with associated type (30); parent type skipped: generic type (26); protocol extension member (no rule) (14); member of a SwiftUI view (no rule: only its initializers are bound, as hosting controllers) (12); member of an error type (no rule) (6); tuple (6); C enum NSURLSessionResponseDisposition not in Microsoft.iOS (3); nested optional (3)
- **Mantis**: protocol extension member (no rule) (35); member of a SwiftUI view (no rule: only its initializers are bound, as hosting controllers) (11); SwiftUI type (1); generic method (1); metatype (1)
- **FloatingPanel**: parent type skipped: protocol with associated type (5); caseless enum FloatingPanelDefaultCoordinator.Event used as a value (2); generic method (2); C typedef QuartzCore.CALayerCornerCurve (1); dictionary key FloatingPanelState (1); optional requirement: unsafe pointer (1); type from unwrapped module UIKit (1)
- **WhatsNewKit**: SwiftUI type (11); protocol composition (4); generic method (2); protocol extension member (no rule) (2); nested collection (1); parent type skipped: SwiftUI type (…) (1); set of WhatsNew.Version (1); type from unwrapped module Foundation (1)
- **Lottie**: parent type skipped: generic type (41); member of a SwiftUI view (no rule: only its initializers are bound, as hosting controllers) (11); C typedef QuartzCore.CALayerContentsGravity (6); metatype (6); generic enum (no rule) (5); optional CGPoint (not an object type) (4); C typedef CoreGraphics.CGImage (3); Result outside a completion handler (3)
- **RevenueCat**: parent type skipped: requirement getStorefront(): async requirement (no rule) (83); async closure without throws (no rule: a failure could not be reported) (10); optional RefundRequestStatus (not an object type) (9); type from unwrapped module StoreKit (7); tuple (6); type from unwrapped module Swift (5); SwiftUI type (4); generic method (3)
- **Stripe**: async closure without throws (no rule: a failure could not be reported) (5); parent type skipped: generic type (4); tuple (4); array of STPCardBrand (3); nested optional (3); parent type skipped: requirement rootObjectName(): static requirement (no rule) (3); C typedef PassKit.PKPaymentNetwork (2); array of STPPaymentMethodType (2)
- **Adyen**: array of ShopperInteraction (11); protocol extension member (no rule) (11); generic method (5); type from unwrapped module AdyenCard (5); type from unwrapped module AdyenNetworking (5); optional CardFundingSource (not an object type) (4); parent type skipped: generic type (4); type from unwrapped module AdyenActions (4)
- **StreamChat**: metatype (174); parent type skipped: generic type (138); generic enum (no rule) (62); Combine / AsyncSequence type (56); protocol extension member (no rule) (35); generic method (32); instance member of a class with a generic ancestor (no rule) (30); parent type skipped: protocol with associated type (30)
