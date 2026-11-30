#!/usr/bin/env python3
"""Declare each library of reference/measurement/tools/corpus-android.json in a .NET MAUI Android app and build it.

usage: android_corpus.py [--only A,B] [--out .work/android/corpus] [--keep]

Per library, one at a time: a MAUI app (toolchain.ANDROID_TFM, android-arm64) under <out>/<id>/app whose project has
NativeBinding.Build as an MSBuild SDK from the local feed (.work/feed, packed by scripts/verify.py) and one NativeBindingMavenDependency
item per root coordinate of the corpus entry, nothing else. `dotnet build` runs restore (plan, Microsoft packages) and the
build (generated binding or the Microsoft package). Compile and link only: nothing is installed or launched.
Recorded in <out>/<id>/result.json: exit code, build seconds, the NativeBinding messages and errors, and the report.json of
each declaration (copied to <out>/<id>/reports/). Restored packages, the binding cache and the build tree of a library are
deleted after it (disk), unless --keep. Entry points: scripts/check_android_entry_points.py reads the reports.
"""
import argparse, glob, json, os, re, shutil, subprocess, sys, time
from xml.sax.saxutils import escape as xml_escape

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import toolchain  # noqa: E402  (dotnet and Xcode from the environment; scripts/toolchain.py)
DOTNET = toolchain.DOTNET
ANDROID_TFM = toolchain.ANDROID_TFM
ENV = dict(toolchain.ENV, LANG="en_US.UTF-8", LC_ALL="en_US.UTF-8")
for k in [k for k in ENV if (k.upper().startswith(("MSBUILD", "_MSBUILD")) and k.upper() != "MSBUILDDISABLENODEREUSE") or k.upper() == "DOTNET_HOST_PATH"]:
    ENV.pop(k)

APP_CS = """using Microsoft.Maui.Hosting; using Microsoft.Maui.Controls.Hosting;
namespace CorpusApp;
public class App : Microsoft.Maui.Controls.Application {
    protected override Microsoft.Maui.Controls.Window CreateWindow(Microsoft.Maui.IActivationState? s) => new(new Microsoft.Maui.Controls.ContentPage());
}
public static class MauiProgram {
    public static MauiApp CreateMauiApp() { var b = MauiApp.CreateBuilder(); b.UseMauiApp<App>(); return b.Build(); }
}
"""
MAIN_CS = """using Android.App; using Android.Runtime;
namespace CorpusApp;
[Application]
public class MainApplication : Microsoft.Maui.MauiApplication {
    public MainApplication(System.IntPtr h, JniHandleOwnership o) : base(h, o) { }
    protected override Microsoft.Maui.Hosting.MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
[Activity(MainLauncher = true, Theme = "@style/Maui.SplashTheme")]
public class MainActivity : Microsoft.Maui.MauiAppCompatActivity { }
"""


SERVICE = "META-INF/services/javax.annotation.processing.Processor"


def processor_services(work):
    """Every .jar/.aar downloaded or restored for this library (Maven cache of the binding cache, NuGet packages), checked
    for an annotation processor registration (also inside an .aar's classes.jar and libs/*.jar). javac before JDK 23 runs
    such a processor when the jar is on its class path and -proc:none is not given."""
    import io, zipfile
    found, n = [], 0
    for root in (os.path.join(work, "nbcache"), os.path.join(work, "packages")):
        for f in sorted(glob.glob(os.path.join(root, "**", "*.[ja]ar"), recursive=True)):
            n += 1
            try:
                with zipfile.ZipFile(f) as z:
                    names = z.namelist()
                    if SERVICE in names:
                        found.append(os.path.relpath(f, work) + "!/" + SERVICE)
                    for inner in (x for x in names if x.endswith(".jar")):
                        with zipfile.ZipFile(io.BytesIO(z.read(inner))) as zi:
                            if SERVICE in zi.namelist():
                                found.append(os.path.relpath(f, work) + "!/" + inner + "!/" + SERVICE)
            except (zipfile.BadZipFile, OSError):
                pass
    return n, found


