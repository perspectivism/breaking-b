#!/usr/bin/env bash
# =====================================================================
# Breaking B guard: commit messages.
#
# Usage:
#   check-commit-msg.sh <message-file>     the commit-msg hook
#   check-commit-msg.sh --commit <sha>...  existing commits (CI)
#
# 1. In a clone that opted in (breakingb.rejectAiAttribution=true in
#    .git/config), rejects AI attribution in commit messages from any
#    tool (Co-Authored-By trailers, "Generated with ..." lines, session
#    links). Elsewhere, including CI, attribution is the committer's
#    choice. The opt-in is read with git config --local, so per-command
#    overrides (git -c, GIT_CONFIG_* variables, --config-env) cannot
#    switch it off; a malformed value blocks.
# 2. Enforces Conventional Commits for the subject line, which drives
#    the changelog and release versioning. This applies to every clone.
#
# Exit 1 when blocked, 2 on a usage error.
# There is no supported bypass. Do not use --no-verify.
# =====================================================================
set -euo pipefail

red() { printf '\033[31m%s\033[0m\n' "$*" >&2; }
usage() { echo "Usage: $0 <message-file> | --commit <sha>..." >&2; exit 2; }

optin_rc=0
optin="$(git config --local --type=bool --get breakingb.rejectAiAttribution 2>/dev/null)" || optin_rc=$?
case "$optin_rc" in
  0) reject_ai="$optin" ;;
  1) reject_ai=false ;;
  *)
    red "BLOCKED: breakingb.rejectAiAttribution in .git/config is not a valid boolean or could not be read."
    red "Fix it:  git config --local breakingb.rejectAiAttribution true"
    exit 1
    ;;
esac

# AI tool names, matched as whole words. Names that are also common
# first names (Devin, Jules) are matched only in bot form, so human
# co-authors with those names pass. "Claude" stays listed: it is the
# primary agent here, so a human co-author named Claude is blocked too.
ai_tools='claude|anthropic|openai|codex|copilot|chatgpt|gpt-?[0-9]+[a-z]*|gemini|bard|cursor|aider|windsurf|codeium|tabnine|codewhisperer|amazon q|llm'
ai_bots='devin-ai[a-z-]*|(devin|jules)[^<>]*\[bot\]|google-labs-jules'

# Conventional Commits 1.0 types, plus the repository's own "checkpoint"
# type and a 100-character description limit (repository conventions).
# Exemptions: git-generated merge subjects only for a merge (MERGE_HEAD
# exists in the hook; two or more parents for an existing commit), and
# git's own 'Revert "<subject>"' form.
cc_re='^(feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert|checkpoint)(\([a-z0-9._/-]+\))?!?: .{1,100}$'
merge_re="^Merge (branch|branches|remote-tracking branch|tag|commit|pull request) "
revert_re='^Revert ".+"$'

# check_message <label> <is-merge 0|1> <body> [<subjects>]: returns 1
# if blocked. The attribution checks read <body>. Each line of
# <subjects> is a subject the commit may end up with, and each must pass
# (default: the first non-blank line of <body>).
# Here-strings, not pipes: a long message must not end a pipe early.
# matches <ERE> <text>: 0 if a line of <text> matches, 1 if none. Any
# other grep status (an invalid pattern, a grep without \b) stops the
# check with a block, so an error never reads as "no attribution".
matches() {
  local rc=0
  grep -Eiq -- "$1" <<<"$2" || rc=$?
  if [ "$rc" -gt 1 ]; then
    red "BLOCKED: the commit message check could not run (grep status $rc)."
    exit 1
  fi
  return "$rc"
}

