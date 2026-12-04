#!/bin/sh
# XD01-555 — renders alertmanager.yml (next to this script) from the environment and starts Alertmanager on it, passing
# this script's arguments through. Runs in the Alertmanager image's busybox sh (no bash); used by deploy/otel's Compose
# service and by the Kubernetes values (deploy/otel/kubernetes/values/prometheus.yaml).
#
#   start.sh <rendered file> [alertmanager arguments…]   (the arguments name the rendered file: --config.file=…)
#
# Outside comment lines, ${NAME} and ${NAME:-default} are replaced by the variable, or the default when it is unset or
# empty. A value holding a double quote, a backslash or a line break is refused (the template puts values in
# double-quoted YAML scalars), and so is a ${NAME} without a default whose variable is empty. The rendered file is written
# with mode 600 and never printed.
set -eu

template="$(dirname "$0")/alertmanager.yml"
rendered="$1"
shift

umask 077
awk '
  /^[[:space:]]*#/ { print; next }
  {
    line = $0
    out = ""
    while (match(line, /\$\{[A-Z0-9_]+(:-[^}]*)?\}/)) {
      ref = substr(line, RSTART + 2, RLENGTH - 3)
      name = ref
      fallback = ""
      has_fallback = 0
      split_at = index(ref, ":-")
      if (split_at > 0) {
        name = substr(ref, 1, split_at - 1)
        fallback = substr(ref, split_at + 2)
        has_fallback = 1
      }
      value = ENVIRON[name]
      if (value == "") {
        if (!has_fallback) {
          printf "start.sh: %s is required\n", name > "/dev/stderr"
          failed = 1
        }
        value = fallback
      }
      if (value ~ /["\\]/ || index(value, "\n") > 0) {
        printf "start.sh: %s holds a double quote, a backslash or a line break\n", name > "/dev/stderr"
        failed = 1
      }
      out = out substr(line, 1, RSTART - 1) value
      line = substr(line, RSTART + RLENGTH)
    }
    print out line
  }
  END { exit failed }
' "$template" > "$rendered"

exec /bin/alertmanager "$@"
