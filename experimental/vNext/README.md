# Puck vNext

[Make a world](spec/author.md) · [Language reference](spec/lang.md) · [Engine contracts](spec/README.md)

Use `puckc ask <name>` for one declaration. Run `puckc reference` and open
`out/index.md` to browse by module or `out/types.md` to search by input or result.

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

`puckc check <path>` checks sources and their examples. `puckc states` plays every
world and names those that end in another state than [states.txt](spec/states.txt) says.
The older tests in
C# (`bootstrap/Laws`) are being replaced and are run by name only:
`dotnet run --project bootstrap/Laws -c Release --no-build -- front/cases`.
See the [reference tables](spec/vectors/README.md) for format and arithmetic checks.

Keep `.gitattributes` in standalone exports. Line endings affect
[compiler keys](spec/plan.md#1-products-and-their-keys) and signed messages.
