package dev.nbexp.coroutines;

import kotlin.Unit;
import kotlin.coroutines.Continuation;
import kotlin.coroutines.CoroutineContext;
import kotlin.coroutines.intrinsics.IntrinsicsKt;
import kotlin.jvm.functions.Function2;
import kotlinx.coroutines.CoroutineScope;
import kotlinx.coroutines.DelayKt;
import kotlinx.coroutines.TimeoutKt;
import kotlinx.coroutines.channels.BufferOverflow;
import kotlinx.coroutines.flow.Flow;
import kotlinx.coroutines.flow.FlowKt;
import kotlinx.coroutines.flow.MutableSharedFlow;
import kotlinx.coroutines.flow.MutableStateFlow;
import kotlinx.coroutines.flow.SharedFlowKt;
import kotlinx.coroutines.flow.StateFlowKt;

/**
 * Module 3 of our own Maven fixture: Kotlin coroutine shapes written in Java (no Kotlin compiler is used). Every
 * "suspend" method has the JVM shape kotlinc gives a suspend function — a last Continuation parameter and an Object
 * result that is either the value or COROUTINE_SUSPENDED — and is implemented with kotlinx.coroutines primitives
 * (delay, withTimeout). The flows are kotlinx.coroutines flows (flowOf, MutableSharedFlow, MutableStateFlow).
 */
public final class Async {
    private Async() {}

    /** What the last cancellable call saw when it resumed ("value" or the exception class name). */
    public static volatile String lastOutcome = "";

    /** Continuation that runs code after an inner suspend call, in the outer call's context. It extends the standard
     *  library's ContinuationImpl like the state machines kotlinc generates, so an inner suspend call intercepts it with the
     *  context's dispatcher (a plain Continuation would be resumed on whatever thread resumes it). */
    abstract static class Then extends kotlin.coroutines.jvm.internal.ContinuationImpl {
        @SuppressWarnings("unchecked") Then(Continuation<?> outer) { super((Continuation<Object>) outer); }
        @Override protected Object invokeSuspend(Object result) {
            try { kotlin.ResultKt.throwOnFailure(result); }
            catch (Throwable t) { onFailure(t); throw Async.<RuntimeException>sneaky(t); }
            try { return after(); } catch (Throwable t) { throw Async.<RuntimeException>sneaky(t); }
        }
        void onFailure(Throwable t) {}
        abstract Object after() throws Throwable;
    }

    @SuppressWarnings("unchecked")
    static <T extends Throwable> RuntimeException sneaky(Throwable t) throws T { throw (T) t; }

    /** suspend fun delayedSum(a: Int, b: Int, delayMs: Long): Int — resumes later, on a kotlinx.coroutines thread. */
    public static Object delayedSum(final int a, final int b, long delayMs, Continuation<? super Integer> c) {
        Object r = DelayKt.delay(delayMs, new Then(c) { Object after() { return a + b; } });
        return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : (Object) (a + b);
    }

    /** suspend fun echoNow(s: String): String — returns without suspending. */
    public static Object echoNow(String s, Continuation<? super String> c) { return s + "!"; }

    /** suspend fun failAfter(message: String, delayMs: Long): Nothing — resumes with an IllegalStateException. */
    public static Object failAfter(final String message, long delayMs, Continuation<? super String> c) {
        Object r = DelayKt.delay(delayMs, new Then(c) { Object after() { throw new IllegalStateException("nbexp: " + message); } });
        if (r == IntrinsicsKt.getCOROUTINE_SUSPENDED()) return r;
        throw new IllegalStateException("nbexp: " + message);
    }

    /** suspend fun failNow(message: String): String — throws before suspending. */
    public static Object failNow(String message, Continuation<? super String> c) { throw new IllegalArgumentException("nbexp: " + message); }

    /** suspend fun sleepThenTell(delayMs: Long): String — cancellable through the Job of the context. */
    public static Object sleepThenTell(long delayMs, Continuation<? super String> c) {
        lastOutcome = "running";
        Object r = DelayKt.delay(delayMs, new Then(c) {
            Object after() { lastOutcome = "value"; return "slept"; }
            @Override void onFailure(Throwable t) { lastOutcome = t.getClass().getSimpleName(); }
        });
        return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : "slept";
    }

    /** suspend fun withinTimeout(timeoutMs: Long, workMs: Long): String — kotlinx.coroutines.withTimeout around a delay. */
    public static Object withinTimeout(long timeoutMs, final long workMs, Continuation<? super String> c) {
        return TimeoutKt.withTimeout(timeoutMs, new Function2<CoroutineScope, Continuation<? super String>, Object>() {
            @Override public Object invoke(CoroutineScope scope, Continuation<? super String> inner) {
                Object r = DelayKt.delay(workMs, new Then(inner) { Object after() { return "in time"; } });
                return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : "in time";
            }
        }, c);
    }

    /** suspend fun threadOfResume(delayMs: Long): String — the name of the thread that resumes after a delay. */
    public static Object threadOfResume(long delayMs, Continuation<? super String> c) {
        Object r = DelayKt.delay(delayMs, new Then(c) { Object after() { return Thread.currentThread().getName(); } });
        return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : Thread.currentThread().getName();
    }

    /** fun numbers(n: Int): Flow<Int> = flowOf(1..n). */
    public static Flow<Integer> numbers(int n) {
        Integer[] values = new Integer[n];
        for (int i = 0; i < n; i++) values[i] = (i + 1) * 10;
        return FlowKt.flowOf(values);
    }

