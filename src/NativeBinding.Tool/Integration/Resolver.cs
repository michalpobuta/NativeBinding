using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NativeBinding.Tool.Build;

namespace NativeBinding.Tool.Integration;

/// <summary>One <c>NativeBindingSwiftPackage</c> item, as passed by the MSBuild targets ("include|version|products|id").</summary>
public sealed record Declaration(string Include, string? Version, List<string> Products, string Id, string? LocalPath)
{
    /// <summary>`Modules` item metadata: the modules to wrap, replacing the discovery (products' targets, forwarding
    /// targets, re-exported modules); null when not set.</summary>
    public List<string>? Modules { get; init; }

    /// <summary>`SwiftAdditions` item metadata: the developer's Swift sources compiled as one more module of the wrapper
    /// package and bound into the same binding (docs/design-notes.md, "User additions"); null when not set.</summary>
    public AdditionsSource? Additions { get; init; }

    /// <summary>The Swift module the additions are compiled into: &lt;Id&gt;Additions.</summary>
    public string AdditionsModule => Id + "Additions";

    public bool IsGit => LocalPath == null;

    static readonly Regex ExactVersion = new(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$");
    static readonly Regex Identifier = new(@"^[A-Za-z_][A-Za-z0-9_]*$");

    public static bool LooksLikeUrl(string s) => s.Contains("://", StringComparison.Ordinal) || s.StartsWith("git@", StringComparison.Ordinal);

    /// <summary>Last URL / path segment without ".git", split on non-alphanumerics, each part capitalised:
    /// Mantis -> Mantis, Auth0.swift -> Auth0Swift, stripe-ios-spm -> StripeIosSpm.</summary>
    public static string DeriveId(string include)
    {
        var s = include.Trim().TrimEnd('/', '\\');
        var cut = s.LastIndexOfAny(new[] { '/', '\\', ':' });
        if (cut >= 0) s = s[(cut + 1)..];
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var id = string.Concat(Regex.Split(s, "[^A-Za-z0-9]+").Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        if (id.Length > 0 && char.IsDigit(id[0])) id = "Lib" + id;
        return id;
    }

    /// <summary>Validates one item. Returns null and an error text (code NB1002) when the declaration is not usable.</summary>
    public static Declaration? Parse(string raw, string projectDir, out string? error)
    {
        error = null;
        var parts = raw.Split('|');
        string Part(int i) => i < parts.Length ? parts[i].Trim() : "";
        var include = Part(0);
        var version = Part(1);
        var products = Part(2).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();
        var id = Part(3);
        var modules = Part(4).Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();
        if (include.Length == 0) { error = "a NativeBindingSwiftPackage item has an empty Include"; return null; }
        if (parts.Take(6).Any(p => p.Any(char.IsControl)))
        { error = $"'{include.Replace("\n", " ")}': control characters (line breaks, tabs) are not allowed in Include, Version, Products, Id, Modules or SwiftAdditions"; return null; }
        string? local = null;
        if (LooksLikeUrl(include))
        {
            if (version.Length == 0) { error = $"'{include}': Version is required for a git package (an exact version such as 3.1.1)"; return null; }
            if (!ExactVersion.IsMatch(version)) { error = $"'{include}': Version '{version}' is not an exact version; ranges and branches are not supported (use x.y.z)"; return null; }
        }
        else
        {
            local = Path.GetFullPath(Path.IsPathRooted(include) ? include : Path.Combine(projectDir, include));
            if (version.Length > 0) { error = $"'{include}': Version is only valid for a git URL; a local package is identified by its content"; return null; }
            if (!File.Exists(Path.Combine(local, "Package.swift"))) { error = $"'{include}': not a git URL and no Package.swift in {local}"; return null; }
        }
        if (products.Count == 0) { error = $"'{include}': Products is required (product names separated by ';')"; return null; }
        if (id.Length == 0) id = DeriveId(include);
        if (!Identifier.IsMatch(id)) { error = $"'{include}': Id '{id}' is not a valid C# identifier; set the Id metadata"; return null; }
        if (modules.Any(m => !Identifier.IsMatch(m))) { error = $"'{include}': Modules '{Part(4)}' must be module names separated by ';'"; return null; }
        AdditionsSource? additions = null;
        if (Part(5).Length > 0)
        {
            additions = AdditionsSource.Read(Part(5), projectDir, ".swift", "SwiftAdditions", out var aerr);
            if (additions == null) { error = $"'{include}': {aerr}"; return null; }
            if (modules.Contains(id + "Additions", StringComparer.Ordinal))
            { error = $"'{include}': Modules names {id}Additions, the module NativeBinding compiles the SwiftAdditions into; set another Id"; return null; }
        }
        return new Declaration(include, local == null ? version : null, products, id, local) { Modules = modules.Count > 0 ? modules : null, Additions = additions };
    }

    /// <summary>What a lock record was made for: the source and products, not a local package's content (an edit of a
    /// local package keeps its record; pins that no longer fit its manifest are refused by xcodebuild and re-resolved).</summary>
    public string LockIdentity() =>
        (IsGit ? $"git {Include} {Version}" : $"path {Path.GetFileName(LocalPath!.TrimEnd('/'))}") + " products=" + string.Join(";", Products);
}

public sealed class ResolveOptions
{
    public required string ProjectDir;
    public required string StateDir;
    public required string CacheDir;
    public required string TargetFramework;
    public string RuntimeIdentifier = "";
    public string MinIOS = "17.0";
    public string SdkVersion = "";
    public string IosPackVersion = "";
    /// <summary>Microsoft.iOS.dll of the app's iOS SDK pack, as MSBuild resolved it (review B4): required, no fallback.</summary>
    public string? IosRefAssembly;
    public string Dotnet = "dotnet";
    public bool LookupOnly;
    public string PackageAuthorization = "netrc";
    /// <summary>Native build configuration: "Debug" or "Release" (review A2; the targets map the app's Configuration).</summary>
    public string Configuration = "Release";
    /// <summary>The project's lock file (review A3); null: no lock file at all (pins are still recorded in the entries).</summary>
    public string? LockFile;
    /// <summary>"update" (default: write missing or stale records) or "locked" (never write; a missing or stale record is NB1007).</summary>
    public string LockMode = "update";
    public TimeSpan LockWait = TimeSpan.FromHours(2);
    public List<string> Packages = new();
}

/// <summary>
/// The MSBuild side of the tool (<c>nbtool resolve</c>): for each declared package compute the cache key, use the cache
/// entry or generate it under a lock, and write <c>references.txt</c> / <c>messages.txt</c> / <c>errors.txt</c> into the
/// state directory (the app's obj/.../nativebinding; a separate one for design-time builds), each by an atomic rename.
/// Errors, one per failed package: NB1000 internal error, NB1001 generation failed, NB1002 invalid declaration, NB1003
/// unsupported RuntimeIdentifier, NB1004 timed out waiting for another build, NB1005 duplicate Id, NB1006 declarations
/// that would carry the same code and cannot be bound together (docs/research/shared-dependencies.md; Resolver.Groups.cs),
/// NB1007 lock file missing, stale or not honoured in locked mode, NB1008 the iOS reference assembly or the
/// configuration is not usable (docs/research/build-layer-hardening.md).
/// </summary>
public sealed partial class Resolver(ResolveOptions o)
{
    readonly TextWriter stdout = Console.Out;
    readonly List<(string code, string text)> errorList = new();
    int errors => errorList.Count;
    LockFile? lockIn;
    readonly LockFile lockOut = new();
    // the run record (runs.jsonl): what this run did, independent of how MSBuild's loggers lay out the output
    int hits, misses, groupHits, groupGenerations, resolutions, waits;

    void Say(string s) { stdout.WriteLine("NativeBinding: " + s); stdout.Flush(); }

    readonly List<(string code, string text)> warningList = new();

    /// <summary>A build warning (warnings.txt, "CODE|text" lines, which the targets turn into MSBuild warnings).</summary>
    void Warn(string code, string text)
    {
        text = text.Replace('\n', ' ').Replace(';', ',');
        if (warningList.Contains((code, text))) return;
        warningList.Add((code, text));
        stdout.WriteLine($"NativeBinding: warning {code}: {text}");
        stdout.Flush();
    }

    /// <summary>Printed for the log and collected for errors.txt, which the targets turn into MSBuild errors (Exec itself
    /// would add MSB3073 / MSB3077 next to every error it parses from the output).</summary>
    void Error(string code, string text)
    {
        text = text.Replace('\n', ' ').Replace(';', ',');
        errorList.Add((code, text));
        stdout.WriteLine($"NativeBinding: {code}: {text}");
        stdout.Flush();
    }

    /// <summary>Temporary file in the same directory, then rename: a reader sees the old file or the new one, never a part.</summary>
    internal static void WriteAtomically(string path, IEnumerable<string> lines)
    {
        var tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllLines(tmp, lines);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// One JSON line per run appended to runs.jsonl in the state directory: target framework, RID, configuration, mode,
    /// cache hits and misses (members and groups), resolutions, lock waits, every process started, error codes. Tests
    /// read it instead of parsing the build log, whose layout depends on the logger (node prefixes, repeated headers).
    /// </summary>
    void AppendRunRecord(List<string> refs)
    {
        var rec = new System.Text.Json.Nodes.JsonObject
        {
            ["tfm"] = o.TargetFramework, ["rid"] = o.RuntimeIdentifier, ["configuration"] = o.Configuration, ["lookupOnly"] = o.LookupOnly,
            ["hits"] = hits, ["misses"] = misses, ["groupHits"] = groupHits, ["groupGenerations"] = groupGenerations,
            ["resolutions"] = resolutions, ["waits"] = waits, ["references"] = refs.Count,
            ["processes"] = new System.Text.Json.Nodes.JsonArray(ProcessRunner.Started.Select(x => (System.Text.Json.Nodes.JsonNode)x).ToArray()),
            ["errors"] = new System.Text.Json.Nodes.JsonArray(errorList.Select(e => (System.Text.Json.Nodes.JsonNode)e.code).ToArray()),
        };
        try { File.AppendAllText(Path.Combine(o.StateDir, "runs.jsonl"), rec.ToJsonString() + "\n"); } catch (IOException) { }
    }

    /// <summary>
    /// "file|logical name" for every file of the SwiftPM resource bundles of the referenced entries: the targets add them
    /// to the app as BundleResource items, so they land at the root of the app bundle (where Xcode puts them and vendor
    /// binaries look; SwiftPM's accessors look in the main bundle first). As the app's own items they go through the
    /// app's resource pipeline on every build, which the iOS SDK's library-resource unpacking does not after a build
    /// that failed in C# compilation.
    /// </summary>
    internal static List<string> AppResourceLines(IEnumerable<string> referencedDlls) =>
        referencedDlls.Select(EntryOf).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)
            .SelectMany(e =>
            {
                var dir = Path.Combine(e, Pipeline.AppResourcesDir);
                return Directory.Exists(dir)
                    ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal)
                        .Select(f => f + "|" + Path.GetRelativePath(dir, f).Replace('\\', '/'))
                    : Enumerable.Empty<string>();
            }).ToList();

    public static string Slice(string rid) => rid switch
    {
        "" => "both",
        "iossimulator-arm64" => "simulator",
        "ios-arm64" => "device",
        _ => throw new NotSupportedException(rid),
    };

    bool UpdatesLock => o.LockFile != null && o.LockMode == "update" && !o.LookupOnly;

    public int Run()
    {
        Directory.CreateDirectory(o.StateDir);
        ProcessRunner.Trace = stdout;
        var refs = new List<string>();
        var msgs = new List<string>();
        try { return RunPackages(refs, msgs); }
        finally
        {
            AppendRunRecord(refs);
            WriteAtomically(Path.Combine(o.StateDir, "references.txt"), refs);
            WriteAtomically(Path.Combine(o.StateDir, "resources.txt"), AppResourceLines(refs));
            WriteAtomically(Path.Combine(o.StateDir, "messages.txt"), msgs);
            WriteAtomically(Path.Combine(o.StateDir, "warnings.txt"), warningList.Select(w => $"{w.code}|{w.text}"));
            WriteAtomically(Path.Combine(o.StateDir, "errors.txt"), errorList.Select((e, i) => $"{e.code}|{(i == errorList.Count - 1 ? 1 : 0)}|{e.text}"));
        }
    }

    int RunPackages(List<string> refs, List<string> msgs)
    {
        string slice;
        try { slice = Slice(o.RuntimeIdentifier); }
        catch (NotSupportedException)
        {
            Error("NB1003", $"RuntimeIdentifier '{o.RuntimeIdentifier}' is not supported; NativeBinding builds arm64 only (iossimulator-arm64 or ios-arm64)");
            return 1;
        }
        if (o.Configuration is not ("Debug" or "Release"))
        {
            Error("NB1008", $"NativeBindingConfiguration '{o.Configuration}' is not supported; use Debug or Release");
            return 1;
        }
        if (string.IsNullOrEmpty(o.IosRefAssembly) || !File.Exists(o.IosRefAssembly))
        {
            Error("NB1008", $"the iOS reference assembly Microsoft.iOS.dll was not found{(string.IsNullOrEmpty(o.IosRefAssembly) ? " (MSBuild resolved no Microsoft.iOS reference)" : " at " + o.IosRefAssembly)}; NativeBinding needs the one of the app's iOS SDK pack");
            return 1;
        }
        if (o.LockMode is not ("update" or "locked"))
        {
            Error("NB1007", $"NativeBindingLockMode '{o.LockMode}' is not supported; use update or locked");
            return 1;
        }
        var decls = new List<Declaration>();
        foreach (var raw in o.Packages)
        {
            var d = Declaration.Parse(raw, o.ProjectDir, out var err);
            if (d == null) { Error("NB1002", err!); continue; }
            if (decls.Any(x => x.Id == d.Id)) { Error("NB1005", $"two NativeBindingSwiftPackage items have the Id '{d.Id}'; set the Id metadata on one of them"); continue; }
            decls.Add(d);
        }
        if (errors > 0) return 1;
        if (o.LockFile != null && File.Exists(o.LockFile))
        {
            try { lockIn = LockFile.Parse(File.ReadAllText(o.LockFile)); }
            catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or InvalidOperationException)
            {
                Error("NB1007", $"the lock file {o.LockFile} cannot be read ({e.Message}); delete it to let a build write a new one");
                return 1;
            }
        }
        else if (o.LockFile != null && o.LockMode == "locked")
        {
            Error("NB1007", $"NativeBindingLockMode is locked but there is no lock file at {o.LockFile}; build once without locked mode and commit the file");
            return 1;
        }

        var toolHash = ContentHash.OfFile(typeof(Resolver).Assembly.Location);
        var dev = Toolchain.DeveloperDir();
        var xcode = Toolchain.Xcode(dev);
        var swift = Toolchain.Swift(dev);
        var resolved = new List<(Declaration d, CacheKeyInputs key, string dll)>();
        foreach (var d in decls)
        {
            var pins = lockIn?.For(d.Id, d.LockIdentity());
            if (pins == null && o.LockFile != null && o.LockMode == "locked")
            {
                Error("NB1007", $"{Label(d)}: the lock file {o.LockFile} has no record for this declaration" +
                                (lockIn?.Declarations.TryGetValue(d.Id, out var stale) == true ? $" (its record was made for '{stale.declaration}')" : "") +
                                "; build once without locked mode and commit the file");
                continue;
            }
            var key = new CacheKeyInputs
            {
                ToolHash = toolHash, Id = d.Id, Source = d.IsGit ? "git" : "path",
                Package = d.IsGit ? d.Include : Path.GetFileName(d.LocalPath!.TrimEnd('/')),
                Revision = d.IsGit ? d.Version! : ContentHash.OfDirectory(d.LocalPath!),
                Products = d.Products, MinIOS = o.MinIOS, TargetFramework = o.TargetFramework, Slice = slice, Modules = d.Modules ?? new List<string>(),
                Xcode = xcode, Swift = swift, DotnetSdk = o.SdkVersion, IosPack = o.IosPackVersion,
                Configuration = o.Configuration, Pins = pins != null ? Pins.Hash(pins) : "unresolved",
                Additions = d.Additions?.Hash ?? "",
            };
            var state = Path.Combine(o.StateDir, d.Id);
            if (Directory.Exists(state)) Directory.Delete(state, true);
            Directory.CreateDirectory(state);
            var r = ResolveOne(d, key, pins, slice, state);
            if (r == null) continue;
            File.WriteAllText(Path.Combine(state, "key.txt"), r.Value.key.Canonical() + "hash=" + r.Value.key.Hash() + "\n");
            lockOut.Declarations[d.Id] = (d.LockIdentity(), r.Value.pins);
            resolved.Add((d, r.Value.key, r.Value.dll));
            msgs.Add(Summary(d, Path.Combine(state, "report.json")));
            if (d.Additions != null)
            {
                if (AdditionsSummary(d, Path.Combine(state, "report.json")) is { } am) msgs.Add(am);
                foreach (var w in AdditionsWarnings(d, Path.Combine(state, "report.json"))) Warn("NB1011", w);
            }
        }
        refs.AddRange(resolved.Count >= 2 && errors == 0 ? ApplyGroups(resolved, toolHash, slice, msgs) : resolved.Select(r => r.dll));
        if (UpdatesLock && errors == 0 && resolved.Count == decls.Count)
        {
            if (lockOut.SaveTo(o.LockFile!))
                msgs.Add($"NativeBinding: wrote the resolved package versions to {o.LockFile}; commit it so that every machine builds the same graph");
        }
        return errors > 0 ? 1 : 0;
    }

