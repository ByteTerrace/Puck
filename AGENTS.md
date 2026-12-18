# Puck Agent Guide

## Engine Identity & Principles

- **General-purpose engine, peer-world model:** Puck is a general-purpose, document-defined world/game engine (Unreal/Unity/Godot class). Its foundational model is **composable, peer-interconnecting worlds**: a zone, dungeon, card table, hosted console, server, and **even a player/character** are all worlds with independent authority that seamlessly see, cross, and transfer across one another (scaling up to federated MMOs). Engine C# provides general, orthogonal machinery; game- and world-specific behavior belongs in authored `.puck` documents and reusable modules (`worlds/standard/`), not hardcoded engine special cases.
- **Greenfield, structural quality first:** Puck is pre-release with zero external consumers. Choose structural quality, generality, and performance over quick patches or backwards-compatibility shims—when an abstraction limits the engine, reshape it at the root, migrate callers and data in the same change, and delete the old path.
- **Simulation determinism vs. presentation freedom:** Authoritative simulation (`Puck.Maths` fixed-point, seeded streams, per-tick `CommandSnapshot`s) must reproduce bit-identical state for the same document and inputs on one build across machines and backends so replays and authority transfers hold—keep wall clocks, ambient randomness, and floats out of simulation state. Presentation (rendering, shaders, audio, UI) uses floats and visual judgment: **do not chase byte-for-byte frame or pixel identity**, especially when changing shaders or rendering where output is expected to improve or change dramatically. Intentional simulation fixes are expected to move replay hashes; update recorded expectations rather than contorting code to preserve stale hashes.
- **Skills, tests, and docs are terrain, not cages:** Treat existing skills, tests, and internal patterns as descriptions of current terrain and hazards, not permanent fences around engine direction. When a cleaner, more general engine design supersedes them, evolve the architecture and update the affected skill, doc, or test alongside it.
- **Keep docs and `AGENTS.md` unpolluted:** Do not append ad-hoc rules to `AGENTS.md`, and do not emit speculative plan files or session diaries into `docs/plans/`. Durable docs state present-tense truth about what the engine does. `experimental/` is read-only prior art: read, cite, or delete when eclipsed—do not edit, build, or run it. The one exception is `experimental/vNext`, the next engine, which is written, built and run there.

## Commands & Repo Mechanics

- **Iterate rapidly with CLI and MCP:** Prefer empirical checks over speculation or build-only flags. Use the `puck_operator` MCP tools (`puck_world_start`, `puck_exec`, `puck_capture_frame`, `puck_compile`, `puck_test`, `puck_library`) and `puck` CLI verbs to run, inspect, and verify live or headless worlds. Pass `--devices none` on any direct `Puck.World` shell invocation so physical input stays free for the owner (`puck_world_start` does this automatically).
- **Search before building:** Use `puck search -M 0`, `puck declarations`, and `puck references` to locate existing systems and contracts before introducing a parallel mechanism.
- **Build invariants:** MSBuild defaults to `Configuration=Release` (not Debug), disables node reuse via `Directory.Build.rsp`, enables hard-linked build outputs (replace files atomically via `AtomicFile`, never mutate copied outputs in place), and enforces `RestoreLockedMode=true` (refresh lockfiles with `puck locks`).
- **Verification gates:**
  ```text
  dotnet build src/Puck.Cli/Puck.Cli.csproj -c Release
  puck docs check               # checks links, anchors, C# symbols, rot, skill lint & AGENTS.md budget
  puck architecture --check     # checks declared layering & docs/project-map.md (the build's gate enforces)
  puck generate --check         # checks every generated file that needs no build (schema, CLI, project map, shaders...)
  ```
- **Automation & shared hosts:** Put repeatable repository automation in a `puck` verb rather than ad-hoc scripts. On shared machines running concurrent agents, wrap heavy builds or GPU workloads with `puck lease`.

## Multi-Machine & Git Hygiene

- **Protect `main`:** Do not push directly to `main`, delete `main`, or force-push. Run `puck setup` once per checkout or worktree: it points `core.hooksPath` at the tracked `.githooks` (blocks direct `main` pushes, force-pushes, and `Co-Authored-By` trailers) and links `.agents/skills/` so Codex discovers the skills.
- **Clean diffs:** Stage explicit paths so unrelated local work is preserved, merge rather than rebase, and keep LF line endings.
- **Definition of done:** Verify changes by running the relevant tests, analyzers, or live/headless worlds, and state clearly what was and was not verified.

## Where Truth Lives

- **Domain playbooks & external hazards:** Load the matching skill from `.claude/skills/` before editing a domain.
- **Engine manuals & specs:** [Manual index](docs/README.md), [Contributing & toolchains](docs/contributing.md), [Project map](docs/project-map.md), [Reference specs](docs/reference/README.md), [Rendering](docs/rendering/README.md), [Emulation](docs/emulation/README.md), [Upstream defects](docs/upstream/README.md), and [World authoring](worlds/README.md).
- **Non-.NET subtrees:** `src/Puck.Dashboard/` (`dashboard` skill), `src/Puck.Azure.Resources/` (`azure-infra` skill), `wasm/` (`wasm-addons` skill), and `editors/vscode/` (`puck-dsl` skill).
