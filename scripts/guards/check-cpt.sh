#!/usr/bin/env bash
# =====================================================================
# Breaking B guard: Current Procedural Terminology (CPT) content.
#
# CPT is licensed by the American Medical Association (AMA) and is never
# committed. Public examples use Healthcare Common Procedure Coding
# System (HCPCS) Level II codes and modifiers only.
#
# Usage:
#   check-cpt.sh --staged            the full staged content of every
#                                    added, copied, modified, renamed or
#                                    retyped text file (pre-commit)
#   check-cpt.sh --commit <sha>...   the full content, at that commit, of
#                                    every text file each commit adds or
#                                    changes against its first parent (CI)
#
# Whole files are scanned, so tables, CSV columns and multi-line lists
# are seen with their headers. Content is read by object ID from the
# index or the commit (diff plumbing and cat-file), so no diff driver,
# text conversion or attribute changes what is scanned. A file whose
# first 8000 bytes hold a NUL byte is binary (the test git itself uses,
# here from the content alone) and is skipped; docs/open-items.md
# records that gap. Exit 1 when blocked, 2 on a usage error.
#
# What CPT looks like (the single list; AGENTS.md and the docs point here):
#   - CPT codes are five characters: five digits, or four digits followed
#     by one letter (the Category II, Category III, laboratory and other
#     suffix formats). HCPCS Level II codes start with a letter.
#   - CPT modifiers start with a digit: two digits, or a digit followed by
#     P (Category II modifiers). HCPCS Level II modifiers start with a
#     letter.
#   - Dental codes (Current Dental Terminology, CDT, licensed by the
#     American Dental Association) are a capital D and four digits. HCPCS
#     Level II holds them as its D codes, but they are never committed
#     either, so the Level II exemption does not cover them.
#
# Blocking checks look only at the value where a code or modifier is
# expected; nothing else on the line counts:
#   - procedure-code fields: keys such as code, codes, cptCode, hcpcsCode
#     or procedureCode in JSON, YAML, TypeScript or C#, same-line values
#     and lists, and multi-line lists
#   - modifier fields: keys such as modifier, modifiers or numbered
#     modifier1 to modifier4, same-line and multi-line lists
#   - CSV/TSV columns (double-quoted fields honored) and Markdown table
#     columns (leading pipe optional; .md and .markdown) with a code or
#     modifier header
#   - EDI HC composites (any of : > ^ as separator, every composite on
#     the line): the procedure position and each modifier position
#   - labeled prose: "CPT", "HCPCS" or "procedure" (optionally followed
#     by "code", with any punctuation such as a registered sign or an
#     opening parenthesis in between) and then a value; "modifier" and
#     then a value, with or without a leading hyphen
# Dental codes block anywhere: a capital D and four digits with no
# letter, digit or underscore on either side, in any context.
# Review report (never blocks): four digits followed by a capital F, T or
# U anywhere else, printed with path, line and category only. The
# milestone review resolves every report entry in the changed lines.
# Known gaps: an unlabeled code in free prose passes the blocking checks
# (the report and the review cover the common Category II/III shapes);
# XML elements, SQL VALUES lists and CSV fields that span lines are not
# parsed as code fields.
# Exception (use sparingly; the review agent audits it):
#   - "cpt-guard: allow-value=<value>" on a line exempts only that exact
#     value on that line; every other finding on the line still counts.
#     There is no whole-line or whole-file exemption, no path allowlist,
#     and the retired .cpt-guard-allow file exempts nothing.
# Synthetic test codes must use a format no real code can have,
# e.g. TEST-0001. Guard tests build CPT-shaped strings at runtime.
# Findings print the path, line and category only, never the value.
# Portable: bash 4.4+, git, and any POSIX awk (mawk, gawk, busybox).
# =====================================================================
set -euo pipefail

red()  { printf '\033[31m%s\033[0m\n' "$*" >&2; }
info() { printf '%s\n' "$*" >&2; }
usage() { echo "Usage: $0 --staged | --commit <sha>..." >&2; exit 2; }

