# Troubleshooting

Draft (state of the code on 2026-11-28). The project's public repository is https://github.com/michalpobuta/NativeBinding. Every code below is emitted by the
tool as an MSBuild error or warning of the form `error NBxxxx: <text>` with `NativeBinding` as the file. One declaration produces at
most one error; a failed generation is never cached, so the next build tries again. NB1xxx is the iOS side
(`NativeBindingSwiftPackage`), NB2xxx the Android side (`NativeBindingMavenDependency`).

## First, look here

| What | Where |
|---|---|
| The build output at normal verbosity | `dotnet build -v:n`: shows `NativeBinding: ...` lines and one `NativeBinding: start <process>` line for every process the tool starts |
| The log of a failed iOS generation | `obj/<configuration>/<tfm>/<rid>/nativebinding/<Id>/nbtool.log`, and `logs/` next to it (every xcodebuild and dotnet invocation with its output) |
| The log of a failed Android generation | the path printed in the NB2001 message |
| What was generated | the cache entry ("Look into the cache" below) and `report.json` |
| Start over | delete the cache directory (`~/Library/Caches/NativeBinding` by default on macOS) and `obj/`, `bin/`; the lock file stays (see "The lock file") |

## A download failed, or the Mac went to sleep

A build that is interrupted by sleep, a dropped connection or a timeout fails with the underlying error (iOS: `NB1001`, stage
`library-build`, with SwiftPM's message in the log; Android: an error naming the URL, `NB2006` while the closure is resolved). Nothing
half-finished is kept: an iOS cache entry appears only by one atomic rename when it is complete, an Android download is stored only after
its checksum check passed (and is used only while its bytes still match the SHA-256 recorded with it), and a failure is never cached.
**Keep the machine awake and build again.** Android downloads are retried twice by the tool itself before an error is reported.

## The lock file

One file, `NativeBinding.lock.json`, next to the project, for both platforms; **commit it**. The `ios` section pins the revisions of the
whole Swift package graph of each declaration; the `android` section pins the resolved Maven modules, the Microsoft package versions and
the SHA-256 and source repository of every downloaded file. Each side rewrites only its own section. The old lower-case name
`nativebinding.lock.json` is not read any more: rename the file or let the next build write a new one.

| | iOS | Android |
|---|---|---|
| First build | resolves the graph, writes the record | restore resolves, records, writes the file |
| Default mode `NativeBindingLockMode=update` | writes missing or stale records; a record made for another version or products is replaced; a record SwiftPM refuses is re-resolved and replaced, with a message | writes missing records; a record that differs from the resolution is `NB2011` (fail closed) |
| CI: `NativeBindingLockMode=locked` | never writes; a missing file, a missing or stale record, or pins SwiftPM refuses are `NB1007` | never writes; a missing or different record is `NB2011` |
| Accept an intended change | change the declaration (a stale record is replaced), or delete the declaration's entry under `ios.declarations` and build in `update` mode | delete the declaration's entry under `android` (key: the `Id`) and restore in `update` mode |
| Switch off | `NativeBindingUseLockFile=false` | same property |

After accepting a change, commit the new file. A lock file that cannot be parsed is `NB1007` / `NB2011`: delete it and build once to
write a new one.

## Error and warning codes: iOS (`NativeBindingSwiftPackage`)

### NB1000 internal error

Three different texts carry this code:

- `nbtool resolve exited with code N without reporting an error; its output is in the build log at normal verbosity.`
  The tool could not start or crashed before it wrote an error. Usual cause: `NativeBindingDotnet` or `NativeBindingToolPath`
  points to something that does not run. Run the build with `-v:n` and read the output of the `Exec` task.
- `<Id> (...): the binding build reported success but <Id>.Binding.dll was not found under <path>` (also for a group binding), or
  `unreadable graph.json in <entry>`. Generation said it succeeded and produced no assembly, or an entry is damaged. A defect in
  the tool: attach `nbtool.log` and `logs/`.
- `internal error in nbtool resolve: <exception>`. A defect in the tool: attach the full text.

### NB1001 generation failed

Text: `<Id> (<url> <version>): generating the binding failed: <why> (stage <stage>). First error: <compiler line>. Log: <path> (per-step logs: <path>)`.
The stage says where it stopped:

| Stage | Meaning | Usual cause and what to do |
|---|---|---|
| `library-build` | `xcodebuild` could not build the Swift package | The library does not compile with this Xcode or this minimum iOS version; read the first error in the message and `logs/`. Check the library's own requirements (Swift tools version, iOS deployment target) against yours. Network failures while fetching packages appear here too: build again |
| `library-build`: `needs the user's trust decision (not built)` | A package the requested products need declares a build plugin or a macro | The tool never skips plugin or macro validation (`-skipPackagePluginValidation` and `-skipMacroValidation` are never passed). Such a package is not built; use a product that does not need the plugin, or another package. There is no option to approve it from MSBuild |
| `library-build`: `xcodebuild stalled (no output for 5 min) and was killed; ... waiting for: ...` | A build step printed nothing for five minutes; the tool took a read-only sample of the process and killed it | When the message says SwiftPM is waiting for the keychain, see "Private packages and credentials" below. Other waits are reported as binary artifact download, package loading, or "unknown wait" with the path of the full sample |
| `library-build`: `xcodebuild timed out after 15 min` | Limit for a build step | Try again on a faster connection; a very large package may need more than 15 minutes (the limit is not configurable from MSBuild) |
| `api-dump` | No module found for the products, or `swift-api-digester` could not load a module | The message names the products. A product is not always a module: the tool looks at every target of the product, at binary targets with a module map and at forwarding targets. If the package has none of these, there is nothing to bind. `Modules="A;B"` on the item names modules explicitly |
| `wrapper-build` | The generated Swift wrapper does not compile and the compile errors cannot be attributed to a member | `compile errors outside any droppable member` or `fallback iteration limit reached`. This is a rule gap in the tool: report it with `logs/` |
| `xcframework`, `device-build` | `xcodebuild -create-xcframework` failed, or the device-slice build failed | Check that the matching SDK (iOS device) is installed in Xcode; read `logs/` |
| `binding-build` | The generated C# does not compile and the error cannot be attributed to a member | Same as `wrapper-build`: a rule gap; report it |

The failure's `report.json` is copied next to the log when one was written. `NB1001` is also raised when `xcodebuild` refuses the pins it
had just resolved, or when generating a shared framework for a group fails (the text then says so).

### NB1002 invalid declaration

The text names the item. Causes, each with the exact condition:

- `Include` empty.
- Control characters (line breaks, tabs) in `Include`, `Version`, `Products`, `Id`, `Modules` or `SwiftAdditions`.
- git URL without `Version`, or a `Version` that is not `x.y.z` (optionally with a pre-release or build suffix). Ranges, branches and tags such as `3.1` are refused on purpose (the cache key and reproducibility depend on an exact version).
- `Version` given for a local package (a local package is identified by its content).
- `Include` is not a URL and the directory has no `Package.swift`.
- `Products` missing.
- `Id` (given or derived) is not a valid C# identifier, or a name in `Modules` is not a module name. Set `Id` explicitly.
- `SwiftAdditions '<dir>'`: the directory does not exist, is a file or a symbolic link, cannot be read, contains a symbolic link,
  or has no `.swift` file; or `Modules` names `<Id>Additions`, the module the additions are compiled into.

### NB1003 RuntimeIdentifier not supported

`RuntimeIdentifier 'x' is not supported; NativeBinding builds arm64 only (iossimulator-arm64 or ios-arm64)`. An x64 simulator or a
universal build. Use an arm64 simulator or device runtime identifier.

### NB1004 timed out waiting for another build

`waited 120 min for another build generating the same binding (lock <path>)`. Two builds (two terminals, an IDE and a terminal, two
CI jobs on one cache) need the same cache entry; the second waits for the first. The lock is an exclusive file lock that the
operating system releases when the owning process dies, so a lock that never frees means a process that is still running (for example
a stalled `xcodebuild`). Find and stop it, then build again.

### NB1005 duplicate Id

Two `NativeBindingSwiftPackage` items have the same `Id`. By default the id comes from the last URL segment; set `Id` on one of them.

### NB1006 declarations that carry the same code but cannot be bound together

Declarations whose packages depend on the same Swift package are normally detected and built into one framework (no error, a
message names the group). `NB1006` is raised in three situations:

- `<A> and <B> both contain N type(s) (<kind>:<name> ...) that are not shared through the SwiftPM graph (for example a vendor binary that embeds the same library), so they cannot be bound in one framework.` Two copies of a class in one app would split its global state and break casts between the copies. Remove one of the declarations.
- `<A> and <B> link the same code (...) and must be bound in one framework, but they cannot be one graph: <why>`: the same package declared with two versions, or no version of a shared dependency that satisfies both. Use one version of the package, or declare the products of one package in one item (`Products="A;B"`).
- `the cached binding has no record of what its framework links (graph.json)`: delete that cache entry and build again.

### NB1007 lock file missing, stale or not honoured

Raised in `locked` mode (and for an unreadable lock file in any mode):

- `NativeBindingLockMode is locked but there is no lock file at <path>`: build once without `locked` and commit the file.
- `<Id>: the lock file ... has no record for this declaration` (with "its record was made for ..." when the declaration changed): build once in `update` mode and commit the file.
- `the pins of the lock file ... cannot be used`: a revision no longer exists or a manifest changed; build in `update` mode to re-resolve, review the diff of the lock file, commit it.
- `xcodebuild resolved other versions than the lock file pins although it was told to use only those; nothing cached`.
- `the lock file cannot be read (...)`: delete it and build once to write a new one.
- `NativeBindingLockMode '<x>' is not supported; use update or locked`.
- For a group: `the members disagree on <package> and the lock file has no record for the group`: build once in `update` mode.

### NB1008 reference assembly or configuration

- `the iOS reference assembly Microsoft.iOS.dll was not found (... at <path>)`: nbtool takes `Microsoft.iOS.dll` from the reference your
  project's iOS SDK pack resolved and has no fallback path. An unusual SDK layout, or a project in which the iOS workload is not
  installed, ends here. Check `dotnet workload list` and that the target framework is the one of the installed workload.
- `NativeBindingConfiguration '<x>' is not supported; use Debug or Release`.

### NB1009 (warning) other Apple platforms get no binding

`NativeBindingSwiftPackage items are bound for iOS only; the <tfm> target gets no binding`. A multi-targeted project that also targets
Mac Catalyst, macOS or tvOS. Guard the code that uses the generated namespace with `#if IOS` (otherwise those targets fail with `CS0246`).
The Android and Windows targets do not get this warning. (This code was `NB2001` in earlier drafts; `NB20xx` is the Android range.)

### NB1010 the SwiftAdditions do not compile

`<Id> (...): the SwiftAdditions (<dir>) do not compile: <dir>/<file>.swift:<line>:<column>: error: <message> | ... Nothing was
generated or cached.` The Swift compiler rejected a file of the item's `SwiftAdditions` (up to five errors in the message, all
of them in `nbtool.log` next to it). Fix your file and build again. The additions are your own code, so nothing is dropped from
them to make the build pass. The same code with `the SwiftAdditions (<dir>) cannot be used: ...` means that the library has a
module named `<Id>Additions` (the name the additions are compiled into; set another `Id`), that the files changed while the
build was copying them (build again), or `the SwiftAdditions declare members the library declares too: <Type>.<member> of the
SwiftAdditions and <Module>'s <Type>.<member> ...`: a member of an extension of a library type (or a global function, for a
module that has a type of its own name) that Swift cannot tell from the library's member inside the binding, because it has the
same name, argument labels and parameter types (also once defaulted arguments are left out), or is a property of the same
name. Swift would reject the library's call or silently call yours in its place, so the build stops instead of dropping or
replacing the library's member. Rename your member. A call of the library that becomes ambiguous with your code in any other
way stops the build the same way (`a call of the library inside the binding is ambiguous with a declaration of the
SwiftAdditions: ...`).

