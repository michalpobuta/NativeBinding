using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Generation;
using NativeBinding.Tool.Platform;

namespace NativeBinding.Tool.Build;

public sealed class PipelineOptions
{
    public required string Id;
    public string? Url, Version, LocalPath;
    public required List<string> Products;
    public required string OutDir;
    public required string WorkDir;
    public string MinIOS = "17.0";
    public TimeSpan XcodeTimeout = TimeSpan.FromMinutes(15);
    public int MaxSwiftFallback = 12;
    public int MaxCsFallback = 10;
    public bool KeepDerivedData;
    public bool Device;
    /// <summary>Which slices the xcframework gets: "simulator", "device" or "both" (--device = both). The API is always read
    /// from a simulator build, so "device" builds both and packages only the device framework.</summary>
    public string Slice = "simulator";
    /// <summary>TargetFramework of the generated binding project (the app's TargetFramework in the MSBuild integration).</summary>
    public string TargetFramework = DotnetSdk.DefaultTargetFramework("ios");
    /// <summary>When set, a global.json pinning this SDK is written next to the binding project (MSBuild integration:
    /// the nested build uses the same SDK as the app build).</summary>
    public string? SdkVersion;
    /// <summary>Microsoft.iOS.dll reference assembly used for Objective-C name lookup (default: PlatformTypes.DefaultAssemblyPath).</summary>
    public string? IosRefAssembly;
    /// <summary>dotnet host for the nested binding build (default: DotnetSdk.Host, the host nbtool runs under).</summary>
    public string Dotnet = DotnetSdk.Host();
    /// <summary>xcodebuild -packageAuthorizationProvider. "netrc" by default: with "keychain" (Xcode's default) SwiftPM asks
    /// the login keychain for credentials of every binary-artifact host, and in an unattended build that call waits for
    /// a keychain decision nobody can give (sampled Amplitude stall, docs/design-notes.md).</summary>
    public string PackageAuthorization = "netrc";
    /// <summary>Explicit module list (--modules): replaces module discovery (docs/design-notes.md).</summary>
    public List<string>? Modules;
    /// <summary>Group generation (docs/research/shared-dependencies.md): the members bound together in one framework NB&lt;Id&gt;.</summary>
    public List<GroupMember>? Group;
    /// <summary>Pins from the project's lock file: written as the wrapper's Package.resolved, and xcodebuild may use no other
    /// version (-onlyUsePackageVersionsFromResolvedFile). Null: resolve freely and record what was resolved (pins.json).</summary>
    public List<Integration.Pin>? Pins;
    /// <summary>SwiftPM resource bundles as BundleResource items of the binding project (library resources). True for
    /// `nbtool generate`, whose binding project is referenced directly; false for the cache, where the app itself gets
    /// them from NativeBindingResolve (docs/research/build-layer-hardening.md, "Resource bundles").</summary>
    public bool AppResourcesInBinding = true;
    /// <summary>xcodebuild -configuration of the library and wrapper build: "Release" (optimized, DEBUG not defined; the
    /// default) or "Debug". The MSBuild integration maps the app's Configuration to it (docs/research/build-layer-hardening.md).</summary>
    public string Configuration = "Release";
    /// <summary>`SwiftAdditions` (`nbtool generate --additions`): the developer's Swift sources, compiled as the target
    /// &lt;Id&gt;Additions of the wrapper package (it depends on the declared products, the wrapper target depends on it)
    /// and bound as one more module of this binding (docs/design-notes.md, "User additions"). Null: none.</summary>
    public Integration.AdditionsSource? Additions;
    public string AdditionsModule => Id + "Additions";
    public bool WantsDevice => Device || Slice is "device" or "both";
    public bool WantsSimulator => !(Slice == "device" && !Device);
}

/// <summary>Package -> wrapper package -> API dump -> generated code -> xcframework -> binding project, with compile fallback.</summary>
public sealed partial class Pipeline(PipelineOptions o)
{
    readonly JsonObject status = new();
    string Pkg => Path.Combine(o.WorkDir, "pkg");
    string DD => Path.Combine(o.WorkDir, "dd");
    string Products => Path.Combine(DD, "Build", "Products", SimConfig);
    string SimConfig => o.Configuration + "-iphonesimulator";
    string DevConfig => o.Configuration + "-iphoneos";
    string Wrapper => "NB" + o.Id;
    string Logs => Path.Combine(o.OutDir, "logs");

    static void Say(string s) => Console.WriteLine("[nbtool] " + s);
    static readonly TimeSpan StallLimit = TimeSpan.FromMinutes(5);

    /// <summary>Failure stage of a generation whose SwiftAdditions the Swift compiler rejects (the resolver reports NB1010
    /// with report.json's additionsErrors). The additions are the developer's own code: they are never dropped by a
    /// compile fallback.</summary>
    public const string AdditionsStage = "additions-build";

    /// <summary>The additions module's name when the declaration has additions, else null (WrapperManifest's argument).</summary>
    string? AdditionsTarget => o.Additions != null ? o.AdditionsModule : null;

