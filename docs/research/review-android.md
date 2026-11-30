# Review of the Android half (independent, read-only)

Date: 2026-11-28. Scope: `src/NativeBinding.Tool/Android/**`, Android parts of `Program.cs`, `src/NativeBinding.Build/**`,
emitted Java/C# facade runtime, `tests/NativeBinding.Tool.Tests/AndroidTests.cs`, and the outputs of the last run under
`.work/android/`, `.work/nbcache/`, `.work/feed/` (read as evidence; nothing built or run). Line numbers refer to the
working tree on that date.

## Summary

Counts: **critical 0, high 9, medium 17, low 12**.

1. high: the lock file does not pin *where* an artifact comes from: a file under a new URL key is silently added, so a different repository serving the same coordinate passes (`LockFile.cs:46-51`).
2. high: bytes used at build time are never compared with the lock or plan hashes; a re-download or a changed cache file passes (`AndroidBinding.cs:69`, `MavenSource.cs:144-155`).
3. high: grouped declarations get a fresh plan at build time with no lock check, no `Errors` check and network access (`AndroidCommands.cs:236`).
4. high: group/artifact/version and Gradle `files[].url` from downloaded POM/.module files go unvalidated into cache paths, so writes outside the cache are possible (`MavenSource.cs:119,144`, `ClosureResolver.cs:101`).
5. high: the suspend/Flow continuation has no dispatcher. Kotlin code runs on the caller's thread until it first suspends, then resumes on whatever thread resumed it (DefaultExecutor, OkHttp, the thread that called `cts.Cancel()`) (`CoroutineFacade.cs:59`).
6. high: cancelling the token makes the Task Canceled at once, while Kotlin work that cannot be cancelled (a purchase, a write) can still finish and its result is thrown away (`CoroutineFacade.cs:156`).
7. high: the declared version is replaced by an older Microsoft package with only an info message (googleid 1.2.1 -> 1.1.0, Glide 5.0.10 -> 5.0.9). In generate mode, older dependencies (emoji2 1.4.0 -> 1.2.0) produce no message at all (`AndroidPlan.cs:250-265`).
8. high: every generated binding DLL embeds an absolute PDB path with the user name and the PID. This is not deterministic, and the path ships in the APK (`AndroidBinding.cs:138`).
9. high: on Windows the compile fallback never fires for C# errors, because it matches only `/generated/src/` with forward slashes (`AndroidBinding.cs:411`).
10. medium/low: typed `Task<T>` results never appear for bound classes in any corpus, transitive modules with no resolvable version are dropped without a message, there is no back-pressure on Flow, and NB2003 has holes (details below).

## 1. Run-time correctness of the facades

**F1 (high, confirmed by reading; consequence suspected and needs a test). No dispatcher in the continuation context.**
- Where: `CoroutineFacade.cs:59` (`this.context = this.job` or `EmptyCoroutineContext`). The C# side is `CoroutineFacade.cs:149-161`.
- What happens: `invoke(call)` runs the suspend function synchronously on the C# caller's thread, which is often the UI thread, until it first suspends. After that it resumes wherever the resumer is, because there is no `ContinuationInterceptor`. The repository's own emulator check asserts this behaviour ("resumed on a kotlinx.coroutines thread", `tests/declared/AndroidChecks/Checks.cs:103-104`).
- Failure: library code written for a Main-dispatched caller touches views after a `delay`/IO call and throws `CalledFromWrongThreadException`.
- Failure: blocking work after a resume runs on the single `kotlinx.coroutines.DefaultExecutor` thread and stalls every `delay` in the process.
- Failure: `cts.Cancel()` on the UI thread runs Kotlin cancellation handlers and the rest of the state machine (finally blocks, `withContext(NonCancellable)`) synchronously on the UI thread (`CoroutineFacade.cs:156` calls `call.Cancel()` in the registration).
- Failure: ping-pong resumption with no interceptor can recurse until `StackOverflowError`, because Kotlin's Unconfined event loop does not apply.
- Test that would prove it: call `suspend fun f(v: TextView) { delay(10); v.text = "x" }` from the UI thread through `FAsync`. Also cancel a token on the UI thread while Kotlin runs a `finally { withContext(NonCancellable) { Thread.sleep(500) } }` and measure how long the UI thread is blocked.
- Fix: add `Dispatchers.Main.immediate` to the context when the caller is on the main Looper (otherwise `Dispatchers.Default`), or take a dispatcher parameter. Run `call.Cancel()` off the calling thread.

