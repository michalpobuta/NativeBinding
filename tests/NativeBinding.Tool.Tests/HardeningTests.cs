using NativeBinding.Tool.Build;
using NativeBinding.Tool.Api;
using NativeBinding.Tool.Generation;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>Rules of the generator hardening (docs/research/hardening-ios-generator.md) that need a modified fixture.</summary>
public class HardeningTests
{
    static GenResult GenerateRules(Action<ApiModule> change)
    {
        var mod = Fixtures.Module("Rules");
        change(mod);
        return new Generator(new List<ApiModule> { mod }, new GenOptions { Id = "Rules", Modules = new() { "Rules" } }, Fixtures.Platform).Generate();
    }

    [Fact]
    public void CSharpNamesDoNotDependOnDeclarationOrder()
    {
        // A10: the members of every type (and the globals) in reverse order give the same C# names and signatures
        var plain = Fixtures.Generate("Rules");
        var reversed = GenerateRules(m =>
        {
            void Rev(List<Decl> ds) { ds.Reverse(); foreach (var d in ds) Rev(d.Members); }
            Rev(m.Decls);
        });
        static List<string> Members(string api) => api.Split('\n').Select(l => l.Trim()).Where(l => l.EndsWith(");") || l.EndsWith("}") && l.Contains("get;")).OrderBy(l => l, StringComparer.Ordinal).ToList();
        Assert.Equal(Members(plain.ApiDefinition), Members(reversed.ApiDefinition));
    }

    [Fact]
    public void AnAddedCollidingOverloadRenamesInsteadOfRebinding()
    {
        // A10: with only route(_:didStart:), the method is Route; once route(_:didStop:) exists, neither is Route
        var single = GenerateRules(m =>
        {
            var router = m.Decls.First(d => d.Name == "Router");
            router.Members.RemoveAll(x => x.PrintedName == "route(_:didStop:)");
        });
        Assert.Contains("string Route (string path, bool flag);", single.ApiDefinition);
        var both = Fixtures.Generate("Rules");
        Assert.DoesNotContain("string Route (string path, bool flag);", both.ApiDefinition);
    }

    [Fact]
    public void CEnumCrossesAsItsRawValueWithTheObjectiveCValues()
    {
        // OKColor (NS_ENUM: Red = 1, Green = 2, Blue = 4, evaluated by clang into ObjcKit.cenums.json): no wrapper enum,
        // the library type in the @objc signatures, the C# enum with the real values, natural members
        var g = Fixtures.Generate("ObjcKit");
        Assert.DoesNotContain("enum NBObjcKit_OKColor", g.WrapperSwift);
        Assert.Contains("_ a0: ObjcKit.OKColor", g.WrapperSwift);
        Assert.Contains("\t\tRed = 1,\n\t\tGreen = 2,\n\t\tBlue = 4,", g.StructsAndEnums);
        Assert.DoesNotContain("NBUnknown", g.StructsAndEnums);
        Assert.Contains("string DescribeColor (OKColor color, nuint flags);", g.ApiDefinition);
        Assert.Contains("OKColor Color { get; set; }", g.ApiDefinition);
        Assert.DoesNotContain("fatalError", g.WrapperSwift);
    }

