import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import {
  presetProblems,
  problems,
  resources,
  serverOrderProblems,
} from "./check-azure-settings.mjs";
import { budget, count, poolOf } from "./check-connection-budget.mjs";
import {
  kustomized,
  missingRoleSettings,
  placeholder,
  quoted,
  substituted,
  used,
} from "./check-flux.mjs";
import { problems as scalingProblems } from "./check-scaling.mjs";

test("the macOS workflow runs every part of the deploy script tests, each once", () => {
  const read = (path) => readFileSync(new URL(`../../${path}`, import.meta.url), "utf8");
  const parts = /^PARTS=\((.+)\)$/mu.exec(read("scripts/test-deploy.sh"))[1].split(" ");
  const entries = /^ +parts: \[(.+)\]$/mu.exec(
    read(".github/workflows/deploy-scripts-macos.yml"),
  )[1];
  assert.deepEqual(entries.split(/,? /u).sort(), parts.sort());
});

test("the guardrail of every model deployment blocks attacks typed in a prompt and hidden in a document", () => {
  const path = new URL("../../data/ai/guardrail.json", import.meta.url);
  const { contentFilters } = JSON.parse(readFileSync(path, "utf8"));
  for (const name of ["Jailbreak", "Indirect Attack"])
    assert.ok(
      contentFilters.some(
        (f) => f.name === name && f.source === "Prompt" && f.enabled && f.blocking,
      ),
      name,
    );

  // Azure lets everyone stop blocking on what is sent, and only customers it has approved on what comes back.
  for (const name of ["Hate", "Selfharm", "Sexual", "Violence"])
    for (const source of ["Prompt", "Completion"]) {
      const filter = contentFilters.find((f) => f.name === name && f.source === source);
      assert.ok(filter.enabled, name);
      assert.ok(
        filter.blocking || source === "Prompt",
        `${name}: Azure refuses an answer filter that does not block`,
      );
    }
});

const pod = (pool) => ({
  containers: [
    {
      name: "c",
      env: [{ name: "ConnectionStrings__Database", value: `Host=h;Maximum Pool Size=${pool}` }],
    },
  ],
});

test("connections count each unit's pool times its most pods or runs", () => {
  const objects = [
    {
      kind: "Deployment",
      metadata: { name: "r-api", labels: { "app.kubernetes.io/component": "api" } },
      spec: { replicas: 1, template: { spec: pod(15) } },
    },
    { kind: "ScaledObject", spec: { scaleTargetRef: { name: "r-api" }, maxReplicaCount: 3 } },
    {
      kind: "Deployment",
      metadata: { name: "r-worker", labels: { "app.kubernetes.io/component": "worker" } },
      spec: { replicas: 2, template: { spec: pod(5) } },
    },
    {
      kind: "Deployment",
      metadata: { name: "r-grafana", labels: { "app.kubernetes.io/component": "grafana" } },
      spec: { template: { spec: { containers: [{ name: "g" }] } } },
    },
    {
      kind: "CronJob",
      metadata: { name: "r-ingest" },
      spec: { concurrencyPolicy: "Forbid", jobTemplate: { spec: { template: { spec: pod(3) } } } },
    },
    {
      kind: "ScaledJob",
      spec: { maxReplicaCount: 2, jobTargetRef: { template: { spec: pod(3) } } },
    },
    { kind: "Job", spec: { template: { spec: pod(1) } } },
    {
      kind: "Job",
      spec: {
        template: {
          spec: {
            containers: [{ ...pod(2).containers[0], command: ["dotnet", "w.dll", "migrate"] }],
          },
        },
      },
    },
  ];
  // The migration Job adds its one connection to the server's own database.
  assert.deepEqual(count(objects), { api: 45, worker: 10, ingestion: 3 + 6 + 1 + (2 + 1) });
});

test("overlapping runs and pools without a size are refused", () => {
  const overlapping = {
    kind: "CronJob",
    metadata: { name: "x" },
    spec: { concurrencyPolicy: "Allow", jobTemplate: { spec: { template: { spec: pod(3) } } } },
  };
  assert.throws(() => count([overlapping]), /overlap/);
  assert.throws(
    () =>
      poolOf({
        containers: [
          { name: "c", env: [{ name: "ConnectionStrings__Database", value: "Host=h" }] },
        ],
      }),
    /Maximum Pool Size/,
  );
});

