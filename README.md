# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

[Set up puckc](spec/author.md#set-up) here. Use `puckc ask Gamepads` for a
module's exports or `puckc ask mul_wide` for a built-in. 
Use `puckc help <command>` or `puckc <command> --help` for options and defaults. [Choosing a command](src/puckc/README.md#choosing-a-command)
explains when to use `build`, `compose`, `link` and `page`.

The [compiler](src/puckc/README.md) builds the [standard modules](src/std/README.md)
and the runtime. The [launcher](src/launcher/launcher.puck) is what a player starts. It starts the
[host](src/host/README.md), which loads the [node](src/node/README.md). The node runs worlds and hands
scenes to the [GPU](src/gpu/README.md).

A program outside of a world can reach [Azure](src/azure/README.md) and [GitHub](src/github/README.md)
by an [interface](spec/identity.md). [Three programs](examples/guide) show how. It can work with repositories of
[Git](src/git/README.md) by itself.

Friends can [talk and write](src/voice/README.md) by a program of their own, also about worlds and in them.

## Build

Nothing has to be built: the [seed](bootstrap/seed/README.md) is the compiler. After a
change to the compiler, `puckc seed` makes it anew.

See [Tests](.claude/skills/puck-vnext/SKILL.md#tests) for what to run.
The [reference tables](spec/vectors/README.md) supply values from outside.

Keep `.gitattributes` in standalone exports. Line endings affect
[compiler keys](spec/plan.md#1-products-and-their-keys) and signed messages.
