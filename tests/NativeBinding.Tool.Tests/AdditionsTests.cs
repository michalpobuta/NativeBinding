using System.Text.Json.Nodes;
using NativeBinding.Tool.Android;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Build;
using NativeBinding.Tool.Generation;
using NativeBinding.Tool.Integration;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>User additions (SwiftAdditions on iOS, JavaAdditions on Android; docs/design-notes.md, "User additions"):
/// which files, the content hash and the cache keys, error paths, report fields, determinism.</summary>
public sealed class AdditionsTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "nb-additions-" + Environment.ProcessId + "-" + Guid.NewGuid().ToString("N")[..8]);

    public AdditionsTests() => Directory.CreateDirectory(root);
    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    string Write(string rel, string text)
    {
        var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    // ------------------------------------------------------------------ files and hash

    [Fact]
    public void Files_are_found_recursively_in_ordinal_order_and_other_files_are_ignored()
    {
        Write("adds/b.swift", "b");
        Write("adds/A.swift", "a");
        Write("adds/sub/c.swift", "c");
        Write("adds/readme.md", "not swift");
        Write("adds/.hidden/x.swift", "hidden dir");
        Write("adds/.build/y.swift", "build state");
        Write("adds/.z.swift", "hidden file");
        var a = AdditionsSource.Read("adds", root, ".swift", "SwiftAdditions", out var err);
        Assert.Null(err);
        Assert.Equal(new[] { "A.swift", "b.swift", "sub/c.swift" }, a!.Files.Select(f => f.rel));
        Assert.Equal("adds/sub/c.swift", a.UserPath("sub/c.swift"));
    }

    [Fact]
    public void Missing_empty_file_and_symlink_are_refused()
    {
        Assert.Null(AdditionsSource.Read("nope", root, ".swift", "SwiftAdditions", out var e1));
        Assert.Contains("does not exist", e1);
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        Write("empty/Readme.md", "x");
        Assert.Null(AdditionsSource.Read("empty", root, ".swift", "SwiftAdditions", out var e2));
        Assert.Contains("no .swift file", e2);
        Write("file.swift", "x");
        Assert.Null(AdditionsSource.Read("file.swift", root, ".swift", "SwiftAdditions", out var e3));
        Assert.Contains("is a file", e3);
        Write("real/A.java", "class A {}");
        Directory.CreateDirectory(Path.Combine(root, "withlink"));
        Write("withlink/B.java", "class B {}");
        File.CreateSymbolicLink(Path.Combine(root, "withlink", "A.java"), Path.Combine(root, "real", "A.java"));
        Assert.Null(AdditionsSource.Read("withlink", root, ".java", "JavaAdditions", out var e4));
        Assert.Contains("symbolic link", e4);
    }

    [Fact]
    public void Hash_follows_content_and_relative_paths_not_location_or_enumeration_order()
    {
        Write("one/A.swift", "public func a() {}");
        Write("one/sub/B.swift", "public func b() {}");
        Write("two/A.swift", "public func a() {}");
        Write("two/sub/B.swift", "public func b() {}");
        var h1 = AdditionsSource.Read("one", root, ".swift", "x", out _)!.Hash;
        var h2 = AdditionsSource.Read(Path.Combine(root, "two"), "/elsewhere", ".swift", "x", out _)!.Hash;
        Assert.Equal(h1, h2);                                    // another directory, absolute path: same hash
        Write("two/sub/B.swift", "public func b() { }");         // edited
        Assert.NotEqual(h1, AdditionsSource.Read("two", root, ".swift", "x", out _)!.Hash);
        Write("two/sub/B.swift", "public func b() {}");
        File.Move(Path.Combine(root, "two", "sub", "B.swift"), Path.Combine(root, "two", "B.swift"));   // moved
        Assert.NotEqual(h1, AdditionsSource.Read("two", root, ".swift", "x", out _)!.Hash);
        var files = new List<(string, byte[])> { ("b", new byte[] { 2 }), ("a", new byte[] { 1 }), ("c/d", new byte[] { 3 }) };
        var shuffled = new List<(string, byte[])> { files[2], files[0], files[1] };
        Assert.Equal(AdditionsSource.HashOf(files), AdditionsSource.HashOf(shuffled));
    }

    [Fact]
    public void Copy_keeps_relative_paths_and_bytes()
    {
        Write("adds/A.swift", "a");
        Write("adds/x/B.swift", "b");
        var a = AdditionsSource.Read("adds", root, ".swift", "x", out _)!;
        var dst = Path.Combine(root, "copy");
        Write("copy/stale.swift", "left over");
        a.CopyTo(dst);
        Assert.Equal(new[] { "A.swift", "x/B.swift" }, Directory.GetFiles(dst, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dst, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(a.Hash, AdditionsSource.HashOf(a.Files.Select(f => (f.rel, File.ReadAllBytes(Path.Combine(dst, f.rel))))));
    }

    // ------------------------------------------------------------------ iOS: declaration and key

    static CacheKeyInputs Key(string additions = "") => new()
    {
        ToolHash = "aa", Id = "KeychainAccess", Source = "git", Package = "https://github.com/kishikawakatsumi/KeychainAccess", Revision = "4.2.2",
        Products = new[] { "KeychainAccess" }, MinIOS = "17.0", TargetFramework = "net11.0-ios", Slice = "simulator", Xcode = "27.2 (x)",
        Swift = "6.4.2", DotnetSdk = "11.0.100", IosPack = "27.2.11039", Configuration = "Debug", Pins = "p", Additions = additions,
    };

    [Fact]
    public void Ios_key_without_additions_is_the_text_it_always_was()
    {
        var k = Key().Canonical();
        Assert.DoesNotContain("additions=", k);
        Assert.EndsWith("pins=p\nmodules=\n", k);
        Assert.StartsWith("format=nativebinding-cache-v1\n", k);
        var with = Key("abc").Canonical();
        Assert.Equal(k + "additions=abc\n", with);
        Assert.NotEqual(Key().Hash(), Key("abc").Hash());
        Assert.NotEqual(Key("abc").Hash(), Key("abd").Hash());
        Assert.Equal(Key("abc").Hash(), Key("abc").Hash());
    }

    [Fact]
    public void Ios_declaration_reads_swift_additions()
    {
        Write("proj/Native/Adds/A.swift", "import Foundation");
        var proj = Path.Combine(root, "proj");
        var d = Declaration.Parse("https://github.com/kishikawakatsumi/KeychainAccess|4.2.2|KeychainAccess|||Native/Adds", proj, out var err);
        Assert.Null(err);
        Assert.Equal("Native/Adds", d!.Additions!.Declared);
        Assert.Equal("KeychainAccessAdditions", d.AdditionsModule);
        Assert.Null(Declaration.Parse("https://github.com/kishikawakatsumi/KeychainAccess|4.2.2|KeychainAccess", proj, out _)!.Additions);
        Assert.Null(Declaration.Parse("https://github.com/kishikawakatsumi/KeychainAccess|4.2.2|KeychainAccess|||Native/Missing", proj, out var e2));
        Assert.Contains("SwiftAdditions 'Native/Missing'", e2);
        Assert.Null(Declaration.Parse("https://github.com/kishikawakatsumi/KeychainAccess|4.2.2|KeychainAccess|KA|KAAdditions|Native/Adds", proj, out var e3));
        Assert.Contains("KAAdditions", e3);
    }

    [Fact]
    public void Wrapper_manifest_without_additions_is_unchanged_and_with_them_has_the_target()
    {
        const string dep = ".package(url: \"https://x/K\", exact: \"1.0.0\")";
        const string deps = ".product(name: \"K\", package: \"K\")";
        var before = Pipeline.WrapperManifest("NBK", "17.0", dep, deps, objcLinkage: false);
        Assert.Equal("""
            // swift-tools-version:5.9
            // Generated by NativeBinding.Tool. Do not edit.
            import PackageDescription
            let package = Package(
                name: "NBK",
                platforms: [.iOS(.v17)],
                products: [.library(name: "NBK", type: .dynamic, targets: ["NBK"])],
                dependencies: [.package(url: "https://x/K", exact: "1.0.0")],
                targets: [.target(name: "NBK", dependencies: [.product(name: "K", package: "K")])]
            )

            """, before);
        var with = Pipeline.WrapperManifest("NBK", "17.0", dep, deps, objcLinkage: true, wrapperOnone: true, additions: "KAdditions");
        Assert.Contains(".target(name: \"NBK\", dependencies: [.product(name: \"K\", package: \"K\"), \"KAdditions\"], swiftSettings: [.unsafeFlags([\"-Onone\"])], linkerSettings: [.unsafeFlags([\"-Xlinker\", \"-ObjC\"])]),", with);
        Assert.Contains(".target(name: \"KAdditions\", dependencies: [.product(name: \"K\", package: \"K\")])", with);
        Assert.Contains("products: [.library(name: \"NBK\", type: .dynamic, targets: [\"NBK\"])]", with);
    }

    [Fact]
    public void Swift_errors_of_the_additions_are_read_with_file_line_and_column()
    {
        var log = """
            /private/tmp/w/pkg/Sources/KAdditions/Sub/Broken.swift:4:12: error: cannot find 'notDefined' in scope
            /tmp/w/pkg/Sources/KAdditions/Sub/Broken.swift:4:12: error: cannot find 'notDefined' in scope
            /tmp/w/pkg/Sources/NBK/Wrapper.swift:9:1: error: unrelated
            /tmp/w/dd/SourcePackages/checkouts/K/Sources/K/K.swift:1:1: error: library error
            /tmp/w/pkg/Sources/KAdditions/A.swift:1:5: error: expected declaration
            """;
        var e = Pipeline.AdditionsErrors(log, "KAdditions");
        Assert.Equal(new[] { ("Sub/Broken.swift", 4, 12, "cannot find 'notDefined' in scope"), ("A.swift", 1, 5, "expected declaration") }, e);
        Assert.Empty(Pipeline.AdditionsErrors(log, "Other"));
    }

    [Fact]
    public void Nb1010_text_comes_from_the_report_of_an_additions_failure_only()
    {
        var r = JsonNode.Parse("""{"stage":"additions-build","failure":"x","additionsErrors":["Native/A/B.swift:4:12: error: cannot find 'q' in scope"]}""");
        Assert.Equal("do not compile: Native/A/B.swift:4:12: error: cannot find 'q' in scope", Resolver.AdditionsErrorText(r));
        Assert.Equal("cannot be used: the library has a module named KAdditions", Resolver.AdditionsErrorText(JsonNode.Parse("""{"stage":"additions-build","failure":"the library has a module named KAdditions"}""")));
        Assert.Null(Resolver.AdditionsErrorText(JsonNode.Parse("""{"stage":"library-build","failure":"x"}""")));
        var many = JsonNode.Parse("""{"stage":"additions-build","additionsErrors":["1","2","3","4","5","6","7"]}""");
        Assert.Equal("do not compile: 1 | 2 | 3 | 4 | 5 (and 2 more)", Resolver.AdditionsErrorText(many));
    }

    // ------------------------------------------------------------------ iOS: report

    static ReportEntry E(string module, string path, string status, string? reason = null, bool member = true, bool type = false) =>
        new() { Module = module, Path = path, Kind = type ? "Struct" : "Func", Usr = "s:" + module + path, Status = status, Reason = reason, IsMember = member && !type, IsType = type };

    static GenResult Gen() => new()
    {
        Entries = new()
        {
            E("Lib", "a()", "emitted"), E("Lib", "b()", "skipped", "tuple"), E("Lib", "T", "emitted", type: true),
            E("LibAdditions", "entries()", "emitted"), E("LibAdditions", "identity(_:)", "skipped", "generic method"),
            E("LibAdditions", "Engine.twice()", "excluded", "extension on external type Engine (no rule)"),
            E("LibAdditions", "_hidden()", "excluded", "underscored"), E("LibAdditions", "Entry", "emitted", type: true),
        },
    };

    [Fact]
    public void Report_counts_additions_apart_and_flags_their_entries()
    {
        var status = new JsonObject { ["id"] = "Lib", ["additions"] = new JsonObject { ["module"] = "LibAdditions", ["directory"] = "Native/Adds" } };
        var r = Report.Build(status, Gen());
        Assert.Equal(2, r["members"]!["total"]!.GetValue<int>());
        Assert.Equal(1, r["members"]!["emitted"]!.GetValue<int>());
        Assert.Equal(1, r["types"]!["total"]!.GetValue<int>());
        Assert.Equal(2, r["additions"]!["members"]!["total"]!.GetValue<int>());
        Assert.Equal(1, r["additions"]!["members"]!["skippedByRule"]!.GetValue<int>());
        Assert.Equal(2, r["additions"]!["members"]!["excluded"]!.GetValue<int>());
        Assert.Equal(1, r["additions"]!["types"]!["emitted"]!.GetValue<int>());
        Assert.Equal(2, r["additions"]!["notBound"]!.GetValue<int>());    // identity(_:) and the extension member
        var decls = r["declarations"]!.AsArray();
        Assert.All(decls.Where(d => d!["module"]!.GetValue<string>() == "LibAdditions"), d => Assert.True(d!["additions"]!.GetValue<bool>()));
        Assert.All(decls.Where(d => d!["module"]!.GetValue<string>() == "Lib"), d => Assert.Null(d!["additions"]));
        Assert.Equal(Report.ToText(r), Report.ToText(Report.Build(status, Gen())));   // deterministic
    }

    [Fact]
    public void Report_without_additions_counts_every_entry_and_has_no_additions_key()
    {
        var r = Report.Build(new JsonObject { ["id"] = "Lib" }, Gen());
        Assert.Null(r["additions"]);
        Assert.Equal(4, r["members"]!["total"]!.GetValue<int>());     // a, b, entries, identity (exclusions and types are not members)
        Assert.Equal(2, r["members"]!["excluded"]!.GetValue<int>());
        Assert.Equal(new[] { "id", "members", "types", "enumCases", "skipReasons", "dropErrors", "declarations" }, r.Select(kv => kv.Key));
        Assert.DoesNotContain("\"additions\"", Report.ToText(r));
    }

    [Fact]
    public void Nb1011_warns_once_per_declaration_that_is_not_bound()
    {
        Write("adds/A.swift", "x");
        var d = new Declaration("https://x/Lib", "1.0.0", new List<string> { "Lib" }, "Lib", null) { Additions = AdditionsSource.Read("adds", root, ".swift", "SwiftAdditions", out _) };
        var status = new JsonObject { ["additions"] = new JsonObject { ["module"] = "LibAdditions" } };
        var report = Path.Combine(root, "report.json");
        File.WriteAllText(report, Report.ToText(Report.Build(status, Gen())));
        var w = Resolver.AdditionsWarnings(d, report);
        Assert.Equal(2, w.Count);
        Assert.Contains(w, x => x.Contains("LibAdditions.identity(_:)") && x.Contains("generic method") && x.Contains("SwiftAdditions (adds)"));
        Assert.Contains(w, x => x.Contains("LibAdditions.Engine.twice()") && x.Contains("extension on external type"));
        Assert.DoesNotContain(w, x => x.Contains("_hidden"));
        Assert.True(Report.AdditionsNotBound("dropped", "wrapper (Swift) compile fallback"));
        Assert.False(Report.AdditionsNotBound("excluded", "internal"));
    }

    // ------------------------------------------------------------------ iOS: members of extensions of library types

    // Fixtures/MiniAdditions: the API of MiniPkg and of MiniAdditions.swift.txt (SwiftAdditions with extensions of library
    // types, of SDK types, of a library protocol and error type, a nested type, conformances, a C# name clash), dumped by
    // nbtool generate --additions on 2026-11-30 (Xcode 27.2), paths scrubbed.
    static GenResult MiniAdds(bool rule = true) => Fixtures.Generate("MiniAdditions", o => { if (rule) o.ExtensionModules.Add("MiniAdditions"); });

    static GenResult MiniPlain() =>
        new Generator(new List<ApiModule> { Fixtures.Module("MiniAdditions", "Mini") }, new GenOptions { Id = "MiniAdditions", Modules = new() { "Mini" } }, Fixtures.Platform).Generate();

    static ReportEntry Add(GenResult g, string path) => g.Entries.Single(e => e.Module == "MiniAdditions" && e.Path == path);

    /// <summary>The lines of interface <paramref name="name"/> in ApiDefinition.cs.</summary>
    static string CsInterface(GenResult g, string name)
    {
        var lines = g.ApiDefinition.Split('\n');
        var i = Array.FindIndex(lines, l => l == "\tinterface " + name);
        Assert.True(i >= 0, "interface " + name);
        var end = Array.FindIndex(lines, i, l => l == "\t}");
        return string.Join("\n", lines[i..end]);
    }

    [Fact]
    public void Extension_members_of_a_bound_library_type_are_members_of_its_csharp_type()
    {
        var g = MiniAdds();
        foreach (var p in new[] { "Engine.twice()", "Engine.doubled", "Engine.named(_:)", "Engine.init(label:)", "Engine.runTwice(times:)",
                     "Engine.fetchLater(id:completion:)", "Config.loud", "Config.rename(_:)", "Config.describe()", "Theme.describe()", "Shade.parse(_:)" })
            Assert.Equal("emitted", Add(g, p).Status);
        var engine = CsInterface(g, "Engine");
        Assert.Contains("[Export (\"nbx_twice\")]\n\t\tnint Twice ();", engine);
        Assert.Contains("[Export (\"nbx_doubled\")]\n\t\tnint Doubled { get; }", engine);
        Assert.Contains("[Static]\n\t\t[Export (\"nbx_named:\")]\n\t\tEngine Named (string n);", engine);           // static, returns the library type
        Assert.Contains("[Static]\n\t\t[Export (\"nbx_createWithLabel:\")]\n\t\tEngine Create (string label);", engine); // initializer: a factory
        Assert.Contains("[Async]\n\t\t[Export (\"nbx_fetchLaterWithId:completion:\")]", engine);
        Assert.Contains("[Export (\"nbx_rename:\")]\n\t\tvoid Rename (string n);", CsInterface(g, "Config"));    // mutating, through the box
        Assert.Contains("[Static]\n\t\t[Export (\"nbx_parse:\")]\n\t\tShade Parse (string s);", CsInterface(g, "ShadeMembers"));
        Assert.Contains("@objc(nbx_twice) public func nbx_twice() -> Int {\n        let nbr = self.inner.twice()", g.WrapperSwift);
        Assert.Contains("@objc(nbx_named:) public static func nbxs_named(_ a0: String) -> NBMini_Engine {\n        let nbr = Mini.Engine.named(a0)", g.WrapperSwift);
        Assert.Contains("@objc(nbx_createWithLabel:) public static func nbxs_create(label a0: String) -> NBMini_Engine {\n        let nbr = Mini.Engine(label: a0)", g.WrapperSwift);
        Assert.Contains("@objc(nbx_rename:) public func nbx_rename(_ a0: String) {\n        self.inner.rename(a0)", g.WrapperSwift);
        // every selector of an extension member has the prefix no library member gets
        Assert.All(g.Entries.Where(e => e.Module == "MiniAdditions" && e.Path.Contains('.') && e.Status == "emitted" && !e.Path.StartsWith("Describes.", StringComparison.Ordinal)),
            e => Assert.All(e.Selectors, s => Assert.StartsWith("nbx_", s)));
    }

    [Fact]
    public void Extension_members_change_nothing_of_the_library()
    {
        var plain = MiniPlain();
        var with = MiniAdds();
        string Key(ReportEntry e) => $"{e.Module}|{e.Path}|{e.Kind}|{e.Usr}|{e.Status}|{e.Reason}|{e.Error}|{e.Variants}|{e.FullSignature}|{string.Join(",", e.Selectors)}";
        Assert.Equal(plain.Entries.Select(Key), with.Entries.Where(e => e.Module != "MiniAdditions").Select(Key));
        // the library's generated text is kept line for line and in order; only lines are added
        static void Subsequence(string small, string big)
        {
            var b = big.Split('\n');
            int j = 0;
            foreach (var l in small.Split('\n').Where(l => !l.Contains("Swift modules", StringComparison.Ordinal)))
            {
                while (j < b.Length && b[j] != l) j++;
                Assert.True(j < b.Length, "missing or moved: " + l);
                j++;
            }
        }
        Subsequence(plain.WrapperSwift, with.WrapperSwift);
        Subsequence(plain.ApiDefinition, with.ApiDefinition);
        Assert.Equal(plain.StructsAndEnums.Split('\n').Skip(1), with.StructsAndEnums.Split('\n').Skip(1));
    }

    [Fact]
    public void Without_the_switch_extension_members_are_excluded_as_before()
    {
        var g = MiniAdds(rule: false);
        var twice = Add(g, "Engine.twice()");
        Assert.Equal("excluded", twice.Status);
        Assert.Equal("extension on external type Engine (no rule)", twice.Reason);
        Assert.DoesNotContain("nbx_", g.WrapperSwift);
        Assert.DoesNotContain(g.Entries, e => e.Kind == "Conformance");
    }

    [Fact]
    public void Refused_extension_shapes_are_reported_with_a_reason_that_says_what_to_write()
    {
        var g = MiniAdds();
        void Refused(string path, string reason)
        {
            var e = Add(g, path);
            Assert.Equal("skipped", e.Status);
            Assert.Equal(reason, e.Reason);
        }
        Refused("String.shout()", "extension of String of module Swift, a type this binding does not wrap (no rule); write a free function that takes the value");
        Refused("UIView.tagged()", "extension of UIView of module UIKit, a type this binding does not wrap (no rule); write a free function that takes the value");
        Refused("EngineObserver.hello()", "extension of the library protocol EngineObserver (no rule); write a free function that takes any EngineObserver");
        Refused("Failure.all", "extension of the error type Failure (error types reach C# as NSError; no rule); write a free function that takes the value");
        Refused("Engine.Snapshot", "type declared inside an extension of Engine (no rule); declare it at the top level of the SwiftAdditions");
        Refused("Config: Describes", "conformance of Config to Describes added by an extension (no rule: C# cannot pass a Config where a Describes is expected); write a function that takes a Config");
        Refused("Theme: Describes", "conformance of Theme to Describes added by an extension (no rule: C# cannot pass a Theme where a Describes is expected); write a function that takes a Theme");
        Refused("Engine.ident(_:)", "generic method");                                   // the member rules of the type itself
        Refused("Shade.isDark", "instance member of a payload-free enum (no rule)");
        Assert.DoesNotContain(g.Entries, e => e.Module == "MiniAdditions" && e.Reason?.StartsWith("extension on external type", StringComparison.Ordinal) == true);
        // counted and warned as the additions' (NB1011), never as the library's
        var status = new JsonObject { ["id"] = "MiniAdditions", ["additions"] = new JsonObject { ["module"] = "MiniAdditions" } };
        var r = Report.Build(status, g);
        Assert.Equal(MiniPlain().Entries.Count(e => e.IsMember && e.Status != "excluded"), r["members"]!["total"]!.GetValue<int>());
        Assert.Equal(13, r["additions"]!["members"]!["emitted"]!.GetValue<int>());
        Assert.Equal(10, r["additions"]!["notBound"]!.GetValue<int>());   // 7 members, the nested type, 2 conformances
        Write("adds/A.swift", "x");
        var d = new Declaration("https://x/Mini", "1.0.0", new List<string> { "Mini" }, "MiniAdditions", null) { Additions = AdditionsSource.Read("adds", root, ".swift", "SwiftAdditions", out _) };
        var report = Path.Combine(root, "report.json");
        File.WriteAllText(report, Report.ToText(r));
        var w = Resolver.AdditionsWarnings(d, report);
        Assert.Equal(10, w.Count);
        Assert.Contains(w, x => x.Contains("MiniAdditions.String.shout() (Func)") && x.Contains("a type this binding does not wrap"));
        Assert.Contains(w, x => x.Contains("MiniAdditions.Config: Describes (Conformance)"));
        Assert.DoesNotContain(w, x => x.Contains("Engine.twice()"));
    }

    [Fact]
    public void Csharp_name_taken_by_a_library_member_refuses_the_extension_member()
    {
        var g = MiniAdds();
        var e = Add(g, "Engine.run(count:)");
        Assert.Equal("skipped", e.Status);
        Assert.Equal("its C# name Run is taken by a member of Engine itself (the library's member keeps it); give it another name in the SwiftAdditions", e.Reason);
        Assert.Empty(e.Selectors);
        var engine = CsInterface(g, "Engine");
        Assert.DoesNotContain("nbx_runWithCount:", engine);
        Assert.Contains("NSNumber Run (nint times, out global::Foundation.NSError error);", engine);   // the library's, unchanged
        Assert.Equal("emitted", g.Entries.Single(x => x.Module == "Mini" && x.Path == "Engine.run(times:)").Status);
    }

    // synthetic extensions of the Rules fixture's types (a class hierarchy, a generic struct)
    static Decl ExtOf(Decl lib, string module, params Decl[] members)
    {
        var ext = new Decl { Kind = "TypeDecl", DeclKind = lib.DeclKind, Name = lib.Name, PrintedName = lib.Name, Usr = lib.Usr, Module = lib.Module, IsExternal = true };
        foreach (var m in members) { m.Parent = ext; ext.Members.Add(m); }
        return ext;
    }

    static Decl Like(Decl template, string name, string module)
    {
        var c = template.CloneWithParent(template.Parent!);
        var open = template.PrintedName.IndexOf('(');
        c.Name = name;
        c.PrintedName = open < 0 ? name : name + template.PrintedName[open..];
        c.Usr = template.Usr + "_" + module + "_" + name;
        c.Module = module;
        return c;
    }

    static GenResult RulesWith(params Decl[] exts)
    {
        var rules = Fixtures.Module("Rules");
        var add = new ApiModule { Name = "RulesAdditions" };
        add.Decls.AddRange(exts);
        var o = new GenOptions { Id = "Rules", Modules = new() { "Rules", "RulesAdditions" } };
        o.ExtensionModules.Add("RulesAdditions");
        return new Generator(new List<ApiModule> { rules, add }, o, Fixtures.Platform).Generate();
    }

    [Fact]
    public void Extension_member_of_a_base_class_shifts_no_selector_of_a_subclass_and_a_base_name_is_kept()
    {
        var rules = Fixtures.Module("Rules");
        var shape = Fixtures.Find(rules, "Shape");
        var square = Fixtures.Find(rules, "Square");
        var describe = shape.Members.Single(m => m.Name == "describe");
        // `side()` on Shape: the subclass Square has a property side (selector "side"); `describe()` on Square: Shape's name
        var g = RulesWith(ExtOf(shape, "RulesAdditions", Like(describe, "side", "RulesAdditions")),
                          ExtOf(square, "RulesAdditions", Like(describe, "describe", "RulesAdditions")));
        var plain = Fixtures.Generate("Rules");
        string Lib(GenResult r) => string.Join("\n", r.Entries.Where(e => e.Module == "Rules").Select(e => e.Path + " " + e.Status + " " + string.Join(",", e.Selectors)));
        Assert.Equal(Lib(plain), Lib(g));
        Assert.Contains("[Export (\"side\")]", CsInterface(g, "Square"));
        Assert.Equal("emitted", g.Entries.Single(e => e.Module == "RulesAdditions" && e.Path == "Shape.side()").Status);
        var sq = g.Entries.Single(e => e.Module == "RulesAdditions" && e.Path == "Square.describe()");
        Assert.Equal("skipped", sq.Status);
        Assert.StartsWith("its C# name Describe is taken by a member of Square itself", sq.Reason);
    }

    [Fact]
    public void Extension_of_a_generic_library_type_and_constrained_extension_are_refused()
    {
        var rules = Fixtures.Module("Rules");
        var deco = Fixtures.Find(rules, "Decorator");
        var desk = Fixtures.Find(rules, "Shape").Members.Single(m => m.Name == "describe");
        var plainMember = Like(desk, "label", "RulesAdditions");
        var constrained = Like(desk, "shoutAll", "RulesAdditions");
        constrained.GenericSig = "<Base where Base : UIKit.UILabel>";
        var g = RulesWith(ExtOf(deco, "RulesAdditions", plainMember, constrained));
        Assert.Equal("extension of the generic library type Decorator (no rule); write a free function that takes a Decorator of concrete type arguments",
            g.Entries.Single(e => e.Module == "RulesAdditions" && e.Path == "Decorator.label()").Reason);
        Assert.Equal("constrained extension of the generic library type Decorator (no rule); write a free function that takes a Decorator of concrete type arguments",
            g.Entries.Single(e => e.Module == "RulesAdditions" && e.Path == "Decorator.shoutAll()").Reason);
    }

    [Fact]
    public void Extension_of_a_library_type_that_is_not_bound_names_the_reason()
    {
        var rules = Fixtures.Module("Rules");
        var shape = Fixtures.Find(rules, "Shape");
        var desc = shape.Members.Single(m => m.Name == "describe");
        var g = RulesWith(ExtOf(shape, "RulesAdditions", Like(desc, "twice", "RulesAdditions")));
        Assert.Equal("emitted", g.Entries.Single(e => e.Path == "Shape.twice()").Status);
        // the same extension when the type is dropped by the compile fallback
        var rulesMod = Fixtures.Module("Rules");
        var add = new ApiModule { Name = "RulesAdditions" };
        add.Decls.Add(ExtOf(Fixtures.Find(rulesMod, "Shape"), "RulesAdditions", Like(Fixtures.Find(rulesMod, "Shape").Members.Single(m => m.Name == "describe"), "twice", "RulesAdditions")));
        var o = new GenOptions { Id = "Rules", Modules = new() { "Rules", "RulesAdditions" } };
        o.ExtensionModules.Add("RulesAdditions");
        o.DroppedSwift.Add(shape.Usr);
        var dropped = new Generator(new List<ApiModule> { rulesMod, add }, o, Fixtures.Platform).Generate();
        Assert.Equal("extension of Shape, which the compile fallback dropped from the binding", dropped.Entries.Single(e => e.Path == "Shape.twice()").Reason);
    }

    [Fact]
    public void Clashes_with_library_members_are_found_before_anything_is_built()
    {
        var mini = Fixtures.Module("MiniAdditions", "Mini");
        var engine = Fixtures.Find(mini, "Engine");
        Decl M(string name) => engine.Members.First(m => m.Name == name);
        List<string> Clashes(params Decl[] members)
        {
            var add = new ApiModule { Name = "MiniAdditions" };
            add.Decls.Add(ExtOf(engine, "MiniAdditions", members));
            return Generator.AdditionsClashes(new List<ApiModule> { mini, add }, "MiniAdditions");
        }
        Decl Copy(Decl d, string module = "MiniAdditions") { var c = d.CloneWithParent(d.Parent!); c.Usr = d.Usr + "_add"; c.Module = module; return c; }
        // the same name, labels and parameter types: ambiguous in the wrapper (measured: the library's run(times:) was dropped)
        var same = Clashes(Copy(M("run")));
        Assert.Equal(new[] { "Engine.run(times:) of the SwiftAdditions and Mini's Engine.run(times:) have the same name, argument labels and parameter types (Swift cannot tell them apart in the binding); rename the additions' member" }, same);
        // a call the binding makes without the defaulted arguments: make() resolved to the additions' make() (measured)
        var make = Copy(M("make"));
        make.PrintedName = "make()";
        make.Types = new List<TypeNode> { M("make").Types[0] };
        var reduced = Clashes(make);
        Assert.Single(reduced);
        Assert.Contains("Engine.make() of the SwiftAdditions and Mini's Engine.make(name:retries:) can both be called as make() once default arguments are left out", reduced[0]);
        // a property of the same name
        Assert.Contains("have the same name (Swift cannot tell the two properties apart", Assert.Single(Clashes(Copy(M("shade")))));
        // Swift lets a call leave out any defaulted parameter, not only trailing ones: make(tag: Int = 0, name: String = "", retries: Int)
        // of the additions can be called as make(name:retries:), a call the binding makes of the library's member (none of
        // its trailing forms, make(tag:name:retries:), make(tag:retries:), make(retries:), is one of the library's)
        var inner = Copy(M("make"));
        inner.PrintedName = "make(tag:name:retries:)";
        var retries = M("make").Types[2];
        inner.Types = new List<TypeNode>
        {
            M("make").Types[0],
            new TypeNode { Kind = retries.Kind, Name = retries.Name, PrintedName = retries.PrintedName, Usr = retries.Usr, HasDefaultArg = true },
            M("make").Types[1],
            new TypeNode { Kind = retries.Kind, Name = retries.Name, PrintedName = retries.PrintedName, Usr = retries.Usr, HasDefaultArg = false },
        };
        Assert.True(M("make").Types[1].HasDefaultArg && retries.HasDefaultArg);
        Assert.Contains("Engine.make(tag:name:retries:) of the SwiftAdditions and Mini's Engine.make(name:retries:) can both be called as make(name:retries:) once default arguments are left out", Assert.Single(Clashes(inner)));
        // a required parameter the library's call does not give keeps the two apart: make(tag: Int, name: String = "", retries: Int = 3)
        var required = Copy(inner);
        required.Types = new List<TypeNode> { inner.Types[0], inner.Types[3], inner.Types[2], inner.Types[1] };
        Assert.Empty(Clashes(required));
        // the same labels with another parameter type is an overload Swift resolves (measured: run(times: String) compiled)
        var other = Copy(M("run"));
        other.Types = new List<TypeNode> { other.Types[0], new TypeNode { Kind = "TypeNominal", Name = "String", PrintedName = "Swift.String", Usr = "s:SS" } };
        Assert.Empty(Clashes(other));
        // a static member does not clash with an instance member of the same name, nor another name
        var stat = Copy(M("run"));
        stat.IsStatic = true;
        Assert.Empty(Clashes(stat, Like(M("run"), "runAgain", "MiniAdditions")));
        // the fixture's additions have none
        Assert.Empty(Generator.AdditionsClashes(Fixtures.ModulesOf("MiniAdditions").Select(m => Fixtures.Module("MiniAdditions", m)).ToList(), "MiniAdditions"));
        Assert.DoesNotContain(Generator.AdditionsClashes(new List<ApiModule> { mini }, "MiniAdditions"), _ => true);
    }

    [Fact]
    public void Ambiguity_with_the_additions_stops_instead_of_dropping_a_library_member()
    {
        var gen = new GenResult { Entries = { E("Mini", "Engine.run(times:)", "emitted"), E("MiniAdditions", "Engine.twice()", "emitted") } };
        gen.Entries[0].Usr = "s:4Mini6EngineC3run5timesS2i_tKF";
        gen.Entries[1].Usr = "s:4Mini6EngineC0A9AdditionsE5twiceSiyF";
        const string log = "NBMini/Wrapper.swift:119:34: error: ambiguous use of 'run(times:)'\nMiniAdditions.Engine.run:2:13: note: found this candidate in module 'MiniAdditions'\n";
        var drops = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["s:4Mini6EngineC3run5timesS2i_tKF#0"] = "Wrapper.swift:119: ambiguous use of 'run(times:)'",
            ["s:4Mini6EngineC0A9AdditionsE5twiceSiyF#0"] = "Wrapper.swift:150: ambiguous use of 'twice()'",
            ["s:4Mini6ConfigV4nameSSvp#0"] = "Wrapper.swift:60: cannot convert value",
        };
        Assert.Equal(new[] { "Mini.Engine.run(times:) (Wrapper.swift:119: ambiguous use of 'run(times:)')" }, Pipeline.AmbiguousWithAdditions(drops, gen, log, "MiniAdditions"));
        Assert.Empty(Pipeline.AmbiguousWithAdditions(drops, gen, log.Replace("'MiniAdditions'", "'Mini'"), "MiniAdditions"));
    }

    [Fact]
    public void Extension_members_are_generated_deterministically()
    {
        var a = MiniAdds();
        var b = MiniAdds();
        Assert.Equal(a.WrapperSwift, b.WrapperSwift);
        Assert.Equal(a.ApiDefinition, b.ApiDefinition);
        var s = new JsonObject { ["additions"] = new JsonObject { ["module"] = "MiniAdditions" } };
        Assert.Equal(Report.ToText(Report.Build(s, a)), Report.ToText(Report.Build((JsonObject)s.DeepClone(), b)));
    }

    // ------------------------------------------------------------------ Android

    [Fact]
    public void Android_declaration_reads_java_additions()
    {
        Write("proj/Native/J/dev/x/A.java", "package dev.x; public class A {}");
        var proj = Path.Combine(root, "proj");
        var d = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central|||false|Native/J", proj, out var err);
        Assert.Null(err);
        Assert.Equal(new[] { "dev/x/A.java" }, d!.JavaAdditions!.Files.Select(f => f.rel));
        Assert.False(d.UseMicrosoftPackage);
        Assert.Null(MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central", proj, out _)!.JavaAdditions);
        Assert.Null(MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central||||Native/None", proj, out var e2));
        Assert.Contains("JavaAdditions 'Native/None'", e2);
        Assert.Null(AndroidPlan.GroupDeclaration(new[] { d, d with { Id = "Other" } }).JavaAdditions);
    }

    [Fact]
    public void Android_binding_key_gets_one_line_for_additions_only_when_declared()
    {
        Write("j/A.java", "class A {}");
        var d = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central", root, out _)!;
        var a = new Dictionary<string, string> { ["tfm"] = "net11.0-android", ["min-sdk"] = "24" };
        var k = AndroidCommands.BindingKey(d, a, "tool", "{}");
        Assert.DoesNotContain("additions=", k);
        Assert.StartsWith("format=nativebinding-android-binding-v5\n", k);
        Assert.EndsWith("local=\n", k);
        var withAdds = d with { JavaAdditions = AdditionsSource.Read("j", root, ".java", "JavaAdditions", out _) };
        var k2 = AndroidCommands.BindingKey(withAdds, a, "tool", "{}");
        Assert.Equal(k + "additions=" + withAdds.JavaAdditions!.Hash + "\n", k2);
        Write("j/A.java", "class A { }");
        Assert.NotEqual(k2, AndroidCommands.BindingKey(d with { JavaAdditions = AdditionsSource.Read("j", root, ".java", "JavaAdditions", out _) }, a, "tool", "{}"));
    }

    [Fact]
    public void Javac_errors_of_the_additions_name_the_developers_file_line_and_symbol()
    {
        Write("p/Adds/dev/x/Bad.java", "x");
        var add = AdditionsSource.Read("Adds", Path.Combine(root, "p"), ".java", "JavaAdditions", out _)!;
        var src = Path.Combine(root, "proj", "additions-src");
        var output = string.Join("\n", new[]
        {
            src + "/dev/x/Bad.java:3: error: cannot find symbol",
            "    public static int f() { return missingThing + 1; }",
            "                                   ^",
            "  symbol:   variable missingThing",
            "  location: class Bad",
            src + "/dev/x/Bad.java:5: error: ';' expected",
            "2 errors",
        });
        var e = AndroidBinding.AdditionsJavacErrors(output, src, add);
        Assert.Equal(new[] { "Adds/dev/x/Bad.java:3: error: cannot find symbol (symbol: variable missingThing)", "Adds/dev/x/Bad.java:5: error: ';' expected" }, e);
    }

    static AndroidBinding Binding(string id = "Greeter")
    {
        var decl = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central||" + "|" + "|", "/", out _)! with { Id = id };
        var plan = new AndroidPlan
        {
            Declaration = decl, Mode = "generate", Modules = new List<PlanModule>(), Unresolved = new(), Errors = new(), Redirects = new(),
            SnapshotHash = "x", PackageReferences = new(),
        };
        return new AndroidBinding(new AndroidBindingOptions { Plan = plan, Source = new FixtureSource(new Dictionary<string, string>()), OutDir = "", PackagesDir = "" });
    }

    [Fact]
    public void Classes_of_the_additions_that_exist_already_are_refused()
    {
        var taken = new Dictionary<string, string> { ["dev/nbexp/core/Calc"] = "dev.nbexp.fixture:core:1.0.0", ["dev/nbexp/greeter/GreeterCompanion"] = "a facade NativeBinding generates" };
        var c = Binding().AdditionsCollisions(new[] { "dev/nbexp/core/Calc", "dev/nbexp/extras/Fine", "dev/nbexp/greeter/GreeterCompanion", CoroutineFacade.JavaPackage("Greeter").Replace('.', '/') + "/Mine" }, taken);
        Assert.Equal(3, c.Count);
        Assert.Contains("dev.nbexp.core.Calc (also in dev.nbexp.fixture:core:1.0.0)", c);
        Assert.Contains(c, x => x.StartsWith("dev.nbexp.greeter.GreeterCompanion (also in a facade", StringComparison.Ordinal));
        Assert.Contains(c, x => x.Contains("coroutine helper"));
    }

    [Fact]
    public void Additions_census_is_appended_and_flagged()
    {
        var lib = JsonNode.Parse("""{"classes":[{"jvm":"a/A","name":"a.A","members":[]}]}""")!.AsObject();
        var add = JsonNode.Parse("""{"classes":[{"jvm":"x/X","name":"x.X","members":[]}]}""")!.AsObject();
        var m = AndroidBinding.WithAdditions(lib, add);
        Assert.Equal(new[] { "a/A", "x/X" }, m["classes"]!.AsArray().Select(c => c!["jvm"]!.GetValue<string>()));
        Assert.Null(m["classes"]![0]!["additions"]);
        Assert.True(m["classes"]![1]!["additions"]!.GetValue<bool>());
        Assert.Null(lib["classes"]![0]!["additions"]);   // the library census itself is not changed
        Assert.Single(lib["classes"]!.AsArray());
    }

    [Fact]
    public void Android_failures_map_to_nb2021_nb2022_and_refusals_name_the_remedy()
    {
        var d = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central", "/", out _)!;
        var compile = JsonNode.Parse("""{"status":"additions-compile-error","additions":{"errors":["Adds/A.java:3: error: x"]}}""");
        Assert.Equal("NB2021", AndroidCommands.AdditionsFailure(d, compile)!.Value.code);
        Assert.Contains("Adds/A.java:3: error: x", AndroidCommands.AdditionsFailure(d, compile)!.Value.text);
        var clash = JsonNode.Parse("""{"status":"additions-collision","additions":{"errors":["dev.x.A (also in y)"]}}""");
        Assert.Equal("NB2022", AndroidCommands.AdditionsFailure(d, clash)!.Value.code);
        Assert.Null(AndroidCommands.AdditionsFailure(d, JsonNode.Parse("""{"status":"compile-error"}""")));
        Assert.Contains("MicrosoftPackage=\"false\"", AndroidCommands.AdditionsRefusal(d, "microsoft-package"));
        Assert.Contains("A, B share bundled modules", AndroidCommands.AdditionsRefusal(d, "group", new[] { "A", "B" }));
    }

    [Fact]
    public void Nb2023_and_nb2016_see_additions_apart()
    {
        Write("j/A.java", "class A {}");
        var d = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central", "/", out _)! with { JavaAdditions = AdditionsSource.Read("j", root, ".java", "JavaAdditions", out _) };
        var report = JsonNode.Parse("""
            {"declarations":[
              {"path":"dev.lib.Lib.f()","status":"emitted"},
              {"path":"dev.x.Half.ok()","status":"emitted","additions":true},
              {"path":"dev.x.Half.hidden()","status":"dropped","reason":"not in the generated code","additions":true},
              {"path":"dev.x.Gone.f()","status":"dropped","reason":"type removed by the compile fallback: CS0001","additions":true}],
             "fallback":{"removals":[{"xpath":"/api/package[@name='dev.x']/class[@name='Gone']","error":"CS0001"}]},
             "additions":{"removedTypes":["dev.x.Gone"]}}
            """)!.AsObject();
        Assert.Empty(AndroidCommands.RemovedTypes(report));      // not "a public type of the declared library" (NB2016)
        var path = Path.Combine(root, "report.json");
        File.WriteAllText(path, report.ToJsonString());
        var w = AndroidCommands.AdditionsWarnings(d, path);
        Assert.Equal(3, w.Count);
        Assert.Contains(w, x => x.Contains("the class dev.x.Gone of the JavaAdditions"));
        Assert.Contains(w, x => x.Contains("dev.x.Half.hidden() of the JavaAdditions (j) is not bound: not in the generated code"));
        Assert.Empty(AndroidCommands.AdditionsWarnings(d with { JavaAdditions = null }, path));
    }

    [Fact]
    public void Binding_project_binds_the_additions_jar()
    {
        Write("j/dev/x/A.java", "package dev.x; public class A {}");
        var dir = Path.Combine(root, "out");
        var decl = MavenDeclaration.Parse("dev.nbexp.fixture:greeter|1.0.0|Central", "/", out _)! with { Repositories = new[] { MavenRepository.Central } };
        var plan = new AndroidPlan
        {
            Declaration = decl, Mode = "generate", Modules = new List<PlanModule> { new() { Coordinate = "dev.nbexp.fixture:greeter:1.0.0", Kind = "declared", Bind = true } },
            Unresolved = new(), Errors = new(), Redirects = new(), SnapshotHash = "x", PackageReferences = new(),
        };
        var b = new AndroidBinding(new AndroidBindingOptions { Plan = plan, Source = new FixtureSource(new Dictionary<string, string>()), OutDir = dir, PackagesDir = "/packages",
            Additions = AdditionsSource.Read("j", root, ".java", "JavaAdditions", out _) });
        b.WriteProject(new() { ("/m2/greeter-1.0.0.jar", "dev.nbexp.fixture:greeter:1.0.0", true, true) }, new List<CompanionFacade.Result>());
        var proj = File.ReadAllText(Path.Combine(dir, "binding", "Greeter.Binding.csproj"));
        Assert.Contains("<AndroidLibrary Include=\"additionsjar/Greeter.additions.jar\" Bind=\"true\" />", proj);
        Assert.DoesNotContain("additions", File.ReadAllText(Path.Combine(dir, "binding", "Transforms", "Metadata.xml")));
    }
}
