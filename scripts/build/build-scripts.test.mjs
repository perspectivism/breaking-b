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
import { faults, render as renderGlossary } from "./glossary.mjs";
import { diagram, withDiagram } from "./database-schema.mjs";
import { render as renderReasons } from "./reason-codes.mjs";
import { render as renderAccuracy, verifiedRules } from "./accuracy.mjs";
import { render as renderRules } from "./rule-coverage.mjs";
import { faults as screenshotFaults, images, uneven } from "./screenshots.mjs";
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
  row("0001-t.md", adr("Accepted; partly superseded by [0002](0002-u.md)", "B1"));
});

test("ADR index generation fails without a valid status or an affected scope", () => {
  assert.throws(() => row("0001-t.md", adr("", "B1")), /no status/);
  assert.throws(() => row("0001-t.md", adr("Maybe", "B1")), /unknown status/);
  assert.throws(() => row("0001-t.md", adr("Accepted; partly superseded", "B1")), /unknown status/);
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
  const document = renderInventory(
    [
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
    dates: { linkYear: true, until: 2027-04-01 }
    records: { start: 1, first: "3", next: "4" }
    fields:
      f: { column: F, start: 3, length: 2, type: choice, values: { "": urban } }
      g: { column: G, start: 5, length: 1, type: text, continues: true }
`,
      `dataset: e
title: E
version: 1
landingPages: ["https://www.cms.gov/{year}-y"]
download: { format: page }
links: { text: 'e' }
terms: { source: https://www.cms.gov/t }
files:
  - table: u
    member: 'e(?<part>0[1-4])'
    format: csv
    headerRows: 0
    dates: { linkYearOnward: true }
    records: { column: K, start: 1, skip: [HDR] }
    fields:
      h: { column: H, start: 2, type: code }
      i: { value: "X1", type: text }
      j: { fromMember: part, type: text }
`,
    ],
    `documents:
  - { id: a, title: A, url: https://www.cms.gov/a.pdf, sections: true, review: { on: 2026-12-08, except: ["2.1"] } }
  - { id: b, title: B, dataset: d, member: 'b|c' }
`,
  );
  for (const part of [
    "| Link text | `a\\|(?<year>b)` |",
    "Read 2026-12-08",
    "use: yes; serve the file: no",
    "| unknown, treated as yes |",
    "| Listed on | <https://www.cms.gov/x> |",
    "| Listed on | `https://www.cms.gov/{year}-y` |",
    "| File | one web page, not a ZIP archive |",
    "`a|b`, fixed-width",
    "the calendar year its link names, up to but not including 2027-04-01. A row starts with `3` at character 1 and goes on with `4`.",
    "| `F`, characters 3 to 4 | `f` | choice | blank is urban |",
    "| `G`, character 5 | `g` | text | continues |",
    "| [A](https://www.cms.gov/a.pdf) | In sections revised after 2026-12-08, and 2.1 |",
    "| B: `b\\|c` in d | Not reviewed, so treated as yes |",
    "separated by commas, tabs or `|` without column names, fills `ref.u`. Service dates: from the year its link names, until a later release. Lines with `HDR` at character 1 are skipped.",
    "| `H`, column 2 | `h` | code |  |",
    "| None: always `X1` | `i` | text |  |",
    "| None: the file name's `part` part | `j` | text |  |",
  ])
    assert.ok(document.includes(part), `${part} in\n${document}`);
});

test("[GLOS-01] glossary: an entry with its source", () => {
  const document = renderGlossary(`version: 1
sources:
  a: { title: A, url: https://www.cms.gov/a, retrieved: 2026-12-08 }
terms:
  - { term: XY (z), fullName: X Y, definition: One sentence., explanation: More., sources: [{ document: a, section: "2.1" }] }
`);
  for (const part of [
    "- [XY (z)](#xy-z)\n",
    "## XY (z)\n\n**X Y.** One sentence. More.\n\nSource: [A](https://www.cms.gov/a), 2.1 (retrieved 2026-12-08)\n",
  ])
    assert.ok(document.includes(part), `${part} in\n${document}`);
});

test("[GLOS-01] glossary: faults are refused", () => {
  const faulty = (change) => {
    const glossary = {
      version: 1,
      sources: { a: { title: "A", url: "https://www.cms.gov/a", retrieved: "2026-12-08" } },
      terms: ["B", "C"].map((term) => ({
        term,
        definition: "One sentence.",
        explanation: "More.",
        sources: [{ document: "a" }],
      })),
    };
    change(glossary);
    return faults(glossary).join("; ");
  };
  assert.equal(
    faulty(() => {}),
    "",
  );
  for (const [change, fault] of [
    [(g) => delete g.version, "no version"],
    [(g) => (g.sources.a.url = "https://www.cms.gov.example.com/a"), "source a: not official"],
    [(g) => (g.sources.a.url = "http://www.cms.gov/a"), "source a: not https"],
    [(g) => delete g.sources.a.retrieved, "source a: no title or date"],
    [(g) => (g.sources.b = { ...g.sources.a }), "source b: not used"],
    [(g) => (g.terms[0].definition = "One. Two."), "B: definition is not one sentence"],
    [(g) => delete g.terms[0].definition, "B: definition is not one sentence"],
    [(g) => delete g.terms[0].explanation, "B: no term or explanation"],
    [(g) => (g.terms[0].term = "AB"), "AB: no full name"],
    [(g) => (g.terms[0].sources = []), "B: no source"],
    [(g) => (g.terms[0].sources[0].document = "z"), "B: no source"],
    [(g) => (g.terms[0].fulName = "x"), "B: unknown fulName"],
    [(g) => g.terms.reverse(), "B: out of order or repeated"],
    [(g) => (g.terms[1].term = "b"), "b: out of order or repeated"],
  ])
    assert.ok(faulty(change).includes(fault), `${fault} in ${faulty(change)}`);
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

test("[RES-04] reason codes are listed with their summaries and next steps, and a faulty catalog is refused", () => {
  const reason = {
    code: "a",
    text: "Because {why}.",
    summary: "Because.",
    appliesTo: ["amount"],
    nextSteps: ["load"],
  };
  const listed = renderReasons({ reasons: [reason] });
  assert.match(listed, /^\| `a` \| Because \{why\}\. \| Because\. \| amount \| Load data \|$/m);
  // A text with details needs a general summary, and only such a text has one.
  assert.throws(() => renderReasons({ reasons: [{ ...reason, summary: undefined }] }), /summary/);
  assert.throws(() => renderReasons({ reasons: [{ ...reason, text: "Because." }] }), /summary/);
  assert.throws(() => renderReasons({ reasons: [{ ...reason, code: "b" }, reason] }), /order/);
  assert.throws(() => renderReasons({ reasons: [{ ...reason, nextSteps: ["x"] }] }), /unknown/);
});

test("[TST-10] rules are listed with the tests that name them", () => {
  const sources = { s: { title: "Source", url: "https://www.cms.gov/s" } };
  const rule = {
    id: "dmepos.r",
    system: "dmepos",
    name: "Rule",
    status: "implemented",
    evidence: "unverified",
    sources: [{ document: "s", section: "1" }],
  };
  const trait = (id) => ({ "tests/A/B.cs": `[Trait("Rule", "${id}")]` });
  assert.match(
    renderRules({ sources, rules: [rule] }, trait("dmepos.r"), new Set()),
    /^\| `dmepos\.r` \| Rule \| Implemented \| {2}\| Unverified \| \[Source\]\(https:\/\/www\.cms\.gov\/s\), 1 \| \[B\]\(\.\.\/\.\.\/tests\/A\/B\.cs\) \|$/m,
  );
  assert.throws(() => renderRules({ sources, rules: [rule] }, {}, new Set()), /no test: dmepos\.r/);
  assert.throws(
    () => renderRules({ sources, rules: [rule] }, trait("x.y"), new Set()),
    /no such rule/,
  );
  const missing = { ...rule, status: "not_implemented" };
  assert.match(renderRules({ sources, rules: [missing] }, {}, new Set()), /Not implemented/);

  // "Verified" and the accuracy report agree.
  const verify = (evidence, ...ids) =>
    renderRules({ sources, rules: [{ ...rule, evidence }] }, trait(rule.id), new Set(ids));
  assert.match(verify("verified", rule.id), /\| Verified \|/);
  assert.throws(() => verify("verified"), /accuracy report: dmepos\.r/);
  assert.throws(() => verify("unverified", rule.id), /accuracy report: dmepos\.r/);
});

test("[TST-07] the accuracy report counts what was compared, and how far it proves anything", () => {
  const comparison = { id: "c", name: "C", expected: "E", independent: "partly", count: 1200 };
  const report = (...comparisons) => ({ systems: [{ title: "S", gaps: ["G"], comparisons }] });
  const both = report(
    { ...comparison, rules: ["s.r"] },
    { ...comparison, id: "d", independent: "no", count: 34, rules: [] },
  );
  assert.match(renderAccuracy(both), /^\| C \| E \| Partly \| 1,200 \| 100% \|$/m);
  assert.match(renderAccuracy(both), /\*\*1,234\*\*/);
  assert.match(renderAccuracy(both), /^- G$/m);
  assert.deepEqual([...verifiedRules(both)], ["s.r"]);
  const copied = report({ ...comparison, independent: "no", rules: ["s.r"] });
  assert.throws(() => renderAccuracy(copied), /not independent/);
});

// A manifest with one screenshot, shown in one doc (DOCS-06).
const shot = {
  file: "a.png",
  page: "Worksheet",
  state: "Priced",
  viewport: 1280,
  theme: "light",
  alt: "An estimate",
  usedIn: ["docs/x.md"],
};
const manifest = (...shots) => ({ screenshots: shots });

test("[DOCS-06] images are read from Markdown and HTML, relative to the doc", () => {
  assert.deepEqual(
    images(
      "docs/x.md",
      '![An estimate](screenshots/a.png) <img src="../b.png" alt="B"> ![](https://example.com/c.png)',
    ),
    [
      { path: "docs/screenshots/a.png", alt: "An estimate" },
      { path: "b.png", alt: "B" },
    ],
  );
});

test("[DOCS-06] a manifest whose screenshots exist and are shown with their alt text passes", () => {
  assert.deepEqual(
    screenshotFaults(manifest(shot), ["a.png"], {
      "docs/x.md": "![An estimate](screenshots/a.png)",
    }),
    [],
  );
});

test("[DOCS-06] the manifest is checked both ways", () => {
  const docs = {
    "docs/x.md": "![An estimate](screenshots/a.png)",
    "docs/y.md": "![Other](screenshots/b.png) ![An estimate](screenshots/a.png)",
  };
  assert.deepEqual(screenshotFaults(manifest(shot), ["a.png", "c.png"], docs), [
    "c.png: not in the manifest",
    "docs/y.md shows docs/screenshots/b.png, which is not in the manifest",
    "docs/y.md shows docs/screenshots/a.png but is not in its usedIn",
  ]);
});

test("[DOCS-06] a listed screenshot needs its file, its fields and the same alt text where it is used", () => {
  const { page: _page, ...noPage } = { ...shot, file: "b.png", theme: "blue", viewport: "wide" };
  assert.deepEqual(
    screenshotFaults(manifest(shot, noPage), ["a.png"], {
      "docs/x.md": "![Different](screenshots/a.png)",
    }),
    [
      "a.png: the alt text in docs/x.md differs from the manifest",
      "b.png: no page",
      "b.png: viewport is not a width in pixels",
      "b.png: theme is not light or dark",
      "b.png: not in docs/screenshots/",
      "b.png: docs/x.md does not show it",
    ],
  );
});

test("[RESP-05] images side by side that show at different heights are refused with widths that match", () => {
  const sizes = { "d.png": { width: 1200, height: 1200 }, "p.png": { width: 400, height: 1200 } };
  const pair = (d, p) =>
    `<table><tr><td><img src="d.png" width="${d}"></td><td><img src="p.png" width="${p}"></td></tr></table>`;
  assert.deepEqual(
    uneven(pair(600, 200), (src) => sizes[src]),
    [],
  );
  assert.deepEqual(
    uneven(pair(500, 300), (src) => sizes[src]),
    ["images side by side differ in height: set d.png to width 600 and p.png to width 200"],
  );
});
