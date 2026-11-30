using System.Diagnostics;
using Android.Runtime;
using Android.Util;
using CoroutinesBinding;
using Dev.Nbexp.Core;
using Dev.Nbexp.Coroutines;
using Dev.Nbexp.Greeter;
using Dev.Nbexp.Plainsuspend;

namespace NbExpChecks;

/// <summary>Checks of the binding generated from dev.nbexp.fixture:greeter (declared with NativeBindingMavenDependency).
/// Each line: "NBEXP CHECK &lt;name&gt; PASS|FAIL &lt;detail&gt;", then "NBEXP DONE &lt;passed&gt;/&lt;total&gt;". Values are computed in
/// Java and compared with what C# expects.</summary>
public static class Checks
{
    static int passed, total;

    static void Check(string name, bool ok, string detail)
    {
        total++;
        if (ok) passed++;
        Log.Info("NBEXP", $"NBEXP CHECK {name} {(ok ? "PASS" : "FAIL")} {detail}");
    }

    sealed class Listener : Java.Lang.Object, Calc.IListener
    {
        public int Value = -1;
        public string? Thread;
        public int ManagedThreadId;
        public readonly ManualResetEventSlim Done = new();
        public void OnValue(int value, string? threadName)
        {
            Value = value; Thread = threadName; ManagedThreadId = System.Environment.CurrentManagedThreadId;
            Done.Set();
        }
    }

    static long Checksum(string s)
    {
        long h = 1125899906842597L;
        foreach (char c in s) h = unchecked(31 * h + c);
        return h;
    }

    static Android.App.Activity? activity;

    /// <summary>Runs every check on a thread-pool thread (the suspend and Flow checks await) and logs the summary. With an
    /// activity, the checks of calls made on the UI thread run too (they need a view attached to a window).</summary>
    public static void Start(string host, Android.App.Activity? uiHost = null) { activity = uiHost; Task.Run(() => RunAsync(host)); }

    static async Task RunAsync(string host)
    {
        passed = total = 0;
        try
        {
            var calc = new Calc(40);
            Check("class (core module)", calc.Base == 40 && calc.Add(2) == 42, $"base={calc.Base} add(2)={calc.Add(2)}");
            var d = Calc.Describe(6, 7) ?? "";
            Check("static", d == "sum=13;product=42", d);
            long j = Calc.Checksum("NativeBinding"), c = Checksum("NativeBinding");
            Check("static-long", j == c, $"java={j} csharp={c}");

            var g = new Greeter("Hello");
            Check("class (greeter module)", g.Greet("Maven") == "Hello, Maven!", g.Greet("Maven") ?? "");
            Check("cross-module type", g.Calculator()?.Base == 5, $"calculator().base={g.Calculator()?.Base}");
            Check("static (greeter)", Greeter.Shout("abc") == "ABC", Greeter.Shout("abc") ?? "");

            // the companion shape: reachable only through the generated facade
            var made = GreeterCompanion.Create("Hi");
            Check("companion facade: create", made?.Greet("there") == "Hi, there!", made?.Greet("there") ?? "null");
            Check("companion facade: version", GreeterCompanion.Version() == 7, $"version={GreeterCompanion.Version()}");
            Check("companion facade: join", GreeterCompanion.Join("a", "b") == "a+b", GreeterCompanion.Join("a", "b") ?? "");

            var worker = new Listener();
            calc.ComputeOnWorker(1, worker);
            bool signalled = worker.Done.Wait(10000);
            Check("listener-java-thread", signalled && worker.Value == 82 && worker.Thread == "nbexp-worker"
                  && worker.ManagedThreadId != System.Environment.CurrentManagedThreadId,
                  $"signalled={signalled} value={worker.Value} thread={worker.Thread}");

            try { calc.Divide(1, 0); Check("exception", false, "no exception"); }
            catch (Java.Lang.ArithmeticException e) { Check("exception", true, e.Message ?? ""); }

            await CoroutineChecks();
        }
        catch (System.Exception e)
        {
            Check("unexpected", false, e.ToString().Replace('\n', ' '));
        }
        Log.Info("NBEXP", $"NBEXP DONE {passed}/{total} ({host})");
    }

