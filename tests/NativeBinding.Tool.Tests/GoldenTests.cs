using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// Generated Swift and C# for the toy library, Shapes.swift and the Mini, Rules, ObjcKit (Objective-C source target) and
/// BinKit (binary targets) fixtures compared byte for byte with
/// checked-in files. Regenerate after an intended change with UPDATE_GOLDEN=1 dotnet test.
/// </summary>
public class GoldenTests
{
    [Theory]
    [InlineData("ToyLib")]
    [InlineData("Shapes")]
    [InlineData("Mini")]
    [InlineData("Rules")]
    [InlineData("ObjcKit")]
    [InlineData("BinKit")]
    public void MatchesGolden(string lib)
    {
        var g = Fixtures.Generate(lib);
        var files = new Dictionary<string, string>
        {
            ["Wrapper.swift"] = g.WrapperSwift,
            ["ApiDefinition.cs"] = g.ApiDefinition,
            ["StructsAndEnums.cs"] = g.StructsAndEnums,
            ["report.txt"] = Program.ReportText(g),
        };
        var dir = Fixtures.GoldenDir(lib);
        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(dir);
            foreach (var (n, c) in files) File.WriteAllText(Path.Combine(dir, n), c);
        }
        foreach (var (n, c) in files)
        {
            var path = Path.Combine(dir, n);
            Assert.True(File.Exists(path), "golden file missing: " + path + " (run with UPDATE_GOLDEN=1)");
            Assert.Equal(File.ReadAllText(path), c);
        }
    }
}

public class DeterminismTests
{
    [Theory]
    [InlineData("ToyLib")]
    [InlineData("Shapes")]
    [InlineData("Mini")]
    [InlineData("Rules")]
    [InlineData("ObjcKit")]
    [InlineData("BinKit")]
    public void TwoRunsGiveIdenticalBytes(string lib)
    {
        // separate reads and separate generator instances: no shared state, no clock, no hash-order dependence
        var a = Fixtures.Generate(lib);
        var b = Fixtures.Generate(lib);
        Assert.Equal(a.WrapperSwift, b.WrapperSwift);
        Assert.Equal(a.ApiDefinition, b.ApiDefinition);
        Assert.Equal(a.StructsAndEnums, b.StructsAndEnums);
        Assert.Equal(Program.ReportText(a), Program.ReportText(b));
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(a.WrapperSwift + a.ApiDefinition)),
                     System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(b.WrapperSwift + b.ApiDefinition)));
    }
}
