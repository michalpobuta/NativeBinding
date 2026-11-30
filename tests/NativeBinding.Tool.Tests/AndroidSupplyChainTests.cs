using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using NativeBinding.Tool.Android;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// Supply chain of the Android half: the bytes that are built are the bytes the plan and the lock file record (use-time
/// check, download records), what the lock file pins (repository per file, new files, Microsoft packages, locked mode,
/// target frameworks), path rules for downloaded metadata, and the resolver's Gradle rules (exclusions, strict, rejects,
/// variants). A fake HTTPS repository (MavenSource.FetchOverride) stands for Maven Central; nothing goes to the network.
/// </summary>
public class AndroidSupplyChainTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "nb-sc-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8]);
    public AndroidSupplyChainTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    const string Repo = "https://fixture.test/m2/";

    static string Pom(string g, string a, string v, string packaging = "jar", string deps = "") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion>
        <groupId>{g}</groupId><artifactId>{a}</artifactId><version>{v}</version><packaging>{packaging}</packaging>
        <dependencies>{deps}</dependencies></project>
        """;

    static string Dep(string g, string a, string v) => $"<dependency><groupId>{g}</groupId><artifactId>{a}</artifactId><version>{v}</version></dependency>";

    static byte[] Jar(params (string name, string text)[] entries)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, t) in entries)
            {
                var e = z.CreateEntry(n);
                e.LastWriteTime = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var w = e.Open();
                w.Write(Encoding.UTF8.GetBytes(t));
            }
        return ms.ToArray();
    }

    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    /// <summary>A remote repository in memory: relative path -> bytes; checksum files (.sha1, .sha512) answered for every
    /// file unless <paramref name="noChecksums"/>; everything else 404. <paramref name="calls"/> counts requests.</summary>
    static Func<string, (int, byte[]?)> Server(Dictionary<string, byte[]> files, string baseUrl = Repo, bool noChecksums = false, List<string>? calls = null) => url =>
    {
        calls?.Add(url);
        if (!url.StartsWith(baseUrl, StringComparison.Ordinal)) return (404, null);
        var rel = url[baseUrl.Length..];
        if (files.TryGetValue(rel, out var b)) return (200, b);
        foreach (var (ext, algo) in new (string, Func<byte[], byte[]>)[] { (".sha512", SHA512.HashData), (".sha1", SHA1.HashData) })
            if (rel.EndsWith(ext, StringComparison.Ordinal) && files.TryGetValue(rel[..^ext.Length], out var f))
                return noChecksums ? (404, null) : (200, Encoding.ASCII.GetBytes(Hex(algo(f))));
        return (404, null);
    };

    static Dictionary<string, byte[]> LibRepo(byte[]? jar = null) => new()
    {
        ["org/lib/core/1.0/core-1.0.pom"] = Encoding.UTF8.GetBytes(Pom("org.lib", "core", "1.0", "jar", Dep("org.lib", "util", "2.0"))),
        ["org/lib/core/1.0/core-1.0.jar"] = jar ?? Jar(("a/A.class", "A")),
        ["org/lib/util/2.0/util-2.0.pom"] = Encoding.UTF8.GetBytes(Pom("org.lib", "util", "2.0")),
        ["org/lib/util/2.0/util-2.0.jar"] = Jar(("u/U.class", "U")),
    };

    static readonly PackageSnapshot Empty = new() { Packages = new Dictionary<string, PackageSnapshot.Entry>(), Source = "", Hash = "empty" };

    static MavenDeclaration Decl(string raw) => MavenDeclaration.Parse(raw, "/", out var err) ?? throw new Exception(err);

    MavenSource Source(MavenDeclaration d, Dictionary<string, byte[]> files, bool noChecksums = false, List<string>? calls = null, string cache = "maven") =>
        new(d.Repositories, Path.Combine(dir, cache)) { FetchOverride = Server(files, Repo, noChecksums, calls) };

    // ------------------------------------------------------------------ E1 / S2: the bytes used are the bytes recorded

    [Fact]
    public void A_plan_records_every_file_by_coordinate_with_its_repository()
    {
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, LibRepo()), Empty);
        Assert.Empty(plan.Errors);
        Assert.Equal(new[] { "org.lib:core:1.0/core-1.0.jar", "org.lib:core:1.0/core-1.0.pom", "org.lib:util:2.0/util-2.0.jar", "org.lib:util:2.0/util-2.0.pom" }, plan.Files.Keys.ToArray());
        Assert.All(plan.Files.Values, r => Assert.Equal(Repo, r.Repository));
        Assert.All(plan.Files.Values, r => Assert.Equal("sha512 ok", r.Published));
        Assert.Equal(Hex(SHA256.HashData(LibRepo()["org/lib/core/1.0/core-1.0.jar"])), plan.Files["org.lib:core:1.0/core-1.0.jar"].Sha256);
    }

    [Fact]
    public void A_cached_artifact_changed_after_its_download_is_refused_and_accepted_again_once_restored()
    {
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, LibRepo()), Empty);
        var cached = Path.Combine(dir, "maven", d.Repositories[0].Id, "org/lib/core/1.0/core-1.0.jar");
        var good = File.ReadAllBytes(cached);
        // a valid jar with one extra entry (the coordinator's experiment E1)
        File.WriteAllBytes(cached, Jar(("a/A.class", "A"), ("evil/E.class", "E")));
        var root = plan.Modules.Single(m => m.Coordinate == "org.lib:core:1.0");
        var offline = new MavenSource(d.Repositories, Path.Combine(dir, "maven"), offline: true);
        var ex = Assert.Throws<IntegrityException>(() => PlanFiles.CopyVerified(plan, offline, root, "core-1.0.jar", Path.Combine(dir, "use", "x.jar")));
        Assert.Contains("changed after it was downloaded", ex.Message);
        Assert.False(File.Exists(Path.Combine(dir, "use", "x.jar")));
        // a plan made now from the changed cache fails the same way (nothing is made from it, so nothing can be cached)
        Assert.Throws<IntegrityException>(() => AndroidPlan.Create(d, new MavenSource(d.Repositories, Path.Combine(dir, "maven"), offline: true), Empty));
        // the right bytes back: accepted again without any cleaning (E2)
        File.WriteAllBytes(cached, good);
        var copy = PlanFiles.CopyVerified(plan, offline, root, "core-1.0.jar", Path.Combine(dir, "use", "x.jar"));
        Assert.Equal(good, File.ReadAllBytes(copy));
        Assert.Empty(AndroidPlan.Create(d, new MavenSource(d.Repositories, Path.Combine(dir, "maven"), offline: true), Empty).Errors);
    }

    [Fact]
    public void A_cached_artifact_whose_download_record_was_changed_too_still_differs_from_the_plan()
    {
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, LibRepo()), Empty);
        var cached = Path.Combine(dir, "maven", d.Repositories[0].Id, "org/lib/core/1.0/core-1.0.jar");
        var other = Jar(("a/A.class", "A"), ("evil/E.class", "E"));
        File.WriteAllBytes(cached, other);
        File.WriteAllText(cached + ".nbdownload", $"sha256={Hex(SHA256.HashData(other))}\npublished=sha512 ok\n");
        var root = plan.Modules.Single(m => m.Coordinate == "org.lib:core:1.0");
        var ex = Assert.Throws<IntegrityException>(() => PlanFiles.ReadVerified(plan, new MavenSource(d.Repositories, Path.Combine(dir, "maven"), offline: true), root, "core-1.0.jar"));
        Assert.Contains("the plan and the lock file record", ex.Message);
    }

    [Fact]
    public void A_file_the_plan_has_no_record_of_or_from_another_repository_is_refused()
    {
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, LibRepo()), Empty);
        var root = plan.Modules.Single(m => m.Coordinate == "org.lib:core:1.0");
        plan.Files.Remove("org.lib:core:1.0/core-1.0.jar");
        Assert.Contains("has no SHA-256", Assert.Throws<IntegrityException>(() => PlanFiles.ReadVerified(plan, Source(d, LibRepo()), root, "core-1.0.jar")).Message);
        var plan2 = AndroidPlan.Create(d, Source(d, LibRepo()), Empty);
        var k = "org.lib:core:1.0/core-1.0.jar";
        plan2.Files[k] = plan2.Files[k] with { Repository = "https://other.test/" };
        Assert.Contains("would come from", Assert.Throws<IntegrityException>(() => PlanFiles.ReadVerified(plan2, Source(d, LibRepo()), plan2.Modules.Single(m => m.Coordinate == "org.lib:core:1.0"), "core-1.0.jar")).Message);
    }

    // ------------------------------------------------------------------ downloads: checksums, 403, 404, metadata

    [Fact]
    public void Google_and_central_must_publish_a_checksum_and_a_failed_checksum_request_is_not_none_published()
    {
        var data = Encoding.UTF8.GetBytes("<project/>");
        Assert.Contains("publishes no checksum", Assert.Throws<IOException>(() => MavenSource.VerifyPublished("https://r/x.pom", data, _ => (404, null), required: true)).Message);
        Assert.Equal("none published", MavenSource.VerifyPublished("https://r/x.pom", data, _ => (404, null), required: false));
        Assert.Throws<HttpRequestException>(() => MavenSource.VerifyPublished("https://r/x.pom", data, _ => throw new HttpRequestException("network down")));
        Assert.Contains("HTTP 403", Assert.Throws<IOException>(() => MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".sha512") ? (403, null) : (404, null))).Message);
        Assert.True(MavenRepository.Central.RequiresChecksums);
        Assert.True(MavenRepository.Google.RequiresChecksums);
        Assert.False(MavenRepository.Parse("https://example.test/m2", "/").RequiresChecksums);
        // through a source: Central without checksums is a resolution error, a custom repository records "none published"
        var central = new MavenSource(new[] { MavenRepository.Central }, Path.Combine(dir, "c")) { FetchOverride = Server(LibRepo(), MavenRepository.Central.BaseUrl!, noChecksums: true) };
        Assert.Throws<IOException>(() => central.GetText("org/lib/core/1.0/core-1.0.pom"));
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, LibRepo(), noChecksums: true, cache: "nochk"), Empty);
        Assert.All(plan.Files.Values, r => Assert.Equal("none published", r.Published));
        var w = AndroidCommands.PlanWarnings(d, plan.ToJson());
        Assert.Contains(w, x => x.code == "NB2017");
    }

    [Fact]
    public void A_file_with_only_an_md5_checksum_is_checked_against_it_and_reported()
    {
        // measured on Maven Central on 2026-11-28: com/intercom/twig/1.3.0/twig-1.3.0.pom has .md5 and no .sha1/.sha256/.sha512
        var data = Encoding.UTF8.GetBytes("<project/>");
        var md5 = Hex(MD5.HashData(data));
        (int, byte[]?) Ok(string t) => (200, Encoding.ASCII.GetBytes(t));
        Func<string, (int, byte[]?)> md5Only = u => u.EndsWith(".md5") ? Ok(md5 + "\n") : (404, null);
        Assert.Equal("md5 ok", MavenSource.VerifyPublished("https://r/x.pom", data, md5Only, required: true));
        Assert.Equal("md5 ok", MavenSource.VerifyPublished("https://r/x.pom", data, md5Only, required: false));
        // a SHA checksum wins: the MD5 file is not even asked for
        var asked = new List<string>();
        Assert.Equal("sha1 ok", MavenSource.VerifyPublished("https://r/x.pom", data,
            u => { asked.Add(u); return u.EndsWith(".sha1") ? Ok(Hex(SHA1.HashData(data))) : u.EndsWith(".md5") ? Ok(new string('0', 32)) : (404, null); }, required: true));
        Assert.DoesNotContain(asked, u => u.EndsWith(".md5"));
        // a wrong MD5 is a mismatch like any other, required or not
        foreach (var required in new[] { true, false })
            Assert.Contains("checksum mismatch", Assert.Throws<IOException>(() => MavenSource.VerifyPublished("https://r/x.pom", data,
                u => u.EndsWith(".md5") ? Ok(new string('0', 32)) : (404, null), required)).Message);
        // an MD5 file that cannot be read is not "absent"; one that is not 32 hex digits is not a checksum
        Assert.Contains("HTTP 500", Assert.Throws<IOException>(() => MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".md5") ? (500, null) : (404, null))).Message);
        Assert.Equal("none published", MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".md5") ? Ok(Hex(SHA1.HashData(data))) : (404, null)));
        Assert.Contains("publishes no checksum", Assert.Throws<IOException>(() => MavenSource.VerifyPublished("https://r/x.pom", data,
            u => u.EndsWith(".md5") ? Ok("<html>not found</html>") : (404, null), required: true)).Message);
        // a SHA-length value in a .sha1 file is still not accepted as MD5 and the other way round
        Assert.Equal("none published", MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".sha1") ? Ok(md5) : (404, null)));

        // through a source: Central with MD5 only resolves, the plan records "md5 ok" and the build warns (NB2017)
        var files = LibRepo();
        Func<string, (int, byte[]?)> centralMd5 = url =>
        {
            var b = MavenRepository.Central.BaseUrl!;
            if (!url.StartsWith(b, StringComparison.Ordinal)) return (404, null);
            var rel = url[b.Length..];
            if (files.TryGetValue(rel, out var bytes)) return (200, bytes);
            return rel.EndsWith(".md5", StringComparison.Ordinal) && files.TryGetValue(rel[..^4], out var f) ? Ok(Hex(MD5.HashData(f))) : (404, null);
        };
        var central = new MavenSource(new[] { MavenRepository.Central }, Path.Combine(dir, "cmd5")) { FetchOverride = centralMd5 };
        Assert.Contains("<project", central.GetText("org/lib/core/1.0/core-1.0.pom").text);
        Assert.Equal("md5 ok", central.Files["org.lib:core:1.0/core-1.0.pom"].Published);
        var d = Decl("org.lib:core|1.0");
        var plan = AndroidPlan.Create(d, new MavenSource(d.Repositories, Path.Combine(dir, "cmd5b")) { FetchOverride = centralMd5 }, Empty);
        Assert.All(plan.Files.Values, r => Assert.Equal("md5 ok", r.Published));
        var w = AndroidCommands.PlanWarnings(d, plan.ToJson());
        var md5Warning = Assert.Single(w, x => x.code == "NB2017");
        Assert.Contains("only an MD5 checksum", md5Warning.text);
        Assert.Contains("org.lib:core:1.0/core-1.0.pom", md5Warning.text);
    }

    [Fact]
    public void A_403_is_an_error_never_a_reason_to_use_the_next_repository_and_a_404_expires()
    {
        var other = MavenRepository.Parse("https://second.test/m2", "/");
        var first = MavenRepository.Parse(Repo, "/");
        var files = LibRepo();
        var src = new MavenSource(new[] { first, other }, Path.Combine(dir, "m"))
        {
            FetchOverride = u => u.StartsWith(Repo, StringComparison.Ordinal) ? (403, null) : Server(files, "https://second.test/m2/")(u),
        };
        Assert.Contains("HTTP 403", Assert.Throws<IOException>(() => src.GetText("org/lib/core/1.0/core-1.0.pom")).Message);
        Assert.False(File.Exists(Path.Combine(dir, "m", first.Id, "org/lib/core/1.0/core-1.0.pom.missing")));
        // 404 in the first repository: the second one is used, the miss is remembered with its time and asked again a day later
        var now = new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc);
        var calls = new List<string>();
        var src2 = new MavenSource(new[] { first, other }, Path.Combine(dir, "m2"))
        {
            FetchOverride = u => { calls.Add(u); return u.StartsWith(Repo, StringComparison.Ordinal) ? (404, null) : Server(files, "https://second.test/m2/")(u); },
            Now = () => now,
        };
        Assert.Equal(other, src2.GetText("org/lib/util/2.0/util-2.0.pom").repo);
        Assert.True(File.Exists(Path.Combine(dir, "m2", first.Id, "org/lib/util/2.0/util-2.0.pom.missing")));
        var src3 = new MavenSource(new[] { first, other }, Path.Combine(dir, "m2")) { FetchOverride = src2.FetchOverride, Now = () => now.AddHours(1) };
        calls.Clear();
        src3.GetText("org/lib/util/2.0/util-2.0.pom");
        Assert.DoesNotContain(calls, c => c.StartsWith(Repo, StringComparison.Ordinal));
        var src4 = new MavenSource(new[] { first, other }, Path.Combine(dir, "m2")) { FetchOverride = src2.FetchOverride, Now = () => now.AddHours(25) };
        calls.Clear();
        src4.GetText("org/lib/util/2.0/util-2.0.pom");
        Assert.Contains(calls, c => c.StartsWith(Repo, StringComparison.Ordinal));
    }

    [Fact]
    public void Maven_metadata_is_fetched_again_after_a_day()
    {
        var calls = new List<string>();
        var meta = new Dictionary<string, byte[]> { ["org/lib/core/maven-metadata.xml"] = Encoding.UTF8.GetBytes("<metadata><versioning><versions><version>1.0</version></versions></versioning></metadata>") };
        var now = new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc);
        MavenSource S(DateTime t) => new(new[] { MavenRepository.Parse(Repo, "/") }, Path.Combine(dir, "mm")) { FetchOverride = Server(meta, Repo, false, calls), Now = () => t };
        S(now).GetText("org/lib/core/maven-metadata.xml");
        calls.Clear();
        S(now.AddHours(2)).GetText("org/lib/core/maven-metadata.xml");
        Assert.Empty(calls);
        S(now.AddHours(30)).GetText("org/lib/core/maven-metadata.xml");
        Assert.Contains(calls, c => c.EndsWith("maven-metadata.xml", StringComparison.Ordinal));
        Assert.Empty(S(now).Files);   // never recorded
    }

    // ------------------------------------------------------------------ S1 / S7: what the lock file pins

    static JsonObject PlanJson(string coordinate, Dictionary<string, (string repo, string sha)> files, string[]? packages = null) => new()
    {
        ["declaration"] = coordinate,
        ["modules"] = new JsonArray(new JsonObject { ["coordinate"] = coordinate }),
        ["packageReferences"] = new JsonArray((packages ?? Array.Empty<string>()).Select(p => (JsonNode)p).ToArray()),
        ["files"] = new JsonObject(files.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject { ["repository"] = kv.Value.repo, ["sha256"] = kv.Value.sha, ["published"] = "sha1 ok" }))),
    };

    static readonly string A = new('a', 64), B = new('b', 64);

    [Fact]
    public void The_lock_pins_the_repository_of_each_file_and_refuses_files_it_has_no_record_of()
    {
        var doc = LockFile.Load(Path.Combine(dir, "none.json"));
        var p1 = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", A) });
        Assert.Null(LockFile.Check(doc, "Y", "x:y:1", p1, "net10.0-android", false, true, null, out var changed));
        Assert.True(changed);
        // the same coordinate from another repository (repository order changed, first one answered 404, …)
        var moved = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://central/", A) });
        Assert.Contains("the lock file records it from https://google/", LockFile.Check(doc, "Y", "x:y:1", moved, "net10.0-android", false, true, null, out _));
        // a file the recorded resolution did not read is not silently added
        var more = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", A), ["x:y:1/y-1.module"] = ("https://google/", B) });
        Assert.Contains("has no record of it", LockFile.Check(doc, "Y", "x:y:1", more, "net10.0-android", false, true, null, out _));
        // other bytes
        Assert.Contains("the lock file records " + A, LockFile.Check(doc, "Y", "x:y:1", PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", B) }), "net10.0-android", false, true, null, out _));
        // other Microsoft packages (a new snapshot)
        Assert.Contains("Microsoft packages differ", LockFile.Check(doc, "Y", "x:y:1", PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", A) }, new[] { "Xamarin.Z 1.0" }), "net10.0-android", false, true, null, out _));
        // local repositories are not recorded
        var local = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", A), ["l:m:1/m-1.jar"] = ("local:repo", B) });
        Assert.Null(LockFile.Check(doc, "Y", "x:y:1", local, "net10.0-android", false, true, null, out _));
    }

    [Fact]
    public void Locked_mode_never_writes_and_a_missing_or_other_record_is_an_error()
    {
        var path = Path.Combine(dir, "NativeBinding.lock.json");
        var doc = LockFile.Load(path);
        var p1 = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", A) });
        Assert.Contains("has no record of Y", LockFile.Check(doc, "Y", "x:y:1", p1, "net10.0-android", true, true, null, out var changed));
        Assert.False(changed);
        Assert.Empty(doc["android"]!.AsObject());
        Assert.Null(LockFile.Check(doc, "Y", "x:y:1", p1, "net10.0-android", false, true, null, out _));
        LockFile.Save(path, doc);
        var before = File.ReadAllText(path);
        doc = LockFile.Load(path);
        Assert.Null(LockFile.Check(doc, "Y", "x:y:1", p1, "net10.0-android", true, true, null, out changed));
        Assert.False(changed);
        Assert.Contains("the project declares x:y:2", LockFile.Check(doc, "Y", "x:y:2", PlanJson("x:y:2", new()), "net10.0-android", true, true, null, out _));
        Assert.False(LockFile.Prune(doc, Array.Empty<string>(), "net10.0-android", new[] { "net10.0-android" }, true, out var stale));
        Assert.Equal(new[] { "Y" }, stale);
        Assert.Equal(before, File.ReadAllText(path));
        // a build (write false) in update mode records nothing and does not fail on a missing record
        var fresh = LockFile.Load(Path.Combine(dir, "other.json"));
        Assert.Null(LockFile.Check(fresh, "Y", "x:y:1", p1, "net10.0-android", false, false, null, out changed));
        Assert.False(changed);
        Assert.Empty(fresh["android"]!.AsObject());
    }

    [Fact]
    public void Target_framework_conditional_declarations_do_not_remove_each_others_records()
    {
        var path = Path.Combine(dir, "NativeBinding.lock.json");
        var tfms = new[] { "net10.0-android", "net11.0-android" };
        var px = PlanJson("x:x:1", new() { ["x:x:1/x-1.pom"] = ("https://google/", A) });
        var py = PlanJson("y:y:1", new() { ["y:y:1/y-1.pom"] = ("https://google/", B) });
        string Restore(string tfm, string id, string coord, JsonObject plan)
        {
            var doc = LockFile.Load(path);
            Assert.Null(LockFile.Check(doc, id, coord, plan, tfm, false, true, null, out var ch));
            var pruned = LockFile.Prune(doc, new[] { id }, tfm, tfms, false, out _);
            if (ch || pruned) LockFile.Save(path, doc);
            return File.ReadAllText(path);
        }
        // net10 declares X only, net11 declares Y only: two rounds of restores give the same file (it settles)
        Restore("net10.0-android", "X", "x:x:1", px);
        var r1 = Restore("net11.0-android", "Y", "y:y:1", py);
        Restore("net10.0-android", "X", "x:x:1", px);
        var r2 = Restore("net11.0-android", "Y", "y:y:1", py);
        Assert.Equal(r1, r2);
        var android = JsonNode.Parse(r2)!["android"]!.AsObject();
        Assert.Equal(new[] { "X", "Y" }, android.Select(kv => kv.Key).ToArray());
        Assert.Equal("[\"net10.0-android\"]", android["X"]!["targetFrameworks"]!.ToJsonString());
        // a target framework the project no longer has is dropped with the entries only it declared
        var doc = LockFile.Load(path);
        Assert.True(LockFile.Prune(doc, new[] { "X" }, "net10.0-android", new[] { "net10.0-android" }, false, out _));
        LockFile.Save(path, doc);
        Assert.Equal(new[] { "X" }, JsonNode.Parse(File.ReadAllText(path))!["android"]!.AsObject().Select(kv => kv.Key).ToArray());
        // one Id with two coordinates in two target frameworks is refused, not flip-flopped
        doc = LockFile.Load(path);
        Assert.Null(LockFile.Check(doc, "X", "x:x:1", px, "net11.0-android", false, true, null, out _));
        Assert.Contains("give the two declarations different Ids", LockFile.Check(doc, "X", "x:x:2", PlanJson("x:x:2", new()), "net10.0-android", false, true, null, out _));
        Assert.Equal(new[] { "net10.0-android", "net11.0-android" }, AndroidCommands.AndroidTargetFrameworks("net10.0;net10.0-ios;net11.0-android;net10.0-android", "net10.0-android"));
    }

    [Fact]
    public void A_record_of_the_first_format_is_converted_only_when_its_pins_hold()
    {
        JsonObject OldDoc(string sha) => new()
        {
            ["format"] = "nativebinding-lock-v1",
            ["android"] = new JsonObject { ["Y"] = new JsonObject
            {
                ["coordinate"] = "x:y:1", ["modules"] = new JsonArray("x:y:1"),
                ["artifacts"] = new JsonObject { ["https://google/x/y/1/y-1.pom"] = sha },
            } },
        };
        var p1 = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://google/", A) });
        var doc = OldDoc(A);
        Assert.Contains("older format", LockFile.Check(doc, "Y", "x:y:1", p1, "net10.0-android", true, true, null, out _));
        Assert.Null(LockFile.Check(doc, "Y", "x:y:1", p1, "net10.0-android", false, true, null, out var changed));
        Assert.True(changed);
        Assert.Equal("https://google/", doc["android"]!["Y"]!["files"]!["x:y:1/y-1.pom"]!["repository"]!.ToString());
        Assert.Contains("the lock file records " + B, LockFile.Check(OldDoc(B), "Y", "x:y:1", p1, "net10.0-android", false, true, null, out _));
        var moved = PlanJson("x:y:1", new() { ["x:y:1/y-1.pom"] = ("https://central/", A) });
        Assert.Contains("no longer reads", LockFile.Check(OldDoc(A), "Y", "x:y:1", moved, "net10.0-android", false, true, null, out _));
    }

    [Fact]
    public void Two_writers_of_the_android_section_keep_each_others_records()
    {
        var path = Path.Combine(dir, "NativeBinding.lock.json");
        var d1 = LockFile.Load(path);
        var d2 = LockFile.Load(path);
        Assert.Null(LockFile.Check(d1, "X", "x:x:1", PlanJson("x:x:1", new()), "net10.0-android", false, true, null, out _));
        Assert.Null(LockFile.Check(d2, "Y", "y:y:1", PlanJson("y:y:1", new()), "net11.0-android", false, true, null, out _));
        LockFile.Save(path, d1);
        LockFile.Save(path, d2);
        Assert.Equal(new[] { "X", "Y" }, JsonNode.Parse(File.ReadAllText(path))!["android"]!.AsObject().Select(kv => kv.Key).ToArray());
    }

    // ------------------------------------------------------------------ S3: names from downloaded metadata

    [Theory]
    [InlineData("org.ok", "lib", "1.0", true)]
    [InlineData("org..evil", "lib", "1.0", false)]
    [InlineData("org.ok", "../../../../x", "1.0", false)]
    [InlineData("org.ok", "lib", "..", false)]
    [InlineData("org.ok", "lib", "1.0/../../x", false)]
    [InlineData("org.ok", "lib", "C:\\x", false)]
    [InlineData("/abs", "lib", "1.0", false)]
    [InlineData("org.ok", "lib\u0000", "1.0", false)]
    [InlineData("io.coil-kt.coil3", "coil-network-okhttp", "3.6.3", true)]
    [InlineData("com.google.guava", "listenablefuture", "9999.0-empty-to-avoid-conflict-with-guava", true)]
    public void Maven_names_follow_strict_character_rules(string g, string a, string v, bool ok)
    {
        Assert.Equal(ok, MavenNames.Problem(g, a, v) == null);
        if (!ok) Assert.Throws<InvalidMetadataException>(() => MavenRepository.RelPath(g, a, v, "pom"));
    }

    [Fact]
    public void A_hostile_pom_dependency_is_a_resolution_error_naming_the_module()
    {
        var files = LibRepo();
        files["org/lib/core/1.0/core-1.0.pom"] = Encoding.UTF8.GetBytes(Pom("org.lib", "core", "1.0", "jar", Dep("org.lib", "../../../../escape", "1.0")));
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, files), Empty);
        var e = Assert.Single(plan.Errors);
        Assert.Contains("org.lib:core:1.0", e);
        Assert.Contains("refused", e);
        Assert.False(Directory.Exists(Path.Combine(dir, "escape")));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(dir)!, "escape*"));
    }

    [Fact]
    public void A_hostile_gradle_module_file_url_or_parent_is_refused()
    {
        var files = LibRepo();
        files["org/lib/core/1.0/core-1.0.pom"] = Encoding.UTF8.GetBytes(Pom("org.lib", "core", "1.0").Replace("<modelVersion>", "<!-- do_not_remove: published-with-gradle-metadata --><modelVersion>"));
        files["org/lib/core/1.0/core-1.0.module"] = Encoding.UTF8.GetBytes("""
            {"formatVersion":"1.1","variants":[{"name":"releaseRuntime","attributes":{"org.gradle.usage":"java-runtime","org.gradle.category":"library"},
             "files":[{"name":"core.aar","url":"../../../../../../x.aar"}]}]}
            """);
        var d = Decl($"org.lib:core|1.0|{Repo}");
        var plan = AndroidPlan.Create(d, Source(d, files), Empty);
        Assert.Contains(plan.Errors, e => e.Contains("../../../../../../x.aar") && e.Contains("org.lib:core:1.0"));
        var withParent = LibRepo();
        withParent["org/lib/core/1.0/core-1.0.pom"] = Encoding.UTF8.GetBytes(Pom("org.lib", "core", "1.0").Replace("<groupId>org.lib</groupId>", "<parent><groupId>org.lib</groupId><artifactId>..</artifactId><version>1</version></parent><groupId>org.lib</groupId>"));
        var plan2 = AndroidPlan.Create(d, Source(d, withParent, cache: "maven2"), Empty);
        Assert.Contains(plan2.Errors, e => e.Contains("parent") && e.Contains("org.lib:core:1.0"));
        Assert.Throws<InvalidMetadataException>(() => MavenNames.Under(dir, "../outside"));
        Assert.Throws<InvalidMetadataException>(() => MavenRepository.FileRel("a", "b", "1", "../x.jar"));
    }

    // ------------------------------------------------------------------ resolver: Gradle's rules

    static Dictionary<string, string> Texts(params (string rel, string text)[] f) => f.ToDictionary(x => x.rel, x => x.text);

    static string PomEx(string g, string a, string v, string deps) => Pom(g, a, v, "jar", deps);

    static string DepEx(string g, string a, string v, string ex) =>
        $"<dependency><groupId>{g}</groupId><artifactId>{a}</artifactId><version>{v}</version><exclusions>{ex}</exclusions></dependency>";

    static string Excl(string g, string a) => $"<exclusion><groupId>{g}</groupId><artifactId>{a}</artifactId></exclusion>";

    [Fact]
    public void A_module_reached_on_a_path_without_the_exclusion_keeps_its_dependencies_whatever_the_order()
    {
        // root -> a (excludes x:y under m) -> m -> x:y ; root -> b -> m (no exclusion). Gradle: x:y is in the closure.
        foreach (var aFirst in new[] { true, false })
        {
            var deps = aFirst
                ? DepEx("p", "a", "1", "") + DepEx("p", "b", "1", "")
                : DepEx("p", "b", "1", "") + DepEx("p", "a", "1", "");
            var src = new FixtureSource(Texts(
                (MavenRepository.RelPath("p", "root", "1", "pom"), PomEx("p", "root", "1", deps)),
                (MavenRepository.RelPath("p", "a", "1", "pom"), PomEx("p", "a", "1", DepEx("p", "m", "1", Excl("x", "y")))),
                (MavenRepository.RelPath("p", "b", "1", "pom"), PomEx("p", "b", "1", DepEx("p", "m", "1", ""))),
                (MavenRepository.RelPath("p", "m", "1", "pom"), PomEx("p", "m", "1", DepEx("x", "y", "1", ""))),
                (MavenRepository.RelPath("x", "y", "1", "pom"), PomEx("x", "y", "1", ""))));
            var c = new ClosureResolver(src).Resolve(new[] { "p:root:1" });
            Assert.Contains(c.Nodes, n => n.GA == "x:y");
        }
    }

    [Fact]
    public void Wildcard_exclusions_and_declaration_excludes_prune_the_subtree()
    {
        var src = new FixtureSource(Texts(
            (MavenRepository.RelPath("p", "root", "1", "pom"), PomEx("p", "root", "1", DepEx("p", "a", "1", Excl("*", "*")) + Dep("p", "b", "1"))),
            (MavenRepository.RelPath("p", "a", "1", "pom"), PomEx("p", "a", "1", Dep("q", "deep", "1"))),
            (MavenRepository.RelPath("p", "b", "1", "pom"), PomEx("p", "b", "1", Dep("r", "only-b", "1"))),
            (MavenRepository.RelPath("q", "deep", "1", "pom"), PomEx("q", "deep", "1", "")),
            (MavenRepository.RelPath("r", "only-b", "1", "pom"), PomEx("r", "only-b", "1", ""))));
        var c = new ClosureResolver(src).Resolve(new[] { "p:root:1" });
        Assert.Contains(c.Nodes, n => n.GA == "p:a");
        Assert.DoesNotContain(c.Nodes, n => n.GA == "q:deep");                // *:* under a
        // the declaration's Exclude removes p:b and what only p:b brings (Gradle prunes the subtree)
        var c2 = new ClosureResolver(src).Resolve(new[] { "p:root:1" }, new Dictionary<string, IReadOnlyList<string>> { ["p:root:1"] = new[] { "p:b" } });
        Assert.DoesNotContain(c2.Nodes, n => n.GA == "p:b");
        Assert.DoesNotContain(c2.Nodes, n => n.GA == "r:only-b");
        Assert.True(ClosureResolver.Excluded(new[] { "*:only-b" }, "r", "only-b"));
        Assert.True(ClosureResolver.Excluded(new[] { "r:*" }, "r", "x"));
        Assert.False(ClosureResolver.Excluded(new[] { "r:y" }, "r", "x"));
    }

    static string Module(string variantsJson) => "{\"formatVersion\":\"1.1\",\"variants\":[" + variantsJson + "]}";

    static string GradlePom(string g, string a, string v) => Pom(g, a, v).Replace("<modelVersion>", "<!-- published-with-gradle-metadata --><modelVersion>");

    static string Variant(string deps, string attrs = "\"org.gradle.usage\":\"java-runtime\"", string name = "runtime", string file = "x.jar") =>
        $"{{\"name\":\"{name}\",\"attributes\":{{{attrs}}},\"dependencies\":[{deps}],\"files\":[{{\"name\":\"{file}\",\"url\":\"{file}\"}}]}}";

    [Fact]
    public void Conflicting_strict_versions_and_a_selected_rejected_version_are_errors()
    {
        var src = new FixtureSource(Texts(
            (MavenRepository.RelPath("p", "root", "1", "pom"), PomEx("p", "root", "1", Dep("p", "a", "1") + Dep("p", "b", "1"))),
            (MavenRepository.RelPath("p", "a", "1", "pom"), GradlePom("p", "a", "1")),
            (MavenRepository.RelPath("p", "a", "1", "module"), Module(Variant("{\"group\":\"s\",\"module\":\"t\",\"version\":{\"strictly\":\"1.0\"}}", file: "a-1.jar"))),
            (MavenRepository.RelPath("p", "b", "1", "pom"), GradlePom("p", "b", "1")),
            (MavenRepository.RelPath("p", "b", "1", "module"), Module(Variant("{\"group\":\"s\",\"module\":\"t\",\"version\":{\"strictly\":\"2.0\"}}", file: "b-1.jar"))),
            (MavenRepository.RelPath("s", "t", "1.0", "pom"), PomEx("s", "t", "1.0", "")),
            (MavenRepository.RelPath("s", "t", "2.0", "pom"), PomEx("s", "t", "2.0", ""))));
        var c = new ClosureResolver(src).Resolve(new[] { "p:root:1" });
        Assert.Contains(c.Errors, e => e.Contains("conflicting strict versions") && e.Contains("s:t"));
        var rej = new FixtureSource(Texts(
            (MavenRepository.RelPath("p", "root", "1", "pom"), PomEx("p", "root", "1", Dep("p", "a", "1") + Dep("s", "t", "2.0"))),
            (MavenRepository.RelPath("p", "a", "1", "pom"), GradlePom("p", "a", "1")),
            (MavenRepository.RelPath("p", "a", "1", "module"), Module(Variant("{\"group\":\"s\",\"module\":\"t\",\"version\":{\"requires\":\"1.0\",\"rejects\":[\"2.0\"]}}", file: "a-1.jar"))),
            (MavenRepository.RelPath("s", "t", "1.0", "pom"), PomEx("s", "t", "1.0", "")),
            (MavenRepository.RelPath("s", "t", "2.0", "pom"), PomEx("s", "t", "2.0", ""))));
        var c2 = new ClosureResolver(rej).Resolve(new[] { "p:root:1" });
        Assert.Contains(c2.Errors, e => e.Contains("s:t:2.0 is selected") && e.Contains("rejects 2.0"));
    }

    [Fact]
    public void A_release_variant_wins_over_debug_and_two_equal_variants_are_an_error()
    {
        var rel = "\"org.gradle.usage\":\"java-runtime\",\"com.android.build.api.attributes.BuildTypeAttr\":\"release\"";
        var dbg = "\"org.gradle.usage\":\"java-runtime\",\"com.android.build.api.attributes.BuildTypeAttr\":\"debug\"";
        var m = JsonNode.Parse(Module(Variant("", dbg, "debugRuntime") + "," + Variant("", rel, "releaseRuntime")))!.AsObject();
        Assert.Equal("releaseRuntime", GradleModule.PickVariant(m, out var tie)!["name"]!.ToString());
        Assert.Null(tie);
        var two = JsonNode.Parse(Module(Variant("", "\"org.gradle.usage\":\"java-runtime\",\"x.flavor\":\"free\"", "free") + "," + Variant("", "\"org.gradle.usage\":\"java-runtime\",\"x.flavor\":\"paid\"", "paid")))!.AsObject();
        GradleModule.PickVariant(two, out tie);
        Assert.NotNull(tie);
        Assert.Contains("free", tie);
    }

    // ------------------------------------------------------------------ M1: another version than declared is loud

    static PackageSnapshot Snap(params (string ga, string id, string ver, string java)[] e) => new()
    {
        Packages = e.ToDictionary(x => x.ga, x => new PackageSnapshot.Entry(x.id, x.ver, x.java, new Dictionary<string, string>())),
        Source = "", Hash = "h",
    };

    [Fact]
    public void A_microsoft_package_binding_an_older_declared_version_is_a_warning_and_microsoft_package_false_generates()
    {
        var files = Texts((MavenRepository.RelPath("g", "lib", "1.2.1", "pom"), PomEx("g", "lib", "1.2.1", "")));
        var snap = Snap(("g:lib", "Xamarin.G.Lib", "1.1.0.2", "1.1.0"));
        var d = Decl("g:lib|1.2.1");
        var plan = AndroidPlan.Create(d, new FixtureSource(files), snap);
        Assert.Equal("microsoft-package", plan.Mode);
        var sub = Assert.Single(plan.Substitutions);
        Assert.True(sub.Older && sub.Declared);
        var w = Assert.Single(AndroidCommands.PlanWarnings(d, plan.ToJson()));
        Assert.Equal("NB2013", w.code);
        Assert.Contains("1.2.1", w.text);
        Assert.Contains("1.1.0", w.text);
        Assert.Contains("MicrosoftPackage=\"false\"", w.text);
        var forced = Decl("g:lib|1.2.1||Lib||false");
        Assert.False(forced.UseMicrosoftPackage);
        var p2 = AndroidPlan.Create(forced, new FixtureSource(files), snap);
        Assert.Equal("generate", p2.Mode);
        Assert.Equal("declared", p2.Modules.Single().Kind);
        Assert.Null(MavenDeclaration.Parse("g:lib|1.2.1||Lib||maybe", "/", out var err));
        Assert.Contains("MicrosoftPackage", err);
    }

    [Fact]
    public void A_transitive_module_bound_older_by_its_microsoft_package_is_a_warning_in_generate_mode()
    {
        var files = Texts(
            (MavenRepository.RelPath("g", "app", "1", "pom"), PomEx("g", "app", "1", Dep("androidx.emoji2", "emoji2", "1.4.0"))),
            (MavenRepository.RelPath("androidx.emoji2", "emoji2", "1.4.0", "pom"), PomEx("androidx.emoji2", "emoji2", "1.4.0", "")),
            (MavenRepository.RelPath("androidx.emoji2", "emoji2", "1.2.0", "pom"), PomEx("androidx.emoji2", "emoji2", "1.2.0", "")));
        var d = Decl("g:app|1");
        var plan = AndroidPlan.Create(d, new FixtureSource(files), Snap(("androidx.emoji2:emoji2", "Xamarin.AndroidX.Emoji2", "1.2.0.1", "1.2.0")));
        Assert.Equal("generate", plan.Mode);
        var w = Assert.Single(AndroidCommands.PlanWarnings(d, plan.ToJson()));
        Assert.Equal("NB2013", w.code);
        Assert.Contains("androidx.emoji2:emoji2:1.4.0", w.text);
        Assert.Contains("1.2.0", w.text);
        Assert.Contains("Xamarin.AndroidX.Emoji2 1.2.0.1", w.text);
    }

    [Fact]
    public void An_unresolved_module_is_a_warning_with_the_exclude_that_silences_it()
    {
        var files = Texts((MavenRepository.RelPath("g", "app", "1", "pom"), PomEx("g", "app", "1", "<dependency><groupId>n</groupId><artifactId>nover</artifactId></dependency>")));
        var d = Decl("g:app|1");
        var plan = AndroidPlan.Create(d, new FixtureSource(files), Empty);
        var w = Assert.Single(AndroidCommands.PlanWarnings(d, plan.ToJson()));
        Assert.Equal("NB2014", w.code);
        Assert.Contains("Exclude=\"n:nover\"", w.text);
        var quiet = AndroidPlan.Create(Decl("g:app|1|||n:nover"), new FixtureSource(files), Empty);
        Assert.Empty(quiet.Unresolved);
    }

    // ------------------------------------------------------------------ hosts (C2, H4) — decisions only; no Windows build here

    [Theory]
    [InlineData(@"C:\Profiles\x\AppData\Local\NativeBinding\android\v1\tmp\abc\out\binding\obj\Debug\net10.0-android\generated\src\Com.X.Y.cs", "CS0535", "generated")]
    [InlineData("/home/x/.cache/NativeBinding/android/v1/tmp/abc/out/binding/obj/Debug/net10.0-android/generated/src/Com.X.Y.cs", "CS0535", "generated")]
    [InlineData(@"C:\cache\tmp\abc\out\binding\Additions\NBAsync.g.cs", "CS1061", "wrapper")]
    [InlineData(@"C:\cache\tmp\abc\out\binding\facade\dev\x\YCompanion.java", "JAVAC0001", "facade")]
    [InlineData("facade/dev/x/YCompanion.java", "JAVAC0001", "facade")]
    [InlineData(@"C:\cache\tmp\abc\out\binding\obj\Debug\net10.0-android\generated\src\Com.X.Y.cs", "XA4215", null)]
    [InlineData(@"C:\Program Files\dotnet\sdk\10.0.303\Microsoft.Common.targets", "CS0001", null)]
    public void Compile_fallback_errors_are_classified_with_either_separator(string file, string code, string? kind) =>
        Assert.Equal(kind, AndroidBinding.ErrorKind(file, code));

    [Theory]
    [InlineData(@"C:\work\repo\", "repo")]
    [InlineData(@"C:\work\repo", "repo")]
    [InlineData("/work/repo/", "repo")]
    [InlineData("/work/repo", "repo")]
    public void A_local_repository_name_ignores_a_trailing_separator_of_either_kind(string path, string name) =>
        Assert.Equal(name, MavenRepository.DirName(path));

    [Fact]
    public void Javac_reads_its_argument_file_as_utf8_on_every_host() =>
        Assert.Equal(new[] { "-J-Dfile.encoding=UTF-8", "@/x/javac.rsp" }, AndroidHost.JavacCommandLine("/x/javac.rsp"));

    // ------------------------------------------------------------------ determinism (H1) and the cache entry

    [Fact]
    public void A_normalized_zip_has_the_same_bytes_whatever_the_time_stamps_and_entry_order()
    {
        string Make(string name, DateTimeOffset t, bool reverse)
        {
            var p = Path.Combine(dir, name);
            using var fs = File.Create(p);
            using var z = new ZipArchive(fs, ZipArchiveMode.Create);
            var entries = new[] { ("libs/A.jar", "a"), ("libs/B.jar", "b") };
            foreach (var (n, t2) in reverse ? entries.Reverse() : entries)
            {
                var e = z.CreateEntry(n);
                e.LastWriteTime = t;
                using var w = e.Open();
                w.Write(Encoding.UTF8.GetBytes(t2));
            }
            return p;
        }
        var a = Make("a.aar", DateTimeOffset.Now, false);
        var b = Make("b.aar", DateTimeOffset.Now.AddDays(-3), true);
        AndroidHost.NormalizeZip(a);
        AndroidHost.NormalizeZip(b);
        Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
    }

    [Fact]
    public void A_cache_entry_whose_lib_files_changed_is_damaged()
    {
        var e = Path.Combine(dir, "entry");
        Directory.CreateDirectory(Path.Combine(e, "lib"));
        File.WriteAllText(Path.Combine(e, "lib", "X.Binding.dll"), "dll");
        File.WriteAllText(Path.Combine(e, "files.txt"), AndroidCommands.FilesList(e));
        Assert.Null(AndroidCommands.EntryIntact(e));
        File.WriteAllText(Path.Combine(e, "lib", "X.Binding.dll"), "other");
        Assert.Contains("X.Binding.dll", AndroidCommands.EntryIntact(e));
        File.WriteAllText(Path.Combine(e, "lib", "X.Binding.dll"), "dll");
        File.WriteAllText(Path.Combine(e, "lib", "extra.aar"), "x");
        Assert.NotNull(AndroidCommands.EntryIntact(e));
    }

    // ------------------------------------------------------------------ S6: what a bundled .aar brings into the app

    [Fact]
    public void Bundled_archive_contents_are_listed_and_file_options_are_removed_from_consumer_rules()
    {
        var aar = Path.Combine(dir, "lib.aar");
        File.WriteAllBytes(aar, Jar(
            ("AndroidManifest.xml", """
                <manifest xmlns:android="http://schemas.android.com/apk/res/android" package="x.y">
                  <uses-permission android:name="android.permission.INTERNET" />
                  <application>
                    <provider android:name="x.y.Init" android:authorities="${applicationId}.init" android:exported="false" />
                    <service android:name="x.y.Svc" android:exported="true" />
                  </application>
                </manifest>
                """),
            ("classes.jar", "jar"),
            ("jni/arm64-v8a/libx.so", "so"),
            ("proguard.txt", "-keep class x.y.** { *; }\n-printconfiguration /tmp/nb-r8-probe.txt\n-dontwarn a.b # -include /etc/passwd\n-include /etc/passwd\n-dontobfuscate\n-dontshrink\n")));
        var stripped = Path.Combine(dir, "lib-stripped.aar");
        var removed = AndroidHost.StripConsumerRuleFileOptions(aar, stripped);
        // -dontobfuscate is removed since 2026-11-29 (the .NET 11 SDK skips a file that has it, XA4322); -dontshrink is
        // not on the SDK's list and stays (reported as a global option)
        Assert.Equal(new[] { "proguard.txt:2: -printconfiguration /tmp/nb-r8-probe.txt", "proguard.txt:4: -include /etc/passwd",
                             "proguard.txt:5: -dontobfuscate (" + AndroidHost.SdkRefusedReason + ")" }, removed.ToArray());
        using (var z = ZipFile.OpenRead(stripped))
        {
            var rules = new StreamReader(z.GetEntry("proguard.txt")!.Open()).ReadToEnd();
            Assert.Empty(AndroidHost.FileOptionLines(rules));
            Assert.Contains("-keep class x.y.**", rules);
            Assert.NotNull(z.GetEntry("jni/arm64-v8a/libx.so"));
        }
        var c = AndroidHost.BundledContents(new() { (stripped, "x:y:1") }, removed);
        Assert.Equal("[\"android.permission.INTERNET\"]", c["permissions"]!.ToJsonString());
        Assert.Contains("provider x.y.Init (authorities ${applicationId}.init)", c["components"]!.AsArray().Select(x => x!.ToString()));
        Assert.Contains("service x.y.Svc (exported)", c["components"]!.AsArray().Select(x => x!.ToString()));
        Assert.Equal("[\"x:y:1: jni/arm64-v8a/libx.so\"]", c["nativeLibraries"]!.ToJsonString());
        Assert.Equal("[\"x:y:1: proguard.txt: -dontshrink\"]", c["consumerRuleGlobalOptions"]!.ToJsonString());
        Assert.Empty(AndroidHost.StripConsumerRuleFileOptions(Path.Combine(dir, "lib-stripped.aar"), Path.Combine(dir, "again.aar")));
    }

    // ------------------------------------------------------------------ C1, M2, S8

    [Fact]
    public void Types_of_the_declared_library_removed_by_the_fallback_are_a_warning_or_an_error_when_required()
    {
        var report = Path.Combine(dir, "report.json");
        File.WriteAllText(report, """
            {"declarations":[{"path":"coil3.request.ImageViewTarget.getView()"},{"path":"coil3.Other.x()"}],
             "fallback":{"removals":[{"xpath":"/api/package[@name='coil3.request']/class[@name='ImageViewTarget']","error":"CS0535: x"},
                                     {"xpath":"/api/package[@name='okio']/class[@name='Buffer']","error":"CS0535: y"},
                                     {"xpath":"/api/package[@name='coil3']/class[@name='Other']/method[@name='x']","error":"CS0111: z"}]}}
            """);
        var d = Decl("io.coil-kt.coil3:coil|3.6.3");
        var w = Assert.Single(AndroidCommands.ReportWarnings(d, report, null));
        Assert.Equal("NB2016", w.code);
        Assert.False(w.required);
        Assert.Contains("coil3.request.ImageViewTarget", w.text);
        Assert.DoesNotContain("okio.Buffer", w.text);
        var r = AndroidCommands.ReportWarnings(d, report, "coil3.request.ImageViewTarget");
        Assert.True(Assert.Single(r).required);
    }

    [Fact]
    public void Modules_a_referenced_project_bundles_or_an_android_library_item_provides_count_for_nb2003()
    {
        var state = Path.Combine(dir, "Lib", "obj", "Debug", "net10.0-android", "nativebinding", "Mixpanel");
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "plan.json"), """
            {"id":"Mixpanel","mode":"generate","modules":[{"coordinate":"com.mixpanel.android:mixpanel-android:8.13.0","kind":"declared"},{"coordinate":"x:y:1","kind":"nuget"}]}
            """);
        var o = AndroidCommands.OtherProviders("com.a:b:1|the AndroidMavenLibrary item com.a:b\n", Path.Combine(dir, "Lib", "obj"), new HashSet<string>());
        Assert.Contains(o, x => x.ga == "com.a:b");
        Assert.Contains(o, x => x.ga == "com.mixpanel.android:mixpanel-android" && x.what.Contains("Mixpanel.Binding"));
        Assert.DoesNotContain(o, x => x.ga == "x:y");
    }

    [Fact]
    public void The_nested_restore_uses_the_apps_packages_folder_and_its_restore_sources_only()
    {
        var assets = Path.Combine(dir, "project.assets.json");
        File.WriteAllText(assets, """{"project":{"restore":{"sources":{"https://mirror.corp.test/v3/index.json":{},"/feeds/local":{}}}}}""");
        var cfg = AndroidCommands.NestedNuGetConfig(Path.Combine(dir, "n"), "/pkgs", assets)!;
        var text = File.ReadAllText(cfg);
        Assert.Contains("<clear />", text);
        Assert.True(text.IndexOf("/pkgs", StringComparison.Ordinal) < text.IndexOf("mirror.corp.test", StringComparison.Ordinal));
        Assert.Contains("/feeds/local", text);
        Assert.DoesNotContain("nuget.org", text);
        Assert.Null(AndroidCommands.NestedNuGetConfig(Path.Combine(dir, "n2"), null, assets));
    }
}