    [Fact]
    public void CEnumWithoutValuesFallsBackToTheUnknownCase()
    {
        // without clang's values the enum keeps the case-by-case conversion: an Unknown case instead of a trap, and a
        // checked conversion back (out NSError / SetX)
        var mod = Fixtures.Module("ObjcKit");
        mod.CEnumValues.Clear();
        var g = new Generator(new List<ApiModule> { mod }, new GenOptions { Id = "ObjcKit", Modules = new() { "ObjcKit" },
            DefinedObjcClasses = File.ReadAllLines(Path.Combine(Fixtures.Dir("ObjcKit"), "defined-classes.txt")).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal) }, Fixtures.Platform).Generate();
        Assert.DoesNotContain("fatalError", g.WrapperSwift);
        Assert.Contains("    case _nbUnknown = -9223372036854775808", g.WrapperSwift);
        Assert.Contains("        @unknown default: self = ._nbUnknown", g.WrapperSwift);
        Assert.Contains("\t\tNBUnknown = -9223372036854775808,", g.StructsAndEnums);
        Assert.Contains("string DescribeColor (OKColor color, nuint flags, out global::Foundation.NSError error);", g.ApiDefinition);
        Assert.Contains("bool SetColor (OKColor value, out global::Foundation.NSError error);", g.ApiDefinition);
    }

    [Fact]
    public void UnknownCaseOfAResilientSwiftEnum()
    {
        var g = GenerateRules(m => m.Decls.First(d => d.Name == "Edge").IsEnumExhaustive = false);
        Assert.Contains("case _nbUnknown = -9223372036854775808", g.WrapperSwift);
        Assert.Contains("@unknown default: self = ._nbUnknown", g.WrapperSwift);
        Assert.DoesNotContain("unknown enum case", g.WrapperSwift);
    }

    [Fact]
    public void EveryTrapLeftInTheWrapperIsTheDocumentedOne()
    {
        // the only fatalError the generator emits is nbReleased (a weakly held .NET target in its deallocation instant)
        foreach (var lib in new[] { "ToyLib", "Shapes", "Mini", "Rules", "ObjcKit", "BinKit" })
        {
            var w = Fixtures.Generate(lib).WrapperSwift;
            var traps = System.Text.RegularExpressions.Regex.Matches(w, @"fatalError\(|try!|as!|unsafeBitCast|\]!|\)!\s").Count;
            var documented = w.Contains("func nbReleased(_ what: String) -> Never {") ? 1 : 0;
            Assert.True(traps == documented, $"{lib}: {traps} trap(s), {documented} documented");
        }
    }

    [Fact]
    public void EveryHelperTheWrapperCallsIsDefined()
    {
        // the helpers are emitted only when used: a call without its definition only shows when Swift compiles
        var helpers = new[] { "nbcArr", "nbcSet", "nbcDict", "nbcDictH", "nbcAs", "nbcNumber", "nbOnce0", "nbOnce1", "nbOnce2", "nbOnMain", "nbOnMainGet", "nbReleased", "nbReleasedError" };
        foreach (var lib in new[] { "ToyLib", "Shapes", "Mini", "Rules", "ObjcKit", "BinKit" })
        {
            var w = Fixtures.Generate(lib).WrapperSwift;
            foreach (var h in helpers)
                if (System.Text.RegularExpressions.Regex.IsMatch(w, @"\b" + h + @"[ (]") && !System.Text.RegularExpressions.Regex.IsMatch(w, @"func " + h + @"[<(]"))
                    Assert.Fail($"{lib}: {h} is called but not defined");
            foreach (var t in new[] { "NBResume", "NBResumeThrowing", "NBTakeOnce" })
                if (w.Contains(t + "(") && !w.Contains("final class " + t)) Assert.Fail($"{lib}: {t} is used but not defined");
        }
    }

    [Fact]
    public void FailableInitializerWithACheckedArgumentReportsErrorsApartFromNil()
    {
        // `throws -> T?` cannot be @objc (nil is the error signal): an explicit NSError out-parameter instead (Auth0)
        var g = Fixtures.Generate("Rules");
        Assert.Contains("@objc(createWithJson:error:) public static func nbs_create(json a0: [AnyHashable: Any], error nbError: NSErrorPointer) -> NBRules_Parsed? {", g.WrapperSwift);
        Assert.Contains("catch { nbError?.pointee = error as NSError; return nil }", g.WrapperSwift);
    }

    // ------------------------------------------------------------------ round 2: C# surface and naming

    [Fact]
    public void SwiftDocCommentsBecomeXmlDocumentation()
    {
        var g = Fixtures.Generate("Rules");
        Assert.Contains("\t/// <summary>\n\t/// A builder whose methods collide with its properties.\n\t/// </summary>\n\t[BaseType (typeof (global::Foundation.NSObject), Name = \"NBRules_Badge\")]", g.ApiDefinition);
        Assert.Contains("\t\t/// <summary>\n\t\t/// Half of a value, nil stays nil.\n\t\t/// </summary>\n\t\t[Export (\"half:\")]", g.ApiDefinition);
        // only comments written in the module itself (the symbol graph also carries inherited ones)
        Assert.DoesNotContain("/// A textual representation", g.ApiDefinition);
    }

    [Fact]
    public void OptionalNumbersAreNullableValueTypesInCSharp()
    {
        // Int? as NSNumber could carry 2.5 from C#; with [BindAs (typeof (nint?))] the C# type is nint? and cannot
        var g = Fixtures.Generate("Rules");
        Assert.Contains("[return: NullAllowed, BindAs (typeof (nint?))]\n\t\tglobal::Foundation.NSNumber Half ([NullAllowed, BindAs (typeof (nint?))] global::Foundation.NSNumber @value);", g.ApiDefinition);
        Assert.Contains("[NullAllowed, BindAs (typeof (nint?)), Export (\"limit\")]", g.ApiDefinition);
        // a throwing function's scalar result too (it is an NSNumber only because nil signals the error)
        Assert.Contains("[return: NullAllowed, BindAs (typeof (nint?))]\n\t\tglobal::Foundation.NSNumber Total (", g.ApiDefinition);
    }

    [Fact]
    public void NamingPolish()
    {
        var g = Fixtures.Generate("Rules");
        // a builder-style method with the name of a property: With + name (not TextText)
        Assert.Contains("Badge WithText (string text);", g.ApiDefinition);
        // a preposition label is followed by the parameter name (not WidthFor / WidthAt)
        Assert.Contains("double WidthForSize (double size);", g.ApiDefinition);
        Assert.Contains("double WidthAtScale (double scale);", g.ApiDefinition);
    }

    [Fact]
    public void ParameterNamesComeFromTheSymbolGraph()
    {
        // Objective-C methods whose symbol-graph entry does not match the digester's used to get arg0
        var g = Fixtures.Generate("ObjcKit");
        Assert.DoesNotMatch(@"\barg[0-9]", g.ApiDefinition);
        Assert.Contains("void Transform (string input, global::System.Func<string, string> block, global::System.Action<string> completion);", g.ApiDefinition);
    }

    // ------------------------------------------------------------------ round 3

    [Fact]
    public void DictionariesKeyedByTypedStringEnumsAreBound()
    {
        // NS_TYPED_EXTENSIBLE_ENUM / NS_TYPED_ENUM keys and values (OKParam, OKStatus) and UIKit's OpenURLOptionsKey: NSString in
        // C#, rebuilt with init(rawValue:) in the wrapper, checked like other string-keyed dictionaries
        var g = Fixtures.Generate("ObjcKit");
        Assert.Contains("string DescribeParams (global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSObject> @params, out global::Foundation.NSError error);", g.ApiDefinition);
        Assert.Contains("(try nbcDictK(a0, \"value\", { ObjcKit.OKParam(rawValue: $0) }) { nbe, nbat in (try nbcAs(nbe, (Any).self, nbat)) })", g.WrapperSwift);
        Assert.Contains("global::Foundation.NSDictionary<global::Foundation.NSString, global::Foundation.NSString> EchoStatuses (", g.ApiDefinition);
        Assert.Contains("ObjcKit.OKStatus(rawValue: (try nbcAs(nbe, (String).self, nbat)))", g.WrapperSwift);
        Assert.Contains("nbcOutDictK(nbr) { nbv1 in nbv1.rawValue }", g.WrapperSwift);
        Assert.Contains("{ UIKit.UIApplication.OpenURLOptionsKey(rawValue: $0) }", g.WrapperSwift);
        Assert.DoesNotContain(g.Entries, e => e.Reason?.StartsWith("dictionary key") == true);
    }

    [Fact]
    public void OverridingInitializerOfASwiftObjectiveCClassIsAFactory()
    {
        // Facebook FBLoginButton: `override init(frame:)` is the only initializer; bound like the clang-class case
        var g = Fixtures.Generate("Rules");
        Assert.Contains("[Export (\"nb_Pill_createWithFrame:\")]\n\t\tPill Create (global::CoreGraphics.CGRect frame);", g.ApiDefinition);
        Assert.Contains("public static func nbs_create_Pill(frame a0: CGRect) -> Rules.Pill {", g.WrapperSwift);
        // a Swift class with a designated initializer of its own does not inherit its superclass's (Measurer: no init())
        Assert.DoesNotContain("nb_Measurer_create\"", g.ApiDefinition);
    }

    [Fact]
    public void TypesOfAModuleBoundByAnotherAssemblyAreReferenced()
    {
        // two modules: RulesBase (its own binding) declares RBToken; Rules uses it. With RulesBase's types.json as input,
        // Rules references RulesBaseBinding.Token instead of passing an NSObject with a checked cast or declaring it again
        var rulesBase = Fixtures.Generate("RulesBase");
        Assert.Equal("Token", rulesBase.Exports.Modules["RulesBase"].Classes["RBToken"]);
        Assert.Equal("RulesBaseBinding", rulesBase.Exports.Modules["RulesBase"].Namespace);
        var external = ExternalBindings.Parse(rulesBase.Exports.ToJson());   // through the file format
        var g = Fixtures.Generate("Rules", o => o.External = external);
        Assert.Contains("global::RulesBaseBinding.Token MakeToken (string @value);", g.ApiDefinition);
        Assert.Contains("string TokenValue (global::RulesBaseBinding.Token token);", g.ApiDefinition);
        Assert.DoesNotContain("interface Token", g.ApiDefinition);
        Assert.DoesNotContain("nbCheckedCast(a0, to: RulesBase.Token.self", g.WrapperSwift);
        // without the input: as before (NSObject, checked going back)
        Assert.Contains("(try nbCheckedCast(a0, to: RulesBase.Token.self, \"RulesBase.Token\"))", Fixtures.Generate("Rules").WrapperSwift);
    }

    [Fact]
    public void ExternalBindingsFormatRoundTrips()
    {
        var json = "{ \"modules\": { \"FirebaseCore\": { \"namespace\": \"FirebaseCoreBinding\", \"assembly\": \"FirebaseCore.Binding\", \"classes\": { \"FIRApp\": \"FIRApp\" }, \"protocols\": { \"FIRLibrary\": \"IFIRLibrary\" } } } }";
        var e = ExternalBindings.Parse(json);
        Assert.Equal("global::FirebaseCoreBinding.FIRApp", e.Class("FIRApp"));
        Assert.Equal("global::FirebaseCoreBinding.IFIRLibrary", e.Protocol("FIRLibrary"));
        Assert.Null(e.Class("FIROptions"));
        Assert.Equal(e.ToJson(), ExternalBindings.Parse(e.ToJson()).ToJson());
    }

    [Fact]
    public void OptionalFloatingPointInAProtocolKeepsItsAdapter()
    {
        // any NSNumber converts to a Double without loss: Scaler (like Lottie TextContentsScaleProvider) stays implementable
        var g = Fixtures.Generate("Rules");
        Assert.Contains("final class NBRules_Scaler_Adapter: Rules.Scaler {", g.WrapperSwift);
        Assert.DoesNotContain("BindAs", g.ApiDefinition[g.ApiDefinition.IndexOf("interface Scaler", StringComparison.Ordinal)..g.ApiDefinition.IndexOf("interface ISizing", StringComparison.Ordinal)]);
    }

    [Theory]
    [InlineData("ToyLib")]
    [InlineData("Rules")]
    [InlineData("BinKit")]
    public void WrapperNamesItselfWithoutTheWorkDirectory(string lib)
    {
        // #filePath defaults of library parameters are evaluated in the wrapper (StreamChat's shortened variants put the
        // work directory into the binary); the directive on line 1 renames the file and keeps physical line numbers
        var g = Fixtures.Generate(lib);
        var lines = g.WrapperSwift.Split('\n');
        Assert.Equal($"#sourceLocation(file: \"NB{lib}/Wrapper.swift\", line: 2)", lines[0]);
        Assert.Equal(1, lines.Count(l => l.StartsWith("#sourceLocation", StringComparison.Ordinal)));
        Assert.Equal("header", g.SwiftLines.First(r => r.start == 1).id);
    }

    [Fact]
    public void CompileErrorsAreFoundUnderTheRenamedWrapperFile()
    {
        var log = "SwiftCompile normal arm64 /w/pkg/Sources/NBStreamChat/Wrapper.swift (in target 'NBStreamChat')\n" +
                  "NBStreamChat/Wrapper.swift:120:9: error: cannot find 'x' in scope\n" +
                  "/w/pkg/Sources/NBStreamChat/Wrapper.swift:7:1: error: old form\n" +
                  "/w/other/Lib.swift:3:1: error: not ours\n";
        var errs = Pipeline.SwiftErrors(log, "/w/pkg/Sources/NBStreamChat/Wrapper.swift");
        Assert.Equal(new[] { (120, "cannot find 'x' in scope"), (7, "old form") }, errs);
    }
}
