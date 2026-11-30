using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace NativeBinding.Tool.Platform;

/// <summary>Where the .NET SDK nbtool works with lives, for the standalone commands (`nbtool generate`, `emit`,
/// `android-generate`). The MSBuild integration never relies on this: its targets pass the app's TargetFramework, the
/// Microsoft.iOS.dll that ResolveTargetingPackAssets resolved and the dotnet host of the build (NB1008 when the reference
/// is missing). No path of a particular machine and no fixed .NET version is written here: everything is derived from
/// the running runtime, DOTNET_HOST_PATH and DOTNET_ROOT, and a lookup that does not find exactly one answer fails
/// with NB1008 instead of picking one.</summary>
public static partial class DotnetSdk
{
    /// <summary>The TargetFramework a standalone command uses when none is given: the .NET version nbtool itself runs on
    /// (nbtool.dll targets the SDK's own TFM, and the SDK builds the generated project with its own workloads), with the
    /// platform suffix and no platform version (the SDK picks its default iOS / Android pack for it).</summary>
    public static string DefaultTargetFramework(string platform) =>
        $"net{Environment.Version.Major}.{Environment.Version.Minor}-{platform}";

    /// <summary>The dotnet host for nested builds: DOTNET_HOST_PATH (set by the SDK for every process MSBuild starts), else
    /// the host nbtool runs under (`dotnet nbtool.dll`), else dotnet in DOTNET_ROOT, else "dotnet" from PATH.</summary>
    public static string Host()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hp && File.Exists(hp)) return hp;
        if (Environment.ProcessPath is { } pp && Path.GetFileNameWithoutExtension(pp) == "dotnet" && File.Exists(pp)) return pp;
        var exe = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dotnet.exe" : "dotnet";
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } r && File.Exists(Path.Combine(r, exe))) return Path.Combine(r, exe);
        return "dotnet";
    }

    /// <summary>The dotnet root whose packs/ hold the workload packs: DOTNET_ROOT when it has a packs/ folder, else the root
    /// of the running runtime (shared/Microsoft.NETCore.App/&lt;v&gt;/ is three levels down).</summary>
    public static string Root() =>
        Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } r && Directory.Exists(Path.Combine(r, "packs")) ? Path.GetFullPath(r) :
        Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    [GeneratedRegex(@"^net(\d+\.\d+)-ios(\d+\.\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex IosTfm();

    /// <summary>Microsoft.iOS.dll of the iOS reference pack the SDK uses for <paramref name="targetFramework"/>:
    /// packs/Microsoft.iOS.Ref.net&lt;v&gt;_&lt;iOS SDK&gt;/&lt;pack version&gt;/ref/net&lt;v&gt;/Microsoft.iOS.dll under <see cref="Root"/>.
    /// NB_MICROSOFT_IOS_DLL overrides the lookup. A target framework with a platform version (net11.0-ios27.2) selects
    /// that pack; without one exactly one installed pack must match. Zero or several matches: NB1008 with the candidates
    /// (pass --ios-ref or NB_MICROSOFT_IOS_DLL), never the newest by guess.</summary>
    public static string IosReferenceAssembly(string targetFramework) =>
        IosReferenceAssembly(targetFramework, Root(), Environment.GetEnvironmentVariable("NB_MICROSOFT_IOS_DLL"));

    internal static string IosReferenceAssembly(string targetFramework, string root, string? env)
    {
        if (!string.IsNullOrEmpty(env))
            return File.Exists(env) ? env : throw new ToolchainException($"NB1008: NB_MICROSOFT_IOS_DLL names {env}, which does not exist");
        var m = IosTfm().Match(targetFramework);
        if (!m.Success)
            throw new ToolchainException($"NB1008: '{targetFramework}' is not an iOS target framework (net<version>-ios[<iOS SDK version>])");
        var packs = Path.Combine(root, "packs");
        var prefix = $"Microsoft.iOS.Ref.net{m.Groups[1].Value}_";
        var dirs = Directory.Exists(packs)
            ? Directory.GetDirectories(packs, prefix + "*").Where(d => !m.Groups[2].Success || Path.GetFileName(d) == prefix + m.Groups[2].Value)
                .OrderBy(x => x, StringComparer.Ordinal).ToList()
            : new List<string>();
        var dlls = dirs.SelectMany(d => Directory.GetDirectories(d).OrderBy(x => x, StringComparer.Ordinal))
            .Select(v => Path.Combine(v, "ref", "net" + m.Groups[1].Value, "Microsoft.iOS.dll")).Where(File.Exists).ToList();
        if (dlls.Count == 1) return dlls[0];
        var what = m.Groups[2].Success ? prefix + m.Groups[2].Value : prefix + "*";
        if (dlls.Count == 0)
            throw new ToolchainException($"NB1008: the iOS reference pack for {targetFramework} ({what}) is not installed in {packs}; " +
                "set DOTNET_ROOT to the .NET SDK with the iOS workload, pass --tfm for an installed one, or --ios-ref / NB_MICROSOFT_IOS_DLL");
        throw new ToolchainException($"NB1008: {dlls.Count} iOS reference packs match {targetFramework} in {packs} (" +
            string.Join(", ", dlls.Select(d => Path.GetRelativePath(packs, d))) + "); name one with a platform version in --tfm, or pass --ios-ref / NB_MICROSOFT_IOS_DLL");
    }
}

/// <summary>The SDK, a pack or a tool nbtool needs could not be located; the message starts with the NB code.</summary>
public sealed class ToolchainException(string message) : Exception(message);
