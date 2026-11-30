#!/usr/bin/env python3
"""Build our own Maven repository with javac (no Gradle, no Maven, no Kotlin compiler):
  dev.nbexp.fixture:core:1.0.0        jar
  dev.nbexp.fixture:greeter:1.0.0     aar, depends on core (POM dependency, compile scope)
  dev.nbexp.fixture:coroutines:1.0.0  jar, Kotlin coroutine shapes written in Java; depends on
                                      org.jetbrains.kotlinx:kotlinx-coroutines-core:1.10.2 (compiled against
                                      kotlinx-coroutines-core-jvm 1.10.2 and kotlin-stdlib 2.1.0 from Maven Central,
                                      downloaded into the work directory with their SHA-1 checked)
  dev.nbexp.fixture:plainsuspend:1.0.0  jar, a suspend function written in Java that needs only kotlin-stdlib (no
                                      kotlinx.coroutines): the facade without a Job or dispatcher
  dev.nbexp.fixture:procbait:1.0.0    jar that registers an annotation processor (META-INF/services); the processor writes
                                      the file named by $NBEXP_PROCESSOR_MARKER when javac runs it
  dev.nbexp.fixture:baited:1.0.0      jar in the companion shape (a facade is compiled), depends on procbait
  dev.nbexp.fixture:r8bait:1.0.0      aar whose proguard.txt (consumer R8 rules) has -printconfiguration <work>/r8-marker.txt,
                                      and whose manifest requests a permission and declares a provider, a service and a
                                      native library (jni/arm64-v8a/libnbexpbait.so, a text file: never loaded); its
                                      proguard.txt also keeps dev.nbexp.r8bait.** (Bait, and Hidden, which is not public)
  dev.nbexp.fixture:r8keep:1.0.0      aar whose proguard.txt is one line, -keep class dev.nbexp.r8keep.** { *; }; it has
                                      dev.nbexp.r8keep.Kept and dev.nbexp.r8drop.Dropped, and nothing references either
  dev.nbexp.fixture:r8global:1.0.0    aar whose proguard.txt is -dontobfuscate (a global option the .NET 11 SDK refuses in
                                      a library's rules, XA4322) and -keep class dev.nbexp.r8global.Hidden { *; } (Hidden
                                      is not public; Visible is)
  dev.nbexp.fixture:placeholder:1.0.0 aar whose manifest has two meta-data values with the placeholders ${nbexpHost} and
                                      ${applicationId}.nbexp
  dev.nbexp.fixture:badmanifest:1.0.0 aar whose AndroidManifest.xml is not well-formed XML (<application> not closed)
  dev.nbexp.fixture:r8anno:1.0.0      aar whose proguard.txt keeps the non-public classes Hidden and Holder by annotation
                                      (-keep @dev.nbexp.r8anno.Keep class *, and a { @dev.nbexp.r8anno.KeepField <fields>; }
                                      member rule) and includes a file that does not exist (@nbexp-missing-rules.pro)
usage: build_repo.py <repository dir> [<work dir>] [--control]
The layout is the standard one (group/path/artifact/version/artifact-version.ext); jars and aars have fixed timestamps,
so the same sources give the same bytes.
"""
import hashlib, os, shutil, subprocess, sys, urllib.request, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
GROUP, VERSION = "dev.nbexp.fixture", "1.0.0"
STAMP = (2026, 1, 1, 0, 0, 0)


def pom(artifact, packaging, deps):
    d = "".join(f"""
    <dependency>
      <groupId>{g}</groupId>
      <artifactId>{a}</artifactId>
      <version>{v}</version>
      <scope>compile</scope>
    </dependency>""" for g, a, v in deps)
    return f"""<?xml version="1.0" encoding="UTF-8"?>
<project xmlns="http://maven.apache.org/POM/4.0.0">
  <modelVersion>4.0.0</modelVersion>
  <groupId>{GROUP}</groupId>
  <artifactId>{artifact}</artifactId>
  <version>{VERSION}</version>
  <packaging>{packaging}</packaging>
  <dependencies>{d}
  </dependencies>
</project>
"""


