package dev.nbexp.r8keep;

/** Our own fixture: nothing references this class. The .aar's consumer rule (-keep class dev.nbexp.r8keep.** { *; },
 *  the only line of its proguard.txt) is the only reason R8 keeps it. */
public class Kept {
    public static int answer() { return 1; }
}