    string Label(Declaration d) => d.IsGit ? $"{d.Id} ({d.Include} {d.Version})" : $"{d.Id} (local {d.LocalPath})";

    string Root => Path.Combine(o.CacheDir, "v1");

    /// <summary>
    /// The binding assembly in the cache entry, the key it was found or generated under, and the pins it was built with;
    /// null when an error was reported or a design-time build missed. With pins from the lock the key is known before
    /// anything runs; without them (no record, or a stale one in update mode) the graph is resolved by the generation and
    /// the entry is published under the key of the pins it resolved to.
    /// </summary>
    (string dll, CacheKeyInputs key, List<Pin> pins)? ResolveOne(Declaration d, CacheKeyInputs key, List<Pin>? pins, string slice, string state)
    {
        if (pins == null)
        {
            if (o.LookupOnly)
            {
                Say($"{Label(d)}: no lock record (design-time build: nothing is resolved or generated; the next build does it)");
                return null;
            }
            pins = ResolvePins(d, key, state, "no lock record");
            if (pins == null) return null;
            key = key with { Pins = Pins.Hash(pins) };
        }
        var entry = Path.Combine(Root, key.EntryName());
        if (IsComplete(entry, key, d, out var why))
        {
            Say($"{Label(d)}: cache hit {entry}");
            hits++;
            CopyReport(entry, state);
            return (DllIn(entry, d.Id), key, pins);
        }
        if (why != null) Say($"{Label(d)}: cache entry {entry} is not usable ({why}); generating it again");
        if (o.LookupOnly)
        {
            Say($"{Label(d)}: no cached binding (design-time build: nothing is generated; the next build generates it)");
            return null;
        }
        var g = GenerateLocked(d, key, pins, slice, state, out var rejected);
        if (g != null || !rejected) return g;
        if (o.LockMode == "locked")
        {
            Error("NB1007", $"{Label(d)}: the pins of the lock file {o.LockFile} cannot be used (see {Path.Combine(state, "nbtool.log")}); " +
                            "update the lock with a build without locked mode");
            return null;
        }
        Say($"{Label(d)}: the lock file's pins no longer fit this declaration; resolving again and updating the lock");
        pins = ResolvePins(d, key, state, "stale lock record");
        if (pins == null) return null;
        key = key with { Pins = Pins.Hash(pins) };
        entry = Path.Combine(Root, key.EntryName());
        if (IsComplete(entry, key, d, out _)) { Say($"{Label(d)}: cache hit {entry}"); hits++; CopyReport(entry, state); return (DllIn(entry, d.Id), key, pins); }
        g = GenerateLocked(d, key, pins, slice, state, out rejected);
        if (g == null && rejected) Error("NB1001", $"{Label(d)}: xcodebuild refused the pins it had just resolved (see {Path.Combine(state, "nbtool.log")})");
        return g;
    }

