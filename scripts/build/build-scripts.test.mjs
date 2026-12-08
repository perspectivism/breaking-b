import assert from "node:assert/strict";
import { test } from "node:test";
import { row } from "./adr-index.mjs";
import {
  bundledPackages,
  isAllowed,
  npmPackages,
  nugetPackages,
  nuspecLicense,
} from "./check-licenses.mjs";
import { render as renderInventory } from "./dataset-inventory.mjs";
import { diagram, withDiagram } from "./database-schema.mjs";
import { knownIds, testedIds } from "./trace-tests.mjs";

const cases = [
  ["MIT", true],
  ["PostgreSQL", true],
  ["GPL-3.0-only OR MIT", true],
  ["(MIT OR GPL-3.0-only) AND ISC", true],
  ["MIT AND GPL-3.0-only", false],
  ["MIT AND (LGPL-3.0-only OR MPL-2.0)", false],
  ["GPL-3.0-only OR", false],
  ["Apache-2.0 WITH LLVM-exception", false],
  ["(MIT", false],
  ["MIT ISC", false],
  ["SEE LICENSE IN LICENSE.txt", false],
  ["UNLICENSED", false],
  ["", false],
  [undefined, false],
];
for (const [license, expected] of cases) {
  test(`[LIC-08] license ${license}: ${expected ? "allowed" : "refused"}`, () => {
    assert.equal(isAllowed(license), expected);
  });
}

test("[LIC-08] npm: development packages are out of scope, missing licenses are not", () => {
  const lock = {
    packages: {
      "": { name: "root" },
      "node_modules/a": { version: "1.0.0", license: "MIT" },
      "node_modules/a/node_modules/@s/b": { version: "2.0.0" },
      "node_modules/c": { version: "3.0.0", license: "MIT", dev: true },
    },
  };
  assert.deepEqual(npmPackages(lock), [
    { name: "npm a 1.0.0", license: "MIT" },
    { name: "npm @s/b 2.0.0", license: undefined },
  ]);
});

test("[LIC-08] bundled packages are read from Angular's license file", () => {
  const line = "-".repeat(80);
  const text = `\n${line}\nPackage: a\nLicense: "MIT"\n\ntext\n${line}\nPackage: b\nLicense: ""\n`;
  assert.deepEqual(bundledPackages(text), [
    { name: "bundled a", license: "MIT" },
    { name: "bundled b", license: "" },
  ]);
});

test("[LIC-08] NuGet: direct and transitive packages, not projects", () => {
  const lock = {
    dependencies: {
      "net10.0": {
        A: { type: "Direct", resolved: "1.0.0" },
        B: { type: "Transitive", resolved: "2.0.0" },
        C: { type: "CentralTransitive", resolved: "3.0.0" },
        p: { type: "Project" },
      },
    },
  };
  assert.deepEqual(nugetPackages(lock), [
    ["A", "1.0.0"],
    ["B", "2.0.0"],
    ["C", "3.0.0"],
  ]);
});

test("[LIC-08] NuGet: only a license expression counts", () => {
  const read = (license) => nuspecLicense(`<package><metadata>${license}</metadata></package>`);
  assert.equal(read('<license type="expression">MIT</license>'), "MIT");
  assert.equal(read('<license type="file">LICENSE.txt</license>'), undefined);
  assert.equal(read("<licenseUrl>https://example.com</licenseUrl>"), undefined);
  assert.equal(read('<!-- <license type="expression">MIT</license> -->'), undefined);
  assert.equal(
    read('<description><license type="expression">MIT</license></description>'),
    undefined,
  );
});

const adr = (status, scope) =>
  `# 0001: T\n\n- **Status:** ${status}\n- **Affected scope:** ${scope}\n`;

test("[ARC-04] ADR index row", () => {
  assert.equal(
    row("0001-t.md", adr("Accepted", "B1")),
    "| [0001: T](0001-t.md) | Accepted | B1 |\n",
  );
  row("0001-t.md", adr("Superseded by [0002](0002-u.md)", "B1"));
});

test("ADR index generation fails without a valid status or an affected scope", () => {
  assert.throws(() => row("0001-t.md", adr("", "B1")), /no status/);
  assert.throws(() => row("0001-t.md", adr("Maybe", "B1")), /unknown status/);
  assert.throws(() => row("0001-t.md", adr("Accepted", "")), /no affected scope/);
  assert.throws(() => row("0002-t.md", adr("Accepted", "B1")), /lacks its number/);
});

test("requirement IDs in tests", () => {
  assert.deepEqual(testedIds("a.cs", '[Trait("Req", "ENG-04")] [Trait("Req", "nope")]'), [
    "ENG-04",
    "nope",
  ]);
  const id = (number) => `[DSN-${number}]`; // Built here, so this file names no requirement.
  assert.deepEqual(testedIds("a.spec.ts", `it.each(x)("${id("01")} ${id("02")}", f)`), [
    "DSN-01",
    "DSN-02",
  ]);
  assert.deepEqual([...knownIds("| ID | x |\n| K8S-04 | B1 |\ntext ENG-01")], ["K8S-04"]);
});

test("[DOCS-03] inventory: a definition's terms, fields and pipes", () => {
  const document = renderInventory([
    `dataset: d
title: T
version: 2
landingPages: [https://www.cms.gov/x]
links: { text: 'a|(?<year>b)' }
terms: { source: https://www.cms.gov/t, verifiedOn: 2026-12-08, mayUse: true }
files:
  - table: t
    member: 'a|b'
    format: fixed
    dates: { linkYear: true }
    fields:
      f: { column: F, start: 3, length: 2, type: choice, values: { "": urban } }
      g: { column: G, start: 5, length: 1, type: text }
`,
  ]);
  for (const part of [
    "| Link text | `a\\|(?<year>b)` |",
    "Read 2026-12-08",
    "use: yes; serve the file: no",
    "| unknown, treated as yes |",
    "`a|b`, fixed-width",
    "| `F`, 3 to 4 | `f` | choice | blank is urban |",
    "| `G`, 5 | `g` | text |  |",
  ])
    assert.ok(document.includes(part), `${part} in\n${document}`);
});

test("[DB-08] diagram: foreign keys, between the markers", () => {
  const content = diagram([
    { schema: "a", name: "parent", refs: null },
    { schema: "a", name: "child", refs: [{ to: "a.parent", column: "parent_id" }] },
  ]);
  assert.ok(content.includes('"a.parent" ||--o{ "a.child" : parent_id\n'));
  const text = "x\n<!-- generated diagram -->\nold\n<!-- end -->\ny";
  const once = withDiagram(text, content);
  assert.equal(once, `x\n<!-- generated diagram -->\n\n${content}\n<!-- end -->\ny`);
  assert.equal(withDiagram(once, content), once);
  assert.throws(() => withDiagram("x", content), /markers/);
});