    static int Int(Java.Lang.Object? o) => o is null ? int.MinValue : ((Java.Lang.Integer) o.JavaCast<Java.Lang.Integer>()!).IntValue();

    /// <summary>Suspend functions as Tasks and Flows as IAsyncEnumerable, over kotlinx.coroutines (phase 2 facades).</summary>
    static async Task CoroutineChecks()
    {
        // a suspend call that resumes later: value computed in Java, after the delay
        var sw = Stopwatch.StartNew();
        var sum = Int(await Async.DelayedSumAsync(2, 3, 150));
        Check("suspend: delayed result", sum == 5 && sw.ElapsedMilliseconds >= 140, $"sum={sum} after {sw.ElapsedMilliseconds} ms");

        var now = (await Async.EchoNowAsync("now"))?.ToString();
        Check("suspend: returns without suspending", now == "now!", now ?? "null");

        // a call made on a thread-pool thread runs with Dispatchers.Default: Kotlin resumes on one of its workers
        var resumeThread = (await Async.ThreadOfResumeAsync(20))?.ToString();
        Check("suspend from a pool thread: Kotlin resumes on Dispatchers.Default", resumeThread != null && resumeThread.StartsWith("DefaultDispatcher-worker", StringComparison.Ordinal), resumeThread ?? "null");

        try { await Async.FailAfterAsync("later", 30); Check("suspend: exception after suspending", false, "no exception"); }
        catch (Java.Lang.IllegalStateException e) { Check("suspend: exception after suspending", e.Message == "nbexp: later", $"{e.GetType().Name}: {e.Message}"); }

        try { await Async.FailNowAsync("now"); Check("suspend: exception before suspending", false, "no exception"); }
        catch (Java.Lang.IllegalArgumentException e) { Check("suspend: exception before suspending", e.Message == "nbexp: now", $"{e.GetType().Name}: {e.Message}"); }

        // cancellation: the token cancels the Task and the Kotlin Job; delay() sees it and resumes with a cancellation
        using (var cts = new CancellationTokenSource(100))
        {
            sw.Restart();
            try { await Async.SleepThenTellAsync(5000, cts.Token); Check("suspend: cancellation", false, "completed"); }
            catch (OperationCanceledException)
            {
                var waited = sw.ElapsedMilliseconds;
                var deadline = Stopwatch.StartNew();
                while (Async.LastOutcome == "running" && deadline.ElapsedMilliseconds < 2000) await Task.Delay(10);
                Check("suspend: cancellation", waited < 1000 && (Async.LastOutcome ?? "").Contains("Cancellation"), $"canceled after {waited} ms; Kotlin saw {Async.LastOutcome}");
            }
        }

        await CancellationChecks();

        var inTime = (await Async.WithinTimeoutAsync(1000, 20))?.ToString();
        Check("suspend: withTimeout, work in time", inTime == "in time", inTime ?? "null");
        try { await Async.WithinTimeoutAsync(50, 2000); Check("suspend: withTimeout expires", false, "no exception"); }
        catch (Java.Lang.Throwable e) { Check("suspend: withTimeout expires", e.GetType().Name.Contains("TimeoutCancellation") || (e.Class.Name ?? "").Contains("TimeoutCancellationException"), $"{e.Class.Name}"); }

        // flowOf: every item, in order
        var items = new List<int>();
        await foreach (var x in Async.Numbers(5)!.AsAsyncEnumerable()) items.Add(Int(x));
        Check("flow: flowOf items in order", string.Join(",", items) == "10,20,30,40,50", string.Join(",", items));

        // MutableSharedFlow emitting from another Java thread; leaving the loop cancels the collection
        var shared = Async.SharedTicks()!;
        Async.EmitFromThread(shared, 5, 10);
        var ticks = new List<int>();
        using (var cts = new CancellationTokenSource(5000))
            await foreach (var x in shared.AsAsyncEnumerable(cts.Token))
            {
                ticks.Add(Int(x));
                if (ticks.Count == 5) break;
            }
        Check("flow: MutableSharedFlow from another thread, in order", string.Join(",", ticks) == "1,2,3,4,5", string.Join(",", ticks));

        // MutableStateFlow: the current value first, then the value set from another thread
        var state = Async.State("first")!;
        Async.SetLater(state, "second", 100);
        var seen = new List<string>();
        using (var cts = new CancellationTokenSource(5000))
            await foreach (var x in state.AsAsyncEnumerable(cts.Token))
            {
                seen.Add(x?.ToString() ?? "null");
                if (seen.Count == 2) break;
            }
        Check("flow: MutableStateFlow current value then update", string.Join(",", seen) == "first,second", string.Join(",", seen));

        // a cancelled token ends the iteration of an endless flow
        var endless = Async.SharedTicks()!;
        sw.Restart();
        var ended = false;
        try
        {
            using var cts = new CancellationTokenSource(150);
            await foreach (var _ in endless.AsAsyncEnumerable(cts.Token)) { }
        }
        catch (OperationCanceledException) { ended = true; }
        Check("flow: cancellation ends the iteration", ended && sw.ElapsedMilliseconds < 2000, $"ended={ended} after {sw.ElapsedMilliseconds} ms");

        await FlowChecks();
        if (activity != null) await UiThreadChecks(activity);
    }

