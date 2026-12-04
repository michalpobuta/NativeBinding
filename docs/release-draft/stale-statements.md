# Statements in the repository that contradict the code or the latest reports

Draft. Rechecked on 2026-11-28 against `src/`, `scripts/`, the targets, `docs/research/ios-final-state.md`, `android-supply-chain-round.md`, `android-facade-round.md` and the sources of the code. This page edits nothing outside
`docs/release-draft/`. Numbers are not repeated here; the verification files were being rewritten while this was written.

"Now" means the statement is wrong or incomplete in the current tree. "Misreadable" means it is not false but is likely to be taken to mean something it does not.

## Fixed since the previous version of this page

These were listed as stale or as "after merge"; the work is merged and the documents in this folder now describe the final behaviour.

| Statement (where it was) | Now |
|---|---|
| README: bindings are deterministic, but the assembly embeds a path and transitive Swift versions float (draft `TRUST.md`, `faq.md`) | The binding assembly and the Release framework binary are path-free and byte-identical across two generations; the package graph is pinned in the key and in `NativeBinding.lock.json` |
| README / drafts: the error list ends at NB1005, "`NB1006` after the merge" | `NB1006` to `NB1009` exist; NB1009 (warning) is the "other Apple platforms get no binding" warning (it was NB2001 in `docs/design-notes.md` history; NB20xx is Android's range) |
| README lists the lock file as `nativebinding.lock.json` / iOS only | one `NativeBinding.lock.json` for both platforms, sections `ios` and `android`; `NativeBindingLockMode=locked` on both (NB1007 / NB2011) |
| Drafts: the native code is always built in Debug | Debug only for the app's `Debug` configuration; Release for every other; part of the key |
| Drafts: Android artifacts are checked only by transport, `javac` may load processors, the package copies two Microsoft DLLs | checksums verified at download, lock and every use; `-proc:none`, registrations removed; `Xamarin.Android.Tools.Bytecode.dll` and `protobuf-net.dll` are loaded from the installed pack and not redistributed |
| Drafts: vendor SDKs are compiled and linked only | the eight vendor SDKs are launched on the simulator with made-up keys (`verify_vendor.py`), some corpus libraries on the emulator |
| Drafts: Android `Task<Java.Lang.Object>` results; cancellation completes the Task at once; no dispatcher | typed results; the Task completes when Kotlin does; `Dispatchers.Main.immediate` on the UI thread, `Default` elsewhere; `Flow` has back-pressure |
| `CONTRIBUTING.md` / `.github/workflows/verify-macos.yml` (then `ci/verify-macos.yml`): the tool cannot be built outside macOS because of the Android pack path | the pack is chosen per host and not copied; Windows and Linux are untested |
| README property table lists no `NativeBindingPackageAuthorization` | row added (`netrc` default, `keychain`) |
| README Android: NB2001 "generation failed" only | a bare `csc exited with code 1` under NB2001 usually means a path over about 260 characters; workaround a shorter `NativeBindingCacheDir` |
| README layout: incomplete `scripts/` list | the six Android scripts added |
| README NB2003 only covers packages of the app | also `AndroidMavenLibrary`, `AndroidLibrary` with `JavaArtifact`, bindings of referenced projects |
| README item "mirrors" the proposal | "modelled on", names provisional, not compatibility |
| README "Verify": `--sdks` "compile and link only" | says it generates, compiles and links and launches nothing; `scripts/verify_vendor.py` is the script that launches the vendor apps; also `android_gate` / `verification/android-baseline.json` / `scripts/update_android_baseline.py` and the Android entry points are described |
| `docs/design.md` line 18, 68, 61, 74-76 | device slice follows the slice / RuntimeIdentifier; adapter is an associated object of the .NET object (pointer to `design-notes.md`); narrow `any P.Type` rule mentioned; 88.8 % marked as the classifier's approximation of 2026-11-26 (number untouched) |
| `docs/design-notes.md` device build, weak delegate adapter, checked setters | `-r ios-arm64` built unsigned in the declared step; A1 ownership and `nbReleased` limited to non-optional non-throwing results; read-only property plus `SetX(value, out NSError)` |
| `docs/design-android.md` lines 130, 191, 195, 196, 202, 216, 219 | each sentence kept, followed by a "built differently" pointer to `docs/design-notes.md` |

## Rows of `README.md`, `docs/design.md`, `docs/design-notes.md`, `docs/design-android.md` that were not fixed

| Document, line | Statement | Why not fixed |
|---|---|---|
| `docs/development.md` (in `README.md` until 2026-11-30), "Requirements (this repository's Mac)" | the AVD `e2e_Pixel_Phone` and an SDK path | left as instructed; one machine's settings, for a public README |
| `README.md` ("Try it"), local folder feed and `tests/declared/nuget.config` | changed on 2026-12-04 for the publication on nuget.org: step 1 references the package from nuget.org; building it from the tree is in `docs/development.md` | done |
| `docs/design-notes.md`, names section | colliding overloads get numeric suffixes | the statement is not in the document any more; the sections that exist (`Names.`) do not say it. Nothing to correct |
| `docs/design-notes.md`, "Not done" | two declared packages with the same Swift dependency "not detected" | the statement is not in the document; the "Shared dependencies" entry already describes the grouping and NB1006 |
| `docs/design-android.md`, lines 229-231 and 291 | "cannot be run under the current approval"; "today only apps of our own code are approved" | already corrected in the document ("At the time of this proposal ...", "Decided 2026-11-27") |

## Code comments and usage text (not edited)

| File | Statement | What is true |
|---|---|---|
| `src/NativeBinding.Tool/Android/AndroidCommands.cs` (doc comment at the top, lines 21-24) | lists NB2000 to NB2006 and NB2008 | NB2011 (lock), NB2012 (API level) are also errors of this command; NB2013, NB2014, NB2016, NB2017 are its warnings |
| `src/NativeBinding.Tool/Platform/PlatformTypes.cs` (line ~124), `Build/Pipeline.cs` (`Dotnet` default) | default paths under `/usr/local/share/dotnet` | developer-machine defaults of `nbtool generate` / `emit`; the MSBuild path never reaches them (B4) |

## `CLAUDE.md` (not edited; not a public document)

| Statement | What is true |
|---|---|
| "Current scope: the iOS half." | the Android half (resolver, mapping, binding, facades, supply chain) is built and verified; the same file's later section says so |
| "the four SDKs ... generated only by `scripts/verify.sh --sdks` and only compiled and linked, so nothing about their behaviour in a running app is verified" | the eight vendor SDKs are launched on the simulator with made-up keys (`scripts/verify_vendor.py`); the owner's decision of 2026-11-27 is recorded in the same file under "Two further decisions" |

## `docs/research/` (not edited)

| File | Statement | What is true |
|---|---|---|
| `hardening-ios-generator.md` | rounds 1 to 3 carry statements corrected at the end ("Correction (2026-11-27, final iOS state)") | read the correction section first |
| `vendor-sdks-at-runtime.md` | the result table: Facebook 12/13, Google Maps 25/25 "with vendor-fix-1", Mapbox 9/9, Intercom 13/13, Firebase 21/21 | the final state is in `ios-final-state.md` and `verification/vendor-summary.md` (later fixes, more checks) |
| `android-state.md` | "no macOS assumption", "tampered hash -> NB2011" proves the lock entry only, untyped `Task<Java.Lang.Object>` | superseded by `review-android.md` and the two rounds |
| `adoption.md` | "Repo status: Android proposal only; measured 'stopped' for 8 of 13 listed libraries with one line today" | the Android half is built; the "stopped" count is the baseline of one `AndroidMavenLibrary` line |

## Contradictions between sources (for the coordinator)

- `CLAUDE.md`, "Third-party code", first paragraphs: binary SDKs are "compile and link only" and "never launch anything that contains them"; the same file's later paragraph ("Two further decisions", 2026-11-27) replaces that with
  launching on the simulator and the emulator with made-up keys. The earlier text is still there, unmarked, and a reader of the top of the section is misled. The Repository section of `CLAUDE.md` also still says the four SDKs are "only compiled and linked, so nothing about their behaviour in a running app is verified".
- `README.md`, "Verify": `scripts/verify.sh --sdks` is "compile and link only", while the "Run time:" paragraph says the same SDKs run on the simulator. Both are true (two scripts), but `--sdks` alone does not say so.
- `docs/report-format.md` says `emittedPartially` is always 0 on Android and `emittedWithoutShortenedForms` is the full-parameter-list-only count. `make_catalog.py` printed `emittedPartially` under the Android column "of which only the full parameter list" (always 0); it now prints `emittedWithoutShortenedForms`. `README.md` and the build summary line use the full-parameter-list wording; only `report-format.md` states both definitions.
- `docs/research/vendor-sdks-at-runtime.md` (Facebook 12/13, Intercom 13/13, Mapbox 9/9, Firebase 21/21) against `docs/research/ios-final-state.md` and `verification/vendor-summary.md` (later: more checks, all passing): the first is an earlier state, not marked as such at the top.