    /// <summary>The package graph's pins by resolution only (no build): a few seconds for a local package, about the time
    /// of the downloads for a remote one. Null when it fails (NB1001 reported).</summary>
    List<Pin>? ResolvePins(Declaration d, CacheKeyInputs key, string state, string why)
    {
        // not under the lock: its own prefix, so a generation's clean-up of "<lock name>-*" never removes it
        var tmp = Path.Combine(Root, "tmp", $"resolve-{(key with { Pins = "unresolved" }).EntryName()}-{Environment.ProcessId}");
        TryDelete(tmp);
        Directory.CreateDirectory(tmp);
        var log = Path.Combine(tmp, "nbtool.log");
        Say($"{Label(d)}: {why}: resolving the package graph (no build). Log: {log}");
        resolutions++;
        List<Pin>? pins;
        string? error;
        var saved = Console.Out;
        using (var w = new StreamWriter(log) { AutoFlush = true })
        {
            Console.SetOut(w);
            try
            {
                pins = new Pipeline(new PipelineOptions
                {
                    Id = d.Id, Url = d.IsGit ? d.Include : null, Version = d.Version, LocalPath = d.LocalPath, Products = d.Products,
                    OutDir = Path.Combine(tmp, "out"), WorkDir = Path.Combine(tmp, "work"), MinIOS = CacheKeyInputs.NormalizeVersion(o.MinIOS),
                    PackageAuthorization = o.PackageAuthorization, Configuration = o.Configuration,
                }).ResolveOnly(out error);
            }
            catch (Exception e) { pins = null; error = "internal error: " + e.Message; w.WriteLine(e); }
            finally { Console.SetOut(saved); }
        }
        if (pins == null)
        {
            File.Copy(log, Path.Combine(state, "nbtool.log"), true);
            if (Directory.Exists(Path.Combine(tmp, "out", "logs"))) CopyDir(Path.Combine(tmp, "out", "logs"), Path.Combine(state, "logs"));
            Error("NB1001", $"{Label(d)}: {error}. Log: {Path.Combine(state, "nbtool.log")} (per-step logs: {Path.Combine(state, "logs")})");
        }
        else Say($"{Label(d)}: resolved {pins.Count} pinned package(s)");
        TryDelete(tmp);
        return pins;
    }

