using NativeBinding.Tool.Build;
using NativeBinding.Tool.Integration;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// Declarations that share a dependency (docs/research/shared-dependencies.md): what counts as an overlap, how
/// overlapping declarations are grouped, the group's key and name, what cannot be grouped (NB1006), and the local
/// path dependencies of a local package.
/// </summary>
public class SharedDependenciesTests
{
    static BindingGraph G(string[] targets, string[]? packages = null, string[]? types = null, string[]? dyn = null) =>
        new(targets, dyn ?? Array.Empty<string>(), packages ?? Array.Empty<string>(), types ?? Array.Empty<string>());

    // graphs as measured for tests/fixtures/SharedDeps (graph.json of the FeatureA / FeatureB cache entries)
    static readonly BindingGraph FeatureA = G(new[] { "FeatureA", "SharedCore" }, new[] { "featurea@local", "sharedcore@local" },
        new[] { "objc:NBFeatureA_AlphaService", "objc:SCToken", "swift:_$s10SharedCore5TokenCMn" });
    static readonly BindingGraph FeatureB = G(new[] { "FeatureB", "SharedCore" }, new[] { "featureb@local", "sharedcore@local" },
        new[] { "objc:NBFeatureB_BetaService", "objc:SCToken", "swift:_$s10SharedCore5TokenCMn" });
    static readonly BindingGraph Mantis = G(new[] { "Mantis" }, new[] { "mantis@3.1.1" }, new[] { "objc:NBMantis_CropViewController" });
    static readonly BindingGraph Keychain = G(new[] { "KeychainAccess" }, new[] { "keychainaccess@4.2.2" }, new[] { "objc:NBKeychainAccess_Keychain" });

    [Fact]
    public void Declarations_linking_a_common_target_overlap()
    {
        var o = Assert.Single(SharedDependencies.Overlaps(new[] { ("FeatureB", FeatureB), ("FeatureA", FeatureA) }));
        Assert.Equal(("FeatureA", "FeatureB"), (o.A, o.B));
        Assert.Equal(new[] { "SharedCore" }, o.Targets);
        Assert.Empty(o.Frameworks);
    }

    [Fact]
    public void Declarations_sharing_nothing_do_not_overlap_and_form_no_group()
    {
        var members = new[] { ("Mantis", Mantis), ("KeychainAccess", Keychain) };
        Assert.Empty(SharedDependencies.Overlaps(members));
        Assert.Empty(SharedDependencies.Groups(members.Select(m => m.Item1), SharedDependencies.Overlaps(members)));
    }

    [Fact]
    public void A_common_package_without_a_common_target_is_not_an_overlap()
    {
        // two products of one package that link disjoint targets: two frameworks carry no common code
        var a = G(new[] { "PartA" }, new[] { "pkg@1.0.0" });
        var b = G(new[] { "PartB" }, new[] { "pkg@1.0.0" });
        Assert.Empty(SharedDependencies.Overlaps(new[] { ("A", a), ("B", b) }));
    }

    [Fact]
    public void A_common_dynamic_framework_is_an_overlap()
    {
        var a = G(new[] { "A" }, dyn: new[] { "VendorKit" });
        var b = G(new[] { "B" }, dyn: new[] { "VendorKit" });
        var o = Assert.Single(SharedDependencies.Overlaps(new[] { ("A", a), ("B", b) }));
        Assert.Equal(new[] { "VendorKit (dynamic framework)" }, o.Items);
    }

    [Fact]
    public void Groups_are_connected_components_in_id_order()
    {
        // A-B share X, B-C share Y: one group {A, B, C}; D alone stays separate
        var a = G(new[] { "A", "X" });
        var b = G(new[] { "B", "X", "Y" });
        var c = G(new[] { "C", "Y" });
        var d = G(new[] { "D" });
        var members = new[] { ("C", c), ("D", d), ("B", b), ("A", a) };
        var groups = SharedDependencies.Groups(members.Select(m => m.Item1), SharedDependencies.Overlaps(members));
        var g = Assert.Single(groups);
        Assert.Equal(new[] { "A", "B", "C" }, g);
    }

