#!/usr/bin/env bash
# =====================================================================
# Breaking B guard tests.
#
# Creates temporary repositories, copies the guards in, and asserts what
# the hooks, the shared checks in scripts/guards/ and the Claude Code
# Bash guard (.claude/hooks/guard-bash.js) block and allow. Spec 1 D1
# lists the required cases.
#
# Usage: scripts/guards/test-guards.sh
#
# Requirements: git, node, jq, yq (mikefarah v4) and helm (the pinned
# ones from scripts/dev/install-host-tools.sh), and a native gitleaks at
# the pinned version (scripts/dev/install-gitleaks.sh). Scanner failure
# paths use stubs placed first on the test's PATH.
#
# The suite runs once per awk implementation available (mawk, gawk,
# busybox awk), each placed first on PATH, and fails if any case fails
# or if the implementations disagree.
#
# CPT-shaped test strings, personal details and the test secret are
# built at runtime from fragments, so this file contains no literal
# match for the guards it tests; the shapes are listed in the CPT
# section of scripts/guards/check-cpt.sh. Everything is written under
# one temporary directory, removed on exit.
# =====================================================================
# shellcheck disable=SC2016,SC2329
# SC2016: the sh -c programs are single-quoted on purpose.
# SC2329: helpers such as guard, commit and hc run through check().
set -uo pipefail

SRC="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)"
TOP="$(mktemp -d "${TMPDIR:-/tmp}/bb-guardtest.XXXXXX")" || exit 1
trap 'rm -rf -- "${TOP:?}"' EXIT

# Hermetic git: no system or global configuration, no inherited
# repository or config variables.
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE GIT_CONFIG_COUNT GIT_CONFIG_PARAMETERS \
  GIT_AUTHOR_NAME GIT_AUTHOR_EMAIL GIT_COMMITTER_NAME GIT_COMMITTER_EMAIL \
  GITLEAKS_IMAGE GITLEAKS_CONFIG GITLEAKS_CONFIG_TOML

die() { printf 'test-guards: %s\n' "$*" >&2; exit 1; }
# quiet <command...>: a setup step; its output is shown only if it fails.
quiet() {
  local log
  log="$("$@" 2>&1)" || { printf '%s\n' "$log" >&2; die "setup step failed: $*"; }
}

# ---------------------------------------------------------------------
# Prerequisites and shared pins
# ---------------------------------------------------------------------
pin_hook="$(sed -n 's/^GITLEAKS_VERSION="\(.*\)"$/\1/p' "$SRC/.githooks/pre-commit")"
image_hook="$(sed -n 's/^GITLEAKS_IMAGE="\(.*\)"$/\1/p' "$SRC/.githooks/pre-commit")"
image_hook="${image_hook//\$\{GITLEAKS_VERSION\}/$pin_hook}"
[ -n "$pin_hook" ] || die "no GITLEAKS_VERSION in .githooks/pre-commit"

for tool in git node jq yq helm gitleaks; do
  command -v "$tool" >/dev/null 2>&1 || die "$tool is required (scripts/dev/install-host-tools.sh, scripts/dev/install-gitleaks.sh)"
done
yq --version 2>/dev/null | grep -q mikefarah || die "yq must be mikefarah yq v4 (scripts/dev/install-host-tools.sh)"
native="$(gitleaks version 2>/dev/null | head -n 1)"
[ "${native#v}" = "$pin_hook" ] || die "native gitleaks must be the pinned $pin_hook (scripts/dev/install-gitleaks.sh)"

# ---------------------------------------------------------------------
# Test values built at runtime (see the file header)
# ---------------------------------------------------------------------
n4="$((1000 + 234))"                   # four digits
c5="${n4}$((2 + 3))"                   # CPT code shape: five digits
codes=("$c5")
for l in F T U M A Q f t u m a q; do   # four digits + suffix letter; Q is unused
  codes+=("${n4}${l}")
done
m2="$((4 * 10 + 7))"                   # CPT modifier shape: two digits
mp="$((3 + 4))P"                       # CPT modifier shape: digit + P
mods=("$m2" "$mp")
zip5="$((9000 * 10 + 210))"
zip4="$((6000 + 789))"
millicores="$((2000 + 500))m"
cat3="${n4}T"
d5="D${n4}"                            # dental code shape: D + four digits

u="zor""bu"                            # simulated local username
host="quux""host"                      # simulated local hostname
handle="tester"
noreply="$((123 * 100 + 45))+${handle}@users.noreply.github.com"
pdom="corp-mail.net"
gh="github.com"
pemail="jdoe@${pdom}"
h="/home"
pn="jdoe"                              # a personal name in paths
guid_of() { printf '%08x-%04x-%04x-%04x-%012x' "$1" "$2" "$3" "$4" "$5"; }
sub_guid="$(guid_of 3735928559 $((488 * 100 + 79)) 4660 $((221 * 100 + 36)) 20015998343868)"
role_guid="$(guid_of 2903082837 4369 8738 $((131 * 100 + 7)) 75059993789452)"
ip4="$((8)).$((8)).$((4)).$((4))"
ip6="2606:$((4700))::$((1111))"
oneall="$((1)).$((2)).$((3)).$((4))"
gen_token() { LC_ALL=C tr -dc 'A-Za-z0-9' </dev/urandom | head -c 36; }
secret="gh""p_$(gen_token)"

# ---------------------------------------------------------------------
# Harness
# ---------------------------------------------------------------------
BIN="$TOP/bin"
mkdir -p "$BIN"
printf '#!/bin/sh\nprintf "%%s\\n" "%s"\n' "$host" > "$BIN/hostname"
chmod +x "$BIN/hostname"
export USER="$u"
BASE_PATH="$BIN:$PATH"

OUT=""
MUST_SAY=""
NEVER_SAY=""
# Shell, awk and jq failures inside a guard (see check()).
CRASH_RE="unbound variable|syntax error|command not found|bad substitution|jq: error|jq: [0-9]+ compile error|awk: (line|cmd|run time|fatal)"
R=""

# check <name> <pass|block> <command...>: runs the command in $R.
check() {
  local name="$1" want="$2" rc=0 got ok=1
  shift 2
  (cd -- "$R" && "$@") >"$OUT" 2>&1 || rc=$?
  got=pass
  [ "$rc" -ne 0 ] && got=block
  [ "$got" = "$want" ] || ok=0
  if [ -n "$MUST_SAY" ] && ! grep -Eq -- "$MUST_SAY" "$OUT"; then ok=0; fi
  if [ -n "$NEVER_SAY" ] && grep -Fq -- "$NEVER_SAY" "$OUT"; then ok=0; fi
  # A guard that crashes also exits non-zero; that must never count as
  # a deliberate block.
  local crashed=""
  if grep -Eq -- "$CRASH_RE" "$OUT"; then ok=0; crashed=", crashed"; fi
  if [ "$ok" -eq 1 ]; then
    echo "PASS $name"
  else
    echo "FAIL $name (want $want, got $got$crashed${MUST_SAY:+, must say /$MUST_SAY/}${NEVER_SAY:+, must not echo the value})"
    sed 's/^/      /' "$OUT" | head -n 15
  fi
  MUST_SAY=""
  NEVER_SAY=""
}

put() { mkdir -p -- "$R/$(dirname -- "$1")" && printf '%s\n' "$2" > "$R/$1"; }
stage() { git -C "$R" add -- "$@"; }
stage_force() { git -C "$R" add -f -- "$@"; }
guard() { bash "$R/scripts/guards/$1" "${@:2}"; }
commit() { git commit -q -m "${MSG:-test: case}" "$@"; }

strict_identity() {
  git -C "$R" config user.name "Test"
  git -C "$R" config user.email "$noreply"
  git -C "$R" config breakingb.requireNoreplyEmail true
  git -C "$R" config breakingb.rejectAiAttribution true
}

# A fresh repository with the guards committed and the hooks installed.
new_repo() {
  R="$1"
  mkdir -p -- "$R"
  git init -q -b main "$R"
  strict_identity
  mkdir -p "$R/scripts" "$R/.claude/hooks"
  cp -R "$SRC/.githooks" "$R/.githooks"
  cp -R "$SRC/scripts/guards" "$R/scripts/guards"
  cp "$SRC/.gitignore" "$SRC/.gitleaks.toml" "$SRC/.personal-info-allow" "$R/"
  cp "$SRC/.githooks/"* "$R/.git/hooks/"
  git -C "$R" add -- .githooks scripts .gitignore .gitleaks.toml .personal-info-allow
  quiet git -C "$R" commit -q -m "chore: guards"
  git -C "$R" tag base
  cp "$R/.git/config" "$R/.git/config.base"
}

fresh() {
  if [ -f "$R/.git/MERGE_HEAD" ]; then git -C "$R" merge --abort >/dev/null 2>&1 || true; fi
  git -C "$R" reset -q --hard base
  git -C "$R" clean -qfdx
  cp "$R/.git/config.base" "$R/.git/config"
}

