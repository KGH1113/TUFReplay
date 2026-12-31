#!/usr/bin/env bash

if [ "${TUFREPLAY_BUILD_METADATA_LOADED:-0}" = "1" ]; then
  return 0
fi
TUFREPLAY_BUILD_METADATA_LOADED=1

# Windows may have a python3 Store alias on PATH alongside a working python.
for TUFREPLAY_PYTHON in python3 python; do
  if "$TUFREPLAY_PYTHON" -c 'import sys; sys.exit(sys.version_info.major != 3)' >/dev/null 2>&1; then
    break
  fi
  TUFREPLAY_PYTHON=""
done
[ -n "$TUFREPLAY_PYTHON" ] || fail "Python 3 is required (python3 or python on PATH)."

tufreplay_resolve_build_version() {
  local source_info="$1"

  "$TUFREPLAY_PYTHON" - "$source_info" "$TUFREPLAY_BUILD_VERSION" "$TUFREPLAY_BUILD_FLAVOR" <<'PY'
import json
import re
import sys

source_info, override, flavor = sys.argv[1:]
try:
    with open(source_info, encoding="utf-8-sig") as source:
        info = json.load(source)
except (OSError, ValueError) as error:
    raise SystemExit(f"Could not read TUFReplay Info.json: {error}")

if flavor not in ("standard", "auto-submission"):
    raise SystemExit("TUFREPLAY_BUILD_FLAVOR must be either 'standard' or 'auto-submission'.")

version = override or info.get("Version", "")
if not isinstance(version, str) or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?", version):
    raise SystemExit("The TUFReplay package version must be a canonical semantic version.")
if flavor == "auto-submission" and not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+-auto-submission\.[0-9]+", version):
    raise SystemExit("Auto-submission packages require TUFREPLAY_BUILD_VERSION in the form 1.0.0-auto-submission.N.")
if flavor == "standard" and "-auto-submission." in version:
    raise SystemExit("An auto-submission package version cannot be used for the standard build flavor.")

# Command substitution strips LF but would leave a Windows CR in the path.
sys.stdout.write(version)
PY
}

tufreplay_write_build_info() {
  local source_info="$1"
  local destination_info="$2"
  local version="$3"
  local entrypoint_mode="${4:-runtime}"

  "$TUFREPLAY_PYTHON" - "$source_info" "$destination_info" "$version" "$TUFREPLAY_BUILD_FLAVOR" "$entrypoint_mode" <<'PY'
import json
import sys

source_path, destination_path, version, flavor, entrypoint_mode = sys.argv[1:]
try:
    with open(source_path, encoding="utf-8-sig") as source:
        info = json.load(source)
except (OSError, ValueError) as error:
    raise SystemExit(f"Could not read TUFReplay Info.json: {error}")

info["Version"] = version
info["BuildFlavor"] = flavor
# Unity Mod Manager shows a link icon for HomePage. Keep in sync with TUFReplayBuildFlavor.WebsiteUrl.
info["HomePage"] = {
    "standard": "https://tufreplay.impl1113.dev",
    "auto-submission": "https://tufreplay-auto.impl1113.dev",
}[flavor]
if entrypoint_mode == "launcher":
    info["AssemblyName"] = f"Runtime/launchers/{version}/TUFReplay.SdkLauncher.dll"
with open(destination_path, "w", encoding="utf-8", newline="\n") as destination:
    json.dump(info, destination, indent=2, ensure_ascii=False)
    destination.write("\n")
PY
}

tufreplay_read_build_info() {
  local info_path="$1"

  "$TUFREPLAY_PYTHON" - "$info_path" <<'PY'
import json
import sys

try:
    with open(sys.argv[1], encoding="utf-8-sig") as source:
        info = json.load(source)
except (OSError, ValueError) as error:
    raise SystemExit(f"Could not read staged TUFReplay Info.json: {error}")

version = info.get("Version")
flavor = info.get("BuildFlavor", "standard")
if not isinstance(version, str) or not version:
    raise SystemExit("Staged TUFReplay Info.json has no version.")
if flavor not in ("standard", "auto-submission"):
    raise SystemExit("Staged TUFReplay Info.json has an unsupported build flavor.")
sys.stdout.write(f"{version}\t{flavor}")
PY
}