    /** A MutableSharedFlow with room for 64 items. */
    public static MutableSharedFlow<Integer> sharedTicks() { return SharedFlowKt.MutableSharedFlow(0, 64, BufferOverflow.SUSPEND); }

    /** Emits 1..n into the flow from a Java thread of its own, gapMs apart, once the flow has a subscriber. */
    public static void emitFromThread(final MutableSharedFlow<Integer> flow, final int n, final long gapMs) {
        new Thread(new Runnable() {
            @Override public void run() {
                try {
                    long deadline = System.currentTimeMillis() + 10000;
                    while (flow.getSubscriptionCount().getValue() == 0 && System.currentTimeMillis() < deadline) Thread.sleep(10);
                    for (int i = 1; i <= n; i++) { flow.tryEmit(i); Thread.sleep(gapMs); }
                } catch (InterruptedException e) { Thread.currentThread().interrupt(); }
            }
        }, "nbexp-emitter").start();
    }

    // ---- facade semantics (review F1, F2, F4)

    /** How often counted() was entered (a call with a token cancelled before it must not enter it). */
    public static volatile int started;

    /** suspend fun counted(delayMs: Long): String — counts its starts, then waits. */
    public static Object counted(long delayMs, Continuation<? super String> c) {
        started++;
        Object r = DelayKt.delay(delayMs, new Then(c) { Object after() { return "counted"; } });
        return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : "counted";
    }

    /** suspend fun nonCancellable(ms: Long): String — work that ignores cancellation (resumed from a Java thread). */
    public static Object nonCancellable(final long ms, final Continuation<? super String> c) {
        new Thread(new Runnable() {
            @Override public void run() {
                try { Thread.sleep(ms); } catch (InterruptedException e) { return; }
                ((Continuation<Object>) (Continuation) c).resumeWith("done");
            }
        }, "nbexp-noncancellable").start();
        return IntrinsicsKt.getCOROUTINE_SUSPENDED();
    }

    /** Thread name and end time (System.nanoTime) of the last cleanup of slowCleanup. */
    public static volatile String cleanupThread = "";
    public static volatile long cleanupEnded;

    /** suspend fun slowCleanup(ms: Long, cleanupMs: Long): String — a cancellable delay whose cancellation runs a slow
     *  cleanup (like finally { withContext(NonCancellable) { Thread.sleep(cleanupMs) } }) before Kotlin resumes the caller. */
    public static Object slowCleanup(long ms, final long cleanupMs, Continuation<? super String> c) {
        cleanupThread = "";
        Object r = DelayKt.delay(ms, new Then(c) {
            Object after() { return "slept"; }
            @Override void onFailure(Throwable t) {
                cleanupThread = Thread.currentThread().getName();
                try { Thread.sleep(cleanupMs); } catch (InterruptedException e) { }
                cleanupEnded = System.nanoTime();
            }
        });
        return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : "slept";
    }

    /** suspend fun touchViewAfterDelay(view: TextView, text: String, ms: Long): String — after the delay the Kotlin side
     *  sets the view's text (throws CalledFromWrongThreadException off the main thread) and returns its thread's name. */
    public static Object touchViewAfterDelay(final Object view, final String text, long ms, Continuation<? super String> c) {
        Object r = DelayKt.delay(ms, new Then(c) {
            Object after() throws Throwable {
                // setText, then requestLayout: ViewRootImpl.requestLayout checks the thread (an invalidate alone does not)
                try { view.getClass().getMethod("setText", CharSequence.class).invoke(view, text); view.getClass().getMethod("requestLayout").invoke(view); }
                catch (java.lang.reflect.InvocationTargetException e) { throw e.getCause(); }
                return Thread.currentThread().getName();
            }
        });
        return r == IntrinsicsKt.getCOROUTINE_SUSPENDED() ? r : Thread.currentThread().getName();
    }

    /** Items produced so far by the last counting flow, and the thread that produced the last one. */
    public static volatile int produced;
    public static volatile String producerThread = "";

    /** A cold flow of 1..n (n < 0: endless) that records how many items it produced and on which thread; failAt > 0
     *  throws IllegalStateException("nbexp: item <failAt>") instead of producing that item. */
    public static Flow<Integer> counting(final int n, final int failAt) {
        produced = 0;
        // an Iterable: each collection gets a new iterator (asFlow(Iterator) could be collected once only)
        return FlowKt.asFlow(new Iterable<Integer>() { @Override public java.util.Iterator<Integer> iterator() { return new java.util.Iterator<Integer>() {
            int i = 0;
            @Override public boolean hasNext() { return n < 0 || i < n; }
            @Override public Integer next() {
                i++;
                if (i == failAt) throw new IllegalStateException("nbexp: item " + i);
                produced = i;
                producerThread = Thread.currentThread().getName();
                return i;
            }
        }; } });
    }

    /** flowOf("a", null, "b"). */
    public static Flow<String> withNulls() { return FlowKt.flowOf(new String[] { "a", null, "b" }); }

    /** A MutableStateFlow with an initial value. */
    public static MutableStateFlow<String> state(String initial) { return StateFlowKt.MutableStateFlow(initial); }

    /** Sets the state from a Java thread of its own after delayMs. */
    public static void setLater(final MutableStateFlow<String> state, final String value, final long delayMs) {
        new Thread(new Runnable() {
            @Override public void run() {
                try { Thread.sleep(delayMs); } catch (InterruptedException e) { return; }
                state.setValue(value);
            }
        }, "nbexp-state").start();
    }
}
