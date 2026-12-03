#!/usr/bin/env bash
# XD01-532: the Playwright suite of scripts/test-e2e.sh (--suite playwright) — run from the repository root with the
# E2E_* variables exported, against the healthy geoassets-test stack. Installs the pinned packages (npm ci, lockfile) and
# Playwright's Chromium (cached in the user's ms-playwright cache, never committed), then runs every project.
# Extra arguments go to `playwright test` (E2E_PLAYWRIGHT_ARGS, e.g. "--project web --grep silo"). Map and tile waits take up
# to E2E_MAP_TIMEOUT_MS (default 90 s, 180 s with CI set) and a test E2E_TEST_TIMEOUT_MS (XD01-570, support/env.ts).
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/.."

command -v npm >/dev/null || { echo "playwright suite: npm (Node.js 20+) is not on the PATH" >&2; exit 3; }

npm ci --no-audit --no-fund --loglevel=error
npx playwright install chromium

# shellcheck disable=SC2086 # word splitting of the extra arguments is intended
exec npx playwright test ${E2E_PLAYWRIGHT_ARGS:-}
