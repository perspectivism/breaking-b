// Checks deploy/flux against deploy/bicep (INF-01, K8S-01): every ${name} the Flux manifests use is one the Bicep
// deployment substitutes, and the reverse; then fills each in as Flux does, after Kustomize has dropped the
// manifests' quotes, with a placeholder of its kind, and renders the chart with the HelmRelease's values, with and
// without AI and Grafana, so a value the chart's schema or templates refuse fails here, not in a cluster.
//
// Usage: node scripts/build/check-flux.mjs   (needs helm)
import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from "node:fs";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { dump, loadAll } = require("js-yaml");

const root = fileURLToPath(new URL("../..", import.meta.url));
const LIMITS = '{"dailyRequests":40}';
const GUID = "00000000-0000-0000-0000-000000000000";

/** The keys of main.bicep's substitute object. */
export function substituted(bicep) {
  const block = /substitute: \{\n([\s\S]*?)\n {4}\}/.exec(bicep)?.[1];
  if (!block) throw new Error("main.bicep has no substitute block");
  return block
    .split("\n")
    .map((l) => /^\s+(\w+):/.exec(l)?.[1])
    .filter(Boolean);
}

/** The keys whose value main.bicep puts in single quotes of its own, so that it stays a string in YAML. */
export function quoted(bicep) {
  return [...bicep.matchAll(/^ {6}(\w+): '\\'.*\\''$/gm)].map((m) => m[1]);
}

/**
 * A manifest as Flux substitutes into it: the Kustomize build that comes first writes a quoted "${name}" without
 * its quotes (kubectl kustomize deploy/flux shows it).
 */
export function kustomized(text) {
  return text.replaceAll(/(["'])(\$\{\w+\})\1/g, "$2");
}

/** The ${name} variables a manifest uses. */
export function used(text) {
  return [...new Set([...text.matchAll(/\$\{(\w+)\}/g)].map((m) => m[1]))];
}

/** A placeholder of the variable's kind, by its name. */
export function placeholder(name) {
  if (/_id$|_object_id$|client_id$/.test(name)) return GUID;
  if (/replicas$/.test(name)) return "2";
  if (name === "app_memory") return "3Gi";
  if (name === "db_readers") return "[]";
  // Free text that YAML would not read as a string.
  if (name === "ai_limits") return LIMITS;
  if (name === "archive_group") return "12345";
  if (name === "image_digest" || name === "chart_digest") return `sha256:${"0".repeat(64)}`;
  if (name === "public_url") return "https://breaking-b.example.com";
  if (name === "hostname") return "breaking-b.example.com";
  if (name === "grafana_enabled") return "true";
  if (name === "grafana_hostname") return "grafana.example.com";
  if (name === "certificate_uri")
    return "https://kv-example.vault.azure.net/certificates/breaking-b";
  if (name === "web_scope") return "https://breaking-b.example.com/mcp/app.access";
  if (name === "foundry_endpoint") return "https://ai-example.openai.azure.com/";
  if (name === "foundry_region") return "eastus2";
  if (name === "chart_version") return "0.1.0";
  return `example-${name.replaceAll("_", "-")}`;
}

/**
 * AI-11: every container given a Foundry endpoint is also given each role's deployment, since the Azure deployment
 * names them after their role and the application would otherwise call a deployment named after the model.
 */
export function missingRoleSettings(objects, roles) {
  const out = [];
  for (const o of objects) {
    const spec =
      o?.spec?.template?.spec ??
      o?.spec?.jobTemplate?.spec?.template?.spec ??
      o?.spec?.jobTargetRef?.template?.spec;
    for (const c of spec?.containers ?? []) {
      const env = new Map((c.env ?? []).map((e) => [e.name, e.value]));
      if (!env.get("Foundry__Endpoint")) continue;
      for (const role of roles)
        if (!env.get(`Foundry__Roles__${role}__Deployment`))
          out.push(
            `${o.kind}/${o.metadata?.name} ${c.name} has a Foundry endpoint but no ${role} deployment`,
          );
    }
  }
  return out;
}

function main() {
  const dir = join(root, "deploy/flux");
  const text = readdirSync(dir)
    .filter((f) => f.endsWith(".yaml"))
    .map((f) => readFileSync(join(dir, f), "utf8"))
    .join("\n---\n");
  const bicep = readFileSync(join(root, "deploy/bicep/main.bicep"), "utf8");
  const keys = substituted(bicep);
  const strings = quoted(bicep);
  const vars = used(text);
  const problems = [
    ...vars
      .filter((v) => !keys.includes(v))
      .map((v) => `deploy/flux uses \${${v}}, which main.bicep does not set`),
    ...keys
      .filter((k) => !vars.includes(k))
      .map((k) => `main.bicep sets ${k}, which deploy/flux does not use`),
  ];
  // The chart's objects with every variable filled in, those of AI and Grafana empty when they are off.
  const render = (ai) => {
    const off = (v) => (v === "grafana_enabled" ? "false" : "");
    const value = (v) => (!ai && /^(ai|foundry|grafana)_/.test(v) ? off(v) : placeholder(v));
    const filled = kustomized(text).replaceAll(/\$\{(\w+)\}/g, (_, v) =>
      strings.includes(v) ? `'${value(v)}'` : value(v),
    );
    const work = mkdtempSync(join(tmpdir(), "bb-flux-"));
    try {
      const release = loadAll(filled).find((o) => o?.kind === "HelmRelease");
      writeFileSync(join(work, "values.yaml"), dump(release.spec.values));
      return loadAll(
        execFileSync(
          "helm",
          [
            "template",
            release.spec.releaseName,
            "deploy/helm/breaking-b",
            "-f",
            join(work, "values.yaml"),
          ],
          { cwd: root, stdio: ["ignore", "pipe", "inherit"], encoding: "utf8" },
        ),
      );
    } catch {
      problems.push(
        `the chart refuses the HelmRelease's values, AI and Grafana ${ai ? "on" : "off"}`,
      );
      return null;
    } finally {
      rmSync(work, { recursive: true, force: true });
    }
  };
  const roles = Object.keys(
    JSON.parse(readFileSync(join(root, "data/ai/models.json"), "utf8")).roles,
  );
  const on = render(true);
  if (on) problems.push(...missingRoleSettings(on, roles));
  const saved = on
    ?.flatMap((o) => o?.spec?.template?.spec?.containers ?? [])
    .find((c) => c.name === "ai-limits")
    ?.command.at(-1);
  if (on && saved !== LIMITS)
    problems.push(`the chart saves the AI limits ${saved}, not ${LIMITS}`);
  render(false);
  if (problems.length) {
    console.error(problems.join("\n"));
    process.exit(1);
  }
  console.log(`deploy/flux: ${vars.length} substituted values, chart renders`);
}

if (process.argv[1] === fileURLToPath(import.meta.url)) main();
