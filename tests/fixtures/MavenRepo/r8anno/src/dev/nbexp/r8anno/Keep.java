package dev.nbexp.r8anno;

import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;

/** Our own fixture: the annotation the consumer rule -keep @dev.nbexp.r8anno.Keep class * names. */
@Retention(RetentionPolicy.RUNTIME)
public @interface Keep { }
