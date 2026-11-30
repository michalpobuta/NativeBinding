using NativeBinding.Tool.Build;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>Pipeline decisions that need no Xcode (found with the binary / Objective-C SDK measurement).</summary>
public class PipelineTests
{
    [Fact]
    public void NoSwiftModuleFailsClosed()
    {
        var reason = Pipeline.NoModulesReason(Array.Empty<string>(), new[] { "GoogleMaps" });
        Assert.NotNull(reason);
        Assert.Contains("GoogleMaps", reason);
        Assert.Contains("--modules", reason);
        Assert.Null(Pipeline.NoModulesReason(new[] { "Mantis" }, new[] { "Mantis" }));
    }

    const string Sim = "/dd/Build/Products/Debug-iphonesimulator/PackageFrameworks/Dep.framework";
    const string Dev = "/dd/Build/Products/Debug-iphoneos/PackageFrameworks/Dep.framework";

    [Fact]
    public void DependencyXcframeworkKeepsBothSlices()
    {
        // OneSignal 5.8.1 with --slice both: the device pass used to recreate Dep.xcframework from the device slice only
        var args = Pipeline.ExtraXcframeworkArgs(new[] { Sim, Dev }, "Debug-iphoneos", wantsSimulator: true, "/out/Dep.xcframework");
        Assert.Equal(new[] { "-create-xcframework", "-framework", Sim, "-framework", Dev, "-output", "/out/Dep.xcframework" }, args);
    }

    [Fact]
    public void DependencyXcframeworkSimulatorOnlyAndDeviceOnly()
    {
        Assert.Equal(new[] { "-create-xcframework", "-framework", Sim, "-output", "/o" },
            Pipeline.ExtraXcframeworkArgs(new[] { Sim }, "Debug-iphonesimulator", wantsSimulator: true, "/o"));
        // --slice device: the API is read from a simulator build, but the packaged frameworks are device-only
        Assert.Equal(new[] { "-create-xcframework", "-framework", Dev, "-output", "/o" },
            Pipeline.ExtraXcframeworkArgs(new[] { Sim, Dev }, "Debug-iphoneos", wantsSimulator: false, "/o"));
    }

    [Fact]
    public void DigesterLoadFailureFailsClosed()
    {
        // Firebase 13.2.0: the digester could not load FirebaseAuth and still wrote a dump without declarations
        const string log = "$ xcrun swift-api-digester -dump-sdk -module FirebaseAuth\n\n" +
            "/x/checkouts/firebase-ios-sdk/FirebaseCore/Extension/FIRAppInternal.h:20:9: error: 'FirebaseCore/FIRApp.h' file not found\n" +
            "<unknown>:0: error: could not build Objective-C module 'FirebaseCoreExtension'\nFailed to load module: FirebaseAuth\n";
        Assert.Equal("swift-api-digester could not load module FirebaseAuth: FIRAppInternal.h:20:9: error: 'FirebaseCore/FIRApp.h' file not found",
            Pipeline.DigesterLoadFailure(log, "FirebaseAuth"));
        Assert.Null(Pipeline.DigesterLoadFailure("$ xcrun swift-api-digester -dump-sdk -module Mantis\n\n", "Mantis"));
    }
}
