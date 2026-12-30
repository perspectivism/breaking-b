// Checks the GitHub Actions workflows (Spec 2 CI-07): every action is pinned
// to a full commit SHA with its version in a comment; each workflow grants
// nothing at the top (permissions: {}) and each job states its own
// permissions; no job uses pull_request_target, whose runs get write access
// with code from a fork; every checkout leaves no credentials behind; and a
// job that signs in to Azure runs in a GitHub environment, the only subject
// its federated credential trusts (CI-05).
// Also checks the release-please configuration (CI-04): checkpoint commits
// stay out of the changelog, and the files it versions carry the marker. A
// .json, .yaml, .yml, .toml or .xml file named by its path alone goes through
// release-please's structured updater, which rewrites the file and drops its
// comments (release-please 17.12.0, src/strategies/base.ts), so such files
// must be listed as {"type": "generic", "path": ...}. bootstrap-sha must name
// a commit in this history, and a release must start as a draft that the
// publish job makes public in its last step (SEC-13). Finally, the identity
// Flux requires of the chart's signature (deploy/flux/release.yaml, or the
// main.bicep variable it is substituted from) must be a GitHub repository's
// release.yml at main, and the jobs that sign must run only from main, a
// condition their `if:` requires at its top level (SEC-13): a release made with the workflow's own token starts no run at
// its tag, so the signing certificate always names main.
//
// Usage: node scripts/build/check-workflows.mjs [WORKFLOW_DIR]
// Exit 1 on a finding.
import { spawnSync } from "node:child_process";
import { readFileSync, readdirSync } from "node:fs";
import { createRequire } from "node:module";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { load } = require("js-yaml");
const root = fileURLToPath(new URL("../../", import.meta.url));

/** Findings for one workflow's text. */
export function checkWorkflow(name, text) {
  const findings = [];
  const workflow = load(text);
  const on = workflow.on ?? workflow[true];
  const events = typeof on === "string" ? [on] : Array.isArray(on) ? on : Object.keys(on ?? {});
  if (events.includes("pull_request_target")) findings.push(`${name}: uses pull_request_target`);
  if (
    !workflow.permissions ||
    typeof workflow.permissions !== "object" ||
    Object.keys(workflow.permissions).length > 0
  ) {
    findings.push(`${name}: the top level must grant nothing (permissions: {})`);
  }
  for (const [id, job] of Object.entries(workflow.jobs ?? {})) {
    if (job.permissions === undefined) findings.push(`${name}: job ${id} states no permissions`);
    if ((job.steps ?? []).some((s) => s.uses?.startsWith("azure/login@")) && !job.environment) {
      findings.push(`${name}: job ${id} signs in to Azure outside a protected environment`);
    }
    for (const [index, step] of (job.steps ?? []).entries()) {
      if (!step.uses) continue;
      if (step.uses.startsWith("./")) continue;
      if (!/^[\w.-]+\/[\w./-]+@[0-9a-f]{40}$/.test(step.uses)) {
        findings.push(
          `${name}: job ${id} step ${index + 1} is not pinned to a commit: ${step.uses}`,
        );
      }
      if (
        step.uses.startsWith("actions/checkout@") &&
        step.with?.["persist-credentials"] !== false
      ) {
        findings.push(`${name}: job ${id} checks out with persisted credentials`);
      }
    }
  }
  // The version comment beside each pin, so Dependabot and readers see it.
  for (const line of text.split("\n")) {
    const match = /uses:\s*([^\s#]+@[0-9a-f]{40})(.*)$/.exec(line);
    if (match && !/#\s*v\d+(\.\d+)*\s*$/.test(match[2])) {
      findings.push(`${name}: ${match[1]} has no "# vX.Y.Z" comment`);
    }
  }
  return findings;
}

/**
 * The terms an expression requires at its top level: the operands of a chain
 * of `&&`, with parenthesized groups kept whole. An expression with a
 * top-level `||` requires none of them, so it yields no terms.
 */
export function topLevelTerms(expression) {
  const text = expression
    .trim()
    .replace(/^\$\{\{([\s\S]*)\}\}$/, "$1")
    .trim();
  const terms = [];
  let depth = 0;
  let quoted = false;
  let start = 0;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (c === "'") quoted = !quoted;
    if (quoted) continue;
    if (c === "(") depth++;
    if (c === ")") depth--;
    if (depth !== 0) continue;
    const pair = text.slice(i, i + 2);
    if (pair === "||") return [];
    if (pair === "&&") {
      terms.push(text.slice(start, i).trim());
      start = i + 2;
      i++;
    }
  }
  terms.push(text.slice(start).trim());
  return terms;
}

/**
 * A subject as Flux gets it: a ${name} substitution resolves to the main.bicep variable it is set from, with the
 * Bicep string's escapes undone and each interpolation standing for OWNER/NAME; null when it cannot be resolved.
 */
export function resolveSubject(subject, bicepText) {
  const name = /^\$\{(\w+)\}$/.exec(subject)?.[1];
  if (!name) return subject;
  const variable = new RegExp(`^\\s+${name}: (\\w+)$`, "m").exec(bicepText)?.[1];
  const literal = variable && new RegExp(`^var ${variable} = '(.*)'$`, "m").exec(bicepText)?.[1];
  if (!literal) return null;
  return literal
    .replaceAll(/\$\{[^}]*\}/g, "OWNER/NAME")
    .replaceAll("\\'", "'")
    .replaceAll("\\\\", "\\");
}