### NB1011 (warning) a declaration of the SwiftAdditions is not bound

`<Id>: <Id>Additions.<declaration> (<kind>) of the SwiftAdditions (<dir>) is not bound: <reason>. Report: <path>`. One warning
per declaration (at most 20, then a count). The usual rules apply to the additions: no generics, tuples or nested collections in
public signatures. Members of an extension of a library class, struct or enum are bound as members of its C# type; the reasons
for those that are not: `its C# name <Name> is taken by a member of <Type> itself` (the library's member keeps the name: rename
yours), `extension of <Type> of module <Module>, a type this binding does not wrap` (`extension String`, `extension UIView`),
`extension of the library protocol <P>`, `extension of the generic library type <T>` (also `constrained extension of ...`),
`extension of <Type>, which is not bound (...)` or `... which the compile fallback dropped from the binding`, `extension of the
error type <T>`, `type declared inside an extension of <Type>` (declare it at the top level), and, with the kind `Conformance`,
`conformance of <Type> to <P> added by an extension` (C# cannot pass the library value as that protocol). Write a free function
that takes the value instead.

Other messages about `SwiftAdditions`: a missing or empty directory is `NB1002`; additions on a declaration that has to be bound
together with another one are `NB1006` (`... but <Id> declares SwiftAdditions (<dir>), which NativeBinding does not support for
declarations bound together`).

## Error and warning codes: Android (`NativeBindingMavenDependency`)

| Code | Text starts with | Meaning and what to do |
|---|---|---|
| NB2000 | `internal error in nbtool android-resolve` or `nbtool android-resolve (plan) exited with code N without reporting an error` | Same as NB1000: a defect or a tool that could not start. Read the `-v:n` output |
| NB2001 | `<Id> (<group:artifact>): generating the binding failed: ... Log: <path>` | The binding project did not build. The compile fallback removes members and types that cause C# errors; the build fails when an error cannot be attributed to a member or the round limit is reached. A bare `csc exited with code 1` with no error text usually means the work path is too long (about 260 characters or more): shorten `NativeBindingCacheDir`. Otherwise report it with the log |
| NB2002 | `'<Include>': ...` | Invalid declaration: `Include` is not `group:artifact`; `Version` missing or not an exact release version (ranges and snapshots are refused); an `Exclude` entry that is not `group:artifact`; an `Id` that is not a C# identifier; a `JavaAdditions` directory that does not exist, is empty or cannot be read; an unknown shape in `NativeBindingAndroidFacades` (known: `companion`, `suspend`, `flow`, `defaults`, `none`); a repository that is `http://` (refused, use https) or a directory that does not exist; `NativeBindingLockMode` other than `update` or `locked` |
| NB2003 | `<Id>: <coordinates> would be bundled but the app already gets <package> through NuGet (duplicate classes); add an Exclude or remove the other reference` | A module the tool would bundle is already provided by a NuGet package your app references, by an `AndroidMavenLibrary` item, by an `AndroidLibrary` item with `JavaArtifact`, or by the binding of a project you reference. Two copies of the same classes fail at the dex step. Add `Exclude="group:artifact"` for that module, or remove the other reference. A third-party binding package without `artifact=` tags is not detected |
| NB2004 | `<Id>: timed out waiting for another build ...` | Same as NB1004, for the Android cache |
| NB2005 | `two NativeBindingMavenDependency items have the Id '<Id>'` | Set `Id` on one of them. Declarations that would bundle the same module are generated into one binding automatically; that is not an error |
| NB2006 | `<Id> (<group:artifact>): the dependency closure cannot be resolved: ...` | The tool could not read the POM or Gradle module metadata: a wrong coordinate or version, a repository that does not have it (try `Repository="Google;Central"`), no network or a server error (only HTTP 404 means "not in this repository"; a 403 or any other failure stops the resolution, it does not fall through to the next repository), a published checksum that does not match the download (`checksum mismatch for <url>`; nothing is cached), Google Maven or Maven Central publishing no checksum for a file (refused), two strict version constraints that conflict, or a metadata file that names a path outside the repository layout (refused). The message has the first three reasons |
| NB2007 | (not used) | No code in the tool emits it |
| NB2008 | `<Id> (<group:artifact>): no plan from restore; run a restore ...` | The build ran without the restore that plans the declaration. `dotnet build` restores by default; with `--no-restore` run a restore first. The same code is used when, after a second restore, the planned Microsoft packages are still not in `project.assets.json` (the message then points to the `not in project.assets.json` lines of the build log) |
| NB2009 | `the Microsoft packages of the NativeBindingMavenDependency items were restored now; some carry MSBuild build files that only the next build imports ... Build again` | The build restored packages late. Run the build again; later builds restore them normally |
| NB2010 | `NativeBindingMavenDependency needs NativeBinding.Build as an MSBuild SDK: replace the PackageReference with <Sdk Name="..." Version="..." />` | Use the SDK form (`<Sdk Name="NativeBinding.Build" Version="0.1.0" />`). NuGet restores a project without the targets of its packages |
| NB2011 | `<Id> (<group:artifact>): ... lock file <path>` or `... Nothing was generated or cached` | **The resolution or a file differs from the lock file, or a cached file was changed after it was downloaded.** The text says which: other modules or Microsoft packages, a file read from another repository, a file the record does not have, other bytes for a recorded file, or a file in the cache that no longer has the SHA-256 it was downloaded with. If the change is intended (new version, other repository), delete the declaration's entry under `android` in the lock file and restore, then commit the file; in `locked` mode nothing is written and a missing record is the same error. If it is not intended, treat it as a supply-chain event: delete the damaged file from `<cache>/android/v1/maven/` (or the whole cache) and build again, and find out who changed it. The lock file itself that cannot be parsed is this error too: delete it to write a new one |
| NB2012 | `<Id>: <module> needs Android API <n>, the app's SupportedOSPlatformVersion is <m>; raise it to <k>` | A bundled `.aar` declares a higher `minSdkVersion` than your app. Raise `SupportedOSPlatformVersion` |
| NB2013 (warning) | `<Id>: ...` naming two versions | A Microsoft package that the plan references binds an older version than the one declared (the declared library: `MicrosoftPackage="false"` on the item generates a binding of the declared version instead) or than a dependency's closure needs (a package that binds a newer version is only a build message, not a warning; the snapshot compiled into the tool has one version per package; add a newer published package as your own `PackageReference` if you need it). Every substitution is in `report.json` and the lock file |
| NB2014 (warning) | `<Id>: <module>: ...; the module is left out of the closure (Gradle would fail the resolution here)` | A module of the closure cannot be resolved (no version, not in any repository) and is left out; its classes are missing at run time unless the app gets them elsewhere. Add `Exclude="group:artifact"` to accept it (that silences the warning), or fix the declaration |
| NB2015 | (not used) | No code in the tool emits it |
| NB2016 (warning, error for listed types) | `<Id>: the compile fallback removed <n> public type(s) of the declared library ...` | The generated C# did not compile and the repair removed public types of the library you declared; the reason for each is in `report.json`. List a type you cannot do without in `NativeBindingAndroidRequiredTypes` to make its removal an error (`<Id>: the compile fallback removed <type>, which NativeBindingAndroidRequiredTypes lists`) |
| NB2017 (warning) | `<Id>: <n> file(s) were downloaded from a repository that publishes no checksum for them` | Only Google Maven and Maven Central must publish checksums (a download from them without one is refused). A repository you named that publishes none is accepted with this warning: the first download had nothing to be checked against, and its SHA-256 is recorded in the lock file from then on. Prefer a repository that publishes `.sha512`/`.sha256`/`.sha1` files. The second form, `<n> file(s) have only an MD5 checksum in their repository`, is the same warning for a file that was checked against an MD5 checksum because nothing stronger is published (Maven Central has a few such old files): nothing to do, apart from reviewing the lock file |
| NB2018 | `<Id>: <module> uses manifest placeholders that the app does not give a value for: <name> (<component>, <element>@<attribute>), ... set the property AndroidManifestPlaceholders ...` | A bundled `.aar`'s `AndroidManifest.xml` uses `${name}` placeholders (Gradle's `manifestPlaceholders`). Give each a value in the app project: `<AndroidManifestPlaceholders>name=value;other=value</AndroidManifestPlaceholders>` (the .NET for Android SDK's own property; its manifest merger applies it to library manifests too). The values are the library's configuration (its documentation names them). `${applicationId}` needs nothing. With `-p:` on the command line two pairs cannot be given (`%3B` makes them one pair); use the project file or an environment variable. NativeBinding checks only the names and never reads a value |
| NB2019 | `<Id>: the bundled <module> (<file>) cannot be read: it is not a readable zip archive (...)` or `its AndroidManifest.xml is not well-formed XML (...)` | The archive the lock file records is broken as published; NativeBinding does not bundle an archive whose manifest it cannot read, because its permissions, components, minimum API level and placeholders would go unchecked. Report it to the library's publisher; `Exclude` the module only if the app does not need it |
| NB2020 | `<Id>: the consumer rules of the bundled <module> (<file>, proguard.txt line <n>) cannot be followed: <reason>` | NativeBinding removes includes (`@file` at option position, `-include`) and options that read or write files from a bundled rule file, and finds them by position as R8 does. When it cannot follow the file (a `{` not closed, a `}` without its `{`, a token where an option is expected, an `@` after an option it does not know, where an annotation and an include look the same), it does not bundle the archive: an include could stay in it or a keep rule could be lost. Report it with the line; `Exclude` the module only if the app does not need it |
| NB2021 | `<Id> (<group:artifact>): javac rejected the JavaAdditions (<dir>): <dir>/<file>.java:<line>: error: <message> (symbol: ...)` | A file of the item's `JavaAdditions` does not compile against the library (up to five errors in the message, all in `nbtool.log`). Fix your file; nothing is generated or cached, and nothing is dropped from your code to make the build pass |
| NB2022 | `<Id> (<group:artifact>): the JavaAdditions (<dir>) declare classes that already exist: <class> (also in <module>) ...` | A class of your additions has the name of a class of the library's closure, of `android.jar`, of a facade NativeBinding generates, or is in NativeBinding's coroutine helper package `nativebinding.<id>`. Two classes of one name cannot be in one app; rename yours (the package is your choice) |
| NB2023 (warning) | `<Id>: <class.member> of the JavaAdditions (<dir>) is not bound: <reason>` or `the class <class> of the JavaAdditions ... is not in the binding` | The binder or the compile fallback left out a public member or class you wrote (for example a public method whose return type is not public). The reason is in `report.json` (`"additions": true`) |
| NB2024 | `<Id> (<group:artifact>): JavaAdditions (<dir>) cannot be used here: ...` | Either Microsoft publishes a binding package for the library, so NativeBinding generates no binding to compile the additions into: set `MicrosoftPackage="false"` on the item to generate a binding of the declared version (the additions are compiled into it), or remove `JavaAdditions`. Or the declaration shares bundled modules with another one and both are generated into one binding, which is not combined with `JavaAdditions`: move the additions to a declaration that shares nothing, or remove them |

## Messages from other tools that you may meet

These come from Microsoft's tools or NuGet, not from this tool. They are listed because the repository's measurements met them.

| Message | Where it was seen | Note |
|---|---|---|
| `NU1605` package downgrade | mixing MAUI-pinned and newer Microsoft binding packages (Retrofit, Coil in the measurement) | The tool raises direct references to the highest dependency in its snapshot to avoid this. If you add your own `PackageReference` with a lower version of a Microsoft binding package, you can cause it |
| `XA4215`, `XA1014` | two Microsoft packages or two jars that contain the same classes (OkHttp variants, duplicate bundled jars) | The tool plans around these; one seen with a hand-added package is yours to resolve |
| `... is defined multiple times` at the dex (d8) step | an older and a newer copy of a library in the app (fragment, fragment-ktx) | The tool aligns `-ktx` companions; a case outside its rules is a bug report |
| `BG8401`, `BG8605`, `BG8606` | generator warnings meaning "not bound" | Listed per member in the Android `report.json` |
| `CS0246` for `<Id>Binding` or a bound type | code that uses a binding in a target framework the tool does not touch (Mac Catalyst, `net11.0`, Android code in an iOS build) | Put the code in `#if IOS` / `#if ANDROID`. Only the iOS and Android target frameworks get bindings |
| `This version of .NET for iOS requires Xcode X` | the .NET iOS workload needs a specific Xcode | See below |
| `javac` error in `Xamarin.AndroidX.Paging.Runtime` 3.5.3 | an Android app that declares Intercom | Microsoft's package fails the same way in a probe app without this tool; not fixable from the declaration |

## Build situations

### Xcode and workload mismatch

Each .NET for iOS workload requires one Xcode; a mismatch stops before this tool runs
(`docs/research/adoption.md`, section 1.5). What the tool adds: the Xcode build, the Swift compiler version, the .NET SDK
version and the iOS SDK pack version are part of the cache key, read from files in `Xcode.app/Contents/version.plist` and the
toolchain. After an Xcode update the first build regenerates every declared binding (minutes per library, see
`getting-started-ios.md`); an update that changes none of these inputs does not.

- Verified: Xcode 27.2 (Swift 6.4.2) with the iOS workload 27.2.11039 and .NET SDK 11.0.100 (`net11.0-ios`, CoreCLR). Xcode 26.4 with .NET 10 was verified until 2026-11-28 and is not verified any more.
- An app built with the iOS 27 SDK needs a scene manifest and a scene delegate (MT7199); see `getting-started-ios.md`.
- Select the Xcode the workload wants with `xcode-select` (or `DEVELOPER_DIR`, which the tool honours) before building.

### Windows hosts

Not supported for iOS generation. The tool runs `xcodebuild` and Swift's own tools, which exist only on a Mac. With Visual Studio on Windows and
Pair to Mac the MSBuild evaluation of the iOS project runs on the Windows machine, where the tool cannot start these tools; this
combination was not tried in the repository. Build the iOS app on a Mac (locally or on a macOS CI runner). A cache directory copied from a Mac
to Windows does not help: the Xcode and SDK versions are part of the key and a Windows machine has no Xcode.
Android generation is Java-based and does not need Xcode. The default cache folder is chosen per host (`%LOCALAPPDATA%\NativeBinding` on
Windows, `$XDG_CACHE_HOME/NativeBinding` or `~/.cache/NativeBinding` on Linux), but **nothing was built on Windows or Linux**: those
paths and the host-dependent decisions (pack folder names, path separators) are covered by unit tests only. Keep the cache directory path short on
Windows (see NB2001).

### CI

- **Cache.** The directory to cache is `NativeBindingCacheDir` (default `~/Library/Caches/NativeBinding` on macOS; set it to a path inside the
  workspace or the CI cache directory with the environment variable `NATIVEBINDING_CACHE_DIR`). A restored entry is used only when its key matches:
  the same tool build, Xcode build, Swift version, SDK versions, native configuration, pins and declaration. Use a CI cache key that includes the Xcode
  build and the NuGet package version, otherwise a restored cache silently misses after a runner image update. A hit starts no process.
- **Lock file.** Commit `NativeBinding.lock.json` and build with `-p:NativeBindingLockMode=locked`, so that a build never changes the
  graph silently (`NB1007` / `NB2011` if the file is missing or stale).
- **First build on a clean runner** generates everything; budget minutes per library (`getting-started-ios.md`).
- **Runner images lag Xcode.** Hosted macOS runners may not have the Xcode your workload needs (`docs/research/adoption.md` 1.5 cites
  actions/runner-images#13453). Select the Xcode in a step before the build.
- **Disk.** A large library needs gigabytes of temporary space while it builds (Firebase is the largest in the repository's runs).
- **Several jobs on one cache** are safe: a second build of the same key waits for the first (NB1004 / NB2004 after two hours).

### Private packages and credentials

- **SwiftPM credentials.** By default the tool passes `-packageAuthorizationProvider netrc` to `xcodebuild`: credentials for package git
  hosts and for binary-artifact downloads are looked up in `~/.netrc`. This was introduced because SwiftPM's keychain lookup waits for
  a keychain decision that nobody can give in an unattended build (Amplitude and Adyen stalled this way; `docs/design-notes.md`, "The stall was the keychain").
  It changes where credentials are looked up and skips no validation.
  If your credentials live in the keychain, set `<NativeBindingPackageAuthorization>keychain</NativeBindingPackageAuthorization>`;
  the build may then wait for a keychain prompt and be killed after five minutes as a stall.
- **Private git packages.** Not verified in this repository. The declaration accepts `https://` and `git@` URLs; whether authentication
  works depends on SwiftPM and on `~/.netrc`, an SSH agent or your Git configuration. Test with a throwaway app.
- **Private Maven repositories.** The tool sends no credentials; an `https://` repository that needs a login does not work (a 401/403 is an error, not
  a fall-through). A repository can be a local directory in the standard Maven layout (`Repository="../my-m2"`): mirror the artifacts into one and declare it.
- **A corporate NuGet configuration (Android).** The nested restore of a generated binding project uses a generated `nuget.config` that lists
  the app's packages folder, then the app's restore sources and fallback folders. A package source mapping of the app is not carried over, and a
  corporate-mirror setup was not built here.

### A binding is missing in the IDE

Design-time builds only look the cache up. After adding a declaration, run one real `dotnet build`; the IDE then sees the binding
after it reloads the project. A miss during design time is a message, not an error.

### Look into the cache

`<cache>/v1/<Id>-<20 hex>/key.txt` lists the exact inputs of the key. `wrapper/` holds the generated Swift package, `binding-src/` the generated C#,
`logs/` the tool invocations, `files.txt` the hash of every file of `lib/`, `pins.json` the resolved package revisions. If an entry loses a file
(the system may clean `~/Library/Caches`), the next build reports `is not usable (missing lib/...)` and generates it again; you do not
have to delete anything. If you see `Library not loaded: @rpath/NB<Id>.framework` at launch anyway, delete the entry's directory and build again, and report it.
For Android, `<cache>/android/v1/` holds `plans/`, `maven/` and the bindings.

### Debug and Release

The native code is built in Debug only for your app's `Debug` configuration; every other configuration (Release, App Store, a custom name)
gets the optimized build with `DEBUG` undefined. The two are separate cache entries, so the first build of each configuration generates.
`NativeBindingConfiguration=Debug|Release` overrides the mapping; any other value is `NB1008`. If you want to know what you shipped,
`strings` of the framework binary in the app bundle shows no debug-only symbols in a Release build.

## Known issues that are not fixed

- An iOS app built once with a `Main` that does not use a declared binding, then edited to use it, can crash at launch with
  `Failed to load AOT module '<Id>.Binding' while running in aot-only mode` ("out of date"); the same was seen once after an incremental rebuild of a
  Mapbox sample. Cause not investigated. A clean rebuild runs: delete `obj/` and `bin/`.
- A binding build path longer than about 260 characters fails with a bare NB2001 (see above).
- `.resources.zip` archives of two generations of one declaration differ in the time stamps of their entries (contents identical).
- Android: `Auth0` needs its manifest placeholders (`auth0Domain`, `auth0Scheme`) in `AndroidManifestPlaceholders` (NB2018 says so);
  `Intercom` does not build because of a Microsoft package.
  See `getting-started-android.md`, section 9.

## Reporting a problem

Open an issue at https://github.com/michalpobuta/NativeBinding/issues with: the `NB` code and text, the declaration, `dotnet --info`, `xcodebuild -version`, the
`nbtool.log` of the failure, and the `report.json` lines of any member you expected. Read the logs before attaching them: they contain local
paths. Do not attach files that contain credentials; see `SECURITY.md` for vulnerabilities.
