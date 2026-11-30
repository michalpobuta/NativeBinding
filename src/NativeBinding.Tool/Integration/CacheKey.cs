using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NativeBinding.Tool.Integration;

/// <summary>
/// Everything that changes the generated binding (and nothing else). The key is the SHA-256 of the canonical text
/// <see cref="Canonical"/>; a cache entry is the directory <c>&lt;Id&gt;-&lt;first 20 hex digits&gt;</c>.
/// Deliberately not part of the key: the app (name, directory, obj/bin, configuration), the cache location, the
/// absolute location of a local package (only its directory name and content), the order of the products
/// (they are sorted before generation), time and environment variables other than TOOLCHAINS.
/// </summary>
public sealed record CacheKeyInputs
{
    public const string Format = "nativebinding-cache-v1";
    public required string ToolHash { get; init; }
    public required string Id { get; init; }
    /// <summary>"git" or "path".</summary>
    public required string Source { get; init; }
    /// <summary>git: the URL. path: the package directory name.</summary>
    public required string Package { get; init; }
    /// <summary>git: the exact version. path: the content hash of the package directory.</summary>
    public required string Revision { get; init; }
    public required IReadOnlyList<string> Products { get; init; }
    public required string MinIOS { get; init; }
    public required string TargetFramework { get; init; }
    /// <summary>"simulator", "device" or "both".</summary>
    public required string Slice { get; init; }
    public required string Xcode { get; init; }
    public required string Swift { get; init; }
    public required string DotnetSdk { get; init; }
    public required string IosPack { get; init; }
    /// <summary>Native build configuration, "Debug" or "Release" (review A2).</summary>
    public required string Configuration { get; init; }
    /// <summary>SHA-256 of the pins the graph was built with (<see cref="Pins.Hash"/>, review A3); "unresolved" only names the
    /// lock of a generation whose pins are not known before it runs (no lock record).</summary>
    public required string Pins { get; init; }
    /// <summary>`Modules` item metadata (explicit modules to wrap, in item order); empty: discovery.</summary>
    public IReadOnlyList<string> Modules { get; init; } = Array.Empty<string>();
    /// <summary>`SwiftAdditions`: content hash of the additions (<see cref="AdditionsSource.Hash"/>: relative paths and
    /// bytes); empty when the declaration has none, and then the key text has no line for it (keys of declarations without
    /// additions are unchanged).</summary>
    public string Additions { get; init; } = "";

    public string Canonical() => string.Concat(new[]
    {
        ("format", Format), ("tool", ToolHash), ("id", Id), ("source", Source), ("package", Package), ("revision", Revision),
        ("products", string.Join(";", Products.OrderBy(p => p, StringComparer.Ordinal))), ("minIOS", NormalizeVersion(MinIOS)),
        ("targetFramework", TargetFramework.ToLowerInvariant()), ("slice", Slice), ("xcode", Xcode), ("swift", Swift),
        ("dotnetSdk", DotnetSdk), ("iosPack", IosPack), ("configuration", Configuration), ("pins", Pins), ("modules", string.Join(";", Modules)),
    }.Concat(Additions.Length > 0 ? new[] { ("additions", Additions) } : Array.Empty<(string, string)>())
     .Select(kv => kv.Item1 + "=" + kv.Item2.Replace("\n", " ") + "\n"));

    public string Hash() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical()))).ToLowerInvariant();

    public string EntryName() => Id + "-" + Hash()[..20];

    /// <summary>"17" and "17.0" are the same deployment target.</summary>
    public static string NormalizeVersion(string v) =>
        Version.TryParse(v.Contains('.') ? v : v + ".0", out var p) ? $"{p.Major}.{Math.Max(p.Minor, 0)}" : v.Trim();
}

public static class ContentHash
{
    /// <summary>Directory names that are build state, not package content (the pipeline does not copy them either).</summary>
    static readonly HashSet<string> Skip = new(StringComparer.Ordinal) { ".build", ".swiftpm", ".git", ".DS_Store" };

    /// <summary>SHA-256 over the sorted relative paths and contents of a package directory.</summary>
    public static string OfDirectory(string root)
    {
        var files = new List<(string rel, string full)>();
        Walk(root, "", files);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (rel, full) in files.OrderBy(f => f.rel, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(rel + "\0"));
            var fi = new FileInfo(full);
            if (fi.LinkTarget != null) sha.AppendData(Encoding.UTF8.GetBytes("link:" + fi.LinkTarget));
            else sha.AppendData(SHA256.HashData(File.ReadAllBytes(full)));
            sha.AppendData("\n"u8);
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    static void Walk(string dir, string rel, List<(string, string)> files)
    {
        foreach (var f in Directory.GetFiles(dir))
        {
            var n = Path.GetFileName(f);
            if (!Skip.Contains(n)) files.Add((rel + n, f));
        }
        foreach (var d in Directory.GetDirectories(dir))
        {
            var n = Path.GetFileName(d);
            if (Skip.Contains(n)) continue;
            if (new DirectoryInfo(d).LinkTarget is { } target) { files.Add((rel + n + "/", d)); continue; }
            Walk(d, rel + n + "/", files);
        }
    }

    public static string OfFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}

/// <summary>Xcode and Swift identity read from files: no process is started (a cache hit must not start xcodebuild or swift).</summary>
public static class Toolchain
{
    public static string DeveloperDir()
    {
        var env = Environment.GetEnvironmentVariable("DEVELOPER_DIR");
        if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
        try
        {
            var link = new FileInfo("/var/db/xcode_select_link").LinkTarget;
            if (!string.IsNullOrEmpty(link)) return Path.GetFullPath(link);
        }
        catch (IOException) { }
        return "/Applications/Xcode.app/Contents/Developer";
    }

    /// <summary>"26.4 (17E192)" from Xcode.app/Contents/version.plist.</summary>
    public static string Xcode(string developerDir)
    {
        var plist = Path.Combine(developerDir, "..", "version.plist");
        if (!File.Exists(plist)) return "unknown (no version.plist at " + developerDir + ")";
        var text = File.ReadAllText(plist);
        return $"{PlistString(text, "CFBundleShortVersionString")} ({PlistString(text, "ProductBuildVersion")})";
    }

    /// <summary>The compiler version line the toolchain wrote into its own .swiftinterface files, plus TOOLCHAINS.</summary>
    public static string Swift(string developerDir)
    {
        var toolchains = Environment.GetEnvironmentVariable("TOOLCHAINS") ?? "";
        var lib = Path.Combine(developerDir, "Toolchains", "XcodeDefault.xctoolchain", "usr", "lib", "swift", "iphonesimulator");
        string version = "unknown";
        if (Directory.Exists(lib))
        {
            var iface = Directory.GetDirectories(lib, "*.swiftmodule").OrderBy(x => x, StringComparer.Ordinal)
                .SelectMany(d => Directory.GetFiles(d, "*.swiftinterface").OrderBy(x => x, StringComparer.Ordinal)).FirstOrDefault();
            if (iface != null)
                foreach (var line in File.ReadLines(iface).Take(5))
                    if (line.StartsWith("// swift-compiler-version:", StringComparison.Ordinal)) { version = line[26..].Trim(); break; }
        }
        return toolchains.Length > 0 ? $"{version}; TOOLCHAINS={toolchains}" : version;
    }

    static string PlistString(string plist, string key)
    {
        var m = Regex.Match(plist, $@"<key>{Regex.Escape(key)}</key>\s*<string>([^<]*)</string>");
        return m.Success ? m.Groups[1].Value : "?";
    }
}
