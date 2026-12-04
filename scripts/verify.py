#!/usr/bin/env python3
"""End-to-end verification of the NativeBinding v2 generator. Called by scripts/verify.sh.

Steps (one library at a time, from a clean .work/):
  1. build the tool, run the unit tests (xUnit)
  2. P0: generate the toy library (reference/toy/ToyLib), build the generated binding, run tests/apps/ToyApp
     (and the Rules fixture, tests/fixtures/RulesPkg, with tests/apps/RulesApp)
  3. P1: generate every library of reference/measurement/tools/corpus.json; record wrapper/binding compile and counts
     (plus the Objective-C fixtures tests/fixtures/ObjcPkg and tests/fixtures/BinPkg, run by tests/apps/ObjcApp)
  3b. with --sdks: the four binary / Objective-C SDKs of reference/measurement/tools/corpus-binary.json and the vendor SDKs
     of reference/measurement/tools/corpus-extra.json (Google Sign-In, Facebook, Mapbox, Intercom; ML Kit is not measured),
     compile and link only here, one at a time with a disk guard; their run-time apps are scripts/verify_vendor.py
  4. P2: runtime apps on the simulator for the libraries in APPS (generated code only)
  5. P4: pack NativeBinding.Build into .work/feed and build/run the apps in tests/declared that only declare packages
     (cache hit/miss evidence, design-time builds, local package, concurrency, errors, device, MAUI)
  5b. P5: declared packages that share a dependency (tests/fixtures/SharedDeps, tests/declared/SharedDepsApp): grouping into
     one framework, run time, warm build, design-time build, NB1006 for an embedded duplicate class, no group without overlap
     (runs with P4, or alone with --only shareddeps)
  6. entry points: scripts/check_entry_points.py against verification/entry-points.json
  7. A (Android): our own two-module Maven repository (tests/fixtures/MavenRepo, javac) declared with
     NativeBindingMavenDependency in tests/declared/AndroidDeclaredApp, MauiAndroidDeclaredApp and BothPlatforms (cache
     miss/hit, design-time lookup, invalid declaration); both apps run on the approved read-only emulator
     (scripts/run_android_apps.py; "not run" when it cannot start, never another emulator)
  7b. with --android-corpus: the 16 libraries of reference/measurement/tools/corpus-android.json, each declared in a .NET MAUI
     Android app, compile and link only (scripts/android_corpus.py), and their entry points
     (scripts/check_android_entry_points.py); then the corpus extension of reference/measurement/tools/corpus-extra.json
     (its "android" section) the same way; every downloaded or restored archive is scanned for annotation processor
     registrations
  7c. with --android-runtime: corpus libraries at run time on the read-only emulator with made-up keys
     (scripts/android_runtime_corpus.py; approved 2026-11-27)
Writes verification/summary.json and verification/summary.md. Exit code 1 if the unit tests, P0, P4 or A fail.
"""
import argparse, datetime, json, os, platform, re, shutil, subprocess, sys, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WORK = os.path.join(ROOT, ".work")
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import toolchain  # noqa: E402  (dotnet, Xcode and the simulator from the environment; scripts/toolchain.py)
from toolchain import DOTNET, UDID, NET, IOS_TFM, ANDROID_TFM  # noqa: E402
ENV = dict(toolchain.ENV,
           # every NuGet restore of the run (test projects, nested generated projects) goes under .work, never into ~/.nuget
           NUGET_PACKAGES=os.path.join(WORK, "nuget-packages"))
TOOL = os.path.join(WORK, "build", "NativeBinding.Tool", "bin", "Debug", NET, "nbtool.dll")
RUN_T0 = time.time()        # files under .work/ older than this were left by an earlier run (--only keeps .work/)

# runtime apps: library id -> (app project, bundle id, timeout seconds)
APPS = {
    "ToyLib": ("ToyApp", "dev.nbexp.toyapp.generated", 120),
    "Mantis": ("MantisApp", "dev.nbexp.mantisapp.generated", 150),
    "Mixpanel": ("MixpanelApp", "dev.nbexp.mixpanelapp.generated", 120),
    "Stripe": ("StripeApp", "dev.nbexp.stripeapp.generated", 120),
    "Rules": ("RulesApp", "dev.nbexp.rulesapp.generated", 150),
    "FloatingPanel": ("FloatingPanelApp", "dev.nbexp.floatingpanelapp.generated", 150),
    "Auth0": ("Auth0App", "dev.nbexp.auth0app.generated", 120),
    "KeychainAccess": ("KeychainApp", "dev.nbexp.keychainapp.generated", 120),
    "WhatsNewKit": ("WhatsNewApp", "dev.nbexp.whatsnewapp.generated", 150),
    # ObjcApp uses the ObjcKit and the BinKit bindings: it runs once BinKit (generated after ObjcKit) is there
    "BinKit": ("ObjcApp", "dev.nbexp.objcapp.generated", 150),
}


def say(msg):
    print(f"[verify {datetime.datetime.now():%H:%M:%S}] {msg}", flush=True)


def run(cmd, log=None, cwd=ROOT, timeout=None):
    t0 = time.time()
    try:
        p = subprocess.run(cmd, cwd=cwd, env=ENV, capture_output=True, text=True, timeout=timeout)
        out, code = p.stdout + p.stderr, p.returncode
    except subprocess.TimeoutExpired as e:
        out, code = (e.stdout or "") + (e.stderr or "") if isinstance(e.stdout, str) else "", -1
        out += f"\n[verify] TIMEOUT after {timeout}s"
    if log:
        os.makedirs(os.path.dirname(log), exist_ok=True)
        open(log, "w").write("$ " + " ".join(cmd) + "\n\n" + out)
    return code, out, round(time.time() - t0, 1)


def load_corpus():
    return json.load(open(os.path.join(ROOT, "reference", "measurement", "tools", "corpus.json")))


def simulator(action):
    if action == "boot":
        subprocess.run(["xcrun", "simctl", "boot", UDID], capture_output=True)
        subprocess.run(["xcrun", "simctl", "bootstatus", UDID, "-b"], capture_output=True)
    else:
        subprocess.run(["xcrun", "simctl", "shutdown", UDID], capture_output=True)


def unit_tests():
    say("unit tests")
    trx_dir = os.path.join(WORK, "verify", "tests")
    code, out, secs = run([DOTNET, "test", "tests/NativeBinding.Tool.Tests", "-nologo", "-v:q",
                           "--logger", "trx;LogFileName=unit.trx", "--results-directory", trx_dir],
                          log=os.path.join(WORK, "verify", "unit-tests.log"), timeout=1800)
    passed = failed = 0
    for line in out.splitlines():
        m = re.search(r"Failed:\s+(\d+), Passed:\s+(\d+)", line)
        if m:
            failed, passed = int(m.group(1)), int(m.group(2))
    ok = code == 0 and failed == 0 and passed > 0
    say(f"unit tests: {'PASS' if ok else 'FAIL'} passed={passed} failed={failed}")
    return {"ok": ok, "passed": passed, "failed": failed, "seconds": secs}


def generate(lib):
    lid = lib["id"]
    base = os.path.join(WORK, "libs", lid)
    out, work = os.path.join(base, "out"), os.path.join(base, "work")
    cmd = [DOTNET, TOOL, "generate", "--id", lid, "--products", ",".join(lib["products"]), "--out", out, "--work", work]
    if lib.get("prebuild"):
        # BinPkg: binary targets built from our own Objective-C sources into a package under .work/fixtures
        say(f"{lid}: building the fixture's binaries")
        code, _, _ = run([sys.executable, os.path.join(ROOT, lib["prebuild"]), os.path.join(ROOT, lib["path"])],
                         log=os.path.join(base, "prebuild.log"), timeout=1800)
        if code != 0:
            say(f"{lid}: fixture binaries FAILED (log {os.path.relpath(os.path.join(base, 'prebuild.log'), ROOT)})")
    if lib.get("slice"):
        cmd += ["--slice", lib["slice"]]
    if "path" in lib:
        cmd += ["--path", os.path.join(ROOT, lib["path"])]
    else:
        cmd += ["--url", lib["url"], "--version", lib["version"]]
    say(f"{lid}: generating ({lib.get('version', 'local')})")
    code, log, secs = run(cmd, log=os.path.join(base, "nbtool.log"), timeout=3 * 3600)
    for line in log.splitlines():
        if line.startswith("[nbtool]") and ("dropped" in line or "FAILED" in line):
            say("  " + line[9:])
    if os.path.isdir(work):
        shutil.rmtree(work, ignore_errors=True)   # DerivedData and checkouts: free the disk before the next library
    rep_path = os.path.join(out, "report.json")
    rep = json.load(open(rep_path)) if os.path.exists(rep_path) else {}
    entry = {
        "id": lid, "kind": lib.get("kind", "toy"), "version": lib.get("version"), "products": lib["products"],
        "modules": rep.get("modules"),
        "libraryBuild": rep.get("libraryBuild"),
        "wrapperCompiles": rep.get("wrapperCompiles"),
        "bindingCompiles": rep.get("bindingCompiles"),
        "stage": rep.get("stage"),
        "failure": rep.get("failure"),
        "errors": (rep.get("errors") or [])[:5],
        "members": rep.get("members"),
        "types": rep.get("types"),
        "swiftFallbackIterations": rep.get("swiftFallbackIterations"),
        "csFallbackIterations": rep.get("csFallbackIterations"),
        "topSkipReasons": dict(list((rep.get("skipReasons") or {}).items())[:8]),
        "dropErrors": rep.get("dropErrors"),
        "toolExitCode": code,
        "seconds": secs,
        "moduleKinds": rep.get("moduleKinds"),
        "csFallbackIterations": rep.get("csFallbackIterations"),
        "carriedResources": rep.get("carriedResources"),
        "extraFrameworks": rep.get("extraFrameworks"),
        "report": os.path.relpath(rep_path, ROOT) if rep else None,
        "pathLeaks": path_leaks(out, lid),
    }
    m = entry["members"] or {}
    say(f"{lid}: library={entry['libraryBuild']} wrapper={entry['wrapperCompiles']} binding={entry['bindingCompiles']} "
        f"members total={m.get('total')} emitted={m.get('emitted')} skipped={m.get('skippedByRule')} "
        f"dropped={m.get('droppedByFallback')} ({secs}s)" + (f" FAILURE: {entry['failure']}" if entry["failure"] else ""))
    return entry


def path_leaks(out, lid):
    """The wrapper framework binaries (built here, not vendor binaries) must not carry the user name or this checkout's
    path (review B2: work directories, #file strings, debug map)."""
    user = toolchain.leak_user().encode()
    roots = {ROOT.encode(), os.path.realpath(ROOT).encode()}
    leaks = []
    for dp, _, fs in os.walk(out):
        for f in fs:
            if f == "NB" + lid and dp.endswith(f"NB{lid}.framework"):
                data = open(os.path.join(dp, f), "rb").read()
                if user in data or any(r in data for r in roots):
                    leaks.append(os.path.relpath(os.path.join(dp, f), ROOT))
    return leaks


def runtime(lid, booted):
    app, bundle, timeout = APPS[lid]
    proj = os.path.join(ROOT, "tests", "apps", app, app + ".csproj")
    say(f"{lid}: building runtime app {app}")
    code, out, secs = run([DOTNET, "build", proj, "-nologo", "-v:q"], log=os.path.join(WORK, "libs", lid, "app-build.log"), timeout=1800)
    app_path = os.path.join(WORK, "build", app, "bin", "Debug", IOS_TFM, "iossimulator-arm64", app + ".app")
    if code != 0 or not os.path.isdir(app_path):
        errs = [l.strip() for l in out.splitlines() if " error " in l][:5]
        say(f"{lid}: app build FAILED")
        return {"app": app, "passed": False, "reason": "app build failed", "errors": errs, "checks": [], "lines": []}
    if not booted[0]:
        say("booting simulator " + UDID)
        simulator("boot")
        booted[0] = True
    say(f"{lid}: running {app} on the simulator")
    result = os.path.join(WORK, "libs", lid, "runtime.json")
    shot = os.path.join(WORK, "libs", lid, "screen.png")
    code, out, secs = run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, app_path, bundle, result, str(timeout), shot],
                          log=os.path.join(WORK, "libs", lid, "runtime.log"), timeout=timeout + 120)
    for line in out.splitlines():
        print("    " + line.strip(), flush=True)
    res = json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "checks": [], "lines": []}
    res["app"] = app
    res["bundleRuntime"] = bundle_runtime(app_path)
    if os.path.exists(shot):
        res["screenshot"] = os.path.relpath(shot, ROOT)
    # each app's build output is ~340 MB: keep the disk for the next library (the run ran out of space with ten apps)
    shutil.rmtree(os.path.join(WORK, "build", app), ignore_errors=True)
    return res


# P3 (--coreclr, name kept for the command line): the second runtime configuration. Until 2026-11-28 the main run was
# Mono (the .NET 10 iOS default) and P3 proved CoreCLR with a throwaway .NET 11 preview SDK. On .NET 11 CoreCLR is the
# iOS default, so every app of the main run is the CoreCLR proof (P0 requires the toy app bundle to carry libcoreclr and
# the app to report mono=False). Mono cannot be the other runtime: the .NET 11 SDK refuses UseMonoRuntime=true for iOS
# (NETSDK1242, measured 2026-11-28). The remaining runtime of net11.0-ios is NativeAOT, and it is what an App Store
# Release build of a trimmed app uses when PublishAot is set: P3 builds tests/apps/ToyApp in Release with PublishAot=true
# (_IsPublishing=true makes `dotnet build` use NativeAOT for the simulator, as `dotnet publish` does for a device) and
# runs it. The bundle must carry no managed assembly and no libcoreclr, otherwise P3 fails (NativeAOT was not used).
def nativeaot_toy(booted):
    """P3: the generated toy binding + tests/apps/ToyApp compiled with NativeAOT (Release, PublishAot=true)."""
    gen = os.path.join(WORK, "libs", "ToyLib", "out")
    if not os.path.isdir(os.path.join(gen, "binding")):
        return {"passed": False, "reason": "not run: toy binding missing", "checks": [], "lines": [], "skipped": True}
    d = os.path.join(WORK, "p3")
    shutil.rmtree(d, ignore_errors=True)
    os.makedirs(d)
    shutil.rmtree(os.path.join(WORK, "build", "ToyApp"), ignore_errors=True)
    say("P3: building the toy app with NativeAOT (Release, PublishAot=true)")
    code, out, secs = run([DOTNET, "build", os.path.join(ROOT, "tests", "apps", "ToyApp", "ToyApp.csproj"), "-nologo", "-v:q", "-c", "Release",
                           "-p:PublishAot=true", "-p:_IsPublishing=true", "-p:ApplicationId=dev.nbexp.toyapp.nativeaot"],
                          log=os.path.join(d, "build.log"), timeout=3600)
    app = toolchain.ios_app(os.path.join(WORK, "build", "ToyApp"), "ToyApp", config="Release")
    if code != 0 or not os.path.isdir(app):
        errs = [l.strip() for l in out.splitlines() if " error " in l][:5]
        return {"passed": False, "reason": "NativeAOT app build failed", "errors": errs, "checks": [], "lines": []}
    kind = bundle_runtime(app)
    if not booted[0]:
        simulator("boot")
        booted[0] = True
    result = os.path.join(d, "runtime.json")
    code, out, secs = run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, app, "dev.nbexp.toyapp.nativeaot", result, "150"],
                          log=os.path.join(d, "runtime.log"), timeout=400)
    for line in out.splitlines():
        print("    " + line.strip(), flush=True)
    res = json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "checks": [], "lines": []}
    res["app"] = f"ToyApp ({IOS_TFM}, Release, PublishAot=true)"
    res["bundleRuntime"] = kind
    res["runtimeLine"] = runtime_line(res)
    if res.get("passed") and kind != "nativeaot":
        res["passed"] = False
        res["reason"] = f"the app bundle is not a NativeAOT build: {kind}"
    shutil.rmtree(os.path.join(WORK, "build", "ToyApp"), ignore_errors=True)
    return res


def bundle_runtime(app):
    """'coreclr' (libcoreclr.dylib in the bundle), 'mono' (libmonosgen), 'nativeaot' (no managed assembly, no runtime
    library), or what was found."""
    names = os.listdir(app) + (os.listdir(os.path.join(app, "Frameworks")) if os.path.isdir(os.path.join(app, "Frameworks")) else [])
    if any(n.startswith("libcoreclr") for n in names):
        return "coreclr"
    if any(n.startswith("libmonosgen") for n in names):
        return "mono"
    dlls = [n for n in names if n.endswith(".dll")]
    return "nativeaot" if not dlls else f"unknown ({len(dlls)} assemblies, no runtime library)"


def app_frameworks(app):
    """Frameworks/ of an app bundle without <App>.r2r.framework: the ReadyToRun image of the app's own assemblies that
    the .NET 11 iOS SDK adds under CoreCLR (its name is the app's; no binding produces it). Any other framework stays
    in the list, so the checks still require exactly the binding frameworks they name."""
    d = os.path.join(app, "Frameworks")
    own = os.path.splitext(os.path.basename(app))[0] + ".r2r.framework"
    return sorted(n for n in os.listdir(d) if n != own) if os.path.isdir(d) else []


def runtime_line(res):
    """The 'runtime=... mono=...' line a test app printed (Check.Runtime), or ''."""
    for l in res.get("lines") or []:
        if l.startswith("runtime="):
            return l
    return ""


def entry_points(partial):
    """The acceptance list (verification/entry-points.json) checked against the reports in .work/libs."""
    out = os.path.join(ROOT, "verification", "entry-points-result.json")
    code, text, _ = run([sys.executable, "-I", os.path.join(ROOT, "scripts", "check_entry_points.py"), "--json", out,
                         "--baseline", os.path.join(ROOT, "verification", "entry-points-baseline.json")],
                        log=os.path.join(WORK, "verify", "entry-points.log"))
    for line in text.splitlines():
        if line.startswith("entry points:") or line.startswith("baseline:") or "REGRESSION" in line:
            say(line.strip())
    if not os.path.exists(out):
        return None
    r = json.load(open(out))
    r["partialRun"] = partial
    r["gateExitCode"] = code
    return r


# ---------------------------------------------------------------------------------------------------------------
# P4: the product step. Apps that only *declare* Swift packages (tests/declared, NativeBindingSwiftPackage items) and
# reference the NativeBinding.Build package from a local folder feed. Evidence for the cache comes from the build log
# (-v:n): nbtool prints "NativeBinding: start <process>" for every process it starts (ProcessRunner is the only place
# that starts processes), "cache hit" / "cache miss".

DECL = os.path.join(WORK, "declared")
DLOGS = os.path.join(DECL, "logs")
NBCACHE = os.path.join(WORK, "nbcache")
FEED = os.path.join(WORK, "feed")
DECL_SRC = os.path.join(ROOT, "tests", "declared")
# UIKit scene lifecycle (iOS 27 SDK, MT7199): every iOS app the steps write gets the scene delegate and manifest of tests/apps
SCENE_ITEMS = ('<Compile Include="%s" />\n    <PartialAppManifest Include="%s" />'
               % (os.path.join(ROOT, "tests", "apps", "Scene.cs"), os.path.join(ROOT, "tests", "apps", "Scene.plist")))
MINI_PROBE = "\npublic final class CacheProbe {\n    public init() {}\n    public func value() -> Int { 42 }\n}\n"


def project_obj(proj):
    """BaseIntermediateOutputPath of a test project (tests/declared/Directory.Build.props: .work/declared/<name>/obj)."""
    return os.path.join(DECL, os.path.splitext(os.path.basename(proj))[0], "obj")


# The package under test (scripts/toolchain.py, "the NativeBinding.Build package under test"): after every pack the feed's
# package is extracted into both packages folders the builds read (PackageReference: .work/declared/packages; MSBuild SDK:
# NUGET_PACKAGES = .work/nuget-packages); after every build the package the build used is compared with the feed's; the
# last step of every phase fails when a build used another one.
PACKAGE_DIRS = [os.path.join(DECL, "packages"), os.path.join(WORK, "nuget-packages")]
PACKAGE_PROBLEMS = []


def tree_package():
    why = toolchain.install_tree_package(WORK, FEED, PACKAGE_DIRS)
    if why:
        PACKAGE_PROBLEMS.append("after the pack: " + why)
        say("package under test: " + why)


def note_package(proj):
    """After a build of proj: what says that it did not use this tree's NativeBinding.Build, if anything."""
    for why in [toolchain.package_problem(d, FEED) for d in PACKAGE_DIRS] + \
               [toolchain.resolved_package_problem(os.path.join(project_obj(proj), "project.assets.json"), WORK)]:
        if why and why not in PACKAGE_PROBLEMS:
            PACKAGE_PROBLEMS.append(why)
            say("package under test: " + why)


def package_step(step):
    step("every build of this phase used this tree's NativeBinding.Build (extracted under .work/, file for file the package in .work/feed)",
         not PACKAGE_PROBLEMS, problems=list(PACKAGE_PROBLEMS))
    PACKAGE_PROBLEMS.clear()


def run_record_snapshot(obj):
    """runs.jsonl files under an obj directory -> number of lines (nbtool resolve appends one JSON line per run)."""
    snap = {}
    for dp, _, fs in os.walk(obj):
        if "runs.jsonl" in fs:
            snap[os.path.join(dp, "runs.jsonl")] = len(open(os.path.join(dp, "runs.jsonl")).read().splitlines())
    return snap


def runs_since(obj, before):
    """The run records written since the snapshot: one per run of NativeBindingResolve, whatever the console layout."""
    runs = []
    for p, n in sorted(run_record_snapshot(obj).items()):
        lines = open(p).read().splitlines()[before.get(p, 0):]
        runs += [json.loads(l) for l in lines if l.strip()]
    return runs


def compiled_stamps(obj, name):
    """mtimes of the project's intermediate assembly (obj/<config>/<tfm>[/<rid>]/<name>.dll), to tell whether CoreCompile wrote it."""
    st = {}
    for dp, _, fs in os.walk(obj):
        if name + ".dll" in fs and os.sep + "ref" not in dp[len(obj):] and "refint" not in dp:
            st[os.path.join(dp, name + ".dll")] = os.stat(os.path.join(dp, name + ".dll")).st_mtime_ns
    return st


def with_runs(ev, runs, compiled=None):
    """Counts from the run records instead of the text log (review D; MSBuild prefixes and repeats lines under -m)."""
    ev.update({
        "resolveRuns": [{k: r.get(k) for k in ("tfm", "rid", "configuration", "lookupOnly")} for r in runs],
        "processStarts": [p for r in runs for p in r.get("processes", [])],
        "misses": sum(r.get("misses", 0) for r in runs),
        "hits": sum(r.get("hits", 0) + r.get("groupHits", 0) for r in runs),
        "groupGenerations": sum(r.get("groupGenerations", 0) for r in runs),
        "resolutions": sum(r.get("resolutions", 0) for r in runs),
        "waited": sum(r.get("waits", 0) for r in runs),
        "runErrors": sorted({e for r in runs for e in r.get("errors", [])}),
    })
    if compiled is not None:
        ev["coreCompileRan"] = compiled
    return ev


def nb_evidence(text):
    lines = text.splitlines()
    m = re.search(r"(\d+) Error\(s\)", text)
    return {
        "processStarts": [l.strip()[len("NativeBinding: start "):][:120] for l in lines if "NativeBinding: start " in l],
        "misses": sum("cache miss" in l for l in lines if "NativeBinding:" in l),
        "hits": sum("cache hit" in l for l in lines if "NativeBinding:" in l),
        "waited": sum("waiting for another build" in l for l in lines),
        "xcodebuildMentions": sum("xcodebuild" in l for l in lines),
        "nbErrors": sorted({re.sub(r"^.*?(error NB\d+:)", r"\1", l.strip())[:1500] for l in lines if re.search(r"error NB\d+:", l)}),
        "errorCount": int(m.group(1)) if m else None,
        "coreCompileRan": any(l.strip() == "CoreCompile:" for l in lines),
        "messages": [l.strip()[:300] for l in lines if re.match(r"\s*NativeBinding: \w+: \d+ of \d+ members bound", l)][:4],
    }


def dbuild(proj, log_name, extra=(), target=None):
    cmd = [DOTNET, "build" if target is None else "msbuild", proj, "-nologo", "-v:n"] + list(extra)
    obj = project_obj(proj)
    name = os.path.splitext(os.path.basename(proj))[0]
    before, stamps = run_record_snapshot(obj), compiled_stamps(obj, name)
    code, out, secs = run(cmd, log=os.path.join(DLOGS, log_name + ".log"), timeout=3600)
    note_package(proj)
    after = compiled_stamps(obj, name)
    ev = with_runs(nb_evidence(out), runs_since(obj, before), compiled=any(stamps.get(k) != v for k, v in after.items()))
    ev.update({"exitCode": code, "seconds": secs, "log": os.path.relpath(os.path.join(DLOGS, log_name + ".log"), ROOT)})
    return ev, out


def cache_entries():
    v1 = os.path.join(NBCACHE, "v1")
    if not os.path.isdir(v1):
        return {}
    return {d: os.stat(os.path.join(v1, d, "key.txt")).st_mtime_ns for d in sorted(os.listdir(v1))
            if os.path.exists(os.path.join(v1, d, "key.txt"))}


def cache_tmp():
    t = os.path.join(NBCACHE, "v1", "tmp")
    return sorted(os.listdir(t)) if os.path.isdir(t) else []


