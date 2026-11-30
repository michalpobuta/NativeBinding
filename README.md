# NativeBinding

**Declare a native library in your `.csproj`. `dotnet build` gives you the C# binding.**

No binding project to maintain, no hand-written `ApiDefinition.cs`, no `Metadata.xml`. One line per library, for
**iOS** (Swift packages, including vendor SDKs that ship as binary frameworks) and **Android** (Maven libraries), in
.NET MAUI and in plain .NET for iOS / Android apps.

```xml
<!-- iOS: a Swift package -->
<NativeBindingSwiftPackage Include="https://github.com/guoyingtao/Mantis" Version="3.1.1" Products="Mantis" />

<!-- Android: a Maven library -->
<NativeBindingMavenDependency Include="io.coil-kt.coil3:coil" Version="3.6.3" />
```

```csharp
// iOS: a Swift screen presented from C#, its Swift delegate implemented in C#
var crop = MantisGlobals.CropViewController(image);
crop.Delegate = handler;
rootViewController.PresentViewController(crop, true, null);

// Android: a Kotlin suspend function as an awaitable, cancellable Task
IImageResult result = await loader.ExecuteAsync(request, cancellationToken);
```

> **Status: pre-release (0.1.0).** The package is not on nuget.org yet; you build it from this repository with one
> command (see [Try it](#try-it)). Everything on this page comes from this repository's own test run on one Mac
> (.NET SDK 11.0.100, Xcode 27.2), on the iOS simulator and an Android emulator. Not yet tried: a physical device, a
> Windows or Linux host, real vendor keys. Start with a throwaway app.

## Why

Using a native SDK from .NET usually means one binding project per library, and somebody who keeps it alive:

- For a **Swift** library the usual route is a hand-written wrapper that exposes it to Objective-C, an xcframework
  built in Xcode, and an `ApiDefinition.cs` for it (drafted by Objective Sharpie, then corrected by hand).
- For a **Kotlin** library the Java binder gets you most of the way, but `suspend` functions, `Flow`s, companion
  objects and default arguments arrive as raw JVM shapes or not at all, and the gaps are closed by hand.
- Every new version of the library repeats the work.

NativeBinding does that work during the build, from one line in the project file.

## What you get

- **One line per library.** Updating the library is changing a version number.
- **Swift first on iOS.** Pure Swift packages and vendor SDKs made of Objective-C or prebuilt xcframeworks (Google
  Maps, Firebase, OneSignal, …) are declared the same way. Swift classes, structs, enums and protocols become C#
  types; `async` becomes a `Task`, `throws` an `out NSError`, closures `Action` / `Func`; a Swift delegate protocol is
  a C# class you derive from.
- **Kotlin as C# on Android.**

  | Kotlin | C# |
  |---|---|
  | `suspend fun execute(request): ImageResult` | `await loader.ExecuteAsync(request, cancellationToken)` |
  | `fun events(): Flow<MixpanelEvent>` | `await foreach (var e in bridge.Events().AsAsyncEnumerable<MixpanelEvent>(token))` |
  | `companion object { fun create(name: String) }` | `GreeterCompanion.Create("Hi")` |
  | `fun copy(userId: String? = …, deviceId: String? = …)` | `identity.Copy()`, `identity.Copy("new-user")` |

- **Reproducible.** `NativeBinding.lock.json` pins every Swift package revision and every Maven file by SHA-256. The
  same input and toolchain give the same bytes, and a locked mode for CI fails instead of resolving again.
- **Fast after the first build.** Bindings are cached per declaration. On the reference Mac the first build of an app
  with two Swift packages took 35 s, the next build with nothing changed 1.4 s.
- **Nothing hidden.** Every public member of the library is listed in `report.json` as bound or not bound, with the
  reason. A member without a rule is skipped and reported, never guessed. No language model runs in the build.
- **Downloaded code is compiled, not run.** Swift packages whose build needs a plugin or a macro are refused, and
  annotation processors registered in the Java libraries NativeBinding bundles are removed before anything compiles.

## Try it

You need .NET SDK 11.0.100 with the `ios`, `android` and `maui` workloads; for iOS a Mac with Xcode 27.2; for Android
the Android SDK platform 37 and a JDK 21. These are the versions the test run used; nothing else has been tried.

**1. Build the package** (until it is published):

```bash
dotnet pack src/NativeBinding.Build
```

This writes `NativeBinding.Build.0.1.0.nupkg` into `.work/feed/`. Add that folder to your app's NuGet sources, for
example in a `nuget.config` next to the app (the samples use [`tests/declared/nuget.config`](tests/declared/nuget.config)):

```xml
<add key="nativebinding-local" value="/path/to/this/repository/.work/feed" />
```

**2a. iOS: declare a Swift package**

```xml
<ItemGroup>
  <PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
  <NativeBindingSwiftPackage Include="https://github.com/guoyingtao/Mantis" Version="3.1.1" Products="Mantis" />
</ItemGroup>
```

```bash
dotnet build -f net11.0-ios
```

```csharp
using MantisBinding;
using UIKit;

class CropHandler : CropViewControllerDelegate
{
    public override void CropViewControllerDidCrop(CropViewController controller, UIImage cropped,
        Transformation transformation, CropInfo cropInfo)
    {
        // cropped is a UIImage; cropInfo.CropSize is a struct handed over from Swift
    }

    public override void CropViewControllerDidCancel(CropViewController controller, UIImage original) { }
}

// keep the handler in a field: the library holds its delegate weakly
var crop = MantisGlobals.CropViewController(image);   // a global Swift function is a static of <Id>Globals
crop.Delegate = handler;
rootViewController.PresentViewController(crop, true, null);
```

Full walk-through: [Getting started on iOS](docs/release-draft/getting-started-ios.md).

**2b. Android: declare a Maven library**

On Android the package is referenced as an MSBuild SDK (one line at the top of the project), not as a
`PackageReference`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  ...
  <ItemGroup>
    <NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0" />
  </ItemGroup>
</Project>
```

```bash
dotnet build -f net11.0-android
```

```csharp
using Com.Mixpanel.Android.Mpmetrics;
using Org.Json;

var mp = MixpanelAPI.GetInstance(Android.App.Application.Context, "<your project token>", false);
mp.Identify("some-user");

var props = new JSONObject();
props.Put("plan", "free");
mp.Track("app_opened", props);
```

Full walk-through: [Getting started on Android](docs/release-draft/getting-started-android.md).

**Both platforms in one project.** Use the `<Sdk … />` line and declare both kinds of items; the iOS build gets the
Swift binding and the Android build the Maven binding (sample: [`tests/declared/BothPlatforms`](tests/declared/BothPlatforms)).
Code that uses a binding belongs in `#if IOS` / `#if ANDROID` or in the platform folders.

## Tested libraries

Results of the latest full run (2026-11-30). Per library, with member counts and the reasons for what is not bound:
[supported libraries](docs/release-draft/supported-libraries.md).

| | Libraries | Result |
|---|---|---|
| **iOS, Swift packages** (15) | Alamofire, Kingfisher, Nuke, Lottie, Stripe, Adyen, Stream Chat, RevenueCat, Mixpanel, Amplitude, Auth0, KeychainAccess, Mantis, FloatingPanel, WhatsNewKit | all generate and compile; 12,398 of 14,306 public members bound (86.7 %); seven of them also run in test apps on the simulator |
| **iOS, vendor SDKs** (8) | Google Maps, Firebase, AppsFlyer, OneSignal, Google Sign-In, Facebook, Mapbox, Intercom | all generate, compile and link; ten test apps start on the simulator with made-up keys and pass 165 of 165 checks |
| **Android** (16) | OkHttp, Retrofit, Coil, Glide, Lottie, Mixpanel, Amplitude, Auth0, Stripe, RevenueCat, Stream Chat, Adyen, Google Maps, AppsFlyer, OneSignal, Firebase | 16 of 16 apps build; 50,091 of 64,117 public members usable from C#; six of them also run on the emulator with made-up keys |
| **Android, further** (5) | Google Sign-In, ML Kit, Facebook, Mapbox, Intercom | 4 of 5 apps build (Intercom fails in one of Microsoft's AndroidX binding packages); Facebook also runs on the emulator |

The calls each vendor's getting-started guide needs first are checked separately: 179 of 179 are bound on iOS; on
Android 108 of 117 for the sixteen libraries and 29 of 40 for the further five.

## How it works

**iOS.** The build fetches and compiles the Swift package with `xcodebuild`, reads its public API with Swift's own
tools, generates a thin Swift wrapper that exposes that API through `@objc`, builds wrapper and library into one
xcframework, and generates the binding that Microsoft's `bgen` compiles into `<Id>.Binding.dll`. Members the Swift
or C# compiler rejects are dropped one by one and recorded.

**Android.** The build resolves the library's dependency closure from Maven metadata (no Gradle), maps each
dependency to Microsoft's binding package where one exists and bundles the rest, binds the bundled code with
Microsoft's Java binder, and adds generated facades for the Kotlin shapes above. When Microsoft already publishes a
binding package for the declared library itself (OkHttp, Glide, Firebase, …), that package is referenced and nothing
is generated.

Design and the evidence behind each rule: [`docs/design.md`](docs/design.md),
[`docs/design-android.md`](docs/design-android.md), [`docs/design-notes.md`](docs/design-notes.md).

## What it does not do

- **Generating an iOS binding needs a Mac with Xcode.** Only iOS on arm64 is bound; Mac Catalyst, tvOS and macOS are not.
- **Not every Swift shape has a rule.** Generic types and methods, metatypes, Combine and `AsyncSequence` types and
  most of SwiftUI are skipped (a public non-generic SwiftUI view is available as a hosting view controller).
- **Swift packages that need a build plugin or a macro are refused**, because building them would run downloaded code.
- **Kotlin `@Composable` and `inline reified` functions are not bound.** Types that Microsoft's Java binder cannot
  bind are left out and listed; in large Kotlin libraries that is a noticeable share (Stripe: 12,295 of 16,864
  members usable).
- **Where Microsoft publishes the binding, you get Microsoft's binding**, wired up by the same one-line declaration,
  at the version Microsoft's package binds (the build warns when that is older than the one you declared).
- **Nothing that needs a real key or an account has been exercised**: sign-in, push, payments, map tiles.

More in the [FAQ](docs/release-draft/faq.md), including how this compares with Objective Sharpie, Native Library
Interop ("slim bindings") and `AndroidMavenLibrary`.

## When something is not bound

`report.json` says which member is missing and why. When you need it anyway, write a few lines in the library's own
language next to your app that expose it in a simple shape (a struct instead of a tuple, a function specialised for one
type, a static method instead of a companion member). The build compiles them with the library and binds them into the
same binding, with the same rules; the library's types in their signatures are the binding's C# types.

```xml
<!-- iOS: Swift files in Native/KeychainAdditions, compiled as the module KeychainAccessAdditions -->
<NativeBindingSwiftPackage Include="https://github.com/kishikawakatsumi/KeychainAccess" Version="4.2.2"
                           Products="KeychainAccess" SwiftAdditions="Native/KeychainAdditions" />

<!-- Android: Java files in Native/MixpanelAdditions (Java only: no Kotlin compiler is used) -->
<NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0"
                              JavaAdditions="Native/MixpanelAdditions" />
```

On iOS the additions may also extend a library type the way Swift code usually does (`extension Keychain { public func
allEntries() -> [KeychainEntry] … }`): the extension's members become members of the library's C# type
(`keychain.AllEntries()`, a static member as `Keychain.Shared(…)`), and they never rename or replace a member of the
library (an additions member Swift could confuse with one of the library's stops the build, NB1010).

A compile error in your additions stops the build with the file and line (NB1010, NB2021); a declaration of yours that
gets no binding is a warning (NB1011, NB2023). Details: [iOS reference](docs/reference-ios.md#when-something-is-not-bound-swiftadditions),
[Android reference](docs/reference-android.md#when-something-is-not-bound-javaadditions).

## Documentation

| | |
|---|---|
| [Getting started on iOS](docs/release-draft/getting-started-ios.md) | from an empty MAUI app to a call into a Swift package |
| [Getting started on Android](docs/release-draft/getting-started-android.md) | from an empty MAUI app to a call into a Maven library |
| [iOS reference](docs/reference-ios.md) | item metadata, properties, vendor SDKs, error codes, `nbtool generate`, what C# sees |
| [Android reference](docs/reference-android.md) | item metadata, properties, lock file, Kotlin facades, R8, error codes |
| [Supported libraries](docs/release-draft/supported-libraries.md) | every tested library with its numbers |
| [Troubleshooting](docs/release-draft/troubleshooting.md) | every error and warning code, CI, credentials, the cache |
| [FAQ](docs/release-draft/faq.md) | readiness, comparisons, the lock file, licences |
| [What runs on your machine](docs/release-draft/TRUST.md) | for a security review: what is downloaded, compiled and executed |
| [`report.json` format](docs/report-format.md) | every field of the report |
| [Working on NativeBinding](docs/development.md) | this repository's toolchain, `scripts/verify.sh`, layout |

The pages under `docs/release-draft/` are drafts for the first public release and still carry a few placeholders
(`<package-id>`, `<repository-url>`).

## Build and verify from source

```bash
dotnet test tests/NativeBinding.Tool.Tests     # unit, golden and determinism tests
scripts/verify.sh                              # generates, builds and runs the corpus (long; needs the toolchain above)
```

What the run covers and how to run parts of it: [Working on NativeBinding](docs/development.md). Its latest results:
[`verification/summary.md`](verification/summary.md).

## License

See [`LICENSE`](LICENSE).
