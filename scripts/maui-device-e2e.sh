#!/usr/bin/env bash
# XD01-656: makes an Android emulator ready for a device acceptance run with no human step — the isolated E2E stack up,
# the emulator trusting its identity provider, test data seeded, an E2E build of the MAUI app installed and signed in.
# Every step checks first and does only what is missing, so the script can be re-run at any point.
# XD01-662: the commands after it drive what a person would otherwise do at the emulator — its GNSS fix, what its camera
# sees, and the network.
#
#   scripts/maui-device-e2e.sh [prepare] [--persona <username>] [--rebuild-stack] [--skip-apk] [--skip-seed] [--skip-sign-in]
#   scripts/maui-device-e2e.sh emulator [--avd <name>]
#   scripts/maui-device-e2e.sh gps <latitude> <longitude> [--seconds <n>] [--altitude <metres>]
#   scripts/maui-device-e2e.sh camera-image <png|jpeg>
#   scripts/maui-device-e2e.sh camera-qr <text>
#   scripts/maui-device-e2e.sh camera-shoot
#   scripts/maui-device-e2e.sh offline on|off
#
# prepare (the default), in order:
#   1. stack     scripts/test-e2e.sh --keep (--no-build when this checkout's images exist; --rebuild-stack builds them)
#   2. ca        the stack CA (TestResults/e2e/idp-ca.crt) bind-mounted into Android 14's Conscrypt APEX trust store, in
#                zygote and every running app (deploy/test/device/trust-ca.sh, as root: emulator images with root only,
#                e.g. google_apis). Lost on an emulator reboot or a new stack CA (down -v), and then done again.
#   3. reverse   adb reverse tcp:18085 (identity provider) and tcp:18090 (gateway): the app reaches both as localhost
#   4. seed      deploy/test/device/seed-field-work.sh (grant, two dispatched field-work orders, one FTTH order)
#   5. apk       dotnet build apps/GeoAssets.MAUI -f net10.0-android -p:GeoAssetsSettingsProfile=E2E
#                -p:EmbedAssembliesIntoApk=true, installed with adb install -r
#   6. sign-in   the app opened; on its sign-in page, "…Microsoft" tapped, the test IdP's form (in Chrome: made the
#                debug app so it reads its command-line file, whose --disable-fre skips the first-run screens — no terms
#                accepted; its notification permission denied up front) filled with the persona's username and the
#                personas' test password, and the return to the app awaited. Skipped when the app is already signed in.
#                Before it, the system camera app's location is denied for good and its first-run screen passed, so a
#                photo the app asks for opens straight on the viewfinder.
#
# emulator       starts the AVD (default geoassets-api34) for these commands: its config.ini set to hw.gps=yes — an AVD
#                made without GPS acknowledges every `geo fix` and drops it — and its back camera reading the camera image
#                (-camera-back imagefile:…, re-read each time a camera app opens). Waits for the boot. Then run prepare.
# gps            sends the emulator a GNSS fix (`adb emu geo fix`) every second for --seconds (default 60): the system
#                hears fixes only while an app asks for the location, so keep it running across the app's request. The
#                fix comes from the GNSS hardware, not a test provider, so the app's mock-location checks accept it.
# camera-image   copies the image to the camera image: the next photo the app takes is of it. The emulated camera keeps
#                only the left 9/16 of a 4:3 image (its 960 x 1280 portrait still) — frame the subject there.
# camera-qr      camera-image of a QR code of the text (deploy/test/device/QrImage.cs, framed for that crop).
# camera-shoot   on the system camera an app opened for a photo, presses the shutter and confirms the photo.
# offline on     airplane mode, the adb reverse tunnels removed (they carry localhost over the adb link even in
#                airplane mode) and the device's open connections to the stack closed (XD01-672: removing a tunnel keeps
#                the connections it already carries, which the app's HTTP client reuses); offline off restores the
#                tunnels and leaves airplane mode.
#
# Options of prepare:
#   --persona <username>   the persona to sign in as (default field-service-contractor; deploy/test/README.md)
#   --rebuild-stack        build the stack's images even when this checkout's exist
#   --skip-apk             keep the installed app (it must be an E2E build)
#   --skip-seed            leave the stack's data as it is
#   --skip-sign-in         stop before opening the app
#
# Environment: ANDROID_SERIAL picks the device when several are attached; ANDROID_HOME the SDK (default
# ~/Library/Android/sdk); ANDROID_AVD_HOME the AVDs (default ~/.android/avd); ADB (default: adb on the PATH, else the
# SDK's); GEOASSETS_DEVICE_CAMERA_IMAGE the camera image (default ~/.cache/geoassets/device-e2e/camera.png);
# E2E_PASSWORD (default: the personas' test password).
#
# Exit codes: 0 done, 1 a step failed, 2 usage error, 3 a prerequisite is missing (docker, curl, jq, python3, openssl,
# dotnet, adb, a device, root on it, an emulator for the emulator-only commands).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

