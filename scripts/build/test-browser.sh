#!/usr/bin/env bash
# Runs one share of the browser tests, so several machines can run them at
# once (CI-01). The shares come from the built tests' own list: every method
# is in exactly one of them, a new one included, and each class is spread over
# all of them, since the tests of one class run one after another.
#
# Usage, after make build: scripts/build/test-browser.sh SHARE/SHARES [--list]
#   e.g. scripts/build/test-browser.sh 1/3; --list prints the share instead.
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")/../.."

[[ "${1:-}" =~ ^([1-9][0-9]?)/([1-9][0-9]?)$ ]] && [ "${BASH_REMATCH[1]}" -le "${BASH_REMATCH[2]}" ] ||
  { echo "usage: test-browser.sh SHARE/SHARES [--list], such as 1/3" >&2; exit 2; }
share=${BASH_REMATCH[1]} shares=${BASH_REMATCH[2]}

tests=tests/BreakingB.Web.Tests/bin/Debug/net10.0/BreakingB.Web.Tests.dll
[ -f "$tests" ] || { echo "test-browser: $tests is not built: run make build." >&2; exit 1; }

all=$(dotnet "$tests" -list methods | grep -E '^BreakingB\.[A-Za-z0-9_.+]+$' | LC_ALL=C sort -u)
mapfile -t mine < <(awk -v share="$share" -v shares="$shares" 'NR % shares == share % shares' <<<"$all")
[ "${#mine[@]}" -gt 0 ] || { echo "test-browser: share $share of $shares holds no test." >&2; exit 1; }

if [ "${2:-}" = --list ]; then
  printf '%s\n' "${mine[@]}"
  exit 0
fi

echo "Browser tests, share $share of $shares: ${#mine[@]} of $(wc -l <<<"$all") test methods"
filters=()
for method in "${mine[@]}"; do filters+=(-method "$method"); done
exec scripts/dev/with-test-db.sh dotnet "$tests" "${filters[@]}"
