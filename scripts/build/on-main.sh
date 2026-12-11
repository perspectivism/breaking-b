#!/usr/bin/env bash
# Stops publishing unless a release's commit is on main (Spec 2 CI-04,
# SEC-13). Publishing signs with the identity Flux trusts, release.yml at
# main, and a release's deploy.sh points Flux at main and that commit, so a
# tag on another branch must never be published.
#
# Usage: scripts/build/on-main.sh COMMIT
# Needs gh with GH_TOKEN and GITHUB_REPOSITORY (set on a runner).
# Exit 0 when main contains the commit, 1 otherwise or on an API error, 2 on
# a usage error.
set -euo pipefail

commit="${1:-}"
[[ $commit =~ ^[0-9a-f]{40}$ && -n ${GITHUB_REPOSITORY:-} ]] ||
  { echo "usage: on-main.sh COMMIT, with GITHUB_REPOSITORY set" >&2; exit 2; }
# main by its SHA: the bare name would also match a tag called main.
main=$(gh api "repos/$GITHUB_REPOSITORY/git/ref/heads/main" --jq .object.sha) ||
  { echo "on-main: cannot read the branch main." >&2; exit 1; }
[[ $main =~ ^[0-9a-f]{40}$ ]] || { echo "on-main: the branch main has no commit." >&2; exit 1; }
# Comparing the commit with main: "ahead" or "identical" means main has it.
status=$(gh api "repos/$GITHUB_REPOSITORY/compare/$commit...$main" --jq .status) ||
  { echo "on-main: cannot compare $commit with main." >&2; exit 1; }
case "$status" in
  ahead | identical) echo "on-main: main contains $commit" ;;
  *) echo "on-main: $commit is not on main ($status); nothing is published." >&2; exit 1 ;;
esac
