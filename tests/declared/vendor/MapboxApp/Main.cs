// Mapbox Maps 11.26.0 declared with NativeBindingSwiftPackage. The getting-started sequence through the binding: a
// made-up public token set with MapboxOptions.accessToken (MapboxCommon, bound through the re-export rule), the full
// MapInitOptions.init with an initial camera and a local style JSON (no network, so the rendering engine and the SDK's
// resources are exercised offline), the map-loaded event (onMapLoaded) and setCamera(to:). A mapbox:// style is loaded
// too and is expected to fail with the made-up token.
using CoreLocation;
using Foundation;
using MapboxBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    const string LocalStyle = """{"version":8,"name":"nb-local","sources":{},"layers":[{"id":"bg","type":"background","paint":{"background-color":"#3366cc"}}]}""";
    // a made-up public token in Mapbox's format (pk.<base64 {"u":"nbexp","a":"fake"}>.<signature>); it belongs to nobody
    const string FakeToken = "pk.eyJ1IjoibmJleHAiLCJhIjoiZmFrZSJ9.AAAAAAAAAAAAAAAAAAAAAA";
    MapView? map;
    string localStyle = "not called";
    int mapLoaded;
    AnyCancelable? loadedSubscription;
    PointAnnotationManager? points;

    protected override double SettleSeconds => 12;

    protected override void Checks(UIViewController root)
    {
        V.Eq("no MBXAccessToken in Info.plist (the token goes through the API)", null, () => NSBundle.MainBundle.ObjectForInfoDictionary("MBXAccessToken")?.ToString());
        V.Eq("MapboxOptions.accessToken set/get", FakeToken, () => { MapboxOptions.AccessToken = FakeToken; return MapboxOptions.AccessToken; });
        V.Runs("MapView(frame:mapInitOptions:) with MapInitOptions(mapOptions:cameraOptions:styleURI:styleJSON:antialiasingSampleCount:locationDataModel:)", () =>
        {
            var camera = new CameraOptions(new CameraState(new CLLocationCoordinate2D(52.2297, 21.0122), UIEdgeInsets.Zero, 5, 0, 0));
            var init = MapInitOptions.Create(MapInitOptions.Create().MapOptions, camera, null, LocalStyle, 1, null);
            map = MapView.Create(root.View!.Bounds, init);
            loadedSubscription = map.MapboxMap.OnMapLoaded.Observe(_ => mapLoaded++);
            root.View.AddSubview(map);
        });
        if (map == null) return;
        V.Eq("initial camera from MapInitOptions (center, zoom)", "52.230 21.012 5", () =>
        {
            var c = map.MapboxMap.CameraState;
            return $"{c.Center.Latitude:F3} {c.Center.Longitude:F3} {c.Zoom}";
        });
        // the engine stores the bearing in radians: 30 comes back as 29.999999999999996, so it is compared to 0.001
        V.Eq("MapboxMap.setCamera(to:) zoom and bearing read back", "7 30.000", () =>
        {
            map.MapboxMap.SetCamera(new CameraOptions { Zoom = 7, Bearing = 30 });
            var c = map.MapboxMap.CameraState;
            return $"{c.Zoom} {c.Bearing:F3}";
        });
        V.Eq("mapView.window", true, () => map.Window != null);
        V.Is("mapView.mapboxMap", () => map.MapboxMap?.GetType().Name, v => (string?)v == "MapboxMap");
        V.Is("ornaments: logo view (image from the SDK's resource bundle)", () => map.Ornaments.LogoView?.Bounds.Size.ToString(), v => v != null);
        V.Is("ornaments: compass view", () => map.Ornaments.CompassView?.GetType().Name, v => v != null);
        V.Runs("loadStyleJSON (local style, no network) with C# completion", () =>
            map.MapboxMap.LoadStyleJSON(LocalStyle, err =>
            {
                localStyle = err == null ? "ok" : $"error {err.Domain} {err.Code} {err.LocalizedDescription}";
                try
                {
                    points = map.Annotations.MakePointAnnotationManager("nb-points");
                    points.Annotations = new[] { new PointAnnotation(new CLLocationCoordinate2D(52.2297, 21.0122)) };
                }
                catch (Exception e) { localStyle += " annotations threw " + V.Describe(e); }
            }));
        var b = NSBundle.MainBundle.PathForResource("MapboxMaps_MapboxMaps", "bundle");
        Check.Log("INFO MapboxMaps_MapboxMaps.bundle in the main bundle: " + V.Rel(b));
    }

    protected override void Late()
    {
        Check.Log("INFO local style: " + localStyle);
        Check.That("onMapLoaded observed (C# handler called by the SDK)", mapLoaded > 0, "events=" + mapLoaded);
        Check.That("local style loaded (C# completion called by the SDK)", localStyle == "ok", localStyle);
        V.Eq("point annotation manager holds the annotation", 1, () => points?.Annotations.Length);
        // a style from Mapbox's servers: expected to fail with the made-up token; the result is recorded, not checked
        map?.MapboxMap.LoadStyleURI(StyleURI.Streets, err => Check.Log("INFO mapbox:// style: " + (err == null ? "ok" : $"error {err.Domain} {err.Code} {err.LocalizedDescription}")));
    }
}
