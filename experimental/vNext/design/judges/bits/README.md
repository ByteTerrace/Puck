# A judge for built-in steps, over bits

It proves that the machine code of a small step gives what it must for every input of 64 bits. It is not part of the
build, and no landing waits for it. Measured at da46237d5b on an i7-1255U.

## How it works

1. `Studs.cs` lists 364 steps. Each has its source in Puck and, beside it, what it must give, in whole numbers of any
   size (`Whole.cs`), by [arithmetic](../../../spec/arithmetic.md).
2. The compiler makes machine code for each step as a function of its own.
3. `Machine.cs` decodes the bytes and follows every way to a return. Each bit of each register and flag is a decision
   diagram (`Bdd.cs`) over the bits of the input.
4. The ways found must together cover every input that is given, or the step is refused: a lost way would leave its
   inputs unjudged. For each way the answer must equal the sentence wherever that way is taken. If it does not, the
   diagram names an input. A narrow answer must also fill its register, by sign or by zeros.

335 steps are right for all inputs, in 92 s with 5,000 inputs for each step run on the processor too. The other 29 need
more than 5 million nodes. They are divisions by a constant.

## Running it

Build vNext, set `VNEXT` to the folder `experimental/vNext` and build `bits.csproj` into a folder of its own.

- `bits` proves the whole list, `bits fixed64_mul` the steps with that in their name.
- `bits plants <part of a name>` also plants each constant and count one off and each condition for every other.
- `bits list` writes the instructions met to `instructions.txt`.
- `bits drop` loses the first way of each step that branches, and `bits nothing` lets what is known of a product
  contradict every input. Each must leave no step called right.
- `bits deposits [plants] [caller] [most=N]` judges deposit and extract at both ends and a caller (see below); `deposits sizes`
  gives each reading's nodes, `deposits list kernel` and `deposits pir` the bytes and the frozen PIR.
- `bits leaves` judges the pilot and its plants against frozen PIR; `bits leaves std [plants] [part of a name]` every
  scalar std function (see Leaves below).
- `bits marks` writes the marks of what it proves; `bits marks check [plant=bytes|relied|model|pir] [dir=...]` drops
  each mark whose binding changed (see Marks below).

`cpu/` compares the model of those instructions with the processor it runs on, and needs no vNext built:

    dotnet run --project design/judges/bits/cpu -c Release -- design/judges/bits/cpu/instructions.txt

`cpu/refused.txt` holds encodings that the model must refuse or match, such as a prefix `66` before `mov`.

## What it takes on trust

- **A product.** `imul` of two unknown numbers gives 128 free bits. All that is said of them is the range that the
  factors allow. So a proof holds for more numbers than are products, and right code can be called wrong: 12 plants in
  `x * x` are called wrong although no input was found that shows it.
- **A division by a constant d.** The input is written as q * d + r, with r below d. A product of the input with a large
  constant m is then taken as q * (d * m) + r * m. That is algebra and not read from the code.
- **The sentences.** One reader of the spec wrote them all. An error of reading passes if the emitter has it too.
- **The tool.** The diagrams, the decoder and the exact numbers have no proof. The plants and the processor hold them.
  The exact numbers are run against those of .NET on 100,000 pairs before each proof, and add by a borrow where the
  model of the processor adds by a carry, so that one mistake cannot be in both.
- **The 5,000 inputs for each step** are run against the same sentence as the proof. They hold the diagrams and the model
  of the processor, not the sentence.

## Where it is weak

- **It proves these bytes and no others.** A step copied into a caller has other registers, operands in memory or as
  constants, and may be joined with the branch after it. The emitter has more forms than the 364 here, and nothing
  counts which of its forms the list reaches. This is the largest gap.
- **It looks only at the answer.** Registers that a callee must keep, the stack pointer and the direction flag are not
  checked. Code that spoils `rbx` would be called right. The stack itself, `rsp` and the control word of the vector unit
  (rounding, flush to zero) are not modelled, and code that reads them is refused.
- **The processor is taken to have BMI1, BMI2, LZCNT and POPCNT**, as the emitter assumes. On one without them the
  same bytes mean something else, or nothing.
- **No memory, no calls, no vectors, no floats, no 128 bits.** Such code is refused and never called right. So sqrt and
  division by a variable are not reached. Loops are followed turn by turn up to 4,000 instructions.
- **Inputs are taken as the ABI promises them:** narrow numbers extended, no least number in a `fixed64`, ranges kept.
  Code that is given something else is not covered.
