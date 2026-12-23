# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

[Set up puckc](spec/author.md#set-up) here. Use `puckc ask Gamepads` for a
module's exports or `puckc ask mul_wide` for a built-in. For a browsable index,
`puckc reference` writes `out/index.md` and `out/types.md`.

The [compiler](bootstrap/Compiler/README.md) builds the [standard modules](src/std/README.md)
and the runtime. The [selector](src/selector/selector.puck) chooses a [stub](src/stub/README.md).
The stub loads the [node](src/node/README.md), which runs worlds and hands
scenes to the [GPU](src/gpu/README.md).

## Build and laws

From `experimental/vNext` with the pinned SDK, run

```text
dotnet build vNext.slnx -c Release
```

The solution also [prepares the first run](bootstrap/Compiler/README.md#what-the-next-process-finds).

See [Tests](../../.claude/skills/puck-vnext/SKILL.md#tests) for what to run.
The [reference tables](spec/vectors/README.md) supply arithmetic and format examples.

Keep `.gitattributes` in standalone exports. Line endings affect
[compiler keys](spec/plan.md#1-products-and-their-keys) and signed messages.
