# Trust: what this tool downloads and runs at build time

Draft (state of the code on 2026-11-28). Every statement is from the code in `src/` or from a named report. Where something was not examined, it says so.
Package: `NativeBinding.Build` 0.1.0 on nuget.org; repository: https://github.com/michalpobuta/NativeBinding. Audience: a reviewer deciding whether the tool may run in a company build.

The tool is a build-time code generator that compiles third-party code (iOS) or bundles and binds third-party archives (Android). You are asked to trust it, and the libraries you declare.
This page lists what it does so that you can check it, and what it does not do.

## Summary for a reviewer

| Question | Answer |
|---|---|
| What is installed? | One NuGet package (`NativeBinding.Build`): MSBuild files plus a .NET program, `nbtool`. Not signed, no provenance attestation. |
| What executes during the build? | `nbtool` (yours to audit), Apple's toolchain on iOS (`xcodebuild`, Swift tools), the JDK's `javac` and `dotnet build` on Android. **Nothing that was downloaded** (no script, binary or annotation processor of a declared library) is executed by the tool. |
| What is downloaded? | iOS: by SwiftPM, the declared package, its dependencies and binary targets. Android: by `nbtool`, POMs, Gradle module metadata and artifacts over HTTPS from Google Maven, Maven Central and repositories you name; plus the Microsoft binding packages through NuGet. |
| What is verified, and when? | Android: every file against the checksum its repository publishes at download, against the lock file at restore and build, and against the SHA-256 recorded at download each time it is used. iOS: SwiftPM's own checks, and the package graph pinned by revision in the lock file. |
| What is not protected? | Trust on first use of the lock file; the repositories' own integrity and the checksums served by the same host; Microsoft's NuGet packages as NuGet delivers them; the code of the libraries you compile or bundle; the package itself (unsigned). See "What is not protected". |
| Telemetry? | None. |

## What is installed

One NuGet package, `NativeBinding.Build` (`PackageType` MSBuildSdk + Dependency, `DevelopmentDependency`, MIT). It holds MSBuild props and targets (`build/`, `Sdk/`), a notices file
(`THIRD-PARTY-NOTICES.txt`) and a .NET program, `nbtool` (`tools/net11.0/`), built in Release without a PDB and without source-control metadata. `nbtool` has no NuGet dependencies.
On Android it loads Microsoft's class-file and Kotlin-metadata reader (`Xamarin.Android.Tools.Bytecode.dll` and `protobuf-net.dll`) at run time from the .NET for Android SDK pack installed on your machine; neither is part of the package.
The package's targets run `dotnet nbtool.dll` through the MSBuild `Exec` task during your build. As for any build package, whoever controls the package controls code that runs in your build.
The package is not signed and carries no provenance attestation at this draft; whether two builds of the same tag give identical `nbtool.dll` bytes was not verified (see `release-checklist.md`).

## What runs on iOS

All processes the tool starts go through one class (`Build/ProcessRunner.cs`), which also prints `NativeBinding: start <process> <first arguments>`
for each one at normal build verbosity. You can see them with `dotnet build -v:n`. They are:

