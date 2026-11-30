using System.Text.Json.Nodes;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Generation;
using NativeBinding.Tool.Platform;

namespace NativeBinding.Tool.Build;

/// <summary>
/// Types owned by another member of a group (docs/research/build-layer-hardening.md, "Types owned by another binding").
/// Every member was generated on its own and its cache entry keeps its API dumps and its types.json (the Objective-C
/// classes and protocols its binding declares). In the group, each member is generated again from those dumps with the
/// other members' types.json as GenOptions.External: an Objective-C class or protocol another member binds is then
/// referenced as that member's C# type (instead of being skipped, or passed as NSObject with a checked cast), and the
/// member's binding project references the owner's binding project. Fail closed to the members' own sources when:
/// a member's generation cannot be reproduced byte for byte from its entry without externals (so the regeneration is
/// known to be faithful), the references between members form a cycle, or the typed group does not build.
/// </summary>
public sealed partial class Pipeline
{
    internal sealed record MemberSources(string Wrapper, string ApiDefinition, string StructsAndEnums, IReadOnlyList<string> Uses);

    /// <summary>The members' typed sources and the order their bindings build in (owners first); null with a reason when
    /// the members keep their own sources.</summary>
    (Dictionary<string, MemberSources>? typed, List<string> order, string? reason) TypedGroupSources(List<GroupMember> members)
    {
        var exports = new Dictionary<string, ExternalBindings>(StringComparer.Ordinal);
        foreach (var m in members)
        {
            var tj = Path.Combine(m.EntryDir, "types.json");
            if (!File.Exists(tj)) return (null, new(), $"the entry of {m.Id} has no types.json");
            exports[m.Id] = ExternalBindings.Parse(File.ReadAllText(tj));
        }
        if (exports.Values.All(e => e.Modules.Count == 0)) return (null, new(), "no member binds an Objective-C class or protocol");
        var platform = new PlatformTypes(o.IosRefAssembly ?? PlatformTypes.DefaultAssemblyPath(o.TargetFramework));
        var typed = new Dictionary<string, MemberSources>(StringComparer.Ordinal);
        foreach (var m in members)
        {
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(m.EntryDir, "report.json")))!;
            var modules = report["modules"]?.AsArray().Select(x => x!.GetValue<string>()).ToList() ?? new List<string>();
            var ext = new ExternalBindings();
            foreach (var other in members.Where(x => x.Id != m.Id))
                foreach (var (mod, b) in exports[other.Id].Modules)
                    if (!modules.Contains(mod)) ext.Modules[mod] = b;
            var own = ReadOwnSources(m);
            if (own == null) return (null, new(), $"the entry of {m.Id} has no generated sources");
            if (ext.Modules.Count == 0) { typed[m.Id] = own with { Uses = Array.Empty<string>() }; continue; }
            var plain = Regenerate(m, report, modules, new ExternalBindings(), platform);
            if (plain == null) return (null, new(), $"the entry of {m.Id} has no API dumps");
            if (plain.Wrapper != own.Wrapper || plain.ApiDefinition != own.ApiDefinition || plain.StructsAndEnums != own.StructsAndEnums)
                return (null, new(), $"{m.Id} could not be regenerated identically from its entry");
            var t = Regenerate(m, report, modules, ext, platform)!;
            var uses = members.Where(x => x.Id != m.Id && (t.ApiDefinition + t.StructsAndEnums).Contains("global::" + x.Id + "Binding.", StringComparison.Ordinal))
                .Select(x => x.Id).ToList();
            typed[m.Id] = t with { Uses = uses };
        }
        var order = BuildOrder(typed.ToDictionary(kv => kv.Key, kv => kv.Value.Uses));
        if (order == null) return (null, new(), "the members' bindings reference each other in a cycle");
        return (typed, order, null);
    }

    static MemberSources? ReadOwnSources(GroupMember m)
    {
        var swift = Path.Combine(m.EntryDir, "wrapper", "NB" + m.Id, "Sources", "NB" + m.Id, "Wrapper.swift");
        var api = Path.Combine(m.EntryDir, "binding-src", "ApiDefinition.cs");
        var structs = Path.Combine(m.EntryDir, "binding-src", "StructsAndEnums.cs");
        if (!File.Exists(swift) || !File.Exists(api) || !File.Exists(structs)) return null;
        return new MemberSources(File.ReadAllText(swift), File.ReadAllText(api), File.ReadAllText(structs), Array.Empty<string>());
    }

    /// <summary>The member's generation again, from the dumps and decisions its entry recorded (modules, defined classes,
    /// members dropped by its compile fallbacks), with <paramref name="external"/>.</summary>
    MemberSources? Regenerate(GroupMember m, JsonNode report, List<string> modules, ExternalBindings external, PlatformTypes platform)
    {
        var apiDir = Path.Combine(m.EntryDir, "api");
        if (!Directory.Exists(apiDir)) return null;
        var api = new List<ApiModule>();
        foreach (var mod in modules)
        {
            string? Opt(string f) => File.Exists(Path.Combine(apiDir, f)) ? File.ReadAllText(Path.Combine(apiDir, f)) : null;
            var dig = Opt(mod + ".api.json");
            if (dig == null) return null;
            api.Add(ApiReader.Read(mod, dig, Opt(mod + ".symbols.json"), Opt(mod + "-Swift.h"), Opt(mod + ".cenums.json")));
        }
        var gopt = new GenOptions { Id = m.Id, Modules = modules, MinIOS = o.MinIOS, External = external };
        var defined = Path.Combine(m.EntryDir, "defined-classes.txt");
        if (File.Exists(defined)) gopt.DefinedObjcClasses = File.ReadAllLines(defined).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        foreach (var (key, set) in new[] { ("swiftFallback", gopt.DroppedSwift), ("csFallback", gopt.DroppedCs) })
            foreach (var x in report[key]?.AsArray() ?? new JsonArray())
                if (x?["id"]?.GetValue<string>() is { } id)
                {
                    set.Add(id);
                    gopt.DropErrors[id] = x["error"]?.GetValue<string>() ?? "";
                }
        var gen = new Generator(api, gopt, platform).Generate();
        return new MemberSources(gen.WrapperSwift, gen.ApiDefinition, gen.StructsAndEnums, Array.Empty<string>());
    }

    /// <summary>Members in an order where every member comes after the members it uses (Id order among equals); null on a cycle.</summary>
    internal static List<string>? BuildOrder(IReadOnlyDictionary<string, IReadOnlyList<string>> uses)
    {
        var order = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (order.Count < uses.Count)
        {
            var next = uses.Keys.Where(k => !done.Contains(k) && uses[k].All(done.Contains)).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
            if (next == null) return null;
            order.Add(next);
            done.Add(next);
        }
        return order;
    }
}
