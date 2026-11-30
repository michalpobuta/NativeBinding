using NativeBinding.Tool.Generation;
using Xunit;

namespace NativeBinding.Tool.Tests;

public class MappingTests
{
    static readonly GenResult Toy = Fixtures.Generate("ToyLib");
    static readonly GenResult Shapes = Fixtures.Generate("Shapes");
    static readonly GenResult Mini = Fixtures.Generate("Mini");

    static ReportEntry Entry(GenResult g, string path) => g.Entries.Single(e => e.Path == path && e.Status != "excluded" || e.Path == path && g.Entries.Count(x => x.Path == path) == 1);

    static void Has(GenResult g, string swiftOrCs) =>
        Assert.True(g.WrapperSwift.Contains(swiftOrCs) || g.ApiDefinition.Contains(swiftOrCs) || g.StructsAndEnums.Contains(swiftOrCs), "missing: " + swiftOrCs);

    [Theory]
    [InlineData("Service.c()", "tuple")]
    [InlineData("Service.d(_:)", "inout parameter")]
    [InlineData("Service.e(_:)", "generic method")]
    [InlineData("Service.h()", "SwiftUI view (opaque)")]
    [InlineData("Service.i()", "Combine / AsyncSequence type")]
    [InlineData("Service.j()", "Combine / AsyncSequence type")]
    [InlineData("Service.k(_:)", "metatype")]
    [InlineData("Service.m(_:)", "key path")]
    [InlineData("Service.n(values:)", "variadic parameter")]
    [InlineData("WithAssoc", "protocol with associated type")]
    [InlineData("Box", "generic type")]
    public void ShapesWithoutRuleAreSkippedWithReason(string path, string reason)
    {
        var e = Entry(Shapes, path);
        Assert.Equal("skipped", e.Status);
        Assert.Equal(reason, e.Reason);
    }

    [Fact]
    public void ShapesWithRuleAreEmitted()
    {
        foreach (var p in new[] { "Service.a(opt:arr:dict:set:)", "Service.b(handler:)", "Service.onChange", "Service.state", "Legacy.ping()", "Legacy.swiftOnly(_:)", "Store.get()", "UIThing.show()", "Config.retries", "Service.o(cb:)", "Service.p()" })
            Assert.Equal("emitted", Entry(Shapes, p).Status);
        // typealias Handler = (Result<Config, Error>) -> Void becomes (Config?, NSError?) -> Void
        Has(Shapes, "handler a0: @escaping (NBShapes_Config?, NSError?) -> Void");
        // Int? -> NSNumber
        Has(Shapes, "@objc(retries) public var nb_retries: NSNumber?");
        // actor: every method completes through a block
        Has(Shapes, "@objc(getWithCompletion:) public func nb_get(nbCompletion: @escaping (NBShapes_Config?) -> Void)");
        // @MainActor class: members are main-actor isolated in the wrapper too
        Has(Shapes, "@objc(show) @MainActor public func nb_show()");
        // async throwing closure: the .NET block gets a completion object as its last argument
        Has(Shapes, "@objc(oWithCb:) public func nb_o(cb a0: @escaping (Int, String, NBShapes_Completion) -> Void)");
        Has(Shapes, "void O (global::System.Action<nint, string, AsyncCompletion> cb);");
        // Box<Config> in a non-generic signature: a box for that instantiation; Box's own members report it
        Has(Shapes, "@objc(NBShapes_Box_Config)");
        Assert.Equal("bound only for the instantiation Box<Shapes.Config>", Entry(Shapes, "Box.value").Reason);
        // operators and extensions on external types are not part of the surface
        Assert.Equal("excluded", Shapes.Entries.Single(e => e.Path == "Service.==(_:_:)").Status);
    }

