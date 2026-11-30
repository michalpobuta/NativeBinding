// JavaAdditions of tests/declared/AndroidAdditionsApp: compiled by NativeBinding (javac -proc:none) against the closure of
// dev.nbexp.fixture:greeter and bound into Greeter.Binding.dll (C# namespace Dev.Nbexp.Extras).
package dev.nbexp.extras;

import dev.nbexp.core.Calc;
import dev.nbexp.greeter.Greeter;

/** What the binding of greeter does not give C# when the companion facade is off: Greeter's companion members. */
public final class GreeterExtras {
    private GreeterExtras() {}

    /** Greeter.Companion.create(prefix): the library's companion member, returning the library's Greeter. */
    public static Greeter create(String prefix) { return Greeter.Companion.create(prefix); }

    /** Greeter.Companion.version(). */
    public static int version() { return Greeter.Companion.version(); }

    /** Greeter.Companion.join(a, b), then the library's own Calc of the result's length (a library type as result). */
    public static Calc joinedCalculator(String a, String b) { return new Calc(Greeter.Companion.join(a, b).length()); }
}