def zipdir(src, dest, extra=None):
    with zipfile.ZipFile(dest, "w", zipfile.ZIP_DEFLATED) as z:
        for root, _, files in sorted(os.walk(src)):
            for f in sorted(files):
                full = os.path.join(root, f)
                info = zipfile.ZipInfo(os.path.relpath(full, src), STAMP)
                info.compress_type = zipfile.ZIP_DEFLATED
                z.writestr(info, open(full, "rb").read())
        for name, data in (extra or {}).items():
            info = zipfile.ZipInfo(name, STAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)


COMPILE_JARS = {   # compile classpath of the coroutines module (Maven Central; pinned and checked)
    "kotlinx-coroutines-core-jvm-1.10.2.jar": ("https://repo1.maven.org/maven2/org/jetbrains/kotlinx/kotlinx-coroutines-core-jvm/1.10.2/kotlinx-coroutines-core-jvm-1.10.2.jar", None),
    "kotlin-stdlib-2.1.0.jar": ("https://repo1.maven.org/maven2/org/jetbrains/kotlin/kotlin-stdlib/2.1.0/kotlin-stdlib-2.1.0.jar", None),
}


def fetch(work):
    """Download the compile-only jars and check them against the .sha1 Maven Central publishes next to them."""
    os.makedirs(work, exist_ok=True)
    paths = []
    for name, (url, _) in sorted(COMPILE_JARS.items()):
        dest = os.path.join(work, name)
        if not os.path.exists(dest):
            req = urllib.request.Request(url, headers={"User-Agent": "nativebinding-fixture/1"})
            data = urllib.request.urlopen(req, timeout=120).read()
            sha1 = urllib.request.urlopen(urllib.request.Request(url + ".sha1", headers={"User-Agent": "nativebinding-fixture/1"}), timeout=60).read().decode().split()[0]
            if hashlib.sha1(data).hexdigest() != sha1:
                raise SystemExit(f"checksum mismatch for {name}")
            open(dest, "wb").write(data)
        paths.append(dest)
    return paths


def javac(srcdir, out, cp=None):
    os.makedirs(out, exist_ok=True)
    files = sorted(os.path.join(r, f) for r, _, fs in os.walk(srcdir) for f in fs if f.endswith(".java"))
    # the JDK of the run (scripts/verify.py sets JAVA_HOME to the one the .NET Android build resolves); javac on PATH otherwise
    jh = os.environ.get("JAVA_HOME")
    cmd = [os.path.join(jh, "bin", "javac") if jh else "javac", "-proc:none", "--release", "11", "-g", "-parameters", "-d", out] + (["-cp", cp] if cp else []) + files
    subprocess.run(cmd, check=True)


