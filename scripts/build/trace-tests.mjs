// Lists the tests behind each requirement, and fails on a requirement ID
// that docs/specification/traceability.md does not have.
//
// A .NET test names its requirement with [Trait("Req", "ENG-04")]; a
// JavaScript or TypeScript test with the ID in brackets in its title.
//
// Usage: node scripts/build/trace-tests.mjs
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

/** The requirement IDs in the traceability tables. */
export function knownIds(markdown) {
  return new Set([...markdown.matchAll(/^\| ([A-Z][A-Z0-9]*-\d+[a-z]?) \|/gm)].map((m) => m[1]));
}

/** The requirement IDs a test file names. */
export function testedIds(file, text) {
  const pattern = file.endsWith(".cs")
    ? /\bTrait\("Req",\s*"([^"]*)"\)/g
    : /\[([A-Z][A-Z0-9]*-\d+[a-z]?)\]/g;
  return [...new Set([...text.matchAll(pattern)].map((m) => m[1]))];
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const root = fileURLToPath(new URL("../..", import.meta.url));
  const read = (file) => readFileSync(join(root, file), "utf8");
  const known = knownIds(read("docs/specification/traceability.md"));
  const files = execFileSync(
    "git",
    ["ls-files", "-z", "-co", "--exclude-standard", "tests/*.cs", "*.spec.ts", "*.test.mjs"],
    { cwd: root, encoding: "utf8" },
  );
  const found = new Map();
  for (const file of files.split("\0").filter(Boolean)) {
    for (const id of testedIds(file, read(file))) found.set(id, [...(found.get(id) ?? []), file]);
  }
  for (const id of [...found.keys()].sort()) {
    if (known.has(id)) console.log(`${id}: ${found.get(id).join(", ")}`);
    else console.error(`${id}: not in traceability.md (${found.get(id).join(", ")})`);
  }
  process.exitCode = [...found.keys()].every((id) => known.has(id)) ? 0 : 1;
}