readonly package=com.geoassets.app
readonly idp_port=18085
readonly gateway_port=18090
readonly ca_file="$repo_root/TestResults/e2e/idp-ca.crt"
readonly apk="$repo_root/apps/GeoAssets.MAUI/bin/Debug/net10.0-android/$package-Signed.apk"
readonly device_dir=/data/local/tmp/geoassets-e2e

persona=field-service-contractor
rebuild_stack=false
skip_apk=false
skip_seed=false
skip_sign_in=false
password="${E2E_PASSWORD:-E2e-Passw0rd!}"

readonly sdk_root="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Library/Android/sdk}}"
readonly avd_home="${ANDROID_AVD_HOME:-$HOME/.android/avd}"
readonly cache_dir="${XDG_CACHE_HOME:-$HOME/.cache}/geoassets/device-e2e"
readonly camera_image="${GEOASSETS_DEVICE_CAMERA_IMAGE:-$cache_dir/camera.png}"
readonly camera_package=com.android.camera2

usage() { sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'; }
usage_error() { usage >&2; exit 2; }

command=prepare
if [[ $# -gt 0 && "$1" != -* ]]; then
  command="$1"
  shift
fi

avd=geoassets-api34
gps_seconds=60
gps_altitude=0
positional=()
case "$command" in
  prepare)
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --persona) [[ $# -ge 2 ]] || usage_error; persona="$2"; shift 2 ;;
        --rebuild-stack) rebuild_stack=true; shift ;;
        --skip-apk) skip_apk=true; shift ;;
        --skip-seed) skip_seed=true; shift ;;
        --skip-sign-in) skip_sign_in=true; shift ;;
        -h|--help) usage; exit 0 ;;
        *) echo "maui-device-e2e: unknown option '$1'" >&2; usage_error ;;
      esac
    done
    ;;
  emulator)
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --avd) [[ $# -ge 2 ]] || usage_error; avd="$2"; shift 2 ;;
        *) echo "maui-device-e2e: unknown argument '$1'" >&2; usage_error ;;
      esac
    done
    ;;
  gps)
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --seconds) [[ $# -ge 2 ]] || usage_error; gps_seconds="$2"; shift 2 ;;
        --altitude) [[ $# -ge 2 ]] || usage_error; gps_altitude="$2"; shift 2 ;;
        *) positional+=("$1"); shift ;;
      esac
    done
    [[ ${#positional[@]} -eq 2 ]] || usage_error
    number='^-?[0-9]+(\.[0-9]+)?$'
    [[ "${positional[0]}" =~ $number && "${positional[1]}" =~ $number && "$gps_altitude" =~ $number ]] \
      || { echo "maui-device-e2e: latitude, longitude and altitude must be decimal numbers" >&2; exit 2; }
    [[ "$gps_seconds" =~ ^[1-9][0-9]*$ ]] || { echo "maui-device-e2e: --seconds must be a positive whole number" >&2; exit 2; }
    ;;
  camera-image|camera-qr)
    [[ $# -eq 1 && -n "$1" ]] || usage_error
    positional=("$1")
    ;;
  camera-shoot)
    [[ $# -eq 0 ]] || usage_error
    ;;
  offline)
    [[ $# -eq 1 && ( "$1" == on || "$1" == off ) ]] || usage_error
    positional=("$1")
    ;;
  -h|--help|help) usage; exit 0 ;;
  *) echo "maui-device-e2e: unknown command '$command'" >&2; usage_error ;;
esac

log() { echo "maui-device-e2e: $*" >&2; }
fail() { log "$*"; exit 1; }

adb_bin="${ADB:-$(command -v adb || echo "$sdk_root/platform-tools/adb")}"
command -v "$adb_bin" >/dev/null 2>&1 || { log "adb is not available"; exit 3; }
adb() { "$adb_bin" "$@"; }

require_tools() {
  local tool
  for tool in "$@"; do
    command -v "$tool" >/dev/null 2>&1 || { log "$tool is not available"; exit 3; }
  done
}

require_device() {
  adb get-state >/dev/null 2>&1 || { log "no device attached (start the emulator, or set ANDROID_SERIAL)"; exit 3; }
}

# ── 1. stack ──────────────────────────────────────────────────────────────────────────────────────────────────────────
step_stack() {
  local args=(--keep)
  if [[ "$rebuild_stack" == false ]]; then
    args+=(--no-build)
  fi
  log "stack: scripts/test-e2e.sh ${args[*]}"
  local status=0
  scripts/test-e2e.sh "${args[@]}" || status=$?
  if [[ "$status" == 3 && "$rebuild_stack" == false ]]; then
    log "stack: this checkout's images are missing — building them"
    scripts/test-e2e.sh --keep || fail "the stack did not come up (scripts/test-e2e.sh --keep)"
  elif [[ "$status" != 0 ]]; then
    fail "the stack did not come up (scripts/test-e2e.sh exit $status)"
  fi
  [[ -f "$ca_file" ]] || fail "the stack CA was not written to $ca_file"
}

# ── 2. ca ─────────────────────────────────────────────────────────────────────────────────────────────────────────────
# The CA as the zygote sees it — what every app started afterwards trusts.
trusted_ca_digest() {
  adb shell "zygote=\$(pidof zygote64 || pidof zygote); nsenter --mount=/proc/\$zygote/ns/mnt -- cat /apex/com.android.conscrypt/cacerts/$1 2>/dev/null | sha256sum" | awk '{print $1}'
}

step_ca() {
  local name expected
  name="$(openssl x509 -in "$ca_file" -noout -subject_hash_old).0"
  expected="$(shasum -a 256 "$ca_file" | awk '{print $1}')"

  adb root >/dev/null 2>&1 || true
  adb wait-for-device
  [[ "$(adb shell id -u | tr -d '\r')" == 0 ]] || { log "adb root is refused: use an emulator image with root (google_apis)"; exit 3; }

  if [[ "$(trusted_ca_digest "$name")" == "$expected" ]]; then
    log "ca: already trusted ($name)"
    return
  fi
  adb shell "mkdir -p $device_dir"
  adb push "$ca_file" "$device_dir/$name" >/dev/null 2>&1
  adb push deploy/test/device/trust-ca.sh "$device_dir/trust-ca.sh" >/dev/null 2>&1
  adb shell "sh $device_dir/trust-ca.sh $name $device_dir"
  [[ "$(trusted_ca_digest "$name")" == "$expected" ]] || fail "the CA is still not in the zygote's trust store"
  # Apps already running keep their TLS state: Chrome and the app start again with the CA.
  adb shell "am force-stop com.android.chrome; am force-stop $package"
  log "ca: trusted ($name)"
}

# ── 3. reverse ────────────────────────────────────────────────────────────────────────────────────────────────────────
step_reverse() {
  adb reverse "tcp:$idp_port" "tcp:$idp_port" >/dev/null
  adb reverse "tcp:$gateway_port" "tcp:$gateway_port" >/dev/null
  log "reverse: localhost:$idp_port and localhost:$gateway_port on the device reach this machine"
}

# ── 4. seed ───────────────────────────────────────────────────────────────────────────────────────────────────────────
step_seed() {
  E2E_IDP_CA_CERT="$ca_file" E2E_PASSWORD="$password" deploy/test/device/seed-field-work.sh
}

# ── 5. apk ────────────────────────────────────────────────────────────────────────────────────────────────────────────
step_apk() {
  log "apk: building the E2E profile"
  dotnet build apps/GeoAssets.MAUI -f net10.0-android -p:GeoAssetsSettingsProfile=E2E -p:EmbedAssembliesIntoApk=true \
    --nologo -v:q >/dev/null || fail "the E2E build of the app failed (dotnet build apps/GeoAssets.MAUI -f net10.0-android -p:GeoAssetsSettingsProfile=E2E)"
  adb install -r "$apk" >/dev/null || fail "adb install -r $apk failed"
  log "apk: installed"
}

# ── 6. sign-in ────────────────────────────────────────────────────────────────────────────────────────────────────────
ui_dump() {
  adb shell uiautomator dump /sdcard/geoassets-e2e-ui.xml >/dev/null 2>&1 || true
  adb exec-out cat /sdcard/geoassets-e2e-ui.xml 2>/dev/null || true
}

# Prints "x y" of the first node whose attribute $1 matches the regular expression $2 (and, given $3, whose class
# matches it), or nothing.
ui_find() {
  python3 -c '
import re, sys, xml.etree.ElementTree as ET
attr, pattern, cls = sys.argv[1], re.compile(sys.argv[2]), re.compile(sys.argv[3])
try:
    root = ET.fromstring(sys.stdin.read())
except ET.ParseError:
    sys.exit(0)
for node in root.iter("node"):
    if pattern.search(node.get(attr, "")) and cls.search(node.get("class", "")):
        x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds", "")))
        print((x1 + x2) // 2, (y1 + y2) // 2)
        break
' "$1" "$2" "${3:-.}"
}

# Waits up to $1 seconds for a node (ui_find's $2..$4); prints its "x y".
ui_wait() {
  local timeout="$1" deadline found
  shift
  deadline=$((SECONDS + timeout))
  while ((SECONDS < deadline)); do
    found="$(ui_dump | ui_find "$@")"
    [[ -n "$found" ]] && { echo "$found"; return 0; }
    sleep 2
  done
  return 1
}

# Taps the "x y" ui_find printed.
tap() {
  local x y
  read -r x y <<<"$1"
  adb shell input tap "$x" "$y"
}

foreground_package() {
  local windows focus
  windows="$(adb shell dumpsys window 2>/dev/null || true)"
  focus="$(grep -E 'mCurrentFocus' <<<"$windows" || true)"
  grep -oE '[a-z][a-z0-9_]*(\.[a-z0-9_]+)+/' <<<"$focus" | head -n1 | tr -d / || true
}

step_sign_in() {
  # Chrome's first-run screens would ask to accept its terms: as the debug app it reads this command line instead, which
  # skips them. Its notification prompt is answered in advance the privacy-preserving way (denied, not asked again).
  adb shell "echo '_ --disable-fre --no-default-browser-check --no-first-run' > /data/local/tmp/chrome-command-line; chmod 644 /data/local/tmp/chrome-command-line"
  adb shell am set-debug-app --persistent com.android.chrome
  adb shell pm revoke com.android.chrome android.permission.POST_NOTIFICATIONS 2>/dev/null || true
  adb shell pm set-permission-flags com.android.chrome android.permission.POST_NOTIFICATIONS user-fixed 2>/dev/null || true
  adb shell am force-stop com.android.chrome

  # The field-work flow asks for the location (geofence) and the camera (photos): granted up front, so no system prompt
  # stops an unattended run.
  local permission
  for permission in ACCESS_FINE_LOCATION ACCESS_COARSE_LOCATION CAMERA; do
    adb shell pm grant "$package" "android.permission.$permission"
  done

  local activity
  activity="$(adb shell cmd package resolve-activity --brief -c android.intent.category.LAUNCHER "$package" | tail -n1 | tr -d '\r')"
  [[ "$activity" == "$package/"* ]] || fail "$package is not installed (no launcher activity)"
  adb shell am start -n "$activity" >/dev/null
  log "sign-in: waiting for the app"

  local button
  if ! button="$(ui_wait 60 text 'Microsoft' 'Button')"; then
    log "sign-in: no sign-in page within 60 s — the app is signed in already"
    return
  fi
  tap "$button"
  log "sign-in: waiting for the test identity provider's form"

  local username_field password_field
  username_field="$(ui_wait 60 resource-id 'Input_Username' 'EditText')" || fail "the identity provider's sign-in form did not appear (is the CA trusted? is localhost:$idp_port reversed?)"
  tap "$username_field"
  adb shell input text "'$persona'"
  password_field="$(ui_dump | ui_find resource-id 'Input_Password' 'EditText')"
  [[ -n "$password_field" ]] || fail "the identity provider's form has no password field"
  tap "$password_field"
  adb shell input text "'$password'"
  adb shell input keyevent 66

  local deadline=$((SECONDS + 120))
  until [[ "$(foreground_package)" == "$package" ]] && [[ -z "$(ui_dump | ui_find text 'Microsoft' 'Button')" ]]; do
    ((SECONDS < deadline)) || fail "the app did not come back signed in within 120 s"
    sleep 2
  done
  log "sign-in: signed in as $persona"
}

# The system camera asks, on its first start, whether to tag photos with their location: denied for good up front, and
# its first-run screen passed, so the first photo an app asks for opens straight on the viewfinder.
step_camera() {
  local permission next
  for permission in ACCESS_FINE_LOCATION ACCESS_COARSE_LOCATION; do
    adb shell pm revoke "$camera_package" "android.permission.$permission" 2>/dev/null || true
    adb shell pm set-permission-flags "$camera_package" "android.permission.$permission" user-fixed 2>/dev/null || true
  done
  adb shell am start -a android.media.action.STILL_IMAGE_CAMERA >/dev/null 2>&1 || return 0
  if next="$(ui_wait 15 text '^NEXT$' 'Button')"; then
    tap "$next"
    sleep 2
  fi
  adb shell am force-stop "$camera_package"
}

# ── emulator ──────────────────────────────────────────────────────────────────────────────────────────────────────────
# The host command line of the emulator running the AVD $1, or nothing.
emulator_command_line() {
  local pid
  pid="$(pgrep -f "qemu-system[^ ]* .*-avd $1( |\$)" | head -n1 || true)"
  [[ -n "$pid" ]] && ps -o args= -p "$pid" 2>/dev/null || true
}

# The AVD of the attached emulator (fails on a physical device).
running_avd() {
  local name
  name="$(adb emu avd name 2>/dev/null | head -n1 | tr -d '\r')"
  [[ -n "$name" && "$name" != KO* ]] || { log "this command needs an emulator (adb emu), not a physical device"; exit 3; }
  echo "$name"
}

avd_config() { echo "$avd_home/$1.avd/config.ini"; }

gps_enabled() { grep -qE '^hw\.gps *= *yes' "$(avd_config "$1")" 2>/dev/null; }

write_camera_image() {
  local source="$1" mime staged
  [[ -f "$source" ]] || fail "no such image: $source"
  mime="$(file -b --mime-type "$source")"
  [[ "$mime" == image/png || "$mime" == image/jpeg ]] || fail "$source is $mime: the camera reads a PNG or a JPEG"
  mkdir -p "$(dirname "$camera_image")"
  staged="$camera_image.$$"
  cp "$source" "$staged"
  mv -f "$staged" "$camera_image"
}

write_camera_qr() {
  local staged
  mkdir -p "$(dirname "$camera_image")"
  staged="$cache_dir/qr.$$.png"
  mkdir -p "$cache_dir"
  dotnet run deploy/test/device/QrImage.cs -- "$1" "$staged" >/dev/null || fail "the QR code was not written (dotnet run deploy/test/device/QrImage.cs)"
  write_camera_image "$staged"
  rm -f "$staged"
}

cmd_emulator() {
  local emulator_bin="$sdk_root/emulator/emulator" config running
  config="$(avd_config "$avd")"
  [[ -x "$emulator_bin" ]] || { log "no emulator at $emulator_bin (set ANDROID_HOME)"; exit 3; }
  [[ -f "$config" ]] || { log "no AVD '$avd' ($config); --avd names another"; exit 3; }

  running="$(emulator_command_line "$avd")"
  if [[ -n "$running" ]]; then
    if [[ "$running" == *"-camera-back imagefile:$camera_image"* ]] && gps_enabled "$avd"; then
      log "emulator: $avd is already running with GPS and the camera image"
      return
    fi
    fail "$avd is running without GPS or the camera image: stop it (adb emu kill) and run this again"
  fi

  if ! gps_enabled "$avd"; then
    if grep -qE '^hw\.gps *=' "$config"; then
      sed -i.geoassets-e2e -E 's/^hw\.gps *=.*/hw.gps=yes/' "$config"
      rm -f "$config.geoassets-e2e"
    else
      echo 'hw.gps=yes' >> "$config"
    fi
    log "emulator: $avd now has GPS (hw.gps=yes in $config)"
  fi

  if [[ ! -f "$camera_image" ]]; then
    require_tools dotnet
    write_camera_qr "GEOASSETS-E2E"
  fi

  mkdir -p "$cache_dir"
  log "emulator: starting $avd (log $cache_dir/emulator.log)"
  nohup "$emulator_bin" -avd "$avd" -camera-back "imagefile:$camera_image" -no-snapshot-save \
    > "$cache_dir/emulator.log" 2>&1 < /dev/null &
  disown

  local deadline=$((SECONDS + 300))
  until [[ "$(adb shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" == 1 ]]; do
    ((SECONDS < deadline)) || fail "$avd did not boot within 300 s ($cache_dir/emulator.log)"
    sleep 3
  done
  log "emulator: $avd booted — run scripts/maui-device-e2e.sh (prepare) next"
}

# ── gps ───────────────────────────────────────────────────────────────────────────────────────────────────────────────
cmd_gps() {
  local latitude="${positional[0]}" longitude="${positional[1]}" name i
  require_device
  name="$(running_avd)"
  gps_enabled "$name" || fail "$name has no GPS (hw.gps is not yes in $(avd_config "$name")): stop it and start it with scripts/maui-device-e2e.sh emulator"
  log "gps: $latitude, $longitude (altitude $gps_altitude m) every second for $gps_seconds s"
  for ((i = 0; i < gps_seconds; i++)); do
    adb emu geo fix "$longitude" "$latitude" "$gps_altitude" 8 >/dev/null || fail "adb emu geo fix was refused"
    sleep 1
  done
}

# ── camera ────────────────────────────────────────────────────────────────────────────────────────────────────────────
warn_unless_camera_reads_image() {
  local name running
  adb get-state >/dev/null 2>&1 || return 0
  name="$(adb emu avd name 2>/dev/null | head -n1 | tr -d '\r')"
  [[ -n "$name" && "$name" != KO* ]] || return 0
  running="$(emulator_command_line "$name")"
  [[ "$running" == *"-camera-back imagefile:$camera_image"* ]] \
    || log "warning: the running emulator's camera does not read $camera_image — start it with scripts/maui-device-e2e.sh emulator"
}

cmd_camera_image() {
  write_camera_image "${positional[0]}"
  log "camera: the next photo is of ${positional[0]}"
  warn_unless_camera_reads_image
}

cmd_camera_qr() {
  require_tools dotnet
  write_camera_qr "${positional[0]}"
  log "camera: the next photo is of a QR code of '${positional[0]}'"
  warn_unless_camera_reads_image
}

cmd_camera_shoot() {
  local shutter done_button
  require_device
  shutter="$(ui_wait 30 content-desc '^Shutter$')" || fail "no camera viewfinder within 30 s (did the app open the camera?)"
  tap "$shutter"
  done_button="$(ui_wait 30 content-desc '^Done$')" || fail "the camera did not offer to keep the photo within 30 s"
  tap "$done_button"
  log "camera: photo taken and handed to the app"
}

# ── offline ───────────────────────────────────────────────────────────────────────────────────────────────────────────
# XD01-672: closes the device's TCP connections to the stack's ports (ss -K, as root) and fails if any is left — a
# connection the app opened over a tunnel outlives the tunnel's removal, and its pooled client would still send.
drop_stack_connections() {
  local filter left
  filter="( dport = :$idp_port or sport = :$idp_port or dport = :$gateway_port or sport = :$gateway_port )"
  adb root >/dev/null 2>&1 || true
  adb wait-for-device
  [[ "$(adb shell id -u | tr -d '\r')" == 0 ]] || fail "offline: adb root is refused, so open connections can't be closed (use an emulator image with root)"
  adb shell "ss -K -tn '$filter'" >/dev/null 2>&1 || true
  left="$(adb shell "ss -tn '$filter'" | tr -d '\r' | awk 'NR > 1 && NF' | wc -l | tr -d ' ')"
  [[ "$left" == 0 ]] || fail "offline: $left connection(s) to localhost:$idp_port/$gateway_port are still open on the device"
}

cmd_offline() {
  require_device
  if [[ "${positional[0]}" == on ]]; then
    adb shell cmd connectivity airplane-mode enable
    adb reverse --remove-all
    drop_stack_connections
    log "offline: airplane mode on, adb reverse tunnels removed, open connections to the stack closed"
  else
    adb shell cmd connectivity airplane-mode disable
    step_reverse
    log "offline: airplane mode off"
  fi
}

case "$command" in
  prepare)
    require_tools docker curl jq python3 openssl dotnet
    require_device
    step_stack
    step_ca
    step_reverse
    [[ "$skip_seed" == true ]] || step_seed
    [[ "$skip_apk" == true ]] || step_apk
    if [[ "$skip_sign_in" == false ]]; then
      step_camera
      step_sign_in
    fi
    log "ready: the app on $(adb get-serialno) is an E2E build against the test stack"
    ;;
  emulator) cmd_emulator ;;
  gps) cmd_gps ;;
  camera-image) cmd_camera_image ;;
  camera-qr) cmd_camera_qr ;;
  camera-shoot) cmd_camera_shoot ;;
  offline) cmd_offline ;;
esac
