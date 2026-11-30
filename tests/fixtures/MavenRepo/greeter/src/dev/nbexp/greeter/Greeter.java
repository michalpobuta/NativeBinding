package dev.nbexp.greeter;

import dev.nbexp.core.Calc;

/**
 * Module 2 (depends on core): a class with the Kotlin companion-object shape written in Java — a public static field
 * named Companion holding an instance of the nested class Companion, whose methods are instance methods. Microsoft's
 * generator skips the field (duplicate nested type name), so the members are reachable only through a facade.
 */
public class Greeter {
    public static final Companion Companion = new Companion();

    public static final class Companion {
        private Companion() {}
        public Greeter create(String prefix) { return new Greeter(prefix); }
        public int version() { return 7; }
        public String join(String a, String b) { return a + "+" + b; }
    }

    private final String prefix;

    public Greeter(String prefix) { this.prefix = prefix; }

    public String greet(String name) { return prefix + ", " + name + "!"; }

    /** Uses a type of the core module. */
    public Calc calculator() { return new Calc(prefix.length()); }

    public static String shout(String s) { return s.toUpperCase(); }
}
