#!/usr/bin/env bash
# =====================================================================
# Download the licensed tier's files into data/licensed/ (TST-04).
#
# Usage: scripts/dev/fetch-licensed.sh --terms-accepted
#        scripts/dev/fetch-licensed.sh --check
#
# Reads scripts/dev/licensed-files.tsv (path, address, SHA-256) and
# downloads each file that is missing, keeping it only if its SHA-256
# matches; a file already there is checked the same way. --check
# downloads nothing and reports what is missing or different. Exits 1
# if any file is missing or differs, naming it; never prints contents.
#
# These files hold Current Procedural Terminology (CPT) content under
# the American Medical Association's license, which CMS and First Coast
# show for them. --terms-accepted states that you have accepted those
# terms; see docs/specification/dataset-inventory.md#licensed-artifacts.
# data/licensed/ is ignored by git: nothing downloaded is committed.
# =====================================================================
set -euo pipefail
# shellcheck source=scripts/lib/common.sh
source "$(dirname "${BASH_SOURCE[0]}")/../lib/common.sh"
bad() { printf '%s%s%s %s\n' "$BB_BAD" "$1" "$BB_OFF" "$2" >&2; }

usage() {
  if [ -n "${BB_USAGE:-}" ]; then printf '%s\n' "$BB_USAGE" >&2; else sed -n '/^# Usage:/,/^# Reads/p' "$0" | sed '$d' | sed 's/^# \{0,1\}//' >&2; fi
  exit 2
}

mode=""
case "${1:-}" in
  --terms-accepted) mode=fetch ;;
  --check) mode=check ;;
  *) usage ;;
esac
[ "$#" -eq 1 ] || usage

root="$(cd "$(dirname "$0")/../.." && pwd)"
manifest="$root/scripts/dev/licensed-files.tsv"
folder="$root/data/licensed"
agent="BreakingB/0.0 (+https://github.com/perspectivism/breaking-b)"

git -C "$root" check-ignore -q "data/licensed/x" || { echo "fetch-licensed: data/licensed/ is not ignored by git; stopping." >&2; exit 1; }
mkdir -p "$folder"

sha() { sha256sum "$1" | cut -c1-64; }

ok=0
failed=0
while IFS=$'\t' read -r path address expected; do
  case "$path" in '' | '#'*) continue ;; esac
  target="$folder/$path"
  if [ -f "$target" ]; then
    if [ "$(sha "$target")" = "$expected" ]; then
      ok=$((ok + 1))
      continue
    fi
    bad "differs:" "$path (not the file the tests expect; move it away to download the expected one)"
    failed=$((failed + 1))
    continue
  fi

  if [ "$mode" = check ]; then
    bad "missing:" "$path"
    failed=$((failed + 1))
    continue
  fi

  mkdir -p "$(dirname "$target")"
  part="$(mktemp "$target.part.XXXXXX")"
  if ! curl --fail --silent --show-error --location --max-time 900 --user-agent "$agent" --output "$part" "$address"; then
    rm -f "$part"
    bad "failed:" "$path from $address"
    failed=$((failed + 1))
    continue
  fi

  if [ "$(sha "$part")" != "$expected" ]; then
    rm -f "$part"
    bad "changed:" "$path at $address is no longer the file the tests expect; review the new one and update the manifest"
    failed=$((failed + 1))
    continue
  fi

  mv "$part" "$target"
  if [ -t 1 ]; then echo "${BB_GOOD}downloaded:$BB_OFF $path"; else echo "downloaded: $path"; fi
  ok=$((ok + 1))
done <"$manifest"

if [ -t 1 ] && [ "$failed" -eq 0 ]; then printf '%s%s%s ' "$BB_GOOD" "$BB_TICK" "$BB_OFF"; fi
echo "fetch-licensed: $ok in place, $failed missing or different."
[ "$failed" -eq 0 ]
