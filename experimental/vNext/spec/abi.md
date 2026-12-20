# ABI

One Puck ABI per instruction set lets one compiled image serve Windows and Linux alike. `bootstrap/Formats/Abi.cs`
defines signature texts and hashes, argument locations for each calling convention, and the HostTable v1.

## 1. The Puck ABI

Calls across modules or from the stub or node into a module use the Puck ABI. ISA 1 requires **x86-64-v3 and
`PCLMULQDQ`**. Hashing checks CPUID before using SHA extensions. The selector and stub start on baseline x86-64.
They check basic and extended CPUID maxima, cumulative v2 and v3 features, `PCLMULQDQ`, `OSXSAVE` with `AVX` and
`XGETBV(0)` bits 1 and 2 (`src/std/cpu.puck`). On failure they name the first missing feature and exit 1.
Open: implement ISA 2 for AArch64 with AAPCS64 registers.

| Rule | Puck ABI |
|---|---|
| Integer and pointer arguments | `rdi rsi rdx rcx r8 r9`, in argument order among integer and pointer arguments |
| `float32` arguments | `xmm0`–`xmm7`, in order among float arguments (non-`sim` code only) |
| `i128` and `u128` | two integer arguments or results each, low word first; module-internal only (absent from §4 signatures) |
| Views (`lang.md` §11) | `[T]` is two integer arguments, address then length, and `[T; N]` its address alone. A result is `rax` and `rdx`; a length of 2^64 − 1 says that there is none, and a number that may not be there has its `bool` in `rdx`. The caller's checker kept the length; nothing asks again |
| Further arguments | on the stack, 8 bytes each in argument order, the first at `[rsp + 8]` on entry |
| Results | integer or pointer in `rax` (a second in `rdx`); `float32` in `xmm0` (a second in `xmm1`); further results take 8-byte caller-allocated slots above the stack arguments |
| Narrow integers | arguments and results narrower than 64 bits are sign- or zero-extended to 64 bits by their producer; `bool` is `0` or `1` |
| Callee-saved | `rbx rbp r12 r13 r14 r15`; every other general register and every `xmm`/`ymm` register is caller-saved |
| Stack and red zone | `rsp` is 16-byte aligned at every `call` (`rsp ≡ 8 mod 16` on entry); Windows exception dispatch can overwrite bytes below `rsp`, so there is no red zone |
| Frame pointer | every function that calls or allocates a frame begins `push rbp; mov rbp, rsp` and keeps `rbp` as its frame pointer |
| Stack probes | a frame larger than 4096 bytes touches every page between the old and new `rsp` in descending order, in steps of at most 4096 bytes, before storing below the new `rsp` |
| Context | passed explicitly as arguments; Puck code never uses thread-local storage or reads or writes `fs` or `gs` |
| MXCSR, DF, upper `ymm` | `MXCSR` is `0x1F80` (nearest, masked exceptions, no FTZ or DAZ) and the direction flag is clear on every call and return; code writing upper `ymm` lanes clears them before calling or returning to foreign code |
| Addressing | position-independent: code reaches its own text, const and binding slots `rip`-relative only (`spec/image.md` §3) |

A pointer in this ABI gives no permission to use a bare address in source. The compiler supplies the addresses
for views, references and tick state. Only raw modules use `ptr` expressions (`lang.md` §5). The composer and
linker check raw modules against the entry's list. The launcher refuses a raw image in a world before assigning
any bases (`image.md` §5).

### Entry points

| Export | Signature | Meaning |
|---|---|---|
| `tick` | `fn(ptr,ptr)->()` | `tick(self, env)`: `self` is the instance's arena block and `env` is its `TickEnv` |
| `migrate` | `fn(ptr,ptr,ptr)->u32` | `migrate(old, new, env)`: read-only old block, new block with defaults and derived copies and `MigrateEnv`; returns 0 to accept or 1 with a reason in `env` to refuse |
| `run` | `fn(ptr,ptr,ptr)->u32` | `run(host, entry_block, boot)` returns 0 to exit. The stub treats 1 as a request for `host.next` and passes 2 back to the selector. Any other number is the process's exit code. The scheduler returns 0, or 4 where the game cannot be shown: the last line it logged says why, and the stub shows that where there is no console. |
| `worker` | `fn(ptr,ptr,u64)->u32` | `worker(host, entry_block, arg)` returns 0 to end or 1 to park in the stub (§6). |

