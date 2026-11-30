using NativeBinding.Tool.Api;
using NativeBinding.Tool.Generation;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>
/// Rules added after the first corpus run, on real dumps of tests/fixtures/RulesPkg (tests/apps/RulesApp runs the same
/// fixture on the simulator).
/// </summary>
public class RulesTests
{
    static readonly GenResult Rules = Fixtures.Generate("Rules");

    static ReportEntry Entry(string path) => Rules.Entries.First(e => e.Path == path && e.Status != "excluded");

    static void Has(string text) =>
        Assert.True(Rules.WrapperSwift.Contains(text) || Rules.ApiDefinition.Contains(text) || Rules.StructsAndEnums.Contains(text), "missing: " + text);

    [Fact]
    public void ObjcEnumValuesComeFromTheGeneratedHeader()
    {
        var v = ApiReader.ReadObjcEnumValues("typedef SWIFT_ENUM(NSInteger, Edge, open) {\n  EdgeTop = 1,\n  EdgeBottom = 5,\n  EdgeLeading = -2,\n};\n" +
                                             "typedef SWIFT_ENUM(NSInteger, Edge, open) {\n  EdgeTop = 9,\n};\n");
        Assert.Equal(new Dictionary<string, long> { ["EdgeTop"] = 1, ["EdgeBottom"] = 5, ["EdgeLeading"] = -2 }, v);
        Has("case bottom = 5");
        Has("Leading = -2,");
    }

    [Fact]
    public void ObjcProtocolIsBoundDirectly()
    {
        Has("[Protocol (Name = \"RLSizing\"), Model]");
        Has("[Abstract]\n\t\t[Export (\"edge\")]\n\t\tEdge Edge { get; }");
        Has("[Export (\"scaleFor:\")]");
        Assert.DoesNotContain("protocol NBRules_Sizing", Rules.WrapperSwift);   // no wrapper protocol, no adapter
        Assert.Equal("optional requirement: unsafe pointer", Entry("Sizing.unsupported(_:)").Reason);
        Has("[NullAllowed, Export (\"nb_sizing\", ArgumentSemantic.Weak)]");
    }

    [Fact]
    public void ProtocolsWithoutAdapterBecomeBoxesOfLibraryValues()
    {
        Assert.StartsWith("library values only, no .NET implementation: requirement with(name:): Self type", Entry("Builder").Reason);
        Has("    var inner: any Rules.Builder");
        Has("let nbr = self.inner.with(name: a0)\n        return NBRules_Builder(nbInner: nbr)");
        Has("@objc(name) public var nb_name: String");                     // inherited from Named
        Assert.StartsWith("library values only, no .NET implementation: refines protocol CustomStringConvertible", Entry("Greeter").Reason);
        Assert.Contains(Rules.Entries, e => e.Path == "Greeter.greet(_:loud:)" && e.Reason == "bound through the protocol extension member with default arguments");
        Has("[Export (\"greet:\")]");                                        // default-argument variant from the extension
    }

    [Fact]
    public void ThrowingAndAsyncRequirementsHaveAnAdapter()
    {
        Has("@objc(nb_load:error:) func nb_load(_ a0: String) throws -> String");
        Has("return try await withCheckedThrowingContinuation { nbc0 in\n            let nbc = NBResumeThrowing(nbc0, \"Rules.Source.fetch(_:)\")");
        Has("string Load (string key, out global::Foundation.NSError error);");
        Has("delegate void SourceFetchCompletion ([NullAllowed] string value, [NullAllowed] global::Foundation.NSError error);");
        Has("void Fetch (string key, SourceFetchCompletion completion);");
    }

    [Fact]
    public void CollectionsOfProtocolExistentialsAreChecked()
    {
        Has("func nbCast_NBRules_Value(_ v: Any, _ at: String) throws -> any Rules.Value {");
        Has("    if let x = v as? String { return x }");
        Has("    if let x = v as? Foundation.Date { return x }");
        Has("@objc(register:error:) public func nb_register(_ a0: [AnyHashable: Any]) throws {");
        Has("bool Register (global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject> values, out global::Foundation.NSError error);");
        Has("[Export (\"values\")]\n\t\tglobal::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject> Values { get; }");   // read only: a setter cannot fail visibly
        Has("guard let ks = k.base as? String else {");   // a non-string key fails visibly too
    }

    [Fact]
    public void ThrowingOptionalUsesAnExplicitErrorParameter()
    {
        Has("public static func nbs_lookup(_ a0: String, error nbError: NSErrorPointer) -> String? {");
        Has("catch { nbError?.pointee = error as NSError; return nil }");
        Has("string Lookup (string key, out global::Foundation.NSError error);");
    }

