using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace NativeBinding.Tool.Android;

/// <summary>
/// Loads Xamarin.Android.Tools.Bytecode.dll and protobuf-net.dll from the developer's installed .NET for Android SDK pack
/// (packs/Microsoft.Android.Sdk.&lt;host&gt;/&lt;version&gt;/tools under the dotnet root) instead of shipping copies:
/// the version the build passes (--android-pack-version, the app's $(AndroidNETSdkVersion)) when set, else the newest
/// installed. Nothing of the pack is redistributed with NativeBinding.Build.
/// </summary>
static class AndroidPackLoader
{
    static readonly string[] Names = { "Xamarin.Android.Tools.Bytecode", "protobuf-net" };
    public static string? PackVersion;

    [ModuleInitializer]
    internal static void Install() => AssemblyLoadContext.Default.Resolving += Resolve;

    static Assembly? Resolve(AssemblyLoadContext ctx, AssemblyName name)
    {
        if (!Names.Contains(name.Name, StringComparer.Ordinal)) return null;
        var dir = ToolsDir();
        var path = dir == null ? null : Path.Combine(dir, name.Name + ".dll");
        if (path == null || !File.Exists(path))
            throw new FileNotFoundException($"{name.Name}.dll was not found in an installed .NET for Android SDK pack " +
                $"({AndroidHost.AndroidSdkPack(AndroidHost.Current)} under {DotnetRoot()}); the Android workload is required");
        return ctx.LoadFromAssemblyPath(path);
    }

    /// <summary>The dotnet root of the running runtime (shared/Microsoft.NETCore.App/&lt;v&gt;/ is three levels down).</summary>
    public static string DotnetRoot() => Platform.DotnetSdk.Root();

    public static string? ToolsDir()
    {
        var pack = AndroidHost.AndroidSdkPackDir(DotnetRoot(), AndroidHost.Current, string.IsNullOrEmpty(PackVersion) ? null : PackVersion)
                   ?? AndroidHost.AndroidSdkPackDir(DotnetRoot(), AndroidHost.Current);
        return pack == null ? null : Path.Combine(pack, "tools");
    }
}