# Stream: a header line "\001FILE<id>\t<path>" followed by the content of
# each text file, from the names and blob copies check_rev collected.
emit_files() {
  local i
  for i in "${!names[@]}"; do
    printf '\n\001FILE%s\t%s\n' "$mark_id" "${names[$i]}"
    cat -- "${copies[$i]}" || return 1
  done
}

# Portable awk: POSIX features only, so it behaves the same under mawk
# (Ubuntu/Debian default), gawk and busybox awk. No IGNORECASE (use
# tolower), no {n} intervals, no nested repeated groups.
# Output: "B<TAB>path<TAB>line<TAB>category" for blocking findings and
# "R<TAB>path<TAB>line<TAB>category" for review-report entries.
scan() {
  MARK="$mark_id" awk '
    BEGIN { mark = "\001FILE" ENVIRON["MARK"] "\t" }
    function is_code(v) { return (v ~ /^[0-9][0-9][0-9][0-9][0-9A-Za-z]$/) }
    function is_cptmod(v) { return (v ~ /^[0-9][0-9]$/ || v ~ /^[0-9][Pp]$/) }
    function clean(v) {
      gsub(/^[ \t"\047`]+|[ \t"\047`]+$/, "", v)
      return v
    }
    function code_key(k) {
      k = tolower(k); gsub(/[^a-z0-9]/, "", k)
      if (k ~ /zip|postal/) return 0
      if (k == "code" || k == "codes" || k == "cpt" || k == "hcpcs") return 1
      return (k ~ /codes?$/ && k ~ /cpt|hcpcs|procedure|proc|service|svc/)
    }
    function code_header(h) {
      h = tolower(clean(h))
      if (h ~ /zip|postal/) return 0
      return (h ~ /cpt|hcpcs|procedure|proc_?code|(^|[^a-z])codes?$|^codes?([^a-z]|$)|svc|service[ _-]?codes?/)
    }
    function mod_header(h) {
      h = tolower(clean(h))
      return (h ~ /modifier|^mods?[0-9]*$/)
    }
    # First CPT modifier token in s that is not exempted; sets mval.
    function has_cptmod(s,   rest, tok, b, a) {
      rest = s
      while (match(rest, /[0-9][0-9A-Za-z]+/)) {
        tok = substr(rest, RSTART, RLENGTH)
        b = (RSTART > 1) ? substr(rest, RSTART - 1, 1) : ""
        a = substr(rest, RSTART + RLENGTH, 1)
        rest = substr(rest, RSTART + RLENGTH)
        # A period ends the token unless a digit or letter follows it
        # (a version or decimal such as 25.1).
        if (a == "." && substr(rest, 2, 1) !~ /[0-9A-Za-z]/) a = ""
        if (RLENGTH == 2 && is_cptmod(tok) && b !~ /[0-9a-zA-Z._-]/ && a !~ /[0-9a-zA-Z._-]/ && !(tok in okv)) {
          mval = tok; return 1
        }
      }
      return 0
    }
    # First CPT code token in s that is not exempted; sets cval.
    function has_code(s,   rest, tok, b) {
      rest = s
      while (match(rest, /[0-9][0-9A-Za-z]+/)) {
        tok = substr(rest, RSTART, RLENGTH)
        b = (RSTART > 1) ? substr(rest, RSTART - 1, 1) : ""
        rest = substr(rest, RSTART + RLENGTH)
        if (RLENGTH == 5 && is_code(tok) && b !~ /[A-Za-z._-]/ && !(tok in okv)) {
          cval = tok; return 1
        }
      }
      return 0
    }
    # Splits one CSV/TSV line, honoring double-quoted fields ("a, b" and
    # "" inside quotes). A quoted field spanning lines is not joined.
    function split_fields(s, arr, sep,   n, i, c, f, q, len) {
      split("", arr); n = 1; f = ""; q = 0; len = length(s)
      for (i = 1; i <= len; i++) {
        c = substr(s, i, 1)
        if (q) {
          if (c == "\"") { if (substr(s, i + 1, 1) == "\"") { f = f c; i++ } else q = 0 }
          else f = f c
        } else if (c == "\"") q = 1
        else if (c == sep) { arr[n] = f; n++; f = "" }
        else f = f c
      }
      arr[n] = f
      return n
    }
    # Drops the optional leading and trailing pipes of a table row.
    function row(s) {
      sub(/^[ \t]*\|/, "", s); sub(/\|[ \t]*$/, "", s)
      return s
    }
    # Walks the values listed after a prose label (s: the text after the
    # label). Connectors ("and", "or", "code", punctuation) are skipped;
    # every CPT-shaped value is reported; Level II values (upper case)
    # continue the list; the walk stops at the first other word.
    function walk_list(s, kind,   n, w, i, v, lv) {
      gsub(/[,;\/&()]/, " ", s)
      n = split(s, w, /[ \t]+/)
      for (i = 1; i <= n; i++) {
        v = w[i]
        gsub(/^[^0-9A-Za-z]+|[^0-9A-Za-z]+$/, "", v)
        if (v == "") continue
        lv = tolower(v)
        if (lv == "and" || lv == "or" || lv == "code" || lv == "codes") continue
        if (kind == "c") {
          if (is_code(v)) { report("CPT-style code in labeled prose", v); continue }
          if (v ~ /^[A-Z][0-9][0-9][0-9][0-9]$/) continue
        } else {
          if (is_cptmod(v)) { report("CPT modifier in prose", v); continue }
          if (v ~ /^[A-Z][A-Z0-9]$/) continue
        }
        return
      }
    }
    function report(why, val) {
      if (val != "" && (val in okv)) return
      if (hit == "") hit = why
    }
    # The header carries a random ID per run, so a file line cannot pose
    # as a header and reset the file name or type.
    index($0, mark) == 1 {
      file = substr($0, length(mark) + 1); lineno = 0
      inlist = 0; inyaml = 0; cinlist = 0; cinyaml = 0
      low_f = tolower(file)
      ext = low_f; sub(/^.*\./, "", ext)
      tbl_prev = ""; tbl_on = 0; hdr = 1
      split("", ccol); split("", mcol); split("", tc); split("", tm)
      next
    }
    file == "" { next }
    {
      lineno++
      line = $0
      sub(/\r$/, "", line)
      low = tolower(line)
      hit = ""; rep = ""

      # Value-specific exceptions on this line
      split("", okv)
      s = line
      while (match(s, /cpt-guard: allow-value=[^ \t]+/)) {
        okv[substr(s, RSTART + 23, RLENGTH - 23)] = 1
        s = substr(s, RSTART + RLENGTH)
      }

      # EDI composites: every HC<sep>... on the line
      rest = line
      while (match(rest, /HC[>:^][^*~]*/)) {
        sep = substr(rest, RSTART + 2, 1)
        comp = substr(rest, RSTART + 3, RLENGTH - 3)
        rest = substr(rest, RSTART + RLENGTH)
        if (sep == "^") sep = "\\^"
        n = split(comp, part, sep)
        if (is_code(part[1])) report("EDI service line with CPT-style code", part[1])
        for (i = 2; i <= n; i++) if (is_cptmod(part[i])) report("EDI CPT modifier", part[i])
      }

      # Modifier fields: same-line values and multi-line lists
      if (inlist) {
        v = line
        if (index(v, "]")) { v = substr(v, 1, index(v, "]")); inlist = 0 }
        if (has_cptmod(v)) report("CPT modifier in a modifier list", mval)
      } else if (inyaml) {
        if (low ~ /^[ \t]*-/) { if (has_cptmod(line)) report("CPT modifier in a modifier list", mval) }
        else if (low !~ /^[ \t]*$/) inyaml = 0
      }
      mrest = line; mlow = low
      while (match(mlow, /(^|[^a-z0-9_])modifiers?_?[0-9]?["\047]?[ \t]*[=:]/)) {
        v = substr(mrest, RSTART + RLENGTH)
        mrest = v; mlow = substr(mlow, RSTART + RLENGTH)
        if (substr(v, 1, 1) == "[" || v ~ /^[ \t]*\[/) {
          v = substr(v, index(v, "["))
          if (index(v, "]")) v = substr(v, 1, index(v, "]"))
          else inlist = 1
        } else if (v ~ /^[ \t]*(#.*)?$/) {
          inyaml = 1
        } else {
          sub(/[],;}].*$/, "", v)
        }
        if (has_cptmod(v)) report("CPT modifier in a modifier field", mval)
      }

      # Procedure-code fields: multi-line lists, then key/value pairs
      if (cinlist) {
        v = line
        if (index(v, "]")) { v = substr(v, 1, index(v, "]")); cinlist = 0 }
        if (has_code(v)) report("CPT-style code in a code list", cval)
      } else if (cinyaml) {
        if (low ~ /^[ \t]*-/) { if (has_code(line)) report("CPT-style code in a code list", cval) }
        else if (low !~ /^[ \t]*$/) cinyaml = 0
      }
      rest = line
      while (match(rest, /[A-Za-z_][A-Za-z0-9_]*["\047]?[ \t]*[=:][ \t]*/)) {
        k = substr(rest, RSTART, RLENGTH)
        sub(/["\047]?[ \t]*[=:][ \t]*$/, "", k)
        rest = substr(rest, RSTART + RLENGTH)
        if (!code_key(k)) continue
        if (substr(rest, 1, 1) == "[") {
          v = rest
          if (index(v, "]")) v = substr(v, 1, index(v, "]"))
          else cinlist = 1
          if (has_code(v)) report("CPT-style code in a code field", cval)
        } else if (rest ~ /^[ \t]*(#.*)?$/) {
          cinyaml = 1
        } else {
          v = rest
          sub(/[],;})].*$/, "", v)
          v = clean(v)
          sub(/[ \t].*$/, "", v)
          if (is_code(v)) report("CPT-style code in a code field", v)
        }
      }

      # Labeled prose: "CPT", "HCPCS" or "procedure", and "modifier", each
      # followed by a list of values; every label on the line is checked
      rest = line; lrest = low
      while (match(lrest, /(^|[^a-z0-9_])(cpt|hcpcs|procedure|modifier)s?/)) {
        lab = substr(lrest, RSTART, RLENGTH)
        nxt = substr(lrest, RSTART + RLENGTH, 1)
        tail = substr(rest, RSTART + RLENGTH)
        rest = tail; lrest = substr(lrest, RSTART + RLENGTH)
        if (nxt ~ /[a-z0-9_]/) continue
        walk_list(tail, (lab ~ /modifier/) ? "m" : "c")
      }

      # CSV / TSV: header-aware column checks
      if (ext == "csv" || ext == "tsv") {
        fs = (ext == "tsv") ? "\t" : ","
        n = split_fields(line, cell, fs)
        if (lineno == 1) {
          hdr = (line ~ /[A-Za-z]/)
          for (i = 1; i <= n; i++) { ccol[i] = code_header(cell[i]); mcol[i] = mod_header(cell[i]) }
        } else {
          for (i = 1; i <= n; i++) {
            v = clean(cell[i])
            if ((ccol[i] || !hdr) && is_code(v)) report("CPT-style code in a code column", v)
            if (mcol[i] && is_cptmod(v)) report("CPT modifier in a modifier column", v)
          }
        }
      }

      # Markdown tables (GitHub form, leading and trailing pipes optional):
      # header row, delimiter row, then cells in code or modifier columns
      if (ext == "md" || ext == "markdown") {
        if (index(line, "|")) {
          if (line ~ /^[ \t|:-]+$/ && index(line, "-")) {
            n = split(row(tbl_prev), cell, "|")
            for (i = 1; i <= n; i++) { tc[i] = code_header(cell[i]); tm[i] = mod_header(cell[i]) }
            tbl_on = 1
          } else if (tbl_on) {
            n = split(row(line), cell, "|")
            for (i = 1; i <= n; i++) {
              v = clean(cell[i])
              if (tc[i] && is_code(v)) report("CPT-style code in a table code column", v)
              if (tm[i] && is_cptmod(v)) report("CPT modifier in a table modifier column", v)
            }
          }
          tbl_prev = line
        } else {
          tbl_on = 0; tbl_prev = ""
          split("", tc); split("", tm)
        }
      }

      # Dental codes, anywhere on the line
      s = line; off = 0
      while (match(s, /D[0-9][0-9][0-9][0-9]/)) {
        p = off + RSTART
        b = (p > 1) ? substr(line, p - 1, 1) : ""
        a = substr(line, p + 5, 1)
        tok = substr(line, p, 5)
        off = p; s = substr(line, off + 1)
        if (b !~ /[0-9A-Za-z_]/ && a !~ /[0-9A-Za-z_]/) report("Dental (CDT) code", tok)
      }

      # Review report (never blocks): four digits and a capital F, T or U
      s = line; off = 0
      while (rep == "" && match(s, /[0-9][0-9][0-9][0-9][FTU]/)) {
        p = off + RSTART
        b = (p > 1) ? substr(line, p - 1, 1) : ""
        a = substr(line, p + 5, 1)
        tok = substr(line, p, 5)
        off = p; s = substr(line, off + 1)
        if (b !~ /[0-9A-Za-z]/ && a !~ /[0-9A-Za-z]/ && !(tok in okv)) rep = "Category II/III-style value"
      }

      if (hit != "") printf "B\t%s\t%d\t%s\n", file, lineno, hit
      else if (rep != "") printf "R\t%s\t%d\t%s\n", file, lineno, rep
    }
  '
}

# check_rev <label> <base> [<commit>]: scans the text files added,
# copied, modified or retyped in the index (or in <commit>) against
# <base>; prints findings; returns 1 if any finding blocks or the scan
# cannot run.
check_rev() {
  local label="$1" meta path mode blob dir n=0 kind file lineno reason findings blocked=0
  shift
  local -a names=() copies=()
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
    git cat-file blob "$blob" >"$dir/$n" || { red "BLOCKED: the scan could not read $path${label}."; return 1; }
    [ "$(head -c 8000 "$dir/$n" | tr -dc '\000' | wc -c)" -gt 0 ] && continue
    names+=("$path")
    copies+=("$dir/$n")
  done <"$dir/list"
  [ "${#names[@]}" -eq 0 ] && return 0
  # Fail closed: a scan that cannot run blocks (this function runs with
  # errexit off when called as "check_rev ... || failed=1").
  if ! findings="$(emit_files | scan)"; then
    red "BLOCKED: the scan could not run${label}."
    return 1
  fi
  [ -z "$findings" ] && return 0
  while IFS=$'\t' read -r kind file lineno reason; do
    if [ "$kind" = B ]; then
      red "BLOCKED (possible CPT content, $reason)${label}: $file:$lineno"
      blocked=1
    else
      info "Review (not blocking): possible CPT content, $reason${label}: $file:$lineno"
    fi
  done <<< "$findings"
  if [ "$blocked" -eq 1 ]; then
    info ""
    info "Public tests, fixtures, docs and screenshots must use HCPCS Level II codes"
    info "and modifiers only. Use synthetic codes like TEST-0001 for rules that only"
    info "exist with CPT. See scripts/guards/check-cpt.sh and AGENTS.md."
    return 1
  fi
  return 0
}

empty_tree="$(git hash-object -t tree /dev/null)"
tmp="$(mktemp -d)"
trap 'rm -rf -- "${tmp:?}"' EXIT
# A random ID for the file headers of the scan stream (see scan).
mark_id="$(od -An -N8 -tx1 /dev/urandom | tr -d ' \n')"
[ "${#mark_id}" -eq 16 ] || { red "BLOCKED: the scan could not run (no random source)."; exit 1; }

case "${1:-}" in
  --staged)
    [ "$#" -eq 1 ] || usage
    check_rev "" "$(git rev-parse -q --verify 'HEAD^{tree}' || printf '%s' "$empty_tree")"
    ;;
  --commit)
    shift
    [ "$#" -ge 1 ] || usage
    failed=0
    for sha in "$@"; do
      sha="$(git rev-parse --verify -q "$sha^{commit}")" || { red "Not a commit: $sha"; exit 2; }
      base="$(git rev-parse -q --verify "$sha^1" || printf '%s' "$empty_tree")"
      check_rev " [commit ${sha:0:12}]" "$base" "$sha" || failed=1
    done
    exit "$failed"
    ;;
  *) usage ;;
esac