    static string DllIn(string entry, string id) => Path.Combine(entry, "lib", id + ".Binding.dll");

    /// <summary>
    /// Generation under the declaration's lock (the key without pins: a pinned and an unpinned build of one declaration
    /// never generate at the same time). With <paramref name="pins"/> == null the final key is computed from the pins the
    /// generation resolved to; a build that had to wait for another one generating the same declaration uses what that one
    /// just resolved (recorded next to the lock), not a resolution of its own. <paramref name="rejected"/>: xcodebuild
    /// refused the lock's pins.
    /// </summary>
    (string dll, CacheKeyInputs key, List<Pin> pins)? GenerateLocked(Declaration d, CacheKeyInputs key, List<Pin>? pins, string slice, string state, out bool rejected)
    {
        rejected = false;
        Directory.CreateDirectory(Path.Combine(Root, "locks"));
        Directory.CreateDirectory(Path.Combine(Root, "tmp"));
        var lockName = (key with { Pins = "unresolved" }).EntryName();
        FileStream? lck;
        bool waited;
        try { lck = AcquireLock(Path.Combine(Root, "locks", lockName + ".lock"), Label(d), out waited); }
        catch (TimeoutException)
        {
            Error("NB1004", $"{Label(d)}: waited {o.LockWait.TotalMinutes:F0} min for another build generating the same binding (lock {Path.Combine(Root, "locks", lockName + ".lock")})");
            return null;
        }
        using (lck)
        {
            var marker = Path.Combine(Root, "locks", lockName + ".resolved");
            if (pins == null && waited && File.Exists(marker))
            {
                var justResolved = key with { Pins = File.ReadAllText(marker).Trim() };
                var je = Path.Combine(Root, justResolved.EntryName());
                if (IsComplete(je, justResolved, d, out _))
                {
                    Say($"{Label(d)}: cache hit {je} (generated and resolved by another build while this one waited)");
                    hits++;
                    CopyReport(je, state);
                    return (DllIn(je, d.Id), justResolved, Pins.FromJson(JsonNode.Parse(File.ReadAllText(Path.Combine(je, "pins.json"))) as JsonArray));
                }
            }
            var entry = Path.Combine(Root, key.EntryName());
            if (pins != null && IsComplete(entry, key, d, out _))
            {
                Say($"{Label(d)}: cache hit {entry} (generated by another build while this one waited)");
                hits++;
                CopyReport(entry, state);
                return (DllIn(entry, d.Id), key, pins);
            }
            // nobody else can be generating this declaration now: leftovers of a killed build are garbage
            foreach (var stale in Directory.GetDirectories(Path.Combine(Root, "tmp"), lockName + "-*")) TryDelete(stale);   // older tools
            TryDelete(Path.Combine(Root, "tmp", lockName));
            if (pins != null && Directory.Exists(entry)) TryDelete(entry);   // incomplete or damaged entry
            var r = Generate(d, key, pins, slice, state, lockName, out rejected);
            if (r != null) File.WriteAllText(marker, r.Value.key.Pins + "\n");
            return r;
        }
    }

