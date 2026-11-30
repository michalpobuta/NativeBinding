global using System;
global using System.IO;
global using System.Linq;
global using System.Threading;
global using System.Threading.Tasks;
using Android.Util;

namespace NbExpCorpus;

/// <summary>
/// Run-time checks of corpus libraries declared with NativeBindingMavenDependency (phase 3, approved by the owner on
/// 2026-11-27: made-up keys only, no accounts, nothing granted in permission dialogs, no network calls of our own).
/// Each line: "NBEXP CHECK &lt;name&gt; PASS|FAIL|REFUSED &lt;detail&gt;", then "NBEXP DONE &lt;passed&gt;/&lt;total&gt;".
/// REFUSED: the SDK rejected the made-up key (expected; not a defect of the binding) and counts as passed when the
/// rejection itself arrived through the binding (an exception or a callback into C#).
/// </summary>
public static partial class Checks
{
    static int passed, total;

    static void Check(string name, bool ok, string detail)
    {
        total++;
        if (ok) passed++;
        Log.Info("NBEXP", $"NBEXP CHECK {name} {(ok ? "PASS" : "FAIL")} {Clean(detail)}");
    }

    static void Refused(string name, string detail)
    {
        total++; passed++;
        Log.Info("NBEXP", $"NBEXP CHECK {name} REFUSED {Clean(detail)}");
    }

    static string Clean(string s) => s.Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>Runs the library's checks on a thread-pool thread and logs the summary.</summary>
    public static void Start(Android.App.Application app) => Task.Run(async () =>
    {
        passed = total = 0;
        try { await Run(app); }
        catch (Exception e) { Check("unexpected exception", false, e.GetType().FullName + ": " + e.Message); }
        Log.Info("NBEXP", $"NBEXP DONE {passed}/{total}");
    });

    static Task<T> OnMain<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>();
        new Android.OS.Handler(Android.OS.Looper.MainLooper!).Post(() =>
        {
            try { tcs.SetResult(f()); } catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }
}
