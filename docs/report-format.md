# report.json: one format, both platforms

Every generated (or, on Android, Microsoft-bound) declaration writes `report.json` next to its binding and copies it to
`obj/<config>/<tfm>/<rid>/nativebinding/<Id>/`. Fields shared by iOS and Android have one meaning on both.

## `members` (counts)

| Field | iOS | Android | Meaning |
|---|---|---|---|
| `total` | yes | yes | public callable members of the declared library (iOS: functions, initializers, properties, subscripts after the exclusions in `docs/reference-ios.md`; Android: public/protected methods, constructors and fields of the measured modules) |
| `emitted` | yes | yes | callable from C# (Android: as bound, or through a facade) |
| `emittedPartially` | yes | yes (always 0) | emitted, but **the form with every parameter is not bound**: only shortened default-argument variants are (`fullSignature: false`). The Android binder always binds the full parameter list, so this is 0 there |
| `emittedWithoutShortenedForms` | – | yes | emitted with the full parameter list only: the Kotlin default-argument (shortened) forms are not available (`fullSignature: true`, tag `default-args`) |
| `emittedWithShortenedForms` | – | yes | of `emitted`: members with Kotlin default arguments bound with the full parameter list **and** at least one shortened form (a JNI overload calling the `$default` helper or the synthetic constructor; `fullSignature: true`; the reason names the forms). `emittedWithShortenedForms + emittedWithoutShortenedForms` is the number of emitted members with default arguments |
| `shortenedFormOverloads` | – | yes | the number of those overloads (a member with three trailing defaulted parameters has up to three) |
| `emittedThroughFacade` | – | yes | of `emitted`, through the generated companion facade |
| `emittedThroughCoroutineFacade` | – | yes | of `emitted`, through a generated `…Async` / `AsAsyncEnumerable` facade |
| `notUsable` | – | yes | bound, but not callable as bound (a suspend function or Flow without a facade) |
| `emittedThroughSyntheticFacade` | – | yes | of `emitted`: public `@JvmSynthetic` Kotlin members (hidden from Java, tag `jvm-synthetic`) reached through the generated reflection facade; the suspend ones are in `emittedThroughCoroutineFacade` |
| `emittedThroughBaseWrapper` | – | yes | of `emittedThroughCoroutineFacade`: suspend overrides callable through the `…Async` wrapper of the member they override |
| `untypedTaskResults` | – | yes | of `emittedThroughCoroutineFacade`: wrappers that return `Task<Java.Lang.Object?>`; the member's reason says why (Kotlin collection, type parameter, no bound type) |
| `skippedByRule` | yes | yes | not bound, by a rule of the generator (reason recorded) |
| `dropped` / `droppedByFallback` | `droppedByFallback` | `dropped` | not bound: removed by the compile fallback or not produced by the binder (reason recorded) |

## Per declaration (`declarations[]`)

`path` (Android: `package.Outer.Inner.member(param types)`, constructors as `<init>`; iOS: the Swift declaration),
`kind`, `status` (`emitted`, `notUsable`, `skipped`, `dropped`, `excluded`), `reason` when not plainly emitted,
`fullSignature` for emitted callable members that have default arguments (true: the full parameter list is bound),
Android also `tags` and `jvm` (descriptor).

## User additions (`additions`, both platforms; 2026-11-30)

Present only when the item has `SwiftAdditions` (iOS) or `JavaAdditions` (Android). The declarations of the additions are in
`declarations[]` like the library's, with `"additions": true` (iOS: their `module` is `<Id>Additions`). Every other count of
the report (`members`, iOS `types`, `enumCases`, `skipReasons`, `dropErrors`, Android `reasons`) is the library's alone, so a
library's numbers do not change because additions exist. The object `additions`:

