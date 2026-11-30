using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NativeBinding.Tool.Android;

/// <summary>One <c>NativeBindingMavenDependency</c> item ("group:artifact|version|repository|id|exclude|microsoftPackage").
/// <see cref="UseMicrosoftPackage"/> false (item metadata <c>MicrosoftPackage="false"</c>): a binding of the declared
/// version is generated even when Microsoft publishes a binding package for the library.</summary>
public sealed record MavenDeclaration(string Group, string Artifact, string Version, IReadOnlyList<MavenRepository> Repositories,
    string Id, IReadOnlyList<string> Excludes, bool UseMicrosoftPackage = true)
{
    public string GA => $"{Group}:{Artifact}";
    public string Coordinate => $"{Group}:{Artifact}:{Version}";

    /// <summary>`JavaAdditions` item metadata (part 7 of --declare): the developer's Java sources, compiled by nbtool with
    /// javac -proc:none against the declaration's closure and bound into the same binding (docs/design-notes.md, "User
    /// additions"). Not part of the plan (the closure does not depend on it) or of the lock file; part of the binding's
    /// cache key. Null when not set.</summary>
    public Integration.AdditionsSource? JavaAdditions { get; init; }

    static readonly Regex Part = new(@"^[A-Za-z0-9_.\-]+$");
    static readonly Regex Identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$");
    static readonly Regex Exact = new(@"^[0-9][A-Za-z0-9_.\-+]*$");

    /// <summary>artifact id split on non-alphanumerics, parts capitalised: mixpanel-android -> MixpanelAndroid.</summary>
    public static string DeriveId(string artifact)
    {
        var id = string.Concat(Regex.Split(artifact, "[^A-Za-z0-9]+").Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return id.Length > 0 && char.IsDigit(id[0]) ? "Lib" + id : id;
    }

    public static MavenDeclaration? Parse(string raw, string projectDir, out string? error)
    {
        error = null;
        var parts = raw.Split('|');
        string P(int i) => i < parts.Length ? parts[i].Trim() : "";
        var include = P(0); var version = P(1); var repository = P(2); var id = P(3); var msp = P(5); var additions = P(6);
        var excludes = P(4).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var ga = include.Split(':');
        if (ga.Length != 2 || !Part.IsMatch(ga[0]) || !Part.IsMatch(ga[1]))
        { error = $"'{include}': Include must be group:artifact (for example com.squareup.okhttp3:okhttp)"; return null; }
        if (version.Length == 0) { error = $"'{include}': Version is required (an exact version such as 5.5.1)"; return null; }
        if (MavenVersion.IsRange(version) || !Exact.IsMatch(version) || version.Contains("SNAPSHOT", StringComparison.OrdinalIgnoreCase))
        { error = $"'{include}': Version '{version}' is not an exact release version; ranges and snapshots are not supported"; return null; }
        foreach (var e in excludes)
            if (e.Split(':').Length != 2) { error = $"'{include}': Exclude '{e}' must be group:artifact (either part may be *)"; return null; }
        if (msp.Length > 0 && !msp.Equals("true", StringComparison.OrdinalIgnoreCase) && !msp.Equals("false", StringComparison.OrdinalIgnoreCase))
        { error = $"'{include}': MicrosoftPackage '{msp}' must be true or false"; return null; }
        List<MavenRepository> repos;
        try { repos = repository.Length == 0 ? MavenRepository.Defaults.ToList() : repository.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(r => MavenRepository.Parse(r, projectDir)).ToList(); }
        catch (ArgumentException ex) { error = $"'{include}': {ex.Message}"; return null; }
        if (id.Length == 0) id = DeriveId(ga[1]);
        if (!Identifier.IsMatch(id)) { error = $"'{include}': Id '{id}' is not a valid C# identifier; set the Id metadata"; return null; }
        Integration.AdditionsSource? add = null;
        if (additions.Length > 0)
        {
            add = Integration.AdditionsSource.Read(additions, projectDir, ".java", "JavaAdditions", out var aerr);
            if (add == null) { error = $"'{include}': {aerr}"; return null; }
        }
        return new MavenDeclaration(ga[0], ga[1], version, repos, id, excludes, !msp.Equals("false", StringComparison.OrdinalIgnoreCase)) { JavaAdditions = add };
    }
}

/// <summary>The pinned Maven -> Microsoft NuGet package snapshot (scripts/update_android_packages.py).</summary>
public sealed class PackageSnapshot
{
    public sealed record Entry(string NuGet, string Version, string? Java, IReadOnlyDictionary<string, string> Deps);
    public required IReadOnlyDictionary<string, Entry> Packages { get; init; }
    public required string Source { get; init; }
    public required string Hash { get; init; }

    static PackageSnapshot? embedded;

    public static PackageSnapshot Embedded()
    {
        if (embedded != null) return embedded;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("microsoft-packages.json")!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return embedded = Parse(ms.ToArray());
    }

    public static PackageSnapshot Parse(byte[] json)
    {
        var doc = JsonNode.Parse(json)!.AsObject();
        var d = new SortedDictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var (k, v) in doc["packages"]!.AsObject())
            d[k] = new Entry(v!["nuget"]!.ToString(), v["version"]!.ToString(), v["java"]?.ToString(),
                (v["deps"] as JsonObject)?.ToDictionary(x => x.Key, x => x.Value!.ToString(), StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, string>());
        return new PackageSnapshot { Packages = d, Source = doc["source"]?.ToString() ?? "", Hash = Convert.ToHexString(SHA256.HashData(json)).ToLowerInvariant() };
    }
}

/// <summary>A module of the closure and what satisfies it.</summary>
public sealed class PlanModule
{
    public required string Coordinate;              // g:a:v (resolved)
    public required string Kind;                    // "declared", "nuget", "bundle"
    public string? NuGet, NuGetVersion, JavaVersion, Relation, Note;
    public string? Repo;
    public List<string> Files = new();
    public bool Bind;
    public List<string> Requested = new();
}

/// <summary>
/// How one declaration becomes a build: the PackageReferences the app gets (decided at restore time from the closure
/// and the pinned snapshot only) and the artifacts that are bundled into the generated binding. Deterministic: the
/// closure of immutable Maven releases (version ranges are resolved against the cached maven-metadata.xml) and the
/// snapshot compiled into nbtool are the only inputs.
/// </summary>
public sealed class AndroidPlan
{
    public required MavenDeclaration Declaration;
    /// <summary>"microsoft-package": the declared library has a Microsoft binding package; nothing is generated.
    /// "generate": a binding is generated for the bundled modules.</summary>
    public required string Mode;
    public required List<PlanModule> Modules;
    public required List<(string module, string why)> Unresolved;
    public required List<string> Errors;
    public required List<string> Redirects;         // "g:a:v -> g:a:v"
    public required string SnapshotHash;

    /// <summary>Every file the plan was made from (POMs, Gradle module files) and every artifact it binds, bundles or
    /// measures (downloaded at plan time): "group:artifact:version/file" -> repository and SHA-256. Part of plan.json, so
    /// part of the binding's cache key; what the lock file records (remote files) and what every file is compared with
    /// when it is used (<see cref="PlanFiles"/>).</summary>
    public SortedDictionary<string, FileRecord> Files = new(StringComparer.Ordinal);

    /// <summary>Modules the app gets from a Microsoft package that binds another version than the closure asks for
    /// (<see cref="Substitution"/>); the older ones are build warnings (NB2013).</summary>
    public List<Substitution> Substitutions = new();

    /// <summary>The packages the app references (computed by <see cref="ComputeReferences"/>).</summary>
    public List<(string id, string version)> PackageReferences = new();

    /// <summary>
    /// The Microsoft packages of the plan's modules. When the declared library has a Microsoft package, only that package
    /// (its own NuGet dependencies bring the rest) and the aligned -ktx companions. A reference is raised to the version another referenced package depends
    /// on (from the nuspecs recorded in the snapshot): a lower direct reference fails restore with NU1605 (measured:
    /// AppCompat 1.8.0 needs Emoji2 1.6.0.3).
    /// </summary>
    public void ComputeReferences(PackageSnapshot snap)
    {
        var refs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in Modules.Where(m => m.NuGet != null && m.Kind != "bundle" && m.Note?.StartsWith("not referenced", StringComparison.Ordinal) != true)
                     .Where(m => Mode != "microsoft-package" || m.Note?.StartsWith("the declared library", StringComparison.Ordinal) == true
                                 || m.Note?.StartsWith("aligned:", StringComparison.Ordinal) == true))
            refs[m.NuGet!] = refs.TryGetValue(m.NuGet!, out var v) ? MaxNuGet(v, m.NuGetVersion!) : m.NuGetVersion!;
        var deps = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in snap.Packages.Values) deps[e.NuGet] = e.Deps;
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var (id, _) in refs.ToList())
                foreach (var (dep, min) in deps.GetValueOrDefault(id) ?? new Dictionary<string, string>())
                {
                    var key = refs.Keys.FirstOrDefault(k => string.Equals(k, dep, StringComparison.OrdinalIgnoreCase));
                    if (key != null && MavenVersion.Compare(refs[key], min) < 0) { refs[key] = min; changed = true; }
                }
        }
        PackageReferences = refs.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>
    /// Microsoft binds some Kotlin Multiplatform modules twice, as an -android and a -jvm package of the same Java classes,
    /// and its packages depend on either (measured: Square.OkHttp3 -> Square.OkHttp3.Android, Square.OkHttp3.LoggingInterceptor
    /// -> Square.OkHttp3.JVM; an app with both fails with XA4215 "Java type okhttp3.Authenticator generated by more than one
    /// managed type"). When the packages of a plan would bring both variants, the module whose package brings the -jvm
    /// variant is bundled instead (bound against the -android package), and the reason is recorded on the module.
    /// </summary>
    public void ResolveVariantConflicts(PackageSnapshot snap)
    {
        var gaOf = snap.Packages.GroupBy(kv => kv.Value.NuGet, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList(), StringComparer.OrdinalIgnoreCase);
        var deps = snap.Packages.Values.GroupBy(e => e.NuGet, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Deps, StringComparer.OrdinalIgnoreCase);
        HashSet<string> Closure(string id)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var todo = new Stack<string>(new[] { id });
            while (todo.Count > 0)
            {
                var x = todo.Pop();
                if (!seen.Add(x)) continue;
                foreach (var d in deps.GetValueOrDefault(x)?.Keys ?? Enumerable.Empty<string>()) todo.Push(d);
            }
            return seen;
        }
        for (int guard = 0; guard < 20; guard++)
        {
            var direct = Modules.Where(m => m.NuGet != null && m.Kind == "nuget" && m.Note?.StartsWith("not referenced", StringComparison.Ordinal) != true).ToList();
            var closures = direct.ToDictionary(m => m, m => Closure(m.NuGet!));
            var gas = closures.Values.SelectMany(c => c).SelectMany(id => gaOf.GetValueOrDefault(id) ?? new List<string>()).ToHashSet(StringComparer.Ordinal);
            var conflicts = gas.Where(g => g.EndsWith("-jvm", StringComparison.Ordinal) && gas.Contains(g[..^4] + "-android")).OrderBy(g => g, StringComparer.Ordinal).ToList();
            if (conflicts.Count == 0) return;
            var changed = false;
            foreach (var jvmGa in conflicts)
            {
                var jvmId = snap.Packages[jvmGa].NuGet;
                var androidId = snap.Packages[jvmGa[..^4] + "-android"].NuGet;
                // not two bindings of the same classes when one package depends on the other: Microsoft maps some -android
                // modules to the root package, which depends on the -jvm one (measured: androidx.window:window-core-android
                // -> Xamarin.AndroidX.Window.WindowCore -> Xamarin.AndroidX.Window.WindowCore.Jvm)
                if (string.Equals(jvmId, androidId, StringComparison.OrdinalIgnoreCase) || Closure(androidId).Contains(jvmId) || Closure(jvmId).Contains(androidId))
                    continue;
                var viaJvm = closures.Where(kv => kv.Value.Contains(jvmId)).Select(kv => kv.Key).ToList();
                var viaAndroid = closures.Where(kv => kv.Value.Contains(androidId)).Select(kv => kv.Key).ToList();
                // the variant fewer references bring loses (a tie keeps -android, the variant an Android app is built for)
                var (losers, loserId, winnerId) = viaJvm.Count <= viaAndroid.Count ? (viaJvm, jvmId, androidId) : (viaAndroid, androidId, jvmId);
                foreach (var m in losers.Where(m => m.Kind == "nuget"))
                {
                    if (string.Equals(m.NuGet, loserId, StringComparison.OrdinalIgnoreCase))
                        m.Note = $"not referenced directly: {loserId} binds the same Java classes as {winnerId}, which more of the referenced packages bring (XA4215 otherwise)";
                    else
                    {
                        m.Note = $"bundled instead of {m.NuGet} {m.NuGetVersion}: that package depends on {loserId}, while the app gets {winnerId}, which binds the same Java classes (XA4215 otherwise)";
                        m.Kind = "bundle"; m.Bind = true; m.NuGet = null; m.NuGetVersion = null;
                    }
                    changed = true;
                }
            }
            if (!changed) return;
        }
    }

    static string MaxNuGet(string a, string b) => MavenVersion.Compare(a, b) >= 0 ? a : b;

    public IEnumerable<PlanModule> Bundled => Modules.Where(m => m.Kind == "bundle" || (m.Kind == "declared" && Mode == "generate"));

    /// <summary>Groups of the declared modules (a module of one of these groups is part of the library's API).</summary>
    public List<string> DeclaredGroups = new();

    public static AndroidPlan Create(MavenDeclaration d, IMavenSource src, PackageSnapshot snap) => Create(new[] { d }, src, snap);

    /// <summary>The declaration a group of declarations is generated as: Ids joined with '_', the repositories of all of
    /// them, the union of their exclusions.</summary>
    public static MavenDeclaration GroupDeclaration(IReadOnlyList<MavenDeclaration> ds) => ds[0] with
    {
        Id = string.Join("_", ds.Select(d => d.Id)),
        // a group with JavaAdditions is refused before it is generated (NB2024); the group itself never carries them
        JavaAdditions = null,
        Repositories = ds.SelectMany(d => d.Repositories).DistinctBy(r => r.Id).ToList(),
        Excludes = ds.SelectMany(d => d.Excludes).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList(),
    };

    /// <summary>
    /// The plan of one declaration, or of several declarations that share bundled modules (they are generated into one
    /// binding, so that a bundled module is bound and packed once; Coil's coil and coil-network-okhttp share coil-core).
    /// </summary>
    public static AndroidPlan Create(IReadOnlyList<MavenDeclaration> ds, IMavenSource src, PackageSnapshot snap)
    {
        var resolver = new ClosureResolver(src);
        // a declaration's Exclude applies on every path from it, during the walk (the subtree only the excluded module
        // brings goes with it), as Gradle's exclude on a dependency declaration
        var closure = resolver.Resolve(ds.Select(d => d.Coordinate).ToList(),
            ds.ToDictionary(d => d.Coordinate, d => (IReadOnlyList<string>)d.Excludes, StringComparer.Ordinal));
        var errors = closure.Nodes.Where(n => n.Info.Error != null).Select(n => $"{n.Coordinate}: {n.Info.Error}").Concat(closure.Errors).ToList();
        var redirects = closure.Nodes.Where(n => n.Info.Redirect != null).Select(n => $"{n.Coordinate} -> {n.Info.Redirect}").ToList();
        var nodes = closure.Nodes.Where(n => n.Info.Redirect == null && n.Info.Error == null).ToList();
        // declared module -> the module that carries it (its Kotlin Multiplatform target, or itself)
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var d in ds)
            roots[d.GA] = closure.Nodes.FirstOrDefault(n => n.GA == d.GA)?.Info.Redirect is { } r ? string.Join(':', r.Split(':').Take(2)) : d.GA;
        // the declared library has a Microsoft package (the root itself or its Kotlin Multiplatform target is mapped)
        var ms = ds.Select(d => snap.Packages.GetValueOrDefault(d.GA) ?? snap.Packages.GetValueOrDefault(roots[d.GA])).ToList();
        var mode = ds.Count == 1 && ms[0] != null && ds[0].UseMicrosoftPackage ? "microsoft-package" : "generate";
        var msRoot = ms[0];
        var modules = new List<PlanModule>();
        foreach (var n in nodes)
        {
            var pm = new PlanModule { Coordinate = n.Coordinate, Kind = "bundle", Repo = n.Info.Repo?.Id, Files = n.Info.Files.ToList(), Requested = n.Requested };
            var isRoot = roots.ContainsKey(n.GA) || roots.ContainsValue(n.GA);
            snap.Packages.TryGetValue(n.GA, out var e);
            // a Kotlin Multiplatform module reached through its Android variant (paging-common -> paging-common-android)
            // that Microsoft maps only under the root name: the root's package binds the variant's classes (measured on
            // Intercom: paging-common-android was bundled while Xamarin.AndroidX.Paging.Runtime brought
            // Xamarin.AndroidX.Paging.Common, two copies of androidx.paging)
            if (e == null && n.GA.EndsWith("-android", StringComparison.Ordinal) && snap.Packages.TryGetValue(n.GA[..^"-android".Length], out var rootPkg))
                e = rootPkg;
            if (isRoot && mode == "microsoft-package")
            {
                pm.Kind = "nuget"; pm.NuGet = msRoot!.NuGet; pm.NuGetVersion = msRoot.Version; pm.JavaVersion = msRoot.Java;
                pm.Relation = msRoot.Java == null ? "unknown" : MavenVersion.Relation(msRoot.Java, n.Info.Version);
                pm.Note = "the declared library: Microsoft publishes a binding package for it, so it is referenced and nothing is generated";
            }
            else if (isRoot) { pm.Kind = "declared"; pm.Bind = true; }
            else if (e != null)
            {
                pm.Kind = "nuget"; pm.NuGet = e.NuGet; pm.NuGetVersion = e.Version; pm.JavaVersion = e.Java;
                pm.Relation = e.Java == null ? "unknown" : MavenVersion.Relation(e.Java, n.Info.Version);
                // a direct reference older than what another Microsoft package needs makes NuGet fail with NU1605
                // (measured: ListenableFuture 1.0.x vs Guava's 9999.0.0); the module is left to the packages that need it
                if (pm.Relation.StartsWith("older", StringComparison.Ordinal) && mode == "generate" && pm.Relation.EndsWith("-major", StringComparison.Ordinal))
                    pm.Note = $"not referenced directly: the Microsoft package binds {e.Java}, older in the major version than the {n.Info.Version} asked for";
            }
            else
            {
                // bundled: modules of the declared group are bound (their API is the library's API); others are bound too,
                // because the declared modules' public signatures use their types and nobody else binds them
                pm.Bind = true;
            }
            modules.Add(pm);
        }
        // A module the app gets as a Microsoft package binding a newer version may have absorbed one of its dependencies
        // (kotlin-parcelize-runtime 2.2.0 depends on kotlin-android-extensions-runtime; 2.2.21 and later carry its
        // kotlinx.android.parcel classes themselves and depend on it no more; measured on StreamChat: XA4215
        // "kotlinx.android.parcel.Parcelize generated by ... Xamarin.Kotlin.Parcelize.Runtime" and
        // "... Xamarin.Kotlin.Android.Extensions.Runtime.Library"). A dependency that the bound version no longer has, and
        // that nothing else in the closure asks for, is left out.
        foreach (var (n, pm) in nodes.Select(n => (n, modules.FirstOrDefault(m => m.Coordinate == n.Coordinate && m.Kind == "nuget"))).Where(x => x.Item2 != null).ToList())
        {
            if (pm!.JavaVersion == null || pm.JavaVersion == n.Info.Version) continue;
            var bound = resolver.Module(n.Info.Group, n.Info.Artifact, pm.JavaVersion);
            if (bound.Error != null || bound.Redirect != null) continue;
            var still = bound.Deps.Select(x => $"{x.Group}:{x.Artifact}").ToHashSet(StringComparer.Ordinal);
            foreach (var dep in n.Info.Deps.Select(x => $"{x.Group}:{x.Artifact}").Distinct().Where(g => !still.Contains(g)))
            {
                var dm = modules.FirstOrDefault(m => string.Join(':', m.Coordinate.Split(':').Take(2)) == dep);
                if (dm == null || dm.Kind is "declared" || roots.ContainsValue(dep)) continue;
                var requesters = dm.Requested.Select(r => r[(r.IndexOf(" <- ", StringComparison.Ordinal) + 4)..]).Select(r => string.Join(':', r.Split(':').Take(2))).ToList();
                if (requesters.Count == 0 || requesters.Any(r => r != n.GA)) continue;
                dm.Note = $"not referenced: {n.GA}:{pm.JavaVersion}, the version {pm.NuGet} binds, no longer depends on it (Gradle would not bring it with that version either; kotlin-android-extensions-runtime: its classes moved into kotlin-parcelize-runtime, two bindings of them fail with XA4215)";
                if (dm.Kind == "bundle") { dm.Kind = "omitted"; dm.Bind = false; }
            }
        }
        // Gradle aligns modules that a module constrains (androidx.fragment:fragment 1.9 constrains fragment-ktx to 1.9,
        // whose classes moved into fragment): the app may get the constrained module from another package at an old
        // version (MAUI references Xamarin.AndroidX.Fragment.Ktx), which then duplicates classes at d8 time (measured on
        // Auth0: "Type androidx.fragment.app.FragmentViewModelLazyKt$activityViewModels$1 is defined multiple times").
        // The Microsoft package of every constrained module is therefore referenced too, also when the declared library
        // itself is a Microsoft package (measured on Google Maps: Xamarin.GooglePlayServices.Maps brings Fragment 1.9 while
        // MAUI brings an older Fragment.Ktx, the same d8 error).
        {
            var present = modules.Select(m => string.Join(':', m.Coordinate.Split(':').Take(2))).ToHashSet(StringComparer.Ordinal);
            foreach (var (n, pm) in nodes.Select(n => (n, modules.FirstOrDefault(m => m.Coordinate == n.Coordinate && m.Kind == "nuget"))).Where(x => x.Item2 != null).ToList())
                // the constraints of the version the Microsoft package binds (it is the one the app gets)
                foreach (var c in (pm!.JavaVersion != null && pm.JavaVersion != n.Info.Version ? resolver.Module(n.Info.Group, n.Info.Artifact, pm.JavaVersion) : n.Info).Constraints)
                {
                    var ga = $"{c.Group}:{c.Artifact}";
                    // only the -ktx companions: their classes moved into the main artifact (fragment-ktx -> fragment), the
                    // case that duplicates classes; other constrained modules (Compose, …) are not pulled into the app
                    if (!c.Artifact.EndsWith("-ktx", StringComparison.Ordinal)) continue;
                    if (present.Contains(ga) || !snap.Packages.TryGetValue(ga, out var ce)) continue;
                    present.Add(ga);
                    modules.Add(new PlanModule
                    {
                        Coordinate = $"{ga}:{c.Version}", Kind = "nuget", NuGet = ce.NuGet, NuGetVersion = ce.Version, JavaVersion = ce.Java,
                        Relation = ce.Java == null || c.Version == null ? "unknown" : MavenVersion.Relation(ce.Java, c.Version),
                        Note = $"aligned: {n.Coordinate} constrains {ga} (not in the closure; referenced so that an older copy in the app is upgraded)",
                        Requested = new List<string> { $"{c.Version} <- {n.Coordinate} (constraint)" },
                    });
                }
        }
        var decl = ds.Count == 1 ? ds[0] : GroupDeclaration(ds);
        var plan = new AndroidPlan
        {
            Declaration = decl, Mode = mode, Modules = modules, Unresolved = closure.Unresolved, Errors = errors,
            Redirects = redirects, SnapshotHash = snap.Hash, DeclaredGroups = ds.Select(d => d.Group).Distinct().OrderBy(g => g, StringComparer.Ordinal).ToList(),
        };
        plan.ResolveVariantConflicts(snap);
        plan.ComputeReferences(snap);
        plan.Substitutions = Substitution.Of(plan);
        // the artifacts the binding step uses are downloaded now, so that their hashes are part of the plan (and of the
        // lock): the bundled ones, and in microsoft-package mode the declared module's (read for the member report)
        if (src.HasFiles)
        {
            var repoOf = ds.SelectMany(d => d.Repositories).DistinctBy(r => r.Id).ToDictionary(r => r.Id, StringComparer.Ordinal);
            foreach (var m in plan.UsedFiles().Select(x => x.module).Distinct().Where(m => m.Repo != null && repoOf.ContainsKey(m.Repo)))
            {
                var p = m.Coordinate.Split(':');
                foreach (var f in m.Files.Where(IsArchive))
                    src.GetFile(repoOf[m.Repo!], MavenRepository.FileRel(p[0], p[1], p[2], f));
            }
        }
        foreach (var (k, v) in src.Files) plan.Files[k] = v;
        return plan;
    }

    public static bool IsArchive(string f) => f.EndsWith(".aar", StringComparison.Ordinal) || f.EndsWith(".jar", StringComparison.Ordinal);

    /// <summary>The archives the binding step reads: every .aar/.jar of the bundled modules, and in microsoft-package mode
    /// those of the declared module (its member report).</summary>
    public IEnumerable<(PlanModule module, string file)> UsedFiles()
    {
        var mods = Mode == "microsoft-package"
            ? Modules.Where(m => m.Note?.StartsWith("the declared library", StringComparison.Ordinal) == true)
            : Bundled;
        foreach (var m in mods)
            foreach (var f in m.Files.Where(IsArchive))
                yield return (m, f);
    }

    public JsonObject ToJson()
    {
        var mods = new JsonArray();
        foreach (var m in Modules)
        {
            var o = new JsonObject { ["coordinate"] = m.Coordinate, ["kind"] = m.Kind };
            if (m.NuGet != null) { o["nuget"] = m.NuGet; o["nugetVersion"] = m.NuGetVersion; o["javaVersion"] = m.JavaVersion; o["relation"] = m.Relation; }
            if (m.Note != null) o["note"] = m.Note;
            if (m.Repo != null) o["repository"] = m.Repo;
            if (m.Files.Count > 0) o["files"] = new JsonArray(m.Files.Select(f => (JsonNode)f).ToArray());
            o["requested"] = new JsonArray(m.Requested.Select(f => (JsonNode)f).ToArray());
            mods.Add(o);
        }
        return new JsonObject
        {
            ["declaration"] = Declaration.Coordinate, ["id"] = Declaration.Id, ["mode"] = Mode,
            ["declaredGroups"] = new JsonArray(DeclaredGroups.Select(g => (JsonNode)g).ToArray()),
            ["repositories"] = new JsonArray(Declaration.Repositories.Select(r => (JsonNode)r.Identity).ToArray()),
            ["excludes"] = new JsonArray(Declaration.Excludes.Select(r => (JsonNode)r).ToArray()),
            ["microsoftPackage"] = Declaration.UseMicrosoftPackage,
            ["packageReferences"] = new JsonArray(PackageReferences.Select(p => (JsonNode)$"{p.id} {p.version}").ToArray()),
            ["modules"] = mods,
            ["redirects"] = new JsonArray(Redirects.Select(r => (JsonNode)r).ToArray()),
            ["unresolved"] = new JsonArray(Unresolved.Select(u => (JsonNode)$"{u.module}: {u.why}").ToArray()),
            ["errors"] = new JsonArray(Errors.Select(r => (JsonNode)r).ToArray()),
            ["snapshot"] = SnapshotHash,
            ["substitutions"] = new JsonArray(Substitutions.Select(x => (JsonNode)x.ToJson()).ToArray()),
            ["files"] = new JsonObject(Files.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.ToJson()))),
        };
    }

    public static string Text(JsonObject o) => o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
}

