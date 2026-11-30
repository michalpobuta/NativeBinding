using Android.App;
using Android.OS;
using Android.Runtime;

namespace MauiAndroidDeclaredApp;

[Application]
public class MainApplication : Microsoft.Maui.MauiApplication
{
    public MainApplication(System.IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }
    protected override Microsoft.Maui.Hosting.MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}

[Activity(MainLauncher = true, Theme = "@style/Maui.SplashTheme")]
public class MainActivity : Microsoft.Maui.MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        NbExpChecks.Checks.Start("maui");
    }
}
