// Google Maps 11.4.0 declared with NativeBindingSwiftPackage; made-up API key (the map cannot load tiles with it).
using CoreLocation;
using Foundation;
using GoogleMapsBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class MapEvents : GMSMapViewDelegate
{
    public int WillMove, Changed, Idle, TilesStarted, TilesFinished;
    public double LastIdleLatitude;
    public override void MapViewWillMove(GMSMapView mapView, bool gesture) => WillMove++;
    public override void MapViewDidChangeCameraPosition(GMSMapView mapView, GMSCameraPosition position) => Changed++;
    public override void MapViewIdleAtCameraPosition(GMSMapView mapView, GMSCameraPosition position)
    {
        Idle++;
        LastIdleLatitude = position.Target.Latitude;
    }
    public override void MapViewDidStartTileRendering(GMSMapView mapView) => TilesStarted++;
    public override void MapViewDidFinishTileRendering(GMSMapView mapView) => TilesFinished++;
}

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    // a made-up key in Google's key format ("AIza" + 35 characters); it belongs to nobody
    const string FakeKey = "AIzaSyNBexp0000FakeKey00000000000000000";
    GMSMapView? map;
    MapEvents events = new();   // the SDK holds its delegate weakly: the app keeps it alive

    protected override double SettleSeconds => 10;

    protected override void Checks(UIViewController root)
    {
        Check.Log("INFO key length " + FakeKey.Length);
        V.Is("GMSServices.sdkVersion is 11.4.x", () => GMSServices.SdkVersion(), v => v is string s && s.StartsWith("11.4"));
        V.Is("GMSServices.sdkLongVersion", () => GMSServices.SdkLongVersion(), v => v is string s && s.Contains("11.4"));
        V.Eq("GMSServices.provideAPIKey(made-up key)", true, () => GMSServices.ProvideAPIKey(FakeKey));
        V.Is("GMSServices.sharedServices", () => GMSServices.SharedServices()?.GetType().Name, v => v != null);
        V.Is("openSourceLicenseInfo (text read from the SDK's resource bundle)", () => GMSServices.OpenSourceLicenseInfo()?.Length,
             v => v is int n && n > 1000);
        V.Is("kGMSMinZoomLevel / kGMSMaxZoomLevel (extern constants of the binary)", () => $"{GoogleMapsGlobals.KGMSMinZoomLevel} {GoogleMapsGlobals.KGMSMaxZoomLevel}",
             v => v is string s && s.Split(' ') is [var lo, var hi] && float.Parse(lo) >= 1 && float.Parse(hi) >= 20);
        V.Eq("kGMSEarthRadius", 6371009.0, () => GoogleMapsGlobals.KGMSEarthRadius);

        var warsaw = new CLLocationCoordinate2D(52.2297, 21.0122);
        var krakow = new CLLocationCoordinate2D(50.0647, 19.9450);
        V.Is("GMSGeometryDistance Warsaw-Krakow (km)", () => Math.Round(GoogleMapsGlobals.GMSGeometryDistance(warsaw, krakow) / 1000),
             v => v is double km && km > 248 && km < 256);

        var camera = GMSCameraPosition.Create(warsaw.Latitude, warsaw.Longitude, 12);
        V.Eq("GMSCameraPosition target/zoom read back", "52.2297 21.0122 12", () => $"{camera.Target.Latitude} {camera.Target.Longitude} {camera.Zoom}");

        V.Runs("GMSMapView(options:) added to the view hierarchy", () =>
        {
            var options = GMSMapViewOptions.Create();
            options.Frame = root.View!.Bounds;
            options.Camera = camera;
            map = GMSMapView.Create(options);
            root.View.AddSubview(map);
        });
        if (map == null) return;
        V.Eq("map is in the window", true, () => map.Window != null);
        V.Eq("map camera zoom read back", 12f, () => map.Camera.Zoom);
        V.Runs("delegate implemented in C# attached", () => map.Delegate = events);
        V.Eq("delegate read back is the C# object", true, () => ReferenceEquals(map.Delegate, events));
        // an NS_ENUM property with the values the pipeline reads from the headers: plain set/get
        V.Eq("mapType set/get (Hybrid)", GMSMapViewType.Hybrid, () => { map.MapType = GMSMapViewType.Hybrid; return map.MapType; });
        V.Eq("settings.compassButton set/get", true, () => { map.Settings.CompassButton = true; return map.Settings.CompassButton; });
        V.Eq("setMinZoom:maxZoom: read back", "5 15", () => { map.SetMinZoom(5, 15); return $"{map.MinZoom} {map.MaxZoom}"; });

        GMSMarker? marker = null;
        V.Runs("GMSMarker created and put on the map", () =>
        {
            marker = GMSMarker.Create(warsaw);
            marker.Title = "Warsaw";
            marker.Snippet = "made-up";
            marker.Map = map;
        });
        V.Eq("marker title/snippet read back", "Warsaw made-up", () => $"{marker!.Title} {marker.Snippet}");
        V.Eq("marker.map is the map view", true, () => ReferenceEquals(marker!.Map, map));
        V.Is("default marker image (drawn from the SDK's resources)", () => GMSMarker.MarkerImage(UIColor.Red)?.Size.ToString(),
             v => v is string s && s != "{Width=0, Height=0}");
        V.Runs("moveCamera (to Krakow, zoom 10)", () => map.MoveCamera(GMSCameraUpdate.SetTarget(krakow, 10)));
        V.Eq("camera after moveCamera", "50.0647 10", () => $"{Math.Round(map.Camera.Target.Latitude, 4)} {map.Camera.Zoom}");

        var main = NSBundle.MainBundle;
        Check.Log("INFO GoogleMaps_GoogleMapsTarget.bundle in the app's main bundle: " + V.Rel(main.PathForResource("GoogleMaps_GoogleMapsTarget", "bundle")));
        Check.Log("INFO GoogleMaps.bundle in the app's main bundle: " + V.Rel(main.PathForResource("GoogleMaps", "bundle")));
        var fw = NSBundle.FromIdentifier("NBGoogleMaps") ?? NSBundle.AllFrameworks.FirstOrDefault(b => b.BundlePath.EndsWith("NBGoogleMaps.framework"));
        Check.Log("INFO GoogleMaps_GoogleMapsTarget.bundle in NBGoogleMaps.framework: " + V.Rel(fw?.PathForResource("GoogleMaps_GoogleMapsTarget", "bundle")));
    }

    protected override void Late()
    {
        Check.Log($"INFO delegate calls: willMove={events.WillMove} changed={events.Changed} idle={events.Idle} tilesStarted={events.TilesStarted} tilesFinished={events.TilesFinished}");
        Check.That("C# delegate called by the SDK (idleAtCameraPosition)", events.Idle > 0, $"idle={events.Idle} lastLat={events.LastIdleLatitude}");
        Check.That("C# delegate called by the SDK (didChangeCameraPosition)", events.Changed > 0, $"changed={events.Changed}");
        Check.Log($"INFO tiles finished rendering: {events.TilesFinished} (a made-up key cannot load tiles)");
    }
}