    internal static bool IsComplete(string entry, CacheKeyInputs key, Declaration d, out string? why)
    {
        why = null;
        if (!Directory.Exists(entry)) return false;
        var kf = Path.Combine(entry, "key.txt");
        if (!File.Exists(kf) || File.ReadAllText(kf) != key.Canonical() + "hash=" + key.Hash() + "\n") { why = "key.txt does not match"; return false; }
        if (!LocalDepsUnchanged(entry, d)) { why = "a local path dependency changed"; return false; }
        why = EntryManifest.Verify(entry, new[] { "lib/" + d.Id + ".Binding.dll" });
        return why == null;
    }

    /// <summary>
    /// The key of a local package covers its own directory only; the local packages it depends on by path are listed with
    /// their content hashes in the entry's local-deps.txt (written by the pipeline) and checked here, without starting a
    /// process. A changed dependency makes the entry stale.
    /// </summary>
    internal static bool LocalDepsUnchanged(string entry, Declaration d)
    {
        var f = Path.Combine(entry, "local-deps.txt");
        if (!File.Exists(f) || d.LocalPath == null) return true;
        foreach (var line in File.ReadAllLines(f).Where(l => l.Length > 0))
        {
            var parts = line.Split('\t');
            var dir = Path.GetFullPath(Path.Combine(d.LocalPath, parts[0]));
            if (parts.Length != 2 || !Directory.Exists(dir) || ContentHash.OfDirectory(dir) != parts[1]) return false;
        }
        return true;
    }

