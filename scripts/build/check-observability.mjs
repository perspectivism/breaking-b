// Checks the provisioned observability files against the code and the docs (OBS-03, OBS-04, OBS-05):
// - every metric an alert or dashboard queries is one the application or the cluster exports, by its
//   Prometheus name under the default OTLP translation (ADR 0030);
// - the alerts match the alert table in docs/specification/operations.md, with its severities, and each
//   names a runbook in docs/runbooks/ that exists; so does the budget alert, which Azure raises;
// - each dashboard in the operations dashboard table is provisioned, against the provisioned data source, with the
//   menu that links every Breaking B dashboard;
// - grafana.ini keeps Entra-only sign-in, shares nothing without one, and opens on a provisioned dashboard.
//
// Usage: node scripts/build/check-observability.mjs
import { existsSync, readFileSync, readdirSync } from "node:fs";
import { createRequire } from "node:module";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { load } = require("js-yaml");

const root = fileURLToPath(new URL("../..", import.meta.url));
const FILES = "deploy/helm/breaking-b/files";

/** Metrics others export: ASP.NET Core, the .NET runtime, Npgsql, kube-state-metrics and cAdvisor. */
export const EXTERNAL = [
  "container_cpu_usage_seconds_total",
  "container_memory_working_set_bytes",
  "db_client_connection_count",
  "db_client_connection_max",
  "db_client_operation_duration_seconds_bucket",
  "db_client_operation_duration_seconds_count",
  "db_client_operation_duration_seconds_sum",
  "dotnet_process_memory_working_set_bytes",
  "http_server_request_duration_seconds_bucket",
  "http_server_request_duration_seconds_count",
  "http_server_request_duration_seconds_sum",
  "kube_cronjob_status_last_successful_time",
  "kube_deployment_spec_replicas",
  "kube_deployment_status_condition",
  "kube_deployment_status_replicas_available",
  "kube_deployment_status_replicas_unavailable",
  "kube_job_status_failed",
  "kube_pod_container_resource_limits",
  "kube_pod_container_status_last_terminated_reason",
  "kube_pod_container_status_restarts_total",
  "kube_pod_container_status_waiting_reason",
  "kube_pod_owner",
  "kube_pod_status_phase",
];

/** Where Compose and the chart mount the provisioned dashboards. */
export const HOME_PATH = "/var/lib/grafana/dashboards/breakingb";

/** The settings grafana.ini must hold (OBS-04, SEC-11). */
export const GRAFANA = {
  analytics: { reporting_enabled: "false" },
  auth: { disable_login_form: "true" },
  "auth.anonymous": { enabled: "false" },
  "auth.azuread": {
    allow_assign_grafana_admin: "false",
    client_authentication: "workload_identity",
    enabled: "true",
    role_attribute_strict: "true",
  },
  "auth.basic": { enabled: "false" },
  dashboards: { default_home_dashboard_path: `${HOME_PATH}/application.json` },
  metrics: { enabled: "false" },
  public_dashboards: { enabled: "false" },
  security: {
    content_security_policy: "true",
    cookie_secure: "true",
    disable_initial_admin_creation: "true",
    x_xss_protection: "false",
  },
  server: { serve_from_sub_path: "true" },
  snapshots: { enabled: "false", external_enabled: "false" },
  users: { allow_sign_up: "false" },
};

const UNITS = { By: "bytes", ms: "milliseconds", s: "seconds" };

/** The Prometheus name of an OpenTelemetry instrument under UnderscoreEscapingWithSuffixes. */
export function promName(name, unit, kind) {
  const tokens = name.split(/[^A-Za-z0-9]+/).filter(Boolean);
  const suffix = unit && !/[{}]/.test(unit) ? (UNITS[unit] ?? (unit === "1" ? "" : unit)) : "";
  if (suffix && !tokens.includes(suffix)) tokens.push(suffix);
  if (kind === "counter") return [...tokens.filter((t) => t !== "total"), "total"].join("_");
  if (kind === "gauge" && unit === "1")
    return [...tokens.filter((t) => t !== "ratio"), "ratio"].join("_");
  return tokens.join("_");
}

