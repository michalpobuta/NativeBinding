// WhatsNewKit 2.2.1 through the GENERATED binding: WhatsNewViewController derives from the generic
// UIHostingController<WhatsNewView>, so it has no Objective-C name; its initializer is a factory that returns the
// screen as a UIViewController, which C# presents. The SwiftUI view WhatsNewView itself (a struct) is bound through its
// initializer as a hosting-controller factory (CreateViewController): the second screen is that one, checked from the
// view hierarchy (the hosting view's type names the library's view, and the view's text reaches accessibility).
using System.Runtime.InteropServices;
using Foundation;
using ObjCRuntime;
using UIKit;
using WhatsNewKitBinding;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    // the window belongs to the scene (tests/apps/Scene.cs): what FinishedLaunching did before the iOS 27 SDK runs here
    public void SceneConnected(UIWindowScene scene)
    {
        var root = new UIViewController();
        root.View!.BackgroundColor = UIColor.SystemBackground;
        Window = new UIWindow(scene) { RootViewController = root };
        Window.MakeKeyAndVisible();
        NSTimer.CreateScheduledTimer(1.0, _ =>
        {
            try
            {
                Check.Log("runtime=" + Check.Runtime());
                var whatsNew = new WhatsNew(
                    new WhatsNewVersion(1, 2, 3),
                    new WhatsNewTitle(new WhatsNewText("NativeBinding")),
                    new[] { new WhatsNewFeature(WhatsNewFeatureImage.CreateWithSystemName("star.fill"), new WhatsNewText("Generated"), new WhatsNewText("Presented from C#")) },
                    new WhatsNewPrimaryAction(new WhatsNewText("Continue")));
                var screen = WhatsNewViewController.Create(whatsNew);
                Check.That("factory returns the screen as a UIViewController", screen != null && screen.Class.Name.Contains("WhatsNewViewController"), "class=" + screen?.Class.Name);
                root.PresentViewController(screen!, false, () =>
                {
                    Check.That("screen presented", ReferenceEquals(root.PresentedViewController, screen));
                    NSTimer.CreateScheduledTimer(1.5, __ =>
                    {
                        Check.That("SwiftUI content laid out", screen!.View!.Subviews.Length > 0 && screen.View.Frame.Height > 0, $"subviews={screen.View.Subviews.Length}");
                        root.DismissViewController(false, () => PresentSwiftUIView(root, whatsNew));
                    });
                });
            }
            catch (Exception e) { Check.Crash(e); }
        });
    }

    // WhatsNewView (SwiftUI) through the generated factory: UIHostingController(rootView: WhatsNewView(whatsNew:))
    static void PresentSwiftUIView(UIViewController root, WhatsNew whatsNew)
    {
        try
        {
            // SwiftUI builds its accessibility tree only for an accessibility client; this is what UI-test automation turns
            // on (simulator only, switched off again below)
            AXSSetAutomationEnabled(true);
            var host = WhatsNewView.CreateViewController(whatsNew);
            var cls = host?.Class.Name ?? "";
            Check.That("SwiftUI factory returns a UIHostingController of WhatsNewView", cls.Contains("UIHostingController") && cls.Contains("WhatsNewView"), "class=" + cls);
            root.PresentViewController(host!, false, () =>
            {
                Check.That("SwiftUI screen presented", ReferenceEquals(root.PresentedViewController, host));
                NSTimer.CreateScheduledTimer(1.5, _ =>
                {
                    try
                    {
                        var view = host!.View!;
                        var viewClass = view.Class.Name;
                        Check.That("hosting view on screen renders WhatsNewView", viewClass.Contains("HostingView") && viewClass.Contains("WhatsNewView") && view.Window != null,
                                   $"class={viewClass} window={view.Window != null}");
                        Check.That("hosting view laid out", view.Frame.Height > 0 && view.Frame.Width > 0, "frame=" + view.Frame);
                        var texts = new List<string>();
                        Collect(view, texts, 0);
                        Check.Log("INFO accessibility labels: " + string.Join(" | ", texts.Take(12)));
                        Check.That("the library's view shows the C# texts (title and feature)", texts.Any(t => t.Contains("NativeBinding")) && texts.Any(t => t.Contains("Generated")),
                                   "labels=" + texts.Count);
                    }
                    catch (Exception e) { Check.Crash(e); }
                    AXSSetAutomationEnabled(false);
                    Check.Log("READY");
                    NSTimer.CreateScheduledTimer(2.0, __ => Check.Done());
                });
            });
        }
        catch (Exception e) { Check.Crash(e); }
    }

    // SwiftUI content is not made of UIKit views; its text is reachable through the accessibility elements of the host
    // (the informal UIAccessibilityContainer protocol, asked the way an accessibility client asks)
    [DllImport("/usr/lib/libAccessibility.dylib", EntryPoint = "_AXSSetAutomationEnabled")] static extern void AXSSetAutomationEnabled([MarshalAs(UnmanagedType.I1)] bool on);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")] static extern nint SendNint(IntPtr receiver, IntPtr selector);
    [DllImport("/usr/lib/libobjc.dylib", EntryPoint = "objc_msgSend")] static extern IntPtr SendAt(IntPtr receiver, IntPtr selector, nint index);
    static readonly Selector LabelSel = new("accessibilityLabel"), CountSel = new("accessibilityElementCount"), AtSel = new("accessibilityElementAtIndex:");

    static void Collect(NSObject o, List<string> acc, int depth)
    {
        if (depth > 16 || acc.Count > 200) return;
        if (o.RespondsToSelector(LabelSel) && Runtime.GetNSObject<NSString>(Send(o.Handle, LabelSel.Handle)) is { Length: > 0 } label)
            acc.Add(label.ToString());
        if (o is UIView v)
            foreach (var s in v.Subviews) Collect(s, acc, depth + 1);
        if (!o.RespondsToSelector(CountSel)) return;
        var count = SendNint(o.Handle, CountSel.Handle);
        for (nint i = 0; i < count && i < 500; i++)
            if (Runtime.GetNSObject(SendAt(o.Handle, AtSel.Handle, i)) is { } el && !ReferenceEquals(el, o))
                Collect(el, acc, depth + 1);
    }
}
