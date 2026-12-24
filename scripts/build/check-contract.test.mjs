import assert from "node:assert/strict";
import { test } from "node:test";
import { compareOpenApi, compareTools, lastRelease } from "./check-contract.mjs";
import { readmeSection, replaceSection, shorten, typeOf } from "./api-reference.mjs";

/** A one-endpoint OpenAPI document; `request` and `response` are the body schemas. */
function api({ request, response, parameters = [], path = "/api/v1/price" }) {
  return {
    paths: {
      [path]: {
        post: {
          parameters,
          requestBody: {
            content: { "application/json": { schema: { $ref: "#/components/schemas/Request" } } },
          },
          responses: {
            200: {
              content: {
                "application/json": { schema: { $ref: "#/components/schemas/Response" } },
              },
            },
          },
        },
      },
    },
    components: { schemas: { Request: request, Response: response } },
  };
}

const request = {
  type: "object",
  required: ["lines"],
  properties: {
    lines: { type: "array", items: { type: "string" } },
    include: { type: ["null", "string"], enum: ["trace", null] },
  },
};
const response = {
  type: "object",
  required: ["note"],
  properties: { note: { type: "string" }, total: { type: ["null", "string"] } },
};
const base = api({ request, response });

const allowed = [
  [
    "a new response field",
    api({
      request,
      response: { ...response, properties: { ...response.properties, extra: { type: "string" } } },
    }),
  ],
  [
    "a new optional request field",
    api({
      request: {
        ...request,
        properties: { ...request.properties, settings: { type: ["null", "object"] } },
      },
      response,
    }),
  ],
  [
    "a new enum value in a request",
    api({
      request: {
        ...request,
        properties: {
          ...request.properties,
          include: { type: ["null", "string"], enum: ["trace", "checks", null] },
        },
      },
      response,
    }),
  ],
  [
    "a new endpoint",
    {
      ...base,
      paths: { ...base.paths, ...api({ request, response, path: "/api/v1/other" }).paths },
    },
  ],
];
for (const [name, after] of allowed) {
  test(`[API-05] allowed: ${name}`, () => assert.deepEqual(compareOpenApi(base, after), []));
}

const breaking = [
  [
    "a removed endpoint",
    api({ request, response, path: "/api/v1/priced" }),
    "POST /api/v1/price: removed",
  ],
  [
    "a removed response field",
    api({ request, response: { ...response, properties: { note: response.properties.note } } }),
    "POST /api/v1/price 200.total: removed",
  ],
  [
    "a renamed request field",
    api({
      request: {
        ...request,
        properties: { line: request.properties.lines, include: request.properties.include },
      },
      response,
    }),
    "POST /api/v1/price body.lines: removed",
  ],
  [
    "a newly required request field",
    api({ request: { ...request, required: ["lines", "include"] }, response }),
    "POST /api/v1/price body.include: newly required",
  ],
  [
    "a changed type",
    api({
      request,
      response: { ...response, properties: { ...response.properties, note: { type: "integer" } } },
    }),
    "POST /api/v1/price 200.note: type changed from string to integer",
  ],
  [
    "a response field that may now be null",
    api({
      request,
      response: {
        ...response,
        properties: { ...response.properties, note: { type: ["null", "string"] } },
      },
    }),
    "POST /api/v1/price 200.note: may now be null",
  ],
  [
    "a request value no longer accepted",
    api({
      request: {
        ...request,
        properties: { ...request.properties, include: { type: ["null", "string"], enum: [null] } },
      },
      response,
    }),
    'POST /api/v1/price body.include: no longer accepts "trace"',
  ],
  [
    "a new required parameter",
    api({
      request,
      response,
      parameters: [
        { name: "Idempotency-Key", in: "header", required: true, schema: { type: "string" } },
      ],
    }),
    "POST /api/v1/price header Idempotency-Key: newly required",
  ],
];
for (const [name, after, problem] of breaking) {
  test(`[API-05] breaking: ${name}`, () =>
    assert.deepEqual(compareOpenApi(base, after), [problem]));
}

test("[API-05] recursive schemas are compared once", () => {
  const node = { type: "object", properties: { child: { $ref: "#/components/schemas/Response" } } };
  const document = api({ request, response: node });
  assert.deepEqual(compareOpenApi(document, document), []);
});

