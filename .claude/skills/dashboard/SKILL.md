---
name: dashboard
description: "Maps Puck Dashboard and World Studio, the browser engine and language server, generated document types, official builds, drafts, and DuckDB storage queries."
---

# Dashboard

The portal lives under `src/Puck.Dashboard/src/portal`. Start with `studioMachine.ts` for authoring state and `StudioContext.tsx` for component bindings. Use guards and invoked actors for effects.

- Compile, format, analyze, and resolve cells through `Puck.World.Browser` exports and their decoders in `engineTypes.ts`. Use the engine's language server through `languagePump.ts` and `lspTransport.ts`.
- Follow `officialClient.ts` and `byteStore.ts` for version admission and object verification. Verify bytes on fetch and on cache read. Keep draft persistence in `localDrafts.ts`.
- Follow `duckDb.ts` and `storageSecrets.ts` for storage queries. Scope tokens to the intended account and quote pasted values as SQL data.
- Regenerate document types with `puck schema --bootstrap` and inspect drift with `puck schema --check`.

Use the portal dev and build commands from the Dashboard README, with its browser engine prerequisites. [Run and check](../../../src/Puck.Dashboard/README.md#run-and-check)

## Route adjacent work

| Skill | For |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | Parser, diagnostics and editor semantics. |
| [tooling](../tooling/SKILL.md) | Schema generation and published bundles. |
| [puck-world](../puck-world/SKILL.md) | World schema and authored behavior. |
