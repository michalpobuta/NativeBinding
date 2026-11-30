package dev.nbexp.placeholder;

/** Our own fixture: an .aar whose AndroidManifest.xml uses the manifest placeholders ${nbexpHost} and ${applicationId}
 *  (two meta-data values). The class exists so that the archive has something to bind. */
public class Marker {
    public static int answer() { return 3; }
}
