"""The toolchain the verification scripts use, from the environment, with defaults for the owner's Mac.

  NB_DOTNET_ROOT       the .NET SDK install that builds everything, else DOTNET_ROOT, else ~/.dotnet (the owner's
                       .NET 11 GA SDK 11.0.100 with the ios 27.2 / android 37.2 / maui 11.0 workloads); dotnet is
                       <root>/dotnet, and every child process gets DOTNET_ROOT=<root>. The SDK must satisfy global.json
                       (check() runs dotnet --version and stops the run when it does not)
  DEVELOPER_DIR        the Xcode every xcodebuild / xcrun / .NET iOS build uses (default:
                       /Applications/Xcode_27.2.app/Contents/Developer; xcode-select is not consulted, so a run never
                       depends on the machine-wide selection)
  NB_SIMULATOR_UDID    the simulator of the run-time tests (default: the iPhone 17 on iOS 27.2 of the owner's Mac)
  NB_JAVA_HOME         the JDK of the Android steps (our fixture Maven repository's javac, nbtool's standalone facades);
                       default: the JDK the .NET Android build itself resolves (_JavaSdkDirectory of a probe project,
                       android_jdk()), never the first javac on PATH. The .NET 11 Android workload needs Java 21+; the
                       system default of the owner's Mac is still Temurin 17

NET is the repository's own target framework version: the projects in tests/ and the projects the scripts write
target NET + "-ios" / NET + "-android", so build output paths are derived from it. The generator itself never uses this
value: in an app it takes the app's TargetFramework, standalone the running SDK's (src/NativeBinding.Tool/Platform/DotnetSdk.cs).

Every child process gets the telemetry opt-out, DOTNET_ROOT and DEVELOPER_DIR; DOTNET_CLI_HOME is never set (a fresh
CLI home makes the SDK rewrite its workload records). recorded() is what verification/summary.json records as the
toolchain actually used.
"""
import hashlib, json, os, platform, re, shutil, subprocess, urllib.parse, zipfile

NET = "net11.0"
IOS_TFM = NET + "-ios"
ANDROID_TFM = NET + "-android"

DOTNET_ROOT = os.path.abspath(os.path.expanduser(os.environ.get("NB_DOTNET_ROOT") or os.environ.get("DOTNET_ROOT") or "~/.dotnet"))
DOTNET = os.path.join(DOTNET_ROOT, "dotnet")
DEVELOPER_DIR = os.environ.get("DEVELOPER_DIR") or "/Applications/Xcode_27.2.app/Contents/Developer"
UDID = os.environ.get("NB_SIMULATOR_UDID") or "FA8FF5FF-7ECF-4CC6-89B2-C00D32140FEC"

