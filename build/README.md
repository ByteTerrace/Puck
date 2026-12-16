# Generated assets

Keep authoritative sources in Git. Shader bytecode (`.spv`, `.dxil`) and its
`.hash` sidecars are ignored local outputs. `Shaders.targets` runs each shader
project's build through the build-only `Puck.Shaders.Generator`, which compiles
with `ShaderCompiler`, the compiler the runtime runs, so the options are
`ShaderCompiler.StepsOf`'s alone. CI packages the bytecode, so players do not
need a compiler.

Every output compiles into one content-addressed cache, by default `shaders`
under the per-user Puck directory, or the directory
`-p:PuckShaderCacheDirectory=<dir>` names. An output's key hashes its stage
source's include closure, its options and its `dxc`, not where the checkout
lies. A valid entry with matching inputs can be published in another checkout
without a compiler run, and an edited include invalidates only the outputs
that reach it. Entries are checked against their key and bytecode digest before
reuse; damaged entries compile again. Missing outputs compile concurrently on cores MSBuild grants
through its own core budget, the longest first. Each project takes one initial
grant and returns unused cores; it makes no blocking follow-up engine request. The
[shader reference](../docs/reference/shaders.md#freshness) owns the details.

Kernel projects build their declaration generator before compiling shaders.
The generator reconciles on every build and leaves equal files untouched.
CI runs `puck generate shaders --check` from the installed candidate CLI in the
verification and formatting workflows, on a checkout no build has touched, so
the check also refuses a generated file whose committed copy differs from the
model's. The artifact producer does not run it: a drift reports there and holds
no deploy.
Packing with `--no-build` compiles nothing: it checks each output against the
sidecar its current closure and options would publish, refuses a missing or
stale one, and collects the rest.

The engine's build compiles no world. A world is an asset package
(`worlds/<id>/`) that `Puck.World --world <folder>` boots from its sources, and
a release publish assembles it beside the published engine with
`puck assemble worlds <package> --output <publish>`, which lays the packages the
world reads into `<publish>/worlds/` (their documents, compiled worlds and
shader package store, every other file copied) and prewarms the products they
reference into `<publish>/derived/` ([engine overview](../docs/overview.md)).
No build step writes a world document into `src/` or `worlds/`, so there is
nothing to ignore there: an untracked `*.world.json` in either tree is an error
that `WorldDocumentOutputLawTests` names.

Publish from a normal build: the resulting engine includes precompiled shaders.
A `--no-build` publish or test requires prior generation.
