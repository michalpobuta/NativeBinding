// tests/fixtures/RulesPkg through the GENERATED binding: one check per rule that has no convenient real library.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Foundation;
using ObjCRuntime;
using RulesBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

// a .NET implementation of an @objc protocol of the library (bound directly, no adapter)
class MySizing : Sizing
{
    public override Edge Edge => Edge.Bottom;
    public override NFloat ScaleFor(NFloat value) => value * 10;
}

// a .NET implementation of a Swift protocol with a throwing and an async requirement (adapter)
class MySource : Source
{
    public override string Load(string key, out NSError error)
    {
        if (key == "bad") { error = new NSError(new NSString("MySource"), 7); return null!; }
        error = null!;
        return key.ToUpperInvariant();
    }

    public override void Fetch(string key, SourceFetchCompletion completion)
    {
        if (key == "drop") return;   // never completes: the completion is released by the GC
        if (key == "twice") { completion("fetched:first", null!); completion("fetched:second", null!); return; }
        Task.Run(async () =>
        {
            await Task.Delay(10);
            try
            {
                if (key == "bad") completion(null!, new NSError(new NSString("MySource"), 8));
                else completion("fetched:" + key, null!);
            }
            catch (Exception e) { Check.Log("FAIL completion block threw " + e.GetType().Name + ": " + e.Message); }
        });
    }
}

// a weak delegate implemented in C# (A1)
class MyAdvisor : Advisor
{
    public override string? Advice(string topic) => "advice:" + topic;
    public override nint Rating() => 5;
}

// listeners: one implements only the required requirement (the default of the other runs), one both (A8, A12)
class StartListener : Listener
{
    public override void DidStart(string id) => Hub.Record("start:" + id);
}

class FullListener : Listener
{
    public override void DidStart(string id) => Hub.Record("start:" + id);
    public override void DidFinish(string id) => Hub.Record("finish:" + id);
}

// an optional Double returned by .NET inside a protocol (round 3)
class MyScaler : Scaler
{
    public override NSNumber? Scale(double value) => NSNumber.FromDouble(value * 2.5);
}

class LabeledView : UIView, ILabeled
{
    [Export("label")] public string Label => "lbl";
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

    // completions of async bindings arrive on Swift's threads; every check continues on the main thread
    static Task Main()
    {
        var t = new TaskCompletionSource();
        NSRunLoop.Main.BeginInvokeOnMainThread(() => t.SetResult());
        return t.Task;
    }

    static async Task<T> OnMain<T>(Task<T> task)
    {
        try { return await task; }
        finally { await Main(); }
    }

