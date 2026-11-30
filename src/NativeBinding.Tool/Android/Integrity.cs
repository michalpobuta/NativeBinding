using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NativeBinding.Tool.Android;

/// <summary>What a plan records about one file it was made from: the repository it came from (its identity: the https
/// URL, or "local:&lt;directory name&gt;"), the SHA-256 of its bytes, and what was checked at download time ("sha512 ok",
/// "sha1 ok", "md5 ok" when the repository publishes no SHA checksum, "none published", "local").</summary>
public sealed record FileRecord(string Repository, string Sha256, string Published)
{
    public bool IsLocal => Repository.StartsWith("local:", StringComparison.Ordinal);

    public JsonObject ToJson() => new() { ["repository"] = Repository, ["sha256"] = Sha256, ["published"] = Published };

    public static FileRecord FromJson(JsonNode? n) =>
        n is JsonObject o && o["repository"] is JsonValue r && o["sha256"] is JsonValue s
            ? new FileRecord(r.ToString(), s.ToString(), o["published"]?.ToString() ?? "")
            : throw new FormatException("a file record needs \"repository\" and \"sha256\"");
}

/// <summary>Bytes that differ from what the plan or the lock file records (NB2011).</summary>
public sealed class IntegrityException(string message) : Exception(message);

/// <summary>A group, artifact, version or file name from downloaded metadata that cannot be a Maven path segment
/// (NB2006, naming the module whose metadata has it).</summary>
public sealed class InvalidMetadataException(string message) : LookupException(message);

/// <summary>
/// Character rules for every Maven name that becomes a cache path or a URL. Downloaded POM and Gradle module files are
/// data from third parties: a group, artifact, version or file name from them is checked before it is used, so that it
/// cannot leave the repository layout ("..", separators, absolute paths, drive letters, control characters).
/// </summary>
public static class MavenNames
{
    static readonly Regex GroupRx = new(@"^[A-Za-z0-9_\-]+(\.[A-Za-z0-9_\-]+)*$");
    static readonly Regex SegmentRx = new(@"^[A-Za-z0-9_][A-Za-z0-9_.\-+]*$");

    /// <summary>null when the coordinate is safe, else what is wrong with it.</summary>
    public static string? Problem(string? g, string? a, string? v)
    {
        if (g == null || !GroupRx.IsMatch(g) || g.Length > 200) return $"group '{g}' is not a Maven group id";
        if (a == null || !Segment(a)) return $"artifact '{a}' is not a Maven artifact id";
        if (v != null && !Segment(v)) return $"version '{v}' is not a Maven version";
        return null;
    }

    /// <summary>A file name inside a version directory (Gradle module metadata files[].url / name).</summary>
    public static bool IsFileName(string? f) => f != null && Segment(f);

    static bool Segment(string s) => s.Length <= 200 && SegmentRx.IsMatch(s) && !s.Contains("..", StringComparison.Ordinal);

    public static void Check(string? g, string? a, string? v, string where)
    {
        var p = Problem(g, a, v);
        if (p != null) throw new InvalidMetadataException($"{where}: {p} (refused: it would become a cache path or a URL)");
    }

    /// <summary><paramref name="root"/> joined with <paramref name="rel"/>, refused when the result is not inside
    /// <paramref name="root"/> (defence in depth behind the character rules).</summary>
    public static string Under(string root, string rel)
    {
        var full = Path.GetFullPath(Path.Combine(root, rel));
        var r = Path.GetFullPath(root);
        r = r.EndsWith(Path.DirectorySeparatorChar) ? r : r + Path.DirectorySeparatorChar;
        if (!full.StartsWith(r, StringComparison.Ordinal))
            throw new InvalidMetadataException($"'{rel}' is not inside {root} (refused)");
        return full;
    }
}

/// <summary>
/// The use-time check of the files a binding is made from: every file that is compiled, bound, bundled or read for the
/// census is taken from the Maven cache (or a local repository), copied, and the copy's SHA-256 compared with the record
/// in the plan (which the lock file has checked). A file without a record, from another repository, or with other bytes
/// is an <see cref="IntegrityException"/> (NB2011); nothing made from it is kept.
/// </summary>
public static class PlanFiles
{
    public static string Key(string coordinate, string file) => coordinate + "/" + file;

    /// <summary>The verified bytes of <paramref name="file"/> of <paramref name="module"/>.</summary>
    public static byte[] ReadVerified(AndroidPlan plan, IMavenSource src, PlanModule module, string file)
    {
        var (repo, rec) = Expect(plan, module, file);
        var p = module.Coordinate.Split(':');
        var path = src.GetFile(repo, MavenRepository.FileRel(p[0], p[1], p[2], file));
        var bytes = File.ReadAllBytes(path);
        Compare(module, file, rec, bytes);
        return bytes;
    }

    /// <summary>Copies the verified bytes to <paramref name="dest"/> and returns it.</summary>
    public static string CopyVerified(AndroidPlan plan, IMavenSource src, PlanModule module, string file, string dest)
    {
        var bytes = ReadVerified(plan, src, module, file);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllBytes(dest, bytes);
        // the copy is what is used: compare it once more as it is on disk
        Compare(module, file, plan.Files[Key(module.Coordinate, file)], File.ReadAllBytes(dest));
        return dest;
    }

    static (MavenRepository repo, FileRecord rec) Expect(AndroidPlan plan, PlanModule module, string file)
    {
        var key = Key(module.Coordinate, file);
        if (!plan.Files.TryGetValue(key, out var rec))
            throw new IntegrityException($"{key} is used but the plan has no SHA-256 for it (the plan was made without it)");
        var repo = plan.Declaration.Repositories.FirstOrDefault(r => r.Id == module.Repo)
                   ?? throw new IntegrityException($"{key}: the plan names repository '{module.Repo}', which the declaration does not list");
        if (repo.Identity != rec.Repository)
            throw new IntegrityException($"{key} would come from {repo.Identity}, the plan records {rec.Repository}");
        return (repo, rec);
    }

    static void Compare(PlanModule module, string file, FileRecord rec, byte[] bytes)
    {
        var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (actual != rec.Sha256)
            throw new IntegrityException($"{Key(module.Coordinate, file)} from {rec.Repository} has SHA-256 {actual}, the plan and the lock file record {rec.Sha256}");
    }
}
