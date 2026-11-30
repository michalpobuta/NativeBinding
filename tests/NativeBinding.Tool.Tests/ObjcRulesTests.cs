using System.Text.Json.Nodes;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Build;
using NativeBinding.Tool.Generation;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// One test per rule for Objective-C/C and binary modules (docs/design-notes.md, "Objective-C and binary modules"), on
/// the ObjcKit fixture (tests/fixtures/ObjcPkg, an Objective-C source target) and the BinKit fixture (tests/fixtures/BinPkg,
/// binary targets built from our own Objective-C) and on the pipeline's pure helpers.
/// </summary>
public class ObjcRulesTests
{
    static readonly Lazy<GenResult> objc = new(() => Fixtures.Generate("ObjcKit"));
    static readonly Lazy<GenResult> bin = new(() => Fixtures.Generate("BinKit"));

    static ReportEntry Entry(GenResult g, string path) => g.Entries.Single(e => e.Path == path && e.Status != "excluded");

    // ---- module discovery

    [Fact]
    public void BinaryModuleNamesComeFromTopLevelModuleMapEntries()
    {
        // AppsFlyerLib.framework: the framework module plus an extension of it for the Swift header (not a module)
        const string map = "framework module AppsFlyerLib {\n    umbrella header \"AppsFlyerLib.h\"\n    export *\n    module * { export * }\n}\n\n" +
                           "module AppsFlyerLib.Swift {\n  header \"AppsFlyerLib-Swift.h\"\n  requires objc\n}\n";
        Assert.Equal(new[] { "AppsFlyerLib" }, Pipeline.TopLevelModules(map));
        Assert.Equal(new[] { "GoogleMaps" }, Pipeline.TopLevelModules("// c\nmodule GoogleMaps {\n  umbrella header \"GoogleMaps.h\"\n  module * { export * }\n  link \"z\"\n}\n"));
        Assert.Equal(new[] { "A", "B" }, Pipeline.TopLevelModules("module A [system] { header \"a.h\" }\nmodule B { explicit module C { header \"c.h\" } }"));
    }

    [Fact]
    public void ForwardingTargetIsRecognisedByAnEmptyDump()
    {
        // GoogleMapsTarget / OneSignalFrameworkWrapper / BinKitWrapper: only imports and declarations of other modules
        const string empty = """{"ABIRoot":{"kind":"Root","children":[{"kind":"Import","name":"GoogleMaps","moduleName":"GoogleMapsTarget"},{"kind":"TypeAlias","name":"__Int8x8_t","moduleName":"__ObjC"}]}}""";
        const string own = """{"ABIRoot":{"kind":"Root","children":[{"kind":"TypeDecl","name":"OKGreeter","moduleName":"ObjcKit"}]}}""";
        Assert.Equal(0, Pipeline.OwnDeclarationCount(empty, "GoogleMapsTarget"));
        Assert.Equal(1, Pipeline.OwnDeclarationCount(own, "ObjcKit"));
    }

    [Fact]
    public void DiscoveredBinaryModulesAreTheFixtureModules()
    {
        Assert.Equal(new[] { "BKStatic", "BKDynamic" }, Fixtures.ModulesOf("BinKit"));
        Assert.Contains("BKStatic.BKEntry", bin.Value.Entries.Select(e => e.Module + "." + e.Path));
    }

    [Fact]
    public void HeaderSearchPathsFollowSwiftPM()
    {
        // Firebase: public headers + headerSearchPath("../../") relative to the target directory
        var man = JsonNode.Parse("""
            {"targets":[
              {"name":"FirebaseCore","type":"regular","path":"FirebaseCore/Sources","publicHeadersPath":"Public",
               "settings":[{"tool":"c","kind":{"headerSearchPath":{"_0":"../../"}}}]},
              {"name":"Kit","type":"regular"},
              {"name":"Bin","type":"binary","path":"Bin.xcframework"}]}
            """)!;
        Assert.Equal(new[] { "/pkg/FirebaseCore/Sources/Public", "/pkg", "/pkg/Sources/Kit/include" }, Pipeline.TargetHeaderPaths(man, "/pkg"));
    }

    [Fact]
    public void WrapperLinksWithObjCOnlyForObjectiveCModules()
    {
        var swiftOnly = Pipeline.WrapperManifest("NBMantis", "17.0", ".package(path: \"../src/X\")", ".product(name: \"X\", package: \"X\")", objcLinkage: false);
        var objcLinked = Pipeline.WrapperManifest("NBBinKit", "17.0", ".package(path: \"../src/X\")", ".product(name: \"X\", package: \"X\")", objcLinkage: true);
        Assert.DoesNotContain("-ObjC", swiftOnly);
        Assert.Contains("targets: [.target(name: \"NBMantis\", dependencies: [.product(name: \"X\", package: \"X\")])]", swiftOnly);
        Assert.Contains("linkerSettings: [.unsafeFlags([\"-Xlinker\", \"-ObjC\"])]", objcLinked);
    }