    [Fact]
    public void ToyStructEnumProtocolClassActor()
    {
        Has(Toy, "@objc(NBToyLib_ImageRequest)");
        Has(Toy, "@objc(initWithUrl:priority:) public convenience init(url a0: Foundation.URL, priority a1: NBToyLib_ImageRequest_Priority)");
        Has(Toy, "@objc(initWithUrl:) public convenience init(url a0: Foundation.URL)");   // default-argument overload
        Has(Toy, "[Native]\n\tpublic enum ImageRequestPriority : long");
        Has(Toy, "nonisolated init(_ target: NBToyLib_PipelineDelegate, weak: Bool)");
        Has(Toy, "nbIn_NBToyLib_PipelineDelegate(nbv, weak: true)");                        // weak delegate: adapter retained by the owner
        Has(Toy, "[NullAllowed, Export (\"delegate\", ArgumentSemantic.Weak)]");
        Has(Toy, "NSMapTable<AnyObject, NBToyLib_ImagePipeline>.weakToWeakObjects()");       // identity cache
        Has(Toy, "@objc(imageFor:completion:) public func nb_image(for a0: NBToyLib_ImageRequest, nbCompletion: @escaping (UIImage?, NSError?) -> Void)");
        Has(Toy, "@objc(isCachedWithKey:) public func nb_isCached(key a0: AnyHashable) -> Bool");   // Hashable generic -> existential
        Has(Toy, "[BaseType (typeof (global::UIKit.UIView), Name = \"_TtC6ToyLib9BadgeView\")]");
        Has(Toy, "extension ToyLib.BadgeView {");
        Has(Toy, "@objc(nb_count) @MainActor public var nb_count: Int");
        Has(Toy, "@objc(successFromCache) public var nb_successFromCache: NSNumber?");
        Has(Toy, "@objc(failureValue) public var nb_failureValue: NSError?");
        Assert.Equal("emitted", Entry(Toy, "LoadResult.failure").Status);
        Assert.StartsWith("no factory", Entry(Toy, "LoadResult.failure").Reason);
        Assert.Equal(2, Entry(Toy, "BadgeView.bump(by:)").Variants);
    }

    [Fact]
    public void NestedStructPropertiesWriteThroughTheParent()
    {
        // Engine.config (class owner) -> Config.appearance (struct owner) -> Appearance.colors
        Has(Mini, "get { NBMini_Config(nbGet: { [self] in self.inner.config }, nbSet: { [self] nbv in self.inner.config = nbv }) }");
        Has(Mini, "get { NBMini_Appearance(nbGet: { [self] in self.inner.appearance }, nbSet: { [self] nbv in self.inner.appearance = nbv }) }");
        Has(Mini, "get { NBMini_Colors(nbGet: { [self] in self.inner.colors }, nbSet: { [self] nbv in self.inner.colors = nbv }) }");
        // a let property has no setter, so no write-through
        Has(Mini, "@objc(id) public var nb_id: Int {\n        get { self.inner.id }\n    }");
    }

    [Fact]
    public void ThrowsFailableResultOptionalsAmbiguity()
    {
        Has(Mini, "@objc(runWithTimes:error:) public func nb_run(times a0: Int) throws -> NSNumber");
        Has(Mini, "global::Foundation.NSNumber Run (nint times, out global::Foundation.NSError error);");
        Has(Mini, "@objc(createWithCode:) public static func nbs_create(code a0: Int) -> NBMini_Config?");
        Has(Mini, "completion a1: @escaping (String?, NSError?) -> Void");
        Has(Mini, "public func nb_maybe(_ a0: NSNumber?) -> NSNumber?");
        Assert.DoesNotContain("nb_present(from a0: UIViewController) {", Mini.WrapperSwift);
        Assert.Equal("array of Shade", Entry(Mini, "Engine.shades()").Reason);
        // [EngineObserver] out of the library: elements are handed out as Any (a .NET implementation comes back as itself)
        Assert.Equal("emitted", Entry(Mini, "Engine.observers()").Status);
        Has(Mini, "@objc(observers) public func nb_observers() -> [Any] {");
        Has(Mini, "return nbOutArray_NBMini_EngineObserver(nbr)");
        Assert.Equal(3, Entry(Mini, "Engine.make(name:retries:)").Variants);
    }

