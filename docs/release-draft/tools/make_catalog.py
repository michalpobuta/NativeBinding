#!/usr/bin/env python3
"""Generate docs/release-draft/supported-libraries.md from the repository's own verification data.

usage: python3 docs/release-draft/tools/make_catalog.py [--root <repository root>] [--out <file>]

Reads (nothing else, no network, no tool is run):
  verification/summary.json                       the latest scripts/verify.sh run (libraries, SDKs, Android corpus)
  verification/summary.md                         only the heading lines that describe how the SDK step was run
  verification/entry-points-result.json           entry points, iOS (also inside summary.json; used as the primary source)
  reference/measurement/tools/corpus*.json        the declared versions (corpus-extra.json has two sections, ios.libraries and
                                                  android.libraries; an older file with a top-level "libraries" list is read as Android)
  verification/vendor-summary.json                the vendor SDK apps run on the simulator by scripts/verify_vendor.py (made-up keys)
  reference/measurement/results/<id>/status.json  per-library measurement of 2026-11-26 (plugins, macros, binary artifacts)
  reference/measurement/android/results/summary.json   baseline: one AndroidMavenLibrary line (measured 2026-11-27)
  reference/measurement/binary-objc/results/summary.json  baseline: the tool before Objective-C support
  tests/declared/*/*.csproj, tests/declared/vendor/*/*.csproj   which packages the sample apps declare

Every number in the output is copied or summed from those files; every sentence that is not a number says where it
comes from. A missing file is reported in the output instead of being guessed. The output is deterministic: it
contains no date of its own, only the dates stored in the data.
"""
import argparse
import glob
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_ROOT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))

missing = []


def load(root, rel, required=False):
    p = os.path.join(root, rel)
    if not os.path.exists(p):
        missing.append(rel)
        return None
    try:
        with open(p, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError) as e:
        missing.append(f"{rel} (unreadable: {e})")
        return None


def cell(s):
    return str(s).replace("|", "\\|").replace("\n", " ")


def pct(a, b):
    return f"{100.0 * a / b:.1f} %" if b else "n/a"


def table(header, rows, align=None):
    out = ["| " + " | ".join(header) + " |"]
    out.append("|" + "|".join((align[i] if align else "---") for i in range(len(header))) + "|")
    for r in rows:
        out.append("| " + " | ".join(cell(c) for c in r) + " |")
    return "\n".join(out)


def runtime_cell(lib):
    rt = lib.get("runtime")
    if not rt:
        return "no run recorded"
    n = len(rt.get("checks", []))
    ok = sum(1 for c in rt.get("checks", []) if c.get("ok"))
    return f"{'PASS' if rt.get('passed') else 'FAIL'} ({ok}/{n} checks, app {rt.get('app')})"


def ep_cell(ep_lib):
    if not ep_lib:
        return "no entry-point list"
    return f"{ep_lib['passed']}/{ep_lib['total']}"


def ep_gaps(ep_lib):
    if not ep_lib:
        return []
    out = []
    for it in ep_lib.get("items", []):
        if not it.get("ok"):
            out.append(f"entry point not bound: `{it.get('path') or it.get('pattern')}` ({it.get('why', 'no reason recorded')})")
    return out


def extra_libraries(extra, platform):
    """The libraries of one platform in corpus-extra.json: the section <platform>.libraries; the older Android-only layout
    (a top-level "libraries" list) is read as Android. Always a list, sorted by id so that the output does not depend on file order."""
    if not isinstance(extra, dict):
        return []
    sec = extra.get(platform)
    if isinstance(sec, dict):
        libs = sec.get("libraries") or []
    elif platform == "android" and "ios" not in extra and "android" not in extra:
        libs = extra.get("libraries") or []
    else:
        libs = []
    return sorted((l for l in libs if isinstance(l, dict) and l.get("id")), key=lambda l: l["id"])


