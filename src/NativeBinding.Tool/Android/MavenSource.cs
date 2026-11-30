using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace NativeBinding.Tool.Android;

/// <summary>A Maven repository: a name for the cache and reports, and either an https base URL or a local directory
/// with the standard layout (group/path/artifact/version/artifact-version.ext).</summary>
public sealed record MavenRepository(string Id, string? BaseUrl, string? LocalDir)
{
    public static readonly MavenRepository Google = new("google", "https://dl.google.com/android/maven2/", null);
    public static readonly MavenRepository Central = new("central", "https://repo1.maven.org/maven2/", null);

    /// <summary>Android Gradle projects list google() before mavenCentral(); the same order is used by default.</summary>
    public static IReadOnlyList<MavenRepository> Defaults => new[] { Google, Central };

    /// <summary>"Google", "Central", an https URL, or a directory (absolute, or relative to <paramref name="projectDir"/>).</summary>
    public static MavenRepository Parse(string spec, string projectDir)
    {
        var s = spec.Trim();
        if (s.Equals("google", StringComparison.OrdinalIgnoreCase)) return Google;
        if (s.Equals("central", StringComparison.OrdinalIgnoreCase)) return Central;
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var url = s.EndsWith('/') ? s : s + "/";
            return new MavenRepository("url-" + Short(url), url, null);
        }
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"repository '{s}': plain http is refused (use https)");
        var dir = Path.GetFullPath(Path.IsPathRooted(s) ? s : Path.Combine(projectDir, s));
        if (!Directory.Exists(dir)) throw new ArgumentException($"repository '{s}': no such directory {dir}");
        return new MavenRepository("local-" + DirName(dir), null, dir);
    }

    static string Short(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..8].ToLowerInvariant();

    /// <summary>The last segment of a directory path, with a trailing separator of either kind removed ("C:\repo\" and
    /// "/x/repo/" both give "repo"), whatever the host.</summary>
    public static string DirName(string dir)
    {
        var t = dir.TrimEnd('/', '\\');
        var cut = t.LastIndexOfAny(new[] { '/', '\\' });
        return cut < 0 ? t : t[(cut + 1)..];
    }

    /// <summary>What goes into cache keys and file records: the URL, or the directory name of a local repository (its
    /// content is hashed separately).</summary>
    public string Identity => BaseUrl ?? "local:" + DirName(LocalDir!);

    /// <summary>Google Maven and Maven Central publish a checksum next to every file: a download without one is refused.</summary>
    public bool RequiresChecksums => BaseUrl == Google.BaseUrl || BaseUrl == Central.BaseUrl;

    /// <summary>group/path/artifact/version/artifact-version.ext; the names are checked (<see cref="MavenNames"/>).</summary>
    public static string RelPath(string g, string a, string v, string ext)
    {
        MavenNames.Check(g, a, v, $"{g}:{a}:{v}");
        return $"{g.Replace('.', '/')}/{a}/{v}/{a}-{v}.{ext}";
    }

    /// <summary>A file of a version directory (a Gradle module's files[].url, or artifact-version.ext).</summary>
    public static string FileRel(string g, string a, string v, string file)
    {
        MavenNames.Check(g, a, v, $"{g}:{a}:{v}");
        if (!MavenNames.IsFileName(file)) throw new InvalidMetadataException($"{g}:{a}:{v}: file name '{file}' is not a plain file name (refused)");
        return $"{g.Replace('.', '/')}/{a}/{v}/{file}";
    }

    public static string MetadataRel(string g, string a)
    {
        MavenNames.Check(g, a, null, $"{g}:{a}");
        return $"{g.Replace('.', '/')}/{a}/maven-metadata.xml";
    }

    /// <summary>"group:artifact:version/file" of a path in the repository layout; null for maven-metadata.xml (mutable,
    /// never recorded).</summary>
    public static string? KeyOf(string rel)
    {
        var s = rel.Split('/');
        if (s.Length < 4 || s[^1] == "maven-metadata.xml") return null;
        return $"{string.Join('.', s[..^3])}:{s[^3]}:{s[^2]}/{s[^1]}";
    }
}

