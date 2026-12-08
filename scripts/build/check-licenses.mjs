// Dependency license check (LIC-08): every NuGet and npm package the
// application ships, direct or transitive, must offer an allowed license.
// Test and build-only packages are out of scope.
//
// Usage: node scripts/build/check-licenses.mjs
// Run after `dotnet restore` and the web build, which it reads.
import { existsSync, readdirSync, readFileSync } from "node:fs";
import { createRequire } from "node:module";
import { homedir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

// The web app's development packages serve the build scripts too.
const require = createRequire(new URL("../../src/web/package.json", import.meta.url));
const { JSDOM } = require("jsdom");
const satisfies = require("spdx-satisfies");

const ALLOWED = ["0BSD", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "ISC", "MIT", "PostgreSQL"];

/** Whether an SPDX expression can be satisfied with allowed licenses only. */
export function isAllowed(expression) {
  try {
    return satisfies(expression, ALLOWED);
  } catch {
    return false; // Not an SPDX expression.
  }
}

/** The packages in an npm lock file that are not development-only. */
export function npmPackages(lock) {
  return Object.entries(lock.packages)
    .filter(([path, entry]) => path !== "" && !entry.dev)
    .map(([path, entry]) => ({
      name: `npm ${path.replace(/^.*node_modules\//, "")} ${entry.version}`,
      license: entry.license,
    }));
}

/** The packages Angular bundled, from the license file it writes. */
export function bundledPackages(text) {
  return text
    .split(/^Package: /m)
    .slice(1)
    .map((section) => {
      const [name] = section.split("\n", 1);
      return { name: `bundled ${name}`, license: /^License: "(.*)"$/m.exec(section)?.[1] };
    });
}

/** The packages in a NuGet lock file, as [id, version] pairs. */
export function nugetPackages(lock) {
  return Object.values(lock.dependencies).flatMap((framework) =>
    Object.entries(framework)
      .filter(([, entry]) => entry.type !== "Project")
      .map(([id, entry]) => [id, entry.resolved]),
  );
}

/** The license expression in a nuspec; undefined for a license file or link. */
export function nuspecLicense(nuspec) {
  // Some nuspecs start with a byte order mark, which is not XML.
  const { document } = new JSDOM(nuspec.replace(/^\uFEFF/, ""), { contentType: "text/xml" }).window;
  const license = document.querySelector("package > metadata > license[type=expression]");
  return license?.textContent.trim();
}

function collect(root) {
  const packages = npmPackages(
    JSON.parse(readFileSync(join(root, "src/web/package-lock.json"), "utf8")),
  );
  const bundled = bundledPackages(
    readFileSync(join(root, "src/web/dist/web/3rdpartylicenses.txt"), "utf8"),
  );
  // Every build bundles Angular; without it, the file was not understood.
  if (!bundled.some((p) => p.name === "bundled @angular/core")) {
    throw new Error("3rdpartylicenses.txt does not list @angular/core");
  }
  packages.push(...bundled);

  const cache = process.env.NUGET_PACKAGES ?? join(homedir(), ".nuget/packages");
  const nuget = new Map();
  for (const directory of readdirSync(join(root, "src"))) {
    if (!existsSync(join(root, "src", directory, `${directory}.csproj`))) continue;
    // A project without a lock file throws here: nothing goes unchecked.
    const lock = readFileSync(join(root, "src", directory, "packages.lock.json"), "utf8");
    for (const pair of nugetPackages(JSON.parse(lock))) nuget.set(pair.join(" "), pair);
  }
  for (const [name, [id, version]] of nuget) {
    const folder = id.toLowerCase();
    const nuspec = join(cache, folder, version.toLowerCase(), `${folder}.nuspec`);
    packages.push({ name: `nuget ${name}`, license: nuspecLicense(readFileSync(nuspec, "utf8")) });
  }
  return packages;
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const packages = collect(fileURLToPath(new URL("../..", import.meta.url)));
  const refused = packages.filter((p) => !isAllowed(p.license));
  for (const p of refused) console.error(`${p.name}: ${p.license ?? "no license expression"}`);
  console.log(`${packages.length} licenses checked, ${refused.length} not allowed`);
  process.exitCode = refused.length > 0 ? 1 : 0;
}
