#!/bin/bash
# One command for the whole verification: unit tests + P0 (toy) + P1 (corpus compile) + P2 (runtime apps)
# + P4 (apps that declare packages through the NativeBinding.Build package; --only declared, --no-declared).
#   scripts/verify.sh                    everything, from a clean .work/
#   scripts/verify.sh --only toy,Mantis  a subset (ids from reference/measurement/tools/corpus.json; toy = ToyLib)
#   scripts/verify.sh --no-runtime       skip the simulator and emulator apps
#   scripts/verify.sh --only android     A alone: our own Maven library declared in Android/MAUI apps, read-only emulator run
#   scripts/verify.sh --android-corpus   also the 16 Android corpus libraries + the corpus extension in MAUI apps (compile only)
#   scripts/verify.sh --android-runtime  also corpus libraries at run time on the read-only emulator (made-up keys)
#   scripts/verify.sh --coreclr          also P3: the toy app compiled with NativeAOT (Release, PublishAot=true); every other
#                                        app runs on CoreCLR, the .NET 11 default (the flag's name is kept from .NET 10)
# Toolchain (scripts/toolchain.py): NB_DOTNET_ROOT or DOTNET_ROOT (default ~/.dotnet, SDK 11.0.100), DEVELOPER_DIR
# (default /Applications/Xcode_27.2.app/Contents/Developer), NB_SIMULATOR_UDID (default the iPhone 17 on iOS 27.2),
# NB_JAVA_HOME (default the JDK the .NET Android build resolves). What was used is recorded in summary.json.
# Writes verification/summary.json and verification/summary.md. Exits non-zero if the unit tests or P0 fail.
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_UI_LANGUAGE=en DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 MSBUILDDISABLENODEREUSE=1
exec python3 -I scripts/verify.py "$@"