def merge_android_corpus(main, extra):
    """The 16 corpus libraries (summary androidCorpus) and the corpus extension (androidCorpusExtra) as one table: libraries
    concatenated in file order, entry points merged (passed and total summed). Either may be missing."""
    parts = [x for x in (main, extra) if isinstance(x, dict) and x]
    if not parts:
        return {}
    out = dict(parts[0])
    out["libraries"] = [l for x in parts for l in (x.get("libraries") or [])]
    eps = [x.get("entryPoints") for x in parts if isinstance(x.get("entryPoints"), dict)]
    if eps:
        libs = {}
        for e in eps:
            libs.update(e.get("libraries") or {})
        out["entryPoints"] = {"passed": sum(e.get("passed") or 0 for e in eps), "total": sum(e.get("total") or 0 for e in eps), "libraries": libs}
    return out


def vendor_apps(root):
    """verification/vendor-summary.json: app name -> record (a list of apps in the file, in file order)."""
    v = load(root, "verification/vendor-summary.json")
    apps = (v or {}).get("apps") if isinstance(v, dict) else None
    return {a["app"]: a for a in (apps or []) if isinstance(a, dict) and a.get("app")}


def vendor_cell(app):
    if not app:
        return "no run recorded"
    cs = app.get("checks") or []
    ok = sum(1 for c in cs if c.get("ok"))
    state = "PASS" if app.get("passed") else ("FAIL" if app.get("built") else "did not build")
    return f"{state} ({ok}/{len(cs)} checks, app {app.get('app')}, made-up keys)"


def sdk_heading(root):
    p = os.path.join(root, "verification", "summary.md")
    if not os.path.exists(p):
        missing.append("verification/summary.md")
        return None
    for line in open(p, encoding="utf-8"):
        if line.startswith("## Binary / Objective-C SDKs"):
            return line.lstrip("# ").strip()
    return None


