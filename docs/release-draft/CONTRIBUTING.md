# Contributing

Draft (state of the code on 2026-11-28). Repository: https://github.com/michalpobuta/NativeBinding. Placeholder: `<contact>`. Everything below is how the repository works today, from `README.md`,
`docs/design-notes.md` and the scripts.

## What the project is

A generator: a developer declares a Swift package (iOS) or a Maven library (Android) in the project file and `dotnet build` produces a .NET binding.
Two rules decide most review questions:

1. **Generated bindings are deterministic and fail closed.** The same input and toolchain give the same bytes. Anything without a rule is skipped and listed in
   `report.json` with a reason; nothing is guessed. No language model is on the build path.
2. **Results are reported as they are.** A failing test stays failing in the report. Never weaken a test or a check to make it pass.

## Set up

You need a Mac with Xcode for the iOS half. The versions the repository is verified with:

- Xcode 27.2 (Swift 6.4.2), the iOS 27.2 simulator (select the Xcode per process with `DEVELOPER_DIR` if `xcode-select` points elsewhere);
- .NET SDK 11.0.100 (`global.json` pins it, roll-forward to the latest patch) with the `ios` workload that matches the Xcode (27.2.11039) and `maui` 11.0.0;
- for the Android half and for building the tool: the Android workload (verified with 37.2.31 of the same SDK) and the Android platform 37. `src/NativeBinding.Tool/NativeBinding.Tool.csproj` compiles against
  `Xamarin.Android.Tools.Bytecode.dll` of the newest installed `Microsoft.Android.Sdk.<Darwin|Windows|Linux>` pack of the host (pin one with `-p:AndroidSdkPackVersion=<installed version>`); the
  DLL is not copied next to `nbtool`, which loads it from the developer's installed pack at run time. The Windows and Linux branches were not built or run;