# ---------------------------------------------------------------------
# Suite
# ---------------------------------------------------------------------
suite() {
  local W="$1" f c m p msg
  OUT="$W/out"
  new_repo "$W/repo"

  # ----- blocked files ------------------------------------------------
  for f in .env x/cert.pem deploy.env config/kubeconfig docs/kubeconfig.yaml \
           data/raw/x.csv cpt/notes.md cpt/codes.mapping.json \
           ref/RVU26A ref/RVU26A.txt ref/PPRRVU2026_JAN.csv ref/2026_Addendum_B.csv ref/ADDB2026; do
    fresh; put "$f" "x"; stage_force "$f"
    check "file blocked: $f" block guard check-files.sh --staged
  done
  fresh; put specs/01-x/progress.md "x"
  check "progress.md refused by .gitignore" block git add -- specs/01-x/progress.md
  stage_force specs/01-x/progress.md
  check "progress.md blocked with git add -f" block guard check-files.sh --staged

  # Every pattern in the .gitignore secrets and licensed-data groups. A
  # group starts with a header block between "# ====" rules; its first
  # comment line is the title.
  local section="" in_header=0 title_next=0 line pat path
  while IFS= read -r line; do
    if [[ "$line" == "# ===="* ]]; then
      if [ "$in_header" -eq 0 ]; then in_header=1; title_next=1; else in_header=0; fi
      continue
    fi
    if [ "$in_header" -eq 1 ]; then
      [ "$title_next" -eq 1 ] && { section="$line"; title_next=0; }
      continue
    fi
    case "$line" in "#"*|""|"!"*) continue ;; esac
    case "$section" in "# Secrets"*|"# Licensed"*) ;; *) continue ;; esac
    pat="${line#\*\*/}"
    if [[ "$pat" == */ ]]; then path="${pat}file.txt"; else path="$pat"; fi
    path="${path//\*/x}"
    fresh; put "$path" "x"; stage_force "$path"
    check "gitignore pattern blocked: $line" block guard check-files.sh --staged
  done < "$SRC/.gitignore"

  # ----- allowed files ------------------------------------------------
  for f in docs/opps-addendum-b.md ingest/PPRRVU.mapping.json docs/kubeconfig-setup.md .env.example deploy.env.example; do
    fresh; put "$f" "x"; stage_force "$f"
    check "file allowed: $f" pass guard check-files.sh --staged
  done

  # ----- blocked CPT content: procedure-code fields --------------------
  for c in "${codes[@]}"; do
    fresh; put a.json "{\"code\": \"$c\"}"; stage a.json
    NEVER_SAY="$c"; check "cpt JSON code field ($c shape)" block guard check-cpt.sh --staged
    fresh; put a.yaml "hcpcsCode: $c"; stage a.yaml
    check "cpt YAML code field" block guard check-cpt.sh --staged
    fresh; put a.ts "const procedureCode = \"$c\";"; stage a.ts
    check "cpt TypeScript code field" block guard check-cpt.sh --staged
    fresh; put A.cs "    ProcedureCode = \"$c\","; stage A.cs
    check "cpt C# code field" block guard check-cpt.sh --staged
    fresh; put b.json "{\"codes\": [\"E0130\", \"$c\"]}"; stage b.json
    check "cpt same-line code list" block guard check-cpt.sh --staged
    fresh; put c.json "$(printf '{\n  "codes": [\n    "E0130",\n    "%s"\n  ]\n}' "$c")"; stage c.json
    check "cpt multi-line JSON code list" block guard check-cpt.sh --staged
    fresh; put c.yaml "$(printf 'codes:\n  - E0130\n  - %s\n' "$c")"; stage c.yaml
    check "cpt multi-line YAML code list" block guard check-cpt.sh --staged
  done

  # ----- blocked CPT content: other code contexts ----------------------
  c="$c5"
  fresh; put t.csv "$(printf 'hcpcs,units\nE0130,1\n%s,2' "$c")"; stage t.csv
  NEVER_SAY="$c"; check "cpt CSV code column" block guard check-cpt.sh --staged
  fresh; put t.tsv "$(printf 'code\tunits\n%s\t2' "$c")"; stage t.tsv
  check "cpt TSV code column" block guard check-cpt.sh --staged
  fresh; put t.md "$(printf '| Code | Units |\n|---|---|\n| E0130 | 1 |\n| %s | 2 |' "$c")"; stage t.md
  check "cpt Markdown table code column" block guard check-cpt.sh --staged
  fresh; put e.edi "SV1*HC:${c}*10*UN*1~"; stage e.edi
  check "cpt EDI HC composite (:)" block guard check-cpt.sh --staged
  fresh; put e.edi "SV1*HC>${c}*10*UN*1~"; stage e.edi
  check "cpt EDI HC composite (>)" block guard check-cpt.sh --staged
  fresh; put e.edi "ISA*00~SV1*HC:E0130*10*UN*1~SV1*HC:${c}*10*UN*1~"; stage e.edi
  check "cpt EDI second composite on a one-line file" block guard check-cpt.sh --staged
  fresh; put p.md "Bill it as CPT code $c for the visit."; stage p.md
  check "cpt labeled prose (CPT code)" block guard check-cpt.sh --staged
  fresh; put p.md "The procedure $c is not covered."; stage p.md
  check "cpt labeled prose (procedure)" block guard check-cpt.sh --staged
  fresh; put p.md "HCPCS: \`$c\`"; stage p.md
  check "cpt value in backticks after a prose label" block guard check-cpt.sh --staged

  # ----- blocked CPT content: modifiers --------------------------------
  for m in "${mods[@]}"; do
    fresh; put m.json "{\"code\": \"E0130\", \"modifier\": \"$m\"}"; stage m.json
    NEVER_SAY="\"$m\""; check "cpt modifier field, single line ($m shape)" block guard check-cpt.sh --staged
    fresh; put m.json "$(printf '{\n  "modifiers": [\n    "RT",\n    "%s"\n  ]\n}' "$m")"; stage m.json
    check "cpt modifier field, multi-line list" block guard check-cpt.sh --staged
    fresh; put m.yaml "modifier: $m"; stage m.yaml
    check "cpt modifier field, unquoted" block guard check-cpt.sh --staged
    fresh; put m.edi "SV1*HC:E0130:RT:${m}*10*UN*1~"; stage m.edi
    check "cpt EDI modifier position" block guard check-cpt.sh --staged
    fresh; put m.csv "$(printf 'hcpcs,modifier\nE0130,%s' "$m")"; stage m.csv
    check "cpt modifier column" block guard check-cpt.sh --staged
    fresh; put m.md "Append modifier $m to the line."; stage m.md
    check "cpt modifier in prose" block guard check-cpt.sh --staged
    fresh; put m.ts "lines: [{ code: \"E0130\", modifier: \"RT\" }, { code: \"E0131\", modifier: \"$m\" }]"; stage m.ts
    check "cpt modifier in the second of two modifier fields on one line" block guard check-cpt.sh --staged
    fresh; put m.json "{\"modifier1\": \"RT\", \"modifier2\": \"$m\"}"; stage m.json
    check "cpt modifier in numbered modifier fields" block guard check-cpt.sh --staged
  done

  # ----- blocked CPT content: scope -------------------------------------
  fresh; put .cpt-guard-allow "fixtures/**"; put fixtures/x.json "{\"code\": \"$c5\"}"; stage .cpt-guard-allow fixtures/x.json
  check "cpt retired .cpt-guard-allow exempts nothing" block guard check-cpt.sh --staged
  fresh; put src/App/Rules.cs "    ProcedureCode = \"$c5\","; stage src/App/Rules.cs
  check "cpt in src/" block guard check-cpt.sh --staged
  fresh; put specs/03-x/notes.md "Example: CPT code $c5."; stage specs/03-x/notes.md
  check "cpt in specs/" block guard check-cpt.sh --staged
  fresh; put NOTES.md "$(printf '| HCPCS | Note |\n|---|---|\n| %s | x |' "$c5")"; stage NOTES.md
  check "cpt in a root Markdown file" block guard check-cpt.sh --staged
  fresh; put "fixtures/donn$(printf '\303\251')es.json" "{\"code\": \"$c5\"}"; stage "fixtures/donn$(printf '\303\251')es.json"
  check "cpt in a file with a non-ASCII name" block guard check-cpt.sh --staged
  fresh; put z.json "{\"code\": \"$c5\", \"zip\": \"$zip5\"}"; stage z.json
  check "cpt procedure value next to a ZIP-labeled value" block guard check-cpt.sh --staged

  # ----- blocked dental content: anywhere --------------------------------
  fresh; put a.json "{\"code\": \"$d5\"}"; stage a.json
  NEVER_SAY="$d5"; check "cdt JSON code field" block guard check-cpt.sh --staged
  fresh; put t.csv "$(printf 'hcpcs,units\nE0130,1\n%s,2' "$d5")"; stage t.csv
  check "cdt CSV code column" block guard check-cpt.sh --staged
  fresh; put e.edi "SV1*HC:${d5}*10*UN*1~"; stage e.edi
  check "cdt EDI HC composite" block guard check-cpt.sh --staged
  fresh; put p.md "A cleaning is billed as $d5."; stage p.md
  check "cdt unlabeled prose" block guard check-cpt.sh --staged
  fresh; put A.cs "    var codes = new[] { \"E0130\", \"$d5\" };"; stage A.cs
  check "cdt code list in C#" block guard check-cpt.sh --staged
  fresh; put ok.json "{\"code\": \"$d5\"} // cpt-guard: allow-value=$d5"; stage ok.json
  check "cdt allowed: allow-value exempts that value" pass guard check-cpt.sh --staged
  fresh; put ok.md "Disk D$((100 + 23)), build D${n4}7, ID${n4}, D${n4}x and D${n4}_a are not dental codes."; stage ok.md
  check "cdt allowed: other D-prefixed tokens" pass guard check-cpt.sh --staged

  # ----- allowed CPT-adjacent content ----------------------------------
  fresh; put fixtures/ok.json "$(printf '{\n  "code": "E0130",\n  "codes": ["E0130", "A4253"],\n  "modifiers": ["RR", "NU", "KX", "E1"],\n  "modifier": "RT"\n}')"; stage fixtures/ok.json
  check "cpt allowed: HCPCS Level II codes and modifiers" pass guard check-cpt.sh --staged
  fresh; put ok.json "{\"code\": \"TEST-0001\"}"; stage ok.json
  check "cpt allowed: synthetic TEST-0001" pass guard check-cpt.sh --staged
  fresh; put ok.md "Ship to $zip5 by Friday."; stage ok.md
  check "cpt allowed: ZIP code in non-code context" pass guard check-cpt.sh --staged
  for p in "\"zip\": \"$zip5\"" "\"zipCode\": \"$zip5\"" "\"postal_code\": \"$zip5-$zip4\""; do
    fresh; put ok.json "{\"code\": \"E0130\", $p}"; stage ok.json
    check "cpt allowed: ZIP-labeled value next to a Level II code ($p)" pass guard check-cpt.sh --staged
  done
  fresh; put ok.md "HCPCS code E0130, ZIP code $zip5 and ZIP+4 $zip5-$zip4."; stage ok.md
  check "cpt allowed: ZIP code prose next to a Level II code" pass guard check-cpt.sh --staged
  fresh; put ok.json "{\"code\": \"$c5\"} // cpt-guard: allow-value=$c5"; stage ok.json
  check "cpt allowed: allow-value exempts that value" pass guard check-cpt.sh --staged
  fresh; put no.json "{\"codes\": [\"$c5\", \"${n4}F\"]} // cpt-guard: allow-value=$c5"; stage no.json
  check "cpt allow-value: a second finding on the line still blocks" block guard check-cpt.sh --staged
  fresh; put no.json "{\"code\": \"$c5\"} // cpt-guard: allow"; stage no.json
  check "cpt retired whole-line allow exempts nothing" block guard check-cpt.sh --staged
  fresh; put ok.json "{\"code\": \"E0130\", \"cpu\": \"$millicores\"}"; stage ok.json
  check "cpt allowed: CPU millicores next to a Level II code" pass guard check-cpt.sh --staged
  fresh; put ok.json "{\"serviceName\": \"api\", \"timeout\": $c5}"; stage ok.json
  check "cpt allowed: five-digit timeout next to serviceName" pass guard check-cpt.sh --staged
  fresh; put ok.md "Video at $((2000 + 160))p, the $((1900 + 90))s, $((4000 + 96))M of memory."; stage ok.md
  check "cpt allowed: resolutions, decades, memory sizes" pass guard check-cpt.sh --staged
  fresh; put ok.md "See item $cat3 in the appendix."; stage ok.md
  MUST_SAY="Review \(not blocking\)"; NEVER_SAY="$cat3"
  check "cpt allowed: unlabeled Category III shape in prose (review report, no value)" pass guard check-cpt.sh --staged
  for p in procedureCount errorCode; do
    fresh; put ok.json "{\"$p\": $c5}"; stage ok.json
    check "cpt allowed: five-digit value under $p" pass guard check-cpt.sh --staged
  done
  fresh; put ok.json "$(printf '{\n  "codes": [\n    "E0130"\n  ], "count": %s\n}' "$c5")"; stage ok.json
  check "cpt allowed: value after a multi-line code list closes" pass guard check-cpt.sh --staged
  fresh; put ok.json "$(printf '{\n  "modifiers": [\n    "RT"\n  ], "retries": %s\n}' "$m2")"; stage ok.json
  check "cpt allowed: value after a multi-line modifier list closes" pass guard check-cpt.sh --staged

  # ----- CPT formats beyond the basic forms -------------------------------
  fresh; put q.csv "$(printf 'description,code\n"Wheelchair, manual",%s' "$c5")"; stage q.csv
  check "cpt CSV code column after a quoted comma" block guard check-cpt.sh --staged
  fresh; put q.csv "$(printf 'description,code\n"Wheelchair, manual",E1130')"; stage q.csv
  check "cpt allowed: Level II code after a quoted comma" pass guard check-cpt.sh --staged
  fresh; put g.md "$(printf 'Name | Code\n--- | ---\nx | %s' "$c5")"; stage g.md
  check "cpt Markdown table without leading pipes" block guard check-cpt.sh --staged
  fresh; put g.markdown "$(printf '| Name | Code |\n| --- | --- |\n| x | %s |' "$c5")"; stage g.markdown
  check "cpt .markdown table" block guard check-cpt.sh --staged
  fresh; put g.md "$(printf 'Name | Code\n--- | ---\nx | E0130')"; stage g.md
  check "cpt allowed: Level II code in a table without leading pipes" pass guard check-cpt.sh --staged
  fresh; put r.md "$(printf 'See CPT\302\256 %s here.' "$c5")"; stage r.md
  check "cpt labeled prose with a registered sign" block guard check-cpt.sh --staged
  fresh; put r.md "the CPT code ($c5) here"; stage r.md
  check "cpt labeled prose with a parenthesis" block guard check-cpt.sh --staged
  fresh; put r.md "append modifier -$m2 to it"; stage r.md
  check "cpt modifier with a leading hyphen in prose" block guard check-cpt.sh --staged
  fresh; put r.md "append modifier-$m2 to it"; stage r.md
  check "cpt modifier joined by a hyphen in prose" block guard check-cpt.sh --staged
  fresh; put r.md "append modifier -RR to it"; stage r.md
  check "cpt allowed: Level II modifier with a leading hyphen" pass guard check-cpt.sh --staged
  fresh; put y.yaml "$(printf 'codes: # list\n  - %s' "$c5")"; stage y.yaml
  check "cpt YAML code list after a key with a comment" block guard check-cpt.sh --staged
  fresh; put y.yaml "$(printf 'modifiers: # list\n  - "%s"' "$m2")"; stage y.yaml
  check "cpt YAML modifier list after a key with a comment" block guard check-cpt.sh --staged
  fresh; put l.ts "const procedureCodes = [\"E0130\", \"$c5\"];"; stage l.ts
  check "cpt TypeScript code list" block guard check-cpt.sh --staged
  fresh; put L.cs "    ProcedureCodes = [\"E0130\", \"$c5\"],"; stage L.cs
  check "cpt C# code list" block guard check-cpt.sh --staged
  fresh; put "2:x.json" "{\"code\": \"$c5\"}"; put other.txt "x"; stage "2:x.json" other.txt
  check "cpt file named like an index stage (N:name), with another file" block guard check-cpt.sh --staged
  fresh; printf 'code\r\n%s\r\n' "$c5" > "$R/w.csv"; stage w.csv
  check "cpt CSV with CRLF line endings" block guard check-cpt.sh --staged
  fresh; printf 'hcpcsCode: %s\r\n' "$c5" > "$R/w.yaml"; stage w.yaml
  check "cpt YAML with CRLF line endings" block guard check-cpt.sh --staged
  fresh; printf '| Code |\r\n|---|\r\n| %s |\r\n' "$c5" > "$R/w.md"; stage w.md
  check "cpt Markdown table with CRLF line endings" block guard check-cpt.sh --staged
  fresh; put r.md "Bill it with modifier $m2."; stage r.md
  check "cpt modifier at the end of a sentence" block guard check-cpt.sh --staged
  fresh; put r.md "Modifier: $m2."; stage r.md
  check "cpt modifier field followed by a period" block guard check-cpt.sh --staged
  fresh; put r.md "Use modifiers RT and $m2 here."; stage r.md
  check "cpt modifier later in a prose list" block guard check-cpt.sh --staged
  fresh; put r.md "CPT codes E0130 and $c5 apply."; stage r.md
  check "cpt code later in a prose list" block guard check-cpt.sh --staged
  fresh; put r.md "See modifier 25.1 of the layout."; stage r.md
  check "cpt allowed: a decimal after the modifier label" pass guard check-cpt.sh --staged
  fresh; put r.md "The modifier on 10 lines changed."; stage r.md
  check "cpt allowed: ordinary words after the modifier label" pass guard check-cpt.sh --staged
  fresh; printf 'code\n\001FILE\tx.txt\n%s\n' "$c5" > "$R/h.csv"; stage h.csv
  check "cpt a line posing as a file header does not reset the file type" block guard check-cpt.sh --staged

  # ----- the scanned content cannot be changed by diff settings ---------
  # Binary-ness comes from the content; diff drivers, text conversion and
  # attributes (working tree or .git/info) do not hide a file.
  local how
  for how in attr-worktree attr-info ext-diff textconv; do
    fresh
    case "$how" in
      attr-worktree) printf '*.json -diff\n*.txt -diff\n' > "$R/.gitattributes" ;;
      attr-info) mkdir -p "$R/.git/info"; printf '*.json -diff\n*.txt -diff\n' > "$R/.git/info/attributes" ;;
      ext-diff) git -C "$R" config diff.external /bin/true ;;
      textconv) printf '*.json diff=blank\n*.txt diff=blank\n' > "$R/.gitattributes"; git -C "$R" config diff.blank.textconv true ;;
    esac
    put a.json "{\"code\": \"$c5\"}"; put n.txt "contact $pemail"; stage a.json n.txt
    check "cpt scan unaffected by $how" block guard check-cpt.sh --staged
    check "personal scan unaffected by $how" block guard check-personal.sh --staged
    check "personal scan unaffected by $how and GIT_EXTERNAL_DIFF" block env GIT_EXTERNAL_DIFF=/bin/true bash scripts/guards/check-personal.sh --staged
    rm -f -- "$R/.git/info/attributes"
  done
  fresh; printf 'x\n' > "$R/b.bin"; printf '\0' >> "$R/b.bin"; printf '{"code": "%s"}\n' "$c5" >> "$R/b.bin"; stage b.bin
  check "cpt skips a file binary by content" pass guard check-cpt.sh --staged

  # ----- personal information --------------------------------------------
  local pii_block=(
    "home path with separator|cd $h/jdoe/projects"
    "bare home path|export HOME=$h/jdoe"
    "macOS home path|/Users/$pn/projects"
    "Windows home path|C:\\Users\\$pn\\projects"
    "personal email|contact $pemail"
    "local username|owner: $u"
    "local hostname|ssh $host"
    "subscription ID|subscription: $sub_guid"
    "tenant ID|tenant $sub_guid"
    "GUID after -s|az account set -s $sub_guid"
    "GUID after --subscription|az group list --subscription $sub_guid"
    "GUID after --tenant|az login --tenant=$sub_guid"
    "public IPv4|server $ip4"
    "public IPv6|server $ip6"
    "unlabeled four-part number|build $oneall"
    "home path app|$h/app/data"
    "home path dev|$h/dev/data"
    "github.com address|mail someone@$gh"
    "lookalike github domain|git@${gh}.evil.io:x/y.git"
    "allowlisted role next to a subscription ID|role $role_guid subscription $sub_guid"
    "allowed and disallowed email on one line|jane@example.com and $pemail"
  )
  for p in "${pii_block[@]}"; do
    fresh
    printf 'guid:%s\n' "$role_guid" >> "$R/.personal-info-allow"; stage .personal-info-allow
    put notes.txt "${p#*|}"; stage notes.txt
    NEVER_SAY="${p#*|}"; check "personal blocked: ${p%%|*}" block guard check-personal.sh --staged
  done
  local pii_pass=(
    "container home|$h/vscode/.cache and $h/runner/work"
    "placeholder home|$h/<you>/projects and C:\\Users\\<you>\\x"
    "example and no-reply addresses|jane@example.com, $noreply"
    "git@github.com|git@$gh:owner/repo.git"
    "username inside a longer word|${u}ification"
    "all-zero GUID|subscription 00000000-0000-0000-0000-000000000000"
    "private and documentation IPv4|10.0.0.1 192.168.1.1 172.16.0.1 192.0.2.10 198.51.100.7 203.0.113.9"
    "private and documentation IPv6|2001:db8::1 3fff::1 fe80::1 ::1"
    "version field|version: $oneall"
    "Version element|<Version>$oneall</Version>"
    "AssemblyVersion|[assembly: AssemblyVersion(\"$oneall\")]"
    "FileVersion|FileVersion: $oneall"
    "v-prefixed version|release v$oneall"
  )
  for p in "${pii_pass[@]}"; do
    fresh; put notes.txt "${p#*|}"; stage notes.txt
    check "personal allowed: ${p%%|*}" pass guard check-personal.sh --staged
  done
  fresh; put notes.txt "owner: $handle"; stage notes.txt
  check "personal allowed: username equal to the public GitHub handle" pass env USER="$handle" bash scripts/guards/check-personal.sh --staged
  fresh
  printf 'email:%s\nguid:%s\n' "$pemail" "$sub_guid" >> "$R/.personal-info-allow"; stage .personal-info-allow
  put notes.txt "contact $pemail, subscription $sub_guid"; stage notes.txt
  check "personal allowed: staged .personal-info-allow entries" pass guard check-personal.sh --staged
  fresh
  printf 'email:%s\n' "$pemail" >> "$R/.personal-info-allow"
  put notes.txt "contact $pemail"; stage notes.txt
  check "personal: an unstaged allowlist entry does not count" block guard check-personal.sh --staged
  fresh
  printf 'email:%s\n' "$pemail" >> "$R/.personal-info-allow"; stage .personal-info-allow
  put notes.txt "contact $pemail from $h/jdoe/x"; stage notes.txt
  check "personal: allowlisted value, second finding on the line blocks" block guard check-personal.sh --staged
  fresh; put notes.txt "contact $pemail # personal-info: allow"; stage notes.txt
  check "personal: retired personal-info: allow marker exempts nothing" block guard check-personal.sh --staged
  fresh
  printf 'path:notes.txt\n' >> "$R/.personal-info-allow"; stage .personal-info-allow
  put notes.txt "contact $pemail"; stage notes.txt
  check "personal: path: entries exempt nothing" block guard check-personal.sh --staged
  local ctx
  for ctx in "\`$h/jdoe\`" "[$h/jdoe]" "a,$h/jdoe" "\`/Users/$pn\`" "see /Users/$pn"; do
    fresh; put notes.txt "$ctx"; stage notes.txt
    NEVER_SAY="$ctx"; check "personal blocked: bare home path in context $(printf '%s' "$ctx" | tr -c 'a-z\n' '.')" block guard check-personal.sh --staged
  done
  fresh; put notes.txt "write to jane@mail.example.com"; stage notes.txt
  check "personal allowed: example.com subdomain" pass guard check-personal.sh --staged
  fresh; put t.txt "x"; stage t.txt; quiet git -C "$R" commit -q -m "test: t"
  rm -f -- "$R/t.txt"; ln -s "$h/jdoe/secret" "$R/t.txt"; stage t.txt
  check "personal: a file turned into a symlink to a home path" block guard check-personal.sh --staged
  check "hook: a commit made only of a type change is still scanned" block commit

  # ----- commit identity, strict mode ------------------------------------
  fresh; git -C "$R" config user.email "dev@example.com"; put a.txt "x"; stage a.txt
  NEVER_SAY="dev@example.com"; check "identity strict: config email" block commit
  fresh; put a.txt "x"; stage a.txt
  NEVER_SAY="dev@example.com"; check "identity strict: --author" block commit --author="Dev <dev@example.com>"
  fresh; put a.txt "x"; stage a.txt
  check "identity strict: GIT_AUTHOR_EMAIL" block env GIT_AUTHOR_EMAIL=dev@example.com git commit -q -m "test: x"
  fresh; put a.txt "x"; stage a.txt
  check "identity strict: only GIT_COMMITTER_EMAIL" block env GIT_COMMITTER_EMAIL=dev@example.com git commit -q -m "test: x"
  fresh; git -C "$R" config user.email "dev@example.com"
  check "identity strict: empty commit" block commit --allow-empty
  fresh
  git -C "$R" switch -q -c side; put side.txt "x"; stage side.txt; quiet git -C "$R" commit -q -m "test: side"
  git -C "$R" switch -q main; put main.txt "x"; stage main.txt; quiet git -C "$R" commit -q -m "test: main"
  git -C "$R" config user.email "dev@example.com"
  check "identity strict: automatic merge" block git merge -q --no-edit side
  git -C "$R" branch -q -D side >/dev/null 2>&1
  fresh; git -C "$R" config user.email "dev@example.com"; put a.txt "x"; stage a.txt
  check "identity strict: git -c cannot switch the opt-in off" block git -c breakingb.requireNoreplyEmail=false commit -q -m "test: x"
  fresh; git -C "$R" config user.email "dev@example.com"; put a.txt "x"; stage a.txt
  check "identity strict: GIT_CONFIG_* cannot switch the opt-in off" block env GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=breakingb.requireNoreplyEmail GIT_CONFIG_VALUE_0=false git commit -q -m "test: x"
  fresh; git -C "$R" config user.email "dev@example.com"; put a.txt "x"; stage a.txt
  check "identity strict: --config-env cannot switch the opt-in off" block env BBOFF=false git --config-env=breakingb.requireNoreplyEmail=BBOFF commit -q -m "test: x"
  fresh; git -C "$R" config breakingb.requireNoreplyEmail maybe; put a.txt "x"; stage a.txt
  MUST_SAY="not a valid boolean"; check "identity: malformed opt-in blocks" block commit
  fresh; put a.txt "x"; stage a.txt
  MUST_SAY="gitleaks $pin_hook \(native\)"; check "commit: clean strict commit passes, native scanner reported" pass commit

  # ----- commit identity, contributor mode -------------------------------
  local cases=("unset" "false")
  for p in "${cases[@]}"; do
    fresh; git -C "$R" config user.email "dev@example.com"
    if [ "$p" = false ]; then git -C "$R" config breakingb.requireNoreplyEmail false; else git -C "$R" config --unset breakingb.requireNoreplyEmail; fi
    put a.txt "x"; stage a.txt
    MUST_SAY="not a GitHub no-reply address"; NEVER_SAY="dev@example.com"
    check "identity contributor ($p): regular email passes with a warning" pass commit
  done
  fresh; git -C "$R" config --unset breakingb.requireNoreplyEmail; git -C "$R" config user.email "dev@example.com"
  put a.txt "write to $pemail"; stage a.txt
  NEVER_SAY="$pemail"; check "identity contributor: personal email still blocked" block commit
  fresh; git -C "$R" config --unset breakingb.requireNoreplyEmail; git -C "$R" config user.email "dev@example.com"
  put a.txt "cd $h/jdoe/x"; stage a.txt
  check "identity contributor: home path still blocked" block commit
  fresh; git -C "$R" config --unset breakingb.requireNoreplyEmail; git -C "$R" config user.email "dev@example.com"
  put a.json "{\"code\": \"$c5\"}"; stage a.json
  check "identity contributor: CPT-shaped value still blocked" block commit
  fresh; git -C "$R" config --unset breakingb.requireNoreplyEmail
  git -C "$R" config user.email "$((123 * 100 + 45))+${u}@users.noreply.github.com.example"
  put a.txt "owner: $u"; stage a.txt
  check "identity contributor: malformed no-reply address does not exempt the username" block commit

  # ----- secrets and the scanner -----------------------------------------
  fresh; put config.txt "token = $secret"; stage config.txt
  NEVER_SAY="$secret"; check "gitleaks: test secret blocked" block commit
  mkdir -p "$W/stub-old"
  printf '#!/bin/sh\necho 8.0.0\n' > "$W/stub-old/gitleaks"; chmod +x "$W/stub-old/gitleaks"
  fresh; put a.txt "x"; stage a.txt
  MUST_SAY="not the pinned version"; check "gitleaks: a different native version blocks" block env PATH="$W/stub-old:$PATH" git commit -q -m "test: x"
  # PATH without gitleaks and docker: link everything else.
  local nogl="$W/nogl" d e
  mkdir -p "$nogl"
  IFS=: read -r -a pdirs <<< "$PATH"
  for d in "${pdirs[@]}"; do
    [ -d "$d" ] || continue
    for e in "$d"/*; do
      [ -x "$e" ] && [ ! -d "$e" ] || continue
      case "${e##*/}" in gitleaks|docker) continue ;; esac
      [ -e "$nogl/${e##*/}" ] || ln -s "$e" "$nogl/${e##*/}"
    done
  done
  fresh; put a.txt "x"; stage a.txt
  MUST_SAY="gitleaks is not installed and Docker is not available"
  check "gitleaks: blocked when gitleaks and Docker are both unavailable" block env PATH="$nogl" git commit -q -m "test: x"
  mkdir -p "$W/stub-docker"
  printf '#!/bin/sh\nprintf "%%s\\n" "$*" >> "%s"\nexit 0\n' "$W/docker.log" > "$W/stub-docker/docker"; chmod +x "$W/stub-docker/docker"
  fresh; put a.txt "x"; stage a.txt
  MUST_SAY="pinned container image"
  check "gitleaks: Docker fallback runs" pass env PATH="$W/stub-docker:$nogl" GITLEAKS_IMAGE=evil.example/gitleaks:latest git commit -q -m "test: x"
  if grep -Fq -- "$image_hook" "$W/docker.log" && ! grep -Fq evil.example "$W/docker.log"; then
    echo "PASS gitleaks: an exported GITLEAKS_IMAGE does not change the fallback image"
  else
    echo "FAIL gitleaks: an exported GITLEAKS_IMAGE does not change the fallback image"
  fi
  if grep -Fq -- "--network none" "$W/docker.log" && grep -Fq -- "/scan:ro" "$W/docker.log" \
     && grep -Fq -- "--ignore-gitleaks-allow" "$W/docker.log" && ! grep -Fq -- "$R:" "$W/docker.log"; then
    echo "PASS gitleaks: the fallback has no network and mounts only the export, read-only"
  else
    echo "FAIL gitleaks: the fallback has no network and mounts only the export, read-only"
  fi
  # What gitleaks scans comes from the index, not the working tree.
  fresh; put config.txt "token = $secret # gitleaks"":allow"; stage config.txt
  check "gitleaks: an inline allow comment exempts nothing" block commit
  fresh; printf '[allowlist]\npaths = [".*"]\n' > "$R/.gitleaks.toml"; put config.txt "token = $secret"; stage config.txt
  check "gitleaks: an unstaged .gitleaks.toml allowlist does not count" block commit
  fresh; printf '%s\n' "config.txt:generic-api-key:1" "config.txt:github-pat:1" > "$R/.gitleaksignore"; put config.txt "token = $secret"; stage config.txt
  check "gitleaks: an unstaged .gitleaksignore does not count" block commit
  fresh; put .gitleaksignore "x"; stage .gitleaksignore
  check "files: a .gitleaksignore is blocked" block guard check-files.sh --staged
  fresh; printf '*.txt -diff\n' > "$R/.gitattributes"; mkdir -p "$R/.git/info"; printf '*.txt -diff\n' > "$R/.git/info/attributes"
  put config.txt "token = $secret"; stage config.txt
  check "gitleaks: attributes do not hide a staged file" block commit
  rm -f -- "$R/.git/info/attributes"
  fresh; put config.txt "x"; stage config.txt; quiet git -C "$R" commit -q -m "test: tracked"
  put config.txt "token = $secret"
  check "gitleaks: git commit -a (a separate index) is scanned" block git commit -q -a -m "test: x"

  # ----- a scan that cannot run blocks ------------------------------------
  mkdir -p "$W/stub-fail"
  printf '#!/bin/sh\nexit 3\n' > "$W/stub-fail/awk"; chmod +x "$W/stub-fail/awk"
  printf '#!/bin/sh\nexit 3\n' > "$W/stub-fail/jq"; chmod +x "$W/stub-fail/jq"
  fresh; put a.txt "x"; stage a.txt
  check "fail closed: CPT scan that cannot run (staged)" block env PATH="$W/stub-fail:$PATH" bash scripts/guards/check-cpt.sh --staged
  check "fail closed: personal scan that cannot run (staged)" block env PATH="$W/stub-fail:$PATH" bash scripts/guards/check-personal.sh --staged
  quiet git -C "$R" commit -q -m "test: x"
  check "fail closed: CPT scan that cannot run (commit mode)" block env PATH="$W/stub-fail:$PATH" bash scripts/guards/check-cpt.sh --commit HEAD
  check "fail closed: personal scan that cannot run (commit mode)" block env PATH="$W/stub-fail:$PATH" bash scripts/guards/check-personal.sh --commit HEAD

  # ----- commit messages ---------------------------------------------------
  local ai_msgs=(
    "AI co-author trailer|Co-Authored-By: Claude <noreply@""anthropic.com>"
    "Assisted-by trailer|Assisted-by: GitHub Copilot"
    "AI bot identity|Co-authored-by: devin-ai-integration[bot] <1+devin-ai-integration[bot]@users.noreply.github.com>"
    "Jules bot identity|Co-authored-by: google-labs-jules[bot] <2+google-labs-jules[bot]@users.noreply.github.com>"
    "Generated with line|🤖 Generated with [Claude Code](https://claude.com/claude-code)"
    "Generated by AI line|Generated by AI"
    "Claude Code session link|https://claude.ai/code/session_01AbCdEf"
    "Claude-Session trailer|Claude-Session: https://claude.ai/code/session_01AbCdEf"
    "Codex task link|https://chatgpt.com/codex/tasks/task_e_0123abcd"
  )
  for p in "${ai_msgs[@]}"; do
    printf 'feat: add a thing\n\n%s\n' "${p#*|}" > "$W/msg"
    fresh; put a.txt "x"; stage a.txt
    check "commit-msg opt-in true: ${p%%|*} blocked" block git commit -q -F "$W/msg"
    fresh; put a.txt "x"; stage a.txt
    check "commit-msg opt-in true + git -c false: ${p%%|*} blocked" block git -c breakingb.rejectAiAttribution=false commit -q -F "$W/msg"
    fresh; put a.txt "x"; stage a.txt
    check "commit-msg opt-in true + GIT_CONFIG_* false: ${p%%|*} blocked" block env GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=breakingb.rejectAiAttribution GIT_CONFIG_VALUE_0=false git commit -q -F "$W/msg"
    fresh; put a.txt "x"; stage a.txt
    check "commit-msg opt-in true + --config-env false: ${p%%|*} blocked" block env BBOFF=false git --config-env=breakingb.rejectAiAttribution=BBOFF commit -q -F "$W/msg"
    fresh; git -C "$R" config --unset breakingb.rejectAiAttribution; put a.txt "x"; stage a.txt
    check "commit-msg opt-in unset: ${p%%|*} passes" pass git commit -q -F "$W/msg"
    fresh; git -C "$R" config breakingb.rejectAiAttribution false; put a.txt "x"; stage a.txt
    check "commit-msg opt-in false: ${p%%|*} passes" pass git commit -q -F "$W/msg"
  done
  fresh; git -C "$R" config --unset breakingb.rejectAiAttribution; put a.txt "x"; stage a.txt
  check "commit-msg opt-in unset: non-Conventional subject still blocks" block git commit -q -m "added a thing"
  fresh; git -C "$R" config breakingb.rejectAiAttribution false; put a.txt "x"; stage a.txt
  check "commit-msg opt-in false: non-Conventional subject still blocks" block git commit -q -m "added a thing"
  # Long messages (pipes closed early must not change the result).
  { printf 'feat: a long message\n\n'; head -c 200000 /dev/zero | tr '\0' 'a' | fold -w 70; printf '\n'; } > "$W/msg"
  fresh; put a.txt "x"; stage a.txt
  check "commit-msg allowed: a clean 200 KB message" pass git commit -q -F "$W/msg"
  printf 'Co-Authored-By: Claude <noreply@%s>\n' "anthropic.com" >> "$W/msg"
  fresh; put a.txt "x"; stage a.txt
  check "commit-msg: AI trailer after 200 KB blocked" block git commit -q -F "$W/msg"
  check "commit-msg: AI trailer after 200 KB blocked (message file)" block bash scripts/guards/check-commit-msg.sh "$W/msg"
  # The hook sees the message before git's cleanup.
  printf 'feat: x\n# Co-Authored-By: Claude <noreply@%s>\n' "anthropic.com" > "$W/msg"
  check "commit-msg: attribution on a comment line blocked (verbatim cleanup would keep it)" block bash scripts/guards/check-commit-msg.sh "$W/msg"
  printf 'feat: x\n# ------------------------ >8 ------------------------\nCo-Authored-By: Claude <noreply@%s>\n' "anthropic.com" > "$W/msg"
  check "commit-msg: a trailer below a scissors line blocked (-F keeps it)" block bash scripts/guards/check-commit-msg.sh "$W/msg"
  fresh; put a.txt "x"; stage a.txt
  check "commit-msg: a trailer below a scissors line blocked in a real commit" block git commit -q -F "$W/msg"
  fresh; printf 'Co-Authored-By: Claude <noreply@%s>\n' "anthropic.com" > "$R/v.txt"; stage v.txt
  { printf 'feat: x\n# ------------------------ >8 ------------------------\n# Do not modify or remove the line above.\n'; git -C "$R" diff --cached --no-color; } > "$W/msg"
  check "commit-msg allowed: the staged diff below the scissors line (git commit -v)" pass bash scripts/guards/check-commit-msg.sh "$W/msg"
  mkdir -p "$W/stub-grep2"
  printf '#!/bin/sh\nexit 2\n' > "$W/stub-grep2/grep"; chmod +x "$W/stub-grep2/grep"
  printf 'feat: x\n' > "$W/msg"
  MUST_SAY="could not run"
  check "fail closed: commit-msg check whose grep fails" block env PATH="$W/stub-grep2:$PATH" bash scripts/guards/check-commit-msg.sh "$W/msg"
  # The checks that run are the ones the commit records.
  fresh; put a.txt "x"; stage a.txt; printf '\nexit 0\n' >> "$R/scripts/guards/check-cpt.sh"
  MUST_SAY="differs from its staged version"
  check "hook: an unstaged change to a guard script blocks" block commit
  fresh; put a.txt "x"; stage a.txt; printf '\n# changed\n' >> "$R/.githooks/commit-msg"
  MUST_SAY="differs from its staged version"
  check "hook: an unstaged change to a hook blocks" block commit
  fresh; put a.txt "x"; stage a.txt; printf '\n# changed\n' >> "$R/scripts/guards/check-commit-msg.sh"
  MUST_SAY="differs from its staged version"
  check "hook: an unstaged change to the commit-message check blocks" block commit
  printf '# a comment\n\nfeat: x\n' > "$W/msg"
  check "commit-msg: a comment line before the subject blocked (-F keeps it as the subject)" block bash scripts/guards/check-commit-msg.sh "$W/msg"
  fresh; git -C "$R" config breakingb.rejectAiAttribution maybe; put a.txt "x"; stage a.txt
  MUST_SAY="not a valid boolean"; check "commit-msg: malformed opt-in blocks" block commit
  fresh; put a.txt "x"; stage a.txt
  check "commit-msg: non-Conventional subject blocked" block git commit -q -m "Update stuff"
  fresh; put a.txt "x"; stage a.txt
  check "commit-msg: Merge subject outside a merge blocked" block git commit -q -m "Merge branch 'x' into main"
  for msg in "feat: add DMEPOS rental pricing" "checkpoint: D1 repository and guards"; do
    fresh; put a.txt "x"; stage a.txt
    check "commit-msg allowed: $msg" pass git commit -q -m "$msg"
  done
  for msg in "Co-authored-by: Devin Smith <devin@example.com>" "Co-authored-by: Jules Verne <jules@example.com>" "Fix rounding in AI-generated output from the explainer; generated summaries now cite sources."; do
    printf 'fix: rounding\n\n%s\n' "$msg" > "$W/msg"
    fresh; put a.txt "x"; stage a.txt
    check "commit-msg allowed (opt-in true): ${msg:0:40}" pass git commit -q -F "$W/msg"
  done
  fresh
  git -C "$R" switch -q -c side2; put s.txt "x"; stage s.txt; quiet git -C "$R" commit -q -m "test: side"
  git -C "$R" switch -q main; put m.txt "x"; stage m.txt; quiet git -C "$R" commit -q -m "test: main"
  check "commit-msg allowed: git-generated merge commit" pass git merge -q --no-ff --no-edit side2
  git -C "$R" branch -q -D side2 >/dev/null 2>&1
  fresh; put r.txt "x"; stage r.txt; quiet git -C "$R" commit -q -m "test: to revert"
  check "commit-msg allowed: Revert \"<subject>\"" pass git revert --no-edit HEAD

  # ----- existing-commit mode (CI) -----------------------------------------
  # CI checks commits made anywhere, so these run in a repository with no
  # hooks installed, as a contributor's clone may be.
  local P="$W/plain"
  mkdir -p "$P/scripts"
  git init -q -b main "$P"
  R="$P"; strict_identity
  cp -R "$SRC/scripts/guards" "$P/scripts/guards"
  cp "$SRC/.gitignore" "$SRC/.personal-info-allow" "$P/"
  git -C "$P" add -A; git -C "$P" commit -q -m "chore: root"
  local root_sha; root_sha="$(git -C "$P" rev-parse HEAD)"
  check "ci mode: root commit passes every check" pass sh -c 'for s in check-files.sh check-cpt.sh check-personal.sh check-commit-msg.sh; do bash "scripts/guards/$s" --commit "$1" || exit 1; done' sh "$root_sha"
  put a.json "{\"code\": \"$c5\"}"; stage a.json; git -C "$P" commit -q -m "test: add"
  local add_sha; add_sha="$(git -C "$P" rev-parse HEAD)"
  git -C "$P" rm -q a.json; git -C "$P" commit -q -m "test: remove"
  check "ci mode: net diff is clean" pass sh -c 'git diff --quiet "$1" HEAD' sh "$root_sha"
  NEVER_SAY="$c5"; check "ci mode: CPT added in one commit and removed later is found" block bash scripts/guards/check-cpt.sh --commit "$add_sha" HEAD
  put .env "x"; stage_force .env; git -C "$P" commit -q -m "test: env"
  check "ci mode: forbidden file found" block bash scripts/guards/check-files.sh --commit HEAD
  put n.txt "contact $pemail"; stage n.txt; git -C "$P" commit -q -m "test: n"
  check "ci mode: personal information found" block bash scripts/guards/check-personal.sh --commit HEAD
  put b.txt "x"; stage b.txt; git -C "$P" commit -q -m "Update stuff"
  check "ci mode: non-Conventional subject found" block bash scripts/guards/check-commit-msg.sh --commit HEAD
  git -C "$P" switch -q -c side "$root_sha"; put s.txt "x"; stage s.txt; git -C "$P" commit -q -m "test: side"
  git -C "$P" switch -q main; git -C "$P" merge -q --no-ff --no-edit side
  check "ci mode: git-generated merge subject passes" pass bash scripts/guards/check-commit-msg.sh --commit HEAD
  check "ci mode: merge diffed against its first parent" pass bash scripts/guards/check-cpt.sh --commit HEAD
  printf 'feat: x\n\nCo-Authored-By: Claude <noreply@%s>\n' "anthropic.com" > "$W/msg"
  put c.txt "x"; stage c.txt; git -C "$P" commit -q -F "$W/msg"
  git -C "$P" config --unset breakingb.rejectAiAttribution
  check "ci mode: attribution is the committer's choice without the opt-in" pass bash scripts/guards/check-commit-msg.sh --commit HEAD
  git -C "$P" config breakingb.rejectAiAttribution true
  { printf 'feat: a long message\n\n'; head -c 200000 /dev/zero | tr '\0' 'a' | fold -w 70; printf '\nCo-Authored-By: Claude <noreply@%s>\n' "anthropic.com"; } > "$W/msg"
  put d.txt "x"; stage d.txt; git -C "$P" commit -q -F "$W/msg"
  check "ci mode: AI trailer after 200 KB found (opt-in true)" block bash scripts/guards/check-commit-msg.sh --commit HEAD
  printf '*.json -diff\n' > "$P/.gitattributes"; git -C "$P" config diff.external /bin/true
  put e.json "{\"code\": \"$c5\"}"; stage e.json; git -C "$P" commit -q -m "test: e"
  check "ci mode: CPT found despite attributes and an external diff" block bash scripts/guards/check-cpt.sh --commit HEAD
  put f.json "contact $pemail"; stage f.json; git -C "$P" commit -q -m "test: f"
  check "ci mode: personal information found despite attributes and an external diff" block bash scripts/guards/check-personal.sh --commit HEAD
  R="$W/repo"

  # ----- host-run configuration ------------------------------------------
  local FX
  mkdir -p "$W/fx/chart-ok/templates" "$W/fx/chart-lookup/templates" "$W/fx/chart-rand/templates" "$W/fx/chart-hook/templates"
  FX="$(cd -- "$W/fx" && pwd -P)"
  # Every fixture a case names must exist and be non-empty: a broken
  # fixture would otherwise test nothing.
  hc() {
    local a
    for a in "$@"; do
      case "$a" in "$FX"/*) [ -s "$a" ] || [ -d "$a" ] || die "fixture missing or empty: $a" ;; esac
    done
    bash "$R/scripts/guards/check-host-config.sh" --repo-root "$FX" "$@"
  }
  cat > "$FX/dc-ok.json" <<'EOF'
{
  "name": "ok",
  "build": { "dockerfile": "Dockerfile" },
  "remoteUser": "vscode",
  "mounts": ["source=claude-config,target=/home/vscode/.claude,type=volume"],
  "workspaceMount": "source=${localWorkspaceFolder},target=/workspaces/x,type=bind",
  "runArgs": ["--init"]
}
EOF
  printf '{"privileged": true}\n' > "$FX/dc-priv.json"
  printf '{"runArgs": ["--privileged"]}\n' > "$FX/dc-priv-arg.json"
  printf '{"mounts": ["source=/var/run/docker.sock,target=/var/run/docker.sock,type=bind"]}\n' > "$FX/dc-sock.json"
  cat > "$FX/dc-home.json" <<'EOF'
{"mounts": [{"source": "${localEnv:HOME}/.ssh", "target": "/home/vscode/.ssh", "type": "bind"}]}
EOF
  printf '{"runArgs": ["--network=host"]}\n' > "$FX/dc-net.json"
  printf '{"runArgs": ["--network", "host"]}\n' > "$FX/dc-net2.json"
  printf '{"capAdd": ["SYS_ADMIN"]}\n' > "$FX/dc-cap.json"
  printf '{"features": {"ghcr.io/devcontainers/features/docker-in-docker:2": {}}}\n' > "$FX/dc-dind.json"
  printf '{"runArgs": ["-p8080:80"]}\n' > "$FX/dc-publish.json"
  printf '{"runArgs": ["--publish", "8080:80"]}\n' > "$FX/dc-publish2.json"
  printf '{"appPort": [3000]}\n' > "$FX/dc-appport.json"
  printf '{"runArgs": ["-v/etc:/x"]}\n' > "$FX/dc-vattached.json"
  printf '{"runArgs": ["-p127.0.0.1:8080:80"], "appPort": "127.0.0.1:4000:4000"}\n' > "$FX/dc-ports-ok.json"
  R="$W/repo"
  check "host-config allowed: clean devcontainer.json" pass hc --devcontainer "$FX/dc-ok.json"
  for f in priv priv-arg sock home net net2 cap dind publish publish2 appport vattached; do
    check "host-config blocked: devcontainer $f" block hc --devcontainer "$FX/dc-$f.json"
  done
  check "host-config allowed: devcontainer ports on loopback" pass hc --devcontainer "$FX/dc-ports-ok.json"

  jq -n --arg root "$FX" '{services: {app: {image: "x", volumes: [{type: "bind", source: ($root + "/data"), target: "/data"}, {type: "volume", source: "db", target: "/db"}], ports: [{target: 80, published: "8080", host_ip: "127.0.0.1"}]}}, volumes: {db: {}}}' > "$FX/compose-ok.json"
  jq -n '{services: {app: {image: "x", privileged: true}}}' > "$FX/compose-priv.json"
  jq -n '{services: {app: {image: "x", volumes: [{type: "bind", source: "/var/run/docker.sock", target: "/var/run/docker.sock"}]}}}' > "$FX/compose-sock.json"
  jq -n '{services: {app: {image: "x", volumes: [{type: "bind", source: "/etc", target: "/host-etc"}]}}}' > "$FX/compose-home.json"
  jq -n '{services: {app: {image: "x", network_mode: "host"}}}' > "$FX/compose-net.json"
  jq -n '{services: {app: {image: "x", cap_add: ["NET_ADMIN"]}}}' > "$FX/compose-cap.json"
  jq -n '{services: {app: {image: "x", ports: [{target: 80, published: "8080"}]}}}' > "$FX/compose-port.json"
  jq -n '{services: {app: {image: "x", ports: [{target: 80, protocol: "tcp"}]}}}' > "$FX/compose-port-random.json"
  jq -n '{services: {app: {image: "x", networks: {n: null}}}, networks: {n: {name: "host", external: true}}}' > "$FX/compose-net-named.json"
  jq -n '{services: {app: {image: "x", env_file: [{path: "/etc/app.env", required: true}]}}}' > "$FX/compose-envfile.json"
  jq -n '{services: {app: {build: {context: "/opt/elsewhere"}}}}' > "$FX/compose-context.json"
  jq -n --arg root "$FX" '{services: {app: {build: {context: ($root + "/app"), additional_contexts: {base: "docker-image://alpine:3"}}, env_file: [{path: ($root + "/.env.example")}]}}}' > "$FX/compose-build-ok.json"
  check "host-config allowed: clean Compose configuration" pass hc --compose-json "$FX/compose-ok.json"
  check "host-config allowed: Compose build and env_file inside the repository" pass hc --compose-json "$FX/compose-build-ok.json"
  for f in priv sock home net cap port port-random net-named envfile context; do
    check "host-config blocked: Compose $f" block hc --compose-json "$FX/compose-$f.json"
  done
  # --compose renders with docker compose: a stub records the arguments
  # and returns the privileged configuration when the default override
  # file is among them.
  mkdir -p "$FX/cmp" "$W/stub-compose"
  printf 'services:\n  app:\n    image: x\n' > "$FX/cmp/compose.yaml"
  printf 'services:\n  app:\n    privileged: true\n' > "$FX/cmp/compose.override.yaml"
  cat > "$W/stub-compose/docker" <<EOF
#!/bin/sh
printf '%s\n' "\$*" > "$W/compose.log"
case "\$*" in *compose.override.yaml*) cat "$FX/compose-priv.json" ;; *) cat "$FX/compose-ok.json" ;; esac
EOF
  chmod +x "$W/stub-compose/docker"
  MUST_SAY="privileged container"
  check "host-config blocked: --compose merges the default override file" block env PATH="$W/stub-compose:$PATH" bash "$R/scripts/guards/check-host-config.sh" --repo-root "$FX" --compose "$FX/cmp/compose.yaml"
  if grep -Fq -- "--profile *" "$W/compose.log"; then
    echo "PASS host-config: --compose renders every profile"
  else
    echo "FAIL host-config: --compose renders every profile"
  fi
  # Compose reads env_file files while rendering and drops their paths,
  # so the paths are checked in the source first, and nothing renders.
  mkdir -p "$FX/cmp-env"
  printf 'services:\n  app:\n    image: x\n    env_file: /etc/app.env\n' > "$FX/cmp-env/compose.yaml"
  rm -f "$W/compose.log"
  MUST_SAY="env_file"
  check "host-config blocked: --compose checks env_file paths before rendering" block env PATH="$W/stub-compose:$PATH" bash "$R/scripts/guards/check-host-config.sh" --repo-root "$FX" --compose "$FX/cmp-env/compose.yaml"
  if [ ! -e "$W/compose.log" ]; then
    echo "PASS host-config: an env_file outside the repository stops the check before docker compose config"
  else
    echo "FAIL host-config: an env_file outside the repository stops the check before docker compose config"
  fi
  printf 'services:\n  app:\n    image: x\n    env_file:\n      - path: ../../../outside.env\n' > "$FX/cmp-env/compose.rel.yaml"
  MUST_SAY="env_file"
  check "host-config blocked: --compose-source env_file leaving the repository" block hc --compose-source "$FX/cmp-env/compose.rel.yaml"
  printf 'services:\n  app:\n    image: x\n    env_file: [app.env, {path: sub/other.env, required: false}]\n' > "$FX/cmp-env/compose.ok.yaml"
  check "host-config allowed: --compose-source env_file inside the repository" pass hc --compose-source "$FX/cmp-env/compose.ok.yaml"
  # Discovery (no inputs): every host-run file in the repository.
  local D="$W/disc"
  git init -q "$D"; mkdir -p "$D/.devcontainer"
  printf '{"privileged": true}\n' > "$D/.devcontainer/devcontainer.json"
  MUST_SAY="privileged container"
  check "host-config discovery finds .devcontainer/devcontainer.json" block bash "$R/scripts/guards/check-host-config.sh" --repo-root "$D"
  printf '{"name": "ok"}\n' > "$D/.devcontainer/devcontainer.json"
  check "host-config discovery passes a clean repository" pass bash "$R/scripts/guards/check-host-config.sh" --repo-root "$D"
  # A chart that needs deployment values renders with each of its tests'
  # values files; one of them breaking Restricted blocks.
  mkdir -p "$D/chart/templates" "$D/chart/tests"
  printf 'apiVersion: v2\nname: needs-values\nversion: 0.1.0\n' > "$D/chart/Chart.yaml"
  printf 'apiVersion: v1\nkind: Pod\nmetadata:\n  name: {{ required "name is required" .Values.name }}\nspec:\n  hostNetwork: {{ .Values.hostNetwork | default false }}\n  securityContext:\n    runAsNonRoot: true\n    seccompProfile:\n      type: RuntimeDefault\n  containers:\n    - name: c\n      image: x\n      securityContext:\n        allowPrivilegeEscalation: false\n        capabilities:\n          drop: [ALL]\n' > "$D/chart/templates/pod.yaml"
  printf 'name: a\n' > "$D/chart/tests/values-a.yaml"
  check "host-config discovery renders a chart with its tests' values files" pass bash "$R/scripts/guards/check-host-config.sh" --repo-root "$D"
  printf 'name: b\nhostNetwork: true\n' > "$D/chart/tests/values-b.yaml"
  MUST_SAY="host networking"
  check "host-config discovery checks a chart with every tests values file" block bash "$R/scripts/guards/check-host-config.sh" --repo-root "$D"
  rm -rf "$D/chart"
  mkdir -p "$W/nogit/.devcontainer"
  printf '{"privileged": true}\n' > "$W/nogit/.devcontainer/devcontainer.json"
  MUST_SAY="could not run"
  check "fail closed: host-config discovery outside a git repository" block env GIT_CEILING_DIRECTORIES="$W" bash "$R/scripts/guards/check-host-config.sh" --repo-root "$W/nogit"
  printf '{"initializeCommand": "echo hi"}\n' > "$FX/dc-init.json"
  MUST_SAY="command run on the host"
  check "host-config blocked: devcontainer initializeCommand" block hc --devcontainer "$FX/dc-init.json"
  printf '{"dockerComposeFile": "cmp/compose.yaml", "service": "app"}\n' > "$FX/dc-compose.json"
  MUST_SAY="privileged container"
  check "host-config blocked: a dev container's Compose file is checked" block env PATH="$W/stub-compose:$PATH" bash "$R/scripts/guards/check-host-config.sh" --repo-root "$FX" --devcontainer "$FX/dc-compose.json"

  local pod_ok='      securityContext:
        runAsNonRoot: true
        seccompProfile:
          type: RuntimeDefault
      containers:
        - name: web
          image: example.invalid/web:1
          securityContext:
            allowPrivilegeEscalation: false
            capabilities:
              drop: [ALL]
          ports:
            - containerPort: 8080
      volumes:
        - name: tmp
          emptyDir: {}'
  printf 'apiVersion: apps/v1\nkind: Deployment\nmetadata:\n  name: web\nspec:\n  template:\n    spec:\n%s\n' "$pod_ok" > "$FX/k8s-ok.yaml"
  printf 'apiVersion: v1\nkind: Pod\nmetadata:\n  name: p\nspec:\n  containers:\n    - name: c\n      image: x\n      securityContext:\n        privileged: true\n' > "$FX/k8s-priv.yaml"
  printf 'apiVersion: v1\nkind: Pod\nmetadata:\n  name: p\nspec:\n  containers:\n    - name: c\n      image: x\n' > "$FX/k8s-plain.yaml"
  printf 'apiVersion: batch/v1\nkind: Job\nmetadata:\n  name: migrate\n  annotations:\n    helm.sh/hook: pre-install\nspec:\n  template:\n    spec:\n      containers:\n        - name: m\n          image: x\n' > "$FX/k8s-hook.yaml"
  sed 's/^      securityContext:$/      hostNetwork: true\n      securityContext:/' "$FX/k8s-ok.yaml" > "$FX/k8s-net.yaml"
  sed 's/^          emptyDir: {}$/          hostPath:\n            path: \/var\/run/' "$FX/k8s-ok.yaml" > "$FX/k8s-hostpath.yaml"
  check "host-config allowed: restricted Deployment" pass hc --manifests "$FX/k8s-ok.yaml"
  check "fail closed: host-config check that cannot run" block env PATH="$W/stub-fail:$PATH" bash "$R/scripts/guards/check-host-config.sh" --repo-root "$FX" --manifests "$FX/k8s-ok.yaml"
  printf 'apiVersion: keda.sh/v1alpha1\nkind: ScaledJob\nmetadata:\n  name: requests\nspec:\n  jobTargetRef:\n    template:\n      spec:\n        containers:\n          - name: c\n            image: x\n            securityContext:\n              privileged: true\n' > "$FX/k8s-scaledjob.yaml"
  for f in priv plain hook net hostpath scaledjob; do
    check "host-config blocked: manifest $f" block hc --manifests "$FX/k8s-$f.yaml"
  done

  local ch
  for ch in chart-ok chart-lookup chart-rand chart-hook; do
    printf 'apiVersion: v2\nname: %s\nversion: 0.1.0\n' "$ch" > "$FX/$ch/Chart.yaml"
    printf 'apiVersion: apps/v1\nkind: Deployment\nmetadata:\n  name: {{ .Release.Name }}-web\nspec:\n  template:\n    spec:\n%s\n' "$pod_ok" > "$FX/$ch/templates/deployment.yaml"
  done
  # The lookup fixture renders (lookup returns an empty map in helm
  # template), so only the template scan can block it.
  printf 'apiVersion: v1\nkind: ConfigMap\nmetadata:\n  name: x\ndata:\n  a: {{ lookup "v1" "Namespace" "" "default" | toJson | quote }}\n' > "$FX/chart-lookup/templates/cm.yaml"
  # A large helpers file: the scan must not stop reading early.
  mkdir -p "$FX/chart-big/templates"
  cp "$FX/chart-ok/templates/deployment.yaml" "$FX/chart-big/templates/"
  printf 'apiVersion: v2\nname: chart-big\nversion: 0.1.0\n' > "$FX/chart-big/Chart.yaml"
  { printf '{{- define "big.ns" -}}{{ lookup "v1" "Namespace" "" "default" | toJson }}{{- end -}}\n'
    for i in $(seq 1 1500); do printf '{{/* filler line %s for a large helpers file */}}\n' "$i"; done; } > "$FX/chart-big/templates/_helpers.tpl"
  printf 'apiVersion: v1\nkind: ConfigMap\nmetadata:\n  name: x\ndata:\n  a: {{ randAlphaNum 16 | quote }}\n' > "$FX/chart-rand/templates/cm.yaml"
  printf 'apiVersion: batch/v1\nkind: Job\nmetadata:\n  name: {{ .Release.Name }}-migrate\n  annotations:\n    "helm.sh/hook": pre-install,pre-upgrade\nspec:\n  template:\n    spec:\n      restartPolicy: Never\n      containers:\n        - name: m\n          image: x\n' > "$FX/chart-hook/templates/job.yaml"
  check "host-config allowed: clean Helm chart (install and upgrade)" pass hc --helm-chart "$FX/chart-ok"
  MUST_SAY="differs between check and install"
  check "host-config blocked: Helm template using lookup" block hc --helm-chart "$FX/chart-lookup"
  MUST_SAY="differs between check and install"
  check "host-config blocked: lookup at the top of a large helpers file" block hc --helm-chart "$FX/chart-big"
  mkdir -p "$FX/chart-json/templates"
  cp "$FX/chart-ok/templates/deployment.yaml" "$FX/chart-json/templates/"
  printf 'apiVersion: v2\nname: chart-json\nversion: 0.1.0\n' > "$FX/chart-json/Chart.yaml"
  printf '{"apiVersion": "v1", "kind": "ConfigMap", "metadata": {"name": "x"}, "data": {"a": {{ randAlphaNum 8 | quote }}}}\n' > "$FX/chart-json/templates/cm.json"
  MUST_SAY="differs between check and install"
  check "host-config blocked: random function in a template with another extension" block hc --helm-chart "$FX/chart-json"
  MUST_SAY="differs between check and install"
  check "host-config blocked: Helm template using a random function" block hc --helm-chart "$FX/chart-rand"
  MUST_SAY="pre-install|Job/"
  check "host-config blocked: Helm hook Job breaking Restricted" block hc --helm-chart "$FX/chart-hook"

  printf 'kind: Cluster\napiVersion: kind.x-k8s.io/v1alpha4\nnodes:\n  - role: control-plane\n    extraMounts:\n      - hostPath: %s/data\n        containerPath: /data\n    extraPortMappings:\n      - containerPort: 80\n        hostPort: 8080\n        listenAddress: 127.0.0.1\n' "$FX" > "$FX/kind-ok.yaml"
  printf 'kind: Cluster\napiVersion: kind.x-k8s.io/v1alpha4\nnodes:\n  - role: control-plane\n    extraMounts:\n      - hostPath: /etc\n        containerPath: /host-etc\n' > "$FX/kind-home.yaml"
  printf 'kind: Cluster\napiVersion: kind.x-k8s.io/v1alpha4\nnodes:\n  - role: control-plane\n    extraMounts:\n      - hostPath: /var/run/docker.sock\n        containerPath: /var/run/docker.sock\n' > "$FX/kind-sock.yaml"
  check "host-config allowed: kind configuration" pass hc --kind "$FX/kind-ok.yaml"
  check "host-config blocked: kind host path outside the repository" block hc --kind "$FX/kind-home.yaml"
  check "host-config blocked: kind Docker socket mount" block hc --kind "$FX/kind-sock.yaml"

  # ----- Claude Code Bash guard (.claude/hooks/guard-bash.js) ---------------
  bashguard() { jq -n --arg c "$1" '{tool_name: "Bash", tool_input: {command: $c}}' | node "$SRC/.claude/hooks/guard-bash.js"; }
  local nv="--no-""verify" hp="core.""hooksPath"
  local bg_block=(
    "git commit -m x $nv"
    "git commit ${nv%fy} -m x"
    "git commit -n -m x"
    "git commit -nm x"
    "git -c $hp=/dev/null commit -m x"
    "git config ${hp^^} x"
    "git commit-tree HEAD^{tree} -m x"
    "git update-ref refs/heads/main HEAD"
    "rm -rf .githooks"
    "chmod -x .githooks/pre-commit"
    "chmod 644 .githooks/commit-msg"
    "bash -c \"rm .githooks/pre-commit\""
    "/bin/rm .githooks/commit-msg"
    "mv .githooks/pre-commit /tmp/x"
    "echo x > .githooks/pre-commit"
    "git push origin main"
    "git -C . push"
    "cd x && git push"
    "git -C ../stash push"
    "git -c alias.p=push p"
    "git config alias.p push"
    "git -C . remote add origin https://example.invalid/x.git"
    "git remote set-url origin https://example.invalid/x.git"
    "chmod 000 .githooks/pre-commit +x"
    "chmod +x .githooks/pre-commit && chmod 600 .githooks/commit-msg"
    "cp /dev/null .githooks/pre-commit"
    "printf x | tee .githooks/pre-commit"
    "ln -sf /bin/true .githooks/pre-commit"
    "sed -i s/x/y/ .githooks/pre-commit"
    "find .githooks -delete"
    "find .githooks -type f -exec rm {} +"
    "git -C stash push"
    "git send-pack https://example.invalid/x.git main"
    "git remote -v add origin https://example.invalid/x.git"
    "git config remote.o2.url https://example.invalid/x.git"
    "git merge --ff-only stash@{0}"
    "git cherry-pick 'stash@{0}^2'"
    "git cherry-pick refs/stash"
    "git switch -c x stash@{0}"
    "git am fix.patch"
  )
  for c in "${bg_block[@]}"; do
    check "bash guard blocks: $c" block bashguard "$c"
  done
  check "bash guard blocks: unparseable input" block sh -c 'printf "not json" | node "$1"' sh "$SRC/.claude/hooks/guard-bash.js"
  local bg_pass=(
    "git status"
    "git log -n 5"
    "git commit -m \"feat: add a thing\""
    "git stash push -m wip"
    "git config --get $hp"
    "git rev-parse --git-path hooks"
    "chmod +x .githooks/*"
    "chmod -R u+x .githooks scripts"
    "sed -n 1,5p .githooks/pre-commit"
    "find .githooks -type f"
    "git remote -v"
    "git stash pop"
    "git stash show -p stash@{0}"
    "git commit -m \"docs: I am done\""
    "docker run --rm -v \"\$PWD/.githooks:/h:ro\" alpine ls /h"
  )
  for c in "${bg_pass[@]}"; do
    check "bash guard allows: $c" pass bashguard "$c"
  done

  # ----- the full starter repository commits cleanly ---------------------
  local S="$W/starter"
  mkdir -p "$S"
  git init -q -b main "$S"
  R="$S"; strict_identity
  while IFS= read -r -d '' f; do
    # Sandbox stubs (character devices) and other non-regular files are
    # never copied.
    [ -f "$SRC/$f" ] && [ ! -L "$SRC/$f" ] || continue
    mkdir -p -- "$S/$(dirname -- "$f")"
    cp -p -- "$SRC/$f" "$S/$f"
  done < <(git -C "$SRC" ls-files -z --cached --others --exclude-standard)
  cp "$S/.githooks/"* "$S/.git/hooks/"
  git -C "$S" add -A
  MSG="checkpoint: starter"
  check "starter repository commits cleanly" pass commit
  MSG=""
  R="$W/repo"
}