    [Fact]
    public void ExtensionSymbolGraphsAreMerged()
    {
        var dir = Directory.CreateTempSubdirectory("nbtest-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "M.symbols.json"), """{"symbols":[{"identifier":{"precise":"s:a"}}]}""");
            File.WriteAllText(Path.Combine(dir, "M@Other.symbols.json"), """{"symbols":[{"identifier":{"precise":"s:a"}},{"identifier":{"precise":"s:b"}}]}""");
            Pipeline.MergeExtensionSymbols(Path.Combine(dir, "M.symbols.json"), new() { Path.Combine(dir, "M@Other.symbols.json") });
            var ids = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "M.symbols.json")))!["symbols"]!.AsArray().Select(s => s!["identifier"]!["precise"]!.GetValue<string>());
            Assert.Equal(new[] { "s:a", "s:b" }, ids);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- API reading

    [Fact]
    public void AsyncTwinOfACompletionHandlerIsBoundThroughTheCompletionForm()
    {
        var g = Fixtures.Find(Fixtures.Module("ObjcKit"), "OKGreeter");
        var twins = g.Members.Where(m => m.Usr == "c:objc(cs)OKGreeter(im)fetchValueWithCompletion:").ToList();
        Assert.Single(twins);
        Assert.Equal("fetchValue(completion:)", twins[0].PrintedName);
        Assert.False(twins[0].Sym!.IsAsync);
        Assert.Contains("[Export (\"nb_fetchValueWithCompletion:\")]", objc.Value.ApiDefinition);
    }

    [Fact]
    public void ClangCallableWithoutSymbolGetsOneFromTheDigester()
    {
        // BKStaticVersion of a submodule is missing from swift-symbolgraph-extract's output
        Assert.Equal("emitted", Entry(bin.Value, "BKStaticVersion()").Status);
    }

    // ---- generation

    [Fact]
    public void ClassNotImplementedByTheLinkedBinariesIsSkipped()
    {
        Assert.Equal("declared in a header, implemented in no binary the products link", Entry(bin.Value, "BKGhost").Reason);
        // without the list (emit, no linked binaries known) the class is bound
        var unchecked_ = Fixtures.Generate("BinKit", o => o.DefinedObjcClasses = null);
        Assert.Equal("emitted", Entry(unchecked_, "BKGhost").Status);
    }

    [Fact]
    public void ObjectiveCProtocolIsBoundUnderItsRuntimeName()
    {
        Assert.Contains("[Protocol (Name = \"OKGreeterDelegate\"), Model]", objc.Value.ApiDefinition);
    }

    [Fact]
    public void InheritedInitializersOfObjectiveCClassesAreFactoriesNamedAfterTheClass()
    {
        Assert.Equal("emitted", Entry(objc.Value, "OKCounterView.init(frame:)").Status);
        Assert.Contains("@objc(nb_OKCounterView_createWithFrame:)", objc.Value.WrapperSwift);
        Assert.Contains("public static func nbs_create_OKCounterView(", objc.Value.WrapperSwift);
        Assert.Contains("OKCounterView Create (global::CoreGraphics.CGRect frame);", objc.Value.ApiDefinition);
    }

    [Fact]
    public void NSOptionsAreRawIntegers()
    {
        Assert.Contains("nuint Flags { get; set; }", objc.Value.ApiDefinition);
        Assert.Contains("get { ObjcKit.OKFlags.bold.rawValue }", objc.Value.WrapperSwift);
        Assert.Contains("self.flags = ObjcKit.OKFlags(rawValue: newValue)", objc.Value.WrapperSwift);
    }

    [Fact]
    public void StaticRequirementsAreReachedThroughAMetatypeBox()
    {
        Assert.Contains("let inner: any ObjcKit.OKService.Type", objc.Value.WrapperSwift);
        Assert.Contains("OKServiceType Service ();", objc.Value.ApiDefinition);
        Assert.Equal("emitted", Entry(objc.Value, "OKService.serviceName()").Status);
        Assert.Equal("emitted", Entry(objc.Value, "OKService.twice(_:)").Status);
    }

    [Fact]
    public void BlockReturningAnArrayIsSkipped()
    {
        Assert.Equal("closure returning an array of strings (no rule in bgen trampolines)", Entry(objc.Value, "OKGreeter.countWords(_:)").Reason);
    }

    [Fact]
    public void GeneratedCompletionParameterDoesNotCollide()
    {
        Assert.Equal("completion", Generator.CompletionName(new() { "string topic" }));
        Assert.Equal("nbCompletion", Generator.CompletionName(new() { "string toTopic", "[NullAllowed] global::System.Action<global::Foundation.NSError> completion" }));
    }

    [Fact]
    public void NestedTypeInheritsTheAvailabilityOfItsParent()
    {
        var parent = new Decl { Kind = "TypeDecl", DeclKind = "Struct", Name = "AuthStateChangesSequence", IntroIOS = "18.0" };
        var nested = new Decl { Kind = "TypeDecl", DeclKind = "Struct", Name = "Iterator", Parent = parent };
        Assert.Equal("@available(iOS 18.0, *)", Generator.TypeAvailability(nested, "17.0"));
        Assert.Null(Generator.TypeAvailability(nested, "18.0"));
    }

    [Fact]
    public void ObjectiveCShapesOfTheFixtureAreBound()
    {
        foreach (var p in new[] { "OKGreeter.shout(_:)", "OKGreeter.loadName(_:)", "OKGreeter.transform(_:with:completion:)", "OKGreeter.makeUppercaser()",
                                  "OKGreeterDelegate.greeter(_:nameFor:)", "OKAdd(_:_:)", "OKVersion", "OK_MAGIC", "OK_NAME", "OKPointMake(_:_:)" })
            Assert.Equal("emitted", Entry(objc.Value, p).Status);
        Assert.Equal("generic type", Entry(objc.Value, "OKBox").Reason);
    }
}
