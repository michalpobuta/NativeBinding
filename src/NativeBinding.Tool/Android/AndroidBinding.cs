using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NativeBinding.Tool.Build;

namespace NativeBinding.Tool.Android;

public sealed class AndroidBindingOptions
{
    public required AndroidPlan Plan;
    public required IMavenSource Source;
    public required string OutDir;          // binding project, logs, report.json
    public required string PackagesDir;     // NuGet packages folder for the nested restore (the app's)
    public string TargetFramework = Platform.DotnetSdk.DefaultTargetFramework("android");
    public string MinSdk = "24";
    public string Dotnet = AndroidHost.DefaultDotnet();
    public string? SdkVersion;              // pinned with a global.json next to the generated project
    public int FallbackRounds = 25;
    /// <summary>Facade shapes to generate: "companion", "suspend", "flow", "defaults" (NativeBindingAndroidFacades). A shape the
    /// installed binder handles itself can be switched off, and its members are then reported as bound by the binder.</summary>
    public IReadOnlySet<string> Facades = new HashSet<string> { "companion", "suspend", "flow", "defaults" };
    public TextWriter Log = Console.Out;
    /// <summary>JDK whose javac compiles the facades (the SDK's $(JavaSdkDirectory)); null: JAVA_HOME.</summary>
    public string? JavaHome;
    /// <summary>android.jar of the target platform (the SDK's $(JavaPlatformJarPath)); null: looked up in ANDROID_HOME.</summary>
    public string? PlatformJar;
    /// <summary>The app's NuGet configuration file for the nested restore (RestoreConfigFile); null: NuGet's own lookup
    /// from the binding project's directory.</summary>
    public string? NuGetConfig;
    /// <summary>`JavaAdditions`: the developer's Java sources, compiled by nbtool (javac -proc:none) against the closure and
    /// bound in this binding project (docs/design-notes.md, "User additions"). Null: none.</summary>
    public Integration.AdditionsSource? Additions;
}

/// <summary>
/// Generates and builds the binding project of one declaration with Microsoft's binder (class-parse, generator, csc):
/// bundled artifacts as <c>AndroidLibrary</c>, Microsoft packages as <c>PackageReference</c>, the facades as a jar that
/// nbtool compiles with javac <c>-proc:none</c> (no annotation processor of a downloaded jar can run) and that is bound like
/// the library (<c>AndroidLibrary Bind="true"</c>), and a <c>Metadata.xml</c> written by
/// the deterministic compile fallback. Writes report.json with one entry per public member of the declared modules.
/// </summary>
public sealed partial class AndroidBinding(AndroidBindingOptions o)
{
    public sealed record Removal(string XPath, string Error, int Round);
    public sealed record Repair(string XPath, string Attribute, string Value, string Error, int Round);

    readonly List<Removal> removals = new();
    readonly List<Repair> repairs = new();
    readonly HashSet<string> facadeSkips = new(StringComparer.Ordinal);
    readonly List<string> facadeDrops = new();
    readonly List<string> processorRemovals = new();
    readonly List<string> consumerRuleRemovals = new();
    JsonObject? bundledContents;
    string Id => o.Plan.Declaration.Id;
    string Proj => Path.Combine(o.OutDir, "binding");
    string Obj => Path.Combine(Proj, "obj", "Debug", o.TargetFramework);

    void Say(string s) { o.Log.WriteLine(s); o.Log.Flush(); }

