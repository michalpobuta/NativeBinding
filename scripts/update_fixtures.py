#!/usr/bin/env python3
"""Copy API dumps from .work/libs/<lib>/out/api into the test fixtures, scrubbing absolute paths.
usage: update_fixtures.py [--libs <dir>] ToyLib Shapes Mini Rules ObjcKit BinKit:BKStatic,BKDynamic
       (generate those libraries first; Rules, ObjcKit, BinKit: scripts/verify.sh --only rules,objckit,binkit)
A fixture with several modules is written as <lib>:<module>,<module> and gets a modules.txt. The library's generated
Objective-C header (<module>-Swift.h, source of @objc enum values) is copied when present, and for libraries with
Objective-C/binary modules the classes their linked binaries define (defined-classes.txt, from report.json's run)."""
import json, os, sys
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
args = sys.argv[1:]
libs_dir = os.path.join(root, ".work", "libs")
if args and args[0] == "--libs":
    libs_dir, args = os.path.abspath(args[1]), args[2:]
home = os.path.expanduser("~")


def scrub(s):
    # the symbol graph also names files through the /tmp symlink of /private/tmp (docComment uri)
    for r in (root, root[len("/private"):] if root.startswith("/private/") else root):
        s = s.replace(r.replace("/", "\\/"), "<repo>").replace(r, "<repo>")
    return s.replace(home.replace("/", "\\/"), "<home>").replace(home, "<home>")


for spec in args:
    lib, _, mods = spec.partition(":")
    modules = mods.split(",") if mods else [lib]
    dst = os.path.join(root, "tests", "NativeBinding.Tool.Tests", "Fixtures", lib)
    os.makedirs(dst, exist_ok=True)
    for m in modules:
        for ext in ("api.json", "symbols.json", "-Swift.h", "cenums.json"):
            name = f"{m}{ext}" if ext.startswith("-") else f"{m}.{ext}"
            src = os.path.join(libs_dir, lib, "out", "api", name)
            if ext in ("-Swift.h", "cenums.json") and not os.path.exists(src):
                continue
            open(os.path.join(dst, name), "w").write(scrub(open(src).read()))
    if mods:
        open(os.path.join(dst, "modules.txt"), "w").write("\n".join(modules) + "\n")
    defined = os.path.join(libs_dir, lib, "out", "defined-classes.txt")
    if os.path.exists(defined):
        open(os.path.join(dst, "defined-classes.txt"), "w").write(open(defined).read())
    print("updated", lib)
