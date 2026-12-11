// Checks the Helm chart's database connections against the budget (SCL-12): for each size preset, renders the
// chart as an Azure deployment sets it (deploy/helm/breaking-b/tests/values-azure.yaml, KEDA on) and counts the
// most connections each unit can open at once, its pool size times its most pods or runs:
// - api and worker: the most replicas their ScaledObject or HorizontalPodAutoscaler allows;
// - ingestion: one run of each CronJob (they forbid overlap) and the ScaledJob's most Jobs;
// - Jobs: their pool; the migration Job one more, its single connection to the server's own database (Logins).
// The counts and totals must equal the table in docs/specification/database.md#connections, and each total must
// stay below the server's limit in the same table.
//
// Usage: node scripts/build/check-connection-budget.mjs
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { loadAll } = require("js-yaml");

const root = fileURLToPath(new URL("../..", import.meta.url));
const CHART = "deploy/helm/breaking-b";
export const PRESETS = ["small", "standard", "large"];

/** The pool size in a container's connection string, or null when it has none. */
export function poolOf(podSpec) {
  for (const container of podSpec?.containers ?? []) {
    const value = container.env?.find((e) => e.name === "ConnectionStrings__Database")?.value;
    const pool = /Maximum Pool Size=(\d+)/.exec(value ?? "");
    if (value) {
      if (!pool)
        throw new Error(`${container.name}: a connection string without Maximum Pool Size`);
      return Number(pool[1]);
    }
  }
  return null;
}

/** The most connections each unit can hold at once, from rendered manifests. */
export function count(objects) {
  const scaled = new Map();
  for (const o of objects) {
    if (o.kind === "ScaledObject") scaled.set(o.spec.scaleTargetRef.name, o.spec.maxReplicaCount);
    if (o.kind === "HorizontalPodAutoscaler")
      scaled.set(o.spec.scaleTargetRef.name, o.spec.maxReplicas);
  }
  const units = { api: 0, worker: 0, ingestion: 0 };
  for (const o of objects) {
    const component = o.metadata?.labels?.["app.kubernetes.io/component"];
    if (o.kind === "Deployment") {
      const pool = poolOf(o.spec.template.spec);
      if (pool === null) continue;
      const most = scaled.get(o.metadata.name) ?? o.spec.replicas ?? 1;
      if (!(component in units))
        throw new Error(`${o.metadata.name}: a database client outside the budget`);
      units[component] += most * pool;
    } else if (o.kind === "CronJob") {
      if (o.spec.concurrencyPolicy !== "Forbid")
        throw new Error(`${o.metadata.name}: runs may overlap`);
      units.ingestion += poolOf(o.spec.jobTemplate.spec.template.spec) ?? 0;
    } else if (o.kind === "ScaledJob") {
      units.ingestion += o.spec.maxReplicaCount * (poolOf(o.spec.jobTargetRef.template.spec) ?? 0);
    } else if (o.kind === "Job") {
      const migrates = o.spec.template.spec.containers.some((c) => c.command?.at(-1) === "migrate");
      units.ingestion += (poolOf(o.spec.template.spec) ?? 0) + (migrates ? 1 : 0);
    }
  }
  return units;
}

/** The budget table: each row's number per preset, by the start of its first cell. */
export function budget(markdown) {
  const section = markdown.split(/^## Connections$/m)[1]?.split(/^## /m)[0];
  if (!section) throw new Error("database.md has no Connections section");
  const rows = {};
  for (const line of section
    .split("\n")
    .filter((l) => l.startsWith("| ") && !l.startsWith("| ---"))) {
    const cells = line
      .split("|")
      .slice(1, -1)
      .map((c) => c.trim());
    const numbers = cells
      .slice(1)
      .map((c) => Number(/([\d,]+)\**$/.exec(c)?.[1].replaceAll(",", "")));
    rows[cells[0].replaceAll("*", "")] = numbers;
  }
  const row = (start) => {
    const key = Object.keys(rows).find((k) => k.startsWith(start));
    if (!key) throw new Error(`database.md's budget has no row starting "${start}"`);
    return rows[key];
  };
  return {
    api: row("API pods"),
    worker: row("Workers"),
    ingestion: row("Ingestion"),
    reserve: row("Autoscaler"),
    total: row("Total"),
    limit: row("Server"),
  };
}

function render(preset) {
  const out = execFileSync(
    "helm",
    [
      "template",
      "breaking-b",
      CHART,
      "-f",
      `${CHART}/tests/values-azure.yaml`,
      "-f",
      `${CHART}/values-${preset}.yaml`,
    ],
    { cwd: root, encoding: "utf8" },
  );
  return loadAll(out).filter(Boolean);
}

function main() {
  const table = budget(readFileSync(`${root}/docs/specification/database.md`, "utf8"));
  const problems = [];
  PRESETS.forEach((preset, i) => {
    const units = count(render(preset));
    const total = units.api + units.worker + units.ingestion + table.reserve[i];
    for (const [name, value] of Object.entries({ ...units, total })) {
      if (value !== table[name][i])
        problems.push(`${preset}: ${name} opens ${value}, the budget says ${table[name][i]}`);
    }
    if (total >= table.limit[i])
      problems.push(`${preset}: ${total} connections reach the server's limit, ${table.limit[i]}`);
    console.log(
      `${preset}: api ${units.api}, worker ${units.worker}, ingestion ${units.ingestion}, total ${total} of ${table.limit[i]}`,
    );
  });
  if (problems.length) {
    console.error(problems.join("\n"));
    process.exit(1);
  }
}

if (process.argv[1] === fileURLToPath(import.meta.url)) main();
