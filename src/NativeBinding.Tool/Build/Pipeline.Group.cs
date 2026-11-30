using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NativeBinding.Tool.Integration;

namespace NativeBinding.Tool.Build;

/// <summary>One declaration of a group: its package and the cache entry it was generated into on its own.</summary>
public sealed class GroupMember
{
    public required string Id;
    public string? Url, Version, LocalPath;
    public required List<string> Products;
    /// <summary>The member's own cache entry: wrapper/NB&lt;Id&gt;/ (the compiled Wrapper.swift) and binding-src/.</summary>
    public required string EntryDir;
}

/// <summary>
/// Graph record (graph.json) and group generation (docs/research/shared-dependencies.md): declarations that link the
/// same package targets are built as one SwiftPM graph into one framework NB&lt;group&gt;. Each member keeps its own
/// wrapper module NB&lt;Id&gt; (the Wrapper.swift its own generation compiled) and its own binding assembly
/// &lt;Id&gt;.Binding.dll with the sources of its own generation; only the first member's binding carries the framework.
/// </summary>
public sealed partial class Pipeline
{
    /// <summary>Failure stage of a group whose members cannot be one SwiftPM graph (the resolver reports NB1006).</summary>
    public const string GroupConflictStage = "group-conflict";

    // ------------------------------------------------------------------ graph record

