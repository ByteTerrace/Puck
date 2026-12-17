# Reference

Use these references when you know which command, field, or API you need.
For an introduction, start with the [engine overview](../overview.md) or the
[project map](../project-map.md).

| Reference | Contents |
|---|---|
| [State and rules overview](state.md) | A quickstart, then articles on the data model, the arena, expressions and patterns, rules and transforms, generators, vectors, search, hosting, and state in Puck.World, with limits and a glossary. |
| [Commands and input](commands.md) | Fixed-step input, bindings, text sessions, dispatch identity, and ordering. |
| [Device input](input.md) | Device acquisition, controller motion, haptics, lighting, and platform integration. |
| [Physics kernels](physics.md) | Gravity, motion, contacts, tethers, perception, navigation, and fields. |
| [Deterministic numerics](maths.md) | Worked examples, primitive selection, and the boundary between reproducible simulation and other numeric work. |
| [Seam abstractions](abstractions.md) | Neutral presentation, windowing, machine, and platform contracts. |
| [Hosting and simulation](hosting.md) | Host loop, the render root, fixed-step clocks, and capability trees. |
| [The job system](jobs.md) | The one job pool and its classes, units, channels and settlement; the bounded waits; the deterministic parallel tick; and how the bake, GI, the presentation and the host's builds run on it, with the analyzers that hold them there. |
| [Extensions](extensions.md) | The one extension contract, keyed contributions, discovery and load contexts, and how every host composes and refuses them. |
| [What a world folder may do](world-folder-trust.md) | The one decision over native code, building a folder's sources, listening and writing, enrolled checkouts, and what each refusal asks for. |
| [Wire framing and substrate](networking.md) | Dialect-agnostic length-prefixed framing and local token authentication. |
| [Offline attestation](attestation.md) | Signed claims, key bindings, deterministic CBOR envelopes, and trust pinning. |
| [The install record](install-record.md) | The one durable record the updater, the launcher stub, process registration and the pruner consult: rejection, revocation, rollback and its failure schedules. |
| [Capture and recording](recording.md) | Matroska/WebM muxing, Opus audio lanes, frame observers, and overlays. |
| [Scripting and addon ABI](scripting.md) | Deterministic WebAssembly host, 32-byte cell ring ABI, and zero ambient authority. |
| [Content addressing and assets](assets.md) | Content-addressed storage, LRU caching, PNG/APNG, QR, automatic sequences, and the shared chunk container. |
| [Audio and music direction](audio.md) | Fixed-point mixing, 32-voice synthesizer, music clocks, and babble schedules. |
| [Text and font atlases](text.md) | OpenType readers, MTSDF generation, layout, and distance-field sampling. |
| [Puck CLI](cli.md) | Repository commands, compilation, inspection, and verification tools. Run a command with `--help` for its options. |
| [World commands](../../src/Puck.World/README.md) | The running application's console and launch options. |
| [World schema](../../src/Puck.World.Schema/README.md) | Document fields, validation, and composition. |
| [World name registry](../world-name-registry.md) | Generated names and field ownership; regenerate through the owning CLI command. |
| [Puck DSL](dsl.md) | Language syntax, values, units, templates, and diagnostics. |
| [Compiler diagnostics](diagnostics.md) | Every `PUCKnnn` code: its cause, an example that triggers it and the fix, the page each message links to. |
| [World vocabulary](world-vocabulary.md) | Generated: every world authoring construct, its members, the document member it lowers to, and what the printer requires to print it back. |
| [Shader documents](shaders.md) | Shader manifests, pipeline resources, bindings, and compilation. |
| [Cartridge documents](../emulation/shared/cartridge-forge.md) | Native cartridge authoring, pointer editing, and target restrictions. |
| [Puck API reference](../api/index.md) | Generated members for the libraries selected by the DocFX configuration. |
| [Puck project map](../project-map.md) | Responsibilities and generated dependency layering. |
| [Citations and evidence sources](../citations.md) | Source material for mathematical and hardware claims. |

Reference pages define current contracts. Generated API output and registries
are updated from their sources; see [contributing](../contributing.md) for the
regeneration commands.
