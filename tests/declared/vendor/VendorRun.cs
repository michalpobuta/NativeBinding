// Shared by the vendor SDK apps in tests/declared/vendor (docs/research/vendor-sdks-at-runtime.md).
// Each check is isolated: an exception (managed or a marshaled Objective-C one) fails that check only.
// After the checks the app waits SettleSeconds so the SDKs' asynchronous start-up shows in the device log, prints what
// the bundle holds, prints READY (the runner takes a screenshot) and exits with DONE.
using Foundation;
using ObjCRuntime;
using UIKit;

public abstract class VendorAppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }

    protected abstract void Checks(UIViewController root);
    protected virtual void Late() { }
    protected virtual double SettleSeconds => 8;

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    // the window belongs to the scene (tests/apps/Scene.cs): what FinishedLaunching did before the iOS 27 SDK runs here
    public void SceneConnected(UIWindowScene scene)
    {
        // the simulator's locale may print 52,2297: every value is compared in the invariant culture
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        Window = new UIWindow(scene) { RootViewController = new UIViewController() };
        Window.RootViewController.View!.BackgroundColor = UIColor.White;
        Window.MakeKeyAndVisible();
        Check.Log("INFO runtime " + Check.Runtime());
        try { Checks(Window.RootViewController); }
        catch (Exception e) { Check.Crash(e); }
        NSTimer.CreateScheduledTimer(SettleSeconds, _ =>
        {
            try { Late(); }
            catch (Exception e) { Check.That("late checks", false, V.Describe(e)); }
            V.LogBundles();
            Check.Log("READY");
            NSTimer.CreateScheduledTimer(2, __ => Check.Done());
        });
    }
}

static class V
{
    public static string Describe(Exception e) =>
        (e is ObjCException oe ? $"ObjCException {oe.Name}: {oe.Reason}" : e.GetType().Name + ": " + e.Message).Replace('\n', ' ');

    /// <summary>Equality check whose actual value may throw.</summary>
    public static void Eq(string name, object? expected, Func<object?> actual)
    {
        try { Check.Equal(name, expected?.ToString(), actual()?.ToString()); }
        catch (Exception e) { Check.That(name, false, "threw " + Describe(e)); }
    }

    /// <summary>Predicate check; the detail shows the value that was looked at.</summary>
    public static void Is(string name, Func<object?> value, Func<object?, bool> ok)
    {
        try { var v = value(); Check.That(name, ok(v), "value=" + (v?.ToString() ?? "null")); }
        catch (Exception e) { Check.That(name, false, "threw " + Describe(e)); }
    }

    /// <summary>Runs an action; passes when it does not throw.</summary>
    public static void Runs(string name, Action a)
    {
        try { a(); Check.That(name, true); }
        catch (Exception e) { Check.That(name, false, "threw " + Describe(e)); }
    }

    public static bool HasClass(string objcName) => Class.GetHandle(objcName) != IntPtr.Zero;

    public static string Rel(string? p)
    {
        if (p == null) return "null";
        var b = NSBundle.MainBundle.BundlePath;
        return p.StartsWith(b) ? "<app>" + p[b.Length..] : p;
    }

    /// <summary>Path of a resource looked up the way the SDK documents it, relative to the app bundle.</summary>
    public static string? Find(NSBundle bundle, string name, string? ext) => bundle.PathForResource(name, ext);

    public static void LogBundles()
    {
        var fw = Path.Combine(NSBundle.MainBundle.BundlePath, "Frameworks");
        if (Directory.Exists(fw))
            foreach (var d in Directory.GetDirectories(fw).OrderBy(x => x))
            {
                Check.Log("INFO embedded " + Path.GetFileName(d));
                foreach (var e in Directory.GetFileSystemEntries(d).OrderBy(x => x))
                    if (e.EndsWith(".bundle") || e.EndsWith(".xcprivacy") || e.EndsWith(".plist") && !e.EndsWith("Info.plist"))
                        Check.Log("INFO   contains " + Path.GetFileName(e));
            }
        foreach (var b in NSBundle._AllBundles.Concat(NSBundle.AllFrameworks).Select(b => Rel(b.BundlePath)).Distinct().OrderBy(x => x))
            if (b.StartsWith("<app>")) Check.Log("INFO loaded bundle " + b);
    }
}
