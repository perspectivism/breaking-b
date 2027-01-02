// Checks that the compiled Azure template keeps every sign-in and exposure setting SEC-11 and SEC-12 name, and the node
// autoscaling SCL-03 names, as an explicit literal: AKS local accounts off with Entra and Azure roles, workload identity, a limited API server and
// automatic upgrades, and no managed NGINX (INF-01); PostgreSQL Entra-only and private; storage without shared keys
// or public blobs; Foundry without keys; Key Vault on Azure roles. Grafana's settings are check-observability's.
//
// Usage: node scripts/build/check-azure-settings.mjs <main.json>   (az bicep build's output)
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

/** Every resource in a compiled template, nested deployments included. */
export function resources(template) {
  const found = [];
  const list = Array.isArray(template.resources)
    ? template.resources
    : Object.values(template.resources ?? {});
  for (const r of list) {
    found.push(r);
    if (r.type === "Microsoft.Resources/deployments" && r.properties?.template)
      found.push(...resources(r.properties.template));
  }
  return found;
}

const get = (o, path) => path.split(".").reduce((v, k) => v?.[k], o);

/** The preset values deploy.sh's preflight reads from the compiled template, and what each must be. */
const PRESET = {
  tier: /^(Free|Standard)$/,
  systemVmSize: /^Standard_\w+$/,
  vmSize: /^Standard_\w+$/,
  userMin: 0,
  userMax: 0,
  dbSku: /^Standard_\w+$/,
  dbTier: /^\w+$/,
  dbGiB: 0,
};

/** Problems with the size presets: deploy.sh reads them as they stand, so a template expression would reach Azure as a size name. */
export function presetProblems(template) {
  const out = [];
  for (const size of ["small", "standard", "large"]) {
    const preset = template.variables?.presets?.[size];
    for (const [key, want] of Object.entries(PRESET)) {
      const value = preset?.[key];
      const literal =
        want instanceof RegExp
          ? typeof value === "string" && want.test(value)
          : Number.isInteger(value);
      if (!literal)
        out.push(`size preset ${size} ${key} is ${JSON.stringify(value)}, not a literal value`);
    }
  }
  return out;
}

/** Each rule: a resource type, a property path and the literal it must hold. */
export const RULES = [
  ["Microsoft.CognitiveServices/accounts/deployments", "properties.raiPolicyName", "breaking-b"],
  ["Microsoft.ContainerService/managedClusters", "properties.disableLocalAccounts", true],
  ["Microsoft.ContainerService/managedClusters", "properties.aadProfile.managed", true],
  ["Microsoft.ContainerService/managedClusters", "properties.aadProfile.enableAzureRBAC", true],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.securityProfile.workloadIdentity.enabled",
    true,
  ],
  ["Microsoft.ContainerService/managedClusters", "properties.oidcIssuerProfile.enabled", true],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.autoUpgradeProfile.upgradeChannel",
    "stable",
  ],
  // Long enough for a worker to finish its job after the stop: the chart's worker.stopGraceSeconds and a minute.
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.autoScalerProfile.max-graceful-termination-sec",
    "3060",
  ],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.agentPoolProfiles.1.upgradeSettings.drainTimeoutInMinutes",
    60,
  ],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.autoUpgradeProfile.nodeOSUpgradeChannel",
    "NodeImage",
  ],
  // Backups kept 7 days, the bound docs/specification/operations.md gives for removed content.
  ["Microsoft.DBforPostgreSQL/flexibleServers", "properties.backup.backupRetentionDays", 7],
  // SCL-03: the cluster autoscaler on both pools; a system pool of at least two nodes, as AKS requires, always runs.
  ["Microsoft.ContainerService/managedClusters", "properties.agentPoolProfiles.0.mode", "System"],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.agentPoolProfiles.0.enableAutoScaling",
    true,
  ],
  ["Microsoft.ContainerService/managedClusters", "properties.agentPoolProfiles.0.minCount", 2],
  // A user-assigned control-plane identity, given Network Contributor on the node subnet before the cluster exists.
  ["Microsoft.ContainerService/managedClusters", "identity.type", "UserAssigned"],
  ["Microsoft.ContainerService/managedClusters", "properties.agentPoolProfiles.1.mode", "User"],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.agentPoolProfiles.1.enableAutoScaling",
    true,
  ],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.ingressProfile.webAppRouting.nginx.defaultIngressControllerType",
    "None",
  ],
  // Each node's DNS proxy stays off: the chart's network policy lets pods ask only the kube-dns pods (SEC-08).
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.agentPoolProfiles.0.localDNSProfile.mode",
    "Disabled",
  ],
  [
    "Microsoft.ContainerService/managedClusters",
    "properties.agentPoolProfiles.1.localDNSProfile.mode",
    "Disabled",
  ],
  ["Microsoft.DBforPostgreSQL/flexibleServers", "properties.authConfig.passwordAuth", "Disabled"],
  [
    "Microsoft.DBforPostgreSQL/flexibleServers",
    "properties.authConfig.activeDirectoryAuth",
    "Enabled",
  ],
  [
    "Microsoft.DBforPostgreSQL/flexibleServers",
    "properties.network.publicNetworkAccess",
    "Disabled",
  ],
  ["Microsoft.Storage/storageAccounts", "properties.allowSharedKeyAccess", false],
  ["Microsoft.Storage/storageAccounts", "properties.allowBlobPublicAccess", false],
  ["Microsoft.CognitiveServices/accounts", "properties.disableLocalAuth", true],
  ["Microsoft.KeyVault/vaults", "properties.enableRbacAuthorization", true],
];

