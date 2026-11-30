// StripePaymentSheet 26.16.1 through the GENERATED binding: local object work only. The sheet is never
// presented and no Stripe API is called. Proves nested-struct write-back (config.Appearance.Colors.Primary = x).
using Foundation;
using StripeBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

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
        Run();
    }

    static bool Same(UIColor? a, UIColor b) => a != null && a.IsEqual(b);

    static void Run()
    {
        try
        {
            Check.Log("runtime=" + Check.Runtime());
            var config = new PaymentSheetConfiguration();
            config.MerchantDisplayName = "NB Test Shop";
            Check.Equal("struct box property", "NB Test Shop", config.MerchantDisplayName);

            config.Style = PaymentSheetUserInterfaceStyle.AlwaysDark;
            Check.Equal("enum property", PaymentSheetUserInterfaceStyle.AlwaysDark, config.Style);

            // two levels: config.appearance.colors.primary = red
            var red = UIColor.FromRGB(255, 0, 0);
            config.Appearance.Colors.Primary = red;
            Check.That("nested write-back, 2 levels (appearance.colors.primary)", Same(config.Appearance.Colors.Primary, red),
                "primary=" + config.Appearance.Colors.Primary);

            // one level, optional CGFloat: NFloat? in C# ([BindAs])
            config.Appearance.CornerRadius = (System.Runtime.InteropServices.NFloat)12.5;
            Check.Equal("nested write-back, optional CGFloat", 12.5, (double)(config.Appearance.CornerRadius ?? -1));

            // two levels, scalar
            config.Appearance.Font.SizeScaleFactor = (nfloat)1.25;
            Check.Equal("nested write-back, 2 levels scalar (appearance.font.sizeScaleFactor)", 1.25, (double)config.Appearance.Font.SizeScaleFactor);

            // a child box obtained once keeps writing through to its parent
            var button = config.Appearance.PrimaryButton;
            var green = UIColor.FromRGB(0, 255, 0);
            button.BackgroundColor = green;
            Check.That("child box writes through to the parent", Same(config.Appearance.PrimaryButton.BackgroundColor, green));

            // value semantics: assigning a struct copies it
            var appearance = new PaymentSheetAppearance();
            appearance.BorderWidth = 3;
            config.Appearance = appearance;
            appearance.BorderWidth = 7;
            Check.That("assignment copies the struct (value semantics)", config.Appearance.BorderWidth == 3 && appearance.BorderWidth == 7,
                $"config={config.Appearance.BorderWidth} local={appearance.BorderWidth}");
            Check.That("assignment replaced the nested value", !Same(config.Appearance.Colors.Primary, red));

            config.PaymentMethodOrder = new[] { "card", "klarna" };
            Check.Equal("string array property", "card,klarna", string.Join(",", config.PaymentMethodOrder ?? Array.Empty<string>()));

            var other = new PaymentSheetConfiguration();
            Check.That("separate instances do not share state", other.MerchantDisplayName != "NB Test Shop", "other=" + other.MerchantDisplayName);
            Check.Done();
        }
        catch (Exception e) { Check.Crash(e); }
    }
}
