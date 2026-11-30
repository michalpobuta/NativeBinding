package dev.nbexp.procbait;

import java.io.FileOutputStream;
import java.util.Collections;
import java.util.Set;
import javax.annotation.processing.AbstractProcessor;
import javax.annotation.processing.ProcessingEnvironment;
import javax.annotation.processing.RoundEnvironment;
import javax.lang.model.SourceVersion;
import javax.lang.model.element.TypeElement;

/** Test fixture: an annotation processor registered in META-INF/services. When javac runs it (no -proc:none), it writes
 *  the file named by the environment variable NBEXP_PROCESSOR_MARKER. Proves whether a build ran a processor from a jar
 *  on the class path. */
public class MarkerProcessor extends AbstractProcessor {
    @Override public synchronized void init(ProcessingEnvironment env) {
        super.init(env);
        String marker = System.getenv("NBEXP_PROCESSOR_MARKER");
        if (marker == null || marker.isEmpty()) return;
        try (FileOutputStream f = new FileOutputStream(marker, true)) {
            f.write("annotation processor from dev.nbexp.fixture:procbait ran\n".getBytes("UTF-8"));
        } catch (Exception e) { /* fixture */ }
    }
    @Override public Set<String> getSupportedAnnotationTypes() { return Collections.singleton("*"); }
    @Override public SourceVersion getSupportedSourceVersion() { return SourceVersion.latestSupported(); }
    @Override public boolean process(Set<? extends TypeElement> annotations, RoundEnvironment round) { return false; }
}