ENV = dict(os.environ, DOTNET_ROOT=DOTNET_ROOT, DEVELOPER_DIR=DEVELOPER_DIR,
           PATH=DOTNET_ROOT + os.pathsep + os.environ.get("PATH", ""),
           DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1", DOTNET_CLI_UI_LANGUAGE="en",
           DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1", MSBUILDDISABLENODEREUSE="1")
ENV.pop("DOTNET_CLI_HOME", None)
# the importing script's own environment too: every process it starts without env= (xcrun, lipo, child scripts) then
# sees the same Xcode and dotnet
os.environ.clear()
os.environ.update(ENV)


def check():
    """None when the toolchain is usable, else the reason (printed by the scripts before they stop)."""
    if not os.path.isfile(DOTNET):
        return f"no dotnet at {DOTNET} (set DOTNET_ROOT)"
    if not os.path.isdir(DEVELOPER_DIR):
        return f"no Xcode developer directory {DEVELOPER_DIR} (set DEVELOPER_DIR)"
    p = subprocess.run([DOTNET, "--version"], capture_output=True, text=True, env=ENV, cwd=os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    if p.returncode != 0:
        return f"{DOTNET} has no SDK that satisfies global.json (set NB_DOTNET_ROOT or DOTNET_ROOT): " + (p.stdout + p.stderr).strip().splitlines()[-1:][0] if (p.stdout + p.stderr).strip() else "dotnet --version failed"
    return None


def _out(cmd):
    try:
        p = subprocess.run(cmd, capture_output=True, text=True, env=ENV, timeout=120)
        return (p.stdout + p.stderr).strip()
    except Exception as e:  # noqa: BLE001 - recorded, not fatal
        return f"<{cmd[0]} failed: {e}>"


def _packs(prefix):
    d = os.path.join(DOTNET_ROOT, "packs")
    out = []
    for n in sorted(os.listdir(d)) if os.path.isdir(d) else []:
        if n.startswith(prefix):
            out += [n + "/" + v for v in sorted(os.listdir(os.path.join(d, n)))]
    return out


def simulator_runtime(udid=UDID):
    """'iPhone 17, com.apple.CoreSimulator.SimRuntime.iOS-27-2' for the UDID, or a reason."""
    try:
        devs = json.loads(subprocess.run(["xcrun", "simctl", "list", "devices", "-j"], capture_output=True, text=True,
                                         env=ENV, timeout=120).stdout)["devices"]
    except Exception as e:  # noqa: BLE001
        return f"<simctl failed: {e}>"
    for runtime, lst in devs.items():
        for d in lst:
            if d.get("udid") == udid:
                return f"{d.get('name')}, {runtime}"
    return f"<no simulator {udid}>"


def recorded(simulator=True):
    """The toolchain as the tools report it (no workload command is run: pack folders stand for the workloads)."""
    xcode = _out(["xcodebuild", "-version"]).replace("\n", " ")
    swift = _out(["xcrun", "swift", "--version"]).splitlines()
    rec = {
        "xcode": xcode,
        "developerDir": DEVELOPER_DIR,
        "swift": swift[0] if swift else "",
        "dotnet": _out([DOTNET, "--version"]),
        "dotnetRoot": "~/" + os.path.relpath(DOTNET_ROOT, os.path.expanduser("~")) if DOTNET_ROOT.startswith(os.path.expanduser("~") + os.sep) else DOTNET_ROOT,
        "iosRefPacks": _packs("Microsoft.iOS.Ref."),
        "androidRefPacks": _packs("Microsoft.Android.Ref."),
        "mauiSdkPacks": _packs("Microsoft.Maui.Sdk"),
        "targetFramework": NET,
        "macos": platform.mac_ver()[0],
    }
    if simulator:
        rec["simulator"] = UDID + " (" + simulator_runtime() + ")"
    return rec


_JDK = None


def android_jdk(work):
    """(JDK directory, error). NB_JAVA_HOME, else what the Android workload resolves for a net*-android project: an empty
    project under <work>/jdk-probe, restored and asked for _JavaSdkDirectory after _ResolveSdks."""
    global _JDK
    if _JDK is not None:
        return _JDK
    if os.environ.get("NB_JAVA_HOME"):
        _JDK = (os.environ["NB_JAVA_HOME"], None)
        return _JDK
    d = os.path.join(work, "jdk-probe")
    os.makedirs(d, exist_ok=True)
    open(os.path.join(d, "JdkProbe.csproj"), "w").write(
        f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>{ANDROID_TFM}</TargetFramework></PropertyGroup></Project>\n')
    for f in ("Directory.Build.props", "Directory.Build.targets"):
        open(os.path.join(d, f), "w").write("<Project />\n")
    # two properties: with one, MSBuild prints the bare value instead of JSON
    p = subprocess.run([DOTNET, "msbuild", os.path.join(d, "JdkProbe.csproj"), "-nologo", "-restore", "-t:_ResolveSdks",
                        "-getProperty:_JavaSdkDirectory", "-getProperty:AndroidSdkDirectory"], capture_output=True, text=True, cwd=d,
                       env=dict(ENV, NUGET_PACKAGES=os.path.join(work, "nuget-packages")), timeout=600)
    try:
        jdk = json.loads(p.stdout[p.stdout.index("{"):])["Properties"]["_JavaSdkDirectory"]
    except (ValueError, KeyError):
        jdk = ""
    _JDK = (jdk, None) if jdk and os.path.isfile(os.path.join(jdk, "bin", "javac")) else \
        (None, "the Android workload resolved no JDK: " + (p.stdout + p.stderr).strip()[-400:])
    return _JDK


def jdk_version(jdk):
    """JAVA_VERSION from the JDK's release file."""
    try:
        for line in open(os.path.join(jdk, "release")):
            if line.startswith("JAVA_VERSION="):
                return line.split("=", 1)[1].strip().strip('"')
    except OSError:
        pass
    return "unknown"


def ios_app(base, name, config="Debug", rid="iossimulator-arm64"):
    """bin/<config>/<NET>-ios/<rid>/<name>.app under a project's output folder."""
    return os.path.join(base, "bin", config, IOS_TFM, rid, name + ".app")


# ---- what the leak checks search for as "the user"

HOSTED_CI_ACCOUNTS = ("runner",)     # the account of GitHub-hosted runners


def leak_user():
    """The text that betrays the account in a built or published file. On a developer's machine that is the account name
    (the last part of the home folder), which the checks have always searched for. On a hosted CI machine the account is
    called "runner", an ordinary word that this repository's docs and scripts contain ("a hosted runner"): there the home
    folder itself is searched for instead, so a leaked path still fails the check and the word does not (first hosted
    run, 2026-11-30)."""
    home = os.path.expanduser("~")
    name = os.path.basename(home)
    return home if name in HOSTED_CI_ACCOUNTS else name


# ---- the NativeBinding.Build package under test
#
# NuGet takes a package from the first place that has it: the packages folder, then the fallback folders, then the
# sources. tests/declared/Directory.Build.props lists the user's ~/.nuget/packages as a fallback folder (so the large
# Microsoft packages are not downloaded again for every run), and the package is re-packed with the same version every
# time. A NativeBinding.Build of that version left in ~/.nuget/packages by any other build was therefore used instead of
# the tree's package (found 2026-11-30: a copy of 2026-11-29 17:01, made by a build without NUGET_PACKAGES; the declared
# iOS steps and the vendor apps of the run of 2026-11-29 18:43 ran its nbtool). Two measures:
#   install_tree_package()  after every pack, NuGet itself extracts the feed's package into the packages folders the
#                           builds read, so no fallback folder is ever asked for it;
#   package_problem() and resolved_package_problem()  after the builds, the package the builds used is compared with the
#                           feed's, file for file, and a step of every phase fails when it is another one.

PACKAGE_ID = "NativeBinding.Build"


def feed_package(feed):
    """(path, version) of the NativeBinding.Build package in the folder feed; (None, None) without one."""
    for n in sorted(os.listdir(feed)) if os.path.isdir(feed) else []:
        m = re.match(re.escape(PACKAGE_ID) + r"\.(\d.*)\.nupkg$", n)
        if m:
            return os.path.join(feed, n), m.group(1)
    return None, None


def package_problem(packages_dir, feed):
    """None when the NativeBinding.Build extracted in packages_dir is the feed's package, file for file (the package's own
    files; not the parts NuGet rewrites: nuspec, OPC records); otherwise what is wrong."""
    nupkg, version = feed_package(feed)
    if nupkg is None:
        return f"no {PACKAGE_ID} package in {feed}"
    d = os.path.join(packages_dir, PACKAGE_ID.lower(), version)
    if not os.path.isdir(d):
        return f"{PACKAGE_ID} {version} is not extracted in {packages_dir}: a build would take it from another folder"
    with zipfile.ZipFile(nupkg) as z:
        for n in z.namelist():
            if n.endswith("/") or n.startswith(("_rels/", "package/")) or n == "[Content_Types].xml" or n.endswith(".nuspec"):
                continue
            f = os.path.join(d, *urllib.parse.unquote(n).split("/"))
            if not os.path.isfile(f):
                return f"{n} of the feed's {PACKAGE_ID} {version} is missing in {d}"
            with open(f, "rb") as fh:
                if hashlib.sha256(fh.read()).digest() != hashlib.sha256(z.read(n)).digest():
                    return f"{n} in {d} is not the file of the feed's {PACKAGE_ID} {version}: a copy of another build"
    return None


def resolved_package_problem(assets, work):
    """None when the project.assets.json does not reference NativeBinding.Build, or took it from a package folder under
    work (the first of its package folders that has it, which is how NuGet picks); otherwise what it took instead."""
    if not os.path.isfile(assets):
        return None
    try:
        a = json.load(open(assets, encoding="utf-8"))
    except ValueError:
        return None
    lib = next((v for k, v in a.get("libraries", {}).items() if k.lower().startswith(PACKAGE_ID.lower() + "/")), None)
    if lib is None or lib.get("type") != "package":
        return None
    root = os.path.realpath(work) + os.sep
    for folder in a.get("packageFolders", {}):
        if os.path.isdir(os.path.join(folder, lib["path"])):
            return None if (os.path.realpath(folder) + os.sep).startswith(root) else \
                f"{os.path.basename(os.path.dirname(os.path.dirname(assets)))}: {PACKAGE_ID} was resolved from {folder}, not from a folder under .work/"
    return f"{PACKAGE_ID} is in none of the package folders of {assets}"


def install_tree_package(work, feed, packages_dirs):
    """Extracts the feed's NativeBinding.Build into each packages folder with NuGet itself (a restore of a project that
    only references it; source: the feed alone; no fallback folder). None, or what went wrong."""
    nupkg, version = feed_package(feed)
    if nupkg is None:
        return f"no {PACKAGE_ID} package in {feed}"
    for i, pd in enumerate(packages_dirs):
        shutil.rmtree(os.path.join(pd, PACKAGE_ID.lower()), ignore_errors=True)
        d = os.path.join(work, "package-install", str(i))
        shutil.rmtree(d, ignore_errors=True)
        os.makedirs(d)
        open(os.path.join(d, "PackageInstall.csproj"), "w").write(
            f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>{NET}</TargetFramework></PropertyGroup>'
            f'<ItemGroup><PackageReference Include="{PACKAGE_ID}" Version="{version}" /></ItemGroup></Project>\n')
        for f in ("Directory.Build.props", "Directory.Build.targets"):
            open(os.path.join(d, f), "w").write("<Project />\n")
        open(os.path.join(d, "nuget.config"), "w").write(
            '<?xml version="1.0" encoding="utf-8"?>\n<configuration><packageSources><clear />'
            f'<add key="nativebinding-local" value="{feed}" /></packageSources></configuration>\n')
        # the probe has no fallback folder: its Directory.Build.props is empty and --configfile is the only configuration
        p = subprocess.run([DOTNET, "restore", os.path.join(d, "PackageInstall.csproj"), "-nologo", "-v:q", "--packages", pd,
                            "--configfile", os.path.join(d, "nuget.config")],
                           capture_output=True, text=True, cwd=d, env=ENV, timeout=600)
        if p.returncode != 0:
            return f"the restore that extracts {PACKAGE_ID} into {pd} failed: " + " ".join((p.stdout + p.stderr).split())[-400:]
        why = package_problem(pd, feed)
        if why:
            return why
    return None

