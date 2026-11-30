// UIKit scene lifecycle for the test apps (tests/apps, tests/declared, the apps scripts/verify.py writes).
// Apps built with the iOS 27 SDK must declare a scene manifest (Scene.plist, merged as a PartialAppManifest) and use a
// scene delegate (build error MT7199 otherwise; iOS 27 does not launch them). The window belongs to the scene now: each
// app delegate creates it, and starts its checks, in SceneConnected instead of FinishedLaunching. What the checks assert
// is unchanged.
using Foundation;
using UIKit;

/// <summary>An app delegate whose window is created when the scene connects.</summary>
public interface ISceneApp
{
    UIWindow? Window { get; }
    void SceneConnected(UIWindowScene scene);
}

[Register("SceneDelegate")]
public sealed class SceneDelegate : UIResponder, IUIWindowSceneDelegate
{
    [Export("window")]
    public UIWindow? Window { get; set; }

    [Export("scene:willConnectToSession:options:")]
    public void WillConnect(UIScene scene, UISceneSession session, UISceneConnectionOptions connectionOptions)
    {
        var app = (ISceneApp)UIApplication.SharedApplication.Delegate;
        app.SceneConnected((UIWindowScene)scene);
        Window = app.Window;
    }
}
