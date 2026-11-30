using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace NativeBinding.Tool.Android;

/// <summary>
/// Host-dependent decisions of the Android path, in one place so that they are unit-tested for every host (Windows, macOS,
/// Linux) on any host: tool file names, the Android pack's folder name, the default cache directory, the javac argument
/// file. Nothing here may assume macOS.
/// </summary>
public static class AndroidHost
{
    public enum Os { Windows, MacOS, Linux }

    public static Os Current => OperatingSystem.IsWindows() ? Os.Windows : OperatingSystem.IsMacOS() ? Os.MacOS : Os.Linux;

    /// <summary>The dotnet host for nested builds (DOTNET_HOST_PATH, set by the SDK in a build, else the host running nbtool;
    /// Platform.DotnetSdk.Host).</summary>
    public static string DefaultDotnet() => Platform.DotnetSdk.Host();

    /// <summary>File name of a JDK tool (javac, jar) on <paramref name="os"/>.</summary>
    public static string ToolFile(string tool, Os os) => os == Os.Windows ? tool + ".exe" : tool;

    /// <summary>javac of the JDK at <paramref name="javaHome"/>, or null when there is none.</summary>
    public static string? Javac(string? javaHome, Os? os = null)
    {
        if (string.IsNullOrEmpty(javaHome)) return null;
        var p = Path.Combine(javaHome, "bin", ToolFile("javac", os ?? Current));
        return File.Exists(p) ? p : null;
    }

    /// <summary>The highest platforms/android-N/android.jar of an Android SDK, or null.</summary>
    public static string? PlatformJar(string? sdkDir)
    {
        if (string.IsNullOrEmpty(sdkDir) || !Directory.Exists(Path.Combine(sdkDir, "platforms"))) return null;
        return Directory.GetDirectories(Path.Combine(sdkDir, "platforms"), "android-*")
            .Select(d => (d, api: int.TryParse(Path.GetFileName(d)["android-".Length..], out var v) ? v : -1))
            .Where(x => x.api > 0 && File.Exists(Path.Combine(x.d, "android.jar")))
            .OrderByDescending(x => x.api).Select(x => Path.Combine(x.d, "android.jar")).FirstOrDefault();
    }

    /// <summary>Folder name of the .NET for Android SDK pack on <paramref name="os"/> (packs/&lt;name&gt;/&lt;version&gt;).</summary>
    public static string AndroidSdkPack(Os os) => os switch
    {
        Os.Windows => "Microsoft.Android.Sdk.Windows",
        Os.MacOS => "Microsoft.Android.Sdk.Darwin",
        _ => "Microsoft.Android.Sdk.Linux",
    };

    /// <summary>
    /// The installed .NET for Android pack: the highest version folder of packs/&lt;pack for this host&gt; under the dotnet
    /// root (or the one named by <paramref name="version"/>), or null.
    /// </summary>
    public static string? AndroidSdkPackDir(string dotnetRoot, Os os, string? version = null)
    {
        var dir = Path.Combine(dotnetRoot, "packs", AndroidSdkPack(os));
        if (!Directory.Exists(dir)) return null;
        if (version != null) return Directory.Exists(Path.Combine(dir, version)) ? Path.Combine(dir, version) : null;
        return Directory.GetDirectories(dir).OrderByDescending(d => Path.GetFileName(d), Comparer<string>.Create((a, b) => MavenVersion.Compare(a, b)))
            .FirstOrDefault();
    }

    /// <summary>Default binding cache directory when NativeBindingCacheDir and NATIVEBINDING_CACHE_DIR are not set:
    /// %LOCALAPPDATA%\NativeBinding on Windows, ~/Library/Caches/NativeBinding on macOS, $XDG_CACHE_HOME/NativeBinding
    /// (else ~/.cache/NativeBinding) on Linux.</summary>
    public static string DefaultCacheDir(Os os, Func<string, string?> env)
    {
        var home = env(os == Os.Windows ? "USERPROFILE" : "HOME") ?? "";
        return os switch
        {
            Os.Windows => Path.Combine(env("LOCALAPPDATA") ?? Path.Combine(home, "AppData", "Local"), "NativeBinding"),
            Os.MacOS => Path.Combine(home, "Library", "Caches", "NativeBinding"),
            _ => Path.Combine(string.IsNullOrEmpty(env("XDG_CACHE_HOME")) ? Path.Combine(home, ".cache") : env("XDG_CACHE_HOME")!, "NativeBinding"),
        };
    }

