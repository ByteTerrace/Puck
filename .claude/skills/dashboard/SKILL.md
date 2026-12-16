---
name: dashboard
description: >-
  Use when modifying src/Puck.Dashboard (Node/npm, Vite, React, Mantine, XState,
  RxJS, DuckDB-Wasm, World Studio, module federation, or generated TS world
  types). Not for C# World runtime.
---

# Dashboard and World Studio (`src/Puck.Dashboard`)

## Toolchain & commands

Requires Node `26.14.0` (`.node-version`) and npm `12.2.3`. Run workspace commands from `src/Puck.Dashboard/src`:

```text
npm ci
npm run build                        # tsc -b + strict warnings-as-errors Vite/Rolldown build (host + portal)
npm --workspace portal run test      # node --test tests/*.test.cjs (studio + CSS modules + federation + engine)
npm --workspace portal run dev       # http://localhost:61101 (proxies /official -> :61102)
npm --workspace host run dev         # http://localhost:61100 (federated host + portal)
```

For live local `/official` studio testing, publish `Puck.Cli`, run `puck official build --tree artifacts/official --channel dev --worlds worlds/official --allow-dirty`, and serve it on port `61102` with `puck channel serve --tree artifacts/official --port 61102`.

## Hazards & contracts that bite

- **Generated world types:** Never hand-edit `portal/src/document/worldDefinition.generated.ts`. Regenerate via `puck generate schema` from repo root and verify with `puck generate schema --check`.
- **Zero Vite/Rolldown warnings:** `src/Puck.Dashboard/src/build/strictBuild.ts` treats every bundler warning as a build failure unless explicitly allowlisted with a reason.
- **No `import.meta` outside `WorldStudio.tsx`:** The Node CommonJS test harness (`src/Puck.Dashboard/src/portal/tests/support/register.cjs`) rejects `import.meta`; keep `import.meta.env` confined to `WorldStudio.tsx` so `StudioShell.tsx` stays directly testable in Node.
- **Module federation singletons:** Any runtime package shared by `host` and `portal` (`react`, `react-dom`, `xstate`, `rxjs`) must be registered in `src/Puck.Dashboard/src/build/federationShare.ts` with matching caret ranges (checked by `federation.test.cjs`).
- **Engine owns language & geometry:** Never reimplement `.puck` parsing, formatting, or topology math in TypeScript—delegate to `Puck.World.Browser` (`native/workerClient.ts`, `native/languagePump.ts`).
- **DuckDB-Wasm pinning:** `@duckdb/duckdb-wasm` is a patched Puck tarball (for `BEARER_TOKEN` on storage requests; admitted via `allow-remote=root` in `src/.npmrc`), and `portal/duckdb-extensions.json` SHA-256-pins Parquet/JSON/httpfs/ICU extensions downloaded on first clean build (`duckdbExtensions.test.cjs`). Re-pin extensions whenever upgrading DuckDB-Wasm.
- **React Compiler & layout stability:** React Compiler is active—skip manual `useMemo`/`useCallback`. Reserve space for async UI (`scrollbar-gutter: stable`, fixed-size skeletons) so nothing shifts under the pointer; `cssModules.test.cjs` checks CSS module class keys.
- **Brand fonts & tokens:** Use `branding/tokens.css` via `portal/src/theme/` (no third-party font fetches; verified by `puck generate branding --check`).

Full design & layout guide: [`src/Puck.Dashboard/README.md`](../../../src/Puck.Dashboard/README.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-world](../puck-world/SKILL.md) | `Puck.World.Browser` C# WASM exports, schema, and `puck assemble browser`. |
| [puck-dsl](../puck-dsl/SKILL.md) | `puck lsp` diagnostics and `.puck` authoring behavior. |
| [azure-infra](../azure-infra/SKILL.md) | Portal hosting, Front Door, and Azure deployment (`puck azure build`). |
