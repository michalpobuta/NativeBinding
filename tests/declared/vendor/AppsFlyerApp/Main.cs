// AppsFlyer 7.0.4 declared with NativeBindingSwiftPackage; made-up dev key and app id (the SDK's servers reject them).
using AppsFlyerBinding;
using Foundation;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class Conversion : AppsFlyerLibDelegate
{
    public int Success, Fail;
    public string? Error;
    public override void OnConversionDataSuccess(NSDictionary conversionInfo) => Success++;
    public override void OnConversionDataFail(NSError error) { Fail++; Error = $"{error.Domain} {error.Code} {error.LocalizedDescription}"; }
}

class DeepLinks : AppsFlyerDeepLinkDelegate
{
    public int Calls;
    public override void DidResolveDeepLink(DeepLinkResult result) => Calls++;
}

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    const string FakeDevKey = "NBexpFakeDevKey0000000";   // 22 characters like a real dev key; belongs to nobody
    const string FakeAppId = "000000001";                 // not an App Store id
    readonly Conversion conversion = new();
    readonly DeepLinks deepLinks = new();
    int startCalls;
    string startResult = "not called";

    protected override double SettleSeconds => 12;

    protected override void Checks(UIViewController root)
    {
        var af = AppsFlyerLib.Shared();
        V.Is("AppsFlyerLib.shared", () => af?.Class.Name, v => (string?)v == "AppsFlyerLib");
        V.Is("getSdkVersion names 7.0.4", () => af.GetSdkVersion(), v => v is string s && s.Contains("7.0.4"));
        V.Eq("AFEventPurchase constant", "af_purchase", () => AppsFlyerLibGlobals.AFEventPurchase);
        V.Runs("initialize(devKey:appId:) with made-up values", () => af.Initialize(FakeDevKey, FakeAppId));
        V.Eq("appsFlyerDevKey read back", FakeDevKey, () => af.AppsFlyerDevKey);
        V.Eq("appleAppID read back", FakeAppId, () => af.AppleAppID);
        V.Eq("customerUserID set/get", "nb-user-1", () => { af.CustomerUserID = "nb-user-1"; return af.CustomerUserID; });
        V.Eq("isDebug set/get", true, () => { af.IsDebug = true; return af.IsDebug; });
        V.Eq("minTimeBetweenSessions set/get", (nuint)7, () => { af.MinTimeBetweenSessions = 7; return af.MinTimeBetweenSessions; });
        V.Runs("delegate implemented in C# attached", () => af.Delegate = conversion);
        V.Eq("delegate read back", true, () => ReferenceEquals(af.Delegate, conversion));
        V.Runs("deepLinkDelegate implemented in C# attached", () => af.DeepLinkDelegate = deepLinks);
        V.Eq("consent object (GDPR user, data usage yes, ads no)", "True True False", () =>
        {
            var c = AppsFlyerConsent.Create(true, false);
            af.SetConsentData(c);
            return $"{c.IsUserSubjectToGDPR} {c.HasConsentForDataUsage} {c.HasConsentForAdsPersonalization}";
        });
        V.Eq("classes reached only by name are linked (-ObjC): AppsFlyerShareInviteHelper, AppsFlyerLinkGenerator", "True True",
             () => $"{V.HasClass("AppsFlyerShareInviteHelper")} {V.HasClass("AppsFlyerLinkGenerator")}");
        V.Runs("start(completionHandler:)", () => af.Start((dict, err) =>
        {
            startCalls++;
            startResult = err != null ? $"error {err.Domain} {err.Code} {err.LocalizedDescription}" : "ok " + dict?.Count;
        }));
        V.Is("AppsFlyer UID after start", () => af.GetAppsFlyerUID(), v => v is string s && s.Length > 10);
        Check.Log("INFO NBResources_AppsFlyerLib.bundle (privacy manifest carrier): " +
                  V.Rel(NSBundle.AllFrameworks.FirstOrDefault(b => b.BundlePath.EndsWith("NBAppsFlyer.framework"))?.PathForResource("NBResources_AppsFlyerLib", "bundle")));
    }

    protected override void Late()
    {
        Check.Log($"INFO start completion: calls={startCalls} {startResult}");
        Check.Log($"INFO conversion delegate: success={conversion.Success} fail={conversion.Fail} {conversion.Error}");
        Check.That("start completion handler (C# block) called by the SDK", startCalls > 0, startResult);
    }
}
