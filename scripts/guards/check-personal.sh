#!/usr/bin/env bash
# =====================================================================
# Breaking B guard: personal information and commit identity.
#
# Usage:
#   check-personal.sh --staged            identity, then every added line
#                                         of every staged text file
#                                         (pre-commit)
#   check-personal.sh --commit <sha>...   content only: every line each
#                                         commit adds against its first
#                                         parent (CI)
#
# 1. Commit identity (--staged only). The opt-in is read from
#    .git/config only (--local), so -c, GIT_CONFIG_* and --config-env
#    cannot switch it off for one commit. Unset or false: contributor
#    mode (warning only). Any other read result blocks, so a protected
#    clone never silently drops into contributor mode. Strict mode checks
#    the effective identity (git var), so --author, GIT_AUTHOR_EMAIL and
#    GIT_COMMITTER_EMAIL are covered. Addresses are never printed.
# 2. Content: home-directory paths, personal email addresses, the local
#    username and hostname (--staged only: a heuristic for the committing
#    machine; CI cannot know other contributors' names), Azure
#    subscription and tenant IDs, public IPv4 and IPv6 addresses.
#
# Exceptions apply to the individual token, never to the whole line
# (use sparingly; the review agent audits them), with no whole-line
# marker and no file-wide exemption:
#   - an exact email address or GUID listed in .personal-info-allow
#     (lines starting with "email:" or "guid:"), read from the index in
#     --staged mode and from the commit in --commit mode. Use "guid:"
#     only for public constants such as Azure built-in role definition
#     IDs, with a comment naming each. A "path:" line is ignored.
# Placeholders such as /home/<you>/ or C:\Users\<you>\ never match.
# Files are listed and diffed with diff plumbing (diff-index, diff-tree,
# with --text and no external diff or text conversion), so no diff
# driver or attribute changes what is scanned. A file whose first 8000
# bytes hold a NUL byte is binary (judged from the content alone) and
# is skipped; docs/open-items.md records that gap.
# Findings print the path, line and category only, never the value.
# Exit 1 when blocked, 2 on a usage error.
# Portable: bash 4.4+, git, and any POSIX awk (mawk, gawk, busybox).
# =====================================================================
set -euo pipefail

red()  { printf '\033[31m%s\033[0m\n' "$*" >&2; }
info() { printf '%s\n' "$*" >&2; }
usage() { echo "Usage: $0 --staged | --commit <sha>..." >&2; exit 2; }

noreply_re='^([0-9]+\+)?[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?@users\.noreply\.github\.com$'
ident_email() { git var "$1" 2>/dev/null | sed -E 's/^.*<([^>]*)>.*$/\1/'; }

# check_identity: sets author_email; returns 1 if strict mode blocks.
check_identity() {
  local optin optin_rc=0 strict role email not_noreply="" roles
  optin="$(git config --local --type=bool --get breakingb.requireNoreplyEmail 2>/dev/null)" || optin_rc=$?
  case "$optin_rc" in
    0) strict="$optin" ;;
    1) strict=false ;;
    *)
      red "BLOCKED: breakingb.requireNoreplyEmail in .git/config is not a valid boolean or could not be read."
      info "Fix it:  git config --local breakingb.requireNoreplyEmail true"
      return 1
      ;;
  esac
  author_email="$(ident_email GIT_AUTHOR_IDENT || true)"
  local committer_email
  committer_email="$(ident_email GIT_COMMITTER_IDENT || true)"
  for role in author committer; do
    if [ "$role" = author ]; then email="$author_email"; else email="$committer_email"; fi
    if ! [[ "$email" =~ $noreply_re ]]; then not_noreply="$not_noreply $role"; fi
  done
  [ -z "$not_noreply" ] && return 0
  if [ "$strict" = true ]; then
    for role in $not_noreply; do
      red "BLOCKED: the git $role email is not a GitHub no-reply address (this clone requires one)."
    done
    info "Set it for this clone:  git config --local user.email \"<id>+<username>@users.noreply.github.com\""
    info "Find yours in GitHub: Settings > Emails. Do not override it with --author or GIT_*_EMAIL."
    return 1
  fi
  roles="${not_noreply# }"
  info "Note: the git ${roles/ / and } email is not a GitHub no-reply address; it is public once this commit is pushed."
  return 0
}

