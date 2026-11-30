// Three declared packages sharing SharedCore: one group, one framework, state and objects shared by all three.
using FeatureABinding;
using FeatureBBinding;
using FeatureDBinding;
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
            var d = new DeltaService();
            var bundle = NSBundle.MainBundle.BundlePath;
            string Rel(string p) => p.StartsWith(bundle) ? p[bundle.Length..] : p;
            Check.Equal("three members, one image", "1", new[] { Rel(a.SharedCoreImage()), Rel(b.SharedCoreImage()), Rel(d.SharedCoreImage()) }.Distinct().Count().ToString());
            a.Bump(); b.Bump(); d.Bump();
            Check.Equal("Counter.shared after A, B and D bump it (A B D)", "3 3 3", $"{a.CounterValue()} {b.CounterValue()} {d.CounterValue()}");
            var token = a.MakeToken("t3");
            b.Register(token, out var e1);
            Check.Equal("token from A registered by B, counted by D", "1", d.RegistryCount().ToString());
            Check.Equal("token from A described by D", "t3@1", d.Describe(token, out var e2) ?? "error: " + e2?.LocalizedDescription);
            // without SharedDeps3App.r2r.framework: the ReadyToRun image of the app's own assemblies (CoreCLR, .NET 11), not a binding
            var fws = Directory.GetDirectories(Path.Combine(bundle, "Frameworks")).Select(Path.GetFileName)
                .Where(n => n != "SharedDeps3App.r2r.framework").OrderBy(x => x);
            Check.Equal("frameworks in the app", "NBFeatureA_FeatureB_FeatureD.framework", string.Join(",", fws));
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }
}