```
TickEnv, 8-aligned (only 'tick' changes between ticks)
off       field
0         u64 tick                the tick being computed
8         ptr world               the 32-byte WorldId
16        u32 reads               r, the number of read pointers
20        u32 writes              w, the number of write pointers
24        ptr read[r]             blocks read, in interface input order (spec/plan.md §3)
24 + 8r   ptr write[w]            outbound event port states in the world block (spec/input.md §5)

MigrateEnv, 8-aligned
0         u64 tick                the switch tick
8         ptr world
16        ptr reason              256-byte buffer for a UTF-8 refusal message
24        u32 reason length       bytes written to reason
28        u32 0
```

**The boot record** (`bootstrap/Formats/Boot.cs`) is written by the stub and stays read-only until `run` returns; a node
that cannot decode it logs `ABI06` and returns 0. Families and all starting and scheduled world plan hashes must be nonzero.

```
Boot, 8-aligned
off       field
0         u32 version = 3
4         u32 size                96 + 280 n + 40 s, s the scheduled switches across all worlds
8         u32 reason              1 fresh, 2 restart, 3 switch ('run' returned 1; arena reused in place)
12        u32 run ordinal         export ordinal 'run' was entered by (spec/plan.md §2)
16        u64 sequence            accepted manifest sequence (spec/release.md §3)
24        D   manifest            accepted manifest hash
56        D   node plan           running node plan hash
88        u32 n                   world count
92        u32 flags               bit 0 'record' (spec/input.md §2); all other bits zero
96        n world entries, 280 bytes each, sorted by family then nonce, each once:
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

Generated thunks translate between Puck and foreign calls. Only scalar arguments and results from §4 are supported
(`ABI03`). Programs, modules importing libraries and platform interface implementations may declare fixed conventions
and use `host.sym` (`E009`). For portable function pointers use `c`. An image embeds System V and Win64 outbound
thunks and calls through a platform slot with the target in `r11`. Mapping selects Win64 on Windows and System V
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

Write `fn(ptr,u64)->u32` or `fn()->()`, using comma-separated `i8 i16 i32 i64 u8 u16 u32 u64 bool float32 ptr`
and no internal spaces. Puck signatures flatten vectors in lane order and structs in the order of their members. List all results, the presence flag of an optional last, e.g.
`fn(ptr,u64)->ptr,u64`. Prefix a foreign signature with its convention and one space. A variadic list ends
with an extra item `...` (e.g. `sysv fn(ptr,...)->i32`). Hash the canonical text (`ABI02`) as
`SHA-256(tag("puck.sig.v1") ‖ ASCII text)`.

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
52         u32  n = 32
56 + 8i    ptr  entry i
```

Hash all 32 ASCII lines in index order as `<i> <name> <signature>\n`, including the final LF. Before calling even
`log`, compare the digest to the compiler's `host_interface_hash`. On mismatch return 0 (`ABI01`).