| Field | iOS | Android | Meaning |
|---|---|---|---|
| `directory` | yes | yes | the metadata value as written on the item |
| `files` | yes | yes | the files compiled, relative to the directory, in the order used |
| `sha256` | yes | yes | the content hash that is part of the cache key (relative paths and bytes) |
| `module` | yes | – | the Swift module the additions are compiled into, `<Id>Additions` |
| `classes`, `jar` | – | yes | the classes javac wrote, and the jar the binding project binds |
| `members` | yes | yes | the additions' own counts, with the fields of the library's `members` (iOS: `total`, `emitted`, `skippedByRule`, `droppedByFallback`, …, `excluded`; Android: `total`, `emitted`, `notUsable`, `skippedByRule`, `dropped`) |
| `types` | yes | – | the additions' types (`total`, `emitted`, `skipped`, `dropped`) |
| `notBound` | yes | – | declarations the build warns about (NB1011): skipped (including members of an extension that has no rule, and conformances an extension adds) or dropped |
| `removedTypes` | – | yes | classes of the additions the compile fallback removed (NB2023) |
| `errors` | – | on failure | javac's errors (`status` `additions-compile-error`, NB2021) or the classes whose names are taken (`additions-collision`, NB2022) |

A failed iOS generation because of the additions has `stage` `additions-build` and `additionsErrors` (the compiler's errors as
`<directory>/<file>:<line>:<column>: error: <message>`, NB1010), or, for additions whose members Swift cannot tell from the
library's, the `failure` text and each such pair in `errors` (NB1010, "cannot be used").

iOS, members of extensions of library types (since 2026-11-30): a member of the additions' `extension Keychain { … }` is a
declaration with `"additions": true`, `module` `<Id>Additions` and the `path` of a member of the type (`Keychain.allEntries()`);
when bound its selectors start with `nbx_`. A conformance an extension adds is an entry of its own with `kind` `Conformance`,
`path` `<Type>: <Protocol>` and `status` `skipped` (counted in `notBound`, in neither `members` nor `types`). Without
additions no declaration has these shapes and the report is what it was.

## Android only

`mode` (`generate` / `microsoft-package`), `status` (`compiled`, `compile-error`, `microsoft-package`, and for JavaAdditions
that cannot be compiled or whose class names are taken `additions-compile-error` / `additions-collision`; an entry point
counts only from a report whose status is `compiled` or `microsoft-package`), `rounds` (each binder / javac attempt),
`fallback` (`repairs`, `removals`, `facadeDrops`, `asyncWrapperDrops`), `facades`, `facadeShapes`, `asyncWrappers`,
`flowExtensions`, `shortenedForms` (shortened forms of Kotlin default arguments: `enabled`, `off` with the reason when switched off, `overloads`, `members`, `constructorOverloads`, `helpersKept` (R8 keep rules), `skippedByReason` (members with default arguments that got no form, or not every form, by reason), `compileFallbackDrops`, `superclassRule` (`formsLeftOut`, `membersAffected`, `membersWithoutAnyForm` for a superclass method of the same name and parameter count; `unreadableSuperclassClasses`, `unreadableSuperclassFormsLeftOut`, `unreadableExamples`), `innerClassConstructors`, `ambiguousNameArityMatches`), `annotationProcessorRegistrationsRemoved` (from bundled copies), `measuredModules`, `bundledModules`,
`packageReferences`, `reasons` (top reasons for members that are not usable), `microsoftAssemblies`
(Microsoft-package case).

### Android: supply chain (2026-11-28)

`substitutions` (every module the app gets from a Microsoft package that binds another version than the closure asks
for: `module`, `wanted`, `nuget`, `nugetVersion`, `binds`, `relation`, `declared`, `referencedDirectly`; the older ones
are build warnings NB2013), `bundledContents` (what the bundled archives bring into the app besides classes:
`permissions`, `components` (activities, services, receivers, providers, with exported and authorities),
`nativeLibraries` (jni/), `consumerRules` (proguard.txt of an .aar, META-INF/proguard of a jar), `consumerRuleGlobalOptions`
(-dontshrink and similar global options, reported, kept), `consumerRuleFileOptions` (what was removed),
`manifestPlaceholders` ("<module>: ${name} at <component>, <element>@<attribute>", " (built in)" for ${applicationId}) and
`modules` (the same per module, `manifestPlaceholders` as names)), `consumerRuleOptionsRemoved` (rule lines that read or
write files, removed from the bundled copies, and the options -dontobfuscate and -dontoptimize, removed because the .NET 11
SDK skips a library rule file that has them, XA4322; those two are listed with that reason). plan.json (in the
cache entry and the state directory) has `files` ("group:artifact:version/file" -> `repository`, `sha256`, `published`),
`substitutions`, `unresolved` and `microsoftPackage`.
