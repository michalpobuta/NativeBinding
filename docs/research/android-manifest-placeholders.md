# Android: manifest placeholders of declared Maven libraries (design, not implemented)

State: 2026-11-29, design only. Nothing here is built or measured beyond what the cited files and logs show.
Toolchain read: .NET SDK 11.0.100, Android workload 37.2.31 (`~/.dotnet/packs/Microsoft.Android.Sdk.Darwin/37.2.31/tools/`).
No build was run for this document (a verification run was in progress); every "to verify by building" is open.

## 1. The failure today

Library: `com.auth0.android:auth0:4.3.1` (corpus id `Auth0`, `reference/measurement/tools/corpus-android.json`, mode
`generate`: no Microsoft binding package, so the `.aar` is bundled into the generated binding and its manifest reaches
the app's manifest merger).

Exact errors, .NET 11 run of 2026-11-29 (`.work/android/corpus/Auth0/result.json`, `build.log` lines 596-599, 633-639):

```
Xamarin.Android.Common.targets(1588,3): error XAAMM0000: <obj>/Debug/net11.0-android/android-arm64/AndroidManifest.xml Error:
Xamarin.Android.Common.targets(1588,3): error XAAMM0000: 	Attribute data@host at AndroidManifest.xml requires a placeholder substitution but no value for <auth0Domain> is provided.
Xamarin.Android.Common.targets(1588,3): error XAAMM0000: 	Attribute data@scheme at AndroidManifest.xml requires a placeholder substitution but no value for <auth0Scheme> is provided.
```

The .NET 10 run (`.parallel-work/dotnet11-toolchain/net10-baseline/summary.json`, `androidCorpus`, `Auth0`) has the
same two lines from pack 36.1.53, line 1697. `verification/android-baseline.json` records the failure with
`errorMatches: "requires a placeholder substitution but no value for <auth0(Domain|Scheme)>"`.

Where it stops: target `_ManifestMerger` (`Xamarin.Android.Common.targets:1577-1604`), task `ManifestMerger` at line
1588. That target runs after `_GenerateJavaStubs` (line 1621), so the binding has already been generated and the app's
C# compiled (the corpus log shows the NativeBinding summary "1515 of 1619 members usable" before the error). The
failure costs a full build (60 s in the corpus) before it appears.

Where the placeholders sit: the error names `data@host` and `data@scheme`. From the bundled-contents report
(`.work/android/corpus/Auth0/reports/Auth0.report.json`, `bundledContents`) the manifest declares
`activity com.auth0.android.provider.AuthenticationActivity` and `activity com.auth0.android.provider.RedirectActivity
(exported)`; the `<data>` element is in the intent filter of `RedirectActivity`. Not checked against the 4.3.1 `.aar`
bytes (the cache that held them was deleted with the corpus work directory): whether that `<data>` also uses
`${applicationId}` (in `pathPrefix`, as Auth0's documentation describes). Only `auth0Domain` and `auth0Scheme` are
reported missing, so a `${applicationId}`, if present, was substituted.

## 2. What .NET for Android 37.2 offers

| Statement | Source |
|---|---|
| Property `AndroidManifestPlaceholders`: "A semicolon-separated list of key-value replacement pairs for AndroidManifest.xml, where each pair has the format `key=value`." The documentation shows it only for the app's own manifest. | https://learn.microsoft.com/en-us/dotnet/android/building-apps/build-properties#androidmanifestplaceholders |
| Default: empty (`<AndroidManifestPlaceholders Condition="'$(AndroidManifestPlaceholders)' == ''"></AndroidManifestPlaceholders>`). | `Xamarin.Android.Common.targets:274` |
| Passed to the `ManifestMerger` task as `ManifestPlaceholders="$(AndroidManifestPlaceholders)"`, together with `LibraryManifestFiles="@(ExtractedManifestDocuments)"`. | `Xamarin.Android.Common.targets:1594-1595` |
| `ExtractedManifestDocuments` are the manifests of every imported Android library (output `ManifestDocuments` of `ReadImportedLibrariesCache`). That covers `.aar` files of NuGet binding packages and the sidecar `.aar` files next to a referenced assembly, which is how our bundled `.aar`s reach the app (`docs/design-notes.md`, the `_ResolveAars` paragraph). | `Xamarin.Android.EmbeddedResource.targets:94-99` |
| The task writes a response file for `com.xamarin.manifestmerger.Main` with `--main`, `--overlays`, `--libs`, `--placeholder`, `--out` (strings next to each other in `Xamarin.Android.Build.Tasks.dll`). `Main` hands over to Google's `com.android.manifmerger.Merger`, whose usage text is `--placeholder [name=value]`. So each pair becomes one `--placeholder name=value`, and Google's merger applies placeholder values to library manifests as Gradle does. | strings of `Xamarin.Android.Build.Tasks.dll`; classes `com/xamarin/manifestmerger/Main.class` and `com/android/manifmerger/Merger.class` in `tools/manifestmerger.jar` |
| A malformed value is error XA1010: "Invalid `$(AndroidManifestPlaceholders)` value for Android manifest placeholders. Please use `key1=value1;key2=value2` format." | string in `Xamarin.Android.Build.Tasks.dll` (`XA1010` next to `--placeholder`) |
| The same property also feeds `GetAndroidPackageName` (placeholders in the app's own manifest `package`). | `Xamarin.Android.Common.targets:634-640` |
| The value is part of the build-properties cache (`_PropertyCacheItems Include="AndroidManifestPlaceholders=…"`), which is an input of `_ManifestMerger`: changing a value re-runs the merge. | `Xamarin.Android.Common.targets:1004`, `1579` |
| A missing value: Google's `PlaceholderHandler` reports "Attribute %1$s at %2$s requires a placeholder substitution but no value for <%3$s> is provided." For an application merge it is an error (the Auth0 build). | string in `com/android/manifmerger/PlaceholderHandler.class`; section 1 |
| `${applicationId}` in a library manifest is filled in without any property: `PlaceholderHandler` and `ManifestMerger2` have `applicationId` and `packageName` constants and a `mainManifestPackageName`. Proven for `applicationId` on our own fixture: `dev.nbexp.fixture:r8bait` has `android:authorities="${applicationId}.nbexp-r8bait"` and its app builds (`verification/summary.md:426`, PASS, .NET 11 run of 2026-11-29). That the merged value is the app's `ApplicationId` was not checked. | `tests/fixtures/MavenRepo/build_repo.py` (r8bait manifest); summary |
| Google documents `${applicationId}` as the one built-in placeholder; others come from `manifestPlaceholders`. | https://developer.android.com/build/manage-manifests#inject_build_variables_into_the_manifest |

To verify by building (not in any file or document I could read):
- that `--placeholder` values are applied to library manifests passed with `--libs` in .NET's merger (strongly implied
  by the code path, not observed);
- whether `packageName` is built in like `applicationId`;
- the split rules: on the first `=` or on every `=`; whether keys and values are trimmed; whether `%3B` in the MSBuild
  property can carry a `;` inside a value (MSBuild unescapes before the task splits, so probably not);
- whether a value may be empty, and whether a resource reference such as `@string/com_auth0_domain` (Auth0's Gradle
  instructions use one) passes through and is resolved by aapt2;
- whether a placeholder in a comment or text node (not an attribute) is reported by the merger.

The tool already has everything Gradle's `manifestPlaceholders` gives, through Microsoft's own property. What is missing
is not a way to pass values but a message before the late merger failure. The baseline reason ("there is no way to pass
them yet") and `docs/research/android-state.md` say otherwise; see "Contradictions" at the end.

## 3. Design options

Rules that bind every option: deterministic output; fail closed; no value invented by the tool; bundled bytes verified
against the lock (`PlanFiles.ReadVerified`, as the NB2012 check `AndroidCommands.MinSdkOfBundled` does).

### A. Detect and error only
nbtool reads the manifests of the bundled `.aar`s, lists `${name}` placeholders, and stops with one NB error when any
is present (except built-ins). The app has no way past it short of excluding the library. Simple, but it blocks a
library that the SDK can already build with the right property. Rejected alone.

### B. Values on the item or a NativeBinding property, forwarded into `AndroidManifestPlaceholders`
`<NativeBindingMavenDependency … ManifestPlaceholders="auth0Domain=…;auth0Scheme=…" />` or `NativeBindingManifestPlaceholders`,
appended by a target before `_ManifestMerger`.
- Placeholders are global in the merger (one name space for the app manifest and every library manifest); per-item
  values suggest a scope that does not exist, and two items giving the same name different values need a new rule.
- `;` in item metadata clashes with the `|`-joined `--declare` argument (`NativeBinding.Build.targets:148,251`) and with
  the `Error()` helper, which replaces `;` with `,` (`AndroidCommands.cs:115`).
- A property changed inside a target after `_CreatePropertiesCache` may not re-trigger `_ManifestMerger` incrementally
  (to verify by building).
- Duplicates a Microsoft property that already does the job. Rejected.

### C. Report only
List placeholders in report.json and the build summary; let the merger fail as today. Keeps the late, generic
XAAMM0000 after a full build. Rejected alone, kept as part of D.

### D. Detect, check against the app's `AndroidManifestPlaceholders`, error with the missing names (recommended)
- Values are given only through Microsoft's `AndroidManifestPlaceholders` in the app project. nbtool never reads,
  stores, logs or forwards a value; it reads only the keys, to decide whether each placeholder has one.
- Before generation (same place as NB2012, `AndroidCommands.cs:319-331`, generate mode only, skipped for design-time
  `--lookup-only` builds), nbtool scans the `AndroidManifest.xml` of every bundled `.aar` of the plan from verified
  bytes. Names: every `${name}` in the raw text (superset, so nothing hides in an unparseable file); locations
  (`element@attribute`, enclosing component) from an XML parse when it parses. Built-ins: `applicationId` only (proven,
  section 2); `packageName` stays a required name until a build shows it is built in.
- A name counts as supplied when the app's property has a pair `name=value` with a non-empty value after the same split
  the SDK does (`;`, then `=`). If any name of any bundled `.aar` is not supplied: NB2018 (below), no binding is
  generated (`continue`, as NB2012). If the property has an entry without `=`, nbtool does not judge it: the SDK raises
  XA1010 later; nbtool treats that key as not supplied.
- Supplied: the build continues; the build summary gets one line naming the placeholders and saying they come from
  `AndroidManifestPlaceholders` (names only).

Where names are detected: bundled `.aar`s only. Not in `.aar`s inside Microsoft's NuGet packages: their bytes are not
under our lock, nbtool does not choose them, and the merger's own XAAMM0000 is the same message any app with that package
gets. Data point: the 129 `.aar` files in the packages restored under `.work/declared/packages` and `.work/nuget-packages`
on 2026-11-29 use no placeholder except `${applicationId}` (5 files); a scan, not a guarantee for other packages.
Microsoft-package mode declarations are therefore not checked (stated in README).

report.json (part of the cached binding entry, derived only from verified bytes, so deterministic and independent of
the app): `bundledContents.manifestPlaceholders`, a sorted list of
`"<coordinate>: ${<name>} at <element>@<attribute> (<component>)"`, and per module under
`bundledContents.modules.<coordinate>.manifestPlaceholders` the sorted names. Built-in names are listed with
`" (built in)"`. Whether the app supplied them is not in report.json (it depends on the app, not on the binding);
it is in the build message.

Lock file: no change. The names follow from bytes whose SHA-256 the lock already records (`LockFile.Check`).
Binding cache key (`AndroidCommands.cs:514-521`): no change; values never enter the generation, so changing a value
rebuilds only the SDK's manifest merge (its own property cache). Plan cache key: no change. The new report field needs
the binding `format` bumped (`nativebinding-android-binding-v3`) so cached entries without the field are regenerated
once.

Fail closed: a manifest that cannot be read as a zip entry is NB2011 if the bytes do not match the lock (as now); a
manifest that does not parse as XML still yields the raw-text names (locations then read "location not parsed"). Today
`AndroidHost.BundledContents` swallows `XmlException` and `InvalidDataException` silently; the new field must not
(report `"manifestNotParsed": [<coordinate>]` instead).

Error code: NB2018 (next free; NB2007 and NB2015 are documented as unused and stay so). Text (no `;`, which
`Error()` would turn into `,`; names and modules sorted ordinal, all modules in one message per declaration):

```
NB2018: Auth0: com.auth0.android:auth0:4.3.1 uses manifest placeholders that the app does not give a value for: auth0Domain (activity com.auth0.android.provider.RedirectActivity, data@host), auth0Scheme (activity com.auth0.android.provider.RedirectActivity, data@scheme). The Android manifest merger needs a value for each: set the property AndroidManifestPlaceholders in the app project to name=value pairs separated by semicolons (for example auth0Domain=… and auth0Scheme=…). The values are the library's configuration, described in its documentation. NativeBinding does not choose them.
```

The message contains no `;` on purpose; the unit test pins the exact text.

README ("Android: declare a Maven library", and the NB20xx list at README.md:259-267):
- a short subsection "Manifest placeholders": a bundled library whose `AndroidManifest.xml` contains `${name}`
  needs a value for each name in Microsoft's `AndroidManifestPlaceholders` (example for Auth0 with made-up values:
  `<AndroidManifestPlaceholders>auth0Domain=nbtest.example.com;auth0Scheme=nbexp</AndroidManifestPlaceholders>`);
  `${applicationId}` needs nothing; NativeBinding checks names before generating and never sees or stores values;
  libraries taken from Microsoft packages are not checked (the SDK's XAAMM0000 applies);
- NB2018 in the error list: "a bundled `.aar` uses manifest placeholders that `AndroidManifestPlaceholders` does not
  supply".

## 4. Test plan

Fixture (`tests/fixtures/MavenRepo/build_repo.py`, javac only, our own code): `dev.nbexp.fixture:placeholder:1.0.0`, an
`.aar` with a one-class `classes.jar` (`tests/fixtures/MavenRepo/placeholder/src/dev/nbexp/placeholder/Marker.java`) and

```xml
<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.placeholder">
  <application>
    <meta-data android:name="dev.nbexp.placeholder.HOST" android:value="${nbexpHost}" />
    <meta-data android:name="dev.nbexp.placeholder.ID" android:value="${applicationId}.nbexp" />
  </application>
</manifest>
```

`meta-data` avoids an activity class that javac without `android.jar` cannot compile. Same fixed time stamps as the
other entries (`STAMP`), so the fixture repository stays byte-identical.

Unit tests (`tests/NativeBinding.Tool.Tests/AndroidTests.cs` or a new `AndroidManifestPlaceholderTests.cs`, in-memory
`.aar`s as `AndroidFixtures` does):
1. names from attributes, two in one attribute, order-independent output (sorted);
2. `applicationId` is built in, `packageName` is not;
3. unparseable XML: names still found, `manifestNotParsed` recorded;
4. no placeholder: no error, empty list, report unchanged except the empty field;
5. property parsing: `a=1;b=2`, whitespace, `a=` (empty: not supplied), `a` (no `=`: not supplied), duplicate keys;
6. the NB2018 text pinned exactly (one declaration, two modules, several names), and that it contains no `;`;
7. a tampered `.aar` (bytes not matching the plan) gives NB2011, not NB2018 (reuses the supply-chain fixtures);
8. cache key unchanged by the property: two runs with different values hit the same binding entry.

`scripts/verify.py`, Android step A (new function `android_manifest_placeholder_steps(step, abuild)`, called next to
`android_r8_rules_step`, apps `dev.nbexp.placeholdera`, Debug, no emulator needed):
1. no property: exit code non-zero, exactly one NB2018 naming `nbexpHost` and not `applicationId`, no XAAMM0000 in the
   log, no binding cache entry created;
2. `AndroidManifestPlaceholders=nbexpHost=nbexp-made-up-host`: builds; `obj/.../android/AndroidManifest.xml` contains
   `android:value="nbexp-made-up-host"` and `android:value="dev.nbexp.placeholdera.nbexp"` (the latter answers the
   `${applicationId}` question of section 2); report.json lists both placeholders;
3. the value changed to another made-up string: builds, the binding is a cache hit (log "cache hit"), the merged
   manifest has the new value;
4. control: the same `.aar` as a plain `AndroidLibrary` item without the property: XAAMM0000 with "no value for
   <nbexpHost>" (records what the SDK does without nbtool, as the r8 step's "recorded" case does).
Optional, run-time (read-only emulator, `dev.nbexp.*`, our own code only): read the meta-data through
`PackageManager.GetApplicationInfo(..., MetaData)` and print it. Not needed for the build claim.

Corpus (`scripts/android_corpus.py`, `reference/measurement/tools/corpus-android.json`): the Auth0 entry gets
`"manifestPlaceholders": {"auth0Domain": "nbtest.example.com", "auth0Scheme": "nbexp"}` and a
`"manifestPlaceholdersReason"` saying the values are made up (`example.com` is reserved, RFC 2606; same host as the
iOS Auth0 runtime test); `write_app` writes `<AndroidManifestPlaceholders>` from it, sorted by key. No real tenant, no
account, no launch (Auth0 is not in the Android run-time list; launching would be allowed with made-up keys only).

Baseline: when a run shows Auth0 building, `android_gate` already notes "Auth0 builds now; its entry in
knownBuildFailures can go". The entry is then deleted by hand (not by `update_android_baseline.py`, which only adds
entry points). Deleting a known failure is a tightening: from then on the Auth0 app must build. The five Auth0 entry
points stay. No entry is changed or loosened; if the run shows Auth0 failing for another reason, the gate reports a
new failure (its `errorMatches` no longer matches) and the entry stays until that is understood.

## 5. Files to change

| File | Change | Size |
|---|---|---|
| `src/NativeBinding.Tool/Android/ManifestPlaceholders.cs` (new) | scan an `.aar` manifest (raw names + XML locations), parse the property keys, build the NB2018 text | ~110 lines |
| `src/NativeBinding.Tool/Android/AndroidCommands.cs` | read `--manifest-placeholders-file`, run the check after NB2012, NB2018, summary line, doc comment | ~35 lines |
| `src/NativeBinding.Tool/Android/AndroidHost.cs` | `bundledContents.manifestPlaceholders` (+ per module, `manifestNotParsed`), stop silent swallowing for this field | ~25 lines |
| `src/NativeBinding.Tool/Android/AndroidCommands.cs` (`BuildOne`) | binding key format v2 -> v3 | 1 line |
| `src/NativeBinding.Build/build/NativeBinding.Build.targets` | `WriteLinesToFile` of `$(AndroidManifestPlaceholders)` into the state dir (one pair per line, avoids command-line quoting), pass the file | ~6 lines |
| `src/NativeBinding.Build/build/NativeBinding.Build.props` | comment: placeholders through `AndroidManifestPlaceholders` | ~2 lines |
| `tests/NativeBinding.Tool.Tests/AndroidManifestPlaceholderTests.cs` (new) | unit tests 1-8 | ~150 lines |
| `tests/fixtures/MavenRepo/build_repo.py` + `placeholder/src/.../Marker.java` | fixture `.aar` | ~20 + 3 lines |
| `scripts/verify.py` | steps 1-4 | ~70 lines |
| `scripts/android_corpus.py` | write `<AndroidManifestPlaceholders>` from the corpus entry | ~5 lines |
| `reference/measurement/tools/corpus-android.json` | Auth0 made-up values + reason | ~3 lines |
| `verification/android-baseline.json` | delete the Auth0 known failure after a run proves it builds | -4 lines |
| `README.md` | subsection + NB2018 in the list | ~15 lines |
| `docs/design-notes.md` | Android entry: placeholders, evidence, what is not checked | ~10 lines |
| `docs/research/android-state.md`, `docs/release-draft/getting-started-android.md`, `docs/release-draft/troubleshooting.md` | replace "cannot be passed yet" | ~3 lines each |
| `docs/design-android.md` (section 2.6 code list) | add NB2018 | 1 line |
| `CLAUDE.md` ("Not done: … Auth0 (manifest placeholders)") | owner's file: update only with the owner | 1 line |

## 6. Open questions only a build can answer

1. Does .NET's merger apply `AndroidManifestPlaceholders` to library manifests (`--libs`)? If not, option D's "supplied"
   path does not build, and option B does not help either (it feeds the same property). A manifest overlay or a
   rewritten bundled manifest would then be needed, which is a larger change (the bundled bytes would differ from the
   locked ones).
2. Is `packageName` built in? Split on the first `=`? Trimming? Empty values? `@string/...` values?
3. Does the merged manifest carry the app's `ApplicationId` for `${applicationId}` (fixture step 2)?
4. Does Auth0 4.3.1 build with made-up values, or does the next error appear (for example its `pathPrefix` or a resource
   check in aapt2)? Its manifest bytes were not inspected for this document.
5. An app that replaces the library's activity with `tools:node="replace"` in its own manifest: does the merger still
   require the placeholder values (substitution before merge)? If not, NB2018 would block a build the SDK accepts;
   the app can still give any value to pass the check, but the rule should follow what the merger does.
6. Incremental build: a changed value re-runs `_ManifestMerger` (property cache) and nothing of NativeBinding's?

## Contradictions found while reading

- `verification/android-baseline.json` (Auth0 `reason`), `docs/research/android-state.md:23-24`,
  `docs/release-draft/getting-started-android.md:273` and `docs/release-draft/troubleshooting.md:258` say the
  placeholders "cannot be passed yet". The workload passes `$(AndroidManifestPlaceholders)` to the merger together with
  the library manifests (`Xamarin.Android.Common.targets:1594-1595`); the corpus app simply does not set it. Whether it
  builds is to verify, but "no way to pass them" is not what the targets show.
- `AndroidHost.BundledContents` drops a manifest that does not parse (`catch (System.Xml.XmlException) { }`) without
  a trace in report.json, against the fail-closed rule (not a placeholder issue itself, but the new field must not
  inherit it).
