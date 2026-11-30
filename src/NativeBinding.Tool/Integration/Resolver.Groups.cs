using System.Diagnostics;
using System.Text.Json.Nodes;
using NativeBinding.Tool.Build;

namespace NativeBinding.Tool.Integration;

/// <summary>
/// Declarations that share a dependency (docs/research/shared-dependencies.md). Every declaration is first generated
/// (or found) on its own, as before; its entry records what its framework links (graph.json). Declarations whose
/// frameworks link a common package target are then bound together: one SwiftPM graph and one framework per group,
/// cached under its own key, with each member's binding assembly rebuilt against it. Types that two final frameworks
/// still both export fail the build (NB1006). An app with one declaration, or with declarations that share nothing,
/// references the per-declaration entries exactly as before.
/// </summary>
public sealed partial class Resolver
{
    static string EntryOf(string dll) => Path.GetDirectoryName(Path.GetDirectoryName(dll)!)!;

    /// <summary>The binding assemblies to reference after grouping (in declaration order).</summary>
    List<string> ApplyGroups(List<(Declaration d, CacheKeyInputs key, string dll)> resolved, string toolHash, string slice, List<string> msgs)
    {
        var graphs = new List<(string id, BindingGraph g)>();
        foreach (var r in resolved)
        {
            var gp = Path.Combine(EntryOf(r.dll), "graph.json");
            var g = File.Exists(gp) ? BindingGraph.Parse(File.ReadAllText(gp)) : null;
            if (g == null)
            {
                Error("NB1006", $"{Label(r.d)}: the cached binding has no record of what its framework links ({gp}); shared dependencies between declarations cannot be checked");
                return new List<string>();
            }
            graphs.Add((r.d.Id, g));
        }
        var overlaps = SharedDependencies.Overlaps(graphs);
        var groups = SharedDependencies.Groups(graphs.Select(x => x.id), overlaps);
        var dllById = resolved.ToDictionary(r => r.d.Id, r => (string?)r.dll, StringComparer.Ordinal);
        var frameworks = new List<(string framework, BindingGraph graph)>();
        var grouped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            grouped.UnionWith(group);
            var members = resolved.Where(r => group.Contains(r.d.Id)).OrderBy(r => r.d.Id, StringComparer.Ordinal).ToList();
            var shared = overlaps.Where(x => group.Contains(x.A)).SelectMany(x => x.Items).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            // a group framework is built from the members' compiled wrappers (one wrapper target per member); a member's
            // SwiftAdditions target is not carried into it, so such a group is refused rather than bound without them
            if (members.FirstOrDefault(m => m.d.Additions != null) is { d: { } withAdditions })
            {
                foreach (var id in group) dllById[id] = null;
                Error("NB1006", $"{string.Join(" + ", group)} link the same code ({string.Join(", ", shared)}) and must be bound together in one framework, " +
                                $"but {withAdditions.Id} declares SwiftAdditions ({withAdditions.Additions!.Declared}), which NativeBinding does not support for declarations bound together. " +
                                "Move the additions to a declaration that shares no dependency with another one, or remove them");
                continue;
            }
            var versions = SharedDependencies.VersionDifferences(graphs.Where(x => group.Contains(x.id)).ToList());
            var result = ResolveGroup(members, toolHash, slice, shared, versions);
            foreach (var id in group) dllById[id] = result?.dlls.GetValueOrDefault(id);
            if (result == null) continue;
            frameworks.Add(($"{string.Join(" + ", group)} (framework NB{result.Value.name})", result.Value.graph));
            msgs.Add($"NativeBinding: {string.Join(", ", group)} link the same code ({string.Join(", ", shared)}): bound together in one framework " +
                     $"NB{result.Value.name}{(versions.Count > 0 ? "; resolved alone they differ in " + string.Join("; ", versions) : "")}. Report: {result.Value.report}");
        }
        foreach (var (id, g) in graphs.Where(x => !grouped.Contains(x.id))) frameworks.Add(($"{id} (framework NB{id})", g));
        foreach (var (a, b, types) in SharedDependencies.DuplicateTypes(frameworks))
            Error("NB1006", $"{a} and {b} both contain {types.Count} type(s) ({string.Join(", ", types.Take(5))}{(types.Count > 5 ? ", ..." : "")}) that are not shared through " +
                            "the SwiftPM graph (for example a vendor binary that embeds the same library), so they cannot be bound in one framework. " +
                            "Two copies of a class in one app split its global state and break casts between the copies; remove one of the declarations");
        return resolved.Select(r => dllById[r.d.Id]).Where(x => x != null).Select(x => x!).ToList();
    }

    (string name, Dictionary<string, string> dlls, BindingGraph graph, string report)? ResolveGroup(
        List<(Declaration d, CacheKeyInputs key, string dll)> members, string toolHash, string slice, List<string> shared, List<string> versions)
    {
        var ids = members.Select(m => m.d.Id).ToList();
        var name = SharedDependencies.GroupName(ids);
        var label = $"group {string.Join(" + ", ids)}";
        var state = Path.Combine(o.StateDir, "group-" + name);
        if (Directory.Exists(state)) Directory.Delete(state, true);
        Directory.CreateDirectory(state);

        // the group is one graph: one revision per package. The members' own pins when they agree, else the lock's
        // record for the group, else (update mode) a free resolution whose result is recorded
        var membersIdentity = string.Join(" ", members.OrderBy(m => m.d.Id, StringComparer.Ordinal).Select(m => m.d.Id + "=[" + m.d.LockIdentity() + "]"));
        var memberPins = members.Select(m =>
        {
            var pf = Path.Combine(EntryOf(m.dll), "pins.json");
            return (m.d.Id, (IReadOnlyList<Pin>)(File.Exists(pf) ? Pins.FromJson(JsonNode.Parse(File.ReadAllText(pf)) as JsonArray) : new List<Pin>()));
        }).ToList();
        var (union, conflicts) = Pins.Union(memberPins);
        var recorded = union == null ? lockIn?.ForGroup(name, membersIdentity) : null;
        var pins = union ?? recorded;
        if (union == null)
        {
            Say($"{label}: the members resolved different versions on their own ({string.Join("; ", conflicts)}); " +
                (recorded != null ? "using the group's pins from the lock file" : "the group's graph is resolved on its own"));
            if (recorded == null && o.LockFile != null && o.LockMode == "locked")
            {
                Error("NB1007", $"{label}: the members disagree on {string.Join("; ", conflicts)} and the lock file {o.LockFile} has no record for the group; build once without locked mode and commit the file");
                return null;
            }
        }
        var localDeps = members.Select(m =>
        {
            var ld = Path.Combine(EntryOf(m.dll), "local-deps.txt");
            return (m.d.Id, m.key.Canonical(), File.Exists(ld) ? File.ReadAllText(ld) : "");
        }).ToList();
        (string keyText, string entry) KeyFor(string pinsHash)
        {
            var canonical = SharedDependencies.GroupKeyCanonical(toolHash, localDeps, pinsHash, o.IosPackVersion);
            return (canonical + "hash=" + SharedDependencies.Hash(canonical) + "\n",
                    Path.Combine(Root, "group-" + name + "-" + SharedDependencies.Hash(canonical)[..20]));
        }

        bool Complete(string entry, string keyText, out string? why)
        {
            why = null;
            if (!Directory.Exists(entry)) return false;
            if (!File.Exists(Path.Combine(entry, "key.txt")) || File.ReadAllText(Path.Combine(entry, "key.txt")) != keyText) { why = "key.txt does not match"; return false; }
            if (!File.Exists(Path.Combine(entry, "graph.json"))) { why = "no graph.json"; return false; }
            why = EntryManifest.Verify(entry, ids.Select(id => "lib/" + id + ".Binding.dll"));
            return why == null;
        }
        (string, Dictionary<string, string>, BindingGraph, string)? Result(string entry, string keyText, List<Pin> used)
        {
            var g = BindingGraph.Parse(File.ReadAllText(Path.Combine(entry, "graph.json")));
            if (g == null) { Error("NB1000", $"{label}: unreadable graph.json in {entry}"); return null; }
            File.WriteAllText(Path.Combine(state, "key.txt"), keyText);
            CopyReport(entry, state);
            if (union == null) lockOut.Groups[name] = (membersIdentity, used);
            return (name, ids.ToDictionary(id => id, id => Path.Combine(entry, "lib", id + ".Binding.dll"), StringComparer.Ordinal), g, Path.Combine(state, "report.json"));
        }

        if (pins != null)
        {
            var (keyText, entry) = KeyFor(Pins.Hash(pins));
            if (Complete(entry, keyText, out var why)) { Say($"{label}: cache hit {entry}"); groupHits++; return Result(entry, keyText, pins); }
            if (why != null) Say($"{label}: cache entry {entry} is not usable ({why}); generating it again");
        }
        if (o.LookupOnly)
        {
            Say($"{label}: no cached group binding (design-time build: nothing is generated; the next build generates it)");
            return null;
        }
        var lockKey = KeyFor(pins != null ? Pins.Hash(pins) : "unresolved");
        var lockName = Path.GetFileName(lockKey.entry);
        Directory.CreateDirectory(Path.Combine(Root, "locks"));
        Directory.CreateDirectory(Path.Combine(Root, "tmp"));
        FileStream? lck;
        try { lck = AcquireLock(Path.Combine(Root, "locks", lockName + ".lock"), label); }
        catch (TimeoutException)
        {
            Error("NB1004", $"{label}: waited {o.LockWait.TotalMinutes:F0} min for another build generating the same group binding");
            return null;
        }
        using (lck)
        {
            if (pins != null && Complete(lockKey.entry, lockKey.keyText, out _)) { Say($"{label}: cache hit {lockKey.entry} (generated by another build while this one waited)"); groupHits++; return Result(lockKey.entry, lockKey.keyText, pins); }
            foreach (var stale in Directory.GetDirectories(Path.Combine(Root, "tmp"), lockName + "-*")) TryDelete(stale);   // older tools
            TryDelete(Path.Combine(Root, "tmp", lockName));
            var g = GenerateGroup(members, name, label, slice, lockName, pins, state, shared, versions, out var rejected);
            if (g == null && rejected && recorded != null && o.LockMode == "update")
            {
                Say($"{label}: the lock file's pins for the group no longer fit; resolving the group again");
                g = GenerateGroup(members, name, label, slice, lockName, null, state, shared, versions, out _);
            }
            else if (g == null && rejected)
                Error(o.LockMode == "locked" ? "NB1007" : "NB1001", $"{label}: the pins for the group cannot be used (see {Path.Combine(state, "nbtool.log")})");
            if (g == null) return null;
            var (tmp, staged, used) = g.Value;
            var (keyText, entry) = KeyFor(Pins.Hash(used));
            File.WriteAllText(Path.Combine(staged, "key.txt"), keyText);
            EntryManifest.Write(staged);
            if (Complete(entry, keyText, out _)) Say($"{label}: an entry with the same pins exists already ({entry}); using it");
            else
            {
                if (Directory.Exists(entry)) TryDelete(entry);
                try { Directory.Move(staged, entry); Say($"{label}: cached {entry}"); }
                catch (IOException) when (Complete(entry, keyText, out _)) { Say($"{label}: another build published {entry} meanwhile; using it"); }
            }
            TryDelete(tmp);
            return Result(entry, keyText, used);
        }
    }

    /// <summary>Runs the group pipeline; on success the staged entry (lib/, sources, reports) and the pins it used.</summary>
    (string tmp, string staged, List<Pin> used)? GenerateGroup(List<(Declaration d, CacheKeyInputs key, string dll)> members, string name, string label,
        string slice, string lockName, List<Pin>? pins, string state, List<string> shared, List<string> versions, out bool rejected)
    {
        rejected = false;
        // under the declaration's (or group's) lock: one generation at a time, so the work path needs no process id and two
        // generations of one key build in the same directory (same paths in Debug binaries, see build-layer-hardening.md)
        var tmp = Path.Combine(Root, "tmp", lockName);
        TryDelete(tmp);
        Directory.CreateDirectory(tmp);
        var outDir = Path.Combine(tmp, "out");
        var log = Path.Combine(tmp, "nbtool.log");
        groupGenerations++;
        Say($"{label}: they link the same code ({string.Join(", ", shared)}); generating one framework NB{name} for them ({slice}, {o.Configuration}). Log: {log}");
        var sw = Stopwatch.StartNew();
        int code;
        string? crash = null;
        var saved = Console.Out;
        using (var w = new StreamWriter(log) { AutoFlush = true })
        {
            Console.SetOut(w);
            try
            {
                code = new Pipeline(new PipelineOptions
                {
                    Id = name, Products = new List<string>(), OutDir = outDir, WorkDir = Path.Combine(tmp, "work"),
                    MinIOS = CacheKeyInputs.NormalizeVersion(o.MinIOS), Slice = slice, TargetFramework = o.TargetFramework,
                    SdkVersion = string.IsNullOrEmpty(o.SdkVersion) ? null : o.SdkVersion, IosRefAssembly = o.IosRefAssembly,
                    Dotnet = o.Dotnet, PackageAuthorization = o.PackageAuthorization, Configuration = o.Configuration, Pins = pins,
                    AppResourcesInBinding = false,
                    Group = members.Select(m => new GroupMember
                    {
                        Id = m.d.Id, Url = m.d.IsGit ? m.d.Include : null, Version = m.d.Version, LocalPath = m.d.LocalPath,
                        Products = m.d.Products, EntryDir = EntryOf(m.dll),
                    }).ToList(),
                }).Run();
            }
            catch (Exception e) { crash = e.ToString(); w.WriteLine(crash); code = -1; }
            finally { Console.SetOut(saved); }
        }
        Say($"{label}: group generation finished with exit code {code} after {sw.Elapsed.TotalSeconds:F0} s");
        if (code != 0)
        {
            File.Copy(log, Path.Combine(state, "nbtool.log"), true);
            if (Directory.Exists(Path.Combine(outDir, "logs"))) CopyDir(Path.Combine(outDir, "logs"), Path.Combine(state, "logs"));
            var rep = Path.Combine(outDir, "report.json");
            string why = crash != null ? "internal error: " + crash.Split('\n')[0] : "unknown failure";
            var conflict = false;
            if (File.Exists(rep))
            {
                File.Copy(rep, Path.Combine(state, "report.json"), true);
                var r = JsonNode.Parse(File.ReadAllText(rep));
                conflict = r?["stage"]?.GetValue<string>() == Pipeline.GroupConflictStage;
                rejected = r?["lockRejected"]?.GetValue<bool>() == true;
                if (r?["failure"] != null) why = $"{r["failure"]} (stage {r["stage"]})";
                if (r?["errors"] is JsonArray errs && errs.Count > 0) why += ". First error: " + errs[0];
            }
            TryDelete(tmp);
            if (rejected) return null;
            if (conflict)
                Error("NB1006", $"{label} link the same code ({string.Join(", ", shared)}) and must be bound in one framework, but they cannot be one graph: {why}" +
                                (versions.Count > 0 ? $". Resolved alone they differ in {string.Join("; ", versions)}" : ""));
            else
                Error("NB1001", $"{label}: generating the shared framework failed: {why}. Log: {Path.Combine(state, "nbtool.log")} (per-step logs: {Path.Combine(state, "logs")})");
            return null;
        }
        var used = Pins.FromJson(JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "pins.json"))) as JsonArray);
        var staged = Path.Combine(tmp, "entry");
        var lib = Path.Combine(staged, "lib");
        Directory.CreateDirectory(lib);
        foreach (var (d, _, _) in members)
        {
            var bin = Path.Combine(outDir, "binding-" + d.Id, "bin");
            var built = Directory.Exists(bin) ? Directory.GetFiles(bin, d.Id + ".Binding.dll", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault() : null;
            if (built == null)
            {
                TryDelete(tmp);
                Error("NB1000", $"{label}: the group build reported success but {d.Id}.Binding.dll was not found under {bin}");
                return null;
            }
            var bdir = Path.GetDirectoryName(built)!;
            File.Copy(built, Path.Combine(lib, d.Id + ".Binding.dll"));
            var doc = Path.Combine(bdir, d.Id + ".Binding.xml");          // XML documentation: MSBuild copies it with the reference
            if (File.Exists(doc)) File.Copy(doc, Path.Combine(lib, d.Id + ".Binding.xml"));
            var zip = Path.Combine(bdir, d.Id + ".Binding.resources.zip");
            if (File.Exists(zip)) File.Copy(zip, Path.Combine(lib, d.Id + ".Binding.resources.zip"));
            else if (Directory.Exists(Path.Combine(bdir, d.Id + ".Binding.resources"))) CopyDir(Path.Combine(bdir, d.Id + ".Binding.resources"), Path.Combine(lib, d.Id + ".Binding.resources"));
            Directory.CreateDirectory(Path.Combine(staged, "binding-src", d.Id));
            foreach (var f in new[] { "ApiDefinition.cs", "StructsAndEnums.cs", d.Id + ".Binding.csproj" })
                if (File.Exists(Path.Combine(outDir, "binding-" + d.Id, f))) File.Copy(Path.Combine(outDir, "binding-" + d.Id, f), Path.Combine(staged, "binding-src", d.Id, f));
        }
        foreach (var f in new[] { "report.json", "graph.json", "pins.json" }) File.Copy(Path.Combine(outDir, f), Path.Combine(staged, f));
        File.Copy(log, Path.Combine(staged, "nbtool.log"));
        foreach (var sub in new[] { "logs", "wrapper", "licenses", Pipeline.AppResourcesDir })
            if (Directory.Exists(Path.Combine(outDir, sub))) CopyDir(Path.Combine(outDir, sub), Path.Combine(staged, sub));
        return (tmp, staged, used);
    }
}
