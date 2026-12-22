# ABI

Windows and Linux share the [Puck ABI](../bootstrap/Formats/Abi.cs) for each instruction set.

## 1. The Puck ABI

Calls across modules or from the stub or node into a module use the Puck ABI. ISA 1 requires **x86-64-v3 and
`PCLMULQDQ`**. Guard [SHA instructions](pir.md#36-steps-not-every-processor-has) separately. The selector and stub start on baseline x86-64.
They check basic and extended CPUID maxima, cumulative v2 and v3 features, `PCLMULQDQ`, `OSXSAVE` with `AVX` and
`XGETBV(0)` bits 1 and 2 ([CPU checks](../src/std/cpu.puck)). On failure they name the first missing feature and exit 1.

**ISA 2** is ISA 1 with x86-64-v4 (AVX-512 `F`, `BW`, `CD`, `DQ` and `VL`) and `IFMA`, `VBMI`, `VBMI2`, `GFNI` and `VPCLMULQDQ`,
provided the OS saves opmask and `zmm` registers (`XGETBV(0)` bits 1, 2, 5,
6 and 7). Both targets share the ABI. The stub chooses the highest usable
image per entry. `--end low` caps selection at ISA 1.

| Rule | Puck ABI |
|---|---|
| Integer and pointer arguments | `rdi rsi rdx rcx r8 r9` in order |
| `float32` arguments | `xmm0`–`xmm7` independently in order (non-`sim` only) |
| `i128` and `u128` | two integer arguments or results each, low word first; `u64,u64` in §4 signatures |
| `i256` and `u256` | four integer arguments or results each, low word first; `u64,u64,u64,u64` in §4 signatures |
| [Views](lang.md#11-views) | Pass `[T]` as two integer arguments (address, length) and `[T; N]` as the address alone. Return unsized `[T]` as address in `rax` and length in `rdx`, and `[T; N]` as the address in `rax`. |
| Optional values | For a returned view, length 2^64 − 1 means `none`. For another returned value, the integer register after its last word holds the presence flag (`bool`): `rdx` after 64 bits, `rcx` after 128 bits, or `rdi` after 256 bits. `float32?` does not cross a module boundary. |
| Further arguments | on the stack, 8 bytes each in argument order, the first at `[rsp + 8]` on entry |
| Results | Integers and pointers use `rax rdx rcx rsi rdi r8 r9` in order. `float32` uses `xmm0`–`xmm7` independently. Further results take 8-byte caller-allocated slots above the stack arguments in result order. |
| Narrow integers | arguments and results narrower than 64 bits are sign- or zero-extended to 64 bits by their producer; `bool` is `0` or `1` |
| Callee-saved | `rbx rbp r12 r13 r14 r15`; every other general register and every `xmm`/`ymm` register is caller-saved |
| Stack and red zone | `rsp` is 16-byte aligned at every `call` (`rsp ≡ 8 mod 16` on entry); Windows exception dispatch can overwrite bytes below `rsp`, so there is no red zone |
| Frame pointer | every function that calls or allocates a frame begins `push rbp; mov rbp, rsp` and keeps `rbp` as its frame pointer |
| Stack probes | a frame of 4096 bytes or more touches every page between the old and new `rsp` in descending order, in steps of at most 4096 bytes, before storing below the new `rsp` |
| Context | passed explicitly as arguments; Puck code never uses thread-local storage or reads or writes `fs` or `gs` |
| MXCSR, DF, upper `ymm` | `MXCSR` is `0x1F80` (nearest, masked exceptions, no FTZ or DAZ) and the direction flag is clear on every call and return; code writing upper `ymm` lanes clears them before calling or returning to foreign code |
| Addressing | position-independent: code reaches its own text, const and binding slots `rip`-relative only (`spec/image.md` §3) |

Views, references and tick state use implicit pointers. See
[raw modules](lang.md#5-node-and-stub-code) for source restrictions and
[mapping](image.md#5-the-two-phase-map-hostmap) for enforcement.

### Entry points

| Export | Signature | Meaning |
|---|---|---|
| `tick` | `fn(ptr,ptr)->()` | `tick(self, env)`: `self` is the module instance’s arena block and `env` is its `TickEnv` |
| `begin` | `fn(ptr,ptr)->()` | same arguments as `tick` ([schedule](plan.md#4-one-tick-in-order)) |
| `migrate` | `fn(ptr,ptr,ptr)->u32` | `migrate(old, new, env)`: read-only old block, new block with defaults and derived copies and `MigrateEnv`; returns 0 to accept or 1 with a reason in `env` to refuse |
| `run` | `fn(ptr,ptr,ptr)->u32` | `run(host, entry_block, boot)` returns 0 to exit, 1 for `host.next`, 2 to restart selection, otherwise the exit code. Scheduler failures use 4 for the display or for a world that stopped in the window, and 5 for startup ([reporting](release.md#what-the-player-is-told-and-the-log)). |
| `worker` | `fn(ptr,ptr,u64)->u32` | `worker(host, entry_block, arg)` returns 0 to end or 1 to park in the stub (§6). |

```
TickEnv, 8-aligned (only 'tick' changes between ticks)
off       field
0         u64 tick                the tick being computed
8         ptr world               the 32-byte WorldId
16        u32 draw[3]             the instance's draw words d0, d1, d2 (spec/arithmetic.md §4)
28        u32 0
32        u32 inputs              n, the number of input pointers
36        u32 0
40        ptr input[n]            seats, records of ports and asks, and owners' blocks, in interface order (spec/plan.md §3)

MigrateEnv, 8-aligned
0         u64 tick                the switch tick
8         ptr world
16        ptr reason              256-byte buffer for a UTF-8 refusal message
24        u32 reason length       bytes written to reason
28        u32 0
```

The stub’s [boot record](../bootstrap/Formats/Boot.cs) stays read-only until `run` returns.
On decode failure the node logs `ABI06` and returns 5. Families and all starting and scheduled world plan hashes must be nonzero.

```
Boot, 8-aligned
off       field
0         u32 version = 5
4         u32 size                112 + 280 n + 40 s, s the scheduled switches across all worlds
8         u32 reason              1 fresh, 2 restart, 3 switch ('run' returned 1; arena reused in place)
12        u32 run ordinal         export ordinal 'run' was entered by (spec/plan.md §2)
16        u64 sequence            accepted manifest sequence (spec/release.md §3)
24        D   manifest            accepted manifest hash
56        D   node plan           running node plan hash
88        u32 n                   world count
92        u32 flags               bit 0 'record' (spec/input.md §2), bit 1 'follow': the worlds take the plans that host.edit names; all other bits zero
96        u64 ticks               ticks the fastest world takes, with no clock, before the node ends; 0 until it is quit
104       u64 frames              frames the window draws, without a wait for the display, before the node ends; 0 until it is quit
112       n world entries, 280 bytes each, sorted by family then nonce, each once:
  0       D   plan                starting world plan hash
  32      D   recording           recording hash (spec/input.md §2), or zero for live devices
  64      bytes[144] identity     what the WorldId is made of (spec/input.md §1)
  208     D   newer               checkpoint to resume after (spec/input.md §4), or zero for genesis
  240     D   older               fallback checkpoint that newer continued, or zero
  272     u32 k                   scheduled switch count for this world
  276     u32 first               the number of switches of the worlds before it
then each world's k switches in world order, 40 bytes each, ticks > 0 ascending and unique:
  0       u64 tick
  8       D   plan
```

## 2. Foreign thunks

Thunks accept only §4 scalars (`ABI03`). For [`foreign c`](lang.md#foreign-calls),
images embed System V and Win64 outbound thunks and call through a platform slot with the target in `r11`. Mapping selects Win64 on Windows and System V
on Linux once per slot. Executables resolve `c` at link time. Inbound `c` bodies are refused (`E008`).

- **Outbound Win64:** argument `i` (`0..3`, counting all arguments) passes in `rcx rdx r8 r9` (integer/pointer) or
  `xmm0`–`xmm3` (`float32`), and further arguments pass at `[rsp + 32 + 8(i - 4)]` above 32 bytes of shadow space with
  `rsp` 16-aligned at `call`.
- **Outbound System V.** Stack arguments start at `[rsp]` at the call, in order at eight-byte intervals.
  Registers match Puck. Variadic calls set `al` to the number of `xmm` argument registers used.
- **Inbound.** Save and restore the foreign `MXCSR` and, on Win64, `rdi`, `rsi` and `xmm6` through `xmm15`.
  Load Puck's `MXCSR`. For Win64 gates move `rcx rdx r8 r9 [rsp+40] [rsp+48]` to `rdi rsi rdx rcx r8 r9`.
- Extend narrow arguments on entry to Puck and narrow results on return from foreign calls. Foreign code
  need not supply the upper bits.

## 3. Calling into the image

A cross-module call is `call [rip + slot]` through the importer's sealed binding page (`spec/image.md` §5). Images reach
OS libraries only through the HostTable and `os`-module thunks over `host.sym` addresses.

## 4. Signatures and their hashes

Canonical text (`ABI02`) uses comma-separated `i8 i16 i32 i64 u8 u16 u32 u64 bool float32 ptr`
without spaces, as in `fn(ptr,u64)->u32` or `fn()->()`. Flatten vectors
in lane order and structs in member order. Results follow in order,
optional presence flag last. Foreign signatures start with the convention
and one space. Variadic lists end in `...` (`sysv fn(ptr,...)->i32`).

For Puck alone, append ` = <arguments> ; <results> ; <preserved registers>`
using [§1 locations](vectors/abi/locate.txt) separated by single spaces,
`-` for an empty list. Hash the resulting text as
[`SHA-256(tag("puck.sig.v2") ‖ ASCII text)`](vectors/abi/signatures.txt).
A mismatch [prevents linking](image.md#6-what-the-stub-refuses) (`PKM23`).

## 5. The HostTable, v1

Passed as the first argument to `run` and `worker`, every entry using the Puck ABI:

```
off        field
0          32   hash: SHA-256(tag("puck.host.v1") ‖ "0 log fn(ptr,u64)->()\n1 now_ns fn()->u64\n...")
32         u32  version = 1
36         u32  platform: 1 Windows, 2 Linux
40         u32  isa = 1
44         u32  page size = 4096
48         u32  capabilities: bit 0 'maps code'
52         u32  n = 33
56 + 8i    ptr  entry i
```

Hash all 33 ASCII lines in index order as `<i> <name> <signature>\n`, including the final LF. Before calling even
`log`, compare the digest to the compiler's `host_interface_hash`. On mismatch return 5 (`ABI01`).

| i | Entry | Signature | Contract |
|---|---|---|---|
| 0 | `log(text, length)` | `fn(ptr,u64)->()` | writes one atomic UTF-8 line to the node log, appending LF |
| 1 | `now_ns()` | `fn()->u64` | monotonic nanoseconds for scheduling and presentation, never simulation |
| 2 | `sym(library, symbol)` | `fn(ptr,ptr)->ptr` | NUL-terminated ASCII library and symbol → address or 0 (§2) |
| 3 | `object(digest, length)` | `fn(ptr,ptr)->ptr` | digest, `u64*` out length → read-only view of verified store object, until `release`, or 0 |
| 4 | `fetch(digest)` | `fn(ptr)->u32` | Blocks off the frame thread. For a digest return 0 verified, 1 absent locally and remotely, 2 damaged with no valid replacement, 3 network or response failure, 4 store busy or unable to keep the object. |
| 5 | `store(bytes, length, digest)` | `fn(ptr,u64,ptr)->u32` | bytes, length, out digest → writes durably under SHA-256; 0 ok, 1 failed |
| 6 | `release(object)` | `fn(ptr)->()` | releases a view returned by `object`, `saved` or `edit` |
| 7 | `map(plan, handle)` | `fn(ptr,ptr)->u32` | plan digest, `u64*` out handle → maps plan code (`spec/image.md` §5); 0 ok, `PKM` code number, 100 OS page refusal, 101 code pool full |
| 8 | `unmap(handle)` | `fn(u64)->()` | retires a mapped plan for reclamation after a quiescent epoch (§6) |
| 9 | `export(handle, block, ordinal)` | `fn(u64,u32,u32)->ptr` | handle, module instance block index, export ordinal → function address or 0 |
| 10 | `reserve(pool, bytes)` | `fn(u32,u64)->ptr` | Reserve bytes once per pool by sorted index below 64. Return null for `code`, unknown pools, excess size, failure or after `seal`. |
| 11 | `seal()` | `fn()->()` | ends startup so `reserve` returns 0 thereafter (`spec/budget.md` §5) |
| 12 | `commit(pages, bytes)` | `fn(ptr,u64)->u32` | commits pages in a reservation (Windows commit charge, Linux touched pages); 0 ok, 1 refused |
| 13 | `decommit(pages, bytes)` | `fn(ptr,u64)->()` | returns committed pages to their reservation |
| 14 | `thread(ordinal, argument, stack)` | `fn(u32,u64,u64)->u32` | worker export ordinal, argument, stack bytes (minimum 64 KiB) → worker ID 1 to 64 or 0 |
| 15 | `wait(word, expected, timeout)` | `fn(ptr,u32,u64)->u32` | `u32*`, expected, timeout ns → 0 woken, 1 value differed, 2 timed out (within ~1 ms on an uncontended host); quiescent while waiting |
| 16 | `wake(word, count)` | `fn(ptr,u32)->()` | `u32*`, waiter count to wake |
| 17 | `quiescent()` | `fn()->()` | marks the calling thread free of references into retired code or arenas |
| 18 | `gate(index, class, target, closed)` | `fn(u32,u32,ptr,u64)->ptr` | gate index `0..63` (`ABI05`), class (`ABI04`), Puck target, closed value → foreign callback address or 0 |
| 19 | `next(plan)` | `fn(ptr)->()` | Records the node plan digest for return 1 from `run`. |
| 20 | `stage_stub(stub)` | `fn(ptr)->u32` | Takes a trial stub digest and returns 1 (failure). |
| 21 | `spawn(product, arguments, length)` | `fn(ptr,ptr,u64)->u32` | Takes a product digest, NUL-separated UTF-8 arguments and byte count. Returns handle ID 0 (failure). |
| 22 | `install(manifest, sequence)` | `fn(ptr,u64)->u32` | Takes a manifest digest and sequence. Returns 1 (failure). The stub updates the record before `run`. |
| 23 | `cpu()` | `fn()->u64` | Bit 0 reports SHA extensions. Bits 32–39 hold the instruction set whose images the stub maps (§1), which the node logs. |
| 24 | `ready()` | `fn()->()` | Report health once under `release.md` §4's lost-save rule. Only a trial starts promotion on a separate thread. |
| 25 | `quit()` | `fn()->ptr` | stub quit cell: `u32` at 0 becomes 1 on termination (`SIGTERM`/`SIGINT`/`SIGHUP` on Linux; console `Ctrl+C`/close/logoff/shutdown, the end of the session or `Local\puck-quit-<pid>` on Windows); optional `u32*` at 8 is incremented and woken |
| 26 | `save(worlds, count, wanted)` | `fn(ptr,u32,ptr)->()` | `count` worlds as of one instant, 400 bytes each (below), `u32*` (1 wanted, 2 set by the stub before the save counts, 0 no longer wanted) or 0 for the last save of the run → stores their snapshots and checkpoints, changes their entries in the index [all together or none](release.md#installed-worlds-and-replays), and writes each answer |
| 27 | `saved(digest, view, length)` | `fn(ptr,ptr,ptr)->u32` | digest, `ptr*` out view, `u64*` out length → a verified read-only view of a save or recording of this machine's own, until `release`. Never asks the network: 0 whole, 1 absent, 2 damaged, 4 not readable now |
| 28 | `edit(view, length)` | `fn(ptr,ptr)->u32` | `ptr*` out view, `u64*` out length → a read-only view, until `release`, of the file `edit` in the store: a line `<family> <plan digest>` for each world, replaced as a whole when its objects are stored. 0 read, 1 absent, 4 not readable now or over 64 KiB |
| 29 | `team(helpers, stack)` | `fn(u32,u64)->u32` | Before `seal`, starts up to `helpers` threads of `stack` bytes that run the steps of a loop with the thread that comes to it (§8), no more than the machine has cores to give. Returns how many help, 0 if a tick runs its loops alone. |
| 30 | `attempt(plan, target, context, text)` | `fn(u64,ptr,ptr,ptr)->u32` | Runs `target(context)` of type `fn(ptr)->()` as a [protected call](#9-a-fault-in-the-code-of-a-world), on any thread whose stack has room for world code: the one that called `run`, one that runs a call of `each`, or the node's worker, which [brings a world to today's plan](plan.md#6-migration-programs). At most 16 threads do so at a time. Returns 0 if `target` returned. If a fault in the code of the mapped plan `plan` ended it, writes UTF-8 text that says what happened to the 256 bytes at `text` and returns its length. Calls do not nest. |
| 31 | `each(count, target, host, own)` | `fn(u32,ptr,ptr,ptr)->()` | Runs `target(host, own, i)` of type `fn(ptr,ptr,u32)->()` for every `i` below `count`, on the thread that called `run` and the helpers of `team`, and returns once all have returned (§8). |
| 32 | `recall(identity, place, saves)` | `fn(ptr,u32,ptr)->u32` | Looks for a world that is not in the boot record in the [index](release.md#4-the-install-record-and-the-selector), whether it is asleep or not: `identity[144]`, the place that it gets in the saves of this run, `bytes[64]` out for its newer and its older checkpoint. 0 found, 1 the index does not have it, 4 not readable now |

A world in `save`:

```
0          bytes[304] body       the checkpoint; the stub fills in the last 32, the name of the snapshot
304        D from                the checkpoint that the run went on from, or zero for genesis
336        D name                the stub writes the name of the checkpoint once it is in the store
368        ptr state             the arena, or null for a world that is over: it leaves the index, with the saves of it that
                                 this process made
376        u64 length            its bytes
384        u32 place             below 4096: the same in every save of this world as long as it is in memory, and no other
                                 world's meanwhile
388        u8  loose             1 for a replay, whose checkpoint is stored and enters no index
389        u8  asleep            1 if no launch is to run it until a question wakes it
392        u32 answer            0 asked, 1 kept, 2 refused (`REL35`, `REL23`), 3 the entry names a save that the run did not
                                 go on from (`REL34`), 4 no longer wanted. The stub saves those that are 0
```

For quit, read the bell before the quit word each turn to catch a simultaneous wake.

## 6. Gates and retirement epochs

Give the OS only permanent stub addresses for callbacks into replaceable code. There are 64 gates compiled into
the stub. Class bits 0–3 give the integer or pointer argument count (0 to 6), bit 8 requests a result and all
others are zero. Each entry, including a nested callback, pins the generation before checking the target.
A closed or unregistered gate unpins and returns its closed value. Otherwise call the Puck target, unpin and
restore foreign state (§2).

The scheduler refuses node takeover (boot reason 3, `NOD09`). The stub
supports it when `run` returns 1. It closes gates, drains callback pins
and waits for workers to leave the starting and running states. Returning 1
parks a worker in the stub without a node return address. A worker in
`host.wait` still holds one, so the node must park or end workers before
returning 1.

The stub maps the next plan, checks that its arena fits the first reservation
and reuses those bytes without migration. It resets gates for registration,
wakes parked workers at their old ordinals (missing exports end the thread),
unmaps the old node and enters `run` with reason 3.

On `unmap` ([image §7](image.md#7-retirement)), the stub advances the retirement epoch. Each running
worker must have seen that epoch on return to the stub, in `quiescent` or at `wait`. Parked, ended and waiting
workers hold no world code references and do not delay reclamation.

## 7. The data-import cell

A callback without a user-data parameter reads its context from a PKM kind-2 data-import slot (`spec/image.md` §2),
filled by `host.map` with the address of a stub-owned 64-byte, 64-aligned zeroed writable cell that lives until the
mapped binding is unmapped.

## 8. A loop on several cores

A PKM [kind-4 import](image.md#2-layout-of-the-file) binds `split` with
signature `fn(ptr,u32,u32,u32,ptr)->u32`. Pass context, start, exclusive end,
grain size and a range function `fn(ptr,u32,u32,u32)->u32`. Its arguments
are context, start, exclusive end and a unique concurrent place in `0..16`.
Both return the earliest exit or the exclusive end.

- Claim ranges in order with atomic add. Small, nested or concurrent loops
  can run entirely on the caller. Join every started range before returning.
- Earlier exits take precedence over later faults. Discard speculative
  writes after the first exit. A later range can encounter an arbitrarily
  long loop on a path the serial program skips. After 50 µs, interrupt it
  by suspending the thread on Windows or sending `SIGUSR1` on Linux.
- Helpers retain no world code address between loops. They can sleep
  without delaying unmap. During `each`, helpers that finish their world
  calls can take ranges of another world’s loop.

## 9. A fault in the code of a world

`attempt` protects world calls. The stub protects each [range](pir.md#39-steps-on-several-cores)
separately. After joining, propagate the earliest outstanding fault to
the enclosing protected call. Without one the process exits.

A Windows vectored handler or Linux signal handler (`SIGILL`, `SIGBUS`,
`SIGFPE`, `SIGSEGV`) records the fault and restores the saved stack and
instruction pointers. Stack overflow leaves no room for the handler.
Check stack requirements at prepare time (`BUD07`).

World code holds no OS locks and makes no OS calls. Only memory writes
need [recovery](plan.md#a-tick-that-fails).
