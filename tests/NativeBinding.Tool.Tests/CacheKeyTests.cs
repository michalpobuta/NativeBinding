using NativeBinding.Tool.Integration;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>The cache key of the MSBuild integration: every input that changes the output changes it; nothing else does.</summary>
public class CacheKeyTests
{
    static CacheKeyInputs Baseline() => new()
    {
        ToolHash = "aa11", Id = "Mantis", Source = "git", Package = "https://github.com/guoyingtao/Mantis", Revision = "3.1.1",
        Products = new[] { "Mantis" }, MinIOS = "17.0", TargetFramework = "net10.0-ios", Slice = "simulator",
        Xcode = "26.4 (17E192)", Swift = "Apple Swift version 6.3 effective-5.10 (swiftlang-6.3.0.123.5 clang-2100.0.123.102)",
        DotnetSdk = "10.0.303", IosPack = "26.4.10259", Configuration = "Release",
        Pins = "3b1c0f6f8a4f0e7d0f0a2a1c9e4a8f7b6c5d4e3f2a1b0c9d8e7f6a5b4c3d2e1f",
    };

    public static TheoryData<string> Changes() => new()
    {
        "tool", "id", "source", "package", "revision", "products", "minIOS", "tfm", "slice", "xcode", "swift", "sdk", "iosPack",
        "configuration", "pins",
    };

    static CacheKeyInputs Change(string what) => what switch
    {
        "tool" => Baseline() with { ToolHash = "bb22" },
        "id" => Baseline() with { Id = "Crop" },
        "source" => Baseline() with { Source = "path" },
        "package" => Baseline() with { Package = "https://github.com/someone-else/Mantis" },
        "revision" => Baseline() with { Revision = "3.1.2" },
        "products" => Baseline() with { Products = new[] { "Mantis", "MantisExtras" } },
        "minIOS" => Baseline() with { MinIOS = "16.0" },
        "tfm" => Baseline() with { TargetFramework = "net11.0-ios" },
        "slice" => Baseline() with { Slice = "device" },
        "xcode" => Baseline() with { Xcode = "26.4 (17E200)" },
        "swift" => Baseline() with { Swift = "Apple Swift version 6.3.1" },
        "sdk" => Baseline() with { DotnetSdk = "10.0.304" },
        "iosPack" => Baseline() with { IosPack = "26.4.10300" },
        "configuration" => Baseline() with { Configuration = "Debug" },
        "pins" => Baseline() with { Pins = "unresolved" },
        _ => throw new ArgumentException(what),
    };

    [Theory]
    [MemberData(nameof(Changes))]
    public void EveryInputChangesTheKey(string what)
    {
        Assert.NotEqual(Baseline().Hash(), Change(what).Hash());
        Assert.NotEqual(Baseline().EntryName(), Change(what).EntryName());
    }

    [Fact]
    public void KeyIsStable() => Assert.Equal(Baseline().Hash(), Baseline().Hash());

    [Fact]
    public void ProductOrderAndEquivalentSpellingsDoNotChangeTheKey()
    {
        var a = Baseline() with { Products = new[] { "A", "B" } };
        var b = Baseline() with { Products = new[] { "B", "A" } };
        Assert.Equal(a.Hash(), b.Hash());
        Assert.Equal(Baseline().Hash(), (Baseline() with { MinIOS = "17" }).Hash());
        Assert.Equal(Baseline().Hash(), (Baseline() with { TargetFramework = "NET10.0-iOS" }).Hash());
    }

    [Fact]
    public void LocalPackageContentChangesTheKeyButItsLocationAndBuildStateDoNot()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "nb-cachekey-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Make(string dir)
            {
                var pkg = Path.Combine(root, dir, "MyPkg");
                Directory.CreateDirectory(Path.Combine(pkg, "Sources", "My"));
                File.WriteAllText(Path.Combine(pkg, "Package.swift"), "// swift-tools-version:5.9\n");
                File.WriteAllText(Path.Combine(pkg, "Sources", "My", "My.swift"), "public func f() {}\n");
                return pkg;
            }
            var p1 = Make("one");
            var p2 = Make("two");
            var h = ContentHash.OfDirectory(p1);
            Assert.Equal(h, ContentHash.OfDirectory(p2));                       // same content elsewhere: same hash

            Directory.CreateDirectory(Path.Combine(p2, ".build", "debug"));   // build state is ignored
            File.WriteAllText(Path.Combine(p2, ".build", "debug", "x.o"), "obj");
            Directory.CreateDirectory(Path.Combine(p2, ".swiftpm"));
            File.WriteAllText(Path.Combine(p2, ".swiftpm", "state"), "s");
            File.WriteAllText(Path.Combine(p2, ".DS_Store"), "finder");
            Assert.Equal(h, ContentHash.OfDirectory(p2));