    // a forced collection, with turns of the main loop in between so released native objects are deallocated
    static async Task Collect()
    {
        for (int i = 0; i < 6; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); await Task.Delay(100); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference AssignAdvisor()
    {
        var a = new MyAdvisor();
        Desk.Shared.Advisor = a;
        return new WeakReference(a);
    }

    async Task RunAsync()
    {
        try
        {
            Check.Log("runtime=" + Check.Runtime());

            // @objc enum values come from the library's generated header
            Check.Equal("@objc enum keeps the library's raw values", "1,5,-2", $"{(long)Edge.Top},{(long)Edge.Bottom},{(long)Edge.Leading}");

            // @objc protocol implemented in C#, called by Swift
            var measurer = Measurer.Create("m");
            var sizing = new MySizing();
            measurer.Sizing = sizing;
            Check.Equal("@objc protocol implemented in C# (required property + optional method)", "edge=5 scale=20.0", measurer.Describe());
            Check.That("@objc protocol property round-trips the .NET object", ReferenceEquals(measurer.Sizing, sizing));

            // protocol without .NET implementation: library value in a box, Self results, inherited requirement
            var builder = RulesGlobals.MakeBuilder().With("x");
            Check.Equal("protocol box: Self result + inherited requirement", "built:x name=x", builder.Build() + " name=" + builder.Name);
            var greeter = RulesGlobals.MakeGreeter();
            Check.Equal("protocol box: requirement with default arguments from the extension", "hello bob|HELLO BOB", greeter.Greet("bob") + "|" + greeter.Greet("bob", true));

            // throwing + async requirements implemented in C#
            var consumer = new Consumer(new MySource());
            Check.Equal("throwing requirement implemented in C# (error out-parameter becomes a Swift throw)", "A,!bad", consumer.LoadAll(new[] { "a", "bad" }));
            Check.Equal("async requirement implemented in C# (completion block)", "fetched:k", await OnMain(consumer.FetchAsync("k")));
            try { await OnMain(consumer.FetchAsync("bad")); Check.That("async requirement error reaches the caller", false); }
            catch (NSErrorException e) { Check.Equal("async requirement error reaches the caller", "MySource/8", $"{e.Error.Domain}/{e.Error.Code}"); }

            // collections of protocol existentials: checked element by element
            var store = new Store();
            var ok = store.Register(NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("x"), NSNumber.FromInt32(3), NSDate.Now }, new NSString[] { new("s"), new("n"), new("d") }, 3), out var err);
            Check.Equal("checked dictionary: conforming values pass", "True d=date,n=n:3,s=s:x", $"{ok && err == null} {store.Describe()}");
            Check.Equal("checked dictionary: value read back", 3, (int)store.Values.Count);
            ok = store.Register(NSDictionary<NSString, NSObject>.FromObjectsAndKeys(new NSObject[] { new NSString("y"), new NSObject() }, new NSString[] { new("s"), new("bad") }, 2), out err);
            Check.That("checked dictionary: a non-conforming value fails visibly before the library is called",
                !ok && err != null && err.LocalizedDescription.Contains("does not conform") && store.Describe() == "d=date,n=n:3,s=s:x", err?.LocalizedDescription ?? "no error");
            var count = store.Count(new NSObject[] { new NSString("a"), NSNumber.FromInt32(1) }, out err);
            Check.Equal("checked array: conforming elements", "2", count?.ToString() + (err != null ? " error" : ""));
            count = store.Count(new NSObject[] { new NSString("a"), new UIView() }, out err);
            Check.That("checked array: a non-conforming element fails visibly", count == null && err != null, err?.LocalizedDescription ?? "no error");

            // throwing function returning an optional: explicit error out-parameter
            var found = RulesGlobals.Lookup("known", out err);
            Check.Equal("throwing optional: value", "found/no error", $"{found}/{(err == null ? "no error" : "error")}");
            found = RulesGlobals.Lookup("missing", out err);
            Check.That("throwing optional: nil without an error", found == null && err == null);
            found = RulesGlobals.Lookup("bad", out err);
            Check.That("throwing optional: error", found == null && err != null, err?.Domain ?? "");

            // C# constructor collision -> static factory
            // both initializers take (string): both become factories named by their labels (A10)
            Check.Equal("colliding initializers become factories named by their labels", "token:t|secret:s", Ticket.CreateWithToken("t").Kind + "|" + Ticket.CreateWithSecret("s").Kind);

            // Self result of a class method
            var counter = new Counter();
            var same = counter.Bump().Bump();
            Check.That("Self result returns the same box", ReferenceEquals(same, counter) && counter.Count == 2, $"count={counter.Count}");

            // subclass of a generic class, created through a factory returning UIViewController
            var card = CardController.Create("Card");
            Check.That("generic-ancestor class created as UIViewController", card != null && card.Title == "Card", card?.GetType().Name ?? "null");
            var presented = new TaskCompletionSource();
            Window!.RootViewController!.PresentViewController(card!, false, () => presented.TrySetResult());
            await Task.WhenAny(presented.Task, Task.Delay(5000));
            Check.That("generic-ancestor class presented", ReferenceEquals(Window.RootViewController.PresentedViewController, card), card!.Class.Name);
            card.DismissViewController(false, null);

            // class & @objc protocol composition: checked before the call
            var label = RulesGlobals.LabelOf(new LabeledView(), out err);
            Check.Equal("composition: conforming view", "lbl", label + (err != null ? " error" : ""));
            label = RulesGlobals.LabelOf(new UIView(), out err);
            Check.That("composition: a view without the protocol fails visibly", label == null && err != null, err?.LocalizedDescription ?? "no error");

            // closure returning Result<Void, Error>
            Check.Equal("closure returning Result: success", "ok", RulesGlobals.Validate("v", s => null!));
            Check.Equal("closure returning Result: failure", "failed: Checker", RulesGlobals.Validate("v", s => new NSError(new NSString("Checker"), 1)));

            // async closure called by Swift, completed through the completion object
            Check.Equal("async closure: value", "resolved:v", await OnMain(RulesGlobals.ResolveAsync(c => c.Complete(new NSString("v"), null))));
            try { await OnMain(RulesGlobals.ResolveAsync(c => c.Complete(NSNumber.FromInt32(1), null))); Check.That("async closure: wrong value type fails visibly", false); }
            catch (NSErrorException e) { Check.That("async closure: wrong value type fails visibly", e.Error.LocalizedDescription.Contains("expected String"), e.Error.LocalizedDescription); }
            try { await OnMain(RulesGlobals.ResolveAsync(c => c.Complete(null, new NSError(new NSString("Provider"), 3)))); Check.That("async closure: error", false); }
            catch (NSErrorException e) { Check.Equal("async closure: error", "Provider/3", $"{e.Error.Domain}/{e.Error.Code}"); }
            try { await OnMain(RulesGlobals.ResolveAsync(c => c.Dispose())); Check.That("async closure: released without completing fails visibly", false); }
            catch (NSErrorException e) { Check.That("async closure: released without completing fails visibly", e.Error.Code == 3, e.Error.LocalizedDescription); }

            // @objc class of a module that is not wrapped; Set<Int>
            var token = RulesGlobals.MakeToken("z");
            Check.Equal("class of an unwrapped module passes through as NSObject", "z RBToken", RulesGlobals.TokenValue(token, out err) + " " + token.Class.Name);
            var wrong = RulesGlobals.TokenValue(new NSObject(), out err);
            Check.That("class of an unwrapped module: a wrong object fails visibly", wrong == null && err != null, err?.LocalizedDescription ?? "no error");
            Check.Equal("Set<Int> from NSSet", "6", RulesGlobals.Sum(new NSSet<NSNumber>(NSNumber.FromInt32(1), NSNumber.FromInt32(2), NSNumber.FromInt32(3)), out err)?.ToString() + (err != null ? " error" : ""));

            // [String: any Sendable]: known Foundation values are converted explicitly; anything else fails before the call
            var sink = new ParamSink();
            var nested = NSDictionary.FromObjectsAndKeys(new NSObject[] { NSNumber.FromBoolean(false) }, new NSObject[] { new NSString("g") });
            var parameters = Dict(
                new NSObject[] { new NSString("x"), NSNumber.FromInt32(5), NSNumber.FromDouble(2.5), NSNumber.FromBoolean(true),
                                 NSArray.FromObjects(NSNumber.FromInt64(1), new NSString("y")), nested, NSNull.Null,
                                 NSDate.FromTimeIntervalSince1970(86400), NSData.FromArray(new byte[] { 1, 2, 3 }), new NSUrl("https://example.com/a") },
                new NSObject[] { new NSString("a"), new NSString("b"), new NSString("c"), new NSString("d"), new NSString("e"), new NSString("f"),
                                 new NSString("h"), new NSString("i"), new NSString("j"), new NSString("k") });
            var before = ParamSink.Calls;
            var described = sink.Describe("/p", parameters, "t", out err);
            Check.Equal("Sendable dictionary: every known value type converted",
                "/p {a:String(x),b:Int(5),c:Double(2.5),d:Bool(true),e:[Int(1),String(y)],f:{g:Bool(false)},h:null,i:Date(86400),j:Data(3),k:URL(https://example.com/a)} #t",
                described + (err != null ? " error " + err.LocalizedDescription : ""));
            Check.Equal("Sendable dictionary: nil parameters", "/p nil", sink.Describe("/p", null, out err) + (err != null ? " error" : ""));
            Check.Equal("Sendable dictionary: shortened variant", "/q nil", sink.Describe("/q"));
            var calls = ParamSink.Calls;
            var bad = Dict(new NSObject[] { new NSString("ok"), new UIView() }, new NSObject[] { new NSString("a"), new NSString("v") });
            var rejected = sink.Describe("/p", bad, "t", out err);
            Check.That("Sendable dictionary: an unsupported value fails visibly before the library is called",
                rejected == null && err != null && ParamSink.Calls == calls && err.LocalizedDescription.Contains("['v']"), err?.LocalizedDescription ?? "no error");
            var badKey = NSDictionary.FromObjectsAndKeys(new NSObject[] { new NSString("x") }, new NSObject[] { NSNumber.FromInt32(1) });
            rejected = sink.Describe("/p", Dict(new NSObject[] { badKey }, new NSObject[] { new NSString("n") }), "t", out err);
            Check.That("Sendable dictionary: a nested non-string key fails visibly", rejected == null && err != null && ParamSink.Calls == calls, err?.LocalizedDescription ?? "no error");
            Check.Equal("Sendable array", "[Int(7),String(s)]", sink.List(new NSObject[] { NSNumber.FromInt32(7), new NSString("s") }, out err) + (err != null ? " error" : ""));
            Check.Equal("Sendable value", "Double(1.5)", sink.One(NSNumber.FromFloat(1.5f), out err) + (err != null ? " error" : ""));
            Check.That("Sendable dictionary out of the library", sink.LastParameters[new NSString("fixed")] is NSNumber n && n.Int32Value == 1, sink.LastParameters.ToString());
            var nonStringKey = Retype<NSDictionary<NSString, NSObject>>(NSDictionary.FromObjectsAndKeys(new NSObject[] { new NSString("x") }, new NSObject[] { NSNumber.FromInt32(1) }));
            rejected = sink.Describe("/p", nonStringKey, "t", out err);
            Check.That("Sendable dictionary: a non-string key fails visibly (was a Swift bridging trap)", rejected == null && err != null && ParamSink.Calls == calls, err?.LocalizedDescription ?? "no error");
            Check.That("checked setter of a Sendable dictionary", sink.SetLastParameters(Dict(new NSObject[] { NSNumber.FromInt32(2) }, new NSObject[] { new NSString("fixed") }), out err)
                && sink.LastParameters[new NSString("fixed")] is NSNumber n2 && n2.Int32Value == 2, err?.LocalizedDescription ?? "");

            await HardeningAsync();
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }

