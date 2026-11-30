#!/usr/bin/env python3
"""Refresh the pinned Maven -> Microsoft NuGet package snapshot that nbtool ships
(src/NativeBinding.Tool/Android/microsoft-packages.json).

usage: update_android_packages.py [--commit <dotnet/android-libraries commit or branch>] [--out <file>]

Inputs (text metadata over HTTPS, nothing is executed):
  1. dotnet/android-libraries config.json at the given commit: Maven group:artifact -> NuGet id and version.
  2. nuget.org flat container: the published versions of each package and the nuspec of the chosen version, whose
     `artifact_versioned=g:a:v` tag gives the Java version the package binds.
The version recorded for each artifact is the config.json version when nuget.org has it, else the newest published
stable version (config.json on main lists versions before they are published; measured 2026-11-27 on Play services).
Packages that are not published at all are left out. The build never looks anything up on the network: the
snapshot is the only input, so a build with the same inputs gives the same result until this script is run again
and the new file is committed (its hash is part of nbtool's cache key through the tool assembly).
"""
import argparse, json, os, re, sys, urllib.request, concurrent.futures

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
UA = {"User-Agent": "nativebinding-snapshot/1"}


def get(url):
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=60) as r:
        return r.read().decode("utf-8")


def vkey(v):
    return [int(x) if x.isdigit() else 0 for x in re.split(r"[.]", v)]


def entry(x):
    pid = x["nugetId"]
    try:
        versions = [v for v in json.loads(get(f"https://api.nuget.org/v3-flatcontainer/{pid.lower()}/index.json"))["versions"] if "-" not in v]
    except Exception:
        versions = []
    if not versions:
        return None
    ver = x["nugetVersion"] if x["nugetVersion"] in versions else max(versions, key=vkey)
    java = x["version"] if ver == x["nugetVersion"] else None
    deps = {}
    try:
        nuspec = get(f"https://api.nuget.org/v3-flatcontainer/{pid.lower()}/{ver.lower()}/{pid.lower()}.nuspec")
        m = re.search(r"artifact_versioned=([^\s<]+)", nuspec)
        if m:
            java = m.group(1).split(":")[2]
        # NuGet dependencies of the newest android target-framework group: the plan raises a direct reference to what
        # another referenced package needs (a lower direct reference fails restore with NU1605)
        groups = re.findall(r'<group targetFramework="([^"]*android[^"]*)"\s*>(.*?)</group>', nuspec, re.S)
        if groups:
            tfm, body = sorted(groups, key=lambda g: vkey(re.sub(r"[^0-9.]", "", g[0].split("-")[0]) or "0"))[-1]
            for did, dver in re.findall(r'<dependency id="([^"]+)" version="([^"]+)"', body):
                deps[did] = dver.strip("[]()").split(",")[0]
    except Exception:
        pass
    return f"{x['groupId']}:{x['artifactId']}", {"nuget": pid, "version": ver, "java": java, "deps": deps}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--commit", default="main")
    ap.add_argument("--out", default=os.path.join(ROOT, "src", "NativeBinding.Tool", "Android", "microsoft-packages.json"))
    a = ap.parse_args()
    cfg = json.loads(get(f"https://raw.githubusercontent.com/dotnet/android-libraries/{a.commit}/config.json"))[0]["artifacts"]
    with concurrent.futures.ThreadPoolExecutor(8) as ex:
        rows = [r for r in ex.map(entry, cfg) if r]
    packages = dict(sorted(rows, key=lambda r: (r[0], r[1]["nuget"])))
    doc = {"source": f"dotnet/android-libraries config.json @ {a.commit}; versions as published on nuget.org",
           "packages": packages}
    with open(a.out, "w") as f:
        json.dump(doc, f, indent=1, sort_keys=True)
        f.write("\n")
    print(f"{len(packages)} artifacts -> {a.out}")


if __name__ == "__main__":
    sys.exit(main())
