// Fails on a breaking change to the REST or MCP contract since the last release (API-05): a removed
// endpoint, tool or field, a new required request field, a changed type, or a request value no longer
// accepted. New response fields, optional request fields and new enum values are allowed.
//
// Usage: node scripts/build/check-contract.mjs
//   Compares docs/reference/openapi.json and mcp-tools.json with their copies at the newest v* tag.
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { root } from "./generated.mjs";

/** Follows $ref pointers within a document. */
function resolve(document, schema) {
  const seen = new Set();
  while (schema?.$ref && !seen.has(schema.$ref)) {
    seen.add(schema.$ref);
    schema = schema.$ref
      .replace(/^#\//, "")
      .split("/")
      .map((part) => part.replaceAll("~1", "/").replaceAll("~0", "~"))
      .reduce((node, part) => node?.[part], document);
  }
  return schema ?? {};
}

/** The schema without a null variant, and whether null is allowed. */
function shape(document, schema) {
  schema = resolve(document, schema);
  const variants = schema.oneOf ?? schema.anyOf;
  if (variants) {
    const real = variants.filter((v) => resolve(document, v).type !== "null");
    const nullable = real.length < variants.length;
    if (real.length === 1) {
      const inner = shape(document, real[0]);
      return { ...inner, nullable: inner.nullable || nullable };
    }
    return { schema, types: new Set(["oneOf"]), nullable };
  }
  const types = new Set([schema.type ?? (schema.properties ? "object" : "any")].flat());
  const nullable = types.delete("null");
  // ASP.NET Core reads numbers from strings too; the number is what the contract means.
  if (types.has("number") || types.has("integer")) types.delete("string");
  return { schema, types, nullable };
}

/**
 * Breaking differences between two versions of a schema. `direction` is "request" for what clients send and
 * "response" for what they receive.
 */
export function compareSchemas(before, after, direction, where, documents, seen = new Set()) {
  const key = `${JSON.stringify(before)}|${JSON.stringify(after)}|${direction}`;
  if (seen.has(key)) return [];
  seen.add(key);
  const b = shape(documents.before, before);
  const a = shape(documents.after, after);
  const problems = [];
  const sameTypes =
    [...b.types].every((t) => a.types.has(t)) && [...a.types].every((t) => b.types.has(t));
  if (!sameTypes && !b.types.has("any"))
    problems.push(`${where}: type changed from ${[...b.types]} to ${[...a.types]}`);
  if (direction === "response" && a.nullable && !b.nullable)
    problems.push(`${where}: may now be null`);
  if (direction === "request" && b.nullable && !a.nullable)
    problems.push(`${where}: no longer accepts null`);
  if (direction === "request" && b.schema.enum && a.schema.enum) {
    for (const value of b.schema.enum.filter((v) => !a.schema.enum.includes(v)))
      problems.push(`${where}: no longer accepts ${JSON.stringify(value)}`);
  }

  const beforeRequired = new Set(b.schema.required ?? []);
  const afterRequired = new Set(a.schema.required ?? []);
  for (const [name, property] of Object.entries(b.schema.properties ?? {})) {
    const next = a.schema.properties?.[name];
    if (!next) {
      problems.push(`${where}.${name}: removed`);
      continue;
    }
    if (direction === "response" && beforeRequired.has(name) && !afterRequired.has(name))
      problems.push(`${where}.${name}: no longer always present`);
    problems.push(
      ...compareSchemas(property, next, direction, `${where}.${name}`, documents, seen),
    );
  }
  if (direction === "request") {
    for (const name of afterRequired) {
      if (!beforeRequired.has(name)) problems.push(`${where}.${name}: newly required`);
    }
  }
  if (b.schema.items && a.schema.items)
    problems.push(
      ...compareSchemas(b.schema.items, a.schema.items, direction, `${where}[]`, documents, seen),
    );
  const [bMap, aMap] = [b.schema.additionalProperties, a.schema.additionalProperties];
  if (typeof bMap === "object" && typeof aMap === "object")
    problems.push(...compareSchemas(bMap, aMap, direction, `${where}{}`, documents, seen));
  return problems;
}

const jsonSchema = (content) =>
  content?.["application/json"]?.schema ?? content?.["application/problem+json"]?.schema;

/** Breaking differences between two OpenAPI documents. */
export function compareOpenApi(before, after) {
  const documents = { before, after };
  const problems = [];
  for (const [path, operations] of Object.entries(before.paths ?? {})) {
    for (const [method, op] of Object.entries(operations)) {
      const next = after.paths?.[path]?.[method];
      const where = `${method.toUpperCase()} ${path}`;
      if (!next) {
        problems.push(`${where}: removed`);
        continue;
      }
      const parameters = new Map((next.parameters ?? []).map((p) => [`${p.in} ${p.name}`, p]));
      for (const p of op.parameters ?? []) {
        if (!parameters.has(`${p.in} ${p.name}`))
          problems.push(`${where} ${p.in} ${p.name}: removed`);
      }
      const known = new Set((op.parameters ?? []).map((p) => `${p.in} ${p.name}`));
      for (const p of next.parameters ?? []) {
        const was = (op.parameters ?? []).find((q) => `${q.in} ${q.name}` === `${p.in} ${p.name}`);
        if (p.required && (!known.has(`${p.in} ${p.name}`) || !was?.required))
          problems.push(`${where} ${p.in} ${p.name}: newly required`);
        if (was)
          problems.push(
            ...compareSchemas(
              was.schema,
              p.schema,
              "request",
              `${where} ${p.in} ${p.name}`,
              documents,
            ),
          );
      }
      const body = jsonSchema(op.requestBody?.content);
      const nextBody = jsonSchema(next.requestBody?.content);
      if (body && !nextBody) problems.push(`${where} body: removed`);
      if (!body && nextBody && next.requestBody?.required)
        problems.push(`${where} body: newly required`);
      if (body && nextBody)
        problems.push(...compareSchemas(body, nextBody, "request", `${where} body`, documents));
      for (const [status, response] of Object.entries(op.responses ?? {})) {
        const schema = jsonSchema(response.content);
        const nextSchema = jsonSchema(next.responses?.[status]?.content);
        if (schema && nextSchema)
          problems.push(
            ...compareSchemas(schema, nextSchema, "response", `${where} ${status}`, documents),
          );
        else if (schema && !next.responses?.[status]) problems.push(`${where} ${status}: removed`);
      }
    }
  }
  return problems;
}

/** Breaking differences between two lists of MCP tools. */
export function compareTools(before, after) {
  const problems = [];
  const next = new Map(after.map((t) => [t.name, t]));
  for (const tool of before) {
    const now = next.get(tool.name);
    if (!now) {
      problems.push(`tool ${tool.name}: removed`);
      continue;
    }
    problems.push(
      ...compareSchemas(
        tool.inputSchema,
        now.inputSchema,
        "request",
        `tool ${tool.name} arguments`,
        { before: tool.inputSchema, after: now.inputSchema },
      ),
    );
    if (tool.outputSchema) {
      problems.push(
        ...(now.outputSchema
          ? compareSchemas(
              tool.outputSchema,
              now.outputSchema,
              "response",
              `tool ${tool.name} result`,
              { before: tool.outputSchema, after: now.outputSchema },
            )
          : [`tool ${tool.name} result schema: removed`]),
      );
    }
  }
  return problems;
}

/**
 * The release to compare with, found through `run` (git): its tag, null before the first release, or why it
 * cannot be known. Any git failure throws, so the check fails rather than passes.
 */
export function lastRelease(run) {
  if (run("rev-parse", "--is-shallow-repository") === "true") {
    return {
      error:
        "This clone is shallow, so the last release cannot be found: fetch full history and tags (API-05).",
    };
  }
  if (run("tag", "--list", "v*") === "") {
    return { tag: null };
  }
  // The newest release in this branch's history. A branch that began before the first release has none: its
  // contract cannot have broken one, and CI checks the pull request's merge with main, which has them.
  const reachable = run("tag", "--merged", "HEAD", "--list", "v*", "--sort=-v:refname");
  if (reachable === "") {
    return {
      tag: null,
      note: "This branch began before the first release, so it has no release to compare with; rebase onto main to compare (API-05).",
    };
  }
  return { tag: reachable.split("\n")[0] };
}

function git(...args) {
  return execFileSync("git", args, {
    cwd: root,
    encoding: "utf8",
    stdio: ["ignore", "pipe", "ignore"],
  }).trim();
}

if (import.meta.url === `file://${process.argv[1]}`) {
  const { tag, error, note } = lastRelease(git);
  if (error) {
    console.error(error);
    process.exit(1);
  }
  if (tag === null) {
    console.log(note ?? "No release tag yet, so no contract to compare with (API-05).");
    process.exit(0);
  }
  const problems = [];
  for (const [file, compare] of [
    ["docs/reference/openapi.json", compareOpenApi],
    ["docs/reference/mcp-tools.json", compareTools],
  ]) {
    let released;
    try {
      released = JSON.parse(git("show", `${tag}:${file}`));
    } catch {
      console.log(`${file} is not in ${tag}: nothing to compare.`);
      continue;
    }
    problems.push(...compare(released, JSON.parse(readFileSync(root + file, "utf8"))));
  }
  if (problems.length > 0) {
    console.error(
      `Breaking changes since ${tag}; they need a new API version (API-05):\n${problems.map((p) => `  ${p}`).join("\n")}`,
    );
    process.exit(1);
  }
  console.log(`The contract is backward compatible with ${tag}.`);
}
