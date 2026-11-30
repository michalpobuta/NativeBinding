// OneSignal 5.8.1 declared with NativeBindingSwiftPackage; made-up app id. No permission is requested.
using Foundation;
using OneSignalBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class Logs : OSLogListener
{
    public int Count;
    public string Last = "";
    public override void OnLogEvent(OneSignalLogEvent e) { Count++; Last = $"{e.Level}: {e.Entry}"; }
}

class PermissionObserver : OSNotificationPermissionObserver
{
    public int Calls;
    public override void OnNotificationPermissionDidChange(bool permission) => Calls++;
}

class SubscriptionObserver : OSPushSubscriptionObserver
{
    public int Calls;
    public override void OnPushSubscriptionDidChangeWithState(OSPushSubscriptionChangedState state) => Calls++;
}

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    const string FakeAppId = "00000000-0000-4000-8000-000000000b01";   // a UUID like a OneSignal app id; belongs to nobody
    readonly Logs logs = new();
    readonly PermissionObserver permission = new();
    readonly SubscriptionObserver subscription = new();

    protected override double SettleSeconds => 12;

    protected override void Checks(UIViewController root)
    {
        V.Is("ONESIGNAL_VERSION (extern constant) names 5.8.1", () => OneSignalCoreGlobals.ONESIGNALVERSION, v => v is string s && s.Contains("050801"));
        V.Runs("Debug.addLogListener (C# listener)", () => OneSignal.Debug.AddLogListener(logs));
        // an NS_ENUM parameter with the values the pipeline reads from the headers: passed as it is
        V.Runs("Debug.setLogLevel(.LL_VERBOSE)", () => OneSignal.Debug.SetLogLevel(ONESLOGLEVEL.LLVERBOSE));
        V.Runs("setConsentRequired(false)", () => OneSignal.SetConsentRequired(false));
        V.Runs("initialize(made-up app id, launchOptions: nil)", () => OneSignal.Initialize(FakeAppId, null));
        V.Is("User.pushSubscription.optedIn (no permission, simulator)", () => OneSignal.User.PushSubscription.OptedIn, v => v is bool);
        V.Runs("User.pushSubscription.addObserver (C# observer)", () => OneSignal.User.PushSubscription.SwiftAddObserver(subscription));
        V.Runs("Notifications.addPermissionObserver (C# observer)", () => OneSignal.Notifications.AddPermissionObserver(permission));
        V.Eq("Notifications.permission (never granted)", false, () => OneSignal.Notifications.Permission);
        V.Eq("Notifications.canRequestPermission", true, () => OneSignal.Notifications.CanRequestPermission);
        V.Eq("User.addTag / getTags read back", "nb-value", () =>
        {
            OneSignal.User.AddTagWithKey("nb_key", "nb-value");
            return OneSignal.User.GetTags()?["nb_key"]?.ToString();
        });
        V.Runs("User.setLanguage", () => OneSignal.User.SetLanguage("en"));
        V.Eq("InAppMessages.paused set/get (module not in the declared product)", true, () => { OneSignal.InAppMessages.Paused = true; return OneSignal.InAppMessages.Paused; });
        V.Eq("Location.isShared set/get (module not in the declared product)", false, () => { OneSignal.Location.IsShared = false; return OneSignal.Location.IsShared; });
        V.Runs("Session.addOutcome", () => OneSignal.Session.AddOutcome("nb_outcome"));
    }

    protected override void Late()
    {
        Check.Log($"INFO log listener: {logs.Count} events, last: {logs.Last.Replace('\n', ' ')[..Math.Min(300, logs.Last.Length)]}");
        Check.That("C# log listener called by the SDK", logs.Count > 0, $"events={logs.Count}");
        Check.Log($"INFO onesignalId={OneSignal.User.OnesignalId ?? "null"} subscriptionId={OneSignal.User.PushSubscription.Id ?? "null"} " +
                  $"subscription observer calls={subscription.Calls} permission observer calls={permission.Calls}");
    }
}
