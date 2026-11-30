package dev.nbexp.core;

/** Module 1 of our own Maven fixture: every value a C# check compares is computed here, in Java. */
public class Calc {
    private final int base;

    public Calc(int base) { this.base = base; }

    public int getBase() { return base; }

    public int add(int x) { return base + x; }

    public static String describe(int a, int b) { return "sum=" + (a + b) + ";product=" + (a * b); }

    public static long checksum(String s) {
        long h = 1125899906842597L;
        for (int i = 0; i < s.length(); i++) h = 31 * h + s.charAt(i);
        return h;
    }

    public int divide(int a, int b) { return a / b; }

    public interface Listener {
        void onValue(int value, String threadName);
    }

    /** Calls the listener from a Java thread of its own. */
    public void computeOnWorker(final int x, final Listener listener) {
        Thread t = new Thread(new Runnable() {
            @Override public void run() { listener.onValue(add(x) * 2, Thread.currentThread().getName()); }
        }, "nbexp-worker");
        t.start();
    }
}
