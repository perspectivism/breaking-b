// Writes the load test's bulk file (SCL-10, docs/specification/testing.md#load-tests): 10,000 service lines in
// claims of one to five lines, drawn with a fixed seed from the committed one-line requests, so every run prices
// the same file. Synthetic claim numbers; no patient data.
//
// Usage: node tests/load/make-csv.mjs OUT.csv [LINES] [SEED]
import { readFileSync, writeFileSync } from "node:fs";

const [out, lineCount = "10000", seedText = "20261211"] = process.argv.slice(2);
if (!out) {
  console.error("Usage: node tests/load/make-csv.mjs OUT.csv [LINES] [SEED]");
  process.exit(2);
}

const requests = JSON.parse(readFileSync(new URL("./requests.json", import.meta.url), "utf8"));

// mulberry32, as in reference.js.
let state = Number(seedText) | 0;
function random() {
  state = (state + 0x6d2b79f5) | 0;
  let t = Math.imul(state ^ (state >>> 15), 1 | state);
  t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
  return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
}

const rows = ["claim,code,modifiers,units,date of service,state"];
const total = Number(lineCount);
let written = 0;
let claim = 0;
while (written < total) {
  claim += 1;
  const size = Math.min(1 + Math.floor(random() * 5), total - written);
  for (let i = 0; i < size; i += 1) {
    const line = requests.oneLine[Math.floor(random() * requests.oneLine.length)];
    rows.push(
      [
        `LOAD-${String(claim).padStart(6, "0")}`,
        line.code,
        (line.modifiers || []).join(" "),
        line.units,
        line.dateOfService,
        line.location.state,
      ].join(","),
    );
    written += 1;
  }
}
writeFileSync(out, rows.join("\n") + "\n");
console.log(`${out}: ${written} lines in ${claim} claims`);
