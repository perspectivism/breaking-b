#!/usr/bin/env node
// Claude Code PreToolUse hook for Bash commands.
//
// Blocks commands that bypass, disable, remove or rewrite git hooks, push,
// change remotes, define git aliases, write commits without the hooks
// (`git am`, `fast-import`, a stash commit put on a branch), which
// prefix-based permission rules cannot catch (for example
// `git commit -m "x" --no-verify`, `git -c core.hooksPath=/dev/null commit`
// or `git -C . remote add`).
// Exit code 2 blocks the tool call and shows the message to Claude. Only the
// command itself is checked, not the tool call's description. The check is a
// raw-string match, so it also catches commands nested in `bash -c "..."`;
// the cost is that prose such as a commit message mentioning these words is
// blocked too (write the message to a file and use `git commit -F`).
//
// Allowed exceptions: reading the hooks path (`git config --get core.hooksPath`),
// making hooks executable (`chmod [-R] [ugoa]+x <paths>` and nothing else),
// reading hooks (`sed -n`, `find` without -delete or -exec), `git stash push`,
// and reading or applying a stash (`git stash list|show|pop|apply|drop|branch`,
// `git show`, `git diff`, `git log`).
//
// The settings run this hook as `node ... || exit 2`, so a missing node or
// a crash here blocks instead of allowing. The git hooks and CI remain the
// enforcement layer for every tool.

'use strict';

const seg = '[^;&|\\n]*'; // within one simple command
// git's global options before the subcommand: an option that takes an
// argument is consumed with it, and is never read as a bare flag, so
// `git -C stash push` is not taken for `git stash push`.
const argOpt = '(?:-[cC]|--git-dir|--work-tree|--namespace|--exec-path|--super-prefix)';
const gitOpts = `(?:\\s+${argOpt}\\s+\\S+|\\s+(?!${argOpt}(?:\\s|$))-\\S+)*`;
const cmdStart = '(?:^|[\\s;&|(){}!`\'"/\\\\])'; // where a command word can begin

const allowed = [
  // Read-only queries of the hooks path.
  /^\s*git\s+config\s+(--local\s+)?(--get\s+)?core\.hookspath\s*$/i,
];

