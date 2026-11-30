#!/usr/bin/env python3
"""Builds the BinPkg fixture into a package directory with real binary targets (our own code only).

usage: build_binaries.py <out package dir>

Copies Package.swift and Sources/ to <out>, then builds from BinarySources/:
  Binaries/BKStatic.xcframework   static framework (libtool archive of BKEntry.o, BKTag.o, BKPlugin.o), headers with
                                  a `module * { export * }` module map, PrivacyInfo.xcprivacy and BKStatic.bundle inside
  Binaries/BKDynamic.xcframework  dynamic framework (@rpath install name), PrivacyInfo.xcprivacy inside
each with an iOS device (arm64) and an iOS simulator (arm64) slice. BKGhost is declared in a header and built nowhere.
"""
import os, shutil, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
MIN_IOS = "17.0"
SLICES = [("iphoneos", f"arm64-apple-ios{MIN_IOS}"), ("iphonesimulator", f"arm64-apple-ios{MIN_IOS}-simulator")]


def run(cmd, cwd=None):
    p = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True)
    if p.returncode != 0:
        sys.exit("build_binaries: failed: " + " ".join(cmd) + "\n" + p.stdout + p.stderr)
    return p.stdout


def info_plist(name, package_type, executable=True):
    exe = f"\t<key>CFBundleExecutable</key>\n\t<string>{name}</string>\n" if executable else ""
    return f"""<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
{exe}	<key>CFBundleIdentifier</key>
	<string>dev.nbexp.fixture.{name}</string>
	<key>CFBundleName</key>
	<string>{name}</string>
	<key>CFBundlePackageType</key>
	<string>{package_type}</string>
	<key>CFBundleShortVersionString</key>
	<string>1.0</string>
	<key>CFBundleVersion</key>
	<string>1</string>
	<key>MinimumOSVersion</key>
	<string>{MIN_IOS}</string>
</dict>
</plist>
"""


def framework(name, src, sdk, target, tmp, dynamic):
    fw = os.path.join(tmp, sdk, name + ".framework")
    os.makedirs(os.path.join(fw, "Headers"))
    os.makedirs(os.path.join(fw, "Modules"))
    for h in sorted(os.listdir(os.path.join(src, "Headers"))):
        shutil.copy(os.path.join(src, "Headers", h), os.path.join(fw, "Headers", h))
    shutil.copy(os.path.join(src, "module.modulemap"), os.path.join(fw, "Modules", "module.modulemap"))
    sysroot = run(["xcrun", "--sdk", sdk, "--show-sdk-path"]).strip()
    flags = ["-target", target, "-isysroot", sysroot, "-fobjc-arc", "-fmodules", "-O1", "-I", os.path.join(src, "Headers")]
    sources = sorted(f for f in os.listdir(src) if f.endswith(".m"))
    objs = []
    for m in sources:
        o = os.path.join(tmp, sdk, name + "-" + m[:-2] + ".o")
        run(["xcrun", "--sdk", sdk, "clang", "-c", os.path.join(src, m), "-o", o] + flags)
        objs.append(o)
    if dynamic:
        run(["xcrun", "--sdk", sdk, "clang", "-dynamiclib", "-o", os.path.join(fw, name), "-install_name", f"@rpath/{name}.framework/{name}",
             "-framework", "Foundation"] + flags + objs)
    else:
        run(["xcrun", "--sdk", sdk, "libtool", "-static", "-o", os.path.join(fw, name)] + objs)
    open(os.path.join(fw, "Info.plist"), "w").write(info_plist(name, "FMWK"))
    for extra in ("PrivacyInfo.xcprivacy",):
        if os.path.exists(os.path.join(src, extra)):
            shutil.copy(os.path.join(src, extra), os.path.join(fw, extra))
    for b in sorted(d for d in os.listdir(src) if d.endswith(".bundle")):
        shutil.copytree(os.path.join(src, b), os.path.join(fw, b))
        open(os.path.join(fw, b, "Info.plist"), "w").write(info_plist(b[:-7], "BNDL", executable=False))
    return fw


def main():
    out = os.path.abspath(sys.argv[1])
    if os.path.isdir(out):
        shutil.rmtree(out)
    os.makedirs(out)
    shutil.copy(os.path.join(HERE, "Package.swift"), out)
    shutil.copytree(os.path.join(HERE, "Sources"), os.path.join(out, "Sources"))
    tmp = os.path.join(out, ".build-binaries")
    os.makedirs(os.path.join(out, "Binaries"))
    for name, dynamic in (("BKStatic", False), ("BKDynamic", True)):
        src = os.path.join(HERE, "BinarySources", name)
        fws = [framework(name, src, sdk, target, tmp, dynamic) for sdk, target in SLICES]
        args = ["xcodebuild", "-create-xcframework"]
        for f in fws:
            args += ["-framework", f]
        run(args + ["-output", os.path.join(out, "Binaries", name + ".xcframework")])
    shutil.rmtree(tmp)
    print("build_binaries: " + ", ".join(sorted(os.listdir(os.path.join(out, "Binaries")))))


if __name__ == "__main__":
    main()
