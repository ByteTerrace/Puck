---
name: wasm-addons
description: >-
  Use when modifying wasm/ Rust crates (puck-stdlib, puck-addon-*), guest WASM
  ABI, fixed-point codegen (puck generate wasm-stdlib), or cargo wasm32 tests/builds. Not
  for C# host runtime (puck-world).
---

# WebAssembly addons (`wasm/`)

## Toolchain & commands

Requires Rust `1.96.0` (pinned in CI) with the `wasm32-unknown-unknown` target installed (`rustup target add wasm32-unknown-unknown`):

```text
# From repo root:
puck generate wasm-stdlib                           # regenerate abi_generated.rs, fixed_generated.rs, fixed_vectors.rs from C#
puck generate wasm-stdlib --check                   # CI drift check
puck export wasm                           # build variants in wasm/builds.json and print SHA-256 pins

# From wasm/ (find host triple via `rustc -vV`):
cargo test --target <host-triple>          # runs fixed_tests, 16,478 fixed_vectors, and channels! doctests
```

## Hazards & contracts that bite

- **Plain `cargo test` always fails:** `wasm/.cargo/config.toml` pins the default target to `wasm32-unknown-unknown` so `cargo build --release` emits `.wasm` directly. Never remove that default target—pass `--target <host-triple>` (e.g., `x86_64-pc-windows-msvc` or `x86_64-unknown-linux-gnu`) to `cargo test`.
- **Never hand-edit generated Rust files:** `abi_generated.rs`, `fixed_generated.rs`, and `fixed_vectors.rs` under `wasm/puck-stdlib/src/` are generated from live C# `AddonAbi` / wire enums / `FixedQ4816` via `puck generate wasm-stdlib`. Keep any command snippets in module docs fenced as `text` (not plain Rust) so doctests stay enabled for `channels!`.
- **No `#[no_mangle]` exports inside `puck-stdlib` (`rlib`):** Linkers drop unreferenced `rlib` symbols silently, causing load-time mount rejection. Expose plain functions from `puck_stdlib::abi` and declare one-line `#[no_mangle] pub extern "C" fn puck_*` shims in each `cdylib` addon crate.
- **Zero WASM imports & zero floats:** Built guest modules must have an empty `(import ...)` section (verify with `wasm-tools print <module>.wasm`) and must never use `f32`/`f64` across the ABI boundary. Hand-written `mul`/`div` in `fixed.rs` must match `FixedQ4816` round-to-nearest-ties-to-even bit-for-bit (`atan2` takes `(y, x)`).
- **Guest protocol traps:** Drain the entire host input batch before emitting outputs; declare channels with `puck_stdlib::channels!` (reordering changes wire ordinals; unknown names mount inert and answer `AttenuatedToEmpty`); channel acts are declarative per tick with no host-side memory and at most one act per channel per tick; correlate answers by emitted ordinal (not handle); writing inside `puck_init` is zeroed before tick 1; any out-of-domain cell stickily faults the addon.

Full walkthrough & ABI contract: [`wasm/README.md`](../../../wasm/README.md) and [deterministic WASM scripting](../../../docs/reference/scripting.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-world](../puck-world/SKILL.md) | C# `Puck.World.Addons` host, `WorldAddonRuntime`, grants, and fuel accounting. |
| [world-operator](../world-operator/SKILL.md) | Booting Worlds and verifying mounted addons live. |
| [tooling](../tooling/SKILL.md) | `DerivedBytes` caching and `puck assemble worlds`' prewarm. |
