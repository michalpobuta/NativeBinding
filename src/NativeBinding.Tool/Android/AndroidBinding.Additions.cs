using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NativeBinding.Tool.Build;
using NativeBinding.Tool.Integration;

namespace NativeBinding.Tool.Android;

/// <summary>
/// JavaAdditions (docs/design-notes.md, "User additions"): Java sources the developer writes next to the app, for what the
/// binding of the library does not give them. nbtool compiles them itself, like the facades: the build's javac with
/// <c>-proc:none -implicit:none</c>, Java 8 language level, <c>android.jar</c> as boot class path and the declaration's
/// closure as class path (the bundled archives, the archives of the restored Microsoft packages). The classes go into
/// <c>additionsjar/&lt;Id&gt;.additions.jar</c> (sorted entries, fixed time stamps), which the binding project binds with
/// <c>AndroidLibrary Bind="true"</c> like the library: they become ordinary bound C# types of the same assembly and reach
/// the app in the binding's sidecar .aar. Fail closed:
/// <list type="bullet">
/// <item>javac rejects a source: report status <see cref="AdditionsCompileError"/>, NB2021 with each error's file (as the
/// developer knows it), line and message; nothing is generated. The compile fallback never sees these sources.</item>
/// <item>a class of the additions has the name of a class of the class path, of <c>android.jar</c> or of a generated
/// facade: <see cref="AdditionsCollision"/>, NB2022.</item>
/// <item>a class or member the binder or the compile fallback leaves out is reported like any other (flag
/// <c>"additions": true</c>) and is warning NB2023.</item>
/// </list>
/// </summary>
public sealed partial class AndroidBinding
{
    public const string AdditionsCompileError = "additions-compile-error";
    public const string AdditionsCollision = "additions-collision";

    /// <summary>Unique per binding: the SDK names the jars of a binding's sidecar by a hash of the file name (see FacadeJarName).</summary>
    string AdditionsJarName => $"additionsjar/{Id}.additions.jar";

    /// <summary>report.json "additions": directory, hash, files, classes, jar; errors when it failed.</summary>
    JsonObject? additionsInfo;
    /// <summary>Census of the additions jar (classes flagged "additions"), merged into the report's census.</summary>
    JsonObject? additionsCensus;
    readonly List<string> additionsClassNames = new();

    static readonly Regex JavacErrorLine = new(@"^(?<file>.+?\.java):(?<line>\d+): error: (?<msg>.*)$", RegexOptions.Multiline);

