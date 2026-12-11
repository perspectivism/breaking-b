// The SCL-10 reference workload (docs/specification/testing.md#load-tests): 25 users, each with its own
// test identity, choosing 60 percent one-line pricing, 15 percent ten-line pricing and 25 percent search, and
// pausing 5 seconds after each answer; 2 minutes of warm-up, then 10 measured. Pass or fail uses the server's
// own time (the Server-Timing header), so neither the pause nor the network counts; k6's own timing is kept
// beside it. scripts/load-test.sh runs it against a local instance with development sign-in and submits the
// 10,000-line job when measuring starts.
import http from "k6/http";
import { sleep } from "k6";
import exec from "k6/execution";
import { Counter, Trend } from "k6/metrics";

const base = __ENV.BASE_URL;
const seed = Number(__ENV.SEED || "20261211");
const queries = JSON.parse(open("./queries.json")).queries;
const requests = JSON.parse(open("./requests.json"));

const server = {
  one: new Trend("server_one_line", true),
  ten: new Trend("server_ten_line", true),
  search: new Trend("server_search", true),
};
const unexpected = new Counter("unexpected_answers");

export const options = {
  scenarios: {
    warmup: {
      executor: "constant-vus",
      vus: 25,
      duration: "2m",
      tags: { phase: "warmup" },
      gracefulStop: "10s",
    },
    measured: {
      executor: "constant-vus",
      vus: 25,
      duration: "10m",
      startTime: "2m10s",
      tags: { phase: "measured" },
      gracefulStop: "30s",
    },
  },
  thresholds: {
    "server_one_line{phase:measured}": ["p(95)<200"],
    "server_search{phase:measured}": ["p(95)<300"],
    "server_ten_line{phase:measured}": ["p(95)>=0"],
    "http_req_duration{phase:measured}": ["p(95)>=0"],
    unexpected_answers: ["count==0"],
  },
  summaryTrendStats: ["avg", "med", "p(90)", "p(95)", "p(99)", "max", "count"],
};

// A small seeded generator (mulberry32), one per user, so every run makes the same choices.
function generator(state) {
  return () => {
    state = (state + 0x6d2b79f5) | 0;
    let t = Math.imul(state ^ (state >>> 15), 1 | state);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

let random;

function identity(user) {
  return `00000000-0000-4000-8000-${String(user).padStart(12, "0")}`;
}

function serverTime(response) {
  const match = /app;dur=([0-9.]+)/.exec(
    response.headers["Server-Timing"] || "",
  );
  return match ? Number(match[1]) : null;
}

function send(kind, path, body, expected) {
  const user = exec.vu.idInTest;
  const response = http.post(`${base}${path}`, JSON.stringify(body), {
    headers: {
      "Content-Type": "application/json",
      "X-Development-Identity": identity(user),
    },
    tags: { action: kind },
  });
  const time = serverTime(response);
  if (response.status !== expected || time === null) {
    unexpected.add(1, { action: kind, status: String(response.status) });
    return;
  }
  server[kind].add(time);
}

export default function () {
  if (!random) {
    random = generator(seed + exec.vu.idInTest);
  }
  const roll = random();
  if (roll < 0.6) {
    const line =
      requests.oneLine[Math.floor(random() * requests.oneLine.length)];
    send("one", "/api/v1/price", { lines: [line] }, 200);
  } else if (roll < 0.75) {
    const lines =
      requests.tenLine[Math.floor(random() * requests.tenLine.length)];
    send("ten", "/api/v1/price", { lines }, 200);
  } else {
    const query = queries[Math.floor(random() * queries.length)];
    send(
      "search",
      "/api/v1/codes/search",
      { q: query.q, date: requests.date },
      200,
    );
  }
  sleep(5);
}

export function handleSummary(data) {
  const out = {};
  if (__ENV.SUMMARY_FILE) {
    out[__ENV.SUMMARY_FILE] = JSON.stringify(data, null, 2);
  }
  const metric = (name) => data.metrics[name];
  const line = (name) => {
    const m = metric(name);
    return m
      ? `${name}: p95 ${m.values["p(95)"].toFixed(1)} ms, median ${m.values.med.toFixed(1)} ms, ${m.values.count} requests`
      : `${name}: none`;
  };
  out.stdout = [
    "Measured phase (server time):",
    `  ${line("server_one_line{phase:measured}")}`,
    `  ${line("server_ten_line{phase:measured}")}`,
    `  ${line("server_search{phase:measured}")}`,
    `  ${line("http_req_duration{phase:measured}")} (k6 timing)`,
    `  unexpected answers: ${metric("unexpected_answers") ? metric("unexpected_answers").values.count : 0}`,
    "",
  ].join("\n");
  return out;
}