| i | Entry | Signature | Contract |
|---|---|---|---|
| 0 | `log(text, length)` | `fn(ptr,u64)->()` | writes one atomic UTF-8 line to the node log, appending LF |
| 1 | `now_ns()` | `fn()->u64` | monotonic nanoseconds for scheduling and presentation, never simulation |
| 2 | `sym(library, symbol)` | `fn(ptr,ptr)->ptr` | NUL-terminated ASCII library and symbol → address or 0 (§2) |
| 3 | `object(digest, length)` | `fn(ptr,ptr)->ptr` | digest, `u64*` out length → read-only view of verified store object, until `release`, or 0 |
| 4 | `fetch(digest)` | `fn(ptr)->u32` | Blocks off the frame thread. For a digest return 0 verified, 1 absent locally and remotely, 2 damaged with no valid replacement, 3 network or response failure, 4 store busy or unable to keep the object. |
| 5 | `store(bytes, length, digest)` | `fn(ptr,u64,ptr)->u32` | bytes, length, out digest → writes durably under SHA-256; 0 ok, 1 failed |
| 6 | `release(object)` | `fn(ptr)->()` | releases a view returned by `object` |
| 7 | `map(plan, handle)` | `fn(ptr,ptr)->u32` | plan digest, `u64*` out handle → maps plan code (`spec/image.md` §5); 0 ok, `PKM` code number, 100 OS page refusal, 101 code pool full |
| 8 | `unmap(handle)` | `fn(u64)->()` | retires a mapped plan for reclamation after a quiescent epoch (§6) |
| 9 | `export(handle, block, ordinal)` | `fn(u64,u32,u32)->ptr` | handle, instance block index, export ordinal → function address or 0 |
| 10 | `reserve(pool, bytes)` | `fn(u32,u64)->ptr` | Reserve bytes once per pool by sorted index below 64. Return null for `code`, unknown pools, excess size, failure or after `seal`. |
| 11 | `seal()` | `fn()->()` | ends startup so `reserve` returns 0 thereafter (`spec/budget.md` §5) |
| 12 | `commit(pages, bytes)` | `fn(ptr,u64)->u32` | commits pages in a reservation (Windows commit charge, Linux touched pages); 0 ok, 1 refused |
| 13 | `decommit(pages, bytes)` | `fn(ptr,u64)->()` | returns committed pages to their reservation |
| 14 | `thread(ordinal, argument, stack)` | `fn(u32,u64,u64)->u32` | worker export ordinal, argument, stack bytes (minimum 64 KiB) → worker ID 1 to 64 or 0 |
| 15 | `wait(word, expected, timeout)` | `fn(ptr,u32,u64)->u32` | `u32*`, expected, timeout ns → 0 woken, 1 value differed, 2 timed out (within ~1 ms on an uncontended host); quiescent while waiting |
| 16 | `wake(word, count)` | `fn(ptr,u32)->()` | `u32*`, waiter count to wake |
| 17 | `quiescent()` | `fn()->()` | marks the calling thread free of references into retired code or arenas |
| 18 | `gate(index, class, target, closed)` | `fn(u32,u32,ptr,u64)->ptr` | gate index `0..63` (`ABI05`), class (`ABI04`), Puck target, closed value → foreign callback address or 0 |
| 19 | `handle_put(kind, native)` | `fn(u32,u64)->u32` | kind, native handle → stable ID 1 to 255 in the stub's handle table, or 0 when full |
| 20 | `handle_get(id)` | `fn(u32)->u64` | id → native handle, or 0 |
| 21 | `handle_drop(id)` | `fn(u32)->()` | removes an id from the handle table |
| 22 | `next(plan)` | `fn(ptr)->()` | Records the node plan digest for return 1 from `run`. |
| 23 | `stage_stub(stub)` | `fn(ptr)->u32` | Takes a trial stub digest and returns 1 (failure). |
| 24 | `spawn(product, arguments, length)` | `fn(ptr,ptr,u64)->u32` | Takes a product digest, NUL-separated UTF-8 arguments and byte count. Returns handle ID 0 (failure). |
| 25 | `install(manifest, sequence)` | `fn(ptr,u64)->u32` | Takes a manifest digest and sequence. Returns 1 (failure). The stub updates the record before `run`. |
| 26 | `cpu()` | `fn()->u64` | Bit 0 reports SHA extensions. Bit 1 (AVX-512F) stays clear until OS support is checked. |
| 27 | `ready()` | `fn()->()` | Report health once under `release.md` §4's lost-save rule. Only a trial starts promotion on a separate thread. |
| 28 | `quit()` | `fn()->ptr` | stub quit cell: `u32` at 0 becomes 1 on termination (`SIGTERM`/`SIGINT`/`SIGHUP` on Linux; console `Ctrl+C`/close/logoff/shutdown or `Local\puck-quit-<pid>` on Windows); optional `u32*` at 8 is incremented and woken |
| 29 | `checkpoint(world, from, to)` | `fn(ptr,ptr,ptr)->u32` | WorldId, resumed-from checkpoint (zero = genesis), new checkpoint → updates the world's three names in the install record (`spec/release.md` §4): 0 ok, 1 write failed, 2 no such world, 3 non-continuing (`REL34`). Both checkpoint and snapshot must be in the store by `store` |
| 30 | `save(checkpoint, from, snapshot, length, wanted, out)` | `fn(ptr,ptr,ptr,u64,ptr,ptr)->u32` | checkpoint body (288 bytes, the stub fills in the last 32), resumed-from checkpoint, snapshot, its length, `u32*` (1 wanted, 2 set by the stub as it writes the record), `out` checkpoint name → stores both and updates the names as `checkpoint` does (`spec/release.md` §4): 0 ok, 1 not kept (`REL35`, `REL23`), 2 and 3 as `checkpoint`, 5 no longer wanted |
| 31 | `saved(digest, view, length)` | `fn(ptr,ptr,ptr)->u32` | digest, `ptr*` out view, `u64*` out length → a verified read-only view of a save or recording of this machine's own, until `release`. Never asks the network: 0 whole, 1 absent, 2 damaged, 4 not readable now |