/** Findings for the chart signature identity Flux trusts and the ref the release jobs run from. */
export function checkSigningIdentity(fluxText, releaseText, bicepText = "") {
  const findings = [];
  const subjects = [];
  for (const doc of fluxText.split(/^---$/m)) {
    for (const match of load(doc)?.spec?.verify?.matchOIDCIdentity ?? [])
      subjects.push(resolveSubject(match.subject, bicepText));
  }
  if (
    subjects.length === 0 ||
    !subjects.every(
      (s) =>
        typeof s === "string" &&
        s.startsWith("^https://github\\.com/") &&
        /\/\\\.github\/workflows\/release\\\.yml@refs\/heads\/main\$$/.test(s),
    )
  ) {
    findings.push(
      "deploy/flux/release.yaml: the signature subject must be release.yml@refs/heads/main",
    );
  }
  const jobs = load(releaseText).jobs ?? {};
  for (const id of ["publish", "mapping-pack"]) {
    if (!topLevelTerms(String(jobs[id]?.if ?? "")).includes("github.ref == 'refs/heads/main'")) {
      findings.push(`release.yml: job ${id} must run only from main, the ref Flux trusts`);
    }
  }
  // A manual run may name a tag on any commit: the gates must come from the
  // workflow's own revision, and only what they passed may be checked out.
  const steps = jobs.publish?.steps ?? [];
  const checkout = (s) => String(s.uses ?? "").startsWith("actions/checkout@");
  const gateCheckout = steps.findIndex((s) => checkout(s) && s.with?.path === "gates");
  const gates = ["on-main.sh", "wait-for-host-test.sh"].map((name) =>
    steps.findIndex((s) => String(s.run ?? "").includes(`gates/scripts/build/${name}`)),
  );
  const released = steps.findIndex((s) => checkout(s) && !s.with?.path);
  const before = steps.slice(0, Math.max(released, 0));
  if (
    gateCheckout < 0 ||
    steps[gateCheckout].with?.ref !== undefined ||
    gates.some((i) => i < 0) ||
    gates.some((i) => steps[i].if !== undefined || steps[i]["continue-on-error"] !== undefined) ||
    released <= Math.max(...gates) ||
    steps[released].with?.ref !== "${{ env.COMMIT }}" ||
    // Before the released commit: no other checkout or action, and no
    // script but the gates.
    before.some((s, i) => s.uses !== undefined && i !== gateCheckout) ||
    before.some((s) =>
      /(^|[^/])scripts\//.test(String(s.run ?? "").replaceAll("gates/scripts/", "")),
    )
  ) {
    findings.push(
      "release.yml: job publish must run on-main.sh and wait-for-host-test.sh from its own revision (gates/) before it checks out the released commit by SHA",
    );
  }
  return findings;
}

/** The longest a job can run in minutes, the jobs it needs included, by the jobs' time limits. */
function longest(jobs, id) {
  const needs = [jobs[id]?.needs ?? []].flat();
  return (
    (jobs[id]?.["timeout-minutes"] ?? 360) + Math.max(0, ...needs.map((n) => longest(jobs, n)))
  );
}

/**
 * Findings for the release jobs' wait for CI (CI-10): each publishing job passes the commit, a wait and the
 * previous release to wait-for-host-test.sh; the wait outlasts CI's own time limits, with 15 minutes for queues,
 * and the job outlasts the wait by 30; the host test's steps are named as that script looks for them; and each
 * other workflow it waits for runs on every push to main, or it would wait for nothing.
 */
