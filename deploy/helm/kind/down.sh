#!/usr/bin/env bash
# XD01-553: tears down the local kind test of deploy/helm/kind/up.sh — deletes the kind cluster "geoassets" (every
# release, Postgres, the emulator and their throwaway data) and, unless --keep-registry, the local registry container
# geoassets-kind-registry with its images. Touches nothing else (no Compose stack, no volume of another project).
#
#   deploy/helm/kind/down.sh [--keep-registry]
set -euo pipefail

keep_registry=false
case "${1:-}" in
  "") ;;
  --keep-registry) keep_registry=true ;;
  -h|--help) sed -n '2,/^set -euo pipefail/p' "$0" | sed -e '$d' -e 's/^# \{0,1\}//'; exit 0 ;;
  *) echo "down: unknown option '$1'" >&2; exit 2 ;;
esac

kind delete cluster --name geoassets
if [[ "$keep_registry" == false ]] && docker inspect geoassets-kind-registry >/dev/null 2>&1; then
  docker rm -f -v geoassets-kind-registry >/dev/null
  echo "Deleted the registry container geoassets-kind-registry"
fi
