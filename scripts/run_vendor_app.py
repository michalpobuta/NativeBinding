#!/usr/bin/env python3
"""Install and launch a vendor SDK test app (tests/declared/vendor) on the simulator and keep everything it logs.

usage: run_vendor_app.py <udid> <app-path> <bundle-id> <out-dir> [timeout-seconds]

Like run_app.py (NBTEST lines, READY -> screenshot, DONE/FAIL ends the run), plus:
- the whole console of the process (stdout/stderr, where the SDKs' NSLog output goes) -> <out-dir>/console.log
- the unified log of the process during the run (`log stream`, debug level) -> <out-dir>/device.log
- findings from both logs by category (duplicate Objective-C classes, missing resources or bundles, Objective-C
  exceptions, crashes, key/configuration complaints) -> <out-dir>/result.json "findings"
The app is terminated and uninstalled afterwards; a crash report of the process (if any) is copied.
"""
import glob, json, os, re, shutil, signal, subprocess, sys, time

udid, app, bundle, out = sys.argv[1:5]
timeout = int(sys.argv[5]) if len(sys.argv) > 5 else 180
out = os.path.abspath(out)
os.makedirs(out, exist_ok=True)
exe = os.path.splitext(os.path.basename(app.rstrip("/")))[0]
shot = os.path.join(out, "screen.png")

FINDINGS = {
    "duplicateClass": r"is implemented in both|One of the two will be used",
    "missingResource": r"(could not (find|load|locate)|cannot find|can't find|unable to (find|load|locate)|not found|missing|no such file)"
                       r".{0,120}(bundle|resource|plist|\.png|\.car|\.json|\.momd|\.strings|font|asset|xcprivacy)"
                       r"|(bundle|resource).{0,60}(not found|missing|could not be (found|loaded)|is nil|nil bundle)",
    "objcException": r"terminating (app )?due to uncaught exception|NSInvalidArgumentException|NSInternalInconsistencyException"
                     r"|NSGenericException|NSRangeException|\*\*\* -\[|\*\*\* \+\[|ObjCException|unrecognized selector",
    "crash": r"SIGABRT|SIGSEGV|SIGBUS|EXC_BAD_ACCESS|EXC_CRASH|Fatal error|Assertion failure|Unhandled managed exception|fatal\b",
    "keyOrConfig": r"api[ _-]?key|invalid key|not authori[sz]ed|unauthori[sz]ed|forbidden|status code:? ?40[0-9]|HTTP 40[0-9]"
                   r"|\bkey\b.{0,40}(invalid|not valid|rejected)|GoogleService-Info|not configured|configure\(\)|app ?id\b"
                   r"|dev ?key|access ?token|client ?id",
}


def run(*a):
    return subprocess.run(list(a), capture_output=True, text=True)


res = {"passed": False, "checks": [], "lines": [], "reason": "", "findings": {}}
run("xcrun", "simctl", "terminate", udid, bundle)
r = run("xcrun", "simctl", "install", udid, app)
if r.returncode != 0:
    res["reason"] = "install failed: " + r.stderr.strip()[-400:]
    json.dump(res, open(os.path.join(out, "result.json"), "w"), indent=1); print(res["reason"]); sys.exit(1)

dev_log = open(os.path.join(out, "device.log"), "w")
ls = subprocess.Popen(["xcrun", "simctl", "spawn", udid, "log", "stream", "--level", "debug", "--style", "compact",
                       "--predicate", f'process == "{exe}"'], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
first = ls.stdout.readline()          # "Filtering the log data using ..." : the stream is attached
dev_log.write(first)


def pump():
    for line in ls.stdout:
        dev_log.write(line)


import threading
th = threading.Thread(target=pump, daemon=True)
th.start()


class Timeout(Exception):
    pass


def on_alarm(*_):
    raise Timeout()


con = open(os.path.join(out, "console.log"), "w")
signal.signal(signal.SIGALRM, on_alarm)
signal.alarm(timeout)
t0 = time.time()
p = subprocess.Popen(["xcrun", "simctl", "launch", "--console-pty", "--terminate-running-process", udid, bundle],
                     stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
done = None
try:
    for line in p.stdout:
        con.write(f"[{time.time() - t0:6.1f}] {line}")
        if "NBTEST" in line:
            msg = line[line.index("NBTEST") + 7:].rstrip()
            res["lines"].append(msg)
            print("  " + msg, flush=True)
            m = re.match(r"CHECK (.*?) (PASS|FAIL)(?: (.*))?$", msg)
            if m:
                res["checks"].append({"name": m.group(1), "ok": m.group(2) == "PASS", "detail": m.group(3) or ""})
            if msg.startswith("READY"):
                s = run("xcrun", "simctl", "io", udid, "screenshot", shot)
                res["lines"].append("screenshot " + ("ok" if s.returncode == 0 else s.stderr.strip()))
            if msg.startswith("DONE") or msg.startswith("FAIL"):
                done = msg
                break
    signal.alarm(0)
except Timeout:
    res["reason"] = f"timeout after {timeout}s"
finally:
    signal.alarm(0)
    p.terminate()
    try:
        p.wait(10)
    except Exception:
        p.kill()
    run("xcrun", "simctl", "terminate", udid, bundle)
    ls.terminate()
    try:
        ls.wait(10)
    except Exception:
        ls.kill()
    th.join(5)
    dev_log.close()
    con.close()
    run("xcrun", "simctl", "uninstall", udid, bundle)

if done is None and not res["reason"]:
    res["reason"] = "app exited without NBTEST DONE"
elif done is not None:
    m = re.match(r"DONE pass=(\d+) fail=(\d+)", done)
    if m and int(m.group(2)) == 0 and int(m.group(1)) == len(res["checks"]) and res["checks"]:
        res["passed"] = True
    else:
        res["reason"] = done

# findings: each distinct message once (timestamps and pids stripped), with a count
for src in ("console.log", "device.log"):
    for line in open(os.path.join(out, src), errors="replace"):
        if "NBTEST" in line:
            continue
        system = "[com.apple." in line or "(CoreFoundation)" not in line and re.search(r"\((Security|LocationSupport|CoreLocation|UIKitCore|FrontBoardServices|RunningBoardServices|BaseBoard|libxpc|CFNetwork)\)", line)
        for cat, rx in FINDINGS.items():
            if system and cat in ("keyOrConfig", "missingResource"):
                continue
            if re.search(rx, line, re.I if cat != "crash" else 0):
                key = re.sub(r"^\[\s*[\d.]+\]\s*", "", line.strip())
                key = re.sub(r"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d+\s+\S+\s+\S+\[\d+:[0-9a-f]+\]\s*", "", key)
                key = re.sub(r"0x[0-9a-f]{6,}", "0x…", key)[:500]
                bucket = res["findings"].setdefault(cat, {})
                bucket.setdefault(key, {"count": 0, "source": src})
                bucket[key]["count"] += 1

# crash reports of this process written during the run
reports = os.path.expanduser("~/Library/Logs/DiagnosticReports")
for f in glob.glob(os.path.join(reports, exe + "*.ips")):
    if os.path.getmtime(f) >= t0 - 5:
        shutil.copy(f, out)
        res.setdefault("crashReports", []).append(os.path.basename(f))

json.dump(res, open(os.path.join(out, "result.json"), "w"), indent=1)
print("  findings:", {k: len(v) for k, v in res["findings"].items()})
print("  result:", "PASS" if res["passed"] else "FAIL " + res["reason"])
sys.exit(0 if res["passed"] else 1)
