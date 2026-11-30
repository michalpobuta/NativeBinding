using NativeBinding.Tool.Android;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Build;
using NativeBinding.Tool.Generation;
using NativeBinding.Tool.Integration;
using NativeBinding.Tool.Platform;

namespace NativeBinding.Tool;

public static class Program
{
    const string Usage = """
        nbtool generate --id <Id> (--url <git url> --version <exact> | --path <local package>) --products <A,B>
                        --out <dir> [--work <dir>] [--min-ios 17.0] [--device | --slice simulator|device|both]
                        [--tfm <net*-ios; default: the running .NET's>] [--ios-ref <Microsoft.iOS.dll>] [--dotnet <host>]
                        [--package-auth netrc|keychain] [--keep-derived-data] [--modules <A,B>]
                        [--configuration Release|Debug] [--resolved <Package.resolved to build with, no other versions>]
                        [--additions <dir with .swift files>]
            Builds the package, reads its public API, generates the Swift wrapper, the xcframework,
            ApiDefinition.cs / StructsAndEnums.cs, the binding project and report.json. --additions: the developer's Swift
            sources (SwiftAdditions), compiled as the module <Id>Additions against the products and bound with them.
            Without --ios-ref, Microsoft.iOS.dll comes from the iOS reference pack of --tfm in the running SDK
            (DOTNET_ROOT, else the runtime nbtool runs on; NB_MICROSOFT_IOS_DLL overrides it); NB1008 when there is not
            exactly one. The nested binding build uses --dotnet, else DOTNET_HOST_PATH, else the host running nbtool.

        nbtool resolve --project-dir <dir> --state-dir <dir> --cache-dir <dir> --tfm <tfm> [--rid <rid>] [--min-ios 17.0]
                       [--sdk-version <v>] [--ios-pack-version <v>] [--ios-ref <Microsoft.iOS.dll>] [--dotnet <path>]
                       [--package-auth netrc|keychain] [--lookup-only] [--configuration Debug|Release]
                       [--lock-file <NativeBinding.lock.json>] [--lock-mode update|locked]
                       --package "<url or path>|<version>|<products ;-separated>|<id>|<modules>|<SwiftAdditions dir>" ...
        nbtool resolve --args-file <file>
            The same options as "name=value" lines (the MSBuild targets use this: no shell sees paths or item values).
            Called by the NativeBinding.Build MSBuild targets: cached generation per package; writes references.txt
            and messages.txt into --state-dir; errors in MSBuild format (NB1000-NB1008, NB1010), warnings.txt (NB1011). Declarations whose frameworks
            would link the same package targets are bound together in one framework (docs/research/shared-dependencies.md).

        nbtool pack --entry <cache entry> --package-id <NuGet id> --version <x.y.z> --out <dir> [--dotnet <path>] [--allow-missing-license]
            Turns a cache entry (one declaration or a group) into a NuGet package with the binding assemblies, their
            framework and the licence files of the package graph; consumed with a plain PackageReference. Not published.

        nbtool android-plan --declare "<group:artifact>|<version>|[repository;...]|[id]|[exclude;...]|[microsoftPackage]|[JavaAdditions dir]" --cache <dir> --out <dir> [--offline]
                            [--project-dir <dir: relative repositories and JavaAdditions>]
            Resolves the closure of a Maven declaration and maps each module to a Microsoft package or a bundled artifact
            (plan.json); with android-generate also builds the binding (binding/, report.json, census.json, logs/).
        nbtool android-generate ... [--packages <NuGet packages dir>] [--tfm <net*-android; default: the running .NET's>] [--min-sdk 24] [--sdk-version <v>]

        nbtool android-resolve --mode restore|build --project-dir <dir> --state-dir <dir> --cache-dir <dir> ...
            Called by the NativeBinding.Build MSBuild targets for NativeBindingMavenDependency items (see AndroidCommands).

        nbtool emit --id <Id> --modules <A,B> --api <dir with <M>.api.json and <M>.symbols.json> --out <dir> [--min-ios 17.0]
                    [--external <types.json>[,<types.json>]] [--tfm <net*-ios>] [--ios-ref <Microsoft.iOS.dll>]
            Generation only (no Xcode): writes Wrapper.swift, ApiDefinition.cs, StructsAndEnums.cs, report.txt, report.json and
            types.json (the Objective-C classes and protocols this binding declares). --external names modules bound by other
            binding assemblies (the types.json of their generation): their types are referenced, not skipped or redeclared.
        """;

