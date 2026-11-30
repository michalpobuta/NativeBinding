#!/usr/bin/env python3
"""Builds and runs the vendor SDK apps of tests/declared/vendor on the simulator; writes verification/vendor-summary.md
and verification/vendor-summary.json.

usage: python3 -I scripts/verify_vendor.py [--only FacebookApp,MapboxApp] [--no-run] [--timeout 180]

Each app declares its SDK with NativeBindingSwiftPackage, so its build generates (or takes from the cache in
.work/nbcache) the binding through NativeBinding.Build, packed first into .work/feed. Apps run one at a time through
scripts/run_vendor_app.py: made-up keys only (CLAUDE.md, "Third-party code"); nothing is accepted in a dialog; the SDKs
contact their own servers with those keys, we make no calls of our own. Per app the summary has: built, launched,
checks (passed / total, every failed check with its detail), the device-log findings by category, and the time.
Exit code 1 when an app does not build or a check fails.
"""
import argparse, datetime, json, os, re, shutil, subprocess, sys, time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
WORK = os.path.join(ROOT, ".work")
sys.path.insert(0, os.path.join(ROOT, "scripts"))
import toolchain  # noqa: E402  (dotnet, Xcode and the simulator from the environment; scripts/toolchain.py)
from toolchain import DOTNET, UDID, ENV  # noqa: E402
VENDOR = os.path.join(ROOT, "tests", "declared", "vendor")
TOOLCHAIN = {}
OUT = os.path.join(WORK, "vendor-runs")

# app -> (bundle id, run timeout seconds)
APPS = {
    "GoogleMapsApp": "dev.nbexp.vendor.googlemaps",
    "AppsFlyerApp": "dev.nbexp.vendor.appsflyer",
    "OneSignalApp": "dev.nbexp.vendor.onesignal",
    "FirebaseApp": "dev.nbexp.vendor.firebase",
    "FirebaseSplitApp": "dev.nbexp.vendor.firebasesplit",
    "MultiSdkApp": "dev.nbexp.vendor.multisdk",
    "GoogleSignInApp": "dev.nbexp.vendor.googlesignin",
    "FacebookApp": "dev.nbexp.vendor.facebook",
    "MapboxApp": "dev.nbexp.vendor.mapbox",
    "IntercomApp": "dev.nbexp.vendor.intercom",
}


def say(msg):
    print(f"[vendor {datetime.datetime.now():%H:%M:%S}] {msg}", flush=True)


def run(cmd, log, timeout=None, cwd=ROOT):
    t0 = time.time()
    try:
        p = subprocess.run(cmd, cwd=cwd, env=ENV, capture_output=True, text=True, timeout=timeout)
        out, code = p.stdout + p.stderr, p.returncode
    except subprocess.TimeoutExpired as e:
        out, code = str(e.stdout or "") + str(e.stderr or "") + f"\n[vendor] TIMEOUT after {timeout}s", -1
    os.makedirs(os.path.dirname(log), exist_ok=True)
    open(log, "w").write("$ " + " ".join(cmd) + "\n\n" + out)
    return code, out, round(time.time() - t0, 1)


def bundle_id(app):
    proj = open(os.path.join(VENDOR, app, app + ".csproj")).read()
    m = re.search(r"<ApplicationId>([^<]+)</ApplicationId>", proj)
    return m.group(1) if m else APPS[app]