export function checkReleaseGate(ciText, releaseText, gateText, readWorkflow) {
  const findings = [];
  const ci = load(ciText).jobs ?? {};
  const limit = Math.max(...Object.keys(ci).map((id) => longest(ci, id))) + 15;
  const jobs = load(releaseText).jobs ?? {};
  for (const id of ["publish", "mapping-pack"]) {
    const steps = jobs[id]?.steps ?? [];
    const calls = steps.flatMap((s) =>
      String(s.run ?? "")
        .split("\n")
        .filter((line) => line.includes("wait-for-host-test.sh")),
    );
    const wait = Number(
      /wait-for-host-test\.sh "\$COMMIT" (\d+) "\$(?:PREVIOUS|\{PREVIOUS:-none\})"$/.exec(
        calls[0]?.trim() ?? "",
      )?.[1],
    );
    if (calls.length !== 1 || !wait) {
      findings.push(
        `release.yml: job ${id} must call wait-for-host-test.sh once, with the commit, the minutes and the previous release`,
      );
      continue;
    }
    if (wait < limit)
      findings.push(
        `release.yml: job ${id} waits ${wait} minutes for CI, whose time limits allow ${limit} with queues`,
      );
    if ((jobs[id]["timeout-minutes"] ?? 0) < wait + 30)
      findings.push(`release.yml: job ${id} needs a time limit 30 minutes above its wait for CI`);
    const merged = steps.some((s) => String(s.run ?? "").includes("previous-release.sh --merged"));
    const history = steps.some((s) => s.with?.["fetch-depth"] === 0);
    if (merged && !history)
      findings.push(`release.yml: job ${id} finds the previous release without the history`);
  }
  const names = Object.values(ci)
    .flatMap((j) => j.steps ?? [])
    .map((s) => String(s.name ?? "").replace("${{ env.PREVIOUS }}", "$previous"))
    .filter((n) => n.startsWith("Host test:"));
  if (names.length !== 2 || !names.every((n) => gateText.includes(`"${n}"`)))
    findings.push("ci.yml: wait-for-host-test.sh looks for other host test steps than CI runs");
  const others = /^readonly OTHERS="([^"]+)"$/m.exec(gateText)?.[1].split(" ") ?? [];
  for (const name of ["accuracy.yml", "docs.yml", "guards.yml"])
    if (!others.includes(name))
      findings.push(`${name}: wait-for-host-test.sh does not wait for it`);
  for (const name of others) {
    const on = load(readWorkflow(name)).on ?? {};
    const push = on.push;
    if (
      !("push" in on) ||
      push?.paths ||
      push?.["paths-ignore"] ||
      (push?.branches && !push.branches.includes("main"))
    )
      findings.push(`${name}: a release waits for it, and it does not run on every push to main`);
  }
  return findings;
}

/**
 * Findings for how CI divides `make check` (CI-01): the parts of ci.yml together run each of its targets once, with
 * `make test` as testrest and every share of testbrowser; and the job that gives their one result always runs and
 * fails unless all passed.
 */
export function checkParts(ciText, makefileText) {
  const findings = [];
  const jobs = load(ciText).jobs ?? {};
  const targets = /^check: ([a-z ]+?) *##/m.exec(makefileText)?.[1].split(" ") ?? [];
  const ran = [];
  const shares = [];
  for (const part of jobs.part?.strategy?.matrix?.include ?? []) {
    const share = /^make testbrowser SHARE=(\d+\/\d+)$/.exec(part.run)?.[1];
    if (share) shares.push(share);
    else ran.push(...part.run.replace(/^make /, "").split(" "));
  }
  const wanted = targets
    .filter((t) => t !== "build")
    .map((t) => (t === "test" ? "testrest" : t))
    .sort();
  if (targets.length === 0 || ran.sort().join(" ") !== wanted.join(" "))
    findings.push(
      `ci.yml: the parts run "${ran.join(" ")}", make check needs "${wanted.join(" ")}"`,
    );
  const every = shares.map((_, i) => `${i + 1}/${shares.length}`);
  if (shares.length === 0 || shares.sort().join(" ") !== every.sort().join(" "))
    findings.push(
      `ci.yml: the shares of the browser tests are "${shares.join(" ")}", not all of them`,
    );
  const result = jobs.build;
  if (
    result?.needs !== "part" ||
    result.if !== "always()" ||
    result.steps?.[0]?.env?.RESULT !== "${{ needs.part.result }}" ||
    !/^\[ "\$RESULT" = success \]$/m.test(result.steps[0].run)
  )
    findings.push("ci.yml: the job build must always run and fail unless every part passed");
  return findings;
}

/**
 * Findings for the order a release is published in (SEC-13): the publish job makes the draft public in its last
 * step, since an immutable release takes no file after that.
 */