/** The instruments a C# source file creates, as Prometheus series names. */
export function instruments(source) {
  const names = [];
  const create =
    /\.Create(Counter|Histogram|ObservableGauge|ObservableCounter|ObservableUpDownCounter|UpDownCounter|Gauge)(?:<\w+>)?\(\s*"([^"]+)"/g;
  for (const match of source.matchAll(create)) {
    const unit = /"([^"]*)"/.exec(source.slice(match.index + match[0].length))?.[1];
    const kind = /^(Observable)?Counter$/.test(match[1])
      ? "counter"
      : match[1] === "Histogram"
        ? "histogram"
        : "gauge";
    const name = promName(match[2], unit, kind);
    names.push(
      ...(kind === "histogram" ? ["bucket", "count", "sum"].map((s) => `${name}_${s}`) : [name]),
    );
  }
  return names;
}

/** The metric names a PromQL expression reads. */
export function metricsIn(expr) {
  const bare = expr
    .replace(/"[^"]*"/g, "")
    .replace(/\{[^}]*\}/g, "")
    .replace(/\b(by|without|on|ignoring|group_left|group_right)\s*\([^)]*\)/g, "")
    .replace(/\bgroup_(left|right)\b/g, "")
    .replace(/\$\w+/g, "");
  const words = bare.match(/[A-Za-z_:][A-Za-z0-9_:]*(?=\s*[[{),\s]|$)/g) ?? [];
  return [...new Set(words.filter((w) => w.includes("_") && !FUNCTIONS.has(w)))];
}

const FUNCTIONS = new Set([
  "count_over_time",
  "histogram_quantile",
  "label_values",
  "last_over_time",
  "max_over_time",
  "min_over_time",
]);

/** Parses an INI file into sections of keys; comments start with ; or #. */
export function ini(text) {
  const sections = {};
  let section = "";
  for (const raw of text.split("\n")) {
    const line = raw.trim();
    if (!line || line.startsWith(";") || line.startsWith("#")) continue;
    const header = /^\[(.+)\]$/.exec(line);
    if (header) {
      section = header[1];
      sections[section] ??= {};
    } else {
      const [key, ...value] = line.split("=");
      (sections[section] ??= {})[key.trim()] = value.join("=").trim();
    }
  }
  return sections;
}

/** The rows of the first Markdown table after a heading. */
export function table(markdown, heading) {
  const start = markdown.indexOf(`\n## ${heading}\n`);
  if (start < 0) return [];
  const lines = markdown.slice(start).split("\n").slice(2);
  const rows = [];
  let seen = false;
  for (const line of lines) {
    if (line.startsWith("## ")) break;
    if (!line.startsWith("|")) {
      if (seen) break;
      continue;
    }
    seen = true;
    rows.push(
      line
        .split("|")
        .slice(1, -1)
        .map((c) => c.trim()),
    );
  }
  return rows.slice(2);
}

const camel = (name) =>
  name
    .split(/\s+/)
    .map((w) => w[0].toUpperCase() + w.slice(1).toLowerCase())
    .join("");
const kebab = (name) => name.toLowerCase().split(/\s+/).join("-");

/** Compares the alert rules with the operations alert table; returns problems. */
export function compareAlerts(rules, rows, exists) {
  const problems = [];
  const byName = new Map(rules.map((r) => [r.alert, r]));
  const expected = new Set();
  for (const [name, fires, severity] of rows) {
    const runbook = `docs/runbooks/${kebab(name)}.md`;
    if (!exists(runbook)) problems.push(`${name}: no runbook ${runbook}`);
    if (/Azure/.test(fires)) continue;
    expected.add(camel(name));
    const rule = byName.get(camel(name));
    if (!rule) {
      problems.push(`${name}: no alert rule ${camel(name)}`);
      continue;
    }
    if (rule.labels?.severity !== severity.toLowerCase())
      problems.push(`${rule.alert}: severity is not ${severity.toLowerCase()}`);
    if (rule.annotations?.runbook !== runbook)
      problems.push(`${rule.alert}: runbook is not ${runbook}`);
    if (!rule.annotations?.summary) problems.push(`${rule.alert}: no summary`);
  }
  for (const rule of rules)
    if (!expected.has(rule.alert))
      problems.push(`${rule.alert}: not in the operations alert table`);
  return problems;
}

