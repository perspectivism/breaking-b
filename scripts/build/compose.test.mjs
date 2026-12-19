// The local stack's network boundaries (SEC-08, LOC-01): Grafana, which anyone who can reach 127.0.0.1 may view,
// shares no network with PostgreSQL; the database and metrics networks are internal.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import test from "node:test";

const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { load } = require("js-yaml");
const compose = load(readFileSync(new URL("../../compose.yaml", import.meta.url), "utf8"));
const networks = (service) => compose.services[service].networks ?? [];

test("Grafana and PostgreSQL share no network", () => {
  const shared = networks("grafana").filter((n) => networks("postgres").includes(n));
  assert.deepEqual(shared, []);
});

test("the host test's smoke client calls the app by a name development sign-in answers to (IAM-07)", () => {
  // js-yaml knows nothing of Compose's !reset tag.
  const text = readFileSync(
    new URL("../dev/host-test/compose.host-test.yaml", import.meta.url),
    "utf8",
  ).replaceAll("!reset ", "");
  const { app, smoke } = load(text).services;
  assert.equal(
    app.environment.Authentication__Development__Hosts__0,
    new URL(smoke.command.at(-1)).hostname,
  );
});

test("the database and metrics networks are internal", () => {
  for (const name of ["data", "telemetry"])
    assert.equal(compose.networks[name].internal, true, name);
});
