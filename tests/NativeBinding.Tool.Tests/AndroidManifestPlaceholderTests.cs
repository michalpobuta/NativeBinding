using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using NativeBinding.Tool.Android;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// Manifest placeholders of bundled .aar files (NB2018), bundled manifests nbtool cannot read (NB2019), and the R8
/// global options the .NET 11 SDK refuses in a library's ProGuard file (-dontobfuscate, -dontoptimize: removed from the
/// bundled copies). In-memory archives and a fake HTTPS repository; nothing goes to the network.
/// </summary>
public class AndroidManifestPlaceholderTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "nb-ph-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8]);
    public AndroidManifestPlaceholderTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    const string Repo = "https://fixture.test/m2/";

    static byte[] Zip(params (string name, string text)[] entries)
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

    const string Auth0Like = """
        <manifest xmlns:android="http://schemas.android.com/apk/res/android" package="com.example.auth">
          <application>
            <activity android:name="com.example.auth.RedirectActivity" android:exported="true">
              <intent-filter>
                <data android:host="${auth0Domain}" android:pathPrefix="/android/${applicationId}/callback" android:scheme="${auth0Scheme}" />
              </intent-filter>
            </activity>
            <meta-data android:name="x.TWO" android:value="${b}-${a}" />
          </application>
        </manifest>
        """;

    static List<ManifestPlaceholders.Use> Scan(string text) => ManifestPlaceholders.Scan(XDocument.Parse(text), text);

    [Fact]
    public void Placeholders_are_found_in_attributes_with_their_location_in_ordinal_order()
    {
        var uses = Scan(Auth0Like);
        Assert.Equal(new[]
        {
            "a|application, meta-data@value",
            "applicationId|activity com.example.auth.RedirectActivity, data@pathPrefix",
            "auth0Domain|activity com.example.auth.RedirectActivity, data@host",
            "auth0Scheme|activity com.example.auth.RedirectActivity, data@scheme",
            "b|application, meta-data@value",
        }, uses.Select(u => u.Name + "|" + u.Location).ToArray());
        // the same document in another order of attributes gives the same list
        var swapped = Auth0Like.Replace("android:host=\"${auth0Domain}\" android:pathPrefix=\"/android/${applicationId}/callback\" android:scheme=\"${auth0Scheme}\"",
                                        "android:scheme=\"${auth0Scheme}\" android:host=\"${auth0Domain}\" android:pathPrefix=\"/android/${applicationId}/callback\"");
        Assert.Equal(uses, Scan(swapped));
    }

    [Fact]
    public void A_placeholder_outside_an_attribute_is_still_a_name()
    {
        const string text = """<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="p"><!-- set ${hidden} --><application /></manifest>""";
        Assert.Equal(new[] { "hidden|not in an attribute" }, Scan(text).Select(u => u.Name + "|" + u.Location).ToArray());
    }

    [Fact]
    public void ApplicationId_is_built_in_packageName_is_not_and_supplied_names_are_compared_ordinal()
    {
        const string text = """<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="p"><application><meta-data android:name="n" android:value="${applicationId}.${packageName}.${Host}" /></application></manifest>""";
        var scans = new List<(string, List<ManifestPlaceholders.Use>)> { ("g:a:1", Scan(text)) };
        var missing = ManifestPlaceholders.Missing(scans, ManifestPlaceholders.SuppliedNames("host"));
        Assert.Equal(new[] { "Host", "packageName" }, missing.Single().uses.Select(u => u.Name).ToArray());
        Assert.Empty(ManifestPlaceholders.Missing(scans, ManifestPlaceholders.SuppliedNames("Host;packageName")));
    }

    [Fact]
    public void Supplied_names_are_the_semicolon_separated_list_the_targets_pass()
    {
        Assert.Empty(ManifestPlaceholders.SuppliedNames(null));
        Assert.Empty(ManifestPlaceholders.SuppliedNames(""));
        Assert.Equal(new[] { "a", "b" }, ManifestPlaceholders.SuppliedNames(";a;;b;a").OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void No_placeholder_gives_no_error_and_an_empty_report_field()
    {
        const string text = """<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="p"><application android:label="x" /></manifest>""";
        Assert.Empty(Scan(text));
        var aar = Path.Combine(dir, "plain.aar");
        File.WriteAllBytes(aar, Zip(("AndroidManifest.xml", text), ("classes.jar", "jar")));
        var c = AndroidHost.BundledContents(new() { (aar, "g:a:1") }, new());
        Assert.Equal("[]", c["manifestPlaceholders"]!.ToJsonString());
    }

    [Fact]
    public void The_report_lists_each_placeholder_with_its_module_and_location_and_marks_built_in_ones()
    {
        var aar = Path.Combine(dir, "auth.aar");
        File.WriteAllBytes(aar, Zip(("AndroidManifest.xml", Auth0Like), ("classes.jar", "jar")));
        var c = AndroidHost.BundledContents(new() { (aar, "com.example:auth:1.0") }, new());
        var list = c["manifestPlaceholders"]!.AsArray().Select(x => x!.ToString()).ToList();
        Assert.Contains("com.example:auth:1.0: ${applicationId} at activity com.example.auth.RedirectActivity, data@pathPrefix (built in)", list);
        Assert.Contains("com.example:auth:1.0: ${auth0Domain} at activity com.example.auth.RedirectActivity, data@host", list);
        Assert.Equal(list.OrderBy(x => x, StringComparer.Ordinal), list);
        Assert.Equal("[\"a\",\"applicationId\",\"auth0Domain\",\"auth0Scheme\",\"b\"]", c["modules"]!["com.example:auth:1.0"]!["manifestPlaceholders"]!.ToJsonString());
    }

    [Fact]
    public void The_NB2018_text_names_every_missing_placeholder_per_module_and_has_no_semicolon()
    {
        var scans = new List<(string, List<ManifestPlaceholders.Use>)>
        {
            ("com.example:z-other:2.0", Scan("""<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="z"><application><provider android:name="z.P" android:authorities="${zAuth}" /></application></manifest>""")),
            ("com.example:auth:1.0", Scan(Auth0Like)),
        };
        var missing = ManifestPlaceholders.Missing(scans, ManifestPlaceholders.SuppliedNames("a;b"));
        var text = ManifestPlaceholders.ErrorText("Auth", missing);
        Assert.Equal("Auth: com.example:auth:1.0 uses manifest placeholders that the app does not give a value for: " +
                     "auth0Domain (activity com.example.auth.RedirectActivity, data@host), auth0Scheme (activity com.example.auth.RedirectActivity, data@scheme). " +
                     "com.example:z-other:2.0 uses manifest placeholders that the app does not give a value for: zAuth (provider z.P, provider@authorities). " +
                     "The Android manifest merger needs a value for each: set the property AndroidManifestPlaceholders in the app project to name=value pairs " +
                     "separated by semicolons (for example auth0Domain=… and auth0Scheme=…). The values are the library's configuration, described in its " +
                     "documentation. NativeBinding does not choose them.", text);
        Assert.DoesNotContain(";", text);
        // a name used twice lists both places
        var twice = Scan("""<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="t"><application><meta-data android:name="1" android:value="${h}" /><service android:name="t.S" android:label="${h}" /></application></manifest>""");
        Assert.Contains("h (application, meta-data@value and service t.S, service@label)",
            ManifestPlaceholders.ErrorText("T", ManifestPlaceholders.Missing(new List<(string, List<ManifestPlaceholders.Use>)> { ("t:t:1", twice) }, new HashSet<string>())));
    }

    // ------------------------------------------------------------------ NB2019: a bundled manifest that cannot be read

    [Fact]
    public void A_bundled_manifest_that_is_not_well_formed_is_an_error_not_an_empty_report()
    {
        var aar = Path.Combine(dir, "bad.aar");
        File.WriteAllBytes(aar, Zip(("AndroidManifest.xml", "<manifest package=\"p\"><application></manifest>"), ("classes.jar", "jar")));
        var ex = Assert.Throws<BundledArchiveException>(() => AndroidHost.BundledContents(new() { (aar, "g:bad:1") }, new()));
        Assert.Equal("g:bad:1", ex.Coordinate);
        Assert.Contains("not well-formed XML", ex.Message);
        var notZip = Path.Combine(dir, "notzip.aar");
        File.WriteAllText(notZip, "not a zip");
        Assert.Contains("not a readable zip archive", Assert.Throws<BundledArchiveException>(() => AndroidHost.BundledContents(new() { (notZip, "g:nz:1") }, new())).Message);
    }

    static string Pom(string g, string a, string v, string packaging) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion>
        <groupId>{g}</groupId><artifactId>{a}</artifactId><version>{v}</version><packaging>{packaging}</packaging></project>
        """;

    static Func<string, (int, byte[]?)> Server(Dictionary<string, byte[]> files) => url =>
    {
        if (!url.StartsWith(Repo, StringComparison.Ordinal)) return (404, null);
        var rel = url[Repo.Length..];
        if (files.TryGetValue(rel, out var b)) return (200, b);
        if (rel.EndsWith(".sha512", StringComparison.Ordinal) && files.TryGetValue(rel[..^7], out var f)) return (200, Encoding.ASCII.GetBytes(Hex(SHA512.HashData(f))));
        return (404, null);
    };

    static readonly PackageSnapshot Empty = new() { Packages = new Dictionary<string, PackageSnapshot.Entry>(), Source = "", Hash = "empty" };

    /// <summary>A plan of one bundled .aar, downloaded into &lt;dir&gt;/&lt;cache&gt;/maven (AndroidCommands' layout).</summary>
    (MavenDeclaration d, JsonObject plan) PlanOf(string manifest, string cache)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["org/lib/ui/1.0/ui-1.0.pom"] = Encoding.UTF8.GetBytes(Pom("org.lib", "ui", "1.0", "aar")),
            ["org/lib/ui/1.0/ui-1.0.aar"] = Zip(("AndroidManifest.xml", manifest), ("classes.jar", "jar")),
        };
        var d = MavenDeclaration.Parse($"org.lib:ui|1.0|{Repo}", "/", out var err) ?? throw new Exception(err);
        var plan = AndroidPlan.Create(d, new MavenSource(d.Repositories, Path.Combine(dir, cache, "maven")) { FetchOverride = Server(files) }, Empty);
        Assert.Empty(plan.Errors);
        Assert.Equal("generate", plan.Mode);
        return (d, plan.ToJson());
    }

    [Fact]
    public void The_build_check_reads_bundled_manifests_from_verified_bytes_and_records_one_that_does_not_parse()
    {
        var (d, pj) = PlanOf(Auth0Like, "c1");
        var m = Assert.Single(AndroidCommands.BundledManifests(d, pj, Path.Combine(dir, "c1")));
        Assert.Equal("org.lib:ui:1.0", m.Module);
        Assert.Null(m.Unreadable);
        Assert.NotNull(m.Doc);
        var (d2, pj2) = PlanOf("<manifest package=\"p\"><application></manifest>", "c2");
        var bad = Assert.Single(AndroidCommands.BundledManifests(d2, pj2, Path.Combine(dir, "c2")));
        Assert.Null(bad.Doc);
        Assert.StartsWith("its AndroidManifest.xml is not well-formed XML (", bad.Unreadable);
    }

    [Fact]
    public void A_tampered_bundled_aar_is_an_integrity_error_before_any_placeholder_is_looked_at()
    {
        var (d, pj) = PlanOf(Auth0Like, "c3");
        var cached = Path.Combine(dir, "c3", "maven", d.Repositories[0].Id, "org/lib/ui/1.0/ui-1.0.aar");
        Assert.True(File.Exists(cached));
        File.WriteAllBytes(cached, Zip(("AndroidManifest.xml", "<manifest package=\"p\" />"), ("classes.jar", "jar")));
        Assert.Throws<IntegrityException>(() => AndroidCommands.BundledManifests(d, pj, Path.Combine(dir, "c3")));
    }

    // ------------------------------------------------------------------ R8 global options the SDK refuses

    [Fact]
    public void DontObfuscate_and_dontOptimize_are_removed_from_the_bundled_rules_and_the_rest_of_each_line_stays()
    {
        var aar = Path.Combine(dir, "r8.aar");
        File.WriteAllBytes(aar, Zip(("AndroidManifest.xml", "<manifest package=\"p\" />"), ("classes.jar", "jar"),
            ("proguard.txt", "-dontobfuscate\n-keep class a.Hidden { *; }\n-dontoptimize -keep,allowshrinking class b.** # their note\n# -dontoptimize in a comment\n-dontshrink\n")));
        var dest = Path.Combine(dir, "r8-stripped.aar");
        var removed = AndroidHost.StripConsumerRuleFileOptions(aar, dest);
        Assert.Equal(new[]
        {
            "proguard.txt:1: -dontobfuscate (" + AndroidHost.SdkRefusedReason + ")",
            "proguard.txt:3: -dontoptimize (" + AndroidHost.SdkRefusedReason + ")",
        }, removed.ToArray());
        string rules;
        using (var z = ZipFile.OpenRead(dest)) rules = new StreamReader(z.GetEntry("proguard.txt")!.Open()).ReadToEnd();
        var lines = rules.Split('\n');
        Assert.StartsWith("# removed by NativeBinding (-dontobfuscate:", lines[0]);
        Assert.Equal("-keep class a.Hidden { *; }", lines[1]);
        // since the position-based rewrite (2026-11-29) the option is blanked in place and the note follows the line
        Assert.StartsWith("-keep,allowshrinking class b.** # their note # removed by NativeBinding (-dontoptimize:", lines[2].Trim());
        Assert.Equal("# -dontoptimize in a comment", lines[3]);
        Assert.Empty(AndroidHost.SdkRefusedOptionLines(rules));
        // reported as before for the options that stay; the removed ones are not reported as still present
        var c = AndroidHost.BundledContents(new() { (dest, "g:r8:1") }, removed.Select(r => "g:r8:1: " + r).ToList());
        Assert.Equal("[\"g:r8:1: proguard.txt: -dontshrink\"]", c["consumerRuleGlobalOptions"]!.ToJsonString());
        Assert.Equal(2, c["consumerRuleFileOptions"]!.AsArray().Count);
        // a stripped copy has nothing left to strip; the same input gives the same bytes
        Assert.Empty(AndroidHost.StripConsumerRuleFileOptions(dest, Path.Combine(dir, "again.aar")));
        var dest2 = Path.Combine(dir, "r8-stripped-2.aar");
        AndroidHost.StripConsumerRuleFileOptions(aar, dest2);
        Assert.Equal(File.ReadAllBytes(dest), File.ReadAllBytes(dest2));
    }

    [Fact]
    public void The_SDKs_seven_refused_options_are_all_removed()
    {
        // dotnet/android R8.cs DisallowedLibraryProguardOptions
        foreach (var o in new[] { "-dontobfuscate", "-dontoptimize", "-dump", "-printconfiguration", "-printmapping", "-printseeds", "-printusage" })
            Assert.True(AndroidHost.FileOptions.Contains(o) || AndroidHost.SdkRefusedGlobalOptions.Contains(o), o);
    }
}
