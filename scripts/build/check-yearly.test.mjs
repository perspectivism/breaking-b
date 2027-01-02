import assert from "node:assert/strict";
import { test } from "node:test";
import {
  missingPages,
  missingValues,
  readRepository,
  readSource,
  reminder,
  ruleYear,
  yearToCheck,
} from "./check-yearly.mjs";

test("the next year is checked from November 20, and the current one before (CI-11)", () => {
  assert.equal(yearToCheck("2031-11-19"), 2031);
  assert.equal(yearToCheck("2031-11-20"), 2032);
  assert.equal(yearToCheck("2032-01-05"), 2032);
});

test("a value that ends without a successor is missing, unless it loads by itself (CI-11)", () => {
  const values = [
    { name: "deductible", from: "2030-01-01", until: "2031-01-01" },
    { name: "ends", from: "2030-01-01", until: "2031-01-01" },
    { name: "ends-midyear", from: "2030-01-01", until: "2031-07-01" },
    { name: "gap", from: "2030-01-01", until: "2031-01-01" },
    { name: "gap", from: "2031-03-01" },
    { name: "later", from: "2030-01-01", until: "2033-01-01" },
    { name: "open", from: "2030-01-01" },
    { name: "renewed", from: "2030-01-01", until: "2031-01-01" },
    { name: "renewed", from: "2031-01-01", until: "2032-01-01" },
  ];
  assert.deepEqual(missingValues(values, 2030), []);
  assert.deepEqual(missingValues(values, 2031), ["ends", "ends-midyear", "gap"]);
});

test("a dataset with final rule pages needs one for the year (CI-11)", () => {
  const ipps = "https://www.cms.gov/x/fy-2027-ipps-final-rule-home-page";
  const policy = "https://www.cms.gov/x/hospital-outpatient/annual-policy-files";
  const sources = [
    { dataset: "policy", pages: [`${policy}/2026-1`, `${policy}/2027`] },
    { dataset: "yearly", pages: [ipps] },
    { dataset: "other", pages: ["https://www.cms.gov/x/addenda"] },
  ];
  assert.deepEqual(missingPages(sources, 2027), []);
  assert.deepEqual(missingPages(sources, 2028), ["policy", "yearly"]);
  assert.throws(() => ruleYear("https://www.cms.gov/x/cms-0000-fc"), /add its year/);
});

test("landing pages are read from a source definition (CI-11)", () => {
  const text = "dataset: a\nlandingPages:\n  # Why.\n  - https://a\n  - https://b\nlinks:\n  - c\n";
  assert.deepEqual(readSource(text), { dataset: "a", pages: ["https://a", "https://b"] });
});

// 2026's values and 2027's pages stay in the files, and no year as late as 2100 will be there, so neither check goes
// stale.
test("the repository's own values and pages are found (CI-11)", () => {
  const { parameters, sources } = readRepository();
  assert.ok(sources.every((s) => s.pages.length > 0));
  assert.deepEqual([missingValues(parameters, 2026), missingPages(sources, 2027)], [[], []]);
  assert.ok(missingValues(parameters, 2100).includes("opps-copayment-cap"));
  assert.ok(missingPages(sources, 2100).includes("opps-rule"));
});

test("the reminder names what is missing, and the spec an agent can run (CI-11)", () => {
  const text = reminder(2031, ["opps-copayment-cap"], ["opps-rule"]);
  for (const part of [
    "2031",
    "`opps-copayment-cap`",
    "`opps-rule`",
    "specs/yearly-update/spec.md",
    "YEAR=2031",
  ]) {
    assert.ok(text.includes(part), part);
  }
});
