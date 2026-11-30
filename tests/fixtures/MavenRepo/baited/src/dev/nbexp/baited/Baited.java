package dev.nbexp.baited;

/** Test fixture: a class in the Kotlin companion shape (so a facade is compiled), in a module that depends on
 *  dev.nbexp.fixture:procbait, whose jar registers an annotation processor. */
public final class Baited {
    public static final Companion Companion = new Companion();
    private final String name;
    public Baited(String name) { this.name = name; }
    public String getName() { return name; }

    public static final class Companion {
        private Companion() { }
        public Baited create(String name) { return new Baited(name + "!"); }
    }
}
