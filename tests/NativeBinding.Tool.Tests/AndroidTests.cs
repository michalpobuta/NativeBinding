using System.Text.Json.Nodes;
using NativeBinding.Tool.Android;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>Maven / Gradle metadata rules of the Android resolver, on small metadata fixtures (no network).</summary>
public class AndroidResolverTests
{
    static string Pom(string g, string a, string v, string deps = "", string extra = "", string packaging = "jar") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <project xmlns="http://maven.apache.org/POM/4.0.0">
          <modelVersion>4.0.0</modelVersion>
          {extra}
          <groupId>{g}</groupId><artifactId>{a}</artifactId><version>{v}</version><packaging>{packaging}</packaging>
          <dependencies>{deps}</dependencies>
        </project>
        """;

    static string Dep(string g, string a, string? v, string scope = "compile", bool optional = false, string exclusions = "") =>
        $"<dependency><groupId>{g}</groupId><artifactId>{a}</artifactId>{(v != null ? $"<version>{v}</version>" : "")}<scope>{scope}</scope>{(optional ? "<optional>true</optional>" : "")}{exclusions}</dependency>";

    static string Rel(string g, string a, string v, string ext) => MavenRepository.RelPath(g, a, v, ext);

    [Theory]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("2.0.0-rc1", "2.0.0", -1)]
    [InlineData("2.0.0-alpha02", "2.0.0-beta01", -1)]
    [InlineData("9999.0-empty-to-avoid-conflict-with-guava", "1.0", 1)]
    [InlineData("5.0.10", "5.0.9", 1)]
    public void Versions_compare_like_gradle(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(MavenVersion.Compare(a, b)));

    [Theory]
    [InlineData("1.2.0", "[1.0,2.0)", true)]
    [InlineData("2.0", "[1.0,2.0)", false)]
    [InlineData("2.10.0", "[2.10.0]", true)]
    [InlineData("2.10.1", "[2.10.0]", false)]
    [InlineData("1.7.0", "[1.0.0, 1.3.99]", false)]
    public void Ranges(string v, string range, bool inRange) => Assert.Equal(inRange, MavenVersion.InRange(v, range));

    [Fact]
    public void Pom_runtime_dependencies_follow_scopes_optional_parent_properties_and_bom_imports()
    {
        var files = new Dictionary<string, string>
        {
            [Rel("p", "parent", "1", "pom")] = Pom("p", "parent", "1", extra: "<properties><lib.version>3.1</lib.version></properties>", packaging: "pom"),
            [Rel("b", "bom", "2", "pom")] = """
                <project xmlns="http://maven.apache.org/POM/4.0.0"><groupId>b</groupId><artifactId>bom</artifactId><version>2</version><packaging>pom</packaging>
                <dependencyManagement><dependencies><dependency><groupId>m</groupId><artifactId>managed</artifactId><version>4.2</version></dependency></dependencies></dependencyManagement></project>
                """,
            [Rel("g", "lib", "1.0", "pom")] = Pom("g", "lib", "1.0",
                Dep("x", "a", "${lib.version}") + Dep("x", "test", "1", "test") + Dep("x", "prov", "1", "provided") + Dep("x", "opt", "1", optional: true)
                + Dep("x", "rt", "1", "runtime") + Dep("m", "managed", null),
                extra: "<parent><groupId>p</groupId><artifactId>parent</artifactId><version>1</version></parent>" +
                       "<dependencyManagement><dependencies><dependency><groupId>b</groupId><artifactId>bom</artifactId><version>2</version><type>pom</type><scope>import</scope></dependency></dependencies></dependencyManagement>"),
        };
        var pom = Android.Pom.Load(new FixtureSource(files), "g", "lib", "1.0");
        var deps = pom.RuntimeDeps().Select(d => $"{d.Group}:{d.Artifact}:{d.Version}").ToList();
        Assert.Equal(new[] { "x:a:3.1", "x:rt:1", "m:managed:4.2" }, deps);
    }

    [Fact]
    public void Gradle_variant_selection_prefers_androidJvm_and_accepts_undeclared_attributes()
    {
        var module = JsonNode.Parse("""
            {"variants":[
              {"name":"jvmRuntime","attributes":{"org.gradle.usage":"java-runtime","org.gradle.category":"library","org.jetbrains.kotlin.platform.type":"jvm"}},
              {"name":"androidRuntime","attributes":{"org.gradle.usage":"java-runtime","org.gradle.category":"library","org.jetbrains.kotlin.platform.type":"androidJvm"}},
              {"name":"metadata","attributes":{"org.gradle.usage":"kotlin-metadata","org.jetbrains.kotlin.platform.type":"common"}}]}
            """)!.AsObject();
        Assert.Equal("androidRuntime", GradleModule.PickVariant(module)!["name"]!.ToString());
        var undeclared = JsonNode.Parse("""{"variants":[{"name":"onlyCategory","attributes":{"org.gradle.category":"library"}},{"name":"api","attributes":{"org.gradle.usage":"java-api"}}]}""")!.AsObject();
        Assert.Equal("onlyCategory", GradleModule.PickVariant(undeclared)!["name"]!.ToString());
        var none = JsonNode.Parse("""{"variants":[{"name":"js","attributes":{"org.gradle.usage":"java-runtime","org.jetbrains.kotlin.platform.type":"js"}}]}""")!.AsObject();
        Assert.Null(GradleModule.PickVariant(none));
    }

    static Dictionary<string, string> KmpRepo() => new()
    {
        // KMP root: POM marked as published with Gradle metadata, the runtime variant is available-at the -android module
        [Rel("k", "root", "1.0", "pom")] = Pom("k", "root", "1.0", extra: "<!-- do_not_remove: published-with-gradle-metadata -->"),
        [Rel("k", "root", "1.0", "module")] = """
            {"variants":[{"name":"androidRelease","attributes":{"org.gradle.usage":"java-runtime","org.gradle.category":"library","org.jetbrains.kotlin.platform.type":"androidJvm"},
              "available-at":{"url":"../../root-android/1.0/root-android-1.0.module","group":"k","module":"root-android","version":"1.0"}}]}
            """,
        [Rel("k", "root-android", "1.0", "pom")] = Pom("k", "root-android", "1.0", extra: "<!-- do_not_remove: published-with-gradle-metadata -->"),
        [Rel("k", "root-android", "1.0", "module")] = """
            {"variants":[{"name":"release","attributes":{"org.gradle.usage":"java-runtime","org.gradle.category":"library","org.jetbrains.kotlin.platform.type":"androidJvm"},
              "dependencies":[{"group":"d","module":"lib","version":{"requires":"1.0"}},{"group":"d","module":"nover"},
                              {"group":"plat","module":"bom","version":{"requires":"5"},"attributes":{"org.gradle.category":"platform"}}],
              "files":[{"url":"root-android-1.0.aar"}]}]}
            """,
        [Rel("plat", "bom", "5", "pom")] = Pom("plat", "bom", "5", extra: "<!-- do_not_remove: published-with-gradle-metadata -->", packaging: "pom"),
        [Rel("plat", "bom", "5", "module")] = """
            {"variants":[{"name":"apiElements","attributes":{"org.gradle.usage":"java-runtime","org.gradle.category":"platform"}}]}
            """,
        [Rel("d", "lib", "1.0", "pom")] = Pom("d", "lib", "1.0", Dep("d", "leaf", "2.0")),
        [Rel("d", "lib", "1.5", "pom")] = Pom("d", "lib", "1.5", Dep("d", "leaf", "2.5")),
        [Rel("d", "leaf", "2.0", "pom")] = Pom("d", "leaf", "2.0"),
        [Rel("d", "leaf", "2.5", "pom")] = Pom("d", "leaf", "2.5"),
        [Rel("o", "other", "1", "pom")] = Pom("o", "other", "1", Dep("d", "lib", "1.5")),
    };

    [Fact]
    public void Kotlin_multiplatform_root_follows_available_at()
    {
        var c = new ClosureResolver(new FixtureSource(KmpRepo())).Resolve(new[] { "k:root:1.0" });
        var root = c.Nodes.Single(n => n.GA == "k:root");
        Assert.Equal("k:root-android:1.0", root.Info.Redirect);
        var target = c.Nodes.Single(n => n.GA == "k:root-android");
        Assert.Equal(new[] { "root-android-1.0.aar" }, target.Info.Files);
        Assert.Contains(c.Nodes, n => n.GA == "d:leaf");
    }

    [Fact]
    public void A_dependency_without_a_version_and_nothing_that_gives_one_is_listed_as_unresolved()
    {
        var c = new ClosureResolver(new FixtureSource(KmpRepo())).Resolve(new[] { "k:root:1.0" });
        Assert.Contains(c.Unresolved, u => u.module == "d:nover" && u.why.Contains("without a version"));
        Assert.DoesNotContain(c.Nodes, n => n.GA == "d:nover");
    }

    [Fact]
    public void Highest_version_wins_and_conflicts_are_recorded()
    {
        var c = new ClosureResolver(new FixtureSource(KmpRepo())).Resolve(new[] { "k:root:1.0", "o:other:1" });
        var lib = c.Nodes.Single(n => n.GA == "d:lib");
        Assert.Equal("1.5", lib.Info.Version);
        Assert.True(lib.Conflict);
        // the walk follows the selected version: leaf comes from lib 1.5
        Assert.Equal("2.5", c.Nodes.Single(n => n.GA == "d:leaf").Info.Version);
    }

    [Fact]
    public void Strictly_wins_over_higher_requests_and_constraints_raise_versions_in_the_graph()
    {
        var files = new Dictionary<string, string>
        {
            [Rel("s", "root", "1", "pom")] = Pom("s", "root", "1", extra: "<!-- published-with-gradle-metadata -->"),
            [Rel("s", "root", "1", "module")] = """
                {"variants":[{"name":"r","attributes":{"org.gradle.usage":"java-runtime"},
                  "dependencies":[{"group":"d","module":"lib","version":{"strictly":"1.0"}},{"group":"d","module":"leaf","version":{"requires":"2.0"}}],
                  "dependencyConstraints":[{"group":"d","module":"leaf","version":{"requires":"2.5"}}]}]}
                """,
            [Rel("o", "other", "1", "pom")] = Pom("o", "other", "1", Dep("d", "lib", "1.5")),
            [Rel("d", "lib", "1.0", "pom")] = Pom("d", "lib", "1.0"),
            [Rel("d", "lib", "1.5", "pom")] = Pom("d", "lib", "1.5"),
            [Rel("d", "leaf", "2.0", "pom")] = Pom("d", "leaf", "2.0"),
            [Rel("d", "leaf", "2.5", "pom")] = Pom("d", "leaf", "2.5"),
        };
        var c = new ClosureResolver(new FixtureSource(files)).Resolve(new[] { "s:root:1", "o:other:1" });
        Assert.Equal("1.0", c.Nodes.Single(n => n.GA == "d:lib").Info.Version);
        Assert.Equal("2.5", c.Nodes.Single(n => n.GA == "d:leaf").Info.Version);
    }

    [Fact]
    public void Exclusions_are_inherited_along_the_path()
    {
        var files = new Dictionary<string, string>
        {
            [Rel("e", "root", "1", "pom")] = Pom("e", "root", "1", Dep("e", "mid", "1", exclusions: "<exclusions><exclusion><groupId>d</groupId><artifactId>leaf</artifactId></exclusion></exclusions>")),
            [Rel("e", "mid", "1", "pom")] = Pom("e", "mid", "1", Dep("d", "lib", "1.0")),
            [Rel("d", "lib", "1.0", "pom")] = Pom("d", "lib", "1.0", Dep("d", "leaf", "2.0")),
            [Rel("d", "leaf", "2.0", "pom")] = Pom("d", "leaf", "2.0"),
        };
        var c = new ClosureResolver(new FixtureSource(files)).Resolve(new[] { "e:root:1" });
        Assert.DoesNotContain(c.Nodes, n => n.GA == "d:leaf");
        Assert.Contains(c.Nodes, n => n.GA == "d:lib");
    }

    [Fact]
    public void Version_ranges_are_resolved_against_maven_metadata()
    {
        var files = new Dictionary<string, string>
        {
            [Rel("r", "root", "1", "pom")] = Pom("r", "root", "1", Dep("d", "lib", "[1.0,2.0)")),
            ["d/lib/maven-metadata.xml"] = "<metadata><versioning><versions><version>1.0</version><version>1.5</version><version>2.0</version></versions></versioning></metadata>",
            [Rel("d", "lib", "1.5", "pom")] = Pom("d", "lib", "1.5"),
        };
        var c = new ClosureResolver(new FixtureSource(files)).Resolve(new[] { "r:root:1" });
        Assert.Equal("1.5", c.Nodes.Single(n => n.GA == "d:lib").Info.Version);
    }

    [Fact]
    public void A_missing_pom_is_an_error_of_that_module_not_a_guess()
    {
        var files = new Dictionary<string, string> { [Rel("r", "root", "1", "pom")] = Pom("r", "root", "1", Dep("d", "missing", "1")) };
        var c = new ClosureResolver(new FixtureSource(files)).Resolve(new[] { "r:root:1" });
        Assert.Contains("no POM", c.Nodes.Single(n => n.GA == "d:missing").Info.Error);
    }
}

/// <summary>Mapping of closure modules to Microsoft packages or bundled artifacts.</summary>
public class AndroidPlanTests
{
    static PackageSnapshot Snap(params (string ga, string id, string ver, string java)[] e) =>
        PackageSnapshot.Parse(System.Text.Encoding.UTF8.GetBytes(new JsonObject
        {
            ["source"] = "test",
            ["packages"] = new JsonObject(e.Select(x => KeyValuePair.Create(x.ga, (JsonNode?)new JsonObject { ["nuget"] = x.id, ["version"] = x.ver, ["java"] = x.java,
                ["deps"] = x.id == "Ms.Lib" ? new JsonObject { ["Xamarin.Kotlin.StdLib"] = "2.5.0" } : new JsonObject() }))),
        }.ToJsonString()));

    static MavenDeclaration Decl(string raw) => MavenDeclaration.Parse(raw, "/", out var err) ?? throw new Exception(err);

    static Dictionary<string, string> Repo() => new()
    {
        [MavenRepository.RelPath("lib", "core", "1.0", "pom")] = """
            <project xmlns="http://maven.apache.org/POM/4.0.0"><groupId>lib</groupId><artifactId>core</artifactId><version>1.0</version><packaging>aar</packaging>
            <dependencies>
              <dependency><groupId>lib</groupId><artifactId>util</artifactId><version>1.0</version></dependency>
              <dependency><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-stdlib</artifactId><version>2.1.0</version></dependency>
              <dependency><groupId>com.google.guava</groupId><artifactId>listenablefuture</artifactId><version>9999.0-empty-to-avoid-conflict-with-guava</version></dependency>
              <dependency><groupId>third</groupId><artifactId>party</artifactId><version>3</version></dependency>
            </dependencies></project>
            """,
        [MavenRepository.RelPath("lib", "util", "1.0", "pom")] = "<project><groupId>lib</groupId><artifactId>util</artifactId><version>1.0</version></project>",
        [MavenRepository.RelPath("org.jetbrains.kotlin", "kotlin-stdlib", "2.1.0", "pom")] = "<project><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-stdlib</artifactId><version>2.1.0</version></project>",
        [MavenRepository.RelPath("com.google.guava", "listenablefuture", "9999.0-empty-to-avoid-conflict-with-guava", "pom")] = "<project><groupId>com.google.guava</groupId><artifactId>listenablefuture</artifactId><version>9999.0-empty-to-avoid-conflict-with-guava</version></project>",
        [MavenRepository.RelPath("third", "party", "3", "pom")] = "<project><groupId>third</groupId><artifactId>party</artifactId><version>3</version></project>",
    };

    static readonly PackageSnapshot Snapshot = Snap(
        ("org.jetbrains.kotlin:kotlin-stdlib", "Xamarin.Kotlin.StdLib", "2.4.21", "2.4.21"),
        ("com.google.guava:listenablefuture", "Xamarin.Google.Guava.ListenableFuture", "1.0.0.32", "1.0"),
        ("ms:lib", "Ms.Lib", "1.2.0", "1.2.0"));

    [Fact]
    public void Generate_mode_references_microsoft_packages_and_bundles_the_rest()
    {
        var plan = AndroidPlan.Create(Decl("lib:core|1.0"), new FixtureSource(Repo()), Snapshot);
        Assert.Equal("generate", plan.Mode);
        Assert.Equal(new[] { ("Xamarin.Kotlin.StdLib", "2.4.21") }, plan.PackageReferences.ToArray());
        Assert.Equal(new[] { "lib:core:1.0", "lib:util:1.0", "third:party:3" }, plan.Bundled.Select(m => m.Coordinate).OrderBy(x => x).ToArray());
        Assert.Equal("declared", plan.Modules.Single(m => m.Coordinate == "lib:core:1.0").Kind);
        Assert.Equal("newer", plan.Modules.Single(m => m.Coordinate.StartsWith("org.jetbrains.kotlin:kotlin-stdlib")).Relation);
    }

    [Fact]
    public void A_microsoft_package_older_in_the_major_version_is_not_referenced_directly()
    {
        var plan = AndroidPlan.Create(Decl("lib:core|1.0"), new FixtureSource(Repo()), Snapshot);
        var lf = plan.Modules.Single(m => m.Coordinate.StartsWith("com.google.guava:listenablefuture"));
        Assert.Equal("older-major", lf.Relation);
        Assert.StartsWith("not referenced directly", lf.Note);
        Assert.DoesNotContain(plan.PackageReferences, p => p.id == "Xamarin.Google.Guava.ListenableFuture");
    }

    [Fact]
    public void A_declared_library_microsoft_binds_is_referenced_and_nothing_is_generated()
    {
        var files = new Dictionary<string, string> { [MavenRepository.RelPath("ms", "lib", "1.3.0", "pom")] = "<project><groupId>ms</groupId><artifactId>lib</artifactId><version>1.3.0</version></project>" };
        var plan = AndroidPlan.Create(Decl("ms:lib|1.3.0"), new FixtureSource(files), Snapshot);
        Assert.Equal("microsoft-package", plan.Mode);
        Assert.Equal(new[] { ("Ms.Lib", "1.2.0") }, plan.PackageReferences.ToArray());
        Assert.Empty(plan.Bundled);
        Assert.Equal("older", plan.Modules.Single().Relation);
    }

    [Fact]
    public void A_dependency_the_bound_newer_version_dropped_is_left_out()
    {
        // kotlin-parcelize-runtime 2.2.0 depends on kotlin-android-extensions-runtime; 2.4.21 (what Microsoft binds) does not
        static string P(string a, string v, string deps = "") =>
            $"<project><groupId>k</groupId><artifactId>{a}</artifactId><version>{v}</version><dependencies>{deps}</dependencies></project>";
        static string D(string a, string v) => $"<dependency><groupId>k</groupId><artifactId>{a}</artifactId><version>{v}</version></dependency>";
        var files = new Dictionary<string, string>
        {
            [MavenRepository.RelPath("lib", "core", "1.0", "pom")] = "<project><groupId>lib</groupId><artifactId>core</artifactId><version>1.0</version><dependencies>" +
                "<dependency><groupId>k</groupId><artifactId>parcelize</artifactId><version>2.2.0</version></dependency></dependencies></project>",
            [MavenRepository.RelPath("k", "parcelize", "2.2.0", "pom")] = P("parcelize", "2.2.0", D("extensions", "2.2.0")),
            [MavenRepository.RelPath("k", "parcelize", "2.4.21", "pom")] = P("parcelize", "2.4.21"),
            [MavenRepository.RelPath("k", "extensions", "2.2.0", "pom")] = P("extensions", "2.2.0"),
        };
        var snap = Snap(("k:parcelize", "Parcelize", "2.4.21", "2.4.21"), ("k:extensions", "Extensions", "2.2.10", "2.2.10"));
        var plan = AndroidPlan.Create(Decl("lib:core|1.0"), new FixtureSource(files), snap);
        Assert.Equal(new[] { ("Parcelize", "2.4.21") }, plan.PackageReferences.ToArray());
        Assert.StartsWith("not referenced: k:parcelize:2.4.21", plan.Modules.Single(m => m.Coordinate == "k:extensions:2.2.0").Note);
        Assert.Equal(new[] { "lib:core:1.0" }, plan.Bundled.Select(m => m.Coordinate).ToArray());
    }

    [Fact]
    public void A_direct_reference_is_raised_to_what_another_referenced_package_needs()
    {
        var plan = AndroidPlan.Create(Decl("lib:core|1.0"), new FixtureSource(Repo()), Snapshot);
        plan.Modules.Add(new PlanModule { Coordinate = "ms:lib:1.2.0", Kind = "nuget", NuGet = "Ms.Lib", NuGetVersion = "1.2.0" });
        plan.ComputeReferences(Snapshot);
        Assert.Contains(("Xamarin.Kotlin.StdLib", "2.5.0"), plan.PackageReferences);
    }

    [Fact]
    public void Excluded_modules_leave_the_plan()
    {
        var plan = AndroidPlan.Create(Decl("lib:core|1.0||Core|third:party"), new FixtureSource(Repo()), Snapshot);
        Assert.DoesNotContain(plan.Modules, m => m.Coordinate.StartsWith("third:party"));
        Assert.Equal("Core", plan.Declaration.Id);
    }

    [Fact]
    public void Plan_json_is_deterministic()
    {
        var a = AndroidPlan.Text(AndroidPlan.Create(Decl("lib:core|1.0"), new FixtureSource(Repo()), Snapshot).ToJson());
        var b = AndroidPlan.Text(AndroidPlan.Create(Decl("lib:core|1.0"), new FixtureSource(Repo()), Snapshot).ToJson());
        Assert.Equal(a, b);
    }

    [Theory]
    [InlineData("okhttp|5.5.1", "group:artifact")]
    [InlineData("com.x:y|", "Version is required")]
    [InlineData("com.x:y|[1.0,2.0)", "not an exact release version")]
    [InlineData("com.x:y|1.0-SNAPSHOT", "not an exact release version")]
    [InlineData("com.x:y|1.0|http://example.com/m2", "plain http is refused")]
    [InlineData("com.x:y|1.0||9bad", "not a valid C# identifier")]
    [InlineData("com.x:y|1.0|||nogroup", "must be group:artifact")]
    public void Invalid_declarations_are_refused(string raw, string message)
    {
        Assert.Null(MavenDeclaration.Parse(raw, "/", out var err));
        Assert.Contains(message, err);
    }

    [Theory]
    [InlineData("mixpanel-android", "MixpanelAndroid")]
    [InlineData("okhttp", "Okhttp")]
    [InlineData("play-services-maps", "PlayServicesMaps")]
    public void Id_is_derived_from_the_artifact(string artifact, string id) => Assert.Equal(id, MavenDeclaration.DeriveId(artifact));

    [Fact]
    public void Embedded_snapshot_maps_known_artifacts_to_published_versions()
    {
        var s = PackageSnapshot.Embedded();
        Assert.True(s.Packages.Count > 600);
        Assert.Equal("Square.OkHttp3", s.Packages["com.squareup.okhttp3:okhttp"].NuGet);
        // config.json on main named 118.12.0.1 (not published on 2026-11-27); the snapshot holds the published version
        Assert.Equal("118.12.0", s.Packages["com.google.android.gms:play-services-basement"].Version);
    }
}

/// <summary>Companion facade, project generation and the compile-fallback helpers.</summary>
public class AndroidGenerationTests
{
    static string Fixture(string name) => Path.Combine(Fixtures.TestDir(), "AndroidFixtures", name);
    static string Golden(string name) => Path.Combine(Fixtures.GoldenDir("Android"), name);

    static void AssertGolden(string name, string actual)
    {
        var path = Golden(name);
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual);
        }
        Assert.True(File.Exists(path), $"golden file {path} is missing (UPDATE_GOLDEN=1 creates it)");
        Assert.Equal(File.ReadAllText(path), actual);
    }

    [Fact]
    public void Companion_shape_gets_a_static_facade_golden()
    {
        var census = JsonNode.Parse(File.ReadAllText(Fixture("greeter-census.json")))!.AsObject();
        var f = CompanionFacade.Generate(census, new HashSet<string>());
        var r = Assert.Single(f);
        Assert.Equal("dev/nbexp/greeter/GreeterCompanion.java", r.FileName);
        Assert.Equal(new[] { "create", "join", "version" }, r.Methods.Select(m => m.Name).ToArray());
        AssertGolden("GreeterCompanion.java", r.Source);
        // deterministic, and a method the fallback dropped is left out
        Assert.Equal(r.Source, CompanionFacade.Generate(census, new HashSet<string>()).Single().Source);
        var without = CompanionFacade.Generate(census, new HashSet<string> { "dev/nbexp/greeter/Greeter$Companion#join(Ljava/lang/String;Ljava/lang/String;)Ljava/lang/String;" }).Single();
        Assert.DoesNotContain("join(", without.Source);
    }

    [Fact]
    public void Binding_project_golden()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb-android-proj-" + Environment.ProcessId);
        try
        {
            var decl = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central", "/", out _) ?? throw new Exception();
            var plan = new AndroidPlan
            {
                Declaration = decl with { Repositories = new[] { MavenRepository.Central } }, Mode = "generate",
                Modules = new List<PlanModule>
                {
                    new() { Coordinate = "dev.nbexp.fixture:greeter:1.0.0", Kind = "declared", Bind = true },
                    new() { Coordinate = "org.jetbrains.kotlin:kotlin-stdlib:2.1.0", Kind = "nuget", NuGet = "Xamarin.Kotlin.StdLib", NuGetVersion = "2.4.21" },
                },
                Unresolved = new(), Errors = new(), Redirects = new(), SnapshotHash = "x", PackageReferences = new() { ("Xamarin.Kotlin.StdLib", "2.4.21") },
            };
            var b = new AndroidBinding(new AndroidBindingOptions { Plan = plan, Source = new FixtureSource(new Dictionary<string, string>()), OutDir = dir, PackagesDir = "/packages", SdkVersion = "10.0.303" });
            var census = JsonNode.Parse(File.ReadAllText(Fixture("greeter-census.json")))!.AsObject();
            b.WriteProject(new() { ("/m2/greeter-1.0.0.jar", "dev.nbexp.fixture:greeter:1.0.0", true, true) }, CompanionFacade.Generate(census, new HashSet<string>()));
            AssertGolden("Greeter.Binding.csproj", File.ReadAllText(Path.Combine(dir, "binding", "Greeter.Binding.csproj")));
            AssertGolden("Metadata.xml", File.ReadAllText(Path.Combine(dir, "binding", "Transforms", "Metadata.xml")));
            Assert.True(File.Exists(Path.Combine(dir, "binding", "facade", "dev", "nbexp", "greeter", "GreeterCompanion.java")));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Generated_keys_follow_nested_types()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb-android-keys-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "A.cs"), """
                namespace Dev {
                	[global::Android.Runtime.Register ("dev/Outer", DoNotGenerateAcw=true)]
                	public partial class Outer : global::Java.Lang.Object {
                		[Register ("NAME")]
                		public static string Name { get; }
                		[global::Android.Runtime.Register ("dev/Outer$Inner", DoNotGenerateAcw=true)]
                		public sealed partial class Inner : global::Java.Lang.Object {
                			[Register ("go", "()V", "")]
                			public void Go () { }
                		}
                		[Register (".ctor", "(I)V", "")]
                		public Outer (int x) { }
                	}
                }
                """);
            var keys = AndroidBinding.GeneratedKeys(dir);
            Assert.Contains(("dev/Outer", "NAME", "field"), keys);
            Assert.Contains(("dev/Outer$Inner", "go", "()V"), keys);
            Assert.Contains(("dev/Outer", "<init>", "(I)V"), keys);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("Object", "Java.Lang.Object")]
    [InlineData("Object[]", "Java.Lang.Object[]")]
    [InlineData("Java.Lang.Object?", "Java.Lang.Object")]
    [InlineData("IList", null)]
    public void Covariant_return_repair_qualifies_the_interface_return_type(string t, string? expected) => Assert.Equal(expected, AndroidBinding.Qualify(t));

    [Fact]
    public void Covariant_return_repair_finds_the_member_below_the_class_declaration()
    {
        var f = Path.Combine(Path.GetTempPath(), "nb-android-cs-" + Environment.ProcessId + ".cs");
        File.WriteAllLines(f, new[]
        {
            "	// Metadata.xml XPath class reference: path=\"/api/package[@name='p']/class[@name='X.Creator']\"",
            "	public sealed partial class Creator : Java.Lang.Object, global::Android.OS.IParcelableCreator {",
            "		// Metadata.xml XPath method reference: path=\"/api/package[@name='p']/class[@name='X.Creator']/method[@name='createFromParcel' and count(parameter)=1]\"",
            "		[Register (\"createFromParcel\", \"(Landroid/os/Parcel;)Lp/X;\", \"\")]",
            "		public unsafe global::P.X CreateFromParcel (global::Android.OS.Parcel p0) { return null; }",
            "	}",
        });
        try
        {
            Assert.Equal("/api/package[@name='p']/class[@name='X.Creator']/method[@name='createFromParcel' and count(parameter)=1]", AndroidBinding.MemberXPath(f, 2, "CreateFromParcel"));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Namespace_clash_repair_finds_the_java_package_of_a_namespace()
    {
        var f = Path.Combine(Path.GetTempPath(), "nb-android-api-" + Environment.ProcessId + ".xml");
        File.WriteAllText(f, "<api><package name=\"com.auth0.android\" /><package name=\"com.auth0.android.auth0\" /></api>");
        try
        {
            Assert.Equal("com.auth0.android.auth0", AndroidBinding.PackageFor(f, "Com.Auth0.Android.Auth0"));
            Assert.Null(AndroidBinding.PackageFor(f, "Com.Other"));
        }
        finally { File.Delete(f); }
    }
}

/// <summary>Phase 2: coroutine facades (Java helper, C# runtime, Async wrappers) and the census of suspend shapes.</summary>
public class AndroidCoroutineTests
{
    static string Fixture(string name) => Path.Combine(Fixtures.TestDir(), "AndroidFixtures", name);
    static string Golden(string name) => Path.Combine(Fixtures.GoldenDir("Android"), name);

    static void AssertGolden(string name, string actual)
    {
        var path = Golden(name);
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1") { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, actual); }
        Assert.True(File.Exists(path), $"golden file {path} is missing (UPDATE_GOLDEN=1 creates it)");
        Assert.Equal(File.ReadAllText(path), actual);
    }

    static Dictionary<string, string?> SuspendMembers(JsonObject census)
    {
        var d = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var c in census["classes"]!.AsArray())
            foreach (var m in c!["members"]!.AsArray())
                if (m!["tags"]!.AsArray().Any(t => t!.ToString() == "suspend") && m["disposition"]?.ToString() != "excluded")
                    d[c["jvm"] + "#" + m["jvm"]] = m["kotlinReturn"]?.ToString();
        return d;
    }

    [Fact]
    public void Java_methods_in_the_suspend_shape_are_suspend_functions_in_the_census()
    {
        var census = JsonNode.Parse(File.ReadAllText(Fixture("coroutines-census.json")))!.AsObject();
        var s = SuspendMembers(census);
        Assert.Equal(7, s.Count);
        Assert.Contains("dev/nbexp/coroutines/Async#delayedSum(IIJLkotlin/coroutines/Continuation;)Ljava/lang/Object;", s.Keys);
        Assert.All(s.Values, v => Assert.Null(v));   // no Kotlin metadata, so no typed result
    }

    [Fact]
    public void Async_wrappers_golden()
    {
        var census = JsonNode.Parse(File.ReadAllText(Fixture("coroutines-census.json")))!.AsObject();
        var members = CoroutineFacade.GeneratedMembers(Fixture("coroutines-generated"));
        CoroutineFacade.UseNamespace("Coroutines");
        var w = CoroutineFacade.Wrappers("Coroutines", members, SuspendMembers(census), new HashSet<string>());
        Assert.Equal(7, w.Count);
        Assert.All(w, x => Assert.EndsWith("Async", x.CSharpName));
        AssertGolden("NBAsync.g.cs", string.Concat(w.Select(x => x.Text)));
        var skipped = CoroutineFacade.Wrappers("Coroutines", members, SuspendMembers(census), new HashSet<string> { w[0].Key });
        Assert.Equal(6, skipped.Count);
    }

    [Fact]
    public void Kotlin_result_types_give_typed_tasks()
    {
        var members = new List<CoroutineFacade.GeneratedMember>
        {
            new("p/Api", "count", "(Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "P", new List<(string, string)> { ("class", "Api") },
                "public unsafe global::Java.Lang.Object? Count (global::Kotlin.Coroutines.IContinuation _completion)"),
            new("p/Api", "name", "(ILkotlin/coroutines/Continuation;)Ljava/lang/Object;", "P", new List<(string, string)> { ("class", "Api") },
                "public unsafe global::Java.Lang.Object? Name (int id, global::Kotlin.Coroutines.IContinuation _completion)"),
            new("p/Api", "refresh", "(Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "P", new List<(string, string)> { ("class", "Api") },
                "public unsafe global::Java.Lang.Object? Refresh (global::Kotlin.Coroutines.IContinuation _completion)"),
            new("p/Source", "load", "(Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", "P", new List<(string, string)> { ("interface", "ISource") },
                "global::Java.Lang.Object? Load (global::Kotlin.Coroutines.IContinuation p0);"),
        };
        CoroutineFacade.UseNamespace("Lib");
        var w = CoroutineFacade.Wrappers("Lib", members, new Dictionary<string, string?>
        {
            ["p/Api#count(Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = "kotlin/Int",
            ["p/Api#name(ILkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = "kotlin/String?",
            ["p/Api#refresh(Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = "kotlin/Unit",
            ["p/Source#load(Lkotlin/coroutines/Continuation;)Ljava/lang/Object;"] = "p/Api",
        }, new HashSet<string>());
        Assert.Contains("Task<int> CountAsync (global::System.Threading.CancellationToken cancellationToken = default)", w.Single(x => x.Member == "count").Text);
        Assert.Contains("Task<string?> NameAsync (int id, global::System.Threading.CancellationToken cancellationToken = default)", w.Single(x => x.Member == "name").Text);
        Assert.Contains("global::System.Threading.Tasks.Task RefreshAsync (", w.Single(x => x.Member == "refresh").Text);
        // an interface member becomes an extension method returning the bound class
        var load = w.Single(x => x.Member == "load").Text;
        Assert.Contains("public static global::System.Threading.Tasks.Task<global::P.Api> LoadAsync (this global::P.ISource self, global::System.Threading.CancellationToken cancellationToken = default)", load);
    }

    [Fact]
    public void Java_helper_and_runtime_golden()
    {
        AssertGolden("NBCoroutines.java", CoroutineFacade.JavaHelper("Coroutines", kotlinx: true));
        AssertGolden("NBCoroutines.cs", CoroutineFacade.CSharpRuntime("Coroutines", kotlinx: true));
        Assert.DoesNotContain("JobKt", CoroutineFacade.JavaHelper("Plain", kotlinx: false));
        Assert.DoesNotContain("AsAsyncEnumerable", CoroutineFacade.CSharpRuntime("Plain", kotlinx: false));
        Assert.Equal("nativebinding.coil.coilnetworkokhttp", CoroutineFacade.JavaPackage("Coil_CoilNetworkOkhttp"));
    }

    [Fact]
    public void A_package_that_brings_the_jvm_variant_of_classes_the_app_gets_as_android_is_bundled_instead()
    {
        var snap = PackageSnapshot.Parse(System.Text.Encoding.UTF8.GetBytes("""
            {"source":"t","packages":{
              "s:okhttp":{"nuget":"Ok","version":"5","java":"5","deps":{"Ok.Android":"5"}},
              "s:okhttp-android":{"nuget":"Ok.Android","version":"5","java":"5","deps":{}},
              "s:okhttp-jvm":{"nuget":"Ok.JVM","version":"5","java":"5","deps":{}},
              "s:logging":{"nuget":"Ok.Logging","version":"5","java":"5","deps":{"Ok.JVM":"5"}}}}
            """));
        var plan = new AndroidPlan
        {
            Declaration = MavenDeclaration.Parse("a:b|1", "/", out _)!, Mode = "generate", Unresolved = new(), Errors = new(), Redirects = new(), SnapshotHash = "x",
            Modules = new List<PlanModule>
            {
                new() { Coordinate = "a:b:1", Kind = "declared", Bind = true },
                new() { Coordinate = "s:okhttp:4", Kind = "nuget", NuGet = "Ok", NuGetVersion = "5" },
                new() { Coordinate = "s:logging:4", Kind = "nuget", NuGet = "Ok.Logging", NuGetVersion = "5" },
            },
        };
        plan.ResolveVariantConflicts(snap);
        plan.ComputeReferences(snap);
        var logging = plan.Modules.Single(m => m.Coordinate == "s:logging:4");
        Assert.Equal("bundle", logging.Kind);
        Assert.Contains("XA4215", logging.Note);
        Assert.Equal(new[] { ("Ok", "5") }, plan.PackageReferences.ToArray());
    }

    [Fact]
    public void An_android_module_mapped_to_a_package_that_depends_on_the_jvm_package_is_not_a_conflict()
    {
        // androidx.window: window-core-android maps to WindowCore, which depends on WindowCore.Jvm (one binding)
        var snap = PackageSnapshot.Parse(System.Text.Encoding.UTF8.GetBytes("""
            {"source":"t","packages":{
              "w:window":{"nuget":"Win","version":"1","java":"1","deps":{"Win.Core":"1"}},
              "w:window-core":{"nuget":"Win.Core","version":"1","java":"1","deps":{"Win.Core.Jvm":"1"}},
              "w:window-core-android":{"nuget":"Win.Core","version":"1","java":"1","deps":{"Win.Core.Jvm":"1"}},
              "w:window-core-jvm":{"nuget":"Win.Core.Jvm","version":"1","java":"1","deps":{}},
              "w:sliding":{"nuget":"Sliding","version":"1","java":"1","deps":{"Win":"1"}}}}
            """));
        var plan = new AndroidPlan
        {
            Declaration = MavenDeclaration.Parse("a:b|1", "/", out _)!, Mode = "generate", Unresolved = new(), Errors = new(), Redirects = new(), SnapshotHash = "x",
            Modules = new List<PlanModule>
            {
                new() { Coordinate = "a:b:1", Kind = "declared", Bind = true },
                new() { Coordinate = "w:window:1", Kind = "nuget", NuGet = "Win", NuGetVersion = "1" },
                new() { Coordinate = "w:sliding:1", Kind = "nuget", NuGet = "Sliding", NuGetVersion = "1" },
            },
        };
        plan.ResolveVariantConflicts(snap);
        plan.ComputeReferences(snap);
        Assert.All(plan.Modules.Where(m => m.Kind != "declared"), m => Assert.Equal("nuget", m.Kind));
        Assert.Equal(new[] { ("Sliding", "1"), ("Win", "1") }, plan.PackageReferences.ToArray());
    }

    [Fact]
    public void An_error_in_an_interface_invoker_removes_the_interface()
    {
        var f = Path.Combine(Path.GetTempPath(), "nb-android-invoker-" + Environment.ProcessId + ".cs");
        File.WriteAllText(f, string.Join("\n", new[]
        {
            "namespace A {",
            "\t// Metadata.xml XPath interface reference: path=\"/api/package[@name='a']/interface[@name='I']\"",
            "\tpublic partial interface II {",
            "\t\t// Metadata.xml XPath method reference: path=\"/api/package[@name='a']/interface[@name='I']/method[@name='go']\"",
            "\t\tvoid Go ();",
            "\t}",
            "\tinternal partial class IIInvoker : global::Java.Lang.Object, II {",
            "\t\tpublic object Bad => 1;",   // line 8: the error
            "\t}",
            "\t// Metadata.xml XPath class reference: path=\"/api/package[@name='a']/class[@name='C']\"",
            "\tpublic partial class C {",
            "\t\t// Metadata.xml XPath method reference: path=\"/api/package[@name='a']/class[@name='C']/method[@name='m']\"",
            "\t\tpublic void M () { }",      // line 13
            "\t\tpublic virtual global::A.Missing? Sym {",   // line 14: the error (CS0234) is on the property line
            "\t\t\t// Metadata.xml XPath method reference: path=\"/api/package[@name='a']/class[@name='C']/method[@name='getSym' and count(parameter)=0]\"",
            "\t\t\tget { return null; }",
            "\t\t}",
            "\t}",
            "}",
        }));
        try
        {
            var none = new HashSet<string>();
            Assert.Equal("/api/package[@name='a']/interface[@name='I']", AndroidBinding.XPathFor(f, 8, none));
            // an error in an ordinary member still removes that member
            Assert.Equal("/api/package[@name='a']/class[@name='C']/method[@name='m']", AndroidBinding.XPathFor(f, 13, none));
            // a property's XPath comment is inside its body, below the line of the error
            Assert.Equal("/api/package[@name='a']/class[@name='C']/method[@name='getSym' and count(parameter)=0]", AndroidBinding.XPathFor(f, 14, none));
        }
        finally { File.Delete(f); }
    }

    [Theory]
    [InlineData(null, "companion;defaults;flow;suspend")]
    [InlineData("", "companion;defaults;flow;suspend")]
    [InlineData("suspend; Flow", "flow;suspend")]
    [InlineData("none", "")]
    public void Facade_shapes_are_parsed(string? value, string expected) =>
        Assert.Equal(expected, string.Join(";", AndroidCommands.Facades(value)));

    [Fact]
    public void An_unknown_facade_shape_is_refused() =>
        Assert.Contains("unknown shape 'default'", Assert.Throws<ArgumentException>(() => AndroidCommands.Facades("companion;default")).Message);
}


/// <summary>Host-dependent decisions of the Android path (AndroidHost), tested for every host on any host, and the
/// annotation processor rules.</summary>
public class AndroidHostTests
{
    [Theory]
    [InlineData(AndroidHost.Os.Windows, "Microsoft.Android.Sdk.Windows", "javac.exe")]
    [InlineData(AndroidHost.Os.MacOS, "Microsoft.Android.Sdk.Darwin", "javac")]
    [InlineData(AndroidHost.Os.Linux, "Microsoft.Android.Sdk.Linux", "javac")]
    public void Pack_name_and_tool_file_follow_the_host(AndroidHost.Os os, string pack, string javac)
    {
        Assert.Equal(pack, AndroidHost.AndroidSdkPack(os));
        Assert.Equal(javac, AndroidHost.ToolFile("javac", os));
    }

    [Fact]
    public void Default_cache_dir_follows_the_host()
    {
        var env = new Dictionary<string, string?> { ["HOME"] = "/home/u", ["USERPROFILE"] = @"C:\Users\u", ["LOCALAPPDATA"] = @"C:\Users\u\AppData\Local" };
        Assert.Equal(Path.Combine(@"C:\Users\u\AppData\Local", "NativeBinding"), AndroidHost.DefaultCacheDir(AndroidHost.Os.Windows, k => env.GetValueOrDefault(k)));
        Assert.Equal(Path.Combine("/home/u", "Library", "Caches", "NativeBinding"), AndroidHost.DefaultCacheDir(AndroidHost.Os.MacOS, k => env.GetValueOrDefault(k)));
        Assert.Equal(Path.Combine("/home/u", ".cache", "NativeBinding"), AndroidHost.DefaultCacheDir(AndroidHost.Os.Linux, k => env.GetValueOrDefault(k)));
        env["XDG_CACHE_HOME"] = "/xdg";
        Assert.Equal(Path.Combine("/xdg", "NativeBinding"), AndroidHost.DefaultCacheDir(AndroidHost.Os.Linux, k => env.GetValueOrDefault(k)));
    }

    [Fact]
    public void Installed_pack_is_the_highest_version_of_the_hosts_pack()
    {
        var root = Path.Combine(Path.GetTempPath(), "nb-packs-" + Environment.ProcessId);
        try
        {
            foreach (var v in new[] { "35.0.105", "36.1.53", "36.1.9" })
                Directory.CreateDirectory(Path.Combine(root, "packs", "Microsoft.Android.Sdk.Windows", v));
            Directory.CreateDirectory(Path.Combine(root, "packs", "Microsoft.Android.Sdk.Darwin", "99.0.0"));
            Assert.Equal(Path.Combine(root, "packs", "Microsoft.Android.Sdk.Windows", "36.1.53"), AndroidHost.AndroidSdkPackDir(root, AndroidHost.Os.Windows));
            Assert.Equal(Path.Combine(root, "packs", "Microsoft.Android.Sdk.Windows", "35.0.105"), AndroidHost.AndroidSdkPackDir(root, AndroidHost.Os.Windows, "35.0.105"));
            Assert.Null(AndroidHost.AndroidSdkPackDir(root, AndroidHost.Os.Linux));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Javac_arg_file_quotes_windows_paths_and_spaces() =>
        Assert.Equal("\"C:\\\\Program Files\\\\x \\\"y\\\".jar\"", AndroidHost.QuoteForArgFile("C:\\Program Files\\x \"y\".jar"));

    [Fact]
    public void Javac_errors_are_read_on_every_host()
    {
        var output = "C:\\w\\binding\\facade\\a\\BCompanion.java:12: error: cannot find symbol\r\n  symbol: class X\r\n" +
                     "/w/binding/facade/a/CCompanion.java:3: error: package a.C does not exist\n1 error\n";
        Assert.Equal(new[]
        {
            "/w/binding/facade/a/CCompanion.java(3,1): javac error JAVAC0001: package a.C does not exist",
            "C:/w/binding/facade/a/BCompanion.java(12,1): javac error JAVAC0001: cannot find symbol",
        }, AndroidHost.JavacErrors(output).ToArray());
    }

    static string Jar(string dir, string name, params (string entry, string text)[] entries)
    {
        var p = Path.Combine(dir, name);
        using var fs = File.Create(p);
        using var z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (e, t) in entries)
        {
            var ze = z.CreateEntry(e);
            ze.LastWriteTime = new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);
            using var w = new StreamWriter(ze.Open());
            w.Write(t);
        }
        return p;
    }

    [Fact]
    public void Processor_registrations_are_found_and_removed_from_jars_and_from_the_classes_jar_of_an_aar()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb-proc-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            var svc = AndroidHost.ProcessorService;
            var jar = Jar(dir, "p.jar", ("a/A.class", "A"), (svc, "x.Proc"));
            Assert.Equal(new[] { svc }, AndroidHost.ProcessorServices(jar).ToArray());
            var outJar = Path.Combine(dir, "p-stripped.jar");
            Assert.Single(AndroidHost.StripProcessorServices(jar, outJar));
            Assert.Empty(AndroidHost.ProcessorServices(outJar));
            using (var z = System.IO.Compression.ZipFile.OpenRead(outJar))
                Assert.Equal(new[] { "a/A.class" }, z.Entries.Select(e => e.FullName).ToArray());

            var inner = File.ReadAllBytes(jar);
            var aar = Path.Combine(dir, "l.aar");
            using (var fs = File.Create(aar))
            using (var z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry("AndroidManifest.xml").Open())) w.Write("<manifest/>");
                using (var s = z.CreateEntry("classes.jar").Open()) s.Write(inner);
            }
            Assert.Equal(new[] { "classes.jar!/" + svc }, AndroidHost.ProcessorServices(aar).ToArray());
            var outAar = Path.Combine(dir, "l-stripped.aar");
            AndroidHost.StripProcessorServices(aar, outAar);
            Assert.Empty(AndroidHost.ProcessorServices(outAar));
            // a jar without registration is not copied
            var clean = Jar(dir, "c.jar", ("a/B.class", "B"));
            Assert.Empty(AndroidHost.StripProcessorServices(clean, Path.Combine(dir, "c2.jar")));
            Assert.False(File.Exists(Path.Combine(dir, "c2.jar")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Facade_jar_is_deterministic()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb-fjar-" + Environment.ProcessId);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "classes", "a", "b"));
            File.WriteAllText(Path.Combine(dir, "classes", "a", "b", "Z.class"), "z");
            File.WriteAllText(Path.Combine(dir, "classes", "a", "Y.class"), "y");
            AndroidHost.WriteDeterministicJar(Path.Combine(dir, "classes"), Path.Combine(dir, "1.jar"));
            File.SetLastWriteTimeUtc(Path.Combine(dir, "classes", "a", "Y.class"), DateTime.UtcNow.AddDays(-3));
            AndroidHost.WriteDeterministicJar(Path.Combine(dir, "classes"), Path.Combine(dir, "2.jar"));
            Assert.Equal(File.ReadAllBytes(Path.Combine(dir, "1.jar")), File.ReadAllBytes(Path.Combine(dir, "2.jar")));
            using var z = System.IO.Compression.ZipFile.OpenRead(Path.Combine(dir, "1.jar"));
            Assert.Equal(new[] { "a/Y.class", "a/b/Z.class" }, z.Entries.Select(e => e.FullName).ToArray());
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class AndroidDownloadTests
{
    static (int, byte[]?) Ok(string s) => (200, System.Text.Encoding.ASCII.GetBytes(s));

    [Fact]
    public void A_download_is_checked_against_the_strongest_published_checksum()
    {
        var data = System.Text.Encoding.UTF8.GetBytes("<project/>");
        var sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(data)).ToLowerInvariant();
        var sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        Assert.Equal("sha256 ok", MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".sha256") ? Ok(sha256 + "  x.pom\n") : u.EndsWith(".sha1") ? Ok(sha1) : (404, null)));
        Assert.Equal("sha1 ok", MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".sha1") ? Ok(sha1) : (404, null)));
        Assert.Equal("none published", MavenSource.VerifyPublished("https://r/x.pom", data, _ => (404, null)));
        // an HTML error page instead of a checksum is not a checksum
        Assert.Equal("none published", MavenSource.VerifyPublished("https://r/x.pom", data, u => Ok("<html>not found</html>")));
        var ex = Assert.Throws<IOException>(() => MavenSource.VerifyPublished("https://r/x.pom", data, u => u.EndsWith(".sha1") ? Ok(new string('0', 40)) : (404, null)));
        Assert.Contains("checksum mismatch", ex.Message);
    }

    // plan.json records files by "coordinate/file" with their repository (the keys below are the earlier URLs, mapped)
    static JsonObject Plan(string coord, string[] modules, Dictionary<string, string> artifacts) => new()
    {
        ["declaration"] = coord,
        ["modules"] = new JsonArray(modules.Select(m => (JsonNode)new JsonObject { ["coordinate"] = m }).ToArray()),
        ["files"] = new JsonObject(artifacts.Select(kv => KeyValuePair.Create(MavenRepository.KeyOf(kv.Key["https://r/".Length..])!,
            (JsonNode?)new JsonObject { ["repository"] = "https://r/", ["sha256"] = kv.Value, ["published"] = "sha512 ok" }))),
    };

    [Fact]
    public void Lock_file_records_then_fails_closed_on_other_bytes_or_other_modules()
    {
        var d = MavenDeclaration.Parse("a:b|1", "/", out _)!;
        var doc = LockFile.Load(Path.Combine(Path.GetTempPath(), "nb-no-such-lock-" + Environment.ProcessId + ".json"));
        var p1 = Plan("a:b:1", new[] { "a:b:1", "c:d:2" }, new() { ["https://r/a/b/1/b-1.pom"] = new string('a', 64) });
        Assert.Null(LockFile.Check(doc, d, p1, out var changed));
        Assert.True(changed);
        Assert.Null(LockFile.Check(doc, d, p1, out changed));
        Assert.False(changed);
        var other = Plan("a:b:1", new[] { "a:b:1", "c:d:2" }, new() { ["https://r/a/b/1/b-1.pom"] = new string('b', 64) });
        Assert.Contains("the lock file records", LockFile.Check(doc, d, other, out _));
        var moved = Plan("a:b:1", new[] { "a:b:1", "c:d:3" }, new() { ["https://r/a/b/1/b-1.pom"] = new string('a', 64) });
        Assert.Contains("resolved modules differ", LockFile.Check(doc, d, moved, out _));
        // a new version of the declaration replaces its entry
        var d2 = MavenDeclaration.Parse("a:b|2", "/", out _)!;
        Assert.Null(LockFile.Check(doc, d2, Plan("a:b:2", new[] { "a:b:2" }, new()), out changed));
        Assert.True(changed);
        Assert.True(LockFile.Prune(doc, Array.Empty<string>()));
    }
}

public class AndroidIncompleteInterfaceTests
{
    [Fact]
    public void An_interface_missing_an_abstract_method_in_csharp_is_found()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nb-iface-" + Environment.ProcessId);
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "api.xml"), """
                <api><package name="p" jni-name="p">
                  <interface abstract="true" name="A.L" static="true" jni-signature="Lp/A$L;">
                    <method abstract="true" name="onChanged" jni-signature="(Lp/Gone;)V" static="false" />
                    <method abstract="true" name="onOther" jni-signature="()V" static="false" />
                  </interface>
                  <interface abstract="true" name="Ok" jni-signature="Lp/Ok;">
                    <method abstract="true" name="run" jni-signature="()V" static="false" />
                  </interface>
                </package></api>
                """);
            File.WriteAllText(Path.Combine(dir, "src", "P.cs"), string.Join("\n", new[]
            {
                "namespace P {",
                "\t[Register (\"p/A$L\", \"\", \"P.A/ILInvoker\")]",
                "\tpublic partial interface IL : IJavaObject {",
                "\t\t[Register (\"onOther\", \"()V\", \"GetOnOtherHandler:P.A/ILInvoker\")]",
                "\t\tvoid OnOther ();",
                "\t}",
                "\t[Register (\"p/Ok\", \"\", \"P.IOkInvoker\")]",
                "\tpublic partial interface IOk : IJavaObject {",
                "\t\t[Register (\"run\", \"()V\", \"GetRunHandler:P.IOkInvoker\")]",
                "\t\tvoid Run ();",
                "\t}",
                "}",
            }));
            var r = AndroidBinding.IncompleteInterfaces(Path.Combine(dir, "api.xml"), Path.Combine(dir, "src"));
            Assert.Single(r);
            Assert.Equal("/api/package[@name='p']/interface[@name='A.L']", r[0].xpath);
            Assert.Contains("onChanged(Lp/Gone;)V", r[0].why);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class AndroidVariantMappingTests
{
    [Fact]
    public void An_android_variant_without_its_own_entry_takes_the_root_package()
    {
        var files = new Dictionary<string, string>
        {
            [MavenRepository.RelPath("lib", "core", "1.0", "pom")] = "<project><groupId>lib</groupId><artifactId>core</artifactId><version>1.0</version><dependencies>" +
                "<dependency><groupId>x</groupId><artifactId>common-android</artifactId><version>3.5.1</version></dependency></dependencies></project>",
            [MavenRepository.RelPath("x", "common-android", "3.5.1", "pom")] = "<project><groupId>x</groupId><artifactId>common-android</artifactId><version>3.5.1</version></project>",
        };
        var snap = PackageSnapshot.Parse(System.Text.Encoding.UTF8.GetBytes("""{"source":"t","packages":{"x:common":{"nuget":"X.Common","version":"3.5.3","java":"3.5.3","deps":{}}}}"""));
        var plan = AndroidPlan.Create(MavenDeclaration.Parse("lib:core|1.0", "/", out _)!, new FixtureSource(files), snap);
        var m = plan.Modules.Single(x => x.Coordinate == "x:common-android:3.5.1");
        Assert.Equal("nuget", m.Kind);
        Assert.Equal("X.Common", m.NuGet);
        Assert.Contains(("X.Common", "3.5.3"), plan.PackageReferences);
    }
}
