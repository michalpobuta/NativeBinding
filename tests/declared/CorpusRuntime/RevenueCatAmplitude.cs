using RC = Com.Revenuecat.Purchases;
using AmpAndroid = Com.Amplitude.Android;
using AmpCore = Com.Amplitude.Core;

namespace NbExpCorpus;

// com.revenuecat.purchases:purchases and com.amplitude:analytics-android declared together in one plain .NET for Android
// app (the coordinator's TwoLibs app of 2026-11-28, made permanent), built once in Debug and once in Release with R8.
// Made-up keys only; the SDKs contact their vendors by themselves, we add no network call. RevenueCat's await* functions are
// @JvmSynthetic: they are reached through the generated reflection facade, and their results are typed Tasks.
public static partial class Checks
{
    sealed class CustomerInfoCallback : Java.Lang.Object, RC.Interfaces.IReceiveCustomerInfoCallback
    {
        public readonly TaskCompletionSource<string> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void OnError(RC.PurchasesError error) => Done.TrySetResult($"onError code={error.Code} message={error.Message}");
        public void OnReceived(RC.CustomerInfo customerInfo) => Done.TrySetResult($"onReceived originalAppUserId={customerInfo.OriginalAppUserId}");
    }

    static async Task Try(string name, Func<Task<(bool ok, string detail)>> f)
    {
        try { var (ok, detail) = await f(); Check(name, ok, detail); }
        catch (Exception e) { Check(name, false, e.GetType().FullName + ": " + e.Message); }
    }

    /// <summary>A RevenueCat error that arrived through the Task as the SDK's own exception type.</summary>
    static (bool, string) RevenueCatOutcome<T>(Task<T> t, Func<T, string> describe)
    {
        if (t.IsCompletedSuccessfully) return (true, "result: " + describe(t.Result));
        var e = t.Exception?.InnerException;
        return e is RC.PurchasesException pe ? (true, $"RevenueCat's error through the Task: PurchasesException code={pe.Code} ({pe.Error?.Message})") : (false, e?.GetType().FullName + ": " + e?.Message);
    }

    static async Task Run(Android.App.Application app)
    {
        var ctx = app.ApplicationContext!;

        // ---- RevenueCat: synchronous part on the main thread
        Check("rc static property", RC.Purchases.FrameworkVersion == "11.5.0", "frameworkVersion=" + RC.Purchases.FrameworkVersion);
        var purchases = await OnMain(() =>
        {
            var cfg = new RC.PurchasesConfiguration.Builder(ctx, "goog_NbMadeUpKey00000000000000000").Build();
            return RC.Purchases.Configure(cfg);
        });
        Check("rc configure (made-up key)", purchases != null && RC.Purchases.IsConfigured, "isConfigured=" + RC.Purchases.IsConfigured);
        Check("rc shared instance identity", Android.Runtime.JNIEnv.IsSameObject(RC.Purchases.SharedInstance.Handle, purchases!.Handle), "same Java object");
        Check("rc instance property", purchases.AppUserID.StartsWith("$RCAnonymousID:"), "appUserID prefix=" + new string(purchases.AppUserID.Take(15).ToArray()));

        await Try("rc callback into C#", async () =>
        {
            var cb = new CustomerInfoCallback();
            await OnMain(() => { purchases.GetCustomerInfo(cb); return true; });
            var first = await Task.WhenAny(cb.Done.Task, Task.Delay(90000));
            return (first == cb.Done.Task, first == cb.Done.Task ? cb.Done.Task.Result : "no callback within 90 s");
        });

        // ---- RevenueCat: @JvmSynthetic suspend functions through the reflection facade, typed results
        await Try("rc awaitOfferings (@JvmSynthetic suspend) -> Task<Offerings>", async () =>
        {
            Task<RC.Offerings> t = RC.CoroutinesExtensionsCommonKt.AwaitOfferingsAsync(purchases);
            await Task.WhenAny(t, Task.Delay(90000));
            if (!t.IsCompleted) return (false, "no completion within 90 s");
            return RevenueCatOutcome(t, o => $"{o.All.Count} offerings");
        });
        await Try("rc awaitCustomerInfo (@JvmSynthetic suspend) -> Task<CustomerInfo>", async () =>
        {
            var policy = RC.CacheFetchPolicy.Values()![0];
            Task<RC.CustomerInfo> t = RC.CoroutinesExtensionsKt.AwaitCustomerInfoAsync(purchases, policy);
            await Task.WhenAny(t, Task.Delay(90000));
            if (!t.IsCompleted) return (false, "no completion within 90 s");
            var (ok, d) = RevenueCatOutcome(t, c => "originalAppUserId=" + c.OriginalAppUserId);
            return (ok, $"fetchPolicy={policy}; {d}");
        });
        await Try("rc awaitStorefrontLocale -> Task<Java.Util.Locale>", async () =>
        {
            Task<Java.Util.Locale> t = RC.CoroutinesExtensionsKt.AwaitStorefrontLocaleAsync(purchases);
            await Task.WhenAny(t, Task.Delay(90000));
            if (!t.IsCompleted) return (false, "no completion within 90 s");
            return RevenueCatOutcome(t, l => "locale=" + l);
        });
        await Try("rc suspend facade (not synthetic) -> Task<string>", async () =>
        {
            Task<string> t = RC.CoroutinesExtensionsCommonKt.AwaitStorefrontCountryCodeAsync(purchases);
            await Task.WhenAny(t, Task.Delay(90000));
            if (!t.IsCompleted) return (false, "no completion within 90 s");
            return RevenueCatOutcome(t, s => "country=" + s);
        });
        await Try("rc @JvmSynthetic suspend, token cancelled before the call", async () =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            try { await RC.CoroutinesExtensionsCommonKt.AwaitOfferingsAsync(purchases, cts.Token); return (false, "completed"); }
            catch (OperationCanceledException e) { return (true, e.GetType().Name); }
        });
        await Try("rc @JvmSynthetic non-suspend function through the facade", () =>
        {
            // an Intent without RevenueCat's deep link is not a web purchase redemption: Kotlin returns null
            var r = RC.IntentExtensionsKt.AsWebPurchaseRedemption(new Android.Content.Intent("dev.nbexp.NOTHING"));
            return Task.FromResult((r == null, "asWebPurchaseRedemption(intent)=" + (r?.ToString() ?? "null")));
        });

