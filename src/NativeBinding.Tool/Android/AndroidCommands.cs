using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NativeBinding.Tool.Build;
using NativeBinding.Tool.Integration;

namespace NativeBinding.Tool.Android;

/// <summary>
/// nbtool's Android commands. <c>android-plan</c> / <c>android-generate</c> work on one declaration from the command line;
/// <c>android-resolve</c> is the MSBuild side of the <c>NativeBindingMavenDependency</c> item:
/// <list type="bullet">
/// <item><c>--mode restore</c> (before NuGet's CollectPackageReferences): the plan of each declaration (closure + mapping),
/// cached by declaration; writes <c>packages.txt</c> ("Id|Version" lines) that the targets add as PackageReference items.</item>
/// <item><c>--mode build</c> (before ResolveAssemblyReferences): checks the plan against the app's project.assets.json,
/// generates the binding (cached, under a lock) and writes <c>references.txt</c>; the Android SDK picks up the sidecar
/// <c>&lt;Id&gt;.Binding.aar</c> next to the referenced assembly.</item>
/// </list>
/// Errors (one per declaration, MSBuild format through errors.txt as for iOS): NB2000 internal error, NB2001 generation
/// failed, NB2002 invalid declaration, NB2003 a bundled artifact is also provided by a package of the app (duplicate
/// classes), NB2004 timed out waiting for another build, NB2005 duplicate Id, NB2006 the closure cannot be resolved,
/// NB2008 no plan from restore (restore did not run with this declaration), NB2011 the resolution or a file differs from
/// the lock file, NB2012 a bundled .aar needs a newer Android API level than the app supports, NB2018 a bundled .aar's
/// manifest uses a placeholder that the app's AndroidManifestPlaceholders gives no value for, NB2019 a bundled archive is
/// not a readable zip or its AndroidManifest.xml is not well-formed XML, NB2020 a bundled .aar's proguard.txt cannot be
/// followed (so its includes cannot be removed safely). Warnings (warnings.txt):
/// NB2013 a Microsoft package binds an older version, NB2014 a module left out of the closure, NB2016 the compile
/// fallback removed a public type (an error for a required type), NB2017 a download without a SHA checksum in its
/// repository. NB2009 and NB2010 are raised by the targets, not by this command.
/// </summary>
public static class AndroidCommands
{
    public static int Standalone(string cmd, string[] args)
    {
        var a = Parse(args, out var declares);
        AndroidPackLoader.PackVersion = a.GetValueOrDefault("android-pack-version");
        if (declares.Count != 1) { Console.Error.WriteLine("exactly one --declare is required"); return 1; }
        var projectDir = Path.GetFullPath(a.GetValueOrDefault("project-dir") ?? ".");
        var d = MavenDeclaration.Parse(declares[0], projectDir, out var err);
        if (d == null) { Console.Error.WriteLine("NB2002: " + err); return 1; }
        var outDir = Path.GetFullPath(a["out"]);
        Directory.CreateDirectory(outDir);
        var src = new MavenSource(d.Repositories, Path.GetFullPath(a["cache"]), a.ContainsKey("offline"));
        var plan = AndroidPlan.Create(d, src, PackageSnapshot.Embedded());
        File.WriteAllText(Path.Combine(outDir, "plan.json"), AndroidPlan.Text(plan.ToJson()));
        Console.WriteLine($"{d.Id}: {plan.Mode}; {plan.Modules.Count} modules, {plan.PackageReferences.Count()} package references, {plan.Bundled.Count()} bundled; " +
                          $"{plan.Errors.Count} errors, {plan.Unresolved.Count} unresolved");
        if (cmd == "android-generate" && d.JavaAdditions != null && plan.Mode != "generate")
        { Console.Error.WriteLine("NB2024: " + AdditionsRefusal(d, plan.Mode)); return 2; }
        if (cmd == "android-plan" || plan.Mode != "generate") return plan.Errors.Count == 0 ? 0 : 2;
        if (plan.Errors.Count > 0) return 2;
        return new AndroidBinding(new AndroidBindingOptions
        {
            Plan = plan, Source = src, OutDir = outDir,
            PackagesDir = Path.GetFullPath(a.GetValueOrDefault("packages") ?? Path.Combine(outDir, "packages")),
            TargetFramework = a.GetValueOrDefault("tfm") ?? Platform.DotnetSdk.DefaultTargetFramework("android"),
            MinSdk = a.GetValueOrDefault("min-sdk") ?? "24",
            SdkVersion = a.GetValueOrDefault("sdk-version"),
            Dotnet = a.GetValueOrDefault("dotnet") ?? AndroidHost.DefaultDotnet(),
            Facades = Facades(a.GetValueOrDefault("facades")),
            JavaHome = a.GetValueOrDefault("java-home"), PlatformJar = a.GetValueOrDefault("platform-jar"),
            Additions = d.JavaAdditions,
        }).Run();
    }

    static string Aligned(JsonObject pj)
    {
        var a = pj["modules"]!.AsArray().Where(m => m!["note"]?.ToString().StartsWith("aligned:", StringComparison.Ordinal) == true)
            .Select(m => $"{m!["nuget"]} {m["nugetVersion"]}").ToList();
        return a.Count == 0 ? "" : $" Also referenced, so that older copies in the app are upgraded (Gradle constraints of the library's dependencies): {string.Join(", ", a)}.";
    }