test("the budget table is read by row, numbers with thousands separators", () => {
  const md = [
    "## Connections",
    "| Use | Small | Standard | Large |",
    "| --- | --- | --- | --- |",
    "| API pods at their maximum, 15 each | 3 pods: 45 | 6 pods: 90 | 12 pods: 180 |",
    "| Workers at their maximum | 2: 10 | 5: 25 | 10: 50 |",
    "| Ingestion runs | 11 | 11 | 11 |",
    "| Autoscaler, administration, spare | 15 | 15 | 15 |",
    "| **Total** | **81** | **141** | **256** |",
    "| Server and its limit | B2s: 414 | D2ds_v5: 844 | D4ds_v5: 1,703 |",
    "## Next",
  ].join("\n");
  const b = budget(md);
  assert.deepEqual(b.api, [45, 90, 180]);
  assert.deepEqual(b.total, [81, 141, 256]);
  assert.deepEqual(b.limit, [414, 844, 1703]);
});

test("Flux variables are matched between Bicep and the manifests", () => {
  const bicep = "    substitute: {\n      client_id: x\n      db_host: y\n    }\n";
  assert.deepEqual(substituted(bicep), ["client_id", "db_host"]);
  assert.deepEqual(used('a: "${client_id}"\nb: ${db_host}\nc: ${client_id}'), [
    "client_id",
    "db_host",
  ]);
  assert.equal(placeholder("api_client_id"), "00000000-0000-0000-0000-000000000000");
});

test("Flux fills a variable in after the manifest's quotes are gone", () => {
  assert.equal(
    kustomized(`a: "\${x}"\nb: '\${y}'\nc: "\${x}/z"`),
    `a: \${x}\nb: \${y}\nc: "\${x}/z"`,
  );
  const bicep = "      a: '\\'${limits}\\''\n      b: limits\n      c: 'https://${host}'\n";
  assert.deepEqual(quoted(bicep), ["a"]);
});

test("Azure settings are found in nested deployments and must be literal", () => {
  const cluster = (local) => ({
    type: "Microsoft.ContainerService/managedClusters",
    properties: {
      disableLocalAccounts: local,
      apiServerAccessProfile: {
        authorizedIPRanges: "[if(empty(x), createArray('0.0.0.0/32'), x)]",
      },
    },
  });
  const template = {
    resources: [
      {
        type: "Microsoft.Resources/deployments",
        properties: { template: { resources: { c: cluster(true) } } },
      },
    ],
  };
  assert.equal(resources(template).length, 2);
  assert.ok(!problems(template).some((p) => p.includes("disableLocalAccounts")));
  const open = { resources: [cluster("[parameters('local')]")] };
  assert.ok(problems(open).some((p) => p.includes("disableLocalAccounts")));
  assert.ok(
    problems({ resources: [] }).some((p) => p.startsWith("no Microsoft.Storage/storageAccounts")),
  );
});

test("[DEP-04] every size preset deploy.sh reads must be a literal value", () => {
  const preset = {
    tier: "Free",
    systemVmSize: "Standard_D4as_v6",
    vmSize: "Standard_D2as_v6",
    userMin: 1,
    userMax: 3,
    dbSku: "Standard_B2s",
    dbTier: "Burstable",
    dbGiB: 32,
    chart: "[variables('chart')]",
  };
  const presets = { small: preset, standard: preset, large: preset };
  assert.deepEqual(presetProblems({ variables: { presets } }), []);
  const expression = { ...preset, systemVmSize: "[variables('systemVmSize')]" };
  assert.deepEqual(presetProblems({ variables: { presets: { ...presets, large: expression } } }), [
    "size preset large systemVmSize is \"[variables('systemVmSize')]\", not a literal value",
  ]);
  assert.equal(presetProblems({ variables: {} }).length, 24);
});