    /// <summary>
    /// Compiles the JavaAdditions into the additions jar and reads its census. Null on success; otherwise the report status
    /// of the failure (<see cref="AdditionsCompileError"/> or <see cref="AdditionsCollision"/>) with the details in
    /// <see cref="additionsInfo"/>["errors"].
    /// </summary>
    string? PrepareAdditions(List<(string file, string coord, bool bind, bool measured)> items, JsonObject census, string log)
    {
        var add = o.Additions!;
        // the binding project once, for the restore whose packages are part of the class path
        WriteProject(items, new List<CompanionFacade.Result>());
        EnsureRestored(log);
        var src = Path.Combine(Proj, "additions-src");
        add.CopyTo(src);
        additionsInfo = new JsonObject
        {
            ["directory"] = add.Declared, ["sha256"] = add.Hash,
            ["files"] = new JsonArray(add.Files.Select(f => (JsonNode)f.rel).ToArray()), ["jar"] = AdditionsJarName,
        };
        // what is compiled is what the cache key was computed from
        var copied = AdditionsSource.HashOf(add.Files.Select(f => (f.rel, File.ReadAllBytes(Path.Combine(src, f.rel.Replace('/', Path.DirectorySeparatorChar))))));
        if (copied != add.Hash)
        {
            additionsInfo["errors"] = new JsonArray((JsonNode)$"the files in {add.Declared} changed while the build was copying them; build again");
            return AdditionsCompileError;
        }
        var work = Path.Combine(Proj, "obj", "nbadditions");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        var classes = Path.Combine(work, "classes");
        var cpDir = Path.Combine(work, "cp");
        Directory.CreateDirectory(classes);
        Directory.CreateDirectory(cpDir);
        var cp = ClassPath(cpDir);
        var (javac, platformJar) = JavacAndPlatform();
        var args = new List<string> { "-proc:none", "-implicit:none", "-nowarn", "-Xlint:-options", "-encoding", "UTF-8", "-source", "1.8", "-target", "1.8", "-g",
            "-bootclasspath", platformJar, "-d", classes, "-cp", string.Join(Path.PathSeparator, cp) };
        args.AddRange(add.Files.Select(f => Path.Combine(src, f.rel.Replace('/', Path.DirectorySeparatorChar))));
        var rsp = Path.Combine(work, "javac.rsp");
        File.WriteAllLines(rsp, args.Select(AndroidHost.QuoteForArgFile));
        var r = ProcessRunner.Run(javac, AndroidHost.JavacCommandLine(rsp), Proj, TimeSpan.FromMinutes(10), new Dictionary<string, string> { ["LANG"] = "en_US.UTF-8", ["LC_ALL"] = "en_US.UTF-8" }, log);
        File.AppendAllText(log, "\nNativeBinding javac arguments (JavaAdditions):\n" + string.Join("\n", args.Take(16)) + "\n");
        if (r.ExitCode != 0)
        {
            var errs = AdditionsJavacErrors(r.Output, src, add);
            if (errs.Count == 0) errs.Add($"javac exited with code {r.ExitCode} without an error line (log {Path.GetFileName(log)})");
            additionsInfo["errors"] = new JsonArray(errs.Select(e => (JsonNode)e).ToArray());
            Say($"NativeBinding: {Id}: javac rejected the JavaAdditions: {errs[0]}");
            return AdditionsCompileError;
        }
        var mine = Directory.GetFiles(classes, "*.class", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(classes, f).Replace('\\', '/')[..^".class".Length]).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var collisions = AdditionsCollisions(mine, ExistingClasses(items, platformJar, census));
        if (collisions.Count > 0)
        {
            additionsInfo["errors"] = new JsonArray(collisions.Select(e => (JsonNode)e).ToArray());
            return AdditionsCollision;
        }
        var jar = Path.Combine(Proj, AdditionsJarName);
        Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
        AndroidHost.WriteDeterministicJar(classes, jar);
        additionsClassNames.AddRange(mine.Select(c => c.Replace('/', '.')));
        additionsInfo["classes"] = new JsonArray(additionsClassNames.Select(c => (JsonNode)c).ToArray());
        additionsCensus = ApiCensus.Run(new[] { jar });
        Say($"NativeBinding: {Id}: JavaAdditions compiled: {mine.Count} class(es) from {add.Files.Count} file(s)");
        return null;
    }