    [Fact]
    public void Two_separate_groups()
    {
        var members = new[] { ("A", G(new[] { "X" })), ("B", G(new[] { "X" })), ("C", G(new[] { "Y" })), ("D", G(new[] { "Y" })), ("E", G(new[] { "Z" })) };
        var groups = SharedDependencies.Groups(members.Select(m => m.Item1), SharedDependencies.Overlaps(members));
        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { "A", "B" }, groups[0]);
        Assert.Equal(new[] { "C", "D" }, groups[1]);
    }

    [Fact]
    public void Version_differences_are_reported_per_package()
    {
        var a = G(new[] { "A", "Core" }, new[] { "a@1.0.0", "core@1.2.0" });
        var b = G(new[] { "B", "Core" }, new[] { "b@2.0.0", "core@1.3.0" });
        Assert.Equal(new[] { "core: 1.2.0 (A), 1.3.0 (B)" }, SharedDependencies.VersionDifferences(new[] { ("A", a), ("B", b) }));
        Assert.Empty(SharedDependencies.VersionDifferences(new[] { ("FeatureA", FeatureA), ("FeatureB", FeatureB) }));
    }

    [Fact]
    public void Types_in_two_final_frameworks_are_duplicates()
    {
        // without grouping, the FeatureA and FeatureB frameworks both export SCToken (measured: "Class SCToken is implemented in both")
        var dup = Assert.Single(SharedDependencies.DuplicateTypes(new[] { ("NBFeatureA", FeatureA), ("NBFeatureB", FeatureB) }));
        Assert.Equal(("NBFeatureA", "NBFeatureB"), (dup.a, dup.b));
        Assert.Equal(new[] { "objc:SCToken", "swift:_$s10SharedCore5TokenCMn" }, dup.types);
        Assert.Empty(SharedDependencies.DuplicateTypes(new[] { ("NBMantis", Mantis), ("NBKeychainAccess", Keychain) }));
    }

    [Fact]
    public void Group_name_joins_ids_and_shortens_long_lists()
    {
        Assert.Equal("FeatureA_FeatureB", SharedDependencies.GroupName(new[] { "FeatureB", "FeatureA" }));
        var many = Enumerable.Range(0, 8).Select(i => "VeryLongDeclarationId" + i).ToList();
        var name = SharedDependencies.GroupName(many);
        Assert.StartsWith("VeryLongDeclarationId0_and7_", name);
        Assert.Equal(name, SharedDependencies.GroupName(many.AsEnumerable().Reverse().ToList()));
        Assert.Equal("FeatureA", SharedDependencies.Carrier(new[] { "FeatureB", "FeatureA" }));
    }

    [Fact]
    public void Group_key_depends_on_every_member_key_and_local_dependency_but_not_on_order()
    {
        var k = SharedDependencies.GroupKeyCanonical("tool1", new[] { ("A", "keyA", ""), ("B", "keyB", "../Core\tabc\n") }, "p1");
        Assert.Equal(k, SharedDependencies.GroupKeyCanonical("tool1", new[] { ("B", "keyB", "../Core\tabc\n"), ("A", "keyA", "") }, "p1"));
        Assert.NotEqual(k, SharedDependencies.GroupKeyCanonical("tool2", new[] { ("A", "keyA", ""), ("B", "keyB", "../Core\tabc\n") }, "p1"));
        Assert.NotEqual(k, SharedDependencies.GroupKeyCanonical("tool1", new[] { ("A", "keyA2", ""), ("B", "keyB", "../Core\tabc\n") }, "p1"));
        Assert.NotEqual(k, SharedDependencies.GroupKeyCanonical("tool1", new[] { ("A", "keyA", ""), ("B", "keyB", "../Core\tabd\n") }, "p1"));
        Assert.NotEqual(k, SharedDependencies.GroupKeyCanonical("tool1", new[] { ("A", "keyA", ""), ("B", "keyB", "../Core\tabc\n"), ("C", "keyC", "") }, "p1"));
        Assert.NotEqual(k, SharedDependencies.GroupKeyCanonical("tool1", new[] { ("A", "keyA", ""), ("B", "keyB", "../Core\tabc\n") }, "p2"));
    }

    [Fact]
    public void Graph_record_round_trips_sorted_and_rejects_other_formats()
    {
        var g = G(new[] { "b", "a", "a" }, new[] { "p@1" }, new[] { "objc:Z", "objc:A" });
        var text = g.ToJson();
        var back = BindingGraph.Parse(text)!;
        Assert.Equal(new[] { "a", "b" }, back.LinkedTargets);
        Assert.Equal(new[] { "objc:A", "objc:Z" }, back.Types);
        Assert.Equal(text, back.ToJson());
        Assert.Null(BindingGraph.Parse("{\"format\":\"something-else\"}"));
        Assert.Null(BindingGraph.Parse("not json"));
        Assert.Equal(("sharedcore", "local"), BindingGraph.SplitPackage("sharedcore@local"));
    }

    static GroupMember M(string id, string? url = null, string? version = null, string? path = null) =>
        new() { Id = id, Url = url, Version = version, LocalPath = path, Products = new List<string> { id }, EntryDir = "/entry/" + id };

    [Fact]
    public void Same_git_package_with_two_versions_cannot_be_grouped()
    {
        var err = Pipeline.GroupConflict(new[] { M("Nuke", "https://github.com/kean/Nuke", "13.2.3"), M("NukeUI", "https://github.com/kean/Nuke/", "13.2.2") });
        Assert.NotNull(err);
        Assert.Contains("different versions", err);
        Assert.Null(Pipeline.GroupConflict(new[] { M("Nuke", "https://github.com/kean/Nuke", "13.2.3"), M("NukeUI", "https://github.com/kean/Nuke", "13.2.3") }));
    }

    [Fact]
    public void Two_local_packages_with_one_directory_name_cannot_be_grouped()
    {
        Assert.NotNull(Pipeline.GroupConflict(new[] { M("A", path: "/x/one/Core"), M("B", path: "/x/two/Core") }));
        Assert.Null(Pipeline.GroupConflict(new[] { M("A", path: "/x/one/Core"), M("B", path: "/x/one/Core") }));
    }

    [Fact]
    public void Group_manifest_has_one_wrapper_target_per_member_and_one_dynamic_product()
    {
        var text = Pipeline.GroupManifest("NBFeatureA_FeatureB", "17.0",
            new[] { ".package(path: \"../src/FeatureA\")", ".package(path: \"../src/FeatureB\")" },
            new (string, IReadOnlyList<string>, bool, bool)[]
            {
                ("NBFeatureA", new[] { ".product(name: \"FeatureA\", package: \"FeatureA\")" }, false, false),
                ("NBFeatureB", new[] { ".product(name: \"FeatureB\", package: \"FeatureB\")" }, true, true),
            });
        Assert.Contains("products: [.library(name: \"NBFeatureA_FeatureB\", type: .dynamic, targets: [\"NBFeatureA\", \"NBFeatureB\"])]", text);
        Assert.Contains(".target(name: \"NBFeatureA\", dependencies: [.product(name: \"FeatureA\", package: \"FeatureA\")])", text);
        Assert.Contains(".target(name: \"NBFeatureB\", dependencies: [.product(name: \"FeatureB\", package: \"FeatureB\")], swiftSettings: [.unsafeFlags([\"-Onone\"])], linkerSettings: [.unsafeFlags([\"-Xlinker\", \"-ObjC\"])])", text);
        Assert.Contains("platforms: [.iOS(.v17)]", text);
    }

    [Fact]
    public void A_changed_local_path_dependency_makes_the_entry_stale()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "nb-localdeps-" + Guid.NewGuid().ToString("N"));   // under .work/build
        try
        {
            var core = Path.Combine(root, "Core");
            var feature = Path.Combine(root, "Feature");
            var entry = Path.Combine(root, "entry");
            Directory.CreateDirectory(core);
            Directory.CreateDirectory(feature);
            Directory.CreateDirectory(entry);
            File.WriteAllText(Path.Combine(core, "Package.swift"), "// core v1\n");
            File.WriteAllText(Path.Combine(feature, "Package.swift"), "// feature\n");
            var d = new Declaration(feature, null, new List<string> { "Feature" }, "Feature", feature);
            Assert.True(Resolver.LocalDepsUnchanged(entry, d));          // no local-deps.txt: nothing to check
            File.WriteAllText(Path.Combine(entry, "local-deps.txt"), "../Core\t" + ContentHash.OfDirectory(core) + "\n");
            Assert.True(Resolver.LocalDepsUnchanged(entry, d));
            File.WriteAllText(Path.Combine(core, "Package.swift"), "// core v2\n");
            Assert.False(Resolver.LocalDepsUnchanged(entry, d));
            Directory.Delete(core, true);
            Assert.False(Resolver.LocalDepsUnchanged(entry, d));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Real_maps_the_private_links_of_macOS()
    {
        Assert.Equal("/private/tmp/x", Pipeline.Real("/tmp/x/"));
        Assert.Equal("/private/var/folders/a", Pipeline.Real("/var/folders/a"));
        Assert.Equal("/private/tmp/x", Pipeline.Real("/private/tmp/x"));
        Assert.Equal("/Volumes/data/p", Pipeline.Real("/Volumes/data/p"));
        Assert.Equal("/tmpfoo", Pipeline.Real("/tmpfoo"));
        Assert.Equal("/tmp/x", Pipeline.Unreal("/private/tmp/x"));
        Assert.Equal("/Volumes/data/p", Pipeline.Unreal("/Volumes/data/p"));
    }
}
