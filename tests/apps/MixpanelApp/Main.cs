// Mixpanel 7.1.1 through the GENERATED binding. Dummy token; only calls whose result does not depend on
// a network response are checked (the SDK may try to flush in the background; nothing waits for it).
using Foundation;
using MixpanelBinding;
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
        _ = RunAsync();
    }

    async Task RunAsync()
    {
        try
        {
            Check.Log("runtime=" + Check.Runtime());
            const string token = "00000000000000000000000000000000";
            var mp = Mixpanel.Initialize(token, false);
            Check.That("initialize returns an instance", mp != null);
            Check.Equal("instance property read", token, mp!.ApiToken);
            Check.That("class box identity (mainInstance is the same object)", ReferenceEquals(Mixpanel.MainInstance(), mp));
            Check.Equal("bool property read", false, mp.TrackAutomaticEventsEnabled);

            mp.FlushInterval = 0;   // no timer-driven flush during the test
            Check.Equal("property write-back", 0.0, mp.FlushInterval);

            mp.Track("nbtest_event");
            Check.That("track(event:) returns", true);

            var identified = new TaskCompletionSource();
            mp.Identify("nbtest-user-42", false, () => identified.TrySetResult());
            var ok = await Task.WhenAny(identified.Task, Task.Delay(10000)) == identified.Task;
            Check.That("identify completion block called", ok);
            Check.Equal("distinct id read back", "nbtest-user-42", mp.DistinctId);
            Check.Equal("getDistinctId()", "nbtest-user-42", mp.GetDistinctId());

            // properties are [String: MixpanelType]: checked element by element (MixpanelType is a Swift protocol)
            var props = NSDictionary<NSString, NSObject>.FromObjectsAndKeys(
                new NSObject[] { new NSString("blue"), NSNumber.FromInt32(42), NSNumber.FromBoolean(true) },
                new NSString[] { new("nb_color"), new("nb_count"), new("nb_flag") }, 3);
            var registered = mp.RegisterSuperProperties(props, out var err);
            Check.That("registerSuperProperties with string/number/bool", registered && err == null, err?.LocalizedDescription ?? "");
            // the SDK applies super properties on its tracking queue: poll until they are visible
            var current = mp.CurrentSuperProperties();
            for (int i = 0; i < 50 && current[new NSString("nb_color")] == null; i++) { await Task.Delay(100); current = mp.CurrentSuperProperties(); }
            Check.Equal("super properties read back", "blue/42/1",
                $"{current[new NSString("nb_color")]}/{current[new NSString("nb_count")]}/{current[new NSString("nb_flag")]}");
            var tracked = mp.Track("nbtest_props", props, out err);
            Check.That("track(event:properties:) returns", tracked && err == null, err?.LocalizedDescription ?? "");
            var bad = NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("ok"), new UIView() }, new NSString[] { new("nb_ok"), new("nb_view") }, 2);
            var rejected = !mp.RegisterSuperProperties(bad, out err);
            await Task.Delay(1000);   // had the call reached the SDK, its queue would have applied it by now
            current = mp.CurrentSuperProperties();
            Check.That("a non-conforming value fails visibly and nothing reaches the library",
                rejected && err != null && current[new NSString("nb_ok")] == null, err?.LocalizedDescription ?? "no error");

            var reset = new TaskCompletionSource();
            mp.Reset(() => reset.TrySetResult());
            ok = await Task.WhenAny(reset.Task, Task.Delay(10000)) == reset.Task;
            Check.That("reset completion block called", ok);
            Check.That("reset gives a new distinct id", mp.DistinctId != "nbtest-user-42" && mp.DistinctId.Length > 0, "distinctId=" + mp.DistinctId);
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }
}