    [Fact]
    public void ConstructorCollisionSelfResultGenericAncestor()
    {
        // both initializers take (string): neither is the C# constructor, both are factories named by their labels (A10)
        Has("[Export (\"createWithToken:\")]\n\t\tTicket CreateWithToken (string token);");
        Has("[Export (\"createWithSecret:\")]\n\t\tTicket CreateWithSecret (string secret);");
        Assert.DoesNotContain("NativeHandle Constructor (string token)", Rules.ApiDefinition);
        Has("@objc(bump) public func nb_bump() -> NBRules_Counter {");
        Has("global::UIKit.UIViewController Create (string title);");
        Assert.StartsWith("subclass of a generic class (SwiftUI.UIHostingController<Rules.Card>)", Entry("CardController").Reason);
    }

    [Fact]
    public void CompositionResultClosureAsyncClosureOpaqueClassSet()
    {
        Has("(try nbCheckedCast(a0, to: (UIKit.UIView & Rules.Labeled).self");
        Has("[Protocol (Name = \"_TtP5Rules7Labeled_\"), Model]");   // runtime name of an @objc protocol without @objc(Name)
        Has("global::System.Func<string, global::Foundation.NSError> check");
        Has("@escaping (NBRules_Completion) -> Void");
        Has("[Export (\"completeWithValue:error:\")]");
        Has("(try nbCheckedCast(a0, to: RulesBase.Token.self, \"RulesBase.Token\"))");   // NSObject in C#, checked going back
        Assert.Contains("import RulesBase", Rules.WrapperSwift);
        Has("_ a0: NSSet) throws -> NSNumber");
        Has("(try nbcSet(a0, \"element\") { nbe, nbat in (try nbcAs(nbe, Int.self, nbat)) })");
    }

    [Fact]
    public void FullSignatureIsReported()
    {
        Assert.True(Entry("lookup(_:)").FullSignature);
        var note = Entry("note(_:edges:)");
        Assert.Equal("emitted", note.Status);
        Assert.False(note.FullSignature);                 // only note(_:) is bound: [Edge] has no rule
        Assert.Null(Entry("Card").FullSignature);         // types carry no signature flag
    }
    [Fact]
    public void SendableCollectionsAreConvertedExplicitly()
    {
        // [String: any Sendable]? (through a typealias) -> NSDictionary, every value converted by nbToSendable; the call throws
        Has("func nbToSendable(_ v: Any, _ at: String) throws -> any Sendable {");
        Has("if CFGetTypeID(n as CFTypeRef) == CFBooleanGetTypeID() { return n.boolValue }");
        Has("parameters a1: [AnyHashable: Any]?, tag a2: String) throws -> String {");
        Has("(try a1.map { nbv1 in (try nbToSendableDict(nbv1, \"value\")) })");
        Has("[Export (\"describe:parameters:tag:error:\")]");
        Has("[Export (\"describe:parameters:error:\")]");
        Has("[Export (\"describe:\")]");
        Has("string List (global::Foundation.NSObject[] values, out global::Foundation.NSError error);");
        Has("for (k, x) in entries.sorted(by: { $0.0 < $1.0 })");   // no force unwrap of d[k]
        Has("string One (global::Foundation.NSObject @value, out global::Foundation.NSError error);");
        Assert.True(Entry("ParamSink.describe(_:parameters:tag:)").FullSignature == true);
        // a settable property whose conversion can fail: a read-only property plus a checked setter method
        Has("global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject> LastParameters { get; }");
        Has("get { (self.inner.lastParameters as [AnyHashable: Any]) }");
        Has("@objc(setCheckedLastParameters:error:) public func nb_setChecked_lastParameters(_ nbv: [AnyHashable: Any]) throws { self.inner.lastParameters = (try nbToSendableDict(nbv, \"value\")) }");
        Has("bool SetLastParameters (global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject> value, out global::Foundation.NSError error);");
    }

    // ------------------------------------------------------------------ hardening (docs/research/hardening-ios-generator.md)

