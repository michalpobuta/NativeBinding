using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NativeBinding.Tool.Build;

/// <summary>
/// Which modules a set of products consists of, and how their API is dumped. Swift source targets, Objective-C/C source
/// targets (clang modules) and the modules of binary targets (xcframeworks) are all read with swift-api-digester: Swift
/// imports the Objective-C API, and the wrapper binds what Swift sees. Rules (docs/design-notes.md, "Objective-C and
/// binary modules"):
///   1. every target of every requested product, in manifest order;
///   2. a source target is a Swift module when the build left &lt;c99name&gt;.swiftmodule, a clang module when SwiftPM
///      generated &lt;c99name&gt;.modulemap for it;
///   3. a binary target contributes the top-level modules declared by the module maps of its xcframework's simulator slice;
///   4. a source target whose dump declares nothing of its own (an empty forwarding target such as Google Maps'
///      GoogleMapsTarget or OneSignal's OneSignalFrameworkWrapper) is replaced by the binary targets among its direct
///      same-package dependencies, recursing through further forwarding targets; its non-empty source dependencies are
///      not added (they are products of their own);
///   5. `--modules` replaces rules 1–4 with an explicit list.
/// </summary>
public sealed partial class Pipeline
{
    internal sealed record ModuleRef(string Name, string Kind, string Target);

    readonly Dictionary<string, JsonNode?> manifests = new(StringComparer.Ordinal);
    List<string>? clangSearchPaths;
    bool readsClang;

    string GmmDir => Path.Combine(DD, "Build", "Intermediates.noindex", "GeneratedModuleMaps-iphonesimulator");

    string? RootPackageDir() =>
        o.LocalPath != null
            ? Path.Combine(o.WorkDir, "src", Path.GetFileName(Path.GetFullPath(o.LocalPath).TrimEnd('/')))
            : Directory.Exists(Path.Combine(DD, "SourcePackages", "checkouts"))
                ? Directory.GetDirectories(Path.Combine(DD, "SourcePackages", "checkouts"))
                    .FirstOrDefault(d => string.Equals(Path.GetFileName(d), RepoName(o.Url!), StringComparison.OrdinalIgnoreCase))
                : null;

    JsonNode? Manifest(string dir, string? log = null)
    {
        if (manifests.TryGetValue(dir, out var cached)) return cached;
        var dp = ProcessRunner.Run("xcrun", new[] { "swift", "package", "--package-path", dir, "dump-package" },
            timeout: TimeSpan.FromMinutes(5), logPath: log);
        JsonNode? man = null;
        var i = dp.Output.IndexOf('{');
        if (i >= 0) try { man = JsonNode.Parse(dp.Output[i..]); } catch (JsonException) { }
        manifests[dir] = man;
        return man;
    }

    static JsonNode? Target(JsonNode man, string name) =>
        man["targets"]?.AsArray().FirstOrDefault(t => t?["name"]?.GetValue<string>() == name);

    static string C99(JsonNode t) => t["c99name"]?.GetValue<string>() ?? t["name"]!.GetValue<string>().Replace('-', '_');

    /// <summary>Rules 1–3: candidate modules of the requested products (forwarding targets resolved later, rule 4).</summary>
    List<ModuleRef> ModuleCandidates(JsonNode man, string pkgDir, List<string> notes)
    {
        var r = new List<ModuleRef>();
        foreach (var p in o.Products)
        {
            var prod = man["products"]?.AsArray().FirstOrDefault(x => x?["name"]?.GetValue<string>() == p);
            if (prod == null) { notes.Add($"product {p} not in the manifest"); continue; }
            foreach (var tn in prod["targets"]!.AsArray().Select(x => x!.GetValue<string>()))
                r.AddRange(TargetModules(man, pkgDir, tn, notes));
        }
        return r;
    }

    List<ModuleRef> TargetModules(JsonNode man, string pkgDir, string tn, List<string> notes)
    {
        var t = Target(man, tn);
        if (t == null) { notes.Add($"target {tn} not in the manifest"); return new(); }
        if (t["type"]?.GetValue<string>() == "binary")
        {
            var names = BinaryModuleNames(pkgDir, t, notes);
            return names.Select(n => new ModuleRef(n, "binary", tn)).ToList();
        }
        var c99 = C99(t);
        if (Directory.Exists(Path.Combine(Products, c99 + ".swiftmodule"))) return new() { new ModuleRef(c99, "swift", tn) };
        if (File.Exists(Path.Combine(GmmDir, c99 + ".modulemap"))) return new() { new ModuleRef(c99, "clang", tn) };
        notes.Add($"target {tn} produced neither a Swift module nor a module map");
        return new();
    }

