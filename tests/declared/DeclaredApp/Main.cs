// Two Swift packages declared in DeclaredApp.csproj (NativeBindingSwiftPackage items), bound during the build by
// NativeBinding.Build: KeychainAccess (a simple API: keychain round trip) and Mantis (a whole screen: the crop screen is
// presented from C#, cropped, and the Swift delegate calls back into C#).
using CoreGraphics;
using Foundation;
using KeychainAccessBinding;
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
            Check.That("Mantis: delegate DidCrop from Swift", cropped.Size.Width > 0 && cropped.Size.Height > 0,
                $"cropped={cropped.Size.Width}x{cropped.Size.Height}");
            Check.That("Mantis: struct box argument in callback", cropInfo.CropSize.Width > 0 && cropInfo.CropSize.Height > 0,
                $"cropSize={cropInfo.CropSize.Width}x{cropInfo.CropSize.Height}");
            Check.Done();
        }

        public override void CropViewControllerDidCancel(CropViewController controller, UIImage original)
        {
            Check.That("Mantis: delegate DidCrop from Swift", false, "got DidCancel instead");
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
        try
        {
            Check.Log("runtime=" + Check.Runtime());
            KeychainChecks();
        }
        catch (Exception e) { Check.Crash(e); }
        NSTimer.CreateScheduledTimer(1.0, _ =>
        {
            try { PresentCropScreen(root); }
            catch (Exception e) { Check.Crash(e); }
        });
    }

    static void KeychainChecks()
    {
        var keychain = Keychain.CreateWithService("dev.nbexp.declaredapp.test");
        var missing = keychain.GetString("nbtest-missing-" + Guid.NewGuid().ToString("N"), out var err);
        Check.That("KeychainAccess: missing key gives null without an error", missing == null && err == null, err == null ? "" : $"error={err.Domain}/{err.Code}");
        var stored = keychain.Set("secret-value", "nbtest-key", true, out err);
        Check.That("KeychainAccess: set succeeds", stored && err == null, stored ? "" : $"error={err?.Domain}/{err?.Code} {err?.LocalizedDescription}");
        var back = keychain.GetString("nbtest-key", out err);
        Check.Equal("KeychainAccess: set/get round trip", "secret-value", back);
        var removed = keychain.Remove("nbtest-key", out err);
        Check.That("KeychainAccess: remove", removed && err == null);
        back = keychain.GetString("nbtest-key", out err);
        Check.That("KeychainAccess: removed key gives null without an error", back == null && err == null);
    }

    void PresentCropScreen(UIViewController root)
    {
        var crop = MantisGlobals.CropViewController(MakeImage());
        Check.That("Mantis: global factory returns the Swift view controller", crop.Class.Name == "Mantis.CropViewController", $"class={crop.Class.Name}");
        handler = new CropHandler();
        crop.Delegate = handler;
        crop.ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
        root.PresentViewController(crop, false, () =>
        {
            Check.That("Mantis: crop screen presented", root.PresentedViewController == crop);
            NSTimer.CreateScheduledTimer(2.5, __ => Check.Log("READY"));
            NSTimer.CreateScheduledTimer(5.0, __ => { Check.Log("calling Crop() from C#"); crop.Crop(); });
        });
    }

    static UIImage MakeImage()
    {
        var size = new CGSize(900, 600);
        return new UIGraphicsImageRenderer(size).CreateImage(ctx =>
        {
            UIColor.SystemIndigo.SetFill();
            ctx.FillRect(new CGRect(0, 0, 900, 600));
            UIColor.SystemYellow.SetFill();
            ctx.FillRect(new CGRect(150, 100, 600, 400));
            new NSString("declared in the csproj").DrawString(new CGPoint(170, 260),
                new UIStringAttributes { Font = UIFont.BoldSystemFontOfSize(56), ForegroundColor = UIColor.Black });
        });
    }
}
