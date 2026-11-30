using Firebase;
using Firebase.Analytics;
using Firebase.Auth;
using Firebase.Messaging;

namespace NbExpCorpus;

// firebase-messaging, firebase-analytics, firebase-auth: Microsoft's packages (nothing generated). The options are built
// in code with made-up values (no google-services.json). No token is requested and no sign-in is attempted.
public static partial class Checks
{
    const string FakeAppId = "1:123456789012:android:0123456789abcdef012345";
    const string FakeApiKey = "AIzaSyA-nbexp-fake-key-0000000000000000";
    const string FakeProject = "nbexp-fake-project";

    static async Task Run(Android.App.Application app)
    {
        var options = new FirebaseOptions.Builder()
            .SetApplicationId(FakeAppId)
            .SetApiKey(FakeApiKey)
            .SetProjectId(FakeProject)
            .SetGcmSenderId("123456789012")
            .Build();
        Check("options read back", options.ApplicationId == FakeAppId && options.ProjectId == FakeProject && options.ApiKey == FakeApiKey,
            $"appId={options.ApplicationId} project={options.ProjectId}");

        var fb = await OnMain(() => FirebaseApp.InitializeApp(app, options));
        Check("default app initialized from code", fb != null && fb.Options.ProjectId == FakeProject && FirebaseApp.Instance.Name == "[DEFAULT]",
            $"name={FirebaseApp.Instance.Name} project={fb?.Options.ProjectId}");

        var named = await OnMain(() => FirebaseApp.InitializeApp(app, options, "nbexp"));
        Check("named app", named.Name == "nbexp" && FirebaseApp.GetInstance("nbexp").Options.GcmSenderId == "123456789012",
            $"name={named.Name}");

        var analytics = FirebaseAnalytics.GetInstance(app);
        var bundle = new Android.OS.Bundle();
        bundle.PutString(FirebaseAnalytics.Param.ItemName, "nbexp");
        analytics.LogEvent("nbexp_check", bundle);
        analytics.SetAnalyticsCollectionEnabled(false);
        Check("analytics instance and event", analytics != null, "logEvent returned");

        var auth = FirebaseAuth.GetInstance(named);
        Check("auth: no signed-in user", auth.CurrentUser == null, $"currentUser={(auth.CurrentUser == null ? "null" : "set")}");
        auth.LanguageCode = "pl";
        Check("auth: language code read back", auth.LanguageCode == "pl", $"languageCode={auth.LanguageCode}");

        var messaging = FirebaseMessaging.Instance;
        messaging.AutoInitEnabled = false;
        Check("messaging: auto-init read back", !messaging.AutoInitEnabled, $"autoInitEnabled={messaging.AutoInitEnabled}");
    }
}