# ---------------------------------------------------------------------
# Shared pins agree
# ---------------------------------------------------------------------
pins() {
  local v ok=1
  v="$(sed -n 's/^GITLEAKS_VERSION="\(.*\)"$/\1/p' "$SRC/scripts/dev/install-gitleaks.sh")"
  [ "$v" = "$pin_hook" ] || { echo "FAIL pins: install-gitleaks.sh has $v, the hook has $pin_hook"; ok=0; }
  if [ -d "$SRC/.devcontainer" ]; then
    v="$(sed -n 's/^ARG GITLEAKS_VERSION=\(.*\)$/\1/p' "$SRC/.devcontainer/Dockerfile")"
    [ "$v" = "$pin_hook" ] || { echo "FAIL pins: .devcontainer/Dockerfile has '$v', the hook has $pin_hook"; ok=0; }
  fi
  if [ -d "$SRC/.github/workflows" ]; then
    v="$(sed -n 's/^ *GITLEAKS_VERSION: *"\{0,1\}\([0-9.]*\)"\{0,1\} *$/\1/p' "$SRC/.github/workflows/guards.yml" | head -n 1)"
    [ "$v" = "$pin_hook" ] || { echo "FAIL pins: .github/workflows/guards.yml has '$v', the hook has $pin_hook"; ok=0; }
  fi
  [ "$ok" -eq 1 ] && echo "PASS pins: gitleaks $pin_hook agrees everywhere"
}

