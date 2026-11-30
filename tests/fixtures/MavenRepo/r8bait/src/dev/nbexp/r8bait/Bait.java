package dev.nbexp.r8bait;

/** Our own fixture: an .aar whose consumer R8/ProGuard rules (proguard.txt) ask R8 to write a file of the build machine
 *  (-printconfiguration), and whose manifest requests a permission and declares a provider and a service. */
public class Bait {
    public static int answer() { return 42; }
}
