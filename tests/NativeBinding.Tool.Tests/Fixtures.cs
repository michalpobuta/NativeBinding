using System.Runtime.CompilerServices;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Generation;
using NativeBinding.Tool.Platform;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// API dumps produced by swift-api-digester / swift-symbolgraph-extract (Xcode 26.4) for reference/toy/ToyLib and
/// reference/shapes/Shapes.swift and tests/fixtures/*Pkg, checked in so the tests run without Xcode. Absolute paths
/// are scrubbed. Rules also has its generated Objective-C header (Rules-Swift.h), the source of @objc enum values.
/// </summary>
public static class Fixtures
{
    public static string TestDir([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
    public static string Dir(string lib) => Path.Combine(TestDir(), "Fixtures", lib);
    public static string GoldenDir(string lib) => Path.Combine(TestDir(), "Golden", lib);

    static readonly Lazy<PlatformTypes> platform = new(() => new PlatformTypes(PlatformTypes.DefaultAssemblyPath()));
    public static PlatformTypes Platform => platform.Value;

    /// <summary>Modules of a fixture: modules.txt for a fixture of several modules (BinKit), else the fixture's name.</summary>
    public static List<string> ModulesOf(string lib) =>
        File.Exists(Path.Combine(Dir(lib), "modules.txt"))
            ? File.ReadAllLines(Path.Combine(Dir(lib), "modules.txt")).Where(l => l.Length > 0).ToList()
            : new() { lib };

    public static ApiModule Module(string lib) => Module(lib, lib);

    public static ApiModule Module(string lib, string module) =>
        ApiReader.Read(module, File.ReadAllText(Path.Combine(Dir(lib), module + ".api.json")),
            File.ReadAllText(Path.Combine(Dir(lib), module + ".symbols.json")),
            File.Exists(Path.Combine(Dir(lib), module + "-Swift.h")) ? File.ReadAllText(Path.Combine(Dir(lib), module + "-Swift.h")) : null,
            File.Exists(Path.Combine(Dir(lib), module + ".cenums.json")) ? File.ReadAllText(Path.Combine(Dir(lib), module + ".cenums.json")) : null);

    public static GenResult Generate(string lib, Action<GenOptions>? configure = null)
    {
        var mods = ModulesOf(lib);
        var o = new GenOptions { Id = lib, Modules = mods };
        // classes the fixture's linked binaries defined (written by the pipeline for Objective-C/binary modules)
        var defined = Path.Combine(Dir(lib), "defined-classes.txt");
        if (File.Exists(defined)) o.DefinedObjcClasses = File.ReadAllLines(defined).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        configure?.Invoke(o);
        return new Generator(mods.Select(m => Module(lib, m)).ToList(), o, Platform).Generate();
    }

    public static Decl Find(ApiModule m, string path)
    {
        var parts = path.Split('/');
        IEnumerable<Decl> level = m.Decls;
        Decl? cur = null;
        foreach (var p in parts)
        {
            cur = level.First(d => d.PrintedName == p || d.Name == p);
            level = cur.Members;
        }
        return cur!;
    }
}