    static NSDictionary<NSString, NSObject> Dict(NSObject[] values, NSObject[] keys) =>
        Retype<NSDictionary<NSString, NSObject>>(NSDictionary.FromObjectsAndKeys(values, keys));

    /// <summary>The same native object seen through another (typed) C# class: content the C# types cannot rule out,
    /// as it comes from another API.</summary>
    static T Retype<T>(NSObject o) where T : NSObject
    {
        o.DangerousRetain();
        var h = o.Handle;
        o.Dispose();
        return Runtime.GetNSObject<T>(h, true)!;
    }

    /// <summary>Checks of the generator hardening (docs/research/hardening-ios-generator.md); each failed before it.</summary>
    async Task HardeningAsync()
    {
        NSError? err;

        // A1: a weak delegate implemented in .NET. While the .NET object lives it answers (even after the C# box of the
        // owner is gone); once it is collected the library sees nil, as with a released Swift delegate (it used to trap)
        var keep = new MyAdvisor();
        Desk.Shared.Advisor = keep;
        await Collect();
        Check.Equal("A1 weak delegate held by .NET answers after a forced GC", "advice:x/5", Desk.Shared.Ask("x"));
        var released = AssignAdvisor();
        await Collect();
        Check.That("A1 the released .NET delegate was collected (forced GC)", !released.IsAlive);
        Check.Equal("A1 released weak delegate: the library sees nil, no trap", "no advisor", Desk.Shared.Ask("x"));
        GC.KeepAlive(keep);

        // A5: collections whose content C# cannot constrain are converted with a check, never by a bridging trap
        var tally = new Tally();
        Check.Equal("A5 [Int] from NSNumber[]", "6", tally.Total(new[] { NSNumber.FromInt32(1), NSNumber.FromInt32(2), NSNumber.FromInt32(3) }, out err)?.ToString() + (err != null ? " error" : ""));
        var total = tally.Total(new[] { NSNumber.FromInt32(1), NSNumber.FromDouble(2.5) }, out err);
        Check.That("A5 [Int] holding 2.5 fails visibly (was 'Unable to bridge NSNumber to Int')", total == null && err != null && err.LocalizedDescription.Contains("element[1]"), err?.LocalizedDescription ?? "no error");
        var good = NSDictionary<NSString, NSString>.FromObjectsAndKeys(new NSString[] { new("1"), new("2") }, new NSString[] { new("a"), new("b") }, 2);
        Check.Equal("A5 [String: String] from NSDictionary<NSString, NSString>", "a=1,b=2", tally.Join(good, out err) + (err != null ? " error" : ""));
        var mixed = Retype<NSDictionary<NSString, NSString>>(NSDictionary.FromObjectsAndKeys(new NSObject[] { NSNumber.FromInt32(1) }, new NSObject[] { new NSString("a") }));
        Check.That("A5 [String: String] holding an NSNumber fails visibly (was 'Could not cast __NSCFNumber to NSString')", tally.Join(mixed, out err) == null && err != null, err?.LocalizedDescription ?? "no error");
        Check.Equal("A5 Set<String> from NSSet<NSString>", "2", tally.Distinct(new NSSet<NSString>(new NSString("x"), new NSString("y"), new NSString("x")), out err)?.ToString() + (err != null ? " error" : ""));
        var mixedSet = Retype<NSSet<NSString>>(NSSet.MakeNSObjectSet(new NSObject[] { NSNumber.FromInt32(1) }));
        Check.That("A5 Set<String> holding an NSNumber fails visibly", tally.Distinct(mixedSet, out err) == null && err != null, err?.LocalizedDescription ?? "no error");
        Check.Equal("A5 [String: Int] property read", 1, tally.Weights[new NSString("a")].Int32Value);
        var weights = NSDictionary<NSString, NSNumber>.FromObjectsAndKeys(new[] { NSNumber.FromInt32(2) }, new NSString[] { new("b") }, 1);
        Check.That("A5 checked setter of a [String: Int] property", tally.SetWeights(weights, out err) && tally.WeightText() == "b=2", tally.WeightText());
        var fractional = NSDictionary<NSString, NSNumber>.FromObjectsAndKeys(new[] { NSNumber.FromDouble(0.5) }, new NSString[] { new("c") }, 1);
        Check.That("A5 checked setter rejects 0.5 for Int and leaves the value", !tally.SetWeights(fractional, out err) && err != null && tally.WeightText() == "b=2", err?.LocalizedDescription ?? "no error");

        // A7: an async requirement implemented in C# that completes twice, or never
        var consumer = new Consumer(new MySource());
        Check.Equal("A7 async requirement completed twice: the first value wins, no trap", "fetched:first", await OnMain(consumer.FetchAsync("twice")));
        var dropped = consumer.FetchAsync("drop");
        for (int i = 0; i < 20 && !dropped.IsCompleted; i++) await Collect();
        try { await OnMain(dropped); Check.That("A7 completion released without a call: an error, no hang", false, "completed with a value"); }
        catch (NSErrorException e) { Check.That("A7 completion released without a call: an error, no hang", e.Error.Code == 3, e.Error.LocalizedDescription); }

        // A11: [Async] only for completion handlers, and a completion called twice does not crash the Task
        var pump = new Pump();
        var calls = 0;
        pump.Each(3, i => calls++);
        Check.Equal("A11 a closure called many times: every call arrives", 3, calls);
        Check.That("A11 no [Async] variant for a closure that is not a completion", typeof(Pump).GetMethod("EachAsync") == null);
        Check.Equal("A11 completion handler has an [Async] variant", "v:k", await OnMain(pump.LoadAsync("k")));
        Check.Equal("A11 completion called twice by the library: the first wins, no crash", "1:k", await OnMain(pump.LoadTwiceAsync("k")));

        // A8 + A12: one adapter per .NET object; the default of a requirement the .NET class does not implement runs
        Hub.Clear();
        var hub = new Hub();
        var start = new StartListener();
        var full = new FullListener();
        hub.Add(start);
        hub.Add(full);
        hub.Run("a");
        Check.Equal("A12 the protocol extension's default runs when .NET does not implement the requirement", "start:a,default-finish:a,start:a,finish:a", Hub.Log());
        hub.Remove(start);
        Check.Equal("A8 remove(x) after add(x) removes it (the same adapter)", (nint)1, hub.Count);
        hub.Remove(full);
        Check.Equal("A8 remove of the second listener", (nint)0, hub.Count);

        // A9: a struct property of a main-actor class writes back, also from a background thread
        var panel = new Panel();
        panel.Style.Title = "x";
        Check.Equal("A9 struct property of a main-actor class writes back", "x@1.0", panel.Render());
        await Task.Run(() => panel.Style.Width = 2);
        Check.Equal("A9 write-back from a background thread (hops to the main actor)", "x@2.0", panel.Render());

        // A10: overloads with the same C# signature are named by their labels, not by declaration order
        var router = new Router();
        Check.Equal("A10 overloads named by their labels", "start:p:true|stop:p:false", router.RouteDidStart("p", true) + "|" + router.RouteDidStop("p", false));

        // A6: Swift class hierarchy
        var square = new Square(3);
        Check.Equal("A6 inherited members through the base box", "shape:square 9", square.Describe() + " " + square.Area());
        Check.Equal("A6 a subclass passed where its base class is expected", "square", RulesGlobals.NameOf(square));
        var dyn = RulesGlobals.MakeShape(true);
        Check.That("A6 a value typed as the base class arrives as the box of its dynamic type", dyn is Square s2 && s2.Side == 2, dyn.GetType().Name);
        Check.That("A6 a base instance stays a base box", RulesGlobals.MakeShape(false).GetType() == typeof(Shape), RulesGlobals.MakeShape(false).GetType().Name);
        Check.Equal("A6 subclass default initializer", "circle", new Circle().Name);

        // round 2: names of colliding members, optional numbers as nullable value types
        var badge = new Badge();
        badge.WithText("ab");
        Check.Equal("R2 builder method named With + property; preposition labels with the parameter name", "ab 6 1.5",
            FormattableString.Invariant($"{badge.Text} {badge.WidthForSize(3)} {badge.WidthAtScale(1.5)}"));
        Check.Equal("R2 Int? is nint? in C# (2.5 cannot be passed)", "2|null", $"{badge.Half(5)}|{(badge.Half(null) == null ? "null" : "value")}");
        badge.Limit = 3;
        Check.That("R2 Int? property round-trips", badge.Limit == 3, badge.Limit?.ToString() ?? "null");
        badge.Limit = null;
        Check.That("R2 Int? property set to null", badge.Limit == null);

        // round 3: a Swift UIView subclass whose only initializer is `override init(frame:)`; an optional Double from .NET
        var pill = Pill.Create(new CoreGraphics.CGRect(0, 0, 40, 10));
        Check.Equal("R3 overriding initializer of a Swift Objective-C class is a factory", "pill 40", pill.Label);
        Check.Equal("R3 optional Double returned by a .NET protocol implementation (2.5 stays 2.5)", 5.0, RulesGlobals.ApplyScaler(new MyScaler(), 2));

        // round 4: a library wrapper reached from a platform class (label.deco, the Kingfisher imageView.kf shape)
        var lbl = new UILabel();
        lbl.Deco().Shout("hi");
        Check.Equal("R4 extension method on a platform class returning the library's wrapper", "HI HI", lbl.Text + " " + lbl.Deco().CurrentText);
        var codes = NSDictionary<NSNumber, NSString>.FromObjectsAndKeys(new NSString[] { new("b"), new("a") }, new[] { NSNumber.FromInt32(2), NSNumber.FromInt32(1) }, 2);
        Check.Equal("R4 dictionary keyed by NSNumber", "1=a,2=b", RulesGlobals.DescribeCodes(codes, out var codeErr) + (codeErr != null ? " error" : ""));
        var hosted = Card.CreateViewController("Hosted");
        Check.That("R4 a SwiftUI view created as a UIHostingController", hosted.Class.Name.Contains("UIHostingController") && hosted.View != null, hosted.Class.Name);

        // a failable initializer with a checked argument: nil without an error, or an error
        var parsed = Parsed.Create(NSDictionary<NSString, NSNumber>.FromObjectsAndKeys(new[] { NSNumber.FromInt32(7) }, new NSString[] { new("n") }, 1), out err);
        Check.Equal("failable + checked: value", "7", parsed?.N.ToString() + (err != null ? " error" : ""));
        parsed = Parsed.Create(NSDictionary<NSString, NSNumber>.FromObjectsAndKeys(new[] { NSNumber.FromInt32(7) }, new NSString[] { new("x") }, 1), out err);
        Check.That("failable + checked: nil without an error", parsed == null && err == null);
        parsed = Parsed.Create(NSDictionary<NSString, NSNumber>.FromObjectsAndKeys(new[] { NSNumber.FromDouble(0.5) }, new NSString[] { new("n") }, 1), out err);
        Check.That("failable + checked: a bad argument is an error", parsed == null && err != null, err?.LocalizedDescription ?? "no error");
    }
}
