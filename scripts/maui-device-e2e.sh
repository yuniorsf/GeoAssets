#!/usr/bin/env bash
# XD01-656: makes an Android emulator ready for a device acceptance run with no human step — the isolated E2E stack up,
# the emulator trusting its identity provider, test data seeded, an E2E build of the MAUI app installed and signed in.
# Every step checks first and does only what is missing, so the script can be re-run at any point.
#
#   scripts/maui-device-e2e.sh [--persona <username>] [--rebuild-stack] [--skip-apk] [--skip-seed] [--skip-sign-in]
#
# Steps:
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
#
# Options:
#   --persona <username>   the persona to sign in as (default field-service-contractor; deploy/test/README.md)
#   --rebuild-stack        build the stack's images even when this checkout's exist
#   --skip-apk             keep the installed app (it must be an E2E build)
#   --skip-seed            leave the stack's data as it is
#   --skip-sign-in         stop before opening the app
#
# Environment: ANDROID_SERIAL picks the device when several are attached; ADB (default: adb on the PATH, else
# ~/Library/Android/sdk/platform-tools/adb); E2E_PASSWORD (default: the personas' test password).
#
# Exit codes: 0 ready, 1 a step failed, 2 usage error, 3 a prerequisite is missing (docker, curl, jq, python3, openssl,
# dotnet, adb, a device, root on it).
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

usage() { sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'; }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --persona) [[ $# -ge 2 ]] || { usage >&2; exit 2; }; persona="$2"; shift 2 ;;
    --rebuild-stack) rebuild_stack=true; shift ;;
    --skip-apk) skip_apk=true; shift ;;
    --skip-seed) skip_seed=true; shift ;;
    --skip-sign-in) skip_sign_in=true; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "maui-device-e2e: unknown option '$1'" >&2; usage >&2; exit 2 ;;
  esac
done

log() { echo "maui-device-e2e: $*" >&2; }
fail() { log "$*"; exit 1; }

adb_bin="${ADB:-$(command -v adb || echo "$HOME/Library/Android/sdk/platform-tools/adb")}"
for tool in docker curl jq python3 openssl dotnet "$adb_bin"; do
  command -v "$tool" >/dev/null 2>&1 || { log "$tool is not available"; exit 3; }
done
adb() { "$adb_bin" "$@"; }
adb get-state >/dev/null 2>&1 || { log "no device attached (start the emulator, or set ANDROID_SERIAL)"; exit 3; }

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

  local deadline=$((SECONDS + 60))
  until [[ "$(foreground_package)" == "$package" ]] && [[ -z "$(ui_dump | ui_find text 'Microsoft' 'Button')" ]]; do
    ((SECONDS < deadline)) || fail "the app did not come back signed in within 60 s"
    sleep 2
  done
  log "sign-in: signed in as $persona"
}

step_stack
step_ca
step_reverse
[[ "$skip_seed" == true ]] || step_seed
[[ "$skip_apk" == true ]] || step_apk
[[ "$skip_sign_in" == true ]] || step_sign_in
log "ready: the app on $(adb get-serialno) is an E2E build against the test stack"