# Local username and hostname (staged mode only). Generic names are
# skipped, and a username equal to the public GitHub handle (from a valid
# no-reply author address <id>+<handle>@users.noreply.github.com) is
# already public.
local_names() {
  local gh_handle=""
  local_user="${USER:-$(id -un 2>/dev/null || true)}"
  local_host="$(hostname -s 2>/dev/null || hostname 2>/dev/null || true)"
  case "$(printf '%s' "$local_user" | tr '[:upper:]' '[:lower:]')" in
    ""|root|vscode|node|codespace|codespaces|runner|user|ubuntu|dev|developer) local_user="" ;;
  esac
  case "$(printf '%s' "$local_host" | tr '[:upper:]' '[:lower:]')" in
    ""|localhost|codespaces-*|*-codespace|buildkitsandbox) local_host="" ;;
  esac
  # Container IDs as hostnames (12+ hex chars) are not personal.
  if [[ "$local_host" =~ ^[0-9a-f]{12,}$ ]]; then local_host=""; fi
  if [[ "${author_email:-}" =~ $noreply_re ]]; then
    gh_handle="${author_email%@users.noreply.github.com}"
    gh_handle="${gh_handle#*+}"
  fi
  if [ -n "$local_user" ] && [ -n "$gh_handle" ] && [ "${local_user,,}" = "${gh_handle,,}" ]; then local_user=""; fi
}

# Stream: a header line "\001FILE\t<path>" followed by the file's -U0
# diff, for each name check_rev collected. Arguments: the base, then the
# commit in --commit mode.
emit_diffs() {
  local f
  local -a cmd=(diff-index --cached)
  [ "$#" -eq 2 ] && cmd=(diff-tree -r)
  for f in "${names[@]}"; do
    printf '\001FILE\t%s\n' "$f"
    git --literal-pathspecs "${cmd[@]}" -p -U0 --text --no-ext-diff --no-textconv \
      --no-color --no-renames "$@" -- "$f" || return 1
  done
}