    /// <summary>0 on success (bin/…/Id.Binding.dll + .aar exist); the report is written either way.</summary>
    public int Run()
    {
        Directory.CreateDirectory(o.OutDir);
        var logs = Path.Combine(o.OutDir, "logs");
        Directory.CreateDirectory(logs);
        // artifacts: verified copies inside the project (PlanFiles: the SHA-256 the plan and the lock file record, compared
        // on the copy that is used), referenced by relative paths, so that nothing of the work directory's location
        // reaches the outputs
        var repos = o.Plan.Declaration.Repositories.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var items = new List<(string file, string coord, bool bind, bool measured)>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var inputs = Path.Combine(Proj, "inputs");
        if (Directory.Exists(inputs)) Directory.Delete(inputs, true);
        foreach (var m in o.Plan.Bundled)
        {
            if (m.Repo == null || !repos.ContainsKey(m.Repo)) throw new InvalidOperationException($"{m.Coordinate}: unknown repository {m.Repo}");
            foreach (var f in m.Files.Where(AndroidPlan.IsArchive))
            {
                var dest = Path.Combine(inputs, $"{items.Count:D4}-{f}");
                items.Add((PlanFiles.CopyVerified(o.Plan, o.Source, m, f, dest), m.Coordinate, m.Bind, IsMeasured(m)));
                names[dest] = f;
            }
        }
        // annotation processor registrations are removed from the bundled copies: the app build's javac (the SDK's, without
        // -proc:none) would otherwise run a processor of a downloaded jar on the developer's machine (measured with the
        // fixture dev.nbexp.fixture:procbait: the processor ran in an app build before this rule)
        var stripped = Path.Combine(Proj, "bundled");
        if (Directory.Exists(stripped)) Directory.Delete(stripped, true);
        for (int i = 0; i < items.Count; i++)
        {
            var dest = Path.Combine(stripped, $"{i:D4}-{Path.GetFileName(items[i].file)}");
            Directory.CreateDirectory(stripped);
            var removed = AndroidHost.StripProcessorServices(items[i].file, dest);
            if (removed.Count > 0)
            {
                processorRemovals.AddRange(removed.Select(r => $"{items[i].coord}: {r}"));
                Say($"NativeBinding: {Id}: {items[i].coord}: annotation processor registration removed from the bundled copy ({string.Join(", ", removed)})");
                names[dest] = names[items[i].file];
                items[i] = (dest, items[i].coord, items[i].bind, items[i].measured);
            }
            else if (File.Exists(dest)) File.Delete(dest);
            // consumer R8/ProGuard rules of a bundled .aar reach the app's R8 (the SDK passes an .aar's proguard.txt
            // as ProguardConfiguration): options that read or write files are removed from the bundled copy, and so are
            // -dontobfuscate and -dontoptimize, for which the .NET 11 SDK skips the whole file with its keep rules (XA4322)
            var dest2 = Path.Combine(stripped, $"{i:D4}-r8-{names[items[i].file]}");
            var ruleRemovals = AndroidHost.StripConsumerRuleFileOptions(items[i].file, dest2);
            if (ruleRemovals.Count > 0)
            {
                consumerRuleRemovals.AddRange(ruleRemovals.Select(r => $"{items[i].coord}: {r}"));
                Say($"NativeBinding: {Id}: {items[i].coord}: R8/ProGuard options removed from the bundled copy's proguard.txt (options that read or write files, and global options for which the SDK would skip the whole file): {string.Join(" | ", ruleRemovals)}");
                names[dest2] = names[items[i].file];
                items[i] = (dest2, items[i].coord, items[i].bind, items[i].measured);
            }
        }
        // the bundled .aar files go next to the binding assembly: the app build takes every *.aar beside a referenced
        // assembly as an Android library (classes, resources, manifest; Microsoft.Android.Sdk.AndroidLibraries.targets
        // _ResolveAars), while the binding's own sidecar .aar carries only jars (measured: an .aar bound with
        // AndroidLibrary is not in it)
        var aarOut = Path.Combine(o.OutDir, "aars");
        if (Directory.Exists(aarOut)) Directory.Delete(aarOut, true);
        for (int i = 0; i < items.Count; i++)
            if (items[i].file.EndsWith(".aar", StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(aarOut);
                File.Copy(items[i].file, Path.Combine(aarOut, $"{Id}.Binding.{i:D3}-{names[items[i].file]}"));
            }
        bundledContents = AndroidHost.BundledContents(items.Select(x => (x.file, x.coord)).ToList(), consumerRuleRemovals);
        var measuredFiles = items.Where(i => i.measured).Select(i => i.file).ToList();
        var census = ApiCensus.Run(measuredFiles);
        File.WriteAllText(Path.Combine(o.OutDir, "census.json"), AndroidPlan.Text(census));

        // coroutine facades: the helper is added when there is something to wrap and the Kotlin runtime is in the closure
        bool Has(string ga) => o.Plan.Modules.Any(m => m.Coordinate.StartsWith(ga + ":", StringComparison.Ordinal));
        hasStdlib = Has("org.jetbrains.kotlin:kotlin-stdlib");
        hasKotlinx = Has("org.jetbrains.kotlinx:kotlinx-coroutines-core") || Has("org.jetbrains.kotlinx:kotlinx-coroutines-core-jvm");
        foreach (var c in census["classes"]!.AsArray())
            foreach (var m in c!["members"]!.AsArray())
            {
                var tags = m!["tags"]!.AsArray().Select(t => t!.ToString()).ToHashSet();
                if (m["disposition"]?.ToString() == "excluded") continue;
                if (tags.Contains("suspend")) suspendMembers[c["jvm"] + "#" + m["jvm"]] = m["kotlinReturn"]?.ToString();
                if (tags.Contains("flow")) anyFlow = true;
            }
        // public @JvmSynthetic members are reached through SyntheticFacade (part of the companion facade shape: a Java
        // facade compiled by nbtool); a suspend one also gets an XAsync wrapper
        foreach (var c in census["classes"]!.AsArray())
            foreach (var m in c!["members"]!.AsArray())
                if (m!["disposition"]?.ToString() != "excluded" && m["tags"]!.AsArray().Any(t => t!.ToString() == "jvm-synthetic") && m["tags"]!.AsArray().Any(t => t!.ToString() == "suspend"))
                    syntheticSuspend[c["jvm"] + "#" + m["jvm"]] = m["kotlinReturn"]?.ToString();
        useSuspend = o.Facades.Contains("suspend") && hasStdlib && (suspendMembers.Count - syntheticSuspend.Count > 0 || (o.Facades.Contains("companion") && syntheticSuspend.Count > 0));
        useFlow = o.Facades.Contains("flow") && hasKotlinx && anyFlow;

        // JavaAdditions: compiled once, before the binder runs; a javac error or a class name that exists already stops the
        // generation (NB2021, NB2022). The developer's code is never handed to the compile fallback.
        if (o.Additions != null)
        {
            var failure = PrepareAdditions(items, census, Path.Combine(logs, "javac-additions.log"));
            if (failure != null)
            {
                File.WriteAllText(Path.Combine(o.OutDir, "report.json"), Report.ToText(new JsonObject
                {
                    ["id"] = Id, ["platform"] = "android", ["declaration"] = o.Plan.Declaration.Coordinate, ["mode"] = o.Plan.Mode,
                    ["status"] = failure, ["additions"] = additionsInfo!.DeepClone(),
                }));
                return 1;
            }
        }

        string status = "failed";
        var rounds = new List<JsonObject>();
        string? lastLog = null;
        List<CompanionFacade.Result> facades = new();
        for (int round = 0; round <= o.FallbackRounds; round++)
        {
            facades = o.Facades.Contains("companion") ? CompanionFacade.Generate(census, facadeSkips).Concat(SyntheticFacade.Generate(census, facadeSkips)).ToList() : new List<CompanionFacade.Result>();
            WriteProject(items, facades);
            lastLog = Path.Combine(logs, $"binding-{round}.log");
            if (JavaSources(facades).Count > 0)
            {
                var jerr = CompileFacadeJar(facades, Path.Combine(logs, $"javac-{round}.log"));
                if (jerr.Count > 0)
                {
                    rounds.Add(new JsonObject { ["round"] = round, ["exit"] = 1, ["errors"] = jerr.Count, ["step"] = "javac" });
                    Say($"NativeBinding: {Id}: facade javac {round}: {jerr.Count} errors");
                    if (round == o.FallbackRounds || !Fallback(jerr, round, facades)) { status = "compile-error"; rounds[^1]["firstErrors"] = Arr(jerr.Take(10).Select(Strip)); break; }
                    continue;
                }
            }
            var r = ProcessRunner.Run(o.Dotnet, new[] { "build", Path.Combine(Proj, Id + ".Binding.csproj"), "-nologo", "-v:n", "-clp:NoSummary", "-p:Configuration=Debug" }.Concat(RestoreConfigArgs()).ToArray(),
                Proj, TimeSpan.FromMinutes(60), new Dictionary<string, string> { ["LANG"] = "en_US.UTF-8", ["LC_ALL"] = "en_US.UTF-8" }, lastLog);
            var errors = r.Output.Split('\n').Where(l => Regex.IsMatch(l, @"\berror [A-Z]+[A-Z0-9]*\d+:")).Select(l => l.Trim()).Distinct().OrderBy(l => l, StringComparer.Ordinal).ToList();
            rounds.Add(new JsonObject { ["round"] = round, ["exit"] = r.ExitCode, ["errors"] = errors.Count });
            Say($"NativeBinding: {Id}: binding build {round}: exit {r.ExitCode}, {errors.Count} errors");
            if (r.ExitCode == 0)
            {
                // an interface whose C# form lacks one of its abstract Java methods (its signature used a type that was
                // removed) compiles here but fails in the app: the SDK generates a Java class for the binder's listener
                // implementor that must implement every Java method (measured on Intercom: javac "…
                // AsyncPagedListDiffer_PagedListListenerImplementor is not abstract and does not override abstract method
                // onCurrentListChanged(PagedList,PagedList)" after PagedList was removed). Such interfaces are removed.
                var incomplete = IncompleteInterfaces(Path.Combine(Obj, "api.xml"), Path.Combine(Obj, "generated", "src"))
                    .Where(x => !removals.Any(rm => rm.XPath == x.xpath)).ToList();
                if (incomplete.Count > 0 && round < o.FallbackRounds)
                {
                    foreach (var (xp, why) in incomplete) removals.Add(new Removal(xp, why, round));
                    rounds[^1]["incompleteInterfaces"] = incomplete.Count;
                    Say($"NativeBinding: {Id}: {incomplete.Count} interfaces lack an abstract method in C#; removed");
                    continue;
                }
                // the Async wrappers are written once the generated code exists (they name its types and methods)
                // shortened forms of Kotlin default arguments (AndroidBinding.Defaults.cs), from the generated code
                var again = DefaultsStep(census);
                if ((useSuspend || facades.Any(f => f.Methods.Any(x => x.FacadeDescriptor != null))) && !wrappersWritten)
                {
                    var src = Path.Combine(Obj, "generated", "src");
                    var (sm, redirects) = Redirects(facades);
                    var types = new Dictionary<string, CoroutineFacade.BoundType>(StringComparer.Ordinal);
                    foreach (var (jni, t) in RegisterDump.Types(CompileReferences(lastLog)))
                        types[jni] = new CoroutineFacade.BoundType(t.fullName, t.kind, false);
                    foreach (var (jni, t) in CoroutineFacade.GeneratedTypes(src)) types[jni] = t;
                    wrappers = CoroutineFacade.Wrappers(Id, CoroutineFacade.GeneratedMembers(src), useSuspend ? sm : new Dictionary<string, string?>(), wrapperSkips, types, redirects);
                    wrappersWritten = true;
                    if (wrappers.Count > 0) { WriteWrappers(); continue; }
                }
                if (again) continue;
                status = "compiled"; break;
            }
            if (round == o.FallbackRounds) { status = "compile-error"; rounds[^1]["firstErrors"] = Arr(errors.Take(10).Select(Strip)); break; }
            if (!Fallback(errors, round, facades)) { status = "compile-error"; rounds[^1]["firstErrors"] = Arr(errors.Take(10).Select(Strip)); break; }
        }
        var report = BuildReport(additionsCensus != null ? WithAdditions(census, additionsCensus) : census, facades, status, rounds, lastLog);
        File.WriteAllText(Path.Combine(o.OutDir, "report.json"), Report.ToText(report));
        return status == "compiled" ? 0 : 1;
    }

    bool hasStdlib, hasKotlinx, anyFlow, useSuspend, useFlow, wrappersWritten, helperDropped;
    readonly Dictionary<string, string?> suspendMembers = new(StringComparer.Ordinal);
    readonly Dictionary<string, string?> syntheticSuspend = new(StringComparer.Ordinal);

    /// <summary>The suspend members by generated key (the census members, plus the synthetic facade's methods standing for
    /// @JvmSynthetic suspend members) and the redirects from facade methods to the members they call.</summary>
    (Dictionary<string, string?>, Dictionary<string, CoroutineFacade.Redirect>) Redirects(List<CompanionFacade.Result> facades)
    {
        var sm = new Dictionary<string, string?>(suspendMembers, StringComparer.Ordinal);
        var rd = new Dictionary<string, CoroutineFacade.Redirect>(StringComparer.Ordinal);
        foreach (var m in facades.SelectMany(f => f.Methods).Where(m => m.FacadeDescriptor != null))
        {
            var orig = m.CompanionJvm + "#" + m.Name + m.Descriptor;
            var fkey = m.FacadeJni + "#" + m.Name + m.FacadeDescriptor;
            var susp = syntheticSuspend.TryGetValue(orig, out var kret);
            if (susp) sm[fkey] = kret;
            rd[fkey] = new CoroutineFacade.Redirect(orig, m.CompanionJvm, m.FacadeDescriptor != m.Descriptor, susp);
        }
        return (sm, rd);
    }

    /// <summary>The assemblies csc referenced when it compiled the binding (its command line in the build log at -v:n),
    /// for the C# types of typed Task results; empty when the log has none.</summary>
    internal static List<string> CompileReferences(string? log)
    {
        var res = new SortedSet<string>(StringComparer.Ordinal);
        if (log == null || !File.Exists(log)) return res.ToList();
        foreach (var line in File.ReadLines(log))
        {
            if (!line.Contains("/reference:", StringComparison.Ordinal)) continue;
            foreach (Match m in Regex.Matches(line, @"/reference:(?:""(?<p>[^""]+)""|(?<p>\S+))"))
                if (m.Groups["p"].Value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) res.Add(m.Groups["p"].Value);
        }
        return res.ToList();
    }
    readonly HashSet<string> wrapperSkips = new(StringComparer.Ordinal);
    readonly List<string> wrapperDrops = new();
    List<CoroutineFacade.Wrapper> wrappers = new();
    List<(int start, int end, string key)> wrapperLines = new();

    /// <summary>Additions/NBAsync.g.cs: one block per wrapper; the line ranges map a C# error back to its wrapper.</summary>
    void WriteWrappers()
    {
        var sb = new StringBuilder("// Generated by NativeBinding. Do not edit.\n#nullable enable\n");
        wrapperLines.Clear();
        foreach (var w in wrappers.Where(w => !wrapperSkips.Contains(w.Key)))
        {
            var start = sb.ToString().Count(c => c == '\n') + 1;
            sb.Append(w.Text);
            wrapperLines.Add((start, sb.ToString().Count(c => c == '\n'), w.Key));
        }
        Directory.CreateDirectory(Path.Combine(Proj, "Additions"));
        File.WriteAllText(Path.Combine(Proj, "Additions", "NBAsync.g.cs"), sb.ToString());
    }

    bool IsMeasured(PlanModule m) => m.Kind == "declared" ||
        (o.Plan.DeclaredGroups.Count > 0 ? o.Plan.DeclaredGroups : new List<string> { o.Plan.Declaration.Group }).Any(g => m.Coordinate.StartsWith(g + ":", StringComparison.Ordinal));

    static JsonArray Arr(IEnumerable<string> s) => new(s.Select(x => (JsonNode)x).ToArray());

    /// <summary>Error lines without the project path suffix and with paths below the work directory shortened (either
    /// separator).</summary>
    string Strip(string e) => Regex.Replace(e, @" \[[^\]]*\]$", "").Replace(Proj + Path.DirectorySeparatorChar, "").Replace(Proj.Replace('\\', '/') + "/", "");

    /// <summary>-p:RestoreConfigFile=… when the app's NuGet configuration is known (the nested restore then uses the
    /// app's sources, mappings and clears, not those found above the cache directory).</summary>
    IEnumerable<string> RestoreConfigArgs() => string.IsNullOrEmpty(o.NuGetConfig) ? Array.Empty<string>() : new[] { "-p:RestoreConfigFile=" + o.NuGetConfig };

    internal void WriteProject(List<(string file, string coord, bool bind, bool measured)> items, List<CompanionFacade.Result> facades)
    {
        Directory.CreateDirectory(Path.Combine(Proj, "Transforms"));
        File.WriteAllText(Path.Combine(Proj, "Directory.Build.props"), "<Project/>\n");
        File.WriteAllText(Path.Combine(Proj, "Directory.Build.targets"), "<Project/>\n");
        if (o.SdkVersion != null)
            File.WriteAllText(Path.Combine(Proj, "global.json"), $"{{\n  \"sdk\": {{ \"version\": \"{o.SdkVersion}\", \"rollForward\": \"disable\" }}\n}}\n");
        var sb = new StringBuilder();
        sb.Append("<Project Sdk=\"Microsoft.NET.Sdk\">\n  <!-- Generated by NativeBinding from ").Append(Esc(o.Plan.Declaration.Coordinate)).Append(". -->\n");
        sb.Append("  <PropertyGroup>\n");
        sb.Append($"    <TargetFramework>{o.TargetFramework}</TargetFramework>\n");
        sb.Append($"    <SupportedOSPlatformVersion>{o.MinSdk}</SupportedOSPlatformVersion>\n");
        sb.Append($"    <AssemblyName>{Id}.Binding</AssemblyName>\n    <RootNamespace>{Id}Binding</RootNamespace>\n");
        sb.Append("    <Nullable>enable</Nullable>\n    <Deterministic>true</Deterministic>\n    <GenerateDocumentationFile>false</GenerateDocumentationFile>\n");
        // no PDB and no debug directory: the assembly then names no path of the machine it was built on (measured: the
        // PDB path with the user name and the process id was in every binding assembly); source paths mapped as well
        sb.Append("    <DebugType>none</DebugType>\n    <DebugSymbols>false</DebugSymbols>\n    <PathMap>$(MSBuildProjectDirectory)=/_/</PathMap>\n");
        // nothing of the repository the cache directory happens to be in: the SDK asks git for the commit and appends it
        // to the informational version (measured on the iOS side: the same declaration gave other bytes after a commit);
        // an environment variable SourceRevisionId would do the same
        sb.Append("    <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>\n    <SourceRevisionId></SourceRevisionId>\n");
        sb.Append("    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>\n");
        sb.Append("    <NoWarn>$(NoWarn);CS0618;CS0612;CS0108;CS0114;CS0109;CS8600;CS8601;CS8602;CS8603;CS8604;CS8605;CS8618;CS8625;CS8765;CS8767</NoWarn>\n");
        sb.Append($"    <RestorePackagesPath>{Esc(o.PackagesDir)}</RestorePackagesPath>\n");
        // no globbing of **/*.java (AndroidJavaSource, compiled by the SDK's javac without -proc:none) or **/*.jar, **/*.aar:
        // every Java input is listed below
        sb.Append("    <EnableDefaultAndroidItems>false</EnableDefaultAndroidItems>\n");
        sb.Append("  </PropertyGroup>\n  <ItemGroup>\n");
        sb.Append("    <TransformFile Include=\"Transforms/Metadata.xml\" />\n");
        foreach (var it in items)
            sb.Append($"    <AndroidLibrary Include=\"{Esc(RelToProject(it.file))}\" Bind=\"{(it.bind ? "true" : "false")}\" />\n");
        foreach (var (id, ver) in o.Plan.PackageReferences)
            sb.Append($"    <PackageReference Include=\"{Esc(id)}\" Version=\"{Esc(ver)}\" />\n");
        // the facades are not AndroidJavaSource: the SDK's javac (36.1.53) passes no -proc:none, so an annotation processor
        // registered in a jar of the class path would run; nbtool compiles them itself (CompileFacadeJar)
        if (JavaSources(facades).Count > 0)
            sb.Append($"    <AndroidLibrary Include=\"{FacadeJarName}\" Bind=\"true\" />\n");
        // JavaAdditions: the developer's classes, compiled by nbtool (PrepareAdditions), bound like the library
        if (o.Additions != null)
            sb.Append($"    <AndroidLibrary Include=\"{AdditionsJarName}\" Bind=\"true\" />\n");
        // R8 consumer rules for the members the synthetic facade calls by name: packed into the binding's sidecar .aar
        // (Microsoft.Android.Sdk.AndroidLibraries.targets _CreateAar) as proguard.txt, which the app's R8 reads
        var keep = SyntheticFacade.KeepRules(facades) + DefaultsKeepRules();
        var keepPath = Path.Combine(Proj, "facadejar", Id + ".facade.pro");
        if (File.Exists(keepPath)) File.Delete(keepPath);
        if (keep.Length > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(keepPath)!);
            File.WriteAllText(keepPath, keep);
            sb.Append($"    <ProguardConfiguration Include=\"facadejar/{Id}.facade.pro\" />\n");
        }
        var helperPath = HelperPath;
        sb.Append("  </ItemGroup>\n");
        bindItems = items;
        sb.Append("</Project>\n");
        File.WriteAllText(Path.Combine(Proj, Id + ".Binding.csproj"), sb.ToString());
        var fdir = Path.Combine(Proj, "facade");
        if (Directory.Exists(fdir)) Directory.Delete(fdir, true);
        foreach (var f in facades)
        {
            var path = Path.Combine(fdir, f.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, f.Source);
        }
        var additions = Path.Combine(Proj, "Additions");
        if (!wrappersWritten && Directory.Exists(additions)) Directory.Delete(additions, true);
        if ((useSuspend || useFlow) && !helperDropped)
        {
            var hp = Path.Combine(Proj, helperPath);
            Directory.CreateDirectory(Path.GetDirectoryName(hp)!);
            File.WriteAllText(hp, CoroutineFacade.JavaHelper(Id, hasKotlinx));
            Directory.CreateDirectory(additions);
            File.WriteAllText(Path.Combine(additions, "NBCoroutines.cs"), CoroutineFacade.CSharpRuntime(Id, hasKotlinx, hasKotlinx && useFlow));
        }
        if (wrappersWritten && wrappers.Count > 0) WriteWrappers();
        if (defaultsWritten) WriteDefaults();
        var md = new StringBuilder("<metadata>\n");
        foreach (var rp in repairs) md.Append($"  <attr path=\"{Esc(rp.XPath)}\" name=\"{rp.Attribute}\">{Esc(rp.Value)}</attr>\n");
        foreach (var rm in removals) md.Append($"  <remove-node path=\"{Esc(rm.XPath)}\" />\n");
        md.Append("</metadata>\n");
        File.WriteAllText(Path.Combine(Proj, "Transforms", "Metadata.xml"), md.ToString());
    }

