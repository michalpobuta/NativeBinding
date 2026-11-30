# Upstream status check, 2026-11-29

All pages read on 2026-11-29 through a summarising fetch tool (page text converted and condensed), so dates are as the summary reported them. No authenticated requests were made.

## What changed since 2026-11-27

- dotnet/macios#26463: nothing found. Still open, milestone .NET 12, last activity 2026-08-25.
- dotnet/android#12495: nothing new. Open, .NET 12, labels `enhancement`, `nice-to-have`, `proposal`; the label/milestone change was 2026-11-19 (before the last check).
- dotnet/android#13581: nothing found. Merged 2026-11-23 into `main`, no milestone.
- dotnet/android#13582: nothing found. Merged 2026-11-26 into `main` (commit 2c0c592), no milestone, no backport label.
- dotnet/android#13583: still open. Its base was switched from the default-arguments branch to `main` on 2026-11-26; no milestone, no labels.
- swift-dotnet-bindings: no new release since 0.20.2 (2026-10-28). Branch `xcode27-net11-support` not visible (see questions). Active branches `b6-rc2-fixes` to `b6-rc4-fixes` were updated 2026-11-28/29 (new fact, content unknown).
- dotnet/runtime#136521: open, untriaged, no milestone, no human comment. No change.
- dotnet/runtime#136522: open, milestone 12.0.0, assigned to BrzVlad, `untriaged` removed 2026-11-26. Probably "by design" per a comment on 2026-10-29.
- dotnet/runtime#136523: CHANGED. Closed as completed 2026-11-19 (commit 4ab5617, PR #137526), milestone 12.0.0. This is before 2026-11-26, so the recorded "bug" state is stale.
- dotnet/maui discussion #20359 and Maui.NativeLibraryInterop: nothing found newer than the recorded state.

## 1. State of each item

- https://github.com/dotnet/macios/issues/26463 (read 2026-11-29): open Epic, label `binding-projects`, milestone .NET 12 without due date. Opened 2026-08-24; the only comment (2026-08-25, a maintainer) calls it a big feature, asks what concrete problem it solves, and suggests a simpler route (an Xcode project referencing the SwiftPM deps and linking the artifacts, or limiting it to binding projects with `NativeReference` items).
- https://github.com/dotnet/android/issues/12495 (read 2026-11-29): open, no assignee, milestone .NET 12 (added 2026-11-19), `nice-to-have` added and `needs-triage` removed the same day. Comments 2026-08-24/25: one maintainer suggests per-project Gradle files, the author prefers a narrower scope.
- https://github.com/dotnet/android/pull/13581 (read 2026-11-29): "Marshal Kotlin value classes across JNI", merged 2026-11-23 into `main` (d73bcde), no milestone, `ready-to-review`, no backport mention.
- https://github.com/dotnet/android/pull/13582 (read 2026-11-29): merged 2026-11-26 into `main` (2c0c592), no milestone, no backport mention.
- https://github.com/dotnet/android/pull/13583 (read 2026-11-29): open, head `jonathanpeppers-kotlin-suspend-as-task`, base `main`, no milestone, no labels.
- https://github.com/justinwojo/swift-dotnet-bindings (read 2026-11-29): README still says .NET 10 SDK and Xcode 26 or later, targets `net10.0-*`, and says SwiftPM libraries must first be built into an `.xcframework` (out of scope). A `<SwiftPackage>` item is not mentioned; I could not confirm or refute the stub status.
- https://github.com/justinwojo/swift-dotnet-bindings/releases (read 2026-11-29): latest SDK 0.20.2, 28 Oct ("fixes launch crashes on older OS versions"); 0.20.1 on 23 Oct. Nothing newer.
- https://github.com/justinwojo/swift-dotnet-bindings/branches (read 2026-11-29): `main` last updated 2026-10-28; active branches `b6-rc4-fixes` (11-29), `b6-rc3-fixes`, `b6-rc2-fixes`, `b6-merge-candidate` (11-28), `b6-g28b2-staging` (11-27). `xcode27-net11-support` did not appear on the first page; the list was cut off, so it may exist further down or may have been merged/renamed. Unverified.
- https://github.com/dotnet/runtime/issues/136521 (2026-11-29): open, label `area-CodeGen-Interpreter-coreclr`, untriaged, no milestone; only a bot comment (2026-10-27).
- https://github.com/dotnet/runtime/issues/136522 (2026-11-29): open, milestone 12.0.0, assigned BrzVlad. A maintainer says the interpreter expects `SwiftSelf`/`SwiftError*` at the start or end of the argument list (likely by design); the reporter asked for docs and a diagnostic.
- https://github.com/dotnet/runtime/issues/136523 (2026-11-29): closed 2026-11-19 via PR #137526, milestone 12.0.0.
- https://github.com/dotnet/maui/discussions/20359 (2026-11-29): the accepted answer (2024-04-12) says Microsoft no longer maintains Xamarin.Firebase.iOS / Xamarin.Google.iOS and points to slim bindings. Last visible comment 2025-01-05, no answer. No newer content visible.
- https://github.com/CommunityToolkit/Maui.NativeLibraryInterop (2026-11-29): page shows 62 commits, not archived; last-push date not shown. Recorded 2025-03-20 not confirmed or contradicted.

