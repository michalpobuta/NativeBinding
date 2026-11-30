using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace NativeBinding.Tool.Android;

/// <summary>
/// The "android" section of the project's lock file (<see cref="Integration.LockDocument"/>, default
/// NativeBinding.lock.json next to the project). Per declaration Id (and per group of declarations generated into one
/// binding): the declared coordinate, the target frameworks that declare it, the resolved modules, the Microsoft packages
/// the plan references and the substitutions it makes, and every remote file the plan was made from, keyed by
/// "group:artifact:version/file" with the repository it came from and its SHA-256.
/// <list type="bullet">
/// <item>Written at restore (NativeBindingLockMode=update, the default) when a declaration is new or its coordinate
/// changed; never in NativeBindingLockMode=locked, where a missing or different record is an error.</item>
/// <item>Checked on every restore and build: other modules, other packages or substitutions, a file from another
/// repository, a file the record does not have, or other bytes is NB2011 (fail closed). An intended change is accepted by
/// deleting the declaration's entry (the next restore records the new resolution).</item>
/// <item>Local repositories are not recorded (the developer's own files; their content hash is part of the cache keys).</item>
/// </list>
/// The "ios" section of the same file is not touched. Writes replay this run's changes on the section as it is on disk at
/// that moment, under a lock of their own, so that the restores of two Android target frameworks running at the same time
/// do not lose each other's records.
/// </summary>
public static class LockFile
{
    static readonly ConditionalWeakTable<JsonObject, List<Action<JsonObject>>> Pending = new();

    public static JsonObject Load(string path)
    {
        // FormatException when the file is not a lock file of this format
        var doc = Integration.LockDocument.Read(path);
        if (doc["android"] is not JsonObject) doc["android"] = new JsonObject();
        return doc;
    }

    static void Do(JsonObject doc, Action<JsonObject> op)
    {
        op(doc["android"]!.AsObject());
        Pending.GetOrCreateValue(doc).Add(op);
    }