    // the file name is unique per binding: the SDK names the jars in an app's binding sidecars by a hash of the file name,
    // and two bindings with "nbfacade.jar" failed with XA1014 (identical file names, different contents)
    string FacadeJarName => $"facadejar/{Id}.facade.jar";

    /// <summary>A path inside the project as a relative path with '/', else the path as it is.</summary>
    string RelToProject(string file)
    {
        var rel = Path.GetRelativePath(Proj, file);
        return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? file : rel.Replace('\\', '/');
    }
    string HelperPath => "facade/" + CoroutineFacade.JavaPackage(Id).Replace('.', '/') + "/NBCoroutines.java";
    List<(string file, string coord, bool bind, bool measured)> bindItems = new();
    bool restored;

    /// <summary>The Java sources of this round (companion facades and the coroutine helper), relative to the project.</summary>
    List<string> JavaSources(List<CompanionFacade.Result> facades)
    {
        var l = facades.Select(f => "facade/" + f.FileName).ToList();
        if ((useSuspend || useFlow) && !helperDropped) l.Add(HelperPath);
        return l.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Compiles the facade sources with javac and <c>-proc:none</c> into <see cref="FacadeJarName"/> (entries sorted, fixed
    /// timestamps). The class path is what the binder binds against: the bundled jars and the classes.jar (and libs/*.jar)
    /// inside bundled .aar files, the jars and .aar files of the restored packages (project.assets.json of the binding
    /// project), and android.jar as boot class path. Returns javac's errors in the "file(line,col): javac error JAVAC0001: …"
    /// form the compile fallback reads; empty on success.
    /// </summary>
    List<string> CompileFacadeJar(List<CompanionFacade.Result> facades, string log)
    {
        EnsureRestored(log);
        var work = Path.Combine(Proj, "obj", "nbfacade");
        if (Directory.Exists(work)) Directory.Delete(work, true);
        var classes = Path.Combine(work, "classes");
        var cpDir = Path.Combine(work, "cp");
        Directory.CreateDirectory(classes);
        Directory.CreateDirectory(cpDir);
        var cp = ClassPath(cpDir);
        var (javac, platformJar) = JavacAndPlatform();
        var args = new List<string> { "-proc:none", "-implicit:none", "-nowarn", "-Xlint:-options", "-encoding", "UTF-8", "-source", "1.8", "-target", "1.8", "-g",
            "-bootclasspath", platformJar, "-d", classes, "-cp", string.Join(Path.PathSeparator, cp) };
        args.AddRange(JavaSources(facades).Select(f => Path.Combine(Proj, f)));
        var rsp = Path.Combine(work, "javac.rsp");
        File.WriteAllLines(rsp, args.Select(AndroidHost.QuoteForArgFile));
        var r = ProcessRunner.Run(javac, AndroidHost.JavacCommandLine(rsp), Proj, TimeSpan.FromMinutes(10), new Dictionary<string, string> { ["LANG"] = "en_US.UTF-8", ["LC_ALL"] = "en_US.UTF-8" }, log);
        File.AppendAllText(log, "\nNativeBinding javac arguments:\n" + string.Join("\n", args.Take(16)) + "\n");
        if (r.ExitCode != 0)
        {
            var errs = AndroidHost.JavacErrors(r.Output);
            return errs.Count > 0 ? errs : new List<string> { $"facade/javac.log(1,1): javac error JAVAC0002: javac exited with {r.ExitCode} (log {log})" };
        }
        var jar = Path.Combine(Proj, FacadeJarName);
        Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
        AndroidHost.WriteDeterministicJar(classes, jar);
        return new List<string>();
    }

    /// <summary>The binding project restored once (the class path of nbtool's javac steps needs the restored packages).</summary>
    void EnsureRestored(string log)
    {
        if (restored) return;
        var rr = ProcessRunner.Run(o.Dotnet, new[] { "restore", Path.Combine(Proj, Id + ".Binding.csproj"), "-nologo", "-v:q" }.Concat(RestoreConfigArgs()).ToArray(), Proj, TimeSpan.FromMinutes(30), null, log + ".restore");
        if (rr.ExitCode != 0) throw new InvalidOperationException($"restore of the binding project failed (log {log}.restore)");
        restored = true;
    }

    /// <summary>javac's class path for nbtool's own compile steps (facades and JavaAdditions): the bundled jars, the
    /// classes.jar and libs/*.jar of the bundled .aar files (extracted into <paramref name="cpDir"/>), and the archives of
    /// the restored packages, in a fixed order.</summary>
    List<string> ClassPath(string cpDir)
    {
        var cp = new List<string>();
        int n = 0;
        void AddArchive(string f)
        {
            if (f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) { cp.Add(f); return; }
            using var z = System.IO.Compression.ZipFile.OpenRead(f);
            foreach (var e in z.Entries.Where(e => e.FullName == "classes.jar" || (e.FullName.StartsWith("libs/", StringComparison.Ordinal) && e.FullName.EndsWith(".jar", StringComparison.Ordinal))).OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                var dest = Path.Combine(cpDir, $"{n++:D4}-{Path.GetFileName(e.FullName)}");
                e.ExtractToFile(dest);
                cp.Add(dest);
            }
        }
        foreach (var it in bindItems) AddArchive(it.file);
        foreach (var f in PackageArchives(Path.Combine(Proj, "obj", "project.assets.json"))) AddArchive(f);
        return cp;
    }

    (string javac, string platformJar) JavacAndPlatform()
    {
        var javac = AndroidHost.Javac(o.JavaHome ?? Environment.GetEnvironmentVariable("JAVA_HOME"));
        var platformJar = o.PlatformJar ?? AndroidHost.PlatformJar(Environment.GetEnvironmentVariable("ANDROID_HOME") ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"));
        if (javac == null) throw new InvalidOperationException("no JDK found for the facades (set JavaSdkDirectory or JAVA_HOME)");
        if (platformJar == null) throw new InvalidOperationException("no android.jar found for the facades (set AndroidSdkDirectory or ANDROID_HOME)");
        return (javac, platformJar);
    }

    /// <summary>The .jar and .aar files of the packages restored for the binding project (folders of their compile assets,
    /// and the packages' jar/ and aar/ folders), in a fixed order.</summary>
    internal static List<string> PackageArchives(string assetsJson)
    {
        var res = new SortedSet<string>(StringComparer.Ordinal);
        if (!File.Exists(assetsJson)) return res.ToList();
        var doc = JsonNode.Parse(File.ReadAllText(assetsJson))!.AsObject();
        var folders = doc["packageFolders"]?.AsObject().Select(kv => kv.Key).ToList() ?? new List<string>();
        foreach (var (name, lib) in doc["libraries"]?.AsObject() ?? new JsonObject())
        {
            if (lib?["type"]?.ToString() != "package" || lib["path"] == null) continue;
            var root = folders.Select(f => Path.Combine(f, lib["path"]!.ToString())).FirstOrDefault(Directory.Exists);
            if (root == null) continue;
            foreach (var f in (lib["files"] as JsonArray ?? new JsonArray()).Select(x => x!.ToString()))
            {
                var ok = f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".aar", StringComparison.OrdinalIgnoreCase);
                // lib/<tfm>/ sidecars: only for the target's framework family (net*-android*)
                if (ok && (f.StartsWith("jar/", StringComparison.Ordinal) || f.StartsWith("aar/", StringComparison.Ordinal) ||
                           (f.StartsWith("lib/", StringComparison.Ordinal) && f.Contains("-android", StringComparison.Ordinal))))
                    res.Add(Path.GetFullPath(Path.Combine(root, f.Replace('/', Path.DirectorySeparatorChar))));
            }
        }
        // one sidecar per package: lib/ of several frameworks would put the same classes twice on the class path; javac
        // takes the first, and the order is fixed, so this is deterministic either way
        return res.ToList();
    }

    static string Esc(string s) => WebUtility.HtmlEncode(s);

    static readonly Regex ErrRx = new(@"^\s*(?:\d+>)?(?<file>[^\s(][^(]*?)\((?<line>\d+),(?<col>\d+)\): (?:javac )?error (?<code>[A-Z]+[A-Z0-9]*\d+): (?<msg>.*?)(?: \[[^\]]*\])?$");
    static readonly Regex XPathRx = new(@"// Metadata\.xml XPath (?<kind>\w+) reference: path=""(?<p>[^""]+)""");

    /// <summary>
    /// One round of the compile fallback. Repairs first (deterministic rules for errors the measurement found frequent):
    /// a member whose return type does not match the interface member it implements (CS0738 "does not have the matching
    /// return type of 'R'": Parcelable Creators of Kotlin @Parcelize classes) gets <c>managedReturn</c>; a namespace that
    /// clashes with a type of the same name (CS0101, Auth0's <c>com.auth0.android.Auth0</c>) gets the managed name
    /// <c>&lt;Name&gt;Package</c>. Everything else is removed: the member (or, when that member was removed in an earlier round
    /// and the error stays, its type) above the error. A javac error in the companion facade drops that facade method.
    /// Returns false when nothing could be done (an error outside generated code).
    /// </summary>
    /// <summary>
    /// Which part of the binding an error is in, from the file named in the error line, with either path separator (csc
    /// and javac on Windows report "obj\Debug\…\generated\src\X.cs"): "facade" (a Java facade source), "wrapper" (the
    /// Async wrappers), "generated" (the binder's generated C#), or null (anything else: the fallback does not touch it).
    /// </summary>
    internal static string? ErrorKind(string file, string code)
    {
        var f = file.Replace('\\', '/');
        if (f.EndsWith(".java", StringComparison.OrdinalIgnoreCase) && (f.StartsWith("facade/", StringComparison.Ordinal) || f.Contains("/facade/", StringComparison.Ordinal))) return "facade";
        if (!code.StartsWith("CS", StringComparison.Ordinal)) return null;
        if (f.EndsWith("NBAsync.g.cs", StringComparison.OrdinalIgnoreCase)) return "wrapper";
        if (f.EndsWith("NBDefaults.g.cs", StringComparison.OrdinalIgnoreCase)) return "defaults";
        if (f.Contains("/generated/src/", StringComparison.OrdinalIgnoreCase)) return "generated";
        return null;
    }

    bool Fallback(List<string> errors, int round, List<CompanionFacade.Result> facades)
    {
        int added = 0;
        var earlier = removals.Select(r => r.XPath).ToHashSet(StringComparer.Ordinal);
        var apiXml = Path.Combine(Obj, "api.xml");
        foreach (var e in errors)
        {
            var m = ErrRx.Match(e);
            if (!m.Success) continue;
            var file = m.Groups["file"].Value;
            var msg = m.Groups["msg"].Value;
            var code = m.Groups["code"].Value;
            var kind = ErrorKind(file, code);
            var norm = file.Replace('\\', '/');
            if (file.EndsWith("NBCoroutines.java", StringComparison.Ordinal) && (useSuspend || useFlow) && !helperDropped)
            {
                // the coroutine helper does not compile (review F8): the binding goes on without the coroutine facade
                helperDropped = true; useSuspend = false; useFlow = false;
                facadeDrops.Add($"{HelperPath}: {code}: {msg} (coroutine facade dropped)");
                added++;
                continue;
            }
            if (kind == "facade")
            {
                if (!Path.IsPathRooted(file)) file = Path.Combine(Proj, file);
                var line = int.Parse(m.Groups["line"].Value);
                var lines = File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>();
                var f = facades.FirstOrDefault(x => norm.EndsWith(x.FileName.Replace('\\', '/'), StringComparison.Ordinal));
                if (f == null || line < 1 || line > lines.Length) continue;
                // the method on the error line (review F9: matching by name dropped every overload)
                foreach (var meth in f.Methods.Where(x => x.Line == line))
                    if (facadeSkips.Add(meth.CompanionJvm + "#" + meth.Name + meth.Descriptor)) { facadeDrops.Add($"{meth.CompanionJvm}.{meth.Name}{meth.Descriptor}: {code}: {msg}"); added++; }
                continue;
            }
            if (kind == "wrapper")
            {
                var ln = int.Parse(m.Groups["line"].Value);
                var w = wrapperLines.FirstOrDefault(x => ln >= x.start && ln <= x.end);
                if (w.key != null && wrapperSkips.Add(w.key)) { wrapperDrops.Add($"{w.key}: {code}: {msg}"); added++; }
                continue;
            }
            if (kind == "defaults") { if (DefaultsFallback(int.Parse(m.Groups["line"].Value), code, msg)) added++; continue; }
            if (kind != "generated") continue;
            if (!Path.IsPathRooted(file)) file = Path.Combine(Proj, file);
            var lineNo = int.Parse(m.Groups["line"].Value);
            if (code == "CS0738")
            {
                var rm = Regex.Match(msg, @"'(?<cls>[^']+)\.(?<member>\w+)\([^']*\)' cannot implement '[^']+' because it does not have the matching return type of '(?<ret>[^']+)'");
                if (rm.Success && Qualify(rm.Groups["ret"].Value) is { } ret)
                {
                    var xp = MemberXPath(file, lineNo, rm.Groups["member"].Value);
                    if (xp != null && !repairs.Any(r => r.XPath == xp && r.Attribute == "managedReturn") && !earlier.Contains(xp))
                    { repairs.Add(new Repair(xp, "managedReturn", ret, $"{code}: {msg}", round)); added++; continue; }
                }
            }
            if (code == "CS0101")
            {
                var nm = Regex.Match(msg, @"The namespace '(?<ns>[^']+)' already contains a definition for '(?<name>[^']+)'");
                if (nm.Success && PackageFor(apiXml, nm.Groups["ns"].Value + "." + nm.Groups["name"].Value) is { } pkg)
                {
                    var xp = $"/api/package[@name='{pkg}']";
                    if (!repairs.Any(r => r.XPath == xp))
                    { repairs.Add(new Repair(xp, "managedName", nm.Groups["ns"].Value + "." + nm.Groups["name"].Value + "Package", $"{code}: {msg}", round)); added++; continue; }
                }
            }
            var x = XPathFor(file, lineNo, earlier);
            if (x != null && !removals.Any(r => r.XPath == x))
            { removals.Add(new Removal(x, $"{code}: {msg}", round)); added++; }
        }
        return added > 0;
    }

    /// <summary>Interfaces that are generated but miss one of their abstract Java methods in the generated code:
    /// (XPath of the interface, reason). Read from class-parse's api.xml and the generated sources.</summary>
    internal static List<(string xpath, string why)> IncompleteInterfaces(string apiXml, string srcDir)
    {
        var res = new List<(string, string)>();
        if (!File.Exists(apiXml) || !Directory.Exists(srcDir)) return res;
        var keys = GeneratedKeys(srcDir);
        var ifaceRx = new Regex(@"\[(?:global::Android\.Runtime\.)?Register \(""(?<jni>[\w/$]+)"", """", ""[^""]*Invoker""");
        var generated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(srcDir, "*.cs"))
            foreach (Match m in ifaceRx.Matches(File.ReadAllText(f))) generated.Add(m.Groups["jni"].Value);
        foreach (var pkg in XDocument.Load(apiXml).Root!.Elements("package"))
            foreach (var it in pkg.Elements("interface"))
            {
                var sig = it.Attribute("jni-signature")?.Value;
                if (sig == null || sig.Length < 3) continue;
                var jni = sig[1..^1];
                if (!generated.Contains(jni)) continue;
                var missing = it.Elements("method")
                    .Where(m => m.Attribute("abstract")?.Value == "true" && m.Attribute("static")?.Value != "true")
                    .Where(m => !keys.Contains((jni, m.Attribute("name")!.Value, m.Attribute("jni-signature")?.Value ?? "")))
                    .Select(m => m.Attribute("name")!.Value + m.Attribute("jni-signature")?.Value).OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (missing.Count > 0)
                    res.Add(($"/api/package[@name='{pkg.Attribute("name")!.Value}']/interface[@name='{it.Attribute("name")!.Value}']",
                        $"interface incomplete in C#: abstract method {missing[0]} not bound (an implementor would not compile)"));
            }
        return res.OrderBy(x => x.Item1, StringComparer.Ordinal).ToList();
    }

    /// <summary>C# type of a return type named in an error message, fully qualified; null when unknown.</summary>
    internal static string? Qualify(string t) => t switch
    {
        "Object" => "Java.Lang.Object",
        "Object[]" => "Java.Lang.Object[]",
        "Object?" => "Java.Lang.Object",
        "Object[]?" => "Java.Lang.Object[]",
        "Java.Lang.Object?" => "Java.Lang.Object",
        _ when t.Contains('.') => t.TrimEnd('?'),
        _ => null,
    };

    /// <summary>The XPath comment above the declaration of <paramref name="member"/> that follows the error line (the error is
    /// reported on the class declaration; the member is inside it).</summary>
    internal static string? MemberXPath(string file, int line, string member)
    {
        var lines = File.ReadAllLines(file);
        var decl = new Regex(@"\b(public|protected)\b[^=;{]*\b" + Regex.Escape(member) + @"\s*\(");
        for (int i = Math.Max(0, line - 1); i < lines.Length; i++)
        {
            if (!decl.IsMatch(lines[i]) || lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
            for (int k = i - 1; k >= Math.Max(0, i - 6); k--)
            {
                var m = XPathRx.Match(lines[k]);
                if (m.Success) return WebUtility.HtmlDecode(m.Groups["p"].Value);
            }
            return null;
        }
        return null;
    }

    internal static string? XPathFor(string file, int line, ISet<string> taken)
    {
        var lines = File.ReadAllLines(file);
        string? first = null;
        // an error inside the Invoker class of an interface or abstract class (it has no XPath comments; the members it
        // implements include inherited ones, measured on Adyen: BouncyCastle's X509AttributeCertificate inherits
        // java.security.cert.X509Extension, whose Set return the generator converts wrongly; on Intercom: androidx.paging's
        // PagedListInvoker overrides List.reversed(), which Mono.Android's base does not have, CS0115) belongs to that
        // type: removing the member above it would remove an unrelated member and leave the error
        // a property carries the XPath comment of its getter inside its body, below the declaration line the error is on
        // (measured on Adyen: CS0234 on "protected virtual ... Symmetric? Symmetric {"; scanning upwards removed the
        // members above it one per round)
        if (line >= 1 && line < lines.Length && lines[line - 1].TrimEnd().EndsWith("{", StringComparison.Ordinal)
            && !Regex.IsMatch(lines[line - 1], @"\b(class|interface|enum|struct)\s+\w+"))
        {
            var below = XPathRx.Match(lines[line]);
            if (below.Success && below.Groups["kind"].Value == "method")
            {
                var p = WebUtility.HtmlDecode(below.Groups["p"].Value);
                if (!taken.Contains(p)) return p;
            }
        }
        var invoker = new Regex(@"\bclass\s+\w+Invoker\b");
        for (int i = Math.Min(line, lines.Length) - 1; i >= 0; i--)
        {
            if (XPathRx.IsMatch(lines[i])) break;
            if (!invoker.IsMatch(lines[i]) || lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
            for (int k = i - 1; k >= 0; k--)
            {
                var im = XPathRx.Match(lines[k]);
                if (im.Success && im.Groups["kind"].Value is "interface" or "class")
                {
                    var p = WebUtility.HtmlDecode(im.Groups["p"].Value);
                    if (!taken.Contains(p)) return p;
                    break;
                }
            }
            break;
        }
        for (int i = Math.Min(line, lines.Length) - 1; i >= 0; i--)
        {
            var m = XPathRx.Match(lines[i]);
            if (!m.Success) continue;
            var p = WebUtility.HtmlDecode(m.Groups["p"].Value);
            if (first == null) { first = p; if (!taken.Contains(p)) return p; }
            else if (m.Groups["kind"].Value is "class" or "interface" && !taken.Contains(p)) return p;
        }
        return first;
    }

    /// <summary>The Java package whose generated namespace is <paramref name="ns"/> (the generator capitalises each segment).</summary>
    internal static string? PackageFor(string apiXml, string ns)
    {
        if (!File.Exists(apiXml)) return null;
        foreach (var p in XDocument.Load(apiXml).Root!.Elements("package"))
        {
            var name = p.Attribute("name")?.Value ?? "";
            var managed = p.Attribute("managedName")?.Value ?? string.Join(".", name.Split('.').Select(s => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..]));
            if (managed == ns) return name;
        }
        return null;
    }

    // ---------------------------------------------------------------- report

    /// <summary>(jni type, member name, signature or "field") of every member the generator emitted.</summary>
    public static HashSet<(string, string, string)> GeneratedKeys(string srcDir)
    {
        var keys = new HashSet<(string, string, string)>();
        if (!Directory.Exists(srcDir)) return keys;
        var tre = new Regex(@"\[(?:global::Android\.Runtime\.)?Register \(""(?<jni>[\w/$.<>-]+)""(?:, ""(?<sig>[^""]*)"")?");
        var decl = new Regex(@"\b(class|interface|enum|struct)\s+\w+");
        foreach (var f in Directory.GetFiles(srcDir, "*.cs").OrderBy(x => x, StringComparer.Ordinal))
        {
            var stack = new Stack<(string jni, int depth)>();
            int depth = 0;
            string? pending = null;
            foreach (var line in File.ReadLines(f))
            {
                var s = line.Trim();
                var m = tre.Match(s);
                if (m.Success)
                {
                    var name = m.Groups["jni"].Value; var sig = m.Groups["sig"].Success ? m.Groups["sig"].Value : null;
                    if (name.Contains('/') || (sig == null && pending == null && stack.Count == 0)) pending = name;
                    else if (stack.Count > 0) keys.Add((stack.Peek().jni, name == ".ctor" ? "<init>" : name, sig ?? "field"));
                }
                if (pending != null && decl.IsMatch(s) && !s.StartsWith("//") && !s.StartsWith("[")) { stack.Push((pending, depth)); pending = null; }
                depth += line.Count(c => c == '{') - line.Count(c => c == '}');
                while (stack.Count > 0 && depth <= stack.Peek().depth && line.Contains('}')) stack.Pop();
            }
        }
        return keys;
    }

    /// <summary>The report of a declaration whose library Microsoft binds: the public members of the library (census of
    /// its artifacts) against the members registered in Microsoft's assemblies.</summary>
    public static JsonObject MicrosoftPackageReport(AndroidPlan plan, JsonObject census, HashSet<(string, string, string)> keys, IEnumerable<string> assemblies)
    {
        var b = new AndroidBinding(new AndroidBindingOptions { Plan = plan, Source = new FixtureSource(new Dictionary<string, string>()), OutDir = "", PackagesDir = "" });
        var r = b.BuildReport(census, new List<CompanionFacade.Result>(), "microsoft-package", new List<JsonObject>(), null, keys,
            "not bound in Microsoft's package (" + string.Join(", ", assemblies.Select(Path.GetFileName)) + ")");
        r["microsoftAssemblies"] = Arr(assemblies.Select(a => Path.GetFileName(a)!));
        return r;
    }

    JsonObject BuildReport(JsonObject census, List<CompanionFacade.Result> facades, string status, List<JsonObject> rounds, string? lastLog,
        HashSet<(string, string, string)>? keysOverride = null, string? notBoundReason = null)
    {
        // JavaAdditions: the library's members and the additions' members are reported by two passes over the same census
        // (inheritance between them is resolved over all classes), counted apart, so the library's numbers do not change
        // because additions exist
        if (census["classes"]!.AsArray().Any(c => c?["additions"] != null))
        {
            // the round records become children of the report's array: each pass gets its own copies
            List<JsonObject> Rounds() => rounds.Select(r => r.DeepClone().AsObject()).ToList();
            var lib = BuildReport(census, facades, status, Rounds(), lastLog, keysOverride, notBoundReason, c => c["additions"] == null);
            var add = BuildReport(census, facades, status, Rounds(), lastLog, keysOverride, notBoundReason, c => c["additions"] != null);
            var decls = (JsonArray)lib["declarations"]!;
            lib.Remove("declarations");
            var info = additionsInfo?.DeepClone().AsObject() ?? new JsonObject();
            var am = add["members"]!.AsObject();
            info["members"] = new JsonObject
            {
                ["total"] = am["total"]!.GetValue<int>(), ["emitted"] = am["emitted"]!.GetValue<int>(), ["notUsable"] = am["notUsable"]!.GetValue<int>(),
                ["skippedByRule"] = am["skippedByRule"]!.GetValue<int>(), ["dropped"] = am["dropped"]!.GetValue<int>(),
            };
            info["removedTypes"] = Arr(AdditionsRemovedTypes());
            lib["additions"] = info;
            foreach (var d in add["declarations"]!.AsArray().ToList())
            {
                add["declarations"]!.AsArray().Remove(d);
                d!["additions"] = true;
                decls.Add(d);
            }
            lib["declarations"] = decls;
            return lib;
        }
        return BuildReport(census, facades, status, rounds, lastLog, keysOverride, notBoundReason, null);
    }

    JsonObject BuildReport(JsonObject census, List<CompanionFacade.Result> facades, string status, List<JsonObject> rounds, string? lastLog,
        HashSet<(string, string, string)>? keysOverride, string? notBoundReason, Func<JsonObject, bool>? only)
    {
        var keys = keysOverride ?? GeneratedKeys(Path.Combine(Obj, "generated", "src"));
        var resolution = new List<(string kind, string what, string why)>();
        var rr = keysOverride == null ? Path.Combine(Obj, "java-resolution-report.log") : "";
        if (rr.Length > 0 && File.Exists(rr))
            foreach (var line in File.ReadLines(rr))
            {
                var m = Regex.Match(line.Trim(), @"^The (?<kind>\w+) '\[\w+\] (?<what>.*)' was removed because (?<why>.*)$");
                if (m.Success) resolution.Add((m.Groups["kind"].Value, m.Groups["what"].Value, m.Groups["why"].Value.TrimEnd('.')));
            }
        var removedTypes = resolution.Where(r => r.kind is "class" or "interface").GroupBy(r => r.what.Split(' ')[^1].Replace('$', '.')).ToDictionary(g => g.Key, g => g.First().why, StringComparer.Ordinal);
        var removedMembers = resolution.Where(r => r.kind is not ("class" or "interface")).GroupBy(r => JavaMemberKey(r.what)).ToDictionary(g => g.Key, g => g.First().why, StringComparer.Ordinal);
        var bg = lastLog != null && File.Exists(lastLog) ? File.ReadLines(lastLog).Select(l => Regex.Match(l, @"warning (?<c>BG8\w+): (?<m>.*?)(?: \[[^\]]*\])?$")).Where(m => m.Success)
            .Select(m => m.Groups["c"].Value + ": " + m.Groups["m"].Value).Distinct().ToList() : new List<string>();
        var classes = census["classes"]!.AsArray().Select(c => c!.AsObject()).ToList();
        var supers = classes.ToDictionary(c => c["jvm"]!.ToString(), c => new[] { c["super"]?.ToString() }.Concat(c["interfaces"]!.AsArray().Select(i => i!.ToString())).Where(x => x != null).Select(x => x!).ToList(), StringComparer.Ordinal);
        var facadeOf = facades.SelectMany(f => f.Methods).GroupBy(m => m.CompanionJvm + "#" + m.Name + m.Descriptor).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var typeRemovals = removals.Select(r => (r, m: Regex.Match(r.XPath, @"package\[@name='(?<p>[^']+)'\]/(?:class|interface)\[@name='(?<c>[^']+)'\](?:/(?<k>\w+)\[@name='(?<n>[^']+)')?"))).Where(x => x.m.Success).ToList();

        string? Inherited(string cls, string name, string sig)
        {
            if ((name, sig) is ("toString", "()Ljava/lang/String;") or ("equals", "(Ljava/lang/Object;)Z") or ("hashCode", "()I")) return "java.lang.Object";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Queue<string>(supers.GetValueOrDefault(cls) ?? new List<string>());
            while (todo.Count > 0)
            {
                var t = todo.Dequeue();
                if (!seen.Add(t)) continue;
                if (keys.Contains((t, name, sig))) return t.Replace('/', '.');
                foreach (var s in supers.GetValueOrDefault(t) ?? new List<string>()) todo.Enqueue(s);
            }
            return null;
        }

        var decls = new JsonArray();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
        int withShortened = 0, shortenedOverloads = 0;
        int total = 0, noShortened = 0, viaFacade = 0, viaCoroutine = 0, viaSynthetic = 0, viaBaseWrapper = 0, untypedTasks = 0;
        // a suspend member without a wrapper of its own (an override) is callable through the wrapper of the member it
        // overrides (review N1): the wrapper of the same name and descriptor on a supertype
        CoroutineFacade.Wrapper? BaseWrapper(string cls, string jvmSig)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Queue<string>(supers.GetValueOrDefault(cls) ?? new List<string>());
            while (todo.Count > 0)
            {
                var t = todo.Dequeue();
                if (!seen.Add(t)) continue;
                var w = wrappers.FirstOrDefault(x => x.Key == t + "#" + jvmSig && x.Suspend && !wrapperSkips.Contains(x.Key));
                if (w != null) return w;
                foreach (var x in supers.GetValueOrDefault(t) ?? new List<string>()) todo.Enqueue(x);
            }
            return null;
        }
        string Returns(CoroutineFacade.Wrapper w)
        {
            if (w.Note != null) untypedTasks++;
            return (w.Shape == "Task" ? "Task" : "Task<" + w.Shape + ">") + (w.Note != null ? $"; untyped: {w.Note}" : "");
        }
        foreach (var c in classes)
        {
            if (only != null && !only(c)) continue;
            var cname = c["name"]!.ToString();
            var cjvm = c["jvm"]!.ToString();
            var simple = cname.Split('.')[^1];
            foreach (var mbr in c["members"]!.AsArray().Select(x => x!.AsObject()))
            {
                var disp = mbr["disposition"]!.ToString();
                var tags = mbr["tags"]!.AsArray().Select(t => t!.ToString()).ToList();
                var jvm = mbr["jvm"]!.ToString();
                var path = mbr["path"]!.ToString();
                var isField = mbr["kind"]!.ToString() == "field";
                var name = isField ? jvm.Split(':')[0] : jvm[..jvm.IndexOf('(')];
                var sig = isField ? "field" : jvm[jvm.IndexOf('(')..];
                string st; string? reason = null; bool? full = null;
                var fieldType = isField && jvm.Contains(":L", StringComparison.Ordinal) ? jvm[(jvm.IndexOf(":L", StringComparison.Ordinal) + 2)..].TrimEnd(';') : null;
                var facadeForField = fieldType == null ? null : facades.SelectMany(f => f.Methods).FirstOrDefault(m => m.CompanionJvm == fieldType);
                if (disp == "excluded") { st = "excluded"; reason = mbr["reason"]?.ToString(); }
                else if (tags.Contains("jvm-synthetic") && !keys.Contains((cjvm, name, sig)) && keysOverride == null)
                {
                    // @JvmSynthetic: the binder skips it; reachable only through SyntheticFacade (and its C# forwarding member
                    // or XAsync wrapper)
                    var sw = wrappers.FirstOrDefault(w => w.Key == cjvm + "#" + jvm && !wrapperSkips.Contains(w.Key));
                    if (facadeOf.TryGetValue(cjvm + "#" + jvm, out var sf) && keys.Contains((sf.FacadeJni, sf.Name, sf.OwnDescriptor)))
                    {
                        st = "emitted";
                        var via = $"@JvmSynthetic (hidden from Java): bound through the facade {sf.FacadeJni.Replace('/', '.')}.{sf.Name}, which calls it by reflection";
                        if (tags.Contains("suspend") && sw != null) { reason = $"suspend function, {via}: call {sw.Target}.{sw.CSharpName} (returns {Returns(sw)}, takes a CancellationToken)"; viaCoroutine++; }
                        else if (tags.Contains("suspend"))
                        {
                            st = "notUsable";
                            reason = $"suspend function, {via}; " + (!useSuspend ? "the suspend facade is off or there is no Kotlin runtime" :
                                wrapperDrops.FirstOrDefault(d => d.StartsWith(cjvm + "#" + jvm, StringComparison.Ordinal)) is { } wd ? "its Async wrapper was dropped (" + wd + ")" : "no Async wrapper could be generated");
                        }
                        else { reason = via + (sw != null ? $": call {sw.Target}.{sw.CSharpName}" : ""); viaSynthetic++; }
                    }
                    else
                    {
                        st = "dropped";
                        reason = "@JvmSynthetic (hidden from Java; the binder skips synthetic methods): " + (!o.Facades.Contains("companion") ? "the facade shape \"companion\" is switched off" :
                            c["kotlin"]?.ToString() == "companion" ? "a member of a companion object, whose instance C# cannot reach (BG8401); no facade for it" :
                            facadeDrops.FirstOrDefault(d => d.StartsWith(cjvm + "." + name + "(", StringComparison.Ordinal)) is { } fd2 ? "its facade method was dropped (" + fd2 + ")" : "no facade method could be generated (a type Java cannot name, or the facade method was not bound)");
                    }
                }
                else if (facadeForField != null && !keys.Contains((cjvm, name, sig)))
                { st = "emitted"; reason = $"the generator skips this field (BG8401); the members of its object are static methods of the facade {facadeForField.FacadeJni.Replace('/', '.')}"; viaFacade++; }
                else if (disp == "no-mapping" && !keys.Contains((cjvm, name, sig))) { st = "skipped"; reason = "no rule: " + mbr["reason"]; }
                else if (keys.Contains((cjvm, name, sig)) || (!isField && name != "<init>" && Inherited(cjvm, name, sig) != null))
                {
                    st = "emitted";
                    if (!keys.Contains((cjvm, name, sig))) reason = "bound on " + Inherited(cjvm, name, sig);
                    if (HiddenInstance(cjvm, classes) && !tags.Contains("static") && !isField)
                    {
                        if (facadeOf.TryGetValue(cjvm + "#" + jvm, out var fm) && keys.Contains((fm.FacadeJni, fm.Name, fm.Descriptor)))
                        { reason = $"through the companion facade {fm.FacadeJni.Replace('/', '.')}.{fm.Name}"; viaFacade++; }
                        else if (!OuterFieldBound(cjvm, keys))
                        { st = "dropped"; reason = "companion member: the generator skipped the Companion field (BG8401) and no facade method could be generated" + (facadeDrops.FirstOrDefault(d => d.StartsWith(cjvm + "." + name, StringComparison.Ordinal)) is { } fd ? " (" + fd + ")" : ""); }
                    }
                    var wkey = cjvm + "#" + jvm;
                    var wrap = wrappers.FirstOrDefault(w => w.Key == wkey && !wrapperSkips.Contains(w.Key));
                    var interfaceMember = classes.FirstOrDefault(x => x["jvm"]!.ToString() == cjvm)?["javaKind"]?.ToString() == "interface" && !tags.Contains("static");
                    if (st == "emitted" && tags.Contains("suspend") && wrap != null && keysOverride == null)
                    {
                        reason = $"suspend function: call {wrap.CSharpName} (returns {Returns(wrap)}, takes a CancellationToken)" +
                                 (interfaceMember ? "; implementing this interface member in C# still means taking a raw Continuation" : "");
                        viaCoroutine++;
                    }
                    else if (st == "emitted" && tags.Contains("suspend") && wrap == null && keysOverride == null && BaseWrapper(cjvm, jvm) is { } bw)
                    { reason = $"suspend function (an override): call {bw.Target}.{bw.CSharpName} on it (returns {Returns(bw)}, takes a CancellationToken)"; viaCoroutine++; viaBaseWrapper++; }
                    else if (st == "emitted" && tags.Contains("flow") && !tags.Contains("suspend") && useFlow && keysOverride == null)
                    { reason = $"Flow: iterate the result with AsAsyncEnumerable() (namespace {Id}Binding)"; viaCoroutine++; }
                    else if (st == "emitted" && disp == "needs-facade")
                    {
                        st = "notUsable";
                        reason = (mbr["reason"]?.ToString() ?? "") + ": bound as is, " +
                                 (tags.Contains("suspend") ? (!o.Facades.Contains("suspend") ? "the suspend facade is switched off" : !hasStdlib ? "no Kotlin runtime in the closure" :
                                     wrapperDrops.FirstOrDefault(d => d.StartsWith(wkey, StringComparison.Ordinal)) is { } wd ? "its Async wrapper was dropped (" + wd + ")" : "no Async wrapper could be generated")
                                  : tags.Contains("flow") ? (!o.Facades.Contains("flow") ? "the Flow facade is switched off" : "no kotlinx.coroutines in the closure") : "no facade");
                    }
                    if (st == "emitted" && tags.Contains("default-args"))
                    {
                        full = true;
                        var forms = keysOverride == null ? DefaultsFormsFor(cjvm + "#" + jvm) : 0;
                        if (forms > 0) { reason = reason == null ? DefaultsReason(cjvm + "#" + jvm, forms) : reason + "; " + DefaultsReason(cjvm + "#" + jvm, forms); withShortened++; shortenedOverloads += forms; }
                        else { reason ??= "default arguments: only the full parameter list is bound; shortened forms are not available" + DefaultsWhyNot(cjvm + "#" + jvm, keysOverride != null); noShortened++; }
                    }
                }
                else
                {
                    st = "dropped";
                    var tr = typeRemovals.FirstOrDefault(x => $"{x.m.Groups["p"].Value}.{x.m.Groups["c"].Value}" == cname && (!x.m.Groups["k"].Success || x.m.Groups["n"].Value == name || (name == "<init>" && x.m.Groups["k"].Value == "constructor")));
                    if (removedTypes.TryGetValue(cname, out var w)) reason = "type removed by the binder: " + w;
                    else if (removedMembers.TryGetValue(path[(cname.Length + 1)..], out var w2)) reason = "removed by the binder: " + w2;
                    else if (tr.r != null) reason = (tr.m.Groups["k"].Success ? "removed by the compile fallback: " : "type removed by the compile fallback: ") + tr.r.Error;
                    else if (bg.FirstOrDefault(b => b.StartsWith("BG8401", StringComparison.Ordinal) && b.Contains($".{simple}.{name}'", StringComparison.Ordinal)) is { } b8401) reason = "skipped by the generator: " + b8401;
                    else if (tags.Contains("mangled-name")) reason = "not generated (value-class mangled name)";
                    else if (Regex.IsMatch(cname, @"(^|\.)(zz[a-z]{1,3}|[a-z])(\.|$)") && cname.Split('.')[^1] is var last && Regex.IsMatch(last, "^(zz[a-z]{1,3}|[a-z])$")) reason = "obfuscated class name (class-parse skips it)";
                    else reason = notBoundReason ?? "not in the generated code (no reason recorded by the binder; often a member whose type was removed)";
                }
                if (st != "excluded")
                {
                    total++;
                    counts[st] = counts.GetValueOrDefault(st) + 1;
                    if (st is "dropped" or "skipped" or "notUsable" && reason != null)
                    {
                        var k = Regex.Replace(reason, @"'[^']*'", "'…'");
                        k = k.Length > 140 ? k[..140] : k;
                        reasons[k] = reasons.GetValueOrDefault(k) + 1;
                    }
                }
                var j = new JsonObject { ["path"] = path, ["kind"] = mbr["kind"]!.ToString(), ["status"] = st };
                if (reason != null) j["reason"] = reason;
                if (full != null) j["fullSignature"] = full.Value;
                j["tags"] = new JsonArray(tags.Select(t => (JsonNode)t).ToArray());
                j["jvm"] = jvm;
                decls.Add(j);
            }
        }
        return new JsonObject
        {
            ["id"] = Id,
            ["platform"] = "android",
            ["declaration"] = o.Plan.Declaration.Coordinate,
            ["mode"] = o.Plan.Mode,
            ["status"] = status,
            ["rounds"] = new JsonArray(rounds.Select(r => (JsonNode)r).ToArray()),
            ["measuredModules"] = Arr(keysOverride != null ? o.Plan.Modules.Where(m => m.Note?.StartsWith("the declared library", StringComparison.Ordinal) == true).Select(m => m.Coordinate) : o.Plan.Bundled.Where(IsMeasured).Select(m => m.Coordinate)),
            ["bundledModules"] = Arr(o.Plan.Bundled.Select(m => m.Coordinate)),
            ["packageReferences"] = Arr(o.Plan.PackageReferences.Select(p => $"{p.id} {p.version}")),
            ["members"] = new JsonObject
            {
                ["total"] = total,
                ["emitted"] = counts.GetValueOrDefault("emitted"),
                // one meaning on both platforms (docs/report-format.md): emitted, but the form with every parameter is not
                // bound. The Android binder always binds the full parameter list, so this is 0 here; members whose Kotlin
                // default-argument (shortened) forms are missing are counted in emittedWithoutShortenedForms
                ["emittedPartially"] = 0,
                ["emittedWithoutShortenedForms"] = noShortened,
                // members with default arguments whose shortened forms are bound as JNI overloads (AndroidBinding.Defaults.cs),
                // and the number of those overloads
                ["emittedWithShortenedForms"] = withShortened,
                ["shortenedFormOverloads"] = shortenedOverloads,
                ["emittedThroughFacade"] = viaFacade,
                ["emittedThroughCoroutineFacade"] = viaCoroutine,
                // public @JvmSynthetic members (non-suspend) bound through SyntheticFacade; the suspend ones are in
                // emittedThroughCoroutineFacade
                ["emittedThroughSyntheticFacade"] = viaSynthetic,
                // of emittedThroughCoroutineFacade: overrides reached through the wrapper of the member they override
                ["emittedThroughBaseWrapper"] = viaBaseWrapper,
                // of emittedThroughCoroutineFacade: wrappers returning Task<Java.Lang.Object?> (the reason says why)
                ["untypedTaskResults"] = untypedTasks,
                ["notUsable"] = counts.GetValueOrDefault("notUsable"),
                ["skippedByRule"] = counts.GetValueOrDefault("skipped"),
                ["dropped"] = counts.GetValueOrDefault("dropped"),
            },
            ["reasons"] = new JsonObject(reasons.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(25).Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["fallback"] = new JsonObject
            {
                ["repairs"] = new JsonArray(repairs.Select(r => (JsonNode)new JsonObject { ["xpath"] = r.XPath, ["attribute"] = r.Attribute, ["value"] = r.Value, ["error"] = r.Error, ["round"] = r.Round }).ToArray()),
                ["removals"] = new JsonArray(removals.Select(r => (JsonNode)new JsonObject { ["xpath"] = r.XPath, ["error"] = r.Error, ["round"] = r.Round }).ToArray()),
                ["facadeDrops"] = Arr(facadeDrops),
                ["asyncWrapperDrops"] = Arr(wrapperDrops),
            },
            ["facades"] = Arr(facades.Select(f => f.FileName)),
            ["facadeShapes"] = Arr(o.Facades.OrderBy(x => x, StringComparer.Ordinal)),
            ["annotationProcessorRegistrationsRemoved"] = Arr(processorRemovals),
            ["consumerRuleOptionsRemoved"] = Arr(consumerRuleRemovals),
            ["bundledContents"] = bundledContents?.DeepClone(),
            ["substitutions"] = new JsonArray(o.Plan.Substitutions.Select(x => (JsonNode)x.ToJson()).ToArray()),
            ["asyncWrappers"] = wrappers.Count(w => !wrapperSkips.Contains(w.Key)),
            ["shortenedForms"] = DefaultsReport(keysOverride != null),
            ["flowExtensions"] = useFlow,
            ["declarations"] = decls,
        };
    }

    /// <summary>A nested class whose instance the outer class holds in a static field of the same name (companion shape).</summary>
    static bool HiddenInstance(string jvm, List<JsonObject> classes)
    {
        var cut = jvm.LastIndexOf('$');
        if (cut < 0) return false;
        var outer = classes.FirstOrDefault(c => c["jvm"]!.ToString() == jvm[..cut]);
        return outer != null && outer["members"]!.AsArray().Any(m => m!["kind"]?.ToString() == "field" && m["jvm"]!.ToString() == $"{jvm[(cut + 1)..]}:L{jvm};"
            && m["tags"]!.AsArray().Any(t => t!.ToString() == "static"));
    }

    static bool OuterFieldBound(string companionJvm, HashSet<(string, string, string)> keys)
    {
        var cut = companionJvm.LastIndexOf('$');
        return cut > 0 && keys.Contains((companionJvm[..cut], companionJvm[(cut + 1)..], "field"));
    }

    /// <summary>'void accept(com.x.Token t)' -> 'accept(com.x.Token)'.</summary>
    static string JavaMemberKey(string what)
    {
        var m = Regex.Match(what, @"(\S+)\((.*)\)\s*$");
        if (!m.Success) return what.Split(' ')[^1];
        var ps = m.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p => Regex.Replace(p.Trim(), "<.*>", "")).Select(p => p.Contains(' ') ? p[..p.LastIndexOf(' ')] : p);
        return $"{m.Groups[1].Value}({string.Join(",", ps)})";
    }
}
