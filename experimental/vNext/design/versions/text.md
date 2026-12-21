# Versions by processor tier

Text proposed for `spec/lang.md`. Nothing in it is built.

A `tiered module` is compiled for two ends: the low end, every processor
Puck runs on ([ISA 1](../../spec/abi.md#1-the-puck-abi)), and the upper end, which adds
[AVX-512 and its neighbours](README.md#three-questions-three-owners)
(ISA 2). The plan lists both images, and the stub maps the upper one only
on a processor that has those instructions. A module whose bodies travel
is never tiered itself (`E015`): the module that copies them in is.

`upper fn f` gives `f` its body at the upper end. It follows `fn f`
immediately, before any floating-point overload, and repeats its parameter
names, types and declared ranges, its result and bound, its `where` clause
and its effect or a narrower one (`T042`). It shares the function's
`export` and `positional` and writes neither.

```puck
/// Returns the squares a rook on `square` attacks over `occupied`.
export fn rook(square: u32 in 0..64, occupied: u64) -> u64 {
  return kindergarten(square = square, occupied = occupied)
}

// One `pext` indexes a table of every occupancy, which an upper-end L2 holds.
upper fn rook(square: u32 in 0..64, occupied: u64) -> u64 {
  return extracted(square = square, occupied = occupied)
}
```

- Without a version, a function has one body, and only the compiler's
  choices differ between the ends, such as `pdep` for `deposit`.
- Callers check against the one declaration. Constants and compile-time
  runs use the low body. A version is used wherever its function is
  copied into a tiered module's upper image.
- `every` and `example` after a function with a version run once for each
  body. `check` also tries the edges and 400 drawn cases of the parameters,
  which must be ones `every` accepts, and refuses a version that returns
  anything its function does not (`X011`), naming the case.
- In code a world's `tick`, `begin` or `migrate` reaches, the upper image
  uses a version, or an upper-end instruction for an operation, only once
  the [bits judge](../judges/bits/README.md) has proved it equal for
  every input. Until then that code is compiled as at the low end, and the
  build says so (`E016`, info). A simulation gives the same bits at both ends.
- `usual` times the low body at the low end and the version at the upper end.
- GPU code and shader overloads have no versions (`E015`).