/// <summary>Text metadata and artifact files from an ordered list of repositories, cached on disk.</summary>
public interface IMavenSource
{
    /// <summary>The first repository that has <paramref name="rel"/>, and its text; (null, null) when none has it.</summary>
    (MavenRepository? repo, string? text) GetText(string rel);
    /// <summary>Path of a local copy of an artifact file from <paramref name="repo"/> (downloaded into the cache).</summary>
    string GetFile(MavenRepository repo, string rel);
    IReadOnlyList<string> Log { get; }
    /// <summary>Every file served so far ("group:artifact:version/file" -> repository, SHA-256, checksum check), for the
    /// plan and the lock. maven-metadata.xml (mutable) is not included.</summary>
    IReadOnlyDictionary<string, FileRecord> Files { get; }
    /// <summary>False for in-memory test sources (no artifact files).</summary>
    bool HasFiles { get; }
}

/// <summary>
/// Repositories over HTTPS or local directories. Remote text and files are cached under <c>cacheDir/&lt;repo id&gt;/</c>
/// with a download record next to each (<c>&lt;file&gt;.nbdownload</c>: SHA-256 and the checksum check); a cached file is
/// used only with its record and only when its bytes still have the recorded SHA-256 (else <see cref="IntegrityException"/>:
/// the cache was changed after the download; nothing is repaired silently). A download is checked against the checksum the
/// repository publishes next to it (.sha512, .sha256 or .sha1, the strongest found; .md5 only when none of those is
/// published, which Maven Central does for a few old files: recorded as "md5 ok", warning NB2017); a mismatch is an
/// error and nothing is cached; Google Maven and Maven Central must publish one. Only HTTP 404 means "not in this repository" (cached as
/// <c>&lt;file&gt;.missing</c> for 24 hours, as Gradle caches a missing module); 403 and every other failure is an error,
/// never a reason to try the next repository. maven-metadata.xml (mutable, used for version ranges) is fetched again
/// after 24 hours. With <see cref="Offline"/> a cache miss is an error instead of a download.
/// </summary>
public sealed class MavenSource(IReadOnlyList<MavenRepository> repos, string cacheDir, bool offline = false) : IMavenSource
{
    static readonly HttpClient Http = CreateClient();
    public static readonly TimeSpan MissingFor = TimeSpan.FromHours(24);
    readonly List<string> log = new();
    public bool Offline => offline;
    public IReadOnlyList<string> Log => log;
    public IReadOnlyList<MavenRepository> Repositories => repos;
    readonly SortedDictionary<string, FileRecord> files = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, FileRecord> Files => files;
    public bool HasFiles => true;
    /// <summary>Test hook: replaces HTTP (url -> status and bytes; an exception is a network failure).</summary>
    internal Func<string, (int status, byte[]? bytes)>? FetchOverride;
    /// <summary>Test hook: the current time (missing markers and maven-metadata.xml expire).</summary>
    internal Func<DateTime> Now = () => DateTime.UtcNow;

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    void Record(MavenRepository r, string rel, byte[] bytes, string published)
    {
        var key = MavenRepository.KeyOf(rel);
        if (key == null) return;
        var rec = new FileRecord(r.Identity, Sha(bytes), published);
        // one key, one record: the same file read twice from different places is a contradiction
        if (files.TryGetValue(key, out var have) && have != rec && (have.Repository != rec.Repository || have.Sha256 != rec.Sha256))
            throw new IntegrityException($"{key} was read twice with different results ({have.Repository} {have.Sha256} / {rec.Repository} {rec.Sha256})");
        files[key] = rec;
    }