    /// <summary>Rule 3: top-level modules of the module maps in the xcframework's iOS simulator slice.</summary>
    List<string> BinaryModuleNames(string pkgDir, JsonNode t, List<string> notes)
    {
        var tn = t["name"]!.GetValue<string>();
        string? xcf = null;
        if (t["path"]?.GetValue<string>() is { } rel) xcf = Path.Combine(pkgDir, rel);
        else
        {
            var identity = Path.GetFileName(pkgDir).ToLowerInvariant();
            var dir = Path.Combine(DD, "SourcePackages", "artifacts", identity, tn);
            var found = Directory.Exists(dir) ? Directory.GetDirectories(dir, "*.xcframework").OrderBy(x => x, StringComparer.Ordinal).ToList() : new();
            if (found.Count == 1) xcf = found[0];
            else { notes.Add($"binary target {tn}: {found.Count} xcframeworks in {Path.GetFileName(dir)}"); return new(); }
        }
        var slice = SimulatorSlice(xcf);
        if (slice == null) { notes.Add($"binary target {tn}: no iOS simulator slice in {Path.GetFileName(xcf)}"); return new(); }
        var (sliceDir, libPath, headersPath) = slice.Value;
        var maps = libPath.EndsWith(".framework", StringComparison.Ordinal)
            ? new[] { Path.Combine(sliceDir, libPath, "Modules", "module.modulemap") }.Where(File.Exists).ToList()
            : headersPath != null && Directory.Exists(Path.Combine(sliceDir, headersPath))
                ? Directory.GetFiles(Path.Combine(sliceDir, headersPath), "module.modulemap", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToList()
                : new List<string>();
        var names = maps.SelectMany(m => TopLevelModules(File.ReadAllText(m))).Distinct().ToList();
        if (names.Count == 0) notes.Add($"binary target {tn}: no module map in its simulator slice");
        return names;
    }

    internal static (string dir, string libPath, string? headersPath)? SimulatorSlice(string xcf)
    {
        var plist = Path.Combine(xcf, "Info.plist");
        if (!File.Exists(plist)) return null;
        var json = ProcessRunner.Run("plutil", new[] { "-convert", "json", "-o", "-", plist }).Output;
        var i = json.IndexOf('{');
        if (i < 0) return null;
        var root = JsonNode.Parse(json[i..]);
        foreach (var lib in root?["AvailableLibraries"]?.AsArray() ?? new JsonArray())
        {
            if (lib?["SupportedPlatform"]?.GetValue<string>() != "ios" || lib["SupportedPlatformVariant"]?.GetValue<string>() != "simulator") continue;
            return (Path.Combine(xcf, lib["LibraryIdentifier"]!.GetValue<string>()), lib["LibraryPath"]!.GetValue<string>(), lib["HeadersPath"]?.GetValue<string>());
        }
        return null;
    }

    /// <summary>`framework module X {` / `module X {` at brace depth 0; submodule extensions (`module X.Swift`) are not modules.</summary>
    internal static List<string> TopLevelModules(string modulemap)
    {
        var r = new List<string>();
        var text = Regex.Replace(modulemap, @"//[^\n]*|/\*.*?\*/", "", RegexOptions.Singleline);
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '{') { depth++; continue; }
            if (ch == '}') { depth--; continue; }
            if (depth != 0 || (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))) continue;
            var m = Regex.Match(text[i..], @"^(?:framework\s+)?module\s+([A-Za-z_][A-Za-z0-9_.]*)\s*(?:\[[^\]]*\]\s*)*\{");
            if (!m.Success) continue;
            if (!m.Groups[1].Value.Contains('.')) r.Add(m.Groups[1].Value);
            i += m.Length - 2;
        }
        return r;
    }

    /// <summary>Rule 4: the binary targets an empty forwarding target stands for (recursing through further empty ones).</summary>
    List<ModuleRef> Forwarded(JsonNode man, string pkgDir, string tn, HashSet<string> seen, List<string> notes)
    {
        var r = new List<ModuleRef>();
        if (!seen.Add(tn)) return r;
        var t = Target(man, tn);
        foreach (var dep in t?["dependencies"]?.AsArray() ?? new JsonArray())
        {
            string? dn = dep?["target"] is JsonArray ta ? ta[0]!.GetValue<string>() : dep?["byName"] is JsonArray ba ? ba[0]!.GetValue<string>() : null;
            if (dn == null) continue;                       // product of another package: not part of this product's API
            var dt = Target(man, dn);
            if (dt == null) continue;
            if (dt["type"]?.GetValue<string>() == "binary") { r.AddRange(TargetModules(man, pkgDir, dn, notes)); continue; }
            var mods = TargetModules(man, pkgDir, dn, notes);
            if (mods.Count == 1 && mods[0].Kind != "binary" && OwnDeclarations(mods[0]) == 0) r.AddRange(Forwarded(man, pkgDir, dn, seen, notes));
        }
        return r;
    }

    readonly Dictionary<string, int> ownDecls = new(StringComparer.Ordinal);

    int OwnDeclarations(ModuleRef m)
    {
        if (ownDecls.TryGetValue(m.Name, out var n)) return n;
        var dir = Path.Combine(o.WorkDir, "forwarding-probe");
        Directory.CreateDirectory(dir);
        var (dig, _) = DumpApi(m.Name, dir, withSymbols: false);
        n = dig == null ? -1 : OwnDeclarationCount(File.ReadAllText(dig), m.Name);
        ownDecls[m.Name] = n;
        return n;
    }

    internal static int OwnDeclarationCount(string digesterJson, string module)
    {
        var root = JsonNode.Parse(digesterJson)?["ABIRoot"];
        return root?["children"]?.AsArray().Count(c => c?["kind"]?.GetValue<string>() != "Import" && c?["moduleName"]?.GetValue<string>() == module) ?? 0;
    }

    /// <summary>Modules of the requested products (rules 1–5). Null when the manifest cannot be read.</summary>
    List<ModuleRef>? ResolveModuleRefs(List<string> notes)
    {
        var pkgDir = RootPackageDir();
        if (o.Modules != null)
        {
            var man0 = pkgDir != null ? Manifest(pkgDir, Path.Combine(Logs, "dump-package.log")) : null;
            var all = man0 == null ? new List<ModuleRef>() :
                man0["targets"]!.AsArray().SelectMany(t => TargetModules(man0, pkgDir!, t!["name"]!.GetValue<string>(), new List<string>())).ToList();
            var r = new List<ModuleRef>();
            foreach (var name in o.Modules)
            {
                // a module of the declared package, or of another package of its graph (Mapbox: MapboxCommon)
                var hit = all.FirstOrDefault(x => x.Name == name) ?? (GraphModules().TryGetValue(name, out var g) ? g : null);
                if (hit == null) notes.Add($"module {name} (Modules / --modules) is not a module of any target of the package graph");
                else r.Add(hit);
            }
            readsClang = r.Any(x => x.Kind != "swift");
            return r;
        }
        if (pkgDir == null) return null;
        var man = Manifest(pkgDir, Path.Combine(Logs, "dump-package.log"));
        if (man == null) return null;
        var cands = ModuleCandidates(man, pkgDir, notes);
        readsClang = cands.Any(c => c.Kind != "swift");
        var result = new List<ModuleRef>();
        foreach (var c in cands)
        {
            if (c.Kind != "binary" && readsClang && OwnDeclarations(c) == 0)
            {
                var fw = Forwarded(man, pkgDir, c.Target, new HashSet<string>(StringComparer.Ordinal), notes);
                notes.Add($"target {c.Target} declares nothing of its own: it stands for [{string.Join(", ", fw.Select(x => x.Name))}]");
                result.AddRange(fw.Where(x => !result.Any(y => y.Name == x.Name)));
                continue;
            }
            if (!result.Any(y => y.Name == c.Name)) result.Add(c);
        }
        AddReexported(result, notes);
        readsClang = result.Any(c => c.Kind != "swift");
        return result;
    }

    /// <summary>
    /// Modules the wrapped Swift modules re-export (`@_exported import X`, an Import with the attribute Exported in the
    /// digester dump) are part of the product's API as Swift sees it: `import MapboxMaps` gives the developer MapboxCommon's
    /// `MapboxOptions` and MapboxCoreMaps' `CameraOptions`. Such a module is wrapped too when it is a module of a target of
    /// the package graph (system modules such as Foundation are never targets), recursively; submodule re-exports of clang
    /// modules ("X.Y") are not modules of their own. `Modules` item metadata (--modules) replaces the whole discovery.
    /// </summary>
    void AddReexported(List<ModuleRef> result, List<string> notes)
    {
        var queue = new Queue<ModuleRef>(result.Where(r => r.Kind == "swift"));
        while (queue.Count > 0)
        {
            var m = queue.Dequeue();
            var dir = Path.Combine(o.WorkDir, "reexport-probe");
            Directory.CreateDirectory(dir);
            var (dig, _) = DumpApi(m.Name, dir, withSymbols: false);
            if (dig == null) continue;
            foreach (var name in ExportedImports(File.ReadAllText(dig)))
            {
                if (result.Any(r => r.Name == name) || !GraphModules().TryGetValue(name, out var g)) continue;
                result.Add(g);
                notes.Add($"module {name} is re-exported by {m.Name} (@_exported import): wrapped with it");
                if (g.Kind == "swift") queue.Enqueue(g);
            }
        }
    }

    /// <summary>Top-level modules a digester dump imports with @_exported, in dump order.</summary>
    internal static List<string> ExportedImports(string digesterJson) =>
        (JsonNode.Parse(digesterJson)?["ABIRoot"]?["children"]?.AsArray() ?? new JsonArray())
            .Where(c => c?["kind"]?.GetValue<string>() == "Import"
                        && (c["declAttributes"]?.AsArray().Any(a => a?.GetValue<string>() == "Exported") ?? false))
            .Select(c => c!["name"]!.GetValue<string>())
            .Where(n => !n.Contains('.')).Distinct().ToList();

    Dictionary<string, ModuleRef>? graphModules;

    /// <summary>Every module of every target of every package of the resolved graph (checkouts, local copies), first wins
    /// in checkout name order.</summary>
    Dictionary<string, ModuleRef> GraphModules()
    {
        if (graphModules != null) return graphModules;
        graphModules = new Dictionary<string, ModuleRef>(StringComparer.Ordinal);
        var dirs = new List<string>();
        var checkouts = Path.Combine(DD, "SourcePackages", "checkouts");
        if (Directory.Exists(checkouts)) dirs.AddRange(Directory.GetDirectories(checkouts).OrderBy(x => x, StringComparer.Ordinal));
        var src = Path.Combine(o.WorkDir, "src");
        if (Directory.Exists(src)) dirs.AddRange(Directory.GetDirectories(src).OrderBy(x => x, StringComparer.Ordinal));
        foreach (var d in dirs)
            if (Manifest(d) is { } man)
                foreach (var t in man["targets"]?.AsArray() ?? new JsonArray())
                {
                    var type = t?["type"]?.GetValue<string>();
                    if (type is not ("regular" or "binary")) continue;
                    foreach (var mr in TargetModules(man, d, t!["name"]!.GetValue<string>(), new List<string>()))
                        graphModules.TryAdd(mr.Name, mr);
                }
        return graphModules;
    }

    // ------------------------------------------------------------------ digester inputs for clang modules

    /// <summary>
    /// Header search paths of every source target in the resolved graph, as SwiftPM sets them: the public headers
    /// directory (publicHeadersPath, default `include`) and each `headerSearchPath` setting, relative to the target's
    /// directory. Needed by the digester for Objective-C headers that include `&lt;Module/Header.h&gt;` (Firebase).
    /// </summary>
    List<string> ClangSearchPaths()
    {
        if (clangSearchPaths != null) return clangSearchPaths;
        var dirs = new List<string>();
        var checkouts = Path.Combine(DD, "SourcePackages", "checkouts");
        if (Directory.Exists(checkouts)) dirs.AddRange(Directory.GetDirectories(checkouts).OrderBy(x => x, StringComparer.Ordinal));
        if (o.LocalPath != null && RootPackageDir() is { } root) dirs.Add(root);
        dirs.AddRange(pathDependencyCopies);
        var r = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var d in dirs)
            if (Manifest(d) is { } man)
                foreach (var p in TargetHeaderPaths(man, d).Where(Directory.Exists)) r.Add(p);
        return clangSearchPaths = r.ToList();
    }

    /// <summary>Header directories SwiftPM gives the source targets of one manifest (existence not checked).</summary>
    internal static List<string> TargetHeaderPaths(JsonNode man, string pkgDir)
    {
        var r = new List<string>();
        foreach (var t in man["targets"]?.AsArray() ?? new JsonArray())
        {
            if (t?["type"]?.GetValue<string>() is not ("regular" or "executable")) continue;
            var tdir = Path.GetFullPath(Path.Combine(pkgDir, t["path"]?.GetValue<string>() ?? Path.Combine("Sources", t["name"]!.GetValue<string>())));
            r.Add(Path.GetFullPath(Path.Combine(tdir, t["publicHeadersPath"]?.GetValue<string>() ?? "include")));
            foreach (var s in t["settings"]?.AsArray() ?? new JsonArray())
                if (s?["kind"]?["headerSearchPath"]?["_0"]?.GetValue<string>() is { } hsp) r.Add(Path.GetFullPath(Path.Combine(tdir, hsp)));
        }
        return r.Select(Path.TrimEndingDirectorySeparator).ToList();
    }

    /// <summary>
    /// Clang modules whose module map says `module * { export * }` put each header into a submodule; the digester's dump
    /// of the top module then holds only `Import` entries. Each submodule named by an Import (transitively) is dumped and
    /// its declarations are appended to the top dump, deduplicated by (USR, kind, name, isExternal).
    /// </summary>
    void MergeSubmodules(string module, string dig, List<string> common, string logDir)
    {
        var top = JsonNode.Parse(File.ReadAllText(dig))!;
        var queue = new Queue<JsonNode>();
        queue.Enqueue(top);
        var done = new SortedSet<string>(StringComparer.Ordinal);
        var extra = new List<JsonNode>();
        var subDir = Path.Combine(o.WorkDir, "submodules-" + module);
        while (queue.Count > 0)
        {
            var n = queue.Dequeue();
            var subs = (n["ABIRoot"]?["children"]?.AsArray() ?? new JsonArray())
                .Where(c => c?["kind"]?.GetValue<string>() == "Import" && (c["name"]?.GetValue<string>() ?? "").StartsWith(module + ".", StringComparison.Ordinal))
                .Select(c => c!["name"]!.GetValue<string>()).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            foreach (var s in subs)
            {
                if (!done.Add(s)) continue;
                Directory.CreateDirectory(subDir);
                var f = Path.Combine(subDir, s + ".api.json");
                var a = new List<string> { "swift-api-digester", "-dump-sdk", "-module", s, "-o", f };
                a.AddRange(common);
                ProcessRunner.Run("xcrun", a, timeout: TimeSpan.FromMinutes(10), logPath: Path.Combine(logDir, $"digester-{s}.log"));
                if (!File.Exists(f)) continue;
                var sub = JsonNode.Parse(File.ReadAllText(f))!;
                extra.Add(sub);
                queue.Enqueue(sub);
            }
        }
        if (done.Count == 0) return;
        var kids = top["ABIRoot"]!["children"]!.AsArray();
        var seen = new HashSet<string>(kids.Select(Key), StringComparer.Ordinal);
        foreach (var sub in extra)
            foreach (var c in sub["ABIRoot"]?["children"]?.AsArray().ToList() ?? new List<JsonNode?>())
            {
                if (c == null || c["kind"]?.GetValue<string>() == "Import" || !seen.Add(Key(c))) continue;
                kids.Add(c.DeepClone());
            }
        File.WriteAllText(dig, top.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        status["submodules"] ??= new JsonArray();
        ((JsonArray)status["submodules"]!).Add(module + ": " + done.Count);

        static string Key(JsonNode? c) =>
            $"{c?["usr"]?.GetValue<string>()}|{c?["kind"]?.GetValue<string>()}|{c?["name"]?.GetValue<string>()}|{(c?["isExternal"]?.GetValue<bool>() == true)}";
    }

    internal static void MergeExtensionSymbols(string main, List<string> extensionFiles)
    {
        if (extensionFiles.Count == 0) return;
        var root = JsonNode.Parse(File.ReadAllText(main))!;
        var symbols = root["symbols"]!.AsArray();
        var seen = new HashSet<string>(symbols.Select(x => x?["identifier"]?["precise"]?.GetValue<string>() ?? ""), StringComparer.Ordinal);
        foreach (var f in extensionFiles)
            foreach (var sym in JsonNode.Parse(File.ReadAllText(f))?["symbols"]?.AsArray().ToList() ?? new List<JsonNode?>())
                if (sym != null && seen.Add(sym["identifier"]?["precise"]?.GetValue<string>() ?? "")) symbols.Add(sym.DeepClone());
        File.WriteAllText(main, root.ToJsonString());
    }

    // ------------------------------------------------------------------ linked binaries

    /// <summary>
    /// Objective-C classes the libraries' linked code defines (exported _OBJC_CLASS_$_X): objects of source targets,
    /// static libraries and frameworks copied into the products, dynamic package frameworks. A class a header declares
    /// but no linked binary implements cannot be bound (OneSignalCore declares OSInAppMessage, implemented only in
    /// OneSignalInAppMessages, which OneSignalFramework does not link: the wrapper link failed on it).
    /// </summary>
    HashSet<string> DefinedObjcClasses()
    {
        var bins = new List<string>();
        if (Directory.Exists(Products))
        {
            bins.AddRange(Directory.GetFiles(Products, "*.o"));
            bins.AddRange(Directory.GetFiles(Products, "*.a"));
            foreach (var dir in new[] { Products, Path.Combine(Products, "PackageFrameworks") }.Where(Directory.Exists))
                foreach (var fw in Directory.GetDirectories(dir, "*.framework"))
                {
                    var b = Path.Combine(fw, Path.GetFileNameWithoutExtension(fw));
                    if (File.Exists(b) && !Path.GetFileName(fw).StartsWith(Wrapper + ".", StringComparison.Ordinal)) bins.Add(b);
                }
        }
        var r = new HashSet<string>(StringComparer.Ordinal);
        foreach (var b in bins.OrderBy(x => x, StringComparer.Ordinal))
        {
            var nm = ProcessRunner.Run("nm", new[] { "-gU", "-arch", "arm64", b }, timeout: TimeSpan.FromMinutes(5)).Output;
            foreach (Match m in Regex.Matches(nm, @"_OBJC_CLASS_\$_([A-Za-z_][A-Za-z0-9_]*)")) r.Add(m.Groups[1].Value);
        }
        return r;
    }

    /// <summary>
    /// Static binary frameworks in the products (AppsFlyerLib.framework) are linked into the wrapper, so their resource
    /// files (PrivacyInfo.xcprivacy, resource bundles) would be lost: they are copied into the wrapper framework as
    /// NBResources_&lt;Name&gt;.bundle. Dynamic frameworks travel whole (extraFrameworks).
    /// </summary>
    List<string> CopyStaticFrameworkResources(string products, string wrapperFw)
    {
        var carried = new List<string>();
        if (!Directory.Exists(products)) return carried;
        foreach (var fw in Directory.GetDirectories(products, "*.framework").OrderBy(x => x, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(fw);
            if (name == Wrapper) continue;
            var bin = Path.Combine(fw, name);
            if (!File.Exists(bin) || !ProcessRunner.Run("file", new[] { "-b", bin }).Output.Contains("ar archive", StringComparison.Ordinal)) continue;
            var items = Directory.GetFileSystemEntries(fw)
                .Where(e => Path.GetFileName(e) == "PrivacyInfo.xcprivacy" || e.EndsWith(".bundle", StringComparison.Ordinal))
                .OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (items.Count == 0) continue;
            var dst = Path.Combine(wrapperFw, "NBResources_" + name + ".bundle");
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            Directory.CreateDirectory(dst);
            File.WriteAllText(Path.Combine(dst, "Info.plist"), $$"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                <plist version="1.0">
                <dict>
                	<key>CFBundleIdentifier</key>
                	<string>nativebinding.resources.{{name}}</string>
                	<key>CFBundleName</key>
                	<string>NBResources_{{name}}</string>
                	<key>CFBundlePackageType</key>
                	<string>BNDL</string>
                </dict>
                </plist>

                """);
            foreach (var e in items)
            {
                if (Directory.Exists(e)) CopyDir(e, Path.Combine(dst, Path.GetFileName(e)));
                else File.Copy(e, Path.Combine(dst, Path.GetFileName(e)), true);
                carried.Add(name + ".framework/" + Path.GetFileName(e));
            }
        }
        return carried;
    }
}
