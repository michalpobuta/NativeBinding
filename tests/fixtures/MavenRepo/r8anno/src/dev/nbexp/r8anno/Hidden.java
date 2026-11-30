package dev.nbexp.r8anno;

/** Not public, referenced by nothing: in the app after R8 only because the .aar's rule -keep @dev.nbexp.r8anno.Keep class *
 *  reached R8. */
@Keep
class Hidden {
    static int answer() { return 8; }
}
