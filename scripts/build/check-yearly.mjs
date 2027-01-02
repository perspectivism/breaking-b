// Finds what Breaking B still needs for a year of service (Spec 2 CI-11): values in data/rules/policy.json that end
// without a successor, and data sources whose landing pages CMS replaces with each year's final rule. From November 20 it
// looks at the next year, before that at the current one. .github/workflows/yearly-update.yml runs it weekly; it is not
// part of `make lint`, so a date never fails a build.
//
// Usage: node scripts/build/check-yearly.mjs [YYYY-MM-DD]
// Exit 1 when something is missing.
import { appendFileSync, readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../", import.meta.url));

/** The calendar year of each OPPS/ASC final rule, since its page's address has only CMS's number for it. */
const RULE_YEARS = { "cms-1834-fc": 2026, "cms-1850-fc": 2027 };

/** The policy values each instance also loads from its own source, in data/sources/ (ADR 0078), so none is a reason to update. */
const LOADED = new Set(["clfs-mileage-rate", "deductible"]);

/** The year to check on a day (YYYY-MM-DD): CMS has published most of the next year's values by late November. */
export function yearToCheck(day) {
  const year = Number(day.slice(0, 4));
  return day.slice(5) >= "11-20" ? year + 1 : year;
}

/** The names of the policy values that end by the year's last day with nothing in force after them and no source of their own. */
export function missingValues(parameters, year) {
  const missing = new Set();
  for (const { name, until } of parameters) {
    if (LOADED.has(name) || !until || until > `${year}-12-31`) continue;
    const day = until > `${year}-01-01` ? until : `${year}-01-01`;
    const covered = parameters.some(
      (p) => p.name === name && p.from <= day && (!p.until || day < p.until),
    );
    if (!covered) missing.add(name);
  }
  return [...missing].sort();
}

/** The year of a landing page that belongs to one year's final rule; undefined for any other page. */
export function ruleYear(page) {
  const fiscal = /\/fy-(\d{4})-ipps-final-rule/.exec(page);
  if (fiscal) return Number(fiscal[1]);
  const policy = /\/hospital-outpatient\/annual-policy-files\/(\d{4})(-\d+)?$/.exec(page);
  if (policy) return Number(policy[1]);
  const rule = /\/(cms-\d+-fc?)$/.exec(page);
  if (!rule) return undefined;
  if (!(rule[1] in RULE_YEARS)) {
    throw new Error(
      `${rule[1]} is not in RULE_YEARS in scripts/build/check-yearly.mjs: add its year`,
    );
  }
  return RULE_YEARS[rule[1]];
}

/** The datasets that read yearly final rule pages and have none for the year. */
export function missingPages(sources, year) {
  return sources
    .filter(({ pages }) => {
      const years = pages.map(ruleYear).filter((y) => y !== undefined);
      return years.length > 0 && !years.includes(year);
    })
    .map(({ dataset }) => dataset)
    .sort();
}

/** The dataset and landing pages of a source definition. */
export function readSource(text) {
  const pages = /^landingPages:\n((?: +(?:- |#).*\n)+)/m.exec(text)?.[1] ?? "";
  return {
    dataset: /^dataset: (\S+)/m.exec(text)[1],
    pages: [...pages.matchAll(/^ +- (\S+)/gm)].map((m) => m[1]),
  };
}

/** The reminder, in Markdown. */
export function reminder(year, values, pages) {
  return [
    `## Breaking B is not ready for ${year}`,
    "",
    ...(values.length > 0
      ? [
          `No ${year} value in \`data/rules/policy.json\`:`,
          "",
          ...values.map((v) => `- \`${v}\``),
          "",
        ]
      : []),
    ...(pages.length > 0
      ? [
          `No ${year} final rule page in \`data/sources/\`:`,
          "",
          ...pages.map((p) => `- \`${p}\``),
          "",
        ]
      : []),
    "CMS may not have published all of it yet. This check repeats weekly until nothing is missing.",
    "",
    "**To update:** follow the checklist in `specs/yearly-update/spec.md`, which also covers rule changes this check",
    "cannot see. Or have an AI coding agent do it: paste `specs/yearly-update/starter-prompt.md` into the agent with",
    `\`YEAR=${year}\`, then review its commits before you push.`,
    "",
  ].join("\n");
}

export function readRepository() {
  const folder = join(root, "data/sources");
  return {
    parameters: JSON.parse(readFileSync(join(root, "data/rules/policy.json"), "utf8")).parameters,
    sources: readdirSync(folder)
      .filter((f) => f.endsWith(".yaml"))
      .map((f) => readSource(readFileSync(join(folder, f), "utf8"))),
  };
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const day = process.argv[2] ?? new Date().toISOString().slice(0, 10);
  if (!/^\d{4}-\d{2}-\d{2}$/.test(day)) {
    console.error("Usage: node scripts/build/check-yearly.mjs [YYYY-MM-DD]");
    process.exit(2);
  }
  const year = yearToCheck(day);
  const { parameters, sources } = readRepository();
  const values = missingValues(parameters, year);
  const pages = missingPages(sources, year);
  if (values.length + pages.length === 0) {
    console.log(`Every yearly value and final rule page for ${year} is there.`);
  } else {
    const text = reminder(year, values, pages);
    console.log(text);
    if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, text);
    if (process.env.GITHUB_ACTIONS) {
      console.log(
        `::error title=Yearly update needed::${values.length} policy values and ${pages.length} final rule pages are missing for ${year}. See the run's summary.`,
      );
    }
    process.exitCode = 1;
  }
}