    /// <summary>One argument of a javac @argfile: quoted, with backslashes and quotes escaped (javac's argfile rules), so that
    /// Windows paths and paths with spaces survive.</summary>
    public static string QuoteForArgFile(string a) => "\"" + a.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static readonly Regex JavacErr = new(@"^(?<file>.+?\.java):(?<line>\d+): error: (?<msg>.*)$", RegexOptions.Multiline);

    /// <summary>javac's "path:line: error: message" lines in the "path(line,1): javac error JAVAC0001: message" form of
    /// the compile fallback, with forward slashes (a Windows drive letter's colon is part of the path, not a separator).</summary>
    public static List<string> JavacErrors(string output) =>
        JavacErr.Matches(output.Replace("\r\n", "\n")).Select(m => $"{m.Groups["file"].Value.Replace('\\', '/')}({m.Groups["line"].Value},1): javac error JAVAC0001: {m.Groups["msg"].Value.Trim()}")
            .Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

    /// <summary>A jar of the .class files under <paramref name="classesDir"/>: entries sorted, forward slashes, fixed time
    /// stamp, no manifest. Same classes, same bytes.</summary>
    public static void WriteDeterministicJar(string classesDir, string jar)
    {
        if (File.Exists(jar)) File.Delete(jar);
        using var fs = File.Create(jar);
        using var z = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var f in Directory.GetFiles(classesDir, "*", SearchOption.AllDirectories)
                     .Select(f => Path.GetRelativePath(classesDir, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal))
        {
            var e = z.CreateEntry(f, CompressionLevel.Optimal);
            e.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var w = e.Open();
            using var r = File.OpenRead(Path.Combine(classesDir, f));
            r.CopyTo(w);
        }
    }

    /// <summary>
    /// javac's command line for an @argfile: <c>-J-Dfile.encoding=UTF-8</c> first, so that the JVM reads the argfile
    /// (written as UTF-8) as UTF-8 on every host. javac reads an argfile in the JVM's default charset, which on Windows with
    /// JDK 17 is the ANSI code page: a path with a character outside it (a profile folder named Michał) would otherwise break every
    /// facade compile. Source files are read with <c>-encoding UTF-8</c> (in the argfile).
    /// </summary>
    public static string[] JavacCommandLine(string argFile) => new[] { "-J-Dfile.encoding=UTF-8", "@" + argFile };

    /// <summary>
    /// Rewrites a zip archive with fixed time stamps (2000-01-01), entries in ordinal name order, the same compression
    /// level: the same entries give the same bytes. Used for the SDK's binding sidecar (<c>&lt;Id&gt;.Binding.aar</c>),
    /// whose entries carry the build time.
    /// </summary>
    public static void NormalizeZip(string path)
    {
        var entries = new List<(string name, byte[] data)>();
        using (var z = ZipFile.OpenRead(path))
            foreach (var e in z.Entries)
            {
                using var ms = new MemoryStream();
                using (var r = e.Open()) r.CopyTo(ms);
                entries.Add((e.FullName.Replace('\\', '/'), ms.ToArray()));
            }
        var tmp = path + ".normalized";
        using (var fs = File.Create(tmp))
        using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            foreach (var (name, data) in entries.OrderBy(x => x.name, StringComparer.Ordinal))
            {
                var e = z.CreateEntry(name, CompressionLevel.Optimal);
                e.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var w = e.Open();
                w.Write(data);
            }
        File.Move(tmp, path, true);
    }

    /// <summary>R8/ProGuard options that read or write files of the build machine (or change what is read as input),
    /// removed from the consumer rules of bundled archives.</summary>
    public static readonly string[] FileOptions =
    {
        "-include", "-basedirectory", "-injars", "-outjars", "-libraryjars", "-applymapping", "-obfuscationdictionary",
        "-classobfuscationdictionary", "-packageobfuscationdictionary", "-printconfiguration", "-printmapping", "-printusage",
        "-printseeds", "-dump", "-printdump",
    };

    /// <summary>
    /// Global options that the .NET for Android SDK refuses in a library's ProGuard file and that take no argument:
    /// with one of them in an .aar's <c>proguard.txt</c> the SDK skips the whole file (warning XA4322), and with it the
    /// file's <c>-keep</c> rules (measured on .NET 11, Android workload 37.2.31, fixture dev.nbexp.fixture:r8global). The
    /// SDK's list (dotnet/android R8.cs, DisallowedLibraryProguardOptions) also has -dump, -printconfiguration,
    /// -printmapping, -printseeds and -printusage, which are in <see cref="FileOptions"/>. These two are removed from the
    /// bundled copies as well, so that the rest of the file reaches R8.
    /// </summary>
    public static readonly string[] SdkRefusedGlobalOptions = { "-dontobfuscate", "-dontoptimize" };