/** Compares grafana.ini with the required settings; returns problems. */
export function compareGrafana(settings) {
  const problems = [];
  for (const [section, keys] of Object.entries(GRAFANA)) {
    for (const [key, value] of Object.entries(keys)) {
      const actual = settings[section]?.[key];
      if (actual !== value)
        problems.push(`grafana.ini [${section}] ${key} is ${actual ?? "unset"}, not ${value}`);
    }
  }
  return problems;
}

/** The processes that run on, whose counters are read with rate() or increase() (ADR 0030). */
export const LONG_RUNNING = "breakingb-api|breakingb-jobs|breakingb-watch";

/**
 * Problems with how an expression reads Breaking B's counters: a short-lived process's counter, pushed once under its
 * own instance, has no increase to read, and a long-running one's maximum would count its whole life in every window.
 * An expression that takes off what each instance had counted when the range began reads both alike.
 */
export function counterProblems(expr) {
  const problems = [];
  if (expr.includes("offset $__range")) return problems;
  for (const [, fn, metric, selector = ""] of expr.matchAll(
    /\b(rate|increase|max_over_time)\((breakingb_\w+_total)(\{[^}]*\})?\[/g,
  )) {
    if (fn === "max_over_time") {
      if (!selector.includes(`service_name!~"${LONG_RUNNING}"`))
        problems.push(`max_over_time(${metric}) must leave out ${LONG_RUNNING}`);
    } else if (
      !selector.includes(`service_name=~"${LONG_RUNNING}"`) &&
      !selector.includes('service_name="breakingb-api"')
    )
      problems.push(`${fn}(${metric}) must read only ${LONG_RUNNING}`);
  }
  return problems;
}

/** Every expression in a dashboard, the panels of its collapsed rows included, with where it is. */
export function dashboardQueries(dashboard) {
  const queries = [];
  for (const panel of (dashboard.panels ?? []).flatMap((p) => [p, ...(p.panels ?? [])])) {
    for (const target of panel.targets ?? [])
      queries.push({
        where: `${dashboard.title}: ${panel.title}`,
        expr: target.expr,
        instant: target.instant,
        uid: target.datasource?.uid ?? panel.datasource?.uid,
      });
  }
  for (const variable of dashboard.templating?.list ?? []) {
    if (variable.type === "query")
      queries.push({
        where: `${dashboard.title}: $${variable.name}`,
        expr: variable.query?.query ?? variable.query,
        uid: variable.datasource?.uid,
      });
  }
  return queries;
}

/** Problems with a dashboard's menu and heading: it links every dashboard, marks itself and names itself on the page. */
export function menuProblems(dashboard, uids) {
  const problems = [];
  const links = new Map((dashboard.links ?? []).map((l) => [l.url, l]));
  for (const uid of uids) {
    const link = links.get(`/d/${uid}`);
    if (!link) problems.push(`no link to ${uid}`);
    else if (link.title.startsWith("✓ ") !== (uid === dashboard.uid))
      problems.push("its menu must mark this dashboard, and only it, with ✓");
  }
  const name = dashboard.title.replace("Breaking B: ", "");
  const heading = dashboard.panels?.[0]?.options?.content ?? "";
  if (!heading.startsWith(`# ${name}\n`)) problems.push(`does not open with the heading ${name}`);
  return problems;
}

/**
 * Problems with a query read once, at the range's end: a gauge read there is missing when the range ends later than
 * its last sample, so it reads the last value in the range.
 */
export function instantProblems(target) {
  if (!target.instant) return [];
  const read = target.expr.replace(/\{[^}]*\}/g, "");
  return metricsIn(target.expr)
    .filter((m) => !m.endsWith("_total"))
    .filter((m) => !read.includes(`increase(${m}[$__range])`))
    .filter((m) => !read.includes(`last_over_time(${m}[$__range])`))
    .filter((m) => !read.includes(`timestamp(${m}))[$__range:`))
    .map((m) => `${m} must be read with last_over_time over the range`);
}

