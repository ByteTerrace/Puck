# Bit-level equivalence verifier (`design/judges/bits`)

**This page ends when** an independent SMT-LIB solver verifies the `Views` loop induction conditions and the remaining model gaps below (rip-relative constant tables, PIR-against-PIR equivalence, AVX-512/GFNI/128-bit decoding, variable division, and two-unknown products) are either built or closed.

## Open

1. **Independent SMT-LIB check for `Views` induction.** `Loops.cs` verifies the base case `(a)`, inductive step `(b)`, and exit condition `(c)` for `Views.copy` and `Views.equal` over decision diagrams, leaving the induction joining them on paper (`induction` in [`marks-views.txt`](marks-views.txt)). Translating the ~30 instruction forms used by `Views` and conditions `(a)`–`(c)` into SMT-LIB bit-vectors and arrays (separate from `Machine.cs` and `Symbolic.cs`) and checking them in Bitwuzla or Z3 over 64-bit lengths would retire that assumption.
2. **Model gaps blocking `versions` and remaining `std` scalar functions.**
   - PIR-against-PIR equivalence (`Meaning.cs` on both sides) for `upper fn`.
   - Rip-relative constant table reads indexed by input bits.
   - EVEX/AVX-512 (`zmm0`–`zmm31`, `vpternlogq`/`d`, vector shifts and permutes).
   - GFNI (`gf2p8affineqb`, `vpshufb`, `vpermb`), `pclmulqdq`/`vpclmulqdq`, and 128-bit results.
   - Variable division and two-unknown products (currently reported as unknown, never guessed).
   - In [`bootstrap/Compiler/Lower/Deposits.cs`](../../../bootstrap/Compiler/Lower/Deposits.cs), the 64-iteration loop counter is dead because the empty-mask exit always fires first; it could use `ends` and drop the counter.

## Deposit and extract at both ends

`bits deposits` ([`Kernels.cs`](Kernels.cs)) verifies 32- and 64-bit `deposit` and `extract` at both the baseline target (`Lower/Deposits.cs` loop) and the upper target (`pdep`/`pext`) against `Bits.deposited`, `Bits.extracted`, and frozen PIR, plus the 256-iteration `search` caller. [`Machine.cs`](Machine.cs) executes `PDEP` and `PEXT` from the SDM counter definition; [`Meaning.cs`](Meaning.cs) walks down the mask independently so a shared error cannot pass both.

BDD variable order determines feasibility: deposit puts mask bits before source bits (mask-first), extract interleaves each mask bit above its corresponding source bit, and comparisons check bit by bit to report a minimal counterexample. Each verification covers only the linked bytes tested; other callers, register assignments, or layouts require their own run.

## Running it

Build `vNext.slnx` in Release first, set `VNEXT` to `experimental/vNext`, and build `bits.csproj` into its own `-o` directory. `cpu/cpu.csproj` needs no vNext build. Full CLI flags are documented at the top of [`Program.cs`](Program.cs) and [`../reach/Program.cs`](../reach/Program.cs).

- `bits` — checks the 364 steps in `Studs.cs` (`drop`/`nothing` self-test flags; `list` writes `instructions.txt`).
- `bits deposits [plants] [caller] [most=N]` — checks `deposit`/`extract` kernels at both targets and `search`.
- `bits leaves [std [plants] [<substr>]]` — checks linked bytes against frozen PIR (`Lowering.Believed`).
- `bits marks [check [plant=bytes|relied|model|pir]]` — writes or validates [`marks.txt`](marks.txt) and [`marks-views.txt`](marks-views.txt).
- `bits views [N | plants N | every ...]` — checks `Views.equal` and `Views.copy` with memory, stack, and callee-saved register rules.
- `dotnet run --project design/judges/bits/cpu -c Release -- design/judges/bits/cpu/{instructions,views,refused}.txt` — tests decoded instructions against the host CPU over 4,000 random states each.
- [`check.sh`](check.sh) — Git Bash wrapper running tests, `cpu`, deposits, views, and fault-injection checks.

## Trust boundaries

Every mark in `marks.txt` and `marks-views.txt` lists its trust assumptions (`Marks.cs` `Trusted` and `Views`). Additional tool limits not enforced in `Marks.cs`:

- `Studs.cs` checks only return values, not callee-saved registers, `rsp`, or `DF`.
- `imul` of two unknown integers abstracts to 128 bits constrained only by factor ranges; constant division `d` uses the algebraic decomposition `q * d + r`.
- The x86 model is validated by host-CPU tests rather than formal proof, and assumes BMI1, BMI2, LZCNT, and POPCNT.
- `Views` assumes lengths below `2^32`, `from` and `a` sharing bits above bit 12, and `b` far from `a`.
- `DF`, `MXCSR`, floats, and upper `ymm` halves across foreign gates are not modeled; code touching them is refused.