def main():
    repo = os.path.abspath(sys.argv[1])
    work = os.path.abspath(sys.argv[2] if len(sys.argv) > 2 and not sys.argv[2].startswith("--") else repo + "-work")
    shutil.rmtree(repo, ignore_errors=True)
    for sub in ("core", "greeter", "coroutines", "plainsuspend", "greeter-classes.jar", "procbait", "baited", "probe", "control-marker", "r8bait", "r8bait-classes.jar", "r8-marker.txt",
                "r8global", "r8global-classes.jar", "placeholder", "placeholder-classes.jar", "badmanifest", "badmanifest-classes.jar", "r8anno", "r8anno-classes.jar"):
        p = os.path.join(work, sub)
        shutil.rmtree(p, ignore_errors=True) if os.path.isdir(p) else (os.path.exists(p) and os.remove(p))
    base = os.path.join(repo, *GROUP.split("."))
    # core: jar
    javac(os.path.join(HERE, "core", "src"), os.path.join(work, "core"))
    d = os.path.join(base, "core", VERSION)
    os.makedirs(d)
    zipdir(os.path.join(work, "core"), os.path.join(d, f"core-{VERSION}.jar"))
    open(os.path.join(d, f"core-{VERSION}.pom"), "w").write(pom("core", "jar", []))
    # greeter: aar (classes.jar + AndroidManifest.xml), depends on core
    javac(os.path.join(HERE, "greeter", "src"), os.path.join(work, "greeter"), cp=os.path.join(work, "core"))
    cj = os.path.join(work, "greeter-classes.jar")
    zipdir(os.path.join(work, "greeter"), cj)
    d = os.path.join(base, "greeter", VERSION)
    os.makedirs(d)
    manifest = b'<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.greeter" />\n'
    with zipfile.ZipFile(os.path.join(d, f"greeter-{VERSION}.aar"), "w", zipfile.ZIP_DEFLATED) as z:
        for name, data in (("AndroidManifest.xml", manifest), ("classes.jar", open(cj, "rb").read())):
            info = zipfile.ZipInfo(name, STAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
    open(os.path.join(d, f"greeter-{VERSION}.pom"), "w").write(pom("greeter", "aar", [(GROUP, "core", VERSION)]))
    # coroutines: jar, depends on kotlinx-coroutines-core (the Microsoft package Xamarin.KotlinX.Coroutines.Core provides it)
    jars = fetch(os.path.join(work, "compile-jars"))
    javac(os.path.join(HERE, "coroutines", "src"), os.path.join(work, "coroutines"), cp=os.pathsep.join(jars))
    d = os.path.join(base, "coroutines", VERSION)
    os.makedirs(d)
    zipdir(os.path.join(work, "coroutines"), os.path.join(d, f"coroutines-{VERSION}.jar"))
    open(os.path.join(d, f"coroutines-{VERSION}.pom"), "w").write(pom("coroutines", "jar", [("org.jetbrains.kotlinx", "kotlinx-coroutines-core", "1.10.2")]))
    # plainsuspend: jar, depends on kotlin-stdlib only
    javac(os.path.join(HERE, "plainsuspend", "src"), os.path.join(work, "plainsuspend"), cp=os.pathsep.join(j for j in jars if "kotlin-stdlib" in j))
    d = os.path.join(base, "plainsuspend", VERSION)
    os.makedirs(d)
    zipdir(os.path.join(work, "plainsuspend"), os.path.join(d, f"plainsuspend-{VERSION}.jar"))
    open(os.path.join(d, f"plainsuspend-{VERSION}.pom"), "w").write(pom("plainsuspend", "jar", [("org.jetbrains.kotlin", "kotlin-stdlib", "2.1.0")]))
    # procbait: a jar whose META-INF/services registers MarkerProcessor; baited: companion shape, depends on procbait
    javac(os.path.join(HERE, "procbait", "src"), os.path.join(work, "procbait"))
    shutil.copytree(os.path.join(HERE, "procbait", "resources"), os.path.join(work, "procbait"), dirs_exist_ok=True)
    d = os.path.join(base, "procbait", VERSION)
    os.makedirs(d)
    pj = os.path.join(d, f"procbait-{VERSION}.jar")
    zipdir(os.path.join(work, "procbait"), pj)
    open(os.path.join(d, f"procbait-{VERSION}.pom"), "w").write(pom("procbait", "jar", []))
    javac(os.path.join(HERE, "baited", "src"), os.path.join(work, "baited"))
    d = os.path.join(base, "baited", VERSION)
    os.makedirs(d)
    zipdir(os.path.join(work, "baited"), os.path.join(d, f"baited-{VERSION}.jar"))
    open(os.path.join(d, f"baited-{VERSION}.pom"), "w").write(pom("baited", "jar", [(GROUP, "procbait", VERSION)]))
    # r8bait: aar with consumer rules that write a file (the path is absolute: R8 resolves it on the build machine)
    javac(os.path.join(HERE, "r8bait", "src"), os.path.join(work, "r8bait"))
    rj = os.path.join(work, "r8bait-classes.jar")
    zipdir(os.path.join(work, "r8bait"), rj)
    d = os.path.join(base, "r8bait", VERSION)
    os.makedirs(d)
    manifest = ('<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.r8bait">\n'
                '  <uses-permission android:name="android.permission.INTERNET" />\n  <application>\n'
                '    <provider android:name="dev.nbexp.r8bait.Init" android:authorities="${applicationId}.nbexp-r8bait" android:exported="false" />\n'
                '    <service android:name="dev.nbexp.r8bait.Svc" android:exported="false" />\n  </application>\n</manifest>\n').encode()
    rules = ("-keep class dev.nbexp.r8bait.** { *; }\n-printconfiguration " + os.path.join(work, "r8-marker.txt") + "\n").encode()
    with zipfile.ZipFile(os.path.join(d, f"r8bait-{VERSION}.aar"), "w", zipfile.ZIP_DEFLATED) as z:
        for name, data in (("AndroidManifest.xml", manifest), ("classes.jar", open(rj, "rb").read()), ("proguard.txt", rules),
                           ("jni/arm64-v8a/libnbexpbait.so", b"not a real library: listed, never loaded\n")):
            info = zipfile.ZipInfo(name, STAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
    open(os.path.join(d, f"r8bait-{VERSION}.pom"), "w").write(pom("r8bait", "aar", []))
    # r8keep: aar whose consumer rules are one -keep line and nothing else (no global option)
    javac(os.path.join(HERE, "r8keep", "src"), os.path.join(work, "r8keep"))
    kj = os.path.join(work, "r8keep-classes.jar")
    zipdir(os.path.join(work, "r8keep"), kj)
    d = os.path.join(base, "r8keep", VERSION)
    os.makedirs(d)
    with zipfile.ZipFile(os.path.join(d, f"r8keep-{VERSION}.aar"), "w", zipfile.ZIP_DEFLATED) as z:
        for name, data in (("AndroidManifest.xml", b'<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.r8keep" />\n'),
                           ("classes.jar", open(kj, "rb").read()), ("proguard.txt", b"-keep class dev.nbexp.r8keep.** { *; }\n")):
            info = zipfile.ZipInfo(name, STAMP)
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
    open(os.path.join(d, f"r8keep-{VERSION}.pom"), "w").write(pom("r8keep", "aar", []))
    # r8global, placeholder, badmanifest: one .aar each (classes.jar + manifest [+ proguard.txt])
    def aar(name, manifest, rules=None):
        javac(os.path.join(HERE, name, "src"), os.path.join(work, name))
        cj = os.path.join(work, name + "-classes.jar")
        zipdir(os.path.join(work, name), cj)
        d = os.path.join(base, name, VERSION)
        os.makedirs(d)
        entries = [("AndroidManifest.xml", manifest), ("classes.jar", open(cj, "rb").read())] + ([("proguard.txt", rules)] if rules is not None else [])
        with zipfile.ZipFile(os.path.join(d, f"{name}-{VERSION}.aar"), "w", zipfile.ZIP_DEFLATED) as z:
            for n, data in entries:
                info = zipfile.ZipInfo(n, STAMP)
                info.compress_type = zipfile.ZIP_DEFLATED
                z.writestr(info, data)
        open(os.path.join(d, f"{name}-{VERSION}.pom"), "w").write(pom(name, "aar", []))
    aar("r8global", b'<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.r8global" />\n',
        b"-dontobfuscate\n-keep class dev.nbexp.r8global.Hidden { *; }\n")
    aar("placeholder", ('<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.placeholder">\n'
                        '  <application>\n'
                        '    <meta-data android:name="dev.nbexp.placeholder.HOST" android:value="${nbexpHost}" />\n'
                        '    <meta-data android:name="dev.nbexp.placeholder.ID" android:value="${applicationId}.nbexp" />\n'
                        '  </application>\n</manifest>\n').encode())
    aar("badmanifest", b'<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.badmanifest">\n  <application>\n</manifest>\n')
    aar("r8anno", b'<?xml version="1.0" encoding="utf-8"?>\n<manifest xmlns:android="http://schemas.android.com/apk/res/android" package="dev.nbexp.r8anno" />\n',
        b"-keep @dev.nbexp.r8anno.Keep class *\n-keepclasseswithmembers class * {\n    @dev.nbexp.r8anno.KeepField <fields>;\n}\n@nbexp-missing-rules.pro\n")
    # positive control: javac WITHOUT -proc:none, procbait on the class path -> the processor runs and writes the marker
    if "--control" in sys.argv:
        marker = os.path.join(work, "control-marker")
        os.makedirs(os.path.join(work, "probe"), exist_ok=True)
        src = os.path.join(work, "probe", "Probe.java")
        open(src, "w").write("public class Probe { }\n")
        subprocess.run(["javac", "-d", os.path.join(work, "probe"), "-cp", pj, src], check=True, env=dict(os.environ, NBEXP_PROCESSOR_MARKER=marker))
        print("control: javac without -proc:none ran the processor: " + ("yes" if os.path.exists(marker) else "no"))
    print(repo)


if __name__ == "__main__":
    main()
