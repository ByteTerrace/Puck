# Puck documentation

Puck is a general-purpose C# engine for document-defined, peer-interconnecting interactive worlds. Start with the [overview](overview.md) to understand the runtime model, or [build and run Puck](getting-started.md) to try the application.

| I want to… | Start here |
|---|---|
| Understand the engine model | [Engine overview](overview.md) and [Project map](project-map.md): document pipeline, authoritative simulation, presentation, and project layering. |
| Set up a machine and verify changes | [Contributing](contributing.md): pinned toolchains, one-time checkout setup, build invariants, and verification commands. |
| Author worlds, creations, or rules | [World authoring](../worlds/README.md), [Puck DSL](reference/dsl.md), [World vocabulary](reference/world-vocabulary.md), and [Standard library](reference/standard-library.md). |
| Use the simulation libraries | [State and rules](reference/state.md), [Commands](reference/commands.md), [Deterministic numerics](reference/maths.md), [Physics kernels](reference/physics.md), and [WASM scripting](reference/scripting.md). |
| Connect devices and media | [Device input](reference/input.md), [Audio](reference/audio.md), [Recording](reference/recording.md), and [Hosting](reference/hosting.md). |
| Work on graphics or emulation | [Rendering](rendering/README.md) (Direct3D 12, Vulkan, and [SDF handbook](rendering/sdf/README.md)) or [Machine emulation](emulation/README.md). |
| Look up a command, schema, or API | [Reference index](reference/README.md) and [CLI reference](reference/cli.md). |
| Track third-party defects | [Upstream bugs](upstream/README.md) records driver, compiler, runtime, and tool defects Puck works around. |

## Orientation

- [Project map](project-map.md) maps every `Puck.*` project and its generated layering block (`puck generate project-map` / `--check`; never hand-edit generated blocks).
- [Contributing](contributing.md) owns machine setup, pinned external toolchains, `.githooks/`, and verification commands across .NET, Dashboard, Rust WASM, Bicep, and VS Code.
- [`src/Puck.World/README.md`](../src/Puck.World/README.md) and [`src/Puck.World.Server/README.md`](../src/Puck.World.Server/README.md) document the live World host, console commands, and authoritative server runtime.
- [`experimental/README.md`](../experimental/README.md) describes the firewalled prior-art archive (read, cite, or delete when eclipsed—never build or edit).

Durable docs state current behavior, contracts, and limitations in the present tense, without dates, commit SHAs, or duplicated paragraphs (`puck docs links` checks links, anchors, C# symbols, rot markers, and cross-page duplication in CI).

📚 [Repository overview](../README.md) · 🛠️ [Contributing](contributing.md) · 🎨 [Branding](../branding/README.md)
