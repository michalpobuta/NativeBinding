using Com.Mixpanel.Android.Eventbridge;
using Com.Mixpanel.Android.Mpmetrics;
using MixpanelAndroidBinding;
using Org.Json;

namespace NbExpCorpus;

// com.mixpanel.android:mixpanel-android (generated binding). Made-up project token (32 hex digits, belongs to nobody).
public static partial class Checks
{
    const string FakeToken = "0123456789abcdef0123456789abcdef";

    static async Task Run(Android.App.Application app)
    {
        await Task.Yield();
        var mp = MixpanelAPI.GetInstance(app, FakeToken, false);
        Check("getInstance with a made-up token", mp != null, mp?.GetType().FullName ?? "null");
        if (mp == null) return;
        var again = MixpanelAPI.GetInstance(app, FakeToken, false);
        Check("same instance for the same token", again != null && again.Handle == mp.Handle || (again?.Equals(mp) ?? false), "");

        mp.Identify("nbexp-test-user");
        Check("identify read back", mp.DistinctId == "nbexp-test-user", $"distinctId={mp.DistinctId}");

        var props = new JSONObject();
        props.Put("nbexp_answer", 42);
        props.Put("nbexp_name", "binding");
        mp.RegisterSuperProperties(props);
        var sup = mp.SuperProperties;
        Check("super properties read back (JSONObject through the binding)",
            sup != null && sup.OptInt("nbexp_answer") == 42 && sup.OptString("nbexp_name") == "binding", sup?.ToString() ?? "null");

        mp.Track("nbexp_check", props);
        Check("track an event", true, "no exception");

        // eventElapsedTime is whole seconds in Mixpanel 8.x (milliseconds / 1000 in long arithmetic)
        mp.TimeEvent("nbexp_timed");
        await Task.Delay(2200);
        var elapsed = mp.EventElapsedTime("nbexp_timed");
        Check("timed event: elapsed time computed in Java", elapsed >= 2 && elapsed < 10, $"elapsed={elapsed} s after 2.2 s");

        // a Flow of a corpus library: MixpanelEventBridge.events() is a SharedFlow of the tracked events (no replay, so
        // the event is tracked again until the collection, which starts on Dispatchers.Default, has subscribed)
        using (var cts = new CancellationTokenSource(15000))
        {
            var consumer = System.Environment.CurrentManagedThreadId;
            var received = Task.Run(async () =>
            {
                await foreach (var e in MixpanelEventBridge.Instance!.Events()!.AsAsyncEnumerable<MixpanelEvent>(cts.Token))
                    if (e?.EventName == "nbexp_flow_event") return $"{e.EventName} n={e.Properties?.OptInt("nbexp_n")}";
                return "flow ended";
            });
            int n = 0;
            while (!received.IsCompleted && !cts.IsCancellationRequested)
            {
                var p = new JSONObject();
                p.Put("nbexp_n", ++n);
                mp.Track("nbexp_flow_event", p);
                await Task.WhenAny(received, Task.Delay(200));
            }
            string got;
            try { got = await received; } catch (OperationCanceledException) { got = "nothing within 15 s"; }
            Check("Flow of the library: MixpanelEventBridge.events() delivers a tracked event (typed items, loop left early)", got.StartsWith("nbexp_flow_event n="), $"{got} after {n} track call(s)");
        }

        mp.OptOutTracking();
        Check("opt out read back", mp.HasOptedOutTracking, $"hasOptedOutTracking={mp.HasOptedOutTracking}");
    }
}