    /// <summary>Reason recorded with a removed <see cref="SdkRefusedGlobalOptions"/> option (report.json, build message).</summary>
    public const string SdkRefusedReason = "the .NET for Android SDK skips a library ProGuard file that has this option (XA4322), and with it the file's keep rules";

    /// <summary>The includes and options of <see cref="FileOptions"/> of a rule file, found by position
    /// (<see cref="ConsumerRules.Analyze"/>), each with the 1-based line of its first token and its text. Until
    /// 2026-11-29 this was per line, and every token starting with '@' counted as an include, annotations included.</summary>
    public static List<(int line, string text)> FileOptionLines(string rules) =>
        ConsumerRules.Analyze(rules).Where(r => r.Kind == ConsumerRules.Kind.File).Select(r => (r.Line, r.Text)).ToList();

    /// <summary>The options of <see cref="SdkRefusedGlobalOptions"/> in a rule file, per line.</summary>
    public static List<(int line, string text, List<string> options)> SdkRefusedOptionLines(string rules) =>
        ConsumerRules.Analyze(rules).Where(r => r.Kind == ConsumerRules.Kind.SdkRefused).GroupBy(r => r.Line)
            .Select(g => (g.Key, string.Join(" ", g.Select(r => r.Text)), g.Select(r => r.Option).Distinct(StringComparer.Ordinal).ToList())).ToList();

    /// <summary>The removal entries of a rule file as report.json lists them ("proguard.txt:N: text", a refused global
    /// option followed by its reason), in file order. A <see cref="ConsumerRulesException"/> when the file cannot be
    /// followed.</summary>
    public static List<string> ConsumerRuleRemovals(string rules) =>
        ConsumerRules.Analyze(rules).Select(r => r.Kind == ConsumerRules.Kind.File ? $"proguard.txt:{r.Line}: {r.Text}" : $"proguard.txt:{r.Line}: {r.Option} ({SdkRefusedReason})").ToList();

    /// <summary>
    /// Copies an .aar to <paramref name="dest"/> with the includes (<c>@file</c> at option position, <c>-include</c>) and
    /// the other options of <see cref="FileOptions"/>, with their arguments, and the options of
    /// <see cref="SdkRefusedGlobalOptions"/> removed from its <c>proguard.txt</c>, token by token: nothing else of a rule
    /// around them goes, and annotations (<c>-keep @A class *</c>, <c>{ @A &lt;fields&gt;; }</c>) stay
    /// (<see cref="ConsumerRules"/>). Returns what was removed (<see cref="ConsumerRuleRemovals"/>). When there is
    /// nothing, nothing is written and the caller uses the original. Entries keep their order, names and time stamps.
    /// A file whose structure cannot be followed is a <see cref="ConsumerRulesException"/>.
    /// </summary>
    public static List<string> StripConsumerRuleFileOptions(string src, string dest)
    {
        var removed = new List<string>();
        if (!src.EndsWith(".aar", StringComparison.OrdinalIgnoreCase)) return removed;
        string? rules = null;
        try
        {
            using var z = ZipFile.OpenRead(src);
            var e = z.GetEntry("proguard.txt");
            if (e == null) return removed;
            using var r = new StreamReader(e.Open());
            rules = r.ReadToEnd();
        }
        catch (InvalidDataException) { return removed; }
        var found = ConsumerRules.Analyze(rules);
        if (found.Count == 0) return removed;
        removed.AddRange(ConsumerRuleRemovals(rules));
        var kept = ConsumerRules.Rewrite(rules, found);
        using (var input = ZipFile.OpenRead(src))
        using (var fs = File.Create(dest))
        using (var output = new ZipArchive(fs, ZipArchiveMode.Create))
            foreach (var e in input.Entries)
            {
                var ne = output.CreateEntry(e.FullName, CompressionLevel.Optimal);
                ne.LastWriteTime = e.LastWriteTime;
                using var w = ne.Open();
                if (e.FullName == "proguard.txt") w.Write(Encoding.UTF8.GetBytes(kept));
                else { using var r = e.Open(); r.CopyTo(w); }
            }
        return removed;
    }

    static readonly XNamespace AndroidNs = "http://schemas.android.com/apk/res/android";

