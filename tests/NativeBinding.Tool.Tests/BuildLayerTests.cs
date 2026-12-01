using NativeBinding.Tool.Build;
using NativeBinding.Tool.Integration;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// The build and cache layer after the review (docs/research/build-layer-hardening.md): pins and the lock file (A3),
/// the entry manifest (B1), the iOS reference assembly (B4), atomic state files (B5), argument file and escaping (B6).
/// </summary>
public class BuildLayerTests
{
    // Package.resolved as xcodebuild wrote it for mixpanel-swift 7.1.1 (format 2)
    const string MixpanelResolved = """
        {
          "pins" : [
            {
              "identity" : "mixpanel-swift",
              "kind" : "remoteSourceControl",
              "location" : "https://github.com/mixpanel/mixpanel-swift",
              "state" : {
                "revision" : "37785d3be2d5594ab96a5fa8fa536013ffe7eaae",
                "version" : "7.1.1"
              }
            },
            {
              "identity" : "mixpanel-swift-common",
              "kind" : "remoteSourceControl",
              "location" : "https://github.com/mixpanel/mixpanel-swift-common.git",
              "state" : {
                "revision" : "62805701f548153218e5dfa5a1970dd7f211a2fa",
                "version" : "2.1.0"
              }
            }
          ],
          "version" : 2
        }
        """;