    public int Run()
    {
        Directory.CreateDirectory(o.OutDir);
        Directory.CreateDirectory(o.WorkDir);
        foreach (var sub in new[] { "wrapper", "binding", "api", "logs", AppResourcesDir })
        {
            var p = Path.Combine(o.OutDir, sub);
            if (Directory.Exists(p)) Directory.Delete(p, true);
        }
        var xcf = Path.Combine(o.OutDir, Wrapper + ".xcframework");
        if (Directory.Exists(xcf)) Directory.Delete(xcf, true);
        status["id"] = o.Id;
        status["url"] = o.Url;
        status["version"] = o.Version;
        status["localPath"] = o.LocalPath != null ? Path.GetFileName(o.LocalPath) : null;
        status["products"] = new JsonArray(o.Products.Select(p => (JsonNode)p).ToArray());
        var timing = new JsonObject();
        try { return o.Group != null ? RunGroup(timing) : RunInner(timing); }
        finally
        {
            File.WriteAllText(Path.Combine(o.OutDir, "timing.json"), timing.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            if (!o.KeepDerivedData && Directory.Exists(DD))
            {
                Say("deleting DerivedData " + DD);
                try { Directory.Delete(DD, true); } catch (Exception e) { Say("could not delete DerivedData: " + e.Message); }
            }
        }
    }

    int Fail(string stage, string reason, IEnumerable<string>? errors = null)
    {
        status["stage"] = stage;
        status["failure"] = reason;
        if (errors != null) status["errors"] = new JsonArray(errors.Take(20).Select(e => (JsonNode)e).ToArray());
        WriteReport(null);
        Say($"FAILED at {stage}: {reason}");
        return 2;
    }

    /// <summary>
    /// Resolution only (docs/research/build-layer-hardening.md, A3): the wrapper package of pass 1 with
    /// `xcodebuild -resolvePackageDependencies`, nothing built. Used when the project's lock file has no record for a
    /// declaration: the pins it returns make the cache key, so a cache entry made for the same graph is a hit, and they are
    /// written to the lock. Null and <paramref name="error"/> when resolution fails.
    /// </summary>
    public List<Integration.Pin>? ResolveOnly(out string? error)
    {
        error = null;
        Directory.CreateDirectory(o.OutDir);
        Directory.CreateDirectory(Path.Combine(Pkg, "Sources", Wrapper));
        string dep;
        if (o.LocalPath != null)
        {
            var name = Path.GetFileName(Path.GetFullPath(o.LocalPath).TrimEnd('/'));
            var copy = Path.Combine(o.WorkDir, "src", name);
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
            CopyDir(o.LocalPath, copy);
            dep = $".package(path: \"../src/{Lit(name)}\")";
            if (CopyPathDependencies(o.LocalPath, copy) is { } pathErr) { error = pathErr; return null; }
        }
        else dep = $".package(url: \"{Lit(o.Url!)}\", exact: \"{Lit(o.Version!)}\")";
        var packageName = o.LocalPath != null ? Path.GetFileName(Path.GetFullPath(o.LocalPath).TrimEnd('/')) : RepoName(o.Url!);
        var deps = string.Join(", ", o.Products.Select(p => $".product(name: \"{Lit(p)}\", package: \"{Lit(packageName)}\")"));
        File.WriteAllText(Path.Combine(Pkg, "Package.swift"), WrapperManifest(Wrapper, o.MinIOS, dep, deps, objcLinkage: false));
        File.WriteAllText(Path.Combine(Pkg, "Sources", Wrapper, "Wrapper.swift"), "import Foundation\n");
        var r = ProcessRunner.Run("xcodebuild", new[]
        {
            "-resolvePackageDependencies", "-clonedSourcePackagesDirPath", Path.Combine(DD, "SourcePackages"), "-disablePackageRepositoryCache",
            "-packageAuthorizationProvider", o.PackageAuthorization,
        }, cwd: Pkg, timeout: o.XcodeTimeout, logPath: Path.Combine(Logs, "resolve.log"), idleLimit: StallLimit, beforeIdleKill: pid => DiagnoseStall(pid, "resolve"));
        try { if (Directory.Exists(DD)) Directory.Delete(DD, true); } catch (IOException) { }
        if (r.ExitCode != 0)
        {
            error = "package resolution failed: " + (ErrorLines(r.Output).FirstOrDefault() ?? "exit code " + r.ExitCode) +
                    (r.Stalled ? $" (stalled; waiting for: {r.StallDiagnosis})" : "");
            return null;
        }
        var resolved = Path.Combine(Pkg, "Package.resolved");
        return File.Exists(resolved) ? Integration.Pins.FromResolved(File.ReadAllText(resolved)) : new List<Integration.Pin>();
    }

    int RunInner(JsonObject timing)
    {
        // ---- 1. wrapper package with a placeholder source
        Directory.CreateDirectory(Path.Combine(Pkg, "Sources", Wrapper));
        string dep;
        if (o.LocalPath != null)
        {
            var name = Path.GetFileName(Path.GetFullPath(o.LocalPath).TrimEnd('/'));
            var copy = Path.Combine(o.WorkDir, "src", name);
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
            CopyDir(o.LocalPath, copy);
            dep = $".package(path: \"../src/{Lit(name)}\")";
            status["package"] = name;
            if (CopyPathDependencies(o.LocalPath, copy) is { } pathErr) return Fail("library-build", pathErr);
        }
        else dep = $".package(url: \"{Lit(o.Url!)}\", exact: \"{Lit(o.Version!)}\")";
        var packageName = o.LocalPath != null ? Path.GetFileName(Path.GetFullPath(o.LocalPath).TrimEnd('/')) : RepoName(o.Url!);
        var deps = string.Join(", ", o.Products.Select(p => $".product(name: \"{Lit(p)}\", package: \"{Lit(packageName)}\")"));
        if (o.Additions != null)
        {
            // the developer's sources as a target of the wrapper package; the copy is hashed again, so what is compiled is
            // what the cache key was computed from
            var addDir = Path.Combine(Pkg, "Sources", o.AdditionsModule);
            o.Additions.CopyTo(addDir);
            var copied = Integration.AdditionsSource.HashOf(o.Additions.Files.Select(f => (f.rel, File.ReadAllBytes(Path.Combine(addDir, f.rel.Replace('/', Path.DirectorySeparatorChar))))));
            status["additions"] = new JsonObject
            {
                ["module"] = o.AdditionsModule, ["directory"] = o.Additions.Declared, ["sha256"] = o.Additions.Hash,
                ["files"] = new JsonArray(o.Additions.Files.Select(f => (JsonNode)f.rel).ToArray()),
            };
            if (copied != o.Additions.Hash) return Fail(AdditionsStage, $"the SwiftAdditions in {o.Additions.Declared} changed while the build was copying them; build again");
        }
        File.WriteAllText(Path.Combine(Pkg, "Package.swift"), WrapperManifest(Wrapper, o.MinIOS, dep, deps, objcLinkage: false, additions: AdditionsTarget));
        var wrapperFile = Path.Combine(Pkg, "Sources", Wrapper, "Wrapper.swift");
        // the target's product dependencies make pass 1 build the library; a product name is not always a module name
        // (BinKit, OneSignalFramework's wrapper target), so the placeholder imports nothing
        File.WriteAllText(wrapperFile, "import Foundation\n" +
                                       $"@objc({Wrapper}_Placeholder) public final class {Wrapper}_Placeholder: NSObject {{}}\n");

        // Packages whose build needs a plugin or macro must not be built without the user's trust decision.
        // xcodebuild does not fail for them: it stops printing and waits at 0 % CPU (Adyen). The build is killed
        // after 5 minutes without output, and on any failure the manifests of the checkouts tell why.
        WritePinnedResolved();
        Say($"{o.Id}: pass 1 (library build)");
        var b1 = XcodeBuild("pass1", idle: StallLimit);
        timing["pass1Seconds"] = Math.Round(b1.Seconds, 1);
        if (!b1.Output.Contains("** BUILD SUCCEEDED **"))
        {
            status["libraryBuild"] = false;
            var errs = ErrorLines(b1.Output);
            // Trust is refused only for a plugin or macro the requested products actually need. A plugin elsewhere in the
            // resolved graph is reported as context, not as the cause: Adyen built without any plugin running in one run
            // (its only plugin user, PayKitUI, is not needed by Adyen/AdyenDropIn/AdyenSession), so it does not block.
            var trust = TrustCheck(packageName);
            status["pluginCheck"] = trust;
            if (trust != null) return Fail("library-build", "needs the user's trust decision (not built): " + trust, errs);
            if (b1.Stalled)
            {
                var last = b1.Output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("[nbtool]", StringComparison.Ordinal)) ?? "";
                var context = status["pluginsInGraph"] is JsonArray pig && pig.Count > 0
                    ? "; not a trust decision: no plugin or macro is needed by the requested products (elsewhere in the graph: " + string.Join("; ", pig.Select(x => x!.GetValue<string>())) + ")"
                    : "";
                status["stallDiagnosis"] = b1.StallDiagnosis;
                return Fail("library-build", $"xcodebuild stalled (no output for {StallLimit.TotalMinutes:F0} min) and was killed; last output: '{last}'; " +
                                             $"waiting for: {b1.StallDiagnosis ?? "not diagnosed"}{context}", errs);
            }
            if (o.Additions != null && AdditionsErrors(b1.Output, o.AdditionsModule) is { Count: > 0 } addErrs)
            {
                // the developer's own code: reported with the file as they know it, line and column (NB1010); not a library failure
                var mapped = addErrs.Select(e => $"{o.Additions.UserPath(e.rel)}:{e.line}:{e.col}: error: {e.msg}").ToList();
                status["additionsErrors"] = new JsonArray(mapped.Select(x => (JsonNode)x).ToArray());
                return Fail(AdditionsStage, "the Swift compiler rejected the SwiftAdditions", mapped);
            }
            if (LockRejection(b1.Output) is { } rejected) { status["lockRejected"] = true; return Fail("library-build", rejected, errs); }
            if (b1.TimedOut) return Fail("library-build", $"xcodebuild timed out after {o.XcodeTimeout.TotalMinutes:F0} min and was killed", errs);
            return Fail("library-build", "library build failed", errs);
        }
        status["libraryBuild"] = true;
        WritePins();
        CollectLicenses();

        // ---- 2. which modules belong to the requested products (Swift, Objective-C/C, binary)
        var notes = new List<string>();
        var refs = ResolveModuleRefs(notes);
        List<string> modules;
        if (refs == null) modules = ResolveModules();     // manifest unreadable: the Swift-only rule of before
        else modules = refs.Select(r => r.Name).ToList();
        status["modules"] = new JsonArray(modules.Select(m => (JsonNode)m).ToArray());
        if (readsClang && refs != null)
        {
            status["moduleKinds"] = new JsonObject(refs.Select(r => KeyValuePair.Create(r.Name, (JsonNode?)(r.Kind + " (target " + r.Target + ")"))));
            if (notes.Count > 0) status["moduleNotes"] = new JsonArray(notes.Select(n => (JsonNode)n).ToArray());
        }
        Say($"{o.Id}: modules {string.Join(", ", modules)}");
        if (o.Modules != null && notes.Count > 0) return Fail("api-dump", string.Join("; ", notes));
        if (NoModulesReason(modules, o.Products) is { } none) return Fail("api-dump", none + (notes.Count > 0 ? " (" + string.Join("; ", notes) + ")" : ""));
        if (o.Additions != null)
        {
            // the additions module last: the library's types are planned first, so their C# names never change because
            // additions exist (a clash renames the additions type)
            if (modules.Contains(o.AdditionsModule)) return Fail(AdditionsStage, $"the library has a module named {o.AdditionsModule}, the name of the module the SwiftAdditions are compiled into; set another Id");
            modules.Add(o.AdditionsModule);
            status["modules"] = new JsonArray(modules.Select(m => (JsonNode)m).ToArray());
            if (status["moduleKinds"] is JsonObject mk) mk[o.AdditionsModule] = "swift (SwiftAdditions " + o.Additions.Declared + ")";
        }
        if (readsClang)
        {
            // static archives of binary targets: without -ObjC the linker keeps only the objects the wrapper's own code
            // references, and classes/categories reached only by name at run time are missing (AppsFlyer: 3 of 9 classes)
            File.WriteAllText(Path.Combine(Pkg, "Package.swift"), WrapperManifest(Wrapper, o.MinIOS, dep, deps, objcLinkage: true, additions: AdditionsTarget));
        }

        // ---- 3. API dump
        var apiDir = Path.Combine(o.OutDir, "api");
        Directory.CreateDirectory(apiDir);
        var api = new List<ApiModule>();
        foreach (var m in modules)
        {
            var (dig, sg) = DumpApi(m, apiDir);
            if (dig == null) return Fail("api-dump", $"swift-api-digester produced no API for {m}");
            var digLog = Path.Combine(Logs, $"digester-{m}.log");
            if (DigesterLoadFailure(File.Exists(digLog) ? File.ReadAllText(digLog) : "", m) is { } loadErr) return Fail("api-dump", loadErr);
            var hdr = CopyObjcHeader(m, apiDir);
            var cenums = Path.Combine(apiDir, m + ".cenums.json");
            api.Add(ApiReader.Read(m, File.ReadAllText(dig), sg != null ? File.ReadAllText(sg) : null, hdr != null ? File.ReadAllText(hdr) : null,
                File.Exists(cenums) ? File.ReadAllText(cenums) : null));
        }

        // ---- 4. generate + compile, dropping members the compiler rejects
        var platform = new PlatformTypes(o.IosRefAssembly ?? PlatformTypes.DefaultAssemblyPath(o.TargetFramework));
        var gopt = new GenOptions { Id = o.Id, Modules = modules, MinIOS = o.MinIOS };
        if (o.Additions != null)
        {
            // members of the additions' extensions of library types are bound as members of those types; a member Swift
            // cannot tell from a library member inside the wrapper stops the generation (NB1010) before anything is built
            gopt.ExtensionModules.Add(o.AdditionsModule);
            var clashes = Generator.AdditionsClashes(api, o.AdditionsModule);
            if (clashes.Count > 0)
                return Fail(AdditionsStage, "the SwiftAdditions declare members the library declares too: " + string.Join("; ", clashes.Take(3)) +
                                            (clashes.Count > 3 ? $" (and {clashes.Count - 3} more)" : ""), clashes);
        }
        if (readsClang)
        {
            gopt.DefinedObjcClasses = DefinedObjcClasses();
            File.WriteAllText(Path.Combine(o.OutDir, "defined-classes.txt"), string.Join("\n", gopt.DefinedObjcClasses.OrderBy(x => x, StringComparer.Ordinal)) + "\n");
        }
        GenResult gen;
        int iter = 0;
        var fallbackLog = new JsonArray();
        var wrapperOnone = false;
        double wrapperSeconds = 0;
        while (true)
        {
            gen = new Generator(api, gopt, platform).Generate();
            File.WriteAllText(wrapperFile, gen.WrapperSwift);
            Say($"{o.Id}: wrapper build (iteration {iter + 1})");
            var b2 = XcodeBuild("wrapper-" + (iter + 1));
            wrapperSeconds += b2.Seconds;
            if (b2.Output.Contains("** BUILD SUCCEEDED **")) break;
            if (!wrapperOnone && o.Configuration == "Release" && CompilerCrashedOnWrapper(b2.Output))
            {
                // the Swift optimizer crashed on the generated glue (StreamChat at -O: "Found ownership error?!"); the
                // wrapper target alone is compiled at -Onone, the library stays optimized
                wrapperOnone = true;
                status["wrapperOptimization"] = "-Onone (the Swift compiler crashed on the wrapper at -O)";
                File.WriteAllText(Path.Combine(Pkg, "Package.swift"), WrapperManifest(Wrapper, o.MinIOS, dep, deps, objcLinkage: readsClang, wrapperOnone: true, additions: AdditionsTarget));
                Say($"{o.Id}: the Swift compiler crashed on the wrapper at -O; compiling the wrapper target at -Onone");
                continue;
            }
            if (b2.TimedOut) { status["wrapperCompiles"] = false; return Fail("wrapper-build", "xcodebuild timed out and was killed", ErrorLines(b2.Output)); }
            var errs = SwiftErrors(b2.Output, wrapperFile);
            var newDrops = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var unmapped = new List<string>();
            foreach (var (line, msg) in errs)
            {
                var id = IdForLine(gen.SwiftLines, line);
                if (id == null || id is "header" or "footer" or "helpers" || id.StartsWith("globals:", StringComparison.Ordinal)) { unmapped.Add($"Wrapper.swift:{line}: {msg}"); continue; }
                var key = id;
                if (!newDrops.ContainsKey(key)) newDrops[key] = $"Wrapper.swift:{line}: {msg}";
            }
            if (errs.Count == 0)
            {
                // link errors: a symbol a header declares but no linked binary defines (Mapbox: MBXLoggingLevelToString);
                // the generated members whose code names it cannot work and are dropped like compile errors
                var wrapperLines = File.ReadAllLines(wrapperFile);
                foreach (var sym in UndefinedSymbols(b2.Output))
                    foreach (var line in LinesNaming(wrapperLines, sym))
                        if (InnermostMember(gen.SwiftLines, line) is { } lid && !newDrops.ContainsKey(lid))
                            newDrops[lid] = $"Wrapper.swift:{line}: link error: undefined symbol {sym}";
                if (newDrops.Count == 0) unmapped.AddRange(ErrorLines(b2.Output));
            }
            if (o.Additions != null && AmbiguousWithAdditions(newDrops, gen, b2.Output, o.AdditionsModule) is { Count: > 0 } amb)
            {
                // the library's own member would be dropped because of the developer's code: stop instead (NB1010)
                return Fail(AdditionsStage, "a call of the library inside the binding is ambiguous with a declaration of the SwiftAdditions: " +
                                            string.Join("; ", amb.Take(3)) + "; rename the additions' declaration", amb);
            }
            if (newDrops.Count == 0 || iter >= o.MaxSwiftFallback)
            {
                status["wrapperCompiles"] = false;
                return Fail("wrapper-build", newDrops.Count == 0 ? "compile errors outside any droppable member" : "fallback iteration limit reached", unmapped.Concat(newDrops.Values));
            }
            foreach (var (k, v) in newDrops)
            {
                gopt.DroppedSwift.Add(k);
                gopt.DropErrors[k] = v;
                fallbackLog.Add(new JsonObject { ["iteration"] = iter + 1, ["id"] = k, ["error"] = v });
            }
            Say($"{o.Id}: dropped {newDrops.Count} member(s)/type(s) after compile errors; retrying");
            iter++;
        }
        timing["wrapperBuildSeconds"] = Math.Round(wrapperSeconds, 1);
        status["wrapperCompiles"] = true;
        status["swiftFallbackIterations"] = iter;
        status["swiftFallback"] = fallbackLog;
        var wrapperOut = Path.Combine(o.OutDir, "wrapper", Wrapper);
        CopyDir(Pkg, wrapperOut, skip: new[] { ".build", ".swiftpm" });

        // ---- 5. xcframework (simulator slice, optionally device)
        var fwList = PackageFrameworks(SimConfig);
        if (fwList == null) return Fail("xcframework", "wrapper framework not found in build products");
        var simFw = fwList;
        string? devFw = null;
        if (o.WantsDevice)
        {
            Say($"{o.Id}: device build");
            var bd = XcodeBuild("device", "generic/platform=iOS");
            if (!bd.Output.Contains("** BUILD SUCCEEDED **")) return Fail("device-build", "device build failed", ErrorLines(bd.Output));
            devFw = PackageFrameworks(DevConfig);
        }
        var xcf = Path.Combine(o.OutDir, Wrapper + ".xcframework");
        var args = new List<string> { "-create-xcframework" };
        if (o.WantsSimulator) args.AddRange(new[] { "-framework", simFw });
        if (devFw != null) args.AddRange(new[] { "-framework", devFw });
        args.AddRange(new[] { "-output", xcf });
        var xr = ProcessRunner.Run("xcodebuild", args, timeout: o.XcodeTimeout, logPath: Path.Combine(Logs, "xcframework.log"));
        if (xr.ExitCode != 0) return Fail("xcframework", "xcodebuild -create-xcframework failed", ErrorLines(xr.Output));
        var extraFws = (JsonArray?)status["extraFrameworks"] ?? new JsonArray();
        WriteGraph(o.WantsSimulator ? simFw : devFw!, o.Additions != null ? new[] { Wrapper, o.AdditionsModule } : new[] { Wrapper });

        // ---- 6. binding project, dropping members the binding compiler rejects
        var bdir = Path.Combine(o.OutDir, "binding");
        Directory.CreateDirectory(bdir);
        int csIter = 0;
        var csLog = new JsonArray();
        double csSeconds = 0;
        while (true)
        {
            WriteBinding(bdir, gen, extraFws);
            Say($"{o.Id}: binding build (iteration {csIter + 1})");
            var dr = ProcessRunner.Run(o.Dotnet, new[] { "build", Path.Combine(bdir, o.Id + ".Binding.csproj"), "-c", "Release", "-nologo", "-v:q", "-clp:NoSummary" },
                cwd: bdir, timeout: TimeSpan.FromMinutes(15), logPath: Path.Combine(Logs, $"binding-{csIter + 1}.log"));
            csSeconds += dr.Seconds;
            if (dr.ExitCode == 0) break;
            var (drops, unmapped) = CsErrors(dr.Output, gen, bdir);
            if (drops.Count == 0 || csIter >= o.MaxCsFallback)
            {
                status["bindingCompiles"] = false;
                timing["bindingBuildSeconds"] = Math.Round(csSeconds, 1);
                return Fail("binding-build", drops.Count == 0 ? "binding errors outside any droppable member" : "fallback iteration limit reached", unmapped.Concat(drops.Values));
            }
            foreach (var (k, v) in drops)
            {
                gopt.DroppedCs.Add(k);
                gopt.DropErrors[k] = v;
                csLog.Add(new JsonObject { ["iteration"] = csIter + 1, ["id"] = k, ["error"] = v });
            }
            Say($"{o.Id}: dropped {drops.Count} member(s) from the binding after C# errors; retrying");
            gen = new Generator(api, gopt, platform).Generate();
            if (gen.WrapperSwift != File.ReadAllText(wrapperFile)) throw new InvalidOperationException("C# fallback changed the Swift wrapper");
            csIter++;
        }
        timing["bindingBuildSeconds"] = Math.Round(csSeconds, 1);
        status["bindingCompiles"] = true;
        status["csFallbackIterations"] = csIter;
        status["csFallback"] = csLog;
        // the Objective-C classes and protocols this binding declares: input of a group member's generation (GenOptions.External)
        File.WriteAllText(Path.Combine(o.OutDir, "types.json"), gen.Exports.ToJson());
        WriteReport(gen);
        Say($"{o.Id}: done");
        return 0;
    }