| Process | Purpose |
|---|---|
| `xcodebuild` | builds a generated wrapper package that depends on the declared Swift package; this is where SwiftPM fetches the declared package and its dependencies (git clones, binary-artifact downloads) and compiles everything from source. Also `-create-xcframework` |
| `xcrun swift package dump-package` | reads the manifests of the checkouts (module and plugin/macro discovery). A manifest is Swift code that SwiftPM evaluates |
| `xcrun swift-api-digester`, `xcrun swift-symbolgraph-extract`, `clang` AST dump of C headers | Apple tools that read the compiled library's public API and the values of C enums |
| `dotnet build` | builds the generated binding project (Microsoft's `bgen` and the C# compiler) |
| `plutil`, `nm`, `otool`, `file`, `strip`, `install_name_tool`, `xcrun --sdk iphonesimulator --show-sdk-path` | inspection of build products and the SDK path; `strip -S` and `install_name_tool -delete_rpath` remove debug maps and build paths from the framework the tool itself built |
| `sample` | only when a build prints nothing for five minutes: a read-only sample of the stalled process, before it is killed |

Details of how they are called:

- Arguments are passed as an argument list; the tool does not run a shell. The MSBuild `Exec` that starts `nbtool` receives its arguments through a file (`args.txt`, one `name=value` per line) and the
  command line escapes the paths it contains, so no shell sees your item values (`docs/research/build-layer-hardening.md`, B6). The values are yours in any case.
- `xcodebuild` is called with its own derived-data and source-package directories inside the cache's temporary directory, with `-disablePackageRepositoryCache`
  and `-packageAuthorizationProvider netrc` (credentials from `~/.netrc` instead of the keychain; see `troubleshooting.md`). With a lock file it is also told to use only the pinned revisions
  (`-onlyUsePackageVersionsFromResolvedFile`).
- Before every child process the tool removes the environment variables `MSBUILD*`, `_MSBUILD*` and `DOTNET_HOST_PATH`, and sets `DOTNET_CLI_TELEMETRY_OPTOUT=1`,
  `DOTNET_NOLOGO=1`. Nothing else in your environment is changed.
- The tool **never** passes `-skipPackagePluginValidation` or `-skipMacroValidation`. A package whose requested products need a build plugin or macro is not
  built: the build fails with NB1001 and the text "needs the user's trust decision (not built)". There is no switch to approve it.
- It never launches the compiled library, the wrapper or any vendor binary during the build, and never runs a script or binary that came from a downloaded package. Binary targets
  (xcframeworks) are downloaded by SwiftPM, read for their module maps and linked or embedded as data. SwiftPM verifies the checksum a binary target declares in its manifest;
  that is SwiftPM's behaviour and was not tested in this repository.
- Compiling the library compiles the library's code, including any Objective-C, C and Swift it contains. That is what building a dependency means; the tool does not sandbox the compiler.
  The same holds for a package manifest, which SwiftPM evaluates as Swift code.

Network on iOS: only what SwiftPM does (the git hosts of the declared package and its dependencies, and binary-artifact hosts) and what NuGet does when it
restores. The iOS side of `nbtool` makes no HTTP request (the only HTTP client in the code is the Maven downloader).

## What runs on Android

**What is downloaded, and from where.** `nbtool` downloads POMs, Gradle module metadata and artifacts (`.jar`, `.aar`) over HTTPS from `https://dl.google.com/android/maven2/`,
`https://repo1.maven.org/maven2/` and any `https://` repository named in `Repository`, with the user agent `nativebinding/1`. Plain `http://` is refused. A local directory can be a repository.
No credentials are sent (a repository that needs a login does not work). The tool adds `PackageReference` items for Microsoft binding packages from a snapshot compiled into `nbtool`
(`Android/microsoft-packages.json`, from dotnet/android-libraries at a recorded commit); NuGet then restores them from your configured sources.

**What is verified, and when.**

1. *At download:* every file is compared with the checksum the repository publishes next to it (`.sha512`, `.sha256` or `.sha1`, the strongest found). A mismatch, or a checksum that cannot be read, is an error and
   nothing is cached. Google Maven and Maven Central must publish a checksum (else the download is refused); a repository you named that publishes none is accepted with warning `NB2017`. A file for which a repository publishes only an MD5 checksum (Maven Central does for a few old files) is checked against it and also reported with `NB2017`: MD5 shows an undamaged download, not an unchanged file.
   Only HTTP 404 means "not in this repository" (remembered for 24 hours); a 403 or any other failure stops the resolution instead of trying the next repository, so a transient error cannot move a
   coordinate to another source.
2. *At restore and build, against the lock file:* every file the plan was made from is recorded as `group:artifact:version/file` with its repository and SHA-256 in `NativeBinding.lock.json`. Other modules, other Microsoft packages
   or versions, a file from another repository, a file the record does not have, or other bytes for a recorded file stop the build with `NB2011`. In `locked` mode nothing is written.
3. *Every time a file is used:* a cached download is used only together with its download record and only while its bytes still have the SHA-256 it was downloaded with; a file is hashed again when it is copied into the
   binding project, bound, bundled, compiled against or read for the report. A modified file in the local cache stops the build (`NB2011`) and nothing made from it is generated, cached, referenced or packaged.
4. *Names from metadata:* group, artifact, version and file names that come from downloaded POMs, Gradle module files and their `files[].url` are validated (plain names only, no `..`, no separators), and every cache path is
   asserted to stay under its root; a violation is an error of the module whose metadata has it (`NB2006`). A plain `http://` redirect is not followed.
5. *The binding itself is deterministic:* two generations of the same declaration in two cache directories gave identical files (assembly, bundled archives, normalised sidecar `.aar`), and none contains a local path or user name.

**What executes at build time. Nothing that was downloaded.** The downloaded jars and `.aar` files are read by Microsoft's `class-parse` and generator, compiled against, and bundled into your app; they are not executed. In detail:

- `nbtool` compiles its generated facade classes with the JDK's `javac` and `-proc:none`, so an annotation processor registered in a class-path jar is not run.
- The SDK's own `javac` step (which compiles the Java callable wrappers against every bound jar) passes no `-proc:none`. Therefore `nbtool` removes annotation processor registrations (`META-INF/services/javax.annotation.processing.Processor`) from the
  bundled copies, including from inner jars, and lists the removals in `report.json` (`annotationProcessorRegistrationsRemoved`). This was measured with a bait archive.
- Jars that come from Microsoft's NuGet packages are not changed; what the SDK's `javac` does with them is the ordinary behaviour of any .NET for Android app build.
- R8 consumer rules: the SDK passes a bundled `.aar`'s `proguard.txt` to R8 in a Release build (measured), and R8 honours options that read or write files (measured on .NET 10:
  `-printconfiguration <path>` wrote its file). Measured on .NET 11 (Android workload 37.2.31): the SDK skips the whole file, with warning XA4322, when it contains one of the global options it refuses
  (`-dontobfuscate`, `-dontoptimize`, `-dump`, `-printconfiguration`, `-printmapping`, `-printseeds`, `-printusage`), and the file's `-keep` rules are lost with it (a non-public class that only such a rule names is not in the
  app's dex). From the bundled copies `nbtool` removes those seven options and every other option that reads or writes a file (`-include`, `-applymapping`, `-injars`, `-outjars`, `-libraryjars`, `-basedirectory`, the
  dictionaries) and every include written as `@file`, and lists them (`consumerRuleOptionsRemoved`); the rest of the file applies (the same class is in the dex, no XA4322). Other global options (`-dontshrink`, `-ignorewarnings`, …)
  are reported, not removed. The file is read as R8 reads it: `@file` is an include only at option position (start of the file or after a complete option) and goes with exactly its tokens; `@name` inside a
  class specification (`-keep @A class *`, after `extends`/`implements`, inside `{ … }`) is an annotation and is not touched. A rule file that cannot be followed this way is not bundled (error `NB2020`): an include
  could otherwise stay, or a keep rule could be lost. Until 2026-11-29 every line with a token starting with `@` was removed, which removed annotation-based keep rules of five corpus libraries.
  Consumer rules inside jars (`META-INF/proguard/`) are listed, not changed; whether the SDK feeds those to R8 was not measured.
