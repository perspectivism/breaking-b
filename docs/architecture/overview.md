# Architecture overview

Breaking B is a modular monolith: one solution, one container image, several modules with enforced boundaries. This page covers what is built; the [architecture specification](../specification/architecture.md) has the full design, including every entry point.

## Modules

Each module is a project, `src/BreakingB.<Module>`; the Angular web app is `src/web`. The [module table](../specification/architecture.md#modules) says what each owns, and the [dependency rules](../specification/architecture.md#dependency-rules) which may reference which.

`tests/BreakingB.Architecture.Tests` fails the build's tests when:

- a project references a module the rules do not allow, directly or through a type
- a project has no rule
- the engine references a package or anything but the .NET base libraries

To change a boundary, change the rules in the specification and in that test project together.

## Runtime units

`BreakingB.Api` serves the web app and the application programming interface (API). `BreakingB.Worker migrate` applies database migrations; `BreakingB.Worker ingest` loads data ([commands](../data-pipeline.md#commands)). Both programs are in the one image.

Today ingestion loads ambulance, drug and ZIP code files; the API answers a liveness check (`/health/live`), and the web app is an empty shell.

## Keeping it simple

An abstraction, package or service is added when a requirement needs it, not before. In particular, no interface exists only so a test can replace it. Reasons for the larger choices are in the [architecture decision records (ADRs)](../adr/README.md).

## Related

- [Architecture specification](../specification/architecture.md)
- [Data pipeline](../data-pipeline.md)
- [Database](database.md)
- [ADR 0005: modular monolith in one image](../adr/0005-modular-monolith.md)
- [Development](../development.md)
