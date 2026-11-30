using System.Text.Json.Nodes;
using NativeBinding.Tool.Integration;
using Xunit;
using AndroidLock = NativeBinding.Tool.Android.LockFile;
using MavenDeclaration = NativeBinding.Tool.Android.MavenDeclaration;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// One lock file per project for both platforms (NativeBinding.lock.json): the iOS side owns the section "ios", the
/// Android side the section "android"; a write of one side keeps the other side's records byte for byte.
/// </summary>
public class LockDocumentTests
{
    static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "nb-lockdoc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static LockFile IosLock(string version)
    {
        var l = new LockFile();
        l.Declarations["Mixpanel"] = ("git https://example.invalid/mixpanel " + version + " products=Mixpanel",
            new List<Pin> { new("mixpanel", "remoteSourceControl", "https://example.invalid/mixpanel", "abc123", version, null) });
        return l;
    }

    static JsonObject AndroidPlan(string sha) => new()
    {
        ["declaration"] = "a:b:1",
        ["modules"] = new JsonArray(new JsonObject { ["coordinate"] = "a:b:1" }),
        // plan.json records files by "coordinate/file" with their repository and SHA-256
        ["files"] = new JsonObject { ["a:b:1/b-1.pom"] = new JsonObject { ["repository"] = "https://r/", ["sha256"] = sha, ["published"] = "sha512 ok" } },
    };

    [Fact]
    public void Each_platform_rewrites_only_its_own_section()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "NativeBinding.lock.json");
            var decl = MavenDeclaration.Parse("a:b|1", "/", out _)!;

            // Android first: the file has only the "android" section, and the iOS side reads it as "no iOS record"
            var doc = AndroidLock.Load(path);
            Assert.Null(AndroidLock.Check(doc, decl, AndroidPlan(new string('a', 64)), out var changed));
            Assert.True(changed);
            AndroidLock.Save(path, doc);
            var androidOnly = File.ReadAllText(path);
            Assert.Contains("\"format\": \"" + LockDocument.Format + "\"", androidOnly);
            Assert.DoesNotContain("\"ios\"", androidOnly);
            Assert.Empty(LockFile.Parse(androidOnly).Declarations);

            // iOS writes its section: the Android records are still there, unchanged
            Assert.True(IosLock("7.1.1").SaveTo(path));
            var both = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal(new[] { "format", "comment", "ios", "android" }, both.Select(kv => kv.Key).ToArray());
            Assert.Equal(JsonNode.Parse(androidOnly)!["android"]!.ToJsonString(), both["android"]!.ToJsonString());
            Assert.Equal("7.1.1", LockFile.Parse(File.ReadAllText(path)).Declarations["Mixpanel"].pins[0].Version);

            // the same content again is not a write
            Assert.False(IosLock("7.1.1").SaveTo(path));

            // Android reads the file that now has both sections: its own record still checks, other bytes still fail closed
            doc = AndroidLock.Load(path);
            Assert.Null(AndroidLock.Check(doc, decl, AndroidPlan(new string('a', 64)), out changed));
            Assert.False(changed);
            Assert.Contains("the lock file records", AndroidLock.Check(doc, decl, AndroidPlan(new string('b', 64)), out _));

            // Android prunes its declaration: its section goes, the iOS section stays byte for byte
            var iosBefore = JsonNode.Parse(File.ReadAllText(path))!["ios"]!.ToJsonString();
            Assert.True(AndroidLock.Prune(doc, Array.Empty<string>()));
            AndroidLock.Save(path, doc);
            var after = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Null(after["android"]);
            Assert.Equal(iosBefore, after["ios"]!.ToJsonString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_write_uses_the_file_as_it_is_on_disk_at_that_moment()
    {
        // the Android build loaded the document before the iOS build of the same project wrote its section
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "NativeBinding.lock.json");
            var decl = MavenDeclaration.Parse("a:b|1", "/", out _)!;
            var staleDoc = AndroidLock.Load(path);                       // no file yet
            Assert.Null(AndroidLock.Check(staleDoc, decl, AndroidPlan(new string('c', 64)), out _));
            Assert.True(IosLock("7.1.1").SaveTo(path));                  // the other platform writes in between
            AndroidLock.Save(path, staleDoc);
            var doc = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.NotNull(doc["ios"]?["declarations"]?["Mixpanel"]);
            Assert.NotNull(doc["android"]?["B"] ?? doc["android"]?[decl.Id]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_file_that_is_not_a_lock_file_is_refused_and_never_overwritten()
    {
        var dir = TempDir();
        try
        {
            var path = Path.Combine(dir, "NativeBinding.lock.json");
            foreach (var text in new[] { "{\"format\":\"other\"}", "{\"version\":1,\"android\":{}}", "[]", "not json", "{\"format\":\"" + LockDocument.Format + "\",\"ios\":[]}" })
            {
                File.WriteAllText(path, text);
                Assert.Throws<FormatException>(() => LockDocument.Read(path));
                Assert.Throws<FormatException>(() => IosLock("1").SaveTo(path));
                Assert.Throws<FormatException>(() => AndroidLock.Load(path));
                Assert.Equal(text, File.ReadAllText(path));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_same_content_gives_the_same_bytes_whatever_the_order_of_the_writes()
    {
        var dir = TempDir();
        try
        {
            var decl = MavenDeclaration.Parse("a:b|1", "/", out _)!;
            string Write(string name, bool iosFirst)
            {
                var path = Path.Combine(dir, name);
                void Android()
                {
                    var doc = AndroidLock.Load(path);
                    AndroidLock.Check(doc, decl, AndroidPlan(new string('d', 64)), out _);
                    AndroidLock.Save(path, doc);
                }
                if (iosFirst) { IosLock("2.0.0").SaveTo(path); Android(); }
                else { Android(); IosLock("2.0.0").SaveTo(path); }
                return File.ReadAllText(path);
            }
            Assert.Equal(Write("one.json", true), Write("two.json", false));
        }
        finally { Directory.Delete(dir, true); }
    }
}