const tool = (name, input, output) => ({ name, inputSchema: input, outputSchema: output });
const price = tool(
  "price",
  {
    type: "object",
    required: ["lines"],
    properties: { lines: { type: "array", items: { $ref: "#/$defs/line" } } },
    $defs: { line: { type: "object", properties: { code: { type: "string" } } } },
  },
  { type: "object", properties: { outcome: { type: "string" } } },
);

test("[API-05] MCP: unchanged tools pass", () =>
  assert.deepEqual(compareTools([price], [price]), []));
test("[API-05] MCP: a removed tool breaks", () =>
  assert.deepEqual(compareTools([price], []), ["tool price: removed"]));
test("[API-05] MCP: a removed result field breaks", () =>
  assert.deepEqual(
    compareTools([price], [tool("price", price.inputSchema, { type: "object", properties: {} })]),
    ["tool price result.outcome: removed"],
  ));
test("[API-05] MCP: a field removed behind a local reference breaks", () => {
  const input = { ...price.inputSchema, $defs: { line: { type: "object", properties: {} } } };
  assert.deepEqual(compareTools([price], [tool("price", input, price.outputSchema)]), [
    "tool price arguments.lines[].code: removed",
  ]);
});

function fakeGit(answers) {
  return (...args) => {
    const answer = answers[args.join(" ")] ?? answers[args[0]];
    if (answer instanceof Error) throw answer;
    return answer;
  };
}

test("[API-05] a shallow clone fails the check", () =>
  assert.match(lastRelease(fakeGit({ "rev-parse": "true" })).error, /shallow/));

test("[API-05] before the first release there is nothing to compare", () =>
  assert.deepEqual(lastRelease(fakeGit({ "rev-parse": "false", tag: "" })), { tag: null }));

const merged = "tag --merged HEAD --list v* --sort=-v:refname";

test("[API-05] the newest release in the branch's history is compared", () =>
  assert.deepEqual(
    lastRelease(
      fakeGit({ "rev-parse": "false", tag: "v1.2.0\nv1.1.0\nv1.0.0", [merged]: "v1.1.0\nv1.0.0" }),
    ),
    { tag: "v1.1.0" },
  ));

test("[API-05] a branch older than every release has nothing to compare, and says why", () => {
  const found = lastRelease(fakeGit({ "rev-parse": "false", tag: "v1.0.0", [merged]: "" }));
  assert.equal(found.tag, null);
  assert.match(found.note, /began before the first release/);
});

test("[API-05] a git failure fails the check", () =>
  assert.throws(
    () => lastRelease(fakeGit({ "rev-parse": new Error("not a git repository") })),
    /not a git repository/,
  ));

test("[API-02] examples keep the first items of long lists", () => {
  assert.deepEqual(shorten({ a: [1, 2, 3, 4], b: [[1, 2, 3]] }), {
    a: [1, 2, "… 2 more"],
    b: [[1, 2, "… 1 more"]],
  });
});

test("[API-01] types read as words, linking named schemas", () => {
  assert.equal(
    typeOf({ type: ["null", "array"], items: { $ref: "#/components/schemas/LineBody" } }),
    "[LineBody](#linebody)[]",
  );
  assert.equal(typeOf({ type: ["null", "number", "string"], format: "double" }), "number");
  assert.equal(typeOf({ type: ["null", "string"], format: "date" }), "string (date)");
  assert.equal(
    typeOf({ oneOf: [{ type: "null" }, { $ref: "#/components/schemas/Settings" }] }),
    "[Settings](#settings)",
  );
});

test("[MCP-04] the README section lists every tool and is replaced in place", () => {
  const section = readmeSection([{ name: "price", description: "Estimate amounts. More detail." }]);
  assert.match(section, /- `price`: Estimate amounts\./);
  assert.match(
    section,
    /claude mcp add --scope user --transport http --client-id <client-id> breaking-b https/,
  );
  assert.match(section, /codex mcp add breaking-b --url https:\S+ --oauth-client-id <client-id>/);
  const readme = `## Using the MCP server\n\n<!-- Filled in when the MCP server ships: available tools and a copy-paste client configuration. -->\n\nSee more.\n`;
  const once = replaceSection(readme, section);
  assert.equal(replaceSection(once, section), once);
  assert.throws(() => replaceSection("no markers", section));
});
