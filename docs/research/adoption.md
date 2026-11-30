# What it takes to become the most used native-binding tool for .NET MAUI

Research date: 2026-11-27. Everything below was looked up on that day from public sources (GitHub API, nuget.org
search/registration API, Stack Exchange API, Microsoft Learn, DEV Community, vendor repositories). Numbers are quoted
as the source gave them on that day.

Conventions:

- **[src]** a link follows or is in the same sentence. Primary sources (the repo, the issue, the package page) are preferred.
- **[inf]** my inference from the cited numbers; it is not a statement of any source.
- **[unverified]** I looked and could not confirm it, or did not look. Nothing marked this way is relied on in the ranked backlog.
- NuGet "total downloads" are lifetime counts and include transitive restores and CI restores; they measure reach, not the number of
  developers. A package that is a dependency of a popular plugin (for example `Xamarin.Firebase.iOS.Core` under
  `Plugin.Firebase`) is inflated by that. [inf]
- GitHub issue counts are `gh api search/issues` hits for `repo:<r> <term> in:title,body is:issue` (open and closed, all time),
  run 2026-11-27. They overcount (a word in passing) and undercount (people ask on Microsoft Q&A, Stack Overflow, Reddit, Discord instead).
  Raw tables: `docs/research/nuget-snapshot-2026-11-27.tsv`, `docs/research/github-issue-counts-2026-11-27.tsv`.
- I did not put the repository path or any personal detail into any query. I did not read Reddit directly (one search returned a
  Reddit mirror; I cite it only as a pointer). Conference talks: I found the dotnetconf session list entry only (see section 1.10).

---

## 0. The ten findings that matter most

