// KeychainAccess 4.2.2 through the GENERATED binding: get/getString/getData throw AND return an optional, so they
// report errors through an explicit NSError out-parameter (nil without an error = the key is missing).
using Foundation;
using KeychainAccessBinding;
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
            Check.Log("runtime=" + Check.Runtime());
            // init(service:) and init(accessGroup:) both take a string: factories named by their labels
            var keychain = Keychain.CreateWithService("dev.nbexp.keychainapp.test");
            var missing = keychain.GetString("nbtest-missing-" + Guid.NewGuid().ToString("N"), out var err);
            Check.That("missing key gives null without an error", missing == null && err == null, err == null ? "" : $"error={err.Domain}/{err.Code}");
            var data = keychain.GetData("nbtest-missing-data", out err);
            Check.That("missing data gives null without an error", data == null && err == null, err == null ? "" : $"error={err.Domain}/{err.Code}");
            var stored = keychain.Set("secret-value", "nbtest-key", true, out err);
            if (!stored)
                Check.Log($"keychain write refused on this simulator: {err?.Domain}/{err?.Code} {err?.LocalizedDescription}");
            else
            {
                var back = keychain.GetString("nbtest-key", out err);
                Check.Equal("set/get round trip", "secret-value", back);
                var removed = keychain.Remove("nbtest-key", out err);
                Check.That("remove", removed && err == null);
                back = keychain.GetString("nbtest-key", out err);
                Check.That("removed key gives null without an error", back == null && err == null);
            }
            Check.That("set reported success or an error", stored || err != null, stored ? "stored" : $"status {err?.Code}");
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }
}
