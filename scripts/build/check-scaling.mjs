// Checks how the Helm chart scales (SCL-01, SCL-02): for each size preset, rendered as an Azure deployment sets it,
// with KEDA (Kubernetes Event-driven Autoscaling) and without it:
// - the api Deployment scales on processor use, and with KEDA on its request rate too;
// - with KEDA, the worker Deployment scales from zero on the PostgreSQL scaler's queue query.
//
// Usage: node scripts/build/check-scaling.mjs
import { execFileSync } from "node:child_process";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";
import { PRESETS } from "./check-connection-budget.mjs";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { loadAll } = require("js-yaml");

const root = fileURLToPath(new URL("../..", import.meta.url));
const CHART = "deploy/helm/breaking-b";

const component = (o) => o.metadata?.labels?.["app.kubernetes.io/component"];

/** What breaks SCL-01 or SCL-02 in rendered manifests; empty when nothing does. */
export function problems(objects, keda) {
  const found = [];
  const target = (unit) =>
    objects.find((o) => o.kind === "Deployment" && component(o) === unit)?.metadata.name;
  const scaler = (kind, unit) =>
    objects.find((o) => o.kind === kind && o.spec?.scaleTargetRef?.name === target(unit));
  if (keda) {
    const api = scaler("ScaledObject", "api");
    const types = api?.spec.triggers?.map((t) => t.type) ?? [];
    if (!types.includes("cpu")) found.push("api: no ScaledObject trigger on processor use");
    if (!types.includes("prometheus")) found.push("api: no ScaledObject trigger on request rate");
    const worker = scaler("ScaledObject", "worker");
    if (!worker?.spec.triggers?.some((t) => t.type === "postgresql"))
      found.push("worker: no ScaledObject trigger on queued jobs");
    if (worker && worker.spec.minReplicaCount !== 0) found.push("worker: does not scale to zero");
  } else {
    const api = scaler("HorizontalPodAutoscaler", "api");
    if (!api?.spec.metrics?.some((m) => m.type === "Resource" && m.resource?.name === "cpu"))
      found.push("api: no HorizontalPodAutoscaler on processor use");
  }
  return found;
}

function render(preset, keda) {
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
      "--set",
      `keda.enabled=${keda}`,
    ],
    { cwd: root, encoding: "utf8" },
  );
  return loadAll(out).filter(Boolean);
}

function main() {
  const found = PRESETS.flatMap((preset) =>
    [true, false].flatMap((keda) =>
      problems(render(preset, keda), keda).map(
        (p) => `${preset}, KEDA ${keda ? "on" : "off"}: ${p}`,
      ),
    ),
  );
  if (found.length) {
    console.error(found.join("\n"));
    process.exit(1);
  }
  console.log(
    `check-scaling: ${PRESETS.length} presets scale as SCL-01 and SCL-02 say, with KEDA and without.`,
  );
}

if (process.argv[1] === fileURLToPath(import.meta.url)) main();
