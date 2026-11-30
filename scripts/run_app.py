#!/usr/bin/env python3
"""Install and launch a test app on the simulator, collect its NBTEST lines, uninstall it.

usage: run_app.py <udid> <app-path> <bundle-id> <result.json> [timeout-seconds] [screenshot.png]

Reads the app's console (no sleeping): stops at 'NBTEST DONE ...', at 'NBTEST FAIL ...', when the process
exits, or at the timeout. 'NBTEST READY' triggers an optional simulator screenshot.
Result: {"passed": bool, "checks": [{name, ok, detail}], "lines": [...], "reason": str}
"""
import json, os, re, signal, subprocess, sys

udid, app, bundle, out = sys.argv[1:5]
timeout = int(sys.argv[5]) if len(sys.argv) > 5 else 180
shot = os.path.abspath(sys.argv[6]) if len(sys.argv) > 6 else None

def run(*a):
    return subprocess.run(list(a), capture_output=True, text=True)

res = {"passed": False, "checks": [], "lines": [], "reason": ""}
subprocess.run(["xcrun", "simctl", "terminate", udid, bundle], capture_output=True)
r = run("xcrun", "simctl", "install", udid, app)
if r.returncode != 0:
    res["reason"] = "install failed: " + r.stderr.strip()[-400:]
    json.dump(res, open(out, "w"), indent=1); print(res["reason"]); sys.exit(1)

class Timeout(Exception):
    pass

def on_alarm(*_):
    raise Timeout()

signal.signal(signal.SIGALRM, on_alarm)
signal.alarm(timeout)
p = subprocess.Popen(["xcrun", "simctl", "launch", "--console-pty", "--terminate-running-process", udid, bundle],
                     stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
done = None
try:
    for line in p.stdout:
        if "NBTEST" in line:
            msg = line[line.index("NBTEST") + 7:].rstrip()
            res["lines"].append(msg)
            print("  " + msg, flush=True)
            m = re.match(r"CHECK (.*) (PASS|FAIL)(?: (.*))?$", msg)
            if m:
                res["checks"].append({"name": m.group(1), "ok": m.group(2) == "PASS", "detail": m.group(3) or ""})
            if msg.startswith("READY") and shot:
                s = run("xcrun", "simctl", "io", udid, "screenshot", shot)
                res["lines"].append("screenshot " + ("ok" if s.returncode == 0 else s.stderr.strip()))
            if msg.startswith("DONE") or msg.startswith("FAIL"):
                done = msg
                break
        elif re.search(r"Unhandled|Assertion failure|Fatal error|SIGABRT|terminating due to uncaught|is implemented in both", line):
            res["lines"].append("LOG " + line.strip()[:400])
            print("  LOG " + line.strip()[:300], flush=True)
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
    run("xcrun", "simctl", "uninstall", udid, bundle)

if done is None and not res["reason"]:
    res["reason"] = "app exited without NBTEST DONE"
elif done is not None:
    m = re.match(r"DONE pass=(\d+) fail=(\d+)", done)
    if m and int(m.group(2)) == 0 and int(m.group(1)) == len(res["checks"]) and res["checks"]:
        res["passed"] = True
    else:
        res["reason"] = done
json.dump(res, open(out, "w"), indent=1)
print("  result:", "PASS" if res["passed"] else "FAIL " + res["reason"])
sys.exit(0 if res["passed"] else 1)
