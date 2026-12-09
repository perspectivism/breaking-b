// Runs Lighthouse on one page of a running Breaking B (DSN-04) and prints, as JSON, the run with the median
// performance score of three: performance and accessibility (0 to 1), Largest Contentful Paint in milliseconds,
// Cumulative Layout Shift, and for a failure's message the metrics, the largest element, the elements that moved and
// the possible savings. tests/BreakingB.Web.Tests/BudgetTests.cs starts the app, runs this and checks the budgets.
//
// Usage: node scripts/build/lighthouse.mjs <url> [<header>: <value>]
// The browser is the one BREAKINGB_BROWSER names, or the container's Chrome for Testing headless shell. Lighthouse's
// defaults apply: a phone screen with simulated slow network and CPU.
import { createRequire } from "node:module";
import { pathToFileURL } from "node:url";

// The web app's development packages serve the build scripts too.
const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const load = async (name) => import(pathToFileURL(require.resolve(name)).href);
const { default: lighthouse } = await load("lighthouse");
const { launch } = await load("chrome-launcher");

const RUNS = 3;

const [url, header] = process.argv.slice(2);
if (!url) {
  console.error("Usage: node scripts/build/lighthouse.mjs <url> [<header>: <value>]");
  process.exit(2);
}
const [name, ...value] = header?.split(":") ?? [];

/** One run in a fresh browser. */
async function run() {
  // Chrome's own sandbox needs user namespaces, which the dev container does not allow; the browser opens only the
  // local app under test.
  const chrome = await launch({
    chromePath: process.env.BREAKINGB_BROWSER ?? "/opt/chrome-headless-shell/chrome-headless-shell",
    chromeFlags: ["--headless", "--no-sandbox"],
  });
  try {
    const { lhr } = await lighthouse(url, {
      port: chrome.port,
      logLevel: "error",
      onlyCategories: ["accessibility", "performance"],
      extraHeaders: name ? { [name.trim()]: value.join(":").trim() } : undefined,
    });
    if (lhr.runtimeError) throw new Error(lhr.runtimeError.message);
    return lhr;
  } finally {
    await chrome.kill();
  }
}

const runs = [];
for (let i = 0; i < RUNS; i++) runs.push(await run());
runs.sort((a, b) => a.categories.performance.score - b.categories.performance.score);
const lhr = runs[Math.floor(RUNS / 2)];
const nodes = (audit) =>
  JSON.stringify(lhr.audits[audit]?.details ?? null).match(/"selector":"[^"]*"/g) ?? [];

console.log(
  JSON.stringify({
    performance: lhr.categories.performance.score,
    accessibility: lhr.categories.accessibility.score,
    largestContentfulPaint: lhr.audits["largest-contentful-paint"].numericValue,
    cumulativeLayoutShift: lhr.audits["cumulative-layout-shift"].numericValue,
    metrics: Object.fromEntries(
      [
        "first-contentful-paint",
        "largest-contentful-paint",
        "total-blocking-time",
        "speed-index",
      ].map((id) => [id, lhr.audits[id].displayValue]),
    ),
    largestElement: nodes("lcp-breakdown-insight"),
    moved: nodes("cls-culprits-insight"),
    opportunities: Object.values(lhr.audits)
      .filter((a) => a.details?.type === "opportunity" && (a.details.overallSavingsMs ?? 0) > 0)
      .map((a) => `${a.id} ${Math.round(a.details.overallSavingsMs)} ms`),
    failed: Object.values(lhr.audits)
      .filter((a) => a.score !== null && a.score < 1 && a.scoreDisplayMode === "binary")
      .map((a) => a.id),
  }),
);