const rules = [
  // git accepts unambiguous abbreviations, e.g. --no-verif.
  { re: /--no-veri/, why: 'git hooks must not be bypassed (--no-verify)' },
  // git config keys are case-insensitive.
  { re: /core\.hookspath/i, why: 'git hooks must not be redirected (core.hooksPath)' },
  { re: new RegExp(`\\bgit\\b${seg}\\scommit\\b${seg}\\s-[A-Za-z]*n[A-Za-z]*(\\s|$)`), why: 'git hooks must not be bypassed (commit -n)' },
  // Plumbing that writes commits or refs without running hooks.
  { re: new RegExp(`\\bgit\\b${seg}\\s(commit-tree|update-ref|fast-import)\\b`), why: 'git hooks must not be bypassed (plumbing commit)' },
  // Patches applied as commits without the pre-commit hook.
  { re: new RegExp(`\\bgit${gitOpts}\\s+am\\b`), why: 'git am commits without the pre-commit hook; apply the patch and commit it' },
  // Disabling or removing hooks: git silently skips non-executable hooks.
  // The command word must start at a command boundary (start, whitespace,
  // shell punctuation, a quote, or a path such as /bin/rm), so option text
  // like `docker run --rm` does not match while `bash -c "rm ..."` does.
  // This is a boundary heuristic, not a shell parser: a space or quote also
  // precedes prose inside an argument, so such prose is blocked as well.
  // chmod on hooks is allowed only in the pure `chmod [-R] [ugoa]+x <paths>`
  // form (chmodOk below).
  { re: new RegExp(`${cmdStart}(rm|mv|unlink|truncate|shred|cp|install|ln|dd|tee)\\b${seg}\\.githooks`), why: 'git hooks must not be removed or replaced' },
  { re: new RegExp(`${cmdStart}(sed|perl)\\b${seg}\\s-[A-Za-z]*i${seg}\\.githooks`), why: 'git hooks must not be edited from the shell' },
  { re: new RegExp(`${cmdStart}find\\b${seg}\\.githooks${seg}\\s-(delete|exec|execdir|ok|okdir)\\b`), why: 'git hooks must not be removed or replaced' },
  { re: />{1,2}\s*["']?(\.\/)?\.githooks\//, why: 'git hooks must not be overwritten from the shell' },
  // Push (tested on the command with every `git stash push` removed) and
  // push plumbing.
  { re: new RegExp(`\\bgit\\b${seg}\\s+push\\b`), why: 'pushing is done by the maintainer', noStashPush: true },
  { re: new RegExp(`\\bgit\\b${seg}\\s(send-pack|http-push)\\b`), why: 'pushing is done by the maintainer' },
  // Aliases could run push or a hook bypass under another name.
  { re: new RegExp(`\\bgit\\b${seg}\\balias\\.`), why: 'git aliases are not defined from the shell' },
  // Remotes in any position and form (prefix deny rules miss
  // `git -C . remote add`, `git remote -v add` and the config keys).
  { re: new RegExp(`\\bgit\\b${seg}\\sremote\\s+(-\\S+\\s+)*(add|set-url|rename)\\b`), why: 'remotes are managed by the maintainer' },
  { re: new RegExp(`\\bgit\\b${seg}\\bremote\\.\\S+\\.(push)?url\\b`, 'i'), why: 'remotes are managed by the maintainer' },
];

// True unless a chmod in the command touches .githooks with anything but
// a pure "+x" mode.
const chmodSeg = new RegExp(`${cmdStart}chmod\\b(${seg})`, 'g');
const chmodPlusX = /^\s+(-[A-Za-z]+\s+)*[ugoa]*\+x(\s+[^\s-][^\s]*)+\s*$/;
function chmodOk(command) {
  for (const m of command.matchAll(chmodSeg)) {
    if (m[1].includes('.githooks') && !chmodPlusX.test(m[1])) return false;
  }
  return true;
}

// True unless a stash commit could reach a branch without the hooks:
// `git stash create` or `store` (a commit outside the stash list), a stash
// reference (stash@{n}, refs/stash, stash^, stash~) outside the read-only
// and apply commands, or the bare name `stash` given to a command that
// moves refs or HEAD (`git merge stash`, `git branch x stash`).
const stashRef = /stash@\{|refs\/stash|\bstash[\^~]/;
const stashSafe = new RegExp(`\\bgit${gitOpts}\\s+(stash\\s+(list|show|pop|apply|drop|branch)|show|diff|log)\\b`);
const refMover = '(merge|reset|branch|switch|checkout|cherry-pick|rebase|tag|fetch|worktree|read-tree|restore|update-ref|replace)';
const refMoverCmd = new RegExp(`\\bgit\\b${seg}?\\s${refMover}\\b`);
const bareStash = /(^|[\s'"=:])stash($|[\s'"])/;
function stashOk(command) {
  if (new RegExp(`\\bgit${gitOpts}\\s+stash\\s+(create|store)\\b`).test(command)) return false;
  for (const part of command.split(/[;&|\n]/)) {
    if (stashRef.test(part) && !stashSafe.test(part)) return false;
    const m = part.match(refMoverCmd);
    if (m && bareStash.test(part.slice(m.index + m[0].length))) return false;
  }
  return true;
}

let input = '';
process.stdin.setEncoding('utf8');
process.stdin.on('data', (chunk) => { input += chunk; });
process.stdin.on('end', () => {
  let command;
  try {
    const toolInput = JSON.parse(input).tool_input;
    command = String((toolInput || {}).command ?? '');
  } catch {
    // Fail closed: a policy hook that cannot read its input must not allow.
    process.stderr.write('Blocked by .claude/hooks/guard-bash.js: could not parse the hook input.\n');
    process.exit(2);
  }
  if (allowed.some((re) => re.test(command))) process.exit(0);
  if (!chmodOk(command)) {
    process.stderr.write('Blocked by .claude/hooks/guard-bash.js: git hooks must stay executable. See AGENTS.md.\n');
    process.exit(2);
  }
  if (!stashOk(command)) {
    process.stderr.write('Blocked by .claude/hooks/guard-bash.js: a stash commit must not reach a branch without the hooks; use git stash pop or apply, then commit. See AGENTS.md.\n');
    process.exit(2);
  }
  const withoutStashPush = command.replace(new RegExp(`\\bgit${gitOpts}\\s+stash\\s+push\\b`, 'g'), 'git stash');
  for (const { re, why, noStashPush } of rules) {
    if (re.test(noStashPush ? withoutStashPush : command)) {
      process.stderr.write(`Blocked by .claude/hooks/guard-bash.js: ${why}. See AGENTS.md.\n`);
      process.exit(2);
    }
  }
  process.exit(0);
});