def declared_in_samples(root):
    """NativeBindingSwiftPackage / NativeBindingMavenDependency items of the sample apps under tests/declared."""
    found = []
    pat = re.compile(r'<(NativeBindingSwiftPackage|NativeBindingMavenDependency)\s+Include="([^"]+)"([^>]*)/?>')
    paths = glob.glob(os.path.join(root, "tests", "declared", "*", "*.csproj")) + glob.glob(os.path.join(root, "tests", "declared", "vendor", "*", "*.csproj"))
    for p in sorted(set(paths)):
        text = open(p, encoding="utf-8").read()
        for m in pat.finditer(text):
            ver = re.search(r'Version="([^"]*)"', m.group(3))
            found.append((os.path.relpath(os.path.dirname(p), os.path.join(root, "tests", "declared")).replace(os.sep, "/"), m.group(1), m.group(2), ver.group(1) if ver else ""))
    return sorted(found)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", default=DEFAULT_ROOT)
    ap.add_argument("--out", default=None)
    a = ap.parse_args()
    root = os.path.abspath(a.root)
    out_path = a.out or os.path.join(root, "docs", "release-draft", "supported-libraries.md")

    summary = load(root, "verification/summary.json")
    if summary is None:
        print("verification/summary.json not found: nothing to generate", file=sys.stderr)
        return 1
    eps = load(root, "verification/entry-points-result.json") or summary.get("entryPoints") or {}
    ep_libs = (eps or {}).get("libraries", {})
    corpus = {c["id"]: c for c in (load(root, "reference/measurement/tools/corpus.json") or [])}
    corpus_bin = {c["id"]: c for c in (load(root, "reference/measurement/tools/corpus-binary.json") or [])}
    corpus_android = {c["id"]: c for c in ((load(root, "reference/measurement/tools/corpus-android.json") or {}).get("libraries", []))}
    extra = (load(root, "reference/measurement/tools/corpus-extra.json") or {})
    extra_ios = extra_libraries(extra, "ios")
    extra_android = extra_libraries(extra, "android")
    vendor = vendor_apps(root)
    android_base = load(root, "reference/measurement/android/results/summary.json") or {}
    binobjc_base = load(root, "reference/measurement/binary-objc/results/summary.json") or {}
    status = {}
    for lid in corpus:   # the binary / Objective-C SDKs have no status.json (they were measured by reference/measurement/binary-objc)
        s = load(root, f"reference/measurement/results/{lid}/status.json")
        if s:
            status[lid] = s

    tc = summary.get("toolchain", {})
    L = []
    w = L.append

    w("# Supported libraries")
    w("")
    w("<!-- Generated by docs/release-draft/tools/make_catalog.py from verification/summary.json and the measurement folders. Do not edit by hand. -->")
    w("")
    w("This page lists what the repository's own verification run recorded for each library. It makes no claim beyond that data. "
      "\"Verified\" below always means one of three things, stated per column: the generated Swift wrapper compiled, the generated "
      "binding compiled, or a test app of this repository ran on the iOS simulator or the Android emulator. "
      "A library that is not in a table has not been verified here.")
    w("")
    w("## Provenance")
    w("")
    w(f"- Run: `{summary.get('command')}`, started {summary.get('started')}, finished {summary.get('finished')}.")
    w(f"- Toolchain of that run: {tc.get('xcode')} ({tc.get('swift', 'Swift version not recorded')}), .NET SDK {tc.get('dotnet')}"
      + (f", iOS packs {', '.join(tc['iosRefPacks'])}" if tc.get("iosRefPacks") else "")
      + (f", Android packs {', '.join(tc['androidRefPacks'])}" if tc.get("androidRefPacks") else "")
      + (f", Android JDK {tc['androidJdkVersion']}" if tc.get("androidJdkVersion") else "")
      + (f", simulator {tc['simulator']}" if tc.get("simulator") else "") + f", macOS {tc.get('macos')}.")
    ut = summary.get("unitTests") or {}
    if ut:
        w(f"- Unit tests in that run: {ut.get('passed')} passed, {ut.get('failed')} failed.")
    w(f"- Entry points: {eps.get('passed')}/{eps.get('total')} iOS entry points bound "
      f"(`verification/entry-points.json`, checked by `scripts/check_entry_points.py`). "
      "An entry point is a call the vendor's getting-started documentation needs first; a pattern that is not marked `\"full\": true` "
      "also passes when only a shortened default-argument variant is bound.")
    w("- One machine: the verification ran on one Mac. Nothing here was run on a physical device, on Windows or on Linux.")
    vfin = (load(root, "verification/vendor-summary.json") or {}).get("finished") if vendor else None
    if vendor:
        w(f"- Vendor SDK sample apps: `scripts/verify_vendor.py`, finished {vfin} (`verification/vendor-summary.json`); made-up keys only.")
    w("")

    # ---------------------------------------------------------------- iOS source packages
    w("## iOS: Swift packages built from source")
    w("")
    ios = [l for l in summary.get("libraries", []) if l.get("kind") in ("simple", "screen")]
    fixtures = [l for l in summary.get("libraries", []) if l.get("kind") in ("toy", "fixture")]
    rows = []
    for l in ios:
        m = l.get("members") or {}
        c = corpus.get(l["id"], {})
        rows.append([
            l["id"], l.get("version") or "", ", ".join(l.get("products", [])),
            "yes" if l.get("wrapperCompiles") else "no", "yes" if l.get("bindingCompiles") else "no",
            f"{m.get('emitted')} / {m.get('total')} ({pct(m.get('emitted', 0), m.get('total', 0))})",
            m.get("emittedPartially"), m.get("skippedByRule"), m.get("droppedByFallback"),
            ep_cell(ep_libs.get(l["id"])), runtime_cell(l), l.get("seconds"),
        ])
    w(table(["Library", "Version", "Products", "Wrapper compiles", "Binding compiles", "Members emitted / total", "of which only shortened default-argument variants",
             "Skipped (no rule)", "Dropped by compiler fallback", "Entry points", "Runtime on the simulator", "Generation, seconds"], rows))
    w("")
    tot_m = sum(l["members"]["total"] for l in ios if l.get("bindingCompiles"))
    tot_e = sum(l["members"]["emitted"] for l in ios if l.get("bindingCompiles"))
    tot_p = sum(l["members"]["emittedPartially"] for l in ios if l.get("bindingCompiles"))
    tot_s = sum(l["members"]["skippedByRule"] for l in ios if l.get("bindingCompiles"))
    tot_d = sum(l["members"]["droppedByFallback"] for l in ios if l.get("bindingCompiles"))
    w(f"Sum over the {len([l for l in ios if l.get('bindingCompiles')])} libraries above: {tot_m} members, {tot_e} emitted ({pct(tot_e, tot_m)}), "
      f"{tot_p} of those only as shortened default-argument variants, {tot_s} skipped by rule, {tot_d} dropped by the compile fallback.")
    t = summary.get("totals") or {}
    if t:
        n_bound = len([l for l in ios if l.get("bindingCompiles")])
        if t.get("libraries") == n_bound and t.get("total") == tot_m:
            w("`verification/summary.json` states the same figures in its own totals; this repository's own test packages "
              "(`ToyLib`, `Rules`, `ObjcKit`, `BinKit`) are not counted in either.")
        else:
            w(f"`verification/summary.json` states {t.get('libraries')} libraries and {t.get('total')} members in its own totals, "
              f"which is not the sum above; check which libraries each of the two counts before quoting either.")
    w("")
    w("Reading the columns:")
    w("")
    w("- *Members* are public callable members (functions, initializers, properties, subscripts) after the exclusions listed in `verification/summary.md`. "
      "*Emitted* means the member is in the generated binding; it does not mean it was called.")
    w("- *Only shortened default-argument variants*: the variant with every parameter is not bound (`fullSignature: false` in `report.json`).")
    w("- *Runtime on the simulator*: a test app of this repository, built from the generated binding, ran its checks on the iOS simulator. "
      "The number of checks is the number of lines the app printed; it is not a measure of API coverage.")
    w("- *Generation, seconds*: wall time of `nbtool generate` for this library in the verification run on that one Mac, including the library build. "
      "Not the time of a first app build.")
    w("")

    # known gaps per library
    w("### Known gaps per library")
    w("")
    w("Taken from `topSkipReasons` (the most frequent skip reasons, with their counts) and from entry points that were not bound.")
    w("")
    for l in ios:
        gaps = []
        for r, n in list((l.get("topSkipReasons") or {}).items())[:5]:
            gaps.append(f"{n} x {r}")
        eg = ep_gaps(ep_libs.get(l["id"]))
        st = status.get(l["id"], {})
        notes = []
        if st.get("manifest_plugins"):
            notes.append("manifest declares build plugins: " + ", ".join(st["manifest_plugins"]))
        if st.get("manifest_macros"):
            notes.append("manifest declares macros: " + ", ".join(st["manifest_macros"]))
        if st.get("binary_artifacts"):
            notes.append("downloads binary artifacts: " + ", ".join(st["binary_artifacts"]))
        w(f"- **{l['id']} {l.get('version') or ''}**: " + ("; ".join(gaps) if gaps else "no skip reasons recorded") + ".")
        for e in eg:
            w(f"  - {e}")
        for n in notes:
            w(f"  - {n} (`reference/measurement/results/{l['id']}/status.json`, measurement of 2026-11-26)")
    w("")

    # ---------------------------------------------------------------- iOS binary / objc
    sdks = summary.get("sdks") or []
    w("## iOS: Objective-C and binary SDKs")
    w("")
    h = sdk_heading(root)
    if h:
        w(f"Heading of this step in `verification/summary.md`: \"{h}\".")
        w("")
    if sdks:
        rows = []
        for s in sdks:
            m = s.get("members") or {}
            rows.append([
                s["id"], s.get("version"), "; ".join(f"{k}: {v}" for k, v in (s.get("moduleKinds") or {}).items()),
                "yes" if s.get("wrapperCompiles") else "no", "yes" if s.get("bindingCompiles") else "no",
                f"{m.get('emitted')} / {m.get('total')} ({pct(m.get('emitted', 0), m.get('total', 0))})",
                m.get("skippedByRule"), ep_cell(ep_libs.get(s["id"])),
                vendor_cell(vendor.get(s["id"] + "App")) if vendor.get(s["id"] + "App") else runtime_cell(s), s.get("seconds"),
            ])
        w(table(["SDK", "Version", "Modules found (kind: target)", "Wrapper compiles", "Binding compiles", "Members emitted / total", "Skipped (no rule)",
                 "Entry points", "Runtime", "Generation, seconds"], rows))
        w("")
        for s in sdks:
            gaps = [f"{n} x {r}" for r, n in list((s.get("topSkipReasons") or {}).items())[:4]]
            w(f"- **{s['id']}**: " + ("; ".join(gaps) if gaps else "no skip reasons recorded") + ".")
            for e in ep_gaps(ep_libs.get(s["id"])):
                w(f"  - {e}")
        w("")
        w("A \"Runtime\" cell is the run of the SDK's sample app in `tests/declared/vendor` on the iOS simulator (`scripts/verify_vendor.py`, "
          "`verification/vendor-summary.json`): the app was built through the project-file declaration and launched with made-up keys; its checks are the SDK's "
          "getting-started calls, C# delegates and observers, and resources. Nothing that needs a valid key or an account is checked, and the SDKs' own calls to their servers fail as expected. "
          "\"no run recorded\" means the summary holds no run of an app containing that vendor's code.")
        w("")
        if vendor:
            rows = []
            for name in sorted(vendor):
                a = vendor[name]
                rows.append([name, "yes" if a.get("built") else "no", "yes" if a.get("launched") else "no", vendor_cell(a), a.get("buildSeconds"), a.get("runSeconds")])
            w(table(["Vendor sample app", "Built", "Launched", "Result", "Build, seconds", "Run, seconds"], rows))
            w("")
    else:
        w("The summary holds no SDK step (`verify.sh --sdks` was not part of the run).")
        w("")
    if binobjc_base:
        w("Baseline before Objective-C support (`reference/measurement/binary-objc/results/summary.json`, measurement of 2026-11-27): "
          "the tool as it was then, entry points bound / total, against the current run.")
        w("")
        rows = []
        for k, v in binobjc_base.items():
            rows.append([k, (v.get("entryPoints") or {}).get("asIs"), v.get("asIs"), ep_cell(ep_libs.get(k))])
        w(table(["SDK", "Entry points then", "What the tool did then", "Entry points now"], rows))
        w("")

    if extra_ios:
        have = {x["id"] for x in sdks}
        todo = [x for x in extra_ios if x["id"] not in have]
        if todo:
            w("### iOS: declared for measurement, no result in the summary")
            w("")
            w("`reference/measurement/tools/corpus-extra.json` (section `ios`) names these libraries; `verification/summary.json` holds no result for them:")
            w("")
            for x in todo:
                why = x.get("notMeasured")
                w(f"- **{x['id']}** {x.get('version') or ''}" + (f": not measured. {why}" if why else ": no result in the summary (`verify.sh --sdks` was not part of the run, or it did not generate them)") )
            w("")

    # ---------------------------------------------------------------- fixtures
    w("## This repository's own test packages (not third-party libraries)")
    w("")
    if fixtures:
        rows = []
        for l in fixtures:
            m = l.get("members") or {}
            rows.append([l["id"], l.get("kind"), "yes" if l.get("wrapperCompiles") else "no", "yes" if l.get("bindingCompiles") else "no",
                         f"{m.get('emitted')} / {m.get('total')}", runtime_cell(l)])
        w(table(["Package", "Kind", "Wrapper compiles", "Binding compiles", "Members emitted / total", "Runtime on the simulator"], rows))
        w("")
    p3 = summary.get("p3") or {}
    if p3:
        w(f"- ToyLib compiled with NativeAOT (Release, PublishAot=true): {'PASS' if p3.get('passed') else 'FAIL'} "
          f"({sum(1 for c in p3.get('checks', []) if c.get('ok'))}/{len(p3.get('checks', []))} checks). Every other app of the run uses CoreCLR, "
          "the .NET 11 default; no third-party library was compiled with NativeAOT.")
        w("")

    # ---------------------------------------------------------------- declared path
    w("## Verified through the project-file declaration (`NativeBindingSwiftPackage`, `NativeBindingMavenDependency`)")
    w("")
    decl = summary.get("declared") or {}
    items = declared_in_samples(root)
    if decl:
        w(f"The declared-package step (P4) of the run: {'all steps passed' if decl.get('ok') else 'at least one step failed'}. Steps and their times are in "
          "`verification/summary.md`. The sample projects under `tests/declared` declare:")
        w("")
        rows = [[proj, kind.replace("NativeBinding", ""), inc, ver] for proj, kind, inc, ver in items]
        w(table(["Sample project", "Item", "Include", "Version"], rows))
        w("")
        w("Only libraries that appear in a sample project were built through the declaration path. All other libraries in this page were generated "
          "with `nbtool generate` (the same pipeline, called from the command line by `scripts/verify.py`).")
        w("")
        steps = [s for s in decl.get("steps", []) if re.search(r"first build|second build|device build|MAUI", s["name"])]
        rows = [[s["name"], "PASS" if s.get("ok") else "FAIL", s.get("seconds", "")] for s in steps]
        if rows:
            w(table(["Step (selection)", "Result", "Seconds"], rows))
            w("")

    # ---------------------------------------------------------------- Android
    ac = merge_android_corpus(summary.get("androidCorpus"), summary.get("androidCorpusExtra"))
    for x in extra_android:
        corpus_android.setdefault(x["id"], x)
    w("## Android: Maven libraries")
    w("")
    if ac:
        w("Each library below was declared in a .NET MAUI Android app and built into an APK (`--android-corpus`: compile and link only). "
          "No app containing these libraries was launched in that run; the emulator run in the same summary uses this repository's own Java library "
          "(see the next section). \"Mode\" is `microsoft-package` when Microsoft publishes a binding for the declared library (the tool then references it and generates nothing) "
          "and `generate` otherwise.")
        w("")
        rows = []
        for l in ac.get("libraries", []):
            cfg = corpus_android.get(l["id"], {})
            roots = ", ".join(cfg.get("roots", []))
            ep = (ac.get("entryPoints") or {}).get("libraries", {}).get(l["id"])
            reps = l.get("reports") or []
            for i, r in enumerate(reps):
                m = r.get("members") or {}
                rows.append([
                    l["id"] if i == 0 else "", roots if i == 0 else "", r.get("id"), r.get("mode"),
                    ("PASS" if (l.get("exitCode") == 0 and l.get("apkBuilt")) else "FAIL") if i == 0 else "",
                    l.get("seconds") if i == 0 else "",
                    m.get("total"), m.get("emitted"),
                    m.get("emittedWithoutShortenedForms", m.get("emittedPartially")),
                    f"{m.get('emittedWithShortenedForms', 0)} ({m.get('shortenedFormOverloads', 0)})",
                    m.get("notUsable"), (m.get("dropped") or 0) + (m.get("skippedByRule") or 0),
                    ep_cell(ep) if i == 0 else "",
                ])
        w(table(["Library", "Declared (group:artifact:version)", "Declaration Id", "Mode", "APK build", "Seconds", "Members", "Usable (emitted)", "of which only the full parameter list",
                 "of which also in shortened forms (overloads)", "Bound, not usable", "Not bound", "Entry points"], rows))
        w("")
        w("Columns: *Usable* counts members usable from C# as bound or through a facade; *only the full parameter list* are Kotlin functions with default arguments "
          "whose shortened forms are not available; *also in shortened forms* are those whose trailing default-argument forms are bound as well, with the number of "
          "generated overloads in brackets; *Bound, not usable* are suspend functions and Flows for which no wrapper could be generated; "
          "*Not bound* are members dropped by the binder, by the compile fallback or by a rule, or (in `microsoft-package` mode) not bound in Microsoft's package.")
        w("")
        w("### Known gaps per library")
        w("")
        for l in ac.get("libraries", []):
            ep = (ac.get("entryPoints") or {}).get("libraries", {}).get(l["id"])
            for r in l.get("reports") or []:
                reasons = list((r.get("reasons") or {}).items())[:4]
                w(f"- **{l['id']}** ({r.get('id')}): " + ("; ".join(f"{n} x {k}" for k, n in reasons) if reasons else "no reasons recorded") + ".")
            for e in ep_gaps(ep):
                w(f"  - {e}")
        w("")
        e = ac.get("entryPoints") or {}
        w(f"Android entry points in this run: {e.get('passed')}/{e.get('total')}.")
        w("")
    else:
        w("The summary holds no Android corpus step (`--android-corpus` was not part of the run).")
        w("")

    if android_base:
        w("### Baseline: one `AndroidMavenLibrary` line")
        w("")
        w("`reference/measurement/android/results/summary.json` (measurement of 2026-11-27) built a .NET MAUI app with only the library's `AndroidMavenLibrary` line and followed "
          "each error message literally. The result per library:")
        w("")
        rows = []
        for k in sorted(android_base):
            o = android_base[k].get("oneline", {})
            rows.append([k, o.get("status"), o.get("linesAdded"), o.get("buildsNeeded"), o.get("generatedRegisteredMembers"), android_base[k].get("entryPoints")])
        w(table(["Library", "Outcome", "Lines added", "Builds", "Members bound at the end", "Entry points (as-is binder, closure satisfied)"], rows))
        built = [r for r in rows if r[1] == "built"]
        w("")
        w(f"{len(built)} of {len(rows)} libraries ended with a build in that measurement; for {len([r for r in built if not r[4]])} of those the build bound no member.")
        w("")

    arun = summary.get("android") or {}
    if arun:
        w("### Emulator run (this repository's own Java library)")
        w("")
        w("The Android step ran two sample apps on a read-only emulator. Their library is `dev.nbexp.fixture` (written for this repository), not a third-party library. "
          "Steps and their times: `verification/summary.md`. The step passed: " + ("yes" if arun.get("ok") else "no") + ".")
        w("")
    ex = extra_android
    if ex:
        have = {l["id"] for l in (ac.get("libraries") or [])}
        todo = [x["id"] for x in ex if x["id"] not in have]
        if todo:
            w("### Declared for measurement, no result in the summary")
            w("")
            w("`reference/measurement/tools/corpus-extra.json` (section `android`) names these Android libraries; `verification/summary.json` holds no result for them: "
              + ", ".join(sorted(todo)) + ".")
            w("")

    # ---------------------------------------------------------------- data notes
    w("## What this page does not say")
    w("")
    w("- Nothing here was run on a physical iPhone or Android device, on a Mac with Xcode newer than the one named under Provenance (nothing with Xcode 27.2 or `net11.0-ios` GA), on Windows, or on Linux.")
    w("- Vendor SDKs were launched with made-up keys only: anything that needs a valid key or an account was never exercised.")
    w("- Members counted as emitted may be bound only as a shortened default-argument variant; check the column that counts those.")
    w("- A high share of emitted members does not mean the calls an app needs first are bound; the entry-point column is the check for that, and it covers only the calls listed in `verification/entry-points.json`.")
    w("- Version numbers are the versions the verification used. The tool accepts exact versions only; whether another version of the same library works is unknown until it is generated.")
    if missing:
        w("")
        w("Files that were expected but not found when this page was generated: " + ", ".join(sorted(set(missing))) + ".")
    w("")
    text = "\n".join(L)
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    with open(out_path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)
    print(f"wrote {os.path.relpath(out_path, root)} ({len(text.splitlines())} lines)")
    if missing:
        print("missing inputs: " + ", ".join(sorted(set(missing))), file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