# ---------------------------------------------------------------------
# Run once per awk implementation, all at the same time: each suite
# writes only under its own directory.
# ---------------------------------------------------------------------
awks=()
for a in mawk gawk; do command -v "$a" >/dev/null 2>&1 && awks+=("$a"); done
if command -v busybox >/dev/null 2>&1 && busybox awk 'BEGIN{}' 2>/dev/null; then awks+=(busybox); fi
[ "${#awks[@]}" -gt 0 ] || die "no awk implementation found (mawk, gawk or busybox)"

status=0
pins > "$TOP/pins.out"
cat "$TOP/pins.out"
grep -q '^FAIL' "$TOP/pins.out" && status=1

pids=()
# Background suites ignore Ctrl+C, so stop them here.
trap 'kill "${pids[@]}" 2>/dev/null; wait; exit 130' INT TERM
for a in "${awks[@]}"; do
  shim="$TOP/awk-$a"
  mkdir -p "$shim"
  if [ "$a" = busybox ]; then
    printf '#!/bin/sh\nexec busybox awk "$@"\n' > "$shim/awk"
    chmod +x "$shim/awk"
  else
    ln -s "$(command -v "$a")" "$shim/awk"
  fi
  PATH="$shim:$BASE_PATH" suite "$TOP/run-$a" > "$TOP/result-$a.txt" &
  pids+=("$!")