    /// <summary>Review F2: the Task completes only when Kotlin does; a token cancelled before the call starts nothing;
    /// without kotlinx.coroutines a token cannot stop Kotlin (Task.WaitAsync abandons instead).</summary>
    static async Task CancellationChecks()
    {
        var before = Async.Started;
        using (var pre = new CancellationTokenSource())
        {
            pre.Cancel();
            var canceled = false;
            try { await Async.CountedAsync(10, pre.Token); } catch (OperationCanceledException) { canceled = true; }
            Check("suspend: a token cancelled before the call: Canceled, Kotlin not started", canceled && Async.Started == before, $"canceled={canceled} started {before} -> {Async.Started}");
        }

        var sw = Stopwatch.StartNew();
        using (var cts = new CancellationTokenSource(50))
        {
            string? r = null; string? error = null;
            try { r = (await Async.NonCancellableAsync(300, cts.Token))?.ToString(); }
            catch (Exception e) { error = e.GetType().Name; }
            Check("suspend: work Kotlin does not cancel: the Task gets its result, not Canceled", r == "done" && sw.ElapsedMilliseconds >= 280,
                  $"result={r ?? "none"} error={error ?? "none"} after {sw.ElapsedMilliseconds} ms, token cancelled at 50 ms");
        }

        using (var cts = new CancellationTokenSource())
        {
            var t = Async.SlowCleanupAsync(5000, 400, cts.Token);
            await Task.Delay(50);
            var cancelWatch = Stopwatch.StartNew();
            cts.Cancel();
            var cancelMs = cancelWatch.ElapsedMilliseconds;
            var canceled = false;
            try { await t; } catch (OperationCanceledException) { canceled = true; }
            var now = Java.Lang.JavaSystem.NanoTime();
            var ended = Async.CleanupEnded;
            Check("suspend: Canceled only after Kotlin's cleanup ran; Cancel() does not run it", canceled && ended != 0 && ended <= now && cancelWatch.ElapsedMilliseconds >= 380 && cancelMs < 100,
                  $"canceled={canceled} Cancel() took {cancelMs} ms, Task canceled {cancelWatch.ElapsedMilliseconds} ms after it; cleanup on {Async.CleanupThread}, ended {(now - ended) / 1000000} ms before");
        }

        // dev.nbexp.fixture:plainsuspend has only kotlin-stdlib: no Job, so a token cannot stop the call
        sw.Restart();
        using (var cts = new CancellationTokenSource(30))
        {
            string? r = null; string? error = null;
            try { r = (await Plain.LaterAsync("x", 200, cts.Token))?.ToString(); }
            catch (Exception e) { error = e.GetType().Name; }
            Check("suspend without kotlinx.coroutines: a cancelled token does not stop Kotlin, the Task gets the result", r == "x!" && sw.ElapsedMilliseconds >= 180,
                  $"result={r ?? "none"} error={error ?? "none"} after {sw.ElapsedMilliseconds} ms; resumed on {Plain.LastThread}");
        }
        sw.Restart();
        using (var cts = new CancellationTokenSource(30))
        {
            var abandoned = false;
            try { await Plain.LaterAsync("y", 400).WaitAsync(cts.Token); } catch (OperationCanceledException) { abandoned = true; }
            Check("suspend without kotlinx.coroutines: Task.WaitAsync(token) stops waiting", abandoned && sw.ElapsedMilliseconds < 300, $"abandoned={abandoned} after {sw.ElapsedMilliseconds} ms");
        }
    }

