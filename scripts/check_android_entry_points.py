#!/usr/bin/env python3
"""Check the Android entry points (reference/measurement/android/entry-points.json) against the reports of the declared
corpus apps (scripts/android_corpus.py writes <corpus>/<id>/reports/<Id>.report.json).

usage: check_android_entry_points.py [--corpus .work/android/corpus] [--json out.json] [--only A,B]

A pattern is a regex on a declaration path (`package.Outer.Inner.member(param types)`, constructors as `<init>`). It passes
when a matching declaration of any report of the library whose binding compiled has status "emitted" (usable as bound, or through the
companion facade), or "notUsable" (bound, but a suspend function or a Flow without a facade) unless the pattern has
"usable": true. With "shortened": true the matching declaration must also have its shortened default-argument forms
bound (report reason "… shortened form …"). For a library Microsoft binds, the report compares the library's members with Microsoft's assemblies.
Patterns may be added, never removed or loosened. Exit code 0 (a measurement, not a gate).
"""
import argparse, glob, json, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--corpus", default=os.path.join(ROOT, ".work", "android", "corpus"))
    ap.add_argument("--spec", default=os.path.join(ROOT, "reference", "measurement", "android", "entry-points.json"))
    ap.add_argument("--json")
    ap.add_argument("--only")
    a = ap.parse_args()
    spec = json.load(open(a.spec))
    only = set(a.only.split(",")) if a.only else None
    result, tp, tn, complete = {}, 0, 0, 0
    for lib, items in spec.items():
        if lib.startswith("_") or lib == "JavaShapes" or (only and lib not in only):
            continue
        reports = sorted(glob.glob(os.path.join(a.corpus, lib, "reports", "*.report.json")))
        # a declaration counts only from a binding that compiled (status "compiled") or from Microsoft's package; the report
        # of a failed generation still lists what the last attempt emitted, which the app cannot use
        loaded = [json.load(open(r)) for r in reports]
        failed = [j.get("id") for j in loaded if j.get("status") not in ("compiled", "microsoft-package")]
        decls = [dict(d, _failed=j.get("status") not in ("compiled", "microsoft-package"), _id=j.get("id")) for j in loaded for d in j.get("declarations", [])] if reports else None
        rows = []
        for it in items:
            row = {"pattern": it["pattern"], "what": it.get("what", "")}
            if decls is None:
                row.update(ok=False, why="no report (library not built or not run)")
                rows.append(row)
                continue
            rx = re.compile(it["pattern"])
            hits = [d for d in decls if d["status"] != "excluded" and rx.search(d["path"])]
            good = [d for d in hits if not d["_failed"] and (d["status"] == "emitted" or (d["status"] == "notUsable" and not it.get("usable")))]
            if it.get("shortened"):
                # "shortened": true: the Kotlin default-argument (shortened) forms must be bound too, not only the full list
                good = [d for d in good if d["status"] == "emitted" and "shortened form" in (d.get("reason") or "") and "shortened forms are not available" not in (d.get("reason") or "")]
            if not good and any(d["_failed"] for d in hits):
                d = next(d for d in hits if d["_failed"])
                row.update(ok=False, path=d["path"], why=f"the binding {d['_id']} did not compile (report status not 'compiled')")
            elif good:
                row.update(ok=True, path=good[0]["path"], status=good[0]["status"], reason=good[0].get("reason"))
            elif not hits:
                row.update(ok=False, why="no public declaration matches the pattern")
            else:
                d = hits[0]
                row.update(ok=False, path=d["path"], why=f"{d['status']}: {d.get('reason', '')}")
            rows.append(row)
        ok = sum(r["ok"] for r in rows)
        tp += ok
        tn += len(rows)
        complete += ok == len(rows)
        result[lib] = {"passed": ok, "total": len(rows), "items": rows}
        print(f"{lib:12s} {ok:2d}/{len(rows):2d}" + ("" if ok == len(rows) else "  MISSING"))
        for r in rows:
            if not r["ok"]:
                print(f"      {(r.get('path') or r['pattern'])[:78]:78s} {r['why'][:120]}")
    print(f"\nAndroid entry points: {tp}/{tn}   libraries with every entry point bound: {complete}/{len(result)}")
    if a.json:
        json.dump({"passed": tp, "total": tn, "librariesComplete": complete, "libraries": result}, open(a.json, "w"), indent=1)
    return 0


if __name__ == "__main__":
    sys.exit(main())
