#!/usr/bin/env bash
# =====================================================================
# Run the per-commit guard checks on the given commits (CI; locally the
# same way). Each commit is checked against its first parent, or the
# empty tree for a root commit, so material added in one commit and
# removed in a later one is still found.
#
# Usage: scripts/ci/scan-commits.sh <sha>...
#        (for example the output of scripts/ci/select-commits.sh;
#        no commits means nothing to scan)
#
# Runs, for every commit:
#   - scripts/guards/check-files.sh --commit
#   - scripts/guards/check-cpt.sh --commit (review-report entries print
#     the path, line and category only)
#   - scripts/guards/check-personal.sh --commit (content only)
#   - scripts/guards/check-commit-msg.sh --commit (Conventional Commits;
#     CI has no attribution opt-in)
#   - gitleaks over an export of the files the commit adds or changes,
#     with that commit's .gitleaks.toml (the default rules if it has
#     none), no .gitleaksignore and inline allow comments ignored, as the
#     pre-commit hook does (ADR 0001). gitleaks must be the version pinned
#     in .githooks/pre-commit (scripts/dev/install-gitleaks.sh).
#
# Every check runs; the script exits 1 if any of them blocks or fails,
# 2 on a usage error.
# =====================================================================
set -uo pipefail

red() { printf '\033[31m%s\033[0m\n' "$*" >&2; }

repo_root="$(git rev-parse --show-toplevel)" || exit 1
cd -- "$repo_root" || exit 1

if [ "$#" -eq 0 ]; then
  echo "No commits to scan."
  exit 0
fi
for sha in "$@"; do
  if ! [[ "$sha" =~ ^[0-9a-f]{40}([0-9a-f]{24})?$ ]] || ! git cat-file -e "$sha^{commit}" 2>/dev/null; then
    echo "scan-commits: not a full commit SHA in this clone: $sha" >&2
    exit 2
  fi
done
echo "Scanning $# commit(s)."

failed=0
for check in check-files.sh check-cpt.sh check-personal.sh check-commit-msg.sh; do
  if ! bash "scripts/guards/$check" --commit "$@"; then
    red "BLOCKED by scripts/guards/$check"
    failed=1
  fi
done

# ---------------------------------------------------------------------
# Secret scan
# ---------------------------------------------------------------------
pin="$(sed -n 's/^GITLEAKS_VERSION="\(.*\)"$/\1/p' .githooks/pre-commit)"
native="$(gitleaks version 2>/dev/null | head -n 1 || true)"
if [ -z "$pin" ]; then
  red "BLOCKED: no GITLEAKS_VERSION in .githooks/pre-commit."
  exit 1
fi
if [ "${native#v}" != "$pin" ]; then
  red "BLOCKED: gitleaks must be the pinned $pin (scripts/dev/install-gitleaks.sh)."
  exit 1
fi

unset GITLEAKS_CONFIG GITLEAKS_CONFIG_TOML
tmp="$(mktemp -d)" || { red "BLOCKED: no temporary directory."; exit 1; }
trap 'rm -rf -- "${tmp:?}"' EXIT
mkdir -p "$tmp/noignore" || exit 1
empty_tree="$(git hash-object -t tree /dev/null)" || exit 1

scanned=0
for sha in "$@"; do
  parent="$(git rev-parse -q --verify "$sha^1" || echo "$empty_tree")"
  list="$tmp/list" scan="$tmp/scan/$sha" cfg="$tmp/cfg/$sha.toml"
  if ! git diff-tree -r -z --raw --no-abbrev --no-renames --diff-filter=ACMRT "$parent" "$sha" >"$list"; then
    red "BLOCKED [commit ${sha:0:12}]: the changed files could not be listed."
    failed=1
    continue
  fi
  [ -s "$list" ] || continue
  ok=1
  mkdir -p "$scan" "$tmp/cfg" || ok=0
  while [ "$ok" -eq 1 ] && IFS= read -r -d '' meta && IFS= read -r -d '' path; do
    read -r _ mode _ blob _ <<<"${meta#:}"
    [ "$mode" = 160000 ] && continue
    case "/$path" in */.gitleaksignore) continue ;; esac
    if ! mkdir -p -- "$scan/$(dirname -- "$path")" || ! git cat-file blob "$blob" >"$scan/$path"; then
      ok=0
    fi
  done <"$list"
  if git cat-file -e "$sha:.gitleaks.toml" 2>/dev/null; then
    git cat-file blob "$sha:.gitleaks.toml" >"$cfg" || ok=0
  else
    printf '[extend]\nuseDefault = true\n' >"$cfg" || ok=0
  fi
  if [ "$ok" -ne 1 ]; then
    red "BLOCKED [commit ${sha:0:12}]: the files could not be exported for the secret scan."
    failed=1
  elif ! gitleaks dir "$scan" --config "$cfg" --gitleaks-ignore-path "$tmp/noignore" \
      --ignore-gitleaks-allow --redact --no-banner; then
    red "BLOCKED [commit ${sha:0:12}]: gitleaks found a possible secret."
    failed=1
  fi
  rm -rf -- "${scan:?}"
  scanned=$((scanned + 1))
done
echo "Secret scan: gitleaks $pin (native), $scanned commit(s) with changed files."

if [ "$failed" -ne 0 ]; then
  red "Guard checks failed."
  exit 1
fi
echo "Guard checks passed."
