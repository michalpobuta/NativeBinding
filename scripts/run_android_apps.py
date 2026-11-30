#!/usr/bin/env python3
"""Run Android apps of our own code on the approved read-only emulator and collect their check lines.

usage: run_android_apps.py --out <result.json> <app-id>=<apk> [<app-id>=<apk> ...]

Procedure approved by the owner on 2026-11-27 (CLAUDE.md, Local environment): a second, headless, read-only instance of
the AVD e2e_Pixel_Phone on port 5580 (-read-only -no-window -no-snapshot-save -no-boot-anim -no-audio); every adb call
carries `-s emulator-5580`; only app ids dev.nbexp.*; each app is uninstalled after its run; the instance is killed with
`adb -s emulator-5580 emu kill` at the end and its absence is checked. emulator-5554 is never addressed. If the instance
cannot start, every app is reported "not run" and the exit code is 2 (never another emulator).
Apps log `NBEXP CHECK <name> PASS|FAIL <detail>` and `NBEXP DONE <passed>/<total>` with the tag NBEXP.
Exit code: 0 all apps ran and passed, 1 a check failed or an app did not finish, 2 not run.
"""
import json, os, shutil, subprocess, sys, time

SDK = os.path.expanduser("~/Library/Android/sdk")
EMU = os.path.join(SDK, "emulator", "emulator")
ADB = os.path.join(SDK, "platform-tools", "adb")
SERIAL = "emulator-5580"
AVD = "e2e_Pixel_Phone"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def adb(*args, timeout=120):
    return subprocess.run([ADB, "-s", SERIAL, *args], capture_output=True, text=True, timeout=timeout)


def settle(quiet=10, limit=180):
    """Waits until the booted system has stopped rearranging itself, and says what it saw.

    sys.boot_completed is not the end of the boot: a few seconds later the user is unlocked, the launcher replaces
    Settings' FallbackHome, and the theme overlay controller changes the set of enabled resource overlays (measured on
    this AVD on 2026-11-29: 38 -> 35 enabled overlays about 4 s after boot_completed, and the launcher's own window was
    relaunched at that moment). An overlay change relaunches every running activity, and an app cannot opt out of it
    (it is an assets change, not one of android:configChanges). An app started in that window got its activity
    relaunched, OnCreate ran again and the checks ran twice at once in one process (two DONE lines; 2 of 3 runs on
    2026-11-29). So apps are started only when a window other than FallbackHome has the focus and the enabled overlays
    have been the same for `quiet` seconds. When that does not happen within `limit` seconds the run goes on and says
    so here; a second DONE line still fails the app."""
    t, last, since, changes, state = time.time(), None, time.time(), 0, None
    while time.time() - t < limit:
        focus = next((l.strip() for l in adb("shell", "dumpsys", "window", "displays").stdout.splitlines() if "mCurrentFocus" in l), "")
        overlays = sorted(l.strip() for l in adb("shell", "cmd", "overlay", "list", "--user", "0").stdout.splitlines() if l.strip().startswith("[x]"))
        home = "FallbackHome" not in focus and "mCurrentFocus=null" not in focus and focus != ""
        state = (home, tuple(overlays))
        if state != last:
            if last is not None:
                changes += 1
            last, since = state, time.time()
        elif home and overlays and time.time() - since >= quiet:
            return {"seconds": round(time.time() - t), "changesSeen": changes, "enabledOverlays": len(overlays), "focus": focus[-90:]}
        time.sleep(2)
    return {"seconds": round(time.time() - t), "changesSeen": changes, "enabledOverlays": len(state[1]) if state else None, "timedOut": True}


