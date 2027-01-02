import assert from "node:assert/strict";
import { test } from "node:test";
import {
  compareAlerts,
  compareGrafana,
  counterProblems,
  dashboardQueries,
  GRAFANA,
  ini,
  instantProblems,
  instruments,
  LONG_RUNNING,
  menuProblems,
  metricsIn,
  promName,
  table,
} from "./check-observability.mjs";

test("names follow Prometheus's default OTLP translation", () => {
  assert.equal(
    promName("breakingb.price.duration", "s", "histogram"),
    "breakingb_price_duration_seconds",
  );
  assert.equal(promName("breakingb.price", "{request}", "counter"), "breakingb_price_total");
  assert.equal(
    promName("breakingb.ingest.failed_runs", "{run}", "gauge"),
    "breakingb_ingest_failed_runs",
  );
  assert.equal(promName("breakingb.ai.evaluation", "1", "gauge"), "breakingb_ai_evaluation_ratio");
  assert.equal(promName("process.memory", "By", "gauge"), "process_memory_bytes");
  assert.equal(promName("queue.seconds", "s", "gauge"), "queue_seconds");
});

test("instruments are read from C# sources, histograms with their series", () => {
  const source = `
    Meter.CreateHistogram(
        "a.duration", "s", "How long.", advice: null);
    Meter.CreateCounter<long>("a.calls", "{call}", "Calls.");
    meter.CreateObservableGauge("a.age", () => Read(s => s.Age), "s", "Age.");`;
  assert.deepEqual(instruments(source), [
    "a_duration_seconds_bucket",
    "a_duration_seconds_count",
    "a_duration_seconds_sum",
    "a_calls_total",
    "a_age_seconds",
  ]);
});

test("[OBS-03] metric names are found outside label matchers, groupings and variables", () => {
  assert.deepEqual(
    metricsIn(
      'histogram_quantile(0.95, sum by (le, http_route) (rate(x_seconds_bucket{http_route="/a_b"}[5m]))) / y_total * $input_price',
    ),
    ["x_seconds_bucket", "y_total"],
  );
  assert.deepEqual(metricsIn("label_values(kube_pod_status_phase, namespace)"), [
    "kube_pod_status_phase",
  ]);
  assert.deepEqual(metricsIn("sum(increase(a_total[$__range])) * 7 / 1000"), ["a_total"]);
});

test("[OBS-05] alerts must match the table, its severities and runbooks", () => {
  const markdown = `# Ops\n\n## Alerts\n\nEach links a runbook.\n\n| Alert | Fires when | Severity |\n| --- | --- | --- |\n| AI failing | Often | Warning |\n| Budget | Azure's own budget alert | Warning |\n\nAfter.\n`;
  const rows = table(markdown, "Alerts");
  assert.deepEqual(rows, [
    ["AI failing", "Often", "Warning"],
    ["Budget", "Azure's own budget alert", "Warning"],
  ]);
  const good = {
    alert: "AiFailing",
    labels: { severity: "warning" },
    annotations: { summary: "s", runbook: "docs/runbooks/ai-failing.md" },
  };
  assert.deepEqual(
    compareAlerts([good], rows, () => true),
    [],
  );
  assert.deepEqual(
    compareAlerts(
      [
        { ...good, labels: { severity: "critical" } },
        { ...good, alert: "Extra" },
      ],
      rows,
      (p) => !p.includes("budget"),
    ),
    [
      "AiFailing: severity is not warning",
      "Budget: no runbook docs/runbooks/budget.md",
      "Extra: not in the operations alert table",
    ],
  );
});

