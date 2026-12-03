#!/usr/bin/env bash
# =====================================================================
# List the commits a push or pull request introduces, oldest first, one
# full SHA per line, for the per-commit guard checks in CI
# (.github/workflows/guards.yml, scripts/ci/scan-commits.sh).
#
# Usage:
#   select-commits.sh pull_request <base-sha> <head-sha>
#   select-commits.sh push <before-sha> <after-sha> <ref> <default-branch>
#
# - Pull request: every commit reachable from the head and not from the
#   base (git rev-list base..head).
# - Push with a base that exists in the clone: before..after.
# - Push whose base is all zeros or missing (a new branch, or a force
#   push whose old tip was not fetched): every commit not reachable from
#   the default branch (refs/remotes/origin/<default-branch>). A push to
#   the default branch itself scans every commit reachable from the
#   pushed tip, because the fetched default branch already points at
#   that tip and would exclude everything. If the default branch is not
#   in the clone, every commit reachable from the tip is listed (more,
#   never less).
# - A deleted ref (after is all zeros) lists nothing.
#
# Root commits and merges are listed like any other commit; the checks
# compare each one with its first parent, or the empty tree for a root.
# Needs the full history (actions/checkout with fetch-depth: 0).
# Exit 1 on an error, 2 on a usage error.
# =====================================================================
set -euo pipefail

usage() { sed -n '/^# Usage:/,/^#   select-commits.sh push/p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
die() { echo "select-commits: $*" >&2; exit 1; }

zero_re='^0+$'
sha_re='^[0-9a-f]{40}([0-9a-f]{24})?$'

commit_exists() { git cat-file -e "$1^{commit}" 2>/dev/null; }

[ "$#" -ge 1 ] || usage
case "$1" in
  pull_request)
    [ "$#" -eq 3 ] || usage
    base="$2" head="$3"
    [[ "$base" =~ $sha_re ]] && [[ "$head" =~ $sha_re ]] || die "base and head must be full commit SHAs"
    commit_exists "$base" || die "the base commit is not in the clone (fetch-depth: 0 is required)"
    commit_exists "$head" || die "the head commit is not in the clone"
    git rev-list --reverse "$base..$head"
    ;;
  push)
    [ "$#" -eq 5 ] || usage
    before="$2" after="$3" ref="$4" default_branch="$5"
    [ -n "$default_branch" ] || die "the default branch name is empty"
    if [[ "$after" =~ $zero_re ]]; then
      exit 0
    fi
    [[ "$after" =~ $sha_re ]] || die "after must be a full commit SHA"
    commit_exists "$after" || die "the pushed commit is not in the clone"
    if [[ "$before" =~ $sha_re ]] && ! [[ "$before" =~ $zero_re ]] && commit_exists "$before"; then
      git rev-list --reverse "$before..$after"
    elif [ "$ref" = "refs/heads/$default_branch" ]; then
      git rev-list --reverse "$after"
    else
      default_ref="refs/remotes/origin/$default_branch"
      if git rev-parse -q --verify "$default_ref^{commit}" >/dev/null; then
        git rev-list --reverse "$after" --not "$default_ref"
      else
        echo "select-commits: $default_ref is not in the clone; listing every commit reachable from the tip." >&2
        git rev-list --reverse "$after"
      fi
    fi
    ;;
  *) usage ;;
esac
