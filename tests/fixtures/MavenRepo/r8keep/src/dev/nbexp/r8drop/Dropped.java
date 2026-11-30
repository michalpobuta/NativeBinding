package dev.nbexp.r8drop;

/** Same .aar as dev.nbexp.r8keep.Kept: no rule names this package and nothing references the class, so R8 removes it. */
public class Dropped {
    public static int answer() { return 2; }
}