    /// <summary>Writes graph.json for the framework just packaged (see <see cref="BindingGraph"/>).</summary>
    void WriteGraph(string framework, IReadOnlyCollection<string> wrapperModules)
    {
        var products = Products;
        var linked = new List<string>();
        var extra = ((JsonArray?)status["extraFrameworks"] ?? new JsonArray()).Select(x => Path.GetFileNameWithoutExtension(x!.GetValue<string>())).ToList();
        if (Directory.Exists(products))
        {
            linked.AddRange(Directory.GetFiles(products, "*.o").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => !wrapperModules.Contains(n)));
            linked.AddRange(Directory.GetFiles(products, "*.a").Select(Path.GetFileName)!);
            linked.AddRange(Directory.GetDirectories(products, "*.framework").Select(Path.GetFileNameWithoutExtension)
                .Where(n => n != null && !wrapperModules.Contains(n) && !extra.Contains(n)).Select(n => n + ".framework")!);
        }
        var packages = new List<string>();
        foreach (var resolved in new[] { Path.Combine(Pkg, "Package.resolved"), Path.Combine(Pkg, ".swiftpm", "xcode", "package.xcworkspace", "xcshareddata", "swiftpm", "Package.resolved") })
        {
            if (!File.Exists(resolved)) continue;
            foreach (var pin in JsonNode.Parse(File.ReadAllText(resolved))?["pins"]?.AsArray() ?? new JsonArray())
            {
                var st = pin?["state"];
                var ver = st?["version"]?.GetValue<string>() ?? st?["branch"]?.GetValue<string>() ?? st?["revision"]?.GetValue<string>() ?? "?";
                packages.Add(pin!["identity"]!.GetValue<string>() + "@" + ver);
            }
            break;
        }
        var src = Path.Combine(o.WorkDir, "src");
        if (Directory.Exists(src))
            packages.AddRange(Directory.GetDirectories(src).Select(d => Path.GetFileName(d).ToLowerInvariant() + "@local"));
        var bin = Path.Combine(framework, Path.GetFileNameWithoutExtension(framework));
        var types = new List<string>();
        if (File.Exists(bin))
        {
            var nm = ProcessRunner.Run("nm", new[] { "-gU", "-arch", "arm64", bin }, timeout: TimeSpan.FromMinutes(5)).Output;
            foreach (var line in nm.Split('\n'))
            {
                var sym = line.Trim().Split(' ').Last();
                if (sym.StartsWith("_OBJC_CLASS_$_", StringComparison.Ordinal)) types.Add("objc:" + sym["_OBJC_CLASS_$_".Length..]);
                else if (sym.StartsWith("_$s", StringComparison.Ordinal) && sym.EndsWith("Mn", StringComparison.Ordinal)) types.Add("swift:" + sym);
            }
        }
        File.WriteAllText(Path.Combine(o.OutDir, "graph.json"), new BindingGraph(linked, extra, packages, types).ToJson());
    }

    // ------------------------------------------------------------------ group generation

    /// <summary>The group's wrapper package: one wrapper target per member, one dynamic product with all of them.</summary>
    internal static string GroupManifest(string product, string minIOS, IReadOnlyList<string> deps,
        IReadOnlyList<(string target, IReadOnlyList<string> productDeps, bool objcLinkage, bool onone)> targets)
    {
        var iosMajor = minIOS.Split('.')[0];
        var ts = string.Join(",\n", targets.Select(t =>
            $"        .target(name: \"{t.target}\", dependencies: [{string.Join(", ", t.productDeps)}]{(t.onone ? ", swiftSettings: [.unsafeFlags([\"-Onone\"])]" : "")}{(t.objcLinkage ? ", linkerSettings: [.unsafeFlags([\"-Xlinker\", \"-ObjC\"])]" : "")})"));
        return $$"""
            // swift-tools-version:5.9
            // Generated by NativeBinding.Tool. Do not edit.
            import PackageDescription
            let package = Package(
                name: "{{product}}",
                platforms: [.iOS(.v{{iosMajor}})],
                products: [.library(name: "{{product}}", type: .dynamic, targets: [{{string.Join(", ", targets.Select(t => $"\"{t.target}\""))}}])],
                dependencies: [{{string.Join(", ", deps)}}],
                targets: [
            {{ts}}
                ]
            )

            """;
    }

    /// <summary>
    /// Members that cannot be one graph: the same git package declared with two versions, or two different local
    /// packages with the same directory name. Null when they can.
    /// </summary>
    internal static string? GroupConflict(IReadOnlyList<GroupMember> members)
    {
        foreach (var g in members.Where(m => m.Url != null).GroupBy(m => m.Url!.TrimEnd('/'), StringComparer.OrdinalIgnoreCase))
        {
            var versions = g.Select(m => m.Version).Distinct().ToList();
            if (versions.Count > 1)
                return $"{g.Key} is declared with different versions ({string.Join(", ", g.Select(m => $"{m.Id}: {m.Version}"))}); one app can link only one";
        }
        foreach (var g in members.Where(m => m.LocalPath != null).GroupBy(m => Path.GetFileName(m.LocalPath!.TrimEnd('/')), StringComparer.Ordinal))
            if (g.Select(m => Path.GetFullPath(m.LocalPath!)).Distinct().Count() > 1)
                return $"two different local packages named {g.Key} ({string.Join(", ", g.Select(m => m.Id))})";
        return null;
    }

    int RunGroup(JsonObject timing, bool allowTyped = true)
    {
        var members = o.Group!.OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
        status["group"] = new JsonArray(members.Select(m => (JsonNode)m.Id).ToArray());
        if (GroupConflict(members) is { } conflict) return Fail(GroupConflictStage, conflict);

        // types owned by another member (Pipeline.GroupTypes.cs): typed sources when they can be made faithfully
        var (typed, order, untypedReason) = allowTyped ? TypedGroupSources(members) : (null, new List<string>(), "the typed group did not build");
        if (typed != null)
            status["typedMembers"] = new JsonObject(typed.Where(kv => kv.Value.Uses.Count > 0)
                .Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray(kv.Value.Uses.Select(u => (JsonNode)u).ToArray()))));
        else status["typedMembers"] = untypedReason;
        int Untyped(string why)
        {
            Say($"{o.Id}: {why}; building the members from their own sources");
            foreach (var d in Directory.GetDirectories(o.OutDir, "binding-*")) Directory.Delete(d, true);
            return RunGroup(timing, allowTyped: false);
        }

        // ---- 1. the group's wrapper package
        var deps = new List<string>();
        var targets = new List<(string, IReadOnlyList<string>, bool, bool)>();
        var copied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in members)
        {
            string packageName;
            if (m.LocalPath != null)
            {
                packageName = Path.GetFileName(Path.GetFullPath(m.LocalPath).TrimEnd('/'));
                if (copied.Add(packageName))
                {
                    var copy = Path.Combine(o.WorkDir, "src", packageName);
                    if (Directory.Exists(copy)) Directory.Delete(copy, true);
                    CopyDir(m.LocalPath, copy);
                    if (CopyPathDependencies(m.LocalPath, copy) is { } pathErr) return Fail("group-build", pathErr);
                    deps.Add($".package(path: \"../src/{Lit(packageName)}\")");
                }
            }
            else
            {
                packageName = RepoName(m.Url!);
                if (copied.Add("url:" + m.Url!.TrimEnd('/').ToLowerInvariant())) deps.Add($".package(url: \"{Lit(m.Url!)}\", exact: \"{Lit(m.Version!)}\")");
            }
            var wrapperDir = Path.Combine(m.EntryDir, "wrapper", "NB" + m.Id);
            var swift = Path.Combine(wrapperDir, "Sources", "NB" + m.Id, "Wrapper.swift");
            if (!File.Exists(swift)) return Fail("group-build", $"the cache entry of {m.Id} has no compiled wrapper ({swift})");
            var objc = File.Exists(Path.Combine(wrapperDir, "Package.swift")) && File.ReadAllText(Path.Combine(wrapperDir, "Package.swift")).Contains("\"-ObjC\"", StringComparison.Ordinal);
            var onone = File.Exists(Path.Combine(wrapperDir, "Package.swift")) && File.ReadAllText(Path.Combine(wrapperDir, "Package.swift")).Contains("\"-Onone\"", StringComparison.Ordinal);
            if (objc) readsClang = true;
            Directory.CreateDirectory(Path.Combine(Pkg, "Sources", "NB" + m.Id));
            if (typed != null) File.WriteAllText(Path.Combine(Pkg, "Sources", "NB" + m.Id, "Wrapper.swift"), typed[m.Id].Wrapper);
            else File.Copy(swift, Path.Combine(Pkg, "Sources", "NB" + m.Id, "Wrapper.swift"), true);
            targets.Add(("NB" + m.Id, m.Products.Select(p => $".product(name: \"{Lit(p)}\", package: \"{Lit(packageName)}\")").ToList(), objc, onone));
        }
        File.WriteAllText(Path.Combine(Pkg, "Package.swift"), GroupManifest(Wrapper, o.MinIOS, deps, targets));

        // ---- 2. one build of the whole graph (no compile fallback: every wrapper compiled on its own already)
        WritePinnedResolved();
        Say($"{o.Id}: group build ({string.Join(", ", members.Select(m => m.Id))})");
        var b = XcodeBuild("group", idle: StallLimit);
        timing["groupBuildSeconds"] = Math.Round(b.Seconds, 1);
        if (!b.Output.Contains("** BUILD SUCCEEDED **") && typed != null && LockRejection(b.Output) == null && !b.Output.Contains("Could not resolve package dependencies", StringComparison.Ordinal))
            return Untyped("the wrappers with types of other members did not build (" + (ErrorLines(b.Output).FirstOrDefault() ?? "") + ")");
        if (!b.Output.Contains("** BUILD SUCCEEDED **"))
        {
            var errs = ErrorLines(b.Output);
            if (LockRejection(b.Output) is { } rejected) { status["lockRejected"] = true; return Fail("group-build", rejected, errs); }
            if (b.Output.Contains("Could not resolve package dependencies", StringComparison.Ordinal))
            {
                var detail = b.Output.Split('\n').Select(l => l.Trim()).SkipWhile(l => !l.Contains("Could not resolve package dependencies", StringComparison.Ordinal))
                    .Skip(1).FirstOrDefault(l => l.Length > 0) ?? "";
                return Fail(GroupConflictStage, "SwiftPM cannot resolve one graph for the members: " + Regex.Replace(detail, @"'/\S*/", "'"), errs);
            }
            if (b.Stalled) return Fail("group-build", $"xcodebuild stalled (no output for {StallLimit.TotalMinutes:F0} min) and was killed; waiting for: {b.StallDiagnosis ?? "not diagnosed"}", errs);
            return Fail("group-build", "the members' wrappers did not build as one framework", errs);
        }
        WritePins();
        CollectLicenses();
        var wrapperOut = Path.Combine(o.OutDir, "wrapper", Wrapper);
        CopyDir(Pkg, wrapperOut, skip: new[] { ".build", ".swiftpm" });

        // ---- 3. framework and xcframework, as for one package
        var simFw = PackageFrameworks(SimConfig);
        if (simFw == null) return Fail("xcframework", "group framework not found in build products");
        string? devFw = null;
        if (o.WantsDevice)
        {
            Say($"{o.Id}: device build");
            var bd = XcodeBuild("device", "generic/platform=iOS");
            if (!bd.Output.Contains("** BUILD SUCCEEDED **")) return Fail("device-build", "device build failed", ErrorLines(bd.Output));
            devFw = PackageFrameworks(DevConfig);
        }
        var xcf = Path.Combine(o.OutDir, Wrapper + ".xcframework");
        var args = new List<string> { "-create-xcframework" };
        if (o.WantsSimulator) args.AddRange(new[] { "-framework", simFw });
        if (devFw != null) args.AddRange(new[] { "-framework", devFw });
        args.AddRange(new[] { "-output", xcf });
        var xr = ProcessRunner.Run("xcodebuild", args, timeout: o.XcodeTimeout, logPath: Path.Combine(Logs, "xcframework.log"));
        if (xr.ExitCode != 0) return Fail("xcframework", "xcodebuild -create-xcframework failed", ErrorLines(xr.Output));
        var extraFws = (JsonArray?)status["extraFrameworks"] ?? new JsonArray();
        WriteGraph(o.WantsSimulator ? simFw : devFw!, members.Select(m => "NB" + m.Id).Append(Wrapper).ToList());

        // ---- 4. one binding per member, from the sources its own generation compiled; the first one carries the framework
        var carrier = SharedDependencies.Carrier(members.Select(m => m.Id).ToList());
        double csSeconds = 0;
        foreach (var m in typed != null ? order.Select(id => members.First(x => x.Id == id)) : members)
        {
            var bdir = Path.Combine(o.OutDir, "binding-" + m.Id);
            Directory.CreateDirectory(bdir);
            if (typed != null)
            {
                File.WriteAllText(Path.Combine(bdir, "ApiDefinition.cs"), typed[m.Id].ApiDefinition);
                File.WriteAllText(Path.Combine(bdir, "StructsAndEnums.cs"), typed[m.Id].StructsAndEnums);
            }
            else
                foreach (var f in new[] { "ApiDefinition.cs", "StructsAndEnums.cs" })
                {
                    var from = Path.Combine(m.EntryDir, "binding-src", f);
                    if (!File.Exists(from)) return Fail("binding-build", $"the cache entry of {m.Id} has no {f}");
                    File.Copy(from, Path.Combine(bdir, f), true);
                }
            // the binding assemblies of the members whose types this one uses (built before it)
            var memberRefs = typed == null ? "" : string.Concat(typed[m.Id].Uses.Select(u => $"    <ProjectReference Include=\"../binding-{u}/{u}.Binding.csproj\" />\n"));
            var refs = memberRefs + (m.Id != carrier ? "" :
                $"    <NativeReference Include=\"../{Wrapper}.xcframework\" Kind=\"Framework\" SmartLink=\"false\" />\n" +
                string.Concat(extraFws.Select(x => $"    <NativeReference Include=\"../{x!.GetValue<string>()}\" Kind=\"Framework\" SmartLink=\"false\" />\n")) +
                AppResourceItems());
            WriteBindingProject(bdir, m.Id, refs);
            Say($"{o.Id}: binding build {m.Id}");
            var dr = ProcessRunner.Run(o.Dotnet, new[] { "build", Path.Combine(bdir, m.Id + ".Binding.csproj"), "-c", "Release", "-nologo", "-v:q", "-clp:NoSummary" },
                cwd: bdir, timeout: TimeSpan.FromMinutes(15), logPath: Path.Combine(Logs, $"binding-{m.Id}.log"));
            csSeconds += dr.Seconds;
            if (dr.ExitCode != 0 && typed != null) return Untyped($"the binding of {m.Id} with types of other members did not build ({ErrorLines(dr.Output).FirstOrDefault()})");
            if (dr.ExitCode != 0) return Fail("binding-build", $"the binding of {m.Id} did not build", ErrorLines(dr.Output));
        }
        timing["bindingBuildSeconds"] = Math.Round(csSeconds, 1);
        status["carrier"] = carrier;
        status["bindingCompiles"] = true;
        WriteReport(null);
        Say($"{o.Id}: done");
        return 0;
    }
}
