#!/usr/bin/env python3
"""Add the Android entry points that pass now to verification/android-baseline.json (scripts/verify.py, android_gate).

usage: update_android_baseline.py [<entry-point result json> ...]
       default: .work/android/corpus-entry-points.json and .work/android/corpus-extra-entry-points.json

Only adds: a pattern that is in the baseline stays there whether or not it passes now (a regression is for
scripts/verify.py to report, not for this script to hide)."""
import json, os, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BASE = os.path.join(ROOT, "verification", "android-baseline.json")


def main():
    files = sys.argv[1:] or [os.path.join(ROOT, ".work", "android", f) for f in ("corpus-entry-points.json", "corpus-extra-entry-points.json")]
    base = json.load(open(BASE))
    eps = base.setdefault("entryPoints", {})
    added = 0
    for f in files:
        if not os.path.exists(f):
            print("no result file", f)
            continue
        for lib, r in (json.load(open(f)).get("libraries") or {}).items():
            have = eps.setdefault(lib, [])
            for i in r["items"]:
                if i["ok"] and i["pattern"] not in have:
                    have.append(i["pattern"])
                    added += 1
    base["entryPoints"] = {k: eps[k] for k in sorted(eps)}
    json.dump(base, open(BASE, "w"), indent=1)
    print(f"{added} pattern(s) added; {sum(len(v) for v in eps.values())} in the baseline, {len(eps)} libraries")


if __name__ == "__main__":
    sys.exit(main())
