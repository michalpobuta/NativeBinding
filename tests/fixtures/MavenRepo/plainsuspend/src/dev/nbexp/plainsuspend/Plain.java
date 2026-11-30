package dev.nbexp.plainsuspend;

import kotlin.coroutines.Continuation;
import kotlin.coroutines.intrinsics.IntrinsicsKt;

/**
 * Module 4 of our own Maven fixture: a suspend function in the JVM shape (last Continuation parameter, Object result)
 * that needs only the Kotlin standard library. Without kotlinx.coroutines there is no Job and no dispatcher: a running
 * call cannot be cancelled, and it resumes on the thread that resumes it.
 */
public final class Plain {
    private Plain() {}

    /** Name of the thread that resumed the last later() call. */
    public static volatile String lastThread = "";

    /** suspend fun later(s: String, ms: Long): String — resumed from a Java thread of its own after ms. */
    @SuppressWarnings({"unchecked", "rawtypes"})
    public static Object later(final String s, final long ms, final Continuation<? super String> c) {
        new Thread(new Runnable() {
            @Override public void run() {
                try { Thread.sleep(ms); } catch (InterruptedException e) { return; }
                lastThread = Thread.currentThread().getName();
                ((Continuation<Object>) (Continuation) c).resumeWith(s + "!");
            }
        }, "nbexp-plain").start();
        return IntrinsicsKt.getCOROUTINE_SUSPENDED();
    }
}