test("[INF-01] the database server's settings are written one at a time, whatever is off", () => {
  const type = "Microsoft.DBforPostgreSQL/flexibleServers/configurations";
  const id = (name) => `[resourceId('${type}', variables('server'), '${name}')]`;
  const child = (name, dependsOn, more = {}) => ({
    type,
    name: `[format('{0}/{1}', variables('server'), '${name}')]`,
    dependsOn: dependsOn.map(id),
    ...more,
  });
  const optional = { condition: "[parameters('auditLogs')]" };
  const order = (...children) => serverOrderProblems({ resources: children }).length;
  assert.equal(order(child("a", []), child("b", ["a"]), child("c", ["b"])), 0);
  assert.equal(order(child("a", []), child("b", ["a"]), child("c", ["a"])), 1);
  // b is left out with audit logging off, and then c waits for nothing.
  assert.equal(order(child("a", []), child("b", ["a"], optional), child("c", ["b"])), 1);
  assert.equal(order(child("a", []), child("b", ["a"], optional), child("c", ["a", "b"])), 0);
  assert.equal(order({ type, name: "[variables('child')]" }), 1);
});

test("[INF-02] a budget's notifications must name the deployment", () => {
  const budget = (key) => ({
    resources: [
      { type: "Microsoft.Consumption/budgets", properties: { notifications: { [key]: {} } } },
    ],
  });
  const about = (t) => problems(t).filter((p) => p.includes("budget"));
  assert.deepEqual(about(budget("[format('actual80_{0}', variables('mark'))]")), []);
  assert.equal(about(budget("actual80")).length, 1);
});

test("api scales on processor use and requests, the worker from zero on its queue", () => {
  const deployment = (unit) => ({
    kind: "Deployment",
    metadata: { name: `r-${unit}`, labels: { "app.kubernetes.io/component": unit } },
  });
  const scaled = (unit, triggers, minReplicaCount = 1) => ({
    kind: "ScaledObject",
    spec: {
      scaleTargetRef: { name: `r-${unit}` },
      minReplicaCount,
      triggers: triggers.map((type) => ({ type })),
    },
  });
  const good = [
    deployment("api"),
    deployment("worker"),
    scaled("api", ["cpu", "prometheus"]),
    scaled("worker", ["postgresql"], 0),
  ];
  assert.deepEqual(scalingProblems(good, true), []);
  const bad = [
    deployment("api"),
    deployment("worker"),
    scaled("api", ["cpu"]),
    scaled("worker", ["postgresql"], 1),
  ];
  assert.deepEqual(scalingProblems(bad, true), [
    "api: no ScaledObject trigger on request rate",
    "worker: does not scale to zero",
  ]);
  const hpa = (metrics) => ({
    kind: "HorizontalPodAutoscaler",
    spec: { scaleTargetRef: { name: "r-api" }, metrics },
  });
  assert.deepEqual(
    scalingProblems(
      [deployment("api"), hpa([{ type: "Resource", resource: { name: "cpu" } }])],
      false,
    ),
    [],
  );
  assert.deepEqual(
    scalingProblems(
      [deployment("api"), hpa([{ type: "Resource", resource: { name: "memory" } }])],
      false,
    ),
    ["api: no HorizontalPodAutoscaler on processor use"],
  );
});

test("[AI-11] a container with a Foundry endpoint needs every role's deployment", () => {
  const pod = (env) => ({
    kind: "Deployment",
    metadata: { name: "r-api" },
    spec: { template: { spec: { containers: [{ name: "api", env }] } } },
  });
  const endpoint = { name: "Foundry__Endpoint", value: "https://ai-example.openai.azure.com/" };
  const deployment = (role) => ({
    name: `Foundry__Roles__${role}__Deployment`,
    value: `${role}-model`,
  });
  assert.deepEqual(missingRoleSettings([pod([endpoint, deployment("a")])], ["a", "b"]), [
    "Deployment/r-api api has a Foundry endpoint but no b deployment",
  ]);
  assert.deepEqual(
    missingRoleSettings([pod([endpoint, deployment("a"), deployment("b")])], ["a", "b"]),
    [],
  );
  assert.deepEqual(missingRoleSettings([pod([])], ["a"]), []);
});
