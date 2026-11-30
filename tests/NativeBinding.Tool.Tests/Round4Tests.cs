using NativeBinding.Tool.Api;
using NativeBinding.Tool.Generation;
using Xunit;

namespace NativeBinding.Tool.Tests;

/// <summary>Round 4 of the generator hardening (docs/research/hardening-ios-generator.md): `view.kf`, SwiftUI views.</summary>
public class Round4Tests
{
    [Fact]
    public void WrapperReachedFromAPlatformClassIsAnExtensionMethod()
    {
        // Rules: `extension UILabel: Decoratable`, `extension Decoratable { var deco: Decorator<Self> }`, members of
        // `extension Decorator where Base: UILabel` (the Kingfisher `imageView.kf.setImage(with:)` shape)
        var g = Fixtures.Generate("Rules");
        Assert.Contains("\t[Category]\n\t[BaseType (typeof (global::UIKit.UILabel))]\n\tinterface UILabel_RulesDeco\n\t{\n\t\t[Export (\"nb_Rules_deco\")]\n\t\tDecoratorOfUILabel Deco ();", g.ApiDefinition);
        Assert.Contains("extension UIKit.UILabel {\n    @objc(nb_Rules_deco) public func nb_Rules_deco() -> NBRules_Decorator_UILabel { NBRules_Decorator_UILabel(nbValue: self.deco) }", g.WrapperSwift);
        var di = g.ApiDefinition.IndexOf("interface DecoratorOfUILabel", StringComparison.Ordinal);
        var body = g.ApiDefinition[di..g.ApiDefinition.IndexOf("\t}", di, StringComparison.Ordinal)];
        Assert.Contains("void Shout (string text);", body);
        Assert.Contains("string CurrentText { get; }", body);
        Assert.DoesNotContain("Press", body);            // `where Base: UIButton`: not for UILabel
        Assert.Equal("emitted", g.Entries.First(e => e.Path == "Decoratable.deco").Status);
        Assert.StartsWith("bound only for the instantiation", g.Entries.First(e => e.Path == "Decorator.shout(_:)").Reason);
    }

    [Fact]
    public void ConstrainedExtensionPropertyCarriesItsConstraint()
    {
        // a property of `extension Decorator where Base: UIButton`-style extensions has its generic signature only on its
        // accessors in the digester dump (Kingfisher `targetSize` was bound for every instance, 40 compile errors)
        var m = Fixtures.Module("Rules");
        var cur = m.Decls.First(d => d.Name == "Decorator").Members.First(x => x.Name == "currentText");
        Assert.Equal("<Base where Base : UIKit.UILabel>", cur.GenericSig);
    }

    [Fact]
    public void SwiftUIViewIsCreatedAsAHostingController()
    {
        // Rules.Card / Shapes.Screen: public non-generic View structs with a public initializer (Screen was "SwiftUI type
        // (View)" in MappingTests' skip list before round 4)
        var g = Fixtures.Generate("Rules");
        Assert.Contains("@objc(createViewControllerWithTitle:) @MainActor public static func nbs_createViewController(title a0: String) -> UIViewController {\n        UIHostingController(rootView: Rules.Card(title: a0))", g.WrapperSwift);
        Assert.Contains("[Export (\"createViewControllerWithTitle:\")]\n\t\tglobal::UIKit.UIViewController CreateViewController (string title);", g.ApiDefinition);
        Assert.Contains("import SwiftUI", g.WrapperSwift);
        Assert.Equal("emitted", g.Entries.First(e => e.Path == "Card").Status);
        var shapes = Fixtures.Generate("Shapes");
        Assert.Equal("emitted", shapes.Entries.First(e => e.Path == "Screen.init(title:)").Status);
        // the view as a value (a parameter or a result) stays unbound
        Assert.Contains(g.Entries, e => e.Reason?.Contains("SwiftUI view Card as a value") == true || e.Path == "CardController.init(title:)");
    }

    [Fact]
    public void DictionaryKeyedByAnObjectiveCClassIsChecked()
    {
        var g = Fixtures.Generate("Rules");
        Assert.Contains("string DescribeCodes (global::Foundation.NSDictionary<global::Foundation.NSNumber, global::Foundation.NSString> codes, out global::Foundation.NSError error);", g.ApiDefinition);
        Assert.Contains("(try nbcDictO(a0, \"value\", { nbk, nbat in try nbcAs(nbk, (NSNumber).self, nbat) })", g.WrapperSwift);
    }
}
