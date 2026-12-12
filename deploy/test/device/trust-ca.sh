#!/system/bin/sh
# XD01-656: runs ON an Android 14 device as root (adb root), pushed there by scripts/maui-device-e2e.sh:
#
#   sh trust-ca.sh <subject_hash_old>.0 <directory holding that file>
#
# Android 14 reads its system CAs from the Conscrypt APEX (/apex/com.android.conscrypt/cacerts), which no remount makes
# writable. This copies the store into a tmpfs over /system/etc/security/cacerts (once per boot), adds the E2E stack's
# CA to it, and bind-mounts it over the APEX store in each zygote's mount namespace and in every app already forked from
# them, so Chrome and the MAUI app trust the stack's identity provider. Nothing is written to the system image: a reboot
# undoes it.
set -e

name="$1"
dir="$2"
store=/system/etc/security/cacerts
apex=/apex/com.android.conscrypt/cacerts

if ! grep -q " $store tmpfs " /proc/mounts; then
  mkdir -p "$dir/store"
  chmod 700 "$dir/store"
  cp "$apex"/* "$dir/store/"
  mount -t tmpfs tmpfs "$store"
  cp "$dir/store"/* "$store/"
fi
cp "$dir/$name" "$store/$name"
chown root:root "$store"/*
chmod 644 "$store"/*
chcon u:object_r:system_file:s0 "$store"/*

zygotes="$(pidof zygote zygote64 || true)"
for pid in $zygotes; do
  nsenter --mount="/proc/$pid/ns/mnt" -- /bin/mount --bind "$store" "$apex"
done
for parent in $zygotes; do
  for pid in $(ps -o PID= -P "$parent"); do
    nsenter --mount="/proc/$pid/ns/mnt" -- /bin/mount --bind "$store" "$apex" 2>/dev/null || true
  done
done