    /// <summary>The facade shapes of NativeBindingAndroidFacades ("companion;suspend;flow;defaults"; empty means all four;
    /// "none" switches all off). An unknown shape is an error, not ignored.</summary>
    public static IReadOnlySet<string> Facades(string? value)
    {
        var all = new SortedSet<string>(StringComparer.Ordinal) { "companion", "defaults", "flow", "suspend" };
        if (string.IsNullOrWhiteSpace(value)) return all;
        var parts = value.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant()).ToList();
        if (parts.Count == 1 && parts[0] == "none") return new SortedSet<string>(StringComparer.Ordinal);
        foreach (var x in parts)
            if (!all.Contains(x)) throw new ArgumentException($"NativeBindingAndroidFacades: unknown shape '{x}' (known: companion, suspend, flow, defaults, none)");
        return new SortedSet<string>(parts, StringComparer.Ordinal);
    }

    static Dictionary<string, string> Parse(string[] args, out List<string> declares)
    {
        declares = new List<string>();
        var a = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) throw new ArgumentException("unexpected argument " + args[i]);
            var k = args[i][2..];
            var v = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
            if (k == "declare") declares.Add(v); else a[k] = v;
        }
        return a;
    }

    // ------------------------------------------------------------------------------------------------ MSBuild side

    public static int Resolve(string[] args)
    {
        Dictionary<string, string> a;
        List<string> declares;
        try { a = Parse(args, out declares); }
        catch (Exception e) { Console.WriteLine("NativeBinding: NB2000: " + e.Message); return 3; }
        var state = Path.GetFullPath(a["state-dir"]);
        Directory.CreateDirectory(state);
        var errors = new List<(string code, string text)>();
        var warnings = new List<(string code, string text)>();
        var refs = new List<string>();
        var msgs = new List<string>();
        var packages = new SortedDictionary<string, string>(StringComparer.Ordinal);
        void Say(string s) { Console.WriteLine("NativeBinding: " + s); Console.Out.Flush(); }
        void Error(string code, string text)
        {
            text = text.Replace('\n', ' ').Replace(';', ',');
            errors.Add((code, text));
            Say($"{code}: {text}");
        }
        void Warn(string code, string text)
        {
            text = text.Replace('\n', ' ').Replace(';', ',');
            if (warnings.Contains((code, text))) return;
            warnings.Add((code, text));
            Say($"warning {code}: {text}");
        }
        var mode = a.GetValueOrDefault("mode") ?? "build";
        if (mode == "check") return CheckRestored(Path.Combine(state, "packages.txt"), a.GetValueOrDefault("assets"), Path.Combine(state, "missing-at-first-restore.txt"), a.ContainsKey("after-second-restore"));
        foreach (var f in new[] { "references.txt", "messages.txt", "errors.txt", "warnings.txt", "packages.txt" })
            if (mode == "restore" ? f == "packages.txt" || f == "errors.txt" : f != "packages.txt") File.WriteAllText(Path.Combine(state, mode == "restore" && f == "errors.txt" ? "restore-errors.txt" : f), "");
        ProcessRunner.Trace = Console.Out;
        // the class files are read with the Bytecode reader of the pack this build uses (it is part of the cache key)
        AndroidPackLoader.PackVersion = string.IsNullOrEmpty(a.GetValueOrDefault("android-pack-version")) ? null : a["android-pack-version"];
        try
        {
            var projectDir = Path.GetFullPath(a["project-dir"]);
            var cache = Path.Combine(Path.GetFullPath(a["cache-dir"]), "android", "v1");
            var mavenCache = Path.Combine(cache, "maven");
            var lookupOnly = a.ContainsKey("lookup-only");
            var tfm = a.GetValueOrDefault("tfm") ?? "";
            var lockMode = string.IsNullOrWhiteSpace(a.GetValueOrDefault("lock-mode")) ? "update" : a["lock-mode"].Trim().ToLowerInvariant();
            if (lockMode is not ("update" or "locked")) Error("NB2002", $"NativeBindingLockMode '{lockMode}' must be update or locked");
            var locked = lockMode == "locked";
            var decls = new List<MavenDeclaration>();
            foreach (var raw in declares)
            {
                var d = MavenDeclaration.Parse(raw, projectDir, out var err);
                if (d == null) { Error("NB2002", err!); continue; }
                if (decls.Any(x => x.Id == d.Id)) { Error("NB2005", $"two NativeBindingMavenDependency items have the Id '{d.Id}'; set the Id metadata on one of them"); continue; }
                decls.Add(d);
            }
            try { Facades(a.GetValueOrDefault("facades")); }
            catch (ArgumentException ex) { Error("NB2002", ex.Message); }
            var toolHash = ContentHash.OfFile(typeof(AndroidCommands).Assembly.Location);
            var snap = PackageSnapshot.Embedded();
            var plans = new List<(MavenDeclaration d, string planText)>();
            // the lock file (NativeBindingLockFile): per declaration the resolved modules, the Microsoft packages and every
            // file the plan was made from (coordinate/file -> repository and SHA-256)
            var lockFile = string.IsNullOrEmpty(a.GetValueOrDefault("lock-file")) || lookupOnly ? null : Path.GetFullPath(a["lock-file"]);
            JsonObject? lockDoc = null;
            try { lockDoc = lockFile == null ? null : LockFile.Load(lockFile); }
            catch (FormatException e) { Error("NB2011", $"the lock file {lockFile} cannot be read ({e.Message}); delete it to let a restore write a new one"); }
            var lockChanged = false;

            bool LockCheck(string id, string coordinate, string text, IReadOnlyList<string>? group)
            {
                if (lockFile == null) return true;
                var why = LockFile.Check(lockDoc!, id, coordinate, JsonNode.Parse(text)!.AsObject(), tfm, locked, mode == "restore", group, out var changed);
                if (why != null)
                {
                    Error("NB2011", $"{id} ({coordinate}): {why}; lock file {lockFile}. " + (locked
                        ? "NativeBindingLockMode=locked: nothing is written; record an intended change with a restore in update mode (delete the entry first when it changes)"
                        : $"If the change is intended, delete the entry \"{id}\" from the \"android\" section of the lock file and restore"));
                    return false;
                }
                if (changed) { lockChanged = true; Say($"{id}: recorded in the lock file {lockFile}"); }
                return true;
            }

            // a plan from the plan cache, or resolved now (restore only); checked against the lock before it is cached, so
            // that a plan made from bytes the lock does not record is never kept
            string? Plan(string id, string coordinate, string key, IReadOnlyList<MavenRepository> repos, Func<IMavenSource, AndroidPlan> make, IReadOnlyList<string>? group)
            {
                var dir = Path.Combine(cache, "plans", id + "-" + Hash(key)[..20]);
                var text = ReadPlan(dir, key);
                if (text == null && (lookupOnly || mode == "build"))
                {
                    if (mode == "build" && !lookupOnly) Error("NB2008", $"{id} ({coordinate}): no plan from restore; run a restore (dotnet build restores by default) so that its packages are added");
                    else Say($"{id}: no cached plan (design-time build: nothing is resolved)");
                    return null;
                }
                if (text == null)
                {
                    using var lck = Lock(Path.Combine(cache, "locks", Path.GetFileName(dir) + ".lock"), id, Say);
                    if (lck == null) { Error("NB2004", $"{id}: timed out waiting for another build resolving the same declaration"); return null; }
                    text = ReadPlan(dir, key);
                    if (text == null)
                    {
                        AndroidPlan p;
                        try { p = make(new MavenSource(repos, mavenCache)); }
                        catch (IntegrityException e) { Error("NB2011", $"{id} ({coordinate}): {e.Message}"); return null; }
                        catch (Exception e) when (e is LookupException or InvalidOperationException or IOException or HttpRequestException)
                        { Error("NB2006", $"{id} ({coordinate}): the dependency closure cannot be resolved: {e.Message}"); return null; }
                        if (p.Errors.Count > 0) { Error("NB2006", $"{id} ({coordinate}): the dependency closure cannot be resolved: {string.Join(" / ", p.Errors.Take(3))}"); return null; }
                        text = AndroidPlan.Text(p.ToJson());
                        if (!LockCheck(id, coordinate, text, group)) return null;
                        var tmp = dir + ".tmp-" + Environment.ProcessId;
                        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                        Directory.CreateDirectory(tmp);
                        File.WriteAllText(Path.Combine(tmp, "plan.json"), text);
                        File.WriteAllText(Path.Combine(tmp, "key.txt"), key);
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                        Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
                        Directory.Move(tmp, dir);
                        Say($"{id}: resolved {p.Modules.Count} modules ({p.PackageReferences.Count()} Microsoft packages, {p.Bundled.Count()} bundled, mode {p.Mode})");
                        return text;
                    }
                }
                return LockCheck(id, coordinate, text, group) ? text : null;
            }

            void AddPackages(string text)
            {
                foreach (var pr in JsonNode.Parse(text)!["packageReferences"]!.AsArray().Select(x => x!.ToString()))
                {
                    var sp = pr.Split(' ');
                    packages[sp[0]] = packages.TryGetValue(sp[0], out var cur) && MavenVersion.Compare(cur, sp[1]) > 0 ? cur : sp[1];
                }
            }

            foreach (var d in errors.Count == 0 ? decls : new List<MavenDeclaration>())
            {
                var text = Plan(d.Id, d.Coordinate, PlanKey(d, toolHash, snap.Hash), d.Repositories, src => AndroidPlan.Create(d, src, snap), null);
                if (text == null) continue;
                AddPackages(text);
                plans.Add((d, text));
            }
            // declarations that would bundle the same module are generated together (one binding, the module bound and
            // packed once). The groups follow from the individual plans; the plan of a group is resolved at restore like
            // any other (network, lock file, errors) and only looked up at build.
            var work = new List<(MavenDeclaration d, string planText)>();
            var groupIds = new List<string>();
            if (errors.Count == 0)
                foreach (var g in Groups(plans))
                {
                    if (g.Count == 1) { work.Add(plans.First(p => p.d.Id == g[0].Id)); continue; }
                    // declarations generated together get one binding project of a joined declaration; JavaAdditions are
                    // not carried into it, so such a group is refused rather than bound without them
                    if (g.FirstOrDefault(x => x.JavaAdditions != null) is { } withAdditions)
                    {
                        Error("NB2024", AdditionsRefusal(withAdditions, "group", g.Select(x => x.Id).ToList()));
                        continue;
                    }
                    var cd = AndroidPlan.GroupDeclaration(g);
                    var coordinate = string.Join(";", g.Select(x => x.Coordinate));
                    var key = "group\n" + string.Concat(g.Select(x => PlanKey(x, toolHash, snap.Hash)));
                    if (mode == "restore") Say($"{cd.Id}: {string.Join(", ", g.Select(x => x.Id))} share bundled modules; they are generated into one binding");
                    var text = Plan(cd.Id, coordinate, key, cd.Repositories, src => AndroidPlan.Create(g, src, snap), g.Select(x => x.Id).ToList());
                    groupIds.Add(cd.Id);
                    if (text == null) continue;
                    AddPackages(text);
                    work.Add((cd, text));
                }
            if (lockFile != null && mode == "restore" && errors.Count == 0)
            {
                var pruned = LockFile.Prune(lockDoc!, decls.Select(x => x.Id).Concat(groupIds), tfm, AndroidTargetFrameworks(a.GetValueOrDefault("target-frameworks"), tfm), locked, out var stale);
                foreach (var st in stale) Say($"{st}: in the lock file but not declared any more (NativeBindingLockMode=locked: the lock file is not changed)");
                if (!locked && (pruned || lockChanged)) LockFile.Save(lockFile, lockDoc!);
            }
            if (mode == "restore")
            {
                File.WriteAllLines(Path.Combine(state, "packages.txt"), packages.Select(p => $"{p.Key}|{p.Value}"));
                if (a.TryGetValue("props-file", out var props) && !lookupOnly && errors.Count == 0) WriteProps(props, tfm, packages);
                File.WriteAllLines(Path.Combine(state, "restore-errors.txt"), errors.Select((e, i) => $"{e.code}|{(i == errors.Count - 1 ? 1 : 0)}|{e.text}"));
                return errors.Count > 0 ? 1 : 0;
            }
            // build: one binding per work item
            var baseline = Baseline(a.GetValueOrDefault("assets"), a.GetValueOrDefault("packages-dir"));
            var otherJava = a.GetValueOrDefault("android-libraries-file") is { Length: > 0 } ojf && File.Exists(ojf) ? File.ReadAllText(ojf) : null;
            foreach (var (ga, what) in OtherProviders(otherJava, a.GetValueOrDefault("referenced-bindings"), decls.Select(x => x.Id).ToHashSet(StringComparer.Ordinal)))
                baseline.TryAdd(ga, what);
            foreach (var (d, planText) in work)
            {
                var pj = JsonNode.Parse(planText)!.AsObject();
                var stateDir = Path.Combine(state, d.Id);
                if (Directory.Exists(stateDir)) Directory.Delete(stateDir, true);
                Directory.CreateDirectory(stateDir);
                File.WriteAllText(Path.Combine(stateDir, "plan.json"), planText);
                foreach (var (code, text) in PlanWarnings(d, pj)) Warn(code, text);
                foreach (var m in PlanMessages(d, pj)) msgs.Add("NativeBinding: " + m);
                if (pj["mode"]!.ToString() == "microsoft-package" && d.JavaAdditions != null)
                {
                    Error("NB2024", AdditionsRefusal(d, "microsoft-package"));
                    continue;
                }
                if (pj["mode"]!.ToString() == "microsoft-package")
                {
                    var root = pj["modules"]!.AsArray().First(m => m!["note"]?.ToString().StartsWith("the declared library", StringComparison.Ordinal) == true)!;
                    string counts = "";
                    if (!lookupOnly)
                    {
                        try
                        {
                            var rep = MicrosoftReport(d, planText, mavenCache, a.GetValueOrDefault("packages-dir"), Path.Combine(stateDir, "inputs"));
                            File.WriteAllText(Path.Combine(stateDir, "report.json"), Report.ToText(rep));
                            var mm = rep["members"]!;
                            counts = $" Of the library's {mm["total"]} public members, Microsoft's package binds {mm["emitted"]} ({mm["notUsable"]} of them not usable as bound: suspend/Flow).";
                        }
                        catch (IntegrityException e) { Error("NB2011", $"{d.Id} ({d.Coordinate}): {e.Message}"); continue; }
                        catch (Exception e) { counts = " (no member report: " + e.Message + ")"; }
                        finally { try { if (Directory.Exists(Path.Combine(stateDir, "inputs"))) Directory.Delete(Path.Combine(stateDir, "inputs"), true); } catch (IOException) { } }
                    }
                    var rel = root["relation"]?.ToString() ?? "unknown";
                    var relText = rel == "same" ? "the declared version" : rel.StartsWith("older", StringComparison.Ordinal) ? "an older version than declared" : rel.StartsWith("newer", StringComparison.Ordinal) ? "a newer version than declared" : "a version not recorded in the snapshot";
                    msgs.Add($"NativeBinding: {d.Id}: Microsoft publishes a binding package for {d.Coordinate}: {root["nuget"]} {root["nugetVersion"]} (binds {root["javaVersion"]}, {relText}) is referenced and nothing is generated.{counts}{Aligned(pj)} Report: {Path.Combine(stateDir, "report.json")}");
                    continue;
                }
                // duplicate classes: a bundled module that a package, a referenced project or an AndroidLibrary of the app
                // already provides; the same module under its Kotlin Multiplatform Android name counts too (x-android vs x)
                string? Base(string c)
                {
                    var ga = string.Join(':', c.Split(':').Take(2));
                    return baseline.ContainsKey(ga) ? ga : ga.EndsWith("-android", StringComparison.Ordinal) && baseline.ContainsKey(ga[..^"-android".Length]) ? ga[..^"-android".Length] : null;
                }
                var dup = pj["modules"]!.AsArray().Where(m => m!["kind"]!.ToString() is "bundle" or "declared")
                    .Select(m => m!["coordinate"]!.ToString()).Where(c => Base(c) != null).ToList();
                if (dup.Count > 0)
                {
                    Error("NB2003", $"{d.Id}: {string.Join(", ", dup.Take(5))} would be bundled but the app already gets {string.Join(", ", dup.Take(5).Select(c => baseline[Base(c)!]))} (duplicate classes); add an Exclude or remove the other reference");
                    continue;
                }
                // the manifests of the bundled .aar files (verified bytes), read once for the checks below
                List<BundledManifest> manifests = new();
                if (!lookupOnly)
                {
                    try { manifests = BundledManifests(d, pj, cache); }
                    catch (IntegrityException e) { Error("NB2011", $"{d.Id} ({d.Coordinate}): {e.Message}"); continue; }
                    // NB2019: an archive or manifest nbtool cannot read is not bundled unread (what it brings into the app,
                    // its minimum API and its placeholders would go unchecked)
                    var unreadable = manifests.Where(m => m.Unreadable != null).ToList();
                    if (unreadable.Count > 0)
                    {
                        Error("NB2019", $"{d.Id}: " + string.Join(" ", unreadable.Select(m => $"the bundled {m.Module} ({m.File}) cannot be read: {m.Unreadable}.")) +
                                        " NativeBinding does not bundle an archive whose manifest it cannot read (its permissions, components, minimum API level and manifest placeholders would go unchecked). The archive is the one the lock file records, so it is broken as published");
                        continue;
                    }
                }
                // NB2020: a consumer rule file whose structure nbtool cannot follow is not bundled (an include could stay in
                // it, or a keep rule could be lost with what is removed)
                if (!lookupOnly)
                {
                    List<(string module, string file, ConsumerRulesException e)> unfollowed;
                    try { unfollowed = UnfollowedRuleFiles(d, pj, cache); }
                    catch (IntegrityException e) { Error("NB2011", $"{d.Id} ({d.Coordinate}): {e.Message}"); continue; }
                    if (unfollowed.Count > 0)
                    {
                        Error("NB2020", $"{d.Id}: " + string.Join(" ", unfollowed.Select(u => $"the consumer rules of the bundled {u.module} ({u.file}, proguard.txt line {u.e.Line}) cannot be followed: {u.e.Reason}.")) +
                                        " NativeBinding removes includes and options that read or write files from a bundled rule file and must place every token to do so. It does not bundle a rule file it cannot follow (an include could stay in it, or a keep rule could be lost)");
                        continue;
                    }
                }
                // a bundled .aar that needs a newer Android than the app supports fails later in the manifest merger
                // (AMM0000); said here with the module and both versions (measured: Auth0 4.3.1 needs minSdk 26)
                if (!lookupOnly && int.TryParse((a.GetValueOrDefault("min-sdk") ?? "").Split('.')[0], out var appMin))
                {
                    var high = MinSdks(manifests).Where(x => x.minSdk > appMin).ToList();
                    if (high.Count > 0)
                    {
                        Error("NB2012", $"{d.Id}: {string.Join(", ", high.Select(h => $"{h.module} needs Android API {h.minSdk}"))}, the app's SupportedOSPlatformVersion is {appMin}; raise it to {high.Max(h => h.minSdk)}");
                        continue;
                    }
                }
                // NB2018: a placeholder of a bundled manifest that the app's AndroidManifestPlaceholders gives no value for
                // fails later in the manifest merger (XAAMM0000, after a full build); the targets pass only the names
                // that have a non-empty value, never a value
                if (!lookupOnly)
                {
                    var scans = manifests.Where(m => m.Doc != null).Select(m => (m.Module, ManifestPlaceholders.Scan(m.Doc!, m.Text!))).ToList();
                    var missing = ManifestPlaceholders.Missing(scans, ManifestPlaceholders.SuppliedNames(a.GetValueOrDefault("manifest-placeholder-names")));
                    if (missing.Count > 0) { Error("NB2018", ManifestPlaceholders.ErrorText(d.Id, missing)); continue; }
                    var used = scans.SelectMany(s => s.Item2.Select(u => u.Name)).Where(n => !ManifestPlaceholders.BuiltIn.Contains(n)).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
                    if (used.Count > 0)
                        msgs.Add($"NativeBinding: {d.Id}: the bundled manifests use the placeholders {string.Join(", ", used)}; the app's AndroidManifestPlaceholders gives each a value (the values are not read by NativeBinding)");
                }
                var dll = BuildOne(d, pj, planText, a, cache, toolHash, stateDir, lookupOnly, Say, Error);
                if (dll == null) continue;
                var report = Path.Combine(stateDir, "report.json");
                foreach (var (code, text, required) in ReportWarnings(d, report, a.GetValueOrDefault("required-types")))
                {
                    if (required) Error(code, text); else Warn(code, text);
                }
                if (errors.Any(e => e.code == "NB2016" && e.text.StartsWith(d.Id + ":", StringComparison.Ordinal))) continue;
                foreach (var w in AdditionsWarnings(d, report)) Warn("NB2023", w);
                refs.Add(dll);
                msgs.Add(Summary(d, report));
                if (AdditionsSummary(d, report) is { } am) msgs.Add(am);
                if (BundledSummary(d, report) is { } bs) msgs.Add(bs);
            }
        }
        catch (Exception e) { Error("NB2000", "internal error in nbtool android-resolve: " + e); }
        finally
        {
            if (mode == "build")
            {
                File.WriteAllLines(Path.Combine(state, "references.txt"), errors.Count == 0 ? refs : new List<string>());
                File.WriteAllLines(Path.Combine(state, "messages.txt"), msgs);
                File.WriteAllLines(Path.Combine(state, "warnings.txt"), warnings.Select(w => $"{w.code}|{w.text}"));
                File.WriteAllLines(Path.Combine(state, "errors.txt"), errors.Select((e, i) => $"{e.code}|{(i == errors.Count - 1 ? 1 : 0)}|{e.text}"));
            }
        }
        return errors.Count > 0 ? 1 : 0;
    }

    /// <summary>The cached plan when its key matches; null otherwise. A plan directory that another build replaces at
    /// this moment reads as absent (the caller then reads it again under the lock).</summary>
    static string? ReadPlan(string dir, string key)
    {
        try
        {
            var planFile = Path.Combine(dir, "plan.json");
            return File.Exists(planFile) && File.ReadAllText(Path.Combine(dir, "key.txt")) == key ? File.ReadAllText(planFile) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>obj/&lt;project&gt;.nativebinding.&lt;tfm&gt;.g.props: the Microsoft packages of the declarations, imported in
    /// every evaluation (restore included); written only when it changes.</summary>
    static void WriteProps(string props, string tfm, IReadOnlyDictionary<string, string> packages)
    {
        var sb = new StringBuilder("<Project>\n  <!-- Generated by NativeBinding.Build from the NativeBindingMavenDependency items: the Microsoft binding packages\n       their closures need. Do not edit; deleted with obj/. -->\n");
        sb.Append($"  <ItemGroup Condition=\"'$(TargetFramework)' == '{System.Net.WebUtility.HtmlEncode(tfm)}'\">\n");
        foreach (var (id, ver) in packages) sb.Append($"    <PackageReference Include=\"{System.Net.WebUtility.HtmlEncode(id)}\" Version=\"{System.Net.WebUtility.HtmlEncode(ver)}\" NativeBinding=\"true\" />\n");
        sb.Append("  </ItemGroup>\n</Project>\n");
        if (!File.Exists(props) || File.ReadAllText(props) != sb.ToString())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(props)!);
            File.WriteAllText(props, sb.ToString());
        }
    }

    /// <summary>The Android target frameworks of the project ($(TargetFrameworks), else this one): the lock file keeps an
    /// entry while one of them declares it.</summary>
    public static IReadOnlyList<string> AndroidTargetFrameworks(string? all, string tfm)
    {
        var l = (all ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Contains("android", StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrEmpty(tfm) && !l.Contains(tfm, StringComparer.Ordinal)) l.Add(tfm);
        return l.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>Declarations whose plans bundle a common module (group:artifact), in Id order within a group; the order
    /// of the groups follows the declarations. The same at restore and at build.</summary>
    static List<List<MavenDeclaration>> Groups(List<(MavenDeclaration d, string planText)> plans)
    {
        var bundledOf = plans.ToDictionary(p => p.d.Id, p =>
        {
            var j = JsonNode.Parse(p.planText)!.AsObject();
            return j["mode"]!.ToString() != "generate" ? new HashSet<string>() :
                j["modules"]!.AsArray().Where(m => m!["kind"]!.ToString() is "bundle" or "declared").Select(m => string.Join(':', m!["coordinate"]!.ToString().Split(':').Take(2))).ToHashSet(StringComparer.Ordinal);
        });
        var groups = new List<List<MavenDeclaration>>();
        foreach (var (d, _) in plans)
        {
            var hits = groups.Where(g => g.Any(x => bundledOf[x.Id].Overlaps(bundledOf[d.Id]))).ToList();
            var merged = hits.SelectMany(g => g).Append(d).ToList();
            foreach (var h in hits) groups.Remove(h);
            groups.Add(merged);
        }
        return groups.Select(g => g.OrderBy(x => x.Id, StringComparer.Ordinal).ToList()).ToList();
    }

    /// <summary>
    /// Before the second restore: 0 when every planned package is in project.assets.json at the planned version or higher,
    /// 10 otherwise (the missing ones are remembered). After it: 0 when the packages that were missing are there and none of
    /// them (or their new dependencies) has MSBuild build files, 11 when one has (its .targets, which add the package's
    /// Android libraries, are imported only by the next evaluation, so this build cannot use them: NB2009), 10 when one is
    /// still missing.
    /// </summary>
    static int CheckRestored(string packagesTxt, string? assets, string missingFile, bool after)
    {
        if (!File.Exists(packagesTxt)) return 0;
        var have = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        JsonObject? doc = assets != null && File.Exists(assets) ? JsonNode.Parse(File.ReadAllText(assets))!.AsObject() : null;
        if (doc != null)
            foreach (var (name, lib) in doc["libraries"]!.AsObject())
                if (lib?["type"]?.ToString() == "package") { var p = name.Split('/'); have[p[0]] = p[1]; }
        var missing = File.ReadAllLines(packagesTxt).Where(l => l.Contains('|')).Select(l => l.Split('|'))
            .Where(p => !have.TryGetValue(p[0], out var v) || MavenVersion.Compare(v, p[1]) < 0).Select(p => $"{p[0]} {p[1]}").ToList();
        foreach (var m in missing) Console.WriteLine("NativeBinding: not in project.assets.json yet: " + m);
        if (!after)
        {
            File.WriteAllLines(missingFile, have.Select(kv => kv.Key + "/" + kv.Value).OrderBy(x => x, StringComparer.Ordinal));
            return missing.Count > 0 ? 10 : 0;
        }
        if (missing.Count > 0) return 10;
        // packages that are new since the first restore and bring MSBuild build files
        var before = File.Exists(missingFile) ? File.ReadAllLines(missingFile).ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>();
        var withBuild = new List<string>();
        foreach (var (tfm, libs) in doc!["targets"]!.AsObject())
            foreach (var (name, lib) in libs!.AsObject())
                if (lib?["type"]?.ToString() == "package" && !before.Contains(name) &&
                    ((lib["build"] as JsonObject)?.Any(kv => !kv.Key.EndsWith("/_._", StringComparison.Ordinal)) == true ||
                     (lib["buildMultiTargeting"] as JsonObject)?.Count > 0))
                    withBuild.Add(name);
        foreach (var w in withBuild.Distinct().OrderBy(x => x, StringComparer.Ordinal)) Console.WriteLine("NativeBinding: restored now, with MSBuild build files: " + w);
        return withBuild.Count > 0 ? 11 : 0;
    }

    static string PlanKey(MavenDeclaration d, string toolHash, string snapHash) => string.Concat(new[]
    {
        ("format", "nativebinding-android-plan-v2"), ("tool", toolHash), ("snapshot", snapHash), ("id", d.Id), ("coordinate", d.Coordinate),
        ("repositories", string.Join(";", d.Repositories.Select(r => r.Identity))), ("excludes", string.Join(";", d.Excludes)),
        ("microsoftPackage", d.UseMicrosoftPackage ? "true" : "false"),
        ("local", string.Join(";", d.Repositories.Where(r => r.LocalDir != null).Select(r => ContentHash.OfDirectory(r.LocalDir!)))),
    }.Select(kv => kv.Item1 + "=" + kv.Item2 + "\n"));

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    static FileStream? Lock(string path, string id, Action<string> say)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var sw = Stopwatch.StartNew();
        var told = false;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                if (!told) { say($"{id}: waiting for another build working on the same declaration (lock {path})"); told = true; }
                if (sw.Elapsed > TimeSpan.FromHours(2)) return null;
                Thread.Sleep(500);
            }
        }
    }

    /// <summary>group:artifact -> "package version" of every Java artifact the app gets through NuGet (artifact= tags of the
    /// nuspecs of the packages in project.assets.json), the baseline against which bundled modules are checked.</summary>
    public static Dictionary<string, string> Baseline(string? assets, string? packagesDir)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (assets == null || !File.Exists(assets)) return map;
        var doc = JsonNode.Parse(File.ReadAllText(assets))!.AsObject();
        var folders = doc["packageFolders"]?.AsObject().Select(kv => kv.Key).ToList() ?? new List<string>();
        if (packagesDir != null) folders.Insert(0, packagesDir);
        var libs = doc["libraries"]?.AsObject() ?? new JsonObject();
        foreach (var (name, lib) in libs)
        {
            if (lib?["type"]?.ToString() != "package") continue;
            var path = lib["path"]?.ToString();
            if (path == null) continue;
            var dir = folders.Select(f => Path.Combine(f, path)).FirstOrDefault(Directory.Exists);
            if (dir == null) continue;
            var nuspec = Directory.GetFiles(dir, "*.nuspec").FirstOrDefault();
            if (nuspec == null) continue;
            var m = Regex.Match(File.ReadAllText(nuspec), "<tags>([^<]*)</tags>");
            if (!m.Success) continue;
            foreach (var t in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (t.StartsWith("artifact=", StringComparison.Ordinal)) map[t[9..]] = name.Replace('/', ' ');
        }
        return map;
    }

    static string? BuildOne(MavenDeclaration d, JsonObject pj, string planText, Dictionary<string, string> a, string cache, string toolHash,
        string stateDir, bool lookupOnly, Action<string> say, Action<string, string> error)
    {
        var tfm = a.GetValueOrDefault("tfm") ?? Platform.DotnetSdk.DefaultTargetFramework("android");
        var minSdk = string.IsNullOrEmpty(a.GetValueOrDefault("min-sdk")) ? "24" : a["min-sdk"];
        var key = BindingKey(d, a, toolHash, planText);
        var entry = Path.Combine(cache, "bindings", d.Id + "-" + Hash(key)[..20]);
        var dll = Path.Combine(entry, "lib", d.Id + ".Binding.dll");
        bool Complete() => File.Exists(dll) && File.Exists(Path.Combine(entry, "key.txt")) && File.ReadAllText(Path.Combine(entry, "key.txt")) == key && EntryIntact(entry) == null;
        void CopyReport() { var r = Path.Combine(entry, "report.json"); if (File.Exists(r)) File.Copy(r, Path.Combine(stateDir, "report.json"), true); }
        if (Complete()) { say($"{d.Id}: cache hit {entry}"); CopyReport(); return dll; }
        if (lookupOnly) { say($"{d.Id}: no cached binding (design-time build: nothing is generated; the next build generates it)"); return null; }
        using var lck = Lock(Path.Combine(cache, "locks", Path.GetFileName(entry) + ".lock"), d.Id, say);
        if (lck == null) { error("NB2004", $"{d.Id}: timed out waiting for another build generating the same binding"); return null; }
        if (Complete()) { say($"{d.Id}: cache hit {entry} (generated by another build while this one waited)"); CopyReport(); return dll; }
        if (Directory.Exists(entry) && File.Exists(Path.Combine(entry, "key.txt")) && File.ReadAllText(Path.Combine(entry, "key.txt")) == key)
            say($"{d.Id}: the cache entry {entry} is damaged ({EntryIntact(entry)}); it is generated again from the verified inputs");
        // a short work directory named after the key only: the same plan generates in a path of the same length on every
        // host and process (Windows MAX_PATH), and nothing of it reaches the outputs (DebugType none, normalised archives)
        var tmp = Path.Combine(cache, "tmp", Hash(key + "\n" + Environment.ProcessId)[..12]);
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        if (Directory.Exists(entry)) Directory.Delete(entry, true);
        Directory.CreateDirectory(tmp);
        var log = Path.Combine(tmp, "nbtool.log");
        say($"{d.Id}: cache miss, generating the binding of {d.Coordinate}; log {log}");
        int code;
        string? integrity = null;
        var plan = Rehydrate(d, planText);
        var sw = Stopwatch.StartNew();
        using (var w = new StreamWriter(log) { AutoFlush = true })
        {
            try
            {
                code = new AndroidBinding(new AndroidBindingOptions
                {
                    Plan = plan, Source = new MavenSource(d.Repositories, Path.Combine(cache, "maven")), OutDir = Path.Combine(tmp, "out"),
                    PackagesDir = a.GetValueOrDefault("packages-dir") ?? Path.Combine(tmp, "packages"), TargetFramework = tfm, MinSdk = minSdk,
                    Dotnet = a.GetValueOrDefault("dotnet") ?? "dotnet", SdkVersion = string.IsNullOrEmpty(a.GetValueOrDefault("sdk-version")) ? null : a["sdk-version"], Log = w,
                    Facades = Facades(a.GetValueOrDefault("facades")),
                    JavaHome = string.IsNullOrEmpty(a.GetValueOrDefault("java-home")) ? null : a["java-home"],
                    PlatformJar = string.IsNullOrEmpty(a.GetValueOrDefault("platform-jar")) ? null : a["platform-jar"],
                    NuGetConfig = NestedNuGetConfig(tmp, a.GetValueOrDefault("packages-dir"), a.GetValueOrDefault("assets")),
                    Additions = d.JavaAdditions,
                }).Run();
            }
            catch (IntegrityException e) { w.WriteLine(e.ToString()); integrity = e.Message; code = -1; }
            catch (Exception e) { w.WriteLine(e.ToString()); code = -1; }
        }
        say($"{d.Id}: generation finished with exit code {code} after {sw.Elapsed.TotalSeconds:F0} s");
        var outDir = Path.Combine(tmp, "out");
        if (integrity != null)
        {
            // other bytes than the plan records: nothing made from them is kept (no report, no cache entry, no reference)
            File.Copy(log, Path.Combine(stateDir, "nbtool.log"), true);
            try { Directory.Delete(tmp, true); } catch (IOException) { }
            error("NB2011", $"{d.Id} ({d.Coordinate}): {integrity}. Nothing was generated or cached. Log: {Path.Combine(stateDir, "nbtool.log")}");
            return null;
        }
        if (File.Exists(Path.Combine(outDir, "report.json"))) File.Copy(Path.Combine(outDir, "report.json"), Path.Combine(stateDir, "report.json"), true);
        if (code != 0)
        {
            File.Copy(log, Path.Combine(stateDir, "nbtool.log"), true);
            if (Directory.Exists(Path.Combine(outDir, "logs"))) CopyDir(Path.Combine(outDir, "logs"), Path.Combine(stateDir, "logs"));
            string why = "see the log";
            var rep = Path.Combine(outDir, "report.json");
            if (File.Exists(rep) && JsonNode.Parse(File.ReadAllText(rep))?["rounds"] is JsonArray rounds && rounds.Count > 0 && rounds[^1]?["firstErrors"] is JsonArray fe && fe.Count > 0) why = fe[0]!.ToString();
            var additionsFailure = File.Exists(rep) ? AdditionsFailure(d, JsonNode.Parse(File.ReadAllText(rep))) : null;
            try { Directory.Delete(tmp, true); } catch (IOException) { }
            if (additionsFailure != null) error(additionsFailure.Value.code, additionsFailure.Value.text + $" Nothing was generated or cached. Log: {Path.Combine(stateDir, "nbtool.log")}");
            else error("NB2001", $"{d.Id} ({d.Coordinate}): generating the binding failed: {why}. Log: {Path.Combine(stateDir, "nbtool.log")}");
            return null;
        }
        var staged = Path.Combine(tmp, "entry");
        Directory.CreateDirectory(Path.Combine(staged, "lib"));
        var bin = Path.Combine(outDir, "binding", "bin");
        var built = Directory.GetFiles(bin, d.Id + ".Binding.dll", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).First();
        File.Copy(built, Path.Combine(staged, "lib", d.Id + ".Binding.dll"));
        var aar = Path.ChangeExtension(built, ".aar");
        if (File.Exists(aar))
        {
            // the SDK writes the sidecar with the build time on every entry: rewritten with fixed time stamps
            File.Copy(aar, Path.Combine(staged, "lib", d.Id + ".Binding.aar"));
            AndroidHost.NormalizeZip(Path.Combine(staged, "lib", d.Id + ".Binding.aar"));
        }
        if (Directory.Exists(Path.Combine(outDir, "aars")))
            foreach (var f in Directory.GetFiles(Path.Combine(outDir, "aars"), "*.aar").OrderBy(x => x, StringComparer.Ordinal))
                File.Copy(f, Path.Combine(staged, "lib", Path.GetFileName(f)));
        File.Copy(Path.Combine(outDir, "report.json"), Path.Combine(staged, "report.json"));
        File.WriteAllText(Path.Combine(staged, "plan.json"), planText);
        File.Copy(log, Path.Combine(staged, "nbtool.log"));
        CopyDir(Path.Combine(outDir, "logs"), Path.Combine(staged, "logs"));
        // what was compiled: the project, the transforms, the facade sources and the C# additions (Async wrappers and
        // the coroutine runtime)
        Directory.CreateDirectory(Path.Combine(staged, "binding-src"));
        foreach (var f in new[] { d.Id + ".Binding.csproj", "Transforms/Metadata.xml" })
            if (File.Exists(Path.Combine(outDir, "binding", f))) File.Copy(Path.Combine(outDir, "binding", f), Path.Combine(staged, "binding-src", Path.GetFileName(f)));
        if (Directory.Exists(Path.Combine(outDir, "binding", "facade"))) CopyDir(Path.Combine(outDir, "binding", "facade"), Path.Combine(staged, "binding-src", "facade"));
        if (Directory.Exists(Path.Combine(outDir, "binding", "Additions"))) CopyDir(Path.Combine(outDir, "binding", "Additions"), Path.Combine(staged, "binding-src", "Additions"));
        File.WriteAllText(Path.Combine(staged, "files.txt"), FilesList(staged));
        File.WriteAllText(Path.Combine(staged, "key.txt"), key);
        Directory.CreateDirectory(Path.GetDirectoryName(entry)!);
        Directory.Move(staged, entry);
        try { Directory.Delete(tmp, true); } catch (IOException) { }
        say($"{d.Id}: cached {entry}");
        CopyReport();
        return dll;
    }

    /// <summary>The binding's cache key text: everything that changes the generated binding. JavaAdditions add one line
    /// (their content hash) only when declared, so the key of a declaration without them is the text it always was.</summary>
    internal static string BindingKey(MavenDeclaration d, IReadOnlyDictionary<string, string> a, string toolHash, string planText)
    {
        var tfm = a.GetValueOrDefault("tfm") ?? Platform.DotnetSdk.DefaultTargetFramework("android");
        var minSdk = string.IsNullOrEmpty(a.GetValueOrDefault("min-sdk")) ? "24" : a["min-sdk"];
        return string.Concat(new[]
        {
            ("format", "nativebinding-android-binding-v5"), ("tool", toolHash), ("plan", Hash(planText)), ("tfm", tfm.ToLowerInvariant()),
            ("minSdk", minSdk), ("dotnetSdk", a.GetValueOrDefault("sdk-version") ?? ""), ("androidPack", a.GetValueOrDefault("android-pack-version") ?? ""),
            ("jdk", Jdk(a.GetValueOrDefault("java-home"))), ("facades", string.Join(";", Facades(a.GetValueOrDefault("facades")))),
            ("platformJar", string.IsNullOrEmpty(a.GetValueOrDefault("platform-jar")) ? "" : Path.GetFileName(Path.GetDirectoryName(a["platform-jar"])) ?? ""),
            ("local", string.Join(";", d.Repositories.Where(r => r.LocalDir != null).Select(r => ContentHash.OfDirectory(r.LocalDir!)))),
        }.Concat(d.JavaAdditions != null ? new[] { ("additions", d.JavaAdditions.Hash) } : Array.Empty<(string, string)>())
         .Select(kv => kv.Item1 + "=" + kv.Item2 + "\n"));
    }

    /// <summary>
    /// The NuGet configuration of the nested restore of the binding project: &lt;clear/&gt;, then the packages folder the
    /// app restored into (every package the binding references is there after the app's restore, so in practice nothing
    /// is downloaded), then the app's own restore sources as its restore recorded them in project.assets.json. Without it
    /// NuGet would use the configuration found above the cache directory and the user's, not the app's (a repository's
    /// nuget.config with &lt;clear/&gt; and a mirror was bypassed). null when the app's restore is not known (command line).
    /// </summary>
    internal static string? NestedNuGetConfig(string dir, string? packagesDir, string? assets)
    {
        if (string.IsNullOrEmpty(packagesDir) || string.IsNullOrEmpty(assets) || !File.Exists(assets)) return null;
        var sources = new List<string> { Path.GetFullPath(packagesDir) };
        var fallback = new List<string>();
        try
        {
            var restore = JsonNode.Parse(File.ReadAllText(assets))?["project"]?["restore"];
            foreach (var (k, _) in restore?["sources"] as JsonObject ?? new JsonObject()) sources.Add(k);
            foreach (var (k, _) in restore?["fallbackFolders"] as JsonObject ?? new JsonObject()) fallback.Add(k);
        }
        catch (System.Text.Json.JsonException) { }
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- Generated by NativeBinding: the packages folder of the app, then the app's restore sources and fallback folders. -->\n<configuration>\n  <packageSources>\n    <clear />\n");
        int i = 0;
        foreach (var src in sources.Distinct(StringComparer.Ordinal))
            sb.Append($"    <add key=\"nb{i++}\" value=\"{System.Net.WebUtility.HtmlEncode(src)}\" />\n");
        sb.Append("  </packageSources>\n");
        if (fallback.Count > 0)
        {
            sb.Append("  <fallbackPackageFolders>\n    <clear />\n");
            foreach (var f in fallback.Distinct(StringComparer.Ordinal)) sb.Append($"    <add key=\"nbf{i++}\" value=\"{System.Net.WebUtility.HtmlEncode(f)}\" />\n");
            sb.Append("  </fallbackPackageFolders>\n");
        }
        sb.Append("</configuration>\n");
        var path = Path.Combine(dir, "nuget.config");
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, sb.ToString());
        return path;
    }

    /// <summary>"sha256 size lib/file" per file under lib/ (what ships in the app), sorted.</summary>
    internal static string FilesList(string entry)
    {
        var lib = Path.Combine(entry, "lib");
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(lib).OrderBy(x => Path.GetFileName(x), StringComparer.Ordinal))
        {
            var b = File.ReadAllBytes(f);
            sb.Append($"{Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant()} {b.Length} lib/{Path.GetFileName(f)}\n");
        }
        return sb.ToString();
    }

    /// <summary>null when every file under lib/ is the one files.txt records (and no other is there), else what differs.</summary>
    internal static string? EntryIntact(string entry)
    {
        var list = Path.Combine(entry, "files.txt");
        if (!File.Exists(list)) return "no files.txt";
        if (!Directory.Exists(Path.Combine(entry, "lib"))) return "no lib/";
        var now = FilesList(entry);
        if (now == File.ReadAllText(list)) return null;
        var a = File.ReadAllLines(list).ToHashSet(StringComparer.Ordinal);
        var diff = now.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !a.Contains(l)).Select(l => l.Split(' ')[^1]).FirstOrDefault();
        return "lib/ differs from files.txt" + (diff != null ? $" ({diff})" : "");
    }

    /// <summary>The plan object from its JSON (the binding step needs the modules, files and package references).</summary>
    static AndroidPlan Rehydrate(MavenDeclaration d, string planText)
    {
        var pj = JsonNode.Parse(planText)!.AsObject();
        var mods = pj["modules"]!.AsArray().Select(m => new PlanModule
        {
            Coordinate = m!["coordinate"]!.ToString(), Kind = m["kind"]!.ToString(), NuGet = m["nuget"]?.ToString(), NuGetVersion = m["nugetVersion"]?.ToString(),
            JavaVersion = m["javaVersion"]?.ToString(), Relation = m["relation"]?.ToString(), Note = m["note"]?.ToString(), Repo = m["repository"]?.ToString(),
            Files = m["files"]?.AsArray().Select(f => f!.ToString()).ToList() ?? new List<string>(),
            Bind = m["kind"]!.ToString() is "bundle" or "declared",
            Requested = m["requested"]?.AsArray().Select(f => f!.ToString()).ToList() ?? new List<string>(),
        }).ToList();
        var files = new SortedDictionary<string, FileRecord>(StringComparer.Ordinal);
        foreach (var (k, v) in pj["files"] as JsonObject ?? new JsonObject()) files[k] = FileRecord.FromJson(v);
        return new AndroidPlan
        {
            Declaration = d, Mode = pj["mode"]!.ToString(), Modules = mods, Unresolved = new(), Errors = new(),
            Redirects = pj["redirects"]!.AsArray().Select(x => x!.ToString()).ToList(), SnapshotHash = pj["snapshot"]!.ToString(),
            DeclaredGroups = pj["declaredGroups"]?.AsArray().Select(x => x!.ToString()).ToList() ?? new List<string> { d.Group },
            PackageReferences = pj["packageReferences"]!.AsArray().Select(x => x!.ToString().Split(' ')).Select(x => (x[0], x[1])).ToList(),
            Files = files,
            Substitutions = (pj["substitutions"] as JsonArray ?? new JsonArray()).Select(x => Substitution.FromJson(x!)).ToList(),
        };
    }

    /// <summary>Report for a library Microsoft binds: census of the declared module (and its Kotlin Multiplatform target)
    /// against the members registered in the Microsoft assemblies mapped to them. The archives are verified copies
    /// (<see cref="PlanFiles"/>) in <paramref name="inputsDir"/>.</summary>
    public static JsonObject MicrosoftReport(MavenDeclaration d, string planText, string mavenCache, string? packagesDir, string inputsDir)
    {
        var plan = Rehydrate(d, planText);
        var root = plan.Modules.First(m => m.Note?.StartsWith("the declared library", StringComparison.Ordinal) == true);
        var src = new MavenSource(d.Repositories, mavenCache);
        var p = root.Coordinate.Split(':');
        var n = 0;
        var files = root.Files.Where(AndroidPlan.IsArchive)
            .Select(f => PlanFiles.CopyVerified(plan, src, root, f, Path.Combine(inputsDir, $"{n++:D3}-{f}"))).ToList();
        var census = ApiCensus.Run(files);
        var snap = PackageSnapshot.Embedded();
        var ids = new[] { d.GA, string.Join(':', p.Take(2)) }.Distinct().Select(ga => snap.Packages.GetValueOrDefault(ga)).Where(e => e != null).Select(e => e!).ToList();
        var dlls = new List<string>();
        foreach (var e in ids)
        {
            var dir = packagesDir == null ? null : Path.Combine(packagesDir, e.NuGet.ToLowerInvariant());
            if (dir == null || !Directory.Exists(dir)) continue;
            var ver = Directory.GetDirectories(dir).Select(Path.GetFileName).Where(v => v != null).OrderByDescending(v => v!, Comparer<string>.Create(MavenVersion.Compare)).FirstOrDefault(v => v == e.Version.ToLowerInvariant()) ?? e.Version.ToLowerInvariant();
            var lib = Path.Combine(dir, ver, "lib");
            if (Directory.Exists(lib)) dlls.AddRange(Directory.GetDirectories(lib, "net*-android*").OrderBy(x => x, StringComparer.Ordinal).TakeLast(1).SelectMany(x => Directory.GetFiles(x, "*.dll")));
        }
        var rep = AndroidBinding.MicrosoftPackageReport(plan, census, RegisterDump.Keys(dlls), dlls);
        rep["substitutions"] = new JsonArray(plan.Substitutions.Select(x => (JsonNode)x.ToJson()).ToArray());
        return rep;
    }

    /// <summary>JDK identity for the cache key, read from the release file of JAVA_HOME (no process).</summary>
    static string Jdk(string? javaHome)
    {
        javaHome ??= Environment.GetEnvironmentVariable("JAVA_HOME");
        var rel = javaHome == null ? null : Path.Combine(javaHome, "release");
        if (rel == null || !File.Exists(rel)) return "unknown";
        var m = Regex.Match(File.ReadAllText(rel), "JAVA_VERSION=\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : "unknown";
    }

    /// <summary>The AndroidManifest.xml of a bundled .aar: its text and parsed document, or why it cannot be read
    /// (<see cref="Unreadable"/>: not a zip archive, or not well-formed XML). An .aar without a manifest is not listed.</summary>
    internal sealed record BundledManifest(string Module, string File, string? Text, System.Xml.Linq.XDocument? Doc, string? Unreadable);

    /// <summary>The manifests of every bundled .aar of a plan, from verified bytes (an <see cref="IntegrityException"/>
    /// when the bytes are not the ones the plan and the lock record).</summary>
    internal static List<BundledManifest> BundledManifests(MavenDeclaration d, JsonObject pj, string cache)
    {
        var res = new List<BundledManifest>();
        if (pj["mode"]?.ToString() != "generate") return res;
        var plan = Rehydrate(d, AndroidPlan.Text(pj));
        var src = new MavenSource(d.Repositories, Path.Combine(cache, "maven"));
        foreach (var (m, f) in plan.UsedFiles().Where(x => x.file.EndsWith(".aar", StringComparison.Ordinal)))
        {
            var bytes = PlanFiles.ReadVerified(plan, src, m, f);
            string text;
            try
            {
                using var z = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
                var e = z.GetEntry("AndroidManifest.xml");
                if (e == null) continue;
                using var r = new StreamReader(e.Open());
                text = r.ReadToEnd();
            }
            catch (InvalidDataException e) { res.Add(new(m.Coordinate, f, null, null, "it is not a readable zip archive (" + e.Message + ")")); continue; }
            try { res.Add(new(m.Coordinate, f, text, System.Xml.Linq.XDocument.Parse(text), null)); }
            catch (System.Xml.XmlException e) { res.Add(new(m.Coordinate, f, text, null, ManifestPlaceholders.NotWellFormed(e))); }
        }
        return res;
    }

    /// <summary>The proguard.txt files of the bundled .aar files of a plan (verified bytes) that
    /// <see cref="ConsumerRules.Analyze"/> cannot follow.</summary>
    internal static List<(string module, string file, ConsumerRulesException e)> UnfollowedRuleFiles(MavenDeclaration d, JsonObject pj, string cache)
    {
        var res = new List<(string, string, ConsumerRulesException)>();
        if (pj["mode"]?.ToString() != "generate") return res;
        var plan = Rehydrate(d, AndroidPlan.Text(pj));
        var src = new MavenSource(d.Repositories, Path.Combine(cache, "maven"));
        foreach (var (m, f) in plan.UsedFiles().Where(x => x.file.EndsWith(".aar", StringComparison.Ordinal)))
        {
            string rules;
            try
            {
                using var z = new System.IO.Compression.ZipArchive(new MemoryStream(PlanFiles.ReadVerified(plan, src, m, f)));
                var e = z.GetEntry("proguard.txt");
                if (e == null) continue;
                using var r = new StreamReader(e.Open());
                rules = r.ReadToEnd();
            }
            catch (InvalidDataException) { continue; }   // NB2019 reports an archive that is not a zip
            try { ConsumerRules.Analyze(rules); }
            catch (ConsumerRulesException e) { res.Add((m.Coordinate, f, e)); }
        }
        return res;
    }

    /// <summary>minSdkVersion of the AndroidManifest.xml of every bundled .aar of a plan (verified bytes from the cache).</summary>
    internal static List<(string module, int minSdk)> MinSdkOfBundled(MavenDeclaration d, JsonObject pj, string cache) => MinSdks(BundledManifests(d, pj, cache));

    static List<(string module, int minSdk)> MinSdks(List<BundledManifest> manifests) =>
        manifests.Where(x => x.Text != null).Select(x => (x.Module, mm: Regex.Match(x.Text!, @"minSdkVersion\s*=\s*""(\d+)""")))
            .Where(x => x.mm.Success).Select(x => (x.Module, int.Parse(x.mm.Groups[1].Value))).ToList();

    /// <summary>Warnings that follow from the plan alone: NB2013 a Microsoft package binds an older version than the
    /// closure asks for (substitutions), NB2014 a module of the closure could not be resolved and is left out, NB2017 a
    /// file was downloaded without a published checksum (a repository other than Google Maven and Maven Central).</summary>
    internal static List<(string code, string text)> PlanWarnings(MavenDeclaration d, JsonObject pj)
    {
        var res = new List<(string, string)>();
        foreach (var sub in (pj["substitutions"] as JsonArray ?? new JsonArray()).Select(x => Substitution.FromJson(x!)))
            if (sub.Warning(d) is { } w) res.Add(("NB2013", w));
        foreach (var u in (pj["unresolved"] as JsonArray ?? new JsonArray()).Select(x => x!.ToString()))
        {
            var cut = u.IndexOf(": ", StringComparison.Ordinal);
            var ga = cut > 0 ? u[..cut] : u;
            res.Add(("NB2014", $"{d.Id}: {u}; the module is left out of the closure (Gradle would fail the resolution here). Its classes are missing at run time unless the app gets them otherwise; add Exclude=\"{ga}\" to the item to leave it out explicitly"));
        }
        var unverified = (pj["files"] as JsonObject ?? new JsonObject()).Select(kv => (kv.Key, rec: FileRecord.FromJson(kv.Value)))
            .Where(x => !x.rec.IsLocal && x.rec.Published == "none published").Select(x => x.Key).ToList();
        if (unverified.Count > 0)
            res.Add(("NB2017", $"{d.Id}: {unverified.Count} file(s) were downloaded from a repository that publishes no checksum for them ({string.Join(", ", unverified.Take(3))}{(unverified.Count > 3 ? ", …" : "")}); their SHA-256 is recorded in the lock file, but the first download had nothing to be checked against"));
        var md5Only = (pj["files"] as JsonObject ?? new JsonObject()).Select(kv => (kv.Key, rec: FileRecord.FromJson(kv.Value)))
            .Where(x => !x.rec.IsLocal && x.rec.Published == "md5 ok").Select(x => x.Key).ToList();
        if (md5Only.Count > 0)
            res.Add(("NB2017", $"{d.Id}: {md5Only.Count} file(s) have only an MD5 checksum in their repository ({string.Join(", ", md5Only.Take(3))}{(md5Only.Count > 3 ? ", …" : "")}); the first download was checked against it, which shows an undamaged download but not an unchanged file; their SHA-256 is recorded in the lock file"));
        return res;
    }

    /// <summary>Messages that follow from the plan: modules left out because the version the app gets no longer depends
    /// on them, and Microsoft packages that bind a newer version than the closure asks for.</summary>
    internal static List<string> PlanMessages(MavenDeclaration d, JsonObject pj)
    {
        var res = new List<string>();
        foreach (var m in pj["modules"]!.AsArray().Where(m => m!["kind"]?.ToString() == "omitted"))
            res.Add($"{d.Id}: {m!["coordinate"]} is left out: {m["note"]}");
        var newer = (pj["substitutions"] as JsonArray ?? new JsonArray()).Select(x => Substitution.FromJson(x!)).Where(x => !x.Older).ToList();
        if (newer.Count > 0)
            res.Add($"{d.Id}: {newer.Count} module(s) come from a Microsoft package that binds another version than the closure asks for (not older): " +
                    string.Join(", ", newer.Take(5).Select(x => $"{x.Module} -> {x.NuGet} {x.NuGetVersion} ({x.Relation}, binds {x.Binds ?? "?"})")) + (newer.Count > 5 ? ", …" : ""));
        return res;
    }

    /// <summary>NB2016: the compile fallback removed a public type of a declared module. A warning, or an error for a type
    /// listed in NativeBindingAndroidRequiredTypes (Java names, ';'-separated).</summary>
    internal static List<(string code, string text, bool required)> ReportWarnings(MavenDeclaration d, string report, string? requiredTypes)
    {
        var res = new List<(string, string, bool)>();
        if (!File.Exists(report)) return res;
        var r = JsonNode.Parse(File.ReadAllText(report))!.AsObject();
        var types = RemovedTypes(r);
        var required = (requiredTypes ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var req = types.Where(t => required.Contains(t.type)).ToList();
        foreach (var (t, why) in req)
            res.Add(("NB2016", $"{d.Id}: the compile fallback removed {t}, which NativeBindingAndroidRequiredTypes lists ({why})", true));
        var others = types.Where(t => !required.Contains(t.type)).ToList();
        if (others.Count > 0)
            res.Add(("NB2016", $"{d.Id}: the compile fallback removed {others.Count} public type(s) of the declared library from the binding: {string.Join(", ", others.Take(6).Select(t => t.type))}{(others.Count > 6 ? ", …" : "")} " +
                               $"(the reason for each is in {report}); list a type in NativeBindingAndroidRequiredTypes to make its removal an error", false));
        return res;
    }

    /// <summary>Types (Java names) the compile fallback removed whose classes belong to the measured (declared) modules.</summary>
    internal static List<(string type, string why)> RemovedTypes(JsonObject report)
    {
        var measured = (report["declarations"] as JsonArray ?? new JsonArray()).Where(x => x?["additions"]?.GetValue<bool>() != true).Select(x => x!["path"]?.ToString() ?? "")
            .Select(p => p.Contains('(') ? p[..p.IndexOf('(')] : p).ToHashSet(StringComparer.Ordinal);
        var res = new List<(string, string)>();
        foreach (var rm in report["fallback"]?["removals"] as JsonArray ?? new JsonArray())
        {
            var m = Regex.Match(rm!["xpath"]?.ToString() ?? "", @"^/api/package\[@name='(?<p>[^']+)'\]/(?:class|interface)\[@name='(?<c>[^']+)'\]$");
            if (!m.Success) continue;
            var t = m.Groups["p"].Value + "." + m.Groups["c"].Value;
            // a type of the census: some member path starts with "<type>."
            if (measured.Any(p => p.StartsWith(t + ".", StringComparison.Ordinal))) res.Add((t, rm["error"]?.ToString() ?? ""));
        }
        return res.DistinctBy(x => x.Item1).OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
    }

    /// <summary>NB2024: JavaAdditions on a declaration whose binding NativeBinding does not generate (the declared library
    /// is served by Microsoft's binding package) or generates together with other declarations (they share bundled
    /// modules).</summary>
    internal static string AdditionsRefusal(MavenDeclaration d, string why, IReadOnlyList<string>? group = null) => why == "group"
        ? $"{d.Id} ({d.Coordinate}): JavaAdditions ({d.JavaAdditions?.Declared}) cannot be used here: {string.Join(", ", group ?? new List<string>())} share bundled modules and are generated into one binding, " +
          "which NativeBinding does not combine with JavaAdditions. Move the additions to a declaration that shares no bundled module with another one, or remove them"
        : $"{d.Id} ({d.Coordinate}): JavaAdditions ({d.JavaAdditions?.Declared}) cannot be used here: Microsoft publishes a binding package for this library, so NativeBinding references that package and generates no binding to compile the additions into. " +
          "Set MicrosoftPackage=\"false\" on the item to generate a binding of the declared version (the additions are compiled into it), or remove JavaAdditions";

    /// <summary>NB2021 (javac rejects the JavaAdditions: each error with the file as the developer knows it, its line and
    /// javac's message) or NB2022 (a class of the JavaAdditions has the name of a class of the closure or of a generated
    /// facade), from a failed generation's report; null for any other failure.</summary>
    internal static (string code, string text)? AdditionsFailure(MavenDeclaration d, JsonNode? report)
    {
        var status = report?["status"]?.ToString();
        var errs = (report?["additions"]?["errors"] as JsonArray ?? new JsonArray()).Select(x => x!.ToString()).ToList();
        string List() => string.Join(" | ", errs.Take(5)) + (errs.Count > 5 ? $" (and {errs.Count - 5} more)" : "");
        if (status == AndroidBinding.AdditionsCompileError)
            return ("NB2021", $"{d.Id} ({d.Coordinate}): javac rejected the JavaAdditions ({d.JavaAdditions?.Declared}): {List()}.");
        if (status == AndroidBinding.AdditionsCollision)
            return ("NB2022", $"{d.Id} ({d.Coordinate}): the JavaAdditions ({d.JavaAdditions?.Declared}) declare classes that already exist: {List()}. Two classes with one name cannot be in one app; rename the class (its package is the developer's choice).");
        return null;
    }

    /// <summary>NB2023: one warning per class or member of the JavaAdditions that the binding leaves out (the binder or the
    /// compile fallback removed it, or it is bound but not usable), with the reason; capped.</summary>
    internal static List<string> AdditionsWarnings(MavenDeclaration d, string report)
    {
        var res = new List<string>();
        if (d.JavaAdditions == null || !File.Exists(report)) return res;
        var r = JsonNode.Parse(File.ReadAllText(report))!.AsObject();
        var missing = (r["declarations"] as JsonArray ?? new JsonArray())
            .Where(x => x?["additions"]?.GetValue<bool>() == true && x["status"]?.ToString() is "dropped" or "skipped" or "notUsable")
            .Select(x => (path: x!["path"]!.ToString(), status: x["status"]!.ToString(), why: x["reason"]?.ToString() ?? "no reason recorded")).ToList();
        foreach (var t in (r["additions"]?["removedTypes"] as JsonArray ?? new JsonArray()).Select(x => x!.ToString()))
            res.Add($"{d.Id}: the class {t} of the JavaAdditions ({d.JavaAdditions.Declared}) is not in the binding: the compile fallback removed it (see {report})");
        const int max = 20;
        foreach (var m in missing.Take(max))
            res.Add($"{d.Id}: {m.path} of the JavaAdditions ({d.JavaAdditions.Declared}) is {(m.status == "notUsable" ? "bound but not usable" : "not bound")}: {m.why}. Report: {report}");
        if (missing.Count > max) res.Add($"{d.Id}: {missing.Count - max} more members of the JavaAdditions are not bound (each with its reason in {report})");
        return res;
    }

    static string? AdditionsSummary(MavenDeclaration d, string report)
    {
        if (d.JavaAdditions == null || !File.Exists(report)) return null;
        var a = JsonNode.Parse(File.ReadAllText(report))?["additions"];
        if (a == null) return null;
        int N(string k) => a["members"]?[k]?.GetValue<int>() ?? 0;
        return $"NativeBinding: {d.Id}: JavaAdditions {d.JavaAdditions.Declared} ({(a["classes"] as JsonArray)?.Count ?? 0} class(es), {(a["files"] as JsonArray)?.Count ?? 0} file(s)): " +
               $"{N("emitted")} of {N("total")} members usable, {N("dropped") + N("skippedByRule") + N("notUsable")} not (not counted in the library's numbers)";
    }

    static string Summary(MavenDeclaration d, string report)
    {
        if (!File.Exists(report)) return $"NativeBinding: {d.Id}: no report.json";
        var m = JsonNode.Parse(File.ReadAllText(report))?["members"];
        int N(string k) => m?[k]?.GetValue<int>() ?? 0;
        return $"NativeBinding: {d.Id}: {N("emitted")} of {N("total")} members usable ({N("emittedThroughFacade")} through the companion facade, {N("emittedThroughSyntheticFacade")} @JvmSynthetic through the synthetic facade, " +
               $"{N("emittedThroughCoroutineFacade")} through Async/AsAsyncEnumerable, {N("emittedWithShortenedForms")} with Kotlin default arguments also in {N("shortenedFormOverloads")} shortened forms, {N("emittedWithoutShortenedForms")} only with the full parameter list), " +
               $"{N("notUsable")} bound but not usable (suspend/Flow without a facade), {N("dropped") + N("skippedByRule")} not bound. Report with the reason for each: {report}";
    }

    /// <summary>One message per binding: what the bundled archives bring into the app besides classes (report.json,
    /// "bundledContents").</summary>
    static string? BundledSummary(MavenDeclaration d, string report)
    {
        if (!File.Exists(report)) return null;
        var b = JsonNode.Parse(File.ReadAllText(report))?["bundledContents"] as JsonObject;
        if (b == null) return null;
        List<string> L(string k) => (b[k] as JsonArray ?? new JsonArray()).Select(x => x!.ToString()).ToList();
        var perms = L("permissions"); var comps = L("components"); var natives = L("nativeLibraries"); var rules = L("consumerRules"); var flagged = L("consumerRuleFileOptions");
        string Few(List<string> l) => l.Count == 0 ? "none" : string.Join(", ", l.Take(8)) + (l.Count > 8 ? $", … ({l.Count})" : "");
        return $"NativeBinding: {d.Id}: the bundled archives bring into the app: permissions: {Few(perms)}; components: {Few(comps)}; native libraries: {Few(natives)}; " +
               $"consumer R8/ProGuard rule files: {Few(rules)}" + (flagged.Count > 0 ? $"; rule options removed from the bundled copies: {Few(flagged)}" : "");
    }

    /// <summary>
    /// Java modules (group:artifact -> what provides them) the app gets other than through NuGet packages, for NB2003:
    /// <paramref name="androidLibraries"/> ("group:artifact|what" lines: AndroidMavenLibrary items and AndroidLibrary items
    /// with JavaArtifact metadata), and <paramref name="referencedStateDirs"/> (';'-separated nativebinding state
    /// directories of referenced projects: the modules their bindings bundle, from their plan.json files).
    /// </summary>
    internal static List<(string ga, string what)> OtherProviders(string? androidLibraries, string? referencedStateDirs, IReadOnlySet<string> ownIds)
    {
        var res = new List<(string, string)>();
        foreach (var line in (androidLibraries ?? "").Split(new[] { '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|', 2);
            var ga = string.Join(':', p[0].Split(':').Take(2));
            if (ga.Count(c => c == ':') == 1) res.Add((ga, p.Length > 1 && p[1].Length > 0 ? p[1] : "an AndroidLibrary/AndroidMavenLibrary item of the app"));
        }
        foreach (var dir in (referencedStateDirs ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var plan in Directory.GetFiles(dir, "plan.json", SearchOption.AllDirectories).Where(f => f.Replace('\\', '/').Contains("/nativebinding/", StringComparison.Ordinal)).OrderBy(x => x, StringComparer.Ordinal))
            {
                JsonObject pj;
                try { pj = JsonNode.Parse(File.ReadAllText(plan))!.AsObject(); } catch (Exception) { continue; }
                if (pj["mode"]?.ToString() != "generate") continue;
                var id = pj["id"]?.ToString() ?? "?";
                foreach (var m in pj["modules"]!.AsArray().Where(m => m!["kind"]?.ToString() is "bundle" or "declared"))
                    res.Add((string.Join(':', m!["coordinate"]!.ToString().Split(':').Take(2)), $"the binding {id}.Binding of a referenced project (its state {dir.TrimEnd('/', '\\')})"));
            }
        }
        return res;
    }

    static void CopyDir(string src, string dst)
    {
        if (!Directory.Exists(src)) return;
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
