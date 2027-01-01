// How many one-line prices a second the API answers when asked without a pause, for scripts/load-test.sh
// (SCL-06): once with one API process and once with two, each held to one CPU. Every request signs in as its own
// person, so the per-person rate limit refuses none. 15 seconds of warm-up, then 45 measured. Recorded, not judged.
import http from "k6/http";
import exec from "k6/execution";
import { Counter } from "k6/metrics";

const bases = __ENV.BASE_URLS.split(",");
const requests = JSON.parse(open("./requests.json")).oneLine;
const priced = new Counter("priced");
const unexpected = new Counter("unexpected_answers");
const measured = 45;
const users = 16 * bases.length;

export const options = {
  scenarios: {
    warmup: {
      executor: "constant-vus",
      vus: users,
      duration: "15s",
      tags: { phase: "warmup" },
      gracefulStop: "0s",
    },
    measured: {
      executor: "constant-vus",
      vus: users,
      duration: `${measured}s`,
      startTime: "16s",
      tags: { phase: "measured" },
      gracefulStop: "0s",
    },
  },
  thresholds: {
    "priced{phase:measured}": ["count>0"],
    unexpected_answers: ["count==0"],
  },
};

export default function () {
  const user = exec.vu.idInTest;
  const request = user * 1000000 + exec.vu.iterationInScenario;
  const response = http.post(
    `${bases[user % bases.length]}/api/v1/price`,
    JSON.stringify({ lines: [requests[request % requests.length]] }),
    {
      headers: {
        "Content-Type": "application/json",
        "X-Development-Identity": `00000000-0000-4000-a000-${String(request).padStart(12, "0")}`,
      },
    },
  );
  (response.status === 200 ? priced : unexpected).add(1);
}

export function handleSummary(data) {
  const count = data.metrics["priced{phase:measured}"].values.count;
  const bad = data.metrics.unexpected_answers;
  return {
    [__ENV.SUMMARY_FILE]: JSON.stringify({
      processes: bases.length,
      pricesPerSecond: Math.round(count / measured),
      unexpected: bad ? bad.values.count : 0,
    }),
  };
}