**F2 (high, confirmed by reading). The Task is Canceled before Kotlin acknowledges the cancellation.**
- Where: `CoroutineFacade.cs:156`: `tcs.TrySetCanceled(...)` runs first, then `call.Cancel()`.
- Failure: with non-cancellable Kotlin work, or with no kotlinx.coroutines (where `cancel()` does nothing, `CoroutineFacade.cs:84`), the C# caller sees `OperationCanceledException` while the operation completes. For example, RevenueCat or Stripe confirm a purchase, the app shows "cancelled", the user retries, and pays twice.
- Also: a token cancelled between `Register` and `invoke` (line 156 vs 159) still starts the Kotlin call with an already-cancelled Job, so side effects can run before the first suspension point.
- Fix: complete the Task only from `resumeWith`, so Canceled is set when Kotlin resumes with a `CancellationException`. Offer the "abandon" behaviour separately, for example `WaitAsync(token)`. Check the token before `invoke` and skip the call.

**F3 (medium, confirmed: corpus evidence plus code). Typed results for library types are effectively never produced.**
- Where: `CoroutineFacade.cs:279` builds `types` only from types that have a generated *method* member (`GeneratedMembers`, line 255 needs a `(` on the declaration line, so property-only types such as Coil's `ImageResult` are missing). Types from Microsoft packages (`Bitmap`, `okhttp3.Response`) are never in it either.
- Evidence: across all 13 corpus reports under `.work/android/corpus*/reports/`, every wrapper returns `Task`, `Task<bool|int|string>` or `Task<Java.Lang.Object?>`, never a bound class. Coil's `ImageLoader.execute` is `ExecuteAsync -> Task<Java.Lang.Object?>`, and `tests/declared/CorpusRuntime/Coil.cs:28` has to `JavaCast<SuccessResult>`.
- The unit test `Kotlin_result_types_give_typed_tasks` (`AndroidTests.cs:519`) feeds synthetic members, so it cannot catch this.
- Fix: resolve the Kotlin class name against api.xml or every `[Register]` type in the generated sources and the referenced assemblies (`RegisterDump`), not only types with methods.

**F4 (medium, confirmed; documented as a deviation). Flow: no back-pressure, and collection starts synchronously on the consumer's thread.**
- Where: `CoroutineFacade.cs:95-98` (`emit` returns at once) and `:198` (unbounded channel).
- Failure: a fast producer (sensor, progress, location) with a slow consumer grows the buffer without limit.
- Failure: a cold flow that emits synchronously, such as `flow { repeat(1_000_000) { emit(it) } }`, runs to completion inside the first `MoveNextAsync` on the caller's thread (the UI thread), because `NBCoroutines.collect` is called inline (`:199`).
- Failure: a never-suspending endless flow on the UI thread cannot be cancelled, because nothing else can run `cts.Cancel()` on that thread.
- Fix: suspend `emit` until the C# side has taken the item (a bounded channel and a callback that resumes the emit continuation), or at least use a bounded channel with a documented `BufferOverflow` choice. Start the collection on a background dispatcher.

**F5 (low, confirmed).** `CallAsync` catches only `Java.Lang.Throwable` (`CoroutineFacade.cs:159-160`). A managed exception thrown by the bound method (`ArgumentNullException`, `ObjectDisposedException` for a disposed peer argument) escapes synchronously from the `object`-shaped `XAsync`, and the token registration stays alive until the token is cancelled. Fix: `catch (Exception e) { tcs.TrySetException(e); }`.

**F6 (low, confirmed).** A Kotlin-side cancellation that did not come from the token, for example the library cancelling its own scope, surfaces as a faulted Task with `Java.Util.Concurrent.CancellationException`, not as a Canceled Task. Consider mapping it.

**F7 (low, confirmed).** `ResultShape` uses a `[ThreadStatic]` namespace set elsewhere (`CoroutineFacade.cs:382-383`). It is correct only because generation is synchronous on one thread; an `await` added later would emit `global::.NBCoroutines`. Pass the namespace as a parameter.

**F8 (medium, confirmed by reading). The generated helper's Java package can be invalid, and then the whole binding fails.**
- Where: `JavaPackage(id)` = `"nativebinding." + id.ToLowerInvariant().Replace('_','.')` (`CoroutineFacade.cs:18`).
- Failure: an Id that is a Java keyword (artifact `switch` -> Id `Switch` -> package `nativebinding.switch`), or one with a digit after `_` (`Sdk_2`), makes javac fail on `NBCoroutines.java`.
- `Fallback` cannot drop the helper: it matches only companion facade files (`AndroidBinding.cs:397`). The result is `compile-error` / NB2001 for the whole library instead of "no suspend facade".
- Fix: sanitise the segments (prefix `_`), and on a helper error drop the coroutine facade rather than the binding.

**F9 (low, confirmed).** A javac error on one companion facade method drops every method of that name (`AndroidBinding.cs:399-401`), so valid overloads are lost. Match on the line's descriptor instead.

**Checked and sound:**
- Double resume is guarded (`synchronized` `done`, `CoroutineFacade.cs:65`); `COROUTINE_SUSPENDED` is handled (`:79`); synchronous throws before the first suspension are mapped.
- An early `break` cancels the Job (`finally`, `:206`); null items pass; `RunContinuationsAsynchronously` is set.
- Companion: `@JvmStatic` duplicates are skipped (`CompanionFacade.cs:77`); bridge and synthetic methods are excluded by the census (`ApiCensus.cs:286-291`); facade name clashes are suffixed (`:62`); generic members are erased.
- Global references: no leak beyond ordinary peer churn found by reading. One caveat: an enumerator dropped without `DisposeAsync` keeps a hot flow collecting forever (normal contract).

## 2. Supply chain / security

**S1 (high, confirmed). The lock keys artifacts by URL, and unknown keys are silently accepted.**
- Where: `LockFile.cs:46-51` (`if (l == null) { lockedArtifacts[url] = sha; changed = true; }`). `modules` holds only coordinates.
- Failure: the same coordinate served by another repository is accepted with its new bytes and recorded. Ways this happens:
  - repository order changed;
  - `Repository` metadata edited;
  - the first repository answered 404/403 this time (see S5) and the next one is used;
  - a module moved between the "bundle" and "nuget" kinds after a tool or snapshot update.
- There is no NB2011 in any of these cases. The unit test `Lock_file_records_then_fails_closed_on_other_bytes_or_other_modules` (`AndroidTests.cs:821`) does not cover it.
- Fix: key the lock by `group:artifact:version/file` and record the repository identity next to the hash. Treat a new key for an existing coordinate as NB2011. Offer a locked mode (see S7).

**S2 (high, confirmed). The bytes the binding is built from are never checked against the lock or plan.**
- Where: `AndroidBinding.Run` takes `o.Source.GetFile(...)` (`AndroidBinding.cs:69`). `MavenSource.Record` computes hashes (`MavenSource.cs:77-82`), but nothing compares them.
- The lock check (`AndroidCommands.cs:181`) compares the *cached plan.json's* hashes with the lock, not the files.
- Failure: (a) the Maven cache was cleaned but the plan cache was not, so the build re-downloads with no lock comparison; (b) another local process or tool replaced `…/android/v1/maven/central/…/x.aar`. Either way the binding is built from other bytes with no NB2011.
- The binding cache key is the plan hash, so the poisoned build is then cached.
- `android-state.md:60` ("tampered hash -> NB2011") proves only the lock-entry case.
- Fix: in `AndroidBinding.Run` (and `MinSdkOfBundled`, `MicrosoftReport`), hash each file and require equality with `plan.Artifacts[url]`.

**S3 (high, confirmed by reading; exploitability partial). Path traversal from untrusted metadata.**
- Where: `Pom.RuntimeDeps` (`Pom.cs:85-91`) and the Gradle module parser (`ClosureResolver.cs:92,101`) accept any `artifactId`/`version`/`module`/`files[].url`. `RelPath` (`MavenSource.cs:41`) and `Path.Combine(cacheDir, r.Id, rel)` (`MavenSource.cs:119,144`; `AndroidBinding.cs:69`; `AndroidPlan.cs:345`) use them without validation. Only the *declared* coordinate is validated (`AndroidPlan.cs:17-41`).
- Failure: a transitive POM, published by anyone on Central under their own group, declares `<artifactId>../../../../x</artifactId>` or a `.module` lists `"url": "../../../../../x.aar"`. `File.WriteAllBytes`/`File.Move` (`MavenSource.cs:179-184`) and the `.missing`/`.checksum` writes (`:125,128,152`) then land outside the cache.
- `GetText` on a local repository reads files outside it (`:115`).
- Control is constrained: the URL is normalised by `Uri`, the file path by `GetFullPath`, so the attacker controls the tail more than the location. It is still a write outside the cache from downloaded data.
- Fix: validate every g/a/v against `^[A-Za-z0-9_.\-+]+$` and every file url against `^[A-Za-z0-9_.\-+]+$` (no `/`, no `..`). Assert that `GetFullPath(cached)` starts with the cache root.

**S4 (medium, confirmed). Checksums give only transport integrity, and "none published" is accepted.**
- Where: `VerifyPublished` (`MavenSource.cs:86-100`) returns `"none published"` and the file is used. `FetchChecksum` swallows every exception (`:158-161`), so a network failure on all three checksum URLs is also "none published". SHA-1 is accepted as the only checksum.
- The checksums come from the same host, and the lock is trust-on-first-use, so the first resolution of a declaration has no integrity anchor.
- Evidence: in practice every cached file had sha512 or sha1 (306 google sha512, 24 google sha1, 118 central sha512, 77 central sha1), so the risk is in the failure path, not the common one.
- Fix: refuse "none published" for Google/Central (opt-in for custom repositories). Distinguish 404 from network errors.

**S5 (medium, confirmed). 403 is cached as "missing" forever, and resolution falls through to the next repository.**
- Where: `MavenSource.cs:125` writes `<file>.missing` for 404 *and* 403; `:121` skips that repository on every later run.
- Failure: a transient 403 (rate limit, proxy, S3-backed repository) permanently moves resolution of that coordinate to the next repository. With S1 that is a silent source switch, a dependency-confusion vector.
- Also: `maven-metadata.xml`, which is mutable, is cached forever (`:119-120`, used for ranges in `ClosureResolver.cs:228`), contradicting "published Maven releases are immutable".
- Fix: cache only 404, with a time limit; never cache 403. Expire maven-metadata.

**S6 (medium, confirmed by reading; partly suspected). What a bundled `.aar` injects is not reported.**
- Where: the `.aar` files are copied next to the binding (`AndroidBinding.cs:90-97`), and the SDK merges their `AndroidManifest.xml` (permissions, exported components, `<provider>` initialisers that run library code at app start before any user code), `jni/*.so`, resources, and consumer `proguard.txt`.
- `report.json` lists none of this (`BuildReport`, `AndroidBinding.cs:726-766`; only annotation processors).
- Suspected, needs a test: R8 honours file-writing options from library consumer rules (`-printconfiguration <path>`, `-printmapping`, `-printusage`, `-dump`) and `-include`/`-injars`. If the SDK passes `.aar` `proguard.txt` to R8 in Release builds, a downloaded artifact can write files or pull local files into the build. That would contradict README "Nothing downloaded runs at build time" (not code execution, but file effects).
- Test: a fixture `.aar` with `-printconfiguration /tmp/nb-r8-probe.txt` in `proguard.txt`, built in Release with R8.
- Fix: list merged permissions, components, providers, native libraries and consumer rules per bundled module in `report.json` and in a build message. Strip or refuse global R8 options in bundled consumer rules.

**S7 (medium, confirmed). Holes in what the lock covers.**
- No locked mode: a missing entry is always written (`AndroidCommands.cs:192-193`), so CI with a committed lock accepts new declarations silently.
- Microsoft package versions and NuGet content are not covered: they come from the snapshot compiled into nbtool, and the nested binding restore uses no `packages.lock.json`.
- Multi-targeting: `Prune` runs per TFM invocation with that TFM's declarations (`AndroidCommands.cs:192`), so TFM-conditional declarations remove each other's entries on every restore and the lock never settles.
- Fix: key entries by Id+TFM, or prune only in a single non-TFM pass. Add `NativeBindingLockedMode` (fail instead of writing). Record the package references and the snapshot hash in the lock.

**S8 (medium, suspected, needs a test). The nested binding project ignores the app's NuGet configuration.**
- Where: `dotnet build`/`restore` of the generated project runs in the cache directory (`AndroidBinding.cs:138,292`) with no `--configfile`/`RestoreConfigFile`. NuGet therefore reads the cache directory's ancestors plus the user configuration, not the app repository's `nuget.config` (`<clear/>`, private mirrors, `packageSourceMapping`).
- Failure: a corporate app whose `nuget.config` points only at an internal mirror either fails the nested restore, or the nested restore goes to nuget.org, bypassing the source mapping.
- It usually works only because the app's restore already put the same packages into `RestorePackagesPath`.
- Test: repo `nuget.config` with `<clear/>` and a local feed, user configuration with nuget.org disabled, an empty packages folder.
- Fix: pass `-p:RestoreConfigFile=<app's effective config>` (`$(RestoreConfigFile)`/`NuGetConfigFile` from the app evaluation).

**Checked and sound:**
- Plain http is refused (`MavenSource.cs:28-29`).
- No zip slip: `.aar` entries are extracted only as `classes.jar`/`libs/*.jar` to fixed names (`AndroidBinding.cs:308-312`); the census reads in memory; processor stripping rewrites archives without extracting.
- Annotation processor registrations are stripped, also from inner jars (`AndroidHost.cs:115-157`); facades are compiled with `-proc:none`.
- .NET HttpClient does not follow https->http redirects. Cross-host redirects are followed; acceptable with the lock fixed.

## 3. Resolver correctness (vs Gradle)

**R1 (medium, confirmed). Exclusions depend on the first path that reaches a module.**
- Where: a module is walked once (`ClosureResolver.cs:151`) with the exclusion set of the first path that reaches it. Gradle excludes a module only if *every* path excludes it.
- Failure: path A excludes `x:y` under `m`, path B to `m` does not. Whether `x:y` is in the closure depends on BFS order, so classes can be missing at run time.
- Also: `*:artifact` and `*:*` exclusions (common in POMs) are not matched (`:175`).
- Also: the declaration's `Exclude` removes only the module itself after resolution (`AndroidPlan.cs:229`), not the subtree only it brought, whereas Gradle prunes the subtree.
- Fix: walk with the intersection of exclusion sets (re-walk when a less-excluded path appears), support wildcards, and apply declaration excludes during the walk.

**R2 (medium, confirmed).** `strict` is global, last write wins, and is never reset between iterations (`ClosureResolver.cs:177,219`). Two conflicting `strictly` constraints are not an error (Gradle fails). A strictly from a module version that is not finally selected still applies. `rejects` is ignored (`:88`). Fix: scope strict versions to the selecting edge, report conflicts as errors, honour `rejects`.

**R3 (medium, confirmed). Unresolved modules are dropped without any message in the MSBuild path.**
- Where: `closure.Unresolved` is written into plan.json, but `AndroidCommands.Resolve` turns only `p.Errors` into NB2006 (`:165`). Nothing prints `unresolved`; only `Standalone` mentions it (`:42`).
- Evidence: StreamChat (`androidx.compose.runtime:runtime`) and Intercom (`androidx.compose.material3:material3`) have such entries.
- This contradicts the resolver's own doc ("fail closed: … never guessed"): the omission is silent. Fix: a warning or NB2006 per unresolved module, opt-out by `Exclude`.

**R4 (medium, suspected, needs a test). Kotlin Multiplatform / AGP variants.**
- Where: `PickVariant` (`Pom.cs:108-125`) ignores `com.android.build.api.attributes.BuildTypeAttr` and `org.gradle.libraryelements`, and ties go to the variant listed first.
- Failure: a library that publishes both debug and release Android variants can resolve to the *debug* artifact.
- Test: a fixture `.module` listing `debugVariantDebugRuntimePublication` first. Fix: prefer `BuildTypeAttr=release`, and treat a remaining tie as an error.

**R5 (low, confirmed).** POM `<classifier>` and `<type>` of dependencies are ignored (`Pom.cs:85-91`). A classifier dependency resolves to the main artifact.

**Checked and sound:** parent and property inheritance with interpolation depth limits; BOM imports; optional/provided/test scopes excluded; `available-at` redirects; iteration bounded at 50 with an error on non-convergence.

## 4. Mapping to Microsoft packages

**M1 (high, confirmed by plan evidence). Older Microsoft bindings replace requested versions.**
- Declared library (`AndroidPlan.cs:250-255`): `Googleid.plan.json` declared 1.2.1, gets `Xamarin.Google.Android.Libraries.Identity.GoogleId` binding 1.1.0. `Glide.plan.json` declared 5.0.10, gets 5.0.9. `FirebaseMessaging` declared 26.0.2, gets 26.0.1. The only signal is an Importance=high message ("binds 1.1.0, older than declared", `AndroidCommands.cs:262`), not a warning. The developer silently runs a version they did not declare.
- Generate mode (`:257-265`): bundled code compiled against `androidx.emoji2 1.4.0` runs against `Xamarin.AndroidX.Emoji2` 1.2.0 (Paymentsheet, Intercom; 1.3.0 for DropIn, Auth0, StreamChat) with no message at all. Gradle would pick 1.4.0. Risk: `NoSuchMethodError` at run time.
- Fix: a warning (NB2013?) for every `older*` relation. For the declared root, generate a binding instead, or require an explicit opt-in to accept the older package.

**M2 (medium, confirmed by reading). NB2003 has holes.**
- The baseline is the `artifact=` tags in nuspecs of packages in project.assets.json (`AndroidCommands.cs:374-397`). It does not see:
  - a ProjectReference'd class library that declares the same `NativeBindingMavenDependency`: its `<Id>.Binding.dll` and `.aar` flow to the app, and the app's own declaration bundles the same classes and the same `nativebinding.<id>.NBCoroutines` again. This is common in MAUI solutions;
  - `AndroidLibrary`/`AndroidMavenLibrary` items in the app;
  - third-party binding packages without `artifact=` tags.
- In all these cases the failure surfaces later as a d8 "defined multiple times" error or XA4215, not as NB2003.
- A module marked "not referenced directly: … older in the major version" (`AndroidPlan.cs:263-264`) is neither bundled nor referenced, and nothing checks that another package brings it, so its classes can be missing (Intercom and StreamChat have this for `listenablefuture 9999.0-empty`, which is harmless; the rule is general).
- Test: two projects, both declaring Mixpanel, app references library.
- Fix: include ProjectReference outputs and `AndroidLibrary` items in the baseline, and verify that "not referenced directly" modules are provided by some package.

**M3 (low, confirmed).** The snapshot is compiled into nbtool (`AndroidPlan.cs:63-70`). Staleness shows up only as M1-style "older" relations, without a message, so it is visible only in plan.json.

## 5. Compile fallback

**C1 (medium, confirmed). The fallback can remove the library's main types and the build stays green.**
- Where: `status = "compiled"` whatever the removals (`AndroidBinding.cs:166`). The summary is an Importance=high message, not a warning (`AndroidCommands.cs:579-580`).
- Evidence: Coil lost 6 types incl. `CrossfadeDrawable`, `GenericViewTarget`, `ImageViewTarget` (39 members by CS0535 alone). Nothing tells the developer at build time beyond the counts.
- Fix: emit a warning when a public type of a *declared* module is removed, and allow a per-project list of required types (like `verification/entry-points.json`) that turns a removal into an error.

**C2 (high, confirmed). The fallback does not work on Windows.**
- Where: C# errors are accepted only if `file.Contains("/generated/src/")` (`AndroidBinding.cs:411`). csc on Windows reports `obj\Debug\…\generated\src\X.cs`.
- Failure: every library that needs a fallback round fails with `compile-error`/NB2001 on Windows. Coil, Auth0, Adyen, Intercom and others needed fallback rounds here.
- This contradicts README "The Android half has no macOS assumption" and the unit tests of host decisions, which do not cover this path.
- Fix: normalise separators before matching, as `JavacErrors` does.

**C3 (low, confirmed).** Worst case is 26 rounds × 60-min timeout per `dotnet build` (`AndroidBinding.cs:122,138`), with other builds waiting up to 2 h on the lock (`AndroidCommands.cs:366`). Termination is guaranteed: no progress leads to `compile-error` (`:169`). Consider a total time limit.

**C4 (low, confirmed).** `GeneratedMembers` attributes a property getter's `[Register]` to the next line containing `(`, possibly in another type (`CoroutineFacade.cs:255`). This also feeds F3. Fix: treat `get;`/`get {` lines as the member declaration.

**C5 (low, confirmed). Determinism of the fallback.** Errors are sorted ordinally and XPaths come from file content, so it is deterministic. Not deterministic is the build output itself; see H1.

## 6. MSBuild integration

**H1 (high, confirmed by reading the cached DLLs). Generated binding DLLs are not deterministic and carry a personal path.**
- Every `…/android/v1/bindings/*/lib/*.Binding.dll` contains the PDB path, for example `<home>/…/nbcache/android/v1/tmp/Coroutines-…-37822/out/binding/obj/Debug/net10.0-android/Coroutines.Binding.pdb`, including the PID.
- Same input therefore gives different bytes, which violates the project rule. The user's home path ships inside every APK that uses a generated binding.
- Fix: build with `-p:DebugType=none` (or `PathMap`/`DeterministicSourcePaths`) and from a fixed project path, not `tmp/<entry>-<pid>`.

**H2 (medium, confirmed).** `AndroidPackLoader.PackVersion` is set only in `Standalone` (`AndroidCommands.cs:31`), never in `Resolve`. The MSBuild path passes `--android-pack-version`, puts it in the cache key (`:407`), and then reads class files with the *newest installed* pack's `Xamarin.Android.Tools.Bytecode`. Consequences: the census differs from the key, and a stale or mismatched reader is possible. Fix: assign it in `Resolve`.

**H3 (medium, confirmed). The generated props stay behind after declarations are removed.**
- Where: `obj/<proj>.nativebinding.<tfm>.g.props` is rewritten only when the plan target runs with no errors (`AndroidCommands.cs:197-210`).
- Failure: if every `NativeBindingMavenDependency` is removed, the target condition is false (`NativeBinding.Build.targets:86`), and the old PackageReferences keep being imported (`Sdk/Sdk.props:13-14`) until `obj/` is deleted. A restore error also leaves stale package references.
- Fix: write an empty props file when there are no declarations (a target conditioned on the SDK being present).

**H4 (medium, suspected, needs a test). Paths and encodings.**
- The javac `@argfile` is written as UTF-8 (`AndroidBinding.cs:325`). javac reads argfiles in the platform encoding on Windows, so a non-ASCII user profile (`C:\Users\Michał\AppData\Local\NativeBinding\…`) breaks every facade compile.
- Cache paths such as `…\android\v1\tmp\<Id>-<20 hex>-<pid>\out\binding\obj\Debug\net10.0-android\generated\src\<Fully.Qualified.Type>.cs` exceed MAX_PATH easily.
- Fix: write the argfile in the JVM's `sun.jnu.encoding` (or pass args directly), and shorten the cache layout (hash-named directories).

**H5 (low, suspected).** `NativeBindingMavenEnsureRestored` calls `Restore` from inside the build (`NativeBinding.Build.targets:149`). Two TFMs of one project that both miss packages can run it concurrently on the same `project.assets.json`. Test: multi-target `net10.0-android;net11.0-android`, cold restore with `-m`.

**H6 (low, confirmed).** No `Inputs`/`Outputs` on the Android targets, so every build runs nbtool three times (plan, check, build). Each run hashes the tool and every local repository directory (`AndroidCommands.cs:350,410`). It is cheap on a cache hit, but adds noticeable time to builds with large local repositories.

**H7 (low, confirmed).** The plan directory is read without the lock (`AndroidCommands.cs:146`) while another process deletes and moves it (`:172-174`). A narrow race gives `FileNotFoundException` and then NB2000. Fix: read under the lock, or retry once.

**NB2008/NB2009:** the SDK form puts the packages into the first restore. "Build again" (NB2009) remains only after `--no-restore` or an IDE restore without a plan. Acceptable; one alternative is to make `ImportProjectExtensionProps` re-evaluation unnecessary by emitting the package `.targets` imports into the generated props.

**Design-time builds:** lookup-only and never generating is sound. IntelliSense lacks the binding until the first CLI build (documented).

## 7. Honesty of reported numbers

- **N1 (medium, confirmed).** "Usable" for suspend members is overstated:
  - Interface members that a C# app must *implement* (Coil `Interceptor.intercept`, `Transformation.transform`, `Fetcher.fetch`, `Decoder.decode`) are counted `emitted … through the coroutine facade` because a *caller* wrapper exists. Implementing them from C# still requires a raw `Continuation`.
  - The opposite error: `CircleCropTransformation.transform` and two others are reported `notUsable` ("no Async wrapper could be generated"), yet the interface extension `TransformAsync(this ITransformation …)` is callable on them. Overrides are skipped at `CoroutineFacade.cs:287`.
  - Fix: tag interface suspend members as "callable via XAsync; implementing requires a Continuation", and report overrides as reachable through the base wrapper.
- **N2 (low).** `Task<T>` is claimed in the per-member reason only when it is true; the per-member text is honest ("returns Task<global::Java.Lang.Object?>"). The overstatement is in the README (see the claims list).
- **N3 (low, confirmed).** The message says "… binds 5.0.9, same than declared" / "older than declared" (`AndroidCommands.cs:262`): wrong English, and an older version is not flagged as a warning (see M1).

## 8. Other

- **O1 (low, confirmed).** The Coil run-time "cancellation" check uses an already-cancelled token (`tests/declared/CorpusRuntime/Coil.cs:38-45`), so no Kotlin work runs. `android-state.md:34` presents it as "honoured a cancelled token". All coroutine run-time checks run on `Task.Run` (`Checks.cs:46`), never from the UI thread, so F1 is untested.
- **O2 (low, confirmed).** Unit tests that assert too little:
  - `A_download_is_checked_against_the_strongest_published_checksum` asserts that "none published" is fine;
  - nothing tests URL-key drift in the lock (S1), Windows error paths in `Fallback` (C2), traversal in coordinates (S3), or exclusion ordering (R1);
  - `Kotlin_result_types_give_typed_tasks` uses synthetic members (F3).
- **Package check:** `.work/feed/NativeBinding.Build.0.1.0.nupkg` contains no home-folder path or user-name strings (all 12 entries scanned). `THIRD-PARTY-NOTICES.txt` covers the snapshot.
- **No notice for bundled third-party code:** the bundled `.aar`/`.jar` files go into the user's app, and there is no licence or notice listing per bundled module (POM `<licenses>`). A notice list in `report.json` would help apps comply.
- TODO/FIXME: none found in the Android sources.

## Claims in docs/README that the code does not support

- README:140, design-notes:630-636 ("`Task<T>` … bound classes"): in practice only primitives and String are typed; library types give `Task<Java.Lang.Object?>` (F3).
- README:160-165 ("a later restore or build that … reads other bytes for a recorded file stops with NB2011"):
  - the build path does not compare bytes (S2);
  - other URLs for the same module are accepted (S1);
  - grouped declarations bypass the lock entirely (`AndroidCommands.cs:236`);
  - the claim that NB2006 covers resolution problems fails for grouped plans (no `Errors` check there) and for unresolved modules (R3).
- README:166-171 "Nothing downloaded runs at build time": true for annotation processors. Not established for R8 consumer-rule file effects (S6), and manifest merge effects are not reported.
- README:173-176 / android-state:63 "no macOS assumption": the compile fallback is POSIX-only (C2); the argfile encoding and MAX_PATH issues are unaddressed (H4).
- CLAUDE.md / design "deterministic (same input + toolchain = same bytes)": the binding DLLs are not (H1).
- ClosureResolver doc "Fail closed: errors and unresolved requests are part of the result, never guessed": they are in plan.json, but unresolved ones are not surfaced to the developer (R3).
- android-state:34 "Coil … honoured a cancelled token": only a pre-cancelled token was tested (O1).

## Not reviewed

- `ApiCensus.cs` beyond the suspend/flow tagging and exclusion rules (Kotlin metadata matching, value classes, `PropertyFor`), and `RegisterDump.cs` (Microsoft-package report correctness).
- `microsoft-packages.json` content and `scripts/update_android_packages.py`.
- The scripts (`verify*.py`, `android_corpus.py`, `android_runtime_corpus.py`) and the iOS half.
- The generated C# of the corpus bindings: `NBAsync.g.cs` and `generated/src` are not kept in the cache, so report entries could not be compared against the generated members for a corpus library. Only the golden files and the per-member reasons were compared.
- Whether .NET for Android actually feeds `.aar` `proguard.txt` to R8 (S6 is conditional on it).
- Behaviour under CoreCLR on Android (GC bridge differences for the callback peers).
