// Tests for check-workflows.mjs (Spec 2 CI-04, CI-07).
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import test from "node:test";
import { checkBootstrapSha, checkReleaseConfig, checkWorkflow } from "./check-workflows.mjs";

const SHA = "0123456789abcdef0123456789abcdef01234567";
const good = `
on: push
permissions: {}
jobs:
  build:
    runs-on: ubuntu-24.04
    permissions:
      contents: read
    steps:
      - uses: actions/checkout@${SHA} # v7.0.1
        with:
          persist-credentials: false
      - uses: ./local-action
`;

test("a pinned, least-privilege workflow passes", () => {
  assert.deepEqual(checkWorkflow("good.yml", good), []);
});

test("a tag or branch instead of a commit is a finding", () => {
  const findings = checkWorkflow("w.yml", good.replace(`@${SHA} # v7.0.1`, "@v7"));
  assert.ok(findings.some((f) => f.includes("not pinned to a commit")));
});

test("a pin without its version comment is a finding", () => {
  assert.ok(
    checkWorkflow("w.yml", good.replace(" # v7.0.1", "")).some((f) => f.includes('no "# vX.Y.Z"')),
  );
});

test("top-level permissions other than {} are a finding", () => {
  assert.ok(
    checkWorkflow("w.yml", good.replace("permissions: {}", "permissions: write-all")).length > 0,
  );
  assert.ok(checkWorkflow("w.yml", good.replace("permissions: {}\n", "")).length > 0);
});

test("a job without its own permissions is a finding", () => {
  const findings = checkWorkflow(
    "w.yml",
    good.replace("    permissions:\n      contents: read\n", ""),
  );
  assert.ok(findings.some((f) => f.includes("job build states no permissions")));
});

test("pull_request_target is a finding", () => {
  assert.ok(
    checkWorkflow("w.yml", good.replace("on: push", "on: [push, pull_request_target]")).some((f) =>
      f.includes("pull_request_target"),
    ),
  );
});

test("a checkout that keeps its credentials is a finding", () => {
  const findings = checkWorkflow(
    "w.yml",
    good.replace("persist-credentials: false", "persist-credentials: true"),
  );
  assert.ok(findings.some((f) => f.includes("persisted credentials")));
});

test("signing in to Azure outside an environment is a finding", () => {
  const azure = good.replace(
    "      - uses: ./local-action\n",
    `      - uses: azure/login@${SHA} # v3.1.0\n`,
  );
  assert.ok(
    checkWorkflow("w.yml", azure).some((f) => f.includes("outside a protected environment")),
  );
  assert.deepEqual(
    checkWorkflow("w.yml", azure.replace("    runs-on:", "    environment: azure\n    runs-on:")),
    [],
  );
});

test("[CI-04] bootstrap-sha must name a commit in this history", () => {
  const top = mkdtempSync(join(tmpdir(), "bootstrap-sha-"));
  try {
    const repo = join(top, "repo");
    const git = (cwd, ...args) =>
      execFileSync("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", ...args], {
        cwd,
        encoding: "utf8",
      }).trim();
    const commit = (message) => {
      git(repo, "commit", "--quiet", "--allow-empty", "-m", message);
      return git(repo, "rev-parse", "HEAD");
    };
    git(top, "init", "--quiet", "--initial-branch=main", repo);
    const first = commit("feat: first");
    const second = commit("feat: second");
    const check = (sha, cwd = repo) => checkBootstrapSha({ "bootstrap-sha": sha }, cwd);

    assert.deepEqual(check(first), []);
    assert.match(check(SHA)[0], /not a commit in this history/);
    assert.match(check(first.slice(0, 7))[0], /full commit ID/);
    assert.match(check(undefined)[0], /full commit ID/);

    // A commit on another branch.
    git(repo, "checkout", "--quiet", "--detach", first);
    assert.match(check(second)[0], /not a commit in this history/);

    git(repo, "checkout", "--quiet", "main");
    const shallow = join(top, "shallow");
    git(top, "clone", "--quiet", "--depth=1", `file://${repo}`, shallow);
    assert.match(check(first, shallow)[0], /shallow/);
  } finally {
    rmSync(top, { recursive: true, force: true });
  }
});

test("checkpoint commits must stay out of the changelog, and versioned files need the marker", () => {
  const files = {
    "README.md": "v0.0.0 # x-release-please-version",
    "Chart.yaml": "version: 0.1.0",
  };
  const config = (sections, extra) => ({
    draft: true,
    "force-tag-creation": true,
    "changelog-sections": sections,
    packages: { ".": { "extra-files": extra } },
  });
  assert.deepEqual(
    checkReleaseConfig(
      config([{ type: "feat" }, { type: "checkpoint", hidden: true }], ["README.md"]),
      (f) => files[f],
    ),
    [],
  );
  assert.equal(checkReleaseConfig(config([{ type: "checkpoint" }], []), (f) => files[f]).length, 2);
  // Chart.yaml by path alone: release-please's YAML updater would drop its comments; and it has no marker.
  assert.equal(
    checkReleaseConfig(
      config([{ type: "checkpoint", hidden: true }], ["Chart.yaml"]),
      (f) => files[f],
    ).length,
    2,
  );
  const marked = { ...files, "Chart.yaml": "version: 0.1.0 # x-release-please-version" };
  assert.deepEqual(
    checkReleaseConfig(
      config([{ type: "checkpoint", hidden: true }], [{ type: "generic", path: "Chart.yaml" }]),
      (f) => marked[f],
    ),
    [],
  );
  // The invisible block markers count too.
  const block = {
    "README.md": "<!-- x-release-please-start-version -->\nv0.0.0\n<!-- x-release-please-end -->",
  };
  assert.deepEqual(
    checkReleaseConfig(
      config([{ type: "checkpoint", hidden: true }], ["README.md"]),
      (f) => block[f],
    ),
    [],
  );
});