scan() {
  LOCAL_USER="$local_user" LOCAL_HOST="$local_host" ALLOWED_EMAILS="$allowed_emails" ALLOWED_GUIDS="$allowed_guids" awk '
    function lower(s) { return tolower(s) }
    # True if word w occurs in s as a whole word (not inside a longer word).
    function has_word(s, w,   rest, p, b, a) {
      rest = s
      while ((p = index(rest, w)) > 0) {
        b = (p > 1) ? substr(rest, p - 1, 1) : ""
        a = substr(rest, p + length(w), 1)
        if (b !~ /[a-z0-9_]/ && a !~ /[a-z0-9_]/) return 1
        rest = substr(rest, p + length(w))
      }
      return 0
    }
    function allowed_email(e,   d) {
      e = lower(e)
      if (index("\n" lower(ENVIRON["ALLOWED_EMAILS"]), "\n" e "\n")) return 1
      d = substr(e, index(e, "@") + 1)
      if (d == "example.com" || d == "example.org" || d == "example.net") return 1
      if (d ~ /\.example\.(com|org|net)$/) return 1
      if (d ~ /\.example$/ || d ~ /\.test$/ || d ~ /\.invalid$/ || d == "localhost") return 1
      if (d == "users.noreply.github.com" || d == "noreply.github.com") return 1
      # The documented GitHub SSH account (git@github.com:owner/repo.git).
      if (e == "git@github.com") return 1
      return 0
    }
    function public_ip(ip,   o, n) {
      n = split(ip, o, ".")
      if (n != 4) return 0
      if (o[1] > 255 || o[2] > 255 || o[3] > 255 || o[4] > 255) return 0
      if (o[1] == 10 || o[1] == 127 || o[1] == 0 || o[1] >= 224) return 0
      if (o[1] == 172 && o[2] >= 16 && o[2] <= 31) return 0
      if (o[1] == 192 && o[2] == 168) return 0
      if (o[1] == 169 && o[2] == 254) return 0
      if (o[1] == 100 && o[2] >= 64 && o[2] <= 127) return 0
      if (o[1] == 192 && o[2] == 0 && o[3] == 2) return 0
      if (o[1] == 198 && o[2] == 51 && o[3] == 100) return 0
      if (o[1] == 203 && o[2] == 0 && o[3] == 113) return 0
      if (ip == "168.63.129.16") return 0
      return 1
    }
    # Global unicast IPv6 (2000::/3) outside the documentation ranges
    # 2001:db8::/32 and 3fff::/20.
    function public_ip6(t,   n, g, c) {
      t = lower(t)
      c = gsub(/:/, ":", t)
      if (!(c == 7 || (index(t, "::") && c >= 2))) return 0
      if (t ~ /^2001:0?db8:/ || t ~ /^3fff:/) return 0
      return 1
    }
    BEGIN {
      user = lower(ENVIRON["LOCAL_USER"]); host = lower(ENVIRON["LOCAL_HOST"])
      guid = "[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f]-[0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f]"
      email = "[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\\.[A-Za-z0-9-]+)*\\.[A-Za-z][A-Za-z]+"
      ipv4 = "[0-9][0-9]?[0-9]?\\.[0-9][0-9]?[0-9]?\\.[0-9][0-9]?[0-9]?\\.[0-9][0-9]?[0-9]?"
      ipv6 = "[23][0-9a-fA-F][0-9a-fA-F][0-9a-fA-F]:[0-9a-fA-F:]*[0-9a-fA-F]"
      homeok = "^(vscode|node|codespace|runner|user|ubuntu)$"
    }
    /^\001FILE\t/ { file = substr($0, 7); inhunk = 0; next }
    /^@@ / {
      s = $0; sub(/^@@ -[0-9,]+ \+/, "", s); sub(/[^0-9].*$/, "", s)
      ln = s + 0; inhunk = 1; next
    }
    !inhunk || !/^\+/ { next }
    {
      line = substr($0, 2)
      sub(/\r$/, "", line)
      thisln = ln; ln++
      low = lower(line)
      hit = ""

      # Home-directory paths, token by token. A trailing separator matches
      # anywhere; a bare /home/<name> or /Users/<name> matches when it
      # does not continue a longer path or word (after a space, quote,
      # backtick, bracket, comma or other punctuation).
      rest = line
      while (hit == "" && match(rest, /\/home\/[A-Za-z0-9._-]+/)) {
        name = substr(rest, RSTART + 6, RLENGTH - 6)
        b = (RSTART > 1) ? substr(rest, RSTART - 1, 1) : ""
        a = substr(rest, RSTART + RLENGTH, 1)
        if (lower(name) !~ homeok && (a == "/" || b == "" || b !~ /[A-Za-z0-9._~-]/)) hit = "home directory path"
        rest = substr(rest, RSTART + RLENGTH)
      }
      rest = line
      while (hit == "" && match(rest, /\/Users\/[A-Za-z0-9._-]+/)) {
        b = (RSTART > 1) ? substr(rest, RSTART - 1, 1) : ""
        a = substr(rest, RSTART + RLENGTH, 1)
        if (a == "/" || b == "" || b !~ /[A-Za-z0-9._~-]/) hit = "home directory path"
        rest = substr(rest, RSTART + RLENGTH)
      }
      if (hit == "" && (line ~ /\/Users\/[^\/<>{}$ ]+\// || line ~ /[A-Za-z]:\\+Users\\+[^\\<>{}$% ]+/))
        hit = "home directory path"

      if (hit == "") {
        rest = line
        while (match(rest, email)) {
          e = substr(rest, RSTART, RLENGTH)
          if (!allowed_email(e)) { hit = "email address"; break }
          rest = substr(rest, RSTART + RLENGTH)
        }
      }

      if (hit == "" && user != "" && length(user) >= 3 && has_word(low, user)) hit = "local username"
      if (hit == "" && host != "" && length(host) >= 3 && has_word(low, host)) hit = "local hostname"

      # GUIDs: a subscription or tenant context on the line, or a GUID
      # passed to -s/--subscription/--tenant. The all-zero GUID is skipped
      # as a token, not as a line.
      if (hit == "") {
        rest = low; ctx = (low ~ /(subscription|tenant)/)
        while (match(rest, guid)) {
          g = substr(rest, RSTART, RLENGTH)
          pre = substr(rest, 1, RSTART - 1)
          if (g != "00000000-0000-0000-0000-000000000000" &&
              !index("\n" lower(ENVIRON["ALLOWED_GUIDS"]), "\n" g "\n") &&
              (ctx || pre ~ /(^|[ \t])(-s|--subscription|--tenant)[ \t=]+["\047]?$/)) {
            hit = "Azure subscription or tenant ID"; break
          }
          rest = substr(rest, RSTART + RLENGTH)
        }
      }

      # IPv4, token by token. Only a token directly labeled as a version
      # is skipped: version 1.2.3.4, Version="1.2.3.4", <Version>1.2.3.4,
      # AssemblyVersion("1.2.3.4"), FileVersion: 1.2.3.4, v1.2.3.4.
      if (hit == "") {
        rest = line
        while (match(rest, ipv4)) {
          ip = substr(rest, RSTART, RLENGTH)
          pre = lower(substr(rest, 1, RSTART - 1))
          before = (RSTART > 1) ? substr(rest, RSTART - 1, 1) : ""
          after = substr(rest, RSTART + RLENGTH, 1)
          versioned = (pre ~ /version[ \t"\047=:(>]*$/ || before == "v" || before == "V")
          if (!versioned && before !~ /[0-9.]/ && after !~ /[0-9]/ && !(after == "." && substr(rest, RSTART + RLENGTH + 1, 1) ~ /[0-9]/) && public_ip(ip)) {
            hit = "public IP address"; break
          }
          rest = substr(rest, RSTART + RLENGTH)
        }
      }

      # IPv6 global unicast
      if (hit == "") {
        rest = line
        while (match(rest, ipv6)) {
          t = substr(rest, RSTART, RLENGTH)
          before = (RSTART > 1) ? substr(rest, RSTART - 1, 1) : ""
          after = substr(rest, RSTART + RLENGTH, 1)
          if (before !~ /[0-9A-Za-z:]/ && after !~ /[0-9A-Za-z]/ && public_ip6(t)) { hit = "public IPv6 address"; break }
          rest = substr(rest, RSTART + RLENGTH)
        }
      }

      if (hit != "") printf "%s\t%d\t%s\n", file, thisln, hit
    }
  '
}

# check_rev <label> <allowlist-rev> <base> [<commit>]: scans the added
# lines of the text files added, copied, modified or retyped in the
# index (or in <commit>) against <base>; returns 1 if anything is found
# or the scan cannot run.
check_rev() {
  local label="$1" allow_rev="$2" meta path mode blob dir n=0 line file lineno reason findings
  shift 2
  local -a names=()
  dir="$(mktemp -d "$tmp/rev.XXXXXX")" || { red "BLOCKED: the scan could not run${label}."; return 1; }
  if [ "$#" -eq 2 ]; then
    git diff-tree -r -z --raw --no-abbrev --no-renames --diff-filter=ACMRT "$1" "$2" >"$dir/list"
  else
    git diff-index --cached -z --raw --no-abbrev --no-renames --diff-filter=ACMRT "$1" >"$dir/list"
  fi || { red "BLOCKED: the changed files could not be listed${label}."; return 1; }
  # Raw records: ":<old-mode> <new-mode> <old-id> <new-id> <status>" NUL <path> NUL
  while IFS= read -r -d '' meta && IFS= read -r -d '' path; do
    read -r _ mode _ blob _ <<<"${meta#:}"
    # A submodule entry has no content here; a name with a newline is
    # blocked by check-files.sh.
    [ "$mode" = 160000 ] && continue
    [[ "$path" == *$'\n'* ]] && continue
    n=$((n + 1))
    git cat-file blob "$blob" >"$dir/blob" || { red "BLOCKED: the scan could not read $path${label}."; return 1; }
    [ "$(head -c 8000 "$dir/blob" | tr -dc '\000' | wc -c)" -gt 0 ] && continue
    names+=("$path")
  done <"$dir/list"
  [ "${#names[@]}" -eq 0 ] && return 0

  allowed_emails=""
  allowed_guids=""
  if git cat-file -e "${allow_rev}.personal-info-allow" 2>/dev/null; then
    git cat-file blob "${allow_rev}.personal-info-allow" >"$dir/allow" \
      || { red "BLOCKED: .personal-info-allow could not be read${label}."; return 1; }
    while IFS= read -r line; do
      case "$line" in
        email:*) allowed_emails+="${line#email:}"$'\n' ;;
        guid:*)  allowed_guids+="${line#guid:}"$'\n' ;;
      esac
    done <"$dir/allow"
  fi

  # Fail closed: a scan that cannot run blocks (this function runs with
  # errexit off when called as "check_rev ... || failed=1").
  if ! findings="$(emit_diffs "$@" | scan)"; then
    red "BLOCKED: the scan could not run${label}."
    return 1
  fi
  [ -z "$findings" ] && return 0
  while IFS=$'\t' read -r file lineno reason; do
    red "BLOCKED (personal information, $reason)${label}: $file:$lineno"
  done <<< "$findings"
  info ""
  info "Replace personal details with placeholders (for example /home/<you>/ or"
  info "jane@example.com). See AGENTS.md (Personal information)."
  return 1
}

empty_tree="$(git hash-object -t tree /dev/null)"
tmp="$(mktemp -d)"
trap 'rm -rf -- "${tmp:?}"' EXIT
local_user=""
local_host=""
author_email=""

case "${1:-}" in
  --staged)
    [ "$#" -eq 1 ] || usage
    failed=0
    check_identity || failed=1
    local_names
    check_rev "" ":0:" "$(git rev-parse -q --verify 'HEAD^{tree}' || printf '%s' "$empty_tree")" || failed=1
    exit "$failed"
    ;;
  --commit)
    shift
    [ "$#" -ge 1 ] || usage
    failed=0
    for sha in "$@"; do
      sha="$(git rev-parse --verify -q "$sha^{commit}")" || { red "Not a commit: $sha"; exit 2; }
      base="$(git rev-parse -q --verify "$sha^1" || printf '%s' "$empty_tree")"
      check_rev " [commit ${sha:0:12}]" "$sha:" "$base" "$sha" || failed=1
    done
    exit "$failed"
    ;;
  *) usage ;;
esac
