#!/usr/bin/env bash
# XD01-533: the service-order lifecycle suite — tests/GeoAssets.E2E.ServiceOrders (Category=E2E, SubCategory=ServiceOrder)
# against the running test stack. Run by `scripts/test-e2e.sh --suite orders`, which boots the stack and exports the E2E_*
# variables; runnable on its own against a stack started with `scripts/test-e2e.sh --keep` once those are exported.
#
#   tests/e2e/suites/orders.sh [extra dotnet test args…]
#
# Results: TRX at ${E2E_ARTIFACTS_DIR:-TestResults/e2e}/orders.trx. Exit code: dotnet test's (0 = every test passed or
# skipped). Scenarios blocked by a known production defect are skipped with the defect named; E2E_INCLUDE_KNOWN_DEFECTS=true
# runs them. The trace test against Tempo runs only with `--observability` (E2E_OTLP_EXPORT=true).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
cd "$repo_root"

: "${E2E_GATEWAY_URL:?set the E2E_* variables (scripts/test-e2e.sh --suite orders exports them)}"
artifacts="${E2E_ARTIFACTS_DIR:-$repo_root/TestResults/e2e}"
mkdir -p "$artifacts"

dotnet test tests/GeoAssets.E2E.ServiceOrders \
  --filter "Category=E2E&SubCategory=ServiceOrder" \
  --results-directory "$artifacts" \
  --logger "trx;LogFileName=orders.trx" \
  --logger "console;verbosity=normal" \
  "$@"
