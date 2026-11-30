// The MAUI app uses the same NativeBindingSwiftPackage declarations as tests/declared/DeclaredApp: a keychain round trip
// through KeychainAccess and the Mantis crop screen presented over the MAUI page.
using CoreGraphics;
using Foundation;
using KeychainAccessBinding;
using MantisBinding;
using UIKit;

namespace MauiDeclaredApp;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    CropHandler? handler;

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    class CropHandler : CropViewControllerDelegate
    {
        public override void CropViewControllerDidCrop(CropViewController controller, UIImage cropped, Transformation transformation, CropInfo cropInfo)
        {
            Check.That("Mantis: delegate DidCrop from Swift", cropped.Size.Width > 0, $"cropped={cropped.Size.Width}x{cropped.Size.Height}");
            Check.Done();
        }

        public override void CropViewControllerDidCancel(CropViewController controller, UIImage original)
        {
            Check.That("Mantis: delegate DidCrop from Swift", false, "got DidCancel instead");
            Check.Done();
        }
    }

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        var ok = base.FinishedLaunching(application, launchOptions);
        NSTimer.CreateScheduledTimer(1.5, _ =>
        {
            try
            {
                Check.Log("runtime=" + Check.Runtime());
                var keychain = Keychain.CreateWithService("dev.nbexp.mauideclaredapp.test");
                var stored = keychain.Set("maui-secret", "nbtest-key", true, out var err);
                Check.That("KeychainAccess: set succeeds", stored && err == null, err == null ? "" : $"error={err.Domain}/{err.Code}");
                Check.Equal("KeychainAccess: set/get round trip", "maui-secret", keychain.GetString("nbtest-key", out err));
                Check.That("KeychainAccess: remove", keychain.Remove("nbtest-key", out err) && err == null);

                var root = application.ConnectedScenes.ToArray().OfType<UIWindowScene>().SelectMany(s => s.Windows).FirstOrDefault(w => w.IsKeyWindow)?.RootViewController;
                Check.That("MAUI root view controller found", root != null, root?.GetType().Name ?? "");
                var crop = MantisGlobals.CropViewController(MakeImage());
                handler = new CropHandler();
                crop.Delegate = handler;
                crop.ModalPresentationStyle = UIModalPresentationStyle.FullScreen;
                root!.PresentViewController(crop, false, () =>
                {
                    Check.That("Mantis: crop screen presented over the MAUI page", root.PresentedViewController == crop);
                    NSTimer.CreateScheduledTimer(2.5, __ => Check.Log("READY"));
                    NSTimer.CreateScheduledTimer(5.0, __ => crop.Crop());
                });
            }
            catch (Exception e) { Check.Crash(e); }
        });
        return ok;
    }

    static UIImage MakeImage() => new UIGraphicsImageRenderer(new CGSize(600, 400)).CreateImage(ctx =>
    {
        UIColor.SystemPurple.SetFill();
        ctx.FillRect(new CGRect(0, 0, 600, 400));
        new NSString("MAUI").DrawString(new CGPoint(200, 160), new UIStringAttributes { Font = UIFont.BoldSystemFontOfSize(64), ForegroundColor = UIColor.White });
    });
}