    public static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { Console.WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        if (args[0] == "resolve") return Resolve(args.Skip(1).ToArray());
        if (args[0] == "android-resolve") return AndroidCommands.Resolve(args.Skip(1).ToArray());
        if (args[0] is "android-plan" or "android-generate") return AndroidCommands.Standalone(args[0], args.Skip(1).ToArray());
        var a = ParseArgs(args.Skip(1).ToArray());
        try
        {
            switch (args[0])
            {
                case "generate":
                {
                    var id = Req(a, "id");
                    var outDir = Path.GetFullPath(Req(a, "out"));
                    var tfm = a.GetValueOrDefault("tfm") ?? DotnetSdk.DefaultTargetFramework("ios");
                    var po = new PipelineOptions
                    {
                        Id = id,
                        Url = a.GetValueOrDefault("url"),
                        Version = a.GetValueOrDefault("version"),
                        LocalPath = a.TryGetValue("path", out var lp) ? Path.GetFullPath(lp) : null,
                        Products = Req(a, "products").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(),
                        OutDir = outDir,
                        WorkDir = Path.GetFullPath(a.GetValueOrDefault("work") ?? Path.Combine(outDir, "..", id + "-work")),
                        MinIOS = a.GetValueOrDefault("min-ios") ?? "17.0",
                        Device = a.ContainsKey("device"),
                        Slice = a.GetValueOrDefault("slice") ?? "simulator",
                        TargetFramework = tfm,
                        // resolved before any Xcode work: a missing or ambiguous reference pack fails at once (NB1008)
                        IosRefAssembly = a.TryGetValue("ios-ref", out var iosRef) ? Path.GetFullPath(iosRef) : PlatformTypes.DefaultAssemblyPath(tfm),
                        Dotnet = a.GetValueOrDefault("dotnet") ?? DotnetSdk.Host(),
                        PackageAuthorization = a.GetValueOrDefault("package-auth") ?? "netrc",
                        KeepDerivedData = a.ContainsKey("keep-derived-data"),
                        Modules = a.TryGetValue("modules", out var ms) ? ms.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() : null,
                        Configuration = a.GetValueOrDefault("configuration") ?? "Release",
                        Pins = a.TryGetValue("resolved", out var rf) ? Pins.FromResolved(File.ReadAllText(rf)) : null,
                    };
                    if (po.Configuration is not ("Debug" or "Release")) throw new ArgumentException("--configuration must be Debug or Release");
                    if (a.TryGetValue("additions", out var addDir))
                    {
                        po.Additions = AdditionsSource.Read(addDir, Directory.GetCurrentDirectory(), ".swift", "--additions", out var addErr)
                                       ?? throw new ArgumentException("NB1002: " + addErr);
                        if (po.Modules?.Contains(po.AdditionsModule) == true) throw new ArgumentException($"NB1002: --modules names {po.AdditionsModule}, the module the additions are compiled into");
                    }
                    if (po.LocalPath == null && (po.Url == null || po.Version == null)) throw new ArgumentException("--url and --version, or --path, are required");
                    return new Pipeline(po).Run();
                }
                case "pack":
                    return Packer.Run(Req(a, "entry"), Req(a, "package-id"), Req(a, "version"), Req(a, "out"),
                        a.GetValueOrDefault("dotnet") ?? DotnetSdk.Host(), a.ContainsKey("allow-missing-license"));
                case "emit":
                {
                    var id = Req(a, "id");
                    var mods = Req(a, "modules").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
                    var api = Req(a, "api");
                    var outDir = Req(a, "out");
                    // --external a.json,b.json: modules bound by other assemblies (format: ExternalBindings)
                    var external = new ExternalBindings();
                    foreach (var f in (a.GetValueOrDefault("external") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                        external.Merge(ExternalBindings.Parse(File.ReadAllText(f)));
                    var platform = new PlatformTypes(a.TryGetValue("ios-ref", out var iosRef) ? iosRef : PlatformTypes.DefaultAssemblyPath(a.GetValueOrDefault("tfm")));
                    var gen = Emit(id, mods, api, a.GetValueOrDefault("min-ios") ?? "17.0", platform, external);
                    Directory.CreateDirectory(outDir);
                    File.WriteAllText(Path.Combine(outDir, "types.json"), gen.Exports.ToJson());
                    File.WriteAllText(Path.Combine(outDir, "Wrapper.swift"), gen.WrapperSwift);
                    File.WriteAllText(Path.Combine(outDir, "ApiDefinition.cs"), gen.ApiDefinition);
                    File.WriteAllText(Path.Combine(outDir, "StructsAndEnums.cs"), gen.StructsAndEnums);
                    File.WriteAllText(Path.Combine(outDir, "report.txt"), ReportText(gen));
                    File.WriteAllText(Path.Combine(outDir, "report.json"), Report.ToText(Report.Build(
                        new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["modules"] = new System.Text.Json.Nodes.JsonArray(mods.Select(m => (System.Text.Json.Nodes.JsonNode)m).ToArray()) }, gen)));
                    return 0;
                }
                default:
                    Console.Error.WriteLine("unknown command " + args[0]);
                    Console.WriteLine(Usage);
                    return 1;
            }
        }
        catch (ArgumentException e) { Console.Error.WriteLine(e.Message); Console.WriteLine(Usage); return 1; }
        catch (ToolchainException e) { Console.Error.WriteLine("nbtool: " + e.Message); return 1; }
    }

    static int Resolve(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--args-file")
                args = File.ReadAllLines(args[1]).Where(l => l.Length > 0).SelectMany(l =>
                {
                    var eq = l.IndexOf('=');
                    if (eq <= 0) throw new ArgumentException("args file line without name=value: " + l);
                    return new[] { "--" + l[..eq], l[(eq + 1)..] };
                }).ToArray();
            var packages = new List<string>();
            var a = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) throw new ArgumentException("unexpected argument " + args[i]);
                var k = args[i][2..];
                var v = i + 1 < args.Length && (!args[i + 1].StartsWith("--") || k == "package" || args[i + 1].Length == 0) ? args[++i] : "true";
                if (k == "package") packages.Add(v); else a[k] = v;
            }
            var ro = new ResolveOptions
            {
                ProjectDir = Path.GetFullPath(Req(a, "project-dir")),
                StateDir = Path.GetFullPath(Req(a, "state-dir")),
                CacheDir = Path.GetFullPath(Req(a, "cache-dir")),
                TargetFramework = Req(a, "tfm"),
                RuntimeIdentifier = a.GetValueOrDefault("rid") ?? "",
                MinIOS = string.IsNullOrEmpty(a.GetValueOrDefault("min-ios")) ? "17.0" : a["min-ios"],
                SdkVersion = a.GetValueOrDefault("sdk-version") ?? "",
                IosPackVersion = a.GetValueOrDefault("ios-pack-version") ?? "",
                IosRefAssembly = a.GetValueOrDefault("ios-ref"),
                Dotnet = a.GetValueOrDefault("dotnet") ?? "dotnet",
                LookupOnly = a.ContainsKey("lookup-only"),
                PackageAuthorization = string.IsNullOrEmpty(a.GetValueOrDefault("package-auth")) ? "netrc" : a["package-auth"],
                Configuration = string.IsNullOrEmpty(a.GetValueOrDefault("configuration")) ? "Release" : a["configuration"],
                LockFile = string.IsNullOrEmpty(a.GetValueOrDefault("lock-file")) ? null : Path.GetFullPath(a["lock-file"]),
                LockMode = string.IsNullOrEmpty(a.GetValueOrDefault("lock-mode")) ? "update" : a["lock-mode"],
                Packages = packages,
            };
            return new Resolver(ro).Run();
        }
        catch (Exception e)
        {
            Console.WriteLine("NativeBinding: NB1000: internal error in nbtool resolve: " + e);
            return 3;
        }
    }

    public static GenResult Emit(string id, List<string> modules, string apiDir, string minIOS = "17.0", PlatformTypes? platform = null, ExternalBindings? external = null)
    {
        var api = modules.Select(m => ApiReader.Read(m, File.ReadAllText(Path.Combine(apiDir, m + ".api.json")),
            File.Exists(Path.Combine(apiDir, m + ".symbols.json")) ? File.ReadAllText(Path.Combine(apiDir, m + ".symbols.json")) : null,
            File.Exists(Path.Combine(apiDir, m + "-Swift.h")) ? File.ReadAllText(Path.Combine(apiDir, m + "-Swift.h")) : null,
            File.Exists(Path.Combine(apiDir, m + ".cenums.json")) ? File.ReadAllText(Path.Combine(apiDir, m + ".cenums.json")) : null)).ToList();
        platform ??= new PlatformTypes(PlatformTypes.DefaultAssemblyPath());
        return new Generator(api, new GenOptions { Id = id, Modules = modules, MinIOS = minIOS, External = external ?? new ExternalBindings() }, platform).Generate();
    }

    /// <summary>One line per declaration: status, path, reason. Used by golden tests.</summary>
    public static string ReportText(GenResult gen) =>
        string.Concat(gen.Entries.Select(e => $"{e.Status,-8} {e.Kind,-12} {e.Module}.{e.Path}{(e.Variants > 1 ? $" [{e.Variants} variants]" : "")}{(e.Reason != null ? "  -- " + e.Reason : "")}\n"));

    static string Req(Dictionary<string, string> a, string k) =>
        a.TryGetValue(k, out var v) ? v : throw new ArgumentException($"--{k} is required");

    static Dictionary<string, string> ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) throw new ArgumentException("unexpected argument " + args[i]);
            var k = args[i][2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) d[k] = args[++i];
            else d[k] = "true";
        }
        return d;
    }
}