    [Fact]
    public void ProtocolDefaultsBecomeOptionalAndValuesNeedALiveTarget()
    {
        Has(Mini, "@objc(engineDidStart:) optional func nb_engineDidStart(_ a0: NBMini_Engine)");
        // not implemented in .NET: the protocol extension's default runs (A12)
        Has(Mini, "if nbt.nb_engineDidStart?(NBMini_Engine.wrap(engine)) == nil { NBMini_EngineObserver_Defaults(self).engineDidStart(engine) }");
        Has(Mini, "guard let nbt = nbTarget else { nbReleased(\"Mini.EngineObserver.engine(_:didProduce:)\") }");
        Has(Mini, "[Export (\"engine:didProduce:\")]\n\t\tbool EngineDidProduce (Engine engine, nint @value);");
    }

    [Fact]
    public void CompileFallbackDropsExactlyTheNamedIdsAndCascades()
    {
        var usr = Fixtures.Find(Fixtures.Module("Mini"), "Appearance").Usr;
        var g = Fixtures.Generate("Mini", o => { o.DroppedSwift.Add(usr); o.DropErrors[usr] = "Wrapper.swift:1: test error"; });
        Assert.Equal("dropped", g.Entries.Single(e => e.Path == "Appearance" ).Status);
        Assert.Equal("Wrapper.swift:1: test error", g.Entries.Single(e => e.Path == "Appearance").Error);
        var config = g.Entries.Single(e => e.Path == "Config.appearance");
        Assert.Equal("dropped", config.Status);   // depends on the dropped type
        Assert.Contains("dropped by the compile fallback", config.Reason);
        Assert.DoesNotContain("NBMini_Appearance", g.WrapperSwift);
        Assert.Equal("emitted", g.Entries.Single(e => e.Path == "Config.name").Status);
    }

    [Fact]
    public void RulesFoundOnRealLibraries()
    {
        // static struct property: write-through closures without a self capture (Lottie, WhatsNewKit: "expected expression")
        Has(Mini, "get { NBMini_Theme(nbGet: { Mini.Theme.shared }, nbSet: { nbv in Mini.Theme.shared = nbv }) }");
        // init() throws cannot override NSObject.init() (StreamChat): factory instead
        Has(Mini, "@objc(createAndReturnError:) public static func nbs_create() throws -> NBMini_Loader {");
        // @autoclosure parameter takes the value (Kingfisher, Lottie: "add () to forward '@autoclosure' parameter")
        Has(Mini, "public static func nbs_log(_ a0: String) {");
        // a generic overload does not make the reduced variant ambiguous (Mantis cropViewController(image:))
        Assert.Equal(2, Mini.Entries.First(e => e.Path == "pick(_:flag:)" && e.Status == "emitted").Variants);
        Has(Mini, "@objc(pick:) public static func nbs_pick(_ a0: Int) -> Int {");
        // proxies reach the library value through self (StreamChat: "reference to property 'inner' in closure")
        Has(Toy, "self.inner.pipeline(a0.inner, didFinish: a1.inner, bytes: a2)");
    }

    [Theory]
    [InlineData("BadgeView", "_TtC6ToyLib9BadgeView")]
    public void RuntimeNameIsTheSwiftMangling(string type, string expected) =>
        Assert.Equal(expected, Generator.RuntimeName(Fixtures.Find(Fixtures.Module("ToyLib"), type)));

    [Theory]
    [InlineData("description", true)]
    [InlineData("newItem", true)]
    [InlineData("copyright", false)]
    [InlineData("initialize", true)]
    [InlineData("track", false)]
    public void ReservedSelectors(string piece, bool reserved) => Assert.Equal(reserved, Naming.IsReservedSelectorPiece(piece));

    [Theory]
    [InlineData("imageRequest", "ImageRequest")]
    [InlineData("url_scheme", "UrlScheme")]
    [InlineData("`default`", "Default")]
    [InlineData("3d", "N3d")]
    public void PascalCase(string swift, string cs) => Assert.Equal(cs, Naming.Pascal(swift));
}
