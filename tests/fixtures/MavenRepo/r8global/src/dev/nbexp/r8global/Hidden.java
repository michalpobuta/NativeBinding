package dev.nbexp.r8global;

/** Not public: no binding is generated for it and nothing references it. After R8 it is in the app only when the
 *  library's own consumer rule (-keep class dev.nbexp.r8global.Hidden { *; } in proguard.txt) reached R8. */
class Hidden {
    static int answer() { return 6; }
}