    FileStream AcquireLock(string path, string label) => AcquireLock(path, label, out _);

    FileStream AcquireLock(string path, string label, out bool waited)
    {
        var sw = Stopwatch.StartNew();
        var told = false;
        waited = false;
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                waited = true;
                if (!told) { Say($"{label}: waiting for another build that is generating the same binding (lock {path})"); told = true; waits++; }
                if (sw.Elapsed > o.LockWait) throw new TimeoutException();
                Thread.Sleep(500);
            }
        }
    }

    (string dll, CacheKeyInputs key, List<Pin> pins)? Generate(Declaration d, CacheKeyInputs key, List<Pin>? pins, string slice, string state, string lockName, out bool rejected)
    {
        rejected = false;
        // under the declaration's (or group's) lock: one generation at a time, so the work path needs no process id and two
        // generations of one key build in the same directory (same paths in Debug binaries, see build-layer-hardening.md)
        var tmp = Path.Combine(Root, "tmp", lockName);
        TryDelete(tmp);
        Directory.CreateDirectory(tmp);
        var outDir = Path.Combine(tmp, "out");
        var log = Path.Combine(tmp, "nbtool.log");
        misses++;
        Say($"{Label(d)}: cache miss, generating the binding ({slice}, {o.Configuration}{(pins != null ? ", with pinned package versions" : ", resolving the package graph")}); this runs xcodebuild and takes minutes. Log: {log}");
        var sw = Stopwatch.StartNew();
        int code;
        string? crash = null;
        var saved = Console.Out;
        using (var w = new StreamWriter(log) { AutoFlush = true })
        {
            Console.SetOut(w);
            try
            {
                code = new Pipeline(new PipelineOptions
                {
                    Id = d.Id, Url = d.IsGit ? d.Include : null, Version = d.Version, LocalPath = d.LocalPath,
                        Modules = d.Modules,
                    Products = d.Products, OutDir = outDir, WorkDir = Path.Combine(tmp, "work"),
                    MinIOS = CacheKeyInputs.NormalizeVersion(o.MinIOS), Slice = slice, TargetFramework = o.TargetFramework,
                    SdkVersion = string.IsNullOrEmpty(o.SdkVersion) ? null : o.SdkVersion, IosRefAssembly = o.IosRefAssembly,
                    Dotnet = o.Dotnet, PackageAuthorization = o.PackageAuthorization, Configuration = o.Configuration, Pins = pins,
                    AppResourcesInBinding = false, Additions = d.Additions,
                }).Run();
            }
            catch (Exception e) { crash = e.ToString(); w.WriteLine(crash); code = -1; }
            finally { Console.SetOut(saved); }
        }
        Say($"{Label(d)}: generation finished with exit code {code} after {sw.Elapsed.TotalSeconds:F0} s");
        if (code != 0)
        {
            // keep what explains the failure next to the app; failures are not cached (the next build retries)
            File.Copy(log, Path.Combine(state, "nbtool.log"), true);
            if (Directory.Exists(Path.Combine(outDir, "logs"))) CopyDir(Path.Combine(outDir, "logs"), Path.Combine(state, "logs"));
            var rep = Path.Combine(outDir, "report.json");
            string why = crash != null ? "internal error: " + crash.Split('\n')[0] : "unknown failure";
            string? additionsErrors = null;
            if (File.Exists(rep))
            {
                File.Copy(rep, Path.Combine(state, "report.json"), true);
                var r = JsonNode.Parse(File.ReadAllText(rep));
                additionsErrors = AdditionsErrorText(r);
                rejected = r?["lockRejected"]?.GetValue<bool>() == true;
                if (r?["failure"] != null) why = $"{r["failure"]} (stage {r["stage"]})";
                if (r?["errors"] is JsonArray errs && errs.Count > 0) why += ". First error: " + errs[0];
            }
            TryDelete(tmp);
            if (additionsErrors != null)
                Error("NB1010", $"{Label(d)}: the SwiftAdditions ({d.Additions?.Declared}) {additionsErrors}. Nothing was generated or cached. Log: {Path.Combine(state, "nbtool.log")}");
            else if (!rejected)
                Error("NB1001", $"{Label(d)}: generating the binding failed: {why}. Log: {Path.Combine(state, "nbtool.log")} (per-step logs: {Path.Combine(state, "logs")})");
            return null;
        }
        var used = Pins.FromJson(JsonNode.Parse(File.ReadAllText(Path.Combine(outDir, "pins.json"))) as JsonArray);
        if (pins != null && Pins.Hash(used) != Pins.Hash(pins))
        {
            TryDelete(tmp);
            Error("NB1007", $"{Label(d)}: xcodebuild resolved other versions than the lock file pins although it was told to use only those; nothing cached");
            return null;
        }
        var final = key with { Pins = Pins.Hash(used) };
        var entry = Path.Combine(Root, final.EntryName());
        // assemble the entry inside tmp, then publish it with one rename
        var staged = Path.Combine(tmp, "entry");
        var lib = Path.Combine(staged, "lib");
        Directory.CreateDirectory(lib);
        var bin = Path.Combine(outDir, "binding", "bin");
        var built = Directory.Exists(bin) ? Directory.GetFiles(bin, d.Id + ".Binding.dll", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault() : null;
        if (built == null)
        {
            TryDelete(tmp);
            Error("NB1000", $"{Label(d)}: the binding build reported success but {d.Id}.Binding.dll was not found under {bin}");
            return null;
        }
        var bdir = Path.GetDirectoryName(built)!;
        File.Copy(built, Path.Combine(lib, d.Id + ".Binding.dll"));
        var doc = Path.Combine(bdir, d.Id + ".Binding.xml");          // XML documentation: MSBuild copies it with the reference
        if (File.Exists(doc)) File.Copy(doc, Path.Combine(lib, d.Id + ".Binding.xml"));
        var zip = Path.Combine(bdir, d.Id + ".Binding.resources.zip");
        if (File.Exists(zip)) File.Copy(zip, Path.Combine(lib, d.Id + ".Binding.resources.zip"));
        else if (Directory.Exists(Path.Combine(bdir, d.Id + ".Binding.resources"))) CopyDir(Path.Combine(bdir, d.Id + ".Binding.resources"), Path.Combine(lib, d.Id + ".Binding.resources"));
        File.Copy(Path.Combine(outDir, "report.json"), Path.Combine(staged, "report.json"));
        foreach (var f in new[] { "graph.json", "local-deps.txt", "pins.json", "types.json", "defined-classes.txt" })
            if (File.Exists(Path.Combine(outDir, f))) File.Copy(Path.Combine(outDir, f), Path.Combine(staged, f));
        File.Copy(log, Path.Combine(staged, "nbtool.log"));
        foreach (var sub in new[] { "logs", "wrapper", "licenses", Pipeline.AppResourcesDir, "api" })   // api: input of a group's typed regeneration
            if (Directory.Exists(Path.Combine(outDir, sub))) CopyDir(Path.Combine(outDir, sub), Path.Combine(staged, sub));
        Directory.CreateDirectory(Path.Combine(staged, "binding-src"));
        foreach (var f in new[] { "ApiDefinition.cs", "StructsAndEnums.cs", d.Id + ".Binding.csproj" })
            if (File.Exists(Path.Combine(outDir, "binding", f))) File.Copy(Path.Combine(outDir, "binding", f), Path.Combine(staged, "binding-src", f));
        File.WriteAllText(Path.Combine(staged, "key.txt"), final.Canonical() + "hash=" + final.Hash() + "\n");
        EntryManifest.Write(staged);
        if (!Publish(staged, entry, final, d))
        {
            TryDelete(tmp);
            return null;
        }
        TryDelete(tmp);
        CopyReport(entry, state);
        return (DllIn(entry, d.Id), final, used);
    }

    /// <summary>
    /// Moves the staged entry into place. Without a lock record the entry's key is known only now, so another build may
    /// have published the same key meanwhile (same pins, same content): then that entry is used and the staged one dropped.
    /// </summary>
    bool Publish(string staged, string entry, CacheKeyInputs key, Declaration d)
    {
        if (IsComplete(entry, key, d, out _))
        {
            Say($"{Label(d)}: an entry with the same resolved pins exists already ({entry}); using it");
            return true;
        }
        if (Directory.Exists(entry)) TryDelete(entry);
        try { Directory.Move(staged, entry); }
        catch (IOException) when (IsComplete(entry, key, d, out _)) { Say($"{Label(d)}: another build published {entry} meanwhile; using it"); return true; }
        Say($"{Label(d)}: cached {entry}");
        return true;
    }

    static void CopyReport(string entry, string state)
    {
        var r = Path.Combine(entry, "report.json");
        if (File.Exists(r)) File.Copy(r, Path.Combine(state, "report.json"), true);
    }

    /// <summary>NB1010 text from a failed generation's report: the Swift compiler's errors in the additions, with the file as
    /// the user knows it (&lt;SwiftAdditions&gt;/&lt;relative path&gt;), line and column; null when the failure is not there.</summary>
    internal static string? AdditionsErrorText(JsonNode? report)
    {
        if (report?["stage"]?.GetValue<string>() != Pipeline.AdditionsStage) return null;
        var errs = (report["additionsErrors"] as JsonArray ?? new JsonArray()).Select(e => e!.GetValue<string>()).ToList();
        if (errs.Count == 0) return "cannot be used: " + (report["failure"]?.GetValue<string>() ?? "see the log");
        return "do not compile: " + string.Join(" | ", errs.Take(5)) + (errs.Count > 5 ? $" (and {errs.Count - 5} more)" : "");
    }

    /// <summary>NB1011: one warning per declaration of the additions that is not bound (skipped without a rule, dropped by a
    /// compiler, or a member of an extension of a library type, which has no rule), with the reason. The developer wrote
    /// these on purpose, so a missing one is said on every build, not only in report.json.</summary>
    internal static List<string> AdditionsWarnings(Declaration d, string report)
    {
        var res = new List<string>();
        if (!File.Exists(report)) return res;
        var r = JsonNode.Parse(File.ReadAllText(report));
        var missing = (r?["declarations"] as JsonArray ?? new JsonArray())
            .Where(x => x?["additions"]?.GetValue<bool>() == true && Report.AdditionsNotBound(x!["status"]!.GetValue<string>(), x["reason"]?.GetValue<string>()))
            .Select(x => (path: x!["module"] + "." + x["path"], kind: x["kind"]?.GetValue<string>() ?? "", status: x["status"]!.GetValue<string>(), why: x["error"]?.GetValue<string>() ?? x["reason"]?.GetValue<string>() ?? "no reason recorded"))
            .ToList();
        const int max = 20;
        foreach (var m in missing.Take(max))
            res.Add($"{d.Id}: {m.path} ({m.kind}) of the SwiftAdditions ({d.Additions?.Declared}) is not bound: {(m.status == "dropped" ? "rejected by a compiler: " : "")}{m.why}. Report: {report}");
        if (missing.Count > max)
            res.Add($"{d.Id}: {missing.Count - max} more declarations of the SwiftAdditions are not bound (each with its reason in {report})");
        return res;
    }

    static string? AdditionsSummary(Declaration d, string report)
    {
        if (!File.Exists(report)) return null;
        var a = JsonNode.Parse(File.ReadAllText(report))?["additions"];
        if (a == null) return null;
        int N(string k) => a["members"]?[k]?.GetValue<int>() ?? 0;
        return $"NativeBinding: {d.Id}: SwiftAdditions {d.Additions?.Declared} (module {a["module"]}, {(a["files"] as JsonArray)?.Count ?? 0} file(s)): " +
               $"{N("emitted")} of {N("total")} members bound, {N("skippedByRule") + N("droppedByFallback")} not bound (not counted in the library's numbers)";
    }

    static string Summary(Declaration d, string report)
    {
        if (!File.Exists(report)) return $"NativeBinding: {d.Id}: no report.json";
        var m = JsonNode.Parse(File.ReadAllText(report))?["members"];
        int N(string k) => m?[k]?.GetValue<int>() ?? 0;
        var notBound = N("skippedByRule") + N("droppedByFallback");
        return $"NativeBinding: {d.Id}: {N("emitted")} of {N("total")} members bound ({N("emittedPartially")} only with shortened default arguments), " +
               $"{notBound} not bound ({N("skippedByRule")} without a rule, {N("droppedByFallback")} rejected by a compiler). Report with the reason for each: {report}";
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception) { /* best effort */ }
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
