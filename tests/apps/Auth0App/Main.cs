// Auth0 3.3.1 through the GENERATED binding: WebAuth and Authentication are Swift protocols that refine other
// protocols; the library hands out values of them, which .NET gets as protocol boxes. Builder methods only:
// start() and every network call are never made.
using Auth0Binding;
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
            Check.Log("runtime=" + Check.Runtime());
            var web = Auth0Globals.WebAuth("nbtest-client", "nbtest.example.com");
            Check.Equal("webAuth(clientId:domain:) returns a value", "nbtest-client", web.ClientId);
            Check.Equal("inherited/own property url", "https://nbtest.example.com/", web.Url.AbsoluteString);
            var built = web.Scope("openid profile email").Audience("https://api.example.com").Leeway(30).UseEphemeralSession();
            Check.That("builder methods return a new box (Self result)", built != null && !ReferenceEquals(built, web));
            Check.Equal("builder result keeps the client id", "nbtest-client", built!.ClientId);
            var auth = Auth0Globals.Authentication("nbtest-client", "nbtest.example.com");
            Check.Equal("authentication(clientId:domain:) returns a value", "nbtest-client", auth.ClientId);
            var manager = new CredentialsManager(auth);
            Check.That("CredentialsManager.init(authentication:) takes the protocol box", manager != null);
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }
}