/**
 * Pairs of the PostgreSQL server's children that could be written at once: the server takes one change at a time and
 * refuses the other. Each must wait for the other, through other children if need be, whatever the settings: a child
 * deployed only under a condition orders nothing when it is left out, so nothing may wait through it.
 */
export function serverOrderProblems(template) {
  const server = "Microsoft.DBforPostgreSQL/flexibleServers/";
  const children = new Map();
  for (const r of resources(template).filter((r) => r.type?.startsWith(server))) {
    // Bicep names a child "[format('{0}/{1}', <server>, <child>)]" and a dependency on it by its resourceId.
    const names = /^\[format\('\{0\}\/\{1\}', (.+)\)\]$/.exec(r.name)?.[1];
    if (!names) return [`PostgreSQL child ${r.name} has a name this check cannot read`];
    children.set(`[resourceId('${r.type}', ${names})]`, r);
  }
  const after = (id, seen = new Set()) => {
    for (const d of children.get(id).dependsOn ?? [])
      if (children.has(d) && !seen.has(d)) {
        seen.add(d);
        if (!("condition" in children.get(d))) after(d, seen);
      }
    return seen;
  };
  const ids = [...children.keys()];
  return ids.flatMap((a, i) =>
    ids
      .slice(i + 1)
      .filter((b) => !after(a).has(b) && !after(b).has(a))
      .map((b) => `PostgreSQL ${a} and ${b} can be written at the same time`),
  );
}

export function problems(template) {
  const all = resources(template);
  const out = [];
  for (const [type, path, want] of RULES) {
    const matching = all.filter((r) => r.type === type);
    if (!matching.length) out.push(`no ${type} in the template`);
    for (const r of matching) {
      const value = get(r, path);
      if (value !== want)
        out.push(`${type} ${path} is ${JSON.stringify(value)}, not ${JSON.stringify(want)}`);
    }
  }
  // SEC-15: an incremental deployment leaves a setting it no longer declares as it was, so the settings that turn
  // Defender and audit logging on are declared every time, with their off values when off.
  for (const setting of [
    "advancedThreatProtectionSettings",
    "'shared_preload_libraries'",
    "'logfiles.download_enable'",
  ]) {
    const found = all.filter(
      (r) =>
        (r.type.startsWith("Microsoft.DBforPostgreSQL/flexibleServers/") &&
          String(r.name).includes(setting)) ||
        r.type.endsWith(`/${setting}`),
    );
    if (!found.length) out.push(`no PostgreSQL ${setting} in the template`);
    for (const r of found)
      if ("condition" in r) out.push(`PostgreSQL ${setting} is declared only conditionally`);
  }
  // MCP-03: Entra matches a loopback redirect's path, and MCP clients such as Claude Code and Codex use /callback.
  // Codex's own address, which deploy.sh works out, joins them as a parameter, so the list compiles to an expression.
  const redirects = JSON.stringify(
    all.map(
      (r) => get(r, "publicClient.redirectUris") ?? get(r, "properties.publicClient.redirectUris"),
    ),
  );
  for (const address of ["http://localhost/callback", "http://127.0.0.1/callback"])
    if (!redirects.includes(`'${address}'`)) out.push(`MCP clients cannot sign in at ${address}`);
  if (!redirects.includes("parameters('mcpClientCallbacks')"))
    out.push("Codex cannot sign in at the address deploy.sh works out");
  // The API server is never open to every address (SEC-12): an empty list falls back to AKS's placeholder.
  for (const r of all.filter((r) => r.type === "Microsoft.ContainerService/managedClusters")) {
    const ranges = get(r, "properties.apiServerAccessProfile.authorizedIPRanges");
    if (typeof ranges !== "string" || !ranges.includes("0.0.0.0/32"))
      out.push("the API server's allowed addresses lack the placeholder for an empty list");
  }
  // INF-01: both automatic upgrades, of Kubernetes patches and of node images, keep to a window.
  for (const window of ["aksManagedAutoUpgradeSchedule", "aksManagedNodeOSUpgradeSchedule"])
    if (
      !all.some(
        (r) =>
          r.type === "Microsoft.ContainerService/managedClusters/maintenanceConfigurations" &&
          String(r.name).includes(`'${window}'`),
      )
    )
      out.push(`automatic upgrades have no window: ${window}`);
  // INF-02: what carries no Azure tags says whose it is another way, which deploy.sh and teardown.sh read.
  for (const r of all.filter((r) => r.type === "Microsoft.Consumption/budgets"))
    if (
      !Object.keys(r.properties?.notifications ?? {}).every((k) => k.includes("variables('mark')"))
    )
      out.push("a budget notification does not name the deployment");
  out.push(...serverOrderProblems(template));
  return out;
}

function main() {
  const file = process.argv[2];
  if (!file) {
    console.error("Usage: node scripts/build/check-azure-settings.mjs <main.json>");
    process.exit(2);
  }
  const template = JSON.parse(readFileSync(file, "utf8"));
  const found = [...problems(template), ...presetProblems(template)];
  if (found.length) {
    console.error(found.join("\n"));
    process.exit(1);
  }
  console.log(`check-azure-settings: ${RULES.length + 1} settings hold.`);
}

if (process.argv[1] === fileURLToPath(import.meta.url)) main();
