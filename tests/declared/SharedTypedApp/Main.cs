// SharedCore declared next to FeatureA and FeatureB (one group): SharedCore's @objc class SCToken is one C# class,
// SharedCoreBinding.Token, which FeatureA's and FeatureB's bindings use directly (types owned by another member).
using FeatureABinding;
using FeatureBBinding;
using Foundation;
using SharedCoreBinding;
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
            Token token = a.MakeToken("typed");                       // FeatureA hands out SharedCore's own C# type
            Check.Equal("A's token is a SharedCoreBinding.Token", "SharedCoreBinding.Token", token.GetType().FullName);
            Check.Equal("typed properties of the token (SharedCore binding)", "typed 1", $"{token.Name} {token.Serial}");
            Check.Equal("A's typed token into B's typed API, no error parameter", "typed#1", b.Accept(token));
            var mine = Token.Create("made-in-csharp");                // created through the SharedCore binding
            Check.Equal("a token made through SharedCore's binding into B", "made-in-csharp#2", b.Accept(mine));
            Check.Equal("registry through B, counted by A and SharedCore's static", "1 1 2", $"{b.Register(token)} {a.RegistryCount()} {Token.Created}");
            Check.Equal("A takes a token made through SharedCore's binding", "2", a.TokenSerial(mine).ToString());
            Check.That("one managed object per native token", ReferenceEquals(token, ObjCRuntime.Runtime.GetNSObject<Token>(token.Handle)));
            var assemblies = AppDomain.CurrentDomain.GetAssemblies().Count(x => x.GetTypes().Any(t => t.Name == "Token" && t.Namespace?.EndsWith("Binding") == true));
            Check.Equal("one managed Token type across the three binding assemblies", "1", assemblies.ToString());
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }
}