check_message() {
  local label="$1" is_merge="$2" body="$3" subjects subject exempt failed=0
  subjects="${4-$(sed -n '/[^[:space:]]/{p;q;}' <<<"$body")}"

  if [ "$reject_ai" = true ]; then
    # Attribution trailers naming an AI tool or bot in the name or address.
    if matches "^[[:space:]]*(co-authored-by|assisted-by|generated-by):.*(\b(${ai_tools})\b|${ai_bots}|noreply@anthropic\.com)" "$body"; then
      red "BLOCKED${label}: AI co-author trailer found in commit message."
      failed=1
    fi

    # Attribution lines: a line that starts (after spaces, emoji or
    # punctuation) with "Generated/Written/Created with/by/using" and names
    # an AI tool or "AI" within the next few words. Ordinary prose about
    # AI-generated output, mid-sentence, passes.
    if matches "^[^[:alnum:]]*(generated|written|created|authored) (with|by|using)( [a-z-]+){0,3} \[?(${ai_tools}|ai|${ai_bots})\b" "$body"; then
      red "BLOCKED${label}: 'Generated with ...' AI attribution line found in commit message."
      failed=1
    fi

    # Session and task links for the agents this repository supports
    # (Claude Code: a Claude-Session trailer and claude.ai/code/<id> links;
    # Codex: links under chatgpt.com/codex) plus generic session trailers.
    if matches '^[[:space:]]*(claude|codex|ai)-(session|task):|claude\.ai/code|claude\.com/claude-code|chatgpt\.com/codex|🤖' "$body"; then
      red "BLOCKED${label}: AI session link or marker found in commit message."
      failed=1
    fi
  fi

  while IFS= read -r subject; do
    exempt=0
    if [[ "$subject" =~ $merge_re ]] && [ "$is_merge" -eq 1 ]; then exempt=1; fi
    if [[ "$subject" =~ $revert_re ]]; then exempt=1; fi
    if ! [[ "$subject" =~ $cc_re ]] && [ "$exempt" -eq 0 ]; then
      red "BLOCKED${label}: subject line is not a Conventional Commit:"
      red "  $subject"
      red "Expected e.g. 'feat(pricing): add DMEPOS rental pricing' or 'checkpoint: B4 complete'."
      failed=1
    fi
  done <<<"$subjects"
  return "$failed"
}

case "${1:-}" in
  "") usage ;;
  --commit)
    shift
    [ "$#" -ge 1 ] || usage
    failed=0
    for sha in "$@"; do
      sha="$(git rev-parse --verify -q "$sha^{commit}")" || { red "Not a commit: $sha"; exit 2; }
      is_merge=0
      if git rev-parse -q --verify "$sha^2" >/dev/null; then is_merge=1; fi
      if ! msg="$(git log -1 --format=%B "$sha")"; then
        red "BLOCKED: the message of commit ${sha:0:12} could not be read."
        failed=1
        continue
      fi
      check_message " [commit ${sha:0:12}]" "$is_merge" "$msg" || failed=1
    done
    exit "$failed"
    ;;
  -*) usage ;;
  *)
    [ "$#" -eq 1 ] || usage
    # The hook sees the message before git's cleanup and cannot know the
    # cleanup mode (strip for the editor and -v; whitespace for -m and
    # -F; verbatim on request). So:
    # - comment lines count for attribution (without the comment
    #   character), since whitespace and verbatim cleanup keep them;
    # - below a scissors line, git commit -v places the staged diff, which
    #   git drops; a line there is skipped only if it is a line of that
    #   diff (git diff --cached, plus git diff for -vv), so text added
    #   below a hand-written scissors line is still checked;
    # - the subject must pass under both cleanups: the first non-blank
    #   line, and the first non-blank line that is not a comment.
    # The comment character is core.commentChar when it is one character.
    is_merge=0
    if git rev-parse -q --verify MERGE_HEAD >/dev/null 2>&1; then is_merge=1; fi
    cchar="$(git config core.commentChar 2>/dev/null || true)"
    [ "${#cchar}" -eq 1 ] || cchar="#"
    tmpd="$(mktemp -d)" || { red "BLOCKED: no temporary directory."; exit 1; }
    trap 'rm -rf -- "${tmpd:?}"' EXIT
    if ! git diff --cached --no-color --no-ext-diff >"$tmpd/diff" \
       || ! git diff --no-color --no-ext-diff >>"$tmpd/diff" \
       || ! awk -v cc="$cchar" '
            FILENAME == ARGV[1] { staged[$0] = 1; next }
            !below && substr($0, 1, 1) == cc && substr($0, 2) ~ /^ -+ >8 -+$/ { below = 1; next }
            below && ($0 in staged) { next }
            { print (below ? "B" : "A") "\t" $0 }
          ' "$tmpd/diff" "$1" >"$tmpd/msg"; then
      red "BLOCKED: the commit message could not be read."
      exit 1
    fi
    if ! body="$(awk -v cc="$cchar" '{ l = substr($0, 3); if (substr(l, 1, 1) == cc) { l = substr(l, 2); sub(/^[ \t]+/, "", l) } print l }' "$tmpd/msg")" \
       || ! subjects="$(awk -v cc="$cchar" '
            /^A\t/ { l = substr($0, 3)
                      if (!s1 && l ~ /[^ \t]/) s1 = l
                      if (!s2 && l ~ /[^ \t]/ && substr(l, 1, 1) != cc) s2 = l }
            END { print s2; if (s1 != s2) print s1 }
          ' "$tmpd/msg")"; then
      red "BLOCKED: the commit message could not be read."
      exit 1
    fi
    check_message "" "$is_merge" "$body" "$subjects"
    ;;
esac
