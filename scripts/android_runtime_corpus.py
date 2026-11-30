#!/usr/bin/env python3
"""Phase 3: run-time proof of the declared path on real corpus libraries, on the approved read-only emulator.

usage: android_runtime_corpus.py [--only Mixpanel,OkHttp,...] [--out .work/android/runtime] [--build-only]

For each library: a .NET MAUI Android app (the corpus app of scripts/android_corpus.py: NativeBinding.Build as an MSBuild
SDK from .work/feed, one NativeBindingMavenDependency per root, nothing else) plus our checks
(tests/declared/CorpusRuntime/Common.cs and <Id>.cs), started from MainApplication.OnCreate. Then all APKs are run by
scripts/run_android_apps.py (read-only instance on port 5580, app ids dev.nbexp.corpus.*, uninstalled after the run,
instance killed at the end).

Approved by the owner on 2026-11-27 (CLAUDE.md, Third-party code, "Two further decisions"): made-up keys only, no
accounts, nothing granted in permission dialogs, no network calls of our own; the SDKs contact their vendors by
themselves. Build trees are deleted after the run unless --keep.
"""
import argparse, glob, json, os, shutil, subprocess, sys, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import android_corpus as ac  # noqa: E402

CHECKS = os.path.join(ROOT, "tests", "declared", "CorpusRuntime")
DEFAULT = ["Mixpanel", "OkHttp", "Firebase", "Coil", "Facebook", "RcAmp", "RcAmpR8"]

# Plain (non-MAUI) .NET for Android apps that declare several corpus libraries together (the coordinator's TwoLibs app of
# 2026-11-28, made permanent): one NativeBindingMavenDependency per root, checks in CorpusRuntime/<checks>.cs. The R8
# variant is built in Release with AndroidLinkTool=r8: the members the synthetic facade calls by name must survive R8
# through the facade's consumer keep rules.
COMBOS = {
    # short ids: the binding's build path must stay under ~260 characters (measured 2026-11-28: at 272 characters csc
    # failed with exit code 1 and printed no diagnostic, so the compile fallback had nothing to work on)
    "RcAmp": {"libs": ["RevenueCat", "Amplitude"], "checks": "RevenueCatAmplitude.cs", "release": False},
    "RcAmpR8": {"libs": ["RevenueCat", "Amplitude"], "checks": "RevenueCatAmplitude.cs", "release": True},
}

# The checks take the Application, not the activity, so they start once per process even if the system recreates the
# activity. (On 2026-11-28/29 the read-only emulator relaunched activities right after boot, when its resource overlays
# changed, and the checks ran twice at once; scripts/run_android_apps.py now waits for the emulator to settle and fails a
# second DONE line.)
PLAIN_MAIN_CS = """using Android.App;
namespace CorpusApp;
[Activity(Label = "NbExp", MainLauncher = true)]
public class MainActivity : Activity {
    static int started;
    protected override void OnCreate(Android.OS.Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (System.Threading.Interlocked.Exchange(ref started, 1) == 0) NbExpCorpus.Checks.Start(Application!);
    }
}
"""


def write_plain_app(d, cid, combo, libs, work):
    """A plain .NET for Android app (no MAUI) with the roots of several corpus libraries, laid out like android_corpus.write_app."""
    first = dict(libs[combo["libs"][0]], id=cid, roots=[r for l in combo["libs"] for r in libs[l]["roots"]])
    ac.write_app(d, first, work)
    os.remove(os.path.join(d, "App.cs"))
    shutil.rmtree(os.path.join(d, "Platforms"))
    proj = os.path.join(d, "CorpusApp.csproj")
    text = open(proj).read()
    text = text.replace("    <UseMaui>true</UseMaui>\n    <SingleProject>true</SingleProject>\n", "    <ImplicitUsings>enable</ImplicitUsings>\n")
    text = text.replace('    <PackageReference Include="Microsoft.Maui.Controls" Version="$(MauiVersion)" />\n', "")
    if combo["release"]:
        text = text.replace("<OutputType>Exe</OutputType>", "<OutputType>Exe</OutputType>\n    <Configuration Condition=\"'$(Configuration)' == ''\">Release</Configuration>\n    <AndroidLinkTool>r8</AndroidLinkTool>\n    <!-- R8 is what is tested, not AOT: ReadyToRun off (.NET 11 CoreCLR; RunAOTCompilation is Mono's, refused with XA1044) -->\n    <PublishReadyToRun>false</PublishReadyToRun>\n    <AndroidEnableProfiledAot>false</AndroidEnableProfiledAot>")
    open(proj, "w").write(text)
    open(os.path.join(d, "MainActivity.cs"), "w").write(PLAIN_MAIN_CS)