- **The model is tested and not proved.** 337 encodings ran from 4,000 states each. A prefix that the model does not
  model is refused, and VEX instructions are taken only with the prefix that names them. Flags that the manual leaves
  undefined are not compared; reading one is refused. Jumps are not run: their conditions are compared as `setcc`, and
  where they land rests on the decoder.
- **Whether a step is decided depends on the order of the bits.** The order is fixed: the low six bits of the second
  argument, then bits of equal weight beside each other. It was changed once to fit shifts by a variable count. A
  comparison of a number with its own shifted self does not fit it, and some right code may never be decided.
- **Plants are of one kind.** A wrong register or a missing instruction was not planted. 260 plants change no answer by
  the tool; 200,000 inputs for each agree, which is no proof.
- **Divisions and rotations have 26 plants** and the other steps 3,158.
- **An input that shows a wrong product** is looked for only with a second factor that is a power of two or one of a few
  other numbers. `NOT SHOWN` can mean that the search was too narrow.

## Checks of the judge itself

- Three mistakes were planted in the model: the carry of a left shift, the condition "less", and zero for the upper half.
  The comparison with the processor caught each (16, 9 and 34 instructions differ).
- Two mistakes were planted in the exact numbers: a borrow, and a number one bit too narrow. The run against .NET
  caught each before any proof began.
- `bits drop` refuses all 22 steps that branch on their input; `bits nothing` calls no step right.
- None of the 3,184 planted mistakes was called right and then shown wrong by the processor.
- **A step never changes the state it is given.** Each step works on a copy, and the walker checks after each step, by
  a hash of every register, flag and byte, that the state it passed in is as it was. No array of bits is written in
  place, so a copy may share them. Two plants trip the check: `INPLACE=1` (no copy) and `OLDZERO=1` (`vzeroupper`
  writing into the arrays it finds, as it did before). With the rule in place the old and new judge give the same
  answers on the 364 steps and on the views to 70.

## Views with memory: the pilot

`bits views [N]` judges `Views.equal` and `Views.copy` as std compiles them. It calls them as a caller would and follows
their calls into `long_equal`, `differ` and `long_copy`. Each byte of both views, and each register that the caller
leaves, is a variable. Equal is run at every pair of lengths up to N. Copy is run at each length up to N, with one
byte more on either side. On entry rsp is 8 mod 16, as a `call` leaves it.

- **Memory.** Each access must lie wholly within one region that its own pointer (base, or an unscaled index) lies in
  or at the end of. The regions are the views and the stack from rsp, as it stands, up to the return address. Nothing
  below rsp may be touched, since Puck has no red zone. Equal may read `a` and `b`. Copy may read only `from` and write
  only `to`, so a read past `from` that lands in `to` is outside. Each address must be known; one that depends on a
  variable is refused.
- **Every input.** The ways found must together cover every input, or a way was lost; `bits views N drop` fails
  equal. Copy at one length never branches on a byte, so drop has nothing to lose there.
- **Registers kept.** `rbx`, `rbp` and `r12` to `r15` must hold what the caller left, and `rsp` must stand where it
  stood.
- **equal** must give 1 exactly when both lengths agree and every byte is the same, and 0 otherwise.
- **copy** is run at every place of `to` from the place of `from` down to one past its end, and once above it. Each of
  the first min(length) bytes of `to` must end as `from` held it on entry, and every other byte must stay as it was.

To 70 this takes about a minute: 0 wrong. The 151 instructions used, with memory, the stack and ymm registers, run on
the processor too (`cpu/views.txt`). The processor runs an instruction that uses rsp with rsp pointing into the memory
given.

`bits views plants N` plants each constant, displacement and condition met, and judges each plant to length N.
Copy is tried at 14 places there, not at all of them. Many plants change no answer: the views copy and compare by chunks
that overlap, so a size boundary moved by one gives the same bytes, and signed and unsigned conditions agree for a
length below 2^32.

At 140, 603 plants: 475 called wrong, 25 refused, 103 called right. A sample of 15 of the 103 was judged for every
length (`bits views every plant=...`):
- 13 are right for every length, so each is equivalent.
- `count at 582 less by 1` is wrong. It steps equal's loop by 32 bytes in place of 64, so bytes 96 on go unread past
  the second turn. equal(160, 160) is right and equal(161, 161) wrong, so a judge to 140 cannot see it.
