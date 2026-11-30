package dev.nbexp.r8global;

/** Our own fixture: an .aar whose consumer R8/ProGuard rules (proguard.txt) are -dontobfuscate, a global option the
 *  .NET for Android SDK refuses in a library's rules (XA4322), and a -keep line for the non-public class Hidden. */
public class Visible {
    public static int answer() { return 5; }
}