def write_fixture():
    """Local-path fixture apps under .work/declared/fixture (MiniPkg copy, apps A/B, broken package, bad declaration)."""
    fx = os.path.join(DECL, "fixture")
    shutil.rmtree(fx, ignore_errors=True)
    os.makedirs(fx)
    shutil.copytree(os.path.join(ROOT, "tests", "fixtures", "MiniPkg"), os.path.join(fx, "MiniPkg"))
    shutil.copytree(os.path.join(ROOT, "tests", "fixtures", "MiniPkg"), os.path.join(fx, "BrokenPkg"))
    with open(os.path.join(fx, "BrokenPkg", "Sources", "Mini", "Mini.swift"), "a") as f:
        f.write("\npublic func broken( {\n")
    open(os.path.join(fx, "Directory.Build.props"), "w").write(
        '<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    cfg = open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED)
    open(os.path.join(fx, "nuget.config"), "w").write(cfg)
    main = ('using Foundation;\nusing UIKit;\n\nUIApplication.Main(args, null, typeof(AppDelegate));\n\n[Register("AppDelegate")]\n'
            'public class AppDelegate : UIApplicationDelegate, ISceneApp\n{\n    public override UIWindow? Window { get; set; }\n\n'
            '    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;\n\n'
            '    public void SceneConnected(UIWindowScene scene)\n'
            '    {\n        Console.WriteLine(new MiniBinding.Engine().Shade);\n    }\n}\n')
    for app, decl in (("FixtureApp", '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" />'),
                      ("FixtureAppB", '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" />'),
                      ("BrokenApp", '<NativeBindingSwiftPackage Include="../BrokenPkg" Products="Mini" Id="Mini" />'),
                      ("BadDeclApp", '<NativeBindingSwiftPackage Include="https://github.com/guoyingtao/Mantis" Version="3.1" Products="Mantis" />')):
        d = os.path.join(fx, app)
        os.makedirs(d)
        open(os.path.join(d, app + ".csproj"), "w").write(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-ios</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ImplicitUsings>true</ImplicitUsings>
    <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.{app.lower()}</ApplicationId>
  </PropertyGroup>
  <ItemGroup>
    {SCENE_ITEMS}
    <PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
    {decl}
  </ItemGroup>
</Project>
""")
        open(os.path.join(d, "Main.cs"), "w").write(main if app != "BadDeclApp" else main.replace("Console.WriteLine(new MiniBinding.Engine().Shade);", ""))
    return fx


def declared_step(booted, no_runtime):
    os.makedirs(DLOGS, exist_ok=True)
    res = {"ok": True, "steps": []}

    def step(name, ok, **ev):
        ev = {k: v for k, v in ev.items()}
        res["steps"].append(dict(name=name, ok=bool(ok), **ev))
        if not ok:
            res["ok"] = False
        say(f"P4 {name}: {'PASS' if ok else 'FAIL'}" + (f" ({ev['seconds']} s)" if "seconds" in ev else ""))

    # package -> local feed; fresh cache; NativeBinding.Build extracted again from the feed
    for d in (FEED, NBCACHE, os.path.join(WORK, "nbcache-empty"), os.path.join(DECL, "packages", "nativebinding.build"),
              os.path.join(WORK, "nuget-packages", "nativebinding.build")):
        shutil.rmtree(d, ignore_errors=True)
    code, out, secs = run([DOTNET, "pack", "src/NativeBinding.Build", "-nologo", "-v:q"], log=os.path.join(DLOGS, "pack.log"), timeout=1800)
    tree_package()
    nupkg = os.path.join(FEED, "NativeBinding.Build.0.1.0.nupkg")
    leaks = []
    if os.path.exists(nupkg):
        import zipfile
        z = zipfile.ZipFile(nupkg)
        res["packageFiles"] = sorted(n for n in z.namelist() if not n.startswith(("_rels", "package/", "[Content")))
        # the account name may appear only inside the repository address of <RepositoryUrl> (toolchain.publishable_leak)
        needles = [toolchain.leak_user(), USERS_DIR]
        leaks = [n for n in z.namelist() if toolchain.publishable_leak(z.read(n), needles)]
    step("pack NativeBinding.Build into .work/feed (no user name outside the repository address, no home-folder root)",
         code == 0 and os.path.exists(nupkg) and not leaks, seconds=secs, userNameInPackage=leaks)
    if code != 0:
        return res

    app = os.path.join(DECL_SRC, "DeclaredApp", "DeclaredApp.csproj")
    app_out = os.path.join(DECL, "DeclaredApp")
    shutil.rmtree(app_out, ignore_errors=True)

    ev, _ = dbuild(app, "1-cold")
    step("first build, cold cache (Mantis + KeychainAccess generated)", ev["exitCode"] == 0 and ev["misses"] == 2 and len(ev["processStarts"]) > 0, **ev)
    entries = cache_entries()
    res["cacheEntries"] = list(entries)

    def warm(name, log, extra_ok=True, **more):
        ev, _ = dbuild(app, log)
        ok = (ev["exitCode"] == 0 and ev["hits"] == 2 and ev["misses"] == 0 and not ev["processStarts"] and ev["xcodebuildMentions"] == 0
              and cache_entries() == entries and not cache_tmp() and extra_ok)
        step(name, ok, **ev, **more)
        return ev

    warm("second build, nothing changed (no process started by nbtool, no xcodebuild in the log)", "2-warm")
    shutil.rmtree(app_out, ignore_errors=True)
    warm("rebuild after deleting the app's obj/ and bin/", "3-wiped")
    main = os.path.join(DECL_SRC, "DeclaredApp", "Main.cs")
    original = open(main, "rb").read()
    try:
        open(main, "ab").write(b"// C# edit made by scripts/verify.py\n")
        ev = warm("rebuild after a C# edit (C# recompiled, binding from the cache)", "4-csharp-edit")
    finally:
        open(main, "wb").write(original)
    if not ev.get("coreCompileRan"):
        step("C# edit recompiled the app", False)

    if not no_runtime:
        app_path = os.path.join(app_out, "bin", "Debug", IOS_TFM, "iossimulator-arm64", "DeclaredApp.app")
        if not booted[0]:
            simulator("boot")
            booted[0] = True
        result = os.path.join(DLOGS, "runtime.json")
        run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, app_path, "dev.nbexp.declaredapp", result, "150",
             os.path.join(DLOGS, "screen.png")], log=os.path.join(DLOGS, "runtime.log"), timeout=400)
        rt = json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "lines": []}
        res["runtime"] = rt
        step("DeclaredApp on the simulator (crop screen + keychain round trip)", rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))

    code, out, secs = run([DOTNET, "clean", app, "-nologo", "-v:q"], log=os.path.join(DLOGS, "5-clean.log"))
    step("dotnet clean keeps the cache", code == 0 and cache_entries() == entries, seconds=secs)

    def dtb(name, log, cache_dir, expect_refs):
        extra = ["-t:ResolveAssemblyReferences", "-p:DesignTimeBuild=true", "-getItem:ReferencePath"]
        if cache_dir:
            extra.append("-p:NativeBindingCacheDir=" + cache_dir)
        snap = run_record_snapshot(project_obj(app))
        code, out, secs = run([DOTNET, "msbuild", app, "-nologo"] + extra + ["-flp:logfile=%s;verbosity=normal" % os.path.join(DLOGS, log + ".log")],
                              log=os.path.join(DLOGS, log + ".json"), timeout=600)
        text = open(os.path.join(DLOGS, log + ".log")).read() if os.path.exists(os.path.join(DLOGS, log + ".log")) else ""
        ev = with_runs(nb_evidence(text), runs_since(project_obj(app), snap))
        refs = sorted({os.path.basename(r) for r in re.findall(r'"([^"]+\.Binding\.dll)"', out)})
        ok = code == 0 and not ev["processStarts"] and not ev["nbErrors"] and refs == expect_refs and [r["lookupOnly"] for r in ev["resolveRuns"]] == [True]
        step(name, ok, seconds=secs, bindingReferences=refs, processStarts=ev["processStarts"], nbErrors=ev["nbErrors"], log=os.path.relpath(os.path.join(DLOGS, log + ".log"), ROOT))

    dtb("design-time build with a cache entry gets the references", "6-dtb-hit", None, ["KeychainAccess.Binding.dll", "Mantis.Binding.dll"])
    empty = os.path.join(WORK, "nbcache-empty")
    dtb("design-time build without a cache entry: no reference, no error, nothing generated", "7-dtb-miss", empty, [])
    if os.path.exists(empty) and os.listdir(empty):
        step("design-time miss wrote nothing into the cache", False, contents=os.listdir(empty))

    # multi-targeted library: net11.0 untouched
    mt = os.path.join(DECL_SRC, "MultiTarget", "MultiTarget.csproj")
    shutil.rmtree(os.path.join(DECL, "MultiTarget"), ignore_errors=True)
    ev, out = dbuild(mt, "8-multitarget")
    net = os.path.join(DECL, "MultiTarget", "bin", "Debug", NET)
    ios = os.path.join(DECL, "MultiTarget", "bin", "Debug", IOS_TFM, "iossimulator-arm64")
    resolve_runs = ev["resolveRuns"]      # from runs.jsonl: one record per run of the target, with its target framework
    ok = (ev["exitCode"] == 0 and [r["tfm"] for r in resolve_runs] == [IOS_TFM] and os.path.exists(os.path.join(net, "MultiTarget.dll"))
          and not any(f.endswith(".Binding.dll") for f in os.listdir(net)) and os.path.exists(os.path.join(ios, "KeychainAccess.Binding.dll")))
    step("multi-targeted net11.0;net11.0-ios library: only the iOS build resolves the package", ok, nativeBindingTargetRuns=resolve_runs, **ev)

    # local-path fixture: source change regenerates; two concurrent builds of the same key
    fx = write_fixture()
    fa, fb = os.path.join(fx, "FixtureApp", "FixtureApp.csproj"), os.path.join(fx, "FixtureAppB", "FixtureAppB.csproj")
    ev, _ = dbuild(fa, "9-local-cold")
    step("local package: first build generates", ev["exitCode"] == 0 and ev["misses"] == 1, **ev)
    ev, _ = dbuild(fa, "10-local-warm")
    step("local package: unchanged source is a cache hit", ev["exitCode"] == 0 and ev["hits"] == 1 and not ev["processStarts"], **ev)
    with open(os.path.join(fx, "MiniPkg", "Sources", "Mini", "Mini.swift"), "a") as f:
        f.write(MINI_PROBE)
    open(os.path.join(fx, "FixtureApp", "Probe.cs"), "w").write("static class Probe { public static long V() => new MiniBinding.CacheProbe().Value(); }\n")
    ev, _ = dbuild(fa, "11-local-changed")
    step("local package: changed source regenerates and the new Swift API is callable from C#", ev["exitCode"] == 0 and ev["misses"] == 1 and len(ev["processStarts"]) > 0, **ev)

    with open(os.path.join(fx, "MiniPkg", "Sources", "Mini", "Mini.swift"), "a") as f:
        f.write("// second change: a new key for the concurrency check\n")
    before = cache_entries()
    t0 = time.time()
    procs = []
    snaps = {proj: run_record_snapshot(project_obj(proj)) for proj in (fa, fb)}
    for proj, name in ((fa, "12-concurrent-a"), (fb, "12-concurrent-b")):
        lf = open(os.path.join(DLOGS, name + ".log"), "w")
        procs.append((subprocess.Popen([DOTNET, "build", proj, "-nologo", "-v:n"], cwd=ROOT, env=ENV, stdout=lf, stderr=subprocess.STDOUT), lf, name))
    evs = []
    for (p, lf, name), proj in zip(procs, (fa, fb)):
        p.wait(timeout=3600)
        lf.close()
        e = with_runs(nb_evidence(open(os.path.join(DLOGS, name + ".log")).read()), runs_since(project_obj(proj), snaps[proj]))
        e.update(exitCode=p.returncode, log=os.path.relpath(os.path.join(DLOGS, name + ".log"), ROOT))
        evs.append(e)
    new = sorted(set(cache_entries()) - set(before))
    ok = (all(e["exitCode"] == 0 for e in evs) and sum(e["misses"] for e in evs) == 1 and sum(e["hits"] for e in evs) == 1
          and sum(e["waited"] for e in evs) == 1 and len(new) == 1 and not cache_tmp())
    step("two concurrent builds of the same key: one generates, the other waits for the lock and uses the entry", ok,
         seconds=round(time.time() - t0, 1), newEntries=new, builds=evs)

    ev, _ = dbuild(os.path.join(fx, "BrokenApp", "BrokenApp.csproj"), "13-broken-package")
    logpath = None
    if ev["nbErrors"]:
        m = re.search(r"Log: (\S+)", ev["nbErrors"][0])
        logpath = m.group(1) if m else None
    step("failed generation: one MSBuild error NB1001 with the log path", ev["exitCode"] != 0 and ev["errorCount"] == 1 and len(ev["nbErrors"]) == 1
         and ev["nbErrors"][0].startswith("error NB1001:") and logpath is not None and os.path.exists(logpath), **ev)
    ev, _ = dbuild(os.path.join(fx, "BadDeclApp", "BadDeclApp.csproj"), "14-bad-declaration")
    step("invalid declaration: one MSBuild error NB1002", ev["exitCode"] != 0 and ev["errorCount"] == 1 and len(ev["nbErrors"]) == 1
         and ev["nbErrors"][0].startswith("error NB1002:"), **ev)
    shutil.rmtree(os.path.join(DECL, "FixtureApp"), ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "FixtureAppB"), ignore_errors=True)

    # device slice: compile and link for ios-arm64 without signing
    shutil.rmtree(app_out, ignore_errors=True)
    ev, _ = dbuild(app, "15-device", ["-r", "ios-arm64", "-p:EnableCodeSigning=false"])
    dev_app = os.path.join(app_out, "bin", "Debug", IOS_TFM, "ios-arm64", "DeclaredApp.app")
    info = {}
    if os.path.isdir(dev_app):
        for b in ("DeclaredApp", "Frameworks/NBMantis.framework/NBMantis", "Frameworks/NBKeychainAccess.framework/NBKeychainAccess"):
            p = os.path.join(dev_app, b)
            if os.path.exists(p):
                lipo = subprocess.run(["lipo", "-archs", p], capture_output=True, text=True).stdout.strip()
                ol = subprocess.run(["otool", "-l", p], capture_output=True, text=True).stdout
                plat = re.search(r"cmd LC_BUILD_VERSION\s+cmdsize \d+\s+platform (\d+)", ol)
                info[b] = f"{lipo} platform={plat.group(1) if plat else '?'}"
        info["codesign"] = subprocess.run(["codesign", "-dv", dev_app], capture_output=True, text=True).stderr.strip().splitlines()[:1]
    ok = (ev["exitCode"] == 0 and ev["misses"] == 2 and all(v.startswith("arm64 platform=2") for k, v in info.items() if k != "codesign") and len(info) == 4)
    step("device build -r ios-arm64 (device slice generated; compiled and linked, not signed)", ok, binaries=info, **ev)
    shutil.rmtree(app_out, ignore_errors=True)

    # .NET MAUI (iOS target only), same declarations: cache hit
    maui = os.path.join(DECL_SRC, "MauiDeclaredApp", "MauiDeclaredApp.csproj")
    shutil.rmtree(os.path.join(DECL, "MauiDeclaredApp"), ignore_errors=True)
    ev, _ = dbuild(maui, "16-maui")
    step(".NET MAUI app with the same declarations builds (bindings from the cache)", ev["exitCode"] == 0 and ev["hits"] == 2 and not ev["processStarts"], **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        if not booted[0]:
            simulator("boot")
            booted[0] = True
        mapp = os.path.join(DECL, "MauiDeclaredApp", "bin", "Debug", IOS_TFM, "iossimulator-arm64", "MauiDeclaredApp.app")
        result = os.path.join(DLOGS, "maui-runtime.json")
        run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, mapp, "dev.nbexp.mauideclaredapp", result, "150",
             os.path.join(DLOGS, "maui-screen.png")], log=os.path.join(DLOGS, "maui-runtime.log"), timeout=400)
        rt = json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "lines": []}
        res["mauiRuntime"] = rt
        step("MAUI app on the simulator", rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))
    shutil.rmtree(os.path.join(DECL, "MauiDeclaredApp"), ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "MultiTarget"), ignore_errors=True)

    # an Objective-C source package (tests/fixtures/ObjcPkg) declared like a Swift one
    oapp = os.path.join(DECL_SRC, "ObjcDeclaredApp", "ObjcDeclaredApp.csproj")
    shutil.rmtree(os.path.join(DECL, "ObjcDeclaredApp"), ignore_errors=True)
    ev, _ = dbuild(oapp, "17-objc-declared")
    step("Objective-C package declared in the project (tests/fixtures/ObjcPkg): generated and built", ev["exitCode"] == 0 and ev["misses"] == 1, **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        if not booted[0]:
            simulator("boot")
            booted[0] = True
        oa = os.path.join(DECL, "ObjcDeclaredApp", "bin", "Debug", IOS_TFM, "iossimulator-arm64", "ObjcDeclaredApp.app")
        result = os.path.join(DLOGS, "objc-runtime.json")
        run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, oa, "dev.nbexp.objcdeclaredapp", result, "150"],
            log=os.path.join(DLOGS, "objc-runtime.log"), timeout=400)
        rt = json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "lines": []}
        res["objcRuntime"] = rt
        step("ObjcDeclaredApp on the simulator (UIView subclass, C# delegate, NSError, metatype, C function)", rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))
    shutil.rmtree(os.path.join(DECL, "ObjcDeclaredApp"), ignore_errors=True)
    declared_additions_steps(step, res, booted, no_runtime)
    package_step(step)
    res["cacheSizeMB"] = round(sum(os.path.getsize(os.path.join(dp, f)) for dp, _, fs in os.walk(NBCACHE) for f in fs) / 1e6, 1)
    return res


# SwiftAdditions (added 2026-11-30, docs/design-notes.md "User additions"). NO_FALLBACK is empty: the steps were written
# with -p:RestoreAdditionalProjectFallbackFolders= because a stale NativeBinding.Build in the user's ~/.nuget/packages was
# used instead of this tree's package; tree_package() and package_step() now make and prove that for every build of the
# phase, and the fallback folder keeps the large Microsoft packages from being downloaded again.
NO_FALLBACK = []
ADDITIONS_EDIT = "\n// edited by scripts/verify.py: a function added to the SwiftAdditions\npublic func additionsProbe() -> Int { 42 }\n"
ADDITIONS_PROBE_CS = """static partial class Probe
{
    static partial void Edited() =>
        Check.That("additions: a function added to the SwiftAdditions is callable after the rebuild", KeychainAccessBinding.KeychainAccessAdditionsGlobals.AdditionsProbe() == 42, "");
}
"""


def library_decl(d):
    """A library declaration of report.json as compared with and without additions."""
    return {k: d.get(k) for k in ("module", "path", "kind", "status", "reason", "error", "variants", "fullSignature", "selectors", "usr")}


def warned_declarations(warns):
    """The declarations NB1011 warnings name ("<Id>: <module>.<path> (<kind>) of the SwiftAdditions"), without repeats (MSBuild
    prints each warning several times, with and without the project suffix)."""
    return sorted({m.group(1) for w in warns for m in [re.search(r"NB1011: \w+: (.+?) \(\w+\) of the SwiftAdditions", w)] if m})


def nb_warnings(text, code):
    return sorted({re.sub(r"^.*?(warning " + code + r":)", r"\1", l.strip())[:600] for l in text.splitlines() if re.search(r"warning " + code + r":", l)})


def declared_additions_steps(step, res, booted, no_runtime):
    """P4, SwiftAdditions: KeychainAccess 4.2.2 from git with Swift written next to the app (tests/declared/AdditionsApp:
    a tuple result and a nested collection of the library, both without a rule, exposed through the additions), built and
    run; cache hit; an edit regenerates and the new function is callable; on the MiniPkg fixture: a compile error is NB1010
    with file and line, a declaration without a rule is warning NB1011, a missing directory NB1002; and additions on a
    declaration that has to be bound together with another one (tests/fixtures/SharedDeps) are refused with NB1006."""
    import glob
    app = os.path.join(DECL_SRC, "AdditionsApp", "AdditionsApp.csproj")
    app_out = os.path.join(DECL, "AdditionsApp")
    shutil.rmtree(app_out, ignore_errors=True)
    for e in cache_entries_named("KeychainAccess-"):
        k = os.path.join(e, "key.txt")
        if os.path.exists(k) and "additions=" in open(k).read():
            shutil.rmtree(e, ignore_errors=True)        # a cold start for the declaration with additions only
    rep_path = os.path.join(app_out, "obj", "Debug", IOS_TFM, "iossimulator-arm64", "nativebinding", "KeychainAccess", "report.json")
    ev, out = dbuild(app, "a1-additions-cold", NO_FALLBACK)
    r = json.load(open(rep_path)) if os.path.exists(rep_path) else {}
    add = r.get("additions") or {}
    # the library's own numbers do not change because additions exist: the same members as the entry of the same
    # declaration without additions (DeclaredApp's, Debug, earlier in P4)
    plain = [json.load(open(os.path.join(e, "report.json")))["members"] for e in cache_entries_named("KeychainAccess-")
             if os.path.exists(os.path.join(e, "report.json")) and "additions=" not in open(os.path.join(e, "key.txt")).read()
             and "configuration=Debug\n" in open(os.path.join(e, "key.txt")).read() and "slice=simulator\n" in open(os.path.join(e, "key.txt")).read()]
    flagged = sorted(d["path"] for d in r.get("declarations", []) if d.get("additions"))
    lib_skipped = sorted(d["path"] for d in r.get("declarations", []) if d.get("status") == "skipped" and d.get("path") in ("Keychain.allKeys(_:)", "Keychain.allItems()"))
    # the library's declarations themselves (not only their counts) are those of the same declaration without additions
    plain_decls = [[library_decl(d) for d in json.load(open(os.path.join(e, "report.json"))).get("declarations", [])] for e in cache_entries_named("KeychainAccess-")
                   if os.path.exists(os.path.join(e, "report.json")) and "additions=" not in open(os.path.join(e, "key.txt")).read()
                   and "configuration=Debug\n" in open(os.path.join(e, "key.txt")).read() and "slice=simulator\n" in open(os.path.join(e, "key.txt")).read()]
    lib_decls = [library_decl(d) for d in r.get("declarations", []) if not d.get("additions")]
    # members of the additions' extension of Keychain (KeychainExtension.swift, 2026-11-30): bound on Keychain, flagged
    ext = {d["path"]: d for d in r.get("declarations", []) if d.get("additions") and d.get("path", "").startswith("Keychain.")}
    ext_ok = sorted(ext) == ["Keychain.allEntries()", "Keychain.entryCount", "Keychain.sameService(as:)", "Keychain.shared(service:)"] and all(
        d["status"] == "emitted" and d["module"] == "KeychainAccessAdditions" and all(x.startswith("nbx_") for x in d.get("selectors", [])) for d in ext.values())
    step("SwiftAdditions: KeychainAccess (git) with Native/KeychainAdditions: generated as one binding; the additions' members bound "
         "and flagged in report.json (the four members of the extension of Keychain on Keychain), the library's numbers and declarations "
         "the same as without additions, its tuple / nested-collection members still skipped",
         ev["exitCode"] == 0 and ev["misses"] == 1 and add.get("module") == "KeychainAccessAdditions" and (add.get("members") or {}).get("emitted") == 8
         and (add.get("members") or {}).get("total") == 8 and add.get("notBound") == 0 and bool(plain) and plain[0] == r.get("members") and len(lib_skipped) == 2
         and ext_ok and bool(plain_decls) and plain_decls[0] == lib_decls,
         additions={k: add.get(k) for k in ("module", "directory", "files", "members", "notBound")}, libraryMembers=r.get("members"),
         libraryMembersWithoutAdditions=plain[:1], additionsDeclarations=flagged, extensionMembers=ext, librarySkipped=lib_skipped,
         libraryDeclarationsEqual=bool(plain_decls) and plain_decls[0] == lib_decls, **ev)
    app_path = os.path.join(app_out, "bin", "Debug", IOS_TFM, "iossimulator-arm64", "AdditionsApp.app")

    def launch(name):
        if not booted[0]:
            simulator("boot")
            booted[0] = True
        result = os.path.join(DLOGS, name + ".json")
        run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, app_path, "dev.nbexp.additionsapp", result, "150"],
            log=os.path.join(DLOGS, name + ".log"), timeout=400)
        return json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "lines": []}

    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch("additions-runtime")
        res["additionsRuntime"] = rt
        step("AdditionsApp on the simulator: the additions called with the library's own C# types (Keychain, ItemClass), structs instead of tuples",
             rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))
        ext_lines = [l for l in rt.get("lines", []) if "additions extension:" in l]
        step("AdditionsApp on the simulator: the members of the additions' extension of Keychain called on the library's C# type "
             "(Keychain.Shared, keychain.AllEntries(), keychain.EntryCount, keychain.SameService(other)): five checks pass",
             rt.get("passed") and len(ext_lines) == 5 and all(" PASS" in l for l in ext_lines), lines=ext_lines)
    ev, _ = dbuild(app, "a2-additions-warm", NO_FALLBACK)
    step("SwiftAdditions: second build is a cache hit and starts no process", ev["exitCode"] == 0 and ev["hits"] == 1 and ev["misses"] == 0
         and not ev["processStarts"] and ev["xcodebuildMentions"] == 0, **ev)
    swift = os.path.join(DECL_SRC, "AdditionsApp", "Native", "KeychainAdditions", "KeychainEntries.swift")
    probe = os.path.join(DECL_SRC, "AdditionsApp", "Probe.Edited.cs")
    original = open(swift, "rb").read()
    try:
        open(swift, "ab").write(ADDITIONS_EDIT.encode())
        open(probe, "w").write(ADDITIONS_PROBE_CS)
        ev, _ = dbuild(app, "a3-additions-edited", NO_FALLBACK)
        step("SwiftAdditions: an edited file regenerates the binding and the new Swift function is callable from C#",
             ev["exitCode"] == 0 and ev["misses"] == 1 and len(ev["processStarts"]) > 0, **ev)
        if ev["exitCode"] == 0 and not no_runtime:
            rt = launch("additions-runtime-edited")
            res["additionsRuntimeEdited"] = rt
            step("AdditionsApp after the edit on the simulator: the new function returns its value", rt.get("passed") and any(
                "a function added to the SwiftAdditions is callable" in l and " PASS" in l for l in rt.get("lines", [])),
                lines=rt.get("lines"), reason=rt.get("reason"))
    finally:
        open(swift, "wb").write(original)
        if os.path.exists(probe):
            os.remove(probe)
    shutil.rmtree(app_out, ignore_errors=True)

    # error paths on the repository's own fixture (MiniPkg, local, seconds per generation)
    fx = os.path.join(DECL, "fixture-additions")
    shutil.rmtree(fx, ignore_errors=True)
    os.makedirs(fx)
    shutil.copytree(os.path.join(ROOT, "tests", "fixtures", "MiniPkg"), os.path.join(fx, "MiniPkg"))
    open(os.path.join(fx, "Directory.Build.props"), "w").write(
        '<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    open(os.path.join(fx, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    files = {
        "adds-broken/Fine.swift": "import Mini\n\npublic func fine(_ e: Engine) -> Int { 1 }\n",
        "adds-broken/Sub/Broken.swift": "import Mini\n\npublic func broken() -> Int {\n    return notDefined + 1\n}\n",
        "adds-warn/Adds.swift": ("import Foundation\nimport UIKit\nimport Mini\n\n"
                                 "public func engineLabel(_ e: Engine, prefix: String) -> String { prefix + String(e.config.id) }\n"
                                 "public func identity<T>(_ x: T) -> T { x }\n"
                                 "public extension Engine { func twice() -> Int { 2 } }\n"
                                 "public extension Engine { func ident<T>(_ x: T) -> T { x } }\n"
                                 "public extension Engine { struct Snapshot { public let n: Int } }\n"
                                 "public extension String { func shout() -> String { uppercased() } }\n"
                                 "public extension UIView { func tagged() -> Int { tag } }\n"
                                 "public extension EngineObserver { func hello() -> Int { 1 } }\n"
                                 "public protocol Describes { func describe() -> String }\n"
                                 "extension Config: Describes { public func describe() -> String { name } }\n"),
        # point 4 of the extension-members task (2026-11-30): what Swift cannot tell from a library member stops the build
        "adds-clash/Clash.swift": ("import Mini\n\npublic extension Engine {\n    func run(times: Int) throws -> Int { 99 }\n"
                                   "    static func make() -> Engine { Engine() }\n}\n"),
        # ... and a C# name the library's member holds leaves the library's member as it is
        "adds-csname/Name.swift": "import Mini\n\npublic extension Engine {\n    func run(count: Int) -> Int { count }\n    func twice() -> Int { 2 }\n}\n",
        "adds-group/Hello.swift": "import FeatureA\n\npublic func helloFromAdditions() -> Int { 1 }\n",
    }
    for rel, text in files.items():
        os.makedirs(os.path.dirname(os.path.join(fx, rel)), exist_ok=True)
        open(os.path.join(fx, rel), "w").write(text)
    sd = os.path.join(ROOT, "tests", "fixtures", "SharedDeps")
    apps = {
        "AddBrokenApp": '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" SwiftAdditions="../adds-broken" />',
        "AddWarnApp": '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" SwiftAdditions="../adds-warn" />',
        "MiniPlainApp": '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" />',
        "AddClashApp": '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" SwiftAdditions="../adds-clash" />',
        "AddCsNameApp": '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" SwiftAdditions="../adds-csname" />',
        "AddMissingApp": '<NativeBindingSwiftPackage Include="../MiniPkg" Products="Mini" Id="Mini" SwiftAdditions="../adds-missing" />',
        "AddGroupApp": ('<NativeBindingSwiftPackage Include="%s" Products="FeatureA" Id="FeatureA" SwiftAdditions="../adds-group" />\n'
                        '    <NativeBindingSwiftPackage Include="%s" Products="FeatureB" Id="FeatureB" />') % (os.path.join(sd, "FeatureA"), os.path.join(sd, "FeatureB")),
    }
    for name, decl in apps.items():
        d = os.path.join(fx, name)
        os.makedirs(d)
        open(os.path.join(d, name + ".csproj"), "w").write(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-ios</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>true</ImplicitUsings>
    <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.{name.lower()}</ApplicationId>
    <NativeBindingUseLockFile>false</NativeBindingUseLockFile>
  </PropertyGroup>
  <ItemGroup>
    {SCENE_ITEMS}
    <PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
    {decl}
  </ItemGroup>
</Project>
""")
        # the members of the additions' extensions are members of the library's C# types: the app compiles calls of them
        uses = {"AddWarnApp": "    static nint Twice(MiniBinding.Engine e) => e.Twice();\n    static string Describe(MiniBinding.Config c) => c.Describe();\n",
                "AddCsNameApp": "    static nint Twice(MiniBinding.Engine e) => e.Twice();\n"}.get(name, "")
        open(os.path.join(d, "Main.cs"), "w").write(
            'using Foundation;\nusing UIKit;\n\nUIApplication.Main(args, null, typeof(AppDelegate));\n\n[Register("AppDelegate")]\n'
            'public class AppDelegate : UIApplicationDelegate, ISceneApp\n{\n    public override UIWindow? Window { get; set; }\n'
            '    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;\n'
            '    public void SceneConnected(UIWindowScene scene) { }\n' + uses + '}\n')
    ev, out = dbuild(os.path.join(fx, "AddBrokenApp", "AddBrokenApp.csproj"), "a4-additions-compile-error", NO_FALLBACK)
    nb = ev["nbErrors"]
    step("SwiftAdditions with a compile error: one MSBuild error NB1010 naming the file as declared, its line and column and the compiler's "
         "message; nothing cached", ev["exitCode"] != 0 and len(nb) == 1 and nb[0].startswith("error NB1010:")
         and "../adds-broken/Sub/Broken.swift:4:12: error: cannot find 'notDefined' in scope" in nb[0]
         and not [e for e in cache_entries_named("Mini-") if "additions=" in open(os.path.join(e, "key.txt")).read() and "adds-broken" in json.dumps(json.load(open(os.path.join(e, "report.json"))).get("additions", {}))], **ev)
    def mini_report(name):
        p = os.path.join(DECL, name, "obj", "Debug", IOS_TFM, "iossimulator-arm64", "nativebinding", "Mini", "report.json")
        return json.load(open(p)) if os.path.exists(p) else {}

    ev, out = dbuild(os.path.join(fx, "MiniPlainApp", "MiniPlainApp.csproj"), "a5-mini-plain", NO_FALLBACK)
    plain_mini = [library_decl(d) for d in mini_report("MiniPlainApp").get("declarations", [])]
    step("MiniPkg without additions (the reference of the next steps): built", ev["exitCode"] == 0 and bool(plain_mini), **ev)
    ev, out = dbuild(os.path.join(fx, "AddWarnApp", "AddWarnApp.csproj"), "a5-additions-skipped", NO_FALLBACK)
    warns = nb_warnings(out, "NB1011")
    rw = mini_report("AddWarnApp")
    twice = [d for d in rw.get("declarations", []) if d.get("additions") and d.get("path") == "Engine.twice()"]
    describe = [d for d in rw.get("declarations", []) if d.get("additions") and d.get("path") == "Config.describe()"]
    # Until 2026-11-30 this step asserted that Engine.twice() (an extension member) gets NB1011 "extension on external
    # type"; extension members of bound library types are bound since, so it asserts that they are bound and usable from
    # C# (the app calls e.Twice() and c.Describe()) and that every shape still without a rule gets NB1011 with its reason.
    expected = [("MiniAdditions.identity(_:)", "generic method"),
                ("MiniAdditions.Engine.ident(_:)", "generic method"),
                ("MiniAdditions.Engine.Snapshot", "type declared inside an extension of Engine (no rule); declare it at the top level of the SwiftAdditions"),
                ("MiniAdditions.String.shout()", "extension of String of module Swift, a type this binding does not wrap (no rule); write a free function that takes the value"),
                ("MiniAdditions.UIView.tagged()", "extension of UIView of module UIKit, a type this binding does not wrap (no rule); write a free function that takes the value"),
                ("MiniAdditions.EngineObserver.hello()", "extension of the library protocol EngineObserver (no rule); write a free function that takes any EngineObserver"),
                ("MiniAdditions.Config: Describes", "conformance of Config to Describes added by an extension")]
    # the resolver writes a message's ';' as ',' (MSBuild item separator), so the reason is compared in that spelling
    missing = [p for p, why in expected if not any(p + " (" in w and why.replace(";", ",") in w for w in warns)]
    step("SwiftAdditions with extensions of library types: their members bound as members of the library's C# types (Engine.twice(), "
         "Config.describe(); the app calls e.Twice() and c.Describe()); warning NB1011 for each shape without a rule (generic function, "
         "generic member, type inside an extension, extension of an SDK type, of a library protocol, an added conformance), naming the "
         "declaration and the reason; the library's declarations the same as without additions",
         ev["exitCode"] == 0 and not missing and warned_declarations(warns) == sorted(p for p, _ in expected)
         and [d["status"] for d in twice] == ["emitted"] and twice[0].get("selectors") == ["nbx_twice"] and [d["status"] for d in describe] == ["emitted"]
         and not any(x in w for w in warns for x in ("engineLabel", "Engine.twice()", "Config.describe()", "extension on external type"))
         and bool(plain_mini) and [library_decl(d) for d in rw.get("declarations", []) if not d.get("additions")] == plain_mini,
         warnings=warns, warned=warned_declarations(warns), missing=missing, twice=twice, describe=describe, **ev)
    ev, out = dbuild(os.path.join(fx, "AddClashApp", "AddClashApp.csproj"), "a5-additions-clash", NO_FALLBACK)
    nb = ev["nbErrors"]
    step("SwiftAdditions whose extension members Swift cannot tell from the library's inside the binding (Engine.run(times:) with the "
         "library's signature; static make(), which the binding's call of the library's make(name:retries:) without its defaulted "
         "arguments would silently reach): one MSBuild error NB1010 naming both declarations; nothing cached, no library member dropped",
         ev["exitCode"] != 0 and len(nb) == 1 and nb[0].startswith("error NB1010:") and "the SwiftAdditions declare members the library declares too" in nb[0]
         and "Engine.run(times:) of the SwiftAdditions and Mini's Engine.run(times:)" in nb[0]
         and "Engine.make() of the SwiftAdditions and Mini's Engine.make(name:retries:) can both be called as make()" in nb[0]
         and not [e for e in cache_entries_named("Mini-") if "additions=" in open(os.path.join(e, "key.txt")).read() and "adds-clash" in json.dumps(json.load(open(os.path.join(e, "report.json"))).get("additions", {}))],
         **ev)
    ev, out = dbuild(os.path.join(fx, "AddCsNameApp", "AddCsNameApp.csproj"), "a5-additions-csname", NO_FALLBACK)
    warns = nb_warnings(out, "NB1011")
    rc = mini_report("AddCsNameApp")
    lib_run = [d for d in rc.get("declarations", []) if not d.get("additions") and d.get("path") == "Engine.run(times:)"]
    step("SwiftAdditions with an extension member whose C# name (Run) the library's Engine.run(times:) holds: built; the library's member "
         "keeps its name and stays bound, the additions' member is not bound with NB1011 naming the reason; the library's declarations the "
         "same as without additions",
         ev["exitCode"] == 0 and warned_declarations(warns) == ["MiniAdditions.Engine.run(count:)"]
         and all("its C# name Run is taken by a member of Engine itself" in w for w in warns)
         and [d["status"] for d in lib_run] == ["emitted"]
         and bool(plain_mini) and [library_decl(d) for d in rc.get("declarations", []) if not d.get("additions")] == plain_mini,
         warnings=warns, libraryRun=lib_run, **ev)
    ev, out = dbuild(os.path.join(fx, "AddMissingApp", "AddMissingApp.csproj"), "a6-additions-missing", NO_FALLBACK)
    step("SwiftAdditions naming a directory that does not exist: one MSBuild error NB1002",
         ev["exitCode"] != 0 and len(ev["nbErrors"]) == 1 and ev["nbErrors"][0].startswith("error NB1002:") and "adds-missing" in ev["nbErrors"][0], **ev)
    ev, out = dbuild(os.path.join(fx, "AddGroupApp", "AddGroupApp.csproj"), "a7-additions-group", NO_FALLBACK)
    step("SwiftAdditions on a declaration that must be bound together with another (FeatureA + FeatureB share SharedCore): refused with NB1006",
         ev["exitCode"] != 0 and any(e.startswith("error NB1006:") and "SwiftAdditions" in e for e in ev["nbErrors"]), **ev)
    for name in apps:
        shutil.rmtree(os.path.join(DECL, name), ignore_errors=True)


# ---------------------------------------------------------------------------------------------------------------
# P5: declared packages that share a dependency (tests/fixtures/SharedDeps, docs/research/shared-dependencies.md).

def repack_feed(log):
    """Packs this tree's NativeBinding.Build into .work/feed and removes the copies NuGet extracted from an earlier
    package (same id and version), so that every app built afterwards uses this tree's targets and nbtool."""
    shutil.rmtree(FEED, ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "packages", "nativebinding.build"), ignore_errors=True)
    shutil.rmtree(os.path.join(WORK, "nuget-packages", "nativebinding.build"), ignore_errors=True)
    code, _, secs = run([DOTNET, "pack", "src/NativeBinding.Build", "-nologo", "-v:q"], log=log, timeout=1800)
    tree_package()
    return code, secs