- `displacement at 883 more by 1` is refused: (b) turns again with no turn left. It makes copy turn n / 64 times in place
  of (n - 1) / 64, one more when n is a multiple of 64, and that turn writes the same bytes again. Run at 128 and 192 it
  is right. The invariant names the number of turns, so it cannot judge a loop that makes another.

What it does not do:
- **Lengths above N are not judged here,** but by `bits views every` below. A wrong offset in the body of the 64-byte
  loop shows only from its second turn, at length 129; up to 128 the last chunks write over it.
- One plant in the model, CF of vptest, cannot show, since the code tests a register only with itself.
- `bits views map` prints where each function lies in the code, for reading a plant's place.

Plants before the body, `front=rsp` (`test rsp, 8; jz body; xor eax, eax; ret`), `front=spill` (a store and load at
`[rsp - 8]`) and `front=past` (32 bytes read just past `from`), are each caught to 20. `dir=` judges std from another
folder. A copy of std where equal says yes when `b` is two longer than `a` is caught at equal(0, 2).

## Views for every length

`bits views every` proves `Views.equal` and `Views.copy` for every pair of lengths below 2^32 and, for copy, every
place of `to` that it allows. The lengths, the low 12 bits of where `from`, `a` and `b` lie (so every alignment and
every place within a page), the place of `to`, the bytes of memory and the number of turns k are variables. Memory,
the stack and rsp follow the rules of the pilot above, and at each run the ways found must cover every input.

- **Up to 64 bytes** no loop is met. Each such length is run with the other length and the place of `to` left free.
- **Past 64** the loop is cut at its head. The tool checks three things there.
  - (a) The way in gives the invariant after 0 turns.
  - (b) The invariant after k turns and one more turn give it after k + 1.
  - (c) The invariant at the last turn and the way out give the sentence: every byte for copy, and the answer for equal.

  Only the induction that joins them is not checked. In (c) the length is 64 (k + 1) + j, for each j from 1 to 64.
- **The sentence frees no byte.** It is checked at the way out on every byte; past the stretch that was written, this
  is done with an address that is free.

The invariants, as `Loops.cs` states them in `Rule` and `Moves`:

- **copy, after k turns of 64 bytes**, with k below (n - 1) / 64: the first 64 k bytes of `to` hold what `from` held on
  entry, every other byte is as it was on entry, `rsi` holds k, `rdx` holds from + 64 k and `r9` holds to + 64 k.
- **equal, after k turns**, with k below (n - 1) / 64: the first 64 k bytes of `b` are those of `a`, memory is as it
  was, and `r12` holds k.

In both, the tool finds for itself which other registers, vector registers and stack bytes keep their value. One that
does not keep it over two turns is unknown at the head, and reading it is refused. (b) then checks every one that is
kept.

Planted wrong invariants:

| Plant | Copy | Equal |
|---|---|---|
| too strong (64 k + 1 bytes) | refused by (a) | refused by (a) |
| too weak (no bytes) | refused by (c) | refused by (c) |

Both too-weak plants first passed, and each showed a hole in the judge that is now mended. Copy's way out excused the
bytes that the invariant leaves free. Equal's 1 was held only to the bytes after the turns, trusting the invariant for
those before; it is now held to all bytes, those before shown by their form with a place that is free.

Plants in the code, each caught:

| Plant | Caught as |
|---|---|
| `drop` | equal: the ways do not cover every input; copy: the ways of a turn do not cover every input |
| `front=rsp equal` | equal says 0 where every byte agrees |
| `front=spill equal` | a write below rsp |
| `front=past copy` | a read outside the region of its pointer |
| `dir=` std where equal says yes when `b` is two longer | equal says 1 where a byte differs, at length 0 |
| `front=loop-store copy`: `mov [to - 1], al` only where both lengths pass 64 and differ | (a), the way in: touches memory outside |
| `front=loop-read copy`: 32 bytes read at `from + lf`, there too | (a), the way in: touches memory outside |

A way that touches memory outside what it was given fails at once, wherever it can be taken: at each length, on the
way in, over one and two turns, and from the head. Nothing is checked under the condition that it does not. Before
this, (a) checked the way in only where it stayed inside, and (b) and (c) began from a head that had forgotten it, so
the two loop plants passed; with `NOBADCHECK=1` the read plant still passes. A jump back counts as a loop only where
its way has already run the place it goes to, so a plant placed behind a body is no loop.

Both take 9 minutes in all, on one thread each.