/// <summary>
/// A module the app gets from a Microsoft binding package that binds another version than the dependency closure asks
/// for. Gradle would give the app the version the closure selects; with the Microsoft package the app runs the package's
/// version. Older is a build warning (NB2013): for the declared library with how to get the declared version
/// (<c>MicrosoftPackage="false"</c> generates a binding of it, or declare the version the package binds); for a
/// dependency with the package and both versions (the pinned snapshot has one version per module, so a newer one can
/// only come from a PackageReference of the app). Newer and unknown are recorded, not warned about.
/// </summary>
public sealed record Substitution(string Module, string Wanted, string NuGet, string NuGetVersion, string? Binds, string Relation, bool Declared, bool ReferencedDirectly)
{
    public bool Older => Relation.StartsWith("older", StringComparison.Ordinal);

    public JsonObject ToJson() => new()
    {
        ["module"] = Module, ["wanted"] = Wanted, ["nuget"] = NuGet, ["nugetVersion"] = NuGetVersion, ["binds"] = Binds, ["relation"] = Relation,
        ["declared"] = Declared, ["referencedDirectly"] = ReferencedDirectly,
    };

    public static Substitution FromJson(JsonNode n) => new(n["module"]!.ToString(), n["wanted"]!.ToString(), n["nuget"]!.ToString(), n["nugetVersion"]!.ToString(),
        n["binds"]?.ToString(), n["relation"]!.ToString(), n["declared"]!.GetValue<bool>(), n["referencedDirectly"]!.GetValue<bool>());

