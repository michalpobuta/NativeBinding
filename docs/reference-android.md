# Android reference: `NativeBindingMavenDependency`

Everything the Android half does, in one place: the item and its metadata, what a build does, properties, the lock
file, Kotlin facades (suspend, Flow, companion, default arguments), manifest placeholders, R8 rules, error and warning
codes. For a walk-through from an empty app, read
[`release-draft/getting-started-android.md`](release-draft/getting-started-android.md) first; the overview is the
repository's [`README.md`](../README.md). (This text was the Android part of the README until 2026-11-30.)

## Declare a Maven library

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  ...
  <ItemGroup>
    <NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0" />
    <NativeBindingMavenDependency Include="io.coil-kt.coil3:coil" Version="3.6.3" />
  </ItemGroup>
</Project>
```

For Android, NativeBinding.Build is referenced as an MSBuild project SDK (`<Sdk Name=… />`, the same package), not as a
PackageReference: NuGet restores a project without the targets of its packages, and the Microsoft packages a Maven
closure needs must be part of the restore (a PackageReference alone gives NB2010; details in `docs/design-notes.md`).

Only the Android target framework is touched (a project that multi-targets iOS and Android may declare both Swift
packages and Maven libraries). A plain `dotnet build`:

1. resolves the dependency closure of each declaration from POMs and Gradle module metadata (Kotlin Multiplatform
   modules are followed to their Android variant), without Gradle;
2. maps every module of the closure to a Microsoft binding package (a pinned snapshot of dotnet/android-libraries
   `config.json` and nuget.org, compiled into nbtool; refreshed with `scripts/update_android_packages.py`) or bundles it;
   the Microsoft packages are added as PackageReferences during the app's own restore (the SDK's target runs before
   NuGet collects them);
3. **when Microsoft publishes a binding package for the declared library itself** (OkHttp, Retrofit, Glide, Lottie,
   Google Maps, Firebase, …), references that package and generates nothing; the report then compares the library's
   public members with what Microsoft's assemblies bind;
4. otherwise binds the bundled modules with Microsoft's binder (class-parse, generator) in a generated binding project,
   with a deterministic compile fallback (repairs for covariant interface returns and namespace clashes, removal of the
   member or type above any other C# error), plus generated facades:
   - **companion objects**: the generator skips a Kotlin `Companion` field (BG8401), so its members get static Java
     methods in `<Outer>Companion` (`GreeterCompanion.Create(...)`),
   - **suspend functions**: `NameAsync(..., CancellationToken cancellationToken = default)` returning `Task` / `Task<T>`
     (the shape of dotnet/android#13583), with `T` the bound C# type of the Kotlin result where one exists; the
     Task completes when Kotlin does (cancellation below); Kotlin exceptions arrive as the bound Java exception types;
     `@JvmSynthetic` functions (public Kotlin API hidden from Java) are reached through a generated reflection facade,
     on their own type (`CoroutinesExtensionsCommonKt.AwaitOfferingsAsync(purchases)`),
   - **Flow**: `flow.AsAsyncEnumerable()` / `AsAsyncEnumerable<T>()` (namespace `<Id>Binding`), items in emission
     order, collected on `Dispatchers.Default` with back-pressure (the collector waits until the loop has taken the
     item; `AsAsyncEnumerable(bufferCapacity)` lets it run ahead), the iteration ending or its token cancels the collection;
5. adds `<Id>.Binding.dll` as a reference; the Android SDK packs its sidecar `<Id>.Binding.aar` (the bundled Java code).

| Item metadata | Meaning |
|---|---|
| `Include` | `group:artifact` |
| `Version` | exact release version (ranges and snapshots are refused) |
| `Repository` | `Google`, `Central`, an https URL or a local directory, `;`-separated; default Google then Central |
| `Id` | binding id (assembly `<Id>.Binding`, facade namespace `<Id>Binding`); default from the artifact id |
| `Exclude` | `group:artifact;…` removed from the closure |
| `MicrosoftPackage` | `false`: generate a binding of the declared version even when Microsoft publishes a binding package for the library |
| `JavaAdditions` | a directory (relative to the project) with Java files of your own, compiled against the library and bound into the same binding; see "When something is not bound" below |

| Property | Default |
|---|---|
| `NativeBindingAndroidFacades` | `companion;suspend;flow;defaults` (a shape the installed binder handles itself can be switched off; `none` switches all off; `defaults` is the shortened forms of Kotlin default arguments, below) |
| `NativeBindingLockFile` | `NativeBinding.lock.json` next to the project, section `android` (the same file as the iOS side's, see `docs/reference-ios.md`); `NativeBindingUseLockFile=false`: no lock file |
| `NativeBindingLockMode` | `update` (default: the restore records new declarations); `locked` (CI: nothing is written, a missing or different record is NB2011) |
| `NativeBindingAndroidRequiredTypes` | Java type names (`;`-separated) whose removal by the compile fallback is an error (NB2016); otherwise a removed public type of the declared library is a warning |

**Lock file.** At the first restore, each declaration's resolved modules, the Microsoft packages its plan references
(and the modules those packages bind at another version than the closure asks for), and every remote file the plan was
made from (POMs, Gradle module files, the bundled or measured `.aar`/`.jar` files) are recorded in the `android` section
of `NativeBinding.lock.json`, each file by `group:artifact:version/file` with the repository it came from and its
SHA-256; commit it. A later restore or build stops with NB2011 (fail closed) when the resolution gives other modules or
Microsoft packages, reads a file from another repository, reads a file the record does not have, or reads other bytes for
a recorded file. Every file is also compared with the SHA-256 of the plan (which the lock file has checked) at the moment
it is used (copied, the copy hashed, then bound, bundled, compiled against or read for the report), so bytes changed in
the cache after the restore are NB2011 as well, and nothing made from them is generated, cached, referenced or packaged.
A plan is cached only after its lock check, and a cached download is used only while it has the SHA-256 it was downloaded
with, so putting the right bytes back is enough for the next build. To accept an intended change, delete the
declaration's entry (`"android"` → `"<Id>"`) and restore. `NativeBindingLockMode=locked` (CI) never writes the file: a
declaration without a record, or with a different one, is NB2011. Declarations generated together (they bundle a common
module) get one more entry, named after their joined Ids. The restores of several Android target frameworks share the
file; an entry stays while one of the project's Android target frameworks declares it. Every download is checked against
the checksum the repository publishes next to it (`.sha512`, `.sha256` or `.sha1`, the strongest found); a mismatch is an
error and nothing is cached; Google Maven and Maven Central must publish one, a download from another repository without
one is accepted with warning NB2017. Where a repository publishes only an MD5 checksum for a file (Maven Central does
for a few old ones), the download is checked against that and reported with the same warning: MD5 shows an undamaged
download, not an unchanged file. Only HTTP 404 means "not in this repository" (remembered for 24 hours); 403 or any
other failure stops the resolution instead of trying the next repository. Local repositories are not recorded (their
content hash is part of the cache keys). The file has one section per platform.

**Another version than declared.** When Microsoft's package for the declared library binds an older version (googleid
1.2.1 → 1.1.0, Glide 5.0.10 → 5.0.9), the build warns with NB2013 naming both versions; `MicrosoftPackage="false"` on the
item generates a binding of the declared version instead. A dependency that the app gets from a Microsoft package binding
an older version than the closure needs (emoji2 1.4.0 → 1.2.0) is NB2013 too (the pinned snapshot has one version per
package; a newer published one can be added as a PackageReference). Every substitution is in `report.json` and the lock.

**Suspend functions: threads and cancellation.** A call made on the UI thread runs with `Dispatchers.Main.immediate`
(Kotlin code may touch views after a suspension); a call made on any other thread runs with `Dispatchers.Default`; the
C# code after `await` returns to the caller's context as usual. A token that is already cancelled starts nothing.
Cancelling it later asks Kotlin to cancel (the Job, from a thread-pool thread); the Task becomes Canceled only when
Kotlin has stopped, and gets the real result when the work was not cancellable (a purchase that already went through is
reported as done, not as cancelled). Without kotlinx.coroutines in the library's closure a running call cannot be
cancelled. To stop waiting without stopping Kotlin, use `task.WaitAsync(token)`. Apps shrunk with R8 need nothing extra:
the binding carries keep rules for the members its facades call by name.

**Nothing downloaded runs at build time.** nbtool compiles the facades itself with `javac -proc:none` (the SDK's own
`javac` step passes no `-proc:none`, so an annotation processor registered in a class-path jar would run), and removes
annotation processor registrations (`META-INF/services/javax.annotation.processing.Processor`) from the bundled copies,
so that the app build's `javac` (the SDK's, which compiles the Java callable wrappers against every bound jar) cannot
discover one either; the report lists what was removed. Jars that come from Microsoft's NuGet packages are not changed:
what the SDK's `javac` does with them is the ordinary behaviour of any .NET for Android app build.

**Manifest placeholders.** A bundled library whose `AndroidManifest.xml` uses Gradle-style placeholders (`${name}`;
Auth0's redirect activity uses `${auth0Domain}` and `${auth0Scheme}`) needs a value for each name, given in the app
project through the .NET for Android SDK's own property `AndroidManifestPlaceholders` (`name=value` pairs separated by
`;`); the SDK's manifest merger applies it to the bundled manifests as well. Example with made-up values:
`<AndroidManifestPlaceholders>auth0Domain=example.invalid;auth0Scheme=demo</AndroidManifestPlaceholders>`.
`${applicationId}` needs nothing (the merger fills in the app's `ApplicationId`). Before generating, NativeBinding reads
the bundled manifests and stops with NB2018, naming each placeholder without a value and where it is used, instead of
the merger's later XAAMM0000; the targets pass it only the names that have a non-empty value, so NativeBinding never
sees, stores or forwards a value, and no value is part of the lock file or a cache key. `report.json` lists the
placeholders (`bundledContents.manifestPlaceholders`). On the `dotnet build` command line, `-p:` cannot carry two pairs:
with `%3B` between them the SDK (and the check) sees one pair; use the project file or an environment variable. Libraries
taken from Microsoft packages are not checked (the SDK's XAAMM0000 applies). A bundled archive that is not a readable zip
or whose `AndroidManifest.xml` is not well-formed XML is NB2019 (nothing of it would be checked otherwise).

**R8 consumer rules.** The SDK passes a bundled `.aar`'s `proguard.txt` to R8 in a Release build, but skips the whole
file (warning XA4322, with its `-keep` rules) when it has one of the global options it refuses (`-dontobfuscate`,
`-dontoptimize`, `-dump`, `-printconfiguration`, `-printmapping`, `-printseeds`, `-printusage`; measured on .NET 11).
NativeBinding removes those seven, and every other option that reads or writes a file, from the bundled copies and
lists them (`consumerRuleOptionsRemoved`), so the rest of the file applies; other global options (`-dontshrink`,
`-ignorewarnings`, …) are kept and reported (`bundledContents.consumerRuleGlobalOptions`). The file is read as R8 reads it
(a stream of options, line breaks irrelevant): an include is `-include file` or `@file` at option position (start of the
file or after a complete option) and goes with exactly its tokens; `@name` in a class specification (`-keep @A class *`,
after `extends`/`implements`, inside `{ … }`) is an annotation and stays. A rule file whose structure cannot be followed
(unbalanced braces, a token that is neither an option nor an include where one is expected, an `@` after an option
NativeBinding does not know) is NB2020 and is not bundled.

**Kotlin default arguments.** For `fun greet(greeting: String, times: Int = 2, loud: Boolean = false)` the binding has
`Greet(string, int, bool)` (bound by the binder) and the overloads `Greet(string, int)` and `Greet(string)`: one per
trailing defaulted parameter left out, as positional C# calls can express them. Each overload is generated into the
binding's `Additions/NBDefaults.g.cs` and calls the Kotlin compiler's static helper `greet$default` (constructors: the
synthetic constructor with a `DefaultConstructorMarker`) through JNI with the mask bits of the parameters left out, so
Kotlin computes the defaults exactly as for a Kotlin caller, including defaults that read other parameters or the
receiver (`copy()` of a data class). Instance members pass the object as the helper's receiver, so overrides are still
called. An overload is generated only when the Kotlin metadata marks the parameters, the helper with exactly the
expected descriptor is in the same class file, the generator's body for the full method has the known shape, and no
member of the type, of a generated supertype or of `Java.Lang.Object` has the same C# signature (an `@JvmOverloads`
overload wins), and no class of the superclass chain (read from the class files, `android.jar` included) declares a
public or protected method with the same name and parameter count (C# would send calls to the form that Kotlin sends to
the inherited method; a class whose superclass cannot be read gets no forms); constructors only for final classes that
are not inner classes (a C# subclass is created through its Java callable wrapper, which has
no synthetic constructor). Not generated, with the reason in `report.json`: suspend functions (the `…Async` wrapper has
no shortened forms), `@JvmSynthetic` and companion members, interface members, value classes in the signature, a
defaulted parameter followed by a required one, a function the census could match only by name and arity while another
Kotlin function of the class has the same name and arity. Forms of a `@Deprecated` function carry its `[Obsolete]`. The binding carries one R8 `-keepclassmembers` rule per helper it calls.
`report.json`: `members.emittedWithShortenedForms`, `members.shortenedFormOverloads`, and `shortenedForms` (counts, the
reasons for members without forms, compile-fallback drops). Remove `defaults` from `NativeBindingAndroidFacades` when
the installed binder generates these overloads itself (dotnet/android#13582, .NET 12); a binder whose `api.xml` carries
`kotlin-default-jni-signature` switches them off automatically.

**Hosts.** The Android half has no macOS assumption: the .NET for Android pack is found per host
(`Microsoft.Android.Sdk.Windows`/`.Darwin`/`.Linux`, the version the build uses), `javac` from the build's JDK
(`$(JavaSdkDirectory)`), `android.jar` from the build's platform (`$(JavaPlatformJarPath)`). It was built and run only
on macOS; Windows and Linux are covered by unit tests of the host-dependent decisions, not by a build.

What is usable from C# and what is not (each member is in `report.json` with its status and reason):
usable as bound (Java API, top-level and extension functions as statics of `…Kt`, objects, lambdas as `IFunctionN`,
value-class parameters as their underlying type); usable through a facade (companion members, suspend functions, Flows);
functions and constructors with Kotlin default arguments with the full parameter list **and the shortened forms** where
they can be proven (above, "Kotlin default arguments"), otherwise the full parameter list only, with the reason; **not bound**, with the reason: `@Composable` functions, `inline reified`
functions, members the binder drops (missing types, obfuscated classes, BG8401) or the compile fallback removes.
Declarations that would bundle the same module are generated into one binding. Errors: NB2000 internal, NB2001
generation failed, NB2002 invalid declaration, NB2003 a bundled module is also provided by a package of the app, by an `AndroidMavenLibrary` item, by an `AndroidLibrary` item with `JavaArtifact` metadata or by the binding of a referenced project, NB2004
lock timeout, NB2005 duplicate Id, NB2006 closure cannot be resolved, NB2008 packages not restored, NB2009 packages
restored too late in this build (build again), NB2010 NativeBinding.Build used as a PackageReference for Android, NB2011
the resolution differs from the lock file, NB2012 a bundled `.aar` needs a newer Android API than the app's
`SupportedOSPlatformVersion`, NB2018 a bundled `.aar` uses manifest placeholders that `AndroidManifestPlaceholders` does
not supply, NB2019 a bundled archive or its `AndroidManifest.xml` cannot be read (not a zip, not well-formed XML), NB2020 a bundled
`.aar`'s `proguard.txt` cannot be followed (its includes could not be removed safely), NB2021 `javac` rejects the
`JavaAdditions` (file, line, message), NB2022 a class of the `JavaAdditions` exists already (closure, `android.jar`, a
generated facade), NB2024 `JavaAdditions` where no binding of its own is generated (Microsoft's package; declarations
generated together). Warnings: NB2013 a Microsoft package binds an older version than declared or needed,
NB2014 a module of the closure cannot be resolved and is left out (Gradle would fail; `Exclude` it to accept), NB2016 the
compile fallback removed a public type of the declared library (an error for a type in
`NativeBindingAndroidRequiredTypes`), NB2017 a download had no published SHA checksum (none at all, or MD5 only), NB2023 a
class or member of the `JavaAdditions` is not bound or not usable. The cache entries
are under `<NativeBindingCacheDir>/android/v1/` (plans per declaration, bindings per plan, Maven metadata and artifacts).

A bare `csc exited with code 1` under NB2001, with no error text, usually means that the nested binding build's path is too
long (over about 260 characters; the compiler then fails without printing its error). Workaround: a shorter
`NativeBindingCacheDir`, for example a folder close to the drive root.

`nbtool android-plan|android-generate --declare "group:artifact|version|repository|id|exclude|microsoftPackage|javaAdditions" --cache <dir> --out <dir>`
does the same from the command line (`--project-dir` is what relative repositories and the `JavaAdditions` directory are
relative to; default the current directory). Design: `docs/design-android.md`; deviations and evidence: `docs/design-notes.md`
("Android"); measurement of 16 libraries: `reference/measurement/android/README.md`.

## When something is not bound (`JavaAdditions`)

`report.json` lists every public member with the reason when it is not usable from C# (a member the binder leaves out, a
companion member without a facade, …). When you need one, write a few lines of Java that reach it and name their directory
on the item:

```xml
<NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0" JavaAdditions="Native/MixpanelAdditions" />
```

```java
// Native/MixpanelAdditions/dev/nbexp/mixpanelextras/FlagVariantFields.java
package dev.nbexp.mixpanelextras;

