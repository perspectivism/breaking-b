# Open items

Decisions and actions that wait for the maintainer. Agents add items here instead of leaving them only in a spec's local `progress.md`; the maintainer removes an item once it is decided or done.

## Contents

- [Decisions](#decisions)
- [Related](#related)

## Decisions

1. **Deny rules that protect paths nothing uses yet.** `.claude/settings.json` denies `Read(./.devcontainer/.env)` and `Read(//run/secrets/**)`. The single-image dev container has no `.devcontainer/.env`, and nothing mounts `/run/secrets`. They cost nothing and guard against a future change; keep or remove them. Agents never remove deny rules.
2. **Codex task-link pattern.** The commit-message guard blocks any link under `chatgpt.com/codex`. The official Codex documentation (developers.openai.com/codex, retrieved 2026-12-02) places Codex cloud under that path but does not document the task Uniform Resource Locator (URL) shape, so the exact form is unverified. The prefix match covers any task URL under that path; a task URL on another host would pass.
3. **Secrets in binary files.** Tested 2026-12-02: gitleaks 8.30.1 does not report a secret in a file that is binary by content (a NUL byte), in `git` or `dir` mode. The guards judge binary files by content alone, so attributes cannot hide a text file (architecture decision record (ADR) [0001](adr/0001-shared-guard-scripts.md)), but the Current Procedural Terminology (CPT), personal-information and secret scans all skip a truly binary file. Options: accept the gap, or add a check that blocks binary files outside an allowlist of extensions (images, fonts, archives) and review those.
4. **`.gitignore` hides Markdown docs about kubeconfigs.** The `kubeconfig*` pattern also ignores a doc such as `docs/kubeconfig-setup.md`, which the file guard allows; such a doc must be added with `git add -f`. An exception (`!docs/**/kubeconfig*.md`) would remove that step.
5. **File-name patterns that may block source files.** `check-files.sh` blocks file names that look like raw Centers for Medicare & Medicaid Services (CMS) data files (for example names containing `Addendum_B` or `PPRRVU`) everywhere except Markdown docs and `*.mapping.json` files, as Spec 1 D1 requires. A Spec 2 source file named after the file it parses (for example a parser class named after Addendum B) would be blocked. Options: name such source files differently, or extend the exception to source-code extensions under `src/` and `tests/`.
6. **Spec wording for the gitleaks fallback.** Spec 1 D1 step 3 asks to keep the Docker fallback's path-specific `safe.directory`. The fallback now scans an export of the staged files and runs no git ([ADR 0001](adr/0001-shared-guard-scripts.md)), so the setting no longer exists; the read-only mount, `--network none` and the pinned digest remain. Update the spec text if you agree.
7. **Bash guard false positives on read-only commands.** `.claude/hooks/guard-bash.js` matches the command text, not a parsed command, so a read-only command such as `grep` or `sed -n` is blocked when its text mentions a banned pattern (for example a hook bypass flag, a remote change or a `.githooks/` write). Agents work around it by putting the text in a file. Options: accept the heuristic, or exempt commands whose first word is a known read-only tool.
8. **Guard review findings recorded, not fixed (D1 gate, 2026-12-02).** Only blockers were fixed at the D1 gate: content committed through normal use, or a guard that fails open. CI (Spec 1 D4) checks every pushed commit as the backstop. Remaining:
   - CPT prose phrasings that end the labeled-value walk before the value: "The CPT code is <code>", "CPT codes (e.g., <code>)", "CPT codes such as <code>", "modifier is <value>". Fix: add connector words (is, are, e.g., i.e., such as, like, for example).
   - A Markdown or comma-separated values (CSV) modifier header written with a space ("Mod 1") is not read as a modifier column.
   - A CSV with carriage-return-only line endings (an older spreadsheet export format) is read as one line, so its columns are not checked.
   - `check-host-config.sh` discovery stops with "could not read" when a tracked YAML Ain't Markup Language (YAML) file has an unstaged deletion (a false block, not a pass); the kind probe misses `kind : Cluster` and JavaScript Object Notation (JSON) or flow forms.
   - The Bash guard's `cp` rule also blocks copying hooks out of `.githooks/` (a false positive).

## Related

- [Development guide](development.md)
- [specs/README.md](../specs/README.md)
