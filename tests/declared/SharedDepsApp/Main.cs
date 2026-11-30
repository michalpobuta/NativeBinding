// Two declared packages sharing SharedCore (tests/fixtures/SharedDeps). Each check states what a correct app needs:
// one copy of SharedCore's code, state and resources, and SharedCore objects that cross from A's API into B's.
using FeatureABinding;
using FeatureBBinding;
using Foundation;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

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
            var a = new AlphaService();
            var b = new BetaService();
            var bundle = NSBundle.MainBundle.BundlePath;
            string Rel(string p) => p.StartsWith(bundle) ? p[bundle.Length..] : p;
            Check.Log("INFO SharedCore image seen by A: " + Rel(a.SharedCoreImage()) + ", by B: " + Rel(b.SharedCoreImage()));
            Check.Log("INFO resource bundle seen by A: " + Rel(a.ResourceBundlePath()) + ", by B: " + Rel(b.ResourceBundlePath()));
            Check.Log("INFO Token class metadata seen by A: " + a.TokenClassIdentity() + ", by B: " + b.TokenClassIdentity());

#if DEBUG
            const string expectedMode = "NB_SWIFT_DEBUG_BUILD";
#else
            const string expectedMode = "NB_SWIFT_RELEASE_BUILD";
#endif
            Check.Equal("native code compiled in the configuration that matches the app's", expectedMode, a.BuildMode());
            Check.Equal("SharedCore code in one image", Rel(a.SharedCoreImage()), Rel(b.SharedCoreImage()));
            a.Bump();
            b.Bump();
            Check.Equal("global state shared: Counter.shared after A.bump + B.bump (A B)", "2 2", $"{a.CounterValue()} {b.CounterValue()}");

            var token = a.MakeToken("t1");
            Check.Equal("token from A is an SCToken", "SCToken", token.Class.Name);
            Check.Equal("C# type of the token from A", "Foundation.NSObject", token.GetType().FullName);
            Check.Equal("A takes its own token back", "1", a.TokenSerial(token, out var e0)?.ToString() ?? "error: " + e0?.LocalizedDescription);
            Check.Equal("tokens created seen by A and B", "1 1", $"{a.TokensCreated()} {b.TokensCreated()}");
            Check.Equal("same Token class metadata in A and B", a.TokenClassIdentity(), b.TokenClassIdentity());
            Check.That("B's Swift cast (object is Token) accepts A's token", b.IsToken(token));
            var accepted = b.Accept(token, out var e1);
            Check.Equal("A's token passed into B's API", "t1#1", accepted ?? "error: " + e1?.LocalizedDescription);
            var registered = b.Register(token, out var e2);
            Check.Equal("registry: B registers A's token, A and B count it", "1 1",
                registered == null ? "error: " + e2?.LocalizedDescription : $"{a.RegistryCount()} {b.RegistryCount()}");

            Check.Equal("resource read through A", "shared-core-resource-v1", a.ResourceText());
            Check.Equal("resource read through B", "shared-core-resource-v1", b.ResourceText());
            Check.Equal("one resource bundle for A and B", Rel(a.ResourceBundlePath()), Rel(b.ResourceBundlePath()));
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }
}
