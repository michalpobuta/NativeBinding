// Firebase 13.2.0 declared as four items (FirebaseCore, FirebaseMessaging, FirebaseAnalytics, FirebaseAuth), the way an
// app adds products one at a time. They share FirebaseCore, GoogleUtilities and more, so the shared-dependency grouping
// must bind them as one framework; the app must still start and the products must see one FirebaseApp.
using FirebaseAnalyticsBinding;
using FirebaseAuthBinding;
using FirebaseCoreBinding;
using FirebaseMessagingBinding;
using Foundation;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    int authStateCalls;

    protected override double SettleSeconds => 10;

    protected override void Checks(UIViewController root)
    {
        V.Eq("FirebaseCore item: FirebaseVersion()", "13.2.0", () => FirebaseCoreGlobals.FirebaseVersion());
        V.Runs("FirebaseCore item: configure(options:) with made-up identifiers", () =>
        {
            var o = FirebaseOptions.Create("1:000000000001:ios:0000000000000001", "000000000001");
            o.ApiKey = "AIzaSyNBexp0000FakeFirebaseKey000000000";
            o.ProjectID = "nbexp-fake-project";
            o.BundleID = "dev.nbexp.vendor.firebasesplit";
            FirebaseApp.Configure(o);
        });
        V.Eq("FirebaseCore item: app() name", "__FIRAPP_DEFAULT", () => FirebaseApp.App()?.Name);
        // the other items see the app configured through the FirebaseCore item (one FirebaseCore in the process)
        // Auth.auth() asserts when no default app is configured in ITS FirebaseCore: getting it here means one FirebaseCore
        // (Auth.app / Auth.auth(app:) are not in this binding: FirebaseApp belongs to the FirebaseCore item, see the report)
        V.Eq("FirebaseAuth item: Auth.auth() finds the app configured through the FirebaseCore item (languageCode set/get)", "pl",
             () => { var a = Auth.AuthMethod(); a.LanguageCode = "pl"; return a.LanguageCode; });
        V.Runs("FirebaseAuth item: state listener (C# block)", () => Auth.AuthMethod().AddStateDidChangeListener((a, u) => authStateCalls++));
        V.Eq("FirebaseMessaging item: Messaging.messaging().isAutoInitEnabled", true, () => Messaging.MessagingMethod().IsAutoInitEnabled);
        V.Eq("FirebaseAnalytics item: Analytics.logEvent", "no error", () => { Analytics.LogEvent("nb_split", null, out var err); return err?.LocalizedDescription ?? "no error"; });
        foreach (var b in new[] { "Firebase_FirebaseCore", "Firebase_FirebaseAuth", "Firebase_FirebaseMessaging" })
            Check.Log($"INFO {b}.bundle in the main bundle: {V.Rel(NSBundle.MainBundle.PathForResource(b, "bundle"))}");
    }

    protected override void Late() =>
        Check.That("FirebaseAuth item: state listener called", authStateCalls > 0, $"calls={authStateCalls}");
}