test("[OBS-04] grafana.ini must keep Entra-only sign-in for Admins", () => {
  const complete = Object.entries(GRAFANA)
    .map(
      ([section, keys]) =>
        `[${section}]\n${Object.entries(keys)
          .map(([k, v]) => `${k} = ${v}`)
          .join("\n")}`,
    )
    .join("\n\n");
  assert.deepEqual(compareGrafana(ini(complete)), []);
  const weakened = complete.replace(
    "[auth.basic]\nenabled = false",
    "[auth.basic]\nenabled = true",
  );
  assert.deepEqual(compareGrafana(ini(weakened)), [
    "grafana.ini [auth.basic] enabled is true, not false",
  ]);
  assert.deepEqual(
    compareGrafana(ini("; nothing\n")).length,
    Object.values(GRAFANA).flatMap(Object.keys).length,
  );
});

test("[OBS-03] counters are read by increase in long-running processes and by maximum in short-lived ones", () => {
  const good = `sum (increase(breakingb_job_lines_total{service_name=~"${LONG_RUNNING}"}[1h]) or max_over_time(breakingb_job_lines_total{service_name!~"${LONG_RUNNING}"}[1h]))`;
  assert.deepEqual(counterProblems(good), []);
  assert.deepEqual(
    counterProblems('sum(rate(breakingb_ai_requests_total{service_name="breakingb-api"}[5m]))'),
    [],
  );
  assert.deepEqual(counterProblems("sum(increase(breakingb_ai_proposals_total[1h]))"), [
    `increase(breakingb_ai_proposals_total) must read only ${LONG_RUNNING}`,
  ]);
  assert.deepEqual(counterProblems("sum(max_over_time(breakingb_ingest_runs_total[1h]))"), [
    `max_over_time(breakingb_ingest_runs_total) must leave out ${LONG_RUNNING}`,
  ]);
  assert.deepEqual(
    counterProblems(
      "sum(max_over_time(breakingb_ingest_runs_total[$__range]) - (last_over_time(breakingb_ingest_runs_total[5m] offset $__range) or max_over_time(breakingb_ingest_runs_total[$__range]) * 0))",
    ),
    [],
  );
  assert.deepEqual(counterProblems("sum(rate(kube_pod_container_status_restarts_total[5m]))"), []);
});

test("[OBS-03] a dashboard links every dashboard, marks itself and opens with its name", () => {
  const link = (title, uid) => ({ title, url: `/d/${uid}` });
  const dashboard = {
    uid: "b",
    title: "Breaking B: Jobs",
    links: [link("AI", "a"), link("✓ Jobs", "b")],
    panels: [{ options: { content: "# Jobs\n\nWhat runs." } }],
  };
  assert.deepEqual(menuProblems(dashboard, ["a", "b"]), []);
  assert.deepEqual(menuProblems(dashboard, ["a", "b", "c"]), ["no link to c"]);
  assert.equal(
    menuProblems({ ...dashboard, links: [link("✓ AI", "a"), link("Jobs", "b")] }, ["a", "b"])
      .length,
    2,
  );
  assert.equal(menuProblems({ ...dashboard, panels: [] }, ["a", "b"]).length, 1);
});

test("[OBS-03] a gauge read once is read over the range, which may end later than its last sample", () => {
  const read = (expr, instant = true) => instantProblems({ expr, instant }).length;
  assert.equal(read("max(breakingb_ref_rows)"), 1);
  assert.equal(read("max(breakingb_ref_rows)", false), 0);
  assert.equal(read("max(last_over_time(breakingb_ref_rows[$__range]))"), 0);
  assert.equal(read("sum(increase(breakingb_price_total[$__range]))"), 0);
  assert.equal(read('max(last_over_time(kube_job_status_failed{namespace="a"}[$__range]))'), 0);
  assert.equal(
    read('sum(increase(http_server_request_duration_seconds_count{a="b"}[$__range]))'),
    0,
  );
});

test("[OBS-03] the panels of a collapsed row are checked too", () => {
  const panel = (title, expr) => ({ title, targets: [{ expr }] });
  const dashboard = {
    title: "Breaking B: Jobs",
    panels: [{ type: "row", panels: [panel("Rows", "max(a_b)")] }],
  };
  assert.deepEqual(
    dashboardQueries(dashboard).map((q) => [q.where, q.expr]),
    [["Breaking B: Jobs: Rows", "max(a_b)"]],
  );
});