    static string Temp(string name)
    {
        var d = Path.Combine(AppContext.BaseDirectory, "nb-" + name + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Pins_are_read_from_package_resolved_and_written_back_equivalently()
    {
        var pins = Pins.FromResolved(MixpanelResolved);
        Assert.Equal(2, pins.Count);
        Assert.Equal("mixpanel-swift-common", pins[1].Identity);
        Assert.Equal("62805701f548153218e5dfa5a1970dd7f211a2fa", pins[1].Revision);
        Assert.Equal("2.1.0", pins[1].Version);
        var again = Pins.FromResolved(Pins.ToResolved(pins));
        Assert.Equal(pins, again);
        Assert.Equal(Pins.Hash(pins), Pins.Hash(Pins.FromJson(Pins.ToJson(pins))));
        Assert.DoesNotContain("originHash", Pins.ToResolved(pins));
    }

    [Fact]
    public void A_new_revision_of_a_transitive_package_changes_the_pins_hash()
    {
        var pins = Pins.FromResolved(MixpanelResolved);
        var moved = Pins.FromResolved(MixpanelResolved.Replace("62805701f548153218e5dfa5a1970dd7f211a2fa", "1111111111111111111111111111111111111111").Replace("2.1.0", "2.2.0"));
        Assert.NotEqual(Pins.Hash(pins), Pins.Hash(moved));
        // a moved tag: same version, other revision
        var retagged = Pins.FromResolved(MixpanelResolved.Replace("37785d3be2d5594ab96a5fa8fa536013ffe7eaae", "2222222222222222222222222222222222222222"));
        Assert.NotEqual(Pins.Hash(pins), Pins.Hash(retagged));
        Assert.Equal(Pins.Hash(pins), Pins.Hash(Enumerable.Reverse(pins)));
    }

    [Fact]
    public void Group_pins_are_the_union_when_members_agree_and_a_conflict_otherwise()
    {
        var core = new Pin("core", "remoteSourceControl", "https://example.invalid/core", "aaa", "1.2.0", null);
        var core13 = core with { Revision = "bbb", Version = "1.3.0" };
        var a = new Pin("a", "remoteSourceControl", "https://example.invalid/a", "a1", "1.0.0", null);
        var b = new Pin("b", "remoteSourceControl", "https://example.invalid/b", "b1", "2.0.0", null);
        var (union, conflicts) = Pins.Union(new (string, IReadOnlyList<Pin>)[] { ("A", new[] { a, core }), ("B", new[] { b, core }) });
        Assert.Empty(conflicts);
        Assert.Equal(new[] { "a", "b", "core" }, union!.Select(p => p.Identity));
        var (none, c2) = Pins.Union(new (string, IReadOnlyList<Pin>)[] { ("A", new[] { a, core }), ("B", new[] { b, core13 }) });
        Assert.Null(none);
        Assert.Equal(new[] { "core: 1.2.0 (A), 1.3.0 (B)" }, c2);
    }

    [Fact]
    public void Lock_file_round_trips_deterministically_and_records_are_tied_to_the_declaration()
    {
        var l = new LockFile();
        var pins = Pins.FromResolved(MixpanelResolved);
        l.Declarations["Mixpanel"] = ("git https://github.com/mixpanel/mixpanel-swift 7.1.1 products=Mixpanel", pins);
        l.Declarations["A"] = ("path FeatureA products=FeatureA", new List<Pin>());
        l.Groups["A_B"] = ("A=[x] B=[y]", pins);
        var text = l.ToText();
        var back = LockFile.Parse(text);
        Assert.Equal(text, back.ToText());
        Assert.True(text.IndexOf("\"A\"", StringComparison.Ordinal) < text.IndexOf("\"Mixpanel\"", StringComparison.Ordinal));   // sorted
        Assert.Equal(pins, back.For("Mixpanel", "git https://github.com/mixpanel/mixpanel-swift 7.1.1 products=Mixpanel"));
        Assert.Null(back.For("Mixpanel", "git https://github.com/mixpanel/mixpanel-swift 7.1.2 products=Mixpanel"));   // stale
        Assert.Null(back.For("Other", "anything"));
        Assert.Equal(pins, back.ForGroup("A_B", "A=[x] B=[y]"));
        Assert.Null(back.ForGroup("A_B", "A=[x] B=[z]"));
        Assert.Throws<FormatException>(() => LockFile.Parse("{\"format\":\"other\"}"));
    }

    [Fact]
    public void Lock_file_is_written_only_when_its_content_changes()
    {
        var dir = Temp("lock");
        try
        {
            var path = Path.Combine(dir, "NativeBinding.lock.json");
            Assert.True(LockFile.Save(path, "one\n"));
            var t = File.GetLastWriteTimeUtc(path);
            Assert.False(LockFile.Save(path, "one\n"));
            Assert.Equal(t, File.GetLastWriteTimeUtc(path));
            Assert.True(LockFile.Save(path, "two\n"));
            Assert.Equal("two\n", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(dir));          // no temporary file left
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Lock_identity_names_source_version_and_products_but_not_local_content()
    {
        var git = Declaration.Parse("https://github.com/kean/Nuke|13.2.3|NukeUI;Nuke|", "/", out _)!;
        Assert.Equal("git https://github.com/kean/Nuke 13.2.3 products=Nuke;NukeUI", git.LockIdentity());
        var local = new Declaration("../FeatureA", null, new List<string> { "FeatureA" }, "FeatureA", "/x/FeatureA");
        Assert.Equal("path FeatureA products=FeatureA", local.LockIdentity());
    }

    static string Entry(out string dir)
    {
        dir = Temp("entry");
        Directory.CreateDirectory(Path.Combine(dir, "lib"));
        File.WriteAllText(Path.Combine(dir, "lib", "X.Binding.dll"), "assembly");
        File.WriteAllText(Path.Combine(dir, "lib", "X.Binding.resources.zip"), "framework payload");
        EntryManifest.Write(dir);
        return dir;
    }

    [Fact]
    public void Entry_manifest_accepts_an_intact_entry()
    {
        Entry(out var dir);
        try
        {
            Assert.Null(EntryManifest.Verify(dir, new[] { "lib/X.Binding.dll" }));
            Assert.Equal(2, File.ReadAllLines(Path.Combine(dir, EntryManifest.FileName)).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("deleted", "missing lib/X.Binding.resources.zip")]
    [InlineData("truncated", "size changed: lib/X.Binding.resources.zip")]
    [InlineData("altered", "content changed: lib/X.Binding.resources.zip")]
    [InlineData("nomanifest", "no files.txt")]
    public void Entry_manifest_rejects_a_damaged_entry(string damage, string expected)
    {
        Entry(out var dir);
        try
        {
            var zip = Path.Combine(dir, "lib", "X.Binding.resources.zip");
            switch (damage)
            {
                case "deleted": File.Delete(zip); break;
                case "truncated": File.WriteAllText(zip, "frame"); break;
                case "altered": File.WriteAllText(zip, "framework PAYLOAD"); break;
                case "nomanifest": File.Delete(Path.Combine(dir, EntryManifest.FileName)); break;
            }
            Assert.Equal(expected, EntryManifest.Verify(dir, new[] { "lib/X.Binding.dll" }));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Entry_manifest_requires_the_binding_assembly_to_be_listed()
    {
        Entry(out var dir);
        try { Assert.Equal("not in files.txt: lib/Y.Binding.dll", EntryManifest.Verify(dir, new[] { "lib/Y.Binding.dll" })); }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("https://example.invalid/x\n|1.0.0|X|")]
    [InlineData("https://example.invalid/x|1.0.0|X\tY|")]
    public void Control_characters_in_a_declaration_are_refused(string raw)
    {
        Assert.Null(Declaration.Parse(raw, "/", out var error));
        Assert.Contains("control characters", error);
    }

    [Fact]
    public void Manifest_values_are_escaped_for_swift_string_literals()
    {
        Assert.Equal("a\\\"b\\\\c", Pipeline.Lit("a\"b\\c"));
        Assert.Equal("https://github.com/kean/Nuke", Pipeline.Lit("https://github.com/kean/Nuke"));
    }

    [Fact]
    public void Atomic_write_leaves_no_temporary_file()
    {
        var dir = Temp("atomic");
        try
        {
            var f = Path.Combine(dir, "references.txt");
            Resolver.WriteAtomically(f, new[] { "a", "b" });
            Resolver.WriteAtomically(f, new[] { "c" });
            Assert.Equal(new[] { "c" }, File.ReadAllLines(f));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// nbtool resolve with an argument file whose iOS reference assembly does not exist: NB1008 naming the path, no
    /// fallback to a path on this Mac, and nothing started (it fails before the toolchain is read).
    /// </summary>
    [Fact]
    public void Missing_ios_reference_assembly_is_an_error_not_a_fallback()
    {
        var dir = Temp("resolve");
        try
        {
            var state = Path.Combine(dir, "state");
            var args = Path.Combine(dir, "args.txt");
            File.WriteAllLines(args, new[]
            {
                "project-dir=" + dir, "state-dir=" + state, "cache-dir=" + Path.Combine(dir, "cache"), "tfm=net10.0-ios",
                "rid=iossimulator-arm64", "min-ios=17.0", "ios-ref=" + Path.Combine(dir, "nowhere", "Microsoft.iOS.dll"),
                "configuration=Release", "package=https://github.com/kean/Nuke|13.2.3|Nuke;NukeUI|Nuke",
            });
            Assert.Equal(1, Program.Main(new[] { "resolve", "--args-file", args }));
            var err = File.ReadAllText(Path.Combine(state, "errors.txt"));
            Assert.StartsWith("NB1008|1|", err);
            Assert.Contains(Path.Combine(dir, "nowhere", "Microsoft.iOS.dll"), err);
            Assert.Equal("", File.ReadAllText(Path.Combine(state, "references.txt")));
            Assert.False(Directory.Exists(Path.Combine(dir, "cache")));
            // the run record: one JSON line per run with the target framework and the error codes (verify.py reads it
            // instead of counting "NativeBindingResolve:" lines, whose layout depends on MSBuild's logger)
            Program.Main(new[] { "resolve", "--args-file", args });
            var runs = File.ReadAllLines(Path.Combine(state, "runs.jsonl"));
            Assert.Equal(2, runs.Length);
            var rec = System.Text.Json.Nodes.JsonNode.Parse(runs[1])!;
            Assert.Equal("net10.0-ios", rec["tfm"]!.GetValue<string>());
            Assert.Equal("NB1008", rec["errors"]![0]!.GetValue<string>());
            Assert.Equal(0, rec["processes"]!.AsArray().Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Locked_mode_without_a_lock_file_is_an_error()
    {
        var dir = Temp("locked");
        try
        {
            var iosRef = Path.Combine(dir, "Microsoft.iOS.dll");
            File.WriteAllText(iosRef, "");
            var state = Path.Combine(dir, "state");
            var args = Path.Combine(dir, "args.txt");
            File.WriteAllLines(args, new[]
            {
                "project-dir=" + dir, "state-dir=" + state, "cache-dir=" + Path.Combine(dir, "cache"), "tfm=net10.0-ios",
                "rid=iossimulator-arm64", "ios-ref=" + iosRef, "lock-file=" + Path.Combine(dir, "NativeBinding.lock.json"),
                "lock-mode=locked", "package=https://github.com/kean/Nuke|13.2.3|Nuke|Nuke",
            });
            Assert.Equal(1, Program.Main(new[] { "resolve", "--args-file", args }));
            var err = File.ReadAllText(Path.Combine(state, "errors.txt"));
            Assert.StartsWith("NB1007|1|", err);
            Assert.Contains("no lock file", err);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Configuration_other_than_debug_or_release_is_an_error()
    {
        var dir = Temp("config");
        try
        {
            var state = Path.Combine(dir, "state");
            var args = Path.Combine(dir, "args.txt");
            File.WriteAllLines(args, new[]
            {
                "project-dir=" + dir, "state-dir=" + state, "cache-dir=" + Path.Combine(dir, "cache"), "tfm=net10.0-ios",
                "rid=iossimulator-arm64", "configuration=Staging", "package=https://github.com/kean/Nuke|13.2.3|Nuke|Nuke",
            });
            Assert.Equal(1, Program.Main(new[] { "resolve", "--args-file", args }));
            Assert.StartsWith("NB1008|1|", File.ReadAllText(Path.Combine(state, "errors.txt")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_empty_value_in_the_argument_file_stays_empty()
    {
        // rid= (no RuntimeIdentifier) must mean "both slices", not swallow the next option
        var dir = Temp("emptyrid");
        try
        {
            var state = Path.Combine(dir, "state");
            var args = Path.Combine(dir, "args.txt");
            File.WriteAllLines(args, new[]
            {
                "project-dir=" + dir, "state-dir=" + state, "cache-dir=" + Path.Combine(dir, "cache"), "tfm=net10.0-ios",
                "rid=", "configuration=Staging", "package=https://github.com/kean/Nuke|13.2.3|Nuke|Nuke",
            });
            Program.Main(new[] { "resolve", "--args-file", args });
            // reaching the configuration check proves rid= was read as "" (slice both), not as "--configuration"
            Assert.Contains("NativeBindingConfiguration 'Staging'", File.ReadAllText(Path.Combine(state, "errors.txt")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Licence_files_of_every_package_are_collected_and_missing_ones_listed()
    {
        var dir = Temp("lic");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "pkgs", "alpha"));
            File.WriteAllText(Path.Combine(dir, "pkgs", "alpha", "LICENSE"), "MIT");
            File.WriteAllText(Path.Combine(dir, "pkgs", "alpha", "Package.swift"), "");
            Directory.CreateDirectory(Path.Combine(dir, "pkgs", "beta"));
            File.WriteAllText(Path.Combine(dir, "pkgs", "beta", "LICENCE.txt"), "Apache");
            File.WriteAllText(Path.Combine(dir, "pkgs", "beta", "NOTICE"), "notice");
            Directory.CreateDirectory(Path.Combine(dir, "pkgs", "gamma"));
            File.WriteAllText(Path.Combine(dir, "pkgs", "gamma", "README.md"), "no licence");
            var outDir = Path.Combine(dir, "licenses");
            Pipeline.CollectLicenses(Directory.GetDirectories(Path.Combine(dir, "pkgs")), outDir);
            Assert.Equal(new[] { "alpha/LICENSE", "beta/LICENCE.txt", "beta/NOTICE", "MISSING.txt" },
                Directory.GetFiles(outDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(outDir, f).Replace('\\', '/')).OrderBy(x => x == "MISSING.txt" ? "zz" : x, StringComparer.Ordinal));
            Assert.Equal("gamma\n", File.ReadAllText(Path.Combine(outDir, "MISSING.txt")));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The binding project must not let the SDK ask git: with the cache directory inside a repository the
    /// assembly carried that repository's commit ("1.0.0+&lt;commit&gt;"), so one declaration gave other bytes after a
    /// commit (found on 2026-11-30; proven on built assemblies by scripts/verify.py, P6 and A).</summary>
    [Fact]
    public void Binding_project_takes_nothing_from_the_repository_it_is_built_in()
    {
        var dir = Temp("bindingproj");
        try
        {
            new Pipeline(new PipelineOptions { Id = "Mini", Products = new() { "Mini" }, OutDir = dir, WorkDir = dir })
                .WriteBindingProject(dir, "Mini", "");
            var proj = File.ReadAllText(Path.Combine(dir, "Mini.Binding.csproj"));
            Assert.Contains("<EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>", proj);
            Assert.Contains("<SourceRevisionId></SourceRevisionId>", proj);
            Assert.Contains("<IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>", proj);
            Assert.Contains("<Deterministic>true</Deterministic>", proj);
            Assert.Contains("<DebugType>none</DebugType>", proj);
            // standalone: nothing of a Directory.Build.props above the cache directory either
            Assert.Equal("<Project />\n", File.ReadAllText(Path.Combine(dir, "Directory.Build.props")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Pack_refuses_an_entry_that_does_not_verify_or_lacks_licences()
    {
        Entry(out var dir);
        var outDir = Temp("packout");
        try
        {
            Assert.Equal(1, Packer.Run(dir, "My Package", "1.0.0", outDir, "dotnet", false));          // invalid id
            Assert.Equal(1, Packer.Run(dir, "My.Package", "1.0", outDir, "dotnet", false));            // invalid version
            File.WriteAllText(Path.Combine(dir, "key.txt"), "targetFramework=net10.0-ios\n");
            Assert.Equal(1, Packer.Run(dir, "My.Package", "1.0.0", outDir, "dotnet", false));          // no licenses/ folder
            Directory.CreateDirectory(Path.Combine(dir, "licenses"));
            File.WriteAllText(Path.Combine(dir, "licenses", "MISSING.txt"), "gamma\n");
            Assert.Equal(1, Packer.Run(dir, "My.Package", "1.0.0", outDir, "dotnet", false));          // a package without licence
            File.Delete(Path.Combine(dir, "lib", "X.Binding.resources.zip"));
            Assert.Equal(1, Packer.Run(dir, "My.Package", "1.0.0", outDir, "dotnet", true));           // entry damaged
            Assert.Empty(Directory.GetFiles(outDir, "*.nupkg"));
        }
        finally { Directory.Delete(dir, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void A_compiler_crash_on_the_wrapper_is_told_apart_from_diagnostics()
    {
        const string crash = "Found ownership error?!\nPlease submit a bug report (https://swift.org/contributing/#reporting-bugs) and include the crash backtrace.\n" +
                             "The following build commands failed:\n\tSwiftCompile normal arm64 /w/pkg/Sources/NBStreamChat/Wrapper.swift (in target 'NBStreamChat')\n";
        Assert.True(Pipeline.CompilerCrashedOnWrapper(crash));
        Assert.False(Pipeline.CompilerCrashedOnWrapper("/w/Wrapper.swift:12:3: error: cannot find 'x' in scope\n** BUILD FAILED **\n"));
        Assert.False(Pipeline.CompilerCrashedOnWrapper("Please submit a bug report\n\tSwiftCompile normal arm64 /w/checkouts/Lib/Sources/Lib/File.swift\n"));
        var plain = Pipeline.WrapperManifest("NBX", "17.0", ".package(path: \"../src/X\")", ".product(name: \"X\", package: \"X\")", objcLinkage: false);
        Assert.DoesNotContain("-Onone", plain);
        Assert.Contains("swiftSettings: [.unsafeFlags([\"-Onone\"])]",
            Pipeline.WrapperManifest("NBX", "17.0", ".package(path: \"../src/X\")", ".product(name: \"X\", package: \"X\")", objcLinkage: false, wrapperOnone: true));
    }

    [Fact]
    public void Header_search_paths_are_retried_only_for_a_missing_header()
    {
        // the log of FirebaseAuth declared alone (vendor-sdks-at-runtime.md, defect 5)
        const string missingHeader = "/w/checkouts/firebase-ios-sdk/FirebaseCore/Extension/FIRAppInternal.h:20:9: error: 'FirebaseCore/FIRApp.h' file not found\n" +
                                     "Failed to load module: FirebaseAuth\n";
        Assert.True(Pipeline.NeedsHeaderSearchPaths(missingHeader, "FirebaseAuth"));
        Assert.False(Pipeline.NeedsHeaderSearchPaths(missingHeader, "FirebaseCore"));                       // another module failed
        Assert.False(Pipeline.NeedsHeaderSearchPaths("/w/X.swift:1:8: error: no such module 'Y'\nFailed to load module: X\n", "X")); // not a header
        Assert.False(Pipeline.NeedsHeaderSearchPaths("warning: 'FirebaseCore/FIRApp.h' file not found\n", "FirebaseAuth"));      // loaded
    }

    // clang's JSON AST dump of `enum nb_enum_values` (shape as clang 21 prints it, trimmed to what is read)
    static string ClangDump(params string?[] values) =>
        "Dumping nb_enum_values:\n{ \"kind\": \"EnumDecl\", \"name\": \"nb_enum_values\", \"inner\": [" +
        string.Join(",", values.Select((v, i) => $"{{ \"kind\": \"EnumConstantDecl\", \"name\": \"nb_{i}\", \"inner\": [" +
            (v == null ? "" : $"{{ \"kind\": \"ConstantExpr\", \"value\": \"{v}\" }}") + "] }")) + "] }\n";

    [Fact]
    public void C_enum_constants_come_from_the_digester_dump_of_the_module_itself()
    {
        var dump = File.ReadAllText(Path.Combine(Fixtures.Dir("ObjcKit"), "ObjcKit.api.json"));
        var enums = Pipeline.CEnumConstants(dump);
        Assert.Equal(new[] { "OKColorRed", "OKColorGreen", "OKColorBlue" }, enums["c:@E@OKColor"]);
        Assert.All(enums.Keys, k => Assert.StartsWith("c:@E@", k));
    }

    [Fact]
    public void C_enum_translation_unit_and_values_file_are_deterministic_and_path_free()
    {
        var consts = new[] { "OKColorRed", "OKColorGreen", "OKColorBlue" };
        Assert.Equal("@import ObjcKit;\nenum nb_enum_values : long long {\n    nb_0 = (long long)(OKColorRed),\n    nb_1 = (long long)(OKColorGreen),\n    nb_2 = (long long)(OKColorBlue),\n};\n",
            Pipeline.CEnumTranslationUnit("ObjcKit", consts));
        var values = Pipeline.ParseCEnumValues(ClangDump("1", "2", "4"), consts)!;
        var text = Pipeline.CEnumValuesJson(values);
        // the same bytes as the checked-in fixture the generator's tests use (produced by clang on ObjcKit's headers)
        Assert.Equal(File.ReadAllText(Path.Combine(Fixtures.Dir("ObjcKit"), "ObjcKit.cenums.json")), text);
        Assert.Equal(text, Pipeline.CEnumValuesJson(values.Reverse()));
        Assert.DoesNotContain("/", text);
    }

    [Fact]
    public void An_enum_is_taken_whole_or_not_at_all()
    {
        var consts = new[] { "A", "B" };
        Assert.Null(Pipeline.ParseCEnumValues(ClangDump("1", null), consts));                    // one value missing
        Assert.Null(Pipeline.ParseCEnumValues(ClangDump("1", "18446744073709551615"), consts)); // not a 64-bit signed value
        Assert.Null(Pipeline.ParseCEnumValues("error: use of undeclared identifier 'B'\n", consts));
        Assert.Equal(-1, Pipeline.ParseCEnumValues(ClangDump("0", "-1"), consts)!["B"]);
    }

    [Fact]
    public void Clang_gets_the_digester_search_paths_and_module_maps()
    {
        var args = Pipeline.ClangArgsFromSwift(new[] { "-sdk", "/sdk", "-target", "arm64-apple-ios17.0-simulator", "-I", "/p", "-F", "/f", "-Xcc", "-fmodule-map-file=/m.modulemap" }, "/cache");
        Assert.Equal(new[] { "-x", "objective-c", "-fmodules", "-fsyntax-only", "-fmodules-cache-path=/cache", "-isysroot", "/sdk",
            "-target", "arm64-apple-ios17.0-simulator", "-I", "/p", "-F", "/f", "-fmodule-map-file=/m.modulemap" }, args);
    }

    [Fact]
    public void Member_bindings_build_after_the_members_whose_types_they_use()
    {
        var uses = new Dictionary<string, IReadOnlyList<string>>
        {
            ["FeatureA"] = new[] { "SharedCore" }, ["FeatureB"] = new[] { "SharedCore" }, ["SharedCore"] = Array.Empty<string>(),
        };
        Assert.Equal(new[] { "SharedCore", "FeatureA", "FeatureB" }, Pipeline.BuildOrder(uses));
        Assert.Equal(new[] { "A", "B", "C" }, Pipeline.BuildOrder(new Dictionary<string, IReadOnlyList<string>> { ["C"] = new[] { "B" }, ["B"] = new[] { "A" }, ["A"] = Array.Empty<string>() }));
        Assert.Null(Pipeline.BuildOrder(new Dictionary<string, IReadOnlyList<string>> { ["A"] = new[] { "B" }, ["B"] = new[] { "A" } }));   // cycle: members keep their own sources
    }

    [Fact]
    public void Re_exported_modules_are_read_from_the_digester_imports()
    {
        // the Import entries of MapboxMaps 11.26.0's dump, trimmed
        const string dump = """
            { "ABIRoot": { "kind": "Root", "name": "TopLevel", "children": [
              { "kind": "Import", "name": "Foundation", "printedName": "Foundation" },
              { "kind": "Import", "name": "MapboxCommon.MBXCoordinate2D", "printedName": "MapboxCommon.MBXCoordinate2D" },
              { "kind": "Import", "name": "MapboxCommon", "printedName": "MapboxCommon", "declAttributes": ["Exported"] },
              { "kind": "Import", "name": "MapboxCommon_Private", "printedName": "MapboxCommon_Private" },
              { "kind": "Import", "name": "MapboxCoreMaps", "printedName": "MapboxCoreMaps", "declAttributes": ["Exported"] },
              { "kind": "Import", "name": "Turf", "printedName": "Turf", "declAttributes": ["Exported"] },
              { "kind": "Import", "name": "GoogleMaps.GMSMapView", "printedName": "GoogleMaps.GMSMapView", "declAttributes": ["Exported"] },
              { "kind": "TypeDecl", "name": "MapView", "printedName": "MapView", "declAttributes": ["Exported"] } ] } }
            """;
        Assert.Equal(new[] { "MapboxCommon", "MapboxCoreMaps", "Turf" }, Pipeline.ExportedImports(dump));
    }

    [Fact]
    public void Modules_metadata_is_parsed_and_changes_the_key()
    {
        var d = Declaration.Parse("https://github.com/mapbox/mapbox-maps-ios|11.26.0|MapboxMaps|Mapbox|MapboxMaps;MapboxCommon", "/", out var err)!;
        Assert.Null(err);
        Assert.Equal(new[] { "MapboxMaps", "MapboxCommon" }, d.Modules);
        Assert.Null(Declaration.Parse("https://github.com/kean/Nuke|13.2.3|Nuke|", "/", out _)!.Modules);
        Assert.Null(Declaration.Parse("https://github.com/kean/Nuke|13.2.3|Nuke||Not-A-Module", "/", out var bad));
        Assert.Contains("Modules", bad);
        var k = new CacheKeyInputs
        {
            ToolHash = "t", Id = "Mapbox", Source = "git", Package = "u", Revision = "1", Products = new[] { "MapboxMaps" }, MinIOS = "17.0",
            TargetFramework = "net10.0-ios", Slice = "simulator", Xcode = "x", Swift = "s", DotnetSdk = "d", IosPack = "p", Configuration = "Release", Pins = "h",
        };
        Assert.NotEqual(k.Hash(), (k with { Modules = new[] { "MapboxMaps", "MapboxCommon" } }).Hash());
    }

    [Fact]
    public void Undefined_symbols_at_link_time_map_to_the_members_that_name_them()
    {
        const string log = "Undefined symbols for architecture arm64:\n  \"_MBXLoggingLevelToString\", referenced from:\n      NBMapbox.o\n" +
                           "  \"_OBJC_CLASS_$_MBXGhost\", referenced from:\n      objc-class-ref in NBMapbox.o\nld: symbol(s) not found for architecture arm64\n";
        Assert.Equal(new[] { "MBXGhost", "MBXLoggingLevelToString" }, Pipeline.UndefinedSymbols(log));
        var lines = new[] { "class NBMapbox_Globals {", "  static func a() -> String { MBXLoggingLevelToString(x) }", "  static func b() -> String { MBXLoggingLevelToStringEx(x) }", "}" };
        Assert.Equal(new[] { 2 }, Pipeline.LinesNaming(lines, "MBXLoggingLevelToString"));
        var map = new List<(int, int, string)> { (1, 4, "globals:MapboxCommon"), (2, 2, "c:@F@MBXLoggingLevelToString"), (3, 3, "c:@F@Other"), (0, 0, "header") };
        Assert.Equal("c:@F@MBXLoggingLevelToString", Pipeline.InnermostMember(map, 2));
        Assert.Null(Pipeline.InnermostMember(map, 1));   // only the container: not droppable
    }
}