            File.WriteAllText(Path.Combine(p2, "Sources", "My", "My.swift"), "public func g() {}\n");   // edit
            var edited = ContentHash.OfDirectory(p2);
            Assert.NotEqual(h, edited);

            File.WriteAllText(Path.Combine(p1, "Sources", "My", "Other.swift"), "");                  // new file
            Assert.NotEqual(h, ContentHash.OfDirectory(p1));

            var p3 = Make("three");                                                                     // rename
            File.Move(Path.Combine(p3, "Sources", "My", "My.swift"), Path.Combine(p3, "Sources", "My", "Renamed.swift"));
            Assert.NotEqual(h, ContentHash.OfDirectory(p3));

            var k = Baseline() with { Source = "path", Package = "MyPkg", Revision = h };
            Assert.NotEqual(k.Hash(), (k with { Revision = edited }).Hash());
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("https://github.com/guoyingtao/Mantis", "Mantis")]
    [InlineData("https://github.com/auth0/Auth0.swift", "Auth0Swift")]
    [InlineData("https://github.com/stripe/stripe-ios-spm.git", "StripeIosSpm")]
    [InlineData("git@github.com:airbnb/lottie-ios.git", "LottieIos")]
    [InlineData("../fixtures/MiniPkg/", "MiniPkg")]
    public void IdIsDerivedFromTheLastSegment(string include, string id) => Assert.Equal(id, Declaration.DeriveId(include));

    [Theory]
    [InlineData("https://github.com/guoyingtao/Mantis||Mantis|", "Version is required")]
    [InlineData("https://github.com/guoyingtao/Mantis|3.1|Mantis|", "not an exact version")]
    [InlineData("https://github.com/guoyingtao/Mantis|>=3.1.1|Mantis|", "not an exact version")]
    [InlineData("https://github.com/guoyingtao/Mantis|3.1.1||", "Products is required")]
    [InlineData("https://github.com/guoyingtao/Mantis|3.1.1|Mantis|My-Id", "not a valid C# identifier")]
    [InlineData("does/not/exist||X|", "no Package.swift")]
    public void InvalidDeclarationsAreRejected(string raw, string message)
    {
        Assert.Null(Declaration.Parse(raw, AppContext.BaseDirectory, out var error));
        Assert.Contains(message, error);
    }

    [Fact]
    public void ValidDeclarationSortsProducts()
    {
        var d = Declaration.Parse("https://github.com/kean/Nuke|13.2.3|NukeUI;Nuke ; NukeExtensions|", "/", out var error);
        Assert.Null(error);
        Assert.Equal(new[] { "Nuke", "NukeExtensions", "NukeUI" }, d!.Products);
        Assert.Equal("Nuke", d.Id);
    }

    [Theory]
    [InlineData("iossimulator-arm64", "simulator")]
    [InlineData("ios-arm64", "device")]
    [InlineData("", "both")]
    public void SliceFollowsTheRuntimeIdentifier(string rid, string slice) => Assert.Equal(slice, Resolver.Slice(rid));

    [Fact]
    public void UnsupportedRuntimeIdentifierIsRejected() => Assert.Throws<NotSupportedException>(() => Resolver.Slice("iossimulator-x64"));

    [Fact]
    public void ToolchainIdentityIsReadWithoutStartingProcesses()
    {
        var dev = Toolchain.DeveloperDir();
        Assert.Matches(@"^\d+\.\d+.* \(\w+\)$", Toolchain.Xcode(dev));
        Assert.Contains("Swift version", Toolchain.Swift(dev));
    }

    [Fact]
    public void BuildHostVariablesAreRemovedFromChildProcesses()
    {
        foreach (var v in new[] { "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBuildLoadMicrosoftTargetsReadOnly", "MSBUILDUSESERVER",
                                  "MSBUILDFAILONDRIVEENUMERATINGWILDCARD", "_MSBUILDTLENABLED", "DOTNET_HOST_PATH" })
            Assert.True(Build.ProcessRunner.IsBuildHostVariable(v), v);
        foreach (var v in new[] { "PATH", "HOME", "DEVELOPER_DIR", "DOTNET_ROOT", "NUGET_PACKAGES", "HTTPS_PROXY" })
            Assert.False(Build.ProcessRunner.IsBuildHostVariable(v), v);
    }
}