MAIN_CS = """using Android.App; using Android.Runtime;
namespace CorpusApp;
[Application]
public class MainApplication : Microsoft.Maui.MauiApplication {
    public MainApplication(System.IntPtr h, JniHandleOwnership o) : base(h, o) { }
    protected override Microsoft.Maui.Hosting.MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    public override void OnCreate() { base.OnCreate(); NbExpCorpus.Checks.Start(this); }
}
[Activity(MainLauncher = true, Theme = "@style/Maui.SplashTheme")]
public class MainActivity : Microsoft.Maui.MauiAppCompatActivity { }
"""


def libraries():
    libs = {}
    for f in ("corpus-android.json", "corpus-extra.json"):
        p = os.path.join(ROOT, "reference", "measurement", "tools", f)
        if os.path.exists(p):
            d = json.load(open(p))
            for lib in (d["android"]["libraries"] if "android" in d else d["libraries"]):
                libs[lib["id"]] = lib
    return libs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--only")
    ap.add_argument("--out", default=os.path.join(ROOT, ".work", "android", "runtime"))
    ap.add_argument("--build-only", action="store_true")
    ap.add_argument("--keep", action="store_true")
    a = ap.parse_args()
    a.out = os.path.abspath(a.out)
    ids = a.only.split(",") if a.only else DEFAULT
    libs = libraries()
    builds, apks = {}, []
    for lid in ids:
        base = os.path.join(a.out, lid)
        shutil.rmtree(base, ignore_errors=True)
        app, work = os.path.join(base, "app"), os.path.join(base, "work")
        combo = COMBOS.get(lid)
        if combo:
            write_plain_app(app, lid, combo, libs, work)
            checks = ["Common.cs", combo["checks"]]
        else:
            ac.write_app(app, libs[lid], work)
            open(os.path.join(app, "Platforms", "Android", "MainApplication.cs"), "w").write(MAIN_CS)
            checks = ["Common.cs", lid + ".cs"]
        # installed with plain adb: the assemblies go into the APK (no fast deployment)
        proj = os.path.join(app, "CorpusApp.csproj")
        text = open(proj).read().replace("<OutputType>Exe</OutputType>", "<OutputType>Exe</OutputType>\n    <EmbedAssembliesIntoApk>true</EmbedAssembliesIntoApk>")
        open(proj, "w").write(text)
        for f in checks:
            shutil.copy(os.path.join(CHECKS, f), os.path.join(app, f))
        log = os.path.join(base, "build.log")
        t0 = time.time()
        with open(log, "w") as fh:
            p = subprocess.run([ac.DOTNET, "build", os.path.join(app, "CorpusApp.csproj"), "-nologo", "-v:n", "-clp:NoSummary"] + (["-c", "Release"] if combo and combo["release"] else []),
                               cwd=app, env=dict(ac.ENV, NUGET_PACKAGES=os.path.join(work, "packages")), stdout=fh, stderr=subprocess.STDOUT)
        text = open(log, encoding="utf-8", errors="replace").read()
        if p.returncode != 0 and "error NB2009" in text:
            # NB2009: the first build restored packages with MSBuild build files; the second build imports them
            with open(log, "a") as fh:
                fh.write("\n==== second build (NB2009) ====\n")
                fh.flush()
                p = subprocess.run([ac.DOTNET, "build", os.path.join(app, "CorpusApp.csproj"), "-nologo", "-v:n", "-clp:NoSummary"] + (["-c", "Release"] if combo and combo["release"] else []),
                                   cwd=app, env=dict(ac.ENV, NUGET_PACKAGES=os.path.join(work, "packages")), stdout=fh, stderr=subprocess.STDOUT)
            text = open(log, encoding="utf-8", errors="replace").read().split("==== second build (NB2009) ====")[-1]
        errors = sorted({l.strip()[:400] for l in text.splitlines() if " error " in l and ("error CS" in l or "error XA" in l or "error NB" in l or "error JAVA" in l)})
        apk = sorted(glob.glob(os.path.join(work, "bin", "**", "*-Signed.apk"), recursive=True))
        builds[lid] = {"exitCode": p.returncode, "seconds": round(time.time() - t0), "apk": bool(apk), "errors": errors[:20],
                       "packageProblem": ac.toolchain.package_problem(os.path.join(work, "packages"), os.path.join(ac.ROOT, ".work", "feed"))}
        if combo and combo["release"]:
            # evidence for R8: the link tool ran, and the facade's keep rules reached it from the binding's sidecar .aar
            keep = sorted(os.path.relpath(f, work) for f in glob.glob(os.path.join(work, "obj", "**", "*"), recursive=True)
                          if os.path.isfile(f) and os.path.basename(f) in ("proguard.txt",) and any(h in open(f, errors="replace").read() for h in ("members called by name from the synthetic facade", "Kotlin default-argument helpers called by name")))
            # the keep rules of the Kotlin default-argument helpers the shortened-form overloads call by name (same file)
            dkeep = sorted({l.strip() for f in keep for l in open(os.path.join(work, f), errors="replace") if l.startswith("-keepclassmembers") and ("$default(" in l or "DefaultConstructorMarker)" in l)})
            builds[lid]["r8"] = {"r8Ran": " r8.jar" in text or "com.android.tools.r8.R8" in text or "R8 " in text, "facadeKeepRulesFiles": keep,
                                 "defaultArgumentKeepRules": len(dkeep)}
        print(f"{lid:12s} build exit {p.returncode} ({builds[lid]['seconds']} s), apk {'yes' if apk else 'no'}" + (f": {errors[0]}" if errors else ""), flush=True)
        if apk:
            apks.append((f"dev.nbexp.corpus.{lid.lower()}", apk[0]))
    result = {"builds": builds}
    code = 0 if all(b["apk"] for b in builds.values()) else 1
    if apks and not a.build_only:
        # one emulator session per app: the read-only instance's data partition does not hold several of these APKs
        # (measured: the fifth install failed with INSTALL_FAILED_INSUFFICIENT_STORAGE although each app is uninstalled)
        result["run"] = {"apps": {}, "sessions": []}
        for i, p in apks:
            rj = os.path.join(a.out, f"emulator-{i}.json")
            r = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_android_apps.py"), "--out", rj, f"{i}={p}"])
            one = json.load(open(rj)) if os.path.exists(rj) else {"notRun": "runner produced no result"}
            result["run"]["apps"].update(one.get("apps") or {})
            result["run"]["sessions"].append({k: v for k, v in one.items() if k != "apps"})
            for k in ("serial", "avd", "emulator", "device", "notRun"):
                if k in one:
                    result["run"][k] = one[k]
            result["run"]["afterKill"] = one.get("afterKill")
            result["run"]["emulatorProcessesLeft"] = one.get("emulatorProcessesLeft")
            code = max(code, r.returncode)
    json.dump(result, open(os.path.join(a.out, "result.json"), "w"), indent=1)
    if not a.keep:
        for lid in ids:
            shutil.rmtree(os.path.join(a.out, lid, "work"), ignore_errors=True)
    return code


if __name__ == "__main__":
    sys.exit(main())