    // ------------------------------------------------------------------ local path dependencies

    /// <summary>Copies of the local packages that a local package depends on by path (`.package(path: "../SharedCore")`).</summary>
    readonly List<string> pathDependencyCopies = new();

    /// <summary>
    /// A local package is built from a copy in work/src; a path dependency in its manifest is relative to the package, so
    /// each one is copied to the same relative place next to the copy (recursively). Before this, any local package with a
    /// path dependency failed in pass 1 ("the package at '.../work/src/SharedCore' cannot be accessed"). The relative
    /// path and content hash of every dependency go to local-deps.txt: the MSBuild side checks them on a cache lookup
    /// (the cache key covers only the declared package's own directory). Returns an error text, or null.
    /// </summary>
    string? CopyPathDependencies(string originalRoot, string copyRoot)
    {
        var srcRoot = Real(Path.Combine(o.WorkDir, "src"));
        var queue = new Queue<(string orig, string copy)>();
        queue.Enqueue((Path.GetFullPath(originalRoot), Real(copyRoot)));
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { Real(copyRoot) };
        while (queue.Count > 0)
        {
            var (orig, copy) = queue.Dequeue();
            var man = Manifest(copy, Path.Combine(Logs, "dump-package-" + Path.GetFileName(copy) + ".log"));
            if (man == null) return $"the manifest of {Path.GetFileName(copy)} could not be read (swift package dump-package)";
            foreach (var dep in man["dependencies"]?.AsArray() ?? new JsonArray())
            {
                if (dep?["fileSystem"] is not JsonArray fs || fs.Count == 0 || fs[0]?["path"]?.GetValue<string>() is not { } p) continue;
                var depCopy = Real(p);
                var rel = Path.GetRelativePath(copy, depCopy);
                var depOrig = Path.GetFullPath(Path.Combine(orig, rel));
                if (!depCopy.StartsWith(srcRoot + "/", StringComparison.Ordinal))
                    return $"path dependency '{rel}' of {Path.GetFileName(copy)} lies outside the directory the package is copied to; not supported";
                if (!File.Exists(Path.Combine(depOrig, "Package.swift")))
                    return $"path dependency '{rel}' of {Path.GetFileName(copy)}: no Package.swift in {depOrig}";
                if (!seen.Add(depCopy)) continue;
                if (Directory.Exists(depCopy)) Directory.Delete(depCopy, true);
                CopyDir(depOrig, depCopy);
                pathDependencyCopies.Add(depCopy);
                lines.Add(Path.GetRelativePath(Path.GetFullPath(originalRoot), depOrig) + "\t" + Integration.ContentHash.OfDirectory(depOrig));
                queue.Enqueue((depOrig, depCopy));
            }
        }
        if (lines.Count > 0)
        {
            File.WriteAllText(Path.Combine(o.OutDir, "local-deps.txt"), string.Concat(lines.Select(l => l + "\n")));
            status["localDependencies"] = new JsonArray(lines.Select(l => (JsonNode)l.Split('\t')[0]).ToArray());
        }
        return null;
    }

