// SwiftPM resource bundle of a declared package: at the app root (as vendor binaries need) and through Bundle.module.
using AppRootResBinding;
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
            var root = NSBundle.MainBundle.BundlePath;
            Check.Log("INFO Bundle.module at " + ResourceProbe.ModuleBundlePath().Replace(root, "<app>"));
            Check.Equal("resource bundle at the app root (as a vendor binary looks)", "app-root-resource-v1", ResourceProbe.FromAppRoot());
            Check.Equal("resource through Bundle.module", "app-root-resource-v1", ResourceProbe.FromModule());
            var fw = Path.Combine(root, "Frameworks", "NBAppRootRes.framework", "AppRootRes_AppRootRes.bundle");
            Check.That("no second copy inside the framework", !Directory.Exists(fw));
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }
}