def app_path(app):
    return toolchain.ios_app(os.path.join(WORK, "declared", app), app)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--only", help="comma-separated app names (directories of tests/declared/vendor)")
    ap.add_argument("--no-run", action="store_true", help="build only")
    ap.add_argument("--timeout", type=int, default=180)
    args = ap.parse_args()
    apps = [a for a in APPS if not args.only or a in args.only.split(",")]
    why = toolchain.check()
    if why:
        say("toolchain not usable: " + why)
        return 2
    global TOOLCHAIN
    TOOLCHAIN = toolchain.recorded()

    say("packing NativeBinding.Build into .work/feed")
    code, out, _ = run([DOTNET, "pack", "src/NativeBinding.Build", "-nologo", "-v:q"], os.path.join(OUT, "pack.log"), 1800)
    if code != 0:
        say("pack FAILED")
        return 1
    # the apps must use this tree's NativeBinding.Build: NuGet extracts the feed's package into the packages folder now, so
    # that no copy in a fallback folder (tests/declared lists ~/.nuget/packages) is ever taken instead (scripts/toolchain.py)
    why = toolchain.install_tree_package(WORK, os.path.join(WORK, "feed"), [os.path.join(WORK, "declared", "packages")])
    if why:
        say("package under test: " + why)
        return 1

    results, booted = [], False
    try:
        for app in apps:
            r = {"app": app, "built": False, "launched": False, "checks": [], "findings": {}}
            say(f"{app}: building (generates the binding on a cache miss)")
            code, out, secs = run([DOTNET, "build", os.path.join(VENDOR, app, app + ".csproj"), "-nologo", "-v:n"],
                                  os.path.join(OUT, app, "build.log"), 5400)
            r["buildSeconds"] = secs
            r["cache"] = sorted(set(re.findall(r"NativeBinding: [^\n]*?(cache (?:hit|miss))", out)))
            r["built"] = code == 0 and os.path.isdir(app_path(app))
            package = toolchain.package_problem(os.path.join(WORK, "declared", "packages"), os.path.join(WORK, "feed")) or \
                toolchain.resolved_package_problem(os.path.join(WORK, "declared", app, "obj", "project.assets.json"), WORK)
            if package:
                # not this tree's NativeBinding.Build: whatever the app does proves nothing about this tree
                r["built"] = False
                r["findings"]["packageUnderTest"] = package
                out += "\n error package under test: " + package
            if not r["built"]:
                r["errors"] = sorted(set(l.strip()[-300:] for l in out.splitlines() if " error " in l))[:10]
                say(f"{app}: build FAILED")
                results.append(r)
                continue
            if args.no_run:
                results.append(r)
                continue
            if not booted:
                subprocess.run(["xcrun", "simctl", "boot", UDID], capture_output=True)
                subprocess.run(["xcrun", "simctl", "bootstatus", UDID, "-b"], capture_output=True)
                booted = True
            say(f"{app}: running on the simulator")
            rdir = os.path.join(OUT, app)
            code, out, secs = run([sys.executable, "-I", os.path.join(ROOT, "scripts", "run_vendor_app.py"), UDID, app_path(app),
                                   bundle_id(app), rdir, str(args.timeout)], os.path.join(rdir, "run.log"), args.timeout + 180)
            rj = os.path.join(rdir, "result.json")
            res = json.load(open(rj)) if os.path.exists(rj) else {}
            r.update({"launched": bool(res.get("lines")), "checks": res.get("checks", []), "passed": res.get("passed", False),
                      "reason": res.get("reason", ""), "findings": {k: len(v) for k, v in res.get("findings", {}).items()},
                      "findingSamples": {k: list(v)[:3] for k, v in res.get("findings", {}).items()},
                      "crashReports": res.get("crashReports", []), "runSeconds": secs})
            say(f"{app}: {sum(c['ok'] for c in r['checks'])}/{len(r['checks'])} checks" + ("" if r["passed"] else " FAIL " + r["reason"]))
            results.append(r)
            # each app's build output is large: free the disk before the next one
            shutil.rmtree(os.path.join(WORK, "declared", app), ignore_errors=True)
    finally:
        if booted:
            subprocess.run(["xcrun", "simctl", "shutdown", UDID], capture_output=True)

    write(results, args)
    failed = any(not r["built"] or (not args.no_run and not r.get("passed")) for r in results)
    return 1 if failed else 0


def write(results, args):
    os.makedirs(os.path.join(ROOT, "verification"), exist_ok=True)
    json.dump({"finished": datetime.datetime.now().isoformat(timespec="seconds"), "toolchain": TOOLCHAIN, "apps": results},
              open(os.path.join(ROOT, "verification", "vendor-summary.json"), "w"), indent=1)
    L = ["# Vendor SDK apps\n",
         f"Run {datetime.datetime.now():%Y-%m-%dT%H:%M:%S}: `scripts/verify_vendor.py{' --only ' + args.only if args.only else ''}`. "
         "Apps in `tests/declared/vendor`, each declaring its SDK with `NativeBindingSwiftPackage`; made-up keys only. "
         f"Toolchain: {TOOLCHAIN.get('xcode')} ({TOOLCHAIN.get('swift')}), dotnet {TOOLCHAIN.get('dotnet')}, simulator {TOOLCHAIN.get('simulator')}.\n",
         "| App | Built | Launched | Checks | Findings (category: distinct messages) | Build s | Run s |",
         "|---|---|---|---:|---|---:|---:|"]
    for r in results:
        checks = f"{sum(c['ok'] for c in r['checks'])}/{len(r['checks'])}" if r["checks"] else "–"
        fnd = ", ".join(f"{k}: {v}" for k, v in sorted(r.get("findings", {}).items())) or "–"
        L.append(f"| {r['app']} | {'yes' if r['built'] else '**no**'} | {'yes' if r['launched'] else 'no'} | {checks} | {fnd} | "
                 f"{r.get('buildSeconds', '')} | {r.get('runSeconds', '')} |")
    L.append("")
    for r in results:
        bad = [c for c in r["checks"] if not c["ok"]]
        if not r["built"]:
            L.append(f"## {r['app']}: build failed\n")
            L += ["    " + e for e in r.get("errors", [])] + [""]
        elif bad or r.get("reason"):
            L.append(f"## {r['app']}\n")
            if r.get("reason"):
                L.append(f"Run: {r['reason']}\n")
            L += [f"- FAIL {c['name']}: {c['detail']}" for c in bad] + [""]
    L.append("## Findings by category (first messages)\n")
    for r in results:
        for k, v in sorted(r.get("findingSamples", {}).items()):
            for msg in v:
                L.append(f"- {r['app']} / {k}: `{msg[:200].replace('`', chr(39))}`")
    L.append("")
    open(os.path.join(ROOT, "verification", "vendor-summary.md"), "w").write("\n".join(L) + "\n")
    say("wrote verification/vendor-summary.md")


if __name__ == "__main__":
    sys.exit(main())
