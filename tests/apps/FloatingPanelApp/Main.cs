// FloatingPanel 3.2.4 through the GENERATED binding: the library's @objc protocols (FloatingPanelControllerDelegate,
// FloatingPanelLayout) implemented in C# and bound directly under their Objective-C names; the panel is shown from C#.
using System.Runtime.InteropServices;
using FloatingPanelBinding;
using Foundation;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

class PanelLayout : FloatingPanelLayout
{
    public int AnchorReads, BackdropCalls;
    public override FloatingPanelPosition Position => FloatingPanelPosition.Bottom;
    public override FloatingPanelState InitialState => FloatingPanelState.Half;
    public override NSDictionary Anchors
    {
        get
        {
            AnchorReads++;
            return NSDictionary.FromObjectsAndKeys(
                new NSObject[]
                {
                    FloatingPanelLayoutAnchor.CreateWithAbsoluteInsetEdgeReferenceGuide(16, FloatingPanelReferenceEdge.Top, FloatingPanelLayoutReferenceGuide.SafeArea),
                    FloatingPanelLayoutAnchor.CreateWithFractionalInsetEdgeReferenceGuide(0.5f, FloatingPanelReferenceEdge.Bottom, FloatingPanelLayoutReferenceGuide.SafeArea),
                },
                new NSObject[] { FloatingPanelState.Full, FloatingPanelState.Half });
        }
    }
    public override NFloat BackdropAlphaFor(FloatingPanelState state) { BackdropCalls++; return 0.25f; }
}

class PanelDelegate : FloatingPanelControllerDelegate
{
    public readonly List<string> Changes = new();
    public TaskCompletionSource Changed = new();
    public override void FloatingPanelDidChangeState(FloatingPanelController fpc)
    {
        Changes.Add(fpc.State.IsEqual(FloatingPanelState.Full) ? "full" : fpc.State.IsEqual(FloatingPanelState.Half) ? "half" : "other");
        Changed.TrySetResult();
    }
}

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }
    PanelLayout? layout;
    PanelDelegate? panelDelegate;

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    // the window belongs to the scene (tests/apps/Scene.cs): what FinishedLaunching did before the iOS 27 SDK runs here
    public void SceneConnected(UIWindowScene scene)
    {
        var root = new UIViewController();
        root.View!.BackgroundColor = UIColor.SystemBackground;
        Window = new UIWindow(scene) { RootViewController = root };
        Window.MakeKeyAndVisible();
        NSTimer.CreateScheduledTimer(1.0, timer => { _ = RunAsync(root); });
    }

    async Task RunAsync(UIViewController root)
    {
        try
        {
            Check.Log("runtime=" + Check.Runtime());
            Check.Equal("@objc enum values from the generated header", "0,2", $"{(long)FloatingPanelPosition.Top},{(long)FloatingPanelPosition.Bottom}");
            panelDelegate = new PanelDelegate();
            var fpc = FloatingPanelController.Create(panelDelegate);
            Check.That("init(delegate:) takes the C# delegate", ReferenceEquals(fpc.Delegate, panelDelegate));
            layout = new PanelLayout();
            fpc.Layout = layout;
            Check.That("layout property holds the C# layout", ReferenceEquals(fpc.Layout, layout));
            var content = new UIViewController();
            content.View!.BackgroundColor = UIColor.SystemTeal;
            fpc.Set(content);
            fpc.AddPanel(root, -1, false);
            Check.That("panel added to the parent", fpc.ParentViewController == root && fpc.View!.Superview != null);
            Check.That("C# layout read by Swift (anchors)", layout.AnchorReads > 0, $"anchorReads={layout.AnchorReads}");
            Check.That("initial state comes from the C# layout", fpc.State.IsEqual(FloatingPanelState.Half), "state order=" + fpc.State.Order);
            fpc.Move(FloatingPanelState.Full, false);
            await Task.WhenAny(panelDelegate.Changed.Task, Task.Delay(5000));
            Check.That("C# delegate callback floatingPanelDidChangeState", panelDelegate.Changes.Contains("full"), "changes=" + string.Join(",", panelDelegate.Changes));
            Check.That("panel moved to full", fpc.State.IsEqual(FloatingPanelState.Full));
            await Task.Delay(500);
            Check.That("C# layout backdropAlpha(for:) called by Swift", layout.BackdropCalls > 0, $"calls={layout.BackdropCalls}");
            Check.That("surface laid out", fpc.SurfaceView.Frame.Height > 0, $"surface={fpc.SurfaceView.Frame}");
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }
}
