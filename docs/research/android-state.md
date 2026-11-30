# Android half: state on 2026-11-28, 00:10

Written by the Android agent at the coordinator's request. Measured results and inferences are kept apart; every
"proven" names its evidence. Details: `docs/design-notes.md` ("Android", "Review findings"), `README.md`.

## Last full run on the current code

`scripts/verify.sh --coreclr --sdks --android-corpus --android-runtime`, 2026-11-27 22:49 → 2026-11-28 00:03,
**exit code 0**. Unit tests **186/186**; P0, P3 (CoreCLR), **P4 PASS**; iOS entry points **141/142** (Kingfisher 5/6, as
before); iOS corpus output byte-identical to `baseline-before-binary` (85 files, 0 different); **A (own Maven code) PASS,
16/16 steps** incl. both emulator apps 23/23, lock file and annotation-processor steps; Android corpus 15/16 APKs, entry
points **103/114** (11/16 complete); corpus extension 4/5 APKs, entry points **29/40** (3/5 complete); run time with
made-up keys: **Mixpanel 7/7, OkHttp 6/6, Firebase 7/7, Coil 4/4, Facebook 7/7**, Intercom not built (see below);
emulator-5580 gone afterwards. (An earlier run of the same command, started 20:41, was killed by the coordinator's pause.)

## Phase 1: declaration to working binding — done, proven

`NativeBindingMavenDependency` (MSBuild SDK form), closure resolver, Microsoft-package mapping (pinned snapshot),
Microsoft-package case, generated binding with compile fallback, companion facade, report.json, cache, lock, design-time
behaviour; multi-targeting iOS+Android in one project. Proof: verify A (all PASS above); own Java library on the
read-only emulator (23/23 in an Android and a MAUI app). Corpus (compile + link, one MAUI app per library):
OkHttp, Retrofit, Coil, Glide, Mixpanel, Amplitude, Lottie, Stripe, RevenueCat, StreamChat, Adyen, Google Maps,
AppsFlyer, OneSignal, Firebase build an APK. **Auth0 does not**: the library's manifest needs Gradle
`manifestPlaceholders` (`auth0Domain`, `auth0Scheme`); no way to pass them yet (not done). Its `minSdkVersion 26` is now
reported first as NB2012. Entry-point misses: Auth0 4/8 (type clash removal), RevenueCat 6/7, Adyen 4/5, AppsFlyer 6/9
(patterns naming APIs the pinned versions do not have), Firebase 6/8 (API class lives in a module outside the measured
one).

## Phase 2: suspend / Flow facades — done, proven on own code

`NameAsync(…, CancellationToken)` → `Task`/`Task<T>`, Flow → `IAsyncEnumerable<T>`, shape aligned with dotnet/android
#13583; default arguments: full parameter list only, no `$default`. Proof: 12 emulator checks over real kotlinx.coroutines
(delay, withTimeout, flowOf, Shared/StateFlow from another thread, exceptions, cancellation seen by Kotlin). On a real
library: Coil's `ExecuteAsync` decoded an image and honoured a cancelled token on the emulator (run before the pause).

## Phase 3: corpus extension and run time with made-up keys

- Corpus extension (`reference/measurement/tools/corpus-extra.json`, section `android`; entry points in
  `reference/measurement/android/entry-points-extra.json`): Google Sign-In (googleid 1.2.1, credentials 1.6.0, all
  Microsoft packages) 8/8, ML Kit (barcode, text, face; Microsoft packages) builds, entry points 0/8 (the API classes are
  in modules the Microsoft-package report does not measure: measurement scope, not proof of a missing binding), Facebook
  19.0.1 (generated) 8/8, Mapbox 11.35.3 (generated; its Maven repository serves without a token) 5/8 (two patterns
  name classes in other Mapbox groups, which are not measured; `CameraOptions.Builder.center` dropped), Intercom 19.0.0
  (generated binding compiles, 8/8) — **its app does not build because of Microsoft's `Xamarin.AndroidX.Paging.Runtime`
  3.5.3** (a probe app with only that package fails the same way). Done, measured.
- Run time (one emulator session per app, full run above): Mixpanel 7/7, OkHttp (Microsoft package) 6/6, Firebase (Microsoft packages, options
  in code) 7/7, Coil (suspend facade) 4/4, Facebook 7/7. No check needed REFUSED (no SDK rejected a made-up key in a
  way that reached our checks). Intercom not run (app does not build, above).
- Defects of ours found by phase 3 and fixed: XA1014 from same-named facade jars; bundled `.aar` manifests and resources
  were never in the app (classes only by an accidental glob) — now shipped next to the binding; `-android` variants not
  mapped to Microsoft's root packages (duplicate androidx.paging); entry points counted from failed bindings.

## The six review items

1. **Annotation processors** — done, proven. nbtool compiles facades with `javac -proc:none` (log shows the arguments);
   registrations are removed from bundled copies; verify A: positive control writes the marker, the declared app does not;
   before the change the same app build did. **No downloaded or restored archive of the 21 corpus libraries registers a
   processor** (every `.jar`/`.aar` of every app's binding cache and NuGet folder scanned: 0 of 136–289 per library).
   The SDK's own `javac` for Microsoft's package jars is unchanged and documented.
2. **Checksums and lock** — done, proven by unit tests and verify A (tampered hash → NB2011). Checksums `.sha512/.sha256/
   .sha1`; `nativebinding.lock.json` with an `android` section (iOS can add its own); hashes are in plan.json and so in
   the cache key. Not done: one shared lock format with the iOS agent (theirs is not in this checkout).
3. **No macOS assumption** — done for the code paths; unit tests for every host's decisions. **Unproven on Windows and
   Linux** (no build or run there).
4. **Redistribution** — done: Bytecode/protobuf-net no longer packed (loaded from the installed pack; package listing),
   `THIRD-PARTY-NOTICES.txt` for the snapshot (dotnet/android-libraries, MIT).
5. **`emittedPartially`** — done: one meaning (full signature not bound); Android adds `emittedWithoutShortenedForms`;
   all fields in `docs/report-format.md`. iOS output unchanged (byte compare above).
6. **Stale design document** — done (`docs/design-android.md` points to `CLAUDE.md`).

## Other facts

Telemetry folder: 22 files. `~/.nuget/packages`: 20 entries (18 from my earlier incident, reported; 2 newer at 16:18,
iOS runtime packs, not from my processes as far as I can tell). Nothing committed. Files I changed outside `.work/`:
`src/NativeBinding.Tool/**` (Android/*, NativeBinding.Tool.csproj, Program.cs), `src/NativeBinding.Build/**`
(build/*.targets, *.props, Sdk/*, NativeBinding.Build.csproj, THIRD-PARTY-NOTICES.txt), `tests/NativeBinding.Tool.Tests/`
(AndroidTests.cs, Golden/Android/*, AndroidFixtures/*, csproj), `tests/fixtures/MavenRepo/**`, `tests/declared/`
(Android*, MauiAndroidDeclaredApp, BothPlatforms, CorpusRuntime/*, Directory.Build.props), `scripts/` (verify.py,
verify.sh, android_corpus.py, android_runtime_corpus.py, run_android_apps.py, check_android_entry_points.py,
update_android_packages.py), `reference/measurement/` (tools/corpus-android.json, tools/corpus-extra.json,
android/*), `README.md`, `docs/design-notes.md`, `docs/design-android.md`, `docs/report-format.md`, this file,
`verification/summary.*`.

## Open

Nothing outstanding from the list above. Open: Auth0 needs a way to pass manifest placeholders; ML Kit / Mapbox /
Firebase entry points need the measured scope widened beyond the declared module group; Intercom is blocked by
Microsoft's paging package; Windows/Linux untested.