def ensure_feed():
    """Packs this tree's NativeBinding.Build into .work/feed (for a step that runs without P4 or P5)."""
    shutil.rmtree(FEED, ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "packages", "nativebinding.build"), ignore_errors=True)
    run([DOTNET, "pack", "src/NativeBinding.Build", "-nologo", "-v:q"], log=os.path.join(DLOGS, "p6-pack.log"), timeout=1800)
    tree_package()


def build_marks(binary):
    """The NB_SWIFT_*_BUILD markers in a framework binary (tests/fixtures/SharedDeps/SharedCore BuildMode)."""
    if not os.path.exists(binary):
        return ["(no binary)"]
    out = subprocess.run(["strings", "-a", binary], capture_output=True, text=True).stdout
    return sorted({m for m in re.findall(r"NB_SWIFT_(?:DEBUG|RELEASE)_BUILD", out)})


def cache_entries_named(prefix, cache=None):
    v1 = os.path.join(cache or NBCACHE, "v1")
    return [os.path.join(v1, d) for d in sorted(os.listdir(v1)) if d.startswith(prefix)] if os.path.isdir(v1) else []


def log_count(entry, needle):
    f = os.path.join(entry, "logs", "pass1.log")
    return open(f, errors="replace").read().count(needle) if os.path.exists(f) else 0


