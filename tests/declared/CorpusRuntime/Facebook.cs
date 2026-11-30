using Com.Facebook;

namespace NbExpCorpus;

// com.facebook.android:facebook-core + facebook-login (generated binding; Microsoft publishes none). Made-up app id
// (16 digits) and client token (32 hex digits) that belong to nobody. No login is started.
public static partial class Checks
{
    const string FakeFbAppId = "1234567890123456";
    const string FakeFbClientToken = "0123456789abcdef0123456789abcdef";

    static async Task Run(Android.App.Application app)
    {
        await Task.Yield();
        Check("SDK version (from the library)", FacebookSdk.SdkVersion == "19.0.1", $"sdkVersion={FacebookSdk.SdkVersion}");
        FacebookSdk.ApplicationId = FakeFbAppId;
        FacebookSdk.ClientToken = FakeFbClientToken;
        FacebookSdk.AutoLogAppEventsEnabled = false;
        try
        {
            await OnMain(() => { FacebookSdk.SdkInitialize(app); return true; });
            Check("initialize with a made-up app id", FacebookSdk.IsInitialized, $"isInitialized={FacebookSdk.IsInitialized}");
        }
        catch (Java.Lang.Throwable t) { Refused("initialize with a made-up app id", t.Class.Name + ": " + t.Message); }
        Check("application id read back", FacebookSdk.ApplicationId == FakeFbAppId, $"applicationId={FacebookSdk.ApplicationId}");
        Check("auto log app events read back", !FacebookSdk.AutoLogAppEventsEnabled, $"autoLogAppEventsEnabled={FacebookSdk.AutoLogAppEventsEnabled}");

        var logger = Com.Facebook.Appevents.AppEventsLogger.NewLogger(app);
        Check("app events logger for the app id", logger.ApplicationId == FakeFbAppId, $"applicationId={logger.ApplicationId}");
        logger.LogEvent("nbexp_check");

        var login = Com.Facebook.Login.LoginManager.Instance;
        login.SetDefaultAudience(Com.Facebook.Login.DefaultAudience.OnlyMe);
        Check("login manager default audience read back", login.DefaultAudience == Com.Facebook.Login.DefaultAudience.OnlyMe,
            $"defaultAudience={login.DefaultAudience}");

        var cm = ICallbackManager.Factory.Create();
        Check("callback manager", cm != null, cm?.GetType().FullName ?? "null");
    }
}
