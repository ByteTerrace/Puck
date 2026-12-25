# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

[Set up puckc](spec/author.md#set-up) here. Use `puckc ask Gamepads` for a
module's exports or `puckc ask mul_wide` for a built-in. For a browsable index,
`puckc reference` writes `out/reference/index.md`, and `puckc link` does with `--reference <dir>`
in the run that makes the program.

The [compiler](src/puckc/README.md) builds the [standard modules](src/std/README.md)
and the runtime. The [selector](src/selector/selector.puck) chooses a [stub](src/stub/README.md).
The stub loads the [node](src/node/README.md), which runs worlds and hands
scenes to the [GPU](src/gpu/README.md).

A program outside of a world can reach [Azure](src/azure/README.md) and [AWS](src/aws/README.md)
by one [interface](spec/identity.md). [Three programs](examples/guide) show how.

Friends can [talk and write](src/voice/README.md) by a program of their own, also about worlds and in them.

## Build

Nothing has to be built: the [seed](bootstrap/seed/README.md) is the compiler. After a
change to the compiler, `puckc seed` makes it anew.

See [Tests](.claude/skills/puck-vnext/SKILL.md#tests) for what to run.
The [reference tables](spec/vectors/README.md) supply values from outside.

Keep `.gitattributes` in standalone exports. Line endings affect
[compiler keys](spec/plan.md#1-products-and-their-keys) and signed messages.