- The nested binding project is restored and built with `dotnet restore` / `dotnet build`, which means NuGet restores Microsoft's binding packages. NuGet packages can carry MSBuild files that run in your build; these are Microsoft's packages and the
  same ones you would reference by hand.

**What a bundled archive can bring into your app, and where the report shows it.** A bundled `.aar` is merged into your app: its manifest (permissions, activities, services, receivers and `<provider>` entries, one of which can run library code at app
start before any of your code), native libraries (`jni/*.so`), resources and consumer rules. `report.json` has `bundledContents` (permissions, components with `exported` and authorities, native libraries, rule files, global rule options, per module), and the build prints one message
per binding with the same lists. Review them as you would review the dependency in a native Android app.

## What is not protected

- **Trust on first use.** The lock file protects against change after the first resolution. The first resolution of a declaration is checked against the checksums the repositories publish, which come from the same host as the files, and for a repository that
  publishes none (`NB2017`) it is not checked at all. Review the first lock file you commit (its diff is the list of every module and file your app will contain).
- **Microsoft's NuGet packages are trusted as NuGet delivers them.** The versions come from the snapshot compiled into `nbtool` and are recorded in the lock file, but their contents are not checked by this tool and the nested binding restore uses no `packages.lock.json`.
  Use your own NuGet configuration (package source mapping, a mirror) as for any dependency; the nested restore uses a generated `nuget.config` with the app's packages folder, restore sources and fallback folders (a package source mapping of the app is not carried over).
