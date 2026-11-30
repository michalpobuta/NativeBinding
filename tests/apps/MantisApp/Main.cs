// Mantis 3.1.1 through the GENERATED binding: present the crop screen from C#, call crop, receive the
// Swift delegate callback in C# (same flow as reference/mantis/dotnet/App/Main.cs).
using CoreGraphics;
using Foundation;
using MantisBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }
    CropHandler? handler;

    class CropHandler : CropViewControllerDelegate
    {
        public override void CropViewControllerDidCrop(CropViewController controller, UIImage cropped, Transformation transformation, CropInfo cropInfo)
        {
            Check.That("delegate DidCrop from Swift", cropped.Size.Width > 0 && cropped.Size.Height > 0,
                $"cropped={cropped.Size.Width}x{cropped.Size.Height} rotation={cropInfo.Rotation}");
            Check.That("struct box argument in callback", cropInfo.CropSize.Width > 0 && cropInfo.CropSize.Height > 0,
                $"cropSize={cropInfo.CropSize.Width}x{cropInfo.CropSize.Height}");
            Check.Done();
        }

        public override void CropViewControllerDidCancel(CropViewController controller, UIImage original)
        {
            Check.That("delegate DidCrop from Swift", false, "got DidCancel instead");
            Check.Done();
        }
    }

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
                var crop = MantisGlobals.CropViewController(MakeImage());
                Check.That("global factory returns the Swift UIViewController subclass", crop is UIViewController && crop.Class.Name == "Mantis.CropViewController",
                    $"class={crop.Class.Name}");
                handler = new CropHandler();
                crop.Delegate = handler;
                Check.That("delegate property round-trips to the .NET object", ReferenceEquals(crop.Delegate, handler));
                crop.ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
                root.PresentViewController(crop, false, () =>
                {
                    Check.That("crop screen presented", root.PresentedViewController == crop);
                    NSTimer.CreateScheduledTimer(2.5, __ => Check.Log("READY"));
                    NSTimer.CreateScheduledTimer(5.0, __ => { Check.Log("calling Crop() from C#"); crop.Crop(); });
                });
            }
            catch (Exception e) { Check.Crash(e); }
        });
    }

    static UIImage MakeImage()
    {
        var size = new CGSize(900, 600);
        return new UIGraphicsImageRenderer(size).CreateImage(ctx =>
        {
            UIColor.SystemTeal.SetFill();
            ctx.FillRect(new CGRect(0, 0, 900, 600));
            UIColor.SystemOrange.SetFill();
            ctx.FillRect(new CGRect(150, 100, 600, 400));
            new NSString("image made in C#").DrawString(new CGPoint(200, 260),
                new UIStringAttributes { Font = UIFont.BoldSystemFontOfSize(60), ForegroundColor = UIColor.White });
        });
    }
}