test("a release starts as a draft with its tag, and becomes public in the last step (SEC-13)", async () => {
  const { checkReleaseOrder } = await import("./check-workflows.mjs");
  const read = (f) => readFileSync(new URL(`../../${f}`, import.meta.url), "utf8");
  const config = JSON.parse(read("release-please-config.json"));
  assert.deepEqual(checkReleaseConfig(config, read), []);
  for (const key of ["draft", "force-tag-creation"])
    assert.match(checkReleaseConfig({ ...config, [key]: false }, read).join(), /start as a draft/);

  const job = (...runs) =>
    `jobs:\n  publish:\n    steps:\n${runs.map((r) => `      - run: ${r}\n`).join("")}`;
  const upload = "gh release upload v1.0.0 assets/*";
  const open = "gh release edit v1.0.0 --draft=false";
  assert.deepEqual(checkReleaseOrder(read(".github/workflows/release.yml")), []);
  assert.deepEqual(checkReleaseOrder(job(upload, open)), []);
  for (const broken of [job(upload), job(open, upload), job(open, upload, open)])
    assert.match(checkReleaseOrder(broken).join(), /in its last step/);
});

test("the release gates run from the workflow's own revision, before the released commit", async () => {
  const { checkSigningIdentity } = await import("./check-workflows.mjs");
  const flux = `kind: OCIRepository
spec:
  verify:
    matchOIDCIdentity:
      - subject: ^https://github\\.com/example/breaking-b/\\.github/workflows/release\\.yml@refs/heads/main$
`;
  const checkoutGates = `      - uses: actions/checkout@0000000000000000000000000000000000000000 # v1
        with:
          path: gates
`;
  const gates = `      - run: gates/scripts/build/on-main.sh "$COMMIT"
      - run: gates/scripts/build/wait-for-host-test.sh "$COMMIT" 90 "$PREVIOUS"
`;
  const checkoutReleased = (
    ref,
  ) => `      - uses: actions/checkout@0000000000000000000000000000000000000000 # v1
        with:
          ref: ${ref}
`;
  const release = (steps) => `jobs:
  publish:
    if: github.ref == 'refs/heads/main'
    steps:
${steps}  mapping-pack:
    if: github.ref == 'refs/heads/main'
`;
  const commit = "${{ env.COMMIT }}";
  assert.deepEqual(
    checkSigningIdentity(flux, release(checkoutGates + gates + checkoutReleased(commit))),
    [],
  );
  for (const steps of [
    checkoutReleased(commit) + checkoutGates + gates,
    checkoutGates + gates + checkoutReleased("refs/tags/${{ env.TAG }}"),
    checkoutGates + gates.replaceAll("gates/", "") + checkoutReleased(commit),
    checkoutGates.replace("path: gates", "path: gates\n          ref: ${{ env.TAG }}") +
      gates +
      checkoutReleased(commit),
    checkoutGates +
      checkoutReleased("refs/tags/${{ env.TAG }}").replace("ref:", "path: src\n          ref:") +
      gates +
      checkoutReleased(commit),
    checkoutGates + "      - run: scripts/build/prepare.sh\n" + gates + checkoutReleased(commit),
    checkoutGates +
      gates.replace(
        "      - run: gates/scripts/build/on-main.sh",
        "      - continue-on-error: true\n        run: gates/scripts/build/on-main.sh",
      ) +
      checkoutReleased(commit),
    checkoutGates +
      gates.replace(
        "      - run: gates/scripts/build/wait",
        "      - if: false\n        run: gates/scripts/build/wait",
      ) +
      checkoutReleased(commit),
  ]) {
    assert.equal(checkSigningIdentity(flux, release(steps)).length, 1, steps);
  }
  // SEC-13, CI-04: the subject substituted from main.bicep, built from the publishing repository.
  const substituted = flux.replace(/subject: .*/, 'subject: "${signing_subject}"');
  const bicep = (
    ref,
  ) => `var signingSubject = '^https://github\\\\.com/\${replace(repository, '.', '\\\\.')}/\\\\.github/workflows/release\\\\.yml@${ref}$'
module gitops 'modules/gitops.bicep' = {
  params: {
    substitute: {
      signing_subject: signingSubject
    }
  }
}
`;
  const ok = release(checkoutGates + gates + checkoutReleased(commit));
  assert.deepEqual(checkSigningIdentity(substituted, ok, bicep("refs/heads/main")), []);
  assert.equal(checkSigningIdentity(substituted, ok, bicep("refs/tags/v1")).length, 1);
  assert.equal(checkSigningIdentity(substituted, ok, "").length, 1);
});