export function checkReleaseOrder(releaseText) {
  const steps = load(releaseText).jobs?.publish?.steps ?? [];
  const makesPublic = steps.flatMap((s, i) => (/--draft=false/.test(s.run ?? "") ? [i] : []));
  return makesPublic.length === 1 && makesPublic[0] === steps.length - 1
    ? []
    : ["release.yml: job publish must make the draft release public once, in its last step"];
}

/** Findings for the release-please configuration. */
export function checkReleaseConfig(config, readFile) {
  const findings = [];
  if (config.draft !== true || config["force-tag-creation"] !== true)
    findings.push(
      "release-please-config.json: a release must start as a draft with its tag (draft, force-tag-creation)",
    );
  const sections = config["changelog-sections"] ?? [];
  const checkpoint = sections.find((s) => s.type === "checkpoint");
  if (!checkpoint?.hidden)
    findings.push("release-please-config.json: checkpoint commits must be hidden");
  for (const section of sections.filter((s) => !s.hidden)) {
    if (!["feat", "fix", "perf", "revert"].includes(section.type)) {
      findings.push(
        `release-please-config.json: ${section.type} commits would appear in the changelog`,
      );
    }
  }
  for (const entry of config.packages?.["."]?.["extra-files"] ?? []) {
    const file = typeof entry === "string" ? entry : entry.path;
    if (typeof entry === "string" && /\.(json|ya?ml|toml|xml)$/.test(entry)) {
      findings.push(
        `${file}: list it as {"type": "generic", "path": ...}; by path alone release-please rewrites it`,
      );
    } else if (typeof entry === "object" && entry.type !== "generic") {
      findings.push(`${file}: only the generic updater keeps the file as written`);
    }
    if (!/x-release-please-(version|start-version)/.test(readFile(file))) {
      findings.push(
        `${file}: release-please versions it, but no line is marked x-release-please-version`,
      );
    }
  }
  return findings;
}

/**
 * Findings for `bootstrap-sha`, the commit the first changelog starts after (CI-04), looked up in the history of
 * HEAD in the repository at `cwd`.
 */
export function checkBootstrapSha(config, cwd) {
  const sha = config["bootstrap-sha"];
  if (!/^[0-9a-f]{40}$/.test(sha ?? ""))
    return ["release-please-config.json: bootstrap-sha must be a full commit ID"];
  const git = (...args) => spawnSync("git", args, { cwd, encoding: "utf8" });
  if (git("merge-base", "--is-ancestor", sha, "HEAD").status === 0) return [];
  return [
    git("rev-parse", "--is-shallow-repository").stdout?.trim() === "true"
      ? "release-please-config.json: this clone is shallow, so bootstrap-sha cannot be checked: fetch full history"
      : `release-please-config.json: bootstrap-sha ${sha} is not a commit in this history; name the commit the first changelog starts after`,
  ];
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const dir = process.argv[2] ?? join(root, ".github/workflows");
  const findings = [];
  for (const file of readdirSync(dir).filter((f) => /\.ya?ml$/.test(f))) {
    findings.push(...checkWorkflow(file, readFileSync(join(dir, file), "utf8")));
  }
  const config = JSON.parse(readFileSync(join(root, "release-please-config.json"), "utf8"));
  findings.push(...checkReleaseConfig(config, (file) => readFileSync(join(root, file), "utf8")));
  findings.push(...checkBootstrapSha(config, root));
  findings.push(...checkReleaseOrder(readFileSync(join(dir, "release.yml"), "utf8")));
  findings.push(
    ...checkSigningIdentity(
      readFileSync(join(root, "deploy/flux/release.yaml"), "utf8"),
      readFileSync(join(dir, "release.yml"), "utf8"),
      readFileSync(join(root, "deploy/bicep/main.bicep"), "utf8"),
    ),
  );
  findings.push(
    ...checkReleaseGate(
      readFileSync(join(dir, "ci.yml"), "utf8"),
      readFileSync(join(dir, "release.yml"), "utf8"),
      readFileSync(join(root, "scripts/build/wait-for-host-test.sh"), "utf8"),
      (name) => readFileSync(join(dir, name), "utf8"),
    ),
  );
  findings.push(
    ...checkParts(
      readFileSync(join(dir, "ci.yml"), "utf8"),
      readFileSync(join(root, "Makefile"), "utf8"),
    ),
  );
  for (const finding of findings) console.error(finding);
  if (findings.length > 0) process.exit(1);
  console.log(
    "check-workflows: every action pinned, permissions least, release configuration sound",
  );
}
