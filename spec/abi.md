# ABI

An **application binary interface** (ABI) specifies how separately compiled
code exchanges values and control. To call a function, both sides need to
agree on the registers and stack slots used for each value, the memory the
caller supplies and the state the callee preserves.

Windows and Linux share the [native Puck ABI](../src/compiler/conventions.puck).
[WebAssembly modules](web.md#4-modules) use a different calling convention
but share the entry points, blocks and HostTable described here.

## 1. The Puck ABI

### Choose an instruction set

The selector and stub start on baseline x86-64. Before entering an image,
[check CPU and OS support](../src/std/cpu.puck). If a baseline requirement
is missing, report the first missing feature and exit with code 1.

| Instruction set | CPU requirements | Operating system requirements |
|---|---|---|
| ISA 1 | x86-64-v3 plus `PCLMULQDQ`, `AES` and `ADX` | `OSXSAVE` and bits 1 and 2 of `XGETBV(0)` for XMM and YMM state |
| ISA 2 | ISA 1 plus x86-64-v4, `IFMA`, `VBMI`, `VBMI2`, `GFNI`, `VPCLMULQDQ` and `VPOPCNTDQ` | Also save opmask and ZMM registers (bits 5 through 7) |

The OS must preserve the required registers when it switches threads.
Check `OSXSAVE` before executing `XGETBV`. Guard
[SHA instructions](pir.md#36-steps-not-every-processor-has) separately.
Choose the highest usable image per entry. `--end low` caps selection
at ISA 1.

The stub, node and modules use the same calling convention for both
instruction sets. ISA 2 can use 64-byte vectors and masks for loops and
copies. These are [internal compiler types](pir.md#310-byte-loops).
Both instruction sets must give the same program behavior.

### Pass arguments and return results

The **caller** invokes a function. The **callee** is the function it
invokes. Assign integer and floating-point registers independently. For
example, a `ptr`, a `float32` and a `u64`, in that order, use `rdi`,
`xmm0` and `rsi`.

| Rule | Puck ABI |
|---|---|
| Integer and pointer arguments | `rdi rsi rdx rcx r8 r9` in order |
| `float32` arguments | `xmm0`–`xmm7` independently in order (non-`sim` only) |
| Wide integers | Pass and return 128 and 256 bits as two and four `u64` words respectively, low word first. |
| [Views](lang.md#11-views) | Pass and return an address followed by the length. Fixed-length views use only the address. |
| Optional results | A view length of 2^64 − 1 means `none`. Other results append a `bool` presence flag after the last integer word. `float32?` cannot cross modules. |
| Further arguments | Use 8-byte stack slots in argument order, starting at `[rsp + 8]` on entry. The callee may write these slots and the result slots until it returns. |
| Results | Assign integers and pointers to `rax rdx rcx rsi rdi r8 r9` and `float32` to `xmm0`–`xmm7` independently. The caller allocates 8-byte slots above the stack arguments for further results, in result order. |
| Narrow integers | The producer sign-extends or zero-extends each argument and result narrower than 64 bits to 64 bits. A `bool` is `0` or `1`. |

Views, references and tick state use implicit pointers. See
[raw modules](lang.md#5-node-and-stub-code) for source restrictions and
[mapping](image.md#5-the-two-phase-map-hostmap) for enforcement.

### Preserve registers and stack state

The callee must restore **callee-saved** registers before it returns.
The caller must save any **caller-saved** values that it needs after a
call.

| State | Rule |
|---|---|
| General registers | Preserve `rbx rbp r12 r13 r14 r15`. Other general registers are caller-saved, subject to the stack rules below. |
| Vector and mask registers | All vector registers through `zmm31` and all masks are caller-saved. A Windows inbound thunk preserves the low 16 bytes of `xmm6` through `xmm15` as required by Win64. |
| Stack pointer | Align `rsp` to 16 bytes at each `call`. The 8-byte return address makes `rsp ≡ 8 mod 16` on entry. There is no red zone (§1, below). |
| Stack probes | For frames of 4096 bytes or more, touch every page from the old `rsp` down to the new one, in steps of at most 4096 bytes, before storing below the new `rsp`. |
| Context | Pass context explicitly. Puck code never uses thread-local storage or reads or writes `fs` or `gs`. |
| Floating-point state | `MXCSR` is `0x1F80` on every call and return. This selects rounding to nearest and masks exceptions. Both flush-to-zero (FTZ) and denormals-are-zero (DAZ) are off. |
| Direction flag | Clear on every call and return. |
| Upper vector lanes | Code that writes the upper lanes of `ymm` or `zmm` clears them before calling or returning to foreign code. `vzeroupper` reaches registers 0 through 15. Foreign code does not require clearing the others. |
| Position-independent addressing | Use only `rip`-relative addressing to reach the image's text, constants and [binding slots](image.md#4-mapped-bindings). |

A **stack frame** is the storage a function uses during a call. A region
that makes a call or needs private memory establishes a frame with
`push rbp` followed by `mov rbp, rsp` and keeps `rbp` as its frame pointer.
One function can have several such regions, with at most one of their
frames active at a time. A region that needs neither a call nor private
memory pushes only the registers it must save. Paths that bypass the
regions keep `rsp` at its entry value.

### Large values in internal calls

The compiler can pass [blocks](../src/compiler/blocks.puck) when every
caller belongs to the same image or program and all calls are direct.
This applies across source modules and to specialized versions of functions
with open types. Exports, entry points and functions called through an
address keep the public convention. Internal block passing never enters
a signature hash.

- For a consecutive group of at least eight parameter words from one
  struct, pass the address of a block in the caller's frame.
- For at least eight result words, pass the address of a result block as
  the first argument. The callee writes the results there.

The block uses the in-memory layout of a struct. Once a value is complete,
its block is read-only. A callee that changes the struct works with its own
values, so the caller need not copy the struct before passing it.
No block address may outlive its frame.

### Below the stack pointer

A **red zone** would let a function keep temporary data below `rsp`
without reserving space. Windows exception dispatch can overwrite
those bytes. A read below `rsp` can appear to work in a test simply
because the OS left the bytes untouched on that run.

Three checks cover different ways this error can arise.

| Check | What it checks | Limit |
|---|---|---|
| [InFrame](../src/compiler/in_frame.puck) | Keep the frame active for every operation whose address can refer to it, including an address loaded from memory or returned by a call. | Cannot detect its own analysis errors. |
| `goes_back` in the [emitter](../src/compiler/emitter.puck) | Trace addresses in registers along all paths through the final code and reject accesses to expired frames. | Cannot trace addresses reloaded from memory. |
| `puckc check --scribble` | Overwrite free memory below `rsp` after each instruction so an invalid read can change the result. | Only executed paths, the first 20,000 instructions of each call and the first four inputs of each block. |

When single-stepping, Windows saves thread state below `rsp`. It writes
only the parts of vector registers in use. Linux leaves 128 bytes
untouched. The [step handler](../src/stub/faults.puck) fills the bytes
the OS leaves available.

### Entry points

| Export | Signature | Meaning |
|---|---|---|
| `tick` | `fn(ptr,ptr)->()` | `tick(self, env)` receives the instance's arena block and its `TickEnv`. |
| `begin` | `fn(ptr,ptr)->()` | Same arguments as `tick`. See the [tick schedule](plan.md#4-one-tick-in-order). |
| `migrate` | `fn(ptr,ptr,ptr)->u32` | `migrate(old, new, env)` receives the read-only old block, the new block initialized with defaults and derived copies, and a `MigrateEnv`. Return 0 to accept or 1 to refuse with a reason in `env`. |
| `run` | `fn(ptr,ptr,ptr)->u32` | `run(host, entry_block, boot)` returns 0 to exit, 1 for `host.next`, 2 to restart selection or another exit code. |
| `worker` | `fn(ptr,ptr,u64)->u32` | `worker(host, entry_block, arg)` returns 0 to end or 1 to park in the stub (§6). |

The scheduler returns 4 for display failure or a stopped world in the
window and 5 for startup failure. See [reporting](release.md#player-messages-and-log-rotation).

### Tick and migration records

All offsets are in bytes. `ptr` occupies 8 bytes. A tick environment
with three inputs takes `40 + 3 × 8 = 64` bytes. The pointers refer to the
inputs in interface order. Supplying the right count in the wrong order
would direct the module to the wrong records.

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

The node fills [TickEnv](../src/std/contracts/tickenvs.puck). The compiler
uses the same field offsets when it generates reads of the tick number,
draw words and input pointers.

### Boot record

The stub owns the [boot record](../src/std/contracts/boots.puck). It stays
read-only until `run` returns. In the layout below, `D` means a 32-byte
digest. The fixed header is followed by all world entries, all scheduled
switches, then all supplied data records. The `first` field is an index
into the switch array. For example, if the first world has two switches,
the second world's `first` is 2.

Families must be nonempty. Starting and scheduled world plan hashes must
be nonzero. A decode failure makes the node log `ABI06` and return 5.
A valid record with reason 3 can still be refused (§6).

```
Boot, 8-aligned
off       field
0         u32 version = 6
4         u32 size                120 + 280 n + 40 s + 96 g, s the scheduled switches across all worlds
8         u32 reason              1 fresh, 2 restart, 3 switch ('run' returned 1; arena reused in place)
12        u32 run ordinal         export ordinal 'run' was entered by (spec/plan.md §2)
16        u64 sequence            accepted manifest sequence (spec/release.md §3)
24        D   manifest            accepted manifest hash
56        D   node plan           running node plan hash
88        u32 n                   world count
92        u32 flags               bit 0 'record' (spec/input.md §2), bit 1 'follow': the worlds take the plans that host.edit names,
                                  bit 2 'network': the world in the window may send and get datagrams (spec/input.md §9),
                                  bit 3 'beside': the first four worlds that run by themselves are parts of the window (spec/input.md §7); all other bits zero
96        u64 ticks               ticks the fastest world takes, with no clock, before the node ends; 0 until it is quit
104       u64 frames              frames the window draws, without a wait for the display, before the node ends; 0 until it is quit
112       u32 g                   data that is given, at most 16
116       u32                     zero
120       n world entries, 280 bytes each, sorted by family then nonce, each once:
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
then the data that is given (spec/release.md §4), 96 bytes each:
  0       bytes[64] name          zero-padded
  64      D   object              what it is
```

## 2. Foreign thunks

A **thunk** is a small adapter that moves arguments and results between
calling conventions. Thunks accept only the scalars in §4 (`ABI03`).

For [`foreign c`](lang.md#foreign-calls), images embed both System V and
Win64 outbound thunks. The caller puts the target address in `r11` and
calls through a platform slot. Mapping selects Win64 on Windows and
System V on Linux once per slot. Executables resolve `c` at link time.
An inbound `c` body is invalid (`E008`).

### Outbound calls

Stack offsets here use the value of `rsp` at the call, before the processor
pushes the return address.

| Convention | Arguments |
|---|---|
| Win64 | Argument positions 0 through 3 use `rcx rdx r8 r9` for integers and pointers or `xmm0` through `xmm3` for `float32`. Count every argument when assigning positions. Reserve 32 bytes of shadow space for the callee. Argument `i ≥ 4` goes at `[rsp + 32 + 8(i - 4)]`. Align `rsp` to 16 bytes at the call. |
| System V | Use the same argument registers as Puck. Stack arguments start at `[rsp]` and continue in order at 8-byte intervals. For variadic calls set `al` to the number of `xmm` argument registers in use. |

For example, on Win64 a pointer followed by a `float32` uses `rcx` and
`xmm1`. On System V the same pair uses `rdi` and `xmm0`.

### Inbound calls

Save the foreign `MXCSR`, load Puck's `MXCSR` and restore the foreign
value on return. Win64 also requires saving and restoring `rdi`, `rsi`
and `xmm6` through `xmm15`. For Win64 gates, move
`rcx rdx r8 r9 [rsp+40] [rsp+48]` on entry to `rdi rsi rdx rcx r8 r9`.

Extend narrow arguments on entry to Puck and narrow results on return
from foreign calls. Foreign code need not supply the upper bits.

## 3. Calling into the image

A cross-module call uses `call [rip + slot]` through the importer's
[sealed binding page](image.md#5-the-two-phase-map-hostmap). Images reach
OS libraries only through the HostTable and thunks in `os` modules
that use addresses from `host.sym`.

## 4. Signatures and their hashes

A signature describes the machine values a function takes and returns.
Both parties must produce the same canonical ASCII text (`ABI02`).

1. Use the scalar names `i8 i16 i32 i64 u8 u16 u32 u64 bool float32 ptr`.
   Represent `fixed64` and `unit64` as `i64`, `fixed32` as `i32` and
   `snorm16` as `i16`. Split wide integers into words as in §1.
2. Flatten vectors in lane order and structs in member order. List results
   in order with any optional presence flag last. Separate names with
   commas and no spaces, as in `fn(ptr,u64)->u32` or `fn()->()`.
3. For foreign signatures prepend the convention and one space. End
   variadic lists with `...`, as in `sysv fn(ptr,...)->i32`.
4. For Puck signatures append
   ` = <arguments> ; <results> ; <preserved registers>`. Separate
   [locations](#1-the-puck-abi) with single spaces. Write stack slots
   relative to the callee's entry pointer, such as `[rsp+8]`.
   Use `-` for an empty list.

For example, the complete Puck signature text for a function that
takes a pointer and a length and returns a `u32` is
`fn(ptr,u64)->u32 = rdi rsi ; rax ; rbx rbp r12 r13 r14 r15`.

Hash this text as `SHA-256(tag("puck.sig.v2") ‖ ASCII text)`.
A mismatch [prevents linking](image.md#6-loader-errors) (`PKM23`).

## 5. The HostTable, v1

The HostTable is the node's interface to services provided by the stub.
Both `run` and `worker` receive the table address as their first argument.
All entries use the Puck ABI. The fixed header occupies 56 bytes. Entry
`i` is the function pointer at byte offset `56 + 8i`.

```
off        field
0          32   hash: SHA-256(tag("puck.host.v1") ‖ entries)
32         u32  version = 1
36         u32  platform: 1 Windows, 2 Linux, 3 a page of the web
40         u32  isa = 1
44         u32  page size = 4096
48         u32  capabilities: bit 0 'maps code'
52         u32  n = 33
56 + 8i    ptr  entry i
```

Hash the entries below as ASCII, including the final LF.
[HostTables](../src/std/contracts/hosttables.puck) defines the fields,
entries and digest used by both the [checker](../src/compiler/checker/hosts.puck)
and the [stub](../src/stub/host.puck). Compare the first 32 bytes with
the compiler's `host_interface_hash` before calling any entry, including
`log`. On mismatch return 5 (`ABI01`). An incompatible table could put
a different operation at the expected offset.

```
0 log fn(ptr,u64)->()
1 now_ns fn()->u64
2 sym fn(ptr,ptr)->ptr
3 object fn(ptr,ptr)->ptr
4 fetch fn(ptr)->u32
5 store fn(ptr,u64,ptr)->u32
6 release fn(ptr)->()
7 map fn(ptr,ptr)->u32
8 unmap fn(u64)->()
9 export fn(u64,u32,u32)->ptr
10 reserve fn(u32,u64)->ptr
11 seal fn()->()
12 commit fn(ptr,u64)->u32
13 decommit fn(ptr,u64)->()
14 thread fn(u32,u64,u64)->u32
15 wait fn(ptr,u32,u64)->u32
16 wake fn(ptr,u32)->()
17 quiescent fn()->()
18 gate fn(u32,u32,ptr,u64)->ptr
19 next fn(ptr)->()
20 stage_stub fn(ptr)->u32
21 spawn fn(ptr,ptr,u64)->u32
22 install fn(ptr,u64)->u32
23 cpu fn()->u64
24 ready fn()->()
25 quit fn()->ptr
26 save fn(ptr,u32,ptr)->()
27 saved fn(ptr,ptr,ptr)->u32
28 edit fn(ptr,ptr)->u32
29 team fn(u32,u64)->u32
30 attempt fn(u64,ptr,ptr,ptr)->u32
31 each fn(u32,u64,ptr,ptr,ptr)->()
32 recall fn(ptr,u32,ptr)->u32
```

### Diagnostics, time and system services

| Call | Contract |
|---|---|
| `log(text, length)` | Append one atomic UTF-8 line with LF. |
| `now_ns()` | Return monotonic time in nanoseconds. Use only outside simulation. |
| `sym(library, symbol)` | Resolve NUL-terminated ASCII names. Return null on failure. |
| `cpu()` | Bit 0 reports SHA extensions and bit 1 reports AES instructions. Bits 32 through 39 hold the selected ISA. |
| `stage_stub`, `spawn`, `install` | Always fail with 1, 0 and 1 respectively. |

### Read, store and map objects

A successful `object`, `saved` or `edit` call gives the caller a read-only
view. Keep its address until the last read and call `release` once for
each successful view.

| Call | Contract |
|---|---|
| `object(digest, length)` | Return verified object bytes and write the byte count through `length`, or return null. |
| `saved(digest, view, length)` | Read only local saves and recordings. On success write the address and byte count through the two output pointers. |
| `edit(view, length)` | Read the atomically replaced list of `<family> <plan digest>` lines, up to 64 KiB. Return the view and byte count through the output pointers. |
| `fetch(digest)` | Ensure the object is present and verified. This can contact the server, so keep the call off the frame thread. |
| `release(view)` | Release a view from `object`, `saved` or `edit`. |
| `store(bytes, length, digest)` | Write durably to `saves/` by SHA-256, returning 0 on success or 1 on failure. |
| `map(plan, handle)` | [Map](image.md#5-the-two-phase-map-hostmap) by plan digest. Return 0 and write a handle on success, otherwise return the [failure code](image.md#6-loader-errors). |
| `export(handle, block, ordinal)` | Resolve a block and export ordinal to an address or return null. |
| `unmap(handle)` | Retire a mapping. Defer reclamation until §6 permits it. |

The following status codes apply to `fetch`, `saved` and `edit`.

| Code | Meaning | Calls |
|---|---|---|
| 0 | Success | All three |
| 1 | Absent | All three |
| 2 | Damaged | `fetch`, `saved` |
| 3 | Network or response failure | `fetch` |
| 4 | Store failure | All three |

### Memory and threads

| Call | Contract |
|---|---|
| `reserve(pool, bytes)` | Reserve once per sorted pool index below 64. Return null for `code`, unknown pools, excess size, failure or after sealing. |
| `seal()` | End startup. No more pool reservations or helper starts are permitted. |
| `commit(pages, bytes)` | Charge Windows commit or touch Linux pages within a reservation. Return 0 on success or 1 on refusal. |
| `decommit(pages, bytes)` | Discard the contents and return the pages to the reservation. |
| `thread(ordinal, argument, stack)` | Start a worker by export ordinal with at least 64 KiB of stack. Return an ID from 1 through 64 or 0 on failure. |
| `wait(word, expected, timeout)` | Wait on a `u32` with a nanosecond timeout. Return 0 on wake, 1 on mismatch or 2 on timeout. |
| `wake(word, count)` | Wake up to the requested count. |
| `quiescent()` | Declare that this worker has released references to retired code and arenas (§6). |
| `gate(index, class, target, closed)` | Register an OS callback (§6). An invalid gate index gives `ABI05`, an invalid class `ABI04`. Registration failure returns null. |
| `next(plan)` | Supply the next node plan digest for a takeover (§6). |
| `team(helpers, stack)` | Start helpers before sealing. Return the actual helper count, or zero after sealing. |
| `each(count, rest, target, host, own)` | Run `target(host, own, i)` of type `fn(ptr,ptr,u32)->()` for each index below `count`, begun in that order, on the caller and helpers. Join before returning (§8). |
| `attempt(plan, target, context, text)` | [Protect](#9-runtime-faults-in-world-code) `target(context)` of type `fn(ptr)->()` on up to 16 threads with sufficient stack. Calls cannot nest. Return 0 on success or the UTF-8 byte count in the 256-byte error buffer on a fault in the specified plan. |

For `each`, estimate `rest` in nanoseconds by adding all estimated call
times except the longest. The stub uses this estimate to decide how many
helpers to wake.

### Startup, shutdown and saves

| Call | Contract |
|---|---|
| `ready()` | Signal [trial readiness](release.md#selection-and-trial) once. Promotion runs separately. |
| `quit()` | Return a pointer to the termination flag and bell pointer. On termination the stub sets the `u32` at offset 0. If the `u32*` at offset 8 is present, the stub increments that bell and wakes its waiters. |
| `save(worlds, count, wanted)` | Submit [one instant](release.md#installed-worlds-and-replays) as 400-byte records. The stub saves only records with `answer == 0` on entry. |
| `recall(identity, place, saves)` | Look up a 144-byte identity, including sleeping worlds. Assign its save place and return two checkpoint digests, newer first. Return 0 if found, 1 if absent or 4 if unreadable. |

For the final save pass null as `wanted`. Otherwise the node writes 1
to request a save or 0 to withdraw it. The stub writes 2 before committing.

Each [save record](../src/std/contracts/identities.puck) has this layout.

```
0          bytes[304] body       the checkpoint; the stub fills in the last 32, the name of the snapshot
304        D from                the checkpoint that the run went on from, or zero for genesis
336        D name                the stub writes the name of the checkpoint once it is in the store
368        ptr state             arena, or null to remove the world from the index
376        u64 length            arena bytes
384        u32 place             unique below 4096 and stable while resident
388        u8  loose             1 for a replay (store only, no index)
389        u8  asleep            1 to wait for a question before launch
392        u32 answer            0 requested, 1 kept, 2 refused (REL35, REL23),
                                 3 stale predecessor (REL34), 4 withdrawn
```

Read the bell before the quit word on every iteration. Otherwise a quit
request could arrive between testing the flag and sampling the bell,
leaving the node waiting for a wake that has already happened.

- [Linux](../src/stub/linux/os.puck) handles `SIGTERM`, `SIGINT` and `SIGHUP`.
- [Windows](../src/stub/win/os.puck) handles console interrupts, close,
  logoff, shutdown, session end and `Local\puck-quit-<pid>`.
- With `--owner <bond>`, both monitor a pipe held open by the program
  that started the launcher. When the pipe closes, the launcher initiates
  shutdown and saves the worlds, even if the owning program was killed.

## 6. Gates and retirement epochs

### Callbacks

The OS can retain a callback address after the node that registered it
has been replaced. Give the OS only permanent stub addresses. The stub
provides 64 **gates**, each of which forwards a callback to the current
Puck target or returns a configured fallback.

| Class bits | Meaning |
|---|---|
| 0 through 3 | Integer or pointer argument count, 0 through 6 |
| 8 | The target returns a result. |
| All others | Must be zero. |

For example, class `0x104` denotes four arguments and a result. Each
entry, including a nested callback, **pins** the generation before
checking the target. The pin counts the active call so the stub can
wait for it to finish. A closed or unregistered gate releases the pin
and returns its closed value. An open gate calls the Puck target,
releases the pin and restores foreign state (§2).

### Node takeover

The scheduler refuses node takeover (boot reason 3, `NOD09`). The stub
supports the following protocol when `run` returns 1.

1. Before returning 1, the node must end its workers or have them park.
   A worker parks by returning 1 to the stub. It then holds no node
   return address. A worker blocked in `host.wait` still has one.
2. The stub closes the gates, waits for callback pins to drain and waits
   for workers to leave the starting and running states.
3. The stub maps the next plan and checks that its arena fits the first
   reservation. It reuses those bytes without migration.
4. The stub resets gates for registration and wakes parked workers at
   their old export ordinals. A missing export ends that worker.
5. The stub unmaps the old node and enters `run` with reason 3.

### Retiring a world mapping

A **retirement epoch** numbers the point at which a mapping stops being
available for new work. On [`unmap`](image.md#7-retirement), the stub
advances the epoch. Before reclamation, each running worker must observe
that epoch on return to the stub, in `quiescent` or at `wait`.
Parked, ended and waiting workers hold no world code references and do
not delay reclamation. A waiting worker can still retain a return address
into the node, which is why the takeover rules are stricter.

## 7. The data-import cell

For a callback with no user-data parameter, use a
[PKM kind-2 import](image.md#2-layout-of-the-file) to locate its context.
`host.map` fills the slot with a pointer to a stub-owned cell. The cell
is writable, initially zero, 64 bytes long and aligned to 64 bytes.
Its lifetime ends when the binding is unmapped.

## 8. Parallel loops

A [PKM kind-4 import](image.md#2-layout-of-the-file) binds the
[`split` instruction](pir.md#39-steps-on-several-cores) to the stub.
The **grain size** is the usual number of iterations per range.
A **place** identifies one concurrent invocation so it can use its own
temporary storage.

| Function | Signature | Arguments in order |
|---|---|---|
| `split` | `fn(ptr,u32,u32,u32,ptr)->u32` | Context, start, exclusive end, grain size, range function |
| Range function | `fn(ptr,u32,u32,u32)->u32` | Context, start, exclusive end, unique concurrent place in `0..16` |

Both functions return the earliest exit index, or the exclusive end if
there was no early exit.

### Scheduling and completion

Claim ranges in order using atomic addition. Near the end, a range can
be shorter than the grain size to reduce the time spent waiting for
one slow core. Small, nested or concurrent loops can run entirely on the
caller.

The range count determines whether to wake sleeping helpers. A short
loop uses only helpers already looking for work. During `each`, a helper
that finishes its world calls can take ranges from another world's loop.
Join every started range before returning. Helpers retain no world code
address between loops, so sleeping helpers do not delay unmapping.

### Early exits and faults

An earlier exit takes precedence over a later fault. Discard speculative
writes after the first exit. For example, if iteration 12 exits and a
different core has already faulted at iteration 19, the sequential
program would never reach iteration 19. The loop returns 12.

A later range can encounter an arbitrarily long loop on a path the
sequential program skips. After 50 µs, interrupt it by suspending the
thread on Windows or sending `SIGUSR1` on Linux.

## 9. Runtime faults in world code

`attempt` protects a world call. The stub protects each
[range](pir.md#39-steps-on-several-cores) separately. After joining the
ranges, propagate the earliest outstanding fault to the enclosing
protected call. Without one, the process exits.

A Windows vectored handler or a Linux signal handler (`SIGILL`, `SIGBUS`,
`SIGFPE`, `SIGSEGV`) records the fault and restores the saved stack and
instruction pointers. Stack overflow leaves no room for the handler.
Check [stack requirements](budget.md) at prepare time (`BUD07`).

World code holds no OS locks and makes no OS calls. The node needs to
[recover memory writes](plan.md#a-tick-that-fails) after a fault.
