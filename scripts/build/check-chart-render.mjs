// Checks what the Helm chart renders for the portable installation and for restore (K8S-01, K8S-02, SEC-08, ADM-06,
// OBS-06): an ingress of the operator's own reaches api and Grafana when its namespace is named; the archive claim
// takes the access mode given; ingest.suspend stops every ingest schedule; the restore Job has resources; api is
// given Grafana's address under the public one; a smallest number of replicas above the largest is refused.
//
// Usage: node scripts/build/check-chart-render.mjs   (needs helm)
// Exit 1 on a finding.
import { execFileSync, spawnSync } from "node:child_process";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { loadAll } = require("js-yaml");
const root = fileURLToPath(new URL("../../", import.meta.url));
const chart = "deploy/helm/breaking-b";

/** The chart's objects with the Azure test values and the given --set pairs. */
export function render(sets, upgrade = false) {
  const args = ["template", "breaking-b", chart, "-f", `${chart}/tests/values-azure.yaml`];
  if (upgrade) args.push("--is-upgrade");
  for (const s of sets) args.push("--set", s);
  const text = execFileSync("helm", args, {
    cwd: root,
    encoding: "utf8",
    stdio: ["ignore", "pipe", "inherit"],
  });
  return loadAll(text).filter((o) => o && typeof o === "object");
}

/** Whether the chart refuses the given --set pairs. */
function refuses(sets) {
  const args = ["template", "breaking-b", chart, "-f", `${chart}/tests/values-azure.yaml`];
  for (const s of sets) args.push("--set", s);
  return spawnSync("helm", args, { cwd: root }).status !== 0;
}

const find = (objects, kind, name) =>
  objects.find((o) => o.kind === kind && o.metadata?.name === name);
const env = (container, name) => container?.env?.find((e) => e.name === name)?.value;

export function findings() {
  const out = [];
  const portable = ["gateway.enabled=false", "keda.enabled=false", "archive.type=pvc"];

  // SEC-08: with gateway.enabled false and an ingress namespace named, api and Grafana take traffic from it alone.
  const own = render([...portable, "networkPolicy.gatewayNamespace=ingress-nginx"]);
  for (const unit of ["api", "grafana"]) {
    const from = find(own, "NetworkPolicy", `breaking-b-${unit}`)?.spec?.ingress?.[0]?.from?.[0];
    if (from?.namespaceSelector?.matchLabels?.["kubernetes.io/metadata.name"] !== "ingress-nginx")
      out.push(`${unit}: an ingress namespace named with the gateway off is not let in`);
  }
  const closed = render(portable);
  for (const unit of ["api", "grafana"]) {
    if ((find(closed, "NetworkPolicy", `breaking-b-${unit}`)?.spec?.ingress ?? []).length !== 0)
      out.push(`${unit}: with no gateway and no ingress namespace, traffic is let in`);
  }

  // SCL-01, SCL-02: a range of replicas Kubernetes or KEDA would refuse is refused before anything is applied.
  for (const [sets, refused] of [
    [["api.autoscaling.minReplicas=4", "api.autoscaling.maxReplicas=3"], true],
    [["worker.minReplicas=3", "worker.maxReplicas=2"], true],
    [["worker.maxReplicas=0"], true],
    [["api.autoscaling.minReplicas=3", "api.autoscaling.maxReplicas=3"], false],
  ])
    if (refuses(sets) !== refused)
      out.push(`replicas: ${sets.join(", ")} is ${refused ? "accepted" : "refused"}`);

  // K8S-01: a pod that is replaced goes on answering while new requests can still be sent to it, then has time to finish.
  const pod = find(closed, "Deployment", "breaking-b-api")?.spec?.template?.spec;
  const pause = pod?.containers?.[0]?.lifecycle?.preStop?.sleep?.seconds ?? 0;
  if (pause < 5 || (pod?.terminationGracePeriodSeconds ?? 0) < pause + 30)
    out.push(
      "api: a stopping pod does not wait for traffic to move away, then finish its requests",
    );

  // ADR 0014: the pods AKS makes for the gateway's certificate and address record run as this account, and Microsoft
  // requires both marks on it (https://learn.microsoft.com/azure/aks/app-routing-gateway-api-dns-tls, retrieved 2026-12-29).
  const holder = find(render([]), "ServiceAccount", "breaking-b-certificate")?.metadata;
  if (
    holder?.labels?.["azure.workload.identity/use"] !== "true" ||
    !holder?.annotations?.["azure.workload.identity/client-id"]
  )
    out.push("certificate: its service account lacks Workload ID's label or client ID");

  // K8S-02: the archive claim's access mode.
  const many = render([...portable, "archive.accessMode=ReadWriteMany"]);
  if (
    find(many, "PersistentVolumeClaim", "breaking-b-archive")?.spec?.accessModes?.[0] !==
    "ReadWriteMany"
  )
    out.push("archive: archive.accessMode is not applied to the claim");

  // OBS-06: ingest.suspend stops every schedule, KEDA's included.
  const withFoundry = "foundry.endpoint=https://ai-example.openai.azure.com/";
  const stopped = [
    ...render([...portable, withFoundry, "ingest.suspend=true"]),
    ...render(["keda.enabled=true", withFoundry, "ingest.suspend=true"]),
  ];
  const cronJobs = stopped.filter((o) => o.kind === "CronJob");
  if (cronJobs.length < 3 || cronJobs.some((c) => c.spec.suspend !== true))
    out.push("ingest.suspend: a CronJob keeps its schedule");
  // KEDA's are the data requests and, with Foundry, search by meaning.
  const scaledJobs = stopped.filter((o) => o.kind === "ScaledJob");
  if (
    scaledJobs.length !== 2 ||
    scaledJobs.some((s) => s.metadata.annotations?.["autoscaling.keda.sh/paused"] !== "true")
  )
    out.push("ingest.suspend: a ScaledJob is not paused");

  // K8S-01: the restore Job states its resources.
  const restore = find(render(["restore.prepare=true"], true), "Job", "breaking-b-restore-prepare");
  const resources = restore?.spec?.template?.spec?.containers?.[0]?.resources;
  if (!resources?.requests?.memory || !resources?.limits?.memory)
    out.push("restore: the Job has no memory request and limit");

  // ADM-06: the Status page's Grafana address.
  const api = find(render([]), "Deployment", "breaking-b-api")?.spec?.template?.spec
    ?.containers?.[0];
  const url = env(api, "Status__GrafanaUrl");
  if (!url?.startsWith("https://") || !url.endsWith("/grafana/"))
    out.push(`api: Status__GrafanaUrl is ${url}`);
  return out;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const out = findings();
  for (const f of out) console.error(f);
  if (out.length) process.exit(1);
  console.log(
    "check-chart-render: ingress, archive, ingest suspension, restore and Status settings render as documented",
  );
}
