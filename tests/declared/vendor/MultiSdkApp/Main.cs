// Firebase, Google Maps and AppsFlyer declared as three NativeBindingSwiftPackage items in one app, as real apps do.
// Each SDK is started the way its own app does it; the checks are a subset of FirebaseApp, GoogleMapsApp, AppsFlyerApp.
using AppsFlyerBinding;
using CoreLocation;
using FirebaseBinding;
using Foundation;
using GoogleMapsBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class MapEvents : GMSMapViewDelegate
{
    public int Idle;
    public override void MapViewIdleAtCameraPosition(GMSMapView mapView, GMSCameraPosition position) => Idle++;
}

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    readonly MapEvents mapEvents = new();
    int authStateCalls, afStart;
    string afResult = "not called";

    protected override double SettleSeconds => 12;

    protected override void Checks(UIViewController root)
    {
        // Firebase first, as its documentation asks
        V.Eq("Firebase: FirebaseVersion()", "13.2.0", () => FirebaseCoreGlobals.FirebaseVersion());
        V.Runs("Firebase: configure(options:) with made-up identifiers", () =>
        {
            var o = FirebaseOptions.Create("1:000000000001:ios:0000000000000001", "000000000001");
            o.ApiKey = "AIzaSyNBexp0000FakeFirebaseKey000000000";
            o.ProjectID = "nbexp-fake-project";
            o.BundleID = "dev.nbexp.vendor.multisdk";
            FirebaseApp.Configure(o);
        });
        V.Eq("Firebase: app() name", "__FIRAPP_DEFAULT", () => FirebaseApp.App()?.Name);
        V.Eq("Firebase: Analytics.logEvent", "no error", () => { Analytics.LogEvent("nb_multi", null, out var err); return err?.LocalizedDescription ?? "no error"; });
        V.Runs("Firebase: Auth state listener", () => Auth.AuthMethod().AddStateDidChangeListener((a, u) => authStateCalls++));
        V.Eq("Firebase: Messaging.isAutoInitEnabled", true, () => Messaging.MessagingMethod().IsAutoInitEnabled);

        V.Eq("Google Maps: provideAPIKey(made-up key)", true, () => GMSServices.ProvideAPIKey("AIzaSyNBexp0000FakeKey00000000000000000"));
        V.Is("Google Maps: sdkVersion", () => GMSServices.SdkVersion(), v => v is string s && s.StartsWith("11.4"));
        GMSMapView? map = null;
        V.Runs("Google Maps: GMSMapView added to the view hierarchy with a C# delegate", () =>
        {
            var options = GMSMapViewOptions.Create();
            options.Frame = root.View!.Bounds;
            options.Camera = GMSCameraPosition.Create(52.2297, 21.0122, 11);
            map = GMSMapView.Create(options);
            map.Delegate = mapEvents;
            root.View.AddSubview(map);
        });
        V.Runs("Google Maps: marker on the map", () => { var m = GMSMarker.Create(new CLLocationCoordinate2D(52.2297, 21.0122)); m.Title = "Warsaw"; m.Map = map; });

        var af = AppsFlyerLib.Shared();
        V.Is("AppsFlyer: getSdkVersion names 7.0.4", () => af.GetSdkVersion(), v => v is string s && s.Contains("7.0.4"));
        V.Runs("AppsFlyer: initialize + start(completionHandler:)", () =>
        {
            af.Initialize("NBexpFakeDevKey0000000", "000000001");
            af.Start((d, e) => { afStart++; afResult = e == null ? "ok" : $"error {e.Domain} {e.Code} {e.LocalizedDescription}"; });
        });
    }

    protected override void Late()
    {
        Check.That("Firebase: Auth state listener called", authStateCalls > 0, $"calls={authStateCalls}");
        Check.That("Google Maps: C# delegate called (idleAtCameraPosition)", mapEvents.Idle > 0, $"idle={mapEvents.Idle}");
        Check.That("AppsFlyer: start completion called", afStart > 0, afResult);
        foreach (var name in new[] { "GULAppEnvironmentUtil", "GDTCORTransport", "FBLPromise", "GMSServices", "AppsFlyerLib" })
            Check.Log($"INFO class {name}: {(V.HasClass(name) ? ((IntPtr)ObjCRuntime.Class.GetHandle(name)).ToString("x") : "absent")}");
    }
}
