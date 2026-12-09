// Checks the screenshot manifest both ways (DOCS-06): each screenshot it lists exists, has its page, state, viewport,
// theme and alt text, and appears with that alt text in every doc that uses it; every image in docs/screenshots and
// every screenshot a doc shows is listed. tests/BreakingB.Web.Tests/ScreenshotTests.cs keeps the images themselves
// current.
//
// Usage: node scripts/build/screenshots.mjs
import { execFileSync } from "node:child_process";
import { readFileSync, readdirSync } from "node:fs";
import { createRequire } from "node:module";
import { posix } from "node:path";
import { fileURLToPath } from "node:url";
import { root } from "./generated.mjs";

// The web app's development packages serve the build scripts too.
const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { load } = require("js-yaml");

const FOLDER = "docs/screenshots/";
const FIELDS = ["alt", "file", "page", "state", "theme", "usedIn", "viewport"];
const THEMES = ["dark", "light"];

/** The images a Markdown document shows, as repository paths with their alt text. */
export function images(doc, text) {
  const found = [];
  const add = (src, alt) => {
    if (!/^[a-z]+:/i.test(src)) found.push({ path: posix.join(posix.dirname(doc), src), alt });
  };
  for (const [, alt, src] of text.matchAll(/!\[([^\]]*)\]\(([^)\s]+)\)/g)) add(src, alt);
  for (const [tag] of text.matchAll(/<img\b[^>]*>/g)) {
    const src = /\ssrc="([^"]*)"/.exec(tag)?.[1];
    if (src) add(src, /\salt="([^"]*)"/.exec(tag)?.[1] ?? "");
  }
  return found;
}

/** What is wrong with a manifest, given the images in the folder and the tracked Markdown documents; empty if nothing. */
export function faults(manifest, files, docs) {
  const found = [];
  const need = (ok, text) => ok || found.push(text);
  const shots = manifest?.screenshots ?? [];
  need(shots.length > 0, "no screenshots listed");
  const shown = Object.entries(docs).flatMap(([doc, text]) =>
    images(doc, text).map((i) => ({ doc, ...i })),
  );
  shots.forEach((s, i) => {
    const name = s.file ?? `entry ${i + 1}`;
    for (const key of FIELDS) need(s[key] !== undefined && s[key] !== "", `${name}: no ${key}`);
    for (const key of Object.keys(s)) need(FIELDS.includes(key), `${name}: unknown ${key}`);
    need(Number.isInteger(s.viewport), `${name}: viewport is not a width in pixels`);
    need(THEMES.includes(s.theme), `${name}: theme is not light or dark`);
    need(files.includes(s.file), `${name}: not in ${FOLDER}`);
    if (i > 0) need(shots[i - 1].file < s.file, `${name}: out of order or repeated`);
    for (const doc of s.usedIn ?? []) {
      const uses = shown.filter((u) => u.doc === doc && u.path === FOLDER + s.file);
      need(uses.length > 0, `${name}: ${doc} does not show it`);
      for (const u of uses)
        need(u.alt === s.alt, `${name}: the alt text in ${doc} differs from the manifest`);
    }
  });
  for (const file of files)
    need(
      shots.some((s) => s.file === file),
      `${file}: not in the manifest`,
    );
  for (const u of shown.filter((u) => u.path.startsWith(FOLDER))) {
    const entry = shots.find((s) => FOLDER + s.file === u.path);
    need(entry, `${u.doc} shows ${u.path}, which is not in the manifest`);
    need(
      !entry || entry.usedIn?.includes(u.doc),
      `${u.doc} shows ${u.path} but is not in its usedIn`,
    );
  }
  return found;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const manifest = load(readFileSync(`${root}${FOLDER}manifest.yaml`, "utf8"));
  const files = readdirSync(root + FOLDER).filter((f) => f.endsWith(".png"));
  const tracked = execFileSync(
    "git",
    ["ls-files", "--cached", "--others", "--exclude-standard", "*.md"],
    {
      cwd: root,
      encoding: "utf8",
    },
  );
  const docs = Object.fromEntries(
    tracked
      .split("\n")
      .filter(Boolean)
      .map((doc) => [doc, readFileSync(root + doc, "utf8")]),
  );
  const wrong = faults(manifest, files, docs);
  for (const text of wrong) console.error(`docs/screenshots/manifest.yaml: ${text}`);
  if (wrong.length) process.exitCode = 1;
}
