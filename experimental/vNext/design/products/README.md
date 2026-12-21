# Fixed-point products and directions over several lanes

**This page ends when** `Flocks.divided` takes its root and quotients from doubles, and loops of `fixed64` products run in lanes or are found not to matter.

A sketch and a [probe](Program.cs), nothing built into the compiler. The kernels are held against the machine code that Puck makes today: same bits on some millions of drawn inputs each, among them ends of
the ranges, ties, and directions placed within 2^-50 to 2^-27 of a tie. A kernel without its check for ties fails there.

```text
dotnet run --project design/products -c Release        # from experimental/vNext; one second for each kernel
```

This PC (Zen 4, 7800X3D), least time of many short runs on a machine with other work, ns an item:

| Kernel | Lanes | Puck today | Kernel | |
|---|---|---|---|---|
| product, both raws within 32 bits, AVX2 `vpmuldq` | 4 | 0.45 | 0.18 | 2.5 times |
| product within 63 bits, AVX-512 `vpmullq` | 8 | 0.45 | 0.12 | 4 times |
| product, both raws within 51 bits, IFMA | 8 | 0.73 | 0.18 | 4 times |
| `Flocks.divided` by doubles, one direction at a time | 1 | 36 | 3.8 | 9.6 times |
| the same, AVX2 | 4 | 36 | 2.3 | 16 times |
| the same, AVX-512 | 8 | 36 | 1.9 | 19 times |

The calls do not depend on each other here, as in the loop over the moths. The Deck is not measured.

## What follows

1. **The largest thing in Night Shift's tick needs no lanes and no IFMA.** `divided` works out `x * 2^32 / d` with 128-bit squares, a 128-bit root and three wide divisions, for results of 17 bits. In
   doubles a lane is off by less than 2^-34. So the nearest integer is right unless the lane lies within 2^-32 of a tie, which is a chance of one in some hundred million directions, and
   then today's code gives the answer. That is exact on every machine, as `isqrt` is today, which also starts from `sqrtsd`. It holds for both instruction sets. Lanes add a factor of 1.6 to 2 to it.
2. **IFMA gives a product over eight lanes what it promised, 4 times.** Where the raw product fits 63 bits, `vpmullq` does the same without it.
3. **Zen 2 has lanes for some `fixed64` products**: where both raws are proved to fit 32 bits, so values within ±32,768, `vpmuldq` makes four exact ones.

## In PIR

A product needs no new operation, only vectors of `fixed64` that a pass makes, and the selector's choice by range, as `FixedFit` chooses for one:

```
loop %i bound 128 by 8 {
  %a = load fixed64x8, %x + 8i
  %b = load fixed64x8, %y + 8i
  %p = mul.proved fixed64x8 %a, %b    # the result fits, and the ranges of %a and %b choose:
  store %p, %to + 8i                  #   raw product within 63 bits  vpmullq, round, vpsraq                     ISA 2
}                                     #   both raws within 2^51        vpmadd52luq, vpmadd52huq, two corrections ISA 2
                                      #   both raws within 32 bits     vpmuldq, 4 lanes                          ISA 1
                                      #   else                         no lanes
```

A direction does need one, because simulation has no doubles. Its meaning is `divided`, which the interpreter runs, and the selector writes the doubles, the check and the call of the exact function for a tie:

```
%ux, %uy, %uz = direction %x, %y, %z   # i64 within ±2^46, the greatest of at least 2^45; each lane x * 2^16 / sqrt(x² + y² + z²), nearest
```

## Seen on the way

`u128(abs(x))` with `x` proved within 2^46 is still squared as a number of 128 bits: a `mulx`, a `sar` and two `imul` for a high half that is zero (`puckc ask Flocks.divided --code`, line 78). A range of the
converted value in PIR would take them out everywhere.