done
echo "running ${#awks[@]} suites at the same time (${awks[*]}); results print as they finish"

first=""
for i in "${!awks[@]}"; do
  a="${awks[$i]}"
  suite_rc=0
  wait "${pids[$i]}" || suite_rc=$?
  echo "== suite with awk = $a"
  if [ "$suite_rc" -ne 0 ]; then
    echo "FAIL the suite under $a stopped before its end (exit $suite_rc)"
    status=1
  fi
  grep -v '^      ' "$TOP/result-$a.txt" > "$TOP/summary-$a.txt"
  passed="$(grep -c '^PASS' "$TOP/summary-$a.txt")"
  failed="$(grep -c '^FAIL' "$TOP/summary-$a.txt")"
  grep -A 15 '^FAIL' "$TOP/result-$a.txt"
  echo "   $passed passed, $failed failed"
  [ "$failed" -eq 0 ] || status=1
  if [ -z "$first" ]; then
    first="$a"
  elif ! cmp -s "$TOP/summary-$first.txt" "$TOP/summary-$a.txt"; then
    echo "FAIL awk portability: results under $a differ from $first:"
    diff "$TOP/summary-$first.txt" "$TOP/summary-$a.txt" | head -n 20
    status=1
  fi
done

if [ "$status" -eq 0 ]; then
  echo "test-guards: all cases passed under: ${awks[*]}"
else
  echo "test-guards: FAILED"
fi
exit "$status"