    /// <summary>javac's errors in the additions as "&lt;JavaAdditions&gt;/&lt;relative path&gt;:&lt;line&gt;: error: &lt;message&gt;",
    /// in output order without repeats.</summary>
    internal static List<string> AdditionsJavacErrors(string output, string srcDir, AdditionsSource add)
    {
        var res = new List<string>();
        var root = Path.GetFullPath(srcDir);
        var lines = output.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var m = JavacErrorLine.Match(lines[i]);
            if (!m.Success) continue;
            var file = m.Groups["file"].Value;
            var full = Path.IsPathRooted(file) ? Path.GetFullPath(file) : Path.GetFullPath(Path.Combine(root, file));
            var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
            var where = rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? Path.GetFileName(file) : add.UserPath(rel);
            // javac names what it could not find on a "symbol:" line below the source excerpt
            var symbol = lines.Skip(i + 1).Take(4).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("symbol:", StringComparison.Ordinal));
            var e = $"{where}:{m.Groups["line"].Value}: error: {m.Groups["msg"].Value.Trim()}" + (symbol != null ? $" ({System.Text.RegularExpressions.Regex.Replace(symbol, @"\s+", " ")})" : "");
            if (!res.Contains(e)) res.Add(e);
        }
        return res;
    }

    /// <summary>
    /// Classes (JVM names with '/') that already exist where the additions' classes go, with what provides them: every class
    /// of the class path of the binding (bundled archives, restored packages), of <c>android.jar</c>, and the classes nbtool
    /// generates (the companion and synthetic facades for this census, the coroutine helper's package).
    /// </summary>
    Dictionary<string, string> ExistingClasses(List<(string file, string coord, bool bind, bool measured)> items, string platformJar, JsonObject census)
    {
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        void FromArchive(string archive, string what)
        {
            try
            {
                using var z = ZipFile.OpenRead(archive);
                foreach (var e in z.Entries)
                {
                    if (e.FullName.EndsWith(".class", StringComparison.Ordinal) && !e.FullName.StartsWith("META-INF/", StringComparison.Ordinal))
                        taken.TryAdd(e.FullName[..^".class".Length], what);
                    else if (e.FullName == "classes.jar" || (e.FullName.StartsWith("libs/", StringComparison.Ordinal) && e.FullName.EndsWith(".jar", StringComparison.Ordinal)))
                    {
                        using var inner = new ZipArchive(e.Open(), ZipArchiveMode.Read);
                        foreach (var ie in inner.Entries.Where(x => x.FullName.EndsWith(".class", StringComparison.Ordinal) && !x.FullName.StartsWith("META-INF/", StringComparison.Ordinal)))
                            taken.TryAdd(ie.FullName[..^".class".Length], what);
                    }
                }
            }
            catch (InvalidDataException) { }
        }
        foreach (var it in items) FromArchive(it.file, it.coord);
        foreach (var f in PackageArchives(Path.Combine(Proj, "obj", "project.assets.json"))) FromArchive(f, "the restored package archive " + Path.GetFileName(f));
        FromArchive(platformJar, "android.jar");
        foreach (var f in CompanionFacade.Generate(census, new HashSet<string>()).Concat(SyntheticFacade.Generate(census, new HashSet<string>())))
            taken.TryAdd(f.FileName.Replace('\\', '/')[..^".java".Length], "a facade NativeBinding generates");
        return taken;
    }

    /// <summary>"class: what provides it already" for every class of the additions that exists already, and for every class
    /// in the coroutine helper's package (nativebinding.&lt;id&gt;, generated by NativeBinding).</summary>
    internal List<string> AdditionsCollisions(IEnumerable<string> mine, IReadOnlyDictionary<string, string> taken)
    {
        var helper = CoroutineFacade.JavaPackage(Id).Replace('.', '/') + "/";
        var res = new List<string>();
        foreach (var c in mine)
        {
            if (taken.TryGetValue(c, out var what)) res.Add($"{c.Replace('/', '.')} (also in {what})");
            else if (c.StartsWith(helper, StringComparison.Ordinal)) res.Add($"{c.Replace('/', '.')} (the package {helper.TrimEnd('/').Replace('/', '.')} is NativeBinding's coroutine helper)");
        }
        return res;
    }

    /// <summary>The census of the library with the additions' classes appended, each flagged "additions": true.</summary>
    internal static JsonObject WithAdditions(JsonObject census, JsonObject additions)
    {
        var merged = census.DeepClone().AsObject();
        var classes = merged["classes"]!.AsArray();
        foreach (var c in additions["classes"]!.AsArray())
        {
            var copy = c!.DeepClone().AsObject();
            copy["additions"] = true;
            classes.Add(copy);
        }
        return merged;
    }

    /// <summary>Classes of the additions (Java names) that the compile fallback removed from the binding.</summary>
    List<string> AdditionsRemovedTypes()
    {
        var res = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rm in removals)
        {
            var m = Regex.Match(rm.XPath, @"^/api/package\[@name='(?<p>[^']+)'\]/(?:class|interface)\[@name='(?<c>[^']+)'\]$");
            if (!m.Success) continue;
            var t = m.Groups["p"].Value + "." + m.Groups["c"].Value;
            if (additionsClassNames.Any(a => a.Replace('$', '.') == t)) res.Add(t);
        }
        return res.ToList();
    }
}
