package dev.nbexp.r8anno;

/** Not public, referenced by nothing: in the app after R8 only because the .aar's member rule
 *  -keepclasseswithmembers class * { @dev.nbexp.r8anno.KeepField <fields>; } reached R8. */
class Holder {
    @KeepField
    static int value = 9;
}