    static List<string> Tfms(JsonObject e) => (e["targetFrameworks"] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new List<string>();

    static JsonArray Arr(IEnumerable<string> s) => new(s.Select(x => (JsonNode)x).ToArray());

    /// <summary>Compatibility form (one target framework, update mode, writing allowed).</summary>
    public static string? Check(JsonObject doc, MavenDeclaration d, JsonObject plan, out bool changed) =>
        Check(doc, d.Id, d.Coordinate, plan, "", false, true, null, out changed);

    /// <summary>
    /// null when the plan agrees with the record of <paramref name="id"/> (and <paramref name="changed"/> when a record was
    /// added, replaced or got this target framework), else why not. <paramref name="write"/> false (a build): nothing is
    /// recorded, a missing record is not an error in update mode. <paramref name="locked"/>: nothing is ever recorded, a
    /// missing record is an error.
    /// </summary>
    public static string? Check(JsonObject doc, string id, string coordinate, JsonObject plan, string tfm, bool locked, bool write,
        IReadOnlyList<string>? group, out bool changed)
    {
        changed = false;
        var android = doc["android"]!.AsObject();
        var entry = Entry(id, coordinate, plan, tfm, group);
        if (android[id] is not JsonObject e)
        {
            if (locked) return $"the lock file has no record of {id} (NativeBindingLockMode=locked records nothing)";
            if (!write) return null;
            Do(doc, a => a[id] = entry.DeepClone());
            changed = true;
            return null;
        }
        if (e["files"] is not JsonObject lockedFiles)
        {
            // the first format keyed files by URL ("artifacts"): converted when every URL it records is a file of this
            // plan with the same SHA-256 (the pins are kept, now with their repository); anything else fails closed
            if (e["artifacts"] is not JsonObject old || e["coordinate"]?.ToString() != coordinate)
                return $"the lock file's record of {id} has an older format that cannot be converted";
            var byUrl = (entry["files"] as JsonObject)!.ToDictionary(kv => UrlOf(kv.Key, FileRecord.FromJson(kv.Value).Repository), kv => FileRecord.FromJson(kv.Value).Sha256, StringComparer.Ordinal);
            foreach (var (url, sha) in old)
            {
                if (!byUrl.TryGetValue(url, out var now)) return $"the lock file (older format) records {url}, which the resolution no longer reads";
                if (now != sha?.ToString()) return $"{url} has SHA-256 {now}, the lock file records {sha}";
            }
            var oldModules = (e["modules"] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new List<string>();
            if (!oldModules.SequenceEqual((entry["modules"] as JsonArray)!.Select(x => x!.ToString())))
                return "the resolved modules differ from the lock file (older format)";
            if (locked || !write) return $"the lock file's record of {id} has an older format; a restore in update mode converts it";
            Do(doc, a => a[id] = entry.DeepClone());
            changed = true;
            return null;
        }
        var tfms = Tfms(e);
        if (e["coordinate"]?.ToString() != coordinate)
        {
            if (locked || !write) return $"the lock file records {e["coordinate"]} for {id}, the project declares {coordinate}";
            var others = tfms.Where(t => t != tfm).ToList();
            if (tfm.Length > 0 && others.Count > 0)
                return $"the Id {id} is declared as {e["coordinate"]} for {string.Join(", ", others)} and as {coordinate} for {tfm}; give the two declarations different Ids";
            Do(doc, a => a[id] = entry.DeepClone());
            changed = true;
            return null;
        }
        var g1 = string.Join(";", (e["group"] as JsonArray)?.Select(x => x!.ToString()) ?? Enumerable.Empty<string>());
        var g2 = string.Join(";", group ?? Array.Empty<string>());
        if (g1 != g2) return $"the lock file records {id} as {(g1.Length == 0 ? "one declaration" : "the group " + g1)}, now it is {(g2.Length == 0 ? "one declaration" : "the group " + g2)}";
        string? Differ(string what, string key)
        {
            var now = (entry[key] as JsonArray)!.Select(x => x!.ToString()).ToList();
            var was = (e[key] as JsonArray)?.Select(x => x!.ToString()).ToList() ?? new List<string>();
            if (now.SequenceEqual(was)) return null;
            return $"the {what} differ from the lock file (now also: {string.Join(", ", now.Except(was).Take(3))}; no longer: {string.Join(", ", was.Except(now).Take(3))})";
        }
        if (Differ("resolved modules", "modules") is { } dm) return dm;
        if (Differ("Microsoft packages", "packages") is { } dp) return dp;
        if (Differ("substitutions (Microsoft packages binding another version)", "substitutions") is { } ds) return ds;
        foreach (var (key, node) in entry["files"]!.AsObject())
        {
            var now = FileRecord.FromJson(node);
            if (lockedFiles[key] is not JsonObject l)
                return $"{key} is read from {now.Repository}, but the lock file has no record of it (a file the recorded resolution did not read)";
            var rep = l["repository"]?.ToString();
            if (rep != now.Repository) return $"{key} comes from {now.Repository}, the lock file records it from {rep}";
            var sha = l["sha256"]?.ToString();
            if (sha != now.Sha256) return $"{key} from {now.Repository} has SHA-256 {now.Sha256}, the lock file records {sha}";
        }
        if (tfm.Length > 0 && !tfms.Contains(tfm) && write && !locked)
        {
            Do(doc, a =>
            {
                if (a[id] is JsonObject x && x["coordinate"]?.ToString() == coordinate)
                    x["targetFrameworks"] = Arr(Tfms(x).Append(tfm).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal));
            });
            changed = true;
        }
        return null;
    }

    /// <summary>The URL of "group:artifact:version/file" in a remote repository (the first format's key).</summary>
    static string UrlOf(string key, string repository)
    {
        var slash = key.IndexOf('/');
        var p = key[..slash].Split(':');
        return repository + $"{p[0].Replace('.', '/')}/{p[1]}/{p[2]}/{key[(slash + 1)..]}";
    }

    static JsonObject Entry(string id, string coordinate, JsonObject plan, string tfm, IReadOnlyList<string>? group)
    {
        var modules = plan["modules"]!.AsArray().Select(m => m!["coordinate"]!.ToString()).OrderBy(x => x, StringComparer.Ordinal);
        var packages = (plan["packageReferences"] as JsonArray ?? new JsonArray()).Select(x => x!.ToString()).OrderBy(x => x, StringComparer.Ordinal);
        var subs = (plan["substitutions"] as JsonArray ?? new JsonArray()).Select(x => Substitution.FromJson(x!))
            .Select(x => $"{x.Module} -> {x.NuGet} {x.NuGetVersion} (binds {x.Binds ?? "?"}, {x.Relation})").OrderBy(x => x, StringComparer.Ordinal);
        var files = new JsonObject();
        foreach (var (k, v) in (plan["files"] as JsonObject ?? new JsonObject()).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var r = FileRecord.FromJson(v);
            if (r.IsLocal) continue;
            files[k] = new JsonObject { ["repository"] = r.Repository, ["sha256"] = r.Sha256 };
        }
        var e = new JsonObject { ["coordinate"] = coordinate };
        if (group != null) e["group"] = Arr(group);
        if (tfm.Length > 0) e["targetFrameworks"] = Arr(new[] { tfm });
        e["modules"] = Arr(modules);
        e["packages"] = Arr(packages);
        e["substitutions"] = Arr(subs);
        e["files"] = files;
        return e;
    }

    /// <summary>Compatibility form: removes the entries whose Id is not in <paramref name="ids"/>.</summary>
    public static bool Prune(JsonObject doc, IEnumerable<string> ids) => Prune(doc, ids, "", Array.Empty<string>(), false, out _);

    /// <summary>
    /// After the restore of <paramref name="tfm"/>: entries that this target framework no longer declares lose it, target
    /// frameworks the project no longer has (<paramref name="tfms"/>) are dropped, and an entry no target framework declares
    /// is removed. An entry of another target framework's declaration is never touched, so the restores of a
    /// multi-targeted project do not remove each other's records. In locked mode nothing changes; the entries that would
    /// go are returned in <paramref name="stale"/>. True when something was removed or changed.
    /// </summary>
    public static bool Prune(JsonObject doc, IEnumerable<string> ids, string tfm, IReadOnlyList<string> tfms, bool locked, out List<string> stale)
    {
        stale = new List<string>();
        var keep = ids.ToHashSet(StringComparer.Ordinal);
        var all = tfms.ToHashSet(StringComparer.Ordinal);
        var android = doc["android"]!.AsObject();
        var any = false;
        // recomputed on the entry as it is when applied (in memory now, on the section on disk when saved)
        void Apply(JsonObject a, string id, bool keepId)
        {
            if (a[id] is not JsonObject x) return;
            var l = Tfms(x).Where(t => all.Count == 0 || all.Contains(t)).ToList();
            if (!keepId) l.Remove(tfm);
            if (!keepId && (tfm.Length == 0 || l.Count == 0)) a.Remove(id);
            else if (x["targetFrameworks"] != null || l.Count > 0) x["targetFrameworks"] = Arr(l.Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal));
        }
        foreach (var (id, node) in android.ToList())
        {
            var keepId = keep.Contains(id);
            var before = node?.ToJsonString();
            var probe = new JsonObject { [id] = node?.DeepClone() };
            Apply(probe, id, keepId);
            if (probe[id]?.ToJsonString() == before) continue;
            if (locked) { if (probe[id] == null) stale.Add(id); continue; }
            Do(doc, a => Apply(a, id, keepId));
            any = true;
        }
        return any;
    }

    /// <summary>Writes this run's changes into the "android" section of the lock file as it is on disk now (every other
    /// section stays as it is): the changes are replayed on the current section under an Android writers' lock.</summary>
    public static void Save(string path, JsonObject doc)
    {
        path = Path.GetFullPath(path);
        using var mutex = Acquire(path);
        var disk = Integration.LockDocument.Read(path);
        var section = disk["android"] as JsonObject ?? new JsonObject();
        if (Pending.TryGetValue(doc, out var ops))
        {
            foreach (var op in ops) op(section);
            ops.Clear();
        }
        // sorted keys: the same lock content gives the same bytes
        var sorted = new JsonObject(section.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, kv.Value?.DeepClone())));
        doc["android"] = sorted.DeepClone();
        Integration.LockDocument.WriteSection(path, Integration.LockDocument.Android, sorted);
    }

    static FileStream Acquire(string path)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..24].ToLowerInvariant();
        var file = Path.Combine(Path.GetTempPath(), "nativebinding-lockfile-android-" + name + ".lck");
        var until = DateTime.UtcNow.AddMinutes(2);
        while (true)
        {
            try { return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < until) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) when (DateTime.UtcNow < until) { Thread.Sleep(50); }
        }
    }
}
