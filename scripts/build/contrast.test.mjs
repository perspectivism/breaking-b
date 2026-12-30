// Contrast of the design tokens (DSN-01, DSN-06): every pair the interface
// draws text or a control boundary with meets WCAG 2.2 AA in both themes,
// 4.5:1 for text (1.4.3) and 3:1 for control boundaries and icons (1.4.11).
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";

const source = readFileSync(new URL("../../src/web/src/tokens.scss", import.meta.url), "utf8");

/** Each token's light and dark color, following var() references. */
function tokens(text) {
  const raw = new Map(
    [...text.matchAll(/--([\w-]+):\s*([^;]+);/g)].map(([, name, value]) => [name, value.trim()]),
  );
  const resolve = (name) => {
    const value = raw.get(name);
    const reference = /^var\(--([\w-]+)\)$/.exec(value ?? "");
    if (reference) return resolve(reference[1]);
    const pair = /^light-dark\((#[0-9a-f]{6}),\s*(#[0-9a-f]{6})\)$/.exec(value ?? "");
    return pair ? { light: pair[1], dark: pair[2] } : undefined;
  };
  return Object.fromEntries(
    [...raw.keys()].map((name) => [name, resolve(name)]).filter(([, v]) => v),
  );
}

function luminance(hex) {
  const [r, g, b] = [1, 3, 5]
    .map((i) => parseInt(hex.slice(i, i + 2), 16) / 255)
    .map((v) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function ratio(a, b) {
  const [high, low] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (high + 0.05) / (low + 0.05);
}

const colors = tokens(source);
const grounds = ["color-background", "color-surface"];
const text = [
  "color-text",
  "color-text-secondary",
  "color-accent",
  "color-accent-second",
  "color-good",
  "color-info",
  "color-caution",
  "color-critical",
];
const pairs = [
  ...text.flatMap((fore) => grounds.map((back) => [fore, back, 4.5])),
  ["color-text", "color-highlight", 4.5],
  ["color-text-secondary", "color-highlight", 4.5],
  ["color-accent", "color-highlight", 4.5],
  ["color-on-accent", "color-accent", 4.5],
  ["color-on-accent", "color-accent-hover", 4.5],
  ["color-on-accent", "color-accent-pressed", 4.5],
  ["color-text", "color-pressed", 4.5],
  ["color-accent", "color-pressed", 3],
  ["color-on-panel-answer", "color-panel", 4.5],
  ["color-on-panel-answer", "color-panel-deep", 4.5],
  ...grounds.map((back) => ["color-control", back, 3]),
];

test("the contrast test reads every token it checks", () => {
  for (const name of new Set(pairs.flat().filter((n) => typeof n === "string"))) {
    assert.ok(colors[name], `--${name} has a light and a dark color`);
  }
});

for (const theme of ["light", "dark"]) {
  for (const [fore, back, minimum] of pairs) {
    test(`${theme}: --${fore} on --${back} is at least ${minimum}:1`, () => {
      const measured = ratio(colors[fore][theme], colors[back][theme]);
      assert.ok(measured >= minimum, `${measured.toFixed(2)}:1`);
    });
  }
}

// The row that offers AI has its words on a tint, strongest when it is pointed at (AI-04).
const row = readFileSync(
  new URL("../../src/web/src/app/worksheet/code-search.scss", import.meta.url),
  "utf8",
);
const tints = [...row.matchAll(/--tint: (\d+)%/g)].map(([, percent]) => Number(percent) / 100);
const mix = (over, under, share) =>
  `#${[1, 3, 5]
    .map((i) => {
      const [a, b] = [over, under].map((hex) => parseInt(hex.slice(i, i + 2), 16));
      return Math.round(a * share + b * (1 - share))
        .toString(16)
        .padStart(2, "0");
    })
    .join("")}`;

for (const theme of ["light", "dark"]) {
  test(`${theme}: the words that offer AI are at least 4.5:1 on their tint`, () => {
    assert.equal(tints.length, 2);
    for (const share of tints) {
      for (const [fore, glow] of [
        ["color-text", "color-glow"],
        ["color-accent", "color-glow"],
        ["color-accent-second", "color-glow-second"],
      ]) {
        const back = mix(colors[glow][theme], colors["color-surface"][theme], share);
        const measured = ratio(colors[fore][theme], back);
        assert.ok(measured >= 4.5, `--${fore} at ${share}: ${measured.toFixed(2)}:1`);
      }
    }
  });
}
