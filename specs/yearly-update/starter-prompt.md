# Starter prompt: yearly update

Set the year, then paste everything below the line into an artificial intelligence (AI) coding agent started in the repository folder inside the dev container. Use the same prompt to start, to resume, and to run again when the Centers for Medicare & Medicaid Services (CMS) publishes more.

---

YEAR=<the calendar year to prepare, such as 2028>

You are preparing Breaking B to price dates of service in YEAR.

1. Read `AGENTS.md`, then `specs/yearly-update/spec.md` in full.
2. Follow the spec from Y0, which says whether to start or resume. If YEAR is not set to a year, stop and ask for it.
3. Run Y1 to Y5. Update `specs/yearly-update/progress.md` before and after each step. Stop only at the spec's stop points; when one blocks a step, record it and do the others first.

Constraints for this run:
- Do not push, add remotes, or create GitHub repositories, pull requests or releases.
- Do not run `az login` or touch Azure.
- Never invent or estimate a value, rule or address. Read each one in a current official source and cite it; record what is not published yet as missing.
- Never change or remove an earlier year's values or rules.
- Never commit Current Procedural Terminology (CPT) content, and never accept license terms; ask me.
- Never bypass hooks or weaken `.claude/settings.json`.
- Keep docs in sync with code in the same commit.

When the gate in Y5 passes, print the summary it asks for and stop.