    /// <summary>The substitutions of a plan, in module order. In microsoft-package mode only the declared library's (the
    /// package's own NuGet dependencies decide the rest, not the closure).</summary>
    public static List<Substitution> Of(AndroidPlan plan)
    {
        var res = new List<Substitution>();
        foreach (var m in plan.Modules.Where(m => m.Kind == "nuget" && m.NuGet != null && m.Relation != null && m.Relation != "same"))
        {
            var declared = m.Note?.StartsWith("the declared library", StringComparison.Ordinal) == true;
            if (m.Note?.StartsWith("aligned:", StringComparison.Ordinal) == true) continue;
            if (plan.Mode == "microsoft-package" && !declared) continue;
            res.Add(new Substitution(m.Coordinate, m.Coordinate.Split(':')[2], m.NuGet!, m.NuGetVersion!, m.JavaVersion, m.Relation!, declared,
                m.Note?.StartsWith("not referenced", StringComparison.Ordinal) != true));
        }
        return res;
    }

    /// <summary>The build warning of an older substitution; null for the others.</summary>
    public string? Warning(MavenDeclaration d)
    {
        if (!Older) return null;
        var ga = string.Join(':', Module.Split(':').Take(2));
        if (Declared)
            return $"{d.Id}: {d.Coordinate} is declared, but Microsoft's package {NuGet} {NuGetVersion} binds {ga}:{Binds}, which is older; the app gets {Binds}, not {Wanted}. " +
                   $"To get {Wanted}, set MicrosoftPackage=\"false\" on the item (a binding of {Wanted} is generated), or declare Version=\"{Binds}\" to make the difference explicit";
        return $"{d.Id}: the closure of {d.Coordinate} needs {ga}:{Wanted}, but the app gets it from Microsoft's package {NuGet} {NuGetVersion}, which binds the older {Binds}" +
               (ReferencedDirectly ? "" : " (not referenced directly: it differs in the major version, so it comes only through other packages)") +
               $"; code compiled against {Wanted} may fail at run time (NoSuchMethodError). The pinned package snapshot has no newer {NuGet}; a newer published version can be added as a PackageReference of the app";
    }
}
