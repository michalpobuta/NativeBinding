using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Android;

/// <summary>What one module version resolves to (from its .module file or its POM).</summary>
public sealed class ModuleInfo
{
    public required string Group, Artifact, Version;
    public MavenRepository? Repo;
    public string View = "pom";                     // "gradle-module" or "pom"
    public string? Variant;
    public string? Redirect;                        // g:a:v of an available-at target (Kotlin Multiplatform root)
    public string? Error;
    public string PomPackaging = "jar";
    public List<MavenDep> Deps = new();
    public List<MavenDep> Platforms = new();
    public List<MavenDep> Constraints = new();
    public List<string> Files = new();              // artifact file names relative to the version directory
    public List<string>? PomView;                   // the POM's dependencies when they differ from the Gradle view
    public string GA => $"{Group}:{Artifact}";
}

/// <summary>A resolved module of the closure.</summary>
public sealed class ClosureNode
{
    public required ModuleInfo Info;
    public required List<string> Requested;         // "spec <- requester", sorted
    public bool Conflict;
    public string GA => Info.GA;
    public string Coordinate => $"{Info.Group}:{Info.Artifact}:{Info.Version}";
}

public sealed class Closure
{
    public required List<string> Roots;
    public required List<ClosureNode> Nodes;        // sorted by group:artifact
    public required List<(string module, string why)> Unresolved;
    /// <summary>Resolution failures Gradle fails on too (conflicting strict versions, a rejected version selected).</summary>
    public List<string> Errors = new();
}

/// <summary>
/// The runtime closure of Maven coordinates as an Android Gradle build would resolve it, without Gradle (port of
/// reference/measurement/android/tools/resolve_closure.py, measured on 16 libraries):
/// Gradle module metadata when the POM says it was published with it, else the POM; variant selection
/// (<see cref="GradleModule.PickVariant"/>); available-at redirects; platforms and dependency constraints only constrain
/// versions; highest version wins except a <c>strictly</c> version; exclusions are inherited along the path; a
/// dependency without a version takes the version that other requests, constraints or platforms give, and is listed as
/// unresolved when nothing does. Fail closed: errors and unresolved requests are part of the result, never guessed.
/// </summary>
public sealed class ClosureResolver(IMavenSource src)
{
    readonly Dictionary<string, ModuleInfo> info = new(StringComparer.Ordinal);
    // per iteration: strict versions and rejected versions of the edges walked, resolution errors
    readonly Dictionary<string, List<(string spec, string by)>> strict = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<(string spec, string by)>> rejects = new(StringComparer.Ordinal);
    readonly List<(string, string)> unresolved = new();
    readonly List<string> errors = new();

    public ModuleInfo Module(string g, string a, string v)
    {
        var key = $"{g}:{a}:{v}";
        if (info.TryGetValue(key, out var cached)) return cached;
        var mi = new ModuleInfo { Group = g, Artifact = a, Version = v };
        info[key] = mi;
        try { Read(mi); }
        catch (LookupException e) { mi.Error = e.Message; }
        return mi;
    }

    /// <summary>A group/artifact/version that a downloaded metadata file names, checked before it is used.</summary>
    static string Named(JsonNode? n, string what, string module)
    {
        var s = n?.ToString();
        var p = what switch { "group" => MavenNames.Problem(s, "x", null), "artifact" => MavenNames.Problem("x", s, null), _ => MavenNames.Problem("x", "x", s) };
        if (p != null) throw new InvalidMetadataException($"the Gradle module metadata of {module} names a dependency with {p} (refused: it would become a cache path or a URL)");
        return s!;
    }

