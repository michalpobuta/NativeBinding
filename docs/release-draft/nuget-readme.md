# NativeBinding.Build

Declare a native library in your .NET project file; `dotnet build` generates the .NET binding. Swift packages on iOS, Maven libraries on Android.
No binding project to maintain, no language model on the build path.

## Quick start (iOS)

```xml
<PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
<NativeBindingSwiftPackage Include="https://github.com/guoyingtao/Mantis" Version="3.1.1" Products="Mantis" />
```

Build with `dotnet build`. The binding is in the namespace `MantisBinding`. The first build of a package takes tens of seconds to
minutes; later builds take it from a cache and start no process.

## Quick start (Android)

```xml
<Sdk Name="NativeBinding.Build" Version="0.1.0" />
...
<NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0" />
```

On Android the package must be an MSBuild project SDK, not a `PackageReference`.

## What you need

- iOS: a Mac with Xcode (verified: Xcode 27.2 / Swift 6.4.2, .NET SDK 11.0.100 with the iOS workload 27.2.11039, `net11.0-ios`, CoreCLR, minimum iOS 17.0, arm64).
- Android: .NET SDK 11.0.100 with the Android workload 37.2.31, an Android SDK with platform 37 and a JDK 21 (verified on macOS).
- Exact library versions only. Windows can build the Android half only if you try it yourself (not verified); iOS generation needs a Mac.
- Commit `NativeBinding.lock.json`, which the first build writes next to your project: it pins the Swift package graph (iOS) and the Maven modules, Microsoft package versions and file hashes (Android).
  On CI build with `-p:NativeBindingLockMode=locked`.

## What you get, and what you do not

Every public declaration ends up in `report.json` as emitted, skipped (with the missing rule), dropped by the compile fallback (with the compiler error) or
excluded. In the repository's verification, 86.7 % (12398 of 14306) of the callable members of the Swift libraries were emitted;
the rest are skipped and listed, not guessed. The per-library table, what was run on a simulator or emulator and what was only compiled:
[supported libraries](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/supported-libraries.md).

Not verified: physical devices, Xcode versions other than 27.2 and .NET SDKs other than 11.0.100 (.NET 10 / Xcode 26.4 was verified until 2026-11-28, not any more), Windows and Linux hosts, vendor back ends with real keys, App Store submission.

## Trust

The tool runs `xcodebuild` and Swift's own tools on your Mac, downloads Swift packages through SwiftPM and Maven artifacts over HTTPS (checked against the published checksums
and the lock file, and again each time a cached file is used), never skips plugin or macro validation, executes nothing that was downloaded (no script, binary or annotation processor) and has no telemetry.
The package itself is not signed. Details: [TRUST.md](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/TRUST.md). Security reports: [SECURITY.md](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/SECURITY.md).

## Links

- Repository: https://github.com/michalpobuta/NativeBinding
- Getting started: [iOS](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/getting-started-ios.md), [Android](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/getting-started-android.md);
  [troubleshooting](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/troubleshooting.md), [FAQ](https://github.com/michalpobuta/NativeBinding/blob/main/docs/release-draft/faq.md)
- Issues: https://github.com/michalpobuta/NativeBinding/issues
- License: MIT (`PackageLicenseExpression` in the package)
