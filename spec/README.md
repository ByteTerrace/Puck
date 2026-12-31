# vNext spec

[Make a world](author.md) · [Puck in one page](syntax.md) · [Language](lang.md) · [Build](../README.md#build)
· [Reference tables](vectors/README.md) · [Cases](../cases/README.md) · [Style standard](words.md)

| Boundary | Contracts |
|---|---|
| Compiler and generated code | [PIR, effects and proofs](pir.md) · [Arithmetic and random draws](arithmetic.md) · [Secrets and constant time](secrets.md) |
| Launch and loading | [ELF and PE](executables.md) · [Mapped images](image.md) · [ABI and host calls](abi.md) |
| A second processor | [ARM64 code and how it is tried](arm64.md) |
| A machine with no system | [UEFI: the application, its entry and what is there](uefi.md) |
| Composer and node | [Plans, keys and migrations](plan.md) · [Budgets and pools](budget.md) |
| Simulation and display | [State layout, hashes and snapshots](layout.md) · [Input and replay](input.md) · [Frames](frame.md) |
| A person or an agent and worlds that run | [Console](console.md) |
| A page of the web | [What it has and gives a program](web.md) |
| A program and its system | [Files, arguments and output](system.md) |
| Text that others read and write | [JSON](json.md) |
| Friends who talk | [Circles, hosts, sound and voices in a world](voice.md) · [Parts of a window that trade places](presenter.md) |
| Services of a cloud | [Credentials and storage](identity.md) |
| Distribution | [Signed releases and installation](release.md) · [HTTP channel](channel.md) |

## Conventions

[Binary records](../src/std/pens.puck) use little-endian integers and
two's complement for signed values unless specified. Pack fields without
implicit padding. Padding and reserved bytes are zero.

- `D` is a 32-byte SHA-256 digest (FIPS 180-4), printed as 64 lowercase hex digits.
  A product's name hashes its exact bytes and stays outside the product.
- `tag("x")` is ASCII `x` followed by one zero byte. Tags separate hash domains.
- `str` is a `u16` byte count followed by UTF-8 without a terminator.
- Images, plans, code tables, layouts and frame programs start with seven ASCII bytes
  and a one-byte version.

A canonical encoding has one byte sequence per value. Re-encoding a decoded
record reproduces those bytes. PIR text is a working notation.
