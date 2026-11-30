using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NativeBinding.Tool.Generation;

namespace NativeBinding.Tool.Build;

/// <summary>report.json: counts and one entry per declaration. Shared by `generate` and `emit`.</summary>
public static class Report
{
    public static JsonObject Build(JsonObject status, GenResult? gen)
    {
        var report = new JsonObject();
        foreach (var (k, v) in status) report[k] = v?.DeepClone();
        if (gen == null) return report;
        // SwiftAdditions (docs/design-notes.md, "User additions"): the entries of the additions module are flagged and
        // counted apart, so the library's own numbers do not change because additions exist
        var additionsModule = status["additions"]?["module"]?.GetValue<string>();
        bool IsAddition(ReportEntry e) => additionsModule != null && e.Module == additionsModule;
        var library = gen.Entries.Where(e => !IsAddition(e)).ToList();
        foreach (var (k, v) in Counts(library)) report[k] = v;
        if (additionsModule != null && report["additions"] is JsonObject add)
        {
            var own = gen.Entries.Where(IsAddition).ToList();
            foreach (var (k, v) in Counts(own)) if (k is "members" or "types") add[k] = v;
            add["notBound"] = own.Count(e => (e.IsMember || e.IsType || e.Kind == "Conformance") && AdditionsNotBound(e.Status, e.Reason));
        }
        var arr = new JsonArray();
        foreach (var e in gen.Entries)
        {
            var j = new JsonObject
            {
                ["module"] = e.Module, ["path"] = e.Path, ["kind"] = e.Kind, ["status"] = e.Status,
            };
            if (IsAddition(e)) j["additions"] = true;
            if (e.Reason != null) j["reason"] = e.Reason;
            if (e.Error != null) j["error"] = e.Error;
            if (e.Variants > 1) j["variants"] = e.Variants;
            if (e.FullSignature != null) j["fullSignature"] = e.FullSignature.Value;
            if (e.Selectors.Count > 0) j["selectors"] = new JsonArray(e.Selectors.Select(s => (JsonNode)s).ToArray());
            j["usr"] = e.Usr;
            arr.Add(j);
        }
        report["declarations"] = arr;
        return report;
    }

    /// <summary>members, types, enumCases, skipReasons, dropErrors of a set of entries (in this order: report.json keeps
    /// the order its keys were added in).</summary>
    static List<(string key, JsonNode value)> Counts(List<ReportEntry> entries)
    {
        var members = entries.Where(e => e.IsMember && e.Status != "excluded").ToList();
        var types = entries.Where(e => e.IsType).ToList();
        var cases = entries.Where(e => e.IsEnumCase).ToList();
        return new List<(string, JsonNode)>
        {
            ("members", new JsonObject
            {
                ["total"] = members.Count,
                ["emitted"] = members.Count(e => e.Status == "emitted"),
                ["emittedPartially"] = members.Count(e => e.Status == "emitted" && e.FullSignature == false),
                ["skippedByRule"] = members.Count(e => e.Status == "skipped"),
                ["droppedByFallback"] = members.Count(e => e.Status == "dropped"),
                ["droppedByFallbackSwift"] = members.Count(e => e.Status == "dropped" && e.Reason == "wrapper (Swift) compile fallback"),
                ["droppedByFallbackBinding"] = members.Count(e => e.Status == "dropped" && e.Reason == "binding (C#) compile fallback"),
                ["droppedAsDependents"] = members.Count(e => e.Status == "dropped" && e.Reason != "wrapper (Swift) compile fallback" && e.Reason != "binding (C#) compile fallback"),
                ["excluded"] = entries.Count(e => e.IsMember && e.Status == "excluded"),
            }),
            ("types", new JsonObject
            {
                ["total"] = types.Count(e => e.Status != "excluded"),
                ["emitted"] = types.Count(e => e.Status == "emitted"),
                ["skipped"] = types.Count(e => e.Status == "skipped"),
                ["dropped"] = types.Count(e => e.Status == "dropped"),
            }),
            ("enumCases", new JsonObject { ["total"] = cases.Count, ["emitted"] = cases.Count(e => e.Status == "emitted") }),
            ("skipReasons", Top(members.Where(e => e.Status == "skipped").Select(e => Normalize(e.Reason)))),
            ("dropErrors", Top(members.Where(e => e.Status == "dropped").Select(e => Normalize(e.Error ?? e.Reason)))),
        };
    }

    /// <summary>A declaration of the SwiftAdditions that the developer would expect in C# but that is not there (NB1011):
    /// skipped (no rule), dropped (rejected by a compiler), or a member of an extension of a type of another module
    /// (excluded: such members have no rule). Other exclusions (internal, underscored, overrides, boilerplate such as
    /// description) are not part of a callable surface anywhere.</summary>
    public static bool AdditionsNotBound(string status, string? reason) =>
        status is "skipped" or "dropped" || (status == "excluded" && reason?.StartsWith("extension on external type", StringComparison.Ordinal) == true);

    public static string ToText(JsonObject report) =>
        report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

    static string Normalize(string? reason)
    {
        if (reason == null) return "(none)";
        var r = Regex.Replace(reason, @"^requirement [^:]+: ", "");
        r = Regex.Replace(r, @"\(([A-Za-z0-9_.]+)\)$", "(…)");
        r = Regex.Replace(r, @"(type from unwrapped module \w+).*", "$1");
        r = Regex.Replace(r, @"(uses skipped type) \S+ \((.*)\)$", "$1 ($2)");
        r = Regex.Replace(r, @"Wrapper\.swift:\d+: ", "");
        r = Regex.Replace(r, @"'[^']*'", "'…'");
        return r.Length > 140 ? r[..140] : r;
    }

    static JsonObject Top(IEnumerable<string> reasons)
    {
        var o = new JsonObject();
        foreach (var g in reasons.GroupBy(x => x).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(25))
            o[g.Key] = g.Count();
        return o;
    }
}
