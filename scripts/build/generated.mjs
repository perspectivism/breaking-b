// Writes generated documents, or with --check on the command line compares them.
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname } from "node:path";
import { fileURLToPath } from "node:url";

export const root = fileURLToPath(new URL("../..", import.meta.url));

/** Writes a file; when checking, fails the process if it would change. */
export function save(path, content) {
  if (!process.argv.includes("--check")) {
    mkdirSync(dirname(root + path), { recursive: true });
    writeFileSync(root + path, content);
  } else if (readFileSync(root + path, "utf8") !== content) {
    console.error(`${path} is out of date: run make docs`);
    process.exitCode = 1;
  }
}
