# Vendor SDK apps

Run 2026-11-30T23:47:09: `scripts/verify_vendor.py`. Apps in `tests/declared/vendor`, each declaring its SDK with `NativeBindingSwiftPackage`; made-up keys only. Toolchain: Xcode 27.2 Build version 27B52 (Apple Swift version 6.4.2 (swiftlang-6.4.2.1.9 clang-2100.4.1.1)), dotnet 11.0.100, simulator FA8FF5FF-7ECF-4CC6-89B2-C00D32140FEC (iPhone 17, com.apple.CoreSimulator.SimRuntime.iOS-27-2).

| App | Built | Launched | Checks | Findings (category: distinct messages) | Build s | Run s |
|---|---|---|---:|---|---:|---:|
| GoogleMapsApp | yes | yes | 25/25 | objcException: 3 | 43.9 | 81.2 |
| AppsFlyerApp | yes | yes | 17/17 | keyOrConfig: 1 | 45.1 | 20.3 |
| OneSignalApp | yes | yes | 16/16 | keyOrConfig: 9 | 63.1 | 20.3 |
| FirebaseApp | yes | yes | 23/23 | keyOrConfig: 9 | 100.7 | 20.3 |
| FirebaseSplitApp | yes | yes | 8/8 | keyOrConfig: 6 | 362.3 | 19.3 |
| MultiSdkApp | yes | yes | 15/15 | keyOrConfig: 6, objcException: 3 | 8.5 | 19.3 |
| GoogleSignInApp | yes | yes | 17/17 | keyOrConfig: 6 | 92.3 | 19.3 |
| FacebookApp | yes | yes | 17/17 | – | 109.2 | 19.3 |
| MapboxApp | yes | yes | 13/13 | keyOrConfig: 2 | 154.2 | 20.4 |
| IntercomApp | yes | yes | 14/14 | missingResource: 1 | 30.4 | 20.6 |

## Findings by category (first messages)

- GoogleMapsApp / objcException: `2026-11-30 23:27:47.421 GoogleMapsApp[91454:4660251] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- GoogleMapsApp / objcException: `2026-11-30 23:27:47.430 GoogleMapsApp[91454:4660175] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- GoogleMapsApp / objcException: `(CoreFoundation) *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- AppsFlyerApp / keyOrConfig: `Error Domain=com.appsflyer.sdk.gcd Code=0 "App ID is incorrect" UserInfo={NSLocalizedDescription=App ID is incorrect}`
- OneSignalApp / keyOrConfig: `2026-11-30 23:30:14.091 OneSignalApp[92847:4670445] VERBOSE: setAppId called with appId: 00000000-0000-4000-8000-000000000b01!`
- OneSignalApp / keyOrConfig: `2026-11-30 23:30:14.097 OneSignalApp[92847:4670445] VERBOSE: launchOptions is set and appId of 00000000-0000-4000-8000-000000000b01 is set, initializing OneSignal...`
- OneSignalApp / keyOrConfig: `2026-11-30 23:30:14.248 OneSignalApp[92847:4670555] DEBUG: FeatureFlagsBackendService.fetchRemoteFeatureFlags(appId=00000000-0000-4000-8000-000000000b01)`
- FirebaseApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- FirebaseApp / keyOrConfig: `[com.google.firebase:[FirebaseInstallations]] 13.2.0 - [FirebaseInstallations][I-FIS001001] Sending request: <NSMutableURLRequest: 0x…> { URL: https://firebaseinstallations.googleapis.com/v1/projects/`
- FirebaseApp / keyOrConfig: `"X-Goog-Api-Key" = AIzaSyNBexp0000FakeFirebaseKey000000000;`
- FirebaseSplitApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- FirebaseSplitApp / keyOrConfig: `- HTTP status code: 400`
- FirebaseSplitApp / keyOrConfig: `"message": "API key not valid. Please pass a valid API key.",`
- MultiSdkApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- MultiSdkApp / keyOrConfig: `- HTTP status code: 400`
- MultiSdkApp / keyOrConfig: `"message": "API key not valid. Please pass a valid API key.",`
- MultiSdkApp / objcException: `2026-11-30 23:39:05.318 MultiSdkApp[3387:4710456] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- MultiSdkApp / objcException: `2026-11-30 23:39:05.325 MultiSdkApp[3387:4710474] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- MultiSdkApp / objcException: `(CoreFoundation) *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- GoogleSignInApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- GoogleSignInApp / keyOrConfig: `- HTTP status code: 400`
- GoogleSignInApp / keyOrConfig: `"message": "API key not valid. Please pass a valid API key.",`
- MapboxApp / keyOrConfig: `[com.mapbox:maps-core] [Warning, maps-core]: Errored response from network for mapbox://styles/mapbox/streets-v12: HTTP status code 401. Not Authorized - Invalid Token(6)`
- MapboxApp / keyOrConfig: `[com.mapbox:maps-core/style] [Warning, maps-core/style]: Failed to load style 'mapbox://styles/mapbox/streets-v12': HTTP status code 401. Not Authorized - Invalid Token`
- IntercomApp / missingResource: `[com.intercom.framework:Intercom] Camera input has been disabled because NSCameraUsageDescription is missing from your Info.plist. More information is available here: https://developers.intercom.com/i`