test("Flux trusts only release.yml at main, and the signing jobs run only from main", async () => {
  const { checkSigningIdentity: check } = await import("./check-workflows.mjs");
  // Only the identity and ref findings; the gate order has its own test.
  const checkSigningIdentity = (...args) =>
    check(...args).filter((finding) => !finding.includes("gates/"));
  const flux = (ref) => `kind: OCIRepository
spec:
  verify:
    provider: cosign
    matchOIDCIdentity:
      - issuer: ^https://token\\.actions\\.githubusercontent\\.com$
        subject: ^https://github\\.com/example/breaking-b/\\.github/workflows/release\\.yml@${ref}$
`;
  const release = (condition) => `jobs:
  publish:
    if: ${condition}
  mapping-pack:
    if: ${condition}
`;
  const main = "github.ref == 'refs/heads/main' && true";
  assert.deepEqual(checkSigningIdentity(flux("refs/heads/main"), release(main)), []);
  assert.equal(checkSigningIdentity(flux("refs/tags/v.+"), release(main)).length, 1);
  assert.equal(checkSigningIdentity(flux("refs/heads/main"), release("true")).length, 2);
  const grouped = "!cancelled() && github.ref == 'refs/heads/main' && (a || b)";
  assert.deepEqual(checkSigningIdentity(flux("refs/heads/main"), release(`"${grouped}"`)), []);
  for (const escape of [
    "true || github.ref == 'refs/heads/main'",
    "github.ref == 'refs/heads/main' && a || b",
    "(github.ref == 'refs/heads/main' || a) && b",
    "github.ref == 'refs/heads/main && x' && y",
  ]) {
    assert.equal(
      checkSigningIdentity(flux("refs/heads/main"), release(`"${escape}"`)).length,
      2,
      escape,
    );
  }
});

test("each publishing job passes the gate all it needs and outlasts CI (CI-10)", async () => {
  const { checkReleaseGate } = await import("./check-workflows.mjs");
  const read = (f) => readFileSync(new URL(`../../${f}`, import.meta.url), "utf8");
  const ci = read(".github/workflows/ci.yml");
  const release = read(".github/workflows/release.yml");
  const gate = read("scripts/build/wait-for-host-test.sh");
  const workflow = (f) => read(`.github/workflows/${f}`);
  assert.deepEqual(checkReleaseGate(ci, release, gate, workflow), []);
  const broken = [
    [ci, release.replace(' "${PREVIOUS:-none}"', ""), /mapping-pack must call/],
    [ci, release.replace('150 "$PREVIOUS"', '90 "$PREVIOUS"'), /publish waits 90 minutes/],
    [ci, release.replace("timeout-minutes: 180", "timeout-minutes: 160"), /mapping-pack needs/],
    [ci, release.replace("fetch-depth: 0", "fetch-depth: 1"), /without the history/],
    [ci.replace("timeout-minutes: 75", "timeout-minutes: 120"), release, /minutes for CI/],
    [ci.replace("upgrade from ${{ env.PREVIOUS }}", "upgrade"), release, /other host test steps/],
  ];
  for (const [c, r, why] of broken) {
    assert.ok(c !== ci || r !== release, String(why));
    assert.match(checkReleaseGate(c, r, gate, workflow).join("\n"), why);
  }
  assert.match(
    checkReleaseGate(
      ci,
      release,
      gate.replace("accuracy.yml docs.yml", "accuracy.yml"),
      workflow,
    ).join(),
    /docs\.yml: wait-for/,
  );
  for (const on of [
    "pull_request:",
    "push: { branches: [other] }",
    "push: { branches: [main], paths: [docs] }",
  ])
    assert.equal(checkReleaseGate(ci, release, gate, () => `on:\n  ${on}\n`).length, 3, on);
});

test("CI's parts together run all of make check, and one job gives their result (CI-01)", async () => {
  const { checkParts } = await import("./check-workflows.mjs");
  const read = (f) => readFileSync(new URL(`../../${f}`, import.meta.url), "utf8");
  const ci = read(".github/workflows/ci.yml");
  const make = read("Makefile");
  assert.deepEqual(checkParts(ci, make), []);
  for (const [from, to, why] of [
    ["make budgets", "make testrest", /the parts run/],
    ["make lint licenses infra", "make lint infra", /the parts run/],
    ["SHARE=3/3", "SHARE=2/3", /not all of them/],
    ["SHARE=3/3", "SHARE=3/4", /not all of them/],
    ["if: always()", "if: success()", /must always run/],
    ['"$RESULT" = success', '"$RESULT" != failure', /must always run/],
  ]) {
    assert.ok(ci.includes(from), from);
    assert.match(checkParts(ci.replace(from, to), make).join("\n"), why);
  }
  assert.match(checkParts(ci, make.replace("check: build", "check: build docs")).join(), /docs/);
});