## 2. Kotlin generator changes vs the .NET 11 GA Android workload

- https://github.com/dotnet/android/releases (2026-11-29): the .NET 11 GA entry is Android 37.2.31, dated 10 Nov. Its notes mention R8 9.5.23, keep rules for bound Java fields (#13239) and a CoreCLR AOT setting rejection (#12960). No Kotlin or binding-generator item. Earlier entries: RC2 37.2.0-rc.2.84 (13 Oct), RC1 (8 Sep), previews.
- https://github.com/dotnet/android/pull/13581, /13582, /13583: all target `main`, no milestone, no backport mention.
- https://github.com/dotnet/android/branches (2026-11-29): first page shows only `main` and user branches, no `release/*` or `net11` branch (first page only).
- Conclusion: all three PRs were merged (or opened) on 2026-11-23 or later, after 37.2.31 shipped on 10 Nov, so they cannot be in it. They are on `main` (net12). Whether `main` is net12 is inferred from the recorded state; I found no page stating it, and no backport to a 37.x servicing branch. Not found: any 37.2.x servicing release after 37.2.31.

## 3. .NET 11 GA release notes relevant to bindings

- CoreCLR default / Mono removed: https://learn.microsoft.com/en-us/dotnet/core/tools/sdk-errors/netsdk1242 (2026-11-29): NETSDK1242 fires when `UseMonoRuntime` is true for android, ios, maccatalyst or tvos on .NET 11+; fix is to use CoreCLR (remove the property) or target .NET 10. A DevBlogs timeline (https://devblogs.microsoft.com/dotnet/coreclr-progress-and-mono-timeline-dotnet-maui/, seen only in search results) says CoreCLR is the only mobile runtime from Preview 6.
- iOS releases: https://github.com/dotnet/macios/releases (2026-11-29): ".NET 11 - Xcode 27.2 support (27.2.11039)", 10 Nov, requires Xcode 27.2. The .NET 10 servicing releases from 29 Sep on carry the UIScene breaking change (apps built with Xcode 27 must adopt the scene lifecycle or crash at launch; references macios#26837). The code MT7199 itself is not in the notes I read. Swift: not mentioned.
- MAUI scene lifecycle: https://devblogs.microsoft.com/dotnet/migrate-dotnet-maui-apps-uikit-scene-lifecycle/ (search result summary only, 2026-11-29): existing apps do not get the scene setup from a workload update; they need a scene delegate and manifest entry.
- XA4322: https://learn.microsoft.com/en-us/dotnet/android/messages/xa4322 (2026-11-29): warning "Skipping library ProGuard configuration file ... because it contains the unsupported global option". It lists `-dontoptimize`, `-dontobfuscate`, `-printmapping`, `-printconfiguration`, `-printusage`, `-printseeds`, `-dump`. It says .NET for Android skips the entire offending file before invoking R8, so the library's keep rules are not seen; workaround is equivalent `-keep` rules in the app's `ProguardConfiguration`. It refers to AGP 9.0 behavior.
- Java 21 minimum: not found in the dotnet/android release notes read (only a JDK 21 reference in a Preview 3 PR title, and RC2 notes say JDK 25 can be used). Not confirmed from any official page.
- Swift interop shipping in .NET 11: not found. The only Swift runtime items found are the issues dotnet/runtime#136521-136523 above.