    /// <summary>
    /// What the bundled archives bring into the app besides classes (report.json "bundledContents"): per .aar the
    /// permissions its manifest requests, its components (activities, services, receivers, providers; the SDK's manifest
    /// merger adds them to the app, and a provider runs library code at app start), native libraries (jni/), consumer
    /// R8/ProGuard rule files (proguard.txt of an .aar, META-INF/proguard/ of a jar), the manifest placeholders
    /// (<c>${name}</c>) its manifest uses, and rule options removed. An archive that is not a readable zip or whose
    /// manifest is not well-formed XML is a <see cref="BundledArchiveException"/>, never an empty entry (fail closed).
    /// </summary>
    public static JsonObject BundledContents(List<(string file, string coord)> items, List<string> ruleRemovals)
    {
        var perms = new SortedSet<string>(StringComparer.Ordinal);
        var comps = new SortedSet<string>(StringComparer.Ordinal);
        var natives = new SortedSet<string>(StringComparer.Ordinal);
        var rules = new SortedSet<string>(StringComparer.Ordinal);
        var global = new SortedSet<string>(StringComparer.Ordinal);
        var placeholders = new SortedSet<string>(StringComparer.Ordinal);
        var perModule = new JsonObject();
        foreach (var (file, coord) in items)
        {
            try
            {
                using var z = ZipFile.OpenRead(file);
                var mp = new List<string>(); var mc = new List<string>(); var mn = new List<string>(); var mr = new List<string>();
                var mph = new SortedSet<string>(StringComparer.Ordinal);
                if (z.GetEntry("AndroidManifest.xml") is { } me)
                {
                    XDocument doc;
                    string manifestText;
                    using (var r = new StreamReader(me.Open())) manifestText = r.ReadToEnd();
                    try { doc = XDocument.Parse(manifestText); }
                    catch (System.Xml.XmlException e) { throw new BundledArchiveException(coord, Path.GetFileName(file), ManifestPlaceholders.NotWellFormed(e)); }
                    foreach (var u in ManifestPlaceholders.Scan(doc, manifestText))
                    {
                        placeholders.Add($"{coord}: ${{{u.Name}}} at {u.Location}" + (ManifestPlaceholders.BuiltIn.Contains(u.Name) ? " (built in)" : ""));
                        mph.Add(u.Name);
                    }
                    foreach (var p in doc.Descendants().Where(x => x.Name.LocalName is "uses-permission" or "uses-permission-sdk-23" or "permission"))
                        mp.Add((p.Name.LocalName == "permission" ? "declares " : "") + (p.Attribute(AndroidNs + "name")?.Value ?? "?"));
                    foreach (var c in doc.Descendants().Where(x => x.Name.LocalName is "activity" or "activity-alias" or "service" or "receiver" or "provider"))
                    {
                        var exported = c.Attribute(AndroidNs + "exported")?.Value;
                        var auth = c.Attribute(AndroidNs + "authorities")?.Value;
                        mc.Add($"{c.Name.LocalName} {c.Attribute(AndroidNs + "name")?.Value ?? "?"}" + (exported == "true" ? " (exported)" : "") + (auth != null ? $" (authorities {auth})" : ""));
                    }
                }
                foreach (var e in z.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
                {
                    if (e.FullName.StartsWith("jni/", StringComparison.Ordinal) && e.FullName.EndsWith(".so", StringComparison.Ordinal)) mn.Add(e.FullName);
                    if (e.FullName == "proguard.txt" || (e.FullName.StartsWith("META-INF/proguard/", StringComparison.Ordinal) && e.Length > 0) ||
                        (e.FullName.StartsWith("META-INF/com.android.tools/", StringComparison.Ordinal) && e.FullName.EndsWith(".pro", StringComparison.Ordinal)))
                    {
                        mr.Add(e.FullName);
                        using var r = new StreamReader(e.Open());
                        var text = r.ReadToEnd();
                        // options in comments are not options (the removed ones stay in the bundled copy as comments)
                        var code = string.Join("\n", text.Replace("\r\n", "\n").Split('\n').Select(l => l.Split('#')[0]));
                        foreach (var g in new[] { "-dontobfuscate", "-dontshrink", "-dontoptimize", "-dontpreverify", "-allowaccessmodification", "-repackageclasses", "-flattenpackagehierarchy", "-ignorewarnings" })
                            if (Regex.IsMatch(code, @"(^|\s)" + Regex.Escape(g) + @"(\s|$)", RegexOptions.Multiline)) global.Add($"{coord}: {e.FullName}: {g}");
                    }
                }
                perms.UnionWith(mp); comps.UnionWith(mc); natives.UnionWith(mn.Select(n => $"{coord}: {n}")); rules.UnionWith(mr.Select(n => $"{coord}: {n}"));
                if (mp.Count + mc.Count + mn.Count + mr.Count + mph.Count > 0)
                    perModule[coord] = new JsonObject
                    {
                        ["permissions"] = new JsonArray(mp.Select(x => (JsonNode)x).ToArray()), ["components"] = new JsonArray(mc.Select(x => (JsonNode)x).ToArray()),
                        ["nativeLibraries"] = new JsonArray(mn.Select(x => (JsonNode)x).ToArray()), ["consumerRules"] = new JsonArray(mr.Select(x => (JsonNode)x).ToArray()),
                        ["manifestPlaceholders"] = new JsonArray(mph.Select(x => (JsonNode)x).ToArray()),
                    };
            }
            catch (InvalidDataException e) { throw new BundledArchiveException(coord, Path.GetFileName(file), "it is not a readable zip archive (" + e.Message + ")"); }
        }
        JsonArray A(IEnumerable<string> l) => new(l.Select(x => (JsonNode)x).ToArray());
        return new JsonObject
        {
            ["permissions"] = A(perms), ["components"] = A(comps), ["nativeLibraries"] = A(natives), ["consumerRules"] = A(rules),
            ["consumerRuleGlobalOptions"] = A(global), ["consumerRuleFileOptions"] = A(ruleRemovals), ["manifestPlaceholders"] = A(placeholders), ["modules"] = perModule,
        };
    }

    public const string ProcessorService = "META-INF/services/javax.annotation.processing.Processor";

    /// <summary>
    /// Copies a .jar or .aar to <paramref name="dest"/> without annotation processor registrations (also inside an .aar's
    /// classes.jar and libs/*.jar), so that the app build's javac (the SDK's, which passes no -proc:none) cannot discover a
    /// processor in it. Entries keep their order, names and time stamps; only the registration files are left out. Returns
    /// the removed entries; when there are none, nothing is written and the caller uses the original file.
    /// </summary>
    public static List<string> StripProcessorServices(string src, string dest)
    {
        var removed = ProcessorServices(src);
        if (removed.Count == 0) return removed;
        using (var input = ZipFile.OpenRead(src))
        using (var fs = File.Create(dest))
        using (var output = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (var e in input.Entries)
            {
                if (e.FullName == ProcessorService) continue;
                var ne = output.CreateEntry(e.FullName, CompressionLevel.Optimal);
                ne.LastWriteTime = e.LastWriteTime;
                using var w = ne.Open();
                using var r = e.Open();
                if (e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                {
                    using var ms = new MemoryStream();
                    r.CopyTo(ms);
                    ms.Position = 0;
                    using var inner = new ZipArchive(ms, ZipArchiveMode.Read, true);
                    if (inner.Entries.Any(x => x.FullName == ProcessorService))
                    {
                        using var outMs = new MemoryStream();
                        using (var innerOut = new ZipArchive(outMs, ZipArchiveMode.Create, true))
                            foreach (var ie in inner.Entries.Where(x => x.FullName != ProcessorService))
                            {
                                var ne2 = innerOut.CreateEntry(ie.FullName, CompressionLevel.Optimal);
                                ne2.LastWriteTime = ie.LastWriteTime;
                                using var w2 = ne2.Open();
                                using var r2 = ie.Open();
                                r2.CopyTo(w2);
                            }
                        outMs.Position = 0;
                        outMs.CopyTo(w);
                    }
                    else { ms.Position = 0; ms.CopyTo(w); }
                }
                else r.CopyTo(w);
            }
        }
        return removed;
    }

    /// <summary>Jar entries that register an annotation processor (javac before JDK 23 runs those found on the class path
    /// unless -proc:none is given).</summary>
    public static List<string> ProcessorServices(string archive)
    {
        var found = new List<string>();
        try
        {
            using var z = ZipFile.OpenRead(archive);
            foreach (var e in z.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                if (e.FullName == "META-INF/services/javax.annotation.processing.Processor")
                    found.Add(e.FullName);
                else if (e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                {
                    using var ms = new MemoryStream();
                    using (var s = e.Open()) s.CopyTo(ms);
                    ms.Position = 0;
                    using var inner = new ZipArchive(ms, ZipArchiveMode.Read);
                    if (inner.Entries.Any(x => x.FullName == "META-INF/services/javax.annotation.processing.Processor"))
                        found.Add(e.FullName + "!/META-INF/services/javax.annotation.processing.Processor");
                }
            }
        }
        catch (InvalidDataException) { }
        return found;
    }
}