        // ---- Amplitude
        AmpAndroid.Amplitude? amp = null;
        await Try("amp configuration", () =>
        {
            amp = new AmpAndroid.Amplitude(new AmpAndroid.Configuration("nbMadeUpKey0123456789abcdef01234", ctx));
            return Task.FromResult((amp.Configuration.ApiKey == "nbMadeUpKey0123456789abcdef01234", "apiKey round-trips"));
        });
        await Try("amp track + setUserId + flush", () =>
        {
            var r = amp!.Track("nb_test_event").SetUserId("nb-user-1");
            amp.Flush();
            return Task.FromResult((r != null, "returned " + r?.GetType().FullName));
        });
        var storage = new AmpCore.Utilities.InMemoryStorage();
        System.Collections.Generic.IList<Java.Lang.Object>? batch = null;
        await Try("amp suspend Unit: write then read", async () =>
        {
            await storage.WriteAsync(AmpCore.IStorage.Constants.LastEventId!, "42");
            var v = storage.Read(AmpCore.IStorage.Constants.LastEventId!);
            return (v == "42", "read=" + v);
        });
        await Try("amp suspend with an object argument", async () =>
        {
            await storage.WriteEventAsync(new AmpCore.Events.BaseEvent { EventType = "nb_storage_event" });
            batch = storage.ReadEventsContent();
            return (batch.Count == 1, "contents=" + batch.Count);
        });
        await Try("amp suspend returning String", async () =>
        {
            var s = await storage.GetEventsStringAsync(batch![0]);
            return (s.Contains("nb_storage_event"), "length=" + s.Length);
        });
        await Try("amp suspend through the interface extension", async () =>
        {
            await AmpCore.IStorageNBAsyncExtensions.RolloverAsync(storage);
            return (true, "completed");
        });
        await Try("amp suspend returning a library class -> Task<BaseEvent?>", async () =>
        {
            var handler = new AmpCore.Platform.Intercept.IdentifyInterceptInMemoryStorageHandler(new AmpCore.Utilities.InMemoryStorage());
            Task<AmpCore.Events.BaseEvent?> t = handler.GetTransferIdentifyEventAsync();
            var e = await t;
            return (true, "nothing intercepted: " + (e?.EventType ?? "null"));
        });
        await Try("amp 200 suspend calls in parallel", async () =>
        {
            var s2 = new AmpCore.Utilities.InMemoryStorage();
            await Task.WhenAll(Enumerable.Range(0, 200).Select(i => s2.WriteAsync(AmpCore.IStorage.Constants.LastEventTime!, i.ToString())));
            var v = s2.Read(AmpCore.IStorage.Constants.LastEventTime!);
            return (int.TryParse(v, out var n) && n >= 0 && n < 200, "last=" + v);
        });
        await Try("amp user id set through the SDK's own coroutine", async () =>
        {
            for (int i = 0; i < 100 && amp!.UserId != "nb-user-1"; i++) await Task.Delay(200);
            return (amp!.UserId == "nb-user-1", "userId=" + amp.UserId);
        });
        // ---- Shortened forms of Kotlin default arguments (JNI overloads calling the $default helper or the synthetic
        // constructor; experiment X2). Each check compares the shortened call with the full call given the default the
        // library's bytecode computes (read with javap from the pinned artifacts, docs/design-notes.md), and prefers defaults
        // that are not zero/null, so that a wrong mask bit or a wrong receiver would show.
        await Try("defaults: extension function, String default \"\" (RemoteConfigClientKt.getString(map, key))", () =>
        {
            var map = new System.Collections.Generic.Dictionary<string, Java.Lang.Object> { ["present"] = new Java.Lang.String("v") };
            var missing = AmpCore.Remoteconfig.RemoteConfigClientKt.GetString(map, "missing");
            var full = AmpCore.Remoteconfig.RemoteConfigClientKt.GetString(map, "missing", "");
            var present = AmpCore.Remoteconfig.RemoteConfigClientKt.GetString(map, "present");
            return Task.FromResult((missing == "" && full == "" && present == "v", $"missing='{missing ?? "null"}' full='{full}' present='{present}'"));
        });
        await Try("defaults: extension function, List default emptyList()", () =>
        {
            var map = new System.Collections.Generic.Dictionary<string, Java.Lang.Object>();
            var l = AmpCore.Remoteconfig.RemoteConfigClientKt.GetStringList(map, "missing");
            return Task.FromResult((l != null && l.Count == 0, "list=" + (l == null ? "null" : "count " + l.Count)));
        });
        await Try("defaults: constructor, Boolean default true (NetworkTrackingOptions(captureRules))", () =>
        {
            var rules = new System.Collections.Generic.List<AmpCore.Network.NetworkTrackingOptions.CaptureRule>();
            var shortened = new AmpCore.Network.NetworkTrackingOptions(rules);
            var two = new AmpCore.Network.NetworkTrackingOptions(rules, new System.Collections.Generic.List<string> { "example.invalid" });
            var full = new AmpCore.Network.NetworkTrackingOptions(rules, new System.Collections.Generic.List<string>(), true);
            var ok = shortened.IgnoreAmplitudeRequests && shortened.IgnoreHosts.Count == 0 && shortened.Equals(full) && two.IgnoreAmplitudeRequests && two.IgnoreHosts.Count == 1;
            return Task.FromResult((ok, $"ignoreAmplitudeRequests={shortened.IgnoreAmplitudeRequests} ignoreHosts={shortened.IgnoreHosts.Count} equalsFull={shortened.Equals(full)} twoArgs={two.IgnoreAmplitudeRequests}/{two.IgnoreHosts.Count}"));
        });
        await Try("defaults: constructor, long default currentTimeMillis() (ClickInfo(x, y))", () =>
        {
            var before = Java.Lang.JavaSystem.CurrentTimeMillis();
            var c = new AmpAndroid.FrustrationInteractionsDetector.ClickInfo(1.5f, 2.5f);
            var after = Java.Lang.JavaSystem.CurrentTimeMillis();
            var ok = c.Timestamp >= before && c.Timestamp <= after && c.GetX() == 1.5f && c.GetY() == 2.5f;
            return Task.FromResult((ok, $"timestamp within [{before},{after}]: {c.Timestamp >= before && c.Timestamp <= after}; x={c.GetX()} y={c.GetY()}"));
        });
        await Try("defaults: instance method, defaults read from the receiver (data class copy)", () =>
        {
            var props = new System.Collections.Generic.Dictionary<string, Java.Lang.Object> { ["k"] = new Java.Lang.String("v") };
            var id = new Com.Amplitude.Analytics.Connector.Identity("u", "d", props);
            var same = id.Copy();
            var changed = id.Copy("w");
            var ok = same.Equals(id) && !Android.Runtime.JNIEnv.IsSameObject(same.Handle, id.Handle) && changed.Equals(new Com.Amplitude.Analytics.Connector.Identity("w", "d", props))
                     && changed.DeviceId == "d" && changed.UserProperties.Count == 1;
            return Task.FromResult((ok, $"copy()==original: {same.Equals(id)}; copy(\"w\"): userId={changed.UserId} deviceId={changed.DeviceId} props={changed.UserProperties.Count}"));
        });
        await Try("defaults: constructor with a null default (RevenueCat PurchasesError(code), VirtualCurrency(balance, name, code))", () =>
        {
            var code = RC.PurchasesErrorCode.Values()![0];
            var e = new RC.PurchasesError(code);
            var v = new RC.Virtualcurrencies.VirtualCurrency(5, "Gems", "GEM");
            var ok = e.Equals(new RC.PurchasesError(code, null)) && e.UnderlyingErrorMessage == null && v.Equals(new RC.Virtualcurrencies.VirtualCurrency(5, "Gems", "GEM", null)) && v.Balance == 5;
            return Task.FromResult((ok, $"error={e.Code} message={e.Message}; currency={v.Name} balance={v.Balance}"));
        });
        await Try("suspend after GC", async () =>
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); Java.Lang.JavaSystem.Gc(); }
            await storage.WriteAsync(AmpCore.IStorage.Constants.AppVersion!, "9");
            return (storage.Read(AmpCore.IStorage.Constants.AppVersion!) == "9", "read=" + storage.Read(AmpCore.IStorage.Constants.AppVersion!));
        });
    }
}