## 4. AGP 9.0 global options in consumer rules

- https://developer.android.com/build/releases/agp-9-0-0-release-notes (2026-11-29), flag `android.r8.globalOptionsInConsumerRules.disallowed` (default false to true): "Android library and feature module publishing will fail" if consumer keep files contain such options; the page names `-dontoptimize` and `-dontobfuscate` as examples ("global options like"), not the full list of seven. For an app module compiling against a pre-compiled dependency (JAR or AAR), the options are silently ignored and logged in configuration.txt as `# REMOVED CONSUMER RULE: ...`. So AGP drops the option, not the file.
- https://developer.android.com/topic/performance/app-optimization/global-options (2026-11-29): `-dump` is among options R8 ignores with a warning; `-dontshrink`, `-repackageclasses`, `-allowaccessmodification` are also global options that library authors must not put in consumer rules ("R8's consumer keep rule validation reports ignored options as errors"). `-printmapping`, `-printseeds`, `-printusage`, `-printconfiguration` are not listed on that page.
- Difference from .NET: XA4322 lists seven options (the set in the question) and skips the whole file; AGP ignores only the option. The XA4322 list is the only source found that names all seven.

## 5. New or newly active tools

- NuGet SwiftBindings.* packages (search result, https://www.nuget.org/packages/SwiftBindings.Sdk, 2026-11-29): the Swift binding generator needs a compiled `.xcframework`, targets .NET 10. Not a declaration-driven tool for Swift packages. No .NET 11 confirmation found.
- Nothing new found for: a declarative Swift package or Maven binding generator for MAUI, or a Kotlin suspend binding tool, published since 2026-11-26. The search for "AndroidMavenLibrary Kotlin suspend" returned only Microsoft's docs (AndroidMavenLibrary does not add the artifact's dependencies) and Xamarin.KotlinX.Coroutines packages.

## Not found / not checked

- Date and content of any 37.2.x servicing release after 37.2.31; the `net12.0-android` / `main` version mapping; milestone for #13583 (none).
- Whether `xcode27-net11-support` still exists; the `<SwiftPackage>` item status; contents of `b6-*` branches.
- MT7199 text in any Microsoft page; Java 21 minimum in an official page; any Swift item in .NET 11 notes (macios release pages read up to 100000 characters only; dotnet/core release-notes discussion not opened).
- The Learn MAUI "what's new .NET 11" page was fetched but only saved to disk, not analysed.
- Maui.NativeLibraryInterop last-push date; dotnet/maui#20359 comments after 2025-01-05.

## What this means for the tool

Nothing found changes the plan to ship our own generation on .NET 11. The declarative proposals (macios#26463, android#12495) are still .NET 12 and still exclude binding generation. The three Kotlin generator PRs are not in 37.2.31, so the Java facades for suspend, default arguments and value classes stay necessary on .NET 11. The XA4322 list matches what we recorded, but the AGP source only names two of the seven options and ignores the option rather than the file, so our code comment should say so. dotnet/runtime#136523 was closed on 2026-11-19, which weakens one recorded Swift-interop risk.