import com.mixpanel.android.mpmetrics.MixpanelFlagVariant;

// MixpanelFlagVariant.source is a public field named like the nested type Source: C# cannot have both, so the binding
// leaves the field out (report.json: dropped)
public final class FlagVariantFields {
    private FlagVariantFields() {}
    public static MixpanelFlagVariant.Source sourceOf(MixpanelFlagVariant variant) { return variant.source; }
}
```

```csharp
using Dev.Nbexp.Mixpanelextras;

MixpanelFlagVariant.Source? source = FlagVariantFields.SourceOf(variant);
```

- **Java only.** No Kotlin compiler is part of NativeBinding and none is downloaded; write the additions in Java (they can
  call Kotlin code as Java sees it: `Foo.Companion.create(…)`, `FooKt.bar(…)`). The language level is Java 8, as for the
  generated facades.
- **Files.** Every `*.java` file below the directory, recursively (hidden directories, `.build`, `.swiftpm` and `.git` are
  not searched; a symbolic link is refused), in the ordinal order of their relative paths. The package names are yours.
  Additions inside the project folder are removed from the app's own `AndroidJavaSource` items (the SDK would otherwise
  compile them into the app too: two classes of one name).
- **Build.** nbtool compiles them itself with the build's `javac` and `-proc:none -implicit:none` (no annotation processor
  runs), with `android.jar` as boot class path and the declaration's closure as class path (the bundled archives and the
  archives of the Microsoft packages the plan references), into `<Id>.additions.jar` (sorted entries, fixed time stamps).
  The binding project binds that jar like the library: the classes are ordinary bound C# types of `<Id>.Binding.dll`, the
  library's types in their signatures are the binding's C# types, and the classes reach the app in the binding's sidecar
  `.aar`.
- **R8.** The SDK keeps the bound members of every bound type (`proguard_project_references.cfg`), the additions' too:
  measured in a Release build with R8, the members C# calls are in the dex and the app runs. No rule of NativeBinding is needed.
- **Cache.** The relative paths and bytes of the files are part of the binding's cache key (not of the plan or the lock
  file): an edit regenerates the binding, an unchanged directory is a cache hit.
- **Errors.** A missing or empty directory is NB2002. A `javac` error in the additions is NB2021 with the file (as you named
  the directory), line, javac's message and the symbol it could not find; nothing is generated or cached, and the compile
  fallback never touches the additions. A class of the additions whose name is already taken (by a class of the closure, of
  `android.jar`, of a facade NativeBinding generates, or in its coroutine helper's package) is NB2022. A public class or
  member of the additions that the binder or the compile fallback leaves out is listed in `report.json` and is warning
  NB2023 with the reason.
- **Not supported:** additions on a declaration for which nothing is generated because Microsoft publishes a binding
  package for the library (set `MicrosoftPackage="false"` to generate a binding of the declared version, which the additions
  are compiled into), and on declarations generated together because they bundle the same module: NB2024.
- **report.json.** The additions' declarations carry `"additions": true`; `members` is the library's alone; `additions` holds
  the directory, files, content hash, classes, jar, their own counts and `removedTypes` ([`report-format.md`](report-format.md)).