def main():
    out = sys.argv[sys.argv.index("--out") + 1]
    apps = [a.split("=", 1) for a in sys.argv[1:] if "=" in a and not a.startswith("--")]
    for app, _ in apps:
        if not app.startswith("dev.nbexp."):
            raise SystemExit(f"refusing app id {app}: only dev.nbexp.* apps may be installed")
    result = {"serial": SERIAL, "avd": AVD, "apps": {}}
    if not (os.path.exists(EMU) and os.path.exists(ADB)):
        result["notRun"] = "Android SDK emulator or adb not found"
    elif shutil.disk_usage(ROOT).free < 4e9:
        result["notRun"] = f"only {shutil.disk_usage(ROOT).free / 1e9:.1f} GB free"
    if "notRun" in result:
        json.dump(result, open(out, "w"), indent=1)
        print("NOT RUN: " + result["notRun"])
        return 2
    # One read-only instance on port 5580 at a time: several checkouts of this repository may run their tests at once
    # (CLAUDE.md, Working agreements). The lock is held until this process exits; a second run waits here.
    import fcntl, tempfile
    port_lock = open(os.path.join(tempfile.gettempdir(), "nativebinding-emulator-5580.lock"), "w")
    try:
        fcntl.flock(port_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        print("waiting for another run that uses emulator-5580", flush=True)
        fcntl.flock(port_lock, fcntl.LOCK_EX)
    log = open(os.path.join(os.path.dirname(out), "emulator.log"), "w")
    cmd = [EMU, "-avd", AVD, "-read-only", "-no-window", "-no-snapshot-save", "-no-boot-anim", "-no-audio", "-port", "5580"]
    t0 = time.time()
    emu = subprocess.Popen(cmd, stdout=log, stderr=subprocess.STDOUT)
    result["emulator"] = " ".join(["emulator"] + cmd[1:])
    code = 0
    try:
        try:
            adb("wait-for-device", timeout=300)
            while adb("shell", "getprop", "sys.boot_completed").stdout.strip() != "1":
                if time.time() - t0 > 600 or emu.poll() is not None:
                    raise RuntimeError("did not boot")
                time.sleep(3)
        except Exception as e:
            result["notRun"] = f"the read-only emulator did not start: {e}"
            code = 2
            return code
        result["bootSeconds"] = round(time.time() - t0)
        result["settle"] = settle()
        result["device"] = adb("shell", "getprop", "ro.build.version.release").stdout.strip() + " / " + adb("shell", "getprop", "ro.product.cpu.abi").stdout.strip()
        for app, apk in apps:
            r = {"apk": os.path.relpath(apk, ROOT)}
            inst = adb("install", "-r", apk, timeout=300)
            if inst.returncode != 0:
                r["error"] = "install failed: " + (inst.stdout + inst.stderr).strip()[-500:]
                result["apps"][app] = r
                code = 1
                continue
            adb("logcat", "-c")
            comp = adb("shell", "cmd", "package", "resolve-activity", "--brief", app).stdout.strip().splitlines()[-1]
            adb("shell", "am", "start", "-n", comp)
            lines, t1 = [], time.time()
            while time.time() - t1 < 180:
                lines = [l for l in adb("logcat", "-d", "-s", "NBEXP").stdout.splitlines() if "NBEXP CHECK" in l or "NBEXP DONE" in l]
                if any("NBEXP DONE" in l for l in lines):
                    break
                time.sleep(2)
            r["lines"] = [l[l.index("NBEXP CHECK") if "NBEXP CHECK" in l else l.index("NBEXP DONE"):] for l in lines]
            # the activity manager's lines about this app (start, configuration change, relaunch): evidence when the checks
            # ran more than once in one process (seen once on .NET 11: two interleaved runs, two DONE lines)
            r["activityLog"] = [l for l in adb("logcat", "-d", "ActivityTaskManager:I", "ActivityManager:I", "WindowManager:I", "*:S").stdout.splitlines()
                                if app in l][-30:]
            crash = adb("logcat", "-d", "-b", "crash").stdout
            if app in crash:
                r["crash"] = crash[-3000:]
            if not any(l.startswith("NBEXP DONE") for l in r["lines"]):
                # why the app did not finish: warnings and errors of the main log (abort messages of the runtime, Java
                # exceptions), the last 80 lines
                r["log"] = adb("logcat", "-d", "*:W").stdout.splitlines()[-80:]
            done = [l for l in r["lines"] if l.startswith("NBEXP DONE")]
            r["passed"] = bool(done) and done[-1].split()[2].split("/")[0] == done[-1].split()[2].split("/")[1] and not any(" FAIL " in l for l in r["lines"])
            # added 2026-11-29: one launch is one run of the checks. Two DONE lines mean the checks ran twice in one process
            # (seen on .NET 11 when the window manager relaunched the activity: both runs counted into each other, and one
            # app still "passed" 40/40 and 41/41). Not a pass, whatever the counts say.
            r["doneLines"] = len(done)
            if len(done) > 1:
                r["passed"] = False
                r["error"] = f"the checks ran {len(done)} times in one launch ({', '.join(done)}); see activityLog"
            if not r["passed"]:
                code = max(code, 1)
            adb("uninstall", app)
            result["apps"][app] = r
            for l in r["lines"]:
                print(f"{app}: {l}")
    finally:
        adb("emu", "kill")
        try:
            emu.wait(timeout=120)
        except subprocess.TimeoutExpired:
            emu.terminate()
            emu.wait(timeout=60)
        state = ""
        for _ in range(30):
            state = (lambda p: (p.stdout + p.stderr).strip())(adb("get-state", timeout=30))
            if "not found" in state:
                break
            time.sleep(1)
        result["afterKill"] = state
        result["emulatorProcessesLeft"] = len(subprocess.run(["pgrep", "-f", "avd " + AVD], capture_output=True, text=True).stdout.split())
        log.close()
        json.dump(result, open(out, "w"), indent=1)
    return code


if __name__ == "__main__":
    sys.exit(main())