Limits seen so far: the number of turns is written into the invariant as (n - 1) / 64, so a loop that turns another
number of times is refused even where its answer is right.

What it takes on trust, beyond the rest of this page:
- Above their low 12 bits, `from` and `a` lie at one place and `b` far from `a`. Code that tests a higher address bit,
  or equal given overlapping `a` and `b`, is not covered.
- Lengths are below 2^32.
- **Not modelled:** the direction flag, MXCSR, and the upper halves of ymm at a return to foreign code. No instruction
  that reads or writes DF or MXCSR, and no float, is modelled, so code using one is refused; the ABI makes both fixed on
  every call. Under Puck's ABI every xmm and ymm register is the caller's to lose. Under Win64, xmm6 to xmm15 are kept
  only at the gates from foreign code, which this judge does not reach.
- In (b) the head is given any memory for which the invariant holds, not tied to what the registers read on the way
  in. That covers more than can happen, so it can refuse right code but not pass wrong code.
- Only the induction itself is on paper.

A plant in the code is given as `patch=AT:HEX`. Copy's loop compare, narrowed to 8 bits (`patch=946:403AF1`), is
wrong only past 256 turns, which no law reaches. The model does not know that encoding yet, so it is refused, not
judged.

## Leaves: the bytes against their PIR

`bits leaves` checks a function's final linked bytes against what its PIR means, with PIR frozen before the optimizer,
the inliner and the folding of calls (`Lowering.Believed`). [`Meaning.cs`](Meaning.cs) gives that meaning over decision
diagrams, written apart from the compiler's interpreter; [`Leaves.cs`](Leaves.cs) runs the bytes on the model.

- **Every claim of the PIR is a duty.** A `prove`, an exact `add sub mul shl neg abs`, a shift count below the width, a
  nonzero divisor, clamp limits in order and `ends` on a loop must hold on every input the declared ranges allow and the
  guards let through. One that fails refuses the function and names an input: a false fact is never assumed.
- **The bytes.** The ways through them must cover every input. On each, each result must equal the PIR's, filled to
  the register as the ABI says; `rbx`, `rbp` and `r12` to `r15` must hold what the caller left; `rsp` must stand where
  it stood; nothing but the stack below the return address may be touched. A miss names an input.
- **Unknown, never a guess.** An instruction or PIR form not modelled, a loop of more than 64 turns, or more than
  4 million nodes gives unknown, with the reason.
- **Calls** in the PIR run the callee's frozen PIR, found from the module of its caller. A function for several types
  has no bytes of its own: each scalar version is judged as a caller gets it, copied into a wrapper of its own.

`bits leaves` judges a wrapping add and a guarded shift (`Pilot.Source`) and three plants:

| Plant | Said |
|---|---|
| the shift's conditional jump made no-ops | wrong: (x = 1, n = 2^63 + 63) |
| `xor ebx, ebx` before the add | wrong: r3 is not kept |
| the PIR says the count is at most 31 where the guard allows 63, and the bytes are made from that PIR | refused: `prove %n in 0..=31` fails at n = 32 |
| the judge loses a way (`Machine.DropOne`) | refused: the ways do not cover every input |

`bits leaves std [plants]` judges every exported std function whose parameters and results are integers or bools of
at most 64 bits. At `aa001115a1` on a Ryzen 7 7800X3D: 78 (22 functions and 56 versions of functions for several
types), in 7.4 s. 20 proved, 0 wrong, 0 refused, 58 unknown:

| Unknown because | Functions |
|---|---|
| a division by an unknown (`Wholes`) | 32 |
| a table lookup: the model reads no rip-relative table | 10 |
| a product of two unknowns | 6 |
| more than 4 million nodes (`gcd` of 16 bits and more) | 3 |
| `clmul` (`mul.wide`) | 2 |
| a loop of up to 776 or 4095 turns | 2 |
| a division by 3, an address taken, a vector built | 3 |

With `plants` each of the 20 proved is judged again with rbx clobbered and with its first branch lost: 28 caught,
0 missed; 12 have no branch.

## Marks

`bits marks` judges the pilot and the scalar std functions and writes a mark for each proved one to
[`marks.txt`](marks.txt). `bits views every`, when it proves both with nothing planted, writes
[`marks-views.txt`](marks-views.txt). A mark is the SHA-256 of these fields, and lists them:

| Field | What it binds |
|---|---|
| `bytes` | SHA-256 of the function's final bytes |
| `entry` | where it lies in the module's code, and that code's length |
| `relocations`, `constants` | each fixup in it, and the digest of each table one reaches |
| `callees` | each call's place, the function placed there and the SHA-256 of its bytes |
| `pir` | the frozen PIR of the function and every function it calls |
| `relied` | its [record in the build key](../../../spec/plan.md#what-a-function-relies-on): callee sentences and bodies |
| `abi` | the convention, signature hash and declared ranges of its parameters |
| `features` | the processor the model is taken to be |
| `compiler`, `checker`, `model` | the compiler's identity, and SHA-256 of the judge's and the model's sources |
| `trusts` | what it takes on trust, by name |

`bits marks check` rebuilds, binds each marked function again and drops every mark whose fields differ, naming the
first. `plant=bytes`, `relied`, `model` or `pir` changes that field first: each drops every mark. An edit of `Bits.above`
in a copy of std (`dir=`) drops its mark alone.

No mark is unconditional. Every one trusts the model of the processor, the tool (diagrams, decoder, exact numbers,
meaning of PIR), lowering from source to frozen PIR, callers keeping the ABI, the processor's features, and code and
stack staying as loaded. A views mark also takes on trust the limits of the proof for every length: lengths below
2^32; `from` and `a` at one place above their low 12 bits and `b` far from `a`; `copy`'s `to` at or below `from` or
apart, within a signed 40-bit displacement; and the induction joining (a), (b) and (c), which is on paper. Its bytes
are those `Views.cs` links into a caller; the image's own copy and every inlined copy stay unmarked. Any change of the
compiler drops every mark until the judge runs again.

## Deposit and extract at both ends

`bits deposits [plants] [caller]` ([`Kernels.cs`](Kernels.cs)) judges `deposit` and `extract` as the compiler links them
at each end: the low end's loop over the mask's set bits ([Deposits](../../../bootstrap/Compiler/Lower/Deposits.cs)) and the
upper end's `pdep` and `pext`, each compiled as the image compiles it (the low end's text is checked to be the image's). Each
kernel, at 64 and 32 bits, is judged against one frozen fallback PIR, std's plain loops `Bits.deposited` and
`Bits.extracted` (a 32-bit kernel against them with the upper halves zero), and against its own frozen PIR, whose
`bits.deposit` `Meaning.cs` reads from the spec. Both proved means that reading equals std's loop. Every kernel also runs on
this processor against .NET's `pdep` and `pext` at the edges, each against each, and on 1,000,000 drawn pairs.

- **The model** ([`Machine.cs`](Machine.cs)) runs PDEP and PEXT (VEX F2/F3 0F38 F5, r32 and r64) as the SDM writes them:
  a binary counter k of the mask's set bits so far, `TEMP[k]` chosen by k's bits, lowest first. **The meaning**
  ([`Meaning.cs`](Meaning.cs)) walks down the mask carrying how many of its bits are set, so that one mistake cannot be in
  both. Each is compared with the processor (the instructions met, 4,000 states each).
- **The order of the variables** decides whether a proof fits. A deposit takes the mask's bits first, lowest first, then the
  source's: about 46,000 nodes for 64-bit PDEP. An extract takes each mask bit just above the source bit beside it: with the
  mask all first, the flag the low end's `or` sets ("any bit of the result so far") must remember which places were chosen,
  and passes 40 million nodes. PDEP in the extract's order is exponential, so a planted swap is judged mask first.
- **A result is compared bit by bit** and the first bit that differs names the witness: the union of every bit's difference
  between PDEP and PEXT passes 40 million nodes, where bit 0 alone is a few hundred.

`plants` swaps `pdep` and `pext` in each upper kernel, and plants each constant, displacement and condition of the low end's
deposit and extract loops one off or the other way. A wrong result must be shown by the witness on the processor; a plant
called right must not differ on the processor in 1,000,000 draws. Planted loops stop at 5,000 steps a way.

`caller` judges `search`, which tries 256 placements of a counter under a mask and inlines one deposit each turn, at both
ends against its frozen PIR (256 turns, carrying an exit flag), for every 64-bit mask.

At `f455f97c36` on a Ryzen 7 7800X3D, `bits deposits plants caller most=40000000` passes in 148 s:

| Judged | Low end | Upper end |
|---|---|---|
| `deposit64` against `Bits.deposited` | 91 bytes, proved, 3.0 s, 12.9 M nodes | 9 bytes, proved, 1.8 s, 9.2 M nodes |
| `extract64` against `Bits.extracted` | 89 bytes, proved, 0.2 s, 0.8 M | 9 bytes, proved, 0.1 s, 0.8 M |
| `deposit32`, `extract32` against the same | proved, at most 0.1 s and 0.8 M | proved, at most 0.1 s and 0.6 M |
| each against its own PIR | proved, at most 0.4 s and 4.0 M | proved, at most 0.1 s and 1.7 M |
| `search` against its PIR | 151 bytes, proved, 45 s, 3.0 M | 79 bytes, proved, 15 s, 6.4 M |

- The diagrams of a 64-bit deposit and extract have 45,825 and 2,145 nodes; the meaning and the model reach the same ones.
- The 48 instructions met, PDEP and PEXT among them, match this processor at 4,000 states each.
- Plants: each swap of `pdep` and `pext` is called wrong at (x = 2, mask = 2); `search` with `pext` for its `pdep` at
  mask = 191, and the low end's `search` with its loop stepping the source's place by 2 at mask = 2^64 - 1, each shown on the
  processor. Of 80 plants in the low end's loops, 54 are called wrong (50 wrong results, each shown on the processor, and 4
  reads outside the stack), 4 are unknown (reads of stack that nothing set), and 22 change no answer: each changes the loop's
  count of 64 turns (`mov ecx, 64`, `sub ecx, 1`, `jne`), which the exit on an empty mask always reaches first. None of the
  22 differs on the processor in 1,000,000 draws. The count is dead: the loop could carry `ends` and lose it.
