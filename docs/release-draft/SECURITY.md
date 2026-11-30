# Security policy

Draft (state of the code on 2026-11-28). Fill in the placeholders marked `[owner: ...]` before publishing.

## Reporting a vulnerability

Do not open a public issue for a security problem.

Send a report to `<security-contact>` [owner: a monitored address, or a private vulnerability-reporting channel of the hosting service]. Include:

- what you found and which version of the package (`<package-id>`) and of `nbtool` (the hash of `nbtool.dll`, which is also the first input of every cache key in `key.txt`);
- how to reproduce it, ideally with a declaration that triggers it;
- the impact you expect;
- whether you want to be credited.

Do not send credentials. `nbtool.log` and `logs/` contain local paths; read them before attaching them.

[owner: state how quickly reports are acknowledged and how a fix and its disclosure are coordinated. No timeline is promised in this draft.]

## What counts as a vulnerability

The tool downloads and compiles third-party code and runs on developers' machines and CI runners (`TRUST.md`). Examples that are in scope:

- code execution or file writes outside the cache directory, the project's `obj/` directory and `NativeBinding.lock.json` that the tool causes beyond what `TRUST.md` describes;
- a way to make the tool pass `-skipPackagePluginValidation` or `-skipMacroValidation`, or otherwise run a package's build plugin or macro without a decision by the user;
- a way to make a downloaded Android archive execute at build time: an annotation processor that survives the removal of its registration, an R8 consumer rule option that reads or writes files and is not removed,
  a `javac` invocation of the tool without `-proc:none`;
- a crafted declaration (item value, version string, product name, Maven coordinate, repository value) that injects commands or manifest content;
- a crafted Swift package, Maven POM, Gradle module metadata file or artifact that makes the tool read or write files outside its directories (path traversal in unpacking, cache or report paths);
- a way to make a build accept a file whose bytes or source repository differ from the lock file (`NB2011` bypass), including a changed file in the local cache, a 403 or other error that moves resolution to another repository, or a checksum check that passes when it should fail;
- cache poisoning: a way for one declaration or one build to cause another build to use a different binding than its cache key names;
- leakage of credentials or tokens into logs, reports, the lock file or the cache;
- a problem in how the package itself is built or published that lets someone other than the maintainers change what is installed.

## What is not in scope

- Vulnerabilities in the libraries you bind, in Xcode, SwiftPM, the .NET SDK, Microsoft's Android binder, NuGet or the Maven repositories: report those to their owners.
- Behaviour of code you compile or bundle: the tool compiles a declared Swift library from source and bundles a declared Android library, so that library's code (and what its `.aar` merges into your manifest, listed in `report.json`) is as trusted as any dependency you add.
- The content of Microsoft's binding NuGet packages and of the Microsoft packages' build files.
- Crashes of a generated binding caused by invalid arguments passed from C#, unless the crash is reachable without the application calling the API incorrectly. These are bugs: report them as issues.

## Known limitations (not secrets)

From `TRUST.md`:

- The lock file is trust on first use. The first resolution of an Android declaration is checked against the checksums the repositories publish (from the same host as the files); a repository that publishes none is accepted with warning `NB2017`.
  The iOS lock pins revisions of the Swift package graph; SwiftPM's own verification applies to what it downloads (binary-target checksums), which was not tested here.
- Microsoft's NuGet binding packages are trusted as NuGet delivers them; their versions are recorded in the lock file, their contents are not checked by this tool.
- Consumer ProGuard/R8 rules inside bundled jars (`META-INF/proguard/`) are listed, not changed; whether the SDK feeds them to R8 was not measured.
- A manifest of a Swift package is evaluated by SwiftPM as code; plugins and macros are refused, manifests are not.
- Package signing, provenance attestation and an SBOM of the NuGet package are not in place at this draft; reproducibility of the published `nbtool.dll` was not verified.
- Nothing was verified on Windows or Linux hosts, with Xcode 27.2, or on physical devices.

## Supported versions

[owner: state which releases receive security fixes. Until a policy exists, only the latest release is supported.]
