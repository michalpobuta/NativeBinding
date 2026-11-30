using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Integration;

/// <summary>One resolved remote package (a pin of SwiftPM's Package.resolved).</summary>
public sealed record Pin(string Identity, string Kind, string Location, string? Revision, string? Version, string? Branch)
{
    public string Line => $"{Identity} {Location} {Revision ?? "-"} {Version ?? "-"} {Branch ?? "-"}";
}

/// <summary>
/// Pins of a resolved package graph (docs/research/build-layer-hardening.md, A3). The root package's exact version does not
/// pin its dependencies: they resolve to whatever their ranges allow on the day of the build. The pins actually used
/// are recorded in every cache entry (pins.json), are part of its key, and are kept in the project's lock file so that
/// the next build, on any machine, builds with exactly those revisions (xcodebuild -onlyUsePackageVersionsFromResolvedFile).
/// </summary>
public static class Pins
{
    /// <summary>The pins of a Package.resolved file (format 1, 2 or 3).</summary>
    public static List<Pin> FromResolved(string json)
    {
        var root = JsonNode.Parse(json);
        var pins = root?["pins"]?.AsArray() ?? root?["object"]?["pins"]?.AsArray() ?? new JsonArray();
        var r = new List<Pin>();
        foreach (var p in pins)
        {
            if (p == null) continue;
            var st = p["state"];
            var identity = p["identity"]?.GetValue<string>() ?? p["package"]?.GetValue<string>()?.ToLowerInvariant() ?? "?";
            r.Add(new Pin(identity, p["kind"]?.GetValue<string>() ?? "remoteSourceControl",
                p["location"]?.GetValue<string>() ?? p["repositoryURL"]?.GetValue<string>() ?? "",
                st?["revision"]?.GetValue<string>(), st?["version"]?.GetValue<string>(), st?["branch"]?.GetValue<string>()));
        }
        return Sort(r);
    }

    static List<Pin> Sort(IEnumerable<Pin> pins) => pins.OrderBy(p => p.Identity, StringComparer.Ordinal).ThenBy(p => p.Location, StringComparer.Ordinal).ToList();

    /// <summary>A Package.resolved (format 2, no originHash) holding exactly these pins.</summary>
    public static string ToResolved(IEnumerable<Pin> pins)
    {
        var arr = new JsonArray();
        foreach (var p in Sort(pins))
        {
            var st = new JsonObject();
            if (p.Branch != null) st["branch"] = p.Branch;
            if (p.Revision != null) st["revision"] = p.Revision;
            if (p.Version != null) st["version"] = p.Version;
            arr.Add(new JsonObject { ["identity"] = p.Identity, ["kind"] = p.Kind, ["location"] = p.Location, ["state"] = st });
        }
        return new JsonObject { ["pins"] = arr, ["version"] = 2 }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    public static JsonArray ToJson(IEnumerable<Pin> pins) =>
        new(Sort(pins).Select(p =>
        {
            var o = new JsonObject { ["identity"] = p.Identity, ["kind"] = p.Kind, ["location"] = p.Location };
            if (p.Revision != null) o["revision"] = p.Revision;
            if (p.Version != null) o["version"] = p.Version;
            if (p.Branch != null) o["branch"] = p.Branch;
            return (JsonNode)o;
        }).ToArray());

    public static List<Pin> FromJson(JsonArray? a) =>
        Sort((a ?? new JsonArray()).Where(x => x != null).Select(x => new Pin(
            x!["identity"]!.GetValue<string>(), x["kind"]?.GetValue<string>() ?? "remoteSourceControl", x["location"]?.GetValue<string>() ?? "",
            x["revision"]?.GetValue<string>(), x["version"]?.GetValue<string>(), x["branch"]?.GetValue<string>())));

    /// <summary>One line per pin, sorted: what the cache key hashes.</summary>
    public static string Canonical(IEnumerable<Pin> pins) => string.Concat(Sort(pins).Select(p => p.Line + "\n"));

    public static string Hash(IEnumerable<Pin> pins) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(pins)))).ToLowerInvariant();

    /// <summary>
    /// The pins of a group: the union of its members' pins when they agree; otherwise null and, per package identity, the
    /// members' disagreeing revisions (a group is one graph, so one revision per package).
    /// </summary>
    public static (List<Pin>? union, List<string> conflicts) Union(IEnumerable<(string id, IReadOnlyList<Pin> pins)> members)
    {
        var by = new SortedDictionary<string, List<(string id, Pin pin)>>(StringComparer.Ordinal);
        foreach (var (id, ps) in members)
            foreach (var p in ps)
            {
                if (!by.TryGetValue(p.Identity, out var l)) by[p.Identity] = l = new();
                l.Add((id, p));
            }
        var conflicts = by.Where(kv => kv.Value.Select(x => x.pin).Distinct().Count() > 1)
            .Select(kv => kv.Key + ": " + string.Join(", ", kv.Value.OrderBy(x => x.id, StringComparer.Ordinal)
                .Select(x => $"{x.pin.Version ?? x.pin.Branch ?? x.pin.Revision?[..Math.Min(12, x.pin.Revision.Length)]} ({x.id})")))
            .ToList();
        return conflicts.Count > 0 ? (null, conflicts) : (Sort(by.Values.Select(v => v[0].pin)), conflicts);
    }
}

