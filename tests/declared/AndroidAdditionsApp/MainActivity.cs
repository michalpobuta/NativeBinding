using Android.App;
using Android.OS;
using Android.Util;
using Dev.Nbexp.Core;
using Dev.Nbexp.Extras;
using Dev.Nbexp.Greeter;

namespace AndroidAdditionsApp;

// One launch is one run of the checks (scripts/run_android_apps.py fails a second DONE line). Every expected value is
// computed in Java by the fixture library; the additions only forward to it.
[Activity(Label = "AndroidAdditions", MainLauncher = true)]
public class MainActivity : Activity
{
    static int passed, total;

    static void Check(string name, bool ok, string detail)
    {
        total++;
        if (ok) passed++;
        Log.Info("NBEXP", $"NBEXP CHECK {name} {(ok ? "PASS" : "FAIL")} {detail}");
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        try
        {
            // the additions' class is an ordinary bound C# type of Greeter.Binding.dll
            var g = GreeterExtras.Create("Hi");
            Check("additions: companion member through the additions returns the library's Greeter", g is Greeter && g.Greet("C#") == "Hi, C#!", g?.Greet("C#") ?? "null");
            Check("additions: companion value", GreeterExtras.Version() == 7, $"version={GreeterExtras.Version()}");
            var calc = GreeterExtras.JoinedCalculator("ab", "cde");
            Check("additions: library type as result (Calc of the joined text's length)", calc is Calc && calc.Base == "ab+cde".Length && calc.Add(1) == 7, $"base={calc?.Base}");
            Check("library: the binding's own Greeter still works next to the additions", new Greeter("Yo").Greet("x") == "Yo, x!", "");
            Probe.Run(Check);
        }
        catch (Exception e) { Check("no exception", false, e.ToString().Replace('\n', ' ')); }
        Log.Info("NBEXP", $"NBEXP DONE {passed}/{total} (android-additions)");
    }
}

/// <summary>Filled in by scripts/verify.py when it edits the additions (a regenerated binding with a new Java method).</summary>
static partial class Probe
{
    static partial void Edited(Action<string, bool, string> check);
    public static void Run(Action<string, bool, string> check) => Edited(check);
}
