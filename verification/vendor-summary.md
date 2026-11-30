# Vendor SDK apps

Run 2026-11-30T14:13:48: `scripts/verify_vendor.py`. Apps in `tests/declared/vendor`, each declaring its SDK with `NativeBindingSwiftPackage`; made-up keys only. Toolchain: Xcode 27.2 Build version 27B52 (Apple Swift version 6.4.2 (swiftlang-6.4.2.1.9 clang-2100.4.1.1)), dotnet 11.0.100, simulator FA8FF5FF-7ECF-4CC6-89B2-C00D32140FEC (iPhone 17, com.apple.CoreSimulator.SimRuntime.iOS-27-2).

| App | Built | Launched | Checks | Findings (category: distinct messages) | Build s | Run s |
|---|---|---|---:|---|---:|---:|
| GoogleMapsApp | yes | yes | 25/25 | objcException: 3 | 42.9 | 68.2 |
| AppsFlyerApp | yes | yes | 17/17 | keyOrConfig: 1 | 64.1 | 19.4 |
| OneSignalApp | yes | yes | 16/16 | keyOrConfig: 9 | 58.8 | 19.1 |
| FirebaseApp | yes | yes | 23/23 | keyOrConfig: 9 | 97.8 | 19.1 |
| FirebaseSplitApp | yes | yes | 8/8 | keyOrConfig: 6 | 379.6 | 18.3 |
| MultiSdkApp | yes | yes | 15/15 | keyOrConfig: 6, objcException: 3 | 9.4 | 19.6 |
| GoogleSignInApp | yes | yes | 17/17 | keyOrConfig: 6 | 103.8 | 18.3 |
| FacebookApp | yes | yes | 17/17 | – | 110.9 | 18.3 |
| MapboxApp | yes | yes | 13/13 | keyOrConfig: 2 | 159.1 | 20.3 |
| IntercomApp | yes | yes | 14/14 | missingResource: 1 | 28.2 | 19.0 |

## Findings by category (first messages)

- GoogleMapsApp / objcException: `2026-11-30 13:53:46.009 GoogleMapsApp[37589:3427980] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- GoogleMapsApp / objcException: `2026-11-30 13:53:46.015 GoogleMapsApp[37589:3427991] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- GoogleMapsApp / objcException: `(CoreFoundation) *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- AppsFlyerApp / keyOrConfig: `Error Domain=com.appsflyer.sdk.gcd Code=0 "App ID is incorrect" UserInfo={NSLocalizedDescription=App ID is incorrect}`
- OneSignalApp / keyOrConfig: `2026-11-30 13:56:26.566 OneSignalApp[39041:3438662] VERBOSE: setAppId called with appId: 00000000-0000-4000-8000-000000000b01!`
- OneSignalApp / keyOrConfig: `2026-11-30 13:56:26.570 OneSignalApp[39041:3438662] VERBOSE: launchOptions is set and appId of 00000000-0000-4000-8000-000000000b01 is set, initializing OneSignal...`
- OneSignalApp / keyOrConfig: `2026-11-30 13:56:26.705 OneSignalApp[39041:3438784] DEBUG: FeatureFlagsBackendService.fetchRemoteFeatureFlags(appId=00000000-0000-4000-8000-000000000b01)`
- FirebaseApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- FirebaseApp / keyOrConfig: `[com.google.firebase:[FirebaseInstallations]] 13.2.0 - [FirebaseInstallations][I-FIS001001] Sending request: <NSMutableURLRequest: 0x…> { URL: https://firebaseinstallations.googleapis.com/v1/projects/`
- FirebaseApp / keyOrConfig: `"X-Goog-Api-Key" = AIzaSyNBexp0000FakeFirebaseKey000000000;`
- FirebaseSplitApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- FirebaseSplitApp / keyOrConfig: `- HTTP status code: 400`
- FirebaseSplitApp / keyOrConfig: `"message": "API key not valid. Please pass a valid API key.",`
- MultiSdkApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- MultiSdkApp / keyOrConfig: `- HTTP status code: 400`
- MultiSdkApp / keyOrConfig: `"message": "API key not valid. Please pass a valid API key.",`
- MultiSdkApp / objcException: `2026-11-30 14:05:30.786 MultiSdkApp[49147:3483463] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- MultiSdkApp / objcException: `2026-11-30 14:05:30.791 MultiSdkApp[49147:3483488] *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- MultiSdkApp / objcException: `(CoreFoundation) *** -[NSMutableArray addObjectsFromArray:]: array argument is not an NSArray`
- GoogleSignInApp / keyOrConfig: `Request       : GoogleService-Info type: plist`
- GoogleSignInApp / keyOrConfig: `- HTTP status code: 400`
- GoogleSignInApp / keyOrConfig: `"message": "API key not valid. Please pass a valid API key.",`
- MapboxApp / keyOrConfig: `[com.mapbox:maps-core] [Warning, maps-core]: Errored response from network for mapbox://styles/mapbox/streets-v12: HTTP status code 401. Not Authorized - Invalid Token(6)`
- MapboxApp / keyOrConfig: `[com.mapbox:maps-core/style] [Warning, maps-core/style]: Failed to load style 'mapbox://styles/mapbox/streets-v12': HTTP status code 401. Not Authorized - Invalid Token`
- IntercomApp / missingResource: `[com.intercom.framework:Intercom] Camera input has been disabled because NSCameraUsageDescription is missing from your Info.plist. More information is available here: https://developers.intercom.com/i`

