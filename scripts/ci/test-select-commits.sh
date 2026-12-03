#!/usr/bin/env bash
# =====================================================================
# Tests for scripts/ci/select-commits.sh in scratch repositories.
#
# A developer repository pushes to a bare "origin"; each check then
# clones origin with the full history, as actions/checkout with
# fetch-depth: 0 does, and compares the selected commits with the
# expected list. Cases (Spec 1 D4): the first push to the default branch,
# a later push with a valid base, a new branch, a force push whose base
# is missing, a pull request, and a deleted branch.
#
# Usage: scripts/ci/test-select-commits.sh
# Everything is written under one temporary directory, removed on exit.
# =====================================================================
set -euo pipefail

src="$(cd -- "$(dirname -- "$0")/../.." && pwd)"
select="$src/scripts/ci/select-commits.sh"

export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
export GIT_AUTHOR_NAME="Test" GIT_AUTHOR_EMAIL="test@example.com"
export GIT_COMMITTER_NAME="Test" GIT_COMMITTER_EMAIL="test@example.com"

top="$(mktemp -d)"
trap 'rm -rf -- "${top:?}"' EXIT
zeros="0000000000000000000000000000000000000000"
failures=0

git init -q --bare -b main "$top/origin.git"
git init -q -b main "$top/dev"
dev() { git -C "$top/dev" "$@"; }
dev remote add origin "$top/origin.git"
# commit <name>: commit a new file <name>.md and print the commit SHA.
commit() { echo "$1" >"$top/dev/$1.md"; dev add "$1.md"; dev commit -q -m "docs: note $1"; dev rev-parse HEAD; }

# fresh_clone: a new CI checkout with the full history; --no-local
# transfers only reachable objects, as a fetch from GitHub does.
fresh_clone() { rm -rf -- "${top:?}/ci"; git clone -q --no-local "$top/origin.git" "$top/ci"; }

# check <name> <expected commits, oldest first> -- <select-commits args>
check() {
  local name="$1" expected="$2" got
  shift 3
  if got="$(cd "$top/ci" && "$select" "$@" | tr '\n' ' ' | sed 's/ $//')" && [ "$got" = "$expected" ]; then
    echo "PASS $name"
  else
    echo "FAIL $name"
    echo "  expected: $expected"
    echo "  got:      $got"
    failures=$((failures + 1))
  fi
}

# 1. First push to the default branch: every commit, the root included.
a1="$(commit a1)"; a2="$(commit a2)"; a3="$(commit a3)"
dev push -q origin main
fresh_clone
check "first push to the default branch" "$a1 $a2 $a3" -- push "$zeros" "$a3" refs/heads/main main

# 2. A later push with a valid base, including a merge commit.
dev checkout -q -b topic
t1="$(commit t1)"
dev checkout -q main
b1="$(commit b1)"
dev merge -q --no-ff -m "Merge branch 'topic'" topic
m1="$(dev rev-parse HEAD)"
dev push -q origin main
fresh_clone
expected="$(cd "$top/ci" && git rev-list --reverse "$a3..$m1" | tr '\n' ' ' | sed 's/ $//')"
check "later push with a valid base" "$expected" -- push "$a3" "$m1" refs/heads/main main
case " $expected " in *" $t1 "*) ;; *) echo "FAIL setup: the merged branch commit is missing"; failures=$((failures + 1)) ;; esac
case " $expected " in *" $b1 "*) ;; *) echo "FAIL setup: the main commit is missing"; failures=$((failures + 1)) ;; esac

# 3. A new branch: only the commits not on the default branch.
dev checkout -q -b feature
f1="$(commit f1)"; f2="$(commit f2)"
dev push -q origin feature
fresh_clone
check "new branch" "$f1 $f2" -- push "$zeros" "$f2" refs/heads/feature main

# 4. A force push whose old tip is not in the clone.
dev reset -q --hard "$f1"
f3="$(commit f3)"
dev push -q --force origin feature
fresh_clone
if (cd "$top/ci" && git cat-file -e "$f2^{commit}" 2>/dev/null); then
  echo "FAIL setup: the old tip is still in the clone"
  failures=$((failures + 1))
fi
check "force push with a missing base" "$f1 $f3" -- push "$f2" "$f3" refs/heads/feature main
check "force push to the default branch with a missing base" \
  "$(cd "$top/ci" && git rev-list --reverse "$f3" | tr '\n' ' ' | sed 's/ $//')" \
  -- push "$f2" "$f3" refs/heads/main main

# 5. A pull request after the base branch moved on.
dev checkout -q main
c1="$(commit c1)"
dev push -q origin main
fresh_clone
check "pull request" "$f1 $f3" -- pull_request "$c1" "$f3"

# 6. A deleted branch: nothing.
check "deleted branch" "" -- push "$f3" "$zeros" refs/heads/feature main

if [ "$failures" -ne 0 ]; then
  echo "$failures commit-selection case(s) failed."
  exit 1
fi
echo "All commit-selection cases passed."
