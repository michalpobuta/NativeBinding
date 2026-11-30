// tests/fixtures/ObjcPkg (Objective-C source target) and tests/fixtures/BinPkg (binary targets built from our own
// Objective-C during the test run) through the GENERATED bindings. Every check compares a value computed in native code.
using System.Runtime.InteropServices;
using BinKitBinding;
using Foundation;
using ObjcKitBinding;
using ObjCRuntime;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

// an Objective-C protocol of the clang module, implemented in C#
class Names : OKGreeterDelegate
{
    public int Finished;
    public override string GreeterNameForIndex(OKGreeter greeter, nint index) => $"name{index}-of-{greeter.Prefix}";
    public override void GreeterDidFinish(OKGreeter greeter) => Finished++;
}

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
            ObjcKit();
            await ObjcKitAsync();
            BinKit();
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }

    void ObjcKit()
    {
        // UIKit subclass used as a real view (inherited initWithFrame:)
        var view = OKCounterView.Create(new CoreGraphics.CGRect(0, 0, 120, 40));
        Window!.RootViewController!.View!.AddSubview(view);
        view.Increment();
        view.Increment();
        Check.Equal("UIView subclass", "2 inHierarchy=True label=2", $"{view.Count} inHierarchy={view.Superview != null} label={view.Label.Text}");

        // protocol implemented in C#: native code asks the C# delegate
        var greeter = OKGreeter.Create("Hi");
        var names = new Names();
        greeter.Delegate = names;
        Check.Equal("delegate in C#", "Hi name3-of-Hi finished=1/1", $"{greeter.Greet(3)} finished={names.Finished}/{greeter.FinishCount}");

        // category method
        Check.Equal("category", "HEY!", greeter.Shout("hey"));

        // NS_ENUM and NS_OPTIONS, read back as native code saw them
        // an NS_ENUM crosses by its raw value (<Module>.cenums.json from clang): the C# cases carry the Objective-C values,
        // the property is settable and methods keep their natural signature (no Unknown case, no out NSError)
        greeter.Color = OKColor.Green;
        greeter.Flags = OKFlags.Bold | OKFlags.Italic;
        Check.Equal("NS_ENUM + NS_OPTIONS", "color=2 flags=3 back=Green/3", greeter.DescribeColor(greeter.Color, greeter.Flags) + $" back={greeter.Color}/{greeter.Flags}");
        Check.Equal("NS_ENUM C# values are the Objective-C values", "1 2 4", $"{(long)OKColor.Red} {(long)OKColor.Green} {(long)OKColor.Blue}");
        // a value the header does not list (an NS_ENUM can hold one) round-trips unchanged instead of trapping
        greeter.Color = (OKColor)8;
        Check.Equal("NS_ENUM value without a case round-trips", "8 color=8 flags=3", $"{(long)greeter.Color} {greeter.DescribeColor((OKColor)8, greeter.Flags)}");
        greeter.Color = OKColor.Green;

        // dictionaries keyed by typed string enums (round 3): NSString keys in C#, the typed keys in the library
        var ps = NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("x"), NSNumber.FromInt32(3) }, new NSString[] { new("name"), new("level") }, 2);
        Check.Equal("typed string key dictionary into native code", "level=3,name=x", greeter.DescribeParams(ps, out var dictError) + (dictError != null ? " error" : ""));
        var st = NSDictionary<NSString, NSString>.FromObjectsAndKeys(new NSString[] { new("granted") }, new NSString[] { new("name") }, 1);
        var echoed = greeter.EchoStatuses(st, out dictError);
        Check.Equal("typed string keys and values both ways", "granted", echoed?[new NSString("name")]?.ToString() ?? "null");
        var opts = NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("com.example") }, new NSString[] { new("UIApplicationOpenURLOptionsSourceApplicationKey") }, 1);
        Check.Equal("UIApplication.OpenURLOptionsKey dictionary", "https://example.com source=com.example", greeter.Open(new NSUrl("https://example.com"), opts, out dictError) + (dictError != null ? " error" : ""));

        // blocks both directions
        string? got = null;
        greeter.Transform("abc", s => s.ToUpperInvariant() + "!", r => got = r);
        Check.Equal("block into native", "[ABC!]", got);
        var upper = greeter.MakeUppercaser();
        Check.Equal("block out of native", "Hi:XYZ", upper("xyz"));

        // NSError** -> out NSError; nullability
        var ok = greeter.LoadName("ann", out var noError);
        var bad = greeter.LoadName("bad", out var error);
        Check.Equal("NSError**", "loaded:ann null | null OKErrorDomain 7 bad name",
            $"{ok} {(noError == null ? "null" : "error")} | {(bad == null ? "null" : bad)} {error?.Domain} {error?.Code} {error?.LocalizedDescription}");
        Check.Equal("nullability", "A|null", $"{greeter.Lookup("a")}|{greeter.Lookup("missing") ?? "null"}");

        // C function, extern constant, #define constants, C struct
        var p = ObjcKitGlobals.OKPointMake(3, 4);
        Check.Equal("C function + C struct", "5 7 5", $"{ObjcKitGlobals.OKPointLength(p)} {ObjcKitGlobals.OKAdd(3, 4)} {greeter.Length(new OKPoint(3, 4))}");
        Check.Equal("extern constant", "1.0-objckit OKErrorDomain", $"{ObjcKitGlobals.OKVersion} {ObjcKitGlobals.OKErrorDomain}");
        Check.Equal("#define constants", "42 objckit", $"{ObjcKitGlobals.OKMAGIC} {ObjcKitGlobals.OKNAME}");

        // static protocol requirements reached through a metatype (Class<OKService>)
        var service = OKRegistry.Service();
        Check.Equal("static requirement via metatype", "default-service 42", $"{service.ServiceName()} {service.Twice(21)}");

        // lightweight generics: OKBox<ObjectType> is skipped with a reason (report); a generic collection result binds
        Check.Equal("generic collection", "a,b,c", string.Join(",", OKBoxes.Words("a b c")));
    }

    async Task ObjcKitAsync()
    {
        // completion handler (its async twin is bound through it) and the [Async] C# variant
        var greeter = OKGreeter.Create("tw");
        var tcs = new TaskCompletionSource<string>();
        greeter.FetchValue((v, e) => tcs.SetResult(v ?? ("error " + e?.Code)));
        var viaBlock = await tcs.Task;
        var viaAsync = await greeter.FetchValueAsync();
        Check.Equal("completion handler + async twin", "value-of-tw value-of-tw", $"{viaBlock} {viaAsync}");
    }

    void BinKit()
    {
        // static framework of several objects: BKTag.o holds only the category BKEntry(Tag) and defines no symbol anyone
        // references, so only -ObjC (the wrapper's linker flag for Objective-C/binary modules) puts it into the wrapper
        var entry = BKEntry.Create("e1");
        Check.Equal("static binary class + category in its own object (-ObjC)", "e1 tag:e1", $"{entry.Name} {entry.Tag()}");
        var plugin = BKPlugin.Create();
        Check.Equal("second class of the static archive", "plugin-by-name", plugin.PluginName());
        Check.Equal("C function of a binary module", "bkstatic-1", BKStaticGlobals.BKStaticVersion());

        // dynamic framework, embedded in the app
        Check.Equal("dynamic binary framework", "hello from BKDynamic", BKDynamicGreeter.Create().Hello());
        var dyn = Path.Combine(NSBundle.MainBundle.BundlePath, "Frameworks", "BKDynamic.framework");
        Check.Equal("dynamic framework privacy manifest", true, File.Exists(Path.Combine(dyn, "PrivacyInfo.xcprivacy")));

        // resources of the static framework carried in the wrapper framework
        var wrapper = NSBundle.FromClass(new Class("BKEntry")).BundlePath;
        var res = Path.Combine(wrapper, "NBResources_BKStatic.bundle");
        var text = File.Exists(Path.Combine(res, "BKStatic.bundle", "hello.txt")) ? File.ReadAllText(Path.Combine(res, "BKStatic.bundle", "hello.txt")) : "missing";
        Check.Equal("static framework resources", "NBBinKit.framework privacy=True hello from BKStatic.bundle",
            $"{Path.GetFileName(wrapper)} privacy={File.Exists(Path.Combine(res, "PrivacyInfo.xcprivacy"))} {text}");
        // the class declared but implemented nowhere is not in the binding
        Check.Equal("unimplemented class skipped", false, typeof(BKEntry).Assembly.GetTypes().Any(t => t.Name == "BKGhost"));
    }
}
