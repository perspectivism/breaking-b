// Dependency license check (LIC-08): every NuGet and npm package the
// application ships, direct or transitive, must offer an allowed license.
// Test and build-only packages are out of scope.
//
// Usage: node scripts/build/check-licenses.mjs
// Run after `dotnet restore` and the web build, which it reads.
import { existsSync, readdirSync, readFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const ALLOWED = new Set([
  "0BSD",
  "Apache-2.0",
  "BSD-2-Clause",
  "BSD-3-Clause",
  "ISC",
  "MIT",
  "PostgreSQL",
]);

/** Whether an SPDX expression can be satisfied with allowed licenses only. */
export function isAllowed(expression) {
  if (typeof expression !== "string") return false;
  const tokens = expression.match(/[()]|[^\s()]+/g) ?? [];
  let position = 0;

  const any = () => {
    let result = all();
    while (tokens[position] === "OR") {
      position++;
      result = all() || result;
    }
    return result;
  };
  const all = () => {
    let result = one();
    while (tokens[position] === "AND") {
      position++;
      result = one() && result;
    }
    return result;
  };
  const one = () => {
    const token = tokens[position++];
    if (token !== "(") return ALLOWED.has(token);
    const result = any();
    return tokens[position++] === ")" && result;
  };

  const result = any();
  return result && position === tokens.length; // Leftovers, such as WITH, are unrecognized.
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
  return /<license\s+type="expression"[^>]*>([^<]+)<\/license>/.exec(nuspec)?.[1].trim();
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
