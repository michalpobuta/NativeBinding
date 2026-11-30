// tests/fixtures/ObjcPkg declared with NativeBindingSwiftPackage: the binding comes from the MSBuild integration.
using Foundation;
using ObjcKitBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class Names : OKGreeterDelegate
{
    public override string GreeterNameForIndex(OKGreeter greeter, nint index) => "declared" + index;
}

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    // the window belongs to the scene (tests/apps/Scene.cs): what FinishedLaunching did before the iOS 27 SDK runs here
    public void SceneConnected(UIWindowScene scene)
    {
        Window = new UIWindow(scene) { RootViewController = new UIViewController() };
        Window.MakeKeyAndVisible();
        try
        {
            var view = OKCounterView.Create(new CoreGraphics.CGRect(0, 0, 100, 30));
            Window.RootViewController.View!.AddSubview(view);
            view.Increment();
            Check.Equal("declared: UIView subclass", "1", view.Label.Text);
            var g = OKGreeter.Create("Yo");
            g.Delegate = new Names();
            Check.Equal("declared: delegate in C#", "Yo declared5", g.Greet(5));
            g.LoadName("bad", out var error);
            Check.Equal("declared: NSError**", "OKErrorDomain 7", $"{error?.Domain} {error?.Code}");
            Check.Equal("declared: static requirement via metatype", "default-service", OKRegistry.Service().ServiceName());
            Check.Equal("declared: C function + #define", "9 42", $"{ObjcKitGlobals.OKAdd(4, 5)} {ObjcKitGlobals.OKMAGIC}");
            // C enum by raw value (<Module>.cenums.json from the pipeline): the C# values are Objective-C's, and a value
            // without a case crosses both ways unchanged
            var c = OKGreeter.Create("c");
            Check.Equal("declared: C enum value set by Objective-C init (OKColorRed = 1)", "Red 1", $"{c.Color} {(long)c.Color}");
            Check.Equal("declared: C enum C# value reaches Objective-C as is", "color=4 flags=0", c.DescribeColor(OKColor.Blue, 0));
            c.Color = (OKColor)8;
            Check.Equal("declared: C enum value without a case round-trips", "8 color=8 flags=0", $"{(long)c.Color} {c.DescribeColor((OKColor)8, 0)}");
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }
}
