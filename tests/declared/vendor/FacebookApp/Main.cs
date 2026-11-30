// Facebook SDK 19.0.1 (FacebookCore, FacebookLogin) declared with NativeBindingSwiftPackage; made-up app id and client
// token set in code. Nobody logs in; the login button is created and put on screen only.
using System.Runtime.InteropServices;
using FacebookBinding;
using Foundation;
using ObjCRuntime;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class LoginEvents : LoginButtonDelegate
{
    public override void LoginButtonDidCompleteWithResult(FBLoginButton loginButton, LoginManagerLoginResult? result, NSError? error) { }
    public override void LoginButtonDidLogOut(FBLoginButton loginButton) { }
}

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    const string FakeAppId = "000000000000001";                       // digits like a Facebook app id; not an app
    const string FakeClientToken = "00000000000000000000000000000b01";  // 32 hex like a client token
    readonly LoginEvents loginEvents = new();

    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr SendFrame(IntPtr receiver, IntPtr selector, CoreGraphics.CGRect frame);

    protected override double SettleSeconds => 10;

    protected override void Checks(UIViewController root)
    {
        var s = Settings.Shared;
        V.Eq("Settings.shared.sdkVersion", "19.0.1", () => s.SdkVersion);
        V.Eq("Settings appID / clientToken / displayName set and read back", $"{FakeAppId} {FakeClientToken} NB Vendor Test", () =>
        {
            s.AppID = FakeAppId;
            s.ClientToken = FakeClientToken;
            s.DisplayName = "NB Vendor Test";
            return $"{s.AppID} {s.ClientToken} {s.DisplayName}";
        });
        V.Eq("Settings.isAdvertiserIDCollectionEnabled set/get", false, () => { s.IsAdvertiserIDCollectionEnabled = false; return s.IsAdvertiserIDCollectionEnabled; });
        V.Runs("ApplicationDelegate.shared.initializeSDK()", () => ApplicationDelegate.Shared.InitializeSDK());
        V.Eq("AccessToken.current (nobody logged in)", "null", () => AccessToken.Current?.TokenString ?? "null");
        V.Is("AppEvents.shared.anonymousID", () => AppEvents.Shared.AnonymousID, v => v is string id && id.Length > 8);
        V.Runs("AppEvents.shared.logEvent(.completedRegistration)", () => AppEvents.Shared.LogEvent(AppEventsName.CompletedRegistration));
        V.Is("LoginManager()", () => LoginManager.Create()?.Class.Name, v => v != null);

        // bound since the hardening (round 3): typed-string-key dictionaries and FBLoginButton's overriding initializer
        var app = UIApplication.SharedApplication;
        // the SDK answers false here (it was initialized by initializeSDK() above); the check is that the full signature
        // is callable from C# and returns the SDK's answer without an error
        V.Is("ApplicationDelegate.application(_:didFinishLaunchingWithOptions:) with launch options", () =>
        {
            var r = ApplicationDelegate.Shared.Application(app, new NSDictionary<NSString, NSObject>(), out var err);
            return $"{(r.HasValue ? "answered " + r.Value : "null")} {err?.LocalizedDescription ?? "no error"}";
        }, v => v is string t && t.StartsWith("answered ") && t.EndsWith(" no error"));
        V.Eq("ApplicationDelegate.application(_:open:options:) with a URL that is not Facebook's", "False no error", () =>
        {
            var opts = NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("com.example.other") },
                new NSString[] { new("UIApplicationOpenURLOptionsSourceApplicationKey") }, 1);
            var r = ApplicationDelegate.Shared.Application(app, new NSUrl("https://example.invalid/not-facebook"), opts, out var err);
            return $"{r} {err?.LocalizedDescription ?? "no error"}";
        });
        V.Eq("AppEvents.logEvent(_:parameters:)", "True no error", () =>
        {
            var ps = NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("email") }, new NSString[] { new("fb_registration_method") }, 1);
            var ok = AppEvents.Shared.LogEvent(AppEventsName.CompletedRegistration, ps, out var err);
            return $"{ok} {err?.LocalizedDescription ?? "no error"}";
        });

        // FBLoginButton: Swift class whose only initializer is `override init(frame:)`; a factory since round 3
        var factory = typeof(FBLoginButton).GetMethods().Any(m => m.IsStatic && m.ReturnType == typeof(FBLoginButton));
        Check.That("FBLoginButton can be created from C# through the binding", factory, "no static factory returning FBLoginButton");
        FBLoginButton? button = null;
        V.Runs("FBLoginButton created natively (alloc/initWithFrame: via objc_msgSend)", () =>
        {
            var cls = Class.GetHandle("FBSDKLoginButton");
            var h = SendFrame(Send(cls, Selector.GetHandle("alloc")), Selector.GetHandle("initWithFrame:"), new CoreGraphics.CGRect(40, 260, 240, 44));
            Runtime.GetNSObject<FBLoginButton>(h, true)!.Dispose();
        });
        V.Runs("FBLoginButton.Create(frame) through the binding, added to the view", () =>
        {
            button = FBLoginButton.Create(new CoreGraphics.CGRect(40, 200, 240, 44));
            root.View!.AddSubview(button);
        });
        if (button != null)
        {
            V.Eq("FBLoginButton.permissions set/get through the binding", "public_profile", () => { button.Permissions = new[] { "public_profile" }; return string.Join(",", button.Permissions); });
            V.Runs("FBLoginButton.delegate (C# delegate) attached", () => button.Delegate = loginEvents);
            V.Is("FBLoginButton title (localized string from FacebookSDKStrings.bundle)", () => button.Title(UIControlState.Normal), v => v is string t && t.Length > 0);
        }
        var core = NSBundle.AllFrameworks.FirstOrDefault(b => b.BundlePath.EndsWith("/FBSDKCoreKit.framework"));
        Check.Log("INFO FacebookSDKStrings.bundle: " + V.Rel(core?.PathForResource("FacebookSDKStrings", "bundle")));
        foreach (var b in new[] { "Facebook_FacebookCore", "Facebook_FacebookLogin", "Facebook_FacebookAEM" })
            Check.Log($"INFO {b}.bundle in the main bundle: {V.Rel(NSBundle.MainBundle.PathForResource(b, "bundle"))}");
    }
}
