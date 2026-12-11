// Checks deploy/flux against deploy/bicep (INF-01, K8S-01): every ${name} the Flux manifests use is one the Bicep
// deployment substitutes, and the reverse; then fills each with a placeholder of its kind and renders the chart
// with the HelmRelease's values, so a value the chart's schema or templates refuse fails here, not in a cluster.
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

/** The ${name} variables a manifest uses. */
export function used(text) {
  return [...new Set([...text.matchAll(/\$\{(\w+)\}/g)].map((m) => m[1]))];
}

/** A placeholder of the variable's kind, by its name. */
export function placeholder(name) {
  if (/_id$|_object_id$|client_id$/.test(name) && !/^dns_zone_id$/.test(name)) return GUID;
  if (/replicas$/.test(name)) return "2";
  if (name === "db_readers") return "[]";
  if (name === "image_digest") return `sha256:${"0".repeat(64)}`;
  if (name === "public_url") return "https://breaking-b.example.com";
  if (name === "hostname") return "breaking-b.example.com";
  if (name === "certificate_uri")
    return "https://kv-example.vault.azure.net/certificates/breaking-b";
  if (name === "web_scope") return "https://breaking-b.example.com/mcp/app.access";
  if (name === "foundry_endpoint") return "https://ai-example.openai.azure.com/";
  if (name === "dns_zone_id") return "";
  if (name === "chart_version") return "0.1.0";
  return `example-${name.replaceAll("_", "-")}`;
}

function main() {
  const dir = join(root, "deploy/flux");
  const text = readdirSync(dir)
    .filter((f) => f.endsWith(".yaml"))
    .map((f) => readFileSync(join(dir, f), "utf8"))
    .join("\n---\n");
  const keys = substituted(readFileSync(join(root, "deploy/bicep/main.bicep"), "utf8"));
  const vars = used(text);
  const problems = [
    ...vars
      .filter((v) => !keys.includes(v))
      .map((v) => `deploy/flux uses \${${v}}, which main.bicep does not set`),
    ...keys
      .filter((k) => !vars.includes(k))
      .map((k) => `main.bicep sets ${k}, which deploy/flux does not use`),
  ];
  const filled = text.replaceAll(/\$\{(\w+)\}/g, (_, v) => placeholder(v));
  const release = loadAll(filled).find((o) => o?.kind === "HelmRelease");
  const work = mkdtempSync(join(tmpdir(), "bb-flux-"));
  try {
    writeFileSync(join(work, "values.yaml"), dump(release.spec.values));
    execFileSync(
      "helm",
      [
        "template",
        release.spec.releaseName,
        "deploy/helm/breaking-b",
        "-f",
        join(work, "values.yaml"),
      ],
      {
        cwd: root,
        stdio: ["ignore", "ignore", "inherit"],
      },
    );
  } catch {
    problems.push("the chart refuses the HelmRelease's values");
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
  if (problems.length) {
    console.error(problems.join("\n"));
    process.exit(1);
  }
  console.log(`deploy/flux: ${vars.length} substituted values, chart renders`);
}

if (process.argv[1] === fileURLToPath(import.meta.url)) main();
