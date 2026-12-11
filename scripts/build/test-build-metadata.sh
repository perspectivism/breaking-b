#!/usr/bin/env bash
# Tests the image side of the build metadata (Spec 2 LIC-07): from a build
# context to the build-metadata.json the image build writes. Builds from a
# working tree with no tags, an untracked file, an uncommitted change or an
# ignored file are local builds; a build from "git archive" of a commit, given
# that commit, names it; an extracted archive built without it (GitHub's
# source archives, perhaps edited) is a local build; a revision that is not
# the snapshot's commit stops the build.
# Uses throwaway git repositories holding this repository's .gitattributes
# and src/build-metadata.txt. BuildInfoTests cover the application side;
# the host test (scripts/dev/host-test.sh) builds real images.
set -euo pipefail

root="$(cd "$(dirname "$0")/../.." && pwd)"
parser="$root/scripts/build/build-metadata.sh"
work="$(mktemp -d "${TMPDIR:-/tmp}/bb-build-metadata.XXXXXX")"
trap 'rm -rf -- "$work"' EXIT
failed=0 total=0

check() { # NAME EXPECTED ACTUAL
  total=$((total + 1))
  if [ "$2" = "$3" ]; then echo "ok   $1"; else echo "FAIL $1: expected $2, got $3"; failed=$((failed + 1)); fi
}
field() { jq -r ".$1 // \"null\"" <<<"$2"; }

repo="$work/repo"
mkdir -p "$repo/src"
cp "$root/.gitattributes" "$repo/"
cp "$root/src/build-metadata.txt" "$repo/src/"
printf 'ignored.txt\n' >"$repo/.gitignore"
printf 'tracked\n' >"$repo/src/app.txt"
git -C "$repo" init -q
git -C "$repo" -c user.name=test -c user.email=test@example.com add -A
git -C "$repo" -c user.name=test -c user.email=test@example.com commit -qm "test: snapshot"
head="$(git -C "$repo" rev-parse HEAD)"
link=https://example.com/breaking-b

# A working-tree context: what "docker build ." sends, every file included.
tree_json() { sh "$parser" "$repo/src/build-metadata.txt" "" "$link"; }

out="$(tree_json)"
check "working tree, no tags: local build" null "$(field commit "$out")"
check "working tree, no tags: no link" null "$(field repository "$out")"

printf 'new\n' >"$repo/src/untracked.txt"
check "working tree with an untracked file: local build" null "$(field commit "$(tree_json)")"
rm "$repo/src/untracked.txt"

printf 'changed\n' >"$repo/src/app.txt"
check "working tree with an uncommitted change: local build" null "$(field commit "$(tree_json)")"
git -C "$repo" checkout -q -- src/app.txt

printf 'ignored\n' >"$repo/ignored.txt"
check "working tree with an ignored file in the context: local build" null "$(field commit "$(tree_json)")"

rc=0; sh "$parser" "$repo/src/build-metadata.txt" "$head" "$link" >/dev/null 2>&1 || rc=$?
check "working tree claiming the commit: build stops" 1 "$rc"

snapshot="$work/snapshot"
mkdir "$snapshot"
git -C "$repo" archive --format=tar HEAD | tar -x -C "$snapshot"
out="$(sh "$parser" "$snapshot/src/build-metadata.txt" "$head" "$link")"
check "exported snapshot: names its commit" "$head" "$(field commit "$out")"
check "exported snapshot: links the repository" "$link" "$(field repository "$out")"
check "exported snapshot: leaves out ignored files" absent "$([ -e "$snapshot/ignored.txt" ] && echo present || echo absent)"

out="$(sh "$parser" "$snapshot/src/build-metadata.txt" "$head" "")"
check "exported snapshot without a repository: commit, no link" "$head null" "$(field commit "$out") $(field repository "$out")"

printf 'edited\n' >>"$snapshot/src/app.txt"
out="$(sh "$parser" "$snapshot/src/build-metadata.txt" "" "$link")"
check "an extracted archive built without the revision (perhaps edited): local build, no link" "null null" "$(field commit "$out") $(field repository "$out")"

out="$(sh "$parser" "$snapshot/src/build-metadata.txt" "" 'http://example.com/x"y')"
check "a repository that is not https is dropped" null "$(field repository "$out")"

other="$(printf '%040d' 0)"
rc=0; sh "$parser" "$snapshot/src/build-metadata.txt" "$other" "$link" >/dev/null 2>&1 || rc=$?
check "snapshot with another revision: build stops" 1 "$rc"

rc=0; sh "$parser" >/dev/null 2>&1 || rc=$?
check "no arguments: usage error" 2 "$rc"

echo "build metadata: $((total - failed))/$total passed"
[ "$failed" -eq 0 ]
