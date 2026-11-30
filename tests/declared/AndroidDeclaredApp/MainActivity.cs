using Android.App;
using Android.OS;

namespace AndroidDeclaredApp;

// One launch is one run of the checks: scripts/run_android_apps.py starts this app only after the emulator has settled
// (after boot the system changes its resource overlays and relaunches every running activity, which would run OnCreate
// and the checks a second time) and fails a second DONE line.
[Activity(Label = "AndroidDeclared", MainLauncher = true)]
public class MainActivity : Activity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        NbExpChecks.Checks.Start("android", this);
    }
}