    /// <summary>Review F4: back-pressure, collection off the consumer's thread, early break, exceptions, nulls, re-enumeration.</summary>
    static async Task FlowChecks()
    {
        var consumer = System.Environment.CurrentManagedThreadId;
        var got = new List<int>();
        await foreach (var x in Async.Counting(1000, 0)!.AsAsyncEnumerable())
        {
            got.Add(Int(x));
            await Task.Delay(100);
            if (got.Count == 3) break;
        }
        var producedAt3 = Async.Produced;
        Check("flow: back-pressure (the collector waits for the consumer)", string.Join(",", got) == "1,2,3" && producedAt3 <= 5,
              $"items {string.Join(",", got)}; produced {producedAt3} of 1000 while the consumer took 3 slowly");
        Check("flow: collected on Dispatchers.Default, not on the consumer's thread", Async.ProducerThread?.StartsWith("DefaultDispatcher-worker", StringComparison.Ordinal) == true,
              $"producer thread {Async.ProducerThread}");

        got.Clear();
        await foreach (var x in Async.Counting(1000, 0)!.AsAsyncEnumerable(4))
        {
            got.Add(Int(x));
            await Task.Delay(300);
            break;
        }
        Check("flow: bounded buffer of 4", Async.Produced <= 1 + 4 + 2, $"produced {Async.Produced} while the consumer held item 1 for 300 ms");

        var endless = Async.Counting(-1, 0)!;
        int n = 0;
        await foreach (var _ in endless.AsAsyncEnumerable()) if (++n == 5) break;
        await Task.Delay(200);
        var p1 = Async.Produced;
        await Task.Delay(300);
        Check("flow: leaving the loop stops the producer", p1 == Async.Produced && p1 <= 7, $"produced {p1}, then {Async.Produced} 300 ms later");

        got.Clear();
        string? err = null;
        try { await foreach (var x in Async.Counting(10, 4)!.AsAsyncEnumerable()) got.Add(Int(x)); }
        catch (Java.Lang.IllegalStateException e) { err = e.Message; }
        Check("flow: an exception of the flow ends the loop after the items before it", string.Join(",", got) == "1,2,3" && err == "nbexp: item 4", $"items {string.Join(",", got)}; {err ?? "no exception"}");

        var withNulls = new List<string>();
        await foreach (var x in Async.WithNulls()!.AsAsyncEnumerable()) withNulls.Add(x?.ToString() ?? "null");
        Check("flow: null items", string.Join(",", withNulls) == "a,null,b", string.Join(",", withNulls));

        var cold = Async.Counting(3, 0)!;
        var runs = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            var one = new List<int>();
            await foreach (var x in cold.AsAsyncEnumerable()) one.Add(Int(x));
            runs.Add(string.Join(",", one));
        }
        Check("flow: each enumeration collects anew", string.Join("|", runs) == "1,2,3|1,2,3", string.Join("|", runs));
    }

    static Task<T> OnMain<T>(Func<Task<T>> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Android.OS.Handler(Android.OS.Looper.MainLooper!).Post(async () =>
        {
            try { tcs.SetResult(await f()); } catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }

    static bool OnMainLooper => Android.OS.Looper.MyLooper() == Android.OS.Looper.MainLooper;

    /// <summary>Review F1: calls made on the UI thread run with Main.immediate (Kotlin may touch views after a suspension),
    /// the C# code after await returns to the UI thread, and cts.Cancel() on the UI thread returns at once.</summary>
    static async Task UiThreadChecks(Android.App.Activity act)
    {
        var tv = await OnMain(async () =>
        {
            var v = new Android.Widget.TextView(act) { Text = "start" };
            act.SetContentView(v);
            for (int i = 0; i < 100 && !v.IsAttachedToWindow; i++) await Task.Delay(50);
            return v;
        });
        var main = await OnMain(() => Task.FromResult(Nativebinding.Coroutines.NBCoroutines.MainImmediate()?.ToString() ?? "null"));
        // control: from a pool thread (Dispatchers.Default) the same Kotlin code fails, so the view is attached and checked
        string control;
        try { await Async.TouchViewAfterDelayAsync(tv, "pool", 30); control = "no exception"; }
        catch (Java.Lang.Throwable e) { control = e.Class.Name ?? e.GetType().Name; }
        Check("control: Kotlin touching the view from a Dispatchers.Default thread fails", tv.IsAttachedToWindow && control.Contains("CalledFromWrongThread"), $"attached={tv.IsAttachedToWindow} {control}");

        var r = await OnMain(async () =>
        {
            var thread = (await Async.TouchViewAfterDelayAsync(tv, "from Kotlin", 50))?.ToString();
            return (thread, back: OnMainLooper, ctx: System.Threading.SynchronizationContext.Current?.GetType().Name ?? "none", text: tv.Text);
        });
        Check("suspend from the UI thread: Kotlin touches a view after a suspension (Main.immediate)", r.thread == "main" && r.text == "from Kotlin", $"Kotlin resumed on {r.thread}; text={r.text}; dispatcher {main}");
        Check("suspend from the UI thread: the C# code after await is back on the UI thread", r.back, $"on main looper={r.back}, SynchronizationContext={r.ctx}");

        var c = await OnMain(async () =>
        {
            using var cts = new CancellationTokenSource();
            var t = Async.SlowCleanupAsync(5000, 300, cts.Token);
            await Task.Delay(50);
            var w = Stopwatch.StartNew();
            cts.Cancel();
            var ms = w.ElapsedMilliseconds;
            var canceled = false;
            try { await t; } catch (OperationCanceledException) { canceled = true; }
            return (ms, canceled, back: OnMainLooper);
        });
        Check("cts.Cancel() on the UI thread returns at once; the Task is Canceled after Kotlin's cleanup", c.ms < 50 && c.canceled && c.back,
              $"Cancel() took {c.ms} ms; canceled={c.canceled}; cleanup ran on {Async.CleanupThread} (Kotlin's dispatcher for this call); back on main={c.back}");

        var flowItems = await OnMain(async () =>
        {
            var l = new List<int>();
            var allOnMain = true;
            await foreach (var x in Async.Numbers(3)!.AsAsyncEnumerable()) { l.Add(Int(x)); allOnMain &= OnMainLooper; }
            return (items: string.Join(",", l), allOnMain);
        });
        Check("flow from the UI thread: items arrive on the UI thread, collected on Dispatchers.Default", flowItems.items == "10,20,30" && flowItems.allOnMain,
              $"items {flowItems.items}; loop body on main={flowItems.allOnMain}");
    }
}
