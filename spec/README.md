# Puck vNext specifications

To build your first world, start with [Make a world](author.md).
For a quick introduction to the syntax, see [Puck in one page](syntax.md).
The [language reference](lang.md) defines what a program can express and
what the checker must prove.

## How the components work together

1. The **compiler** checks a module and translates it into Puck's
   intermediate representation (PIR). It produces code and descriptions
   of the module's inputs, outputs and state.
2. The **composer** combines modules into a **plan**. The plan identifies
   the code, assigns space for state and orders the work for each tick.
3. The **stub** launches the **node**. The node runs the worlds, supplies
   inputs and coordinates changes of plan. Each world owns its simulation
   state.
4. A **tick** advances the simulation. A **frame** displays a snapshot.
   A display can draw several frames between ticks. Replaying the same
   build, seed and tick inputs must reproduce the simulation state even
   if the display runs at a different speed.

## Find a contract

| Boundary | Contracts |
|---|---|
| Compiler and generated code | [PIR, effects and proofs](pir.md) · [Arithmetic and random draws](arithmetic.md) |
| Launch and loading | [ELF and PE](executables.md) · [Mapped images](image.md) · [ABI and host calls](abi.md) |
| Composer and node | [Plans, keys and migrations](plan.md) · [Budgets and pools](budget.md) |
| Simulation and display | [State layout, hashes and snapshots](layout.md) · [Input and replay](input.md) · [Frames](frame.md) |
| Browser host | [WebAssembly, workers and browser services](web.md) |
| Data interchange | [JSON](json.md) |
| Cloud services | [Credentials and storage](identity.md) |
| Distribution | [Signed releases and installation](release.md) · [HTTP channel](channel.md) |

## Conventions

Unless a format specifies otherwise, [binary records](../src/std/pens.puck)
use little-endian integers (least significant byte first) and two's
complement for signed values. Pack fields without implicit padding.
Padding and reserved bytes are zero.

- `D` is a 32-byte SHA-256 digest (FIPS 180-4), printed as 64 lowercase hex digits.
  A product's name is the digest of its exact bytes. Store the name separately from the product.
- `tag("x")` is ASCII `x` followed by one zero byte. A tag identifies the
  purpose of a hash so the same payload used for two purposes has distinct
  hash inputs.
- `str` is a `u16` byte count followed by UTF-8 without a terminator.
- Images, plans, layouts and frame programs start with seven ASCII bytes
  and a one-byte version.

For example, `str` encodes `cat` as `03 00 63 61 74` in hexadecimal.
The first two bytes encode the length 3. In contrast, `tag("cat")` is
`63 61 74 00`. The length of a string counts UTF-8 bytes, so a single
character can contribute more than one byte.

A **canonical encoding** has one byte sequence per value. Decoding and
re-encoding a canonical record reproduces the original bytes. This matters
when a digest identifies the record. PIR text is a working notation.

## Related resources

- [Build from the seed](../README.md#build)
- [Read the executable cases](../cases/README.md)
- [Interpret the reference data](vectors/README.md)
- [Write diagnostics and comments](words.md)