Store the snapshot and checkpoint before calling entry 29. For quit, read the bell before the quit word each turn
so that a simultaneous wake cannot be missed. Try each world's checkpoint before returning 0.
Open: implement HostTable entries 23–25 for a running node.

## 6. Gates and retirement epochs

Give the OS only permanent stub addresses for callbacks into replaceable code. There are 64 gates compiled into
the stub. Class bits 0–3 give the integer or pointer argument count (0 to 6), bit 8 requests a result and all
others are zero. Each entry, including a nested callback, pins the generation before checking the target.
A closed or unregistered gate unpins and returns its closed value. Otherwise call the Puck target, unpin and
restore foreign state (§2).

Returning 1 from a worker parks it in the stub without a return address into the node. When `run` returns 1 the
stub closes the gates, drains callback pins and waits for workers to leave the starting and running states.
It maps the next plan and checks its arena fits the first reservation. It reuses the bytes without migration,
resets gates for registration and wakes parked workers at their old ordinals (missing exports end the thread).
It then unmaps the old node and enters `run` with reason 3. The scheduler refuses that reason (`NOD09`).
Open: no node calls `host.next`. Before unmapping, migrate the arena and require workers to park or end. `host.wait` retains a return address in the old node.

For world code the node waits out GPU use before `unmap`. The stub advances the retirement epoch. Each running
worker must have seen that epoch on return to the stub, in `quiescent` or at `wait`. Parked, ended and waiting
workers hold no world code references and do not delay reclamation.

## 7. The data-import cell

A callback without a user-data parameter reads its context from a PKM kind-2 data-import slot (`spec/image.md` §2),
filled by `host.map` with the address of a stub-owned 64-byte, 64-aligned zeroed writable cell that lives until the
mapped binding is unmapped.

## Refusals

| Code | Text |
|---|---|
| `ABI01` | `the HostTable's hash is {got} but this node was compiled against {want}; the stub and node disagree on the ABI, so restart into a stub of the same release` |
| `ABI02` | `signature '{text}' is not in the signature grammar (fn(types)->type, types i8..u64, bool, float32, ptr); write it as spec/abi.md §4 does` |
| `ABI04` | `gate class 0x{class} has {n} arguments but gates take at most 6 integers or pointers; pack the arguments behind a pointer` |

## Example of a fresh start

For `run`, the signature `fn(ptr,ptr,ptr)->u32` puts the pointers in `rdi`, `rsi` and `rdx`, and the result
in `rax`. The signature hash is `4f78d4b7905f9961a98662c39514c88c6418f1e09fe60e8236607e812ef7126f`.
The HostTable ends with `saved` at offset `56 + 8 × 31 = 304`. Its size is 312 bytes and its interface hash is
`0570950848af1aed334a0931b8119d1c8aab885ce25b8b696caa8eb9411d3095`.

With no worlds or switches and `run` at ordinal zero, the first 16 bytes of the fresh boot record are
`03 00 00 00 60 00 00 00 01 00 00 00 00 00 00 00` (version 3, 96 bytes, reason 1, ordinal 0).