    void Read(ModuleInfo mi)
    {
        var (g, a, v) = (mi.Group, mi.Artifact, mi.Version);
        var key = $"{g}:{a}:{v}";
        var pom = Pom.Load(src, g, a, v);
        mi.Repo = pom.Repo;
        mi.PomPackaging = pom.Packaging;
        var pomDeps = pom.RuntimeDeps($"{g}:{a}:{v}");
        JsonObject? mod = null;
        if (pom.PublishedWithGradleMetadata)
        {
            var (_, t) = src.GetText(MavenRepository.RelPath(g, a, v, "module"));
            if (t != null) mod = JsonNode.Parse(t) as JsonObject;
        }
        if (mod != null)
        {
            mi.View = "gradle-module";
            var variant = GradleModule.PickVariant(mod, out var tie);
            if (tie != null) { mi.Error = tie; return; }
            if (variant == null) { mi.Error = "Gradle module metadata has no runtime library variant for androidJvm/jvm"; return; }
            mi.Variant = variant["name"]?.ToString();
            if (variant["available-at"] is JsonObject at)
            {
                mi.Redirect = $"{Named(at["group"], "group", key)}:{Named(at["module"], "artifact", key)}:{Named(at["version"], "version", key)}";
            }
            else
            {
                foreach (var d in variant["dependencies"]?.AsArray() ?? new JsonArray())
                {
                    var ver = d!["version"] as JsonObject;
                    var spec = ver?["strictly"]?.ToString() ?? ver?["requires"]?.ToString() ?? ver?["prefer"]?.ToString();
                    var ex = (d["excludes"]?.AsArray() ?? new JsonArray())
                        .Select(e => $"{e!["group"]?.ToString() ?? "*"}:{e["module"]?.ToString() ?? "*"}").OrderBy(x => x, StringComparer.Ordinal).ToList();
                    var cat = d["attributes"]?["org.gradle.category"]?.ToString();
                    var rejects = (ver?["rejects"] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new List<string>();
                    var dep = new MavenDep(Named(d["group"], "group", key), Named(d["module"], "artifact", key), spec, ex, ver?["strictly"] != null) { Rejects = rejects };
                    (cat is "platform" or "enforced-platform" ? mi.Platforms : mi.Deps).Add(dep);
                }
                foreach (var c in variant["dependencyConstraints"]?.AsArray() ?? new JsonArray())
                {
                    var ver = c!["version"] as JsonObject;
                    var spec = ver?["strictly"]?.ToString() ?? ver?["requires"]?.ToString() ?? ver?["prefer"]?.ToString();
                    var rejects = (ver?["rejects"] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new List<string>();
                    if (spec != null || rejects.Count > 0)
                        mi.Constraints.Add(new MavenDep(Named(c["group"], "group", key), Named(c["module"], "artifact", key), spec, Array.Empty<string>(), ver?["strictly"] != null) { Rejects = rejects });
                }
                foreach (var f in variant["files"]?.AsArray() ?? new JsonArray())
                {
                    var url = f!["url"]?.ToString();
                    var name = f["name"]?.ToString();
                    // the url is relative to the version directory: a plain file name, nothing else
                    if (!MavenNames.IsFileName(url) || (name != null && !MavenNames.IsFileName(name)))
                        throw new InvalidMetadataException($"the Gradle module metadata of {key} lists the file '{url}' (name '{name}'), which is not a plain file name (refused: it would become a cache path or a URL)");
                    mi.Files.Add(url!);
                }
            }
            var pv = pomDeps.Select(d => $"{d.Group}:{d.Artifact}:{d.Version}").OrderBy(x => x, StringComparer.Ordinal).ToList();
            var gv = mi.Deps.Select(d => $"{d.Group}:{d.Artifact}:{d.Version}").OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (mi.Redirect != null || !pv.SequenceEqual(gv)) mi.PomView = pv;
        }
        else
        {
            mi.Deps.AddRange(pomDeps);
            var ext = pom.Packaging switch { "aar" => "aar", "bundle" => "jar", "jar" => "jar", "pom" => null, var other => other };
            if (ext != null)
            {
                if (!MavenNames.IsFileName($"{a}-{v}.{ext}")) throw new InvalidMetadataException($"the POM of {key} has the packaging '{pom.Packaging}', which does not give a plain file name (refused)");
                mi.Files.Add($"{a}-{v}.{ext}");
            }
        }
    }

    /// <summary>Whether an exclusion list ("group:artifact", either part may be "*") excludes the module.</summary>
    public static bool Excluded(IEnumerable<string> excludes, string g, string a)
    {
        foreach (var e in excludes)
        {
            var p = e.Split(':');
            if (p.Length != 2) continue;
            if ((p[0] == "*" || p[0] == g) && (p[1] == "*" || p[1] == a)) return true;
        }
        return false;
    }

    /// <summary>
    /// The closure of <paramref name="roots"/> ("g:a:v"). <paramref name="rootExcludes"/>: exclusions that apply to every
    /// path from that root (a declaration's Exclude metadata, like Gradle's exclude on a dependency declaration): the
    /// excluded module and the subtree only it brings are left out. A module reached on several paths is excluded only
    /// when every path excludes it (Gradle's rule): it is walked with the intersection of the exclusion sets of the paths
    /// that reach it, and walked again when a path with fewer exclusions appears. "*" matches any group or artifact.
    /// </summary>
    public Closure Resolve(IReadOnlyList<string> roots, IReadOnlyDictionary<string, IReadOnlyList<string>>? rootExcludes = null)
    {
        var declared = new Dictionary<string, List<(string? spec, string by)>>(StringComparer.Ordinal);
        foreach (var r in roots)
        {
            var p = r.Split(':');
            if (p.Length != 3) throw new ArgumentException($"'{r}' is not group:artifact:version");
            Add(declared, $"{p[0]}:{p[1]}", p[2], "(declared)");
        }
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int iter = 0; iter < 50; iter++)
        {
            unresolved.Clear();
            errors.Clear();
            strict.Clear();
            rejects.Clear();
            var reqs = declared.ToDictionary(k => k.Key, v => v.Value.ToList(), StringComparer.Ordinal);
            var constraints = new Dictionary<string, List<(string? spec, string by)>>(StringComparer.Ordinal);
            var walked = new Dictionary<string, string>(StringComparer.Ordinal);
            var walkedEx = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            var queue = new Queue<(string g, string a, string[] excl)>(roots.Select(r => r.Split(':'))
                .Select(p => (p[0], p[1], (rootExcludes?.GetValueOrDefault($"{p[0]}:{p[1]}:{p[2]}") ?? Array.Empty<string>()).OrderBy(x => x, StringComparer.Ordinal).ToArray())));
            var deferred = new List<(string g, string a, string[] excl)>();
            while (queue.Count > 0 || deferred.Count > 0)
            {
                if (queue.Count == 0)
                {
                    var ready = deferred.Where(x => Select($"{x.g}:{x.a}", Get(reqs, $"{x.g}:{x.a}").Concat(Get(constraints, $"{x.g}:{x.a}")).ToList()) != null).ToList();
                    if (ready.Count == 0)
                    {
                        foreach (var (g, a, _) in deferred)
                            if (!walked.ContainsKey($"{g}:{a}")) Note($"{g}:{a}", "requested without a version and no request, constraint or platform gives one");
                        break;
                    }
                    deferred = deferred.Where(x => !ready.Contains(x)).ToList();
                    foreach (var x in ready) { Get(reqs, $"{x.g}:{x.a}", true).AddRange(Get(constraints, $"{x.g}:{x.a}")); queue.Enqueue(x); }
                    continue;
                }
                var (qg, qa, qex) = queue.Dequeue();
                var ga = $"{qg}:{qa}";
                string[] ex;
                if (walked.ContainsKey(ga))
                {
                    // reached again: only a path with fewer exclusions changes anything (the effective set is the
                    // intersection of all paths' sets); the module is then walked again with that smaller set
                    var inter = new SortedSet<string>(walkedEx[ga].Where(qex.Contains), StringComparer.Ordinal);
                    if (inter.Count == walkedEx[ga].Count) continue;
                    walkedEx[ga] = inter;
                    ex = inter.ToArray();
                }
                else
                {
                    var v0 = selected.GetValueOrDefault(ga) ?? Select(ga, Get(reqs, ga));
                    if (v0 == null) { deferred.Add((qg, qa, qex)); continue; }
                    walked[ga] = v0;
                    walkedEx[ga] = new SortedSet<string>(qex, StringComparer.Ordinal);
                    ex = qex;
                }
                var v = walked[ga];
                var mi = Module(qg, qa, v);
                if (mi.Error != null) continue;
                if (mi.Redirect != null)
                {
                    var rp = mi.Redirect.Split(':');
                    Add(reqs, $"{rp[0]}:{rp[1]}", rp[2], $"{ga}:{v} (available-at)");
                    queue.Enqueue((rp[0], rp[1], ex));
                    continue;
                }
                foreach (var pf in mi.Platforms.Where(p => p.Version != null))
                {
                    var pinfo = Module(pf.Group, pf.Artifact, pf.Version!);
                    foreach (var c in pinfo.Constraints.Concat(pinfo.Deps).Where(c => c.Version != null))
                        Add(constraints, $"{c.Group}:{c.Artifact}", c.Version, $"{pf.Group}:{pf.Artifact}:{pf.Version} (platform)");
                }
                foreach (var c in mi.Constraints)
                {
                    if (c.Version != null) Add(constraints, $"{c.Group}:{c.Artifact}", c.Version, $"{ga}:{v} (constraint)");
                    Constrain(c, $"{ga}:{v}");
                }
                foreach (var d in mi.Deps)
                {
                    var dga = $"{d.Group}:{d.Artifact}";
                    if (Excluded(ex, d.Group, d.Artifact)) continue;
                    Add(reqs, dga, d.Version, $"{ga}:{v}");
                    Constrain(d, $"{ga}:{v}");
                    queue.Enqueue((d.Group, d.Artifact, ex.Concat(d.Excludes).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray()));
                }
            }
            foreach (var (cga, cs) in constraints)
                if (reqs.TryGetValue(cga, out var list)) list.AddRange(cs);
            var newSel = walked.Keys.ToDictionary(k => k, k => Select(k, Get(reqs, k))!, StringComparer.Ordinal);
            if (newSel.Count == selected.Count && newSel.All(kv => selected.TryGetValue(kv.Key, out var o) && o == kv.Value))
            {
                var nodes = new List<ClosureNode>();
                foreach (var (ga, v) in newSel.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    var p = ga.Split(':');
                    var specs = Get(reqs, ga).Where(r => r.spec != null).Select(r => r.spec!).Distinct().ToList();
                    nodes.Add(new ClosureNode
                    {
                        Info = Module(p[0], p[1], v),
                        Requested = Get(reqs, ga).Select(r => $"{r.spec ?? "(no version)"} <- {r.by}").Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList(),
                        Conflict = specs.Count > 1,
                    });
                    // Gradle fails when the selected version is one a request or constraint rejects
                    foreach (var (rej, by) in rejects.GetValueOrDefault(ga) ?? new List<(string, string)>())
                        if (v == rej || (MavenVersion.IsRange(rej) && MavenVersion.InRange(v, rej)))
                            errors.Add($"{ga}:{v} is selected, but {by} rejects {rej}");
                }
                foreach (var (ga, list) in strict)
                {
                    var distinct = list.Select(x => x.spec).Distinct(StringComparer.Ordinal).ToList();
                    if (distinct.Count > 1)
                        errors.Add($"{ga}: conflicting strict versions ({string.Join(", ", list.Select(x => $"strictly {x.spec} by {x.by}").Distinct().OrderBy(x => x, StringComparer.Ordinal))}); Gradle fails the resolution here too");
                }
                return new Closure
                {
                    Roots = roots.ToList(), Nodes = nodes, Unresolved = unresolved.Distinct().OrderBy(u => u.Item1, StringComparer.Ordinal).ToList(),
                    Errors = errors.Distinct().OrderBy(e => e, StringComparer.Ordinal).ToList(),
                };
            }
            selected = newSel;
        }
        throw new InvalidOperationException("version selection did not converge");
    }

    /// <summary>A strict version and the rejected versions of an edge whose module is walked in this iteration (an edge
    /// of a module version that is not selected any more is not walked, so it constrains nothing).</summary>
    void Constrain(MavenDep d, string by)
    {
        var dga = $"{d.Group}:{d.Artifact}";
        if (d.Strict && d.Version != null)
        {
            if (!strict.TryGetValue(dga, out var l)) strict[dga] = l = new List<(string, string)>();
            if (!l.Contains((d.Version, by))) l.Add((d.Version, by));
        }
        foreach (var r in d.Rejects)
        {
            if (!rejects.TryGetValue(dga, out var l)) rejects[dga] = l = new List<(string, string)>();
            if (!l.Contains((r, by))) l.Add((r, by));
        }
    }

    static List<(string? spec, string by)> Get(Dictionary<string, List<(string? spec, string by)>> d, string k, bool create = false)
    {
        if (d.TryGetValue(k, out var l)) return l;
        l = new List<(string?, string)>();
        if (create) d[k] = l;
        return l;
    }

    static void Add(Dictionary<string, List<(string? spec, string by)>> d, string k, string? spec, string by) => Get(d, k, true).Add((spec, by));

    void Note(string ga, string why) { if (!unresolved.Contains((ga, why))) unresolved.Add((ga, why)); }

    string? Select(string ga, List<(string? spec, string by)> reqs)
    {
        // a strict version wins over every other request (the lowest when several conflict; the conflict is an error)
        if (strict.TryGetValue(ga, out var s) && s.Count > 0)
        {
            string? low = null;
            foreach (var x in s)
                if (Resolve1(ga, x.spec) is { } r && (low == null || MavenVersion.Compare(r, low) < 0)) low = r;
            if (low != null) return low;
        }
        string? best = null;
        foreach (var (specRaw, _) in reqs)
        {
            if (specRaw == null) continue;
            var spec = Resolve1(ga, specRaw);
            if (spec == null) continue;
            best = best == null ? spec : MavenVersion.Max(best, spec);
        }
        return best;
    }

    /// <summary>A version, or the highest published version in a range (from maven-metadata.xml); null when none is.</summary>
    string? Resolve1(string ga, string spec)
    {
        if (!MavenVersion.IsRange(spec)) return spec;
        var p = ga.Split(':');
        var (_, meta) = src.GetText(MavenRepository.MetadataRel(p[0], p[1]));
        var cands = meta == null ? new List<string>() :
            System.Xml.Linq.XDocument.Parse(meta).Descendants("version").Select(e => e.Value.Trim()).Where(x => MavenVersion.InRange(x, spec)).ToList();
        if (cands.Count == 0) { Note(ga, $"no published version in range {spec}"); return null; }
        return cands.Aggregate(MavenVersion.Max);
    }
}
