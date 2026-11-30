// Intercom 19.13.0 declared with NativeBindingSwiftPackage; made-up API key and app id. The messenger is presented once
// (nothing is typed into it); an unidentified user is registered, which the made-up workspace rejects.
using Foundation;
using IntercomBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    const string FakeApiKey = "ios_sdk-0000000000000000000000000000000000000b01";   // "ios_sdk-" + 40 hex like a real key
    const string FakeAppId = "nbexp001";                                          // 8 characters like a workspace id
    string login = "not called";

    protected override double SettleSeconds => 12;

    protected override void Checks(UIViewController root)
    {
        var fw = NSBundle.AllFrameworks.FirstOrDefault(b => b.BundlePath.EndsWith("/Intercom.framework"));
        V.Eq("Intercom.framework version (Info.plist)", "19.13.0", () => fw?.ObjectForInfoDictionary("CFBundleShortVersionString")?.ToString());
        V.Is("Intercom.bundle inside Intercom.framework", () => V.Rel(fw?.PathForResource("Intercom", "bundle")), v => v is string s && s.EndsWith("Intercom.framework/Intercom.bundle"));
        V.Runs("Intercom.enableLogging()", () => Intercom.EnableLogging());
        V.Runs("Intercom.setApiKey(_:forAppId:) with made-up values", () => Intercom.SetApiKey(FakeApiKey, FakeAppId));
        V.Eq("isUserLoggedIn before login", false, () => Intercom.IsUserLoggedIn());
        V.Eq("unreadConversationCount", (nuint)0, () => Intercom.UnreadConversationCount());
        V.Runs("setLauncherVisible(false) / setInAppMessagesVisible(false)", () => { Intercom.SetLauncherVisible(false); Intercom.SetInAppMessagesVisible(false); });
        V.Eq("ICMUserAttributes set/get (made-up user id, custom attribute)", "nb-user-1 tester", () =>
        {
            var a = ICMUserAttributes.Create();
            a.UserId = "nb-user-1";
            // [String: Any] property: read-only plus a checked setter since the hardening (round 1, A5)
            a.SetCustomAttributes(NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("tester") }, new NSString[] { new("nb_role") }, 1), out var err);
            return err != null ? err.LocalizedDescription : $"{a.UserId} {a.CustomAttributes?[new NSString("nb_role")]}";
        });
        // [NSNumber: Any] result: bound since round 4 (a dictionary keyed by an Objective-C class)
        V.Eq("ICMUserAttributes.registrationAttributes() (user id and custom attribute)", true, () =>
        {
            var a = ICMUserAttributes.Create();
            a.UserId = "nb-user-2";
            return a.RegistrationAttributes().Count > 0;
        });
        V.Eq("ICMCompany set/get", "nb-co Fake Co", () => { var c = ICMCompany.Create(); c.CompanyId = "nb-co"; c.Name = "Fake Co"; return $"{c.CompanyId} {c.Name}"; });
        V.Eq("IntercomContent.article(id:) read back", "123 Article", () => { var c = IntercomContent.CreateArticle("123"); return $"{c.ArticleId} {c.Kind}"; });
        V.Runs("loginUnidentifiedUser(completion:)", () => Intercom.LoginUnidentifiedUser(err => login = err == null ? "ok" : $"error {err.Domain} {err.Code} {err.LocalizedDescription}"));
        V.Runs("Intercom.present() (messenger UI from the SDK)", () => Intercom.Present());
    }

    protected override void Late()
    {
        Check.Log("INFO loginUnidentifiedUser: " + login);
        Check.That("login completion (C# block) called by the SDK", login != "not called", login);
        var top = UIApplication.SharedApplication.ConnectedScenes.OfType<UIWindowScene>().SelectMany(s => s.Windows).Select(w => w.RootViewController?.PresentedViewController?.GetType().Name + "/" + w.GetType().Name);
        Check.Log("INFO windows: " + string.Join(", ", top));
    }
}
