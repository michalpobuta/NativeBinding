using NativeBinding.Tool.Platform;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>The standalone commands' SDK lookup (Platform/DotnetSdk.cs): the iOS reference pack comes from the dotnet root
/// for the target framework; zero or several matches are NB1008, never a guess.</summary>
public class DotnetSdkTests
{
    static string Pack(string root, string dir, string version, string net)
    {
        var p = Path.Combine(root, "packs", dir, version, "ref", net);
        Directory.CreateDirectory(p);
        File.WriteAllText(Path.Combine(p, "Microsoft.iOS.dll"), "");
        return Path.Combine(p, "Microsoft.iOS.dll");
    }

    static string NewRoot() => Directory.CreateTempSubdirectory("nb-sdk-").FullName;

    [Fact]
    public void One_installed_pack_is_used_for_a_target_framework_without_platform_version()
    {
        var root = NewRoot();
        try
        {
            var dll = Pack(root, "Microsoft.iOS.Ref.net11.0_27.2", "27.2.11039", "net11.0");
            Pack(root, "Microsoft.iOS.Ref.net10.0_26.4", "26.4.10259", "net10.0");
            Assert.Equal(dll, DotnetSdk.IosReferenceAssembly("net11.0-ios", root, null));
            Assert.Equal(dll, DotnetSdk.IosReferenceAssembly("net11.0-ios27.2", root, null));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Missing_or_ambiguous_packs_are_NB1008()
    {
        var root = NewRoot();
        try
        {
            var none = Assert.Throws<ToolchainException>(() => DotnetSdk.IosReferenceAssembly("net11.0-ios", root, null));
            Assert.StartsWith("NB1008:", none.Message);
            var a = Pack(root, "Microsoft.iOS.Ref.net11.0_27.2", "27.2.11039", "net11.0");
            var b = Pack(root, "Microsoft.iOS.Ref.net11.0_27.4", "27.4.11500", "net11.0");
            var two = Assert.Throws<ToolchainException>(() => DotnetSdk.IosReferenceAssembly("net11.0-ios", root, null));
            Assert.StartsWith("NB1008:", two.Message);
            Assert.Contains("2 iOS reference packs", two.Message);
            // a platform version in the target framework selects one of them
            Assert.Equal(b, DotnetSdk.IosReferenceAssembly("net11.0-ios27.4", root, null));
            Assert.Equal(a, DotnetSdk.IosReferenceAssembly("net11.0-ios27.2", root, null));
            // two pack versions of one iOS SDK are just as ambiguous
            Pack(root, "Microsoft.iOS.Ref.net11.0_27.2", "27.2.11100", "net11.0");
            Assert.StartsWith("NB1008:", Assert.Throws<ToolchainException>(() => DotnetSdk.IosReferenceAssembly("net11.0-ios27.2", root, null)).Message);
            Assert.StartsWith("NB1008:", Assert.Throws<ToolchainException>(() => DotnetSdk.IosReferenceAssembly("net11.0-android", root, null)).Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void NB_MICROSOFT_IOS_DLL_overrides_the_lookup_and_must_exist()
    {
        var root = NewRoot();
        try
        {
            var dll = Pack(root, "Elsewhere", "1", "net11.0");
            Assert.Equal(dll, DotnetSdk.IosReferenceAssembly("net11.0-ios", root, dll));
            Assert.StartsWith("NB1008:", Assert.Throws<ToolchainException>(() => DotnetSdk.IosReferenceAssembly("net11.0-ios", root, dll + ".missing")).Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Default_target_framework_is_the_running_runtime_version()
    {
        Assert.Equal($"net{Environment.Version.Major}.{Environment.Version.Minor}-ios", DotnetSdk.DefaultTargetFramework("ios"));
        Assert.Equal($"net{Environment.Version.Major}.{Environment.Version.Minor}-android", DotnetSdk.DefaultTargetFramework("android"));
    }
}
