package dev.nbexp.r8anno;

import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;

/** Our own fixture: the annotation of the member rule -keepclasseswithmembers class * { @dev.nbexp.r8anno.KeepField <fields>; }. */
@Retention(RetentionPolicy.RUNTIME)
public @interface KeepField { }
