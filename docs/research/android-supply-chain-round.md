# Android supply chain round (2026-11-28)

Scope: the supply-chain, lock-file, determinism, resolver and build-integration findings of
`docs/research/review-android.md` (sections 2–6 and 8; the facade findings of section 1 are another round's) and the
coordinator's measurements E1–E5. This file is the state of the round: what changed, the proof, what is not done.

Baseline before any change (2026-11-28 00:31): unit tests 274/274; `scripts/verify.sh --only android`: every A step PASS;
exit 1 only from the pre-existing "publishable leaks" check (`docs/research/review-*.md`,
`docs/release-draft/release-checklist.md`, `scripts/__pycache__` contain the home-folder root).

Proof run after the changes: `scripts/verify.sh --only android --no-unit --no-runtime` at 01:03–01:08, every A step PASS
(31 steps, 16 of them new), log `.work/android/logs/*.log`, `verification/summary.json` → `android.steps`. Unit tests:
323/323 (49 new in `tests/NativeBinding.Tool.Tests/AndroidSupplyChainTests.cs`).

## Task 1 — E1/S2, grouped declarations (review high 2 and 3): done

- `Android/Integrity.cs` (new): `FileRecord`, `IntegrityException`, `MavenNames`, `PlanFiles`. Every archive the binding
  step uses is copied and the copy compared with `plan.files` (`AndroidBinding.Run`, `AndroidCommands.MicrosoftReport`,
  `MinSdkOfBundled`); in microsoft-package mode the declared module's archives are now downloaded at plan time, so they are
  in the plan and the lock. A file without a record, from another repository, or with other bytes is NB2011; nothing is
  generated, cached, referenced (references.txt is empty when any error occurred) or packaged.
- `MavenSource`: a download writes `<file>.nbdownload` (SHA-256, checksum check, time); a cached file is used only with
  that record and only while its bytes match it (else IntegrityException → NB2011, no silent repair). Cache entries of the
  older layout (no record) are downloaded again.
- Grouped declarations: the groups are computed from the individual plans at restore and at build alike; a group's plan is
  resolved at restore (network, `Errors` → NB2006, lock entry under the joined Id, plan cached after the lock check) and
  only looked up at build (missing → NB2008).
- Verify A (new): Mixpanel 8.13.0 (Central, bundled) in `.work/android/tamper/TamperApp`: valid modified cached .aar
  (one extra entry), plan cache kept, binding cache removed → NB2011, no binding entry, empty references.txt, no APK
  (`s2-tampered.log`); the same with the download record rewritten to match the modified bytes → NB2011 from the plan
  comparison (`s3-tampered-record-too.log`). Unit tests: `A_cached_artifact_changed_after_its_download_…`,
  `…download_record_was_changed_too…`, `A_file_the_plan_has_no_record_of_or_from_another_repository_is_refused`.

## Task 2 — E2 stale state: done

A plan is cached only after its lock check (`Plan()` in `AndroidCommands.Resolve`); a plan cannot be made from a changed
cached file at all (download record). Verify A: right bytes back → next build succeeds without cleaning
(`s4-restored.log`); modified .aar with the plan cache removed → NB2011 at restore and no plan directory cached
(`s5-tampered-no-plan.log`); right bytes back → build succeeds (`s6-restored-no-plan.log`).

## Task 3 — S1, S7, locked mode, TFM pruning: done

- Lock entry (`android.<Id>`): `coordinate`, `group` (for a group), `targetFrameworks`, `modules`, `packages` (the
  Microsoft package versions), `substitutions`, `files` ("g:a:v/file" → `repository`, `sha256`). A file from another
  repository, a file without a record (no longer silently added), other packages or substitutions → NB2011. An intended
  change: delete `android.<Id>` and restore (README).
- `NativeBindingLockMode=locked` now applies to Android (`--lock-mode`): never writes; a missing or different record is
  NB2011. `targetFrameworks` per entry and `--target-frameworks` ($(TargetFrameworks)): a TFM restore removes only its own
  claim, entries of TFMs the project no longer has go; one Id with two coordinates in two TFMs is NB2011 ("give them
  different Ids"). Saves replay this run's changes on the section on disk under an Android writers' lock (two TFM restores
  in parallel keep each other's records). First-format records (`artifacts`, URL → SHA-256) are converted only when every
  pin holds.
- Verify A: other repository → NB2011 (`s7`), file without record → NB2011 and not added (`s8`), locked mode without a
  record → NB2011 and the file unchanged (`s9`), update mode records again (`s10`). Unit tests: lock pins, locked mode,
  TFM settling, two writers, first-format conversion.
- Existing tests changed (format change only): `AndroidDownloadTests.Lock_file_records…` and `LockDocumentTests` helper
  plans now use `files` instead of `artifacts`; the verify lock steps read `files[...]["sha256"]`.

## Task 4 — S3 path traversal: done

`MavenNames` (group `^[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*$`, artifact/version/file `^[A-Za-z0-9_][A-Za-z0-9_.+-]*$`, no
`..`, ≤ 200 chars) checked in `RelPath`/`FileRel`/`MetadataRel`, for POM dependencies, parents and BOM imports, Gradle
dependencies, constraints, available-at and `files[].url`/`name`; `MavenNames.Under` asserts every cache and local path
stays under its root. A violation is an error of the module whose metadata has it (NB2006). Unit tests with hostile POM
dependency, hostile `.module` file URL, hostile parent.

## Task 5 — E3/H1 determinism: done

Binding project: `DebugType=none`, `DebugSymbols=false`, `PathMap=$(MSBuildProjectDirectory)=/_/`; inputs are verified
copies inside the project referenced by relative paths; the work directory is `tmp/<12 hex of key+pid>`. SDK output
normalised: only `<Id>.Binding.aar` (entries rewritten in ordinal order with time stamp 2000-01-01; the content of each
entry is unchanged). Not normalised and not needed: the DLL (deterministic once it has no PDB/debug directory), the
bundled `.aar` copies. Verify A `determinism`: AndroidDeclaredApp generated in two cache directories → the five lib/
files (Greeter.Binding.dll/.aar/.001-greeter-1.0.0.aar, Coroutines.Binding.dll/.aar) have identical SHA-256, and none
(nor any entry of the .aar files) contains the home folder, the user name, this checkout's path or the cache path.
Unit test: `A_normalized_zip_has_the_same_bytes…`.

## Task 6 — M1 versions: done

`Substitution` (AndroidPlan.cs): every Microsoft package that binds another version than the closure asks for; older ones
are warning NB2013 (declared library: both versions and `MicrosoftPackage="false"`, new item metadata that generates the
declared version; dependency: package, both versions, "the snapshot has one version per package, add a newer
PackageReference"). In report.json (`substitutions`) and the lock (`substitutions`). Picking another package version is not
possible: the pinned snapshot has one version per module. Unit tests for both cases.

## Task 7 — host assumptions: done (decisions unit-tested; nothing built on Windows here)

C2: `AndroidBinding.ErrorKind` classifies errors with either separator (test with Windows csc/javac paths); `Strip` too.
`MavenRepository.DirName` trims `/` and `\`. javac: `-J-Dfile.encoding=UTF-8 @argfile` (H4 encoding). MAX_PATH: the work
directory is shorter (`tmp/<12 hex>` instead of `tmp/<Id>-<20 hex>-<pid>`), not solved in general (generated file names
are the binder's). Checked and left: `PackageArchives`, `JavacErrors`, `WriteDeterministicJar` already normalise; LF/CRLF
reads use ReadAllLines/Trim; package folder names are lower-cased by NuGet on every host.

## Task 8 — resolver and silent drops: done

| Finding | Gradle | Now |
|---|---|---|
| R1 exclusion by first path | excluded only if every path excludes | intersection over paths, re-walk; `*` wildcards; declaration Exclude during the walk prunes the subtree |
| R2 strictly | per edge; two strict versions fail; rejects honoured | per iteration from walked edges; conflict → NB2006; selected rejected version → NB2006 |
| R3 unresolved module | fails | warning NB2014 per module (report/plan `unresolved`), `Exclude` silences |
| R4 debug/release variant | consumer's build type; ambiguity fails | release before undeclared before debug; equal variants with different attributes → error |
| S5 403 cached forever | only 404 is "missing" (cached 24 h); other failures fail | same; maven-metadata.xml refetched after 24 h |
| E5/S4 no published checksum | not checked by default | Google/Central must publish one (else refused); other repositories: warning NB2017; a failed checksum request is an error, not "none published". Corrected after the round (2026-11-28): Central does not publish a SHA checksum for every file (`com/intercom/twig/1.3.0/twig-1.3.0.pom` has `.md5` only), which refused Intercom's whole closure; such a file is now checked against the MD5 checksum, recorded as "md5 ok" and reported with NB2017 |
| omitted module (absorbed dependency) | not brought either | build message per module |

## Task 9 — S6 what a bundled .aar brings: done

report.json `bundledContents` (permissions, components with exported/authorities, jni/ libraries, consumer rule files,
global rule options) and one build message per binding. Measured: the SDK passes an `.aar`'s `proguard.txt` to R8
(`ResolveLibraryProjectImports` → `ProguardConfiguration` → `_ProguardConfiguration`), and in a Release build with R8 the
fixture's `-printconfiguration <path>` wrote that file (control app with a plain AndroidLibrary item,
`r8-r8controlapp.log`). Options that read or write files (`-include`, `-printconfiguration`, `-printmapping`, `-printusage`,
`-printseeds`, `-dump`, `-applymapping`, `-injars`, `-outjars`, `-libraryjars`, `-basedirectory`, the dictionaries, `@file`)
are removed from the bundled copies' proguard.txt and listed; the same fixture through NativeBindingMavenDependency wrote
nothing (`r8-r8baitapp.log`). Global options (-dontobfuscate, …) are reported, not removed. Consumer rules inside jars
(`META-INF/proguard/`) are listed, not changed (whether the SDK feeds them to R8 was not measured).

## Task 10 — remaining medium/low findings

| Finding | State |
|---|---|
| M2 NB2003 holes | fixed: referenced projects' bindings (target `NativeBindingMavenStateDirectory`), AndroidMavenLibrary, AndroidLibrary with JavaArtifact; verify `m2-referenced-project`. Third-party binding packages without `artifact=` tags: not covered. "not referenced directly" modules: now NB2013 |
| C1 fallback removes main types | fixed: NB2016 warning, error for `NativeBindingAndroidRequiredTypes` |
| H2 PackVersion | fixed (Resolve sets it) |
| H3 stale props | fixed: target `NativeBindingMavenNoDeclarations` + stale NativeBinding references removed before each restore; verify step |
| S8 nested restore config | fixed: generated nuget.config (app's packages folder, then the app's restore sources and fallback folders from project.assets.json) passed as RestoreConfigFile. Package source mapping of the app is not carried over; a corporate-mirror test was not built |
| E4 binding-src | fixed: Additions copied; verify step |
| H4 argfile encoding / MAX_PATH | encoding fixed (-J-Dfile.encoding=UTF-8, untested on Windows); MAX_PATH only shortened |
| H7 plan read race | fixed: a failed read counts as absent and is repeated under the lock |
| damaged binding cache entry | new: files.txt of lib/; a damaged entry is generated again |
| N3 English of the message | fixed |
| C3 total time limit, H5 concurrent nested restore, H6 Inputs/Outputs, M3 snapshot staleness, R5 classifier/type, notices of bundled licences | not fixed (low; no time in this round) |

## Corpus (scripts/android_corpus.py, 2026-11-28 01:09–01:20, `.work/android/corpus/*/result.json`)

Before = `verification/summary.json` of this copy (run 2026-11-27 22:49); after = this round. Every build exit 0, APK built.

| Library | members emitted/total before → after | entry points before → after | new warnings |
|---|---|---|---|
| Mixpanel | 549/551 → 549/551 | 7/7 → 7/7 | — |
| Coil | 818/910 → 818/910 | 8/8 → 8/8 | NB2016 (4 types: BlackholeDecoder.Factory, GenericViewTarget, ImageViewTarget, CrossfadeDrawable) |
| RevenueCat | 3748/4710 → 3748/4710 | 6/7 → 6/7 | NB2016 (21 types) |
| Amplitude | 1830/1926 → 1830/1926 | 6/6 → 6/6 | NB2016 (9 types) |
| Stripe | 12269/16827 → 12269/16827 | 6/6 → 6/6 | NB2013 (emoji2 1.4.0 → Xamarin.AndroidX.Emoji2 1.2.0.2), NB2016 (499 types) |
| OkHttp | 987/2124 → 987/2124 | 10/10 → 10/10 | — |
| Glide | 1725/1865 → 1725/1865 | 5/5 → 5/5 | NB2013 (declared 5.0.10, package binds 5.0.9) |

No library changed; the release/debug variant rule and the tie rule raised no error in these seven. Corpus results now also
record NativeBinding's warnings and the "bundled archives bring" message (`nativeBindingWarnings`, `bundledContents`).