    /// <summary>The checksum the repository publishes for <paramref name="url"/>, checked against <paramref name="bytes"/>:
    /// "sha512 ok" (or sha256/sha1); "md5 ok" when the repository publishes no SHA checksum but an MD5 one (measured on
    /// Maven Central: com/intercom/twig/1.3.0/twig-1.3.0.pom has only .md5), which proves an undamaged download and
    /// nothing more; or "none published" when every checksum URL answers 404 (or something that is not a checksum, such
    /// as an HTML page). An IOException on a mismatch, on any other HTTP failure or network error, and on
    /// "none published" when <paramref name="required"/>.</summary>
    internal static string VerifyPublished(string url, byte[] bytes, Func<string, (int status, byte[]? bytes)> fetch, bool required = false)
    {
        // strongest first; MD5 is last and is reached only when no SHA checksum is published at all
        foreach (var (ext, algo, digits) in new (string, Func<byte[], byte[]>, string)[] { (".sha512", SHA512.HashData, "{40,128}"), (".sha256", SHA256.HashData, "{40,128}"), (".sha1", SHA1.HashData, "{40,128}"), (".md5", MD5.HashData, "{32}") })
        {
            var (status, sum) = fetch(url + ext);     // a network failure throws: never read as "none published"
            if (status == 404) continue;
            if (status >= 400 || sum == null) throw new IOException($"GET {url}{ext}: HTTP {status} (a checksum that cannot be read is not treated as absent)");
            var text = Encoding.ASCII.GetString(sum).Trim();
            var expected = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";
            if (!System.Text.RegularExpressions.Regex.IsMatch(expected, "^[0-9a-f]" + digits + "$")) continue;   // not a checksum (an HTML error page)
            var actual = Convert.ToHexString(algo(bytes)).ToLowerInvariant();
            if (actual != expected) throw new IOException($"checksum mismatch for {url}: the repository publishes {ext[1..]} {expected}, the download has {actual}");
            return ext[1..] + " ok";
        }
        if (required) throw new IOException($"{url}: the repository publishes no checksum for it (.sha512, .sha256, .sha1, .md5); Google Maven and Maven Central publish one for every file, so the download is refused");
        return "none published";
    }

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("nativebinding/1");
        return c;
    }

    string CachePath(MavenRepository r, string rel) => MavenNames.Under(Path.Combine(cacheDir, r.Id), rel);

    /// <summary>The bytes of a cached file when it has a download record and still matches it; null when it is not cached
    /// (or has no record, from an older cache: it is downloaded again). IntegrityException when it was changed.</summary>
    (byte[] bytes, string published)? ReadCached(string path, bool expires)
    {
        var recPath = path + ".nbdownload";
        if (!File.Exists(path) || !File.Exists(recPath)) return null;
        var rec = File.ReadAllLines(recPath).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        if (expires && !offline && rec.TryGetValue("time", out var t) && DateTime.TryParse(t, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when) && Now() - when > MissingFor)
            return null;
        var bytes = File.ReadAllBytes(path);
        if (!rec.TryGetValue("sha256", out var sha) || Sha(bytes) != sha)
            throw new IntegrityException($"the cached file {path} was changed after it was downloaded (SHA-256 {Sha(bytes)}, downloaded {(sha ?? "?")}); " +
                                         "delete it (and its .nbdownload record) to download it again");
        return (bytes, rec.GetValueOrDefault("published") ?? "");
    }

    bool MissingMarked(string path)
    {
        var m = path + ".missing";
        if (!File.Exists(m)) return false;
        var text = File.ReadAllText(m).Trim();
        // markers of older caches have no time (and may stand for a 403): not trusted, asked again
        if (!DateTime.TryParse(text, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when) || (!offline && Now() - when > MissingFor))
        {
            File.Delete(m);
            return false;
        }
        return true;
    }

    void Store(string path, byte[] bytes, string published)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomically(path, bytes);
        WriteAtomically(path + ".nbdownload", Encoding.UTF8.GetBytes($"sha256={Sha(bytes)}\npublished={published}\ntime={Now():O}\n"));
        if (File.Exists(path + ".missing")) File.Delete(path + ".missing");
    }

    public (MavenRepository? repo, string? text) GetText(string rel)
    {
        var meta = rel.EndsWith("maven-metadata.xml", StringComparison.Ordinal);
        foreach (var r in repos)
        {
            if (r.LocalDir != null)
            {
                var lp = MavenNames.Under(r.LocalDir, rel);
                if (!File.Exists(lp)) continue;
                var lb = File.ReadAllBytes(lp);
                Record(r, rel, lb, "local");
                return (r, Encoding.UTF8.GetString(lb));
            }
            var cached = CachePath(r, rel);
            var hit = ReadCached(cached, meta);
            if (hit != null) { Record(r, rel, hit.Value.bytes, hit.Value.published); return (r, Encoding.UTF8.GetString(hit.Value.bytes)); }
            if (MissingMarked(cached)) continue;
            if (offline) throw new InvalidOperationException($"offline: {r.Id}/{rel} is not in the metadata cache {cacheDir}");
            var (status, bytes) = Fetch(r.BaseUrl + rel);
            if (status == 404)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                File.WriteAllText(cached + ".missing", Now().ToString("O") + "\n");
                continue;
            }
            if (bytes == null) throw new IOException($"GET {r.BaseUrl}{rel}: HTTP {status} (only 404 means 'not in this repository'; the next repository is not tried)");
            var check = VerifyPublished(r.BaseUrl + rel, bytes, Fetch, r.RequiresChecksums);
            Store(cached, bytes, check);
            log.Add($"GET {r.Id} {rel} ({check})");
            Record(r, rel, bytes, check);
            return (r, Encoding.UTF8.GetString(bytes));
        }
        return (null, null);
    }

    public string GetFile(MavenRepository r, string rel)
    {
        if (r.LocalDir != null)
        {
            var lp = MavenNames.Under(r.LocalDir, rel);
            if (!File.Exists(lp)) throw new FileNotFoundException($"{rel} is not in the local repository {r.LocalDir}");
            Record(r, rel, File.ReadAllBytes(lp), "local");
            return lp;
        }
        var cached = CachePath(r, rel);
        var hit = ReadCached(cached, false);
        if (hit != null) { Record(r, rel, hit.Value.bytes, hit.Value.published); return cached; }
        if (offline) throw new InvalidOperationException($"offline: {r.Id}/{rel} is not in the cache {cacheDir}");
        var (status, bytes) = Fetch(r.BaseUrl + rel);
        if (bytes == null) throw new IOException($"GET {r.BaseUrl}{rel}: HTTP {status}");
        var check = VerifyPublished(r.BaseUrl + rel, bytes, Fetch, r.RequiresChecksums);
        Store(cached, bytes, check);
        log.Add($"GET {r.Id} {rel} ({check})");
        Record(r, rel, bytes, check);
        return cached;
    }

    /// <summary>(status, bytes): bytes for 2xx, null with the status for 404 and 403; other statuses and network failures
    /// throw after two retries.</summary>
    (int status, byte[]? bytes) Fetch(string url)
    {
        if (FetchOverride != null) return FetchOverride(url);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var resp = Http.GetAsync(url).GetAwaiter().GetResult();
                var code = (int)resp.StatusCode;
                if (code == 404 || code == 403) return (code, null);
                resp.EnsureSuccessStatusCode();
                return (code, resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            }
            catch (Exception) when (attempt < 2) { Thread.Sleep(1000 * (attempt + 1)); }
        }
    }

    static void WriteAtomically(string path, byte[] bytes)
    {
        var tmp = path + "." + Environment.ProcessId + ".part";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, true);
    }
}

/// <summary>In-memory repository content for unit tests (no network): relative path -> text.</summary>
public sealed class FixtureSource(IReadOnlyDictionary<string, string> files, string repoId = "fixture") : IMavenSource
{
    readonly MavenRepository repo = new(repoId, "https://fixture.invalid/", null);
    public IReadOnlyList<string> Log => Array.Empty<string>();
    public IReadOnlyDictionary<string, FileRecord> Files { get; } = new Dictionary<string, FileRecord>();
    public bool HasFiles => false;
    public (MavenRepository? repo, string? text) GetText(string rel) => files.TryGetValue(rel, out var t) ? (repo, t) : (null, null);
    public string GetFile(MavenRepository r, string rel) => throw new NotSupportedException("fixture source has no files");
}
