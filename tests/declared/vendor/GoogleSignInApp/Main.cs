// Google Sign-In 10.1.0 declared next to Firebase 13.2.0 (two items; they share GoogleUtilities and GTMSessionFetcher,
// so the shared-dependency grouping binds them as one framework). Made-up client id; nobody signs in, the sign-in
// screen is never opened.
using FirebaseBinding;
using Foundation;
using GoogleSignInBinding;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : VendorAppDelegate
{
    const string FakeClientId = "000000000001-nbexpfakeclientid0000000000000000.apps.googleusercontent.com";
    string restore = "not called";
    int authStateCalls;

    protected override double SettleSeconds => 10;

    protected override void Checks(UIViewController root)
    {
        V.Runs("Firebase: configure(options:) with made-up identifiers", () =>
        {
            var o = FirebaseOptions.Create("1:000000000001:ios:0000000000000001", "000000000001");
            o.ApiKey = "AIzaSyNBexp0000FakeFirebaseKey000000000";
            o.ProjectID = "nbexp-fake-project";
            o.BundleID = "dev.nbexp.vendor.googlesignin";
            o.ClientID = FakeClientId;
            FirebaseApp.Configure(o);
        });
        V.Eq("Firebase: options.clientID read back (what Google Sign-In is configured with)", FakeClientId, () => FirebaseApp.App()?.Options.ClientID);
        V.Runs("Firebase: Auth state listener (C# block)", () => Auth.AuthMethod().AddStateDidChangeListener((a, u) => authStateCalls++));

        var gid = GIDSignIn.SharedInstance;
        V.Eq("GIDConfiguration(clientID:) read back", FakeClientId, () => GIDConfiguration.Create(FakeClientId).ClientID);
        V.Eq("GIDSignIn.sharedInstance.configuration set/get", FakeClientId, () =>
        {
            gid.Configuration = GIDConfiguration.Create(FirebaseApp.App()!.Options.ClientID!);
            return gid.Configuration?.ClientID;
        });
        V.Eq("GIDSignIn.currentUser (nobody signed in)", "null", () => gid.CurrentUser?.UserID ?? "null");
        V.Eq("GIDSignIn.hasPreviousSignIn", false, () => gid.HasPreviousSignIn());
        V.Eq("GIDSignIn.handle(url) for a URL that is not ours", false, () => gid.SwiftHandle(new NSUrl("https://example.invalid/")));
        V.Runs("restorePreviousSignIn(completion:)", () => gid.RestorePreviousSignIn((u, e) => restore = e == null ? "user " + u?.UserID : $"error {e.Domain} {e.Code} {e.LocalizedDescription}"));
        V.Eq("kGIDSignInErrorDomain constant", "com.google.GIDSignIn", () => GoogleSignInGlobals.KGIDSignInErrorDomain);
        GIDSignInButton? button = null;
        V.Runs("GIDSignInButton(frame:) added to the view (draws Google's logo from its resource bundle)", () =>
        {
            button = GIDSignInButton.Create(new CoreGraphics.CGRect(40, 200, 240, 48));
            root.View!.AddSubview(button);
        });
        // an NS_ENUM property with the values the pipeline reads from the headers: plain set/get
        V.Eq("GIDSignInButton style set/get", GIDSignInButtonStyle.Wide, () => { button!.Style = GIDSignInButtonStyle.Wide; return button.Style; });
        V.Is("GIDSignInButton intrinsic size", () => button?.IntrinsicContentSize.ToString(), v => v is string s && !s.Contains("Width=0"));
        V.Eq("Firebase Auth: GoogleAuthProvider.credential(withIDToken:accessToken:) (local, made-up tokens)", "google.com",
             () => GoogleAuthProvider.Credential("nb-fake-id-token", "nb-fake-access-token").Provider);
        var b = NSBundle.MainBundle.PathForResource("GoogleSignIn_GoogleSignIn", "bundle");
        Check.Log("INFO GoogleSignIn_GoogleSignIn.bundle in the main bundle: " + V.Rel(b));
        if (b != null)
            V.Is("google.png in GoogleSignIn_GoogleSignIn.bundle", () => V.Rel(NSBundle.FromPath(b)?.PathForResource("google", "png")), v => v is string s && s.EndsWith("google.png"));
    }

    protected override void Late()
    {
        Check.Log("INFO restorePreviousSignIn: " + restore);
        Check.That("restorePreviousSignIn completion (C# block) called by the SDK", restore != "not called", restore);
        Check.That("Firebase: Auth state listener called", authStateCalls > 0, $"calls={authStateCalls}");
    }
}
