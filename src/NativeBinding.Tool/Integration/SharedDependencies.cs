using System.Text.Json;
using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Integration;

/// <summary>
/// What one generated framework contains, recorded by the pipeline as graph.json next to the binding
/// (docs/research/shared-dependencies.md):
/// <list type="bullet">
/// <item><c>linkedTargets</c>: the package targets and binary libraries linked statically into the framework (object files
///   `X.o`, static archives and static frameworks in the build products), without the wrapper itself;</item>
/// <item><c>dynamicFrameworks</c>: non-system dynamic frameworks shipped next to the wrapper;</item>
/// <item><c>packages</c>: every package of the resolved graph as <c>identity@version</c> (<c>@local</c> for a local package);</item>
/// <item><c>types</c>: the Objective-C classes (<c>_OBJC_CLASS_$_X</c>) and Swift nominal type descriptors (<c>...Mn</c>) the
///   framework binary exports.</item>
/// </list>
/// </summary>
public sealed record BindingGraph(IReadOnlyList<string> LinkedTargets, IReadOnlyList<string> DynamicFrameworks,
    IReadOnlyList<string> Packages, IReadOnlyList<string> Types)
{
    public static readonly BindingGraph Empty = new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

    public string ToJson()
    {
        static JsonArray A(IEnumerable<string> xs) => new(xs.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).Select(x => (JsonNode)x).ToArray());
        var o = new JsonObject
        {
            ["format"] = "nativebinding-graph-v1",
            ["linkedTargets"] = A(LinkedTargets),
            ["dynamicFrameworks"] = A(DynamicFrameworks),
            ["packages"] = A(Packages),
            ["types"] = A(Types),
        };
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    /// <summary>Null when the text is not a graph record (an entry written by an older tool has none: no detection possible).</summary>
    public static BindingGraph? Parse(string json)
    {
        try
        {
            var o = JsonNode.Parse(json);
            if (o?["format"]?.GetValue<string>() != "nativebinding-graph-v1") return null;
            List<string> L(string k) => o[k]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? new List<string>();
            return new BindingGraph(L("linkedTargets"), L("dynamicFrameworks"), L("packages"), L("types"));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>"sharedcore@local" -> ("sharedcore", "local"); "nuke@13.2.3" -> ("nuke", "13.2.3").</summary>
    public static (string identity, string version) SplitPackage(string p)
    {
        var at = p.LastIndexOf('@');
        return at <= 0 ? (p, "") : (p[..at], p[(at + 1)..]);
    }
}

/// <summary>
/// Decisions about declarations whose frameworks would carry the same code (docs/research/shared-dependencies.md).
/// Two declarations overlap when their frameworks link a common package target or binary library, or ship a common
/// dynamic framework. Overlapping declarations are bound together: one SwiftPM graph and one framework for the group
/// (connected component of the overlap relation), with one binding assembly per declaration on top. Any type that
/// is still exported by two frameworks of the app after grouping (code duplicated outside the SwiftPM graph, e.g. two
/// vendor binaries that embed the same library) fails the build (NB1006): two copies of a class in one process split
/// global state and break casts between the copies.
/// </summary>
public static class SharedDependencies
{
    public sealed record Overlap(string A, string B, IReadOnlyList<string> Targets, IReadOnlyList<string> Frameworks)
    {
        public IEnumerable<string> Items => Targets.Concat(Frameworks.Select(f => f + " (dynamic framework)"));
    }

    static List<string> Common(IEnumerable<string> a, IEnumerable<string> b) =>
        a.Intersect(b, StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>Every pair (in Id order) whose frameworks link a common target or ship a common dynamic framework.</summary>
    public static List<Overlap> Overlaps(IReadOnlyList<(string id, BindingGraph graph)> members)
    {
        var sorted = members.OrderBy(m => m.id, StringComparer.Ordinal).ToList();
        var r = new List<Overlap>();
        for (int i = 0; i < sorted.Count; i++)
            for (int j = i + 1; j < sorted.Count; j++)
            {
                var t = Common(sorted[i].graph.LinkedTargets, sorted[j].graph.LinkedTargets);
                var f = Common(sorted[i].graph.DynamicFrameworks, sorted[j].graph.DynamicFrameworks);
                if (t.Count > 0 || f.Count > 0) r.Add(new Overlap(sorted[i].id, sorted[j].id, t, f));
            }
        return r;
    }

    /// <summary>Connected components of the overlap relation with two or more members, each sorted by Id, ordered by first Id.</summary>
    public static List<List<string>> Groups(IEnumerable<string> ids, IEnumerable<Overlap> overlaps)
    {
        var parent = ids.ToDictionary(x => x, x => x, StringComparer.Ordinal);
        string Find(string x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        foreach (var o in overlaps)
        {
            var (a, b) = (Find(o.A), Find(o.B));
            if (a == b) continue;
            if (string.CompareOrdinal(a, b) < 0) parent[b] = a; else parent[a] = b;
        }
        return parent.Keys.GroupBy(Find, StringComparer.Ordinal)
            .Select(g => g.OrderBy(x => x, StringComparer.Ordinal).ToList())
            .Where(g => g.Count > 1)
            .OrderBy(g => g[0], StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Packages that two or more members resolved to different versions on their own ("sharedcore: 1.2.0 (A), 1.3.0 (B)").
    /// Not an error by itself: the group's single graph resolves one version that satisfies every manifest, or SwiftPM
    /// reports the conflict.
    /// </summary>
    public static List<string> VersionDifferences(IReadOnlyList<(string id, BindingGraph graph)> members)
    {
        var byPkg = new SortedDictionary<string, SortedDictionary<string, SortedSet<string>>>(StringComparer.Ordinal);
        foreach (var (id, g) in members)
            foreach (var p in g.Packages)
            {
                var (ident, ver) = BindingGraph.SplitPackage(p);
                if (!byPkg.TryGetValue(ident, out var vs)) byPkg[ident] = vs = new(StringComparer.Ordinal);
                if (!vs.TryGetValue(ver, out var who)) vs[ver] = who = new(StringComparer.Ordinal);
                who.Add(id);
            }
        return byPkg.Where(kv => kv.Value.Count > 1)
            .Select(kv => kv.Key + ": " + string.Join(", ", kv.Value.Select(v => $"{v.Key} ({string.Join(", ", v.Value)})")))
            .ToList();
    }

    /// <summary>Types exported by more than one of the app's final frameworks (after grouping): the NB1006 check.</summary>
    public static List<(string a, string b, List<string> types)> DuplicateTypes(IReadOnlyList<(string framework, BindingGraph graph)> frameworks)
    {
        var sorted = frameworks.OrderBy(f => f.framework, StringComparer.Ordinal).ToList();
        var r = new List<(string, string, List<string>)>();
        for (int i = 0; i < sorted.Count; i++)
            for (int j = i + 1; j < sorted.Count; j++)
            {
                var t = Common(sorted[i].graph.Types, sorted[j].graph.Types);
                if (t.Count > 0) r.Add((sorted[i].framework, sorted[j].framework, t));
            }
        return r;
    }

    /// <summary>
    /// Name of a group (framework NB&lt;name&gt;, cache entry prefix): the member Ids joined with '_' in Id order; when that
    /// is longer than 48 characters, the first Id, the member count and 8 hex digits of the joined Ids.
    /// </summary>
    public static string GroupName(IReadOnlyList<string> ids)
    {
        var sorted = ids.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var joined = string.Join("_", sorted);
        if (joined.Length <= 48) return joined;
        var h = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(joined))).ToLowerInvariant()[..8];
        return $"{sorted[0]}_and{sorted.Count - 1}_{h}";
    }

    /// <summary>The member that carries the group framework as its native reference (the first Id).</summary>
    public static string Carrier(IReadOnlyList<string> ids) => ids.OrderBy(x => x, StringComparer.Ordinal).First();

    /// <summary>
    /// Group cache key: format, tool, and each member's own key (which already holds the package, version, products,
    /// toolchain, TFM, slice, minimum iOS, configuration and pins) plus the content hashes of its local path dependencies,
    /// and the pins of the group's own graph.
    /// </summary>
    public static string GroupKeyCanonical(string toolHash, IReadOnlyList<(string id, string memberKey, string localDeps)> members, string pinsHash, string iosPack = "") =>
        "format=nativebinding-group-v1\n" + "tool=" + toolHash + "\n" + "pins=" + pinsHash + "\n" + (iosPack.Length > 0 ? "iosPack=" + iosPack + "\n" : "") +
        string.Concat(members.OrderBy(m => m.id, StringComparer.Ordinal).Select(m =>
            "member=" + m.id + " " + Hash(m.memberKey) + "\n" +
            string.Concat(m.localDeps.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => "  localDep=" + l.Replace('\t', ' ') + "\n"))));

    public static string Hash(string s) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}
