// Firebase 13.2.0 (Core, Messaging, Analytics, Auth) declared with NativeBindingSwiftPackage. The options are built in
// code from well-formed made-up identifiers (no GoogleService-Info.plist). Nothing signs in, nothing requests permission.
using FirebaseBinding;
using Foundation;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class MessagingEvents : MessagingDelegate
{
    public int Tokens;
    public string? LastToken;
    public override void MessagingDidReceiveRegistrationToken(Messaging messaging, string? fcmToken) { Tokens++; LastToken = fcmToken; }
}

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    // made-up, well-formed identifiers; they belong to no Firebase project
    public const string FakeAppId = "1:000000000001:ios:0000000000000001";
    public const string FakeSender = "000000000001";
    public const string FakeApiKey = "AIzaSyNBexp0000FakeFirebaseKey000000000";
    public const string FakeProject = "nbexp-fake-project";
    readonly MessagingEvents messagingEvents = new();
    int authStateCalls;
    string authStateUser = "not called";
    string sessionId = "not called";
    NSObject? authListener;

    protected override double SettleSeconds => 12;

    protected override void Checks(UIViewController root) => FirebaseChecks.Run(this);

    internal void CoreAndProducts()
    {
        V.Eq("FirebaseVersion()", "13.2.0", () => FirebaseCoreGlobals.FirebaseVersion());
        // an NS_ENUM parameter with the values the pipeline reads from the headers: passed as it is
        V.Runs("FIRConfiguration.shared.setLoggerLevel(.debug)", () => FirebaseConfiguration.Shared.SetLoggerLevel(FirebaseLoggerLevel.Debug));
        FirebaseOptions? options = null;
        V.Eq("FirebaseOptions(googleAppID:gcmSenderID:) + apiKey/projectID/bundleID read back",
             $"{FakeAppId} {FakeSender} {FakeApiKey} {FakeProject} dev.nbexp.vendor.firebase", () =>
             {
                 options = FirebaseOptions.Create(FakeAppId, FakeSender);
                 options.ApiKey = FakeApiKey;
                 options.ProjectID = FakeProject;
                 options.BundleID = "dev.nbexp.vendor.firebase";
                 options.StorageBucket = FakeProject + ".appspot.com";
                 return $"{options.GoogleAppID} {options.GcmSenderID} {options.ApiKey} {options.ProjectID} {options.BundleID}";
             });
        V.Runs("FirebaseApp.configure(options:)", () => FirebaseApp.Configure(options!));
        V.Eq("FirebaseApp.app() name / googleAppID", "__FIRAPP_DEFAULT " + FakeAppId, () => $"{FirebaseApp.App()?.Name} {FirebaseApp.App()?.Options.GoogleAppID}");
        V.Eq("FirebaseApp.allApps count", (nuint)1, () => FirebaseApp.AllApps?.Count);

        V.Runs("Messaging.messaging().delegate (C# delegate)", () => Messaging.MessagingMethod().Delegate = messagingEvents);
        V.Eq("Messaging delegate read back", true, () => ReferenceEquals(Messaging.MessagingMethod().Delegate, messagingEvents));
        V.Eq("Messaging.isAutoInitEnabled (default)", true, () => Messaging.MessagingMethod().IsAutoInitEnabled);
        V.Eq("Messaging.apnsToken before registration", "null", () => Messaging.MessagingMethod().ApnsToken?.ToString() ?? "null");
        V.Eq("MessagingErrorDomain constant", "com.google.fcm", () => FirebaseMessagingGlobals.MessagingErrorDomain);

        V.Runs("Analytics.setAnalyticsCollectionEnabled(true)", () => Analytics.SetAnalyticsCollectionEnabled(true));
        // [String: Any] parameters: a typed NSDictionary, checked entry by entry (out NSError) since the hardening
        V.Eq("Analytics.logEvent with parameters", "no error", () =>
        {
            Analytics.LogEvent("nb_test_event", NSDictionary<NSString, NSObject>.FromObjectsAndKeys(
                new NSObject[] { new NSString("vendor-runtime"), NSNumber.FromInt32(3) }, new NSString[] { new("source"), new("count") }, 2), out var err);
            return err?.LocalizedDescription ?? "no error";
        });
        // [ConsentType: ConsentStatus]: typed string keys and values, bound since round 3 (raw values from FIRConsentType.h)
        V.Eq("Analytics.setConsent(analytics_storage: denied)", "no error", () =>
        {
            Analytics.SetConsent(NSDictionary<NSString, NSString>.FromObjectsAndKeys(new NSString[] { new("denied") }, new NSString[] { new("analytics_storage") }, 1), out var err);
            return err?.LocalizedDescription ?? "no error";
        });
        V.Runs("Analytics.setUserProperty", () => Analytics.SetUserProperty("tester", "nb_role"));
        V.Runs("Analytics.sessionID(completion:)", () => Analytics.SessionID((id, err) => sessionId = err != null ? $"error {err.Domain} {err.Code} {err.LocalizedDescription}" : "id " + id));

        Auth? auth = null;
        V.Is("Auth.auth()", () => (auth = Auth.AuthMethod())?.App?.Name, v => (string?)v == "__FIRAPP_DEFAULT");
        V.Eq("Auth.currentUser (nobody signed in)", "null", () => auth!.CurrentUser?.Uid ?? "null");
        V.Eq("Auth.languageCode set/get", "pl", () => { auth!.LanguageCode = "pl"; return auth.LanguageCode; });
        V.Runs("Auth.addStateDidChangeListener (C# block)", () => authListener = auth!.AddStateDidChangeListener((a, u) =>
        {
            authStateCalls++;
            authStateUser = u?.Uid ?? "null";
        }) as NSObject);
        V.Eq("Auth.isSignIn(withEmailLink:) on a plain URL", false, () => auth!.IsSignIn("https://example.invalid/"));
        // [UIApplication.OpenURLOptionsKey: Any]: bound since round 3; a URL that is not Firebase's is not handled
        V.Eq("Auth.application(_:open:options:) with a URL that is not Firebase's", "False no error", () =>
        {
            var r = auth!.Application(UIApplication.SharedApplication, new NSUrl("https://example.invalid/other"), new NSDictionary<NSString, NSObject>(), out var err);
            return $"{r} {err?.LocalizedDescription ?? "no error"}";
        });

        foreach (var b in new[] { "Firebase_FirebaseCore", "Firebase_FirebaseAuth", "Firebase_FirebaseMessaging", "GoogleUtilities_GoogleUtilities-Environment" })
            Check.Log($"INFO {b}.bundle in the main bundle: {V.Rel(NSBundle.MainBundle.PathForResource(b, "bundle"))}");
    }

    protected override void Late()
    {
        Check.Log($"INFO messaging delegate: tokens={messagingEvents.Tokens} last={messagingEvents.LastToken ?? "null"}");
        Check.Log($"INFO analytics sessionID: {sessionId}");
        Check.That("Auth state listener (C# block) called by the SDK", authStateCalls > 0, $"calls={authStateCalls} user={authStateUser}");
        FirebaseChecks.Late();
    }
}

/// <summary>Extra checks of apps that combine Firebase with other SDKs (FirebaseCombinedApp, FirebaseSplitApp) hook in here.</summary>
static partial class FirebaseChecks
{
    static partial void Extra(AppDelegate app);
    static partial void ExtraLate();
    public static void Run(AppDelegate app) { app.CoreAndProducts(); Extra(app); }
    public static void Late() => ExtraLate();
}
