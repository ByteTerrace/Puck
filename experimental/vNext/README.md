# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

From here, [set up puckc](spec/author.md#set-up). `puckc reference` writes
`out/index.md` by module and `out/types.md` by input or result.

The [compiler](bootstrap/Compiler/README.md) builds the [standard modules](src/std/README.md)
and the runtime. The [selector](src/selector/selector.puck) chooses a [stub](src/stub/README.md).
The stub loads the [node](src/node/README.md), which runs worlds and hands
scenes to the [GPU](src/gpu/README.md).

## Build and laws

From `experimental/vNext` with the pinned SDK, run

```text
dotnet build vNext.slnx -c Release
```

The solution build also runs [`puckc ahead`](bootstrap/Compiler/README.md#what-the-next-process-finds).
A project build skips it. If preparation fails, the first run builds what it needs.

See [Tests](../../.claude/skills/puck-vnext/SKILL.md#tests) for what to run.
The [reference tables](spec/vectors/README.md) supply arithmetic and format examples.

Keep `.gitattributes` in standalone exports. Line endings affect
[compiler keys](spec/plan.md#1-products-and-their-keys) and signed messages.