    /// <summary>The spelling without /private (/private/tmp/x -> /tmp/x): xcodebuild hands the compiler source paths in this form.</summary>
    internal static string Unreal(string path)
    {
        foreach (var root in new[] { "/private/tmp", "/private/var", "/private/etc" })
            if (path == root || path.StartsWith(root + "/", StringComparison.Ordinal)) return path["/private".Length..];
        return path;
    }

    /// <summary>/tmp, /var and /etc are links into /private on macOS; tools print either form.</summary>
    internal static string Real(string path)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        foreach (var root in new[] { "/tmp", "/var", "/etc" })
            if (p == root || p.StartsWith(root + "/", StringComparison.Ordinal)) return "/private" + p;
        return p;
    }

    // ------------------------------------------------------------------ xcodebuild

    ProcResult XcodeBuild(string label, string destination = "generic/platform=iOS Simulator", TimeSpan? idle = null) =>
        ProcessRunner.Run("xcodebuild", new[]
        {
            "-scheme", Wrapper, "-destination", destination, "-derivedDataPath", DD,
            "-clonedSourcePackagesDirPath", Path.Combine(DD, "SourcePackages"), "-disablePackageRepositoryCache",
            "-packageAuthorizationProvider", o.PackageAuthorization,
        }.Concat(o.Pins != null ? new[] { "-onlyUsePackageVersionsFromResolvedFile" } : Array.Empty<string>()).Concat(new[] {
            "-configuration", o.Configuration, "ARCHS=arm64", "ONLY_ACTIVE_ARCH=NO",
            // source paths in the binaries (#file, #filePath, debug info) without the work directory (and the user name in it)
            // #file as "Module/File.swift" (Swift 6's default): prefix maps do not reach #file / #filePath literals
            $"OTHER_SWIFT_FLAGS=$(inherited) {PrefixMaps("-file-prefix-map")} -enable-upcoming-feature ConciseMagicFile", $"OTHER_CFLAGS=$(inherited) {PrefixMaps("-ffile-prefix-map")}",
            "build",
        }).ToList(), cwd: Pkg, timeout: o.XcodeTimeout, logPath: Path.Combine(Logs, label + ".log"), idleLimit: idle,
            beforeIdleKill: pid => DiagnoseStall(pid, label));

    /// <summary>
    /// What a stalled xcodebuild waits for, read with `sample` (read-only) before it is killed; the full sample goes to
    /// logs/&lt;label&gt;-stall-sample.txt. Known waits are named; anything else is reported with the main thread's top frames.
    /// </summary>
    string DiagnoseStall(int pid, string label)
    {
        var file = Path.Combine(Logs, label + "-stall-sample.txt");
        Directory.CreateDirectory(Logs);
        ProcessRunner.Run("sample", new[] { pid.ToString(), "3", "-file", file }, timeout: TimeSpan.FromMinutes(1));
        if (!File.Exists(file)) return "no sample could be taken";
        var text = File.ReadAllText(file);
        var where = $" (sample: logs/{label}-stall-sample.txt)";
        if (text.Contains("KeychainAuthorizationProvider", StringComparison.Ordinal) || text.Contains("SecItemCopyMatching", StringComparison.Ordinal))
            return "SwiftPM is waiting for the keychain: it looks up credentials for a package or binary-artifact host " +
                   "(KeychainAuthorizationProvider -> SecItemCopyMatching blocked in securityd)" + where;
        if (text.Contains("BinaryArtifactsManager", StringComparison.Ordinal))
            return "SwiftPM is downloading or extracting a binary artifact" + where;
        if (text.Contains("waitForRemoteSourcePackagesToFinishLoading", StringComparison.Ordinal))
            return "xcodebuild is waiting for package resolution to finish (no known cause in the sample)" + where;
        return "unknown wait" + where;
    }

    /// <summary>
    /// Wrapper compile errors of the library's own members (not of the additions) that Swift reports as ambiguous with a
    /// candidate of the additions module: "&lt;library path&gt; (Wrapper.swift:N: ambiguous use of ...)". The compile
    /// fallback must not drop the library's member for them. AdditionsClashes catches the known shapes before the
    /// build; this is the net for any other.
    /// </summary>
    internal static List<string> AmbiguousWithAdditions(IReadOnlyDictionary<string, string> drops, GenResult gen, string log, string additionsModule)
    {
        var r = new List<string>();
        if (!log.Contains($"found this candidate in module '{additionsModule}'", StringComparison.Ordinal)) return r;
        foreach (var (id, error) in drops)
        {
            if (!error.Contains("ambiguous", StringComparison.Ordinal)) continue;
            var usr = id.Contains('#') ? id[..id.LastIndexOf('#')] : id;
            var e = gen.Entries.FirstOrDefault(x => x.Usr == usr);
            if (e == null || e.Module == additionsModule) continue;
            r.Add($"{e.Module}.{e.Path} ({error})");
        }
        return r;
    }

    static List<string> ErrorLines(string log) =>
        log.Split('\n').Select(l => l.Trim()).Where(l => l.Contains(" error: ") || l.StartsWith("error:") || l.Contains("xcodebuild: error"))
            .Distinct().Take(20).ToList();

    /// <summary>Compiler errors in the generated wrapper. The file is named by its real path or, after the
    /// #sourceLocation directive on its first line, as NB&lt;Id&gt;/Wrapper.swift; line numbers are the physical ones.</summary>
    internal static List<(int line, string msg)> SwiftErrors(string log, string wrapperFile)
    {
        var r = new List<(int, string)>();
        var re = new Regex(@"^(.*Wrapper\.swift):(\d+):(\d+): error: (.*)$");
        foreach (var raw in log.Split('\n'))
        {
            var m = re.Match(raw.Trim());
            if (m.Success) r.Add((int.Parse(m.Groups[2].Value), m.Groups[4].Value.Trim()));
        }
        return r.Distinct().ToList();
    }

    /// <summary>
    /// Swift compiler errors in the SwiftAdditions target (pass 1 output): the path below Sources/&lt;module&gt;/ (with '/'),
    /// line, column and message, in output order without repeats. xcodebuild prints a compiler error once per compile
    /// step and again in its summary; either spelling of the work directory (/tmp or /private/tmp) is accepted.
    /// </summary>
    internal static List<(string rel, int line, int col, string msg)> AdditionsErrors(string log, string module)
    {
        var r = new List<(string, int, int, string)>();
        var re = new Regex(@"/Sources/" + Regex.Escape(module) + @"/(?<rel>[^:]+\.swift):(?<line>\d+):(?<col>\d+): error: (?<msg>.*)$");
        foreach (var raw in log.Split('\n'))
        {
            var m = re.Match(raw.Trim());
            if (!m.Success) continue;
            var e = (m.Groups["rel"].Value, int.Parse(m.Groups["line"].Value), int.Parse(m.Groups["col"].Value), m.Groups["msg"].Value.Trim());
            if (!r.Contains(e)) r.Add(e);
        }
        return r;
    }

    /// <summary>Names the linker reports as undefined ("_Name", referenced from:), without the leading underscore;
    /// Objective-C classes as their class name.</summary>
    internal static List<string> UndefinedSymbols(string log) =>
        Regex.Matches(log, @"^\s*""_(?:OBJC_CLASS_\$_)?([A-Za-z_][A-Za-z0-9_]*)"", referenced from:", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>1-based numbers of the lines that name <paramref name="symbol"/> as a whole word.</summary>
    internal static List<int> LinesNaming(string[] lines, string symbol)
    {
        var rx = new Regex(@"(?<![A-Za-z0-9_])" + Regex.Escape(symbol) + @"(?![A-Za-z0-9_])");
        return lines.Select((l, i) => (l, i)).Where(x => rx.IsMatch(x.l)).Select(x => x.i + 1).ToList();
    }

    /// <summary>The smallest generated member around a line (not a container such as the globals class, the header or the
    /// helpers); null when there is none.</summary>
    internal static string? InnermostMember(List<(int start, int end, string id)> map, int line) =>
        map.Where(x => line >= x.start && line <= x.end && x.id is not ("header" or "footer" or "helpers") && !x.id.StartsWith("globals:", StringComparison.Ordinal))
           .OrderBy(x => x.end - x.start).Select(x => x.id).FirstOrDefault();

    static string? IdForLine(List<(int start, int end, string id)> map, int line)
    {
        foreach (var (s, e, id) in map) if (line >= s && line <= e) return id;
        return null;
    }

    string? PackageFrameworks(string config)
    {
        var products = Path.Combine(DD, "Build", "Products", config);
        var fw = Path.Combine(products, "PackageFrameworks", Wrapper + ".framework");
        if (!Directory.Exists(fw)) return null;
        var dst = Path.Combine(o.WorkDir, "fw-" + config, Wrapper + ".framework");
        if (Directory.Exists(dst)) Directory.Delete(dst, true);
        CopyDir(fw, dst);
        // SwiftPM resource bundles go where Xcode puts them for a package linked into an app: the root of the app bundle
        // (BundleResource items of the binding project, see WriteBindingProject). Vendor binaries look only there
        // (Google Maps: GMSServicesException "requires GoogleMaps.bundle to be part of your target under 'Copy Bundle
        // Resources'" when the bundle sat inside the wrapper framework), and SwiftPM's generated accessors (Swift
        // Bundle.module, Objective-C SWIFTPM_MODULE_BUNDLE) look in the main bundle first.
        var bundles = Directory.GetDirectories(products, "*.bundle").OrderBy(x => x, StringComparer.Ordinal).ToList();
        foreach (var b in bundles)
        {
            var t = Path.Combine(o.OutDir, AppResourcesDir, Path.GetFileName(b));
            if (Directory.Exists(t)) Directory.Delete(t, true);
            CopyDir(b, t);
        }
        status["resourceBundles"] = new JsonArray(bundles.Select(b => (JsonNode)Path.GetFileName(b)).ToArray());
        if (readsClang)
        {
            var carried = CopyStaticFrameworkResources(products, dst);
            if (carried.Count > 0) status["carriedResources"] = new JsonArray(carried.Select(c => (JsonNode)c).ToArray());
        }
        // dynamic dependencies that are not system libraries must ship alongside
        Reproducible(Path.Combine(dst, Wrapper));
        var ol = ProcessRunner.Run("otool", new[] { "-L", Path.Combine(dst, Wrapper) });
        var extra = ol.Output.Split('\n').Skip(1).Select(l => l.Trim().Split(' ')[0])
            .Where(l => l.Length > 0 && !l.StartsWith("/usr/lib/") && !l.StartsWith("/System/") && !l.Contains(Wrapper + ".framework")).ToList();
        status["nonSystemLinks"] = new JsonArray(extra.Select(e => (JsonNode)e).ToArray());
        var extraOut = new JsonArray();
        foreach (var e in extra)
        {
            var m = Regex.Match(e, @"@rpath/([^/]+)\.framework/");
            if (!m.Success) continue;
            var name = m.Groups[1].Value;
            var src = new[] { Path.Combine(products, "PackageFrameworks", name + ".framework"), Path.Combine(products, name + ".framework") }.FirstOrDefault(Directory.Exists);
            if (src == null) continue;
            var x = Path.Combine(o.OutDir, name + ".xcframework");
            if (Directory.Exists(x)) Directory.Delete(x, true);
            // every slice built so far goes into the xcframework, as for the wrapper (the device pass used to replace the
            // simulator slice: OneSignal's eight dynamic frameworks came out device-only with --slice both)
            if (!extraSlices.TryGetValue(name, out var slices)) extraSlices[name] = slices = new List<string>();
            slices.Add(src);
            var rr = ProcessRunner.Run("xcodebuild", ExtraXcframeworkArgs(slices, config, o.WantsSimulator, x));
            if (rr.ExitCode == 0) extraOut.Add(name + ".xcframework");
        }
        status["extraFrameworks"] = extraOut;
        return dst;
    }

    /// <summary>non-system dynamic framework name -> its framework directory per build configuration, in build order</summary>
    readonly Dictionary<string, List<string>> extraSlices = new(StringComparer.Ordinal);

    /// <summary>
    /// xcodebuild -create-xcframework arguments for a dynamic dependency framework: the slices built so far, the
    /// simulator ones only when the simulator slice is wanted (the same rule as the wrapper's own xcframework).
    /// </summary>
    internal static List<string> ExtraXcframeworkArgs(IReadOnlyList<string> slices, string currentConfig, bool wantsSimulator, string output)
    {
        var args = new List<string> { "-create-xcframework" };
        foreach (var s in slices)
        {
            var simulator = s.Contains("-iphonesimulator" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            if (simulator && !wantsSimulator && !currentConfig.EndsWith("-iphonesimulator", StringComparison.Ordinal)) continue;
            args.AddRange(new[] { "-framework", s });
        }
        args.AddRange(new[] { "-output", output });
        return args;
    }

    // ------------------------------------------------------------------ plugin / macro trust check

    string? TrustCheck(string rootPackage)
    {
        var dirs = new List<string>();
        var checkouts = Path.Combine(DD, "SourcePackages", "checkouts");
        if (Directory.Exists(checkouts)) dirs.AddRange(Directory.GetDirectories(checkouts).OrderBy(x => x, StringComparer.Ordinal));
        if (o.LocalPath != null) dirs.Add(Path.Combine(o.WorkDir, "src", rootPackage));
        dirs.AddRange(pathDependencyCopies);
        var manifests = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs)
        {
            var dp = ProcessRunner.Run("xcrun", new[] { "swift", "package", "--package-path", d, "dump-package" }, timeout: TimeSpan.FromMinutes(5));
            var i = dp.Output.IndexOf('{');
            if (i < 0) continue;
            try
            {
                var man = JsonNode.Parse(dp.Output[i..])!;
                manifests[Path.GetFileName(d)] = man;
                var name = man["name"]?.GetValue<string>();
                if (name != null) manifests.TryAdd(name, man);
            }
            catch (JsonException) { }
        }
        // every plugin/macro use anywhere in the resolved graph (Xcode asks for trust for the graph, not per product)
        var anywhere = new List<string>();
        var dirKeys = dirs.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, man) in manifests.Where(kv => dirKeys.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            foreach (var t in man["targets"]?.AsArray() ?? new JsonArray())
            {
                if (t?["type"]?.GetValue<string>() == "macro") anywhere.Add($"macro target {t["name"]} in {key}");
                var u = t?["pluginUsages"]?.AsArray();
                if (u != null && u.Count > 0) anywhere.Add($"target {t!["name"]} of {key} uses build plugin {string.Join(", ", u.Select(x => x?["plugin"]?[0]?.GetValue<string>()))}");
            }
        status["pluginsInGraph"] = new JsonArray(anywhere.Distinct().Select(a => (JsonNode)a).ToArray());
        status["checkoutsInspected"] = new JsonArray(dirs.Select(d => (JsonNode)Path.GetFileName(d)).ToArray());
        if (!manifests.TryGetValue(rootPackage, out var root)) return null;
        var queue = new Queue<(JsonNode pkg, string target)>();
        void AddProduct(JsonNode pkg, string product)
        {
            var prod = pkg["products"]?.AsArray().FirstOrDefault(p => p?["name"]?.GetValue<string>() == product);
            if (prod == null) return;
            foreach (var t in prod["targets"]!.AsArray()) queue.Enqueue((pkg, t!.GetValue<string>()));
        }
        JsonNode? Dep(string ident) => manifests.TryGetValue(ident, out var m) ? m : null;
        foreach (var p in o.Products) AddProduct(root, p);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var (pkg, tn) = queue.Dequeue();
            var pname = pkg["name"]?.GetValue<string>() ?? "?";
            if (!seen.Add(pname + "/" + tn)) continue;
            var t = pkg["targets"]?.AsArray().FirstOrDefault(x => x?["name"]?.GetValue<string>() == tn);
            if (t == null) continue;
            if (t["type"]?.GetValue<string>() == "macro") return $"target {tn} of package {pname} is a Swift macro";
            var uses = t["pluginUsages"]?.AsArray();
            if (uses != null && uses.Count > 0)
                return $"target {tn} of package {pname} uses build plugin {string.Join(", ", uses.Select(u => u?["plugin"]?[0]?.GetValue<string>()))}";
            foreach (var dep in t["dependencies"]?.AsArray() ?? new JsonArray())
            {
                if (dep?["target"] is JsonArray ta) queue.Enqueue((pkg, ta[0]!.GetValue<string>()));
                else if (dep?["product"] is JsonArray pa)
                {
                    var other = pa.Count > 1 && pa[1] != null ? Dep(pa[1]!.GetValue<string>()) : null;
                    if (other != null) AddProduct(other, pa[0]!.GetValue<string>());
                }
                else if (dep?["byName"] is JsonArray ba)
                {
                    var n = ba[0]!.GetValue<string>();
                    if (pkg["targets"]!.AsArray().Any(x => x?["name"]?.GetValue<string>() == n)) queue.Enqueue((pkg, n));
                    else foreach (var m in manifests.Values.Distinct()) AddProduct(m, n);
                }
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ modules and API

    List<string> ResolveModules()
    {
        var checkout = o.LocalPath != null
            ? Path.Combine(o.WorkDir, "src", Path.GetFileName(Path.GetFullPath(o.LocalPath).TrimEnd('/')))
            : Directory.Exists(Path.Combine(DD, "SourcePackages", "checkouts"))
                ? Directory.GetDirectories(Path.Combine(DD, "SourcePackages", "checkouts"))
                    .FirstOrDefault(d => string.Equals(Path.GetFileName(d), RepoName(o.Url!), StringComparison.OrdinalIgnoreCase))
                : null;
        var result = new List<string>();
        if (checkout != null)
        {
            var dp = ProcessRunner.Run("xcrun", new[] { "swift", "package", "--package-path", checkout, "dump-package" },
                timeout: TimeSpan.FromMinutes(5), logPath: Path.Combine(Logs, "dump-package.log"));
            try
            {
                var json = dp.Output[dp.Output.IndexOf('{')..];
                var man = JsonNode.Parse(json)!;
                var targetsByName = man["targets"]!.AsArray().ToDictionary(t => t!["name"]!.GetValue<string>(), t => t!);
                foreach (var p in o.Products)
                {
                    var prod = man["products"]!.AsArray().FirstOrDefault(x => x!["name"]!.GetValue<string>() == p);
                    if (prod == null) continue;
                    foreach (var tn in prod["targets"]!.AsArray().Select(x => x!.GetValue<string>()))
                    {
                        targetsByName.TryGetValue(tn, out var tt);
                        var c99 = tt?["c99name"]?.GetValue<string>() ?? tn.Replace('-', '_');
                        if (Directory.Exists(Path.Combine(Products, c99 + ".swiftmodule")) && !result.Contains(c99)) result.Add(c99);
                    }
                }
            }
            catch (Exception e) { Say("dump-package could not be parsed: " + e.Message); }
        }
        if (result.Count == 0)
            foreach (var p in o.Products)
                if (Directory.Exists(Path.Combine(Products, p + ".swiftmodule"))) result.Add(p);
        return result;
    }

    /// <summary>
    /// Fail closed when module discovery finds nothing for the requested products (generating on would report success
    /// with an empty binding, as it did for Google Maps, AppsFlyer and OneSignal before clang and binary modules were read).
    /// </summary>
    internal static string? NoModulesReason(IReadOnlyCollection<string> modules, IReadOnlyCollection<string> products) =>
        modules.Count > 0 ? null :
        $"no module found for the product(s) {string.Join(", ", products)}: no target is a Swift module, a clang module or a " +
        "binary target with a module map, and no forwarding target leads to one (name the modules with --modules)";

    /// <summary>
    /// swift-api-digester writes a dump even when it cannot load the module ("Failed to load module: X"); the dump then
    /// has no declarations and generation would succeed with an empty binding (Firebase 13.2.0: FirebaseAuth imports
    /// Objective-C targets whose headers need SwiftPM's header search paths). Fail closed with the first compiler error.
    /// </summary>
    internal static string? DigesterLoadFailure(string log, string module)
    {
        if (!log.Contains("Failed to load module: " + module, StringComparison.Ordinal)) return null;
        var first = log.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains(" error: ", StringComparison.Ordinal) || l.StartsWith("error:", StringComparison.Ordinal));
        return $"swift-api-digester could not load module {module}" + (first != null ? ": " + Regex.Replace(first, @"^/\S*/", "") : "");
    }

    /// <summary>
    /// vendor-fix-2, reviewed: the digester could not load a Swift module because a header it imports through another
    /// target of the graph was not found (FirebaseAuth alone: FIRAppInternal.h -> &lt;FirebaseCore/FIRApp.h&gt;). Then, and only
    /// then, the dump is repeated with the graph's header search paths, so modules that load are dumped exactly as before.
    /// A load failure for another reason is not retried (fail closed with the first error).
    /// </summary>
    internal static bool NeedsHeaderSearchPaths(string digesterLog, string module) =>
        DigesterLoadFailure(digesterLog, module) != null &&
        digesterLog.Split('\n').Any(l => l.Contains(" error: ", StringComparison.Ordinal) && l.Contains("file not found", StringComparison.Ordinal));

    (string? digester, string? symbols) DumpApi(string module, string apiDir, bool withSymbols = true)
    {
        var sdk = ProcessRunner.Run("xcrun", new[] { "--sdk", "iphonesimulator", "--show-sdk-path" }).Output.Trim();
        var gmm = Path.Combine(DD, "Build", "Intermediates.noindex", "GeneratedModuleMaps-iphonesimulator");
        var target = $"arm64-apple-ios{o.MinIOS}-simulator";
        var common = new List<string> { "-sdk", sdk, "-target", target, "-I", Products, "-I", gmm, "-F", Products, "-F", Path.Combine(Products, "PackageFrameworks") };
        // Objective-C targets of a package have a module map that -I alone does not discover
        if (Directory.Exists(gmm))
            foreach (var mm in Directory.GetFiles(gmm, "*.modulemap").OrderBy(x => x, StringComparer.Ordinal))
                if (Path.GetFileName(mm) != Wrapper + ".modulemap")
                    common.AddRange(new[] { "-Xcc", "-fmodule-map-file=" + mm });
        if (readsClang)
        {
            // headers of static-library xcframeworks (SwiftPM copies them to Products/include) and of Objective-C source targets
            if (Directory.Exists(Path.Combine(Products, "include"))) common.AddRange(new[] { "-I", Path.Combine(Products, "include") });
            foreach (var p in ClangSearchPaths()) common.AddRange(new[] { "-I", p });
        }
        var dig = Path.Combine(apiDir, module + ".api.json");
        var a = new List<string> { "swift-api-digester", "-dump-sdk", "-module", module, "-o", dig };
        a.AddRange(common);
        ProcessRunner.Run("xcrun", a, timeout: TimeSpan.FromMinutes(10), logPath: Path.Combine(Logs, $"digester-{module}.log"));
        // a Swift module can import an Objective-C target of its graph whose headers include <Module/Header.h>, found only
        // through that target's headerSearchPath (FirebaseAuth alone -> FirebaseCoreExtension -> FIRAppInternal.h ->
        // <FirebaseCore/FIRApp.h>). The search paths above are added only when a wrapped module is a clang module; when the
        // digester cannot load a Swift module because a header is missing, it is run once more with them. Modules that
        // loaded before are dumped exactly as before.
        var digLogPath = Path.Combine(Logs, $"digester-{module}.log");
        if (!readsClang && File.Exists(digLogPath) && NeedsHeaderSearchPaths(File.ReadAllText(digLogPath), module) && ClangSearchPaths().Count > 0)
        {
            File.Move(digLogPath, Path.Combine(Logs, $"digester-{module}-without-header-paths.log"), true);
            status["headerSearchPathRetry"] ??= new JsonArray();
            ((JsonArray)status["headerSearchPathRetry"]!).Add(module);
            if (Directory.Exists(Path.Combine(Products, "include"))) common.AddRange(new[] { "-I", Path.Combine(Products, "include") });
            foreach (var p in ClangSearchPaths()) common.AddRange(new[] { "-I", p });
            a = new List<string> { "swift-api-digester", "-dump-sdk", "-module", module, "-o", dig };
            a.AddRange(common);
            ProcessRunner.Run("xcrun", a, timeout: TimeSpan.FromMinutes(10), logPath: digLogPath);
        }
        if (readsClang && File.Exists(dig)) MergeSubmodules(module, dig, common, Logs);
        if (readsClang && withSymbols && File.Exists(dig) && DigesterLoadFailure(File.Exists(digLogPath) ? File.ReadAllText(digLogPath) : "", module) == null)
            DumpCEnumValues(module, dig, common, apiDir);
        if (!withSymbols) return (File.Exists(dig) ? dig : null, null);
        var sgDir = Path.Combine(o.WorkDir, "sg-" + module);
        if (Directory.Exists(sgDir)) Directory.Delete(sgDir, true);
        Directory.CreateDirectory(sgDir);
        var s = new List<string> { "swift-symbolgraph-extract", "-module-name", module, "-output-dir", sgDir, "-minimum-access-level", "public" };
        s.AddRange(common);
        ProcessRunner.Run("xcrun", s, timeout: TimeSpan.FromMinutes(10), logPath: Path.Combine(Logs, $"symbolgraph-{module}.log"));
        var sgFile = Path.Combine(sgDir, module + ".symbols.json");
        string? sgOut = null;
        if (File.Exists(sgFile))
        {
            sgOut = Path.Combine(apiDir, module + ".symbols.json");
            File.Copy(sgFile, sgOut, true);
            // swift-symbolgraph-extract writes the module's extensions of other modules' types into <module>@<other>.symbols.json
            // (OneSignalFramework's `extension OSNotifications { static func addClickListener }`); with clang modules in
            // the set those extensions are bound (metatype boxes), so their symbols are merged into the module's file; the
            // same for the SwiftAdditions module, whose extensions of library types are bound (GenOptions.ExtensionModules)
            if (readsClang || (o.Additions != null && module == o.AdditionsModule)) MergeExtensionSymbols(sgOut, Directory.GetFiles(sgDir, module + "@*.symbols.json").OrderBy(x => x, StringComparer.Ordinal).ToList());
        }
        return (File.Exists(dig) ? dig : null, sgOut);
    }

    /// <summary>The library's compiler-generated Objective-C header (source of @objc enum case values), copied to api/.</summary>
    string? CopyObjcHeader(string module, string apiDir)
    {
        var inter = Path.Combine(DD, "Build", "Intermediates.noindex");
        if (!Directory.Exists(inter)) return null;
        var found = Directory.GetFiles(inter, module + "-Swift.h", SearchOption.AllDirectories)
            .Where(f => f.Contains("-iphonesimulator", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        if (found == null) return null;
        var dst = Path.Combine(apiDir, module + "-Swift.h");
        File.Copy(found, dst, true);
        return dst;
    }

    // ------------------------------------------------------------------ binding project

    void WriteBinding(string dir, GenResult gen, JsonArray extraFws)
    {
        File.WriteAllText(Path.Combine(dir, "ApiDefinition.cs"), gen.ApiDefinition);
        File.WriteAllText(Path.Combine(dir, "StructsAndEnums.cs"), gen.StructsAndEnums);
        var refs = $"    <NativeReference Include=\"../{Wrapper}.xcframework\" Kind=\"Framework\" SmartLink=\"false\" />\n" +
                   string.Concat(extraFws.Select(x => $"    <NativeReference Include=\"../{x!.GetValue<string>()}\" Kind=\"Framework\" SmartLink=\"false\" />\n")) +
                   AppResourceItems();
        WriteBindingProject(dir, o.Id, refs);
    }

    /// <summary>SwiftPM resource bundles of the build, under the output directory; the app gets them at its bundle root.</summary>
    internal const string AppResourcesDir = "app-resources";

    /// <summary>
    /// BundleResource items that put the SwiftPM resource bundles at the root of the app bundle (LogicalName keeps the
    /// path inside app-resources, so X.bundle/... lands at &lt;App&gt;.app/X.bundle/...). Empty when there are none.
    /// </summary>
    string AppResourceItems() =>
        o.AppResourcesInBinding && Directory.Exists(Path.Combine(o.OutDir, AppResourcesDir)) && Directory.EnumerateFileSystemEntries(Path.Combine(o.OutDir, AppResourcesDir)).Any()
            ? $"    <BundleResource Include=\"../{AppResourcesDir}/**/*\" LogicalName=\"%(RecursiveDir)%(Filename)%(Extension)\" />\n"
            : "";

    /// <summary>The binding project around ApiDefinition.cs / StructsAndEnums.cs (<paramref name="refs"/>: NativeReference lines).</summary>
    internal void WriteBindingProject(string dir, string id, string refs)
    {
        // stop MSBuild from importing the repository's Directory.Build.props: the project is standalone
        File.WriteAllText(Path.Combine(dir, "Directory.Build.props"), "<Project />\n");
        File.WriteAllText(Path.Combine(dir, "Directory.Build.targets"), "<Project />\n");
        if (o.SdkVersion != null)
            File.WriteAllText(Path.Combine(dir, "global.json"),
                $"{{ \"sdk\": {{ \"version\": \"{o.SdkVersion}\", \"rollForward\": \"disable\", \"allowPrerelease\": true }} }}\n");
        File.WriteAllText(Path.Combine(dir, id + ".Binding.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <!-- Generated by NativeBinding.Tool. Do not edit. -->
              <PropertyGroup>
                <TargetFramework>{o.TargetFramework}</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>true</ImplicitUsings>
                <IsBindingProject>true</IsBindingProject>
                <SupportedOSPlatformVersion>{o.MinIOS}</SupportedOSPlatformVersion>
                <RootNamespace>{id}Binding</RootNamespace>
                <NoWarn>$(NoWarn);CS0108;CS0114;BI1117;BI1118;CS1591;CS1572;CS1573;CS1574;CS1570;CS1584;CS1658</NoWarn>
                <!-- the Swift / Objective-C doc comments the generator turns into XML documentation, for IntelliSense -->
                <GenerateDocumentationFile>true</GenerateDocumentationFile>
                <!-- same bytes for the same sources, wherever and by whom it is built: no PDB (its path named the
                     generation's temporary directory and the user), source paths mapped, deterministic compilation -->
                <Deterministic>true</Deterministic>
                <DebugType>none</DebugType>
                <DebugSymbols>false</DebugSymbols>
                <ContinuousIntegrationBuild>true</ContinuousIntegrationBuild>
                <PathMap>$(MSBuildProjectDirectory)=/_/{id}.Binding</PathMap>
                <!-- nothing of the repository the cache directory happens to be in: the SDK asks git for the commit
                     and appends it to the informational version (measured: the same declaration gave other bytes
                     after a commit); an environment variable SourceRevisionId would do the same -->
                <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
                <SourceRevisionId></SourceRevisionId>
                <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
              </PropertyGroup>
              <ItemGroup>
                <ObjcBindingApiDefinition Include="ApiDefinition.cs" />
                <ObjcBindingCoreSource Include="StructsAndEnums.cs" />
            {refs}  </ItemGroup>
            </Project>

            """);
    }

    (SortedDictionary<string, string> drops, List<string> unmapped) CsErrors(string log, GenResult gen, string bdir)
    {
        var drops = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var unmapped = new List<string>();
        var re = new Regex(@"^(?<file>[^\s(][^(]*)\((?<line>\d+),(?<col>\d+)\): error (?<code>\w+): (?<msg>.*?)( \[.*\])?$");
        var reNoFile = new Regex(@"error (?<code>BI\d+): (?<msg>.*?)( \[.*\])?$");
        foreach (var raw in log.Split('\n').Select(l => l.Trim()).Distinct())
        {
            var m = re.Match(raw);
            if (m.Success)
            {
                var file = m.Groups["file"].Value;
                var line = int.Parse(m.Groups["line"].Value);
                var msg = $"{Path.GetFileName(file)}({line}): {m.Groups["code"].Value}: {m.Groups["msg"].Value}";
                string? id = null;
                if (file.EndsWith("ApiDefinition.cs", StringComparison.Ordinal)) id = IdForLine(gen.CsLines, line);
                else if (file.EndsWith("StructsAndEnums.cs", StringComparison.Ordinal)) id = IdForLine(gen.EnumLines, line);
                else if (File.Exists(file))
                {
                    // "already contains a definition for 'X'": blame the generated member named X, not the nearest export
                    var cls = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file));
                    if (m.Groups["code"].Value == "CS0102" && Regex.Match(m.Groups["msg"].Value, @"'(\w+)'\s*$") is { Success: true } nm)
                        id = IdForMemberName(gen, bdir, cls, nm.Groups[1].Value);
                    else id = IdFromGenerated(file, line, gen);
                }
                if (id == null || id is "header" or "footer" or "helpers") { unmapped.Add(msg); continue; }
                if (!drops.ContainsKey(id)) drops[id] = msg;
                continue;
            }
            var b = reNoFile.Match(raw);
            if (b.Success && raw.Contains("error BI"))
            {
                var msg = $"{b.Groups["code"].Value}: {b.Groups["msg"].Value}";
                var hit = gen.SelectorToId.Keys.Where(k => msg.Contains("'" + k.Split('|')[1] + "'") || msg.Contains("\"" + k.Split('|')[1] + "\""))
                    .OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
                if (hit != null) { var id = gen.SelectorToId[hit]; if (!drops.ContainsKey(id)) drops[id] = msg; }
                else unmapped.Add(msg);
            }
        }
        return (drops, unmapped);
    }

    static string? IdForMemberName(GenResult gen, string bdir, string cls, string name)
    {
        var lines = gen.ApiDefinition.Split('\n');
        bool inClass = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (Regex.IsMatch(lines[i], @"^\tinterface (\w+)\s*$")) inClass = lines[i].Trim() == "interface " + cls;
            else if (inClass && Regex.IsMatch(lines[i], $@"\s{Regex.Escape(name)}\s*(\(|\{{)")) return IdForLine(gen.CsLines, i + 1);
        }
        return null;
    }

    static string? IdFromGenerated(string file, int line, GenResult gen)
    {
        var lines = File.ReadAllLines(file);
        var cls = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(file));
        for (int i = Math.Min(line, lines.Length) - 1; i >= 0; i--)
        {
            var m = Regex.Match(lines[i], @"\[Export \(""([^""]+)""");
            if (m.Success)
            {
                var key = cls + "|" + m.Groups[1].Value;
                if (gen.SelectorToId.TryGetValue(key, out var id)) return id;
                var setter = gen.SelectorToId.Keys.FirstOrDefault(k => k.StartsWith(cls + "|", StringComparison.Ordinal) && ("set" + Naming.Cap(k.Split('|')[1]) + ":") == m.Groups[1].Value);
                return setter != null ? gen.SelectorToId[setter] : null;
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ report

    void WriteReport(GenResult? gen) =>
        File.WriteAllText(Path.Combine(o.OutDir, "report.json"), Report.ToText(Report.Build(status, gen)));

    // ------------------------------------------------------------------ helpers

    /// <summary>A crash of swift-frontend (not a diagnostic) while compiling the generated Wrapper.swift.</summary>
    internal static bool CompilerCrashedOnWrapper(string log) =>
        log.Contains("Please submit a bug report", StringComparison.Ordinal) &&
        Regex.IsMatch(log, @"SwiftCompile normal \S+ \S*Wrapper\.swift", RegexOptions.None);

    /// <summary>The wrapper package. With Objective-C/C or binary modules the wrapper links with -ObjC (see Pipeline.Modules),
    /// passed as "-Xlinker -ObjC": since Swift 6.4 (Xcode 27) SwiftPM links frameworks through the swiftc driver, which
    /// rejects a bare -ObjC ("unknown argument"); the clang driver of Xcode 26 accepted it. Both pass -Xlinker on to ld.</summary>
    internal static string WrapperManifest(string wrapper, string minIOS, string dep, string deps, bool objcLinkage, bool wrapperOnone = false, string? additions = null)
    {
        var iosMajor = minIOS.Split('.')[0];
        var settings = (wrapperOnone ? ", swiftSettings: [.unsafeFlags([\"-Onone\"])]" : "") + (objcLinkage ? ", linkerSettings: [.unsafeFlags([\"-Xlinker\", \"-ObjC\"])]" : "");
        if (additions != null)
        {
            // SwiftAdditions: one more target of the wrapper package, depending on the declared products; the wrapper
            // target depends on it, so pass 1 builds it (its module is read like a library module) and the one dynamic
            // framework links it
            return $$"""
                // swift-tools-version:5.9
                // Generated by NativeBinding.Tool. Do not edit.
                import PackageDescription
                let package = Package(
                    name: "{{wrapper}}",
                    platforms: [.iOS(.v{{iosMajor}})],
                    products: [.library(name: "{{wrapper}}", type: .dynamic, targets: ["{{wrapper}}"])],
                    dependencies: [{{dep}}],
                    targets: [
                        .target(name: "{{wrapper}}", dependencies: [{{deps}}{{(deps.Length > 0 ? ", " : "")}}"{{additions}}"]{{settings}}),
                        .target(name: "{{additions}}", dependencies: [{{deps}}])
                    ]
                )

                """;
        }
        return $$"""
            // swift-tools-version:5.9
            // Generated by NativeBinding.Tool. Do not edit.
            import PackageDescription
            let package = Package(
                name: "{{wrapper}}",
                platforms: [.iOS(.v{{iosMajor}})],
                products: [.library(name: "{{wrapper}}", type: .dynamic, targets: ["{{wrapper}}"])],
                dependencies: [{{dep}}],
                targets: [.target(name: "{{wrapper}}", dependencies: [{{deps}}]{{settings}})]
            )

            """;
    }

    /// <summary>Prefix maps for the work directory in both spellings (/tmp and /private/tmp), quoted for xcodebuild's setting parser;
    /// swiftc takes "-file-prefix-map old=new" (two arguments), clang "-ffile-prefix-map=old=new" (one).</summary>
    string PrefixMaps(string flag) =>
        string.Join(" ", new[] { Path.GetFullPath(o.WorkDir), Real(o.WorkDir), Unreal(Real(o.WorkDir)) }.Distinct().Select(w =>
            (flag.StartsWith("-ffile", StringComparison.Ordinal) ? $"\"{flag}=" : $"{flag} \"") + $"{w.Replace("\"", "\\\"")}=/nativebinding\""));

    /// <summary>
    /// The framework binary as the cache keeps it (review B2, docs/research/build-layer-hardening.md): absolute LC_RPATH
    /// entries outside the system removed (Debug builds point one at the DerivedData products); debug-map entries
    /// (N_OSO / N_SO stabs) removed with strip -S, because they name object files in the DerivedData that is deleted
    /// after the run (useless to a debugger, and they carried the work directory with the user name); the ad-hoc
    /// signature removed, because it differed between two builds of identical code and the iOS SDK signs every embedded
    /// framework when it builds the app. Two generations of one key then give the same bytes.
    /// </summary>
    static void Reproducible(string binary)
    {
        if (!File.Exists(binary)) return;
        // Debug builds add the DerivedData products directory as an LC_RPATH (an absolute path with the work directory)
        var lc = ProcessRunner.Run("otool", new[] { "-l", binary }).Output;
        foreach (Match m in Regex.Matches(lc, @"cmd LC_RPATH\s+cmdsize \d+\s+path (/\S+) \(offset"))
            if (!m.Groups[1].Value.StartsWith("/usr/lib", StringComparison.Ordinal) && !m.Groups[1].Value.StartsWith("/System/", StringComparison.Ordinal))
                ProcessRunner.Run("xcrun", new[] { "install_name_tool", "-delete_rpath", m.Groups[1].Value, binary });
        ProcessRunner.Run("xcrun", new[] { "strip", "-S", binary });
        ProcessRunner.Run("codesign", new[] { "--remove-signature", binary });
        var sig = Path.Combine(Path.GetDirectoryName(binary)!, "_CodeSignature");
        if (Directory.Exists(sig)) Directory.Delete(sig, true);
    }

    /// <summary>A value inside a Swift string literal of the generated manifest: backslash and quote escaped; control
    /// characters are refused by the declaration's validation (NB1002) before they get here.</summary>
    internal static string Lit(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>The lock's pins as the wrapper package's Package.resolved (before the first xcodebuild).</summary>
    void WritePinnedResolved()
    {
        if (o.Pins == null) return;
        File.WriteAllText(Path.Combine(Pkg, "Package.resolved"), Integration.Pins.ToResolved(o.Pins));
        status["pinned"] = true;
    }

    /// <summary>pins.json: the pins this build used (Package.resolved after resolution; [] when the graph has no remote package).</summary>
    void WritePins()
    {
        var resolved = Path.Combine(Pkg, "Package.resolved");
        var pins = File.Exists(resolved) ? Integration.Pins.FromResolved(File.ReadAllText(resolved)) : new List<Integration.Pin>();
        File.WriteAllText(Path.Combine(o.OutDir, "pins.json"), Integration.Pins.ToJson(pins).ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    /// <summary>
    /// licenses/&lt;package&gt;/: the licence and notice files (LICENSE*, LICENCE*, COPYING*, NOTICE*) at the root of every
    /// package of the graph (checkouts, the local package, its path dependencies), and of the binary artifacts' folders.
    /// The framework links those packages' code, so whoever redistributes it (an app, or a NuGet package made with
    /// `nbtool pack`) must carry their terms; a package without such a file is listed in licenses/MISSING.txt.
    /// </summary>
    void CollectLicenses()
    {
        var dirs = new List<string>();
        var checkouts = Path.Combine(DD, "SourcePackages", "checkouts");
        if (Directory.Exists(checkouts)) dirs.AddRange(Directory.GetDirectories(checkouts));
        var src = Path.Combine(o.WorkDir, "src");
        if (Directory.Exists(src)) dirs.AddRange(Directory.GetDirectories(src));
        CollectLicenses(dirs, Path.Combine(o.OutDir, "licenses"));
    }

    internal static void CollectLicenses(IEnumerable<string> packageDirs, string outDir)
    {
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        var missing = new List<string>();
        foreach (var dir in packageDirs.OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(dir.TrimEnd('/'));
            var files = Directory.GetFiles(dir).Where(f => Regex.IsMatch(Path.GetFileName(f), @"^(LICEN[CS]E|COPYING|NOTICE)", RegexOptions.IgnoreCase))
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (files.Count == 0) { missing.Add(name); continue; }
            Directory.CreateDirectory(Path.Combine(outDir, name));
            foreach (var f in files) File.Copy(f, Path.Combine(outDir, name, Path.GetFileName(f)), true);
        }
        if (missing.Count > 0)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "MISSING.txt"), string.Concat(missing.Select(m => m + "\n")));
        }
    }

    /// <summary>xcodebuild refusing the lock's pins: a revision that cannot be checked out, or pins that no longer match the
    /// manifests (an out-of-date resolved file). Null otherwise.</summary>
    internal string? LockRejection(string output)
    {
        if (o.Pins == null) return null;
        var line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l =>
            l.Contains("out-of-date resolved file", StringComparison.Ordinal) || l.Contains("check out revision", StringComparison.Ordinal));
        return line == null ? null : "the pinned package versions of the lock file cannot be used: " + Regex.Replace(line, @"/\S*/", "");
    }

    static string RepoName(string url) => url.TrimEnd('/').Split('/').Last().Replace(".git", "");

    static void CopyDir(string src, string dst, string[]? skip = null)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
        {
            var n = Path.GetFileName(d);
            if (skip != null && skip.Contains(n)) continue;
            if (n is ".build" or ".swiftpm" or ".git") continue;
            CopyDir(d, Path.Combine(dst, n), skip);
        }
    }
}