function sources(dir) {
  return readdirSync(dir, { recursive: true })
    .filter((f) => f.endsWith(".cs") && !/(^|\/)(bin|obj)\//.test(f))
    .map((f) => readFileSync(join(dir, f), "utf8"));
}

function main() {
  const read = (path) => readFileSync(join(root, path), "utf8");
  const exists = (path) => existsSync(join(root, path));
  const problems = [];

  const known = new Set([...EXTERNAL, ...sources(join(root, "src")).flatMap(instruments)]);
  const unknown = (where, expr) => {
    for (const metric of metricsIn(expr))
      if (!known.has(metric)) problems.push(`${where}: ${metric} is not exported`);
  };

  const rules = load(read(`${FILES}/prometheus/rules/alerts.yml`)).groups.flatMap((g) => g.rules);
  for (const rule of rules) {
    unknown(`alert ${rule.alert}`, rule.expr);
    problems.push(...counterProblems(rule.expr).map((p) => `alert ${rule.alert}: ${p}`));
  }
  const operations = read("docs/specification/operations.md");
  problems.push(...compareAlerts(rules, table(operations, "Alerts"), exists));

  const datasource = load(read(`${FILES}/grafana/provisioning/datasources/prometheus.yml`))
    .datasources[0].uid;
  const boards = readdirSync(join(root, `${FILES}/grafana/dashboards`)).filter((f) =>
    f.endsWith(".json"),
  );
  const titles = new Set();
  const uids = new Set();
  const dashboards = boards.map((file) => JSON.parse(read(`${FILES}/grafana/dashboards/${file}`)));
  for (const [index, file] of boards.entries()) {
    const dashboard = dashboards[index];
    if (uids.has(dashboard.uid)) problems.push(`${file}: duplicate uid ${dashboard.uid}`);
    uids.add(dashboard.uid);
    titles.add(dashboard.title);
    if (!dashboard.tags?.includes("breakingb")) problems.push(`${file}: needs the breakingb tag`);
    const all = dashboards.map((d) => d.uid);
    problems.push(...menuProblems(dashboard, all).map((p) => `${file}: ${p}`));
    for (const query of dashboardQueries(dashboard)) {
      if (query.uid !== datasource)
        problems.push(`${query.where}: not on the ${datasource} data source`);
      unknown(query.where, query.expr);
      problems.push(
        ...[...counterProblems(query.expr), ...instantProblems(query)].map(
          (p) => `${query.where}: ${p}`,
        ),
      );
    }
  }
  for (const [name] of table(operations, "Dashboards")) {
    if (!titles.has(`Breaking B: ${name}`)) problems.push(`dashboard ${name}: not provisioned`);
  }

  problems.push(...compareGrafana(ini(read(`${FILES}/grafana/grafana.ini`))));
  const home = GRAFANA.dashboards.default_home_dashboard_path.slice(HOME_PATH.length + 1);
  if (!boards.includes(home))
    problems.push(`grafana.ini: the home dashboard ${home} is not provisioned`);

  if (problems.length > 0) {
    console.error(problems.join("\n"));
    process.exit(1);
  }
  console.log(
    `Observability: ${rules.length} alerts, ${boards.length} dashboards and grafana.ini match.`,
  );
}

if (process.argv[1] === fileURLToPath(import.meta.url)) main();
