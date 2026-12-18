#!/usr/bin/env bash
# The release before a commit or a tag, as X.Y.Z, or nothing when there is
# none (Spec 2 K8S-03, DB-05, CI-10). CI's host test upgrades from it and
# rolls back to it; the release workflow requires that path to have passed
# whenever there is one.
#
# Usage: scripts/build/previous-release.sh --merged COMMIT
#          the newest vX.Y.Z tag in COMMIT's history, other than a tag on
#          COMMIT itself (a release commit is tagged as CI starts on it)
#        scripts/build/previous-release.sh --before TAG < TAGS
#          the newest vX.Y.Z among the tag names on standard input that is
#          older than TAG
# Exit 2 on a usage error.
set -euo pipefail

usage() { sed -n '/^# Usage:/,/^# Exit/p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
# versions: the X.Y.Z of each vX.Y.Z line, oldest first.
versions() { { grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' || true; } | sed 's/^v//' | sort -u -t. -k1,1n -k2,2n -k3,3n; }

case "${1:-}" in
  --merged)
    commit=$(git rev-parse --verify --quiet "${2:-}^{commit}") || usage
    git tag --merged "$commit" --list 'v*' | while read -r tag; do
      [ "$(git rev-parse "$tag^{commit}")" = "$commit" ] || echo "$tag"
    done | versions | tail -n 1
    ;;
  --before)
    [[ ${2:-} =~ ^v([0-9]+\.[0-9]+\.[0-9]+)$ ]] || usage
    target=${BASH_REMATCH[1]}
    { cat; echo "v$target"; } | versions | awk -v t="$target" '$0 == t { if (previous != "") print previous; exit } { previous = $0 }'
    ;;
  *) usage ;;
esac