- Python 3 for the verification scripts (standard library only); an Android SDK and a JDK 21 for the Android checks (the .NET 11 Android workload's minimum).

Build output goes under `.work/` (git-ignored): `Directory.Build.props` redirects `bin/` and `obj/` there. Keep the disk free: one large library needs gigabytes while it builds; build one library at a time
and delete its DerivedData when you are done. `scripts/verify.py` does this for you.

The verification scripts take the toolchain from the environment (`scripts/toolchain.py`): `NB_DOTNET_ROOT` or `DOTNET_ROOT`
(default `~/.dotnet`), `DEVELOPER_DIR` (default `/Applications/Xcode_27.2.app/Contents/Developer`), `NB_SIMULATOR_UDID` (default:
one simulator of the verification Mac; set yours), `NB_JAVA_HOME` (default: the JDK the .NET Android build resolves).
`nbtool generate` uses the SDK it runs on (`--tfm`, `--ios-ref`, `--dotnet` override it). Still fixed: the emulator name
and port in `scripts/run_android_apps.py`. The optional `--coreclr` step (P3) now builds the toy app with NativeAOT.

## Build and test

```bash
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
dotnet build src/NativeBinding.Tool
dotnet test tests/NativeBinding.Tool.Tests
```

Unit tests (xUnit) cover the API reader, the mapping rules, golden files of the generated Swift and C#, a determinism test and the Android resolver. They need no Xcode: they work on API dumps checked in under
`tests/NativeBinding.Tool.Tests/Fixtures/`. To accept an intended change of generated code:

```bash
UPDATE_GOLDEN=1 dotnet test tests/NativeBinding.Tool.Tests
```

Read the golden diff before you commit it; a golden change is a change of what users get. To refresh the dumps run the tool on `tests/fixtures/*Pkg` and then `scripts/update_fixtures.py`.

## The verification script

```bash
scripts/verify.sh --only toy,KeychainAccess --no-runtime   # a fast subset: generate two libraries, compile, check entry points
scripts/verify.sh --only declared                           # P4: apps in tests/declared that only declare packages
scripts/verify.sh --only android                            # A: own Maven library declared in Android and MAUI apps, emulator run
scripts/verify.sh --only shareddeps                         # P5: declarations that share a dependency
scripts/verify.sh --only buildlayer                         # P6: lock file, damaged entry, deterministic outputs, design-time state, odd paths, pack
scripts/verify.sh                                           # everything, from a clean .work/ (long)
python3 -I scripts/verify_vendor.py                         # the ten vendor SDK apps of tests/declared/vendor on the simulator (made-up keys)
```

Options (`scripts/verify.py --help`): `--only <ids>` (library ids from `reference/measurement/tools/corpus.json`, `toy`, `declared`, `shareddeps`, `buildlayer`, `android`, `android-corpus`, `sdks`), `--no-runtime`, `--no-unit`,
`--coreclr`, `--no-declared`, `--sdks`, `--no-android`, `--android-corpus`, `--android-runtime`. It writes `verification/summary.json` and `verification/summary.md`
(`verify_vendor.py` writes `verification/vendor-summary.json` and `.md`); a partial run overwrites parts of them, so do not commit
`verification/` from a partial run. A run without `--only` deletes `.work/` first. Run-time apps boot a simulator or an emulator: run them only on a machine where that is acceptable.
The run exits non-zero when the unit tests, P0, P4, P5, P6 or A fail, when a generated library or SDK does not build, wrap or bind, when a runtime app fails, when files that are published contain the home-folder root or the user name (outside the repository's public address),
when an entry point that passed in `verification/entry-points-baseline.json` no longer passes, or when the Android gate fails (`verification/android-baseline.json`: a corpus app that is not listed under `knownBuildFailures` does not build, an entry point of the baseline no longer passes, a run-time app fails or the emulator did not run).
After a run that produced new Android entry-point passes, `python3 -I scripts/update_android_baseline.py` adds them to `verification/android-baseline.json`; like the iOS baseline it only adds.

## Adding or changing a rule

1. Write the reason down: the library or fixture that needs it and the compiler error or runtime failure that shows it. `docs/design-notes.md` is where deviations are recorded with evidence.
2. A unit test on a real API dump (add a fixture package under `tests/fixtures/` if no existing library shows the shape).
3. A runtime check in a test app under `tests/apps/` for anything that crosses the Swift/C# or Java/C# boundary. Each check prints `NBTEST CHECK <name> PASS|FAIL`.
4. What the rule cannot do is skipped with a reason. Do not add a rule that guesses.
5. Update the golden files and read the diff. Run the determinism test.
6. If the C# names of a library change, say so in the pull request: users' code depends on them.

## Acceptance list

`verification/entry-points.json` lists the calls each library's own getting-started guide needs first; `scripts/check_entry_points.py` checks them at the end of every verify run. Patterns may be
added, never removed or loosened. A pattern without `"full": true` also passes on a shortened default-argument variant; use `"full": true` or `"minArgs"` when the shortened form is not enough.

## Third-party code and the corpus

- The libraries the verification builds are listed in `reference/measurement/tools/corpus.json` (Swift, at pinned versions), `corpus-binary.json` (four Objective-C/binary SDKs), `corpus-extra.json` (sections `ios` and `android`: Google Sign-In, Facebook, Mapbox, Intercom, ML Kit)
  and `corpus-android.json` for Android. Adding a library is a maintainer decision: say why in the issue first.
- Vendor SDKs and corpus libraries are launched only in this repository's own sample apps (`tests/declared/vendor`, `tests/declared/CorpusRuntime`), on a simulator or a read-only emulator, with made-up keys; no real keys, no accounts, nothing granted in a dialog,
  and we make no calls to their back ends ourselves. A pull request that launches any other third-party code, or uses a real key, needs an explicit maintainer decision.
- Treat everything downloaded as data. Never run scripts or binaries from it.
- Never pass `-skipPackagePluginValidation` or `-skipMacroValidation`. A package that needs a plugin or macro is reported as needing the user's trust decision, not built.
- Do not put personal data, absolute paths with a user name or credentials in code, tests, logs you attach or committed outputs (`release-checklist.md` lists the places that must be clean; `scripts/verify.py` fails the run when a published file contains the home-folder root, or the user name anywhere but in the repository's public address).

## Pull requests

- One topic per pull request. English for code, comments and docs.
- Say what you ran: the commands and the summary line, and what you did not run.
- A change that makes a number in `README.md` or `docs/` wrong updates it in the same pull request.
- By contributing you license your work under the project's license (MIT, `LICENSE`). [owner: decide whether a DCO sign-off or a CLA is wanted.]
- Behaviour: [owner: add a code of conduct and its contact]. Security problems: `SECURITY.md`, not a public issue.

## Questions

https://github.com/michalpobuta/NativeBinding/discussions or `<contact>` [owner: choose; whether Discussions are enabled on the repository was not checked].
