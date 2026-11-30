# Design proposal: the Android half

Status 2026-11-27 (later the same day): phase 1 (resolver, mapping, binding with compile fallback, companion facade, `NativeBindingMavenDependency`
through NativeBinding.Build as an MSBuild SDK) and phase 2 (suspend and Flow facades) are built; where the build deviates
from this proposal is in `docs/design-notes.md` ("Android"), the latest results in `verification/summary.md`.
The proposal below is the state of 2026-11-27, backed by a measurement of 16 libraries (compile only) and one
end-to-end run of our own code on an emulator. Evidence:
`reference/measurement/android/` (README, `results/`, tools). Every statement below is marked:

- **[verified]** measured or observed on this Mac today, with the file that holds the evidence;
- **[doc]** taken from documentation or an issue, with the link;
- **[assumed]** not checked.

## 1. What .NET for Android gives today

Installed: SDK 10.0.303, Android packs 36.1.53 (`/usr/local/share/dotnet/packs/Microsoft.Android.Sdk.Darwin/36.1.53`).

### 1.1 Items

| Item | What it does | Source |
|---|---|---|
| `AndroidLibrary` | a `.jar`/`.aar` bound (`Bind`, default true) and packed (`Pack`); `Manifest` + `JavaArtifact` opt in to dependency verification | [doc](https://learn.microsoft.com/dotnet/android/binding-libs/msbuild-reference/build-items) |
| `AndroidMavenLibrary` (.NET 9+) | downloads **one** artifact + its POM (and parent/import POMs) from `Central`, `Google` or an https URL into `MavenCacheDirectory`, then adds it as `AndroidLibrary`; "Any artifact dependencies are not added" | [doc](https://learn.microsoft.com/dotnet/android/binding-libs/advanced-concepts/android-maven-library); targets `Xamarin.Android.Bindings.Maven.targets` [verified] |
| Java dependency verification (.NET 9+) | reads the POMs and fails the build for every dependency that no `PackageReference`/`ProjectReference`/`AndroidLibrary` declares through `JavaArtifact` or the NuGet tag `artifact=g:a:v`; `AndroidIgnoredJavaDependency` silences one | [doc](https://learn.microsoft.com/dotnet/android/binding-libs/advanced-concepts/java-dependency-verification), [doc](https://learn.microsoft.com/dotnet/android/binding-libs/advanced-concepts/resolving-java-dependencies) |
| `AndroidJavaSource` (.NET 7+) | every `**/*.java` of the project is compiled with javac and, with `Bind=true` (default), bound before the C# build | [doc](https://learn.microsoft.com/dotnet/android/binding-libs/msbuild-reference/build-items); a throwaway app built here in 10 s [verified, coordinator] |
| `AndroidGradleProject` (.NET 9+) | runs `gradlew assemble<Config>` of an existing Gradle project and adds its `.aar` outputs as `AndroidLibrary` | targets `Microsoft.Android.Sdk.Bindings.Gradle.targets` in the installed pack [verified]; used by the Community Toolkit, [doc](https://learn.microsoft.com/dotnet/communitytoolkit/maui/native-library-interop/) |
| `Metadata.xml` (`TransformFile`) | XPath `remove-node`, `attr`, `add-node` on `api.xml` before generation | [doc](https://learn.microsoft.com/dotnet/android/binding-libs/customizing-bindings/java-bindings-metadata) |

Error codes of the Maven/verification path (from the installed `Xamarin.Android.Build.Tasks.dll` and
[the message list](https://learn.microsoft.com/dotnet/android/messages/)): XA4235/XA4249 invalid specification, XA4236
download failed, XA4237 POM download failed, XA4239 unknown repository, XA4241 dependency not satisfied, XA4242 not
satisfied + "Microsoft maintains the NuGet package '…'", XA4243/XA4244 missing/empty attribute, XA4245 POM file missing,
XA4246 POM unparsable, XA4247 POM unresolvable, XA4248 package not in the lock file, XA4252 insecure http. The NuGet hint
comes from `microsoft-packages.json` downloaded from `https://aka.ms/ms-nuget-packages` into the Maven cache
(`microsoft-packages-<date>.json`, seen in `.work/android/maven-dl`) [verified].

Generator warnings that mean "something was not bound" (codes from `Java.Interop.Localization.dll` [verified], texts
seen in our builds): BG8605 Java type not found, BG8606 "Some types or members could not be bound because referenced
Java types could not be found. See the 'java-resolution-report.log'", BG8401 skipped duplicate nested type name,
BG8A00/BG8B00/BG8C00/BG8700/BG8800 invalid or unresolvable members. The resolver writes
`obj/<cfg>/<tfm>/java-resolution-report.log` with one line per removed type or member ("was removed because the Java
parameter type 'X' could not be found") [verified]. Everything else the binder omits it omits silently; C# compile errors in
generated code stop the build and must be fixed by hand with `Metadata.xml` [verified: JavaShapes, `results/proof/`].

### 1.2 How class-parse and the generator treat Kotlin [verified unless marked]

class-parse reads `kotlin.Metadata` through `Xamarin.Android.Tools.Bytecode.dll` (classes `KotlinMetadata`,
`KotlinClass`, `KotlinFile`, `KotlinFunction` with `IsSuspend`, `KotlinValueParameter` with `DeclaresDefaultValue`,
`ReceiverType`, `KotlinClassFlags.IsInlineClass`, companion name) and applies `KotlinFixups` (its log, kotlin-stdlib
2.4.0: "Hiding internal class/method/field", "Hiding implementation method …-impl", "Hiding synthetic default
constructor", "Renaming extension parameter $this$x -> obj"). Measured outcome per shape (census + as-is runs, see the
README table):

| Kotlin shape | What the binder does today |
|---|---|
| `internal` declarations | hidden (metadata) or dropped ("name contains a dollar sign" for `name$module`) — correct |
| top-level functions | static methods of `FooKt` (multi-file facades included, e.g. `CollectionsKt`) — usable |
| extension functions | static methods with the receiver as first parameter `obj` — usable |
| default arguments | only the full parameter list; the `$default` stub is synthetic (javac refuses to call it, `facade-probe/java-negative`); `@JvmOverloads` overloads are bound when the library has them |
| `suspend fun` | bound as a method taking `Kotlin.Coroutines.IContinuation` and returning `Java.Lang.Object` — compiles, not usable from C# without writing a Continuation by hand |
| `Flow<T>` | the interface is bound; collecting it is a suspend call — not usable as is |
| companion object | the nested `Companion` class is bound, the static `Companion` field is skipped with BG8401 "duplicate nested type name" (JavaShapes, OkHttp, every Kotlin library measured); members without `@JvmStatic` are therefore bound but unreachable. Microsoft's own OkHttp package has no `Companion` either |
| `object` | `INSTANCE` field bound — usable |
| value classes | functions with value-class parameters (`foo-HASH`) are bound under the plain name with the underlying type (dotnet/java-interop#534); `-impl` statics hidden; the value class itself is a class of its own |
| `@JvmName("-x")` | Kotlin's way to hide from Java; bound anyway under a demangled name |
| lambdas (`Function1` …) | bound as `IFunction1` — implementable in C# (`Java.Lang.Object, IFunction1`), untyped (`Object Invoke(Object)`) |
| `inline` + `reified` | compiled as synthetic methods: invisible to Java and C# — no mapping |
| `@Composable` | takes a `Composer` and is callable only from code the Compose compiler produced — no mapping |
| sealed/data classes | bound as ordinary classes (`componentN`, `copy`) — usable |

### 1.3 What one `AndroidMavenLibrary` line does today (measured on 16 libraries)

The tool `one_line.py` builds a .NET MAUI 10.0.20 app with nothing but the library's `<AndroidMavenLibrary>` line(s) and
then follows every error message literally (a `PackageReference` for XA4242, an `AndroidMavenLibrary Bind="false"` for
XA4241) until the build passes or a message gives no fix. Results per library: `reference/measurement/android/README.md`.
Patterns [verified]:

1. **Kotlin Multiplatform roots bind nothing, silently.** OkHttp 5, Coil 3 and others publish a root artifact whose JAR
   holds only `META-INF/kotlin-project-structure-metadata.json` (OkHttp: 754 bytes); Gradle follows the `available-at`
   redirect of the Gradle module metadata to `okhttp-android`, `AndroidMavenLibrary` downloads the stub. The build
   succeeds with `BG8601: No '<package>' elements found` and the app contains no OkHttp class.
2. **Verification follows POMs, one level at a time.** Each round reveals the next level; a dependency that only a
   transitive NuGet package brings (MAUI references `Xamarin.Kotlin.StdLib`) is still reported unsatisfied until the
   project references it directly.
3. **Microsoft's package is older than the POM asks for** (Glide 5.0.10 vs `Xamarin.Android.Glide` 5.0.9, MAUI's Glide
   4.16): adding the suggested package does not satisfy the check; the only way out is `AndroidIgnoredJavaDependency`, i.e. a
   decision the messages do not explain.
4. **Repository**: AndroidX/Google artifacts need `Repository="Google"` (Central is the default); the messages do not say so.

### 1.4 State of the upstream work [doc]

- [dotnet/android#12495](https://github.com/dotnet/android/issues/12495) "Proposal: Gradle-backed Maven dependency
  resolution" (opened 2026-08-24 by Redth, milestone .NET 12 since 2026-11-19, labels proposal / nice-to-have): item
  `AndroidMavenDependency` with `Version`/`VersionStrictly`/`VersionPrefer`/`VersionReject`/`Repository`/`Scope`/
  `Exclude`/`Optional`/`PrivateAssets`, companion items for constraints, BOMs, repositories; resolution once per app by an
  SDK-owned Gradle with a pinned distribution; NuGet packages contribute a JSON manifest. Open, design still argued
  (jonathanpeppers prefers no new items; Redth prefers a narrow scope over "a full other ecosystem").
- [dotnet/android-libraries `config.json`](https://github.com/dotnet/android-libraries/blob/main/config.json)
  (commit 7adc3ce, 2026-11-16): 717 Maven→NuGet mappings (AndroidX incl. Compose, Google Play services, Firebase, ML
  Kit, Kotlin stdlib/coroutines/serialization, Square OkHttp/Okio/Retrofit/Picasso, Glide, Lottie, Gson, gRPC …). Each
  package carries `artifact=` / `artifact_versioned=` tags (seen in the nuspecs of the cache) that verification reads.
- Community Toolkit "Native Library Interop" [doc](https://learn.microsoft.com/dotnet/communitytoolkit/maui/native-library-interop/):
  the developer writes a Gradle project with a Kotlin/Java wrapper in Android Studio; `AndroidGradleProject` builds it.
  It needs Gradle, the Android Gradle plugin and usually Kotlin, and its page says "resolving dependency chains
  (particularly on Android) may require similar effort as traditional bindings".

### 1.5 So what does a developer still do by hand today?

For a library Microsoft binds (OkHttp, Retrofit, Glide, Lottie, Google Maps, Firebase): almost nothing — reference the
NuGet package. What remains is a version lag (Glide, Firebase Messaging one patch behind) and the Kotlin gaps of §1.2.

For any other library (10 of 16 here): find the right Maven module (the Android variant of a KMP library), declare
every transitive dependency that has no Microsoft package, pick Microsoft package versions that do not trigger NuGet
downgrade errors (NU1605, measured on Retrofit/Coil when MAUI's versions were mixed with newer ones), write
`Metadata.xml` for every C# compile error in the generated code, and write Java/Kotlin by hand for suspend functions,
flows, companions and default arguments. That is the work our tool can remove.

## 2. Proposed route

**One sentence:** resolve the closure ourselves from POM + Gradle module metadata, map every module to a Microsoft
package (newest `config.json` snapshot) or bundle it, bind the bundled modules with Microsoft's own binder plus a
deterministic compile fallback, and generate a Java facade compiled with `javac` (`AndroidJavaSource`-style) for the
Kotlin shapes the binder cannot make usable — no Gradle, no Kotlin compiler, no binder of our own.

### 2.1 Declaration item

Mirrors Microsoft's proposed name, as `NativeBindingSwiftPackage` mirrors `AppleSwiftPackageReference`:

```xml
<PackageReference Include="NativeBinding.Build" Version="0.2.0" PrivateAssets="all" />
<!-- built differently: the SDK form <Sdk Name="NativeBinding.Build" Version="0.1.0" /> is required for Android; a PackageReference gives NB2010 (see `docs/design-notes.md`, "MSBuild: the SDK form is required for Android") -->
<NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0" />
<NativeBindingMavenDependency Include="io.coil-kt.coil3:coil" Version="3.6.3" Repository="Central" Id="Coil" />
```

| Metadata | Meaning |
|---|---|
| `Include` | `group:artifact` |
| `Version` | exact version (ranges refused, as on iOS) |
| `Repository` | `Central`, `Google` or an https URL; default: Google then Central (Android Gradle order) |
| `Exclude` | `group:artifact;…` removed from the closure (as #12495) |
| `Id` | binding id / namespace prefix (default from the artifact id) |

Only the Android target framework is touched (as iOS: other TFMs build unchanged).

### 2.2 Closure resolution: our resolver vs Gradle

Ours (`resolve_closure.py`, to become C# in `nbtool`): Gradle module metadata when the POM carries
`published-with-gradle-metadata`, else the POM (parents, properties, BOM imports, scopes, exclusions); variant
selection java-runtime + androidJvm/jvm + android/standard-jvm; `available-at` redirects; platform constraints;
highest-wins with `strictly`. Measured on 16 libraries + their closures (up to 138 modules): every closure resolved with
0 errors; one versionless request left unresolved (StreamChat asks for `androidx.compose.runtime:runtime` without a version,
which only a Compose BOM in the consumer's own build would pin); two rules were added on the way (versionless
dependencies take the version of other requests/constraints, variants without a usage attribute are compatible)
[verified, `results/*/closure.json`].

| | Our resolver | Gradle (#12495 or `AndroidGradleProject`) |
|---|---|---|
| Fidelity | Gradle's documented rules for metadata; no Kotlin Gradle plugin rules (KGP aligns `kotlin-stdlib-jdk7/jdk8` to the stdlib version — ours keeps 1.9.10/1.8.21, harmless because those jars are empty since Kotlin 1.8 [assumed]), no capability conflicts, no component metadata rules | exact |
| Determinism | deterministic: inputs are text files (cached) | depends on the Gradle distribution, plugins, network |
| What runs at build time | nothing third-party (javac with `-proc:none`) | Gradle + AGP downloaded and run (owner decision; not approved) |
| KMP | `available-at` followed [verified on OkHttp, Okio, Coil, coroutines, AndroidX annotation] | native |
| Version conflicts | highest wins, every request recorded (`requested`, `conflict`) | same + richer constraints |

Recommendation: our resolver now; switch to Microsoft's Gradle resolution if #12495 ships in .NET 12, keeping the
mapping and facade steps (they are independent of who resolves).

### 2.3 Mapping to Microsoft packages, no duplicate classes

1. Baseline: the Java artifacts the app already gets through NuGet — for MAUI 10.0.20, 93 artifacts
   (`results/maui-10.0.20-baseline.json`, from `project.assets.json` + nuspec tags; tool `maui_baseline.py`). At build
   time the baseline is the app's own `project.assets.json`, so it is right for any MAUI version.
2. Every closure module with a Microsoft package (config.json mapping, or the tag of a package already in the
   assets) is a `PackageReference` at the **newest snapshot version** — mixing MAUI-pinned and newer Microsoft versions
   fails restore with NU1605 [verified: Retrofit, Coil]. For a KMP root the root's package (the POM view) is referenced
   too, so Microsoft's verification agrees.
3. Modules without a package are bundled: bound (`Bind=true`) when they belong to the declared group or appear in the
   public signatures of the declared modules, otherwise `Bind=false`.
4. Duplicate classes are prevented by construction: a module is either a package or bundled, never both; a bundled
   module whose classes are also in a referenced package (same `group:artifact` via tags) is an error (NB2003) rather than
   a guess. When a Microsoft package is older than the version the closure asks for, the package is used and the
   difference is reported (`satisfiedBy.relation`), because bundling a newer copy next to it would duplicate classes.

### 2.4 Bound as is vs Java facade

From the census (all public members of the declared modules) and the as-is runs:

- **As is** (Microsoft's binder, unchanged): Java APIs, top-level and extension functions, `object`s, data/sealed
  classes, lambdas (`IFunctionN`), value-class parameters (underlying type).
- **Generated Java facade**, bound by the same binder. (Built differently: nbtool compiles it itself with
  `javac -proc:none` into a jar, because the SDK's `javac` step passes no `-proc:none`; see `docs/design-notes.md`.)
  - `suspend fun` → `void f(args, Callback<T>)`; the C# side gets `Task<T>` through a small generated C# extension
    (built differently: `NameAsync(..., CancellationToken cancellationToken = default)` returning `Task` / `Task<T>` over a generated
    Java continuation; see `docs/design-notes.md`, "Coroutines (phase 2)" and "Facade round").
    Compile-proven: `reference/measurement/android/facade-probe/java/…/CoroutineFacade.java` (javac against
    kotlin-stdlib 2.1.0 + kotlinx-coroutines-core-jvm 1.10.2) [verified compile at the time of this proposal; the
    built facades were later run on the emulator, see the status line].
  - `Flow<T>` → `collect(flow, onItem, done)` (same probe) → `IAsyncEnumerable<T>` in C# [verified compile only]
    (built: `flow.AsAsyncEnumerable()` / `AsAsyncEnumerable<T>()` in `<Id>Binding`, with back-pressure; see `docs/design-notes.md`, "Facade round").
  - companion members without `@JvmStatic` → static Java methods `Foo_Companion.bar(…)` that call `Foo.Companion.bar`
    (plain Java) [assumed: trivial Java, not built yet] (built: the class is `<Outer>Companion`, built and run on the emulator; see
    `docs/design-notes.md`, "Binding").
  - default arguments → overloads that call the full-parameter method only when the default value is a compile-time
    constant readable from the metadata. Kotlin metadata does **not** carry default values (only `DeclaresDefaultValue`)
    and javac cannot call `$default` [verified negative probe], so the general case needs either reflection on the
    synthetic `name$default(…, mask, null)` [assumed to work at run time, not checked] or a Kotlin compiler. Proposal:
    reflection-based overloads behind a flag, reported as such, until the owner decides on kotlinc
    (built differently: only the full parameter list is bound; the `$default` call is reachable through the synthetic facade, the
    C# overload shape is not done; see `docs/design-notes.md`, "Facade round").
- **No mapping, reported**: `@Composable` functions, `inline reified` functions, `Flow` operators that take suspend
  lambdas from the caller (would need C# implementing a suspend lambda; skipped with reason).

### 2.5 Reporting

`report.json` in the iOS shape, one entry per public member of the declared modules (`path` =
`package.Class.member(paramTypes)`): `emitted`, `inherited`, `unreachable` (companion), `dropped` with the binder's
reason (resolution report, BG warning, compile-fallback error) or "no reason recorded", `no-mapping`, `excluded`.
`as_is.py` already writes this (`declarations.json`) and `check_entry_points.py` reads it.

### 2.6 NativeBinding.Build and the cache

Same target shape as iOS: `NativeBindingResolve` before `ResolveAssemblyReferences` for `TargetPlatformIdentifier ==
android`; `nbtool resolve-android` writes references; one MSBuild error per failed declaration (new codes NB2001…)
(built: the command is `android-resolve` with `--mode restore|build|check`; codes NB2000 to NB2006, NB2008 to NB2014, NB2016 to
NB2020, NB2007 and NB2015 unused; see `docs/reference-android.md`).
The output is a binding assembly + its Java payload (bundled jars/aars + facade classes) that the Android SDK packs like any
binding (`AndroidLibrary`/`Pack` semantics; to be checked how a pre-built binding dll carries its jars outside NuGet —
[assumed] via `__AndroidLibraryProjects__.zip` in the assembly as Microsoft's bindings do; built differently: the SDK packs a
sidecar `<Id>.Binding.aar`, see `docs/design-notes.md`, "Binding"). Cache key: tool hash, the
declarations, the resolved closure (coordinates + SHA-256 of every artifact), the Microsoft package set and versions,
Android SDK pack version, `javac` version, TFM, `SupportedOSPlatformVersion`. A hit starts no process.

### 2.7 Verification

- Fixtures of our own: Java (`fixtures/JavaShapes`, built with javac); Kotlin fixtures need kotlinc (owner decision) —
  until then Kotlin shapes are checked on real libraries' bytecode (compile only).
- Acceptance: `reference/measurement/android/entry-points.json` (121 patterns over 16 libraries + the fixture, `usable`
  flag for suspend/Flow).
- Runtime: the approved read-only emulator (`tools/run_e2e.py`: 8/8 checks of our Java library through Microsoft's
  binder, [verified]). At the time of this proposal only apps of our own code were approved; approvals are recorded in
  `CLAUDE.md`, which is the source of truth (since 2026-11-27 apps with corpus libraries may run with made-up keys).

## 3. Measured (2026-11-27)

See `reference/measurement/android/README.md` for the table and the per-library sections. Summary of what is real:

Totals over the 16 libraries: 936 modules in the closures (450 satisfied by packages a MAUI 10.0.20 app already
references, 361 by other Microsoft packages, 125 with no Microsoft package), 133 Kotlin Multiplatform redirects, 364
modules asked for in more than one version; 63,544 public members of the libraries' own modules [verified,
`results/*/asis.json`, `results/summary.json`].

| Problem | How often (measured) | Real? |
|---|---|---|
| One `AndroidMavenLibrary` line gives a working binding | 3 of 16 end with a build and bound members after following the messages (Retrofit, Mixpanel, Amplitude: 2–10 lines, 2–3 builds); 2 build but bind **nothing** (OkHttp, Coil: KMP stub jars; the build is green); 11 stop: C# errors in generated code (Auth0, Lottie, RevenueCat, Google Maps, AppsFlyer, Firebase), Microsoft package older than the POM asks (Glide, OneSignal: `appcompat [1.0.0, 1.3.99]` vs a 1.7 package), download errors from version ranges / duplicate versions the literal-following script produced (Stripe, StreamChat, Adyen) | yes |
| Closure size a developer would declare by hand | 7 – 138 modules per library; 0 – 58 without a Microsoft package (Adyen 58, StreamChat 27, Stripe 16) | yes, for 10 of 16 |
| Kotlin Multiplatform roots (POM view ≠ Gradle view) | 133 redirects; Microsoft's POM-based verification disagrees with the Gradle view (StreamChat: `coil-core-jvm` vs `coil-core-android`) | yes |
| NuGet version coherence | NU1605 downgrade errors when MAUI-pinned and newer Microsoft versions are mixed (Retrofit, Coil, Firebase: Guava → ListenableFuture 9999.0.0); `config.json` on main lists versions not yet on nuget.org (Play services 118.12.0.1 vs 118.12.0 published) | yes |
| C# compile errors in the binder's output | 3,082 members lost to the deterministic compile fallback (types removed for CS0535/CS0738 interface mismatches, Parcelable `Creator`s, CS0101 name clashes); Adyen did not converge within 20 rounds | yes — Microsoft fixes these by hand in its own packages (Glide: Microsoft binds 286 members our as-is run loses, among them `Glide.with`) |
| Members not in the generated code without a recorded reason | 7,447, of which 3,381 in obfuscated Google classes (`zza…`) that nobody calls | partly |
| Members dropped because a referenced type is missing | 1,853 (resolution report) | yes |
| Companion members unreachable (Companion field skipped, BG8401) | 1,107 bound-but-unreachable members; 776 more members skipped by BG8401 | yes, every Kotlin library |
| suspend / Flow | 863 suspend, 500 Flow signatures (Stripe 279/249, StreamChat 369/150, OneSignal 102 suspend); 1,230 of them bound but unusable as is | yes for 7 libraries |
| default arguments | 2,806 functions with declared defaults; only the full parameter list is callable | yes, convenience |
| Compose / reified | 137 Compose functions (Stripe), 50 reified | no mapping; small |
| Entry points | 101 of 121 bound (8 of 17 libraries complete); misses: Glide `with`/`into`, Auth0 `getInstance`/`login`/`AuthenticationAPIClient` (CS0101 namespace clash, then dropped), suspend entry points (Coil `execute`, Adyen `createSession`, OneSignal `requestPermission`) | yes |

Libraries Microsoft already binds (OkHttp, Retrofit, Glide, Lottie, Google Maps, Firebase): Microsoft's package binds
the same members as the as-is run or more (Glide +286); the value of our tool there is near zero apart from Kotlin
facades (OkHttp has no suspend API; Firebase none).

**Route recommended after the measurement:** keep the route of §2. The measurement moves the weight: the resolver and
the mapping to *published*, mutually consistent Microsoft packages are the part that turns a failing one-line
declaration into a build (every library compiled once the closure was satisfied, except Adyen); the deterministic
compile fallback is required (3,082 members, Microsoft does the same by hand), and it must grow two automatic repairs the
measurement found frequent: rename a type that clashes with its namespace (Auth0 CS0101) and keep a Parcelable `Creator`
instead of removing the enclosing type. Facades come second: they matter for 7 Kotlin-first libraries (Stripe,
StreamChat, Adyen, OneSignal, Amplitude, Coil, RevenueCat) and for every companion API.

**Main risks:** (1) the binder's own failures (`no reason recorded`: 4,066 members outside obfuscated classes) that a
fallback can only remove, not fix — Glide's main entry point is one of them; (2) bundled artifacts colliding with
packages an app adds later (duplicate classes at d8 time, not seen in compile-only runs); (3) Kotlin facades unverified at
run time until the owner allows running facades over third-party Kotlin.

## 4. Effort (estimates, [assumed])

| Piece | Estimate |
|---|---|
| Resolver in C# (port of `resolve_closure.py`, tests on cached metadata) | 3–4 days |
| Mapping + baseline from `project.assets.json` + duplicate-class check | 2 days |
| Binding project generation + compile fallback (port of `as_is.py`) + report | 3–4 days |
| Census in C# (exists) → facade generator for suspend / Flow / companion; C# `Task`/`IAsyncEnumerable` adapters | 5–8 days |
| Default arguments (reflection variant) | 2 days, or 3 with kotlinc |
| NativeBinding.Build integration, cache, errors, design-time | 3 days (iOS shape reused) |
| Verification: fixtures, entry points, emulator app of our own | 3 days |

## 5. Decisions that are the owner's

1. **Kotlin compiler / Gradle.** Not needed for resolution (16/16 closures resolved without Gradle, one versionless
   Compose request left open) nor for suspend/Flow/
   companion facades (javac compiles them). Needed only for (a) Kotlin fixtures of our own and (b) default arguments
   without reflection. Downloading and running kotlinc (or Gradle) needs your decision.
2. **Running facades over third-party Kotlin libraries** on the emulator. Decided 2026-11-27 (`CLAUDE.md`, "Two further
   decisions"): apps with corpus libraries may run on the read-only emulator with made-up keys.
3. **Default arguments**: reflection on `$default` (no new tool) vs kotlinc vs "full parameter list only".
4. **Library list** for the generator's verification (the 16 measured here, or a subset).
5. Whether to wait for #12495 (Gradle-backed resolution in .NET 12) for resolution and keep only mapping + facades.