    [Fact]
    public void NoTrapForAReleasedDotNetImplementationWhenAValueCanBeGiven()
    {
        // optional result: nil, as if the delegate were gone; throwing: an error; void: nothing
        Has("func advice(for topic: String) -> String? {\n        guard let nbt = nbTarget else { return nil }");
        Has("guard let nbt = nbTarget else { throw nbReleasedError(\"Rules.Source.load(_:)\") }");
        Has("guard let nbt = nbTarget else { throw nbReleasedError(\"Rules.Source.fetch(_:)\") }");
        // non-optional result: only the weakly-held-target race is left, in one documented helper
        Has("guard let nbt = nbTarget else { nbReleased(\"Rules.Advisor.rating()\") }");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Rules.WrapperSwift, "fatalError\\("));
        Has("func nbReleased(_ what: String) -> Never {");
    }

    [Fact]
    public void AWeakPropertyAdapterBelongsToTheDotNetObject()
    {
        // A1: the setter no longer ties the adapter to the owner (that kept the library's weak reference alive after
        // the .NET object was gone); the adapter is an associated object of the .NET object and dies with it
        Assert.DoesNotContain("objc_setAssociatedObject((self.inner as AnyObject)", Rules.WrapperSwift);
        Has("set { self.inner.advisor = newValue.map { nbv in nbIn_NBRules_Advisor(nbv, weak: true) } }");
        Has("if let a = objc_getAssociatedObject(v, NBRules_Advisor_nbAdapterKey) as? NBRules_Advisor_Adapter { return a }");
        Has("objc_setAssociatedObject(v, NBRules_Advisor_nbAdapterKey, a, .OBJC_ASSOCIATION_RETAIN_NONATOMIC)");
    }

    [Fact]
    public void OneAdapterPerDotNetObjectForStrongReferences()
    {
        // A8: add(x) / remove(x) hand the library the same adapter while it lives
        Has("private let NBRules_Listener_nbAdapters = NSMapTable<AnyObject, AnyObject>.weakToWeakObjects()");
        Has("if let a = NBRules_Listener_nbAdapters.object(forKey: v) as? NBRules_Listener_Adapter { return a }");
        Has("public func nb_add(_ a0: NBRules_Listener) {\n        self.inner.add(nbIn_NBRules_Listener(a0, weak: false))");
    }

    [Fact]
    public void DefaultImplementationOfAnOptionalRequirementRuns()
    {
        // A12: a void requirement with a protocol-extension default the .NET class does not implement runs the default
        Has("if nbt.nb_didFinish?(id) == nil { NBRules_Listener_Defaults(self).didFinish(id) }");
        Has("final class NBRules_Listener_Defaults: Rules.Listener {");
        Has("    func didStart(_ id: String) { nbA.didStart(id) }");
        Assert.DoesNotContain("func didFinish(_ id: String) { nbA.didFinish", Rules.WrapperSwift);   // inherited from the extension
    }

    [Fact]
    public void AsyncRequirementCompletesAtMostOnce()
    {
        // A7: take-once holder; a released completion of a throwing requirement resumes with an error
        Has("final class NBResumeThrowing<T>: @unchecked Sendable {");
        Has("deinit { nbTake()?.resume(throwing: NSError(domain: \"NativeBinding\", code: 3");
        Has("private func nbTake() -> CheckedContinuation<T, any Error>? { nbLock.lock(); defer { nbLock.unlock() }; let c = nbC; nbC = nil; return c }");
        // every resume goes through the holder: the raw continuation is only handed to it
        Assert.DoesNotContain("nbc0.resume", Rules.WrapperSwift);
    }

    [Fact]
    public void AsyncOnlyForCompletionHandlers()
    {
        // A11: a closure called many times gets no [Async]; a completion handler gets it, guarded against a second call
        Has("[Export (\"each:body:\")]\n\t\tvoid Each (nint count, global::System.Action<nint> body);");
        Assert.DoesNotContain("[Async]\n\t\t[Export (\"each:body:\")]", Rules.ApiDefinition);
        Has("[Async]\n\t\t[Export (\"nb_load:completion:\")]");
        Has("self.inner.loadTwice(a0, completion: nbOnce1(a1))");
    }

    [Fact]
    public void CollectionsAreCheckedAndTyped()
    {
        // A5: scalars exactly, dictionaries and sets by entry; C# sees NSDictionary<K, V> / NSSet<T>
        Has("@objc(total:error:) public func nb_total(_ a0: [Any]) throws -> NSNumber {");
        Has("(try nbcArr(a0, \"element\") { nbe, nbat in (try nbcAs(nbe, Int.self, nbat)) })");
        Has("string Join (global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSString> map, out global::Foundation.NSError error);");
        Has("global::Foundation.NSNumber Distinct (global::Foundation.NSSet<global::Foundation.NSString> names, out global::Foundation.NSError error);");
        Has("bool SetWeights (global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSNumber> value, out global::Foundation.NSError error);");
    }

    [Fact]
    public void MainActorStructPropertyWritesBack()
    {
        // A9: the box of PanelStyle writes through Panel.style on the main actor
        Has("get { NBRules_PanelStyle(nbGet: { [self] in nbOnMainGet { self.inner.style } }, nbSet: { [self] nbv in nbOnMain { self.inner.style = nbv } }) }");
    }

    [Fact]
    public void OverloadsWithTheSameCSharpSignatureAreNamedByTheirLabels()
    {
        // A10: not Route / Route2 by declaration order
        Has("string RouteDidStart (string path, bool flag);");
        Has("string RouteDidStop (string path, bool flag);");
    }

    [Fact]
    public void ClassBoxesFollowTheSuperclassChain()
    {
        // A6: Square's box derives from Shape's; wrap returns the box of the dynamic type
        Has("public final class NBRules_Square: NBRules_Shape {");
        Has("[BaseType (typeof (Shape), Name = \"NBRules_Square\")]");
        Has("if let x = v as? Rules.Square { return NBRules_Square(nbInner: x) }");
        Has("init(nbInner: Rules.Square) { self.nbInner1 = nbInner; super.init(nbInner: nbInner) }");
        Has("@objc public convenience init() { self.init(nbInner: Rules.Circle()); NBRules_Circle.nbRegister(self) }");
        Assert.Equal("emitted", Entry("Shape.describe()").Status);
    }
}