def write_app(d, lib, work):
    os.makedirs(os.path.join(d, "Platforms", "Android"), exist_ok=True)
    open(os.path.join(d, "Directory.Build.props"), "w").write(f"""<Project>
  <PropertyGroup>
    <BaseOutputPath>{work}/bin/</BaseOutputPath>
    <BaseIntermediateOutputPath>{work}/obj/</BaseIntermediateOutputPath>
    <RestorePackagesPath>{work}/packages/</RestorePackagesPath>
    <NativeBindingCacheDir>{work}/nbcache</NativeBindingCacheDir>
  </PropertyGroup>
</Project>
""")
    open(os.path.join(d, "Directory.Build.targets"), "w").write("<Project/>\n")
    shutil.copy(os.path.join(ROOT, "global.json"), d)
    open(os.path.join(d, "nuget.config"), "w").write(f"""<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nativebinding-local" value="{ROOT}/.work/feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="nativebinding-local"><package pattern="NativeBinding.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""")
    # "repositories": an optional list (google, central, https URLs) passed as the Repository metadata; default: Google + Central
    repo = f' Repository="{";".join(lib["repositories"])}"' if lib.get("repositories") else ""
    # "manifestPlaceholders": made-up values for the corpus app only (a library whose manifest uses ${name} placeholders),
    # written into Microsoft's AndroidManifestPlaceholders, sorted by name
    ph = lib.get("manifestPlaceholders") or {}
    ph_prop = ("\n    <AndroidManifestPlaceholders>" + xml_escape(";".join(f"{k}={v}" for k, v in sorted(ph.items()))) + "</AndroidManifestPlaceholders>") if ph else ""
    items = "\n".join(f'    <NativeBindingMavenDependency Include="{r.rsplit(":", 1)[0]}" Version="{r.rsplit(":", 1)[1]}"{repo} />' for r in lib["roots"])
    open(os.path.join(d, "CorpusApp.csproj"), "w").write(f"""<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup>
    <TargetFramework>{ANDROID_TFM}</TargetFramework>
    <OutputType>Exe</OutputType>
    <UseMaui>true</UseMaui>
    <SingleProject>true</SingleProject>
    <Nullable>enable</Nullable>
    <ApplicationId>dev.nbexp.corpus.{lib['id'].lower()}</ApplicationId>
    <SupportedOSPlatformVersion>{lib.get('minSdk', 24)}</SupportedOSPlatformVersion>
    <RuntimeIdentifier>android-arm64</RuntimeIdentifier>{ph_prop}
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Maui.Controls" Version="$(MauiVersion)" />
{items}
  </ItemGroup>
</Project>
""")
    open(os.path.join(d, "App.cs"), "w").write(APP_CS)
    open(os.path.join(d, "Platforms", "Android", "MainApplication.cs"), "w").write(MAIN_CS)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--only")
    ap.add_argument("--out", default=os.path.join(ROOT, ".work", "android", "corpus"))
    ap.add_argument("--keep", action="store_true")
    ap.add_argument("--corpus-file", default=os.path.join(ROOT, "reference", "measurement", "tools", "corpus-android.json"),
                    help="corpus-android.json, or corpus-extra.json (its \"android\" section)")
    a = ap.parse_args()
    a.out = os.path.abspath(a.out)  # the build runs with cwd = the app directory
    cf = json.load(open(a.corpus_file))
    corpus = cf["android"]["libraries"] if "android" in cf else cf["libraries"]
    only = set(a.only.split(",")) if a.only else None
    summary = {}
    for lib in corpus:
        if only and lib["id"] not in only:
            continue
        base = os.path.join(a.out, lib["id"])
        shutil.rmtree(base, ignore_errors=True)
        app = os.path.join(base, "app")
        work = os.path.join(base, "work")
        write_app(app, lib, work)
        log = os.path.join(base, "build.log")
        t0 = time.time()
        with open(log, "w") as f:
            p = subprocess.run([DOTNET, "build", os.path.join(app, "CorpusApp.csproj"), "-nologo", "-v:n", "-clp:NoSummary"],
                               cwd=app, env=dict(ENV, NUGET_PACKAGES=os.path.join(work, "packages")), stdout=f, stderr=subprocess.STDOUT)
        text = open(log, encoding="utf-8", errors="replace").read()
        builds = [{"exitCode": p.returncode, "nb2009": "error NB2009" in text}]
        if p.returncode != 0 and "error NB2009" in text:
            # NB2009: packages with MSBuild build files were restored by the first build; the second build imports them
            with open(os.path.join(base, "build2.log"), "w") as f:
                p = subprocess.run([DOTNET, "build", os.path.join(app, "CorpusApp.csproj"), "-nologo", "-v:n", "-clp:NoSummary"],
                                   cwd=app, env=dict(ENV, NUGET_PACKAGES=os.path.join(work, "packages")), stdout=f, stderr=subprocess.STDOUT)
            builds.append({"exitCode": p.returncode})
            text = open(os.path.join(base, "build2.log"), encoding="utf-8", errors="replace").read()
        secs = round(time.time() - t0)
        msgs = sorted({re.sub(r"^\s*", "", l) for l in text.splitlines() if re.match(r"^\s*NativeBinding: \w+: ", l) and ("members" in l or "Microsoft publishes" in l)})
        errors = sorted({re.sub(r" \[[^\]]*\]$", "", l.strip()) for l in text.splitlines() if re.search(r"\berror [A-Z]+[A-Z0-9]*\d+:", l)})
        # NativeBinding's own warnings (NB2013 older Microsoft package, NB2014 module left out, NB2016 type removed by the
        # compile fallback, NB2017 no published checksum) and the "bundled archives bring" message
        nbwarn = sorted({re.sub(r"^.*?(warning NB\d+:)", r"\1", re.sub(r" \[[^\]]*\]$", "", l.strip())) for l in text.splitlines() if re.search(r"\bwarning NB\d+:", l)})
        brings = sorted({re.sub(r"^\s*", "", l) for l in text.splitlines() if "the bundled archives bring into the app" in l})
        reports = os.path.join(base, "reports")
        os.makedirs(reports, exist_ok=True)
        for r in glob.glob(os.path.join(work, "obj", "**", "nativebinding", "*", "report.json"), recursive=True):
            shutil.copy(r, os.path.join(reports, os.path.basename(os.path.dirname(r)) + ".report.json"))
        for r in glob.glob(os.path.join(work, "obj", "**", "nativebinding", "*", "plan.json"), recursive=True):
            shutil.copy(r, os.path.join(reports, os.path.basename(os.path.dirname(r)) + ".plan.json"))
        apk = glob.glob(os.path.join(work, "bin", "**", "*-Signed.apk"), recursive=True)
        scanned, procs = processor_services(work)
        # the SDK package the build resolved (NUGET_PACKAGES) must be this tree's (toolchain.package_problem)
        package_problem = toolchain.package_problem(os.path.join(work, "packages"), os.path.join(ROOT, ".work", "feed"))
        res = {"id": lib["id"], "roots": lib["roots"], "exitCode": p.returncode, "builds": builds, "seconds": secs, "apkBuilt": bool(apk),
               "packageProblem": package_problem,
               "archivesScanned": scanned, "annotationProcessorServices": procs,
               "messages": [m[:600] for m in msgs], "errors": [e[:600] for e in errors[:20]],
               "nativeBindingWarnings": [w[:800] for w in nbwarn], "bundledContents": [b[:1500] for b in brings]}
        json.dump(res, open(os.path.join(base, "result.json"), "w"), indent=1)
        summary[lib["id"]] = res
        print(f"{lib['id']:12s} exit {p.returncode} after {len(builds)} build(s) ({secs} s), apk {'yes' if apk else 'no'}, {len(errors)} errors" + (f": {errors[0][:200]}" if errors else ""))
        print(f"    archives scanned for annotation processor registrations: {scanned}; found: {len(procs)}" + (f" ({'; '.join(procs[:5])})" if procs else ""))
        for m in msgs:
            print("    " + m[:300])
        if not a.keep:
            shutil.rmtree(work, ignore_errors=True)
    if not only or len(summary) > 1:
        json.dump(summary, open(os.path.join(a.out, "summary.json"), "w"), indent=1)
    return 0


if __name__ == "__main__":
    sys.exit(main())