1. **The iOS binding supply is broken in exactly the place the tool targets.** Microsoft's `Xamarin.Firebase.iOS.*`, `Xamarin.Google.iOS.*`
   (Maps, SignIn, MobileAds) and `Xamarin.Facebook.iOS` are frozen at native SDK versions from 2022 (Firebase 8.10 vs native
   13.2.0 today) and have millions of lifetime downloads; Microsoft said in public it will not maintain them
   ([maui discussion #20359](https://github.com/dotnet/maui/discussions/20359),
   [NuGet](https://www.nuget.org/packages/Xamarin.Firebase.iOS.Core)). A single volunteer
   ([AdamEssenmacher/GoogleApisForiOSComponents](https://github.com/AdamEssenmacher/GoogleApisForiOSComponents), 114 stars) now carries
   the Firebase/Google/ML Kit iOS bindings by hand, one major version behind (12.19.3 vs 13.2.0) and says its 12.6+ line is being
   modernised with Codex because maintenance is hard to sustain.
2. **On Android the big Google/AndroidX/Firebase/ML Kit/Maps supply is healthy and current** (dotnet/android-libraries generates about 717
   artifacts and published Firebase and Maps updates on 2026-11-19). The Android gap is *third-party* Maven libraries (RevenueCat Android
   7.0.1.3 from 2023 vs 11.5.0; Facebook Android 11.2.0.1 from 2021 vs 19.0.1; Intercom 10.6.3.5 from 2023 vs 19.0.0; Mapbox stable 10.11.1.1
   from 2023 vs 11.35.3), Kotlin-only API shapes (suspend, companion, default args, value classes, Compose), and transitive-dependency hell
   (R8 "defined multiple times", XA4241/XA4242). A generator that only wraps what Microsoft already ships adds little there.
3. **Microsoft's own answer for a hand-built route is Native Library Interop (slim bindings), and it is visibly under-served**:
   `CommunityToolkit/Maui.NativeLibraryInterop` has 250 stars, last commit 2025-03-20, 22 open issues titled "doesn't work with .NET 10",
   "Is it a reliable solution?", "Facebook iOS Bindings are outdated", "poorly documented"
   ([issues](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues)). Its flow still requires writing Swift/Java by hand, running
   Objective Sharpie by hand and copying `ApiDefinition.cs` by hand
   ([Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/maui/native-library-interop/get-started)).
4. **Both first-party .NET 12 proposals explicitly exclude binding generation.** macios#26463 and android#12495 (both by a .NET MAUI
   engineering manager at Microsoft, opened 2026-08-24, milestone ".NET 12", one to three comments, label `nice-to-have` on the Android one)
   list "Automatically generating managed binding APIs" as a non-goal ([macios#26463](https://github.com/dotnet/macios/issues/26463),
   [android#12495](https://github.com/dotnet/android/issues/12495)). They only resolve and ship native payloads. The overlap with this tool is the
   *declaration and resolution* half, not the *generation* half.
5. **The first-party work that does overlap the generation half is on the Android generator and it is landing now, for `net12.0-android`:**
   Kotlin default-argument overloads merged 2026-11-26 ([PR #13582](https://github.com/dotnet/android/pull/13582)), Kotlin value-class marshalling
   merged 2026-11-23 ([PR #13581](https://github.com/dotnet/android/pull/13581)); suspend-to-`Task` ([#13583](https://github.com/dotnet/android/pull/13583)),
   extension methods ([#13671](https://github.com/dotnet/android/issues/13671)) and value-class members ([#13667](https://github.com/dotnet/android/issues/13667))
   are open. These are exactly the Kotlin shapes `docs/design-android.md` plans to cover with a generated Java facade. Expect the generator itself to
   close part of that gap by .NET 12 (about November 2027 on the annual cadence [inf]).
6. **The Swift side has a credible community competitor, and it is young but moving fast:** `justinwojo/swift-dotnet-bindings` (101 stars,
   created 2026-01-28, 32 releases, last release 2026-10-28, MIT) generates bindings from an xcframework, and says it has been validated against
   51 libraries; its packages have thousands of downloads, not hundreds of thousands
   ([repo](https://github.com/justinwojo/swift-dotnet-bindings), [DEV post](https://dev.to/wojo/swift-net-bindings-the-objective-sharpie-replacement-for-net-maui-and-ios-88f),
   [NuGet](https://www.nuget.org/packages/SwiftBindings.Sdk)). Its input is a compiled xcframework (SPM resolution is out of scope), so the
   "declare a Swift package in the csproj" step is *not* covered by it. That step is this tool's clearest differentiator. [inf]
7. **Objective Sharpie is not dead, contrary to the common claim.** `Sharpie.Bind.Tool` 27.2.0.39 was published 2026-11-10
   ([NuGet](https://www.nuget.org/packages/Sharpie.Bind.Tool)), the same week as the Xcode 27.2 iOS workload
   ([macios releases](https://github.com/dotnet/macios/releases)). The "unmaintained" claim comes from competitors' marketing
   ([DEV post](https://dev.to/wojo/swift-net-bindings-the-objective-sharpie-replacement-for-net-maui-and-ios-88f)). Sharpie remains an Objective-C-header tool; it does
   not read Swift.
8. **Installation friction and trust, not feature count, decide adoption here.** The tools that spread (Plugin.Firebase ~1.6M downloads on its Core
   package, CommunityToolkit.Maui ~11M, SkiaSharp ~399M) are `PackageReference`-only, have a docs site or README with a one-page setup, ship
   sample apps and are maintained or endorsed visibly. The ones that stalled (Native Library Interop, runtimelab swift-bindings, the Xamarin
   components repos) required a template clone and a manual per-library project or were research branches. [inf, from the cited stats]
9. **The things that actually break users' day are build-environment problems that a generator must not make worse:** Xcode/workload
   mismatch ("This version of .NET for iOS requires Xcode X"), Windows long paths and hanging builds with xcframework NuGets
   (Plugin.Firebase 4.0 notes), Pair-to-Mac not handling xcframework NuGets in some builds ([xamarin-macios#19173](https://github.com/xamarin/xamarin-macios/issues/19173)),
   privacy-manifest rejections (ITMS-91061) traced to old Firebase bindings. A tool that needs `xcodebuild` and Swift at app-build time inherits the
   first two and must say clearly what it needs on a Windows + Pair-to-Mac or Linux CI setup.
10. **Which libraries convince people is fairly clear:** Firebase (Core, Analytics, Messaging, Auth, Crashlytics, Firestore, Remote Config) on iOS;
    Google Maps and Google Sign-In on iOS; ML Kit barcode/text; Facebook; Lottie; RevenueCat; Mapbox; Stripe; Intercom. Firebase plus one Objective-C
    binary SDK (Google Maps) plus one Swift-only SDK with a UI (Lottie or RevenueCat) working end to end on the declared-in-csproj path would
    cover the bulk of demand signals. Details in sections 2 and 5.

---

## 1. Pain points

How I ranked "how common": number of independent public threads I could find (GitHub issues, Microsoft Q&A, Stack Overflow), whether Microsoft
engineers acknowledged it, and whether a maintained plugin/tool exists because of it. No survey of .NET MAUI developers about native bindings
exists that I could find (a search for 2025/2026 surveys returned nothing usable); the 2022 Visual Studio Magazine piece is general complaints, not bindings
([article](https://visualstudiomagazine.com/articles/2022/09/29/net-maui-complaints.aspx)). So everything below is inferred from threads, not measured prevalence.

Orientation numbers (Stack Exchange API, `tagged=maui`, 2026-11-27): 8,682 questions with the `maui` tag; 66 match "binding library", 61 "firebase",
38 "google maps", 33 "google sign in", 78 "barcode", 92 "push notification", 9 "stripe", 8 "lottie", 3 "mapbox", 3 "mlkit", 0 "appsflyer"
([API](https://api.stackexchange.com/2.3/search/advanced?q=binding%20library&tagged=maui&site=stackoverflow&filter=total)). The `objective-sharpie` tag has 79 questions in total.
[inf: the Stack Overflow volume is small relative to Microsoft Q&A and GitHub, where this audience asks.]

### 1.1 Swift-only libraries and Objective-C-only tooling (very common, structural)

- Objective Sharpie reads Objective-C headers; for Swift you must first write an `@objc` wrapper by hand
  ([Microsoft Learn, Native Library Interop get-started](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/maui/native-library-interop/get-started)).
- Microsoft Q&A threads: ["How to create an iOS binding library for .NET MAUI"](https://learn.microsoft.com/en-us/answers/questions/1061273/how-to-create-an-ios-binding-library-for-net-maui),
  ["ios binding library in maui"](https://learn.microsoft.com/en-us/answers/questions/5830091/ios-binding-library-in-maui),
  ["Xamarin iOS binding with Swift framework fails on build"](https://learn.microsoft.com/en-us/answers/questions/691211/xamarin-ios-binding-with-swift-framework-fails-on).
- NLI issue ["Does sharpie work with swift APIs without @objc?"](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/94); macios
  ["Migrating Xamarin.iOS swift binding library to MAUI not working"](https://github.com/dotnet/macios/issues/22945).
- Swift-only first-party frameworks are asked for too (StoreKit 2, SwiftUI, ActivityKit: [macios#6235](https://github.com/dotnet/macios/issues/6235) 46 reactions, open since 2019;
  [macios#17038](https://github.com/dotnet/macios/issues/17038)). [src]
- Why common: the number of libraries that are Swift-only or Swift-first keeps growing, and every Swift library needs the wrapper step. [inf]

### 1.2 Dependency chains, especially on Android (very common)

- Microsoft's own page says resolving dependency chains, "particularly on Android", may take effort similar to traditional bindings
  ([NLI overview](https://learn.microsoft.com/dotnet/communitytoolkit/maui/native-library-interop)).
- AndroidMavenLibrary downloads one artifact only and does not add its dependencies
  ([Learn](https://learn.microsoft.com/dotnet/android/binding-libs/advanced-concepts/android-maven-library)); the Gradle-based proposal says NLI
  makes users repeat the Gradle dependencies by hand as `AndroidMavenLibrary` and `PackageReference` and "nothing guarantees that the selected
  AndroidX, Kotlin, Material, or vendor SDK versions match" ([android#12495](https://github.com/dotnet/android/issues/12495)).
- NLI issues: [#92 "How to include Android binding dependencies and avoid ClassNotFoundExceptions"](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/92),
  [#106 "Android dependencies"](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/106), [#77](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/77).
- android-libraries: ["Type XYZ is defined multiple times"](https://github.com/dotnet/android-libraries/issues/764) (20 reactions, 16 comments),
  [#1341](https://github.com/dotnet/android-libraries/issues/1341), [#717](https://github.com/dotnet/android-libraries/issues/717), [#1332 Play Age Signals R8 duplicate classes](https://github.com/dotnet/android-libraries/issues/1332).
- The repository's own measurement (`reference/measurement/android/README.md`) found 16 libraries needing 2 to 91 extra lines to get an `AndroidMavenLibrary` build past verification, and 0 members bound for several. [src: repo]
- Why common: every Android SDK has a closure of 20 to 138 modules; the closure interacts with MAUI's own pinned AndroidX. [inf, from the repo measurement]

### 1.3 Kotlin-only API shapes (common on Android, being fixed first-party)

- Open or recent: [android-libraries#1456 "Project Kotlin suspend APIs as Task<T>"](https://github.com/dotnet/android-libraries/issues/1456),
  [#1467 companion field not surfaced](https://github.com/dotnet/android-libraries/issues/1467), Compose wrappers empty
  ([#1443](https://github.com/dotnet/android-libraries/issues/1443), [#1444](https://github.com/dotnet/android-libraries/issues/1444),
  ["Stop stripping the whole package"](https://github.com/dotnet/android-libraries/issues/1415)), value-class mangling
  ([#1470](https://github.com/dotnet/android-libraries/issues/1470), [#1497](https://github.com/dotnet/android-libraries/issues/1497)).
- dotnet/android has 31 issues with "kotlin" in the title. Active generator work is described in finding 5.
- Why it matters: modern SDKs (Stripe, RevenueCat, StreamChat, Amplitude in our measurement) use suspend/Flow/Compose; these bind but are "not usable
  from C# without writing a Continuation by hand" (`docs/design-android.md` 1.2, measured).

### 1.4 Version lag of community bindings (very common, the main reason people seek alternatives)

| Binding | Binding version (published) | Native today | Source |
|---|---|---|---|
| Xamarin.Firebase.iOS.Core and family | 8.10.0.3 (2022-11-06) | firebase-ios-sdk 13.2.0 (2026-11-13) | [NuGet](https://www.nuget.org/packages/Xamarin.Firebase.iOS.Core), [release](https://github.com/firebase/firebase-ios-sdk/releases) |
| AdamE.Firebase.iOS.Core | 12.19.3 (2026-11-04) | 13.2.0 | [NuGet](https://www.nuget.org/packages/AdamE.Firebase.iOS.Core) |
| Xamarin.Google.iOS.Maps | 6.0.1.1 (2022-05-23) | ios-maps-sdk 11.4.0 (2026-11-19) | [NuGet](https://www.nuget.org/packages/Xamarin.Google.iOS.Maps), [release](https://github.com/googlemaps/ios-maps-sdk/releases) |
| Xamarin.Google.iOS.SignIn | 5.0.2.4 (2022-11-06) | GoogleSignIn-iOS 10.1.0 (2026-10-23) | [NuGet](https://www.nuget.org/packages/Xamarin.Google.iOS.SignIn), [release](https://github.com/google/GoogleSignIn-iOS/releases) |
| Xamarin.Facebook.iOS / .Android | 12.2.0.1 (2022-05-23) / 11.2.0.1 (2021-10-19) | facebook-ios-sdk v19.0.1 (2026-11-02) | [NuGet iOS](https://www.nuget.org/packages/Xamarin.Facebook.iOS), [NuGet Android](https://www.nuget.org/packages/Xamarin.Facebook.Android) |
| Com.Airbnb.iOS.Lottie | 2.5.13 (2020-12-04) | lottie-ios 4.6.1 per `releases/latest` (2026-06-13) | [NuGet](https://www.nuget.org/packages/Com.Airbnb.iOS.Lottie) |
| Xamarin.RevenueCat.iOS / .Android | 4.39.0.9 (2024-04-17) / 7.0.1.3 (2023-11-09) | purchases-ios 5.105.0 / purchases-android 11.5.0 (2026-11-26/27) | [NuGet](https://www.nuget.org/packages/Xamarin.RevenueCat.iOS) |
| Intercom.Xamarin.iOS / .Android | 7.1.2 (2020-08-24) / 10.6.3.5 (2023-01-09) | intercom-ios 19.13.0 / intercom-android 19.0.0 | [NuGet](https://www.nuget.org/packages/Intercom.Xamarin.iOS) |
| Mapbox: Naxam.Mapbox.iOS / Mapbox.Maui stable | 5.4.0 (2019-09-30) / 10.11.1.1 (2023-07-20); prerelease 11.15.2-ndk27 (2025-10-14) | mapbox-maps-ios 11.36.0, android 11.35.3 | [NuGet](https://www.nuget.org/packages/Mapbox.Maui) |
| Stripe (community iOS) | 23.27.6 (2024-07-05) | stripe-ios 26.16.1 (2026-11-09) | [NuGet](https://www.nuget.org/packages/StripePayments.iOS) |
| Adjust (vendor) | Adjust.Maui.Sdk 5.5.0 (2026-01-15) | ios_sdk 5.8.2 / android_sdk 5.8.1 | [NuGet](https://www.nuget.org/packages/Adjust.Maui.Sdk) |
| OneSignal (vendor) | OneSignalSDK.DotNet 6.4.3 (2026-11-07) | OneSignal-XCFramework 5.8.1, Android 5.11.0 | [NuGet](https://www.nuget.org/packages/OneSignalSDK.DotNet) (version schemes differ; not directly comparable) |

Notes: "native today" values are GitHub `releases/latest` on 2026-11-27 and may skip tags; version numbers of vendor plugins (OneSignal, AppsFlyer,
Sentry) follow the plugin, not the native SDK, so I do not claim a lag for them. Examples of well-kept: Microsoft's Android set (Firebase, Maps, ML Kit,
OkHttp, Glide) and vendors that ship their own .NET package (OneSignal, AppsFlyer, Adjust, Sentry, Branch, Airship). [src: the NuGet pages]

- Public acknowledgement: the accepted answer in [maui discussion #20359](https://github.com/dotnet/maui/discussions/20359) (opened 2024-02-05, 22 comments, 94 replies)
  says Microsoft will no longer maintain the Xamarin.Firebase.iOS and Xamarin.Google.iOS packages; people ask for official bindings, say they moved to Flutter,
  or point to a fork.
- Plugin ecosystems moved: `Plugin.Firebase` 3.0 switched from the Microsoft packages to the AdamE fork
  ([README](https://github.com/TobiasBuchholz/Plugin.Firebase), [NuGet](https://www.nuget.org/packages/Plugin.Firebase)).
- NLI [#103 "Facebook iOS Bindings are outdated"](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/103) and [#96 dyld "FBSDKCoreKit_Basics" not loaded after upgrade](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/96) (20 comments).

### 1.5 Xcode / SDK upgrades breaking things (common; seasonal, spikes every September)

- Each .NET for iOS workload requires one Xcode: "This version of .NET for iOS … requires Xcode X"
  ([Q&A](https://learn.microsoft.com/en-us/answers/questions/5557457/this-version-of-net-for-ios-18-5-9219-requires-xco),
  [maui#34295](https://github.com/dotnet/maui/issues/34295), [actions/runner-images#13453](https://github.com/actions/runner-images/issues/13453)). Microsoft's support policy
  and per-release Xcode requirement are in the [macios releases](https://github.com/dotnet/macios/releases) (2026-11-10: `dotnet-11.0.1xx-xcode27.2` and `dotnet-10.0.1xx-xcode27.2`).
- Large "Xcode N support" meta issues: [#12778 Xcode 13](https://github.com/dotnet/macios/issues/12778) (156 comments), [#15954 Xcode 14](https://github.com/dotnet/macios/issues/15954), [#20802 Xcode 16](https://github.com/dotnet/macios/issues/20802) (151 comments). 54 macios bug issues have "xcode" in the title.
- For a tool that compiles Swift at app-build time: Swift/Xcode changes are a recurring breakage vector in both directions (workload vs Xcode, and library vs Swift toolchain). [inf]

### 1.6 Privacy manifests and App Store rejections (common for Firebase-era SDKs, one-time wave)

- Apple's requirement and Microsoft's guidance: [Learn: privacy manifest](https://learn.microsoft.com/dotnet/maui/ios/privacy-manifest) (third-party SDKs must ship their own).
- The abandoned Firebase bindings (8.10) predate manifests; the community fork documents the 10.24+ requirement
  ([GoogleApisForiOSComponents README](https://github.com/AdamEssenmacher/GoogleApisForiOSComponents)); rejections ITMS-91061 for FBLPromises/GoogleDataTransport
  ([Pushwoosh help](https://help.pushwoosh.com/hc/en-us/articles/32606465712797-Why-is-my-MAUI-NET-iOS-app-being-rejected-by-Apple-for-a-Missing-privacy-manifest-ITMS-91061-related-to-FBLPromises-or-GoogleDataTransport)),
  Apple forum threads ([774880](https://developer.apple.com/forums/thread/774880)).
- 6 macios issues mention "privacy manifest" in title or body (GitHub search, 2026-11-27). [src]
- Relevance: a generator that *carries the vendor's own `PrivacyInfo.xcprivacy` into the app* (the repo's README says it does for SwiftPM resource bundles) answers this
  directly, and it is demonstrable. [inf]

### 1.7 Build time and hangs (common, anecdotal)

- Plugin.Firebase 4.0 notes: "hanging builds caused by XamarinBuildDownload and long path issues affecting iOS NuGet packages have been mitigated, if not
  completely resolved" ([README](https://github.com/TobiasBuchholz/Plugin.Firebase)); Q&A ["infinite building when added Plugin.Firebase"](https://learn.microsoft.com/en-us/answers/questions/1820830/net-maui-infinite-building-when-added-plugin-fireb);
  [Plugin.Firebase#240](https://github.com/TobiasBuchholz/Plugin.Firebase/issues/240); macios [#24564 xcframework long paths after .NET 10 upgrade](https://github.com/dotnet/macios/issues/24564).
- Android: Microsoft's own .NET 11 notes quote 52 to 68 s for a managed-change Release CoreCLR build and Hot-Reload-type improvements
  ([What's new .NET 11](https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11)); no public benchmark of binding-generation time found. [unverified]
- Relevance: the repo's cache (hit starts no process) is the right shape; the *first* build cost of a Swift package (minutes, ~GB of DerivedData per the repo's notes) is the thing a newcomer will feel. [inf]

### 1.8 App size (occasional)

- Not a prominent theme in the threads I found. The proposals mention strip/dSYM/linker concerns but not size as a user complaint. NativeAOT/trimming changes in .NET 11
  ([What's new](https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11)) will matter more. [unverified as a pain point]
- Android: R8 obfuscation requirement from Google Play (Feb 2027) in [android#12535](https://github.com/dotnet/android/issues/12535) (15 reactions, 35 comments) is the closest "size/shrink" signal. [src]

### 1.9 IDE support (moderate)

- Binding projects use no source generators, so IntelliSense does not see new APIs until rebuild and solution reload (Microsoft's own caveat in the
  [NLI guide](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/maui/native-library-interop/get-started)); `AndroidJavaSource` bindings do not work with IntelliSense
  ([android#7692](https://github.com/dotnet/android/issues/7692)).
- Visual Studio on Windows cannot do the Swift/Xcode work itself; see 1.10. VS Code: the MAUI extension exists; I found no binding-specific VS Code complaints. [unverified]
- Relevance: a generated `<Id>.Binding.dll` referenced by the app (this tool) has the same "IntelliSense after first build" behaviour. Design-time builds that only look up the cache (repo README) are the right call. [inf]

### 1.10 CI and Windows hosts building iOS (common)

- Pair to Mac sends compile/sign to a Mac: [Learn](https://learn.microsoft.com/dotnet/maui/ios/pair-to-mac); xcframework NuGet failures under Pair to Mac:
  [xamarin-macios#19173](https://github.com/xamarin/xamarin-macios/issues/19173); Windows long-path failure on `Could not find a part of the path`
  ([Q&A](https://learn.microsoft.com/en-au/answers/questions/2144508/i-get-the-error-could-not-find-a-part-of-the-path)).
- Runner images lag Xcode ([actions/runner-images#13453](https://github.com/actions/runner-images/issues/13453)).
- macios is itself exploring builds without Xcode ([macios#24855](https://github.com/dotnet/macios/issues/24855)) and .NET-in-native-app hosting ([#27473](https://github.com/dotnet/macios/issues/27473)).
- Talks: the dotnetconf Focus on MAUI session ["Binding native libraries for .NET MAUI"](https://learn.microsoft.com/en-us/shows/dotnetconf-focus-on-maui/binding-native-libraries-for-dotnet-maui)
  exists; I did not watch it, so I make no claim about what it says. [unverified]
- Relevance: a generator that runs `xcodebuild` needs a Mac; the tool should state: works on a Mac build host (local, Pair to Mac, macOS CI), never on Windows alone. Also the cache is
  the only thing that can ship across machines. [inf]

### 1.11 Other themes found

- **Supply-chain and trust.** A 2025 npm-ecosystem worm ("Shai-Hulud") has hit package registries; a Socket page lists `plugin.firebase` in a search result titled
  "Shai-Hulud Strikes Again: 834 Packages Compromised" but I could not open that page (HTTP 403) and cannot say whether it concerns the NuGet package. [unverified] Relevant either way: tools that
  download and build third-party code at app-build time will be asked what they trust. The repo's "never run scripts or binaries from downloads, fail on plugins" stance is a selling point if documented. [inf]
- **Vendor SDK as binary xcframework / dynamic framework issues**: signing, `@rpath` not found, symbol not found for Swift runtime
  ([NLI #96, #99, #105, #100](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/105)).
- **Microsoft App Center retirement** (2025-03-31; analytics/diagnostics until the end of March 2027) pushes monitoring demand to Sentry, Datadog, Firebase, Azure Monitor
  ([Learn](https://learn.microsoft.com/en-us/appcenter/retirement)); the largest binding family in the download table (`Microsoft.AppCenter.*`, 33 to 38 M) is dying. [inf: the effect on binding demand]
- **Documentation**: NLI issue ["Great idea with examples but poorly documented"](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/85); ["Why is …BuildTasks not on nuget.org, only in azure?"](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/89).

---

## 2. Which libraries are asked for most

### Method (so you can judge the ranking)

Signals, per library: (a) lifetime downloads of the binding packages on nuget.org (note inflation from plugins); (b) GitHub issue hits across `dotnet/maui`, `dotnet/macios`, `dotnet/android`,
`dotnet/android-libraries` (all time); (c) Stack Overflow `maui` tag hits; (d) stars of the native repository (how widely used the native SDK is); (e) staleness of the best existing .NET binding vs the native release.
The rank is **my judgement of "most worth proving", weighted to libraries where demand is high and the current binding is missing, stale or hand-maintained**, not a download ranking. Where a library is excellent today
(for example Microsoft's Android Firebase packages) it ranks lower even though demand is high, because the tool adds little. [inf]

GitHub hits (open+closed, 2026-11-27; columns: maui / macios / android / android-libraries). Full table (including terms that returned 0) in `docs/research/github-issue-counts-2026-11-27.tsv`:

| Term | maui | macios | android | android-libs |
|---|---|---|---|---|
| firebase | 68 | 46 | 59 | 38 |
| google sign (sign-in) | 36 | 14 | 28 | 3 |
| "google maps" | 30 | 5 | 7 | 4 |
| facebook | 14 | 8 | 15 | 2 |
| lottie | 12 | 7 | 6 | 3 |
| sentry | 49 | 22 | 21 | 3 |
| onesignal | 6 | 8 | 6 | 1 |
| stripe | 6 | 3 | 7 | 3 |
| mapbox | 0 | 2 | 8 | 0 |
| mlkit | 3 | 0 | 1 | 13 |
| "in-app purchase" | 6 | 4 | 3 | 0 |
| revenuecat | 1 | 2 | 3 | 0 |
| admob | 1 | 2 | 3 | 4 |
| intercom, zendesk, datadog, appsflyer, branch.io | 0 each (appsflyer 1 in macios; branch.io 1 in macios) | | | |

"adjust" returned 216 in maui because it is a common English word; I discarded it. "sentry" counts include Sentry's own .NET SDK threads, not only binding requests. [inf]

### 2.1 iOS: top 10 (and where each stands)

| # | Library | Evidence of demand | Maintained binding today? | Lag |
|---|---|---|---|---|
| 1 | **Firebase** (Core, Analytics, Messaging, Auth, Firestore, Crashlytics, Remote Config, Storage) | `Xamarin.Firebase.iOS.Core` 6.78M, `.Analytics` 4.04M, `.CloudMessaging` 2.64M downloads; `AdamE.Firebase.iOS.Core` 1.77M; `Plugin.Firebase.Core` 1.59M; GitHub hits 68/46/59/38; firebase-ios-sdk 7,001 stars | Yes, but by one volunteer fork (AdamE, 114 stars, 29 forks) plus Plugin.Firebase on top; Microsoft family abandoned | AdamE 12.19.3 (2026-11-04) vs native 13.2.0: one major. MS family: 8.10 (2022) |
| 2 | **Google Maps iOS** | `Xamarin.Google.iOS.Maps` 2.02M downloads; GitHub 30 hits in maui; SO "google maps" 38 | Microsoft package abandoned; Maps Utils community (`Xamarin.Google.Maps.Utils` 253k) | 6.0.1.1 (2022-05-23) vs 11.4.0 |
| 3 | **Google Sign-In** | `Xamarin.Google.iOS.SignIn` 705k; GitHub 36/14/28/3; SO 33 | Microsoft package abandoned; Plugin.Firebase 4.0 *removed* its Google/Facebook/Apple auth providers and tells developers to call the native SDKs | 5.0.2.4 (2022-11) vs 10.1.0 |
| 4 | **ML Kit** (barcode, text recognition, face, document scanner) | Android MLKit.Common 2.6M, BarcodeScanning 1.87M; SO "barcode" 78 (not all ML Kit); android-libraries 13 hits; iOS: `Xamarin.MLKit.iOS.Core.JimmyPun610` 158k; AdamE.MLKit.iOS prefix exists | iOS: community only. Native iOS version not checked [unverified] | iOS lag not verified |
| 5 | **Facebook SDK** (Login, Core, Share, AppEvents) | `Xamarin.Facebook.iOS` 1.53M; GitHub 14/8/15/2; NLI #103, #96 (20 comments); facebook-ios-sdk 8,116 stars | Microsoft package abandoned; `Tonestro.Maui.FacebookSlim.iOS` 18.1.0.4 (22.7k), `SwiftBindings.Facebook.*` 18.1.1.2 (~600 each) | 12.2.0.1 (2022) vs v19.0.1 |
| 6 | **RevenueCat** | iOS 37k + Android 48k downloads for the old binding; `Plugin.RevenueCat*` (Redth, 31 stars, 0.4.52, ~8k); `Kebechet.Maui.RevenueCat.InAppBilling` 40k; purchases-ios 3,100 stars | Plugin by a Microsoft MAUI team lead plus a community plugin | old bindings 4.39 / 7.0.1 vs 5.105.0 / 11.5.0 |
| 7 | **Lottie** | `Com.Airbnb.iOS.Lottie` 4.24M; MPowerKit.Lottie.* ~25k each; SO 8; lottie-ios 26,955 stars | Yes: MPowerKit (4.5.2), `SwiftBindings.Lottie` 4.6.9 (1.7k) | Com.Airbnb 2.5.13 (2020) vs 4.6.x |
| 8 | **Mapbox** | Naxam.Mapbox.iOS 136k; MapboxMaps.iOS 11k; Mapbox.Maui 10.7k; android 8 hits | Weak: stale or prerelease | 5.4.0 (2019) vs 11.36.0 |
| 9 | **Stripe** (PaymentSheet) | stripe-ios 2,579 stars; community packages 7k to 27k; GitHub 6/3/7/3; `Stripe.net` (114.9M) is the *server* SDK, **not** mobile demand | Weak: `StripePayments.iOS` 23.27.6 (2024), `SwiftBindings.Stripe.*` 26.11.0 (2k, partial) | 23.27.6 vs 26.16.1 |
| 10 | **Intercom / Zendesk / customer-support SDKs** | Intercom iOS 11k + Android 43k (nventive 112k); intercom-ios 386 stars | Stale (2020 / 2023) | 7.1.2 vs 19.13.0 |

Honourable mentions iOS: **Google Mobile Ads / AdMob** (`Xamarin.Google.iOS.MobileAds` 513k, 8.13.0.3 from 2022-11; native version not checked [unverified]); **Braintree/PayPal** (Naxam 78k to 85k, versions 4.3x; stale
[unverified vs native]); **Auth0/Okta/AppAuth** (Auth0 has a MAUI OIDC client, `Auth0.OidcClient.MAUI` 286k, which avoids the native SDK); **Sentry** (vendor-maintained
`Sentry.Bindings.Cocoa` 2.08M); **OneSignal, AppsFlyer, Adjust, Branch, Airship** (vendor-maintained .NET packages, [OneSignalSDK.DotNet](https://www.nuget.org/packages/OneSignalSDK.DotNet) 275k,
[AppsFlyerXamarinBinding](https://www.nuget.org/packages/AppsFlyerXamarinBinding) 405k, [Branch-Xamarin-Linking-SDK](https://www.nuget.org/packages/Branch-Xamarin-Linking-SDK) 1.19M,
[Adjust.Maui.Sdk](https://www.nuget.org/packages/Adjust.Maui.Sdk) 5k): demand is there but the vendor already pays for the binding, so a generator competes with the vendor and gains
little unless it can match their API faster. [inf]

### 2.2 Android: top 10

| # | Library | Evidence | Maintained binding today? | Lag / gap |
|---|---|---|---|---|
| 1 | **Firebase** (incl. firebase-ai request) | `Xamarin.Firebase.Common` 18.8M, `.Messaging` 11.8M, `.Analytics` 6.1M, `.Crashlytics` 2.09M, `.Auth` 956k, `.Firestore` 608k; GitHub 59 hits in dotnet/android; [android-libraries#1253 "Bind firebase-ai"](https://github.com/dotnet/android-libraries/issues/1253) 13 reactions (open since 2025-08) | **Yes, Microsoft, current** (2026-11-19, 2026-09-02) | none; remaining gap is new modules |
| 2 | **Google Maps / Play Services Maps** | `Xamarin.GooglePlayServices.Maps` 10.0M; `Xamarin.Google.Maps.Utils` 253k; [android-libraries#1584 maps3d](https://github.com/dotnet/android-libraries/issues/1584) | Yes, Microsoft, current (120.1.0, 2026-11-19) | Maps Compose (9.0.1 native) not bound (Compose) |
| 3 | **ML Kit** | MLKit.Common 2.6M, BarcodeScanning 1.87M, TextRecognition 187k; [#1294 document-scanner](https://github.com/dotnet/android-libraries/issues/1294) | Yes, Microsoft (2026-09-01) | new modules on request |
| 4 | **Facebook SDK** | `Xamarin.Facebook.Android` 1.51M, 11.2.0.1 (2021-10-19) | Microsoft package abandoned | vs 19.0.1; HotChai.Bindings.Facebook.Core.Android 18.2.3 (1.8k) exists |
| 5 | **RevenueCat / in-app billing** | Plugin.InAppBilling 1.02M (current 11.0.1); Xamarin.RevenueCat.Android 48k; [android-libraries#1396 BillingClient null ProductDetailsList](https://github.com/dotnet/android-libraries/issues/1396) | Billing: yes. RevenueCat: stale | 7.0.1.3 (2023) vs 11.5.0 |
| 6 | **Stripe Android** | stripe-android 1,554 stars (v23.26.0); I found no widely used .NET binding package under obvious IDs [unverified: not exhaustive] | Not found | Compose and 127-module closure (repo measurement) |
| 7 | **Mapbox** | 8 hits in dotnet/android; Mapbox.Maui 10.7k (prerelease 11.15.2) | Weak | stable 10.11.1.1 (2023) vs 11.35.3 |
| 8 | **Compose-based libraries** (Material3, navigation, Coil 3, Maps Compose, vendor UI) | 15 or more open/closed android-libraries issues on "Compose ... not bound" (#1415 to #1462) | Microsoft is stripping/blanket-removing Compose packages | by design: `@Composable` has no mapping (repo measurement) |
| 9 | **Intercom / Zendesk** | Intercom.Xamarin.Android 43k (nventive 112k); Softeq.Zendesk* ~13.6k each | Stale | 10.6.3.5 (2023) vs 19.0.0 |
| 10 | **Auth/OIDC (AppAuth, Auth0), Mixpanel/Amplitude/Datadog/Sentry** | [android-libraries#1400 AppAuth](https://github.com/dotnet/android-libraries/issues/1400); Datadog.Android.Core 5.4k (1.0.1; native 3.16.0, schemes may differ [unverified]); Sentry.Bindings.Android 2.1M (vendor) | mixed | per library |

Honourable mentions Android: OneSignal (vendor `OneSignalSDK.DotNet`, community `Anjo.Android.OneSignal` 5.1.29 from 2025-03), AppsFlyer, Adjust, Branch (all vendor), Health Connect
([#1311](https://github.com/dotnet/android-libraries/issues/1311) was closed; #1205 open), Media3 ([#710](https://github.com/dotnet/android-libraries/issues/710), 16 reactions, closed), CameraX, Play Age Signals.

Combined view (the 30 libraries ranked by "most worth proving", iOS and Android merged, each library once): 1 Firebase, 2 Google Maps, 3 Google Sign-In, 4 ML Kit, 5 Facebook, 6 RevenueCat, 7 Lottie, 8 Mapbox, 9 Stripe,
10 Intercom, 11 Google Mobile Ads, 12 Braintree/PayPal, 13 Sentry, 14 Datadog, 15 OneSignal, 16 AppsFlyer, 17 Adjust, 18 Branch, 19 Airship, 20 Zendesk, 21 Mixpanel/Amplitude, 22 Auth0/AppAuth,
23 Realm, 24 Agora/Twilio/WebRTC (real-time), 25 Media3/ExoPlayer, 26 CameraX/Vision, 27 Health/ HealthKit adjacent SDKs, 28 BlinkID/Onfido (identity), 29 Plaid (payments linking), 30 Kingfisher/Nuke/SDWebImage
(image pipeline). Positions 11 to 30 are my judgement from fewer signals (many of those terms returned 0 or 1 in the GitHub searches, which means the demand is not visible in the places I could search, not that it is absent). [inf]

---

## 3. What exists and where it falls short

### 3.1 Objective Sharpie

- What: Microsoft's tool that parses Objective-C headers into `ApiDefinition.cs` / `StructsAndEnums.cs`; distributed as `Sharpie.Bind.Tool` ([Learn](https://learn.microsoft.com/dotnet/maui/ios/objective-sharpie)).
- State: latest 27.2.0.39 published 2026-11-10; 8,630 total downloads on that id ([NuGet](https://www.nuget.org/packages/Sharpie.Bind.Tool)). It is current, contradicting "unmaintained" claims
  from competitors ([DEV post](https://dev.to/wojo/swift-net-bindings-the-objective-sharpie-replacement-for-net-maui-and-ios-88f)). The Qotoqot guide says it is closed source and tied to a clang version
  ([article](https://qotoqot.com/tech/ios-bindings/)); the Microsoft docs I fetched were old release notes. [unverified: whether 27.2 handles every Xcode 26/27 header]
- Complaints: `[Verify]` attributes and manual cleanup; crashes with "BindTool exit code 1" ([Q&A](https://learn.microsoft.com/en-gb/answers/questions/1692224/sharpie-binding-error)); cannot see Swift; macios [#19374](https://github.com/dotnet/macios/issues/19374).
- 104 macios issues mention "sharpie" (GitHub search 2026-11-27).

### 3.2 Binding projects with `Metadata.xml` (Android) and `ApiDefinition.cs` (iOS)

- What: the Microsoft-supported way: [Learn: Java bindings metadata](https://learn.microsoft.com/dotnet/android/binding-libs/customizing-bindings/java-bindings-metadata), [Android troubleshooting](https://learn.microsoft.com/fr-fr/dotnet/android/binding-libs/customizing-bindings/troubleshooting-bindings).
- Complaints: C# compile errors in generated code fixed by hand with XPath (the repo's own run on JavaShapes), duplicates "defined multiple times", Companion skipped (BG8401), suspend functions bound as `IContinuation` (repo `docs/design-android.md` 1.2 [src: repo, measured]).
- Volume: dotnet/android 152 issues with "binding" in the title; android-libraries 612 issues total, 126 titled "update".

### 3.3 `AndroidMavenLibrary` (.NET 9+) and Java dependency verification

- What: downloads one artifact + POM, adds it as `AndroidLibrary`; dependencies are only *verified*, not added ([Learn](https://learn.microsoft.com/dotnet/android/binding-libs/advanced-concepts/android-maven-library),
  [verification](https://learn.microsoft.com/dotnet/android/binding-libs/advanced-concepts/java-dependency-verification)).
- Adoption: 16 issues in dotnet/android mention it; 4 Stack Overflow questions. Low direct feedback volume; it is plumbing. [inf]
- Falls short: no transitive resolution; Kotlin Multiplatform roots bind nothing silently ([repo measurement](../../reference/measurement/android/README.md), [design-android.md 1.3](../design-android.md)).
  The first-party answer is the proposal android#12495 (3.5).

### 3.4 Native Library Interop (Community Toolkit, formerly "slim bindings")

- What: template with Xcode and Android Studio wrapper projects, a binding project per platform and a sample MAUI app ([repo](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop),
  [get started](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/maui/native-library-interop/get-started), [announcement post](https://devblogs.microsoft.com/dotnet/native-library-interop-dotnet-maui/), 2024-07-29, a pie-chart tutorial).
  Origin: [Redth/DotNet.Platform.SlimBindings](https://github.com/Redth/DotNet.Platform.SlimBindings); the Microsoft DevRel lead said in March to April 2024 it was being validated with companies
  ([maui#20359](https://github.com/dotnet/maui/discussions/20359)).
- Adoption: 250 stars, 48 forks, 7 contributors, created 2024-04-04, last commit 2025-03-20, 0 GitHub releases, 22 open issues. The BuildTasks package was on a private feed ([#89](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/89)).
- Complaints: ".NET 10 doesn't work" ([#107](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/107), 8 reactions), "Is … a reliable solution?" ([#101](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/101)),
  "poorly documented" ([#85](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/85)), CocoaPods unsupported ([#78](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/78), [#88](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/88)),
  device-only crashes ([#97](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/97)), outdated Facebook ([#103](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/103)); Intel Mac template does not build ([#91](https://github.com/CommunityToolkit/Maui.NativeLibraryInterop/issues/91)).
  The official page admits manually coalescing native projects, native dependencies and the binding project "is a notable challenge" (2024 Microsoft Learn text as returned by search).
- Still used as a pattern: Redth's [maui-skillz](https://github.com/Redth/maui-skillz) (15 stars) ships Claude/agent skills for iOS and Android slim bindings, and [Plugin.RevenueCat](https://github.com/Redth/Plugin.RevenueCat) (31 stars) uses it. So the pattern is alive in AI-assisted form but not as the Toolkit's maintained product. [inf]

### 3.5 First-party .NET 12 proposals: `dotnet/macios#26463` and `dotnet/android#12495`

- What: declarative native dependency graph resolved once at the app boundary. iOS: SwiftPM as authority, `AppleSwiftPackageReference` (names "provisional"), digest-pinned direct artifacts, binary-only product closures in v1,
  "arbitrary source library products are not safe to consume directly" in v1. Android: Gradle-backed resolver, `AndroidMavenDependency`, rollout phases A (metadata only) to E (AndroidX), dual-payload first.
- State: both opened 2026-08-24 by a .NET MAUI engineering manager at Microsoft ([author profile](https://github.com/Redth)); both milestone ".NET 12"; macios has one comment (a macios maintainer: "This is a *big* feature", questions the problem, suggests generating an Xcode project instead; 2026-08-25),
  Android has three comments (one asks for plain Gradle files instead). No maintainer commitment found. Android issue is labelled `nice-to-have`.
- Non-goals in both: "Automatically generating managed binding APIs". So even if both ship, a developer still needs a binding.
- Timeline: .NET 11 GA was 2026-11-10 ([InfoQ](https://infoq.com/news/2026/11/dotnet-11-release)); milestone .NET 12 implies about November 2027 for anything that ships, preview builds earlier; phases A/B are report-only by the proposal's own design. [inf]
- Relevance to this tool: if accepted, the *declaration* item may eventually exist first-party (`AppleSwiftPackageReference`), and this tool's own item could become an alias or generator input. The repo's docs already align names with these proposals; note the names are explicitly provisional.

### 3.6 `justinwojo/swift-dotnet-bindings` (SwiftBindings)

- What: forks the runtimelab swift-bindings branch; reads ABI metadata from a compiled xcframework and emits P/Invoke C# that calls the Swift dylib directly, plus an Objective-C path (`clang -ast-dump=json`) as a Sharpie replacement; template + SDK + NuGet packages
  ([repo](https://github.com/justinwojo/swift-dotnet-bindings), [DEV post](https://dev.to/wojo/swift-net-bindings-the-objective-sharpie-replacement-for-net-maui-and-ios-88f)). Requires .NET 10, macOS, Xcode 26+. Input must be an xcframework; "Swift Package Manager libraries need … spm-to-xcframework first".
- Adoption: 101 stars, 4 forks, 18 contributors, 32 releases, created 2026-01-28, last release `sdk-v0.20.2` 2026-10-28, 2 open issues. Packages: Templates 9,641, Runtime 6,835, Sdk 5,001, Apple 2,763, Nuke 2,248, Lottie 1,683, Stripe.Core 1,661 downloads. The author claims validation against 51 libraries across 95 frameworks, 800+ commits, 9,000+ unit tests; only two prebuilt library packages were announced at launch (Nuke, Lottie), Stripe and BlinkID "coming soon". [src: the post; claims not independently verified]
- Falls short (inference from its own docs): no SPM declaration; generated bindings call into the Swift ABI directly, so they depend on Swift ABI stability and the toolchain version (Xcode 26 minimum) rather than on `@objc` wrappers; pre-1.0 (0.20.x). Our design is the opposite trade (`@objc` wrapper + `bgen`). Their advantage: unconstrained Swift types (generics, existentials, async) as first-class. Our advantage: declared in the csproj, Microsoft's own binder, SwiftPM resolution.

### 3.7 Microsoft's Swift interop in `dotnet/runtimelab` and `dotnet/runtime`

- `dotnet/runtime#95638` "Implement .NET Swift interop support targeting Apple platforms": open since 2023-12-05, milestone "Future", 16 comments, last activity 2025-09-24
  ([issue](https://github.com/dotnet/runtime/issues/95638)). `runtimelab` `feature/swift-bindings`: last commit 2025-04-25 (Emitter redesign proposal #3059); projection tooling issue
  [runtimelab#3071](https://github.com/dotnet/runtimelab/issues/3071) open, updated 2025-09-24. The branch is described by its own fork as a proof-of-concept "never intended as a shipping product" and "inactive".
- .NET 11 MAUI what's-new lists CoreCLR, NativeAOT, Xcode 26.4 refreshed bindings, `[FactoryMethod]` for failable initializers; nothing about Swift interop or binding generation
  ([Learn](https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11)).
- Timeline guess: no sign of a shipping first-party Swift binding generator before .NET 12; realistic first-party availability is .NET 13 or later, or never. [inf]

### 3.8 Community binding collections

- **AdamE fork of GoogleApisForiOSComponents** ([repo](https://github.com/AdamEssenmacher/GoogleApisForiOSComponents)): 114 stars, 29 forks, 52 contributors, 52 releases, last push 2026-11-05. Carries Firebase 12.x, Google and ML Kit iOS bindings; Plugin.Firebase depends on it. Notable: it is explicitly being modernised with Codex because hand-maintained bindings drifted ("runtime-broken" signatures corrected, missing APIs added; [README](https://github.com/AdamEssenmacher/GoogleApisForiOSComponents)). This is the strongest evidence that hand-maintained bindings drift and that the market would welcome generation.
- **Plugin.Firebase** ([repo](https://github.com/TobiasBuchholz/Plugin.Firebase)): 310 stars, created 2018, `Plugin.Firebase.Core` 1.59M downloads, v4.0 released 2025-12-29 requiring .NET 9+, Firebase SDK 12.5+; a wrapper over the native binding packages; it removed Google/Facebook/Apple auth providers in 4.0 because the native APIs they used were deprecated. Users must manage the native binding versions themselves ("version ranges … developers are responsible for managing versions").
- **Shiny** ([repo](https://github.com/shinyorg/shiny)): 1,594 stars; uses the Firebase bindings.
- Archived: [xamarin/XamarinComponents](https://github.com/xamarin/XamarinComponents) (1,964 stars, archived, last push 2024-05-02), [xamarin/GoogleApisForiOSComponents](https://github.com/xamarin/GoogleApisForiOSComponents) (archived 2024-03), [xamarin/GooglePlayServicesComponents](https://github.com/xamarin/GooglePlayServicesComponents) (archived 2024-11; replaced by dotnet/android-libraries), [NAXAM mapbox-android-binding](https://github.com/NAXAM/mapbox-android-binding) (archived 2022).
- **dotnet/android-libraries** ([repo](https://github.com/dotnet/android-libraries)): 319 stars, 24 contributors, auto-generated from `config.json` (about 717 artifacts), updated on 2026-11-19; the model of a healthy supply and the reason Android is less urgent.
- Vendor-owned: OneSignal, AppsFlyer, Adjust, Branch, Sentry, Airship (see 2.1).
- Other tools: `SPMResolver` (Swift package to xcframework, by a macios engineer, 333 downloads, 1 star, 2026-02-20: [repo](https://github.com/dalexsoto/SPMResolver)), `ASTools.NSSharp` (Objective-C header parser, 393 downloads), HotChai.Bindings.* Android packages (IronSource 2.6k; hand-made).

### 3.9 Commercial or AI-based offerings

- Not found: any commercial product that generates .NET MAUI bindings. Telerik/Syncfusion/DevExpress sell controls, not binding generation [unverified: not exhaustive].
- AI-assisted: Redth's agent skills for slim bindings ([skill listing](https://skills.sh/redth/maui-skillz/ios-slim-bindings)); the AdamE fork's Codex modernisation; swift-dotnet-bindings has an "AI-assisted binding creation" section on its SDK package page; the owner's v1 repository (an AI-agent workflow)
  surfaced in a search. Microsoft's own Android proposal reasoning ("something … an AI would already know how to write") shows the maintainers are designing for agents ([android#12495 comment](https://github.com/dotnet/android/issues/12495)).
- Inference: the market's tooling direction is "LLM writes the wrapper, human reviews". A deterministic, no-LLM-on-the-build-path generator is a reliability story against that, not a competitor to it.

---

## 4. What makes a tool in this ecosystem get adopted

Evidence is small-n and observational; this section is mostly inference from the cited statistics. [inf unless linked]

| Factor | Adopted examples | Stalled or small examples | What it implies |
|---|---|---|---|
| Install = one `PackageReference` | [CommunityToolkit.Maui](https://github.com/CommunityToolkit/Maui) (10.98M downloads, 2,710 stars, created 2021-06-02, 100+ releases); [SkiaSharp](https://github.com/mono/SkiaSharp) 399M, 5,646 stars; [Sentry](https://github.com/getsentry/sentry-dotnet) (`UseSentry` one call); Plugin.Firebase | NLI: clone a template, edit Swift/Java, run Sharpie, copy files (see 3.4); swift-dotnet-bindings: template + xcframework + build (9.6k downloads of its template); SPMResolver: a global tool | Zero template, zero manual copy; `PackageReference` + one item. The repo already does this on iOS. |
| Prebuilt, versioned artifacts people can pin | android-libraries (717 packages, versions mirror native); AdamE (versions mirror Firebase) | per-user generation with no shared output | Many devs will want a *NuGet of the generated binding* (offline, CI cache, no Xcode on the consuming machine). Also versions that mirror native versions (`MAJOR.MINOR.PATCH.REV`, used by Microsoft and AdamE). [inf] |
| Maintenance signals | Plugin.Firebase: 4.0 on 2025-12-29, active issues; swift-dotnet-bindings: 32 releases in 10 months | NLI: last commit 2025-03-20 and 22 open issues; runtimelab swift: last commit 2025-04; Xamarin repos archived | A visible release cadence and issue answers matter more than stars. NLI has more stars (250) than SwiftBindings (101) and less activity, and the questions on its tracker are about whether to trust it. |
| Microsoft or Community Toolkit endorsement | Toolkit packages; slim bindings got an announcement post (Rachel Kang, 2024-07-29) and a Learn page | independent tools lack it (SwiftBindings, SPMResolver) | Endorsement brings reach (docs links) but not durability (NLI). Aim for being *cited* in macios/android proposals as the generator companion rather than competing with them. [inf] |
| Docs and samples | Plugin.Firebase: per-feature docs + MAUI sample; Toolkit: sample app | NLI #85 "Great idea with examples but poorly documented" | A quick start that works in 5 minutes on a fresh Mac with the newest Xcode, plus a repo of sample apps per library, is the bar. The repo has `tests/declared` samples. |
| Templates | `dotnet new maui` is the default for newcomers | NLI template tied to an Xcode project with moving parts (#93, #91, #102) | Avoid needing a template; if you ship one, make it a dotnet new that adds the items to an existing csproj. |
| IDE behaviour | Rider/VS/VS Code all call MSBuild; `dotnet build` is the lowest common denominator | binding projects with no IntelliSense until rebuild (Microsoft's caveat) | Design-time build must never block and never error on a cache miss (as the repo does). Document that first build is slow. |
| CI and Windows | Plugin.Firebase 4.0 explicitly fixed Windows/VS problems | xcframework NuGets under Pair to Mac (#19173) | State the supported matrix loudly: Mac required for generation; offer the cache/prebuilt route for Windows+Pair-to-Mac and Linux/Windows CI doing Android only. |
| Licensing and trust | MIT (Toolkit, SkiaSharp, Plugin.Firebase, SwiftBindings, android-libraries); vendors publish their own | binary-only or hosted tools would face scrutiny; supply-chain fear | MIT, reproducible, no network at build beyond SwiftPM/Maven, no code execution from downloaded packages (repo rule), signed or provenance-attested NuGet, no telemetry. |
| How announced | Microsoft devblog + docs + dotnetconf session (NLI, Toolkit); a DEV.to post + repo (SwiftBindings, 2026-04); stars follow reach: SwiftBindings reached 101 in 10 months | no announcement (SPMResolver, 1 star) | A launch needs a runnable demo and a blog post, then asking maui/macios maintainers to link it from #26463 and #12495 where the audience is. |
| Fit with where the platform is going | Toolkit tracks MAUI releases (v17 now) | tools tied to Xamarin-era layouts | Track .NET 11 (CoreCLR, NativeAOT) and Xcode 27.x within weeks of release. |

What the failures share: manual steps that only the author understands, no generated artifact to pin, no CI story, support lag at the first Xcode/.NET bump (NLI #107, ".NET 10 does not work", 8 reactions, still open). [inf]

---

## 5. Ranked backlog

Each item has the evidence from sections 1 to 4. "Repo status" reads from the README/design docs at the time of writing, not from running anything.

### 5.1 Must-haves (without these developers will not try it or will drop it)

1. **A working, documented quick start that needs only `PackageReference` + item, published to nuget.org, MIT.**
   Evidence: 4 (install friction), the NLI complaints. Repo status: package is only in a local feed (README says "never published").
2. **Firebase iOS (Core, Analytics, Messaging, Auth, Crashlytics, Firestore, Remote Config) declared via `NativeBindingSwiftPackage` and working end to end** (init, push token, analytics event, crash,
   sign-in) in a sample MAUI app, plus privacy-manifest passthrough proven in an archive.
   Evidence: 2.1 #1, 1.4, 1.6. Repo status: Firebase is compile and link only (`--sdks`), not run, because vendor binaries are never launched (CLAUDE.md rule). This is a gap between the goal and the project's own
   rules: a public claim needs a run, which requires an explicit owner decision.
3. **Prove the Objective-C/binary route on Google Maps and Google Sign-In** (both Microsoft-abandoned at 2022 versions, >2.0M and >0.7M downloads) and Facebook.
   Evidence: 2.1 #2, #3, #5. Repo status: Google Maps compile-and-link only.
4. **Xcode 27.x and Swift version tracking.** The ecosystem moved on 2026-11-10 (Xcode 27.2 workloads for .NET 10 and 11); the repo is verified on Xcode 26.4 only (CLAUDE.md). A tool whose cache key includes the Xcode build
   will rebuild on every Xcode bump; it must work on the Xcode users actually have. Evidence: 1.5, [macios releases](https://github.com/dotnet/macios/releases).
5. **Clear failure UX**: every failure is one MSBuild error with a code and a log path (repo has NB1000 to NB1005); add "what to do next" links, per-library "known good" status, and a `report.json` summary. Evidence: 4 (trust), 1.2 (XA4241 noise).
6. **Supported-environment statement**: macOS build host required for iOS generation; behaviour under Pair to Mac; Windows/Linux Android; CI recipes (GitHub Actions macOS runners lag Xcode: runner-images#13453). Evidence: 1.10.
7. **Offline/CI cache and "ship the generated binding as a NuGet"** (`dotnet pack` of the generated binding) so teams generate once and consume everywhere, including Windows. Evidence: 4 (prebuilt artifacts), 1.10. Repo status: cache exists; packing generated bindings is not described.
8. **Android half: a transitive-dependency answer that actually builds a MAUI app**, with fewer than a handful of manual lines for the top Android targets (RevenueCat, Mixpanel/Amplitude, Stripe, Auth0, Facebook, Mapbox). Evidence: 1.2, 2.2.
   Repo status: Android proposal only; measured "stopped" for 8 of 13 listed libraries with one line today.
9. **Honest coverage reporting that a stranger can read** (what was bound, what was skipped and why), including the "shortened default-argument variant only" caveat in `report.json`. Evidence: 4 (trust); the repo's own CLAUDE.md says a high emitted share can hide missing first-needed calls. Keep `verification/entry-points.json` visible in docs.
10. **Version and compatibility policy**: exact versions only (already), what happens when MAUI/AndroidX pins collide, deterministic outputs (already), semantic version of the tool. Evidence: 1.4, 4.

### 5.2 Differentiators (reasons to choose this over the alternatives)

1. **Declare the package, not build a binding project.** The only tool doing it for Swift packages; NLI, SwiftBindings and Sharpie all need a binding project or an xcframework in hand. Evidence: 3.4, 3.6.
2. **SwiftPM-resolved Swift-only libraries with a generated `@objc` layer on Microsoft's binder**, so the output is the same kind of binding the SDK documents and Microsoft Support understands (versus P/Invoke into the Swift ABI). Evidence: 3.6 (trade-off), 1.1.
3. **Deterministic, fail-closed, no LLM on the build path, with a machine-readable report.** Contrast with AI-assisted hand-written bindings drifting (AdamE README) and with first-party proposals that only resolve. Evidence: 3.8, 3.9.
4. **Kotlin ergonomics on Android that the first-party generator does not yet give** (suspend as `Task`, companion members, default args, extension methods) *as long as that window lasts*. Evidence: finding 5. Risk: it closes by .NET 12.
5. **Dependency graph closed automatically on Android** (Microsoft packages for what exists, bundle the rest, resolve conflicts with MAUI's pins) before android#12495 exists. Evidence: 1.2.
6. **Privacy manifests and resource bundles carried through automatically.** Evidence: 1.6.
7. **Zero-process cache hit and design-time safety** (already built). Evidence: 1.7, 1.9.
8. **A multi-target (MAUI iOS + Android) story with one declaration style** - no competitor does both platforms with a declaration item. Evidence: 3.4 to 3.6.

### 5.3 Nice-to-haves

- Mac Catalyst / macOS / tvOS targets (macios `NativeReference` handles them; Plugin.Firebase and AdamE support Mac Catalyst).
- Swift Package registries/mirrors and traits (the macios proposal lists them for .NET 12).
- `dotnet new` item for adding a declaration and a VS Code snippet/analyzer for completing `Products`.
- SwiftUI view hosting (swift-dotnet-bindings does `UIHostingController`; macios #6235 has 46 reactions).
- Generated XML docs from Swift/Javadoc/KDoc comments (swift-dotnet-bindings does; android#10534 asks).
- NuGet package signing / SBOM per generated binding (macios proposal lists SBOM/provenance as a goal).
- Gradle-based project reuse (`AndroidGradleProject`) for users who already have a Gradle wrapper.
- A catalog of tested declarations (`libraries.json`: URL, version, products, what was run).

### 5.4 What to prove publicly (which libraries end to end convince people)

Priority order for iOS, to cover most of the demand signals above with the fewest demos:

1. **Firebase** (Core, Analytics, Messaging, Auth, Crashlytics) in a MAUI app with a real push token and one analytic event visible in the Firebase console. Replaces `AdamE.Firebase.iOS.*` for a user who does not want hand-maintained bindings and is one major behind. [needs a Firebase project and keys: not allowed by the repo's current rules; needs the owner's decision]
2. **Google Maps** map with a marker (Objective-C binary SDK; abandoned official binding).
3. **Google Sign-In** returning an ID token.
4. **Lottie** animation playing (Swift-only UI; compares directly with `SwiftBindings.Lottie` and `MPowerKit.Lottie.MaciOS`).
5. **RevenueCat** paywall fetching offerings (Swift; compares with Redth's Plugin.RevenueCat and the 2024 `Xamarin.RevenueCat.iOS`).
6. **Stripe PaymentSheet** presented in test mode (Swift/ObjC mixed, 14 frameworks; compares with SwiftBindings.Stripe). The repo currently reads and writes `PaymentSheet.Configuration` only.
7. **Facebook Login** (hits the same lag and `FBSDKCoreKit_Basics` rpath issues as NLI #96).
8. **Mapbox** map (Mapbox has the weakest existing support).
9. **ML Kit barcode scanning** (iOS side is the community-only part).

Android, in order: **RevenueCat**, **Stripe** (Compose-based PaymentSheet; our measurement bound 11,916 of 16,827 members and not usable `@Composable` parts, so the public claim must be scoped to what is callable),
**Mapbox**, **Facebook**, **Mixpanel/Amplitude/Auth0** (clean, popular enough for a "five lines" demo), and *not* Firebase/Maps/ML Kit where Microsoft's packages already win. Evidence: section 2.2.

### 5.5 Risks

| Risk | Evidence | Likelihood and timing | Mitigation |
|---|---|---|---|
| First-party Android generator closes the Kotlin gap | PRs #13581, #13582 merged 2026-11; #13583 open; net12.0-android | High for default args/value classes by .NET 12 (about Nov 2027) | Lean on declaration + closure resolution + report, not Kotlin shapes; re-measure with the .NET 12 previews |
| First-party declarative resolution (macios#26463, android#12495) lands | Proposals, milestone .NET 12, 1 to 3 comments, one maintainer sceptical | Medium, not before .NET 12 and phased (report-only first) | Keep item names aligned; position as the generator on top of those items; contribute to the discussion |
| Microsoft adopts or builds Swift binding generation | runtimelab branch inactive since 2025-04; runtime#95638 "Future" | Low before .NET 13 [inf] | Track |
| Community competitor (SwiftBindings) fills the same slot first | 101 stars, 32 releases, 18 contributors, v0.20.2 | Medium; strong momentum, but no SwiftPM declaration, pre-1.0 | Ship the declaration experience and a few verified libraries first; consider interop (accepting an xcframework as input) rather than competing on the generator itself |
| Xcode/Swift release breaks generation | Meta issues for Xcode 13/14/16 (150+ comments each); Xcode 27.2 workloads 2026-11-10; repo verified on 26.4 only | Certain, every September; patch releases in between | Test matrix on the newest and previous Xcode; cache key already includes Xcode build; ship a fast-follow policy |
| Vendor SDKs change layout (binary targets, plugins/macros) | repo refuses plugins/macros by design | Medium per library | `report.json` + known-good catalog; fail closed |
| Trust and supply chain | worm incidents in registries (not verified for NuGet); build-time download of third-party code | Medium reputational | Pin exact versions, hash locks, no script execution, document threat model |
| Windows-only developers cannot use the iOS half | Pair to Mac still bound by Xcode | Certain | Prebuilt NuGet of generated bindings; document |
| Apple privacy-manifest / App Store rules change again | ITMS-91061 wave 2024 | Medium | Verify archives with `altool`/validation (needs an Apple account; not run by the repo) |
| Scope creep: "bind everything" vs the entry points people use | repo's own entry-point rule | High | Keep entry-points as the acceptance list |

---

## 6. Where this contradicts or complicates what the repository's documents assume

1. `docs/design-notes.md` and `docs/design-android.md` say the declaration items "mirror" Microsoft's proposals (iOS: `AppleSwiftPackageReference`; Android: the proposal's name is `AndroidMavenDependency` while the Android design here uses `NativeBindingMavenDependency`). The proposal says its iOS item names are "provisional". Mirroring is harmless but should not be sold as compatibility. [src: [macios#26463](https://github.com/dotnet/macios/issues/26463)]
2. The documents do not mention `justinwojo/swift-dotnet-bindings`, the AdamE fork's Codex-assisted modernisation, `SPMResolver`, or that Objective Sharpie 27.2 was released on 2026-11-10. Anyone comparing will find them quickly; the "Objective Sharpie is dead" narrative is not safe to repeat.
3. The Android half's headline (Kotlin shapes via a Java facade) overlaps first-party generator work merged this week; the design treats Kotlin gaps as stable. They are not stable on `net12.0-android`. `docs/design-android.md` measured against Android packs 36.1.53 (.NET 10 line). [src: PRs]
4. The measurement counts libraries by "members bound" but the demand evidence says most Android Google/Firebase/Maps/ML Kit needs are already served by Microsoft packages that are current; the Android corpus (OkHttp, Retrofit, Glide, Lottie, GoogleMaps) is skewed to libraries Microsoft already ships or where demand is not visible. Several of the highest-demand Android gaps (Facebook, RevenueCat, Mapbox, Intercom, Stripe) are in the corpus only partly (RevenueCat, Stripe).
5. The repo's rule "never launch anything that contains vendor binaries, no keys or accounts" limits what can be proven publicly (a Firebase or Stripe end-to-end run needs a project, keys or test mode). The goal ("most used tool") needs those runs; this needs an owner decision, which only the owner can make.
6. `CLAUDE.md` states `net11.0-ios` apps cannot be built here because they need Xcode 27.2; macios released both `dotnet-10.0.1xx-xcode27.2` and `dotnet-11.0.1xx-xcode27.2` on 2026-11-10 ([releases](https://github.com/dotnet/macios/releases)). New Macs with current Xcode will be on 27.x; the verified toolchain (Xcode 26.4, .NET 10.0.303 SDK) is already one Xcode behind what users will have by now. [src]
7. Windows is not addressed in the design docs; 1.10 shows Windows/Pair-to-Mac is where many reports come from.
8. "Download counts" of Stripe on nuget.org (114.9M) look like a huge demand signal but belong to the server SDK `Stripe.net`; not mobile bindings.
9. The README says the item `NativeBindingSwiftPackage` accepts exact versions only; Microsoft's proposal (and SwiftPM users) expect ranges/up-to-next-major plus a lock. That is deliberate in the repo, but expect requests. [inf]

## 7. What I could not find out

- A representative survey of MAUI developers' native-library pain; real prevalence is unmeasured. All frequency statements are from threads and counts.
- Reddit and Discord discussions: not read (Reddit blocked/not searchable in my tools; one mirrored thread surfaced in a search). Microsoft Q&A question counts could not be queried; I cite individual threads only.
- Download counts per month (nuget.org shows totals only through the API I used); so "current" activity is inferred from publish dates.
- Whether Sharpie 27.2 handles Xcode 27 headers correctly, and whether a Microsoft statement of intent for Sharpie exists.
- Native versions for Google Mobile Ads, Braintree, ML Kit iOS (lag for those is therefore not given).
- Whether a .NET binding for Stripe Android exists under an unexpected package id; I searched a handful of ids.
- What the dotnetconf talk on binding native libraries says.
- Whether the Socket "Shai-Hulud" page concerns the NuGet package Plugin.Firebase (page returned HTTP 403).
- Any commercial offering: none found; the search is not exhaustive.
- Microsoft's actual plans or staffing for macios#26463/android#12495 beyond the issue text and one comment each.
- The real adoption of `swift-dotnet-bindings` beyond download counts (e.g. private use); 9.6k downloads of the template is the most direct number I have, and it includes CI restores.
- Timelines after .NET 12: nothing in public sources.