- **The libraries themselves.** The code of every library you declare is compiled (iOS) or bundled (Android) into your app. Their licences, vulnerabilities and behaviour are as trusted as any dependency you add. The tool does not sandbox the compiler or SwiftPM.
- **The package.** It is unsigned and has no provenance attestation or SBOM; it is not reproducibly built as far as verified.
- **Build-time code of SwiftPM packages.** A package manifest is Swift code evaluated by SwiftPM; plugins and macros are refused, manifests are not.
- **Non-Google, non-Central repositories** can serve whatever they like; the first download is accepted as it is (with `NB2017` when it has no checksum) and recorded.
- **Local-path packages and local Maven directories** are identified by content hash in the cache key, not recorded in the lock.
- **Not verified:** other Xcode or .NET SDK versions (including Xcode 27.2 and `net11.0-ios` GA), physical devices, Windows and Linux hosts, vendor back ends.

## What the tool does not do

- No telemetry, analytics or phone-home. There is no code that contacts a server of the authors (the only HTTP hosts in the code are the two Maven repositories and the ones you name).
  This was checked by searching the source for HTTP clients and for the word "telemetry".
- No language model on the build path. Generation is deterministic code.
- No `sudo`, no global installation, no writes by `nbtool` outside the cache directory, the project's `obj/` directory and `NativeBinding.lock.json`. The tools it starts keep their own caches (SwiftPM, NuGet, Xcode).
- No execution of downloaded scripts, binaries or annotation processors (see above), and no secrets are read by the tool itself (only SwiftPM reads `~/.netrc` when it authenticates).

## What is generated and how you can audit it

| What | Where |
|---|---|
| The exact inputs of the cache key | `<cache>/v1/<Id>-<20 hex>/key.txt` (tool hash, declaration, native configuration, pins hash, Xcode and Swift versions, SDK versions) |
| The resolved package revisions | `<cache>/v1/<Id>-.../pins.json` and `NativeBinding.lock.json` |
| The generated Swift wrapper | `<cache>/v1/<Id>-.../wrapper/NB<Id>/Sources/NB<Id>/Wrapper.swift` |
| The generated C# | `<cache>/v1/<Id>-.../binding-src/ApiDefinition.cs`, `StructsAndEnums.cs`, `<Id>.Binding.csproj` |
| Every process invocation and its output | `<cache>/v1/<Id>-.../logs/` and `nbtool.log`; `dotnet build -v:n` prints the start lines |
| What was bound and why not | `report.json` |
| Android: every downloaded file, its repository and SHA-256 | `NativeBinding.lock.json` (`android`), `plan.json` in the cache, `<file>.nbdownload` next to each cached download |
| Whether a build started any process | on a cache hit `dotnet build -v:n` shows no `NativeBinding: start` line (the repository's P4 step checks this) |

Reproduce a binding: delete the entry, build again, and compare. The Swift and C# sources, the binding assembly and the framework binary are byte-identical for the same input and toolchain and the same pinned graph
(`docs/research/build-layer-hardening.md`, B2; two generations in different directories and processes were compared); the `.resources.zip` archive differs only in the time stamps of its entries, and a Debug-configuration framework can still
name its build directory in compiler-generated messages. To audit the tool itself, build `nbtool` from source (`src/NativeBinding.Tool`, `src/NativeBinding.Build`) and compare behaviour; whether the published package is a byte-for-byte rebuild of the tagged source was not verified.

## Logs

`nbtool.log` and `logs/` contain the full output of `xcodebuild` and `dotnet build`, which include local paths (and with them your user name). Do not paste them into a public issue without reading them.
Neither tool writes credentials into those logs as far as the code shows, but the logs were not scanned for them.

## Reporting

Security problems: `SECURITY.md`.