def shared_deps_step(booted, no_runtime, fresh_feed):
    os.makedirs(DLOGS, exist_ok=True)
    res = {"ok": True, "steps": []}

    def step(name, ok, **ev):
        res["steps"].append(dict(name=name, ok=bool(ok), **ev))
        if not ok:
            res["ok"] = False
        say(f"P5 {name}: {'PASS' if ok else 'FAIL'}" + (f" ({ev['seconds']} s)" if "seconds" in ev else ""))

    nupkg = os.path.join(FEED, "NativeBinding.Build.0.1.0.nupkg")
    if fresh_feed or not os.path.exists(nupkg):     # alone (--only shareddeps): pack this tree's tool, not a stale one
        shutil.rmtree(FEED, ignore_errors=True)
        shutil.rmtree(os.path.join(DECL, "packages", "nativebinding.build"), ignore_errors=True)
        code, out, secs = run([DOTNET, "pack", "src/NativeBinding.Build", "-nologo", "-v:q"], log=os.path.join(DLOGS, "p5-pack.log"), timeout=1800)
        tree_package()
        step("pack NativeBinding.Build into .work/feed", code == 0 and os.path.exists(nupkg), seconds=secs)
        if code != 0:
            return res

    # cold start for the fixture's entries (P4 may have left Mantis / KeychainAccess entries: they stay)
    v1 = os.path.join(NBCACHE, "v1")
    for d in sorted(os.listdir(v1)) if os.path.isdir(v1) else []:
        if d.startswith(("FeatureA-", "FeatureB-", "FeatureC-", "FeatureD-", "SharedCore-", "group-FeatureA_")):
            shutil.rmtree(os.path.join(v1, d), ignore_errors=True)

    def launch(app_path, bundle, name):
        if not booted[0]:
            simulator("boot")
            booted[0] = True
        result = os.path.join(DLOGS, name + ".json")
        run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, app_path, bundle, result, "150"],
            log=os.path.join(DLOGS, name + ".log"), timeout=400)
        return json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "lines": []}

    # FeatureA + FeatureB, both depending on SharedCore: one framework for both, one binding assembly each
    app = os.path.join(DECL_SRC, "SharedDepsApp", "SharedDepsApp.csproj")
    app_out = os.path.join(DECL, "SharedDepsApp")
    app_path = os.path.join(app_out, "bin", "Debug", IOS_TFM, "iossimulator-arm64", "SharedDepsApp.app")
    shutil.rmtree(app_out, ignore_errors=True)
    ev, out = dbuild(app, "p5-1-cold")
    group_lines = [l.strip()[:300] for l in out.splitlines() if "bound together in one framework" in l]
    fws = app_frameworks(app_path)
    step("FeatureA + FeatureB (both depend on SharedCore): generated alone, overlap detected, bound in one framework",
         ev["exitCode"] == 0 and ev["misses"] == 2 and ev["groupGenerations"] == 1 and len(ev["resolveRuns"]) == 1 and group_lines
         and fws == ["NBFeatureA_FeatureB.framework"], frameworks=fws, groupMessage=group_lines, **ev)
    marks = build_marks(os.path.join(app_path, "Frameworks", "NBFeatureA_FeatureB.framework", "NBFeatureA_FeatureB"))
    step("Debug app: the native code is the Debug build (strings of the framework binary)", marks == ["NB_SWIFT_DEBUG_BUILD"], markers=marks)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(app_path, "dev.nbexp.shareddepsapp", "p5-runtime")
        dups = [l for l in rt.get("lines", []) if "implemented in both" in l]
        res["runtime"] = rt
        step("SharedDepsApp on the simulator (one SharedCore: state, casts, resource; no duplicate class)", rt.get("passed") and not dups,
             lines=rt.get("lines"), reason=rt.get("reason"))
    ev, _ = dbuild(app, "p5-2-warm")
    step("second build: members and group from the cache, no process started",
         ev["exitCode"] == 0 and ev["misses"] == 0 and ev["hits"] == 3 and not ev["processStarts"] and ev["xcodebuildMentions"] == 0, **ev)
    extra = ["-t:ResolveAssemblyReferences", "-p:DesignTimeBuild=true", "-getItem:ReferencePath"]
    log = os.path.join(DLOGS, "p5-3-dtb.log")
    snap = run_record_snapshot(project_obj(app))
    code, dout, secs = run([DOTNET, "msbuild", app, "-nologo"] + extra + ["-flp:logfile=%s;verbosity=normal" % log], log=os.path.join(DLOGS, "p5-3-dtb.json"), timeout=600)
    text = open(log).read() if os.path.exists(log) else ""
    dev = with_runs(nb_evidence(text), runs_since(project_obj(app), snap))
    refs = sorted({re.sub(r"^.*/v1/", "", r) for r in re.findall(r'"([^"]+\.Binding\.dll)"', dout)})
    step("design-time build: references come from the group entry, nothing generated",
         code == 0 and not dev["processStarts"] and not dev["nbErrors"] and len(refs) == 2 and all(r.startswith("group-FeatureA_FeatureB-") for r in refs),
         seconds=secs, bindingReferences=refs)

    # A2: a Release build of the app gets the Release (optimized, DEBUG undefined) native build, under its own cache key
    ev, _ = dbuild(app, "p5-release", extra=["-c", "Release"])
    rel_path = os.path.join(app_out, "bin", "Release", IOS_TFM, "iossimulator-arm64", "SharedDepsApp.app")
    marks = build_marks(os.path.join(rel_path, "Frameworks", "NBFeatureA_FeatureB.framework", "NBFeatureA_FeatureB"))
    step("Release app: generated under another key, the framework binary holds only the Release marker",
         ev["exitCode"] == 0 and ev["misses"] == 2 and marks == ["NB_SWIFT_RELEASE_BUILD"], markers=marks, **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(rel_path, "dev.nbexp.shareddepsapp", "p5-release-runtime")
        res["releaseRuntime"] = rt
        step("Release SharedDepsApp on the simulator (13 checks + native configuration = Release)", rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))

    # the device slice of a group (compile and link; nothing is installed on a device)
    ev, _ = dbuild(app, "p5-device", extra=["-p:RuntimeIdentifier=ios-arm64", "-p:EnableCodeSigning=false"])
    dev_fw = os.path.join(app_out, "bin", "Debug", IOS_TFM, "ios-arm64", "SharedDepsApp.app", "Frameworks", "NBFeatureA_FeatureB.framework", "NBFeatureA_FeatureB")
    vt = subprocess.run(["vtool", "-show-build", dev_fw], capture_output=True, text=True).stdout if os.path.exists(dev_fw) else ""
    li = subprocess.run(["lipo", "-archs", dev_fw], capture_output=True, text=True).stdout.strip() if os.path.exists(dev_fw) else ""
    step("device build (ios-arm64) of the group: one framework, platform IOS, arm64",
         ev["exitCode"] == 0 and re.search(r"platform IOS\b", vt) is not None and li == "arm64", platform=re.findall(r"platform \w+", vt), archs=li, **ev)
    shutil.rmtree(app_out, ignore_errors=True)

    # a group of three at run time
    app3 = os.path.join(DECL_SRC, "SharedDeps3App", "SharedDeps3App.csproj")
    shutil.rmtree(os.path.join(DECL, "SharedDeps3App"), ignore_errors=True)
    ev, out = dbuild(app3, "p5-three")
    step("FeatureA + FeatureB + FeatureD: one group of three", ev["exitCode"] == 0 and ev["groupGenerations"] == 1 and "generating one framework NBFeatureA_FeatureB_FeatureD" in out, **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(os.path.join(DECL, "SharedDeps3App", "bin", "Debug", IOS_TFM, "iossimulator-arm64", "SharedDeps3App.app"), "dev.nbexp.shareddeps3app", "p5-three-runtime")
        res["threeRuntime"] = rt
        step("SharedDeps3App on the simulator (state and a token shared by three members)", rt.get("passed") and not [l for l in rt.get("lines", []) if "implemented in both" in l],
             lines=rt.get("lines"), reason=rt.get("reason"))
    shutil.rmtree(os.path.join(DECL, "SharedDeps3App"), ignore_errors=True)

    # types owned by another member: SharedCore declared too, its SCToken is one C# class used by FeatureA's and FeatureB's bindings
    appt = os.path.join(DECL_SRC, "SharedTypedApp", "SharedTypedApp.csproj")
    shutil.rmtree(os.path.join(DECL, "SharedTypedApp"), ignore_errors=True)
    ev, out = dbuild(appt, "p5-typed")
    gentries = cache_entries_named("group-FeatureA_FeatureB_SharedCore-")
    typed = json.load(open(os.path.join(gentries[0], "report.json"))).get("typedMembers") if gentries else None
    step("SharedCore + FeatureA + FeatureB: one group, FeatureA's and FeatureB's bindings reference SharedCore's binding for SCToken",
         ev["exitCode"] == 0 and ev["groupGenerations"] == 1 and typed == {"FeatureA": ["SharedCore"], "FeatureB": ["SharedCore"]}, typedMembers=typed, **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(os.path.join(DECL, "SharedTypedApp", "bin", "Debug", IOS_TFM, "iossimulator-arm64", "SharedTypedApp.app"), "dev.nbexp.sharedtypedapp", "p5-typed-runtime")
        res["typedRuntime"] = rt
        step("SharedTypedApp on the simulator (a SharedCoreBinding.Token from A's binding into B's, one managed type)", rt.get("passed"),
             lines=rt.get("lines"), reason=rt.get("reason"))
    shutil.rmtree(os.path.join(DECL, "SharedTypedApp"), ignore_errors=True)

    # two builds generating the same group at the same time: one generates, the other waits and takes the entry
    conc = os.path.join(DECL, "p5-concurrent")
    shutil.rmtree(conc, ignore_errors=True)
    ccache = os.path.join(WORK, "nbcache-concurrent")
    shutil.rmtree(ccache, ignore_errors=True)
    procs = []
    for name in ("ConcA", "ConcB"):
        d = os.path.join(conc, name)
        os.makedirs(d)
        csproj = open(os.path.join(DECL_SRC, "SharedDepsApp", "SharedDepsApp.csproj")).read()
        csproj = csproj.replace('"../DeclaredApp/Check.cs"', '"%s"' % os.path.join(DECL_SRC, "DeclaredApp", "Check.cs"))
        csproj = csproj.replace('"../../apps/', '"%s/' % os.path.join(ROOT, "tests", "apps"))
        csproj = csproj.replace('"../../fixtures/', '"%s/' % os.path.join(ROOT, "tests", "fixtures")).replace("dev.nbexp.shareddepsapp", "dev.nbexp." + name.lower())
        open(os.path.join(d, name + ".csproj"), "w").write(csproj)
        shutil.copy(os.path.join(DECL_SRC, "SharedDepsApp", "Main.cs"), d)
        shutil.copy(os.path.join(DECL_SRC, "SharedDepsApp", "NativeBinding.lock.json"), d)
    open(os.path.join(conc, "Directory.Build.props"), "w").write('<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    open(os.path.join(conc, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    for name in ("ConcA", "ConcB"):     # restore first, so that both builds reach NativeBindingResolve together
        run([DOTNET, "restore", os.path.join(conc, name, name + ".csproj"), "-nologo", "-v:q"], log=os.path.join(DLOGS, f"p5-conc-restore-{name}.log"))
    t0 = time.time()
    csnaps = {name: run_record_snapshot(os.path.join(DECL, name, "obj")) for name in ("ConcA", "ConcB")}
    for name in ("ConcA", "ConcB"):
        lf = open(os.path.join(DLOGS, f"p5-concurrent-{name}.log"), "w")
        procs.append((name, lf, subprocess.Popen([DOTNET, "build", os.path.join(conc, name, name + ".csproj"), "-nologo", "-v:n", "--no-restore",
                                                  "-p:NativeBindingCacheDir=" + ccache], cwd=ROOT, env=ENV, stdout=lf, stderr=subprocess.STDOUT)))
    codes = {name: p.wait(timeout=3600) for name, lf, p in procs}
    for _, lf, _ in procs:
        lf.close()
    texts = {name: open(os.path.join(DLOGS, f"p5-concurrent-{name}.log")).read() for name in ("ConcA", "ConcB")}
    cruns = {name: runs_since(os.path.join(DECL, name, "obj"), csnaps[name]) for name in ("ConcA", "ConcB")}
    generated = [n for n, rs in cruns.items() if sum(r.get("groupGenerations", 0) for r in rs) == 1]
    waited = [n for n, rs in cruns.items() if sum(r.get("groupHits", 0) for r in rs) == 1 and sum(r.get("groupGenerations", 0) for r in rs) == 0]
    groups = sorted(d for d in os.listdir(os.path.join(ccache, "v1")) if d.startswith("group-")) if os.path.isdir(os.path.join(ccache, "v1")) else []
    step("two builds of the same group at once: one generates it, the other takes the entry (waiting on the lock if it was still being built)",
         all(c == 0 for c in codes.values()) and len(generated) == 1 and len(waited) == 1 and len(groups) == 1,
         seconds=round(time.time() - t0, 1), exitCodes=codes, generatedBy=generated, tookEntry=waited, groupEntries=groups,
         waitedOnLock=[n for n, t in texts.items() if "group FeatureA + FeatureB: waiting for another build" in t])
    shutil.rmtree(conc, ignore_errors=True)
    shutil.rmtree(ccache, ignore_errors=True)

    # FeatureA + FeatureC: FeatureC embeds its own SCToken class outside any SwiftPM graph -> NB1006
    fx = os.path.join(DECL, "p5-fixture")
    shutil.rmtree(fx, ignore_errors=True)
    os.makedirs(os.path.join(fx, "DupApp"))
    open(os.path.join(fx, "Directory.Build.props"), "w").write(
        '<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    open(os.path.join(fx, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    sd = os.path.join(ROOT, "tests", "fixtures", "SharedDeps")
    open(os.path.join(fx, "DupApp", "DupApp.csproj"), "w").write(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-ios</TargetFramework>
    <OutputType>Exe</OutputType>
    <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
    <RuntimeIdentifier>iossimulator-arm64</RuntimeIdentifier>
    <ApplicationId>dev.nbexp.dupapp</ApplicationId>
  </PropertyGroup>
  <ItemGroup>
    {SCENE_ITEMS}
    <PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
    <NativeBindingSwiftPackage Include="{os.path.relpath(os.path.join(sd, 'FeatureA'), os.path.join(fx, 'DupApp'))}" Products="FeatureA" Id="FeatureA" />
    <NativeBindingSwiftPackage Include="{os.path.relpath(os.path.join(sd, 'FeatureC'), os.path.join(fx, 'DupApp'))}" Products="FeatureC" Id="FeatureC" />
  </ItemGroup>
</Project>
""")
    open(os.path.join(fx, "DupApp", "Main.cs"), "w").write("System.Console.WriteLine(new FeatureCBinding.GammaService());\n")
    ev, _ = dbuild(os.path.join(fx, "DupApp", "DupApp.csproj"), "p5-4-duplicate-class")
    step("FeatureA + FeatureC (an embedded copy of SCToken outside the graph): NB1006, build stops before C# compile",
         ev["exitCode"] != 0 and any("NB1006" in e and "objc:SCToken" in e for e in ev["nbErrors"]) and not ev["coreCompileRan"], **ev)
    shutil.rmtree(fx, ignore_errors=True)

    # Mantis + KeychainAccess share nothing: two frameworks as before, no group
    dapp = os.path.join(DECL_SRC, "DeclaredApp", "DeclaredApp.csproj")
    shutil.rmtree(os.path.join(DECL, "DeclaredApp"), ignore_errors=True)
    ev, out = dbuild(dapp, "p5-5-no-overlap")
    dpath = os.path.join(DECL, "DeclaredApp", "bin", "Debug", IOS_TFM, "iossimulator-arm64", "DeclaredApp.app")
    fws = app_frameworks(dpath)
    step("Mantis + KeychainAccess (no shared code): one framework each, no group",
         ev["exitCode"] == 0 and ev["groupGenerations"] == 0 and len(ev["resolveRuns"]) == 1 and "bound together" not in out and fws == ["NBKeychainAccess.framework", "NBMantis.framework"],
         frameworks=fws, **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(dpath, "dev.nbexp.declaredapp", "p5-declaredapp-runtime")
        res["declaredRuntime"] = rt
        step("DeclaredApp on the simulator (no duplicate class)", rt.get("passed") and not [l for l in rt.get("lines", []) if "implemented in both" in l],
             lines=rt.get("lines"), reason=rt.get("reason"))
    shutil.rmtree(os.path.join(DECL, "DeclaredApp"), ignore_errors=True)
    package_step(step)
    return res


# ---------------------------------------------------------------------------------------------------------------
# P6: the build and cache layer after the review (docs/research/build-layer-hardening.md): lock file (A3), damaged
# cache entry (B1), path-free deterministic binding assemblies (B2), design-time state (B5), stale results and odd
# paths (B6), and the incremental AOT sequence. Uses its own cache (.work/nbcache-p6) and apps under .work/declared/p6.

LOCKAPP_MAIN_EMPTY = "Check.Done();\n"
LOCKAPP_MAIN_FULL = """using Foundation;
using UIKit;

UIApplication.Main(args, null, typeof(AppDelegate));

[Register("AppDelegate")]
public class AppDelegate : UIApplicationDelegate, ISceneApp
{
    public override UIWindow? Window { get; set; }

    public override bool FinishedLaunching(UIApplication app, NSDictionary? options) => true;

    public void SceneConnected(UIWindowScene scene)
    {
        Window = new UIWindow(scene) { RootViewController = new UIViewController() };
        Window.MakeKeyAndVisible();
        try
        {
            var k = KeychainAccessBinding.Keychain.CreateWithService("dev.nbexp.p6");
            Check.That("KeychainAccess binding usable", k != null);
        }
        catch (Exception e) { Check.Crash(e); }
        Check.Done();
    }
}
"""


def build_layer_step(booted, no_runtime):
    os.makedirs(DLOGS, exist_ok=True)
    res = {"ok": True, "steps": []}

    def step(name, ok, **ev):
        res["steps"].append(dict(name=name, ok=bool(ok), **ev))
        if not ok:
            res["ok"] = False
        say(f"P6 {name}: {'PASS' if ok else 'FAIL'}" + (f" ({ev['seconds']} s)" if "seconds" in ev else ""))

    def launch(app_path, bundle, name):
        if not booted[0]:
            simulator("boot")
            booted[0] = True
        result = os.path.join(DLOGS, name + ".json")
        run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_app.py"), UDID, app_path, bundle, result, "150"],
            log=os.path.join(DLOGS, name + ".log"), timeout=400)
        return json.load(open(result)) if os.path.exists(result) else {"passed": False, "reason": "runner produced no result", "lines": []}

    cache = os.path.join(WORK, "nbcache-p6")
    base = os.path.join(DECL, "p6")
    for d in (cache, base):
        shutil.rmtree(d, ignore_errors=True)
    os.makedirs(base)
    # the cache is inside a git repository of the run's own: one commit now, a second one before the entry is generated
    # again (scratch_commit)
    rev_a = scratch_commit(cache, "first generation")
    open(os.path.join(base, "Directory.Build.props"), "w").write(
        '<Project>\n  <Import Project="%s" />\n  <PropertyGroup><NativeBindingCacheDir>%s</NativeBindingCacheDir></PropertyGroup>\n</Project>\n'
        % (os.path.join(DECL_SRC, "Directory.Build.props"), cache))
    open(os.path.join(base, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    check_cs = os.path.join(DECL_SRC, "DeclaredApp", "Check.cs")

    def make_app(dirname, name, decl, main, extra_items=""):
        d = os.path.join(base, dirname)
        os.makedirs(d, exist_ok=True)
        open(os.path.join(d, name + ".csproj"), "w").write(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0-ios</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ImplicitUsings>true</ImplicitUsings>
    <SupportedOSPlatformVersion>17.0</SupportedOSPlatformVersion>
    <RuntimeIdentifier>iossimulator-arm64</RuntimeIdentifier>
    <ApplicationId>dev.nbexp.{name.lower()}</ApplicationId>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="{check_cs}" />
    {SCENE_ITEMS}
    {decl}
    {extra_items}
  </ItemGroup>
</Project>
""")
        open(os.path.join(d, "Main.cs"), "w").write(main)
        return os.path.join(d, name + ".csproj")

    pkg = '<PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />'
    kc = '<NativeBindingSwiftPackage Include="https://github.com/kishikawakatsumi/KeychainAccess" Version="4.2.2" Products="KeychainAccess" Id="KeychainAccess" />'
    lock_app = make_app("LockApp", "LockApp", pkg + "\n    " + kc, LOCKAPP_MAIN_FULL)
    lock_file = os.path.join(base, "LockApp", "NativeBinding.lock.json")
    lock_out = os.path.join(DECL, "LockApp")
    shutil.rmtree(lock_out, ignore_errors=True)

    # A3: no lock -> the graph is resolved, the build writes the lock with the revisions; the warm build uses it
    ev, out = dbuild(lock_app, "p6-1-lock-written")
    lk = json.load(open(lock_file)) if os.path.exists(lock_file) else {}
    # the Swift package pins are the section "ios" of the project's lock file (the Android side has its own section)
    pins = (((lk.get("ios") or {}).get("declarations") or {}).get("KeychainAccess") or {}).get("pins") or []
    step("no lock file: the graph is resolved and the lock written with every pin's revision",
         ev["exitCode"] == 0 and len(pins) == 1 and pins[0].get("identity") == "keychainaccess" and re.fullmatch(r"[0-9a-f]{40}", pins[0].get("revision", "")) is not None,
         pins=pins, **ev)
    good_lock = open(lock_file).read() if os.path.exists(lock_file) else ""
    ev, _ = dbuild(lock_app, "p6-2-lock-warm")
    step("second build with the lock: cache hit, no process", ev["exitCode"] == 0 and ev["hits"] == 1 and not ev["processStarts"], **ev)

    # B2: binding assemblies without paths, user name or PDB; the same key gives the same bytes
    user = toolchain.leak_user()
    dlls = sorted(glob_files(cache, "*.Binding.dll") + glob_files(NBCACHE, "*.Binding.dll"))
    leaks = {}
    for f in dlls:
        txt = subprocess.run(["strings", "-a", f], capture_output=True, text=True).stdout
        bad = sorted({l.strip()[:120] for l in txt.splitlines() if user in l or "/private/" in l or "/tmp/" in l or ".pdb" in l.lower() or USERS_DIR in l})
        if bad:
            leaks[os.path.relpath(f, WORK)] = bad[:3]
    import zipfile
    zips = sorted(glob_files(cache, "*.Binding.resources.zip") + glob_files(NBCACHE, "*.Binding.resources.zip"))
    debug_leaks = {}
    def built_for_debug(entry):
        """The native configuration of a cache entry: its key says it; a group entry's key names its members' keys
        (Id and hash), each of which says it. Unknown counts as Release, so that it is gated."""
        key = os.path.join(entry, "key.txt")
        if not os.path.exists(key):
            return False
        text = open(key).read()
        if "\nconfiguration=Debug\n" in text:
            return True
        members = re.findall(r"^member=(\S+) ([0-9a-f]{64})$", text, re.M)
        member_keys = [os.path.join(os.path.dirname(entry), f"{i}-{h[:20]}", "key.txt") for i, h in members]
        return bool(members) and all(os.path.exists(k) and "\nconfiguration=Debug\n" in open(k).read() for k in member_keys)

    for f in zips:
        debug = built_for_debug(os.path.dirname(os.path.dirname(f)))
        with zipfile.ZipFile(f) as z:
            for n in z.namelist():
                if n.endswith("/"):
                    continue
                data = z.read(n)
                if user.encode() in data or b"/private/" in data or USERS_DIR.encode() in data:
                    (debug_leaks if debug else leaks).setdefault(os.path.relpath(f, WORK), []).append(n)
    # Debug-configuration frameworks (built for the app's Debug configuration only, never for Release) may name the
    # build directory in messages the compiler synthesizes at -Onone (unimplemented initializers); recorded, not gated
    step("binding assemblies, and the framework payloads of Release entries, in the caches: no user name, absolute path or PDB reference",
         dlls and zips and not leaks, assemblies=len(dlls), payloads=len(zips), leaks=leaks, debugConfigurationLeaks=debug_leaks)

    # B1: a cache entry that lost its framework payload is not a hit; it is generated again (the same bytes)
    entries = cache_entries_named("KeychainAccess-", cache)
    zip_f = os.path.join(entries[0], "lib", "KeychainAccess.Binding.resources.zip") if entries else ""
    dll_f = os.path.join(entries[0], "lib", "KeychainAccess.Binding.dll") if entries else ""
    before = {f: sha256(f) for f in (zip_f, dll_f) if f and os.path.exists(f)}
    before_zip = zip_contents(zip_f) if zip_f and os.path.exists(zip_f) else None
    if zip_f and os.path.exists(zip_f):
        os.remove(zip_f)
    shutil.rmtree(lock_out, ignore_errors=True)
    rev_b = scratch_commit(cache, "second generation")
    ev, out = dbuild(lock_app, "p6-3-damaged-entry")
    fws = app_frameworks(os.path.join(lock_out, "bin", "Debug", IOS_TFM, "iossimulator-arm64", "LockApp.app"))
    after = {f: sha256(f) for f in (zip_f, dll_f) if f and os.path.exists(f)}
    after_zip = zip_contents(zip_f) if zip_f and os.path.exists(zip_f) else None
    step("entry without its .resources.zip: reported unusable, generated again, framework in the app",
         ev["exitCode"] == 0 and "is not usable (missing lib/KeychainAccess.Binding.resources.zip)" in out and fws == ["NBKeychainAccess.framework"],
         frameworks=fws, **ev)
    step("regenerated entry: binding assembly byte-identical, every file in .resources.zip (framework) byte-identical (other temporary directory and process)",
         dll_f in before and before.get(dll_f) == after.get(dll_f) and before_zip is not None and before_zip == after_zip,
         dll=[before.get(dll_f, "")[:16], after.get(dll_f, "")[:16]], zipFiles=len(before_zip or {}),
         zipArchiveBytesIdentical=before.get(zip_f) == after.get(zip_f))
    control, csecs = sdk_default_names_commit(cache, rev_b, os.path.join(DLOGS, "p6-3b-sdk-default-control.log"))
    step("recorded: the two generations were made at two commits of the repository the cache is in, and a plain class library built "
         "there names its commit (the SDK's default)",
         rev_a and rev_b and rev_a != rev_b and control, commits=[rev_a[:12], rev_b[:12]], plainLibraryNamesCommit=control, seconds=csecs)
    known = [rev_a, rev_b, checkout_commit()]
    # the assemblies this run wrote: all of them after a clean start; with --only the shared cache may also hold entries
    # of an earlier run (made by another build of the tool, so they say nothing about this one), counted and not gated
    p6_dlls = sorted(glob_files(cache, "*.Binding.dll"))
    naming, left_naming, written = {}, 0, 0
    for f in p6_dlls + sorted(glob_files(NBCACHE, "*.Binding.dll")):
        mine = os.path.getmtime(f) >= RUN_T0
        written += mine
        n = named_commits(open(f, "rb").read(), known)
        if n and mine:
            naming[os.path.relpath(f, WORK)] = n
        elif n:
            left_naming += 1
    step("no binding assembly this run wrote to the caches names a commit (of the cache's repository or of this checkout)",
         rev_a and rev_b and p6_dlls and all(os.path.getmtime(f) >= RUN_T0 for f in p6_dlls) and not naming,
         assemblies=written, naming=dict(sorted(naming.items())[:10]), namingCount=len(naming), leftByEarlierRunsNamingACommit=left_naming)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(os.path.join(lock_out, "bin", "Debug", IOS_TFM, "iossimulator-arm64", "LockApp.app"), "dev.nbexp.lockapp", "p6-lockapp-runtime")
        step("LockApp on the simulator after the regeneration", rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))

    # A3: a lock whose pin cannot be used: locked mode fails (NB1007), update mode re-resolves and rewrites the lock
    bad = good_lock
    for p_ in pins:
        bad = bad.replace(p_.get("revision", "-"), "0000000000000000000000000000000000000001")
    open(lock_file, "w").write(bad)
    ev, _ = dbuild(lock_app, "p6-4-lock-locked-bad", extra=["-p:NativeBindingLockMode=locked"])
    step("locked mode, lock pins a revision that does not exist: NB1007, nothing cached, lock untouched",
         ev["exitCode"] != 0 and any("NB1007" in e for e in ev["nbErrors"]) and open(lock_file).read() == bad, **ev)
    ev, out = dbuild(lock_app, "p6-5-lock-update-bad")
    step("update mode, same lock: re-resolved, the lock rewritten to the resolvable revision",
         ev["exitCode"] == 0 and "no longer fit" in out and open(lock_file).read() == good_lock, **ev)
    stale = json.loads(good_lock)
    stale["ios"]["declarations"]["KeychainAccess"]["declaration"] = stale["ios"]["declarations"]["KeychainAccess"]["declaration"].replace("4.2.2", "4.2.1")
    open(lock_file, "w").write(json.dumps(stale, indent=2))
    ev, _ = dbuild(lock_app, "p6-6-lock-stale-locked", extra=["-p:NativeBindingLockMode=locked"])
    step("locked mode, lock made for another version of the declaration: NB1007",
         ev["exitCode"] != 0 and any("NB1007" in e and "made for" in e for e in ev["nbErrors"]), **ev)
    os.remove(lock_file)
    ev, _ = dbuild(lock_app, "p6-7-lock-missing-locked", extra=["-p:NativeBindingLockMode=locked"])
    step("locked mode without a lock file: NB1007", ev["exitCode"] != 0 and any("NB1007" in e and "no lock file" in e for e in ev["nbErrors"]), **ev)
    open(lock_file, "w").write(good_lock)

    # B5: a design-time build after a real one leaves the real build's result files alone
    real_state = os.path.join(lock_out, "obj", "Debug", IOS_TFM, "iossimulator-arm64", "nativebinding")
    ev, _ = dbuild(lock_app, "p6-8-real-before-dtb")
    snap = {f: open(os.path.join(real_state, f)).read() for f in ("references.txt", "messages.txt", "errors.txt") if os.path.exists(os.path.join(real_state, f))}
    mt = {f: os.stat(os.path.join(real_state, f)).st_mtime_ns for f in snap}
    code, _, secs = run([DOTNET, "msbuild", lock_app, "-nologo", "-t:ResolveAssemblyReferences", "-p:DesignTimeBuild=true",
                         "-p:NativeBindingCacheDir=" + os.path.join(WORK, "nbcache-empty-p6")], log=os.path.join(DLOGS, "p6-9-dtb.log"))
    same = all(open(os.path.join(real_state, f)).read() == snap[f] and os.stat(os.path.join(real_state, f)).st_mtime_ns == mt[f] for f in snap)
    dt_refs = os.path.join(real_state, "design-time", "references.txt")
    step("design-time build (empty cache) next to a real one: its results go to nativebinding/design-time, the real ones are untouched",
         code == 0 and len(snap) == 3 and same and os.path.exists(dt_refs) and open(dt_refs).read() == "" and "KeychainAccess" in snap.get("references.txt", ""),
         seconds=secs)
    shutil.rmtree(os.path.join(WORK, "nbcache-empty-p6"), ignore_errors=True)

    # B6: nbtool that cannot start: NB1000, not the previous run's results
    ev, out = dbuild(lock_app, "p6-10-no-dotnet", extra=["-p:NativeBindingDotnet=nonexistent-dotnet"])
    step("NativeBindingDotnet that does not exist: NB1000 naming it, no binding reference from the previous run",
         ev["exitCode"] != 0 and any("NB1000" in e and "nonexistent-dotnet" in e for e in ev["nbErrors"]) and not ev["coreCompileRan"], **ev)

    # B6: a project directory with characters the shell would expand, a local package with a space in its path
    odd = os.path.join(base, "odd $HOME `id` dir")
    os.makedirs(odd)
    shutil.copytree(os.path.join(ROOT, "tests", "fixtures", "MiniPkg"), os.path.join(odd, "Mini Pkg"))
    odd_app = make_app(os.path.join("odd $HOME `id` dir", "OddApp"), "OddApp",
                       pkg + '\n    <NativeBindingSwiftPackage Include="../Mini Pkg" Products="Mini" Id="Mini" />',
                       "System.Console.WriteLine(new MiniBinding.Engine().Shade);\nCheck.Done();\n")
    ev, out = dbuild(odd_app, "p6-11-odd-path")
    args_txt = os.path.join(DECL, "OddApp", "obj", "Debug", IOS_TFM, "iossimulator-arm64", "nativebinding", "args.txt")
    step("project path with $, backtick and spaces: built, the path reaches nbtool unexpanded",
         ev["exitCode"] == 0 and ev["misses"] == 1 and os.path.exists(args_txt) and "odd $HOME `id` dir" in open(args_txt).read(), **ev)
    shutil.rmtree(os.path.join(DECL, "OddApp"), ignore_errors=True)

    # SwiftPM resource bundles at the app root (vendor binaries look only there) and through Bundle.module, for a declared
    # package, a packed NuGet package and, as a control, a plain ProjectReference to the generated binding project
    # (library resources); each also after "first build fails in C# compilation, next build succeeds"
    res_main = open(os.path.join(DECL_SRC, "AppResApp", "Main.cs")).read()
    res_decl = pkg + '\n    <NativeBindingSwiftPackage Include="%s" Products="AppRootRes" Id="AppRootRes" />' % os.path.join(ROOT, "tests", "fixtures", "AppRootRes")
    broken = "\nclass NbBroken { void F() { undefinedSymbol(); } }\n"
    docs = {}

    def resource_run(variant, decl, extra_files=None):
        """Clean build that fails in C#, then the fixed build; the app must still have its resources."""
        proj = make_app(variant, variant, decl, res_main + broken)
        for name, text in (extra_files or {}).items():
            open(os.path.join(base, variant, name), "w").write(text)
        shutil.rmtree(os.path.join(DECL, variant), ignore_errors=True)
        e1, _ = dbuild(proj, f"p6-r-{variant}-1-fails")
        open(os.path.join(base, variant, "Main.cs"), "w").write(res_main)
        e2, _ = dbuild(proj, f"p6-r-{variant}-2-fixed")
        app = os.path.join(DECL, variant, "bin", "Debug", IOS_TFM, "iossimulator-arm64", variant + ".app")
        has = os.path.isdir(os.path.join(app, "AppRootRes_AppRootRes.bundle"))
        rt = launch(app, "dev.nbexp." + variant.lower(), f"p6-r-{variant}-runtime") if e2["exitCode"] == 0 and not no_runtime else None
        docs[variant] = os.path.exists(os.path.join(DECL, variant, "bin", "Debug", IOS_TFM, "iossimulator-arm64", "AppRootRes.Binding.xml"))
        shutil.rmtree(os.path.join(DECL, variant), ignore_errors=True)
        return e1, e2, has, rt

    e1, e2, has, rt = resource_run("ResDeclared", res_decl)
    step("declared package: after a first build that fails in C#, the fixed build has the bundle at the app root; on the simulator it is found there and through Bundle.module",
         e1["exitCode"] != 0 and e2["exitCode"] == 0 and has and (no_runtime or (rt or {}).get("passed")),
         lines=(rt or {}).get("lines"), reason=(rt or {}).get("reason"))
    res_entries = cache_entries_named("AppRootRes-", cache)
    xml = os.path.join(res_entries[0], "lib", "AppRootRes.Binding.xml") if res_entries else ""
    members = open(xml).read().count("<member name=") if xml and os.path.exists(xml) else 0
    step("XML documentation: in the cache entry next to the binding assembly (with the Swift doc comments) and copied with the reference into the app's output",
         members > 0 and docs.get("ResDeclared"), documentedMembers=members)
    # control: the generated binding project referenced directly, its bundles as library resources (iOS SDK pipeline)
    gen_out = os.path.join(WORK, "p6-gen-AppRootRes")
    shutil.rmtree(gen_out, ignore_errors=True)
    run([DOTNET, TOOL, "generate", "--id", "AppRootRes", "--products", "AppRootRes", "--path", os.path.join(ROOT, "tests", "fixtures", "AppRootRes"),
         "--out", os.path.join(gen_out, "out"), "--work", os.path.join(gen_out, "work"), "--configuration", "Debug"], log=os.path.join(DLOGS, "p6-r-generate.log"))
    c1, c2, chas, crt = resource_run("ResPlain", '<ProjectReference Include="%s" />' % os.path.join(gen_out, "out", "binding", "AppRootRes.Binding.csproj"))
    res["resourceControl"] = {"bundleInApp": chas, "passed": (crt or {}).get("passed"), "reason": (crt or {}).get("reason")}
    step("control, recorded (not ours): a plain ProjectReference to the generated binding project, same sequence (library resources of the iOS SDK)",
         c2["exitCode"] == 0, bundleInApp=chas, runtimePassed=(crt or {}).get("passed"))
    shutil.rmtree(gen_out, ignore_errors=True)
    # NuGet package of the AppRootRes entry, consumed with a PackageReference, same sequence
    rpacked = os.path.join(WORK, "packed-res")
    shutil.rmtree(rpacked, ignore_errors=True)
    code, _, secs = run([DOTNET, TOOL, "pack", "--entry", res_entries[0] if res_entries else "missing", "--package-id", "NativeBindingSample.AppRootRes",
                         "--version", "1.0.0", "--out", rpacked, "--dotnet", DOTNET, "--allow-missing-license"], log=os.path.join(DLOGS, "p6-r-pack.log"))
    shutil.rmtree(os.path.join(DECL, "packages", "nativebindingsample.approotres"), ignore_errors=True)
    nuget_cfg = f"""<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="packed" value="{rpacked}" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="packed"><package pattern="NativeBindingSample.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"""
    n1, n2, nhas, nrt = resource_run("ResPacked", '<PackageReference Include="NativeBindingSample.AppRootRes" Version="1.0.0" />', {"nuget.config": nuget_cfg})
    step("NuGet package (nbtool pack): same sequence, bundle at the app root from the package's build targets, found on the simulator",
         code == 0 and n1["exitCode"] != 0 and n2["exitCode"] == 0 and nhas and (no_runtime or (nrt or {}).get("passed")),
         lines=(nrt or {}).get("lines"), reason=(nrt or {}).get("reason"))

    # the incremental AOT sequence (build without using the binding, then with it): NativeBinding next to a plain
    # Reference to the same assembly, so that a difference would show up as ours
    outcomes = {}
    entry_dll = os.path.join(cache_entries_named("KeychainAccess-", cache)[0], "lib", "KeychainAccess.Binding.dll") if cache_entries_named("KeychainAccess-", cache) else ""
    for variant, items in (("AotDeclared", pkg + "\n    " + kc), ("AotPlain", f'<Reference Include="{entry_dll}" />')):
        proj = make_app(variant, variant, items, LOCKAPP_MAIN_EMPTY)
        if variant == "AotDeclared":
            shutil.copy(lock_file, os.path.join(base, variant, "NativeBinding.lock.json"))
        shutil.rmtree(os.path.join(DECL, variant), ignore_errors=True)
        e1, _ = dbuild(proj, f"p6-12-{variant}-1")
        open(os.path.join(base, variant, "Main.cs"), "w").write(LOCKAPP_MAIN_FULL)
        e2, _ = dbuild(proj, f"p6-12-{variant}-2")
        if no_runtime or e1["exitCode"] != 0 or e2["exitCode"] != 0:
            outcomes[variant] = {"built": e1["exitCode"] == 0 and e2["exitCode"] == 0, "ran": None}
            continue
        rt = launch(os.path.join(DECL, variant, "bin", "Debug", IOS_TFM, "iossimulator-arm64", variant + ".app"), "dev.nbexp." + variant.lower(), f"p6-12-{variant}-runtime")
        outcomes[variant] = {"built": True, "ran": bool(rt.get("passed")), "lines": rt.get("lines"), "reason": rt.get("reason")}
        shutil.rmtree(os.path.join(DECL, variant), ignore_errors=True)
    # packing (prototype): the KeychainAccess entry as a NuGet package, consumed with a plain PackageReference
    packed = os.path.join(WORK, "packed")
    shutil.rmtree(packed, ignore_errors=True)
    kc_entries = cache_entries_named("KeychainAccess-", cache)
    code, pout, secs = run([DOTNET, TOOL, "pack", "--entry", kc_entries[0] if kc_entries else "missing", "--package-id", "NativeBindingSample.KeychainAccess",
                            "--version", "4.2.2", "--out", packed, "--dotnet", DOTNET], log=os.path.join(DLOGS, "p6-13-pack.log"))
    nupkg = os.path.join(packed, "NativeBindingSample.KeychainAccess.4.2.2.nupkg")
    contents = []
    if os.path.exists(nupkg):
        import zipfile
        contents = sorted(n for n in zipfile.ZipFile(nupkg).namelist() if not n.startswith(("_rels", "package/", "[Content")))
    step("nbtool pack: the KeychainAccess entry as a .nupkg (assembly, framework payload, licence, README)",
         code == 0 and any(re.fullmatch(r"lib/" + re.escape(IOS_TFM) + r"\d+\.\d+/KeychainAccess\.Binding\.dll", c) for c in contents)
         and any(re.fullmatch(r"lib/" + re.escape(IOS_TFM) + r"\d+\.\d+/KeychainAccess\.Binding\.resources\.zip", c) for c in contents)
         and any(c.startswith("licenses/") for c in contents), seconds=secs, contents=contents)
    # the same entry packed with the output folder inside the cache's repository: the package is not built from the
    # repository its output folder is in, so neither package names one (the nuspec had <repository commit="..." />)
    in_repo = os.path.join(cache, "packed-in-repo")
    shutil.rmtree(in_repo, ignore_errors=True)
    code2, _, secs2 = run([DOTNET, TOOL, "pack", "--entry", kc_entries[0] if kc_entries else "missing", "--package-id", "NativeBindingSample.KeychainAccess",
                           "--version", "4.2.2", "--out", in_repo, "--dotnet", DOTNET], log=os.path.join(DLOGS, "p6-13b-pack-in-repo.log"))
    pack_naming = {}
    packages = {"packed": nupkg, "packed-in-repo": os.path.join(in_repo, "NativeBindingSample.KeychainAccess.4.2.2.nupkg")}
    for label, f in packages.items():
        if not os.path.exists(f):
            pack_naming[label] = ["no package"]
            continue
        with zipfile.ZipFile(f) as z:
            for n in z.namelist():
                data = z.read(n)
                found = named_commits(data, known)
                if n.endswith(".nuspec"):
                    found += sorted(set(re.findall(r"<repository[^>]*>", data.decode("utf-8", "replace"))))
                if found:
                    pack_naming.setdefault(label, []).append(n + ": " + ", ".join(found)[:160])
    shutil.rmtree(in_repo, ignore_errors=True)
    step("nbtool pack, also with the output folder inside the cache's repository: neither package names a repository or a commit",
         code == 0 and code2 == 0 and control and not pack_naming, seconds=secs2, naming=pack_naming)
    consumer_dir = os.path.join(base, "PackConsumer")
    consumer = make_app("PackConsumer", "PackConsumer", '<PackageReference Include="NativeBindingSample.KeychainAccess" Version="4.2.2" />', LOCKAPP_MAIN_FULL)
    open(os.path.join(consumer_dir, "nuget.config"), "w").write(f"""<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="packed" value="{packed}" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="packed"><package pattern="NativeBindingSample.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
""")
    shutil.rmtree(os.path.join(DECL, "packages", "nativebindingsample.keychainaccess"), ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "PackConsumer"), ignore_errors=True)
    ev, out = dbuild(consumer, "p6-14-pack-consumer")
    capp = os.path.join(DECL, "PackConsumer", "bin", "Debug", IOS_TFM, "iossimulator-arm64", "PackConsumer.app")
    cfws = app_frameworks(capp)
    step("an app with only a PackageReference to that package: no NativeBinding target, no xcodebuild, framework embedded",
         ev["exitCode"] == 0 and not ev["resolveRuns"] and ev["xcodebuildMentions"] == 0 and cfws == ["NBKeychainAccess.framework"],
         frameworks=cfws, **ev)
    if ev["exitCode"] == 0 and not no_runtime:
        rt = launch(capp, "dev.nbexp.packconsumer", "p6-14-pack-consumer-runtime")
        step("PackConsumer on the simulator", rt.get("passed"), lines=rt.get("lines"), reason=rt.get("reason"))
    shutil.rmtree(os.path.join(DECL, "PackConsumer"), ignore_errors=True)

    res["aotSequence"] = outcomes
    same_outcome = outcomes.get("AotDeclared", {}).get("ran") == outcomes.get("AotPlain", {}).get("ran") and outcomes.get("AotPlain", {}).get("built")
    step("incremental AOT sequence: NativeBinding behaves like a plain Reference to the same assembly (outcome recorded, see aotSequence)",
         same_outcome if not no_runtime else True, outcomes={k: {kk: vv for kk, vv in v.items() if kk != "lines"} for k, v in outcomes.items()})
    shutil.rmtree(lock_out, ignore_errors=True)
    package_step(step)
    return res


def glob_files(root, pattern):
    import fnmatch
    r = []
    for dp, _, fs in os.walk(root):
        r += [os.path.join(dp, f) for f in fs if fnmatch.fnmatch(f, pattern)]
    return r


def zip_contents(path):
    """name -> SHA-256 of every file in a zip (entry times are the generation's file times; the contents are compared)."""
    import hashlib, zipfile
    with zipfile.ZipFile(path) as z:
        return {n: hashlib.sha256(z.read(n)).hexdigest() for n in sorted(z.namelist()) if not n.endswith("/")}


def sha256(path):
    import hashlib
    return hashlib.sha256(open(path, "rb").read()).hexdigest()


# A git repository of the run's own around a cache directory. What is generated must not depend on the repository it is
# generated in: on 2026-11-30 a commit made in this checkout between two generations of one entry changed the binding
# assembly (the .NET SDK asks git for the commit and appends it to the informational version, "1.0.0+<commit>"; every
# binding assembly of both platforms carried one, and the packages of nbtool pack named it in their nuspec). With a
# repository of its own the check does not depend on this tree being a git checkout (a parallel copy is not one) or on
# what happens to the checkout during the run.
GIT_ENV = dict(ENV, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_SYSTEM=os.devnull, GIT_CONFIG_NOSYSTEM="1", GIT_TERMINAL_PROMPT="0")


def scratch_commit(repo, message):
    """One more (empty) commit in the run's own git repository at <repo>, which is created when it is not one yet.
    Returns the commit id, "" when git failed. Every call names the repository's own .git and work tree, so git never
    searches the parent directories (it would find this checkout), and nothing of the user's or the system's git
    configuration is read: no hooks, no signing, a made-up identity."""
    os.makedirs(repo, exist_ok=True)
    git_dir = os.path.join(repo, ".git")
    if not os.path.isdir(git_dir):
        subprocess.run(["git", "init", "-q", repo], env=GIT_ENV, capture_output=True, text=True)
    if not os.path.isfile(os.path.join(git_dir, "HEAD")):
        return ""
    base = ["git", "--git-dir=" + git_dir, "--work-tree=" + repo, "-c", "user.name=nb-verify", "-c", "user.email=nb-verify@example.invalid",
            "-c", "commit.gpgsign=false", "-c", "core.hooksPath=" + os.devnull]
    if subprocess.run(base + ["commit", "-q", "--allow-empty", "-m", message], env=GIT_ENV, capture_output=True, text=True).returncode != 0:
        return ""
    rev = subprocess.run(base + ["rev-parse", "HEAD"], env=GIT_ENV, capture_output=True, text=True).stdout.strip()
    return rev if re.fullmatch(r"[0-9a-f]{40}", rev) else ""


def checkout_commit():
    """The commit this tree is at when it is a git checkout, else "" (read only)."""
    if not os.path.exists(os.path.join(ROOT, ".git")):
        return ""
    rev = subprocess.run(["git", "-C", ROOT, "rev-parse", "HEAD"], env=GIT_ENV, capture_output=True, text=True).stdout.strip()
    return rev if re.fullmatch(r"[0-9a-f]{40}", rev) else ""


def named_commits(data, commits=()):
    """What in a file's bytes names a source revision: the suffix the SDK appends to an informational version
    (x.y.z+<40 hex digits>), or one of the given commit ids as UTF-8 or UTF-16. Sorted, shortened for the report."""
    found = {m.decode()[:20] for m in re.findall(rb"\d+\.\d+\.\d+\+[0-9a-f]{40}", data)}
    for c in commits:
        if c and (c.encode() in data or c.encode("utf-16-le") in data):
            found.add(c[:12])
    return sorted(found)


def sdk_default_names_commit(repo, commit, log):
    """The control of the checks that find no commit in a generated file: a plain class library built inside <repo>
    does carry <commit> (the SDK's default). False means the SDK does not see that repository, and then finding no
    commit in our files would prove nothing. Returns (carries it, seconds)."""
    d = os.path.join(repo, "sdk-default-control")
    shutil.rmtree(d, ignore_errors=True)
    os.makedirs(d)
    for f in ("Directory.Build.props", "Directory.Build.targets"):
        open(os.path.join(d, f), "w").write("<Project />\n")
    open(os.path.join(d, "Plain.csproj"), "w").write(
        '<Project Sdk="Microsoft.NET.Sdk">\n  <PropertyGroup><TargetFramework>%s</TargetFramework></PropertyGroup>\n</Project>\n' % NET)
    open(os.path.join(d, "Plain.cs"), "w").write("public class Plain { }\n")
    code, _, secs = run([DOTNET, "build", os.path.join(d, "Plain.csproj"), "-nologo", "-v:q"], log=log, timeout=900)
    dlls = glob_files(os.path.join(d, "bin"), "Plain.dll")
    carries = code == 0 and bool(dlls) and bool(commit) and commit.encode() in open(dlls[0], "rb").read()
    shutil.rmtree(d, ignore_errors=True)
    return carries, secs


# ---------------------------------------------------------------------------------------------------------------
# --sdks: the binary / Objective-C SDKs (reference/measurement/tools/corpus-binary.json) and the vendor SDKs of the corpus
# extension (corpus-extra.json; entries marked notMeasured are left out). Vendor binaries: compiled and linked into the
# wrapper and the binding here, never installed on or launched in the simulator by this step (the vendor apps of
# tests/declared/vendor, run by scripts/verify_vendor.py, do that with made-up keys). One SDK at a time; the work
# directory is deleted after each and the large outputs (xcframeworks, binding build output) too, keeping report and logs.

SDK_MIN_FREE_GB = {"Firebase": 4.0}
SDK_DEFAULT_MIN_FREE_GB = 2.0
SDK_STOP_FREE_GB = 1.0


def free_gb():
    return shutil.disk_usage(ROOT).free / 1e9


def sdk_step():
    import threading
    tools = os.path.join(ROOT, "reference", "measurement", "tools")
    corpus = json.load(open(os.path.join(tools, "corpus-binary.json")))
    corpus += [lib for lib in json.load(open(os.path.join(tools, "corpus-extra.json")))["ios"]["libraries"] if lib.get("url") and not lib.get("notMeasured")]
    results = []
    for lib in corpus:
        lid = lib["id"]
        need = SDK_MIN_FREE_GB.get(lid, SDK_DEFAULT_MIN_FREE_GB)
        free = free_gb()
        if free < need:
            say(f"{lid}: not run: disk ({free:.1f} GB free, {need} GB needed)")
            results.append({"id": lid, "version": lib["version"], "notRun": f"disk: {free:.1f} GB free, {need} GB needed"})
            continue
        work = os.path.join(WORK, "libs", lid, "work")
        stop, low = threading.Event(), [free]

        def guard():
            while not stop.wait(10):
                f = free_gb()
                low[0] = min(low[0], f)
                if f < SDK_STOP_FREE_GB:
                    say(f"{lid}: disk guard: {f:.2f} GB free, stopping the build")
                    subprocess.run(["pkill", "-f", work], capture_output=True)
                    low.append("killed")
                    return
        th = threading.Thread(target=guard, daemon=True)
        th.start()
        try:
            entry = generate(dict(lib, kind=lib.get("kind", "binary-sdk")))
        finally:
            stop.set()
            th.join()
        entry["lowestFreeGB"] = round(low[0], 2)
        if "killed" in low:
            entry["notRun"] = f"stopped by the disk guard (free space below {SDK_STOP_FREE_GB} GB)"
        out = os.path.join(WORK, "libs", lid, "out")
        for d in [os.path.join(out, x) for x in os.listdir(out) if x.endswith(".xcframework")] if os.path.isdir(out) else []:
            shutil.rmtree(d, ignore_errors=True)
        for d in ("bin", "obj"):
            shutil.rmtree(os.path.join(out, "binding", d), ignore_errors=True)
        results.append(entry)
    return results


ANDROID = os.path.join(WORK, "android")


def android_step(no_runtime):
    """A: Maven declarations of our own code (NativeBindingMavenDependency) built and, when the emulator is available, run."""
    alogs = os.path.join(ANDROID, "logs")
    os.makedirs(alogs, exist_ok=True)
    res = {"ok": True, "steps": []}

    def step(name, ok, **ev):
        res["steps"].append(dict(name=name, ok=bool(ok), **ev))
        if not ok:
            res["ok"] = False
        say(f"A {name}: {'PASS' if ok else 'FAIL'}" + (f" ({ev['seconds']} s)" if "seconds" in ev else ""))

    def abuild(proj, name, extra=()):
        # The lock file (NativeBinding.lock.json, next to the project by default) under .work/ for the Android steps: a
        # clean run then proves that the first restore writes it, and the samples' folders stay as they are. The iOS
        # samples keep theirs next to the project (committed pins).
        extra = list(extra)
        if not any(e.startswith("-p:NativeBindingLockFile=") for e in extra):
            extra.append("-p:NativeBindingLockFile=" + os.path.join(DECL, os.path.splitext(os.path.basename(proj))[0], "NativeBinding.lock.json"))
        code, out, secs = run([DOTNET, "build", proj, "-nologo", "-v:n"] + extra, log=os.path.join(alogs, name + ".log"), timeout=3600)
        note_package(proj)
        lines = sorted({l.strip() for l in out.splitlines() if "NativeBinding:" in l})
        ev = {"exitCode": code, "seconds": secs, "log": os.path.relpath(os.path.join(alogs, name + ".log"), ROOT),
              "misses": sum("cache miss" in l for l in lines), "hits": sum("cache hit" in l for l in lines),
              "processStarts": [l[len("NativeBinding: start "):][:120] for l in lines if l.startswith("NativeBinding: start ")],
              "nbErrors": sorted({re.sub(r"^.*?(error NB\d+:)", r"\1", l.strip())[:600] for l in out.splitlines() if re.search(r"error NB\d+:", l)}),
              "messages": [l[:400] for l in lines if re.match(r"NativeBinding: \w+: \d+ of \d+ members usable", l)][:4]}
        return ev, out

    code, out, secs = run([sys.executable, "-I", "tests/fixtures/MavenRepo/build_repo.py", os.path.join(ANDROID, "m2-fixture"), os.path.join(ANDROID, "m2-fixture-work"), "--control"],
                          log=os.path.join(alogs, "maven-repo.log"))
    step("our own Maven repository built with javac (dev.nbexp.fixture:core, :greeter, :coroutines, :procbait, :baited)", code == 0, seconds=secs)
    if code != 0:
        return res
    # positive control for the annotation processor checks below: the fixture's processor does run under plain javac
    step("control: javac without -proc:none runs the annotation processor registered in dev.nbexp.fixture:procbait",
         "control: javac without -proc:none ran the processor: yes" in out, line=next((l for l in out.splitlines() if l.startswith("control:")), ""))
    # packed again every time (about two seconds): a feed left by an earlier run may hold an older NativeBinding.Build,
    # and a partial run (--only android) would test that instead of this tree (found 2026-11-29)
    code, secs = repack_feed(os.path.join(alogs, "pack.log"))
    step("pack NativeBinding.Build into .work/feed", code == 0, seconds=secs)
    android_cache = os.path.join(NBCACHE, "android")
    shutil.rmtree(android_cache, ignore_errors=True)
    app = os.path.join(DECL_SRC, "AndroidDeclaredApp", "AndroidDeclaredApp.csproj")
    shutil.rmtree(os.path.join(DECL, "AndroidDeclaredApp"), ignore_errors=True)
    ev, out = abuild(app, "a1-cold")
    if ev["exitCode"] != 0 and "error NB2009" in out:
        # the first build restored Microsoft packages with MSBuild build files, which only the next build imports
        step("Android app, first build: Microsoft packages restored, NB2009 asks for one more build", True, **ev)
        ev, _ = abuild(app, "a1b-second")
    step("Android app, two NativeBindingMavenDependency items: the build generates the bindings", ev["exitCode"] == 0 and ev["misses"] >= 1, **ev)
    res["reports"] = {}
    for bid in ("Greeter", "Coroutines"):
        report = os.path.join(DECL, "AndroidDeclaredApp", "obj", "Debug", ANDROID_TFM, "android-arm64", "nativebinding", bid, "report.json")
        if os.path.exists(report):
            r = json.load(open(report))
            res["reports"][bid] = {"members": r.get("members"), "facades": r.get("facades"), "asyncWrappers": r.get("asyncWrappers"),
                                   "flowExtensions": r.get("flowExtensions"), "status": r.get("status")}
    ev, _ = abuild(app, "a2-warm")
    step("Android app: second build is a cache hit and starts no process", ev["exitCode"] == 0 and ev["misses"] == 0 and ev["hits"] >= 1 and not ev["processStarts"], **ev)
    # the lock file: written at the first restore; a recorded hash that no longer matches stops the build (NB2011)
    lockf = os.path.join(DECL, "AndroidDeclaredApp", "NativeBinding.lock.json")
    lk = json.load(open(lockf)) if os.path.exists(lockf) else {}
    # the "files" of a record: "group:artifact:version/file" -> repository and SHA-256 (the first format had "artifacts", URL -> SHA-256)
    arts = (lk.get("android", {}).get("Coroutines") or {}).get("files") or {}
    step("Android lock file written at the first restore (resolved modules and SHA-256 of every downloaded file)",
         bool(arts) and all(len(v.get("sha256", "")) == 64 and v.get("repository") for v in arts.values()), declarations=sorted(lk.get("android", {})), coroutinesArtifacts=len(arts))
    if arts:
        saved = open(lockf).read()
        first = sorted(arts)[0]
        lk["android"]["Coroutines"]["files"][first]["sha256"] = "0" * 64
        json.dump(lk, open(lockf, "w"), indent=2)
        ev, _ = abuild(app, "a2b-lock-mismatch")
        open(lockf, "w").write(saved)
        step("Android lock file: a recorded SHA-256 that does not match the bytes is NB2011 (fail closed)",
             ev["exitCode"] != 0 and any("NB2011" in e for e in ev["nbErrors"]), tampered=first, **ev)
    # supply chain of a remote, bundled artifact: tampered cache, stale state, lock pins, locked mode, determinism
    android_supply_chain_steps(step, abuild, alogs)
    shutil.rmtree(os.path.join(DECL, "AndroidDeclaredApp", "obj"), ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "AndroidDeclaredApp", "bin"), ignore_errors=True)
    ev, _ = abuild(app, "a3-wiped")
    step("Android app: obj/ and bin/ wiped, the binding comes from the cache", ev["exitCode"] == 0 and ev["misses"] == 0 and ev["hits"] >= 1, **ev)
    code, out, secs = run([DOTNET, "msbuild", app, "-nologo", "-v:n", "-t:ResolveAssemblyReferences", "-p:DesignTimeBuild=true",
                           f"-p:NativeBindingCacheDir={os.path.join(WORK, 'nbcache-empty-android')}"], log=os.path.join(alogs, "a4-designtime.log"), timeout=1800)
    gen = [l for l in out.splitlines() if "cache miss" in l]
    step("Android design-time build against an empty cache: nothing is resolved or generated, no error", code == 0 and not gen and not os.path.isdir(os.path.join(WORK, "nbcache-empty-android", "android", "v1", "bindings")), seconds=secs)
    maui = os.path.join(DECL_SRC, "MauiAndroidDeclaredApp", "MauiAndroidDeclaredApp.csproj")
    ev, out = abuild(maui, "a5-maui")
    if ev["exitCode"] != 0 and "error NB2009" in out:
        step(".NET MAUI Android app, first build: NB2009 asks for one more build", True, **ev)
        ev, _ = abuild(maui, "a5b-maui-second")
    step(".NET MAUI Android app with the same declarations (bindings from the cache)", ev["exitCode"] == 0 and ev["misses"] == 0 and ev["hits"] >= 1, **ev)
    both = os.path.join(DECL_SRC, "BothPlatforms", "BothPlatforms.csproj")
    ev, out = abuild(both, "a6-both")
    if ev["exitCode"] != 0 and "error NB2009" in out:
        ev, out = abuild(both, "a6b-both-second")
    step("one project declaring a Swift package and a Maven library, multi-targeting net11.0;net11.0-ios;net11.0-android", ev["exitCode"] == 0, **ev)
    # an invalid declaration is one NB2002 error
    bad = os.path.join(ANDROID, "baddecl")
    shutil.rmtree(bad, ignore_errors=True)
    os.makedirs(bad)
    open(os.path.join(bad, "Directory.Build.props"), "w").write('<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    open(os.path.join(bad, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    open(os.path.join(bad, "BadMavenApp.csproj"), "w").write("""<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion></PropertyGroup>
  <ItemGroup>
    <NativeBindingMavenDependency Include="com.squareup.okhttp3:okhttp" Version="[5.0,6.0)" />
  </ItemGroup>
</Project>
""")
    ev, _ = abuild(os.path.join(bad, "BadMavenApp.csproj"), "a7-bad-declaration")
    step("a version range is refused with NB2002", ev["exitCode"] != 0 and any("NB2002" in e for e in ev["nbErrors"]), **ev)
    pkg = os.path.join(ANDROID, "pkgref")
    shutil.rmtree(pkg, ignore_errors=True)
    os.makedirs(pkg)
    for f in ("Directory.Build.props", "nuget.config"):
        shutil.copy(os.path.join(bad, f), os.path.join(pkg, f))
    open(os.path.join(pkg, "PkgRefApp.csproj"), "w").write("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion></PropertyGroup>
  <ItemGroup>
    <PackageReference Include="NativeBinding.Build" Version="0.1.0" PrivateAssets="all" />
    <NativeBindingMavenDependency Include="com.squareup.okhttp3:okhttp" Version="5.5.1" />
  </ItemGroup>
</Project>
""")
    ev, _ = abuild(os.path.join(pkg, "PkgRefApp.csproj"), "a8-packagereference")
    step("a Maven declaration with NativeBinding.Build as a PackageReference is NB2010 (the SDK form is required)", ev["exitCode"] != 0 and any("NB2010" in e for e in ev["nbErrors"]), **ev)
    # annotation processors: dev.nbexp.fixture:baited (companion shape: a facade is compiled) depends on procbait, whose jar
    # registers a processor that writes $NBEXP_PROCESSOR_MARKER. Neither nbtool's javac (-proc:none) nor the app build's
    # javac (the SDK's; the registration is removed from the bundled copy) may run it.
    bait = os.path.join(ANDROID, "baited")
    shutil.rmtree(bait, ignore_errors=True)
    os.makedirs(bait)
    for f in ("Directory.Build.props", "nuget.config"):
        shutil.copy(os.path.join(bad, f), os.path.join(bait, f))
    open(os.path.join(bait, "BaitedApp.csproj"), "w").write("""<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><OutputType>Exe</OutputType><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.baited</ApplicationId><RuntimeIdentifier>android-arm64</RuntimeIdentifier></PropertyGroup>
  <ItemGroup>
    <NativeBindingMavenDependency Include="dev.nbexp.fixture:baited" Version="1.0.0" Repository="%s" />
  </ItemGroup>
</Project>
""" % os.path.join(ANDROID, "m2-fixture"))
    open(os.path.join(bait, "MainActivity.cs"), "w").write("namespace BaitedApp;\n[Android.App.Activity(MainLauncher = true)]\npublic class MainActivity : Android.App.Activity { }\n")
    marker = os.path.join(bait, "processor-ran.txt")
    ENV["NBEXP_PROCESSOR_MARKER"] = marker
    try:
        ev, _ = abuild(os.path.join(bait, "BaitedApp.csproj"), "a9-annotation-processor")
    finally:
        ENV.pop("NBEXP_PROCESSOR_MARKER", None)
    rep = next(iter(__import__("glob").glob(os.path.join(DECL, "BaitedApp", "obj", "**", "nativebinding", "Baited", "report.json"), recursive=True)), None)
    removed = json.load(open(rep)).get("annotationProcessorRegistrationsRemoved", []) if rep else []
    javac_logs = sorted(__import__("glob").glob(os.path.join(NBCACHE, "android", "v1", "bindings", "Baited-*", "logs", "javac-*.log")))
    proc_none = bool(javac_logs) and all("\n-proc:none\n" in open(f).read() for f in javac_logs)
    step("a declared library whose dependency registers an annotation processor: app built, the processor did not run "
         "(nbtool's javac has -proc:none; the registration is removed from the bundled copy)",
         ev["exitCode"] == 0 and not os.path.exists(marker) and proc_none and len(removed) == 1,
         markerWritten=os.path.exists(marker), nbtoolJavacHasProcNone=proc_none, javacLogs=[os.path.relpath(f, ROOT) for f in javac_logs], removed=removed, **ev)
    additions_apks = android_additions_steps(step, abuild, alogs)
    if no_runtime:
        return res
    apks = {"dev.nbexp.androiddeclared": os.path.join(DECL, "AndroidDeclaredApp", "bin", "Debug", ANDROID_TFM, "android-arm64", "dev.nbexp.androiddeclared-Signed.apk"),
            "dev.nbexp.mauiandroiddeclared": os.path.join(DECL, "MauiAndroidDeclaredApp", "bin", "Debug", ANDROID_TFM, "android-arm64", "dev.nbexp.mauiandroiddeclared-Signed.apk")}
    # one emulator session per app, as in scripts/android_runtime_corpus.py: on .NET 11 (CoreCLR) the MAUI app's Debug APK is
    # 70 MB, and after the plain app (46 MB) was installed and uninstalled the read-only instance refused it with
    # INSTALL_FAILED_INSUFFICIENT_STORAGE (measured 2026-11-28); each session starts from the image again
    sessions = []
    for i, (k, v) in enumerate((k, v) for k, v in apks.items() if os.path.exists(v)):
        out_json = os.path.join(alogs, f"emulator-{i}.json")
        run([sys.executable, "-I", "scripts/run_android_apps.py", "--out", out_json, f"{k}={v}"],
            log=os.path.join(alogs, f"emulator-{i}.log"), timeout=3600)
        sessions.append(json.load(open(out_json)) if os.path.exists(out_json) else {"notRun": "runner produced no result"})
    emu = {"apps": {}}
    for e in sessions:
        for key in ("serial", "avd", "emulator", "device"):
            if e.get(key):
                emu[key] = e[key]
        emu["apps"].update(e.get("apps") or {})
    not_run = [e["notRun"] for e in sessions if e.get("notRun")]
    if not sessions:
        not_run = ["no APK was built"]
    if not_run and len(not_run) >= len(sessions):
        emu["notRun"] = "; ".join(not_run)      # no session ran: reported as before (one instance that could not start)
    elif not_run:
        emu["sessionsNotRun"] = not_run         # some ran: the apps of the others fail their step below
    emu["sessions"] = [{k: v for k, v in e.items() if k != "apps"} for e in sessions]
    res["emulator"] = {k: v for k, v in emu.items() if k != "apps"}
    res["emulator"]["apps"] = {k: {"passed": v.get("passed"), "lines": v.get("lines", []), "error": v.get("error"),
                                   "activityLog": v.get("activityLog")} for k, v in (emu.get("apps") or {}).items()}
    if emu.get("notRun"):
        res["steps"].append({"name": "emulator runs", "ok": True, "notRun": emu["notRun"]})
        say("A emulator: NOT RUN (" + emu["notRun"] + ")")
    else:
        for k in apks:
            a = emu["apps"].get(k, {})
            step(f"{k} on the read-only emulator: checks compare values computed in Java", bool(a.get("passed")), lines=a.get("lines", []), error=a.get("error"))
        step("read-only emulator shut down", all(e.get("emulatorProcessesLeft") == 0 and "not found" in (e.get("afterKill") or "") for e in sessions if not e.get("notRun")))
    android_additions_runtime(step, alogs, additions_apks, res)
    package_step(step)
    return res


ADDITIONS_JAVA_EDIT = ("\n    /** added by scripts/verify.py: a method added to the JavaAdditions */\n"
                       "    public static String probe() { return Greeter.shout(\"edited\"); }\n}\n")
ADDITIONS_JAVA_PROBE_CS = """namespace AndroidAdditionsApp;
static partial class Probe
{
    static partial void Edited(Action<string, bool, string> check) =>
        check("additions: a method added to the JavaAdditions is callable after the rebuild", Dev.Nbexp.Extras.GreeterExtras.Probe() == "EDITED", Dev.Nbexp.Extras.GreeterExtras.Probe() ?? "null");
}
"""


def dex_methods(apk, descriptor):
    """Method names of one class in the APK's dex files (dexdump of the Android SDK's build-tools 37.0.0); None when the APK
    or dexdump is missing."""
    import zipfile, tempfile
    dexdump = os.path.expanduser("~/Library/Android/sdk/build-tools/37.0.0/dexdump")
    if not os.path.exists(apk) or not os.path.exists(dexdump):
        return None
    names = set()
    with zipfile.ZipFile(apk) as z, tempfile.TemporaryDirectory(dir=WORK) as t:
        for n in z.namelist():
            if not re.fullmatch(r"classes\d*\.dex", n):
                continue
            p = os.path.join(t, n)
            open(p, "wb").write(z.read(n))
            out = subprocess.run([dexdump, p], capture_output=True, text=True).stdout
            for blk in out.split("Class #")[1:]:
                if re.search(r"Class descriptor\s*:\s*'" + re.escape(descriptor) + "'", blk):
                    names.update(re.findall(r"name\s*:\s*'([^']+)'", blk))
    return sorted(names)


def android_additions_steps(step, abuild, alogs):
    """A, JavaAdditions (added 2026-11-30, docs/design-notes.md "User additions"). tests/declared/AndroidAdditionsApp declares our
    greeter with JavaAdditions and the companion facade switched off, so the binding itself cannot call Greeter's companion
    members (report.json: dropped); the additions call them from Java. Cache hit, an edit regenerates and the new method is
    callable, javac error NB2021 with file and line, a class name that exists already NB2022, a member the binder leaves out
    NB2023, a missing directory NB2002, JavaAdditions where no binding is generated (Microsoft's package, a group) NB2024, a
    Release build with R8 keeps what C# calls. Mixpanel 8.13.0 (corpus) with an addition that reads the two public fields its
    binding drops (tests/declared/MixpanelAdditionsApp). Returns the APKs to run on the emulator."""
    import glob
    m2 = os.path.join(ANDROID, "m2-fixture")
    app = os.path.join(DECL_SRC, "AndroidAdditionsApp", "AndroidAdditionsApp.csproj")
    shutil.rmtree(os.path.join(DECL, "AndroidAdditionsApp"), ignore_errors=True)
    rep = os.path.join(DECL, "AndroidAdditionsApp", "obj", "Debug", ANDROID_TFM, "android-arm64", "nativebinding", "Greeter", "report.json")
    ev, out = abuild(app, "x1-additions-cold")
    r = json.load(open(rep)) if os.path.exists(rep) else {}
    add = r.get("additions") or {}
    # the companion's callable members (its private constructor is "excluded", not part of the surface)
    companion = {d["path"]: d["status"] for d in r.get("declarations", []) if d["path"].startswith("dev.nbexp.greeter.Greeter.Companion.")
                 and not d.get("additions") and d["status"] != "excluded"}
    # the lock file is not affected by additions: the same record as the greeter declaration of AndroidDeclaredApp (no additions)
    def lock_record(name):
        f = os.path.join(DECL, name, "NativeBinding.lock.json")
        return (json.load(open(f)).get("android") or {}).get("Greeter") if os.path.exists(f) else None
    rec, plain_rec = lock_record("AndroidAdditionsApp"), lock_record("AndroidDeclaredApp")
    step("JavaAdditions: greeter with Native/GreeterAdditions (companion facade off): one binding; the additions' members usable and flagged, "
         "Greeter's companion members still dropped in the library's part, the sources not compiled a second time by the app's own javac, "
         "the lock record the same as without additions",
         ev["exitCode"] == 0 and ev["misses"] >= 1 and (add.get("members") or {}).get("emitted") == 3 and (add.get("members") or {}).get("total") == 3
         and add.get("classes") == ["dev.nbexp.extras.GreeterExtras"] and companion and all(v == "dropped" for v in companion.values())
         and "defined multiple times" not in out and rec is not None and rec == plain_rec,
         additions={k: add.get(k) for k in ("directory", "files", "classes", "members")}, companionMembers=companion, libraryMembers=r.get("members"),
         lockRecord=rec, lockRecordWithoutAdditions=plain_rec, **ev)
    ev, _ = abuild(app, "x2-additions-warm")
    step("JavaAdditions: second build is a cache hit and starts no process", ev["exitCode"] == 0 and ev["misses"] == 0 and ev["hits"] >= 1 and not ev["processStarts"], **ev)
    java = os.path.join(DECL_SRC, "AndroidAdditionsApp", "Native", "GreeterAdditions", "dev", "nbexp", "extras", "GreeterExtras.java")
    probe = os.path.join(DECL_SRC, "AndroidAdditionsApp", "Probe.Edited.cs")
    original = open(java).read()
    apks = []
    debug_apk = os.path.join(DECL, "AndroidAdditionsApp", "bin", "Debug", ANDROID_TFM, "android-arm64", "dev.nbexp.androidadditions-Signed.apk")
    try:
        open(java, "w").write(original[:original.rstrip().rfind("}")] + ADDITIONS_JAVA_EDIT)
        open(probe, "w").write(ADDITIONS_JAVA_PROBE_CS)
        ev, _ = abuild(app, "x3-additions-edited")
        step("JavaAdditions: an edited file regenerates the binding and the new Java method is callable from C#",
             ev["exitCode"] == 0 and ev["misses"] >= 1 and len(ev["processStarts"]) > 0, **ev)
        if ev["exitCode"] == 0:
            apks.append(("dev.nbexp.androidadditions", debug_apk, "AndroidAdditionsApp (Debug, after the edit) on the read-only emulator: companion members, a library type as result and the added method, through the additions", "EDITED"))
    finally:
        open(java, "w").write(original)
        if os.path.exists(probe):
            os.remove(probe)
    # Release with R8: the SDK keeps the bound members of every bound type (proguard_project_references.cfg), the additions' too
    release = ["-c", "Release", "-p:AndroidLinkTool=r8", "-p:PublishReadyToRun=false", "-p:AndroidEnableProfiledAot=false"]
    ev, _ = abuild(app, "x4-additions-r8", release)
    rapk = os.path.join(DECL, "AndroidAdditionsApp", "bin", "Release", ANDROID_TFM, "android-arm64", "dev.nbexp.androidadditions-Signed.apk")
    cfg = next(iter(glob.glob(os.path.join(DECL, "AndroidAdditionsApp", "obj", "Release", "**", "proguard_project_references.cfg"), recursive=True)), None)
    rules = [l.strip() for l in open(cfg)] if cfg else []
    kept = [l for i, l in enumerate(rules) if l.startswith("-keepclassmembers class dev.nbexp.extras.GreeterExtras")]
    methods = dex_methods(rapk, "Ldev/nbexp/extras/GreeterExtras;")
    greeter = dex_methods(rapk, "Ldev/nbexp/greeter/Greeter;")
    step("JavaAdditions, Release with R8: the SDK's own keep rules name the additions' bound members, and they are in the dex (R8 ran: the "
         "library's private field is renamed)", ev["exitCode"] == 0 and bool(kept) and methods is not None
         and {"create", "version", "joinedCalculator"} <= set(methods) and greeter is not None and "prefix" not in greeter,
         keepRule=kept, dexMethods=methods, greeterDexMembers=greeter, **ev)
    if ev["exitCode"] == 0:
        apks.append(("dev.nbexp.androidadditions", rapk, "AndroidAdditionsApp (Release, R8) on the read-only emulator: the additions' members survive R8", None))

    def project(name, files, item_meta, decl=None):
        body = """<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><OutputType>Exe</OutputType><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.%s</ApplicationId><RuntimeIdentifier>android-arm64</RuntimeIdentifier></PropertyGroup>
  <ItemGroup>
    %s
  </ItemGroup>
</Project>
""" % (name.lower(), decl or '<NativeBindingMavenDependency Include="dev.nbexp.fixture:greeter" Version="1.0.0" Repository="%s" %s />' % (m2, item_meta))
        proj = _android_test_project(name, body, {"MainActivity.cs": "namespace %s;\n[Android.App.Activity(MainLauncher = true)]\npublic class MainActivity : Android.App.Activity { }\n" % name})
        for rel, text in files.items():
            p = os.path.join(os.path.dirname(proj), rel)
            os.makedirs(os.path.dirname(p), exist_ok=True)
            open(p, "w").write(text)
        return proj

    def bindings():
        return sorted(glob.glob(os.path.join(NBCACHE, "android", "v1", "bindings", "Greeter-*")))

    proj = project("AddJavacApp", {"Adds/dev/nbexp/extras/Bad.java": "package dev.nbexp.extras;\npublic class Bad {\n    public static int f() { return missingThing + 1; }\n}\n"}, 'JavaAdditions="Adds"')
    before = bindings()
    ev, _ = abuild(proj, "x5-additions-javac-error")
    step("JavaAdditions with a javac error: NB2021 with the file as declared, its line, javac's message and the missing symbol; nothing cached",
         ev["exitCode"] != 0 and any("NB2021" in e and "Adds/dev/nbexp/extras/Bad.java:3: error: cannot find symbol (symbol: variable missingThing)" in e for e in ev["nbErrors"])
         and bindings() == before, cacheEntriesAdded=sorted(set(bindings()) - set(before)), **ev)
    proj = project("AddClashApp", {"Adds/dev/nbexp/core/Calc.java": "package dev.nbexp.core;\npublic class Calc { public static int x() { return 1; } }\n"}, 'JavaAdditions="Adds"')
    before = bindings()
    ev, _ = abuild(proj, "x6-additions-collision")
    step("JavaAdditions declaring a class of the closure (dev.nbexp.core.Calc): NB2022 naming the class and the module that has it; nothing cached",
         ev["exitCode"] != 0 and any("NB2022" in e and "dev.nbexp.core.Calc (also in dev.nbexp.fixture:core:1.0.0)" in e for e in ev["nbErrors"])
         and bindings() == before, cacheEntriesAdded=sorted(set(bindings()) - set(before)), **ev)
    proj = project("AddDropApp", {"Adds/dev/nbexp/extras/Half.java": ("package dev.nbexp.extras;\nclass Hidden { }\npublic class Half {\n"
                                                                    "    public static int ok() { return 1; }\n    public static Hidden hidden() { return new Hidden(); }\n}\n")}, 'JavaAdditions="Adds"')
    ev, out = abuild(proj, "x7-additions-not-bound")
    warns = sorted({re.sub(r"^.*?(warning NB2023:)", r"\1", l.strip())[:500] for l in out.splitlines() if "warning NB2023:" in l})
    step("JavaAdditions with a public method whose return type is not public: built, the method reported not bound and warning NB2023 names it",
         ev["exitCode"] == 0 and any("dev.nbexp.extras.Half.hidden()" in w for w in warns) and not any("Half.ok()" in w for w in warns), warnings=warns, **ev)
    proj = project("AddMissingJApp", {}, 'JavaAdditions="Missing"')
    ev, _ = abuild(proj, "x8-additions-missing")
    step("JavaAdditions naming a directory that does not exist: NB2002", ev["exitCode"] != 0 and any("NB2002" in e and "JavaAdditions 'Missing'" in e for e in ev["nbErrors"]), **ev)
    proj = project("AddGroupJApp", {"Adds/dev/nbexp/extras/G.java": "package dev.nbexp.extras;\npublic class G { public static int one() { return 1; } }\n"}, "",
                   decl=('<NativeBindingMavenDependency Include="dev.nbexp.fixture:greeter" Version="1.0.0" Repository="%s" JavaAdditions="Adds" />\n'
                         '    <NativeBindingMavenDependency Include="dev.nbexp.fixture:core" Version="1.0.0" Repository="%s" />') % (m2, m2))
    ev, _ = abuild(proj, "x9-additions-group")
    step("JavaAdditions on a declaration generated together with another one (greeter and core share the bundled core module): NB2024",
         ev["exitCode"] != 0 and any("NB2024" in e and "share bundled modules" in e for e in ev["nbErrors"]), **ev)
    proj = project("AddMsPkgApp", {"Adds/dev/nbexp/extras/H.java": "package dev.nbexp.extras;\npublic class H { public static int one() { return 1; } }\n"}, "",
                   decl='<NativeBindingMavenDependency Include="com.squareup.okhttp3:okhttp" Version="5.5.1" JavaAdditions="Adds" />')
    ev, _ = abuild(proj, "x10-additions-microsoft-package")
    if ev["exitCode"] != 0 and not any("NB2024" in e for e in ev["nbErrors"]) and any("NB2009" in e for e in ev["nbErrors"]):
        ev, _ = abuild(proj, "x10b-additions-microsoft-package-second")
    step("JavaAdditions on a library Microsoft binds (OkHttp 5.5.1, nothing is generated): NB2024 naming the remedy MicrosoftPackage=\"false\"",
         ev["exitCode"] != 0 and any("NB2024" in e and 'MicrosoftPackage="false"' in e for e in ev["nbErrors"]), **ev)
    # corpus: Mixpanel 8.13.0 (Maven Central) with an addition reading the fields its binding drops
    mp = os.path.join(DECL_SRC, "MixpanelAdditionsApp", "MixpanelAdditionsApp.csproj")
    shutil.rmtree(os.path.join(DECL, "MixpanelAdditionsApp"), ignore_errors=True)
    ev, out = abuild(mp, "x11-additions-mixpanel")
    if ev["exitCode"] != 0 and "error NB2009" in out:
        ev, out = abuild(mp, "x11b-additions-mixpanel-second")
    rep = os.path.join(DECL, "MixpanelAdditionsApp", "obj", "Debug", ANDROID_TFM, "android-arm64", "nativebinding", "MixpanelX", "report.json")
    r = json.load(open(rep)) if os.path.exists(rep) else {}
    plain = os.path.join(DECL, "TamperApp", "obj", "Debug", ANDROID_TFM, "android-arm64", "nativebinding", "Mixpanel", "report.json")
    plain_members = json.load(open(plain)).get("members") if os.path.exists(plain) else None
    dropped = sorted(d["path"] for d in r.get("declarations", []) if not d.get("additions") and d["status"] == "dropped")
    add = r.get("additions") or {}
    step("corpus: Mixpanel 8.13.0 with JavaAdditions reading MixpanelFlagVariant.source and Source.Fallback.reason (dropped by the binding): "
         "built; the library's numbers equal the binding without additions (supply-chain app), the additions' members usable",
         ev["exitCode"] == 0 and "com.mixpanel.android.mpmetrics.MixpanelFlagVariant.source" in dropped and (add.get("members") or {}).get("emitted") == 2
         and plain_members is not None and plain_members == r.get("members"),
         libraryDropped=dropped, libraryMembers=r.get("members"), withoutAdditions=plain_members, additions={k: add.get(k) for k in ("classes", "members")}, **ev)
    if ev["exitCode"] == 0:
        apks.append(("dev.nbexp.mixpanelxadditions", os.path.join(DECL, "MixpanelAdditionsApp", "bin", "Debug", ANDROID_TFM, "android-arm64", "dev.nbexp.mixpanelxadditions-Signed.apk"),
                     "MixpanelAdditionsApp on the read-only emulator (no Mixpanel instance, no token, no network): the dropped fields through the additions", None))
    return apks


def android_additions_runtime(step, alogs, apks, res):
    """One emulator session per APK of android_additions_steps (scripts/run_android_apps.py)."""
    res.setdefault("additionsEmulator", {})
    for i, (app_id, apk, name, must) in enumerate(apks):
        out_json = os.path.join(alogs, f"additions-emulator-{i}.json")
        run([sys.executable, "-I", "scripts/run_android_apps.py", "--out", out_json, f"{app_id}={apk}"], log=os.path.join(alogs, f"additions-emulator-{i}.log"), timeout=3600)
        e = json.load(open(out_json)) if os.path.exists(out_json) else {"notRun": "runner produced no result"}
        a = (e.get("apps") or {}).get(app_id, {})
        res["additionsEmulator"][f"{i}:{app_id}"] = {"passed": a.get("passed"), "lines": a.get("lines", []), "error": a.get("error"), "notRun": e.get("notRun")}
        if e.get("notRun"):
            res["steps"].append({"name": name, "ok": True, "notRun": e["notRun"]})
            say(f"A {name}: NOT RUN ({e['notRun']})")
            continue
        ok = bool(a.get("passed")) and (must is None or any(must in l and " PASS " in l for l in a.get("lines", [])))
        step(name, ok, lines=a.get("lines", []), error=a.get("error"),
             emulatorShutDown=e.get("emulatorProcessesLeft") == 0 and "not found" in (e.get("afterKill") or ""))


def android_supply_chain_steps(step, abuild, alogs):
    """A (supply chain): Mixpanel 8.13.0 (corpus, Maven Central, bundled and bound) declared in an app of our own.
    E1: a valid modified cached .aar (with and without its download record rewritten to match), plan cache kept, binding
    cache removed -> NB2011 and nothing in the output. E2: the right bytes back -> the next build succeeds without manual
    cleaning; the same with the plan cache removed (the plan made from the wrong bytes is never cached). S1: a file
    recorded from another repository, a file without a record, locked mode with no record. H1: the same plans generated in
    two cache directories give byte-identical lib/ files without any local path."""
    import glob, hashlib, zipfile
    tam = os.path.join(ANDROID, "tamper")
    shutil.rmtree(tam, ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, "TamperApp"), ignore_errors=True)
    os.makedirs(tam)
    open(os.path.join(tam, "Directory.Build.props"), "w").write('<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    open(os.path.join(tam, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    open(os.path.join(tam, "TamperApp.csproj"), "w").write("""<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><OutputType>Exe</OutputType><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.tamper</ApplicationId><RuntimeIdentifier>android-arm64</RuntimeIdentifier></PropertyGroup>
  <ItemGroup>
    <NativeBindingMavenDependency Include="com.mixpanel.android:mixpanel-android" Version="8.13.0" Id="Mixpanel" />
  </ItemGroup>
</Project>
""")
    open(os.path.join(tam, "MainActivity.cs"), "w").write("namespace TamperApp;\n[Android.App.Activity(MainLauncher = true)]\npublic class MainActivity : Android.App.Activity { }\n")
    proj = os.path.join(tam, "TamperApp.csproj")
    v1 = os.path.join(NBCACHE, "android", "v1")
    aar = os.path.join(v1, "maven", "central", "com", "mixpanel", "android", "mixpanel-android", "8.13.0", "mixpanel-android-8.13.0.aar")
    apk = os.path.join(DECL, "TamperApp", "bin", "Debug", ANDROID_TFM, "android-arm64", "dev.nbexp.tamper-Signed.apk")
    refs = os.path.join(DECL, "TamperApp", "obj", "Debug", ANDROID_TFM, "android-arm64", "nativebinding", "references.txt")
    lockf = os.path.join(DECL, "TamperApp", "NativeBinding.lock.json")

    def entries(kind):
        return sorted(glob.glob(os.path.join(v1, kind, "Mixpanel-*")))

    def clean_out():
        shutil.rmtree(os.path.join(DECL, "TamperApp", "bin"), ignore_errors=True)
        shutil.rmtree(os.path.join(DECL, "TamperApp", "obj"), ignore_errors=True)

    def nothing_out():
        refs_text = open(refs).read().strip() if os.path.exists(refs) else ""
        return not entries("bindings") and not os.path.exists(apk) and refs_text == ""

    ev, _ = abuild(proj, "s1-mixpanel")
    ok = ev["exitCode"] == 0 and os.path.exists(aar) and os.path.exists(apk)
    step("supply chain: Mixpanel 8.13.0 (Maven Central, bundled) declared in an app; binding generated, lock written", ok, **ev)
    if not ok:
        return
    lk = json.load(open(lockf))
    rec = (lk.get("android", {}).get("Mixpanel") or {})
    key = "com.mixpanel.android:mixpanel-android:8.13.0/mixpanel-android-8.13.0.aar"
    step("supply chain: the lock records the .aar by coordinate/file with its repository and SHA-256",
         (rec.get("files") or {}).get(key, {}).get("repository") == "https://repo1.maven.org/maven2/" and
         (rec.get("files") or {}).get(key, {}).get("sha256") == hashlib.sha256(open(aar, "rb").read()).hexdigest(),
         record=(rec.get("files") or {}).get(key), packages=rec.get("packages"))
    good = open(aar, "rb").read()
    good_rec = open(aar + ".nbdownload").read()
    # outside the project directory: the SDK takes every *.aar there as an AndroidLibrary of the app
    os.makedirs(tam + "-work", exist_ok=True)
    tampered = os.path.join(tam + "-work", "tampered.aar")
    with zipfile.ZipFile(io_bytes(good)) as zin, zipfile.ZipFile(tampered, "w", zipfile.ZIP_DEFLATED) as zout:
        for i in zin.infolist():
            zout.writestr(i, zin.read(i.filename))
        zout.writestr("nb-tamper/extra.txt", "an extra entry")
    bad = open(tampered, "rb").read()

    def tamper(with_record):
        open(aar, "wb").write(bad)
        if with_record:
            r = good_rec.splitlines()
            r = ["sha256=" + hashlib.sha256(bad).hexdigest() if l.startswith("sha256=") else l for l in r]
            open(aar + ".nbdownload", "w").write("\n".join(r) + "\n")

    def restore_bytes():
        open(aar, "wb").write(good)
        open(aar + ".nbdownload", "w").write(good_rec)

    # E1a: changed bytes, plan cache kept, binding cache removed
    for with_record, name in ((False, "s2-tampered"), (True, "s3-tampered-record-too")):
        for e in entries("bindings"):
            shutil.rmtree(e)
        clean_out()
        tamper(with_record)
        plans_before = entries("plans")
        ev, out = abuild(proj, name)
        step("supply chain: a valid modified cached .aar" + (" with its download record rewritten to match" if with_record else "") +
             ", plan cache kept, binding cache removed -> NB2011, nothing generated, cached, referenced or packaged",
             ev["exitCode"] != 0 and any("NB2011" in e for e in ev["nbErrors"]) and nothing_out() and entries("plans") == plans_before,
             nothingInOutput=nothing_out(), **ev)
        restore_bytes()
    # E2: the right bytes back -> builds without manual cleaning
    ev, _ = abuild(proj, "s4-restored")
    step("supply chain: the right bytes back, the next build succeeds without manual cleaning", ev["exitCode"] == 0 and os.path.exists(apk), **ev)
    # E2 with the plan cache removed too: the plan made from the wrong bytes is not cached
    for e in entries("plans"):
        shutil.rmtree(e)
    clean_out()
    tamper(False)
    ev, _ = abuild(proj, "s5-tampered-no-plan")
    no_plan = not entries("plans")
    step("supply chain: modified .aar with the plan cache removed -> NB2011 at restore, no plan cached from the wrong bytes",
         ev["exitCode"] != 0 and any("NB2011" in e for e in ev["nbErrors"]) and no_plan, planCached=not no_plan, **ev)
    restore_bytes()
    ev, _ = abuild(proj, "s6-restored-no-plan")
    step("supply chain: the right bytes back after that, the next build succeeds without manual cleaning", ev["exitCode"] == 0, **ev)
    # S1: the lock pins the repository of each file and has a record of every file
    saved = open(lockf).read()
    lk = json.loads(saved)
    lk["android"]["Mixpanel"]["files"][key]["repository"] = "https://dl.google.com/android/maven2/"
    open(lockf, "w").write(json.dumps(lk, indent=2))
    ev, _ = abuild(proj, "s7-lock-other-repository")
    step("supply chain: a file the lock records from another repository -> NB2011",
         ev["exitCode"] != 0 and any("NB2011" in e and "records it from" in e for e in ev["nbErrors"]), **ev)
    lk = json.loads(saved)
    del lk["android"]["Mixpanel"]["files"][key]
    open(lockf, "w").write(json.dumps(lk, indent=2))
    ev, _ = abuild(proj, "s8-lock-no-record")
    step("supply chain: a file the lock has no record of -> NB2011 (not silently added)",
         ev["exitCode"] != 0 and any("NB2011" in e and "no record of it" in e for e in ev["nbErrors"]) and key not in json.load(open(lockf))["android"]["Mixpanel"]["files"], **ev)
    lk = json.loads(saved)
    del lk["android"]["Mixpanel"]
    open(lockf, "w").write(json.dumps(lk, indent=2))
    before = open(lockf).read()
    ev, _ = abuild(proj, "s9-locked-no-record", ["-p:NativeBindingLockMode=locked"])
    step("supply chain: NativeBindingLockMode=locked with no record -> NB2011 and the lock file is not written",
         ev["exitCode"] != 0 and any("NB2011" in e for e in ev["nbErrors"]) and open(lockf).read() == before, **ev)
    ev, _ = abuild(proj, "s10-update-records-again")
    step("supply chain: update mode (the default) records the entry again and builds",
         ev["exitCode"] == 0 and "Mixpanel" in json.load(open(lockf)).get("android", {}), **ev)
    android_determinism_step(step, alogs)
    android_r8_rules_step(step, abuild)
    android_manifest_placeholder_steps(step, abuild)
    android_integration_steps(step, abuild)


def _android_test_project(name, body, extra_files=None):
    d = os.path.join(ANDROID, name.lower())
    shutil.rmtree(d, ignore_errors=True)
    shutil.rmtree(os.path.join(DECL, name), ignore_errors=True)
    os.makedirs(d)
    open(os.path.join(d, "Directory.Build.props"), "w").write('<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
    open(os.path.join(d, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
    open(os.path.join(d, name + ".csproj"), "w").write(body)
    for f, t in (extra_files or {}).items():
        open(os.path.join(d, f), "w").write(t)
    return os.path.join(d, name + ".csproj")


def android_integration_steps(step, abuild):
    """M2: a referenced project that declares the same Maven library -> NB2003 (not a d8 error later). H3: removing every
    declaration removes the Microsoft packages they added from the next restore (the generated props file goes). E4: the
    cache entry keeps the C# additions that were compiled."""
    import glob
    m2 = os.path.join(ANDROID, "m2-fixture")
    decl = '<NativeBindingMavenDependency Include="dev.nbexp.fixture:greeter" Version="1.0.0" Repository="%s" />' % m2
    lib = _android_test_project("NbLibA", """<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion></PropertyGroup>
  <ItemGroup>%s</ItemGroup>
</Project>
""" % decl)
    app = _android_test_project("NbAppB", """<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><OutputType>Exe</OutputType><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.nbappb</ApplicationId><RuntimeIdentifier>android-arm64</RuntimeIdentifier></PropertyGroup>
  <ItemGroup>%s<ProjectReference Include="%s" /></ItemGroup>
</Project>
""" % (decl, lib), {"MainActivity.cs": "namespace NbAppB;\n[Android.App.Activity(MainLauncher = true)]\npublic class MainActivity : Android.App.Activity { }\n"})
    ev, _ = abuild(app, "m2-referenced-project")
    step("NB2003: a referenced project's binding bundles the same Maven module as the app's own declaration (both declare greeter)",
         ev["exitCode"] != 0 and any("NB2003" in e and "referenced project" in e for e in ev["nbErrors"]), **ev)
    # H3: declarations removed -> their Microsoft packages leave the restore
    body = """<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion></PropertyGroup>
  <ItemGroup>%s</ItemGroup>
</Project>
"""
    cor = '<NativeBindingMavenDependency Include="dev.nbexp.fixture:coroutines" Version="1.0.0" Repository="%s;Google;Central" />' % m2
    proj = _android_test_project("NbPropsLib", body % cor)
    assets = os.path.join(DECL, "NbPropsLib", "obj", "project.assets.json")
    code1, _, _ = run([DOTNET, "restore", proj, "-nologo", "-p:NativeBindingLockFile=" + os.path.join(DECL, "NbPropsLib", "NativeBinding.lock.json")])
    had = os.path.exists(assets) and "Xamarin.KotlinX.Coroutines.Core" in open(assets).read()
    open(proj, "w").write(body % "")
    code2, _, _ = run([DOTNET, "restore", proj, "-nologo"])
    gone = os.path.exists(assets) and "Xamarin.KotlinX.Coroutines.Core" not in open(assets).read()
    props = glob.glob(os.path.join(DECL, "NbPropsLib", "obj", "*.nativebinding.*.g.props"))
    step("every declaration removed: the next restore no longer references the Microsoft packages they added (generated props removed)",
         code1 == 0 and code2 == 0 and had and gone and not props, before=had, after=not gone, propsLeft=props)
    # E4: the cache entry of Coroutines holds the C# additions that were compiled
    adds = glob.glob(os.path.join(NBCACHE, "android", "v1", "bindings", "Coroutines-*", "binding-src", "Additions", "*.cs"))
    step("the cache entry keeps what was compiled: binding-src has the C# additions (Async wrappers, coroutine runtime) next to the facades and Metadata.xml",
         any(a.endswith("NBAsync.g.cs") for a in adds) and any(a.endswith("NBCoroutines.cs") for a in adds), additions=[os.path.basename(a) for a in adds])


def android_r8_rules_step(step, abuild):
    """S6: what a bundled .aar brings into the app. dev.nbexp.fixture:r8bait (our own) has consumer R8 rules with
    -keep class dev.nbexp.r8bait.** and -printconfiguration <work>/r8-marker.txt, a permission, a provider, a service and a
    jni/ library. Three Release builds with R8:
      control   dev.nbexp.fixture:r8keep (one -keep line, no global option) as a plain AndroidLibrary item: the class only
                that rule names is in the dex and a class no rule names is not, so an .aar's consumer rules reach R8.
      recorded  r8bait as a plain AndroidLibrary item: what the SDK itself does with a rules file that has a global option.
                Until .NET 10 it passed the file to R8 and R8 wrote the marker (that was the control's evidence). The
                .NET 11 Android workload (37.2.31) skips the whole file with warning XA4322: no marker, and the file's
                -keep rule is lost with it (the class it names is not in the dex).
      ours      r8bait through NativeBindingMavenDependency: no marker, report.json lists the removed option and the
                permission/components/native library, the build says so, and the -keep rule nbtool left in the bundled
                copy still reaches R8 (the class it names is in the dex).
    The classes looked for are not public or not referenced, so no binding and no managed code keeps them: only the
    library's own rule can."""
    import glob
    m2 = os.path.join(ANDROID, "m2-fixture")
    marker = os.path.join(ANDROID, "m2-fixture-work", "r8-marker.txt")
    aar = os.path.join(m2, "dev", "nbexp", "fixture", "r8bait", "1.0.0", "r8bait-1.0.0.aar")
    keep_aar = os.path.join(m2, "dev", "nbexp", "fixture", "r8keep", "1.0.0", "r8keep-1.0.0.aar")
    # R8 is what is tested, not AOT: ReadyToRun off (.NET 11 CoreCLR; RunAOTCompilation is Mono's and refused there, XA1044)
    release = ["-c", "Release", "-p:AndroidLinkTool=r8", "-p:PublishReadyToRun=false", "-p:AndroidEnableProfiledAot=false"]
    global_aar = os.path.join(m2, "dev", "nbexp", "fixture", "r8global", "1.0.0", "r8global-1.0.0.aar")
    anno_aar = os.path.join(m2, "dev", "nbexp", "fixture", "r8anno", "1.0.0", "r8anno-1.0.0.aar")
    res = {}
    for name, item in (("R8KeepApp", '<AndroidLibrary Include="%s" Bind="false" />' % keep_aar),
                       ("R8ControlApp", '<AndroidLibrary Include="%s" Bind="false" />' % aar),
                       ("R8BaitApp", '<NativeBindingMavenDependency Include="dev.nbexp.fixture:r8bait" Version="1.0.0" Repository="%s" />' % m2),
                       ("R8GlobalControlApp", '<AndroidLibrary Include="%s" Bind="false" />' % global_aar),
                       ("R8GlobalApp", '<NativeBindingMavenDependency Include="dev.nbexp.fixture:r8global" Version="1.0.0" Repository="%s" />' % m2),
                       ("R8AnnoControlApp", '<AndroidLibrary Include="%s" Bind="false" />' % anno_aar),
                       ("R8AnnoApp", '<NativeBindingMavenDependency Include="dev.nbexp.fixture:r8anno" Version="1.0.0" Repository="%s" />' % m2)):
        d = os.path.join(ANDROID, name.lower())
        shutil.rmtree(d, ignore_errors=True)
        shutil.rmtree(os.path.join(DECL, name), ignore_errors=True)
        os.makedirs(d)
        open(os.path.join(d, "Directory.Build.props"), "w").write('<Project>\n  <Import Project="%s" />\n</Project>\n' % os.path.join(DECL_SRC, "Directory.Build.props"))
        open(os.path.join(d, "nuget.config"), "w").write(open(os.path.join(DECL_SRC, "nuget.config")).read().replace('value="../../.work/feed"', 'value="%s"' % FEED))
        open(os.path.join(d, name + ".csproj"), "w").write("""<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><OutputType>Exe</OutputType><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.%s</ApplicationId><RuntimeIdentifier>android-arm64</RuntimeIdentifier></PropertyGroup>
  <ItemGroup>
    %s
  </ItemGroup>
</Project>
""" % (name.lower(), item))
        open(os.path.join(d, "MainActivity.cs"), "w").write("namespace %s;\n[Android.App.Activity(MainLauncher = true)]\npublic class MainActivity : Android.App.Activity { }\n" % name)
        if os.path.exists(marker):
            os.remove(marker)
        ev, out = abuild(os.path.join(d, name + ".csproj"), "r8-" + name.lower(), release)
        apk = os.path.join(DECL, name, "bin", "Release", ANDROID_TFM, "android-arm64", "dev.nbexp.%s-Signed.apk" % name.lower())
        res[name] = (ev, os.path.exists(marker), out, dex_types(apk, "dev/nbexp/r8"))
    # The control's evidence until 2026-11-28 was "-printconfiguration wrote its file" in R8ControlApp. The .NET 11 Android
    # workload closed that channel (XA4322, recorded below), so the same claim is now proven with a rule the SDK passes on:
    # a class that only the .aar's -keep line names survives R8, and a class no rule names does not (the dex is read, so
    # the control also shows that R8 removed something).
    ev, written, _, types = res["R8KeepApp"]
    step("control: an .aar's consumer rules reach R8 in a Release build (plain AndroidLibrary item): the class only its -keep rule "
         "names is in the dex, a class no rule names is not",
         ev["exitCode"] == 0 and types == ["Ldev/nbexp/r8keep/Kept;"], dexTypes=types, **ev)
    ev, written, cout, types = res["R8ControlApp"]
    xa4322 = sorted({l.strip()[:400] for l in cout.splitlines() if "XA4322" in l and "-printconfiguration" in l})[:2]
    step("recorded: the .NET for Android SDK skips the whole ProGuard file of an .aar that has the global option -printconfiguration "
         "(XA4322): no file written, and the file's -keep rule is lost (no class of the .aar in the dex)",
         ev["exitCode"] == 0 and not written and bool(xa4322) and types == [], markerWritten=written, xa4322=xa4322, dexTypes=types, **ev)
    ev, written, out, types = res["R8BaitApp"]
    rep = next(iter(glob.glob(os.path.join(DECL, "R8BaitApp", "obj", "Release", "**", "nativebinding", "R8bait", "report.json"), recursive=True)), None)
    r = json.load(open(rep)) if rep else {}
    bc = r.get("bundledContents") or {}
    removed = r.get("consumerRuleOptionsRemoved") or []
    said = [l.strip() for l in out.splitlines() if "the bundled archives bring into the app" in l][:1]
    step("the same .aar declared with NativeBindingMavenDependency, Release build with R8: no file written; report.json and the build "
         "list the removed option, the permission, the provider, the service and the native library",
         ev["exitCode"] == 0 and not written and any("-printconfiguration" in x for x in removed) and
         "android.permission.INTERNET" in (bc.get("permissions") or []) and any("provider dev.nbexp.r8bait.Init" in c for c in bc.get("components") or []) and
         any("libnbexpbait.so" in n for n in bc.get("nativeLibraries") or []) and bool(said),
         markerWritten=written, removed=removed, bundledContents={k: bc.get(k) for k in ("permissions", "components", "nativeLibraries", "consumerRules")}, message=said, **ev)
    # added 2026-11-29: only the option is removed, the rest of the library's rules still applies. Hidden is not public
    # (never bound) and nothing references it, so it is in the dex only because the .aar's -keep line reached R8; in the
    # recorded step above the same class is gone, because the SDK dropped the whole file.
    skipped = sorted({l.strip()[:300] for l in out.splitlines() if "XA4322" in l})[:2]
    step("the same build: the .aar's -keep rule still reaches R8 (the non-public class only that rule names is in the dex), "
         "and the SDK skips no ProGuard file (no XA4322)",
         ev["exitCode"] == 0 and "Ldev/nbexp/r8bait/Hidden;" in (types or []) and not skipped, dexTypes=types, xa4322=skipped)
    # added 2026-11-29: the global options the SDK refuses and that touch no file (-dontobfuscate, -dontoptimize) were
    # "reported, not removed"; with one of them the SDK skips the whole file. dev.nbexp.fixture:r8global's proguard.txt is
    # -dontobfuscate and a -keep line for its non-public class Hidden (never bound, referenced by nothing): a public class
    # would prove nothing, the binding keeps it.
    ev, _, cout, types = res["R8GlobalControlApp"]
    xa4322 = sorted({l.strip()[:400] for l in cout.splitlines() if "XA4322" in l and "-dontobfuscate" in l})[:2]
    step("recorded: the SDK skips the whole ProGuard file of an .aar that has -dontobfuscate (XA4322, plain AndroidLibrary item, "
         "Release with R8), and the file's -keep rule is lost (the non-public class it names is not in the dex)",
         ev["exitCode"] == 0 and bool(xa4322) and types is not None and "Ldev/nbexp/r8global/Hidden;" not in types, xa4322=xa4322, dexTypes=types, **ev)
    ev, _, out, types = res["R8GlobalApp"]
    rep = next(iter(glob.glob(os.path.join(DECL, "R8GlobalApp", "obj", "Release", "**", "nativebinding", "R8global", "report.json"), recursive=True)), None)
    r = json.load(open(rep)) if rep else {}
    removed = r.get("consumerRuleOptionsRemoved") or []
    said = [l.strip() for l in out.splitlines() if "the bundled archives bring into the app" in l][:1]
    # the SDK's warning, not NativeBinding's own message (which names XA4322 as the reason for the removal)
    skipped = sorted({l.strip()[:300] for l in out.splitlines() if "warning XA4322:" in l})[:2]
    step("the same .aar through NativeBindingMavenDependency: -dontobfuscate is removed from the bundled copy (report.json lists it with the "
         "reason, the build message names it), the SDK skips no ProGuard file (no XA4322) and the -keep rule reaches R8 (Hidden is in the dex)",
         ev["exitCode"] == 0 and not skipped and "Ldev/nbexp/r8global/Hidden;" in (types or []) and
         any("-dontobfuscate" in x and "XA4322" in x for x in removed) and bool(said) and "-dontobfuscate" in said[0],
         removed=removed, message=said, xa4322=skipped, dexTypes=types, **ev)
    # added 2026-11-29: '@name' is an include only at option position; in a class specification it is an annotation.
    # Until then every line with a token starting with '@' was removed, keep rules with annotations included.
    # dev.nbexp.fixture:r8anno keeps the non-public classes Hidden (-keep @dev.nbexp.r8anno.Keep class *) and Holder
    # ({ @dev.nbexp.r8anno.KeepField <fields>; }) by annotation and includes a file that does not exist.
    ev, _, cout, types = res["R8AnnoControlApp"]
    missing = sorted({re.sub(r"/\S*/", "<path>/", l.strip())[:400] for l in cout.splitlines() if "nbexp-missing-rules.pro" in l and "error" in l.lower()})[:3]
    step("recorded: the same .aar as a plain AndroidLibrary item, Release with R8: the include of a file that does not exist reaches R8 "
         "and the build fails on it",
         ev["exitCode"] != 0 and bool(missing), r8Errors=missing, dexTypes=types, **ev)
    ev, _, out, types = res["R8AnnoApp"]
    rep = next(iter(glob.glob(os.path.join(DECL, "R8AnnoApp", "obj", "Release", "**", "nativebinding", "R8anno", "report.json"), recursive=True)), None)
    removed = (json.load(open(rep)).get("consumerRuleOptionsRemoved") or []) if rep else []
    step("the same .aar through NativeBindingMavenDependency: exactly the include is removed and listed, the annotation-based keep rules stay "
         "(both non-public classes they name are in the dex) and the build succeeds",
         ev["exitCode"] == 0 and removed == ["dev.nbexp.fixture:r8anno:1.0.0: proguard.txt:5: @nbexp-missing-rules.pro"] and
         "Ldev/nbexp/r8anno/Hidden;" in (types or []) and "Ldev/nbexp/r8anno/Holder;" in (types or []),
         removed=removed, dexTypes=types, **ev)


def android_manifest_placeholder_steps(step, abuild):
    """NB2018 (docs/research/android-manifest-placeholders.md, option D). dev.nbexp.fixture:placeholder (our own) has two
    meta-data values in its manifest, ${nbexpHost} and ${applicationId}.nbexp. Values come only from Microsoft's
    AndroidManifestPlaceholders; nbtool gets only the names. Debug builds, nothing is run. Made-up values only.
      1 no property: one NB2018 that names nbexpHost and not applicationId; the build stops before the SDK's manifest
        merger (no XAAMM0000, no merged manifest) and nothing is generated (no cache entry)
      2 -p: with %3B between two pairs: the SDK takes them as one pair (measured with Auth0), nbtool too: NB2018 names
        nbexpHost, the second name
      3 two pairs in an environment variable (plain ';'): builds; the merged manifest has the value and
        dev.nbexp.placeholderapp.nbexp (the app's ApplicationId for ${applicationId}); report.json lists both
      4 the value changed: builds, the binding comes from the cache (the values are not part of any key), the merged
        manifest has the new value
      5 recorded: the same .aar as a plain AndroidLibrary item without the property: the SDK's XAAMM0000 naming
        <nbexpHost>, the failure NB2018 replaces
    NB2019: dev.nbexp.fixture:badmanifest, whose AndroidManifest.xml is not well-formed, declared: NB2019 with its
    coordinate, nothing generated."""
    import glob
    m2 = os.path.join(ANDROID, "m2-fixture")
    aar = os.path.join(m2, "dev", "nbexp", "fixture", "placeholder", "1.0.0", "placeholder-1.0.0.aar")
    body = """<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="NativeBinding.Build" Version="0.1.0" />
  <PropertyGroup><TargetFramework>net11.0-android</TargetFramework><OutputType>Exe</OutputType><SupportedOSPlatformVersion>24</SupportedOSPlatformVersion>
    <ApplicationId>dev.nbexp.%s</ApplicationId><RuntimeIdentifier>android-arm64</RuntimeIdentifier></PropertyGroup>
  <ItemGroup>
    %s
  </ItemGroup>
</Project>
"""
    main = "namespace %s;\n[Android.App.Activity(MainLauncher = true)]\npublic class MainActivity : Android.App.Activity { }\n"
    proj = _android_test_project("PlaceholderApp", body % ("placeholderapp", '<NativeBindingMavenDependency Include="dev.nbexp.fixture:placeholder" Version="1.0.0" Repository="%s" />' % m2),
                                 {"MainActivity.cs": main % "PlaceholderApp"})

    def merged():
        f = next(iter(sorted(glob.glob(os.path.join(DECL, "PlaceholderApp", "obj", "**", "android", "AndroidManifest.xml"), recursive=True))), None)
        return open(f).read() if f else None

    def entries():
        return sorted(glob.glob(os.path.join(NBCACHE, "android", "v1", "bindings", "Placeholder-*")))

    def nb2018(ev):
        return [e for e in ev["nbErrors"] if "NB2018" in e]

    ev, out = abuild(proj, "p1-placeholder-missing")
    e = nb2018(ev)
    step("NB2018: a bundled .aar's manifest uses ${nbexpHost} and the app gives no value: one error naming it (not the built-in "
         "applicationId), the build stops before the SDK's manifest merger (no XAAMM0000, no merged manifest), nothing generated",
         ev["exitCode"] != 0 and len(e) == 1 and "nbexpHost (application, meta-data@value)" in e[0] and "applicationId" not in e[0] and
         "AndroidManifestPlaceholders" in e[0] and "XAAMM0000" not in out and merged() is None and not entries(),
         mergedManifest=merged() is not None, cacheEntries=[os.path.basename(x) for x in entries()], **ev)
    ev, out = abuild(proj, "p2-placeholder-escaped-semicolon", ["-p:AndroidManifestPlaceholders=nbexpOther=1%3BnbexpHost=nbexp-made-up-host-a"])
    e = nb2018(ev)
    step("NB2018 follows the SDK's split: two pairs passed with -p: and %3B are one pair (key nbexpOther), so nbexpHost has no value",
         ev["exitCode"] != 0 and len(e) == 1 and "nbexpHost" in e[0] and "XAAMM0000" not in out, **ev)
    ENV["AndroidManifestPlaceholders"] = "nbexpOther=1;nbexpHost=nbexp-made-up-host-a"
    try:
        ev, out = abuild(proj, "p3-placeholder-supplied")
    finally:
        ENV.pop("AndroidManifestPlaceholders", None)
    m = merged() or ""
    rep = next(iter(glob.glob(os.path.join(DECL, "PlaceholderApp", "obj", "**", "nativebinding", "Placeholder", "report.json"), recursive=True)), None)
    listed = ((json.load(open(rep)).get("bundledContents") or {}).get("manifestPlaceholders") or []) if rep else []
    said = [l.strip()[:300] for l in out.splitlines() if "the bundled manifests use the placeholders" in l][:1]
    step("the value given in AndroidManifestPlaceholders (made up): the app builds, the merged manifest has it and the app's ApplicationId "
         "for ${applicationId}; report.json lists both placeholders; the build says which names it checked (no value in nbtool's output)",
         ev["exitCode"] == 0 and 'android:value="nbexp-made-up-host-a"' in m and 'android:value="dev.nbexp.placeholderapp.nbexp"' in m and
         any("${nbexpHost}" in x for x in listed) and any("${applicationId}" in x and "(built in)" in x for x in listed) and
         bool(said) and "nbexpHost" in said[0] and
         not any("nbexp-made-up-host" in l for l in out.splitlines() if "NativeBinding:" in l or "--manifest-placeholder-names" in l) and
         any('--manifest-placeholder-names "nbexpOther;nbexpHost"' in l for l in out.splitlines()),
         placeholders=listed, message=said, **ev)
    ENV["AndroidManifestPlaceholders"] = "nbexpOther=1;nbexpHost=nbexp-made-up-host-b"
    try:
        ev, out = abuild(proj, "p4-placeholder-changed")
    finally:
        ENV.pop("AndroidManifestPlaceholders", None)
    m = merged() or ""
    step("the value changed: the app builds, the binding is a cache hit (the values are in no key), the merged manifest has the new value",
         ev["exitCode"] == 0 and ev["misses"] == 0 and ev["hits"] >= 1 and 'android:value="nbexp-made-up-host-b"' in m and "nbexp-made-up-host-a" not in m,
         cacheEntries=[os.path.basename(x) for x in entries()], **ev)
    ctl = _android_test_project("PlaceholderControlApp", body % ("placeholdercontrolapp", '<AndroidLibrary Include="%s" Bind="false" />' % aar),
                                {"MainActivity.cs": main % "PlaceholderControlApp"})
    ev, out = abuild(ctl, "p5-placeholder-control")
    amm = sorted({l.strip()[:400] for l in out.splitlines() if "XAAMM0000" in l and "<nbexpHost>" in l})[:2]
    step("recorded: the same .aar as a plain AndroidLibrary item without the property: the SDK's manifest merger fails (XAAMM0000, no value for <nbexpHost>)",
         ev["exitCode"] != 0 and bool(amm), xaamm=amm, **ev)
    bad = _android_test_project("BadManifestApp", body % ("badmanifestapp", '<NativeBindingMavenDependency Include="dev.nbexp.fixture:badmanifest" Version="1.0.0" Repository="%s" />' % m2),
                                {"MainActivity.cs": main % "BadManifestApp"})
    ev, out = abuild(bad, "p6-bad-manifest")
    e = [x for x in ev["nbErrors"] if "NB2019" in x]
    step("NB2019: a bundled .aar whose AndroidManifest.xml is not well-formed XML stops the build with its coordinate (it used to be "
         "bundled with nothing reported); nothing generated",
         ev["exitCode"] != 0 and len(e) == 1 and "dev.nbexp.fixture:badmanifest:1.0.0" in e[0] and "not well-formed" in e[0] and
         not glob.glob(os.path.join(NBCACHE, "android", "v1", "bindings", "Badmanifest-*")), **ev)


def dex_types(apk, prefix):
    """The type descriptors L<prefix>...; found in the classes*.dex of an APK, sorted; None when there is no APK. A dex
    file keeps descriptors as plain strings, and a class R8 removed leaves none when nothing else names it (the classes
    asked about are referenced by nothing)."""
    import zipfile
    if not os.path.exists(apk):
        return None
    found = set()
    with zipfile.ZipFile(apk) as z:
        for n in z.namelist():
            if re.fullmatch(r"classes\d*\.dex", n):
                found.update(m.decode() for m in re.findall(rb"L" + re.escape(prefix.encode()) + rb"[A-Za-z0-9_$/]*;", z.read(n)))
    return sorted(found)


def io_bytes(b):
    import io
    return io.BytesIO(b)


def android_determinism_step(step, alogs):
    """H1: AndroidDeclaredApp's bindings (Greeter: bundled .aar + companion facade; Coroutines: suspend/Flow wrappers)
    generated in two cache directories: every lib/ file (what ships in an app) has the same SHA-256 in both, and none
    contains the home folder, the user name or the cache path."""
    import glob, hashlib
    app = os.path.join(DECL_SRC, "AndroidDeclaredApp", "AndroidDeclaredApp.csproj")
    caches = [os.path.join(ANDROID, "det-cache-a"), os.path.join(WORK, "det", "second-cache-dir-b")]
    libs = []
    rev = ""
    for i, c in enumerate(caches):
        shutil.rmtree(c, ignore_errors=True)
        if i == 0:
            # the first cache is inside a git repository of the run's own (scratch_commit), the second is not: the same
            # bytes in both also means that nothing of the repository a cache is in reaches the binding
            rev = scratch_commit(c, "android determinism")
        code, out, secs = run([DOTNET, "build", app, "-nologo", "-v:n", f"-p:NativeBindingCacheDir={c}",
                               "-p:NativeBindingLockFile=" + os.path.join(DECL, "AndroidDeclaredApp", "NativeBinding.lock.json")],
                              log=os.path.join(alogs, f"d{i + 1}-determinism.log"), timeout=3600)
        files = {}
        for f in sorted(glob.glob(os.path.join(c, "android", "v1", "bindings", "*", "lib", "*"))):
            entry = os.path.basename(os.path.dirname(os.path.dirname(f)))
            files[entry.rsplit("-", 1)[0] + "/" + os.path.basename(f)] = hashlib.sha256(open(f, "rb").read()).hexdigest()
        libs.append((code, files, c))
    same = libs[0][1] == libs[1][1] and len(libs[0][1]) > 0
    needles = [os.path.expanduser("~"), toolchain.leak_user(), ROOT, "nbcache", "det-cache-a", "second-cache-dir-b", "/tmp/"]
    leaks = []
    for f in glob.glob(os.path.join(caches[0], "android", "v1", "bindings", "*", "lib", "*")):
        data = open(f, "rb").read()
        for n in needles:
            if n and (n.encode() in data or n.encode("utf-16-le") in data):
                leaks.append(os.path.basename(f) + ": " + ("<home>" if n == os.path.expanduser("~") else "<user>" if n == toolchain.leak_user() else os.path.basename(n.rstrip("/")) or n))
        if f.endswith(".aar"):
            import zipfile
            with zipfile.ZipFile(f) as z:
                for info in z.infolist():
                    inner = z.read(info.filename)
                    for n in needles:
                        if n and n.encode() in inner:
                            leaks.append(os.path.basename(f) + "!" + info.filename)
    differ = sorted(k for k in set(libs[0][1]) | set(libs[1][1]) if libs[0][1].get(k) != libs[1][1].get(k))
    step("determinism: the same plans generated in two cache directories give byte-identical lib/ files (DLL, .aar) without local paths",
         libs[0][0] == 0 and libs[1][0] == 0 and same and not leaks,
         exitCodes=[libs[0][0], libs[1][0]], files=libs[0][1], differ=differ, leaks=sorted(set(leaks)))
    control, csecs = sdk_default_names_commit(caches[0], rev, os.path.join(alogs, "d3-sdk-default-control.log"))
    step("recorded: the first of the two cache directories is inside a git repository of the run's own, and a plain class library built "
         "there names its commit (the SDK's default)", bool(rev) and control, commit=rev[:12], plainLibraryNamesCommit=control, seconds=csecs)
    known = [rev, checkout_commit()]
    naming, scanned = {}, 0
    for c in caches:
        for f in sorted(glob.glob(os.path.join(c, "android", "v1", "bindings", "*", "lib", "*"))):
            data = open(f, "rb").read()
            scanned += 1
            found = named_commits(data, known)
            if f.endswith(".aar"):
                import zipfile
                with zipfile.ZipFile(f) as z:
                    for info in z.infolist():
                        found += named_commits(z.read(info.filename), known)
            if found:
                naming[os.path.relpath(f, WORK)] = sorted(set(found))
    step("no lib/ file of either cache names a commit (of the cache's repository or of this checkout)",
         bool(rev) and scanned > 0 and not naming, files=scanned, naming=naming)
    for c in caches:
        shutil.rmtree(c, ignore_errors=True)


def android_corpus_step(extra=False):
    """7b: the 16 corpus libraries (or, with extra, the corpus extension of corpus-extra.json) declared in MAUI Android
    apps, compile only, one at a time; every downloaded archive scanned for annotation processor registrations."""
    out = os.path.join(ANDROID, "corpus-extra" if extra else "corpus")
    # the corpus apps take NativeBinding.Build from .work/feed (each with its own packages folder): packed from this tree
    # first, so that a partial run (--only android-corpus) cannot test an older package
    repack_feed(os.path.join(ANDROID, "logs", "pack-corpus-extra.log" if extra else "pack-corpus.log"))
    cmd = [sys.executable, "-I", "-u", "scripts/android_corpus.py", "--out", out]
    if extra:
        cmd += ["--corpus-file", "reference/measurement/tools/corpus-extra.json"]
    code, text, secs = run(cmd, log=os.path.join(ANDROID, "logs", "corpus-extra.log" if extra else "corpus.log"), timeout=6 * 3600)
    summ = json.load(open(os.path.join(out, "summary.json"))) if os.path.exists(os.path.join(out, "summary.json")) else {}
    libs = []
    for lid, r in summ.items():
        reports = []
        for rp in sorted(__import__("glob").glob(os.path.join(out, lid, "reports", "*.report.json"))):
            j = json.load(open(rp))
            reports.append({"id": j.get("id"), "mode": j.get("mode"), "status": j.get("status"), "members": j.get("members"),
                            "reasons": dict(list((j.get("reasons") or {}).items())[:5]), "microsoftAssemblies": j.get("microsoftAssemblies"),
                            "processorRegistrationsRemoved": j.get("annotationProcessorRegistrationsRemoved") or [],
                            # shortened forms of Kotlin default arguments (JNI overloads; AndroidBinding.Defaults.cs)
                            "shortenedForms": {k: v for k, v in (j.get("shortenedForms") or {}).items() if k != "skippedByReason"}})
        # packageProblem: what android_corpus.py found when it compared the package the build used with the feed's; a
        # result without the key (an older script) counts as not checked, which the gate reports
        libs.append({"id": lid, "exitCode": r["exitCode"], "apkBuilt": r["apkBuilt"], "seconds": r["seconds"], "errors": r["errors"][:3], "reports": reports,
                     "packageProblem": r["packageProblem"] if "packageProblem" in r else "the package check did not run for this build",
                     "archivesScanned": r.get("archivesScanned"), "processorServices": r.get("annotationProcessorServices") or []})
    ep_json = os.path.join(ANDROID, "corpus-extra-entry-points.json" if extra else "corpus-entry-points.json")
    ep_cmd = [sys.executable, "-I", "scripts/check_android_entry_points.py", "--corpus", out, "--json", ep_json]
    if extra:
        ep_cmd += ["--spec", "reference/measurement/android/entry-points-extra.json"]
    run(ep_cmd)
    ep = json.load(open(ep_json)) if os.path.exists(ep_json) else None
    return {"libraries": libs, "entryPoints": ep, "seconds": secs}


ANDROID_BASELINE = os.path.join(ROOT, "verification", "android-baseline.json")


def android_gate(summary):
    """What the Android corpus and run-time steps must not lose (verification/android-baseline.json): a corpus app builds
    unless the baseline names it with the reason; an entry point that passed in the baseline passes; a run-time app that
    was built passes all its checks; the emulator ran. Entries are added to the baseline by
    scripts/update_android_baseline.py, never removed or loosened by a run."""
    base = json.load(open(ANDROID_BASELINE)) if os.path.exists(ANDROID_BASELINE) else {}
    known = base.get("knownBuildFailures") or {}
    fails, notes = [], []
    for lid, b in (((summary.get("androidRuntime") or {}).get("builds")) or {}).items():
        if isinstance(b, dict) and b.get("packageProblem"):
            fails.append(f"{lid} (run-time app): not built with this tree's NativeBinding.Build: {b['packageProblem']}")

    def reason(lid):
        k = known[lid]
        return k["reason"] if isinstance(k, dict) else k

    def other_reason(lid, errors):
        """A known failure must still fail for the recorded reason: its "errorMatches" (a regular expression) must be
        found in the build errors. Else something else broke first, which is a new failure."""
        k = known[lid]
        rx = k.get("errorMatches") if isinstance(k, dict) else None
        if rx and not any(re.search(rx, e) for e in errors or []):
            return (f"{lid}: fails for another reason than the baseline records (expected an error matching /{rx}/): "
                    + ("; ".join(e[:300] for e in (errors or [])[:2]) or "no error text"))
        return None
    for ckey in ("androidCorpus", "androidCorpusExtra"):
        for lib in (summary.get(ckey) or {}).get("libraries") or []:
            if lib.get("packageProblem"):
                fails.append(f"{lib.get('id')}: not built with this tree's NativeBinding.Build: {lib['packageProblem']}")
        ac = summary.get(ckey)
        if not ac:
            continue
        for l in ac["libraries"]:
            if not l["apkBuilt"] and l["id"] not in known:
                fails.append(f"{l['id']}: the app that declares it does not build ({'; '.join(e[:200] for e in l['errors'][:2]) or 'no APK'})")
            elif l["apkBuilt"] and l["id"] in known:
                notes.append(f"{l['id']} builds now; its entry in knownBuildFailures can go ({reason(l['id'])[:120]})")
            elif not l["apkBuilt"] and other_reason(l["id"], l["errors"]):
                fails.append(other_reason(l["id"], l["errors"]))
        now = (ac.get("entryPoints") or {}).get("libraries") or {}
        for lib, patterns in (base.get("entryPoints") or {}).items():
            if lib not in now:
                continue
            ok = {i["pattern"] for i in now[lib]["items"] if i["ok"]}
            for pat in patterns:
                if pat not in ok:
                    fails.append(f"{lib}: an entry point that passed in the baseline does not pass: {pat}")
        if not ac.get("entryPoints"):
            fails.append(f"{ckey}: the entry-point check produced no result")
    rt = summary.get("androidRuntime")
    if rt:
        if (rt.get("emulator") or {}).get("notRun"):
            fails.append("run-time apps not run: " + rt["emulator"]["notRun"])
        for lid, b in (rt.get("builds") or {}).items():
            if not b.get("apk") and lid not in known:
                fails.append(f"run-time app {lid} does not build ({'; '.join(e[:200] for e in (b.get('errors') or [])[:2]) or 'no APK'})")
            elif not b.get("apk") and other_reason(lid, b.get("errors")):
                fails.append("run-time app " + other_reason(lid, b.get("errors")))
        built = sum(1 for b in (rt.get("builds") or {}).values() if b.get("apk"))
        apps = rt.get("apps") or {}
        if not (rt.get("emulator") or {}).get("notRun") and len(apps) < built:
            fails.append(f"{built} run-time apps were built but only {len(apps)} reported a result")
        for app, r in apps.items():
            if not r.get("passed"):
                fails.append(f"run-time app {app} did not pass ({r.get('error') or [l for l in r.get('lines', []) if ' FAIL ' in l][:2] or 'did not finish'})")
    return {"baseline": os.path.relpath(ANDROID_BASELINE, ROOT) if base else None, "failures": fails, "notes": notes}


def android_runtime_step():
    """7c: corpus libraries at run time on the read-only emulator with made-up keys (approved 2026-11-27)."""
    out = os.path.join(ANDROID, "runtime")
    repack_feed(os.path.join(ANDROID, "logs", "pack-runtime.log"))
    code, text, secs = run([sys.executable, "-I", "-u", "scripts/android_runtime_corpus.py", "--out", out, "--only", "Mixpanel,OkHttp,Firebase,Coil,Facebook,Intercom,RcAmp,RcAmpR8"],
                           log=os.path.join(ANDROID, "logs", "runtime-corpus.log"), timeout=4 * 3600)
    r = json.load(open(os.path.join(out, "result.json"))) if os.path.exists(os.path.join(out, "result.json")) else {}
    run_ = r.get("run") or {}
    return {"builds": r.get("builds"), "emulator": {k: v for k, v in run_.items() if k != "apps"},
            "apps": {k: {"passed": v.get("passed"), "lines": v.get("lines", []), "error": v.get("error"), "log": (v.get("log") or [])[-30:]} for k, v in (run_.get("apps") or {}).items()},
            "seconds": secs}


USERS_DIR = "/" + "Users" + "/"        # macOS home-folder root, spelled so that this file does not contain it
OWN_KINDS = ("toy", "fixture")      # packages of our own: never in the third-party totals


def scrub(obj):
    """Repository-relative paths in everything the summary records: the checkout becomes '.', the home folder '~', and
    any other occurrence of the user name '<user>' (verification/ is published with the repository)."""
    home = os.path.expanduser("~")
    user = os.path.basename(home)
    roots = sorted({ROOT, os.path.realpath(ROOT), os.path.realpath(ROOT).replace("/private/", "/", 1)}, key=len, reverse=True)
    if isinstance(obj, str):
        for r in roots:
            obj = obj.replace(r + "/", "./").replace(r, ".")
        obj = obj.replace(home, "~")
        return obj.replace(user, "<user>") if user else obj
    if isinstance(obj, list):
        return [scrub(x) for x in obj]
    if isinstance(obj, dict):
        return {scrub(k): scrub(v) for k, v in obj.items()}
    return obj


PUBLISHED = ("verification", "scripts", "src", "tests", "docs")


def publishable_leaks():
    """Files under the published folders that contain the home-folder root or the user name (bin/obj build output excluded;
    the user name as toolchain.leak_user() gives it) anywhere but inside the repository address of <RepositoryUrl>
    (toolchain.publishable_leak; its control is leak_gate_control below)."""
    needles = [USERS_DIR, toolchain.leak_user()]
    bad = []
    for top in PUBLISHED:
        for dp, dns, fs in os.walk(os.path.join(ROOT, top)):
            dns[:] = [d for d in dns if d not in ("bin", "obj", ".build", ".swiftpm", "__pycache__")]   # git-ignored build output
            for f in fs:
                data = open(os.path.join(dp, f), "rb").read()
                if toolchain.publishable_leak(data, needles):
                    bad.append(os.path.relpath(os.path.join(dp, f), ROOT))
    return sorted(bad)


def leak_gate_control():
    """The control of the gate above and of the package check of P4: synthetic data made of the real repository address,
    the real account name and the home-folder root; the address alone passes, everything else fails
    (toolchain.leak_gate_control). A gate that stopped biting fails the run."""
    ok, cases = toolchain.leak_gate_control(USERS_DIR)
    return {"ok": ok, "repositoryAddress": bool(toolchain.repository_url()), "cases": cases}


def write_summary(summary):
    os.makedirs(os.path.join(ROOT, "verification"), exist_ok=True)
    summary = scrub(summary)
    json.dump(summary, open(os.path.join(ROOT, "verification", "summary.json"), "w"), indent=1)
    L = []
    L.append("# Verification summary\n")
    tc = summary["toolchain"]
    L.append(f"Run: {summary['started']} → {summary['finished']} on {tc['xcode']} ({tc.get('swift', '')}), dotnet {tc['dotnet']}"
             + (f", iOS packs {', '.join(tc.get('iosRefPacks') or [])}, simulator {tc.get('simulator')}" if tc.get("simulator") else "") + ". "
             f"Command: `{summary['command']}`\n")
    u = summary.get("unitTests")
    if u:
        L.append(f"Unit tests: **{'PASS' if u['ok'] else 'FAIL'}** ({u['passed']} passed, {u['failed']} failed)\n")
    L.append(f"P0 (toy end to end on the simulator): **{summary.get('p0', 'not run')}**\n")
    p3 = summary.get("p3")
    if p3:
        L.append(f"P3 (toy compiled with NativeAOT, Release + PublishAot; every other app runs on CoreCLR, the .NET 11 default): **{'PASS' if p3.get('passed') else 'FAIL'}**" + (f" — {p3.get('reason')}" if p3.get("reason") else "") + "\n")
        if p3.get("lines"):
            L.append("```\n" + "\n".join(p3["lines"]) + "\n```\n")
    d = summary.get("declared")
    if d:
        L.append(f"P4 (apps that only declare packages, NativeBinding.Build from a local feed): **{'PASS' if d['ok'] else 'FAIL'}** — details in the P4 section below\n")
    L.append("## Libraries\n")
    L.append("| Library | Version | Library builds | Wrapper compiles | Binding compiles | Members | Emitted | of which partially | Skipped by rule | Dropped by fallback | Entry points | Runtime |")
    L.append("|---|---|---|---|---|---:|---:|---:|---:|---:|---:|---|")

    def b(x):
        return "yes" if x is True else ("no" if x is False else "–")
    for e in summary["libraries"]:
        m = e.get("members") or {}
        rt = e.get("runtime")
        rts = "–" if rt is None else ("PASS" if rt.get("passed") else "FAIL")
        ep = (summary.get("entryPoints") or {}).get("libraries", {}).get(e["id"])
        eps = f"{ep['passed']}/{ep['total']}" if ep else "–"
        L.append(f"| {e['id']} | {e.get('version') or 'local'} | {b(e.get('libraryBuild'))} | {b(e.get('wrapperCompiles'))} | {b(e.get('bindingCompiles'))} | "
                 f"{m.get('total', '–')} | {m.get('emitted', '–')} | {m.get('emittedPartially', '–')} | {m.get('skippedByRule', '–')} | {m.get('droppedByFallback', '–')} | {eps} | {rts} |")
    t = summary.get("totals", {})
    L.append(f"\nTotals over the third-party libraries whose binding compiled ({t.get('libraries', 0)} libraries; our own packages "
             f"{', '.join(e['id'] for e in summary['libraries'] if e.get('kind') in OWN_KINDS) or 'none'} excluded): {t.get('total', 0)} members, "
             f"{t.get('emitted', 0)} emitted ({t.get('emittedPct', 0)} %; {t.get('emittedPartially', 0)} of them partially), {t.get('skippedByRule', 0)} skipped by rule, "
             f"{t.get('droppedByFallback', 0)} dropped by the compile fallback.\n")
    L.append("Members = public callable members (functions, initializers, properties, subscripts) after excluding implicit, SPI, internal, "
             "underscored, override, operator and Codable/Hashable boilerplate declarations, and members of extensions on external types. "
             "\"Partially\" = emitted, but only as shortened default-argument variants: the variant with every parameter is not bound "
             "(`fullSignature: false` in report.json). Per-declaration detail: `.work/libs/<id>/out/report.json`.\n")
    sdks = summary.get("sdks")
    if sdks:
        L.append("## Binary / Objective-C and vendor SDKs (`--sdks`; compiled and linked here; run time: `scripts/verify_vendor.py`)\n")
        L.append("| SDK | Version | Modules | Library builds | Wrapper compiles | Binding compiles | Members | Emitted | Skipped by rule | Dropped by fallback (Swift / C#) | C# fallback iterations | Entry points | Seconds | Lowest free disk |")
        L.append("|---|---|---|---|---|---|---:|---:|---:|---|---:|---:|---:|---:|")
        for e in sdks:
            if e.get("notRun") and not e.get("members"):
                L.append(f"| {e['id']} | {e.get('version')} | not run: {e['notRun']} |||||||||||")
                continue
            m = e.get("members") or {}
            ep_ = (summary.get("entryPoints") or {}).get("libraries", {}).get(e["id"])
            eps_ = f"{ep_['passed']}/{ep_['total']}" if ep_ else "–"
            kinds = ", ".join(f"{k} ({v.split(' ')[0]})" for k, v in (e.get("moduleKinds") or {}).items()) or ", ".join(e.get("modules") or []) or "–"
            L.append(f"| {e['id']} | {e.get('version')} | {kinds} | {b(e.get('libraryBuild'))} | {b(e.get('wrapperCompiles'))} | {b(e.get('bindingCompiles'))} | "
                     f"{m.get('total', '–')} | {m.get('emitted', '–')} | {m.get('skippedByRule', '–')} | {m.get('droppedByFallbackSwift', '–')} / {m.get('droppedByFallbackBinding', '–')} | "
                     f"{e.get('csFallbackIterations', '–')} | {eps_} | "
                     f"{e.get('seconds', '–')} | {e.get('lowestFreeGB', '–')} GB |" + (f" {e['notRun']}" if e.get("notRun") else ""))
        for e in sdks:
            if e.get("failure"):
                L.append(f"- **{e['id']}** failed at {e.get('stage')}: {e['failure']}")
            if e.get("carriedResources") or e.get("extraFrameworks"):
                L.append(f"- **{e['id']}** carried: resources {e.get('carriedResources') or []}, dynamic frameworks {e.get('extraFrameworks') or []}")
        L.append("")
    ep = summary.get("entryPoints")
    if ep:
        L.append("## Entry points\n")
        L.append(f"`scripts/check_entry_points.py` against `verification/entry-points.json`: **{ep['passed']}/{ep['total']}** entry points, "
                 f"**{ep['librariesComplete']}/{len(ep['libraries'])}** libraries with every entry point bound."
                 + (" Libraries not generated in this run are checked against their report from an earlier run, if any." if ep.get("partialRun") else "")
                 + (f" Not run (generated only with `--sdks`, left out of the totals): {', '.join(ep['notRun'])}." if ep.get("notRun") else "") + "\n")
        for lib, r in ep["libraries"].items():
            missing = [i for i in r["items"] if not i["ok"]]
            if missing:
                L.append(f"- **{lib}** {r['passed']}/{r['total']}: " + "; ".join(f"`{i.get('path', i['pattern'])}` ({i['why']})" for i in missing))
        L.append("")
    fails = [e for e in summary["libraries"] if e.get("failure")]
    if fails:
        L.append("## Failures\n")
        for e in fails:
            L.append(f"- **{e['id']}** at `{e.get('stage')}`: {e['failure']}")
            for er in e.get("errors") or []:
                L.append(f"  - `{er[:300]}`")
        L.append("")
    L.append("## Runtime checks (simulator, generated code only)\n")
    for e in summary["libraries"]:
        rt = e.get("runtime")
        if rt is None:
            continue
        L.append(f"### {e['id']} ({rt.get('app')}): {'PASS' if rt.get('passed') else 'FAIL'}" + (f" — {rt.get('reason')}" if rt.get("reason") else ""))
        L.append("```")
        for line in rt.get("lines", []):
            L.append(line)
        for er in rt.get("errors", []) or []:
            L.append("build error: " + er)
        L.append("```")
    if d:
        L.append("\n## P4: declared packages (tests/declared, `NativeBindingSwiftPackage` items)\n")
        L.append("Every build below is a plain `dotnet build -v:n` of a project in `tests/declared` (logs in `.work/declared/logs/`). "
                 "\"nbtool processes\" counts the `NativeBinding: start <process>` lines nbtool prints for every process it starts; "
                 "\"xcodebuild in log\" counts every log line that mentions xcodebuild.\n")
        L.append("| Step | Result | Seconds | Cache miss / hit | nbtool processes | xcodebuild in log | Errors |")
        L.append("|---|---|---:|---|---:|---:|---|")
        for st in d["steps"]:
            procs = st.get("processStarts")
            L.append(f"| {st['name']} | {'PASS' if st['ok'] else 'FAIL'} | {st.get('seconds', '–')} | "
                     f"{st.get('misses', '–')} / {st.get('hits', '–')} | {len(procs) if procs is not None else '–'} | {st.get('xcodebuildMentions', '–')} | "
                     f"{'; '.join(e[:160] for e in st.get('nbErrors') or []) or '–'} |")
        for st in d["steps"]:
            extra = {k: st[k] for k in ("bindingReferences", "binaries", "newEntries", "nativeBindingTargetRuns", "userNameInPackage", "reason") if k in st}
            if st.get("builds"):
                extra["builds"] = [{k: b[k] for k in ("exitCode", "misses", "hits", "waited", "log")} for b in st["builds"]]
            if extra:
                L.append(f"- {st['name']}: `{json.dumps(extra)}`")
        for key, title in (("runtime", "DeclaredApp"), ("mauiRuntime", "MauiDeclaredApp"), ("objcRuntime", "ObjcDeclaredApp")):
            rt = d.get(key)
            if rt:
                L.append(f"\n{title} on the simulator: **{'PASS' if rt.get('passed') else 'FAIL'}**\n```\n" + "\n".join(rt.get("lines", [])) + "\n```")
        if d.get("packageFiles"):
            L.append("\nPackage content: " + ", ".join(f"`{f}`" for f in d["packageFiles"]) + f". Cache size after the step: {d.get('cacheSizeMB')} MB.")
    a = summary.get("android")
    if a:
        L.append("\n## A: Android, declared Maven libraries of our own code (`NativeBindingMavenDependency`)\n")
        L.append("| Step | Result | Seconds | Cache miss / hit | nbtool processes | Errors |")
        L.append("|---|---|---:|---|---:|---|")
        for st in a["steps"]:
            procs = st.get("processStarts")
            res_ = "not run: " + st["notRun"] if st.get("notRun") else ("PASS" if st["ok"] else "FAIL")
            L.append(f"| {st['name']} | {res_} | {st.get('seconds', '–')} | {st.get('misses', '–')} / {st.get('hits', '–')} | "
                     f"{len(procs) if procs is not None else '–'} | {'; '.join(e[:160] for e in st.get('nbErrors') or []) or '–'} |")
        for bid, rep in (a.get("reports") or {}).items():
            L.append(f"\n{bid} binding: `{json.dumps(rep)}`")
        for app, r in ((a.get("emulator") or {}).get("apps") or {}).items():
            L.append(f"\n{app} on the read-only emulator ({a['emulator'].get('device', '')}): **{'PASS' if r.get('passed') else 'FAIL'}**\n```\n" + "\n".join(r.get("lines") or [r.get("error") or ""]) + "\n```")
        if (a.get("emulator") or {}).get("notRun"):
            L.append(f"\nEmulator runs: **not run** — {a['emulator']['notRun']}")
    for ckey, ctitle, cspec in (("androidCorpus", "the 16 Android corpus libraries", "entry-points.json"),
                                ("androidCorpusExtra", "the Android corpus extension (reference/measurement/tools/corpus-extra.json)", "entry-points-extra.json")):
      ac = summary.get(ckey)
      if ac:
        L.append(f"\n## A: {ctitle}, each declared in a .NET MAUI Android app (`--android-corpus`, compile and link only)\n")
        L.append("| Library | Build | APK | Seconds | Declaration | Mode | Members | Usable | of which through the companion facade | of which full parameter list only | of which with shortened forms (overloads) | Bound, not usable | Not bound | Entry points |")
        L.append("|---|---|---|---:|---|---|---:|---:|---:|---:|---:|---:|---:|---:|")
        epl = (ac.get("entryPoints") or {}).get("libraries", {})
        for l in ac["libraries"]:
            eps = epl.get(l["id"])
            eps = f"{eps['passed']}/{eps['total']}" if eps else "–"
            reps = l["reports"] or [{}]
            for i, r in enumerate(reps):
                m = r.get("members") or {}
                L.append(f"| {l['id'] if i == 0 else ''} | {('PASS' if l['exitCode'] == 0 else 'FAIL') if i == 0 else ''} | {('yes' if l['apkBuilt'] else 'no') if i == 0 else ''} | "
                         f"{l['seconds'] if i == 0 else ''} | {r.get('id', '–')} | {r.get('mode', '–')} | {m.get('total', '–')} | {m.get('emitted', '–')} | "
                         f"{m.get('emittedThroughFacade', '–')} | {m.get('emittedWithoutShortenedForms', m.get('emittedPartially', '–'))} | {m.get('emittedWithShortenedForms', '–')} ({m.get('shortenedFormOverloads', '–')}) | {m.get('notUsable', '–')} | "
                         f"{(m.get('dropped', 0) + m.get('skippedByRule', 0)) if m else '–'} | {eps if i == 0 else ''} |")
        for l in ac["libraries"]:
            if l["errors"]:
                L.append(f"- **{l['id']}** build errors: " + "; ".join(f"`{e[:260]}`" for e in l["errors"]))
            L.append(f"- **{l['id']}** annotation processor registrations in the {l.get('archivesScanned', '–')} downloaded/restored archives: "
                     + ("; ".join(f"`{x}`" for x in l["processorServices"]) if l.get("processorServices") else "none"))
            for r in l["reports"]:
                if r.get("processorRegistrationsRemoved"):
                    L.append(f"- **{l['id']}** ({r.get('id')}) registrations removed from the bundled copies: " + "; ".join(r["processorRegistrationsRemoved"]))
                if r.get("reasons"):
                    L.append(f"- **{l['id']}** ({r.get('id')}) top reasons for members that are not usable: " + "; ".join(f"{k} ({v})" for k, v in r["reasons"].items()))
        ep = ac.get("entryPoints")
        if ep:
            L.append(f"\nAndroid entry points (`scripts/check_android_entry_points.py`, `reference/measurement/android/{cspec}`): **{ep['passed']}/{ep['total']}**, "
                     f"**{ep['librariesComplete']}/{len(ep['libraries'])}** libraries complete.\n")
            for lib, r in ep["libraries"].items():
                missing = [i for i in r["items"] if not i["ok"]]
                if missing:
                    L.append(f"- **{lib}** {r['passed']}/{r['total']}: " + "; ".join(f"`{i.get('path', i['pattern'])}` ({i['why'][:200]})" for i in missing))
    rt = summary.get("androidRuntime")
    if rt:
        L.append("\n## A: corpus libraries at run time, read-only emulator, made-up keys (`--android-runtime`)\n")
        L.append("Builds: " + ", ".join(f"{k} {'apk' if v.get('apk') else 'FAILED'}" for k, v in (rt.get("builds") or {}).items()) + ".")
        if (rt.get("emulator") or {}).get("notRun"):
            L.append(f"\nEmulator: **not run** — {rt['emulator']['notRun']}")
        for app, r in (rt.get("apps") or {}).items():
            L.append(f"\n{app}: **{'PASS' if r.get('passed') else 'FAIL'}** (REFUSED = the SDK rejected the made-up key; the rejection reached C#)\n```\n" + "\n".join(r.get("lines") or [r.get("error") or ""] ) + "\n```")
            if not r.get("passed") and r.get("log"):
                L.append("Last log lines (warnings and errors):\n```\n" + "\n".join(x[:220] for x in r["log"]) + "\n```")
    sd = summary.get("sharedDeps")
    if sd:
        L.append("\n## P5: declared packages that share a dependency (tests/fixtures/SharedDeps)\n")
        L.append("docs/research/shared-dependencies.md. Logs in `.work/declared/logs/p5-*`.\n")
        L.append("| Step | Result | Seconds | Cache miss / hit | nbtool processes | Errors |")
        L.append("|---|---|---:|---|---:|---|")
        for st in sd["steps"]:
            procs = st.get("processStarts")
            L.append(f"| {st['name']} | {'PASS' if st['ok'] else 'FAIL'} | {st.get('seconds', '–')} | {st.get('misses', '–')} / {st.get('hits', '–')} | "
                     f"{len(procs) if procs is not None else '–'} | {'; '.join(e[:220] for e in st.get('nbErrors') or []) or '–'} |")
        for st in sd["steps"]:
            extra = {k: st[k] for k in ("frameworks", "groupMessage", "bindingReferences", "reason") if k in st}
            if extra:
                L.append(f"- {st['name']}: `{json.dumps(extra)}`")
        for key, title in (("runtime", "SharedDepsApp"), ("declaredRuntime", "DeclaredApp")):
            rt = sd.get(key)
            if rt:
                L.append(f"\n{title} on the simulator: **{'PASS' if rt.get('passed') else 'FAIL'}**\n```\n" + "\n".join(rt.get("lines", [])) + "\n```")
    L.append("\n## Top skip reasons per library\n")
    for e in summary["libraries"]:
        if e.get("topSkipReasons"):
            L.append(f"- **{e['id']}**: " + "; ".join(f"{k} ({v})" for k, v in e["topSkipReasons"].items()))
    open(os.path.join(ROOT, "verification", "summary.md"), "w").write("\n".join(L) + "\n")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--only", help="comma-separated library ids (toy = ToyLib), e.g. toy,Mantis")
    ap.add_argument("--no-runtime", action="store_true", help="skip the simulator apps")
    ap.add_argument("--no-unit", action="store_true", help="skip the unit tests")
    ap.add_argument("--coreclr", action="store_true", help="P3 (optional): also run the toy app compiled with NativeAOT (Release, "
                    "PublishAot=true); every other app runs on CoreCLR, the .NET 11 default. The flag's name is kept from .NET 10")
    ap.add_argument("--no-declared", action="store_true", help="skip P4 (apps that declare packages through NativeBinding.Build)")
    ap.add_argument("--sdks", action="store_true", help="also generate the binary / Objective-C SDKs of corpus-binary.json and corpus-extra.json "
                    "(compile and link only, several GB of downloads, one at a time)")
    ap.add_argument("--no-android", action="store_true", help="skip A (Android: our own Maven library declared in apps, emulator run)")
    ap.add_argument("--android-corpus", action="store_true", help="also declare the 16 Android corpus libraries in MAUI apps (compile only, one at a time)")
    ap.add_argument("--android-runtime", action="store_true", help="also run corpus libraries on the read-only emulator with made-up keys (phase 3)")
    args = ap.parse_args()

    # fixture packages are generated and run like a library but are not part of the corpus totals
    libs = [{"id": "ToyLib", "kind": "toy", "path": "reference/toy/ToyLib", "products": ["ToyLib"]},
            {"id": "Rules", "kind": "fixture", "path": "tests/fixtures/RulesPkg", "products": ["Rules"]},
            {"id": "ObjcKit", "kind": "fixture", "path": "tests/fixtures/ObjcPkg", "products": ["ObjcKit"]},
            {"id": "BinKit", "kind": "fixture", "path": ".work/fixtures/BinPkg", "products": ["BinKit"], "slice": "both",
             "prebuild": "tests/fixtures/BinPkg/build_binaries.py"}] + load_corpus()
    run_declared = not args.no_declared
    run_android = not args.no_android
    run_shared = run_declared
    run_layer = run_declared
    if args.only:
        want = {w.strip().lower() for w in args.only.split(",") if w.strip()}
        want = {"toylib" if w == "toy" else w for w in want}
        run_declared = "declared" in want
        want.discard("declared")
        run_android = "android" in want
        want.discard("android")
        if "android-corpus" in want:
            args.android_corpus = True
            want.discard("android-corpus")
        run_shared = "shareddeps" in want
        want.discard("shareddeps")
        run_layer = "buildlayer" in want
        want.discard("buildlayer")
        if "sdks" in want:          # --only sdks: the SDK step alone (with --sdks implied)
            args.sdks = True
            want.discard("sdks")
        libs = [l for l in libs if l["id"].lower() in want]
        unknown = want - {l["id"].lower() for l in libs}
        if unknown:
            print("unknown library ids:", ", ".join(sorted(unknown)))
            return 2

    # clean start
    if not args.only and os.path.isdir(WORK):
        say("removing .work/")
        shutil.rmtree(WORK, ignore_errors=True)
    else:
        for l in libs:
            shutil.rmtree(os.path.join(WORK, "libs", l["id"]), ignore_errors=True)
        shutil.rmtree(os.path.join(WORK, "build"), ignore_errors=True)
    os.makedirs(WORK, exist_ok=True)

    why = toolchain.check()
    if why:
        say("toolchain not usable: " + why)
        return 2
    summary = {"started": datetime.datetime.now().isoformat(timespec="seconds"), "command": "scripts/verify.sh " + " ".join(sys.argv[1:]),
               "toolchain": toolchain.recorded(), "libraries": []}

    say("building the tool")
    code, out, _ = run([DOTNET, "build", "src/NativeBinding.Tool", "-nologo", "-v:q"], log=os.path.join(WORK, "verify", "tool-build.log"))
    if code != 0:
        say("tool build FAILED")
        print(out[-3000:])
        summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
        summary["p0"] = "not run (tool build failed)"
        write_summary(summary)
        return 1

    if not args.no_unit:
        summary["unitTests"] = unit_tests()

    booted = [False]
    p0 = None
    if args.sdks:
        # first, while the disk is emptiest (.work was just cleaned): Firebase alone needs about 2.5 GB at its peak
        say("SDKs: binary / Objective-C SDKs, compile and link only")
        summary["sdks"] = sdk_step()
        summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
        write_summary(summary)
    try:
        for lib in libs:
            entry = generate(lib)
            if lib["id"] in APPS and not args.no_runtime:
                if entry.get("bindingCompiles"):
                    entry["runtime"] = runtime(lib["id"], booted)
                else:
                    entry["runtime"] = {"app": APPS[lib["id"]][0], "passed": False, "reason": "binding did not compile", "checks": [], "lines": []}
            if lib["id"] == "ToyLib" and args.coreclr and entry.get("bindingCompiles"):
                summary["p3"] = nativeaot_toy(booted)
                say("P3 (NativeAOT): " + ("PASS" if summary["p3"].get("passed") else "FAIL " + str(summary["p3"].get("reason"))))
            if lib["id"] == "ToyLib":
                rt = entry.get("runtime")
                if rt is not None:
                    # the main run is the CoreCLR proof (the .NET 11 iOS default): the toy app must say so
                    rt["runtimeLine"] = runtime_line(rt)
                    if rt.get("passed") and ("mono=False" not in rt["runtimeLine"] or rt.get("bundleRuntime") != "coreclr"):
                        rt["passed"] = False
                        rt["reason"] = (f"the toy app did not run on CoreCLR: bundle {rt.get('bundleRuntime')}, "
                                        + (rt["runtimeLine"] or "no runtime line"))
                p0 = bool(entry.get("wrapperCompiles") and entry.get("bindingCompiles") and (rt is None or rt.get("passed")))
                summary["p0"] = ("PASS" if p0 else "FAIL") + (" (runtime not run)" if rt is None else "")
            summary["libraries"].append(entry)
            ok = [e for e in summary["libraries"] if e.get("bindingCompiles") and e.get("kind") not in OWN_KINDS]
            tot = {k: sum((e.get("members") or {}).get(k, 0) for e in ok) for k in ("total", "emitted", "emittedPartially", "skippedByRule", "droppedByFallback", "excluded")}
            tot["libraries"] = len(ok)
            tot["emittedPct"] = round(100 * tot["emitted"] / tot["total"], 1) if tot["total"] else 0
            summary["totals"] = tot
            summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
            write_summary(summary)   # keep the summary current while the run goes on
        if run_declared and not args.no_declared:
            say("P4: apps that declare Swift packages (NativeBinding.Build)")
            summary["declared"] = declared_step(booted, args.no_runtime)
            say("P4: " + ("PASS" if summary["declared"]["ok"] else "FAIL"))
            summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
            write_summary(summary)
        if (run_declared or run_shared) and not args.no_declared:
            say("P5: declared packages that share a dependency")
            summary["sharedDeps"] = shared_deps_step(booted, args.no_runtime, fresh_feed=not run_declared)
            say("P5: " + ("PASS" if summary["sharedDeps"]["ok"] else "FAIL"))
            summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
            write_summary(summary)
        if (run_declared or run_layer) and not args.no_declared:
            if not (run_declared or run_shared):
                ensure_feed()
            say("P6: build and cache layer (lock file, damaged entry, deterministic assemblies, design-time state, odd paths)")
            summary["buildLayer"] = build_layer_step(booted, args.no_runtime)
            say("P6: " + ("PASS" if summary["buildLayer"]["ok"] else "FAIL"))
            summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
            write_summary(summary)
    finally:
        if booted[0]:
            say("shutting the simulator down")
            simulator("shutdown")
    if (run_android and not args.no_android) or args.android_corpus or args.android_runtime:
        # every Android step and our fixture repository's javac use the JDK the .NET Android build resolves (Java 21+ for
        # the .NET 11 workload), never the first javac on PATH
        jdk, why = toolchain.android_jdk(WORK)
        summary["toolchain"]["androidJdk"] = (jdk and "~/" + os.path.relpath(jdk, os.path.expanduser("~")) if jdk and jdk.startswith(os.path.expanduser("~")) else jdk) or ("<none: " + str(why) + ">")
        summary["toolchain"]["androidJdkVersion"] = toolchain.jdk_version(jdk) if jdk else None
        if jdk:
            ENV["JAVA_HOME"] = jdk
            os.environ["JAVA_HOME"] = jdk
        say(f"A: JDK {summary['toolchain']['androidJdk']} ({summary['toolchain']['androidJdkVersion']})")
    if run_android and not args.no_android:
        say("A: Android, declared Maven libraries of our own code")
        summary["android"] = android_step(args.no_runtime)
        say("A: " + ("PASS" if summary["android"]["ok"] else "FAIL"))
        summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
        write_summary(summary)
    if args.android_corpus:
        say("A: the 16 Android corpus libraries in MAUI apps (compile only)")
        summary["androidCorpus"] = android_corpus_step()
        summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
        write_summary(summary)
        say("A: the Android corpus extension in MAUI apps (compile only)")
        summary["androidCorpusExtra"] = android_corpus_step(extra=True)
        summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
        write_summary(summary)
    if args.android_runtime:
        say("A: corpus libraries at run time on the read-only emulator (made-up keys)")
        summary["androidRuntime"] = android_runtime_step()
        summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
        write_summary(summary)
    summary["entryPoints"] = entry_points(partial=bool(args.only))
    summary["finished"] = datetime.datetime.now().isoformat(timespec="seconds")
    write_summary(summary)
    say("wrote verification/summary.json and verification/summary.md")

    leaks = publishable_leaks()
    summary["publishableLeaks"] = leaks
    summary["leakGateControl"] = leak_gate_control()
    write_summary(summary)
    failed = False
    if leaks:
        say(f"files to be published contain the home-folder root or the user name: {leaks}")
        failed = True
    if not summary["leakGateControl"]["ok"]:
        say("control of the leak gate FAILED (the address alone must pass, the user name elsewhere and the home-folder root "
            f"must fail): {[c['case'] for c in summary['leakGateControl']['cases'] if c['failed'] != c['mustFail']]}")
        failed = True
    if summary.get("unitTests") and not summary["unitTests"]["ok"]:
        say("unit tests FAILED")
        failed = True
    if p0 is False:
        say("P0 (toy) FAILED")
        failed = True
    if summary.get("declared") and not summary["declared"]["ok"]:
        say("P4 (declared packages) FAILED")
        failed = True
    if summary.get("android") and not summary["android"]["ok"]:
        say("A (Android) FAILED")
        failed = True
    if summary.get("sharedDeps") and not summary["sharedDeps"]["ok"]:
        say("P5 (shared dependencies) FAILED")
        failed = True
    if summary.get("buildLayer") and not summary["buildLayer"]["ok"]:
        say("P6 (build and cache layer) FAILED")
        failed = True
    # every library that was generated in this run must build, wrap and bind; every runtime app must pass
    for e in summary["libraries"]:
        if not (e.get("libraryBuild") and e.get("wrapperCompiles") and e.get("bindingCompiles")):
            say(f"library {e.get('id')} FAILED to generate or compile ({e.get('failure') or 'see its nbtool.log'})")
            failed = True
        if e.get("pathLeaks"):
            say(f"library {e.get('id')}: the wrapper framework carries the user name or this checkout's path: {e['pathLeaks']}")
            failed = True
        rt = e.get("runtime")
        if rt is not None and not rt.get("passed"):
            say(f"runtime app of {e.get('id')} FAILED ({rt.get('reason')})")
            failed = True
    for sdk in summary.get("sdks") or []:
        if sdk.get("notRun") or not (sdk.get("wrapperCompiles") and sdk.get("bindingCompiles")):
            say(f"SDK {sdk.get('id')} FAILED to generate or compile, or was not run ({sdk.get('notRun') or sdk.get('failure')})")
            failed = True
    if summary.get("p3") is not None and not summary["p3"].get("passed") and not summary["p3"].get("skipped"):
        say("P3 (NativeAOT) FAILED")
        failed = True
    ep = summary.get("entryPoints") or {}
    if ep.get("gateExitCode"):
        say(f"entry points FAILED: {len(ep.get('regressions') or [])} regression(s) against verification/entry-points-baseline.json")
        failed = True
    summary["androidGate"] = android_gate(summary)
    write_summary(summary)
    for line in summary["androidGate"]["failures"]:
        say("Android corpus / run time FAILED: " + line)
        failed = True
    for line in summary["androidGate"]["notes"]:
        say("Android baseline: " + line)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