- `SWAPPDEP=1` reads PDEP as PEXT in the model: the processor comparison finds both encodings differ, and the upper end is
  called wrong. `MEANING_SHIFTED=1` takes each deposited bit one place too high in the meaning: every kernel is called
  wrong against its own PIR at (x = 1, mask = 1), and still right against `Bits.deposited`, which does not use it.

What a proof here takes on trust, beyond what every mark does: the frozen PIR of `Bits.deposited`, `Bits.extracted` and
`search` says what their source means (lowering); `Linker.Compile` with the image's passes, which is how the upper end is
compiled until an image is made for it; the processor's PDEP and PEXT matching the SDM where the comparison did not draw
(4,000 states and 1,000,000 pairs each are no proof); and a loader that maps these bytes. A proof covers these bytes: an
inlined copy in another caller, other registers or another layout needs its own run.

## State and what is open

At `b9666b2127` the judge proves `Views.equal` and `Views.copy` right for every pair of lengths below 2^32. No access
outside the memory a function is given is masked anywhere: a way that can take one fails at once. The last full
run on these bytes, before the loop-entry mend, passed everything. After the mend the laws, the cpu lists, the views to
70 and the five plants to 12 passed. The proofs for every length, the two loop plants and the strong and weak
invariants were run elsewhere.

[`check.sh`](check.sh) runs every check, from `experimental/vNext` in Git Bash, and prints `all bad=0` when each passes.
It includes the laws `played/run` and `gpu/values`, which open a window or need a GPU. The every-length runs alone:

```text
export VNEXT=$(cygpath -m "$PWD"); dotnet build design/judges/bits/bits.csproj -c Release -o out/bits-h
dotnet out/bits-h/bits.dll views every                                     # both: right for every length
dotnet out/bits-h/bits.dll views every copy front=loop-store               # (a), the way in: touches memory outside
dotnet out/bits-h/bits.dll views every copy front=loop-read                # the same
NOBADCHECK=1 dotnet out/bits-h/bits.dll views every copy front=loop-read   # right for every length: the check catches it
dotnet out/bits-h/bits.dll views every strong                              # refused by (a)
dotnet out/bits-h/bits.dll views every weak                                # refused by (c)
```

[`../reach`](../reach) lists every `every` sentence and every function of at most 40 bits of input in a folder of
sources, with `uses` the callers of each. Build it with `VNEXT` set as above.

A mark now hangs on the emitted bytes and on what the proof relied on (see Marks above). One condition stands before
the views marks lose their `induction` limit:

- **An independent solver checks the three conditions once.** The some 30 instruction forms the views use, and (a),
  (b) and (c), would be written in SMT-LIB bit-vectors and arrays, apart from `Machine.cs` and `Symbolic.cs`. Bitwuzla
  or Z3 then checks them with the lengths as 64-bit unknowns. Several days, and a machine with the solver installed.