/// <summary>
/// The "ios" section of the project's lock file (<see cref="LockDocument"/>; default NativeBinding.lock.json next to the
/// project; a team commits it). Per declaration Id: what was declared and the pins its graph resolved to; per group whose
/// members disagree on a pin: the group's pins. Written by real builds in "update" mode (the default) only when its
/// content changes, atomically, deterministically; never by design-time builds; never in "locked" mode, where a missing
/// or stale record is an error (NB1007). The "android" section of the same file is not touched.
/// </summary>
public sealed class LockFile
{
    public const string Format = LockDocument.Format;
    public SortedDictionary<string, (string declaration, List<Pin> pins)> Declarations { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, (string members, List<Pin> pins)> Groups { get; } = new(StringComparer.Ordinal);

    public static LockFile Parse(string text)
    {
        var l = new LockFile();
        JsonNode root = LockDocument.Parse(text)[LockDocument.Ios] ?? new JsonObject();
        foreach (var (id, v) in root["declarations"]?.AsObject() ?? new JsonObject())
            l.Declarations[id] = (v?["declaration"]?.GetValue<string>() ?? "", Pins.FromJson(v?["pins"]?.AsArray()));
        foreach (var (id, v) in root["groups"]?.AsObject() ?? new JsonObject())
            l.Groups[id] = (v?["members"]?.GetValue<string>() ?? "", Pins.FromJson(v?["pins"]?.AsArray()));
        return l;
    }

    /// <summary>The "ios" section; empty (no members) when nothing is recorded.</summary>
    public JsonObject ToSection()
    {
        var root = new JsonObject();
        if (Declarations.Count > 0)
        {
            var decls = new JsonObject();
            foreach (var (id, (d, p)) in Declarations) decls[id] = new JsonObject { ["declaration"] = d, ["pins"] = Pins.ToJson(p) };
            root["declarations"] = decls;
        }
        if (Groups.Count > 0)
        {
            var groups = new JsonObject();
            foreach (var (id, (m, p)) in Groups) groups[id] = new JsonObject { ["members"] = m, ["pins"] = Pins.ToJson(p) };
            root["groups"] = groups;
        }
        return root;
    }

    /// <summary>The text of a lock file that has only this section.</summary>
    public string ToText() => LockDocument.ToText(LockDocument.Ios, ToSection());

    /// <summary>Replaces the "ios" section of the lock file and keeps the rest; true when the file was written.</summary>
    public bool SaveTo(string path) => LockDocument.WriteSection(path, LockDocument.Ios, ToSection());

    /// <summary>The pins recorded for a declaration, or null when there is no record or it was made for another declaration.</summary>
    public List<Pin>? For(string id, string declaration) =>
        Declarations.TryGetValue(id, out var r) && r.declaration == declaration ? r.pins : null;

    public List<Pin>? ForGroup(string name, string members) =>
        Groups.TryGetValue(name, out var r) && r.members == members ? r.pins : null;

    /// <summary>Writes the file only when the text changes: a temporary file in the same directory, then a rename.</summary>
    public static bool Save(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text) return false;
        var tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
        return true;
    }
}
