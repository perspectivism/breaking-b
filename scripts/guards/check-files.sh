#!/usr/bin/env bash
# =====================================================================
# Breaking B guard: forbidden files and raw CMS / licensed data files.
#
# The single forbidden-path inventory for the pre-commit hook and CI.
# Every pattern in the secrets and licensed-data groups of .gitignore is
# covered here, with the same documented exceptions (.env.example,
# deploy.env.example); scripts/guards/test-guards.sh force-adds a file
# for each of those .gitignore patterns and expects it to be blocked.
#
# Usage:
#   check-files.sh --staged            files added, copied, modified,
#                                      renamed or changed in type in the
#                                      index (pre-commit)
#   check-files.sh --commit <sha>...   files each commit adds or changes,
#                                      against its first parent (CI)
#
# Changes are listed with diff plumbing (diff-index, diff-tree), which
# no diff driver or attribute can change. Findings print the path and
# category only. Exit 1 when blocked,
# 2 on a usage error. Portable: bash 4.4+ and git.
# =====================================================================
set -euo pipefail

red() { printf '\033[31m%s\033[0m\n' "$*" >&2; }
usage() { echo "Usage: $0 --staged | --commit <sha>..." >&2; exit 2; }

# ---------------------------------------------------------------------
# 1. Forbidden file names (secrets, keys, kubeconfigs, local deploy
#    configuration, spec working logs)
# ---------------------------------------------------------------------
forbidden_re='(^|/)\.env($|\.)|(^|/)ai-setup\.env$|(^|/)deploy\.env$|^specs/(.*/)?progress\.md$'
forbidden_re+='|\.(azureProfile|cer|crt|jks|key|keystore|kubeconfig|p12|pem|pfx|publishsettings|secret|secrets|snk)$'
forbidden_re+='|(^|/)id_(rsa|ecdsa|ed25519)|(^|/)\.kube/|(^|/)\.azure/|(^|/)secrets/'
forbidden_re+='|(^|/)\.(netrc|npmrc|pypirc)$|(^|/)token[^/]*\.txt$|-secrets?\.yaml$'
forbidden_re+='|credentials[^/]*\.json$|service-account[^/]*\.json$|deployment-outputs[^/]*\.json$'
forbidden_re+='|\.local\.bicepparam$|\.parameters\.local\.json$|^deploy/bicep/main\.parameters\.json$|appsettings\.[^/]*[Ll]ocal\.json$'
allowed_re='(^|/)\.env\.example$|(^|/)deploy\.env\.example$'
# A file named like a kubeconfig is blocked, except Markdown docs about one.
kube_name_re='(^|/)kubeconfig'
kube_doc_re='^docs/(.*/)?[^/]+\.md$'
# A gitleaks ignore file exempts findings outside review of
# .gitleaks.toml; the pre-commit hook never reads one (ADR 0001).
exempt_re='(^|/)\.gitleaksignore$'

# ---------------------------------------------------------------------
# 2. Raw CMS files and raw-data folders (may contain CPT content)
#
# The folder patterns apply to every file. The CMS file-name patterns
# apply to every file except Markdown docs and ingestion mapping files
# (*.mapping.json), which describe a layout; their content is still
# scanned by check-cpt.sh.
# ---------------------------------------------------------------------
cms_dir_re='(^|/)data/(raw|cms|licensed)/|(^|/)licensed-data/|(^|/)cpt/|\.cpt\.'
cms_name_re='PPRRVU|(^|/)RVU[0-9]{2}|ANES[0-9]{4}|[Aa]ddendum[ _-]?[Bb]|(^|/)ADDB|CLFS[0-9]|HCPC[0-9]{4}.*CONTR|_CONTR\.(txt|xlsx?)$'
cms_doc_re='\.md$|\.mapping\.json$'

# check_paths <label> <path>...: prints findings, returns 1 if any.
check_paths() {
  local label="$1" f bad=0
  shift
  for f in "$@"; do
    if [[ "$f" == *$'\n'* ]]; then
      red "BLOCKED (file name contains a newline)${label}"
      bad=1
    elif [[ "$f" =~ $forbidden_re ]] && ! [[ "$f" =~ $allowed_re ]]; then
      red "BLOCKED (forbidden file)${label}: $f"
      bad=1
    elif [[ "$f" =~ $kube_name_re ]] && ! [[ "$f" =~ $kube_doc_re ]]; then
      red "BLOCKED (forbidden file)${label}: $f"
      bad=1
    elif [[ "$f" =~ $exempt_re ]]; then
      red "BLOCKED (scanner exemption file; use .gitleaks.toml)${label}: $f"
      bad=1
    elif [[ "$f" =~ $cms_dir_re ]] || { [[ "$f" =~ $cms_name_re ]] && ! [[ "$f" =~ $cms_doc_re ]]; }; then
      red "BLOCKED (raw CMS / licensed data file)${label}: $f"
      bad=1
    fi
  done
  return "$bad"
}

# changed_paths <base> [<commit>]: sets files to the paths added,
# copied, modified or changed in type (renames count as additions), in
# the index against <base> or in <commit> against <base>. Returns 1 if
# git fails, so a listing that cannot run blocks.
changed_paths() {
  local list
  files=()
  list="$(mktemp)" || return 1
  if [ "$#" -eq 2 ]; then
    git diff-tree -r -z --name-only --no-renames --diff-filter=ACMRT "$1" "$2" >"$list" || { rm -f -- "$list"; return 1; }
  else
    git diff-index --cached -z --name-only --no-renames --diff-filter=ACMRT "$1" >"$list" || { rm -f -- "$list"; return 1; }
  fi
  mapfile -d '' files <"$list"
  rm -f -- "$list"
}

empty_tree="$(git hash-object -t tree /dev/null)"

case "${1:-}" in
  --staged)
    [ "$#" -eq 1 ] || usage
    base="$(git rev-parse -q --verify 'HEAD^{tree}' || printf '%s' "$empty_tree")"
    changed_paths "$base" || { red "BLOCKED: the staged files could not be listed."; exit 1; }
    check_paths "" "${files[@]+"${files[@]}"}"
    ;;
  --commit)
    shift
    [ "$#" -ge 1 ] || usage
    failed=0
    for sha in "$@"; do
      sha="$(git rev-parse --verify -q "$sha^{commit}")" || { red "Not a commit: $sha"; exit 2; }
      base="$(git rev-parse -q --verify "$sha^1" || printf '%s' "$empty_tree")"
      if ! changed_paths "$base" "$sha"; then
        red "BLOCKED: the files of commit ${sha:0:12} could not be listed."
        failed=1
        continue
      fi
      check_paths " [commit ${sha:0:12}]" "${files[@]+"${files[@]}"}" || failed=1
    done
    exit "$failed"
    ;;
  *) usage ;;
esac
